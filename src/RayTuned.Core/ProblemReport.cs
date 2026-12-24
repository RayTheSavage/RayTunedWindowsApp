using System.Globalization;
using System.Text;

namespace RayTuned.Core;

/// <summary>What a problem report says about the program, the car and the cable. Anything not known is left out.</summary>
public sealed record ReportFacts
{
    public required string Version { get; init; }
    public string? Build { get; init; }
    public string? Windows { get; init; }
    public bool Portable { get; init; }
    public string? Connection { get; init; }
    public bool Simulated { get; init; }
    public string? Car { get; init; }
    public string? CalId { get; init; }
    public string? RomId { get; init; }
    public string? Ecu { get; init; }
    public string? Cable { get; init; }
    public string? CableMode { get; init; }
    public double? Volts { get; init; }
    public string? Logging { get; init; }
    public string? OpenRom { get; init; }
    public string? Definitions { get; init; }
}

/// <summary>
/// The text a tester sends when something goes wrong. It's built on this PC, shown in full before it goes anywhere, and has
/// no ROM, log, VIN or account in it. RayTuned never sends it by itself.
/// </summary>
public static class ProblemReport
{
    /// <summary>What GitHub takes in one box, with some room.</summary>
    public const int MaxLength = 60_000;

    public static string Build(ReportFacts f, string what, IReadOnlyList<string> events, IReadOnlyList<string> flash, IReadOnlyList<string> crashes, DateTime? when = null)
    {
        var top = new StringBuilder();
        top.AppendLine("RayTuned problem report");
        top.AppendLine((when ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).AppendLine();
        Section(top, "What happened", new[] { string.IsNullOrWhiteSpace(what) ? "(not filled in)" : what.Trim() });

        var facts = new List<string>();
        void Fact(string name, string? value) { if (!string.IsNullOrWhiteSpace(value)) facts.Add($"{name}: {value.Trim()}"); }
        Fact("RayTuned", f.Version + (f.Build is { Length: > 0 } b ? $" ({b})" : "") + (f.Portable ? ", portable" : ""));
        Fact("Windows", f.Windows);
        Fact("Connection", f.Connection + (f.Simulated ? " (simulator, not a car)" : ""));
        Fact("Car", f.Car);
        Fact("Calibration", f.CalId);
        Fact("ROM ID", f.RomId);
        Fact("ECU", f.Ecu);
        Fact("Cable", f.Cable);
        Fact("Connected through", f.CableMode);
        Fact("Battery when it connected", f.Volts is double v ? v.ToString("0.0", CultureInfo.InvariantCulture) + " V" : null);
        Fact("Logging", f.Logging);
        Fact("Open ROM", f.OpenRom);
        Fact("Definitions", f.Definitions);
        Section(top, "Setup", facts);

        // The newest lines matter most, so when it's too long the oldest go first.
        int room = MaxLength - top.Length - 400;
        var parts = new (string Title, IReadOnlyList<string> Lines)[] { ("Reads and writes (flash-log.txt)", flash), ("What RayTuned did (app-log.txt)", events), ("Crashes (error.txt)", crashes) };
        var body = new StringBuilder();
        foreach (var (title, lines) in parts)
        {
            if (lines.Count == 0) continue;
            int left = room / 2;
            var keep = new List<string>();
            foreach (var l in lines.Reverse()) { if ((left -= l.Length + 2) < 0) break; keep.Add(l); }
            keep.Reverse();
            if (keep.Count < lines.Count) keep.Insert(0, "…");
            int before = body.Length;
            Section(body, title, keep);
            room -= body.Length - before;
        }
        return AiHelper.Clean(top.ToString() + body).TrimEnd() + Environment.NewLine;
    }

    private static void Section(StringBuilder s, string title, IEnumerable<string> lines)
    {
        s.Append("== ").Append(title).AppendLine(" ==");
        foreach (var l in lines) s.AppendLine(l);
        s.AppendLine();
    }

    /// <summary>GitHub's form for a problem, with the version, car and cable filled in. The report itself is pasted by hand.</summary>
    public static string FormUrl(string source, ReportFacts f)
    {
        var url = new StringBuilder(source).Append("/issues/new?template=bug_report.yml");
        void Field(string id, string? value) { if (!string.IsNullOrWhiteSpace(value)) url.Append('&').Append(id).Append('=').Append(Uri.EscapeDataString(AiHelper.Clean(value.Trim()))); }
        Field("version", f.Version);
        Field("car", string.Join(", ", new[] { f.Simulated ? null : f.Car, f.Simulated ? null : f.CalId }.Where(x => !string.IsNullOrWhiteSpace(x))));
        Field("cable", f.Cable);
        return url.ToString();
    }
}
