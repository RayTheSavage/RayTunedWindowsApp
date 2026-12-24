using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RayTuned.App;
using RayTuned.Core;

namespace RayTuned.Screens;

/// <summary>
/// The stand-in for Antigravity as a program of its own: this one, started with <c>--stand-in</c>. It reads the guard from the folder
/// it's started in and runs it through cmd.exe, and starts RayTuned.exe as the connector, the way Google's program is documented to.
/// </summary>
static class ChatAgent
{
    public const string Argument = "--stand-in";
    private static string Script => Path.Combine(AppContext.BaseDirectory, "stand-in.json");

    /// <summary>What it does when it's asked, for the next one started.</summary>
    public static void Set(bool signedIn = true, object? proposal = null, string? final = null, (string, object?)[]? steps = null) => File.WriteAllText(Script, JsonSerializer.Serialize(new
    { signedIn, final, proposal = proposal == null ? null : JsonSerializer.Serialize(proposal), steps = steps?.Select(s => new { tool = s.Item1, args = s.Item2 }) }));

    /// <summary>Puts it in the place of Antigravity's program.</summary>
    public static void Use() => AiLink.Agent = (args, folder) => AgentProcess.Start(Environment.ProcessPath!, args.Prepend(Argument), folder, AiLink.Exe);

    public static int Serve(string[] args)
    {
        using var set = JsonDocument.Parse(File.ReadAllText(Script));
        var o = set.RootElement;
        var a = new StandIn { Guard = Guard, Connect = Connect, Die = () => Environment.Exit(3), SignedIn = o.GetProperty("signedIn").GetBoolean() };
        if (o.GetProperty("proposal").GetString() is { } p) a.Proposal = p;
        if (o.GetProperty("final").GetString() is { } f) a.Final = f;
        if (o.GetProperty("steps") is { ValueKind: JsonValueKind.Array } st) a.Steps = st.EnumerateArray().Select(s => (s.GetProperty("tool").GetString()!, s.GetProperty("args").ValueKind == JsonValueKind.Null ? null : (object?)s.GetProperty("args").Clone())).ToArray();
        return a.Run(args, Console.OpenStandardInput(), Console.OpenStandardOutput());
    }

    private static string? Guard(string name, JsonObject args)
    {
        using var hooks = JsonDocument.Parse(File.ReadAllText(Path.Combine(".agents", "hooks.json")));
        var h = hooks.RootElement.GetProperty("raytuned").GetProperty("PreToolUse")[0].GetProperty("hooks")[0];
        using var p = Process.Start(new ProcessStartInfo("cmd.exe") { Arguments = "/d /s /c \"" + h.GetProperty("command").GetString() + "\"", UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 })!;
        var ask = Encoding.UTF8.GetBytes(new JsonObject { ["hookEventName"] = "PreToolUse", ["cwd"] = Environment.CurrentDirectory, ["toolCall"] = new JsonObject { ["name"] = name, ["args"] = args.DeepClone() } }.ToJsonString());
        p.StandardInput.BaseStream.Write(ask); p.StandardInput.Close();
        var said = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30000)) { p.Kill(); return null; }
        return p.ExitCode == 0 && said.Trim().StartsWith('{') ? said : null;
    }

    private static Func<string, JsonNode?, string> Connect(JsonElement server)
    {
        var i = new ProcessStartInfo(server.GetProperty("command").GetString()!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in server.GetProperty("args").EnumerateArray()) i.ArgumentList.Add(a.GetString()!);
        var p = Process.Start(i)!;
        int id = 0;
        JsonElement Send(string method, JsonNode args)
        {
            p.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method, ["params"] = args }.ToJsonString()); p.StandardInput.Flush();
            return JsonDocument.Parse(p.StandardOutput.ReadLine()!).RootElement.GetProperty("result");
        }
        Send("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "stand-in", ["version"] = "0" } });
        return (tool, args) => Send("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args?.DeepClone() ?? new JsonObject() }).GetProperty("content")[0].GetProperty("text").GetString()!;
    }
}
