using System.IO;
using System.Threading.Channels;

namespace RayTuned.Core;

/// <summary>
/// A pretend cable with a pretend WRX ECU on the other end. Lets the whole connect + ROM-backup flow run
/// and be tested without a car or a cable. Does ISO-TP framing the same way a real bus does.
/// </summary>
public sealed class SimulatedTransport : ICanTransport
{
    private readonly SimulatedEcu _ecu;
    private readonly Channel<CanFrame> _rx = Channel.CreateUnbounded<CanFrame>();
    private List<CanFrame> _queuedConsecutive = new();
    private bool _isOpen;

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
        return Task.CompletedTask;
    }

    public Task CloseAsync()
    {
        _isOpen = false;
        ClearReceive();
        return Task.CompletedTask;
    }

    public void ClearReceive()
    {
        while (_rx.Reader.TryRead(out _)) { /* drain */ }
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
        if (frame.Id != SimulatedEcu.RequestId || frame.Data.Length == 0) return;

        int pci = frame.Data.U(0) & 0xF0;
        // Bulk flows skip the per-frame delay so a full-ROM read (0xA0) or write (0xB6, a multi-frame
        // request) doesn't take minutes in the tests.
        if (pci == 0x00) _romReading = frame.Data.Length > 1 && frame.Data.U(1) == 0xA0;
        else if (pci == 0x10) _romReading = frame.Data.Length > 2 && frame.Data.U(2) is 0xB6 or 0x23;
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
        var frames = IsoTp.Segment(SimulatedEcu.ResponseId, _ecu.Handle(request));
        await _rx.Writer.WriteAsync(frames[0]).ConfigureAwait(false);
        _queuedConsecutive = frames.Skip(1).ToList();
    }
}
