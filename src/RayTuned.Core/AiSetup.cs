using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RayTuned.Core;

/// <summary>The settings an AI app needs to find RayTuned, in the form nearly all of them read.</summary>
public static class AiSetup
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Entry(string exe) => new() { ["command"] = exe, ["args"] = new JsonArray(AiConnector.Argument) };

    /// <summary>The text to paste into an AI app's MCP settings.</summary>
    public static string Snippet(string exe) => new JsonObject { ["mcpServers"] = new JsonObject { ["raytuned"] = Entry(exe) } }.ToJsonString(Json);

    /// <summary>Where Google Antigravity keeps its MCP servers.</summary>
    public static string AntigravityFile(string home) => Path.Combine(home, ".gemini", "config", "mcp_config.json");

    /// <summary>The settings with RayTuned in them and everything else kept. Throws <see cref="InvalidDataException"/> if they can't be read.</summary>
    public static string Merge(string? settings, string exe)
    {
        if (string.IsNullOrWhiteSpace(settings)) return Snippet(exe);
        JsonNode? root;
        try { root = JsonNode.Parse(settings.TrimStart('\uFEFF')); }
        catch (JsonException) { throw new InvalidDataException("The settings file isn't plain JSON, so RayTuned left it alone."); }
        if (root is not JsonObject o || (o["mcpServers"] is { } s && s is not JsonObject)) throw new InvalidDataException("The settings file isn't laid out the way RayTuned expects, so it left it alone.");
        if (o["mcpServers"] is not JsonObject servers) o["mcpServers"] = servers = new JsonObject();
        if (servers["raytuned"] is JsonObject had) { had["command"] = exe; had["args"] = new JsonArray(AiConnector.Argument); }
        else servers["raytuned"] = Entry(exe);
        return o.ToJsonString(Json);
    }

    /// <summary>True if the settings already point at this copy of RayTuned.</summary>
    public static bool Has(string file, string exe)
    {
        try { return File.Exists(file) && JsonNode.Parse(File.ReadAllText(file).TrimStart('\uFEFF'))?["mcpServers"]?["raytuned"]?["command"]?.GetValue<string>() is { } c && c.Equals(exe, StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    /// <summary>Puts RayTuned in an AI app's settings file, keeping everything else in it.</summary>
    public static void AddTo(string file, string exe)
    {
        var text = Merge(File.Exists(file) ? File.ReadAllText(file) : null, exe);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".new", text);
        File.Move(file + ".new", file, true);
    }
}
