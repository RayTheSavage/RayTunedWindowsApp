using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RayTuned.Core;

/// <summary>What the AI helper may look at right now: a copy of the open tune, the logs it can see and what the owner said about the car.</summary>
public sealed record AiState(TuneDocument? Doc, IReadOnlyList<string> Logs, string? LogOnTables, AiCar Car, string? NotesFile, TuneHistory? History, StockStore Stock, bool Writing);

public enum AiProposalState { Waiting, Applied, PartlyApplied, Skipped, Replaced }

/// <summary>A change the AI put forward, waiting for the user or already answered.</summary>
public sealed class AiProposal
{
    public required int Number { get; init; }
    public required DateTime When { get; init; }
    public required string Summary { get; init; }
    public required AiKind Kind { get; init; }
    public required string File { get; init; }
    public required string CalId { get; init; }
    public required IReadOnlyList<AiTableChange> Changes { get; init; }
    public required IReadOnlyList<AiLog> Evidence { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public required bool Adds { get; init; }
    /// <summary>It came from the chat inside RayTuned, not from another AI app.</summary>
    public required bool FromChat { get; init; }
    public AiProposalState State { get; internal set; } = AiProposalState.Waiting;
    public IReadOnlyList<string> Applied { get; internal set; } = Array.Empty<string>();
}

/// <summary>An answer to the AI. An error is something it can read and put right.</summary>
public sealed record AiReply(string Text, bool Error = false);

/// <summary>A tool the AI can call. The schema is JSON Schema.</summary>
public sealed record AiTool(string Name, string Title, string Description, string Schema, bool ReadOnly = true);

/// <summary>
/// The AI helper: answers an AI app's questions about the open tune, its logs and its history, and takes its changes as proposals the
/// user accepts or skips. It has no way to reach the car, and nothing it does changes the tune until the user says so.
/// Answers are made on whatever thread asks, from a copy of the tune, one at a time.
/// </summary>
public sealed class AiHelper
{
    private readonly Func<AiState> _look;
    private readonly object _lock = new();
    /// <summary>Which parts of the guide each AI was sent.</summary>
    private readonly Dictionary<string, HashSet<int>> _guide = new();
    private readonly string _code = RandomNumberGenerator.GetInt32(1000, 10000).ToString(CultureInfo.InvariantCulture);
    private readonly List<AiProposal> _proposals = new();
    private readonly Dictionary<string, (long Size, DateTime Written, AiLog Log)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="look">Gives the state now. Called from other threads.</param>
    public AiHelper(Func<AiState> look) => _look = look;

    /// <summary>A proposal came in or was answered. Raised on the thread it happened on.</summary>
    public event Action? Changed;

    /// <summary>An AI asked for something and got its answer. Raised on the thread that asked.</summary>
    public event Action? Asked;

    /// <summary>The proposal the user hasn't answered yet, or null.</summary>
    public AiProposal? Waiting { get { lock (_proposals) return _proposals.LastOrDefault(p => p.State == AiProposalState.Waiting); } }

    /// <summary>When an AI last asked for anything.</summary>
    public DateTime? LastAsked { get; private set; }

    public static string Guide { get; } = ReadGuide();

    private static string ReadGuide()
    {
        using var s = typeof(AiHelper).Assembly.GetManifestResourceStream("ai_guide.md")!;
        return new StreamReader(s, Encoding.UTF8).ReadToEnd().Replace("\r\n", "\n");
    }

    /// <summary>What an AI app tells its AI about these tools before anything is asked.</summary>
    public const string Instructions =
        "RayTuned is tuning software for Subarus. These tools let you read the tune that's open in it, the car's logs and its history, and put changes forward for the user to accept or skip. " +
        "You can't reach the car, and nothing you send changes the tune until the user accepts it in RayTuned.\n\n" +
        "Call read_guide first, all of it, then tune_summary. A long answer comes in parts and says so: get the rest before you go on. Read car_history and owner_notes before suggesting anything, and review_log before saying what a log shows. " +
        "Explain what you find in plain words, tell the user what you'd change and why, then use propose_change: one kind of change at a time. RayTuned refuses changes that go past its limits and says why; " +
        "put them right or explain them to the user, and don't suggest a way around them. A mistake here can break an engine, so if the log can't tell you something, say so and ask for another log. " +
        "Go by the guide, this car's tables and this car's logs, not by numbers from memory.";

    // ------------------------------------------------------------ what a log is read by (before the tools, which list them)

    /// <summary>A log channel by the name the AI uses for it.</summary>
    private sealed record Channel(string Name, string Format, Func<IChannelRows, int, double?> Read, bool Worst = false);

    private static readonly Channel[] LogChannels =
    {
        R("rpm", "rpm", "0"), R("pedal", "pedal", "0"), R("throttle", "throttle", "0"), R("load", "load", "0.00"), R("boost", "boost", "0.0"), R("target_boost", "targetBoost", "0.0"),
        new("boost_error", "0.0", (d, r) => d.Get("boost", r) - d.Get("targetBoost", r)), R("wastegate_duty", "wgdc", "0"),
        R("lambda", "afr", "0.00"), new("afr", "0.0", (d, r) => d.Get("afr", r) * Channels.GasolineStoich), R("timing", "timing", "0.0"),
        R("fbkc", "fbkc", "0.00", true), R("flkc", "flkc", "0.00", true), new("knock", "0.00", (d, r) => d.Get("fbkc", r) is double a ? Math.Min(a, d.Get("flkc", r) ?? 0) : d.Get("flkc", r), true), R("dam", "dam", "0.00", true),
        new("trims", "0.0", (d, r) => d.Get("stft", r) is double s ? s + (d.Get("ltft", r) ?? 0) : null), R("airflow", "maf", "0.0"), R("maf_volts", "mafv", "0.00"),
        R("rail_pressure", "rail", "0"), R("coolant", "coolant", "0"), R("intake_air", "iat", "0"),
    };

    private static Channel R(string name, string role, string format, bool worst = false) => new(name, format, (d, r) => d.Get(role, r), worst);
    private static readonly string[] Usual = { "rpm", "pedal", "load", "boost", "target_boost", "wastegate_duty", "lambda", "timing", "fbkc", "flkc", "dam", "trims" };

    // ------------------------------------------------------------ the tools

    private const string LogArg = "\"log\":{\"type\":\"string\",\"description\":\"The log's name, from list_logs\"}";
    private const string TableArg = "\"table\":{\"type\":\"string\",\"description\":\"The table's exact name, from list_tables\"}";
    private static string Obj(string props, params string[] required) =>
        $"{{\"type\":\"object\",\"properties\":{{{props}}},{(required.Length > 0 ? $"\"required\":[{string.Join(",", required.Select(r => $"\"{r}\""))}]," : "")}\"additionalProperties\":false}}";

    /// <summary>The arguments of a tool that only reads. Its answer can be long, so it can be asked for the rest.</summary>
    private static string Read(string props, params string[] required) => Obj((props.Length > 0 ? props + "," : "") + "\"part\":{\"type\":\"integer\",\"description\":\"For the rest of a long answer: 2, 3 and so on\"}", required);

    public static IReadOnlyList<AiTool> Tools { get; } = new AiTool[]
    {
        new("read_guide", "Read the tuning guide", "RayTuned's guide to tuning this engine, with the limits on what you may change. Read it before anything else: changes are refused until you have.", Read("")),
        new("tune_summary", "Look at the open tune", "The tune that's open in RayTuned: its calibration, what differs from the factory ROM, the car's fuel and parts, what may be changed now and what stands in the way.", Read("")),
        new("list_tables", "List tables", "The names of the tables in the open tune, by category. Without arguments: the ones you may change and the ones that differ from the factory ROM.",
            Read("\"search\":{\"type\":\"string\",\"description\":\"Words to look for in names and categories, over every table\"}")),
        new("read_table", "Read a table", "A table's values with its axes and units, as it is now or in another version, and how it differs from one.",
            Read(TableArg + ",\"version\":{\"type\":\"string\",\"description\":\"now (as it is now, the default), saved (before unsaved edits), stock (the factory ROM), or an id from car_history\"},\"compare_with\":{\"type\":\"string\",\"description\":\"Also show how it differs from this version: saved, stock or an id from car_history\"}", "table")),
        new("list_logs", "List logs", "The logs RayTuned can show you, newest first, with when they were recorded and which belong to this revision of the tune.", Read("")),
        new("review_log", "Review a log", "RayTuned's verdict on a log: clean, fix first or stop, with every full-throttle pull, every knock correction, and what else the log check found.", Read(LogArg, "log")),
        new("read_log", "Read rows of a log", "Rows of a log between two times. Long stretches are thinned out: each row then shows the worst knock correction and DAM (a BRZ, FR-S or 86 calls it IAM) of the rows it stands for.",
            Read(LogArg + ",\"from_s\":{\"type\":\"number\",\"description\":\"Start, in seconds from the beginning\"},\"to_s\":{\"type\":\"number\",\"description\":\"End, in seconds\"},\"channels\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"Which channels, by the names this tool uses. Leave out for the usual ones\"},\"full_throttle_only\":{\"type\":\"boolean\"},\"max_rows\":{\"type\":\"integer\",\"description\":\"At most this many rows, up to 400 (120 if left out)\"}", "log")),
        new("log_on_table", "Lay a log over a table", "Puts a log's readings on the cells of a table, so you can see where the engine ran in it and what happened there.",
            Read(LogArg + "," + TableArg + $",\"channel\":{{\"type\":\"string\",\"enum\":[{string.Join(",", LogChannels.Select(c => $"\"{c.Name}\""))}],\"description\":\"What to show. knock is the deeper of FBKC and FLKC\"}},\"full_throttle_only\":{{\"type\":\"boolean\",\"description\":\"True unless you say otherwise\"}}", "log", "table", "channel")),
        new("suggest_from_log", "RayTuned's own suggestion", "What RayTuned works out from a log by itself: MAF Sensor Scaling from the fuel trims, or the Primary Ignition cells to take timing out of after knock.", Read(LogArg + "," + TableArg, "log", "table")),
        new("car_history", "Read the car's history", "Every version of this car's tune that RayTuned saved, read from the car or wrote to it: when, what changed, the owner's notes, and how the logs that followed looked.", Read("")),
        new("owner_notes", "Read the owner's notes", "The notes file the owner chose to share about this car, if there is one: parts, earlier revisions, what worked and what didn't.", Read("")),
        new("propose_change", "Propose a change", "Puts a change in front of the user in RayTuned, who accepts or skips it table by table. One kind of change at a time: MAF, fueling, timing or boost control. RayTuned checks it against its limits first and tells you what's wrong if it won't take it. A new proposal takes the place of one that's still waiting.",
            Obj("\"guide_code\":{\"type\":\"string\",\"description\":\"The code at the end of the guide, which shows that all of it reached you\"}," +
                "\"summary\":{\"type\":\"string\",\"description\":\"One or two plain sentences for the user: what this changes and what it's meant to do\"}," +
                "\"changes\":{\"type\":\"array\",\"minItems\":1,\"items\":{\"type\":\"object\",\"properties\":{" + TableArg + ",\"reason\":{\"type\":\"string\",\"description\":\"Why, for the user, with what the log shows\"},\"edits\":{\"type\":\"array\",\"minItems\":1,\"description\":\"Done in order. Each covers one cell or a block of them, by the values on the table's axes as read_table shows them\",\"items\":{\"type\":\"object\",\"properties\":{" +
                "\"row_from\":{\"type\":\"number\",\"description\":\"The row's axis value, such as an rpm. Leave out for a table with one value\"},\"row_to\":{\"type\":\"number\",\"description\":\"The last row of a block. Leave out for one row\"},\"col_from\":{\"type\":\"number\",\"description\":\"The column's axis value, such as a load. Leave out for a table with one column\"},\"col_to\":{\"type\":\"number\",\"description\":\"The last column of a block. Leave out for one column\"}," +
                "\"set\":{\"type\":\"number\",\"description\":\"The new value. Give one of set, add and percent\"},\"add\":{\"type\":\"number\",\"description\":\"Add this much, or take it away if it's negative\"},\"percent\":{\"type\":\"number\",\"description\":\"Change by this many percent\"}},\"additionalProperties\":false}}},\"required\":[\"table\",\"reason\",\"edits\"],\"additionalProperties\":false}}," +
                "\"evidence_logs\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"The logs this is based on. Needed for anything that adds power and for the MAF\"}", "guide_code", "summary", "changes"), ReadOnly: false),
        new("proposal_status", "See what the user decided", "Whether the user has accepted, partly accepted or skipped your last proposals.", Read("")),
    };

    // ------------------------------------------------------------ calls

    /// <summary>Something the AI has to put right. The message is for the AI.</summary>
    private sealed class Refusal : Exception { public Refusal(string m) : base(m) { } }

    /// <summary>Answers one call. <paramref name="client"/> tells one AI app's session from another's. Never throws.</summary>
    public AiReply Call(string client, string tool, JsonElement args)
    {
        // Asked for before the lock is taken: the window answers on its own thread, which may be waiting for the lock itself.
        AiState state;
        try { state = _look(); }
        catch (Exception) { return new("RayTuned is busy or closing. Try again in a moment.", true); }
        AiReply reply;
        lock (_lock)
        {
            LastAsked = DateTime.Now;
            try { var a = new Args(args); reply = new(Portion(client, tool, Run(client, tool, state, a), a)); }
            catch (Refusal e) { reply = new(e.Message, true); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or FormatException) { reply = new("RayTuned couldn't do that: " + e.Message, true); }
            catch (Exception e) { reply = new("Something went wrong in RayTuned: " + e.Message, true); }
        }
        Asked?.Invoke();
        return reply with { Text = reply.Error ? First(Clean(reply.Text)) : reply.Text };
    }

    // ------------------------------------------------------------ long answers

    /// <summary>
    /// The most one answer holds, in bytes. An AI app may keep a longer one from its AI: Antigravity 1.6.3 handed on 9 KB, and put 12.5 KB in
    /// a file and gave its AI only the file's name.
    /// </summary>
    public const int Room = 8000;

    /// <summary>The part of an answer that was asked for, with word of the rest.</summary>
    private string Portion(string client, string tool, string text, Args a)
    {
        text = Clean(text.Replace("\r\n", "\n"));
        if (tool == "propose_change") return First(text);   // asking again would propose it again
        var all = Parts(text);
        double part = a.Number("part") ?? 1;
        if (part < 1 || part > all.Count || part % 1 != 0) throw new Refusal(all.Count == 1 ? "This answer has only one part." : $"This answer has {all.Count} parts.");
        int n = (int)part;
        if (tool == "read_guide") { if (!_guide.TryGetValue(client, out var got)) _guide[client] = got = new(); got.Add(n); }
        if (all.Count == 1) return text;
        return n < all.Count
            ? $"Part {n} of {all.Count}. This isn't all of it: call {tool} again with the same arguments and part {n + 1}.\n\n{all[n - 1]}\n\n(Call {tool} again with part {n + 1} for the rest.)"
            : $"Part {n} of {all.Count}, the last one.\n\n{all[n - 1]}";
    }

    private static string First(string text) => Parts(text) is { Count: > 1 } all ? all[0] + "\n(There's more. Deal with this first.)" : text;

    /// <summary>Cuts a text into pieces that fit: between paragraphs if it can, or else between lines.</summary>
    private static List<string> Parts(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) <= Room) return new() { text };
        const int body = Room - 400;   // with room for the words around it
        var all = new List<string>();
        for (int at = 0; at < text.Length;)
        {
            int end = at;
            for (int bytes = 0; end < text.Length;)
            {
                int n = char.IsHighSurrogate(text[end]) && end + 1 < text.Length ? 2 : 1;
                if ((bytes += Encoding.UTF8.GetByteCount(text.AsSpan(end, n))) > body) break;
                end += n;
            }
            if (end < text.Length)
            {
                var here = text.AsSpan(at, end - at);
                int gap = here.LastIndexOf("\n\n"), line = here.LastIndexOf('\n');
                if (gap > here.Length / 2) end = at + gap + 2; else if (line > 0) end = at + line + 1;
            }
            all.Add(text[at..end].Trim('\n'));
            at = end;
        }
        return all;
    }

    private int GuideParts => Parts(GuideText).Count;
    private string GuideText => Guide + "\n" + Rules().ReplaceLineEndings("\n") + $"\n\nThe code of this guide is {_code}. propose_change asks for it, to be sure that the guide reached you.";

    /// <summary>Whether this AI was sent the whole guide.</summary>
    public bool SentGuide(string client) { lock (_lock) return _guide.TryGetValue(client, out var got) && got.Count == GuideParts; }

    private string Run(string client, string tool, AiState s, Args a)
    {
        return tool switch
        {
            "read_guide" => GuideText,
            "tune_summary" => Summary(s),
            "list_tables" => ListTables(Tune(s), a.Text("search")),
            "read_table" => ReadTable(s, a.Need("table"), a.Text("version") ?? "now", a.Text("compare_with")),
            "list_logs" => ListLogs(s),
            "review_log" => Review(s, LogNamed(s, a.Need("log"))),
            "read_log" => ReadLog(LogNamed(s, a.Need("log")), a),
            "log_on_table" => OnTable(Tune(s), LogNamed(s, a.Need("log")), a.Need("table"), a.Need("channel"), a.Flag("full_throttle_only") ?? true),
            "suggest_from_log" => Suggest(Tune(s), LogNamed(s, a.Need("log")), a.Need("table")),
            "car_history" => HistoryOf(s),
            "owner_notes" => Notes(s),
            "propose_change" => Propose(client, s, a),
            "proposal_status" => Status(),
            _ => throw new Refusal($"There's no tool called {tool}."),
        };
    }

    private static TuneDocument Tune(AiState s) => s.Doc ?? throw new Refusal("No tune is open in RayTuned. Ask the user to open the car's current tune there, then try again.");

    private sealed class Args
    {
        private readonly JsonElement _e;
        public Args(JsonElement e) => _e = e;
        private JsonElement? Get(string n) => _e.ValueKind == JsonValueKind.Object && _e.TryGetProperty(n, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
        public string? Text(string n) => Get(n) is not { } v ? null : v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() is { Length: > 0 } t ? t : null : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : throw new Refusal($"{n} has to be text.");
        public string Need(string n) => Text(n) ?? throw new Refusal($"{n} is missing.");
        public double? Number(string n) => Get(n) is not { } v ? null : v.ValueKind == JsonValueKind.Number ? v.GetDouble() : v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : throw new Refusal($"{n} has to be a number.");
        public bool? Flag(string n) => Get(n) is not { } v ? null : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new Refusal($"{n} has to be true or false.");
        public List<Args> Items(string n) => Get(n) is not { } v ? new() : v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Object ? new Args(x) : throw new Refusal($"Each of {n} has to be an object.")).ToList() : throw new Refusal($"{n} has to be a list.");
        public List<string> Texts(string n) => Get(n) is not { } v ? new() : v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()!.Trim() : throw new Refusal($"Each of {n} has to be text.")).Where(t => t.Length > 0).ToList() : v.ValueKind == JsonValueKind.String ? new() { v.GetString()!.Trim() } : throw new Refusal($"{n} has to be a list.");
    }

    private static string N(double? v, string f = "0.##") => v is double x ? x.ToString(f, CultureInfo.InvariantCulture) : "";
    private static string Stamp(DateTime t) => t.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ what leaves the PC

    private static readonly Regex Vin = new(@"(?<![A-Za-z0-9])(?=[A-HJ-NPR-Z0-9]*[0-9])(?=[A-HJ-NPR-Z0-9]*[A-HJ-NPR-Z])[A-HJ-NPR-Z0-9]{17}(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex VinEnd = new(@"\bVIN\b[\s:#.]*(?:(?:ending|ends|end|last|number|no|is|in|with|digits|\d)\b[\s:#.]*){0,4}\b(?=[A-Z0-9]*\d)[A-Z0-9]{6,8}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Folder = new(@"[A-Za-z]:[\\/]+Users[\\/]+[^\\/\r\n""'`<>|:*?]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Mail = new(@"[\w.+-]+@[\w-]+\.[\w.-]+", RegexOptions.CultureInvariant);

    /// <summary>Takes out what mustn't leave the PC: VINs, the user's own folder name and mail addresses. Everything sent goes through here.</summary>
    public static string Clean(string text) =>
        Mail.Replace(Folder.Replace(Vin.Replace(VinEnd.Replace(text, "VIN (left out)"), "(VIN left out)"), "~"), "(address left out)");

    // ------------------------------------------------------------ limits in words

    /// <summary>The limits <see cref="AiLimits"/> holds changes to, so the guide can't say one thing and RayTuned do another.</summary>
    private static string Rules() => $"""
        ## What RayTuned lets you change

        RayTuned checks every proposal against these limits, whatever the reason given. Steps are measured from the tune as it was last saved.

        - Only on a 2015–2021 WRX (2.0 L). For any other car, read and explain, and leave changes to the user.
        - One job per revision, and only these tables: MAF Sensor Scaling; Primary Open Loop Fueling and Open Loop Delay Load Threshold; Primary Ignition
          and Knock Correction Advance Max; Target Boost, Boost Limit, Overboost Limit, Wastegate Duty Initial and Maximum, Boost Proportional and the
          two Boost Integral Steps.
        - Taking power out (less timing, less boost, richer) is allowed at any time, up to {N(AiLimits.TimingCutDeg)}° of timing at once.
        - Adding any (more timing or boost, leaner) needs logs of this very revision: recorded after it was saved, {LogVerdict.PullsNeeded} clean pulls between them, and no log
          of it that says fix first or stop. It also needs at least {AiLimits.MinSamples} full-throttle readings in or beside each cell, with no timing pulled there.
        - Timing: at most +{N(AiLimits.TimingStepDeg, "0.0")}°, with Primary Ignition and Knock Correction Advance Max added together. Never rising with load along a row.
        - Boost: at most +{N(AiLimits.BoostStepPsi, "0.0")} psi, up to {N(AiLimits.BoostTopPsi, "0")} psi. Duty: at most +{N(AiLimits.DutyStep)} points, and only where boost is short of target. Nothing raised below {N(AiLimits.BoostFromRpm)} rpm.
          Boost Limit at most 0.5 psi over the target, Overboost Limit no higher than it.
        - Fuel: at most {N(AiLimits.RicherStepAfr, "0.0")} AFR richer, down to {N(AiLimits.RichestAfr, "0.0")}. Leaner only with a separate wideband, at most {N(AiLimits.LeanerStepAfr, "0.0")} AFR, and no leaner than {N(AiLimits.LeanestLoadedAfr, "0.0")} under load.
        - MAF: at most {N(AiLimits.MafStepPct)}%, in line with the fuel trims in the log, always rising, with neighbours within {N(AiLimits.MafEdgePct)} points of each other. Nothing above {N(AiLimits.MafCruiseVolts, "0.0")} V
          without a separate wideband.
        """;

    // ------------------------------------------------------------ the tune

    /// <summary>When the open tune was saved: the file's date, or the first time the history saw exactly this ROM, whichever is earlier.</summary>
    internal static DateTime? SavedAt(AiState s)
    {
        if (s.Doc is not { } doc) return null;
        DateTime? t = null;
        try { if (File.Exists(doc.FilePath)) t = File.GetLastWriteTime(doc.FilePath); } catch { }
        if (s.History?.FirstSeen(doc.SavedFile) is { } h && (t == null || h < t)) t = h;
        return t;
    }

    /// <summary>Another tune of this calibration that was written to the car after the open one was saved and before <paramref name="when"/>.</summary>
    private static string? OtherAt(AiState s, DateTime when)
    {
        if (s.Doc is not { } d || SavedAt(s) is not { } saved || s.History is not { } h) return null;
        var last = h.Cars().Where(c => c.Key != "sim").SelectMany(c => c.Entries).Where(e => e.Kind == HistoryKind.Written && e.CalId == Cal(d) && e.When >= saved && e.When <= when).MaxBy(e => e.When);
        return last == null || last.Sha == TuneHistory.HashOf(d.SavedFile) ? null : Path.GetFileName(last.File) is { Length: > 0 } n ? n : "another tune";
    }

    private static string Cal(TuneDocument d) => (d.Status.CalId ?? d.Definition.RomId.XmlId).Trim();

    private string Summary(AiState s)
    {
        var b = new StringBuilder();
        if (s.Doc is not { } d) return "No tune is open in RayTuned. Ask the user to open the car's current tune, the one it's running now. You can still use list_logs, review_log and owner_notes.";
        var saved = SavedAt(s);
        b.AppendLine($"Open tune: {Path.GetFileName(d.FilePath)}, for a {d.Definition.RomId.CarText}, calibration {Cal(d)}.");
        b.AppendLine($"Saved: {(saved is { } t ? Stamp(t) : "not as a file yet")}. {(d.HasDifferences ? "It has changes that aren't saved yet." : "No unsaved changes.")}");
        b.AppendLine(d.Status.Kind == RomKind.Unverified ? "RayTuned has no factory ROM of this calibration, so \"stock\" below means the file as it was opened." : d.Status.Kind == RomKind.Stock ? "It is the factory ROM." : "RayTuned compares it with the factory ROM of the same calibration.");
        b.AppendLine();
        b.AppendLine("The car, as the owner filled it in:");
        void Part(string name, string v) => b.AppendLine($"- {name}: {(string.IsNullOrWhiteSpace(v) ? "not filled in, so ask" : v.Trim())}");
        Part("Fuel", s.Car.Fuel); Part("Intake", s.Car.Intake); Part("Boost solenoid", s.Car.Solenoid); Part("J-pipe", s.Car.JPipe); Part("Intercooler", s.Car.Intercooler); Part("Injectors", s.Car.Injectors);
        b.AppendLine($"- Separate wideband: {(s.Car.Wideband ? "yes" : "no")}");
        if (!string.IsNullOrWhiteSpace(s.Car.Other)) b.AppendLine($"- Also: {s.Car.Other.Trim()}");
        b.AppendLine(s.NotesFile != null ? "The owner shares a notes file: read it with owner_notes." : "The owner hasn't shared a notes file.");
        b.AppendLine();

        if (d.MapsOn) b.AppendLine($"Map switching is on. {(d.MapsToPick > 1 ? $"The driver picks one of {d.MapsToPick} maps by holding the cruise Cancel button. The plain table names are map 1; names that end in [Map 2]{(d.MapsToPick > 2 ? " and so on belong to the other maps" : " are map 2")}." : "The plain table names are map 1, the only one the driver can pick.")} You can read those but not change them{(d.MapSwitching!.Automatic ? "" : ", or the launch control settings")}. A log doesn't say which map it was driven on, so ask before you use one.\n");
        if (d.Flex is { } flex) b.AppendLine($"Flex fuel is on. The ECU reads the ethanol content, gives the engine the fuel that mixture needs, and mixes the driver's map with the ethanol map, whose table names end in [Ethanol]. It starts to mix at {flex.Start}% ethanol and uses the ethanol map alone from {flex.Full}%; above {flex.Limit}% it goes back to the driver's map. You can read those tables but not change them. A log doesn't say how much ethanol was in the tank, so ask before you judge timing, boost or fueling from one.\n");
        if (d.LaunchOn) b.AppendLine($"Launch control is on: stopped, with the clutch in and the pedal down, it cuts cylinders to hold {d.Launch!.Read(d.Work).Rpm:N0} rpm. Don't read those parts of a log as a pull. You can read its settings but not change them.\n");
        if (d.RollingOn) b.AppendLine($"Launch control is on: stopped, with the clutch in and the pedal down, it cuts cylinders to hold {d.Rolling!.Read(d.Work).Rpm:N0} rpm and pulls timing to build boost. You can read its settings but not change them.\n");
        if (d.PhoneRpm) b.AppendLine($"A phone can set another launch rpm{(d.OnePhoneRpm ? ", the same for every map" : d.MapsOn ? " for each map" : "")}, from {AddedCode.LowestPhoneRpm:N0} to {AddedCode.HighestPhoneRpm:N0}, without changing the ROM. So a launch in a log may hold an rpm that isn't in the Launch RPM table.\n");
        if (d.RollingWorks) b.AppendLine("Rolling launch is on: in gear, with the pedal down and the cruise Cancel button held, it cuts cylinders to hold the rpm the engine was at, and pulls timing to build boost. That lasts a few seconds at most. In a log it looks like a full-throttle pull whose rpm stops climbing, with very late timing. Don't read those parts as a pull, or as knock.\n");
        if (d.LightState == FeatureState.On) b.AppendLine($"The {d.Light!.Name} is on: the check engine light flashes while {d.Light.Word} is under 1.00, and three times after each engine start. It stores no code. A misfire bad enough to hurt the catalytic converter flashes the light the same way, so if the owner saw it flash, look at {d.Light.Word} and at misfires in the log. You can't change it.\n");
        if (d.PopsNow is { } pops && d.Pops!.Levels.FirstOrDefault(l => l.Level == pops) is { } p) b.AppendLine($"{PopsAndBangs.Name} is set to {pops}: {(d.Pops is BrzPops { Automatic: true } ? "" : "with a warm engine, ")}after a lift from {p.From:N0} rpm or more the fuel stays on for {p.Seconds:0.0} s and is fired at about {p.Timing}°, so it burns in the exhaust. In a log that's very late timing with the pedal at 0. Don't read it as knock or as a fault. You can't change it.\n");
        if (d.GearLimits is { } gears && d.IsChanged(gears)) b.AppendLine($"Boost by gear is in use: {gears.Name} holds torque, and with it the boost target, lower in some gears. Read that table before you judge a pull, because a target boost under the Target Boost table's full-load numbers can be meant. You can't change it.\n");
        var changed = d.ChangedTables();
        b.AppendLine(changed.Count == 0 ? "No table differs from stock." : $"Tables that differ from stock ({changed.Count}): {string.Join("; ", changed.Take(60))}{(changed.Count > 60 ? "; and more" : "")}.");
        var warn = TuneChecks.Run(d);
        if (warn.Count > 0) { b.AppendLine("RayTuned's own warnings about this tune, compared with stock:"); foreach (var w in warn) b.AppendLine("- " + w); }
        b.AppendLine();

        if (AiLimits.WhyNot(d) is { } no) { b.AppendLine(no); return b.ToString(); }
        var logs = OfThis(s, d, saved);
        var bad = logs.Where(l => l.Verdict.Bad).ToList();
        int clean = logs.Where(l => !l.Verdict.Bad).Sum(l => l.Verdict.CleanPulls);
        b.AppendLine("What may be changed now:");
        b.AppendLine("- Taking power out: yes.");
        b.AppendLine("- Adding any: " + (bad.Count > 0 ? $"no. {bad[0].Name} says \"{bad[0].Verdict.Title}\": {bad[0].Verdict.Reasons.FirstOrDefault()}"
            : clean >= LogVerdict.PullsNeeded ? $"where the logs allow it. This revision has {clean} clean pulls."
            : $"no. It takes {LogVerdict.PullsNeeded} clean pulls logged on this revision, and there {(clean == 1 ? "is 1" : $"are {clean}")} so far."));
        if (Waiting is { } w2) b.AppendLine($"- Proposal {w2.Number} ({w2.Summary}) is still waiting for the user. A new one takes its place.");
        b.AppendLine("Tables you may change, one of these groups at a time:");
        foreach (var g in AiLimits.Allowed(d).GroupBy(AiLimits.KindOf)) b.AppendLine($"- {AiLimits.Name(g.Key)}: {string.Join("; ", g)}");
        return b.ToString();
    }

    private static string ListTables(TuneDocument d, string? search)
    {
        var all = d.Definition.Tables.GroupBy(t => t.Name).Select(g => g.First()).ToList();
        var changed = d.ChangedTables().ToHashSet();
        var allowed = AiLimits.WhyNot(d) == null ? AiLimits.Allowed(d).ToHashSet() : new();
        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var show = (words.Length > 0 ? all.Where(t => words.All(w => (t.Name + " " + t.Category).Contains(w, StringComparison.OrdinalIgnoreCase))) : all.Where(t => allowed.Contains(t.Name) || changed.Contains(t.Name))).ToList();
        if (show.Count == 0) return words.Length > 0 ? $"No table has \"{search}\" in its name. There are {all.Count} tables in all." : $"Nothing differs from stock. There are {all.Count} tables: use search to find one.";
        var b = new StringBuilder($"{show.Count} of {all.Count} tables{(show.Count > 250 ? ", the first 250 shown. Search for something narrower" : "")}. * differs from stock, + you may change it.\n");
        foreach (var g in show.Take(250).GroupBy(t => (t.Category ?? "").Replace("//", ", ")))
        {
            b.AppendLine($"\n{(g.Key.Length > 0 ? g.Key : "Other")}");
            foreach (var t in g) b.AppendLine($"- {t.Name}{(changed.Contains(t.Name) || allowed.Contains(t.Name) ? " " : "")}{(changed.Contains(t.Name) ? "*" : "")}{(allowed.Contains(t.Name) ? "+" : "")}");
        }
        return b.ToString();
    }

    private static RomTable TableNamed(TuneDocument d, string name)
    {
        var def = d.Definition.Tables.FirstOrDefault(t => t.Name == name) ?? d.Definition.Tables.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (def == null)
        {
            var near = d.Definition.Tables.Select(t => t.Name).Distinct().Where(n => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => n.Contains(w.Trim('(', ')', ','), StringComparison.OrdinalIgnoreCase))).Take(8).ToList();
            throw new Refusal($"There's no table called \"{name}\".{(near.Count > 0 ? " Did you mean: " + string.Join("; ", near) + "?" : " Use list_tables with search to find it.")}");
        }
        if (d.IsSwitch(def)) throw new Refusal(d.Switch(def.Name) is { } w && w.Current(d.Work) is var i && i >= 0 ? $"{def.Name} is a switch, set to \"{w.Options[i].Name}\"." : $"{def.Name} is a switch that RayTuned can't read.");
        return d.Table(def.Name) ?? throw new Refusal($"{def.Name} can't be opened: {d.TableError(def.Name)}");
    }

    /// <summary>The bytes of a version the AI names.</summary>
    private static (byte[] Rom, string Name) Version(AiState s, TuneDocument d, string v)
    {
        switch (v.ToLowerInvariant())
        {
            case "now": return (d.Work, "now");
            case "saved": return (d.Comparable(d.Saved), "as last saved");
            case "stock": return (d.Reference, d.Status.Kind == RomKind.Unverified ? "as opened (no factory ROM is known)" : "stock");
        }
        var e = s.History?.Find(v) ?? throw new Refusal($"There's no version \"{v}\". Use now, saved, stock or an id from car_history.");
        if (e.CalId != Cal(d)) throw new Refusal($"Version {v} is for calibration {e.CalId}, not {Cal(d)}, so its cells don't line up.");
        var rom = s.History!.Rom(e);
        return rom != null && rom.Length == d.Work.Length ? (d.Comparable(rom), $"in {Path.GetFileName(e.File)}, {Stamp(e.When)}") : throw new Refusal($"The copy of version {v} is gone.");
    }

    private static string ReadTable(AiState s, string name, string version, string? against)
    {
        var d = Tune(s);
        var t = TableNamed(d, name);
        var (rom, called) = Version(s, d, version);
        var v = t.Codec.Read(rom);
        var b = new StringBuilder();
        var kind = AiLimits.KindOf(t.Name);
        b.AppendLine($"{t.Name}, {called}. Values in {(t.Codec.Units.Length > 0 ? t.Codec.Units : "no unit")}, {t.Rows} row{(t.Rows == 1 ? "" : "s")} by {t.Cols} column{(t.Cols == 1 ? "" : "s")}.");
        b.AppendLine($"The smallest step the ROM can store is about {N(t.Codec.SmallestStep(v[v.Length / 2]), "0.####")}. {(kind != AiKind.None && AiLimits.WhyNot(d) == null ? $"You may change it, as part of {AiLimits.Name(kind)}." : "You can't change this one.")}");
        if (!string.IsNullOrWhiteSpace(t.Def.Description)) b.AppendLine(Regex.Replace(t.Def.Description.Trim(), @"\s+", " "));
        b.AppendLine();
        Grid(b, t, rom, (r, c) => t.Codec.Format(v[t.Index(r, c)]));
        if (against != null)
        {
            var (other, otherName) = Version(s, d, against);
            var o = t.Codec.Read(other);
            var diff = Enumerable.Range(0, v.Length).Where(i => Math.Abs(v[i] - o[i]) > 1e-9).ToHashSet();
            b.AppendLine(diff.Count == 0 ? $"\nIt's the same {otherName}." : $"\nDifference from the table {otherName}, in the {diff.Count} cell{(diff.Count == 1 ? "" : "s")} that changed:\n");
            if (diff.Count > 0) Grid(b, t, rom, (r, c) => diff.Contains(t.Index(r, c)) ? AiLimits.Signed(v[t.Index(r, c)] - o[t.Index(r, c)], 3) : ".", (r, c) => diff.Contains(t.Index(r, c)));
        }
        return b.ToString();
    }

    private static string AxisName(TableAxis? a) => a == null ? "" : a.Units.Length > 0 && !a.Name.Contains(a.Units) ? $"{a.Name} ({a.Units})" : a.Name;

    /// <summary>A table as text, one row a line, tabs between. <paramref name="keep"/> leaves out rows and columns with nothing in them.</summary>
    private static void Grid(StringBuilder b, RomTable t, byte[] rom, Func<int, int, string> cell, Func<int, int, bool>? keep = null)
    {
        string[] x = t.X?.Labels(rom) ?? Array.Empty<string>(), y = t.Y?.Labels(rom) ?? Array.Empty<string>();
        var rows = Enumerable.Range(0, t.Rows).Where(r => keep == null || Enumerable.Range(0, t.Cols).Any(c => keep(r, c))).ToList();
        var cols = Enumerable.Range(0, t.Cols).Where(c => keep == null || Enumerable.Range(0, t.Rows).Any(r => keep(r, c))).ToList();
        if (t.Cells == 1) { b.AppendLine(cell(0, 0)); return; }
        b.AppendLine(t.X != null ? $"Rows: {AxisName(t.Y)}. Columns: {AxisName(t.X)}." : $"Rows: {AxisName(t.Y)}.");
        if (t.X != null) b.AppendLine("\t" + string.Join("\t", cols.Select(c => c < x.Length ? x[c] : $"{c + 1}")));
        foreach (int r in rows) b.AppendLine((r < y.Length ? y[r] : $"{r + 1}") + "\t" + string.Join("\t", cols.Select(c => cell(r, c))));
    }

    // ------------------------------------------------------------ logs

    /// <summary>The logs by the names the AI knows them by. Two files with one name get a number.</summary>
    private static List<(string Name, string Path)> Named(AiState s)
    {
        var list = new List<(string, string)>();
        foreach (var p in s.Logs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(p), use = name;
            for (int i = 2; list.Any(l => l.Item1.Equals(use, StringComparison.OrdinalIgnoreCase)); i++) use = $"{name} ({i})";
            list.Add((use, p));
        }
        return list;
    }

    private AiLog LogNamed(AiState s, string name)
    {
        var all = Named(s);
        var hit = all.FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (hit.Path == null) hit = all.FirstOrDefault(l => DataLogger.NameOf(l.Name).Equals(DataLogger.NameOf(Path.GetFileName(name)), StringComparison.OrdinalIgnoreCase));
        if (hit.Path == null) throw new Refusal($"There's no log called \"{name}\". {(all.Count == 0 ? "RayTuned has no logs yet." : "Use list_logs to see them. To add one from somewhere else, the user opens it on RayTuned's Logs page.")}");
        return Load(s, hit.Name, hit.Path) ?? throw new Refusal($"{hit.Name} can't be read as a log.");
    }

    private AiLog? Load(AiState s, string name, string path) => Load(name, path) is { } l ? l with { Other = OtherAt(s, l.When) } : null;

    private AiLog? Load(string name, string path)
    {
        try
        {
            var f = new FileInfo(path);
            if (_cache.TryGetValue(path, out var c) && c.Size == f.Length && c.Written == f.LastWriteTimeUtc) return c.Log with { Name = name };
            var data = LoggedData.Load(path);
            if (data.RowCount == 0) return null;
            if (_cache.Count >= 12) _cache.Remove(_cache.Keys.First());
            var log = new AiLog(name, LogVerdict.TimeOf(path), LogMeta.ForCsv(path)?.CalId is { Length: > 0 } cal ? cal : null, data, LogVerdict.Of(data));
            _cache[path] = (f.Length, f.LastWriteTimeUtc, log);
            return log;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or FormatException) { return null; }
    }

    /// <summary>The logs recorded since this tune was saved, on its calibration as far as they say. Newest first.</summary>
    private List<AiLog> OfThis(AiState s, TuneDocument d, DateTime? saved) =>
        saved is not { } t ? new() : Named(s).Where(l => LogVerdict.TimeOf(l.Path) >= t && (LogMeta.ForCsv(l.Path)?.CalId is not { Length: > 0 } c || c.Trim() == Cal(d)))
            .OrderByDescending(l => LogVerdict.TimeOf(l.Path)).Take(12).Select(l => Load(s, l.Name, l.Path)).OfType<AiLog>().Where(l => l.Other == null).ToList();

    private string ListLogs(AiState s)
    {
        var all = Named(s).OrderByDescending(l => LogVerdict.TimeOf(l.Path)).ToList();
        if (all.Count == 0) return "RayTuned has no logs yet. The user records one there with Record, or opens one from the phone app or another tool on the Logs page.";
        var saved = SavedAt(s);
        var mine = s.Doc is { } d ? OfThis(s, d, saved).ToDictionary(l => l.Name) : new();
        var b = new StringBuilder($"{all.Count} log{(all.Count == 1 ? "" : "s")}, newest first{(all.Count > 40 ? ", the first 40 shown" : "")}. To add one from somewhere else, the user opens it on RayTuned's Logs page.\n");
        foreach (var (name, path) in all.Take(40))
        {
            var cal = LogMeta.ForCsv(path)?.CalId;
            b.Append($"- {name}, recorded {Stamp(LogVerdict.TimeOf(path))}");
            if (cal is { Length: > 0 }) b.Append($", on {cal}");
            if (string.Equals(path, s.LogOnTables, StringComparison.OrdinalIgnoreCase)) b.Append(", shown on the tables now");
            if (mine.TryGetValue(name, out var l)) b.Append($". Since this revision was saved: {l.Verdict.Title}");
            else if (saved is { } since && LogVerdict.TimeOf(path) >= since && OtherAt(s, LogVerdict.TimeOf(path)) is { } o) b.Append($". Of {o}, not the open tune");
            else if (s.Doc != null && saved is { } t) b.Append(LogVerdict.TimeOf(path) < t ? ". Before this revision was saved" : cal is { Length: > 0 } && cal.Trim() != Cal(s.Doc) ? ". Another calibration" : ". Can't be read, or empty");
            b.AppendLine();
        }
        return b.ToString();
    }

    private string Review(AiState s, AiLog l)
    {
        var v = l.Verdict;
        var d = l.Data;
        var b = new StringBuilder();
        b.AppendLine($"{l.Name}, recorded {Stamp(l.When)}. {d.RowCount} rows over {N(d.TimeS[^1] - d.TimeS[0], "0")} seconds.{(d.Source.Tool is { Length: > 0 } tool ? $" From {tool}." : "")}");
        if (s.Doc is { } doc && SavedAt(s) is { } saved)
            b.AppendLine(l.CalId != null && l.CalId.Trim() != Cal(doc) ? $"It was recorded on calibration {l.CalId}, and the open tune is {Cal(doc)}, so it says nothing about this tune."
                : l.When < saved ? $"It was recorded before the open tune was saved ({Stamp(saved)}), so it shows an earlier revision."
                : l.Other != null ? $"It was recorded with {l.Other} in the car, not the open tune."
                : "It was recorded after the open tune was saved." + (l.CalId == null ? " It doesn't say which calibration the car had, so check with the user that this tune was in the car." : ""));
        b.AppendLine();
        b.AppendLine("Verdict: " + v.Title);
        foreach (var r in v.Reasons) b.AppendLine("- " + r);
        if (v.Missing.Count > 0) b.AppendLine($"Not in this log: {string.Join(", ", v.Missing)}.");
        b.AppendLine();
        b.AppendLine(v.Pulls.Count == 0 ? "No full pull was found (at least 1.5 seconds and 1,500 rpm at full throttle)." : $"Full-throttle pulls ({v.CleanPulls} of {v.Pulls.Count} clean):");
        foreach (var p in v.Pulls)
            b.AppendLine($"- {N(p.Pull.StartS, "0.0")} to {N(p.Pull.EndS, "0.0")} s, {N(p.Pull.RpmStart, "0")} to {N(p.Pull.RpmEnd, "0")} rpm: {(p.Clean ? "clean" : "doesn't count, " + p.Why)}. Peak boost {N(p.PeakBoost, "0.0")} psi, lambda {N(p.RichestLambda, "0.00")} to {N(p.LeanestLambda, "0.00")}, worst knock correction {N(p.WorstKnock, "0.00")}°, coolant {N(p.CoolantF, "0")} °F, intake air {N(p.IntakeF, "0")} °F.");
        if (v.Knock.Count > 0)
        {
            b.AppendLine("\nKnock corrections at full throttle:");
            foreach (var k in v.Knock.Take(30)) b.AppendLine($"- {N(k.Deg, "0.00")}° {(k.Learned ? "FLKC" : "FBKC")} at {N(k.TimeS, "0.0")} s, {N(k.Rpm, "0")} rpm, {N(k.Load, "0.00")} g/rev, {N(k.Boost, "0.0")} psi, firing {N(k.Timing, "0.0")}°.");
        }
        var rep = LogAnalyzer.Analyze(d);
        b.AppendLine("\nRayTuned's log check of the whole drive: " + rep.Summary);
        foreach (var i in rep.Insights) b.AppendLine($"- {i.Title}. {i.Detail}{(i.TimeS is double t ? $" ({N(t, "0.0")} s)" : "")}");
        foreach (var c in rep.Checks.Where(c => c.State == CheckState.Skipped)) b.AppendLine($"- Not checked: {c.Name}. {c.Note}.");
        if (d.RowCount > 0 && v.Pulls.Count > 0 && v.Pulls.Max(p => p.IntakeF) is double iat && iat < 65) b.AppendLine($"\nThe intake air was {N(iat, "0")} °F at most. Warm weather leaves less room than this.");
        return b.ToString();
    }

    private static string ReadLog(AiLog l, Args a)
    {
        var d = l.Data;
        double from = a.Number("from_s") ?? 0, to = a.Number("to_s") ?? d.TimeS[^1];
        int max = (int)Math.Clamp(a.Number("max_rows") ?? 120, 1, 400);
        bool wide = a.Flag("full_throttle_only") ?? false;
        var names = a.Texts("channels");
        var use = (names.Count > 0 ? names : Usual.ToList()).Select(n => LogChannels.FirstOrDefault(c => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) ?? throw new Refusal($"There's no channel called \"{n}\". Use: {string.Join(", ", LogChannels.Select(c => c.Name))}.")).Distinct().ToList();
        var rows = Enumerable.Range(0, d.RowCount).Where(r => d.TimeS[r] >= from && d.TimeS[r] <= to && (!wide || d.IsWideOpen(r))).ToList();
        if (rows.Count == 0) return $"No rows between {N(from)} and {N(to)} s{(wide ? " at full throttle" : "")}. The log runs from {N(d.TimeS[0])} to {N(d.TimeS[^1])} s.";
        var gone = use.Where(c => !rows.Any(r => c.Read(d, r) != null)).ToList();
        use = use.Except(gone).ToList();
        int step = (rows.Count + max - 1) / max;
        var b = new StringBuilder($"{l.Name}, {N(from)} to {N(to)} s: {rows.Count} rows{(step > 1 ? $", shown as every {step}th, with the worst knock and {d.DamWord} of the {step} each stands for" : "")}.{(gone.Count > 0 ? $" Not in the log: {string.Join(", ", gone.Select(c => c.Name))}." : "")}\n");
        b.AppendLine("time_s\t" + string.Join("\t", use.Select(c => c.Name)));
        for (int i = 0; i < rows.Count; i += step)
        {
            var some = rows.GetRange(i, Math.Min(step, rows.Count - i));
            b.AppendLine(N(d.TimeS[rows[i]], "0.00") + "\t" + string.Join("\t", use.Select(c => N(c.Worst ? some.Select(r => c.Read(d, r)).Min() : c.Read(d, rows[i]), c.Format))));
        }
        return b.ToString();
    }

    private static string OnTable(TuneDocument d, AiLog l, string table, string channel, bool wide)
    {
        var t = TableNamed(d, table);
        var ch = LogChannels.FirstOrDefault(c => c.Name.Equals(channel, StringComparison.OrdinalIgnoreCase)) ?? throw new Refusal($"There's no channel called \"{channel}\". Use: {string.Join(", ", LogChannels.Select(c => c.Name))}.");
        var loc = new CellLocator(t, d.Work);
        if (!loc.CanTrace) throw new Refusal($"A log can't be laid over {t.Name}, because its axes aren't in logs.");
        if (loc.Needs().Where(r => !l.Data.Has(r)).ToList() is { Count: > 0 } no) throw new Refusal($"{l.Name} doesn't have what {t.Name} is looked up by: {string.Join(", ", no)}.");
        var g = new CellGrid(t.Rows, t.Cols);
        for (int r = 0; r < l.Data.RowCount; r++)
            if ((!wide || l.Data.IsWideOpen(r)) && loc.Locate(x => l.Data.Get(x, r)) is { } c) g.Add(c.Row, c.Col, ch.Read(l.Data, r));
        if (g.TotalSamples == 0) return $"{l.Name} has no {(wide ? "full-throttle " : "")}readings on {t.Name}.";
        var b = new StringBuilder($"{l.Name} on {t.Name}{(wide ? ", full throttle only" : "")}. Each cell: the {(ch.Worst ? "lowest" : "average")} {ch.Name}, then how many readings. Cells the engine never ran in are left empty.\n\n");
        Grid(b, t, d.Work, (r, c) => g.Count(r, c) == 0 ? "" : $"{(double.IsFinite(g.Mean(r, c)) ? N(ch.Worst ? g.Min(r, c) : g.Mean(r, c), ch.Format) : "?")} ({g.Count(r, c)})", (r, c) => g.Count(r, c) > 0);
        return b.ToString();
    }

    private static string Suggest(TuneDocument d, AiLog l, string table)
    {
        var t = TableNamed(d, table);
        if (AutoTune.KindOf(t) == AutoTuneKind.None) throw new Refusal($"RayTuned works out changes from a log only for MAF Sensor Scaling and Primary Ignition. {t.Name} holds a goal somebody chose, and a log can't say what that should be.");
        var r = AutoTune.Suggest(t, d.Saved, l.Data);
        var b = new StringBuilder($"{t.Name} from {l.Name}: {r.Message}\n");
        foreach (var c in r.Changes.Where(c => c.Changed && Math.Abs(r.Kind == AutoTuneKind.MafScaling ? c.ChangePct : c.Delta) >= 0.05))
            b.AppendLine($"- {AiLimits.Cell(t, d.Work, t.Index(c.Row, c.Col))}: {t.Codec.Format(c.Current)} to {t.Codec.Format(c.Suggested)} ({(r.Kind == AutoTuneKind.MafScaling ? $"{AiLimits.Signed(c.ChangePct)}%" : $"{AiLimits.Signed(c.Delta)}°")}, {(c.Blended ? "blended in" : $"{c.Samples} readings")})");
        return b.ToString();
    }

    // ------------------------------------------------------------ history

    private string HistoryOf(AiState s)
    {
        var d = Tune(s);
        var cal = Cal(d);
        var list = s.History?.Cars().Where(c => c.Key != "sim").SelectMany(c => c.Entries).Where(e => e.CalId == cal && !e.Simulated).OrderByDescending(e => e.When).Take(30).ToList() ?? new();
        if (list.Count == 0) return "RayTuned has no history for this calibration yet. Tunes made before, or flashed with the phone app, may be in the owner's notes: try owner_notes, or ask.";
        var logs = Named(s).Select(l => (l.Name, l.Path, When: LogVerdict.TimeOf(l.Path))).Where(l => LogMeta.ForCsv(l.Path)?.CalId is not { Length: > 0 } c || c.Trim() == cal).ToList();
        var b = new StringBuilder($"Versions of the tune for {cal}, newest first. Use an id with read_table to see or compare a table.\n");
        DateTime? next = null;
        foreach (var e in list)
        {
            if (e.Changes == null) try { s.History!.WorkOut(e, rom => RomLayout.For(rom)?.CalId(rom)?.Trim() == cal ? d.Definition : null, s.Stock); } catch (Exception x) when (x is InvalidDataException or IOException) { }
            string what = e.Kind switch { HistoryKind.Read => "read from the car", HistoryKind.Written => "written to the car", HistoryKind.Failed => "a write that failed", _ => "saved" };
            b.AppendLine($"\n{Path.GetFileName(e.File)}, {what} {Stamp(e.When)} (id {e.Id[..8]}){(e.Sha == TuneHistory.HashOf(d.SavedFile) ? ". This is the open tune" : "")}");
            if (e.Note.Length > 0) b.AppendLine("  Note: " + e.Note.Replace("\n", " "));
            if (e.Changes is { } ch) b.AppendLine(ch.Count == 0 ? $"  Same as {e.Against}." : $"  Changed from {e.Against}: " + string.Join("; ", ch.Take(14).Select(c => c.Text.Length > 0 ? $"{c.Table} ({c.Text})" : $"{c.Table} ({c.Cells} cell{(c.Cells == 1 ? "" : "s")}, most {AiLimits.Signed(c.Largest, 3)} {c.Units})")) + (ch.Count > 14 ? $"; and {ch.Count - 14} more" : "") + ".");
            if (e.Kind is HistoryKind.Written)
            {
                foreach (var l in logs.Where(l => l.When >= e.When && (next == null || l.When < next)).OrderBy(l => l.When).Take(6))
                    if (Load(l.Name, l.Path) is { } log) b.AppendLine($"  Log {log.Name}: {log.Verdict.Title}.{(log.Verdict.Bad ? " " + log.Verdict.Reasons.FirstOrDefault() : "")}");
                next = e.When;
            }
        }
        return b.ToString();
    }

    private static string Notes(AiState s)
    {
        if (s.NotesFile is not { } f) return "The owner hasn't shared a notes file. They can pick one in RayTuned, under Options, AI helper.";
        if (!File.Exists(f)) throw new Refusal("The owner's notes file isn't there any more. They can pick it again in RayTuned, under Options, AI helper.");
        if (new FileInfo(f).Length > 2_000_000) throw new Refusal("The owner's notes file is too big to read. It should be a plain text file.");
        var text = File.ReadAllText(f);
        if (text.Contains('\0')) throw new Refusal("The owner's notes file isn't plain text.");
        const int most = 60_000;
        return $"The owner's notes ({Path.GetFileName(f)}). They're what the owner wrote about the car: go by them for what was done and what happened, and by the guide and the logs for what to do next.\n\n" + (text.Length > most ? text[..most] + "\n(The rest is left out: it's too long.)" : text);
    }

    // ------------------------------------------------------------ proposals

    private string Propose(string client, AiState s, Args a)
    {
        // Being asked for the guide isn't proof that it arrived, so there's a code at the end of it.
        if (!SentGuide(client) || a.Text("guide_code") != _code)
            throw new Refusal($"Read the guide first: call read_guide{(GuideParts is > 1 and var n ? $", all {n} parts of it" : "")}. It holds the limits a change has to keep to, and at the end the code to give as guide_code. If the guide doesn't reach you, tell the user, and don't suggest changes to the tune.");
        if (s.Writing) throw new Refusal("RayTuned is writing to the car right now. Wait until the user says it's finished.");
        var d = Tune(s);
        var summary = a.Need("summary");
        var items = a.Items("changes");
        if (items.Count == 0) throw new Refusal("changes is empty.");

        var changes = new List<AiTableChange>();
        foreach (var g in items.GroupBy(i => TableNamed(d, i.Need("table")).Name))
        {
            var t = d.Table(g.Key)!;
            var now = t.Codec.Read(d.Work);
            var v = (double[])now.Clone();
            foreach (var e in g.SelectMany(i => i.Items("edits") is { Count: > 0 } l ? l : throw new Refusal($"{t.Name}: edits is empty."))) Edit(t, d.Work, v, e);
            var cells = new List<AiCell>();
            for (int i = 0; i < v.Length; i++)
            {
                if (v[i].Equals(now[i])) continue;
                double q;
                try { q = t.Codec.Quantize(v[i]); } catch (ArgumentException x) { throw new Refusal($"{t.Name}, {AiLimits.Cell(t, d.Work, i)}: {x.Message}"); }
                if (Math.Abs(q - now[i]) > 1e-9) cells.Add(new(i, now[i], q));
            }
            if (cells.Count > 0) changes.Add(new(t.Name, string.Join(" ", g.Select(i => i.Need("reason")).Distinct()), cells));
        }
        if (changes.Count == 0) throw new Refusal("This wouldn't change anything: the cells already hold those values, or the step is smaller than the ROM can store. read_table gives the smallest step.");

        var evidence = a.Texts("evidence_logs").Select(n => LogNamed(s, n)).DistinctBy(l => l.Name).ToList();
        var saved = SavedAt(s);
        var ruling = AiLimits.Judge(d, changes, s.Car, saved, evidence, OfThis(s, d, saved));
        if (!ruling.Ok) throw new Refusal($"RayTuned didn't take this change, and the user hasn't seen it:\n{string.Join("\n", ruling.Problems.Select(p => "- " + p))}");

        AiProposal p;
        lock (_proposals)
        {
            foreach (var old in _proposals.Where(x => x.State == AiProposalState.Waiting)) old.State = AiProposalState.Replaced;
            p = new AiProposal
            {
                Number = _proposals.Count + 1, When = DateTime.Now, Summary = Clean(summary), Kind = ruling.Kind, File = d.FilePath, CalId = Cal(d), Adds = ruling.Adds, FromChat = client.StartsWith(AiChat.Client, StringComparison.Ordinal),
                Changes = changes.Select(c => c with { Reason = Clean(c.Reason) }).ToList(), Evidence = evidence, Warnings = ruling.Warnings,
            };
            _proposals.Add(p);
        }
        Changed?.Invoke();
        var b = new StringBuilder($"The user can now see this in RayTuned as proposal {p.Number}. Nothing has changed yet: they accept or skip each table there. Tell them to look at RayTuned, and what they'll see.\n\nAs the ROM can store it:\n");
        foreach (var c in changes)
        {
            var t = d.Table(c.Table)!;
            var by = c.Cells.Select(x => x.New - x.Old).ToList();
            b.AppendLine($"- {c.Table}: {c.Cells.Count} cell{(c.Cells.Count == 1 ? "" : "s")}, {(Math.Abs(by.Min() - by.Max()) < 1e-6 ? AiLimits.Signed(by[0], 3) : $"{AiLimits.Signed(by.Min(), 3)} to {AiLimits.Signed(by.Max(), 3)}")} {t.Codec.Units}");
        }
        if (ruling.Warnings.Count > 0) { b.AppendLine("\nThe user is shown these warnings too:"); foreach (var w in ruling.Warnings) b.AppendLine("- " + w); }
        b.AppendLine("\nIf they accept it, they save the tune as a new revision, flash it and log it before the next change.");
        return b.ToString();
    }

    /// <summary>One edit of a block of cells, found by the values on the table's axes.</summary>
    private static void Edit(RomTable t, byte[] rom, double[] v, Args e)
    {
        List<int> Span(TableAxis? axis, int count, string which, string from, string to)
        {
            double? a = e.Number(from), b = e.Number(to);
            if (count == 1) return a == null || axis == null ? new() { 0 } : new() { Find(axis, a.Value, which) };
            if (a == null) throw new Refusal($"{t.Name} has {count} {which}s, so {from} is needed. {Hint(axis)}");
            int i = Find(axis!, a.Value, which), j = b is double x ? Find(axis!, x, which) : i;
            return Enumerable.Range(Math.Min(i, j), Math.Abs(i - j) + 1).ToList();
        }
        string Hint(TableAxis? axis) => axis == null ? "" : $"{axis.Name} is: {string.Join(", ", axis.Labels(rom))}.";
        int Find(TableAxis axis, double want, string which)
        {
            var l = axis.Labels(rom);
            for (int i = 0; i < l.Length; i++)
                if (double.TryParse(l[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var at) && Math.Abs(at - want) <= Math.Max(1e-6, Half(l[i]))) return i;
            throw new Refusal($"{t.Name} has no {which} at {N(want, "0.###")}. {Hint(axis)}");
        }
        // Half of the last digit shown, so a number copied from read_table always finds its cell and one between two cells never does.
        static double Half(string label) => label.IndexOf('.') is var p && p >= 0 ? 0.5 * Math.Pow(10, -(label.Length - p - 1)) - 1e-9 : 0.5 - 1e-9;

        var how = new[] { "set", "add", "percent" }.Where(n => e.Number(n) != null).ToList();
        if (how.Count != 1) throw new Refusal($"{t.Name}: each edit needs exactly one of set, add and percent.");
        double by = e.Number(how[0])!.Value;
        foreach (int r in Span(t.Y, t.Rows, "row", "row_from", "row_to"))
            foreach (int c in Span(t.X, t.Cols, "column", "col_from", "col_to"))
            {
                int i = t.Index(r, c);
                v[i] = how[0] switch { "set" => by, "add" => v[i] + by, _ => v[i] * (1 + by / 100) };
            }
    }

    private string Status()
    {
        lock (_proposals)
        {
            if (_proposals.Count == 0) return "You haven't proposed anything yet.";
            return string.Join("\n", _proposals.AsEnumerable().Reverse().Take(6).Select(p => $"Proposal {p.Number}, {AiLimits.Name(p.Kind)}, {Stamp(p.When)}: " + p.State switch
            {
                AiProposalState.Waiting => "waiting for the user.",
                AiProposalState.Applied => "accepted. It's in the open tune, and the user still has to save it as a new revision, flash it and log it.",
                AiProposalState.PartlyApplied => $"partly accepted: {string.Join("; ", p.Applied)}. Skipped: {string.Join("; ", p.Changes.Select(c => c.Table).Except(p.Applied))}. Ask the user why before trying again.",
                AiProposalState.Skipped => "skipped by the user. Ask why before trying again.",
                _ => "taken back, because a later one took its place.",
            }));
        }
    }

    // ------------------------------------------------------------ the user's answer

    /// <summary>Whether the accepted tables of a proposal can go into <paramref name="doc"/> as it is now. Leaving a table out can turn a safe change into one that isn't, so it's judged again.</summary>
    public AiRuling Check(AiProposal p, TuneDocument doc, IReadOnlyCollection<string> tables)
    {
        AiRuling No(string why) => new(p.Kind, new[] { why }, Array.Empty<string>(), false);
        if (p.State != AiProposalState.Waiting) return No("This proposal has been answered or replaced.");
        if (Cal(doc) != p.CalId) return No($"This was made for calibration {p.CalId}, and the open tune is {Cal(doc)}.");
        var use = p.Changes.Where(c => tables.Contains(c.Table)).ToList();
        if (use.Count == 0) return No("No table is accepted.");
        foreach (var c in use)
        {
            if (doc.Table(c.Table) is not { } t) return No($"{c.Table} isn't in the open tune.");
            var now = doc.Values(t);
            if (c.Cells.Any(x => x.Index >= now.Length || Math.Abs(now[x.Index] - x.Old) > 1e-9)) return No($"{c.Table} has changed since this was proposed. Ask the AI to look again.");
        }
        var s = _look();
        lock (_lock)
        {
            var saved = SavedAt(s);
            return AiLimits.Judge(doc, use, s.Car, saved, p.Evidence, OfThis(s, doc, saved));
        }
    }

    /// <summary>Puts the accepted tables into the tune as one undoable edit. Throws with a plain reason if they can't be.</summary>
    public void Apply(AiProposal p, TuneDocument doc, IReadOnlyCollection<string> tables)
    {
        if (Check(p, doc, tables) is { Ok: false } r) throw new InvalidOperationException(string.Join("\n", r.Problems));
        var use = p.Changes.Where(c => tables.Contains(c.Table)).ToList();
        doc.SetValues(use.Select(c => (doc.Table(c.Table)!, (IReadOnlyList<(int, double)>)c.Cells.Select(x => (x.Index, x.New)).ToList())).ToList(), $"AI helper: {AiLimits.Name(p.Kind)}, {(use.Count == 1 ? use[0].Table : $"{use.Count} tables")}");
        p.Applied = use.Select(c => c.Table).ToList();
        p.State = use.Count == p.Changes.Count ? AiProposalState.Applied : AiProposalState.PartlyApplied;
        Changed?.Invoke();
    }

    public void Skip(AiProposal p)
    {
        if (p.State != AiProposalState.Waiting) return;
        p.State = AiProposalState.Skipped;
        Changed?.Invoke();
    }
}
