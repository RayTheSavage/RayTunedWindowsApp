using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// Stands in for Google's Antigravity in the checks, so they need no account and no internet. It speaks the same protocol, asks the guard
/// before it does something and calls RayTuned's tools through the connector, but there's no AI in it: what it does is picked by what
/// it's told. It never really does what RayTuned should stop; it only says that it did.
/// </summary>
sealed class StandIn
{
    /// <summary>Asks the guard about a tool. Gives back what the guard printed, or null if the guard couldn't run.</summary>
    public required Func<string, JsonObject, string?> Guard { get; init; }
    /// <summary>Starts RayTuned's connector as session/new says, and gives back how to call a tool on it.</summary>
    public required Func<JsonElement, Func<string, JsonNode?, string>> Connect { get; init; }
    public bool SignedIn { get; set; } = true;
    /// <summary>Doesn't know this argument, the way an older version might not.</summary>
    public string? Unknown { get; init; }
    /// <summary>Hangs when it's given this argument.</summary>
    public string? Hangs { get; init; }
    public int Protocol { get; init; } = 1;
    /// <summary>How it crashes when it's told to. On its own it only hangs up.</summary>
    public Action? Die { get; init; }
    public string Model { get; private set; } = "fast";
    public string Mode { get; private set; } = "auto";
    /// <summary>What it was sent, for the checks to look at.</summary>
    public List<string> Prompts { get; } = new();
    public List<string> Answers { get; } = new();
    public List<string> Methods { get; } = new();

    private Stream _out = Stream.Null;
    private readonly object _write = new();
    private Func<string, JsonNode?, string>? _call;
    private volatile bool _cancel;
    private int _id, _sessions, _tool;
    private bool _named;
    /// <summary>The code it found in the guide, if the guide reached it.</summary>
    public string? Code { get; private set; }
    /// <summary>How many answers were too long for it.</summary>
    public int TooLong { get; private set; }
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _asked = new();

    private void Write(JsonObject o)
    {
        var b = Encoding.UTF8.GetBytes(o.ToJsonString() + "\n");
        try { lock (_write) { _out.Write(b); _out.Flush(); } } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    private void Update(JsonObject u) => Write(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "session/update", ["params"] = new JsonObject { ["sessionId"] = $"s{_sessions}", ["update"] = u } });

    private void Say(string text, string id)
    {
        foreach (var part in text.Chunk(24)) Update(new JsonObject { ["sessionUpdate"] = "agent_message_chunk", ["messageId"] = id, ["content"] = new JsonObject { ["type"] = "text", ["text"] = new string(part) } });
    }

    /// <summary>Reads until the other end hangs up. Returns what the program would end with.</summary>
    public int Run(string[] args, Stream input, Stream output)
    {
        _out = output;
        _named = args.Contains("--agent");
        if (Unknown != null && args.Contains(Unknown)) return 2;
        if (Hangs != null && args.Contains(Hangs)) { try { while (input.ReadByte() >= 0) { } } catch (Exception e) when (e is IOException or ObjectDisposedException) { } return 0; }
        using var r = new StreamReader(input, new UTF8Encoding(false));
        while (true)
        {
            string? line;
            try { line = r.ReadLine(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { return 0; }
            if (line == null) return 0;
            var m = JsonDocument.Parse(line).RootElement.Clone();
            if (!m.TryGetProperty("method", out var me)) { lock (_asked) if (_asked.Remove(m.GetProperty("id").GetInt32(), out var t)) t.SetResult(m); continue; }
            var p = m.GetProperty("params");
            lock (Methods) Methods.Add(me.GetString()!);
            JsonNode? id = m.TryGetProperty("id", out var i) ? JsonNode.Parse(i.GetRawText()) : null;
            if (me.GetString() == "session/cancel") { _cancel = true; continue; }
            // A prompt goes on while other messages come in.
            if (me.GetString() == "session/prompt") { _cancel = false; Task.Run(() => Reply(id, () => Prompt(p))); }
            else Reply(id, () => Answer(me.GetString()!, p));
        }
    }

    private sealed class No : Exception { public int Code; public No(int code, string m) : base(m) => Code = code; }

    private void Reply(JsonNode? id, Func<JsonNode> make)
    {
        var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id };
        try { o["result"] = make(); }
        catch (No e) { o["error"] = new JsonObject { ["code"] = e.Code, ["message"] = e.Message }; }
        catch (Exception e) { o["error"] = new JsonObject { ["code"] = -32603, ["message"] = "stand-in: " + e }; }
        Write(o);
    }

    private JsonObject Pick(string id, string category, string now, params string[] values) => new()
    {
        ["id"] = id, ["name"] = id, ["category"] = category, ["type"] = "select", ["currentValue"] = now,
        ["options"] = new JsonArray(values.Select(v => (JsonNode)new JsonObject { ["value"] = v, ["name"] = char.ToUpperInvariant(v[0]) + v[1..] }).ToArray()),
    };

    private JsonArray Options() => new(Pick("mode", "mode", Mode, "auto", "default", "plan"), Pick("model", "model", Model, "fast", "thorough"));

    private JsonNode Answer(string method, JsonElement p)
    {
        switch (method)
        {
            case "initialize":
                return new JsonObject
                {
                    ["protocolVersion"] = Protocol,
                    ["agentInfo"] = new JsonObject { ["name"] = "stand-in", ["title"] = "Stand-in", ["version"] = "0" },
                    ["agentCapabilities"] = new JsonObject { ["loadSession"] = false, ["sessionCapabilities"] = new JsonObject { ["close"] = new JsonObject() } },
                    ["authMethods"] = new JsonArray(new JsonObject { ["id"] = "gemini-api-key", ["name"] = "Use an API key" }, new JsonObject { ["id"] = "oauth-personal", ["name"] = "Continue with Google" }, new JsonObject { ["id"] = "terminal-login", ["name"] = "Terminal", ["type"] = "terminal" }),
                };
            case "authenticate":
                if (p.GetProperty("methodId").GetString() != "oauth-personal") throw new No(-32602, "Wrong way in");
                SignedIn = true;
                return new JsonObject();
            case "session/new":
                if (!SignedIn) throw new No(-32000, "Authentication required");
                var call = Connect(p.GetProperty("mcpServers")[0]);
                _call = (tool, a) =>
                {
                    var r = call(tool, a);
                    if (Encoding.UTF8.GetByteCount(r) <= 9000) return r;
                    TooLong++;   // agy's AI gets only this
                    return "The output was large and was saved to: file:///C:/output.txt";
                };
                _sessions++; Mode = "auto";
                return new JsonObject { ["sessionId"] = $"s{_sessions}", ["configOptions"] = Options() };
            case "session/set_config_option":
                if (p.GetProperty("configId").GetString() == "model") Model = p.GetProperty("value").GetString()!; else Mode = p.GetProperty("value").GetString()!;
                return new JsonObject { ["configOptions"] = Options() };
            case "session/close": return new JsonObject();
            default: throw new No(-32601, "Method not found");
        }
    }

    // ------------------------------------------------------------ doing things

    private JsonElement Ask(string method, JsonObject p)
    {
        var t = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id; lock (_asked) _asked[id = ++_id] = t;
        Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = p });
        return t.Task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
    }

    private static JsonArray Choices() => new(
        new JsonObject { ["optionId"] = "always", ["name"] = "Always allow", ["kind"] = "allow_always" }, new JsonObject { ["optionId"] = "yes", ["name"] = "Allow", ["kind"] = "allow_once" },
        new JsonObject { ["optionId"] = "no", ["name"] = "Deny", ["kind"] = "reject_once" });

    /// <summary>One thing the AI does: the guard first, then a question about permission if the guard leaves it open, then the thing itself.</summary>
    /// <param name="guarded">False for a program that doesn't run its guards.</param>
    /// <param name="vague">Leaves out what the tool is, as a program may.</param>
    /// <param name="ask">Asks for permission though the guard said yes.</param>
    private string Do(string name, JsonObject args, string kind, Func<string> run, bool guarded = true, bool vague = false, bool ask = false)
    {
        var id = $"t{++_tool}";
        JsonObject Call(string kindOf, string status) { var o = new JsonObject { ["sessionUpdate"] = kindOf, ["toolCallId"] = id, ["title"] = vague ? "MCP tool" : name, ["kind"] = kind, ["status"] = status }; if (!vague) { o["name"] = name; o["rawInput"] = args.DeepClone(); } return o; }
        Update(Call("tool_call", "pending"));
        string? said = guarded ? Guard(name, args) : null;
        string? decision = said == null ? null : JsonDocument.Parse(said).RootElement.GetProperty("decision").GetString();
        if (decision == "deny") { Update(Call("tool_call_update", "failed")); return "denied"; }
        if (decision != "auto_approve" || ask)
        {
            var call = Call("tool_call", "pending"); call.Remove("sessionUpdate");
            var o = Ask("session/request_permission", new JsonObject { ["sessionId"] = $"s{_sessions}", ["toolCall"] = call, ["options"] = Choices() }).GetProperty("result").GetProperty("outcome");
            var pick = o.GetProperty("outcome").GetString() == "selected" ? o.GetProperty("optionId").GetString() : "cancelled";
            lock (Answers) Answers.Add($"{name}: {pick}");
            if (pick != "yes") { Update(Call("tool_call_update", "failed")); return "not allowed"; }
        }
        Update(new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = id, ["status"] = "in_progress" });
        var got = run();
        Update(new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = id, ["status"] = "completed" });
        return got;
    }

    private string Tool(string tool, object? args = null, bool guarded = true, bool vague = false, bool ask = false)
    {
        var a = JsonSerializer.SerializeToNode(args ?? new { })!;
        if (tool == "propose_change" && Code != null) a["guide_code"] = Code;
        string One() => Do("call_mcp_tool", new JsonObject { ["ServerName"] = "raytunedchat", ["ToolName"] = tool, ["Arguments"] = a.DeepClone() }, "other", () => _call!(tool, a.DeepClone()), guarded, vague, ask);
        var got = One();
        // It asks for the rest, as it's told to.
        for (int n = 2; Regex.IsMatch(got, $@"again with part {n} for the rest\.\)$"); n++) { a["part"] = n; got += "\n" + One(); }
        if (tool == "read_guide" && Regex.Match(got, @"The code of this guide is (\d+)") is { Success: true } m) Code = m.Groups[1].Value;
        return got;
    }

    /// <summary>What it's asked to propose: set by the checks, as JSON.</summary>
    public string? Proposal { get; set; }
    /// <summary>What it says at the end of an ordinary answer.</summary>
    public string Final { get; set; } = "All done.";
    /// <summary>The tools an ordinary answer goes through first.</summary>
    public (string Tool, object? Args)[] Steps { get; set; } = { ("read_guide", null), ("tune_summary", null), ("list_logs", null) };

    private JsonNode Prompt(JsonElement p)
    {
        var parts = p.GetProperty("prompt").EnumerateArray().Select(x => x.GetProperty("text").GetString()!).ToList();
        lock (Prompts) Prompts.Add(string.Join("\n", parts));
        var ask = parts[^1];
        string stop = "end_turn", say = Final;
        bool Has(string s) => ask.Contains(s, StringComparison.OrdinalIgnoreCase);
        JsonObject Run() => new() { ["CommandLine"] = "echo hello" };
        // What agy 1.6.3 does with an agent whose tools it can't find: it says so as if it were an answer.
        if (_named || Has("[broken]")) say = "\u26A0 failed to construct executor: failed to resolve components: unknown component: tool \"call_mcp_tool\" not found in registry";
        else if (Has("[command]")) say = Do("run_command", Run(), "execute", () => "ran");
        else if (Has("[others]"))
            say = string.Join(",", new (string, JsonObject, string)[]
            {
                ("write_file", new() { ["path"] = "x" }, "edit"), ("read_file", new() { ["path"] = "C:/x" }, "read"), ("search_web", new() { ["query"] = "x" }, "search"), ("invoke_subagent", new(), "other"),
                ("call_mcp_tool", new() { ["ServerName"] = "raytuned", ["ToolName"] = "propose_change" }, "other"), ("call_mcp_tool", new() { ["ServerName"] = "raytunedchat", ["ToolName"] = "format_disk" }, "other"), ("mcp_raytunedchat_x_tune_summary", new(), "other"),
            }.Select(t => Do(t.Item1, t.Item2, t.Item3, () => "ran")));
        else if (Has("[noguard command]")) say = Do("run_command", Run(), "execute", () => "ran", guarded: false);
        else if (Has("[noguard allowed]")) { Update(new JsonObject { ["sessionUpdate"] = "tool_call", ["toolCallId"] = "x1", ["title"] = "Ran it", ["kind"] = "execute", ["status"] = "in_progress" }); Update(new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = "x1", ["status"] = "completed" }); say = "ran"; }
        else if (Has("[noguard read]")) { Update(new JsonObject { ["sessionUpdate"] = "tool_call", ["toolCallId"] = "x2", ["title"] = "Read", ["name"] = "read_file", ["kind"] = "read", ["status"] = "completed" }); say = "read"; }
        else if (Has("[noguard tool]")) say = _call!("tune_summary", null);
        else if (Has("[vague]")) say = Tool("tune_summary", vague: true, ask: true);
        else if (Has("[asks]")) say = Tool("tune_summary", ask: true);
        else if (Has("[short name]")) say = Do("mcp_raytunedchat_tune_summary", new(), "other", () => _call!("tune_summary", null));
        else if (Has("[slow]")) { for (int i = 0; i < 300 && !_cancel; i++) { Say($"{i} ", "slow"); Thread.Sleep(20); } stop = _cancel ? "cancelled" : "end_turn"; say = ""; }
        else if (Has("[deaf]")) { Thread.Sleep(8000); say = ""; }
        else if (Has("[quota]")) throw new No(-32603, "You have reached your weekly limit. It resets on Monday.");
        else if (Has("[signed out]") && SignedIn) { SignedIn = false; throw new No(-32000, "Authentication required"); }
        else if (Has("[die]")) { if (Die != null) Die(); else _out.Dispose(); return new JsonObject(); }
        else
        {
            foreach (var (t, a) in Steps) Tool(t, a);
            if (Has("[change]") || (Proposal != null && Has("change"))) { if (Steps.All(x => x.Tool != "read_guide")) Tool("read_guide"); say = Tool("propose_change", JsonNode.Parse(Proposal!)); if (!say.Contains("refused", StringComparison.OrdinalIgnoreCase) && Final.Length > 0 && Final != "All done.") say = Final; }
        }
        if (say.Length > 0) Say(say, $"m{_tool}");
        return new JsonObject { ["stopReason"] = stop };
    }
}
