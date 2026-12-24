using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RayTuned.Core;

/// <summary>A running agent program. The checks have one that isn't a program.</summary>
public interface IAgentLink : IDisposable
{
    Stream To { get; }
    Stream From { get; }
    /// <summary>The last thing it complained about, for the user to read. It's never saved.</summary>
    string LastError { get; }
}

/// <summary>
/// Google's command-line Antigravity ("agy"), as the user installed it, running in the background for the chat. It signs in by itself:
/// RayTuned never sees the account, the password or a key, and passes nothing on.
/// </summary>
public sealed class AgentProcess : IAgentLink
{
    public const string InstallCommand = "irm https://antigravity.google/cli/install.ps1 | iex";
    public const string InstallPage = "https://antigravity.google/docs/getting-started?tab=cli";

    private readonly Process _p;
    public Stream To => _p.StandardInput.BaseStream;
    public Stream From => _p.StandardOutput.BaseStream;
    public string LastError { get; private set; } = "";

    private AgentProcess(Process p) => _p = p;

    /// <summary>Where agy is on this PC: Google's own place for it, or anywhere on the path. Null if it isn't installed.</summary>
    public static string? Find(string? localAppData = null, string? path = null)
    {
        var places = new List<string> { Path.Combine(localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin") };
        places.AddRange((path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Trim('"')));
        foreach (var p in places)
            try { if (Path.IsPathFullyQualified(p) && File.Exists(Path.Combine(p, "agy.exe"))) return Path.Combine(p, "agy.exe"); }
            catch (ArgumentException) { }
        return null;
    }

    /// <summary>
    /// Sets out the folder the chat runs in. It holds nothing of the user's, only the guard. (An agent of its own, limited to one tool, was
    /// tried here: agy 1.6.3 has no name for a server's tools in such a list and then answers nothing.) The guard's command has no
    /// quotes or spaces in it, so there's nothing for a command line to trip over; where RayTuned is comes in a variable.
    /// </summary>
    public static void Prepare(string folder, string token)
    {
        var own = Path.Combine(folder, ".agents");
        if (Directory.Exists(own)) Directory.Delete(own, true);
        Directory.CreateDirectory(own);
        Directory.CreateDirectory(Path.Combine(folder, "bin"));
        var hook = new JsonObject { ["type"] = "command", ["command"] = $"raytuned-guard {token}", ["timeout"] = 60 };
        var all = new JsonObject { ["raytuned"] = new JsonObject { ["PreToolUse"] = new JsonArray(new JsonObject { ["matcher"] = "*", ["hooks"] = new JsonArray(hook) }) } };
        File.WriteAllText(Path.Combine(own, "hooks.json"), all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(folder, "bin", "raytuned-guard.cmd"), $"@\"%RAYTUNED_EXE%\" {AiGuard.Argument} %1\r\n", Encoding.ASCII);
    }

    /// <param name="args">What goes after the program's name.</param>
    /// <param name="raytuned">RayTuned.exe, for the guard.</param>
    public static AgentProcess Start(string exe, IEnumerable<string> args, string folder, string raytuned)
    {
        var i = new ProcessStartInfo(exe) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var a in args) i.ArgumentList.Add(a);
        i.Environment["PATH"] = Path.Combine(folder, "bin") + ";" + Environment.GetEnvironmentVariable("PATH");
        i.Environment["RAYTUNED_EXE"] = raytuned;
        var p = new Process { StartInfo = i };
        var link = new AgentProcess(p);
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) link.LastError = e.Data.Trim(); };
        p.Start();
        p.BeginErrorReadLine();
        return link;
    }

    /// <summary>Hangs up, which is how it's told to end, and makes sure that it and whatever it started are gone.</summary>
    public void Dispose()
    {
        try { _p.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        try { if (!_p.WaitForExit(700)) _p.Kill(true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException or NotSupportedException) { }
        _p.Dispose();
    }
}
