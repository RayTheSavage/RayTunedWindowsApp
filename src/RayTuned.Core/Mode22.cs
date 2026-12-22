namespace RayTuned.Core;

/// <summary>
/// UDS ReadDataByIdentifier (0x22): <c>22 &lt;did&gt; [&lt;did&gt; …]</c> answered <c>62 &lt;did&gt; &lt;data&gt; …</c>
/// in request order. No session change, no unlock. On the FA20DIT this rides the usual engine IDs
/// (0x7E0/0x7E8); the 2022+ RH850 answers only on its own physical IDs (0x7A2/0x7AA) — a later addition.
/// </summary>
public static class Mode22
{
    public static byte[] Request(IReadOnlyList<int> dids)
    {
        var req = new byte[1 + dids.Count * 2];
        req[0] = 0x22;
        for (int i = 0; i < dids.Count; i++) { req[1 + i * 2] = (byte)(dids[i] >> 8); req[2 + i * 2] = (byte)dids[i]; }
        return req;
    }

    /// <summary>Splits a reply by the known lengths (<paramref name="wanted"/> = did → length). Null if it doesn't match exactly.</summary>
    public static Dictionary<int, byte[]>? Parse(byte[] reply, IReadOnlyList<(int Did, int Len)> wanted)
    {
        if (reply.Length == 0 || reply.U(0) != 0x62) return null;
        var outMap = new Dictionary<int, byte[]>();
        int pos = 1;
        foreach (var (did, len) in wanted)
        {
            if (pos + 2 + len > reply.Length) return null;
            if (reply.U(pos) != ((did >> 8) & 0xFF) || reply.U(pos + 1) != (did & 0xFF)) return null;
            outMap[did] = reply[(pos + 2)..(pos + 2 + len)];
            pos += 2 + len;
        }
        return pos == reply.Length ? outMap : null;
    }
}

/// <summary>
/// Reads Subaru mode-22 values over a single ECU channel, several identifiers per request, falling back
/// to one at a time if the ECU refuses a group. Read-only. (The RH850's separate 0x7A2 route and its
/// multi-route discovery are a later addition for 2022+ cars.)
/// </summary>
public sealed class Mode22Reader
{
    private readonly EcuClient _ecu;
    private int _perRequest;

    public Mode22Reader(EcuClient ecu, int perRequest = 8) { _ecu = ecu; _perRequest = Math.Max(1, perRequest); }

    public async Task<Dictionary<int, byte[]>> ReadAsync(IReadOnlyList<(int Did, int Len)> wanted, CancellationToken ct = default)
    {
        var outMap = new Dictionary<int, byte[]>();
        if (wanted.Count == 0) return outMap;
        for (int i = 0; i < wanted.Count; i += _perRequest)
        {
            var group = wanted.Skip(i).Take(_perRequest).ToList();
            var got = await ReadGroupAsync(group, ct).ConfigureAwait(false);
            if (got == null && group.Count > 1)
            {
                _perRequest = 1; // this ECU wants one identifier per request
                foreach (var one in group)
                {
                    var g = await ReadGroupAsync(new List<(int, int)> { one }, ct).ConfigureAwait(false);
                    if (g != null) foreach (var kv in g) outMap[kv.Key] = kv.Value;
                }
            }
            else if (got != null) foreach (var kv in got) outMap[kv.Key] = kv.Value;
        }
        return outMap;
    }

    private async Task<Dictionary<int, byte[]>?> ReadGroupAsync(IReadOnlyList<(int Did, int Len)> group, CancellationToken ct)
    {
        try
        {
            var resp = await _ecu.RequestAsync(Mode22.Request(group.Select(g => g.Did).ToList()), 500, ct: ct).ConfigureAwait(false);
            return Mode22.Parse(resp, group);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}
