namespace RayTuned.Core;

/// <summary>How the ECU's knock response looks right now. Good = no pulled timing; Caution = some correction
/// or DAM off its ceiling; Knock = a correction past the "look into it" line.</summary>
public enum KnockLevel { Good, Caution, Knock }

/// <summary>
/// When RayTuned calls the knock response a problem. Defaults follow COBB's rule of thumb for Subaru: a
/// Feedback Knock Correction or Fine Knock Learning more negative than about −2.5° (or DAM off its ceiling) is
/// worth a look. Caution is a gentler early-warning line.
/// </summary>
public sealed record KnockThresholds
{
    /// <summary>Correction (deg) below which a channel is a caution. Negative pulls timing.</summary>
    public double CautionCorrection { get; init; } = -1.0;
    /// <summary>Correction (deg) at or below which it's a knock event worth investigating.</summary>
    public double KnockCorrection { get; init; } = -2.5;
    /// <summary>Full DAM — the ceiling. FA20DIT is a 0–1 decimal; below this is a caution.</summary>
    public double DamFull { get; init; } = 1.0;
    /// <summary>A correction that comes back within this many seconds is still the same event.</summary>
    public double EventGapS { get; init; } = 0.75;
}

/// <summary>One reading fed to the monitor. Any field may be null if that value wasn't in the sample.</summary>
public sealed record KnockReading(double TimeS, double? Rpm, double? Load, double? Dam, double? Fbkc, double? Flkc);

/// <summary>A recorded knock event: when, where, which channel, and how far it pulled.</summary>
public sealed record KnockEvent(double TimeS, double Rpm, double Load, string Channel, double Degrees);

/// <summary>
/// Watches the Subaru knock channels live and calls out trouble. It tracks the current state, the session's
/// worst values (lowest DAM, deepest Feedback Knock Correction and Fine Knock Learning), and a list of knock
/// events. One knock is one event however long the ECU holds the correction: it starts when the correction
/// crosses the knock line, keeps the deepest value seen, and ends once it has been back above the line for
/// <see cref="KnockThresholds.EventGapS"/>. Pure logic; the UI feeds it samples and draws the state.
/// </summary>
public sealed class KnockMonitor
{
    public KnockThresholds Thresholds { get; }

    public KnockLevel Level { get; private set; } = KnockLevel.Good;
    public double? LatestDam { get; private set; }
    public double? LatestFbkc { get; private set; }
    public double? LatestFlkc { get; private set; }

    public double? MinDam { get; private set; }
    public double? WorstFbkc { get; private set; }
    public double? WorstFlkc { get; private set; }
    public int EventCount => _events.Count;
    public KnockEvent? LastEvent => _events.Count > 0 ? _events[^1] : null;
    public IReadOnlyList<KnockEvent> Events => _events;

    private readonly List<KnockEvent> _events = new();
    private Open _fbkc = new(-1, 0), _flkc = new(-1, 0);
    /// <summary>The event in progress on one channel: its place in the list, and when it was last past the line.</summary>
    private readonly record struct Open(int Index, double LastS);
    /// <summary>Goes up whenever the list changes, including an event getting deeper.</summary>
    public int Revision { get; private set; }

    public KnockMonitor(KnockThresholds? thresholds = null) => Thresholds = thresholds ?? new KnockThresholds();

    /// <summary>Feed one reading. Updates the state and session worst-case, logs an event on a fresh knock,
    /// and returns the current level.</summary>
    public KnockLevel Push(KnockReading r)
    {
        var t = Thresholds;
        if (r.Dam is double dam) { LatestDam = dam; MinDam = MinDam is double m ? Math.Min(m, dam) : dam; }
        if (r.Fbkc is double fbkc) { LatestFbkc = fbkc; WorstFbkc = WorstFbkc is double w ? Math.Min(w, fbkc) : fbkc; }
        if (r.Flkc is double flkc) { LatestFlkc = flkc; WorstFlkc = WorstFlkc is double w ? Math.Min(w, flkc) : flkc; }

        if (r.Fbkc is double fb) MaybeEvent(r, "Feedback Knock Correction", fb, ref _fbkc);
        if (r.Flkc is double fl) MaybeEvent(r, "Fine Knock Learning", fl, ref _flkc);

        Level = Classify();
        return Level;
    }

    private void MaybeEvent(KnockReading r, string channel, double value, ref Open open)
    {
        if (value > Thresholds.KnockCorrection) return;
        // Time going backwards means the live data was cleared and started again, so it can't be the same event.
        if (open.Index < 0 || r.TimeS < open.LastS || r.TimeS - open.LastS > Thresholds.EventGapS)
        {
            open = new(_events.Count, r.TimeS);
            _events.Add(new KnockEvent(r.TimeS, r.Rpm ?? 0, r.Load ?? 0, channel, value));
            Revision++;
            return;
        }
        open = open with { LastS = r.TimeS };
        if (value >= _events[open.Index].Degrees) return;
        // Deeper than before: the event moves to where it was worst.
        _events[open.Index] = new KnockEvent(r.TimeS, r.Rpm ?? 0, r.Load ?? 0, channel, value);
        Revision++;
    }

    private KnockLevel Classify()
    {
        var t = Thresholds;
        double worstNow = Math.Min(LatestFbkc ?? 0, LatestFlkc ?? 0);
        if (worstNow <= t.KnockCorrection) return KnockLevel.Knock;
        if (worstNow <= t.CautionCorrection || (LatestDam is double d && d < t.DamFull)) return KnockLevel.Caution;
        return KnockLevel.Good;
    }

    /// <summary>The loggable parameter that plays a knock role, by name, or null. Works whatever the source
    /// (SSM, SUBUDS, mode 22): matching is on the human name so it survives different definitions.</summary>
    public static LogParam? PickParam(string role, IEnumerable<LogParam> available)
    {
        bool Match(LogParam p, string[] keys, string[] without)
        {
            var s = (p.Name + " " + p.Unit).ToLowerInvariant();
            return keys.Any(s.Contains) && !without.Any(s.Contains);
        }
        var (keys, without) = role switch
        {
            "dam" => (new[] { "knock learning (dam", "dynamic advance multiplier", "(dam)", " dam", "(iam)" }, Array.Empty<string>()),
            "fbkc" => (new[] { "feedback knock", "knock correction" }, new[] { "fine" }),
            "flkc" => (new[] { "fine knock", "fine learning knock", "flkc" }, Array.Empty<string>()),
            "knockSensor" => (new[] { "knock sensor" }, new[] { "threshold" }),
            _ => (Array.Empty<string>(), Array.Empty<string>()),
        };
        return keys.Length == 0 ? null : available.FirstOrDefault(p => Match(p, keys, without));
    }
}
