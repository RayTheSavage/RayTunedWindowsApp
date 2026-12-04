namespace RayTuned.Core;

/// <summary>
/// Picks the tables a WRX tuner actually works on — fuel, timing, boost, cams and limits — so they can be
/// starred automatically and found fast. Prefers the definition's own "level 1" ranking (the def author's
/// curation of the headline maps); if a definition doesn't rank its tables, falls back to matching the core
/// maps by name. Diagnostic trouble-code tables and read-only "Monitor" mirrors are never essentials.
/// </summary>
public static class TuningEssentials
{
    /// <summary>The essential-to-tune table names found in <paramref name="tables"/>.</summary>
    public static IReadOnlyList<string> Pick(IEnumerable<TableDef> tables)
    {
        var named = tables.Where(t => !string.IsNullOrWhiteSpace(t.Name) && IsTunable(t.Name!)).ToList();
        var byLevel = named.Where(t => t.Level == 1).Select(t => t.Name!).Distinct().ToList();
        if (byLevel.Count > 0) return byLevel;
        return named.Where(t => MatchesKeyword(t.Name!)).Select(t => t.Name!).Distinct().ToList();
    }

    /// <summary>A diagnostic trouble-code table ("(P0068) …") or a read-only "Monitor" mirror isn't a tuning map.</summary>
    private static bool IsTunable(string name) =>
        !name.StartsWith("(P", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("Monitor", StringComparison.OrdinalIgnoreCase);

    // The headline FA20DIT maps, for a definition that doesn't rank its tables. Mirrors the level-1 set.
    private static readonly string[] Keywords =
    {
        "maf sensor scaling", "injector scaling", "injector latency", "injector flow",
        "primary open loop fueling", "open loop fueling floor", "closed loop target", "target rail pressure",
        "base timing", "knock correction advance", "intake cam target", "exhaust cam target",
        "target boost", "wastegate duty", "wastegate position feed", "boost limit", "overboost",
        "requested torque", "throttle opening from target torque", "rev limit", "maximum torque",
    };

    private static bool MatchesKeyword(string name)
    {
        foreach (var k in Keywords)
            if (name.Contains(k, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
