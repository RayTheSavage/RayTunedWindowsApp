using System.IO;
using System.Threading.Channels;

namespace RayTuned.Core;

/// <summary>
/// A pretend cable with a pretend WRX or BRZ ECU on the other end. Lets the whole connect + ROM-backup flow run
/// and be tested without a car or a cable. Does ISO-TP framing the same way a real bus does.
/// </summary>
public sealed class SimulatedTransport : ICanTransport
{
    private readonly SimulatedEcu _ecu;
    private readonly Channel<CanFrame> _rx = Channel.CreateUnbounded<CanFrame>();
    private readonly Channel<CanFrame> _periodic = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest });
    private CancellationTokenSource? _tickCts;
    private List<CanFrame> _queuedConsecutive = new();
    private bool _isOpen;

    /// <summary>The fake ECU behind this cable (for tests that poke its RAM or check its state).</summary>
    public SimulatedEcu Ecu => _ecu;

    private const int AnswerDelayMs = 2;

    // Reassembly of a long request coming from the app.
    private byte[]? _incoming;
    private int _incomingLength;
    private bool _romReading;

    public SimulatedTransport(SimulatedEcu? ecu = null) => _ecu = ecu ?? new SimulatedEcu();

    public string DisplayName => "Simulator";
    public Action<string>? TrafficListener { get; set; }

    public Task OpenAsync(int bitrate = 500_000, CancellationToken ct = default)
    {
        _isOpen = true;
        TrafficListener?.Invoke($"SIM opened at {bitrate} bps");
        StartPeriodicTicks();
        return Task.CompletedTask;
    }

    public Task CloseAsync()
    {
        _isOpen = false;
        _tickCts?.Cancel();
        _tickCts = null;
        ClearReceive();
        ClearPeriodic();
        return Task.CompletedTask;
    }

    public void ClearReceive()
    {
        while (_rx.Reader.TryRead(out _)) { /* drain */ }
    }

    public bool SupportsPeriodic => true;

    public async Task<CanFrame?> ReceivePeriodicAsync(long timeoutMs, CancellationToken ct = default)
    {
        if (_periodic.Reader.TryRead(out var ready)) return ready;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter((int)Math.Max(0, timeoutMs));
        try { return await _periodic.Reader.ReadAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    public void ClearPeriodic()
    {
        while (_periodic.Reader.TryRead(out _)) { /* drain */ }
    }

    /// <summary>Every 10 ms, put whatever the fake ECU is streaming (UDS 0x2A) on the periodic queue.</summary>
    private void StartPeriodicTicks()
    {
        _tickCts?.Cancel();
        var cts = new CancellationTokenSource();
        _tickCts = cts;
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { await Task.Delay(10, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                foreach (var f in _ecu.PeriodicFrames()) _periodic.Writer.TryWrite(f);
            }
        });
    }

    public async Task<CanFrame?> ReceiveAsync(long timeoutMs, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter((int)Math.Max(0, timeoutMs));
        try
        {
            var frame = await _rx.Reader.ReadAsync(cts.Token).ConfigureAwait(false);
            TrafficListener?.Invoke($"RX  {frame}");
            return frame;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task SendAsync(CanFrame frame, CancellationToken ct = default)
    {
        if (!_isOpen) throw new IOException("Simulator is not open");
        TrafficListener?.Invoke($"TX  {frame}");
        if (frame.Id != SimulatedEcu.RequestId && frame.Data.Length > 0 && (frame.Data.U(0) & 0xF0) == 0x00)
        {
            // A single frame to another module or the functional id (0x7DF): nobody here answers, but the ECU hears it.
            int n = frame.Data.U(0) & 0x0F;
            _ecu.Overheard(frame.Id, frame.Data[1..(1 + n)]);
            return;
        }
        if (frame.Id != SimulatedEcu.RequestId || frame.Data.Length == 0) return;

        int pci = frame.Data.U(0) & 0xF0;
        // Bulk flows skip the per-frame delay so a full-ROM read (0xA0) or write (0xB6, a multi-frame
        // request) doesn't take minutes in the tests.
        if (pci == 0x00) _romReading = frame.Data.Length > 1 && frame.Data.U(1) is 0xA0 or 0xB7 or 0xBE;
        else if (pci == 0x10) _romReading = frame.Data.Length > 2 && frame.Data.U(2) is 0xB6 or 0x23 or 0xBE;
        if (!_romReading) await Task.Delay(pci == 0x00 ? AnswerDelayMs : 1, ct).ConfigureAwait(false);

        switch (pci)
        {
            case 0x00: // single-frame request
                {
                    int len = frame.Data.U(0) & 0x0F;
                    await AnswerAsync(frame.Data[1..(1 + len)]).ConfigureAwait(false);
                    break;
                }
            case 0x10: // first frame of a long request
                _incomingLength = ((frame.Data.U(0) & 0x0F) << 8) | frame.Data.U(1);
                _incoming = frame.Data[2..];
                await _rx.Writer.WriteAsync(new CanFrame(SimulatedEcu.ResponseId, new byte[] { 0x30, 0, 0, 0, 0, 0, 0, 0 }), ct).ConfigureAwait(false);
                break;
            case 0x20: // consecutive frame
                {
                    if (_incoming == null) break;
                    var all = new byte[_incoming.Length + frame.Data.Length - 1];
                    Array.Copy(_incoming, all, _incoming.Length);
                    Array.Copy(frame.Data, 1, all, _incoming.Length, frame.Data.Length - 1);
                    if (all.Length >= _incomingLength)
                    {
                        _incoming = null;
                        await AnswerAsync(all[.._incomingLength]).ConfigureAwait(false);
                    }
                    else _incoming = all;
                    break;
                }
            case 0x30: // flow control from the app: send the rest of a long answer
                foreach (var f in _queuedConsecutive) await _rx.Writer.WriteAsync(f, ct).ConfigureAwait(false);
                _queuedConsecutive = new List<CanFrame>();
                break;
        }
    }

    private async Task AnswerAsync(byte[] request)
    {
        var answer = _ecu.Handle(request);
        if (answer.Length == 0) return; // no answer (e.g. an ECU stuck in its kernel ignoring OBD-II)
        var frames = IsoTp.Segment(SimulatedEcu.ResponseId, answer);
        await _rx.Writer.WriteAsync(frames[0]).ConfigureAwait(false);
        _queuedConsecutive = frames.Skip(1).ToList();
        // After a "busy" the real answer comes on its own (always a single frame here).
        if (_ecu.TakeLater() is { } later) await _rx.Writer.WriteAsync(IsoTp.Segment(SimulatedEcu.ResponseId, later)[0]).ConfigureAwait(false);
    }
}
