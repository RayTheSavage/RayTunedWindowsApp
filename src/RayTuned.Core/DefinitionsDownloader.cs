using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace RayTuned.Core;

/// <summary>
/// Fetches the current RomRaider definitions straight from Jengacat's projects on GitHub, so an update needs
/// nothing but the app: the turbo WRX from subaru-dit-defs, and the naturally-aspirated FR-S / BRZ / 86 from
/// subaru-h4na-defs. This is the only thing in RayTuned that goes online: it reads public files from these two
/// repos and sends nothing about the car or the computer anywhere.
///
/// Unlike EcuFlash's one-file-per-calibration layout, each RomRaider platform file holds a whole platform's
/// worth of calibrations in one &lt;roms&gt; document (up to tens of MB) — a shared "_BASE" entry plus every
/// calibration, each naming its base with &lt;rom base="..."&gt;. <see cref="DownloadAndSplitAsync"/> streams that
/// straight into one-&lt;rom&gt;-per-file pieces, never holding more than one calibration in memory. The desktop's
/// <see cref="DefinitionReader"/> already resolves a rom's base across the whole folder (the same include-merge
/// EcuFlash uses), so the split files work together exactly like EcuFlash's shared-base layout.
/// </summary>
public static class DefinitionsDownloader
{
    private const string UserAgent = "RayTuned-desktop";

    /// <summary>One upstream repo folder to pull RomRaider platform files from, and which of its files to keep.</summary>
    private sealed record Source(string Label, string ApiUrl, Func<string, bool> Keep);

    private static readonly Source[] Sources =
    {
        // Turbo WRX: FA20DIT (2015–2021), FA24DIT (2022+) and the FA20_Early/FA24_Early variant files. The non-WRX
        // FB16DIT file and the separate Checksum files are skipped — the same WRX-only scope as the rest of RayTuned.
        new("WRX", "https://api.github.com/repos/Jengacat/subaru-dit-defs/contents/definitions/romraider",
            name => IsRomRaider(name) &&
                    (name.StartsWith("FA20", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("FA24", StringComparison.OrdinalIgnoreCase))),
        // Naturally-aspirated FR-S / BRZ / 86: the BRZ/86-targeted files (H4NA_BRZ_SH72531 = the 1.25 MB Denso cars
        // RayTuned supports, plus the newer GR86). The large all-market platform files are left out.
        new("FR-S / BRZ / 86", "https://api.github.com/repos/Jengacat/subaru-h4na-defs/contents/definitions/romraider",
            name => IsRomRaider(name) && name.StartsWith("H4NA_BRZ_", StringComparison.OrdinalIgnoreCase)),
    };

    private static bool IsRomRaider(string name) =>
        name.EndsWith("RomRaider.xml", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("Checksum", StringComparison.OrdinalIgnoreCase);

    public sealed record RemoteFile(string Name, string DownloadUrl);

    public sealed record Result(int Platforms, int Calibrations, IReadOnlyList<string> Problems);

    /// <summary>Default place the downloaded definitions are stored, and auto-added to the definition folders.</summary>
    public static string DefaultTargetDir =>
        System.IO.Path.Combine(AppPaths.Definitions, "jengacat");

    private static HttpClient NewClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return c;
    }

    /// <summary>The platform definition files to download across every source (WRX + FR-S/BRZ/86), already filtered
    /// to RayTuned's scope. Throws on a network problem.</summary>
    public static async Task<IReadOnlyList<RemoteFile>> ListLatestAsync(HttpClient client, CancellationToken ct = default)
    {
        var all = new List<RemoteFile>();
        foreach (var src in Sources)
            all.AddRange(await ListSourceAsync(client, src, ct).ConfigureAwait(false));
        return all;
    }

    private static async Task<IReadOnlyList<RemoteFile>> ListSourceAsync(HttpClient client, Source src, CancellationToken ct)
    {
        using var resp = await client.GetAsync(src.ApiUrl, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var files = new List<RemoteFile>();
        foreach (var o in doc.RootElement.EnumerateArray())
        {
            if (o.TryGetProperty("type", out var t) && t.GetString() != "file") continue;
            var name = o.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var url = o.TryGetProperty("download_url", out var d) ? d.GetString() : null;
            if (string.IsNullOrEmpty(url) || !src.Keep(name)) continue;
            files.Add(new RemoteFile(name, url));
        }
        return files;
    }

    /// <summary>
    /// Downloads one platform file and splits it into its calibrations, writing each as a small single-&lt;rom&gt;
    /// RomRaider file (named by its xmlid) into <paramref name="targetDir"/>. The 50+ MB response is streamed
    /// through <see cref="XmlReader"/>, so no more than one calibration's XML is ever in memory. Returns how many
    /// calibration files were written.
    /// </summary>
    public static async Task<int> DownloadAndSplitAsync(
        HttpClient client, RemoteFile file, string targetDir, CancellationToken ct = default)
    {
        System.IO.Directory.CreateDirectory(targetDir);
        using var resp = await client.GetAsync(file.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await SplitStreamAsync(stream, targetDir, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Splits one RomRaider platform &lt;roms&gt; document (from any stream — the network, or a file) into
    /// one-&lt;rom&gt;-per-file pieces written into <paramref name="targetDir"/>, streaming so no more than one
    /// calibration's XML is ever in memory. Returns how many files were written. Decoupled from the network so
    /// the same split used for the WRX and H4 NA downloads can be exercised offline.
    /// </summary>
    public static async Task<int> SplitStreamAsync(Stream stream, string targetDir, CancellationToken ct = default)
    {
        System.IO.Directory.CreateDirectory(targetDir);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            IgnoreWhitespace = false,
            IgnoreComments = true,
            Async = true,
            XmlResolver = null,
        };
        using var reader = XmlReader.Create(stream, settings);

        int written = 0;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!reader.EOF)
        {
            ct.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element && reader.Name == "rom")
            {
                // ReadOuterXmlAsync pulls this one <rom>…</rom> and leaves the reader on the next node.
                var romXml = await reader.ReadOuterXmlAsync().ConfigureAwait(false);
                var xmlId = XmlIdOf(romXml);
                if (xmlId == null) continue;

                var name = UniqueFileName(xmlId, usedNames);
                var body = $"<roms>\n{romXml}\n</roms>\n";
                await System.IO.File.WriteAllTextAsync(
                    System.IO.Path.Combine(targetDir, name), body, new UTF8Encoding(false), ct).ConfigureAwait(false);
                written++;
            }
            else
            {
                await reader.ReadAsync().ConfigureAwait(false);
            }
        }
        return written;
    }

    /// <summary>
    /// Lists and downloads every current WRX platform file into <paramref name="targetDir"/> (defaults to
    /// <see cref="DefaultTargetDir"/>), splitting each into per-calibration files. A problem with one file is
    /// collected and the rest still download. <paramref name="onStep"/> reports progress for the UI.
    /// </summary>
    public static async Task<Result> UpdateAllAsync(
        string? targetDir = null, Action<string>? onStep = null, CancellationToken ct = default)
    {
        targetDir ??= DefaultTargetDir;
        using var client = NewClient();

        onStep?.Invoke("Checking Jengacat's repos…");
        var files = await ListLatestAsync(client, ct).ConfigureAwait(false);
        if (files.Count == 0)
            return new Result(0, 0, new[] { "No RomRaider definition files were found upstream." });

        System.IO.Directory.CreateDirectory(targetDir);
        int totalCals = 0, platforms = 0;
        var problems = new List<string>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            onStep?.Invoke($"Downloading {f.Name}…");
            try
            {
                int n = await DownloadAndSplitAsync(client, f, targetDir, ct).ConfigureAwait(false);
                totalCals += n;
                platforms++;
                onStep?.Invoke($"{f.Name}: {n} calibrations.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                problems.Add($"{f.Name}: {e.Message}");
            }
        }
        return new Result(platforms, totalCals, problems);
    }

    private static string? XmlIdOf(string romXml)
    {
        try
        {
            // One <rom> element — small, safe to load into memory.
            var el = XElement.Parse(romXml);
            var id = el.Element("romid")?.Element("xmlid")?.Value;
            return string.IsNullOrWhiteSpace(id) ? null : id.Trim();
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string UniqueFileName(string xmlId, HashSet<string> used)
    {
        var safe = new StringBuilder(xmlId.Length);
        foreach (var ch in xmlId)
            safe.Append(Array.IndexOf(System.IO.Path.GetInvalidFileNameChars(), ch) >= 0 ? '_' : ch);
        var baseName = safe.Length == 0 ? "rom" : safe.ToString();
        var name = baseName + ".xml";
        int i = 2;
        while (!used.Add(name)) name = $"{baseName}_{i++}.xml";
        return name;
    }
}
