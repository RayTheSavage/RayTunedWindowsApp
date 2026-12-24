using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RayTuned.Core;

/// <summary>
/// Stands between the chat's AI and everything that isn't RayTuned. Antigravity runs it before each thing its AI wants to do (a
/// "PreToolUse hook" in the chat's own folder), and it says no to all but RayTuned's tools: no commands, no files, no web. It also tells
/// the window about each one. The window answers no tool call it wasn't told about, so without the guard the chat gets nothing.
/// </summary>
public static class AiGuard
{
    public const string Argument = "--ai-guard";
    /// <summary>What the guard calls itself on the line to the window.</summary>
    public const string Client = "guard:";

    public const string No = "RayTuned's chat only allows RayTuned's own tools, on the MCP server " + AiChat.Server + ". Commands, files, the web and other servers are off. Don't try this again: use those tools, or tell the user what you need.";

    /// <summary>The RayTuned tool that's being asked for, or null if it's anything else.</summary>
    public static string? OurTool(string? name, JsonElement args)
    {
        if (name == null) return null;
        string? tool = null;
        if (name == "call_mcp_tool") { if (AcpClient.Str(args, "ServerName") == AiChat.Server) tool = AcpClient.Str(args, "ToolName"); }
        else if (name.StartsWith($"mcp_{AiChat.Server}_", StringComparison.Ordinal)) tool = name[$"mcp_{AiChat.Server}_".Length..];
        return AiHelper.Tools.Any(t => t.Name == tool) ? tool : null;
    }

    /// <summary>The answer to one question from Antigravity. <paramref name="tell"/> tells the window, which has the last word.</summary>
    public static string Decide(string asked, Func<string, string?, AiReply> tell)
    {
        bool ok = false;
        try
        {
            using var d = JsonDocument.Parse(asked);
            var call = d.RootElement.GetProperty("toolCall");
            var name = AcpClient.Str(call, "name");
            var ours = OurTool(name, call.TryGetProperty("args", out var a) ? a : default);
            ok = !tell(name ?? "?", ours).Error && ours != null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        // Escaped to plain ASCII, so no code page can break it.
        return ok ? new JsonObject { ["decision"] = "auto_approve" }.ToJsonString() : new JsonObject { ["decision"] = "deny", ["reason"] = No }.ToJsonString();
    }

    /// <summary>What <c>RayTuned.exe --ai-guard</c> does. It always ends well and with an answer: Antigravity goes ahead if a guard fails.</summary>
    public static int Run(Stream input, Stream output, string dataRoot, string token)
    {
        string answer;
        try { answer = Decide(ReadOne(input), (name, ours) => AiPipe.Ask(AiPipe.NameFor(dataRoot), Client + token, name, JsonSerializer.SerializeToElement(new { ours }))); }
        catch (Exception) { answer = Decide("", (_, _) => new("", true)); }
        var b = Encoding.UTF8.GetBytes(answer + "\n");
        try { output.Write(b, 0, b.Length); output.Flush(); } catch (IOException) { }
        return 0;
    }

    /// <summary>Reads one JSON object, without waiting for an end of input that might not come.</summary>
    private static string ReadOne(Stream s)
    {
        using var all = new MemoryStream();
        var buf = new byte[65536];
        while (all.Length < 16_000_000)
        {
            int n = s.Read(buf, 0, buf.Length);
            if (n == 0) break;
            all.Write(buf, 0, n);
            if (buf.AsSpan(0, n).TrimEnd("\r\n\t "u8) is { Length: > 0 } t && t[^1] == (byte)'}')
                try { using var d = JsonDocument.Parse(all.GetBuffer().AsMemory(0, (int)all.Length)); break; }
                catch (JsonException) { }   // more to come
        }
        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length).TrimStart('\uFEFF');
    }
}
