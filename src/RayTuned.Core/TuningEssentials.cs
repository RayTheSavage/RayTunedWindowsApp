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

    private static readonly string[] StartWith =
        { "MAF Sensor Scaling", "Primary Open Loop Fueling", "Primary Ignition", "Base Timing", "Target Boost", "Wastegate Duty", "Boost Limit", "Intake Cam Target", "Exhaust Cam Target", "Rev Limit", "Injector Scaling", "Injector Latency", "Closed Loop Fueling Target", "Requested Torque" };

    /// <summary>A short list to open first, one table per job in the order a tune is done: airflow, fuel, timing, boost, cams.</summary>
    public static IReadOnlyList<string> Starters(IEnumerable<TableDef> tables, int count = 8)
    {
        var names = tables.Where(t => !string.IsNullOrWhiteSpace(t.Name) && IsTunable(t.Name!)).Select(t => t.Name!).Distinct().ToList();
        string? First(string k) => names.FirstOrDefault(n => n.Equals(k, StringComparison.OrdinalIgnoreCase))
            ?? names.FirstOrDefault(n => n.StartsWith(k + " (", StringComparison.OrdinalIgnoreCase))
            ?? names.FirstOrDefault(n => n.StartsWith(k, StringComparison.OrdinalIgnoreCase));
        // Then more of the same jobs, never just whatever comes first in the alphabet.
        return StartWith.Select(First).OfType<string>().Concat(Pick(tables).Where(MatchesKeyword)).Distinct().Take(count).ToList();
    }

    /// <summary>A diagnostic trouble-code table ("(P0068) …", "(B1571)") or a read-only "Monitor" mirror isn't a tuning map.</summary>
    private static bool IsTunable(string name) =>
        !(name.Length > 5 && name[0] == '(' && "PBCU".Contains(char.ToUpperInvariant(name[1])) && char.IsAsciiHexDigit(name[2])) &&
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
