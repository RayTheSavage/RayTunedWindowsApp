using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RayTuned.Core;

/// <summary>An answer that says no. The code is the protocol's.</summary>
public sealed class AcpError : Exception
{
    public const int SignInNeeded = -32000;
    public int Code { get; }
    public AcpError(int code, string message) : base(message) => Code = code;
}

/// <summary>
/// The Agent Client Protocol (agentclientprotocol.com), version 1, from the side of the window the user types in: one JSON message a
/// line, over the agent program's standard input and output. Offers the agent nothing: no files and no terminal.
/// </summary>
public sealed class AcpClient : IDisposable
{
    public const int Version = 1;
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Stream _to, _from;
    private readonly object _write = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _waiting = new();
    private long _id;
    private int _closed;

    /// <summary>Something happened in a session. Called on the reading thread, in order, with the update itself.</summary>
    public Action<JsonElement>? Update { get; init; }
    /// <summary>The agent asks whether it may do something. Gives back the option to pick, or null for none of them.</summary>
    public Func<JsonElement, string?>? Permission { get; init; }
    /// <summary>The program hung up.</summary>
    public Action? Closed { get; init; }

    public AcpClient(Stream toAgent, Stream fromAgent) => (_to, _from) = (toAgent, fromAgent);

    public void Listen() => new Thread(Read) { IsBackground = true, Name = "AI chat" }.Start();

    /// <summary>Asks and waits. Throws <see cref="AcpError"/> for a no, <see cref="IOException"/> if the program goes away and
    /// <see cref="TimeoutException"/> if it takes too long.</summary>
    public async Task<JsonElement> Send(string method, JsonObject p, TimeSpan? wait = null)
    {
        long id = Interlocked.Increment(ref _id);
        var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = done;
        try
        {
            if (_closed != 0) throw new IOException("The program has closed.");
            Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = p });
            return await (wait is { } w ? done.Task.WaitAsync(w) : done.Task).ConfigureAwait(false);
        }
        finally { _waiting.TryRemove(id, out _); }
    }

    public void Notify(string method, JsonObject p) => Write(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = p });

    private void Write(JsonObject o)
    {
        var b = Encoding.UTF8.GetBytes(o.ToJsonString(Json) + "\n");
        try { lock (_write) { _to.Write(b, 0, b.Length); _to.Flush(); } }
        catch (ObjectDisposedException) { throw new IOException("The program has closed."); }
    }

    private void Read()
    {
        try
        {
            using var r = new StreamReader(_from, new UTF8Encoding(false), false, 65536);
            while (r.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                JsonElement m;
                try { using var d = JsonDocument.Parse(line.TrimStart('\uFEFF')); m = d.RootElement.Clone(); }
                catch (JsonException) { continue; }   // not a message
                try { Take(m); }
                catch (Exception e) when (e is InvalidOperationException or FormatException or KeyNotFoundException) { }   // a shape this doesn't know
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        Interlocked.Exchange(ref _closed, 1);
        foreach (var k in _waiting.Keys) if (_waiting.TryRemove(k, out var t)) t.TrySetException(new IOException("The program has closed."));
        Closed?.Invoke();
    }

    private void Take(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return;
        bool asked = m.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String;
        if (m.TryGetProperty("method", out var me) && me.ValueKind == JsonValueKind.String)
        {
            var p = m.TryGetProperty("params", out var pe) ? pe : default;
            string method = me.GetString()!;
            if (!asked) { if (method == "session/update" && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("update", out var u) && u.ValueKind == JsonValueKind.Object) Update?.Invoke(u); return; }
            var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()) };
            if (method == "session/request_permission")
            {
                string? pick = null;
                try { pick = Permission?.Invoke(p); }
                catch (Exception e) when (e is InvalidOperationException or FormatException or KeyNotFoundException) { }   // what can't be read isn't allowed
                answer["result"] = new JsonObject { ["outcome"] = pick == null ? new JsonObject { ["outcome"] = "cancelled" } : new JsonObject { ["outcome"] = "selected", ["optionId"] = pick } };
            }
            else answer["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"RayTuned doesn't offer {method}." };
            try { Write(answer); } catch (IOException) { }
            return;
        }
        if (!asked || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var n) || !_waiting.TryRemove(n, out var wait)) return;
        if (m.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            wait.TrySetException(new AcpError(err.TryGetProperty("code", out var c) && c.TryGetInt32(out var code) ? code : 0, Str(err, "message") ?? "It didn't say why."));
        else wait.TrySetResult(m.TryGetProperty("result", out var res) ? res : default);
    }

    /// <summary>A text property, or null if it isn't there or isn't text.</summary>
    internal static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public void Dispose()
    {
        Interlocked.Exchange(ref _closed, 1);
        try { _to.Dispose(); } catch (IOException) { }
    }
}
