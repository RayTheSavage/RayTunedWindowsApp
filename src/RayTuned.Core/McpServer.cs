using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RayTuned.Core;

/// <summary>
/// The connection AI apps know how to use: the Model Context Protocol (modelcontextprotocol.io), over standard input and output,
/// one JSON message a line. It answers both kinds of client: the ones that say hello first (up to 2025-11-25) and the ones that put
/// the version on every request (2026-07-28). Knows nothing about tuning: every tool call goes to the function it's given.
/// </summary>
public sealed class McpServer
{
    public const string Modern = "2026-07-28";
    private static readonly string[] Hello = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
    private const string Meta = "io.modelcontextprotocol/";

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Func<string, JsonElement, AiReply> _call;
    private readonly IReadOnlyList<AiTool> _tools;
    private readonly string _instructions, _version;

    public McpServer(IReadOnlyList<AiTool> tools, string instructions, string version, Func<string, JsonElement, AiReply> call) =>
        (_tools, _instructions, _version, _call) = (tools, instructions, version, call);

    /// <summary>Answers messages until the input ends, which is how the AI app says it's done.</summary>
    public void Run(Stream input, Stream output)
    {
        using var r = new StreamReader(input, new UTF8Encoding(false), false, 65536);
        while (r.ReadLine() is { } line)
        {
            if (line.Length == 0 || Handle(line) is not { } answer) continue;
            var bytes = Encoding.UTF8.GetBytes(answer + "\n");
            output.Write(bytes, 0, bytes.Length);
            output.Flush();
        }
    }

    private sealed class RpcError : Exception
    {
        public readonly int Code;
        public new readonly JsonNode? Data;
        public RpcError(int code, string message, JsonNode? data = null) : base(message) => (Code, Data) = (code, data);
    }

    /// <summary>The answer to one message, or null for one that isn't answered.</summary>
    public string? Handle(string line)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line.TrimStart('\uFEFF')); }
        catch (JsonException) { return Error(null, new(-32700, "Parse error")); }
        using (doc)
        {
            var m = doc.RootElement;
            if (m.ValueKind != JsonValueKind.Object) return Error(null, new(-32600, "Invalid request"));
            JsonNode? id = m.TryGetProperty("id", out var i) && i.ValueKind is JsonValueKind.String or JsonValueKind.Number ? JsonNode.Parse(i.GetRawText()) : null;
            if (!m.TryGetProperty("method", out var me) || me.ValueKind != JsonValueKind.String) return id == null || m.TryGetProperty("result", out _) || m.TryGetProperty("error", out _) ? null : Error(id, new(-32600, "Invalid request"));
            if (id == null) return null;   // a notification
            try
            {
                var p = m.TryGetProperty("params", out var pe) && pe.ValueKind == JsonValueKind.Object ? pe : default;
                var result = Answer(me.GetString()!, p, IsModern(p));
                return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString(Json);
            }
            catch (RpcError e) { return Error(id, e); }
            catch (Exception e) { return Error(id, new(-32603, e.Message)); }
        }
    }

    private static string Error(JsonNode? id, RpcError e)
    {
        var o = new JsonObject { ["code"] = e.Code, ["message"] = e.Message };
        if (e.Data != null) o["data"] = e.Data;
        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = o }.ToJsonString(Json);
    }

    /// <summary>True for a client that puts the version on every request. Throws if it asks for one this doesn't speak.</summary>
    private static bool IsModern(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("_meta", out var meta) || meta.ValueKind != JsonValueKind.Object || !meta.TryGetProperty(Meta + "protocolVersion", out var v)) return false;
        if (v.ValueKind != JsonValueKind.String || v.GetString() != Modern)
            throw new RpcError(-32022, "Unsupported protocol version", new JsonObject { ["supported"] = new JsonArray(Modern), ["requested"] = v.ValueKind == JsonValueKind.String ? v.GetString() : null });
        if (!meta.TryGetProperty(Meta + "clientCapabilities", out var c) || c.ValueKind != JsonValueKind.Object) throw new RpcError(-32602, $"Missing _meta {Meta}clientCapabilities");
        return true;
    }

    private JsonObject Info() => new() { ["name"] = "raytuned", ["title"] = "RayTuned", ["version"] = _version };

    private JsonObject Answer(string method, JsonElement p, bool modern)
    {
        JsonObject Done(JsonObject o, bool keeps = false)
        {
            if (!modern) return o;
            o["resultType"] = "complete";
            if (keeps) { o["ttlMs"] = 3_600_000; o["cacheScope"] = "private"; }
            return o;
        }
        switch (method)
        {
            case "initialize" when !modern:
                var asked = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("protocolVersion", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                return new JsonObject
                {
                    ["protocolVersion"] = Hello.Contains(asked) ? asked : Hello[0],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = Info(),
                    ["instructions"] = _instructions,
                };
            case "server/discover":
                if (!modern) throw new RpcError(-32602, $"Missing _meta {Meta}protocolVersion");
                return Done(new JsonObject
                {
                    ["supportedVersions"] = new JsonArray(Modern),
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["instructions"] = _instructions,
                    ["_meta"] = new JsonObject { [Meta + "serverInfo"] = Info() },
                }, true);
            case "ping":
                return Done(new JsonObject());
            case "tools/list":
                return Done(new JsonObject { ["tools"] = new JsonArray(_tools.Select(t => (JsonNode)Describe(t)).ToArray()) }, true);
            case "tools/call":
                var name = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : throw new RpcError(-32602, "Missing tool name");
                if (_tools.All(t => t.Name != name)) throw new RpcError(-32602, $"Unknown tool: {name}");
                var r = _call(name, p.TryGetProperty("arguments", out var a) ? a : default);
                var o = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = r.Text }) };
                if (r.Error) o["isError"] = true;
                return Done(o);
            default:
                throw new RpcError(-32601, $"Method not found: {method}");
        }
    }

    private static JsonObject Describe(AiTool t) => new()
    {
        ["name"] = t.Name,
        ["title"] = t.Title,
        ["description"] = t.Description,
        ["inputSchema"] = JsonNode.Parse(t.Schema),
        ["annotations"] = new JsonObject { ["title"] = t.Title, ["readOnlyHint"] = t.ReadOnly, ["destructiveHint"] = false, ["openWorldHint"] = false },
    };
}
