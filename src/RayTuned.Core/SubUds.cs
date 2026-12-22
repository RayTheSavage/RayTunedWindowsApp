namespace RayTuned.Core;

/// <summary>A SUBUDS step the ECU refused. <see cref="Nrc"/> is the UDS negative response code (0x31 = address out of range).</summary>
public sealed class SubUdsException : Exception
{
    public int? Nrc { get; }
    public SubUdsException(string message, int? nrc = null) : base(message) => Nrc = nrc;
}

/// <summary>One RAM range for a dynamic identifier: full 32-bit <see cref="Address"/>, <see cref="Length"/> bytes.</summary>
public readonly record struct RamRange(long Address, int Length);

/// <summary>
/// How the wanted RAM bytes are spread over dynamic identifiers F300, F301… and where each byte lands in
/// the read reply. Built by <see cref="SubUds.Plan"/>.
/// </summary>
public sealed class SubUdsPlan
{
    public IReadOnlyList<int> Dids { get; }
    public IReadOnlyList<IReadOnlyList<RamRange>> Ranges { get; }
    private readonly Dictionary<string, int[]> _byteOffsets;
    /// <summary>Keys whose bytes are in each identifier, to name them if the ECU refuses that identifier.</summary>
    public IReadOnlyList<IReadOnlyList<string>> KeysByDid { get; }
    /// <summary>Expected length of the whole read reply, 0x62 included.</summary>
    public int ReplyLength { get; }

    internal SubUdsPlan(IReadOnlyList<int> dids, IReadOnlyList<IReadOnlyList<RamRange>> ranges,
        Dictionary<string, int[]> byteOffsets, IReadOnlyList<IReadOnlyList<string>> keysByDid, int replyLength)
    {
        Dids = dids; Ranges = ranges; _byteOffsets = byteOffsets; KeysByDid = keysByDid; ReplyLength = replyLength;
    }

    public byte[]? BytesOf(string key, byte[] reply) =>
        _byteOffsets.TryGetValue(key, out var offs) ? offs.Select(o => reply[o]).ToArray() : null;
}

/// <summary>
/// SUBUDS: Subaru RAM logging over plain UDS (ISO 14229) on CAN, from Jengacat's overview and the
/// RomRaider subuds branch. Read-only, no security access, nothing is written to the ECU:
/// <code>
///   22 F182                         ECU ID (same 5 bytes as the SSM ROM ID)
///   10 03                           extended session (needed before 0x2C)
///   2C 03                           clear dynamic identifiers (always before defining)
///   2C 02 F3xx 14 {addr4 len1}...   define F300… by RAM address
///   22 F300 F301 ...                read them all, every sample
/// </code>
/// If the ECU drops the session (quiet for ~3 s on the FA20DIT) it clears the definitions and a read
/// answers 7F 22 31: open the session again, clear, redefine, read. NOT yet tried on a real car.
/// </summary>
public static class SubUds
{
    public const int FirstDid = 0xF300;
    public const int MaxDids = 20;
    public const int MaxRangesPerDid = 10;
    public const int MaxBytesPerDid = 0x3FE;
    public const int MaxRangeBytes = 100;
    public const int MaxReplyBytes = 0xFFF;
    /// <summary>Unused bytes bridged to keep two needs in one range (cheaper than a new range).</summary>
    public const int MaxGap = 2;

    /// <summary>One value to log: <see cref="Key"/> names it, <see cref="Length"/> bytes from <see cref="Address"/>.</summary>
    public readonly record struct Need(string Key, long Address, int Length);

    /// <summary>
    /// Packs <paramref name="needs"/> into ranges and identifiers within the ECU's limits. Throws if they
    /// don't fit (too many values for one read), so the caller can log fewer.
    /// </summary>
    public static SubUdsPlan Plan(IReadOnlyList<Need> needs, int maxDids = MaxDids)
    {
        if (needs.Count == 0) throw new ArgumentException("Nothing to log", nameof(needs));
        SubUdsException? last = null;
        // Bridge small gaps first; if that needs more identifiers than allowed (e.g. an adapter that
        // keeps reads to one frame), bridge bigger gaps: fewer, longer ranges, a few unused bytes read.
        foreach (var gap in new[] { MaxGap, 8, 32, MaxRangeBytes })
        {
            try { return PlanWithGap(needs, gap, Math.Clamp(maxDids, 1, MaxDids)); }
            catch (SubUdsException e) { last = e; }
        }
        throw last!;
    }

    private static SubUdsPlan PlanWithGap(IReadOnlyList<Need> needs, int maxGap, int maxDids)
    {
        var wanted = new SortedSet<long>();
        foreach (var n in needs)
        {
            if (n.Length is < 1 or > MaxRangeBytes) throw new ArgumentException($"{n.Key}: length {n.Length} not supported");
            for (int i = 0; i < n.Length; i++) wanted.Add(n.Address + i);
        }

        // Merge the wanted bytes into ranges: bridge gaps of up to maxGap, cap each range's length.
        var ranges = new List<RamRange>();
        long start = wanted.Min, end = start;
        foreach (var b in wanted.Skip(1))
        {
            if (b - end - 1 <= maxGap && b - start + 1 <= MaxRangeBytes) end = b;
            else { ranges.Add(new RamRange(start, (int)(end - start + 1))); start = b; end = b; }
        }
        ranges.Add(new RamRange(start, (int)(end - start + 1)));

        // Fill F300, F301… in order.
        var perDid = new List<List<RamRange>>();
        foreach (var r in ranges)
        {
            var cur = perDid.Count > 0 ? perDid[^1] : null;
            if (cur == null || cur.Count >= MaxRangesPerDid || cur.Sum(x => x.Length) + r.Length > MaxBytesPerDid)
                perDid.Add(new List<RamRange> { r });
            else cur.Add(r);
        }
        if (perDid.Count > maxDids)
            throw new SubUdsException($"Too many values for one read ({perDid.Count} identifiers needed, {maxDids} allowed on this connection). Log fewer.");

        // Lay out the reply: 0x62, then per identifier its 2-byte echo and its data.
        var offsetOfAddress = new Dictionary<long, int>();
        int pos = 1;
        var dids = Enumerable.Range(0, perDid.Count).Select(i => FirstDid + i).ToList();
        foreach (var rs in perDid)
        {
            pos += 2;
            foreach (var r in rs) { for (int i = 0; i < r.Length; i++) offsetOfAddress[r.Address + i] = pos + i; pos += r.Length; }
        }
        if (pos > MaxReplyBytes)
            throw new SubUdsException($"Too many values for one read ({pos} reply bytes, the ECU allows {MaxReplyBytes}). Log fewer.");

        var byteOffsets = needs.ToDictionary(n => n.Key, n => Enumerable.Range(0, n.Length).Select(i => offsetOfAddress[n.Address + i]).ToArray());
        var keysByDid = perDid.Select(rs =>
            (IReadOnlyList<string>)needs.Where(n => rs.Any(r => n.Address < r.Address + r.Length && r.Address < n.Address + n.Length)).Select(n => n.Key).ToList()).ToList();
        return new SubUdsPlan(dids, perDid.Select(r => (IReadOnlyList<RamRange>)r).ToList(), byteOffsets, keysByDid, pos);
    }

    /// <summary>
    /// What the ECU said when asked for its ID with 22 F182. <see cref="EcuId"/> is the 5-byte id as hex when
    /// it answered, else null and <see cref="RawResponse"/> / <see cref="Nrc"/> hold what came back, for diagnosis.
    /// <see cref="UsedExtendedSession"/> is true when it took an extended session (10 03) to get the answer.
    /// </summary>
    public readonly record struct SubUdsIdentity(string? EcuId, byte[] RawResponse, int? Nrc, bool UsedExtendedSession)
    {
        public bool Ok => EcuId != null;
    }

    /// <summary>The ECU's 5-byte ID from 22 F182 as hex (e.g. "A629A07407"), or null if it doesn't answer.</summary>
    public static async Task<string?> IdentifyAsync(EcuClient ecu, CancellationToken ct = default) =>
        (await IdentifyDetailedAsync(ecu, ct).ConfigureAwait(false)).EcuId;

    /// <summary>
    /// Identify with retries. The id read (22 F182) answers in two CAN frames, and that first multi-frame read
    /// right after connect can miss on a cold bus — on the FA20DIT the SSM init times out first, so nothing has
    /// warmed the bus. A single miss would wrongly force logging onto the slow OBD/SSM path for the whole
    /// session, so this retries the default+extended-session identify a few times (with a short settle between)
    /// before conceding. Returns the 5-byte ECU id as hex, or null only if the car never answers across all
    /// <paramref name="attempts"/>. Read-only; safe to call repeatedly.
    /// </summary>
    public static async Task<string?> IdentifyWithRetryAsync(EcuClient ecu, int attempts = 3, CancellationToken ct = default)
    {
        for (int i = 0; ; i++)
        {
            var id = (await IdentifyDetailedAsync(ecu, ct).ConfigureAwait(false)).EcuId;
            if (id != null || i + 1 >= attempts) return id;
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Asks for the ECU id with 22 F182 in the default session and, if that is refused or unanswered, opens an
    /// extended session (10 03) and asks again — some ECUs only answer identifiers there. Returns the id when it
    /// gets one, and either way the raw reply, so a caller can show exactly what the car did. Read-only.
    /// </summary>
    public static async Task<SubUdsIdentity> IdentifyDetailedAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var first = await ReadIdAsync(ecu, ct).ConfigureAwait(false);
        if (first.EcuId != null) return first;

        // Default session didn't give it: try once more inside an extended session before giving up.
        try { await StartSessionAsync(ecu, ct).ConfigureAwait(false); }
        catch { return first; } // couldn't even open the session — report the default-session result
        var second = await ReadIdAsync(ecu, ct).ConfigureAwait(false);
        return second with { UsedExtendedSession = true };
    }

    /// <summary>
    /// One quick 22 F182 in the default session (no retries, no extended session) — the fast-connect probe: a
    /// 2015–2021 WRX answers in ~20 ms, where SSM init on a 2019+ ECU just times out. Null if it doesn't answer.
    /// </summary>
    public static async Task<string?> QuickIdAsync(EcuClient ecu, long timeoutMs = 500, CancellationToken ct = default) =>
        (await ReadIdAsync(ecu, ct, timeoutMs).ConfigureAwait(false)).EcuId;

    private static async Task<SubUdsIdentity> ReadIdAsync(EcuClient ecu, CancellationToken ct, long timeoutMs = 1000)
    {
        byte[] resp;
        try { resp = await ecu.RequestAsync(new byte[] { 0x22, 0xF1, 0x82 }, timeoutMs, ct: ct).ConfigureAwait(false); }
        catch { return new SubUdsIdentity(null, Array.Empty<byte>(), null, false); }
        if (resp.Length >= 8 && resp.U(0) == 0x62 && resp.U(1) == 0xF1 && resp.U(2) == 0x82)
            return new SubUdsIdentity(CanBytes.ToHex(resp[3..8], ""), resp, null, false);
        int? nrc = resp.Length >= 3 && resp.U(0) == 0x7F ? resp.U(2) : null;
        return new SubUdsIdentity(null, resp, nrc, false);
    }

    public static Task StartSessionAsync(EcuClient ecu, CancellationToken ct = default) =>
        ExpectAsync(ecu, new byte[] { 0x10, 0x03 }, 0x50, "opening the diagnostic session", ct);

    public static Task ClearAsync(EcuClient ecu, CancellationToken ct = default) =>
        ExpectAsync(ecu, new byte[] { 0x2C, 0x03 }, 0x6C, "clearing the logging identifiers", ct);

    /// <summary>2C 02 &lt;did&gt; 14 {addr4 len1}… Addresses are always sent big-endian, 4 bytes.</summary>
    public static byte[] DefineRequest(int did, IReadOnlyList<RamRange> ranges)
    {
        var outBytes = new List<byte> { 0x2C, 0x02, (byte)(did >> 8), (byte)did, 0x14 };
        foreach (var r in ranges)
        {
            outBytes.Add((byte)(r.Address >> 24)); outBytes.Add((byte)(r.Address >> 16));
            outBytes.Add((byte)(r.Address >> 8)); outBytes.Add((byte)r.Address); outBytes.Add((byte)r.Length);
        }
        return outBytes.ToArray();
    }

    public static async Task DefineAsync(EcuClient ecu, int did, IReadOnlyList<RamRange> ranges, IReadOnlyList<string> names, CancellationToken ct = default)
    {
        var resp = await ecu.RequestAsync(DefineRequest(did, ranges), 1000, ct: ct).ConfigureAwait(false);
        if (resp.Length >= 3 && resp.U(0) == 0x7F)
        {
            int nrc = resp.U(2);
            string why = nrc switch
            {
                0x31 => "an address is outside the RAM this ECU lets you log",
                0x33 => "an address is in flash, which can't be logged without unlocking",
                0x22 => "the ECU wasn't ready (identifier already defined)",
                _ => $"NRC 0x{nrc:X2}",
            };
            throw new SubUdsException($"The ECU refused to log {string.Join(", ", names)}: {why}.", nrc);
        }
        if (resp.Length < 4 || resp.U(0) != 0x6C || resp.U(1) != 0x02 || resp.U(2) != ((did >> 8) & 0xFF) || resp.U(3) != (did & 0xFF))
            throw new SubUdsException($"Unexpected answer defining {did:X4}: {CanBytes.ToHex(resp)}");
    }

    public static byte[] ReadRequest(IReadOnlyList<int> dids)
    {
        var req = new byte[1 + dids.Count * 2];
        req[0] = 0x22;
        for (int i = 0; i < dids.Count; i++) { req[1 + i * 2] = (byte)(dids[i] >> 8); req[2 + i * 2] = (byte)dids[i]; }
        return req;
    }

    /// <summary>Checks a read reply against <paramref name="plan"/>: 0x62, each identifier echoed in order, right length.</summary>
    public static bool ReplyMatches(byte[] reply, SubUdsPlan plan)
    {
        if (reply.Length != plan.ReplyLength || reply.U(0) != 0x62) return false;
        int pos = 1;
        for (int i = 0; i < plan.Dids.Count; i++)
        {
            int did = plan.Dids[i];
            if (reply.U(pos) != ((did >> 8) & 0xFF) || reply.U(pos + 1) != (did & 0xFF)) return false;
            pos += 2 + plan.Ranges[i].Sum(r => r.Length);
        }
        return true;
    }

    private static async Task ExpectAsync(EcuClient ecu, byte[] req, int positive, string doing, CancellationToken ct)
    {
        var resp = await ecu.RequestAsync(req, 1000, ct: ct).ConfigureAwait(false);
        if (resp.Length == 0 || resp.U(0) != positive)
            throw new SubUdsException($"The ECU refused {doing}: {CanBytes.ToHex(resp)}",
                resp.Length >= 3 && resp.U(0) == 0x7F ? resp.U(2) : null);
    }
}

/// <summary>
/// Keeps one SUBUDS logging setup on an ECU: defines the identifiers when the wanted values change, then
/// reads them each sample. If the ECU dropped the session (a read answers 7F 22 …) it opens it again,
/// redefines and reads once more. Read-only.
/// </summary>
public sealed class SubUdsReader
{
    private readonly EcuClient _ecu;
    private readonly int _maxDids;
    private IReadOnlyList<SubUds.Need>? _plannedFor;
    private SubUdsPlan? _plan;
    private bool _defined;
    private (IReadOnlyList<SubUds.Need> Needs, SubUdsException Why)? _refused;

    public SubUdsReader(EcuClient ecu, int maxDids = SubUds.MaxDids) { _ecu = ecu; _maxDids = maxDids; }

    public async Task<Dictionary<string, byte[]>> ReadAsync(IReadOnlyList<SubUds.Need> needs, CancellationToken ct = default)
    {
        if (needs.Count == 0) return new Dictionary<string, byte[]>();
        if (_refused is { } r && r.Needs.SequenceEqual(needs)) throw r.Why;

        if (_plannedFor == null || !_plannedFor.SequenceEqual(needs))
        {
            _plannedFor = needs;
            _defined = false;
            try { _plan = SubUds.Plan(needs, _maxDids); }
            catch (SubUdsException e) { _refused = (needs, e); throw; }
        }

        var p = _plan!;
        if (!_defined)
        {
            try { await DefineAsync(p, ct).ConfigureAwait(false); }
            catch (SubUdsException e) { if (e.Nrc is 0x31 or 0x33) _refused = (needs, e); throw; }
        }

        var reply = await _ecu.RequestAsync(SubUds.ReadRequest(p.Dids), 1000, ct: ct).ConfigureAwait(false);
        if (reply.Length > 0 && reply.U(0) == 0x7F)
        {
            // Session timed out and the ECU forgot the identifiers: normal, rebuild them.
            _defined = false;
            await DefineAsync(p, ct).ConfigureAwait(false);
            reply = await _ecu.RequestAsync(SubUds.ReadRequest(p.Dids), 1000, ct: ct).ConfigureAwait(false);
        }
        if (!SubUds.ReplyMatches(reply, p)) throw new SubUdsException($"Unexpected logging answer: {CanBytes.ToHex(reply)}");
        return needs.ToDictionary(n => n.Key, n => p.BytesOf(n.Key, reply)!);
    }

    /// <summary>Forget the definitions (e.g. after something else changed the ECU's session).</summary>
    public void Reset() => _defined = false;

    private async Task DefineAsync(SubUdsPlan p, CancellationToken ct)
    {
        await SubUds.StartSessionAsync(_ecu, ct).ConfigureAwait(false);
        await SubUds.ClearAsync(_ecu, ct).ConfigureAwait(false);
        for (int i = 0; i < p.Dids.Count; i++)
            await SubUds.DefineAsync(_ecu, p.Dids[i], p.Ranges[i], p.KeysByDid[i], ct).ConfigureAwait(false);
        _defined = true;
    }
}
