namespace RayTuned.Core;

/// <summary>One raw CAN bus frame: an 11-bit id (e.g. 0x7E0) and up to 8 data bytes.</summary>
public sealed class CanFrame
{
    public int Id { get; }
    public byte[] Data { get; }

    public CanFrame(int id, byte[] data)
    {
        Id = id;
        Data = data;
    }

    public override string ToString() => $"{Id:X3}  {CanBytes.ToHex(Data)}";
}

/// <summary>Byte helpers for the CAN/UDS/SSM layer (kept apart from <see cref="Bytes"/>, which is ROM-focused).</summary>
public static class CanBytes
{
    /// <summary>Read byte [i] as an unsigned value 0..255.</summary>
    public static int U(this byte[] b, int i) => b[i] & 0xFF;

    public static string ToHex(byte[] b, string separator = " ") =>
        string.Join(separator, b.Select(x => (x & 0xFF).ToString("X2")));

    public static byte[] Of(params int[] v)
    {
        var b = new byte[v.Length];
        for (int i = 0; i < v.Length; i++) b[i] = (byte)v[i];
        return b;
    }
}

/// <summary>
/// Anything that can put CAN frames on the car's bus and read them back. Every cable type (J2534 /
/// Tactrix OpenPort 2.0, CANable over SLCAN, the test simulator) implements this, so the rest of the app
/// never cares which cable is plugged in.
/// </summary>
public interface ICanTransport
{
    string DisplayName { get; }

    /// <summary>When set, every frame/command is reported here for the debug console.</summary>
    Action<string>? TrafficListener { get; set; }

    Task OpenAsync(int bitrate = 500_000, CancellationToken ct = default);
    Task CloseAsync();
    Task SendAsync(CanFrame frame, CancellationToken ct = default);

    /// <summary>Next received frame, or null if nothing arrives within <paramref name="timeoutMs"/>.</summary>
    Task<CanFrame?> ReceiveAsync(long timeoutMs, CancellationToken ct = default);

    /// <summary>Throw away anything waiting in the receive buffer.</summary>
    void ClearReceive();

    /// <summary>
    /// True when this cable hands UDS 0x2A periodic frames (CAN ids 0x770–0x77F) to their own queue, apart from
    /// the diagnostic replies. They must be kept apart: an ISO-TP request clears the diagnostic queue and skips
    /// frames with other ids, so a 0x22 poll running alongside would otherwise swallow the 100 Hz stream.
    /// </summary>
    bool SupportsPeriodic => false;

    /// <summary>Next periodic (0x770–0x77F) frame, or null if none arrives within <paramref name="timeoutMs"/>.</summary>
    Task<CanFrame?> ReceivePeriodicAsync(long timeoutMs, CancellationToken ct = default) => Task.FromResult<CanFrame?>(null);

    /// <summary>Throw away any periodic frames waiting.</summary>
    void ClearPeriodic() { }
}

/// <summary>CAN id helpers shared by every transport.</summary>
public static class CanIds
{
    /// <summary>Subaru UDS 0x2A periodic frames: PDID F200 on 0x771 … F204 on 0x775 (the whole 0x770–0x77F block).</summary>
    public static bool IsPeriodic(int id) => (id & 0x7F0) == 0x770;

    /// <summary>Everything RayTuned asks for or listens to is in 0x700–0x7FF. The rest of the bus is the car talking to itself.</summary>
    public static bool IsDiagnostic(int id) => id is >= 0x700 and <= 0x7FF;
}
