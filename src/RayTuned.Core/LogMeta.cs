using System.Text.Json;
using System.Text.Json.Nodes;

namespace RayTuned.Core;

/// <summary>
/// What a RayTuned log's <c>.meta.json</c> sidecar records about the car and the columns, read back so a later
/// session can tell which ROM a log came from. The auto-tuner uses this to warn when the ROM a user loaded to
/// tune isn't the calibration the log was recorded on — applying log-derived changes to the wrong ROM would move
/// the wrong cells. Written by <see cref="DataLogger"/>; parsed here. Every field is optional: older or partial
/// meta files, and logs from before a field existed, simply leave it null.
/// </summary>
public sealed record LogMeta(
    string? Format,
    string? App,
    string? CsvFile,
    int? Samples,
    /// <summary>The last six of the VIN. Logs from RayTunes for Android and from early versions have the whole number, and only its end is used.</summary>
    string? VinEnd,
    string? RomId,
    string? CalId,
    string? Model,
    string? Platform,
    string? Interface,
    IReadOnlyList<LogMetaColumn> Columns)
{
    /// <summary>Moments marked in the log, by hand or by an alarm, in time order.</summary>
    public IReadOnlyList<LogMarker> Markers { get; init; } = Array.Empty<LogMarker>();

    /// <summary>The last six characters of a VIN, or null if it's too short to be one or ends in six zeros, which is what an ECU with no VIN can send.</summary>
    public static string? EndOf(string? vin) => vin?.Trim() is { Length: >= 6 } v && v[^6..] != "000000" ? v[^6..] : null;

    /// <summary>Does this log's calibration match the ROM identified by <paramref name="romId"/>/<paramref name="calId"/>?
    /// Returns null when there isn't enough on either side to judge (so the caller stays quiet rather than crying wolf).</summary>
    public bool? MatchesRom(string? romId, string? calId)
    {
        bool haveRom = !string.IsNullOrEmpty(RomId) && !string.IsNullOrEmpty(romId);
        bool haveCal = !string.IsNullOrEmpty(CalId) && !string.IsNullOrEmpty(calId);
        if (!haveRom && !haveCal) return null;
        if (haveRom && !string.Equals(RomId, romId, StringComparison.OrdinalIgnoreCase)) return false;
        if (haveCal && !string.Equals(CalId, calId, StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>Parse a meta file's JSON text. Returns null if it isn't valid JSON or isn't a RayTuned log meta.</summary>
    public static LogMeta? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            string? Str(JsonElement e, string name)
                => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? Int(JsonElement e, string name)
                => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

            string? model = null, platform = null, vin = null, romId = null, calId = null;
            if (root.TryGetProperty("vehicle", out var veh) && veh.ValueKind == JsonValueKind.Object)
            {
                model = Str(veh, "model"); platform = Str(veh, "platform");
                vin = EndOf(Str(veh, "vinEnd") ?? Str(veh, "vin")); romId = Str(veh, "romId"); calId = Str(veh, "calId");
            }

            var cols = new List<LogMetaColumn>();
            if (root.TryGetProperty("columns", out var carr) && carr.ValueKind == JsonValueKind.Array)
                foreach (var c in carr.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.Object)
                        cols.Add(new LogMetaColumn(
                            Str(c, "id"), Str(c, "name"), Str(c, "unit"), Str(c, "header"), Str(c, "source")));

            var marks = new List<LogMarker>();
            if (root.TryGetProperty("markers", out var marr) && marr.ValueKind == JsonValueKind.Array)
                foreach (var m in marr.EnumerateArray())
                    if (m.ValueKind == JsonValueKind.Object && m.TryGetProperty("t", out var mt) && mt.ValueKind == JsonValueKind.Number && mt.TryGetDouble(out var at) && double.IsFinite(at))
                        marks.Add(new(at, Str(m, "text") ?? "", m.TryGetProperty("alarm", out var al) && al.ValueKind == JsonValueKind.True));

            return new LogMeta(
                Str(root, "format"), Str(root, "app"), Str(root, "csvFile"), Int(root, "samples"),
                vin, romId, calId, model, platform, Str(root, "interface"), cols) { Markers = marks.OrderBy(m => m.TimeS).ToList() };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Read and parse the <c>.meta.json</c> that sits beside a log CSV, or null if there's none/it won't parse.</summary>
    public static LogMeta? ForCsv(string csvPath)
    {
        try
        {
            var meta = DataLogger.MetaFor(csvPath);
            return System.IO.File.Exists(meta) ? Parse(System.IO.File.ReadAllText(meta)) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Changes the markers kept beside a log, leaving everything else in the file as it is. The log itself isn't touched.</summary>
    public static void SaveMarkers(string csvPath, IEnumerable<LogMarker> markers)
    {
        var path = DataLogger.MetaFor(csvPath);
        JsonObject root;
        try { root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new() : new(); }
        catch (JsonException) { throw new IOException($"{Path.GetFileName(path)} is damaged, so the marker wasn't saved."); }
        if (root.Count == 0) { root["format"] = "raytuned-log"; root["csvFile"] = Path.GetFileName(csvPath); }
        root["markers"] = new JsonArray(markers.OrderBy(m => m.TimeS).Select(m => (JsonNode)new JsonObject { ["t"] = Math.Round(m.TimeS, 3), ["text"] = m.Text, ["alarm"] = m.Alarm }).ToArray());
        File.WriteAllText(path + ".new", root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        File.Move(path + ".new", path, overwrite: true);
    }
}

/// <summary>A moment marked in a log, in seconds from its first sample.</summary>
public sealed record LogMarker(double TimeS, string Text, bool Alarm = false);

/// <summary>One logged column as the meta file records it.</summary>
public sealed record LogMetaColumn(string? Id, string? Name, string? Unit, string? Header, string? Source);
