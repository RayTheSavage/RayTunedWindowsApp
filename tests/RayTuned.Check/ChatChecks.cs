using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RayTuned.Core;

/// <summary>The chat inside RayTuned, against a stand-in for Antigravity: what gets through, what doesn't, and what the user is told.</summary>
static class ChatChecks
{
    /// <summary>The stand-in on a pair of pipes, in place of a program.</summary>
    private sealed class Link : IAgentLink
    {
        private readonly AnonymousPipeServerStream _to = new(PipeDirection.Out), _from = new(PipeDirection.In);
        public Stream To => _to;
        public Stream From => _from;
        public string LastError { get; init; } = "";
        public bool Closed { get; private set; }

        public Link(StandIn agent, IReadOnlyList<string> args)
        {
            var input = new AnonymousPipeClientStream(PipeDirection.In, _to.GetClientHandleAsString());
            var output = new AnonymousPipeClientStream(PipeDirection.Out, _from.GetClientHandleAsString());
            new Thread(() => { using (input) using (output) agent.Run(args.ToArray(), input, output); }) { IsBackground = true }.Start();
        }

        public void Dispose() { Closed = true; _to.Dispose(); }
    }

    private sealed class Setup : IDisposable
    {
        public readonly string Folder = Path.Combine(Path.GetTempPath(), "raytuned-chat-" + Guid.NewGuid().ToString("N"));
        public readonly AiHelper Helper;
        public readonly AiChat Chat;
        public readonly List<string> Started = new();
        public StandIn Agent;
        public Link? Now;
        public bool Installed = true;
        public string Token = "", Error = "";
        /// <summary>What the guard says in place of the real answer.</summary>
        public Func<string?>? Guard;

        public Setup(AiState state, bool signedIn = true, string? unknown = null, int protocol = 1, string? hangs = null)
        {
            Helper = new AiHelper(() => state);
            Agent = new StandIn
            {
                SignedIn = signedIn, Unknown = unknown, Hangs = hangs, Protocol = protocol,
                Guard = (name, args) => Guard != null ? Guard() : AiGuard.Decide(new JsonObject { ["hookEventName"] = "PreToolUse", ["toolCall"] = new JsonObject { ["name"] = name, ["args"] = args.DeepClone() } }.ToJsonString(),
                    (n, ours) => Chat!.Answer(Helper, AiGuard.Client + Token, n, JsonSerializer.SerializeToElement(new { ours }))),
                Connect = server =>
                {
                    var who = server.GetProperty("args").EnumerateArray().Select(a => a.GetString()!).First(a => a.StartsWith(AiChat.Argument))[AiChat.Argument.Length..];
                    return (tool, args) => Chat!.Answer(Helper, AiChat.Client + who, tool, JsonSerializer.SerializeToElement(args ?? new JsonObject())).Text;
                },
            };
            Chat = new AiChat((args, token) => { Started.Add(string.Join(' ', args)); Token = token; return Installed ? Now = new Link(Agent, args) { LastError = Error } : null; }, Folder, @"C:\RayTuned\RayTuned.exe", "0.1.0") { CancelWait = TimeSpan.FromMilliseconds(300), HelloWait = TimeSpan.FromSeconds(hangs != null ? 0.5 : 20) };
        }

        public bool Wait(Func<bool> done, double seconds = 8) { var t = Stopwatch.StartNew(); while (!done()) { if (t.Elapsed.TotalSeconds > seconds) return false; Thread.Sleep(5); } return true; }
        public bool Start(string? model = null) { Chat.StartAsync(model).GetAwaiter().GetResult(); return Chat.State == AiChatState.Ready; }
        /// <summary>Asks, waits for the end, and gives back what was added to the chat.</summary>
        public List<AiChatItem> Say(string text, string? context = null)
        {
            int n = Chat.Items.Count;
            Chat.Send(text, context);
            Wait(() => Chat.State != AiChatState.Working);
            return Chat.Items.Skip(n).ToList();
        }

        public void Dispose() { Chat.Dispose(); try { Directory.Delete(Folder, true); } catch (IOException) { } }
    }

    private static string Show(IEnumerable<AiChatItem> items) => string.Join(" | ", items.Select(i => $"{i.Part}: {(i.Text.Length > 80 ? i.Text[..80] + "…" : i.Text).ReplaceLineEndings(" ")}"));

    /// <param name="change">A change the helper takes, as arguments for propose_change.</param>
    public static void Run(Action<bool, string> check, AiState state, object change)
    {
        Guard(check);
        Files(check);

        using (var s = new Setup(state))
        {
            check(s.Chat.State == AiChatState.Off && s.Start(), $"chat: starts ({s.Chat.Problem})");
            check(s.Started.Single() == "acp --disable-telemetry", "chat: started plainly, and never with permissions turned off");
            check(s.Agent.Mode == "default", "chat: asks before edits and commands, whatever the user's own setting is");
            check(s.Chat.Models.Count == 2 && s.Chat.Model == "fast", "chat: the account's models are listed");
            var a = s.Say("Check my newest log. My VIN is JF1VA1C60L9812345.", "The Logs page is open.");
            check(a[0].Part == AiChatPart.You && a[^1] is { Part: AiChatPart.Ai, Text: "All done." } && a.Count(i => i.Part == AiChatPart.Step) == 3 && a.All(i => i.Part != AiChatPart.Refused), "chat: a question, what it looked at, and the answer in one piece: " + Show(a));
            check(s.Agent.Prompts[0] is var p && !p.Contains("9812345") && p.Contains("The Logs page is open.") && p.Contains("You are the AI helper inside RayTuned") && p.Contains("propose_change: {"), "chat: the VIN stays here, and the AI is told who it is and how to call its tools");
            check(s.Chat.Guarded, "chat: the guard was asked");
            check(s.Agent.Code != null && s.Agent.TooLong == 0, "chat: the whole guide reaches the AI");
            s.Say("And now?");
            check(!s.Agent.Prompts[1].Contains("You are the AI helper"), "chat: it's told once");
            var bad = s.Say("[broken]");
            check(bad.Count == 2 && bad[1] is { Part: AiChatPart.Problem } b0 && b0.Text.StartsWith("Antigravity says: failed to construct") && s.Chat.State == AiChatState.Ready, "chat: an error said as an answer is shown as one: " + Show(bad));
            s.Say("Once more");
            check(s.Agent.Prompts[^1].Contains("You are the AI helper"), "chat: and the AI is told again who it is");
            foreach (var x in new[] { "[asks]", "[vague]", "[short name]" })
                check(s.Say(x) is var t && t[^1].Text.Contains("Rev 3.bin") && t.All(i => i.Part != AiChatPart.Refused), $"chat: RayTuned's own tools get through {x}: " + Show(t));
            check(s.Agent.Answers.TrueForAll(x => x.EndsWith(": yes")) && s.Agent.Answers.Count == 2, "chat: one yes at a time, never always: " + string.Join(", ", s.Agent.Answers));

            var cmd = s.Say("[command]");
            check(cmd[^1].Text == "denied" && cmd.Any(i => i.Part == AiChatPart.Refused && i.Text.Contains("run_command")) && s.Chat.State == AiChatState.Ready, "chat: a command is turned down, and the user is told: " + Show(cmd));
            var others = s.Say("[others]");
            check(others[^1].Text == string.Join(",", Enumerable.Repeat("denied", 7)) && s.Chat.State == AiChatState.Ready, "chat: so are files, the web, other agents, other servers and tools that only look like ours: " + others[^1].Text);

            s.Agent.Proposal = JsonSerializer.Serialize(change);
            var c = s.Say("[change]");
            check(c.SingleOrDefault(i => i.Part == AiChatPart.Change) is { Change: { State: AiProposalState.Waiting } pr } && pr == s.Helper.Waiting, "chat: a change shows up as one, waiting for the user: " + Show(c));
            check(!state.Doc!.HasUnsavedEdits, "chat: and isn't in the tune");

            s.Chat.UseModelAsync("thorough").GetAwaiter().GetResult();
            check(s.Chat.Model == "thorough" && s.Agent.Model == "thorough", "chat: the model can be changed");
            s.Chat.NewChatAsync().GetAwaiter().GetResult();
            check(s.Chat.State == AiChatState.Ready && s.Chat.Items.Count == 0 && s.Agent.Methods.Contains("session/close") && s.Agent.Mode == "default", "chat: a new chat starts empty");
            var fresh = s.Say("[change] again");
            check(s.Agent.Prompts[^1].Contains("You are the AI helper"), "chat: and is told again who it is");

            var slow = Task.Run(() => s.Say("[slow]"));
            check(s.Wait(() => s.Chat.Items.Any(i => i.Part == AiChatPart.Ai && i.Text.StartsWith("0 1"))), "chat: the answer comes in as it's written");
            s.Chat.Send("Meanwhile");
            s.Chat.Cancel();
            var stopped = slow.GetAwaiter().GetResult();
            check(stopped[^1] is { Part: AiChatPart.Note, Text: "Stopped." } && s.Chat.State == AiChatState.Ready && stopped.Count(i => i.Part == AiChatPart.You) == 1, "chat: Stop stops it, and one question goes at a time");
            var quota = s.Say("[quota]");
            check(quota[^1] is { Part: AiChatPart.Problem } q && q.Text.Contains("weekly limit") && s.Chat.State == AiChatState.Ready, "chat: running out is passed on in Antigravity's own words: " + Show(quota));

            check(s.Chat.Answer(s.Helper, "chat:wrong:1", "tune_summary", default).Error && s.Chat.State == AiChatState.Ready, "chat: a stranger gets nothing");
            check(s.Chat.Answer(s.Helper, AiGuard.Client + "wrong", "call_mcp_tool", JsonSerializer.SerializeToElement(new { ours = "tune_summary" })).Error, "chat: nor does a stranger's guard");
            check(!s.Chat.Answer(s.Helper, "someone else", "tune_summary", default).Error, "chat: another AI app still gets its answers");
            var log = File.ReadAllText(Path.Combine(s.Folder, "chat.log"));
            check(log.Contains("guard run_command -> no") && !log.Contains("newest log") && !log.Contains("All done"), "chat: its log has what happened, not what was said");
            var link = s.Now!;
            s.Chat.Stop();
            check(s.Chat.State == AiChatState.Off && s.Wait(() => link.Closed) && s.Chat.Items.Count == 0, "chat: stopping ends the program");
        }

        // A program that doesn't run the guard.
        foreach (var (ask, what) in new[] { ("[noguard command]", "asks for a command"), ("[noguard allowed]", "runs a command without a word"), ("[noguard read]", "reads a file without a word"), ("[noguard tool]", "calls one of RayTuned's tools") })
            using (var s = new Setup(state))
            {
                s.Start();
                var link = s.Now!;
                var t = s.Say(ask);
                if (ask == "[noguard command]") check(s.Agent.Answers.Single() == "run_command: no" && t[^1].Text == "not allowed", $"chat: without the guard, one that {what} is told no");
                else check(s.Chat.State == AiChatState.Stopped && s.Chat.Problem!.Contains("closed the chat to be safe") && s.Wait(() => link.Closed), $"chat: without the guard, one that {what} is closed: {s.Chat.State} {s.Chat.Problem}");
            }
        foreach (var said in new[] { null, "{\"decision\":\"allow\"}" })
            using (var s = new Setup(state) { Guard = () => said })
            {
                s.Start();
                var t = s.Say("Hello");
                check(s.Chat.State == AiChatState.Stopped && t.All(i => i.Part != AiChatPart.Step), $"chat: with another program's guard or a broken one, nothing is given out ({said ?? "none"})");
            }

        using (var s = new Setup(state) { Installed = false })
        {
            s.Start();
            check(s.Chat.State == AiChatState.NotInstalled, "chat: says so when Antigravity's program isn't there");
            s.Chat.Send("Check my newest log");
            check(s.Chat.Next == "Check my newest log" && s.Chat.Items.Count == 0, "chat: and keeps the question");
            s.Installed = true;
            s.Start();
            check(s.Wait(() => s.Chat.State == AiChatState.Ready && s.Chat.Items.Count > 3) && s.Chat.Items[0].Text == "Check my newest log" && s.Chat.Next == null, "chat: which goes out once it is");
        }
        using (var s = new Setup(state, signedIn: false))
        {
            s.Start("thorough");
            check(s.Chat.State == AiChatState.SignedOut, "chat: says so when nobody is signed in");
            s.Chat.SignInAsync().GetAwaiter().GetResult();
            check(s.Chat.State == AiChatState.Ready && s.Agent.Methods.Contains("authenticate"), "chat: Antigravity signs the user in by itself, with Google and not with a key");
            check(s.Agent.Model == "thorough", "chat: the model picked last time is picked again");
            s.Say("[signed out]");
            check(s.Chat.State == AiChatState.SignedOut && s.Chat.Next == "[signed out]" && s.Chat.Items.Count == 0, "chat: a sign-in that ran out keeps the question");
        }
        using (var s = new Setup(state, unknown: "--disable-telemetry"))
            check(s.Start() && s.Started.Count == 2 && s.Started[1] == "acp" && s.Say("Hello")[^1].Text == "All done.", "chat: an older version is started the plain way, and is guarded all the same");
        using (var s = new Setup(state, hangs: "--disable-telemetry")) check(s.Start() && s.Started.Count == 2, "chat: so is one that hangs on the first way");
        using (var s = new Setup(state, hangs: "acp")) check(!s.Start() && s.Chat.Problem!.StartsWith("Antigravity's program started but didn't answer."), "chat: one that never answers is given up on: " + s.Chat.Problem);
        using (var s = new Setup(state, unknown: "acp") { Error = @"unknown command in C:\Users\Somebody\x" })
            check(!s.Start() && s.Chat.State == AiChatState.Stopped && s.Chat.Problem!.Contains("unknown command") && !s.Chat.Problem.Contains("Somebody"), "chat: one that can't chat says why: " + s.Chat.Problem);
        using (var s = new Setup(state, protocol: 2)) check(!s.Start() && s.Chat.Problem!.Contains("another version of the chat protocol"), "chat: a protocol it doesn't know is refused");
        using (var s = new Setup(state)) { s.Start(); s.Say("[die]"); check(s.Chat.State == AiChatState.Stopped && s.Chat.Problem == "Antigravity's program closed.", "chat: a crash is noticed: " + s.Chat.Problem); check(s.Start() && s.Chat.Items[^1].Text.Contains("doesn't remember") && s.Say("Hello")[^1].Text == "All done.", "chat: and it can be started again, and says what it forgot"); }
        using (var s = new Setup(state)) { s.Start(); var t = Task.Run(() => s.Say("[deaf]")); s.Wait(() => s.Chat.State == AiChatState.Working); s.Chat.Cancel(); t.Wait(); check(s.Chat.State == AiChatState.Stopped && s.Chat.Problem!.Contains("didn't stop"), "chat: one that won't stop is closed"); }
    }

    private static void Guard(Action<bool, string> check)
    {
        string Ask(string asked, bool window = true) => JsonDocument.Parse(AiGuard.Decide(asked, (_, ours) => new("", !window || ours == null))).RootElement.GetProperty("decision").GetString()!;
        string Call(string name, object? args = null) => JsonSerializer.Serialize(new { toolCall = new { name, args = args ?? new { } } });
        var ours = Call("call_mcp_tool", new { ServerName = AiChat.Server, ToolName = "read_table", Arguments = new { table = "x" } });
        check(Ask(ours) == "auto_approve" && Ask(Call($"mcp_{AiChat.Server}_read_table")) == "auto_approve", "guard: RayTuned's tools are fine");
        check(Ask(ours, window: false) == "deny", "guard: unless the window says no or isn't there");
        check(new[] { "run_command", "write_file", "edit_file", "read_file", "search_web", "invoke_subagent", "schedule", "", "read_table", "mcp_raytuned_read_table", $"mcp_{AiChat.Server}_rm" }.All(n => Ask(Call(n)) == "deny"), "guard: nothing else is");
        check(Ask(Call("call_mcp_tool", new { ServerName = "raytuned", ToolName = "read_table" })) == "deny" && Ask(Call("call_mcp_tool", new { ServerName = AiChat.Server, ToolName = "rm" })) == "deny" && Ask(Call("call_mcp_tool")) == "deny", "guard: nor another server's tools");
        check(new[] { "", "oops", "[]", "{}", "{\"toolCall\":3}", "{\"toolCall\":{}}", "{\"toolCall\":{\"name\":3}}" }.All(x => Ask(x) == "deny"), "guard: what it can't read is a no");

        // As it's run: bytes in, a line out.
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        (int Code, string Said) Go(string text) { using var i = new MemoryStream(Encoding.UTF8.GetBytes(text)); using var o = new MemoryStream(); int c = AiGuard.Run(i, o, root, "abc"); return (c, Encoding.UTF8.GetString(o.ToArray())); }
        var t = Stopwatch.StartNew();
        check(Go(ours) is { Code: 0 } none && none.Said.Contains("deny") && t.Elapsed.TotalSeconds < 5, "guard: with no window it says no, and ends well");
        string got = "";
        using (new AiPipe.Server(AiPipe.NameFor(root), (c, n, a) => { got = $"{c} {n} {a}"; return new("", false); }))
        {
            check(Go(ours).Said.Contains("auto_approve") && got == "guard:abc call_mcp_tool {\"ours\":\"read_table\"}", "guard: tells the window which chat, and what: " + got);
            check(Go("\uFEFF" + ours + "\r\n") is { Code: 0 } b && b.Said.Contains("auto_approve") && Go("nonsense") is { Code: 0 } n && n.Said.Contains("deny") && n.Said.All(ch => ch < 128), "guard: whatever comes in, it answers");
        }
    }

    private static void Files(Action<bool, string> check)
    {
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-agy-" + Guid.NewGuid().ToString("N"));
        try
        {
            string home = Path.Combine(dir, "local"), bin = Path.Combine(home, "agy", "bin"), other = Path.Combine(dir, "other");
            check(AgentProcess.Find(home, $"{other};;relative;\"{bin}x\"") == null, "chat: finds nothing where there's nothing");
            Directory.CreateDirectory(bin); Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "agy.exe"), "");
            check(AgentProcess.Find(home, $"C:\\nope;\"{other}\"") == Path.Combine(other, "agy.exe"), "chat: finds Antigravity's program on the path");
            File.WriteAllText(Path.Combine(bin, "agy.exe"), "");
            check(AgentProcess.Find(home, other) == Path.Combine(bin, "agy.exe"), "chat: and first in Google's own place for it");

            var f = Path.Combine(dir, "a b", "chat");
            AgentProcess.Prepare(f, "one"); Directory.CreateDirectory(Path.Combine(f, ".agents", "agents")); File.WriteAllText(Path.Combine(f, ".agents", "left.json"), "{}");
            AgentProcess.Prepare(f, "two");
            using var h = JsonDocument.Parse(File.ReadAllText(Path.Combine(f, ".agents", "hooks.json")));
            var hook = h.RootElement.GetProperty("raytuned").GetProperty("PreToolUse")[0];
            check(hook.GetProperty("matcher").GetString() == "*" && hook.GetProperty("hooks")[0].GetProperty("command").GetString() == "raytuned-guard two" && !File.Exists(Path.Combine(f, ".agents", "left.json")), "chat: the guard is set for everything, fresh each time");
            check(!Directory.Exists(Path.Combine(f, ".agents", "agents")), "chat: and there's no agent file, which agy doesn't take");
            check(!Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories).Any(x => File.ReadAllText(x).Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase)), "chat: nothing about the user is in its folder");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
