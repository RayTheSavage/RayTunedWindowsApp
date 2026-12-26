namespace RayTuned.Core;

/// <summary>
/// Fast SUBUDS logging failed. <see cref="Permanent"/> = the ECU/cable can't do it (refused security, no periodic
/// service, never streamed) — fall back to plain 0x22 for this parameter set. Otherwise it was an interruption
/// (session dropped, frames stopped) worth retrying after a short cooldown.
/// </summary>
public sealed class PeriodicLoggingException : Exception
{
    public bool Permanent { get; }
    public PeriodicLoggingException(string message, bool permanent, Exception? inner = null) : base(message, inner) => Permanent = permanent;
}

/// <summary>
/// Which logged values deserve the five 100 Hz slots, by normalized parameter name (so both the old J*/L* and the
/// new P*/E* ids of Jengacat's SUBUDS defs score the same). Fast transients first; slow temperatures score 0.
/// </summary>
public static class FastSlotPriority
{
    public static int Weight(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.StartsWith("ethanol")) return 0;   // the ECU moves it about 2% a second
        if (n.Contains("engine speed") || n == "rpm") return 100;
        if (n.Contains("feedback knock")) return 95;
        if (n.Contains("target boost")) return 40;
        if (n.Contains("closed loop") || n.Contains("open loop")) return 0;   // a goal, not a reading: it must not push out the A/F sensor
        if (n.Contains("manifold relative") || n.Contains("boost")) return 90;
        if (n.Contains("ignition timing") || n.Contains("timing advance")) return 80;
        if (n.Contains("throttle")) return 55;
        if (n.Contains("maf sensor voltage")) return 30;
        if (n.Contains("mass airflow") || n.Contains("mass air flow") || n == "maf") return 70;
        if (n.Contains("lambda") || n.Contains("a/f") || n.Contains("afr")) return 60;
        if (n.Contains("fuel rail")) return 50;
        if (n.Contains("fine learning knock") || n.Contains("fine knock")) return 50;
        if (n.Contains("wastegate")) return 45;
        if (n.Contains("fuel correction") || n.Contains("short term")) return 35;
        return 0;
    }
}

/// <summary>
/// How the selected RAM values are split for hybrid logging: up to five contiguous windows of ≤ 7 bytes, each
/// streamed by one UDS 0x2A periodic identifier (F200–F204 on CAN 0x771–0x775, every 10 ms), and everything else
/// packed into ordinary 0x22 identifiers (F300…) refreshed in the background.
///
/// One window per PDID is not a choice: the SH7254x periodic transmitter sends ONE contiguous block from the first
/// defined range and ignores any further ranges, so disjoint addresses in one PDID would read the wrong RAM.
/// </summary>
public sealed class SubUdsPeriodicPlan
{
    public const int MaxSlots = 5;
    public const int MaxWindowBytes = 7;
    public const int FirstPdid = 0xF200;

    /// <summary>Window i is streamed by PDID F200+i, which arrives on CAN id 0x771+i.</summary>
    public IReadOnlyList<RamRange> Windows { get; }
    public IReadOnlyList<IReadOnlyList<string>> KeysByWindow { get; }
    /// <summary>Values that didn't get a fast slot (or are longer than 7 bytes): read with plain 0x22.</summary>
    public IReadOnlyList<SubUds.Need> OverflowNeeds { get; }
    public SubUdsPlan? Overflow { get; }

    private readonly Dictionary<string, (int Window, int Offset, int Length)> _slots;

    private SubUdsPeriodicPlan(List<RamRange> windows, List<IReadOnlyList<string>> keys, List<SubUds.Need> overflow,
        Dictionary<string, (int, int, int)> slots)
    {
        Windows = windows;
        KeysByWindow = keys;
        OverflowNeeds = overflow;
        Overflow = overflow.Count > 0 ? SubUds.Plan(overflow) : null;
        _slots = slots;
    }

    /// <summary>Every fast-slot key (the ones refreshed at 100 Hz).</summary>
    public IEnumerable<string> FastKeys => _slots.Keys;

    /// <summary>
    /// Sort by address, merge neighbours into ≤ 7-byte windows, and — if there are more than five — keep the five
    /// whose members matter most (summed <paramref name="weight"/> plus 15 each), in address order. Members with no weight ride
    /// along but don't count, so a slow value next to a fast one can't win its window a slot from something that matters more.
    /// </summary>
    public static SubUdsPeriodicPlan Build(IReadOnlyList<SubUds.Need> needs, Func<string, int>? weight = null)
    {
        if (needs.Count == 0) throw new ArgumentException("Nothing to log", nameof(needs));
        weight ??= _ => 0;

        var small = needs.Where(n => n.Length is >= 1 and <= MaxWindowBytes)
            .OrderBy(n => n.Address).ThenByDescending(n => n.Length).ToList();
        var big = needs.Where(n => n.Length > MaxWindowBytes).ToList();

        var windows = new List<(long Start, long End, List<SubUds.Need> Members)>();
        foreach (var n in small)
        {
            long nEnd = n.Address + n.Length - 1;
            if (windows.Count > 0)
            {
                var w = windows[^1];
                long end = Math.Max(w.End, nEnd);
                if (end - w.Start + 1 <= MaxWindowBytes)
                {
                    w.Members.Add(n);
                    windows[^1] = (w.Start, end, w.Members);
                    continue;
                }
            }
            windows.Add((n.Address, nEnd, new List<SubUds.Need> { n }));
        }

        var chosen = windows.Count <= MaxSlots
            ? windows
            : windows.OrderByDescending(w => w.Members.Sum(m => weight(m.Key) is > 0 and var x ? x + 15 : 0))
                     .ThenByDescending(w => w.Members.Count)
                     .ThenBy(w => w.Start)
                     .Take(MaxSlots)
                     .OrderBy(w => w.Start)
                     .ToList();

        var ranges = new List<RamRange>();
        var keys = new List<IReadOnlyList<string>>();
        var slots = new Dictionary<string, (int, int, int)>();
        for (int i = 0; i < chosen.Count; i++)
        {
            var w = chosen[i];
            ranges.Add(new RamRange(w.Start, (int)(w.End - w.Start + 1)));
            keys.Add(w.Members.Select(m => m.Key).ToList());
            foreach (var m in w.Members) slots[m.Key] = (i, (int)(m.Address - w.Start), m.Length);
        }
        var overflow = windows.Where(w => !chosen.Contains(w)).SelectMany(w => w.Members).Concat(big).ToList();
        return new SubUdsPeriodicPlan(ranges, keys, overflow, slots);
    }

    /// <summary>
    /// The values inside the latest periodic frames. A frame is [pdid index][window bytes…][padding]: a value at
    /// address a in window w sits at byte 1 + (a − w.start).
    /// </summary>
    public Dictionary<string, byte[]> Decode(IReadOnlyList<byte[]?> frames)
    {
        var outValues = new Dictionary<string, byte[]>();
        foreach (var (key, (w, off, len)) in _slots)
        {
            var f = w < frames.Count ? frames[w] : null;
            if (f != null && 1 + off + len <= f.Length) outValues[key] = f[(1 + off)..(1 + off + len)];
        }
        return outValues;
    }
}

/// <summary>One completed 10 ms sweep: the decoded fast values and the raw window bytes (for change detection).</summary>
public sealed record PeriodicSweep(byte[] Raw, Dictionary<string, byte[]> Values);

/// <summary>
/// A running hybrid stream on a 2015–2021 WRX (Hitachi SH72543/SH72544): sets up UDS 0x2A periodic identifiers,
/// hands back each 10 ms sweep, refreshes the 0x22 overflow on request, and tears it all down again. Read-only —
/// SecurityAccess level 5 is the diagnostic level: it stays in the extended session and never touches flash.
/// <code>
///   10 03                     extended session
///   27 05 / 27 06 key         level 5 (the 0x2A service answers 7F 2A 33 without it)
///   2A 04                     stop anything stale
///   2C 03                     clear dynamic identifiers
///   2C 02 F2 0i 14 addr4 len1 one contiguous window per PDID (≤ 7 bytes)
///   2C 02 F3 xx 14 {…}        overflow identifiers (several ranges are fine for 0x22)
///   2A 03 0i                  start PDIDs one at a time (several in one request → 7F 2A 31)
/// </code>
/// </summary>
public sealed class SubUdsPeriodicStream
{
    private readonly EcuClient _ecu;
    private readonly ICanTransport _bus;
    private readonly byte[]?[] _latest;
    private readonly int _allMask;
    private int _seenMask;

    public SubUdsPeriodicPlan Plan { get; }

    private SubUdsPeriodicStream(EcuClient ecu, ICanTransport bus, SubUdsPeriodicPlan plan)
    {
        _ecu = ecu;
        _bus = bus;
        Plan = plan;
        _latest = new byte[]?[plan.Windows.Count];
        _allMask = (1 << plan.Windows.Count) - 1;
    }

    public static async Task<SubUdsPeriodicStream> StartAsync(
        EcuClient ecu, ICanTransport bus, EngineProfile profile, SubUdsPeriodicPlan plan, CancellationToken ct = default)
    {
        if (!bus.SupportsPeriodic)
            throw new PeriodicLoggingException("This cable can't receive the ECU's periodic frames.", permanent: true);
        if (!profile.KeysByLevel.ContainsKey(5))
            throw new PeriodicLoggingException($"No level-5 key for {profile.Name}.", permanent: true);
        if (plan.Windows.Count == 0)
            throw new PeriodicLoggingException("None of the selected values fit a fast slot.", permanent: true);

        var s = new SubUdsPeriodicStream(ecu, bus, plan);
        try
        {
            await SubUds.StartSessionAsync(ecu, ct).ConfigureAwait(false);
            await SecurityAccess.UnlockAsync(ecu, 5, profile.Algorithm(5), ct).ConfigureAwait(false);
            try { await ecu.RequestAsync(new byte[] { 0x2A, 0x04 }, 1000, ct: ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { /* nothing was streaming: fine */ }
            await SubUds.ClearAsync(ecu, ct).ConfigureAwait(false);

            for (int i = 0; i < plan.Windows.Count; i++)
                await SubUds.DefineAsync(ecu, SubUdsPeriodicPlan.FirstPdid + i, new[] { plan.Windows[i] }, plan.KeysByWindow[i], ct).ConfigureAwait(false);

            if (plan.Overflow is { } o)
                for (int i = 0; i < o.Dids.Count; i++)
                    await SubUds.DefineAsync(ecu, o.Dids[i], o.Ranges[i], o.KeysByDid[i], ct).ConfigureAwait(false);

            bus.ClearPeriodic();
            for (int i = 0; i < plan.Windows.Count; i++)
            {
                var r = await ecu.RequestAsync(new byte[] { 0x2A, 0x03, (byte)i }, 1000, ct: ct).ConfigureAwait(false);
                if (r.Length == 0 || r.U(0) != 0x6A)
                {
                    int? nrc = r.Length >= 3 && r.U(0) == 0x7F ? r.U(2) : null;
                    throw new PeriodicLoggingException(
                        $"The ECU refused to stream F2{i:X2} ({(nrc is int n ? $"NRC 0x{n:X2}" : CanBytes.ToHex(r))}).", permanent: true);
                }
            }
            return s;
        }
        catch (OperationCanceledException) { await s.StopAsync().ConfigureAwait(false); throw; }
        catch (PeriodicLoggingException) { await s.StopAsync().ConfigureAwait(false); throw; }
        catch (SecurityAccessException e)
        {
            await s.StopAsync().ConfigureAwait(false);
            throw new PeriodicLoggingException($"Fast logging needs the level-5 unlock: {e.Message}", permanent: true, e);
        }
        catch (SubUdsException e)
        {
            await s.StopAsync().ConfigureAwait(false);
            throw new PeriodicLoggingException(e.Message, permanent: e.Nrc != null, e);
        }
        catch (Exception e)
        {
            await s.StopAsync().ConfigureAwait(false);
            throw new PeriodicLoggingException($"Fast logging setup was interrupted: {e.Message}", permanent: false, e);
        }
    }

    /// <summary>
    /// Waits for the next complete sweep and returns it, or null if no periodic frame arrives in time. A sweep is
    /// complete when every PDID has reported since the last one — or, if one PDID reports twice before the others
    /// (a frame dropped), as soon as there's some frame for every PDID, so one lost frame never stalls the log.
    /// </summary>
    public async Task<PeriodicSweep?> NextSweepAsync(long timeoutMs, CancellationToken ct = default)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0) return null;
            var f = await _bus.ReceivePeriodicAsync(remaining, ct).ConfigureAwait(false);
            if (f == null) return null;
            if (f.Data.Length < 1) continue;
            int idx = f.Data[0];
            if (idx >= Plan.Windows.Count || f.Data.Length < 1 + Plan.Windows[idx].Length) continue;

            int bit = 1 << idx;
            bool repeat = (_seenMask & bit) != 0;
            _latest[idx] = f.Data;
            if ((_seenMask | bit) == _allMask) { _seenMask = 0; return Snapshot(); }
            if (repeat && _latest.All(x => x != null)) { _seenMask = bit; return Snapshot(); }
            _seenMask |= bit;
        }
    }

    private PeriodicSweep Snapshot()
    {
        var raw = new List<byte>();
        for (int i = 0; i < _latest.Length; i++)
            raw.AddRange(_latest[i]!.Skip(1).Take(Plan.Windows[i].Length));
        return new PeriodicSweep(raw.ToArray(), Plan.Decode(_latest));
    }

    /// <summary>One 0x22 read of the overflow identifiers. A negative answer means the session dropped: restart the stream.</summary>
    public async Task<Dictionary<string, byte[]>> ReadOverflowAsync(CancellationToken ct = default)
    {
        var o = Plan.Overflow;
        if (o == null) return new Dictionary<string, byte[]>();
        var reply = await _ecu.RequestAsync(SubUds.ReadRequest(o.Dids), 1000, ct: ct).ConfigureAwait(false);
        if (reply.Length > 0 && reply.U(0) == 0x7F)
            throw new PeriodicLoggingException("The ECU dropped the logging session.", permanent: false);
        if (!SubUds.ReplyMatches(reply, o))
            throw new PeriodicLoggingException($"Unexpected overflow answer: {CanBytes.ToHex(reply)}", permanent: false);
        return Plan.OverflowNeeds.ToDictionary(n => n.Key, n => o.BytesOf(n.Key, reply)!);
    }

    /// <summary>Quiet TesterPresent (3E 80, no answer) so the ECU's ~3 s session timer never runs out.</summary>
    public Task KeepAliveAsync(CancellationToken ct = default) =>
        _ecu.Link.SendUnacknowledgedAsync(_ecu.RequestId, _ecu.ResponseId, new byte[] { 0x3E, 0x80 }, ct);

    /// <summary>Stop streaming, forget the identifiers, back to the default session (which relocks). Best effort.</summary>
    public async Task StopAsync()
    {
        foreach (var req in new[] { new byte[] { 0x2A, 0x04 }, new byte[] { 0x2C, 0x03 }, new byte[] { 0x10, 0x01 } })
        {
            try
            {
                using var cts = new CancellationTokenSource(1500);
                await _ecu.RequestAsync(req, 700, ct: cts.Token).ConfigureAwait(false);
            }
            catch { /* best effort: the car may already be gone */ }
        }
        _bus.ClearPeriodic();
    }
}
