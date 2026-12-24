using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RayTuned.Core;

/// <summary>Looks on GitHub for a newer RayTuned. It only says there is one: nothing is downloaded or installed.</summary>
public static class AppUpdates
{
    public const string Page = "https://github.com/RayTheSavage/RayTunedWindowsApp/releases";
    private const string List = "https://api.github.com/repos/RayTheSavage/RayTunedWindowsApp/releases?per_page=20";
    private static readonly Regex Tag = new(@"^v?(\d{1,4})\.(\d{1,4})\.(\d{1,4})$", RegexOptions.CultureInvariant);

    /// <summary>A version such as "0.1.2" or "v0.1.2", or null if it's anything else.</summary>
    public static Version? Parse(string? tag) =>
        Tag.Match(tag?.Trim() ?? "") is { Success: true } m ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : null;

    public static bool IsNewer(string? version, string current) => Parse(version) is { } v && Parse(current) is { } now && v > now;

    /// <summary>The newest version that can be downloaded, if it's newer than <paramref name="current"/>. Betas count. Throws when offline.</summary>
    public static async Task<string?> NewerAsync(string current, HttpClient? client = null, CancellationToken ct = default)
    {
        using var own = client == null ? new HttpClient { Timeout = TimeSpan.FromSeconds(30) } : null;
        client ??= own!;
        using var ask = new HttpRequestMessage(HttpMethod.Get, List);
        ask.Headers.UserAgent.ParseAdd("RayTuned-desktop");
        ask.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var answer = await client.SendAsync(ask, ct).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        return Newest(await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false), current);
    }

    /// <summary>Picks the newest out of GitHub's list. Only the version number is taken from it.</summary>
    public static string? Newest(string json, string current)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        return doc.RootElement.EnumerateArray()
            .Where(r => r.ValueKind == JsonValueKind.Object && !(r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) && HasProgram(r))
            .Select(r => r.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? Parse(t.GetString()) : null)
            .Where(v => v != null).Max() is { } best && IsNewer(best.ToString(), current) ? best.ToString() : null;
    }

    private static bool HasProgram(JsonElement release) =>
        release.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Array && a.EnumerateArray().Any(x =>
            x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() is { } name &&
            (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)));
}
