using System.IO;
using System.Threading.Channels;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App.Hardware;

/// <summary>One installed J2534 driver, from the registry (name + DLL path).</summary>
public sealed record J2534Device(string Name, string DllPath);

/// <summary>Finds the J2534 pass-through drivers Windows has registered (Tactrix OpenPort 2.0, others).</summary>
public static class J2534Registry
{
    /// <summary>Every installed J2534 driver. Reads the 32-bit view, where the OpenPort driver registers itself.</summary>
    public static List<J2534Device> Installed()
    {
        var found = new List<J2534Device>();
        // Only 04.04, in the 32-bit (WOW6432) view. A 05.00 driver's functions take different arguments, so calling one
        // the 04.04 way would crash.
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\PassThruSupport.04.04");
            foreach (var sub in root?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var k = root!.OpenSubKey(sub);
                var name = k?.GetValue("Name") as string ?? sub;
                var dll = k?.GetValue("FunctionLibrary") as string;
                if (!string.IsNullOrEmpty(dll) && found.All(d => !string.Equals(d.DllPath, dll, StringComparison.OrdinalIgnoreCase)))
                    found.Add(new J2534Device(name, dll));
            }
        }
        catch { /* registry not readable: just means none found here */ }
        return found;
    }
}

/// <summary>
/// A raw-CAN transport over a J2534 driver — the Tactrix OpenPort 2.0 path on Windows. RayTuned does ISO-TP
/// itself on top of the raw CAN channel, so the same protocol code runs here as on every other cable.
/// </summary>
public sealed class J2534Transport : ICanTransport
{
    private readonly J2534Device _device;
    private J2534Native? _api;
    private uint _deviceId;
    private uint _channelId;
    private readonly Channel<CanFrame> _frames = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest });   // the longest answer is 586 frames
    // UDS 0x2A periodic frames (0x770–0x77F) kept apart from the diagnostic replies — see ICanTransport.SupportsPeriodic.
    private readonly Channel<CanFrame> _periodic = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly object _writeLock = new();
    private Thread? _reader;
    private volatile bool _running;
    private volatile string? _lost;   // why the cable stopped, once it has

    public J2534Transport(J2534Device device)
    {
        _device = device;
        DisplayName = $"{device.Name} (J2534)";
    }

    public string DisplayName { get; }
    public Action<string>? TrafficListener { get; set; }

    public Task OpenAsync(int bitrate = 500_000, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var api = new J2534Native(_device.DllPath);
            _deviceId = api.Open();
            _channelId = api.Connect(_deviceId, J2534Native.CAN, 0, (uint)bitrate);
            api.StartPassAllFilter(_channelId);
            _api = api;
            _lost = null;
            TrafficListener?.Invoke($"J2534 opened: {_device.Name} @ {bitrate} bps");
            StartReader();
        }, ct);
    }

    public Task CloseAsync()
    {
        _running = false;
        _reader?.Join(400);
        _reader = null;
        var api = _api;
        if (api != null)
        {
            try { api.Disconnect(_channelId); } catch { }
            try { api.Close(_deviceId); } catch { }
            api.Dispose();
        }
        _api = null;
        ClearReceive();
        ClearPeriodic();
        return Task.CompletedTask;
    }

    public Task SendAsync(CanFrame frame, CancellationToken ct = default)
    {
        var api = _api ?? throw new IOException("J2534 device is not open");
        if (_lost is { } why) throw new IOException(why);
        lock (_writeLock) api.WriteFrame(_channelId, frame.Id, frame.Data);
        TrafficListener?.Invoke($"TX  {frame}");
        return Task.CompletedTask;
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

    public void ClearPeriodic() { while (_periodic.Reader.TryRead(out _)) { } }

    public async Task<CanFrame?> ReceiveAsync(long timeoutMs, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter((int)Math.Max(0, timeoutMs));
        try { return await _frames.Reader.ReadAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return _lost is { } why ? throw new IOException(why) : null; }
    }

    public void ClearReceive() { while (_frames.Reader.TryRead(out _)) { } }

    /// <summary>"Unplugged" answers in a row, 20 ms apart, before the cable is given up on: about a second.</summary>
    private const int MaxGone = 50;

    private void StartReader()
    {
        _running = true;
        _reader = new Thread(() =>
        {
            // One bad read must not end this: in the middle of a write it would look like the ECU had stopped answering.
            // Drivers differ in what they report on a quiet bus, so only "unplugged", said over and over, counts as gone.
            int faults = 0, gone = 0;
            while (_running && _api is { } api)
            {
                J2534Read got;
                int id = 0, status = -1;
                byte[] data = Array.Empty<byte>();
                try { got = api.ReadFrame(_channelId, 50, out id, out data, out status); }
                catch (Exception e) { TrafficListener?.Invoke($"J2534 read error: {e.Message}"); got = J2534Read.Fault; }
                if (got is J2534Read.Fault or J2534Read.Gone)
                {
                    if (!_running) break;
                    if (faults++ == 0) TrafficListener?.Invoke($"J2534 read error: {J2534Status.Name(status)}");
                    gone = got == J2534Read.Gone ? gone + 1 : 0;
                    if (gone >= MaxGone) { _lost = $"the cable stopped working: {J2534Status.Name(status)}"; break; }
                    Thread.Sleep(20);
                    continue;
                }
                faults = gone = 0;
                // The filter lets the whole bus through; only diagnostic answers matter here.
                if (got != J2534Read.Frame || !CanIds.IsDiagnostic(id)) continue;
                var frame = new CanFrame(id, data);
                if (CanIds.IsPeriodic(id)) { _periodic.Writer.TryWrite(frame); continue; } // not logged: 100 Hz
                TrafficListener?.Invoke($"RX  {frame}");
                _frames.Writer.TryWrite(frame);
            }
        }) { IsBackground = true, Name = "j2534-reader" };
        _reader.Start();
    }
}
