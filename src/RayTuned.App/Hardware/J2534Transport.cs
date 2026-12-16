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
        // 04.04 is the common revision; 05.00 exists too. Check both, in the 32-bit (WOW6432) view.
        foreach (var rev in new[] { "PassThruSupport.04.04", "PassThruSupport.05.00" })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32)
                    .OpenSubKey($"SOFTWARE\\{rev}");
                if (root == null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(sub);
                    var name = k?.GetValue("Name") as string ?? sub;
                    var dll = k?.GetValue("FunctionLibrary") as string;
                    if (!string.IsNullOrEmpty(dll) && found.All(d => !string.Equals(d.DllPath, dll, StringComparison.OrdinalIgnoreCase)))
                        found.Add(new J2534Device(name, dll));
                }
            }
            catch { /* registry not readable: just means none found here */ }
        }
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
    private readonly Channel<CanFrame> _frames = Channel.CreateUnbounded<CanFrame>();
    // UDS 0x2A periodic frames (0x770–0x77F) kept apart from the diagnostic replies — see ICanTransport.SupportsPeriodic.
    private readonly Channel<CanFrame> _periodic = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly object _writeLock = new();
    private Thread? _reader;
    private volatile bool _running;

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
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    public void ClearReceive() { while (_frames.Reader.TryRead(out _)) { } }

    private void StartReader()
    {
        _running = true;
        _reader = new Thread(() =>
        {
            while (_running)
            {
                var api = _api;
                if (api == null) break;
                try
                {
                    var f = api.ReadFrame(_channelId, 50);
                    if (f != null)
                    {
                        var frame = new CanFrame(f.Value.Id, f.Value.Data);
                        if (CanIds.IsPeriodic(frame.Id)) { _periodic.Writer.TryWrite(frame); continue; } // not logged: 100 Hz
                        TrafficListener?.Invoke($"RX  {frame}");
                        _frames.Writer.TryWrite(frame);
                    }
                }
                catch (Exception e) { if (_running) TrafficListener?.Invoke($"J2534 read error: {e.Message}"); break; }
            }
        }) { IsBackground = true, Name = "j2534-reader" };
        _reader.Start();
    }
}
