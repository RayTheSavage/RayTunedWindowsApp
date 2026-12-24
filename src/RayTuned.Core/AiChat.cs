using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RayTuned.Core;

public enum AiChatState
{
    /// <summary>Not started.</summary>
    Off,
    Starting,
    /// <summary>Google's program isn't on this PC.</summary>
    NotInstalled,
    SignedOut, SigningIn, Ready, Working,
    /// <summary>It ended when it shouldn't have. <see cref="AiChat.Problem"/> says why.</summary>
    Stopped,
}

public enum AiChatPart { You, Ai, Step, Refused, Note, Problem, Change }

/// <summary>One thing in the chat, top to bottom.</summary>
public sealed record AiChatItem(AiChatPart Part, string Text, AiProposal? Change = null) { internal string? Id { get; init; } }

/// <summary>
/// The chat inside RayTuned. The AI is the user's own Antigravity: Google's program runs in the background, signed in by itself, and this
/// passes messages between it and the window. The AI gets RayTuned's tools and nothing else, which is held in three places:
/// <see cref="AiGuard"/> turns everything else down before it happens, questions about permission are answered no, and if something
/// happens that the guard never asked about, the program is closed.
/// Works on background threads. <see cref="Changed"/> can come on any of them.
/// </summary>
public sealed class AiChat : IDisposable
{
    /// <summary>What the AI knows RayTuned's tools by. Not the name other AI apps get, which may be set up in the same program. Only letters, because it ends up inside tool names.</summary>
    public const string Server = "raytunedchat";
    public const string Client = "chat:", Argument = "--chat=";

    /// <summary>Who the AI is here.</summary>
    public static string Role { get; } =
        "You are the AI helper inside RayTuned. The user types to you in a panel beside their tune.\n\n" + AiHelper.Instructions + "\n\n" +
        $"Your only tools are on the MCP server {Server}: {string.Join(", ", AiHelper.Tools.Select(t => t.Name))}. Commands, files, the web, other servers and other agents are turned off here, so don't try them.\n\n" +
        "Write for someone reading a narrow panel: short paragraphs in plain words, the numbers that matter, and lists only where they help. No headings, tables or code. " +
        "Don't say what you're about to look up; look it up and answer. A change you propose comes up in the panel with a Review button. It isn't in the tune until the user puts it there, so never say that it is.";

    /// <summary>How each tool is called, said once a chat: Antigravity doesn't always load the details of a server's tools by itself, and the file it would read them from is off limits here.</summary>
    private static string Details { get; } =
        $"How to call your tools: call_mcp_tool with ServerName \"{Server}\", ToolName and Arguments. What each takes, as JSON Schema:\n" + string.Join("\n", AiHelper.Tools.Select(t => $"{t.Name}: {t.Schema}"));

    /// <summary>The ways to start it, best first. The second is for a version that doesn't know the first one's options.</summary>
    private static readonly string[][] Ways = { new[] { "acp", "--disable-telemetry" }, new[] { "acp" } };

    private readonly Func<IReadOnlyList<string>, string, IAgentLink?> _open;
    private readonly string _folder, _raytuned, _version;
    private readonly object _lock = new();
    private readonly List<AiChatItem> _items = new();
    private readonly Dictionary<string, int> _allowed = new();
    private readonly HashSet<string> _done = new();
    private int _approved, _denied, _foreign, _unknown, _turn, _number;
    private AiChatState _state;
    private IAgentLink? _link;
    private AcpClient? _acp;
    private string _token = "", _session = "";
    private string? _signIn, _model, _wanted;
    private bool _told, _canClose;
    private (string Text, string? Context)? _next;
    private IReadOnlyList<(string Id, string Name)> _models = Array.Empty<(string, string)>();
    private string _modelOption = "";

    /// <param name="open">Starts the program with these arguments and this guard token, or gives null if it isn't installed.</param>
    /// <param name="folder">The folder it runs in.</param>
    /// <param name="raytuned">RayTuned.exe, which is also the connector.</param>
    public AiChat(Func<IReadOnlyList<string>, string, IAgentLink?> open, string folder, string raytuned, string version) => (_open, _folder, _raytuned, _version) = (open, folder, raytuned, version);

    public event Action? Changed;

    public AiChatState State { get { lock (_lock) return _state; } }
    public IReadOnlyList<AiChatItem> Items { get { lock (_lock) return _items.ToList(); } }
    /// <summary>Why it stopped or couldn't start.</summary>
    public string? Problem { get; private set; }
    /// <summary>What was asked before it was ready. It's sent as soon as it is.</summary>
    public string? Next { get { lock (_lock) return _next?.Text; } }
    /// <summary>The models the user's account can pick from, and the one that's on.</summary>
    public IReadOnlyList<(string Id, string Name)> Models { get { lock (_lock) return _models; } }
    public string? Model { get { lock (_lock) return _model; } }
    /// <summary>The guard has been heard from since the program started.</summary>
    public bool Guarded { get; private set; }

    private void Tell() => Changed?.Invoke();

    private void Set(AiChatState s, string? problem = null) { lock (_lock) { _state = s; Problem = problem; } Tell(); }

    private void Add(AiChatPart part, string text, AiProposal? change = null) { lock (_lock) _items.Add(new(part, text, change)); }

    // ------------------------------------------------------------ starting and stopping

    /// <summary>Starts it, unless it's running. Comes back when it's ready, or when it's clear what's missing.</summary>
    /// <param name="model">The model picked last time.</param>
    public Task StartAsync(string? model = null)
    {
        lock (_lock)
        {
            if (_state is AiChatState.Starting or AiChatState.SignedOut or AiChatState.SigningIn or AiChatState.Ready or AiChatState.Working) return Task.CompletedTask;
            _state = AiChatState.Starting; Problem = null; _wanted = model;
        }
        Tell();
        return Task.Run(Begin);
    }

    private async Task Begin()
    {
        string why = "";
        foreach (var way in Ways)
        {
            IAgentLink? link; AcpClient acp;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            try
            {
                Directory.CreateDirectory(_folder);
                AgentProcess.Prepare(_folder, token);
                link = _open(way, token);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException) { Set(AiChatState.Stopped, "RayTuned couldn't start Antigravity's program: " + e.Message); return; }
            if (link == null) { Set(AiChatState.NotInstalled); return; }
            lock (_lock)
            {
                if (_state != AiChatState.Starting) { _ = Task.Run(link.Dispose); return; }   // stopped meanwhile
                _link = link; _token = token; Guarded = false; _signIn = null; _canClose = false;
                acp = _acp = new AcpClient(link.To, link.From) { Update = u => { if (_link == link) Take(u); }, Permission = p => _link == link ? Permit(p) : null, Closed = () => Gone(link) };
            }
            Log($"start {string.Join(' ', way)}");
            acp.Listen();
            try
            {
                var hello = await acp.Send("initialize", new JsonObject
                {
                    ["protocolVersion"] = AcpClient.Version,
                    ["clientCapabilities"] = new JsonObject { ["fs"] = new JsonObject { ["readTextFile"] = false, ["writeTextFile"] = false }, ["terminal"] = false },
                    ["clientInfo"] = new JsonObject { ["name"] = "raytuned", ["title"] = "RayTuned", ["version"] = _version },
                }, HelloWait).ConfigureAwait(false);
                if (!hello.TryGetProperty("protocolVersion", out var v) || !v.TryGetInt32(out var n) || n != AcpClient.Version) { Drop(link); Set(AiChatState.Stopped, "This version of Antigravity's program speaks another version of the chat protocol than RayTuned does. Update both."); return; }
                Log($"hello {(hello.TryGetProperty("agentInfo", out var who) ? AcpClient.Str(who, "version") : "")}");
                _canClose = hello.TryGetProperty("agentCapabilities", out var can) && can.ValueKind == JsonValueKind.Object && can.TryGetProperty("sessionCapabilities", out var sc) && sc.ValueKind == JsonValueKind.Object && sc.TryGetProperty("close", out var cl) && cl.ValueKind == JsonValueKind.Object;
                _signIn = SignInWay(hello);
                await NewSession(acp).ConfigureAwait(false);
                return;
            }
            catch (AcpError e) when (e.Code == AcpError.SignInNeeded) { Log("sign-in needed"); if (_link == link) Set(AiChatState.SignedOut); return; }
            catch (Exception e) when (e is AcpError or IOException or TimeoutException)
            {
                if (_link != link) return;   // stopped on purpose
                why = e is AcpError ? e.Message : e is TimeoutException ? "It started but didn't answer." : link.LastError;
                Log($"didn't start: {e.GetType().Name}");
                Drop(link);
            }
        }
        Set(AiChatState.Stopped, (why.StartsWith("It started") ? "Antigravity's program started but didn't answer." : "Antigravity's program didn't start.") + (why.StartsWith("It started") ? " Update it, or run agy in a terminal once to see what it says." : why.Length > 0 ? " It said: " + Short(AiHelper.Clean(why)) : " Update it, or run agy in a terminal once to see what it says."));
    }

    private static string Short(string s) => s.Length > 300 ? s[..299] + "…" : s;

    /// <summary>The user's own Google sign-in, which the program does by itself in a browser. Never the ways that want a key from RayTuned.</summary>
    private static string? SignInWay(JsonElement hello)
    {
        if (!hello.TryGetProperty("authMethods", out var all) || all.ValueKind != JsonValueKind.Array) return null;
        var ids = all.EnumerateArray().Where(m => AcpClient.Str(m, "type") is null or "agent").Select(m => AcpClient.Str(m, "id")).ToList();
        return ids.FirstOrDefault(i => i == "oauth-personal") ?? ids.FirstOrDefault(i => i?.Contains("oauth", StringComparison.OrdinalIgnoreCase) == true || i?.Contains("login", StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>Has the program sign the user in. It opens the browser; what happens there is between the user and Google.</summary>
    public async Task SignInAsync()
    {
        AcpClient? acp; string? way;
        lock (_lock) { if (_state != AiChatState.SignedOut || _acp == null) return; acp = _acp; way = _signIn; if (way != null) _state = AiChatState.SigningIn; }
        if (way == null) { Set(AiChatState.SignedOut, "This version signs in from a terminal. Run agy there, sign in, and check again."); return; }
        Problem = null; Tell();
        try
        {
            await acp.Send("authenticate", new JsonObject { ["methodId"] = way }, TimeSpan.FromMinutes(10)).ConfigureAwait(false);
            await NewSession(acp).ConfigureAwait(false);
        }
        catch (Exception e) when (e is AcpError or IOException or TimeoutException)
        {
            if (_acp != acp || State != AiChatState.SigningIn) return;
            Set(AiChatState.SignedOut, e is TimeoutException ? "Signing in took too long. Try again." : "Signing in didn't work. " + Short(AiHelper.Clean(e.Message)));
        }
    }

    private async Task NewSession(AcpClient acp)
    {
        int number; string token;
        lock (_lock) { number = ++_number; token = _token; }
        var r = await acp.Send("session/new", new JsonObject
        {
            ["cwd"] = Path.GetFullPath(_folder),
            ["mcpServers"] = new JsonArray(new JsonObject { ["name"] = Server, ["command"] = _raytuned, ["args"] = new JsonArray(AiConnector.Argument, $"{Argument}{token}:{number}"), ["env"] = new JsonArray() }),
        }, TimeSpan.FromSeconds(90)).ConfigureAwait(false);
        var id = AcpClient.Str(r, "sessionId") ?? throw new AcpError(0, "It didn't start a chat.");
        lock (_lock) { _session = id; _told = false; }
        // "Ask before edits and commands", whatever the user has picked for their own use. The guard doesn't depend on it.
        if (Options(r).FirstOrDefault(o => o.Category == "mode" || o.Id == "mode") is { Id.Length: > 0 } mode && mode.Now != "default" && mode.Values.Any(x => x.Id == "default"))
            try { await Pick(acp, id, mode.Id, "default").ConfigureAwait(false); } catch (AcpError) { }
        ReadModels(r);
        string? want; string option; lock (_lock) { want = _wanted; option = _modelOption; }
        if (want != null && want != Model && Models.Any(m => m.Id == want))
            try { ReadModels(await Pick(acp, id, option, want).ConfigureAwait(false)); } catch (AcpError) { }
        (string Text, string? Context)? next;
        lock (_lock) 
        {
            if (_acp != acp) return;
            if (_items.Count > 0) _items.Add(new(AiChatPart.Note, "Started again. The AI doesn't remember what's above."));
            _state = AiChatState.Ready; Problem = null; next = _next; _next = null;
        }
        Log("ready");
        Tell();
        if (next is { } q) Send(q.Text, q.Context);
    }

    private static Task<JsonElement> Pick(AcpClient acp, string session, string option, string value) =>
        acp.Send("session/set_config_option", new JsonObject { ["sessionId"] = session, ["configId"] = option, ["value"] = value }, TimeSpan.FromSeconds(30));

    private sealed record Option(string Id, string Category, string Now, List<(string Id, string Name)> Values);

    private static List<Option> Options(JsonElement r)
    {
        var all = new List<Option>();
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("configOptions", out var list) || list.ValueKind != JsonValueKind.Array) return all;
        foreach (var o in list.EnumerateArray())
        {
            if (AcpClient.Str(o, "id") is not { } id || AcpClient.Str(o, "type") != "select" || !o.TryGetProperty("options", out var vs) || vs.ValueKind != JsonValueKind.Array) continue;
            var values = new List<(string, string)>();
            // Flat, or in groups.
            foreach (var v in vs.EnumerateArray().SelectMany(v => v.TryGetProperty("options", out var g) && g.ValueKind == JsonValueKind.Array ? g.EnumerateArray().ToList() : new List<JsonElement> { v }))
                if (AcpClient.Str(v, "value") is { } x) values.Add((x, AcpClient.Str(v, "name") ?? x));
            all.Add(new(id, AcpClient.Str(o, "category") ?? "", AcpClient.Str(o, "currentValue") ?? "", values));
        }
        return all;
    }

    private void ReadModels(JsonElement r)
    {
        if (Options(r).FirstOrDefault(o => o.Category == "model" || o.Id == "model") is not { } m) return;
        lock (_lock) { _models = m.Values; _model = m.Now; _modelOption = m.Id; }
        Tell();
    }

    /// <summary>Changes the model for this chat and the ones after it.</summary>
    public async Task UseModelAsync(string id)
    {
        AcpClient? acp; string session, option;
        lock (_lock) { if (_state != AiChatState.Ready || _acp == null || _model == id || _models.All(m => m.Id != id)) return; acp = _acp; session = _session; option = _modelOption; _wanted = id; }
        try { ReadModels(await Pick(acp, session, option, id).ConfigureAwait(false)); }
        catch (Exception e) when (e is AcpError or IOException or TimeoutException) { Add(AiChatPart.Problem, "That model couldn't be picked. " + Short(AiHelper.Clean(e.Message))); Tell(); }
    }

    /// <summary>Clears the chat and starts over. The AI forgets what was said.</summary>
    public async Task NewChatAsync()
    {
        AcpClient? acp; string old; bool close;
        lock (_lock)
        {
            if (_state != AiChatState.Ready || _acp == null) return;
            acp = _acp; old = _session; close = _canClose; _items.Clear(); _state = AiChatState.Starting;
        }
        Tell();
        try
        {
            if (close) try { await acp.Send("session/close", new JsonObject { ["sessionId"] = old }, TimeSpan.FromSeconds(10)).ConfigureAwait(false); } catch (Exception e) when (e is AcpError or TimeoutException) { }
            await NewSession(acp).ConfigureAwait(false);
        }
        catch (AcpError e) when (e.Code == AcpError.SignInNeeded) { Set(AiChatState.SignedOut); }
        catch (Exception e) when (e is AcpError or IOException or TimeoutException) { if (_acp == acp) End("Antigravity's program didn't start a new chat. " + Short(AiHelper.Clean(e.Message))); }
    }

    /// <summary>Ends the program and forgets the chat.</summary>
    public void Stop()
    {
        lock (_lock) { _items.Clear(); _next = null; }
        End(null);
    }

    /// <summary>Forgets a question that was waiting for the chat to be ready.</summary>
    public void ForgetNext() { lock (_lock) _next = null; Tell(); }

    /// <summary>Ends the program. The chat stays to read if there's a reason.</summary>
    private void End(string? problem)
    {
        IAgentLink? link;
        lock (_lock) { link = _link; _link = null; _acp = null; _token = ""; _allowed.Clear(); _turn++; _models = Array.Empty<(string, string)>(); }
        if (problem != null) Log("ended by RayTuned");
        if (link != null) Task.Run(link.Dispose);
        Set(problem == null ? AiChatState.Off : AiChatState.Stopped, problem);
    }

    private void Drop(IAgentLink link)
    {
        lock (_lock) { if (_link == link) { _link = null; _acp = null; _token = ""; } }
        Task.Run(link.Dispose);
    }

    /// <summary>The program hung up. While it's starting, whoever is waiting for it deals with that.</summary>
    private void Gone(IAgentLink link)
    {
        lock (_lock) if (_link != link || _state == AiChatState.Starting) return;
        Log("the program closed");
        End("Antigravity's program closed." + (link.LastError.Length > 0 ? " It said: " + Short(AiHelper.Clean(link.LastError)) : ""));
    }

    public void Dispose()
    {
        IAgentLink? link;
        lock (_lock) { link = _link; _link = null; _acp = null; _token = ""; _state = AiChatState.Off; }
        link?.Dispose();
    }

    // ------------------------------------------------------------ asking

    /// <summary>Sends a message, now or as soon as the chat is ready. VINs and the like are taken out of it on the way.</summary>
    /// <param name="context">What the user has in front of them, for the AI. It isn't shown.</param>
    public void Send(string text, string? context = null)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        AcpClient acp; string session; int turn; bool told;
        lock (_lock)
        {
            if (_state == AiChatState.Working) return;
            if (_state != AiChatState.Ready || _acp == null) { _next = (text, context); acp = null!; session = ""; turn = 0; told = false; }
            else
            {
                (acp, session, turn, told) = (_acp, _session, ++_turn, _told);
                _told = true; _state = AiChatState.Working;
                _items.Add(new(AiChatPart.You, text));
                _allowed.Clear(); _calls.Clear(); _done.Clear(); _approved = _denied = _foreign = _unknown = 0;
            }
        }
        Tell();
        if (acp != null) _ = Task.Run(() => Turn(acp, session, turn, text, (told ? "" : Role + "\n\n" + Details + "\n\n") + (context == null ? "" : $"What the user has in front of them: {context}\n\n") + "The user says:"));
    }

    private async Task Turn(AcpClient acp, string session, int turn, string text, string before)
    {
        JsonObject Text(string s) => new() { ["type"] = "text", ["text"] = AiHelper.Clean(s) };
        string? note = null, problem = null;
        try
        {
            var r = await acp.Send("session/prompt", new JsonObject { ["sessionId"] = session, ["prompt"] = new JsonArray(Text(before), Text(text)) }).ConfigureAwait(false);
            note = AcpClient.Str(r, "stopReason") switch
            {
                "end_turn" => null,
                "cancelled" => "Stopped.",
                "refusal" => "Antigravity's AI wouldn't answer that.",
                "max_tokens" or "max_turn_requests" => "It ran out of room for this answer. Ask it to go on.",
                _ => null,
            };
        }
        catch (AcpError e) when (e.Code == AcpError.SignInNeeded) 
        {
            lock (_lock)
            {
                if (_turn != turn) return;
                _next = (text, null);   // it goes out again once the user has signed in
                if (_items.FindLastIndex(i => i.Part == AiChatPart.You) is >= 0 and var at) _items.RemoveRange(at, _items.Count - at);
            }
            Set(AiChatState.SignedOut);
            return;
        }
        catch (AcpError e) { Log($"error {e.Code}"); problem = "Antigravity says: " + Short(AiHelper.Clean(e.Message)); }
        catch (IOException) { return; }   // Gone() has it
        lock (_lock)
        {
            if (_turn != turn) return;
            _state = AiChatState.Ready;
            // It says some errors as if they were an answer, with a warning sign in front.
            if (problem == null && _items.Count > 1 && _items[^1] is { Part: AiChatPart.Ai } only && only.Text.TrimStart().StartsWith('\u26A0') && _items[^2].Part == AiChatPart.You)
            {
                _items.RemoveAt(_items.Count - 1);
                problem = "Antigravity says: " + Short(AiHelper.Clean(only.Text.Trim().TrimStart('\u26A0', '\uFE0F', ' ')));
                Log("error said as an answer");
            }
            if (problem != null) _told = false;   // it may not have taken in who it is
            if (note != null) _items.Add(new(AiChatPart.Note, note));
            if (problem != null) _items.Add(new(AiChatPart.Problem, problem));
        }
        Tell();
    }

    /// <summary>Stops the answer that's coming. A program that doesn't listen is closed.</summary>
    public void Cancel()
    {
        AcpClient? acp; string session; int turn;
        lock (_lock) { if (_state != AiChatState.Working || _acp == null) return; (acp, session, turn) = (_acp, _session, _turn); }
        _ = Task.Run(async () =>
        {
            try { acp.Notify("session/cancel", new JsonObject { ["sessionId"] = session }); } catch (IOException) { return; }
            await Task.Delay(CancelWait).ConfigureAwait(false);
            bool stuck; lock (_lock) stuck = _turn == turn && _state == AiChatState.Working;
            if (stuck) End("Antigravity's program didn't stop when it was asked to, so RayTuned closed it.");
        });
    }

    /// <summary>How long the program gets to say hello.</summary>
    public TimeSpan HelloWait { get; set; } = TimeSpan.FromSeconds(40);
    /// <summary>How long the program gets to stop an answer.</summary>
    public TimeSpan CancelWait { get; set; } = TimeSpan.FromSeconds(10);

    // ------------------------------------------------------------ what the AI does

    /// <summary>A piece of an answer, or word of something the AI is doing.</summary>
    private void Take(JsonElement u)
    {
        switch (AcpClient.Str(u, "sessionUpdate"))
        {
            case "agent_message_chunk":
                if (!u.TryGetProperty("content", out var c) || AcpClient.Str(c, "type") != "text" || AcpClient.Str(c, "text") is not { Length: > 0 } text) return;
                var id = AcpClient.Str(u, "messageId");
                lock (_lock)
                {
                    if (_state != AiChatState.Working) return;
                    if (_items.Count > 0 && _items[^1] is { Part: AiChatPart.Ai } last && last.Id == id) _items[^1] = last with { Text = last.Text + text };
                    else _items.Add(new(AiChatPart.Ai, text) { Id = id });
                }
                Tell();
                return;
            case "config_option_update": ReadModels(u); return;
            case "tool_call" or "tool_call_update": Watch(u); return;
        }
    }

    private static readonly string[] Reaching = { "execute", "edit", "delete", "move", "fetch" };

    /// <summary>What a tool call is: one of ours, something else for sure, or it doesn't say.</summary>
    private static bool? Ours(JsonElement call)
    {
        var name = AcpClient.Str(call, "name");
        call = call.TryGetProperty("rawInput", out var raw) ? raw : default;
        if (AiGuard.OurTool(name ?? "call_mcp_tool", call) != null) return true;
        if (name != null) return name == "call_mcp_tool" && AcpClient.Str(call, "ServerName") == null ? null : false;
        return AcpClient.Str(call, "ServerName") != null || AcpClient.Str(call, "CommandLine") != null || AcpClient.Str(call, "command") != null ? false : null;
    }

    private static bool Touches(JsonElement call) =>
        Reaching.Contains(AcpClient.Str(call, "kind")) || (call.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array && c.EnumerateArray().Any(x => AcpClient.Str(x, "type") is "diff" or "terminal"));

    private readonly Dictionary<string, (bool? Ours, bool Touches)> _calls = new();

    /// <summary>Everything that reaches outside has to have been past the guard. If one hasn't, the guard isn't working, and it's over.</summary>
    private void Watch(JsonElement u)
    {
        var id = AcpClient.Str(u, "toolCallId") ?? "";
        var status = AcpClient.Str(u, "status");
        bool past = false;
        lock (_lock)
        {
            var was = _calls.TryGetValue(id, out var w) ? w : default;
            var now = (Ours: Ours(u) ?? was.Ours, Touches: Touches(u) || was.Touches);
            _calls[id] = now;
            // Thinking and the like go on inside the program and aren't put to the guard.
            if (status == "completed" && (now.Ours == false ? AcpClient.Str(u, "kind") is not ("think" or "switch_mode") : now.Ours == null && now.Touches) && _done.Add(id))
            {
                // One that was turned down can still be reported as done with.
                if (now.Ours == false) past = ++_foreign > _denied;
                else past = ++_unknown > _approved + _denied - _foreign;
            }
        }
        Log($"{AcpClient.Str(u, "sessionUpdate")} name={AcpClient.Str(u, "name")} kind={AcpClient.Str(u, "kind")} status={status} title={Short(AiHelper.Clean(AcpClient.Str(u, "title") ?? ""))} input={Keys(u)} size={Size(u)}");
        if (past) Breach("It did something outside RayTuned that RayTuned's guard wasn't asked about.");
    }

    /// <summary>How much of an answer the program says it passed on. A long one can end up in a file instead.</summary>
    private static int Size(JsonElement call) => call.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().Sum(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("content", out var t) && t.ValueKind == JsonValueKind.Object ? AcpClient.Str(t, "text")?.Length ?? 0 : 0) : 0;

    private static string Keys(JsonElement call) => call.TryGetProperty("rawInput", out var r) && r.ValueKind == JsonValueKind.Object ? string.Join(",", r.EnumerateObject().Select(p => p.Name)) : "";

    /// <summary>The program asks before it does something. Only RayTuned's own tools get a yes, and only once.</summary>
    private string? Permit(JsonElement p)
    {
        var call = p.GetProperty("toolCall");
        bool? ours = Ours(call);
        bool ok;
        // One that doesn't say what it is can only be ours if the guard has just let one of ours through, and it can't be one that reaches outside.
        lock (_lock) ok = ours == true || (ours == null && !Touches(call) && _allowed.Values.Sum() > 0);
        var options = p.GetProperty("options").EnumerateArray().Select(o => (Id: AcpClient.Str(o, "optionId"), Kind: AcpClient.Str(o, "kind"))).ToList();
        Log($"permission name={AcpClient.Str(call, "name")} kind={AcpClient.Str(call, "kind")} input={Keys(call)} options={string.Join(",", options.Select(o => $"{o.Id}/{o.Kind}"))} -> {(ok ? "yes" : "no")}");
        if (!ok) { Add(AiChatPart.Refused, "It asked to do something outside RayTuned. RayTuned said no."); Tell(); }
        return ok ? options.FirstOrDefault(o => o.Kind == "allow_once").Id : options.FirstOrDefault(o => o.Kind == "reject_once").Id ?? options.FirstOrDefault(o => o.Kind == "reject_always").Id;
    }

    private void Breach(string what)
    {
        Log("BREACH " + what);
        End($"RayTuned closed the chat to be safe. {what} Your tune hasn't been changed.");
    }

    /// <summary>The guard reporting in, before the AI does something. An error is a no.</summary>
    /// <param name="name">What the AI wants to use.</param>
    /// <param name="ours">Which of RayTuned's tools that is, or null.</param>
    public AiReply Guard(string token, string name, string? ours)
    {
        lock (_lock)
        {
            if (_token.Length == 0 || token != _token || _state != AiChatState.Working) return new("This chat has ended.", true);
            Guarded = true;
            if (ours != null) { _allowed[ours] = _allowed.GetValueOrDefault(ours) + 1; _approved++; }
            else { _denied++; _items.Add(new(AiChatPart.Refused, $"It tried to use something outside RayTuned ({Short(AiHelper.Clean(name))}). RayTuned said no.")); }
        }
        Log($"guard {name} -> {(ours != null ? "yes" : "no")}");
        Tell();
        return new("", ours == null);
    }

    /// <summary>Whether a tool call from the chat may be answered: null if so, or what to say instead. The guard has to have been asked first.</summary>
    /// <param name="client">Who the connector says it is, without the "chat:" in front.</param>
    public AiReply? Refuse(string client, string tool)
    {
        lock (_lock)
        {
            if (_token.Length == 0 || client != $"{_token}:{_number.ToString(CultureInfo.InvariantCulture)}" || _state != AiChatState.Working) return new("This chat has ended.", true);
            if (_allowed.GetValueOrDefault(tool) > 0) { _allowed[tool]--; return null; }
        }
        Breach("Antigravity's program isn't running the guard that keeps the AI to RayTuned's own tools.");
        return new("RayTuned's guard didn't see this call, so the chat was closed.", true);
    }

    /// <summary>Answers what comes in on the line to the window, whoever it's from: the guard, this chat's connector, or another AI app's.</summary>
    public AiReply Answer(AiHelper helper, string client, string tool, JsonElement args)
    {
        if (client.StartsWith(AiGuard.Client, StringComparison.Ordinal)) return Guard(client[AiGuard.Client.Length..], tool, AcpClient.Str(args, "ours"));
        if (!client.StartsWith(Client, StringComparison.Ordinal)) return helper.Call(client, tool, args);
        if (Refuse(client[Client.Length..], tool) is { } no) return no;
        var before = helper.Waiting;
        var reply = helper.Call(client, tool, args);
        if (tool == "read_guide" && !reply.Error) { ReadGuide(helper.SentGuide(client)); return reply; }
        Did(tool, args, reply, tool == "propose_change" && !reply.Error && helper.Waiting is { } now && now != before ? now : null);
        return reply;
    }

    /// <summary>The guide goes out in parts, and only counts as read when all of it did.</summary>
    private void ReadGuide(bool all)
    {
        const string some = "Read part of the tuning guide", whole = "Read the tuning guide";
        lock (_lock)
        {
            int at = _items.FindLastIndex(i => i.Part == AiChatPart.Step && i.Text == some);
            if (at >= 0) { if (all) _items[at] = _items[at] with { Text = whole }; }
            else if (_items.Count == 0 || _items[^1].Text != whole) _items.Add(new(AiChatPart.Step, all ? whole : some));
        }
        Tell();
    }

    /// <summary>Puts what the AI did in the chat.</summary>
    private void Did(string tool, JsonElement args, AiReply reply, AiProposal? change)
    {
        if (change != null) Add(AiChatPart.Change, change.Summary, change);
        else if (StepText(tool, args, reply.Error) is { } s) lock (_lock) { if (_items.Count == 0 || _items[^1].Part != AiChatPart.Step || _items[^1].Text != s) _items.Add(new(AiChatPart.Step, s)); }
        Tell();
    }

    private static string? StepText(string tool, JsonElement args, bool error)
    {
        string A(string n) => AcpClient.Str(args, n) is { Length: > 0 } t ? AiHelper.Clean(t) : "it";
        if (error) return tool == "propose_change" ? "Tried a change that RayTuned turned down" : null;
        return tool switch
        {
            "tune_summary" => "Looked at the open tune",
            "list_tables" => "Looked through the tables",
            "read_table" => $"Read {A("table")}",
            "list_logs" => "Looked through the logs",
            "review_log" => $"Checked {A("log")}",
            "read_log" => $"Read part of {A("log")}",
            "log_on_table" => $"Laid {A("log")} over {A("table")}",
            "suggest_from_log" => $"Worked out what {A("log")} suggests for {A("table")}",
            "car_history" => "Read the car's history",
            "owner_notes" => "Read your notes",
            "proposal_status" => "Checked what you decided",
            _ => null,
        };
    }

    // ------------------------------------------------------------ for finding out what went wrong

    private readonly object _logLock = new();
    private long _logged;

    /// <summary>Kept beside the chat's folder: what kinds of messages went by, never what was said.</summary>
    private void Log(string line)
    {
        lock (_logLock)
            try
            {
                var file = Path.Combine(_folder, "chat.log");
                if (line.StartsWith("start ")) { File.Delete(file); _logged = 0; }
                if (_logged > 300_000) return;
                line = $"{DateTime.Now:HH:mm:ss.fff}  {line.ReplaceLineEndings(" ")}{Environment.NewLine}";
                _logged += line.Length;
                File.AppendAllText(file, line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
