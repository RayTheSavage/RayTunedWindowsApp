using System.IO;
using System.IO.Ports;
using System.Threading.Channels;
using RayTuned.Core;

namespace RayTuned.App.Hardware;

/// <summary>
/// Drives an OBDX Pro VX over its USB CDC serial port in native DVI binary mode and hands RayTuned raw CAN
/// frames, so the app's own ISO-TP runs on top unchanged. DVI pushes received frames with no ELM "&gt;"
/// prompt, which is what lifts logging from ~16 Hz (ELM) to ~25 Hz on the same adapter. The DVI framing,
/// init sequence, filters and resync live in <see cref="ObdxDvi"/> (and are unit-tested); this class is the
/// serial I/O, the handshake and the reader thread around them.
/// </summary>
public sealed class ObdxDviTransport : ICanTransport
{
    private readonly string _portName;
    private readonly int[] _acceptIds;

    private SerialPort? _port;
    private readonly Channel<CanFrame> _rx = Channel.CreateUnbounded<CanFrame>();
    // UDS 0x2A periodic frames (0x770–0x77F) on their own bounded queue: kept away from the diagnostic queue so
    // ISO-TP's ClearReceive never eats them, and bounded so a stalled consumer can't grow it without limit.
    private readonly Channel<CanFrame> _periodic = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    // A background 0x22 refresh, the 3E 80 keep-alive and the main thread can all write at once: one lock keeps
    // their bytes from interleaving on the wire.
    private readonly object _writeLock = new();
    private readonly ObdxDvi.Parser _parser = new();
    private Thread? _reader;
    private volatile bool _running;
    private volatile bool _sawFrame;
    private volatile string? _lost;   // why the cable stopped, once it has

    public ObdxDviTransport(string portName, int[]? acceptIds = null)
    {
        _portName = portName;
        _acceptIds = acceptIds ?? ObdxDvi.SubaruRxIds;
    }

    public string DisplayName => $"OBDX Pro VX ({_portName}, DVI)";
    public Action<string>? TrafficListener { get; set; }

    public async Task OpenAsync(int bitrate = 500_000, CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            // The VX is an STM32 CDC virtual COM port; it ignores the baud, so 115200 is nominal.
            _port = new SerialPort(_portName, 115200) { ReadTimeout = 100, WriteTimeout = 1000 };
            try { _port.Open(); }
            catch (UnauthorizedAccessException)
            {
                _port = null;
                throw new IOException($"{_portName} is already in use. Close the OBDX Pro app / FastECU (and any other adapter in RayTuned), then connect again — only one program can own the port.");
            }
            StartReader();

            try
            {
                // 1. ELM text mode -> DVI binary mode. ATE0 first so a freshly-powered VX (echo on, banner
                //    pending) doesn't swallow the switch. No ATWS/ATZ reset (it reboots the adapter, eats DXDP1).
                Diag("DVI: entering binary mode (ATE0 / ATAR / DXDP1)…");
                Thread.Sleep(150);
                WriteAscii("ATE0\r"); Thread.Sleep(90);
                WriteAscii("ATAR\r"); Thread.Sleep(50);
                WriteAscii("DXDP1\r"); Thread.Sleep(160);
                _sawFrame = false;
                SendDvi(ObdxDvi.CmdInfo, 0x01, 0x01); // firmware
                SendDvi(ObdxDvi.CmdInfo, 0x01, 0x02); // model
                if (!AwaitAnyFrame(1200))
                    throw new IOException("The OBDX Pro VX didn't answer in DVI mode (no binary reply to the firmware read).");
                Diag("DVI mode confirmed — the VX answered a binary request.");

                // 2. HS-CAN 500k, adapter's own ISO-TP/formatting OFF so it hands us raw frames. Networking last.
                SendDvi(ObdxDvi.CmdProto, 0x01, 0x02); Thread.Sleep(20);  // protocol = HS-CAN
                SendDvi(ObdxDvi.CmdConfig, 0x15, 0x06); Thread.Sleep(20); // bus speed 500 kbit
                SendDvi(ObdxDvi.CmdConfig, 0x0F, 0x00); Thread.Sleep(20); // no TX auto-formatting
                SendDvi(ObdxDvi.CmdConfig, 0x0B, 0x00); Thread.Sleep(20); // no RX auto-processing (raw frames)
                SendDvi(ObdxDvi.CmdConfig, 0x0E, 0x00); Thread.Sleep(20); // no padding
                SendDvi(ObdxDvi.CmdOpt, 0x01, 0x00); Thread.Sleep(20);    // no network write-response status
                // The VX passes no frames without an acceptance filter, so install one per response id we listen on.
                for (int i = 0; i < _acceptIds.Length; i++) { Write(ObdxDvi.FilterFrame(i, _acceptIds[i])); Thread.Sleep(20); }
                // Plus one masked filter for the whole 0x770–0x77F block, so UDS 0x2A periodic frames get through.
                Write(ObdxDvi.PeriodicFilterFrame(_acceptIds.Length)); Thread.Sleep(20);
                SendDvi(ObdxDvi.CmdProto, 0x02, 0x01); Thread.Sleep(20);  // enable networking (ON)
                ClearReceive();
            }
            catch
            {
                // Handshake failed — release the serial port and the reader so the NEXT attempt isn't blocked
                // by this one still holding it (that's what caused the "COM port denied" on retry).
                _running = false;
                _reader?.Join(300);
                _reader = null;
                try { _port?.Close(); _port?.Dispose(); } catch { /* already gone */ }
                _port = null;
                throw;
            }
        }, ct).ConfigureAwait(false);
    }

    public Task CloseAsync()
    {
        return Task.Run(() =>
        {
            try { SendDvi(ObdxDvi.CmdProto, 0x02, 0x00); } catch { /* disable networking */ }
            Thread.Sleep(20);
            // Switch back to ELM (31 02 06 00, where the 02 is the length) rather than a 0x25 reset — on the VX a reset re-enumerates the
            // USB CDC port and the next connection's writes fail.
            try { SendDvi(ObdxDvi.CmdProto, 0x06, 0x00); } catch { /* best effort */ }
            _running = false;
            _reader?.Join(300);
            _reader = null;
            try { _port?.Close(); } catch { }
            _port?.Dispose();
            _port = null;
            ClearReceive();
            ClearPeriodic();
        });
    }

    public Task SendAsync(CanFrame frame, CancellationToken ct = default)
    {
        if (_lost is { } why) throw new IOException(why);
        Write(ObdxDvi.SendCan(frame.Id, frame.Data));
        TrafficListener?.Invoke($"TX  {frame}");
        return Task.CompletedTask;
    }

    public async Task<CanFrame?> ReceiveAsync(long timeoutMs, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter((int)Math.Max(0, timeoutMs));
        try { return await _rx.Reader.ReadAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return _lost is { } why ? throw new IOException(why) : null; }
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

    // ---- internals -------------------------------------------------------------------

    private void Write(byte[] bytes)
    {
        lock (_writeLock)
        {
            var p = _port ?? throw new IOException("DVI adapter is not open");
            p.Write(bytes, 0, bytes.Length);
        }
    }

    private void WriteAscii(string text)
    {
        Write(System.Text.Encoding.ASCII.GetBytes(text));
        TrafficListener?.Invoke($"DVI>  {text.Trim()}");
    }

    private void SendDvi(int command, params byte[] data)
    {
        Write(ObdxDvi.Encode(command, data));
        TrafficListener?.Invoke($"DVI>  {command:X2} {CanBytes.ToHex(data)}");
    }

    private void Diag(string msg) => TrafficListener?.Invoke(msg);

    private bool AwaitAnyFrame(long timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (_sawFrame) return true;
            Thread.Sleep(10);
        }
        return _sawFrame;
    }

    /// <summary>Faults in a row, 20 ms apart, before the cable is given up on: about two seconds.</summary>
    private const int MaxFaults = 100;

    private void StartReader()
    {
        _running = true;
        _lost = null;
        _parser.Reset();
        _reader = new Thread(() =>
        {
            var buf = new byte[8192];
            int faults = 0;
            while (_running)
            {
                var p = _port;
                if (p == null) break;
                int n;
                try { n = p.Read(buf, 0, buf.Length); }
                catch (TimeoutException) { continue; }
                catch (Exception e)
                {
                    // One bad read must not end this: in the middle of a write it would look like the ECU had stopped answering.
                    if (!_running) break;
                    if (faults++ == 0) TrafficListener?.Invoke($"DVI read error: {e.Message}");
                    if (faults >= MaxFaults) { _lost = "the cable is unplugged or stopped working"; break; }
                    Thread.Sleep(20);
                    continue;
                }
                faults = 0;
                try
                {
                    foreach (var (cmd, data) in _parser.Feed(buf, n)) OnFrame(cmd, data);
                }
                catch (Exception e) { _parser.Reset(); TrafficListener?.Invoke($"Ignored garbled DVI data ({e.GetType().Name})"); }
            }
        })
        { IsBackground = true, Name = "obdx-dvi-reader" };
        _reader.Start();
    }

    private void OnFrame(int command, byte[] data)
    {
        _sawFrame = true;
        var can = ObdxDvi.RecvCan(command, data);
        if (can != null && CanIds.IsPeriodic(can.Id))
        {
            // 100 Hz × up to 5 ids: never logged frame-by-frame (it would flood the debug console).
            _periodic.Writer.TryWrite(can);
            return;
        }
        if (can != null)
        {
            bool accepted = Array.IndexOf(_acceptIds, can.Id) >= 0;
            TrafficListener?.Invoke($"RX  {can.Id:X3}  {CanBytes.ToHex(can.Data)}{(accepted ? "" : "  (not in log set — dropped)")}");
            if (accepted) _rx.Writer.TryWrite(can);
        }
        else
        {
            TrafficListener?.Invoke($"DVI<  {command:X2} {CanBytes.ToHex(data)}");
        }
    }
}
