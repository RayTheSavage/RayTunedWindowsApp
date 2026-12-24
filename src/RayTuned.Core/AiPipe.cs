using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RayTuned.Core;

/// <summary>
/// The line between the connector an AI app starts and the RayTuned window. It's a named pipe on this PC that only the same Windows
/// user can open: one question a connection, as a line of JSON, and one line back.
/// </summary>
public static class AiPipe
{
    /// <summary>Named after the data folder, so a portable copy and the installed one never answer for each other.</summary>
    public static string NameFor(string dataRoot) =>
        "RayTuned.AiHelper." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataRoot).TrimEnd('\\', '/').ToLowerInvariant())))[..12].ToLowerInvariant();

    private const int MostBytes = 8_000_000;

    private static async Task<string?> ReadLine(Stream s, CancellationToken ct)
    {
        using var all = new MemoryStream();
        var buf = new byte[65536];
        while (true)
        {
            int n = await s.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n == 0) return null;
            int end = Array.IndexOf(buf, (byte)'\n', 0, n);
            all.Write(buf, 0, end < 0 ? n : end);
            if (all.Length > MostBytes) return null;
            if (end >= 0) return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
        }
    }

    private static byte[] Line(JsonObject o) => Encoding.UTF8.GetBytes(o.ToJsonString() + "\n");

    /// <summary>The window's end. Answers until it's disposed.</summary>
    public sealed class Server : IDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<string, string, JsonElement, AiReply> _call;

        /// <summary>Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> if another RayTuned window already answers.</summary>
        public Server(string name, Func<string, string, JsonElement, AiReply> call)
        {
            _call = call;
            _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            var ct = _stop.Token;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await _pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    wait.CancelAfter(TimeSpan.FromSeconds(10));
                    if (await ReadLine(_pipe, wait.Token).ConfigureAwait(false) is { } line)
                    {
                        var r = Answer(line);
                        wait.CancelAfter(TimeSpan.FromSeconds(20));
                        await _pipe.WriteAsync(Line(new JsonObject { ["text"] = r.Text, ["error"] = r.Error }), wait.Token).ConfigureAwait(false);
                        // The other end hangs up once it has the answer; hanging up first could cut it short.
                        await _pipe.ReadAsync(new byte[1], wait.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException) { if (_pipe.SafePipeHandle.IsClosed) return; }
                try { if (!ct.IsCancellationRequested) _pipe.Disconnect(); }
                catch (Exception e) when (e is IOException or InvalidOperationException) { }
            }
        }

        private AiReply Answer(string line)
        {
            try
            {
                using var d = JsonDocument.Parse(line);
                var o = d.RootElement;
                if (o.GetProperty("v").GetInt32() != 1) return new("The AI app is using another version of RayTuned than the one that's open. Ask the user to restart the AI app.", true);
                return _call(o.GetProperty("client").GetString() ?? "", o.GetProperty("tool").GetString() ?? "", o.TryGetProperty("args", out var a) ? a : default);
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return new("RayTuned couldn't read that request.", true); }
        }

        public void Dispose() { _stop.Cancel(); _pipe.Dispose(); }
    }

    public const string NotOpen = "RayTuned isn't open, or its AI helper is turned off. Ask the user to open RayTuned and turn it on under Options, AI helper, then try again.";

    /// <summary>The connector's end: asks the window, and says so if there's none.</summary>
    public static AiReply Ask(string name, string client, string tool, JsonElement args)
    {
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            // A window that's there may be busy with another question, so it gets longer.
            pipe.Connect(IsThere(name) ? 60_000 : 1_500);
            var ask = new JsonObject { ["v"] = 1, ["client"] = client, ["tool"] = tool };
            if (args.ValueKind == JsonValueKind.Object) ask["args"] = JsonNode.Parse(args.GetRawText());
            return Task.Run(async () =>
            {
                await pipe.WriteAsync(Line(ask), stop.Token).ConfigureAwait(false);
                if (await ReadLine(pipe, stop.Token).ConfigureAwait(false) is not { } line) return new AiReply("RayTuned closed before it answered. Try again.", true);
                using var d = JsonDocument.Parse(line);
                return new AiReply(d.RootElement.GetProperty("text").GetString() ?? "", d.RootElement.GetProperty("error").GetBoolean());
            }).GetAwaiter().GetResult();
        }
        catch (TimeoutException) { return new(NotOpen, true); }
        catch (UnauthorizedAccessException) { return new("RayTuned is open as administrator or as another Windows user, so it can't be reached. Ask the user to open it the normal way.", true); }
        catch (OperationCanceledException) { return new("RayTuned took too long to answer. Try again, or ask for less.", true); }
        catch (IOException) { return new("The line to RayTuned was cut. Try again.", true); }
    }

    private static bool IsThere(string name)
    {
        try { return Directory.EnumerateFiles(@"\\.\pipe\", name).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }
}

/// <summary>What <c>RayTuned.exe --ai-connector</c> does: speaks to the AI app that started it, and passes its questions to the window.</summary>
public static class AiConnector
{
    public const string Argument = "--ai-connector";

    /// <param name="chat">Set when it's started for RayTuned's own chat: which one.</param>
    public static int Run(Stream input, Stream output, string dataRoot, string version, string? chat = null)
    {
        string pipe = AiPipe.NameFor(dataRoot), client = chat != null ? AiChat.Client + chat : Guid.NewGuid().ToString("N");
        try { new McpServer(AiHelper.Tools, AiHelper.Instructions, version, (tool, args) => AiPipe.Ask(pipe, client, tool, args)).Run(input, output); }
        catch (IOException) { }   // the AI app went away
        return 0;
    }
}
