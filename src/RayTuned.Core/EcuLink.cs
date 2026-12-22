namespace RayTuned.Core;

/// <summary>
/// A request/response connection to the ECU. A <see cref="CanLink"/> wraps any raw-CAN cable (J2534 /
/// Tactrix, CANable, simulator) and does the ISO-TP work itself, so it can be trusted for ROM reads and,
/// later, writes. Bluetooth ELM327-style links (not built on the desktop) would be logging-only.
/// </summary>
public interface IEcuLink
{
    string DisplayName { get; }

    /// <summary>A cable, not Bluetooth. Writing a tune is only ever allowed on a wired link.</summary>
    bool Wired { get; }

    /// <summary>May this link read the ROM? A read is non-destructive, so it's allowed on any reliable link.</summary>
    bool CanReadRom => Wired;

    /// <summary>False = never allow writing a tune over this connection.</summary>
    bool CanWriteTunes { get; }

    Action<string>? TrafficListener { get; set; }

    Task OpenAsync(CancellationToken ct = default);
    Task CloseAsync();

    /// <summary>Send <paramref name="payload"/> to <paramref name="txId"/> and return the full answer from <paramref name="rxId"/>.</summary>
    Task<byte[]> RequestAsync(int txId, int rxId, byte[] payload, long timeoutMs, CancellationToken ct = default);

    /// <summary>Wait for a follow-up answer after "response pending" (no new request sent).</summary>
    Task<byte[]> ReceiveAsync(int txId, int rxId, long timeoutMs, CancellationToken ct = default);

    /// <summary>Send a short message and expect no answer (the TesterPresent keep-alive during a long erase).</summary>
    Task SendUnacknowledgedAsync(int txId, int rxId, byte[] payload, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>Any raw-CAN adapter, with ISO-TP done by RayTuned.</summary>
public sealed class CanLink : IEcuLink
{
    public ICanTransport Transport { get; }
    private readonly IsoTp _isoTp;

    public CanLink(ICanTransport transport, bool wired = true)
    {
        Transport = transport;
        Wired = wired;
        _isoTp = new IsoTp(transport);
    }

    public bool Wired { get; }
    public bool CanWriteTunes => Wired;
    public string DisplayName => Transport.DisplayName;

    public Action<string>? TrafficListener
    {
        get => Transport.TrafficListener;
        set => Transport.TrafficListener = value;
    }

    public Task OpenAsync(CancellationToken ct = default) => Transport.OpenAsync(500_000, ct);
    public Task CloseAsync() => Transport.CloseAsync();

    public Task<byte[]> RequestAsync(int txId, int rxId, byte[] payload, long timeoutMs, CancellationToken ct = default) =>
        CableAsync(() => _isoTp.RequestAsync(txId, rxId, payload, timeoutMs, ct), ct);

    public Task<byte[]> ReceiveAsync(int txId, int rxId, long timeoutMs, CancellationToken ct = default) =>
        CableAsync(() => _isoTp.ReceiveAsync(txId, rxId, timeoutMs, ct), ct);

    private const int CableFaultWaitMs = 100;

    /// <summary>
    /// Turns a cable's own faults into <see cref="CableException"/>, so a step that is tried again when the ECU doesn't answer
    /// is tried again after a cable hiccup too. A write that has started must not stop for one failed USB transfer. It waits
    /// a moment first: a dead cable fails at once, and would use up every try before it had a chance to come back.
    /// </summary>
    private static async Task<byte[]> CableAsync(Func<Task<byte[]>> work, CancellationToken ct)
    {
        try { return await work().ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        // Windows reports a USB port that vanished in any of these ways, a cancelled operation included.
        catch (Exception e) when (e is System.IO.IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            await Task.Delay(CableFaultWaitMs, CancellationToken.None).ConfigureAwait(false);
            throw new CableException(e);
        }
    }

    /// <summary>Single-frame messages only (a keep-alive is 3 bytes): one CAN frame, no flow control, no waiting.</summary>
    public Task SendUnacknowledgedAsync(int txId, int rxId, byte[] payload, CancellationToken ct = default)
    {
        if (payload.Length > 7) throw new ArgumentException("Only single-frame messages can be sent without an answer");
        return _isoTp.SendAsync(txId, rxId, payload, 1000, ct);
    }
}
