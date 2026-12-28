using System.Text;

namespace RayTuned.Core;

/// <summary>Standard OBD-II (works on every car sold in the US since 1996, CAN since 2008).</summary>
public static class Obd2
{
    /// <summary>Number of data bytes each mode-01 PID returns. Needed to read several PIDs at once.</summary>
    public static readonly IReadOnlyDictionary<int, int> PidLengths = new Dictionary<int, int>
    {
        [0x00] = 4, [0x20] = 4, [0x40] = 4, [0x60] = 4, [0x80] = 4, [0xA0] = 4,
        [0x01] = 4, [0x04] = 1, [0x05] = 1, [0x06] = 1, [0x07] = 1, [0x0B] = 1, [0x0C] = 2,
        [0x0D] = 1, [0x0E] = 1, [0x0F] = 1, [0x10] = 2, [0x11] = 1, [0x1F] = 2,
        [0x23] = 2, [0x2F] = 1, [0x33] = 1, [0x34] = 4, [0x42] = 2, [0x44] = 2,
        [0x46] = 1, [0x49] = 1, [0x5C] = 1,
        [0x15] = 2, [0x31] = 2, [0x3C] = 2, [0x43] = 2, [0x45] = 1, [0x4C] = 1,
    };

    /// <summary>Ask the ECU which PIDs it supports.</summary>
    public static async Task<HashSet<int>> SupportedPidsAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var result = new HashSet<int>();
        int baseId = 0x00;
        while (baseId <= 0xA0)
        {
            byte[]? resp;
            try { resp = await ecu.RequestAsync(CanBytes.Of(0x01, baseId), ct: ct).ConfigureAwait(false); }
            catch { break; }
            if (resp.Length < 6 || resp.U(0) != 0x41 || resp.U(1) != baseId) break;
            for (int i = 0; i < 32; i++)
            {
                int b = resp.U(2 + i / 8);
                if ((b & (0x80 >> (i % 8))) != 0) result.Add(baseId + i + 1);
            }
            if (!result.Contains(baseId + 0x20)) break;
            baseId += 0x20;
        }
        return result;
    }

    /// <summary>Read up to 6 PIDs in one request. Returns raw data bytes per PID.</summary>
    public static async Task<Dictionary<int, byte[]>> ReadPidsAsync(EcuClient ecu, IReadOnlyList<int> pids, CancellationToken ct = default)
    {
        if (pids.Count is < 1 or > 6) throw new ArgumentException("1..6 PIDs");
        var req = new byte[1 + pids.Count];
        req[0] = 0x01;
        for (int i = 0; i < pids.Count; i++) req[1 + i] = (byte)pids[i];
        var resp = await ecu.RequestAsync(req, 500, ct: ct).ConfigureAwait(false);
        var outMap = new Dictionary<int, byte[]>();
        if (resp.Length == 0 || resp.U(0) != 0x41) return outMap;
        int j = 1;
        while (j < resp.Length)
        {
            int pid = resp.U(j);
            if (!PidLengths.TryGetValue(pid, out int len)) break;
            if (j + 1 + len > resp.Length) break;
            outMap[pid] = resp[(j + 1)..(j + 1 + len)];
            j += 1 + len;
        }
        return outMap;
    }

    /// <summary>Control module voltage (PID 0x42), in volts. Null if the ECU doesn't answer it.</summary>
    public static async Task<double?> ReadVoltageAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var map = await ReadPidsAsync(ecu, new[] { 0x42 }, ct).ConfigureAwait(false);
        if (!map.TryGetValue(0x42, out var data) || data.Length < 2) return null;
        return (data.U(0) * 256 + data.U(1)) / 1000.0;
    }

    public static async Task<string?> ReadVinAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var resp = await ecu.RequestAsync(CanBytes.Of(0x09, 0x02), 1000, ct: ct).ConfigureAwait(false);
        if (resp.Length < 4 || resp.U(0) != 0x49) return null;
        var text = new string(Encoding.ASCII.GetString(resp, 3, resp.Length - 3).Where(char.IsLetterOrDigit).ToArray());
        if (IsFiller(text)) return null;
        return text.Length <= 17 ? text : text[^17..];
    }

    /// <summary>
    /// True for the same character all the way through, or nothing at all. Some ECUs answer with a VIN of zeros, which is no VIN:
    /// taken as one, it would be every such car's.
    /// </summary>
    public static bool IsFiller(string text) => text.All(c => c == text[0]);

    /// <summary>Calibration ID (Mode 09 PID 04), e.g. "LF9G002T". Some ECUs answer this even when SSM's own CalID read doesn't.</summary>
    public static async Task<string?> ReadCalIdAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var resp = await ecu.RequestAsync(CanBytes.Of(0x09, 0x04), 1000, ct: ct).ConfigureAwait(false);
        if (resp.Length < 4 || resp.U(0) != 0x49 || resp.U(1) != 0x04) return null;
        var s = Encoding.ASCII.GetString(resp, 3, resp.Length - 3).Trim('\u0000', ' ');
        return IsFiller(s) ? null : s;
    }
}
