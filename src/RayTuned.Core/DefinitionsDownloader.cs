using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace RayTuned.Core;

/// <summary>
/// Fetches the current RomRaider definitions straight from Jengacat's projects on GitHub, so an update needs
/// nothing but the app: the turbo cars from subaru-dit-defs, and the non-turbo ones from subaru-h4na-defs. This is
/// the only thing in RayTuned that goes online: it reads public files from these two repos and sends nothing about
/// the car or the computer anywhere.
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
        // Every turbo car: FA20DIT, FB16DIT, FA24DIT and the _Early variant files.
        new("turbo cars", "https://api.github.com/repos/Jengacat/subaru-dit-defs/contents/definitions/romraider", IsRomRaider),
        // Every non-turbo car. The BRZ, FR-S and 86 have files of their own (H4NA_BRZ_), next to the ones for the rest.
        new("non-turbo cars", "https://api.github.com/repos/Jengacat/subaru-h4na-defs/contents/definitions/romraider", IsRomRaider),
    };

    /// <summary>The SUBUDS logger definitions (which RAM address holds which value), from the same two projects.</summary>
    private static readonly (string Name, string Url)[] LoggerFiles =
    {
        ("DIT_Logger_SUBUDS.xml", "https://api.github.com/repos/Jengacat/subaru-dit-defs/contents/logger"),
        ("H4NA_Logger_SUBUDS.xml", "https://api.github.com/repos/Jengacat/subaru-h4na-defs/contents/logger"),
    };

    /// <summary>Downloads the current SUBUDS logger definitions. Each is checked to parse before it replaces the old one.</summary>
    public static async Task<Result> UpdateLoggersAsync(string? targetDir = null, Action<string>? onStep = null, CancellationToken ct = default)
    {
        targetDir ??= AppPaths.SubUds;
        using var client = NewClient();
        System.IO.Directory.CreateDirectory(targetDir);
        int files = 0, values = 0;
        var problems = new List<string>();
        foreach (var (name, url) in LoggerFiles)
        {
            try
            {
                onStep?.Invoke($"Downloading {name}…");
                var found = (await ListSourceAsync(client, new Source(name, url, n => n.Equals(name, StringComparison.OrdinalIgnoreCase)), ct).ConfigureAwait(false)).FirstOrDefault()
                    ?? throw new System.IO.InvalidDataException("it isn't in the project any more");
                var bytes = await client.GetByteArrayAsync(found.DownloadUrl, ct).ConfigureAwait(false);
                values += InstallLogger(bytes, System.IO.Path.Combine(targetDir, name));
                NoteVersion(targetDir, found);
                files++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { problems.Add($"{name}: {e.Message}"); }
        }
        return new Result(files, values, problems);
    }

    /// <summary>Saves a logger definition only if it reads properly, so a bad download can't break logging. Returns its value count.</summary>
    public static int InstallLogger(byte[] xml, string path)
    {
        var defs = SubUdsDef.Parse(new System.IO.MemoryStream(xml));
        if (defs.Count == 0) throw new System.IO.InvalidDataException("the file has no logger values in it");
        var temp = path + ".new";
        System.IO.File.WriteAllBytes(temp, xml);
        System.IO.File.Move(temp, path, overwrite: true);
        return defs.Count;
    }

    private static bool IsRomRaider(string name) =>
        name.EndsWith("RomRaider.xml", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("Checksum", StringComparison.OrdinalIgnoreCase);

    /// <summary>A file on GitHub. <paramref name="Sha"/> changes whenever its contents do.</summary>
    public sealed record RemoteFile(string Name, string DownloadUrl, string? Sha = null);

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
            files.Add(new RemoteFile(name, url, o.TryGetProperty("sha", out var h) ? h.GetString() : null));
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
    /// Splits one RomRaider platform &lt;roms&gt; document (from any stream: the network, or a file) into
    /// one-&lt;rom&gt;-per-file pieces written into <paramref name="targetDir"/>, streaming so no more than one
    /// calibration's XML is ever in memory. Returns how many files were written. Decoupled from the network so
    /// the same split can be exercised offline.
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

    // ------------------------------------------------------------ is there anything newer?

    /// <summary>Which version of each file was installed last, by GitHub's own hash of it.</summary>
    private const string VersionsName = "versions.json";

    /// <summary>True for a set downloaded by an older RayTuned, which had fewer cars.</summary>
    public static bool IsOlderSet => System.IO.Directory.Exists(DefaultTargetDir) && !System.IO.File.Exists(System.IO.Path.Combine(DefaultTargetDir, VersionsName));

    private static Dictionary<string, string> Versions(string dir)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(System.IO.File.ReadAllText(System.IO.Path.Combine(dir, VersionsName))) ?? new(); }
        catch { return new(); }   // installed before versions were kept: then anything upstream counts as newer
    }

    private static void NoteVersion(string dir, RemoteFile f)
    {
        if (f.Sha == null) return;
        var all = Versions(dir);
        all[f.Name] = f.Sha;
        var path = System.IO.Path.Combine(dir, VersionsName);
        System.IO.File.WriteAllText(path + ".new", JsonSerializer.Serialize(all));
        System.IO.File.Move(path + ".new", path, overwrite: true);
    }

    /// <summary>The files upstream that are new or have changed since they were installed here. Reads four short lists and downloads nothing.</summary>
    public static async Task<IReadOnlyList<string>> NewerAsync(string? definitionsDir = null, string? loggersDir = null, HttpClient? client = null, CancellationToken ct = default)
    {
        using var own = client == null ? NewClient() : null;
        client ??= own!;
        var newer = new List<string>();
        var have = Versions(definitionsDir ?? DefaultTargetDir);
        newer.AddRange((await ListLatestAsync(client, ct).ConfigureAwait(false)).Where(f => f.Sha != null && have.GetValueOrDefault(f.Name) != f.Sha).Select(f => f.Name));
        var loggers = Versions(loggersDir ?? AppPaths.SubUds);
        foreach (var (name, url) in LoggerFiles)
            newer.AddRange((await ListSourceAsync(client, new Source(name, url, n => n.Equals(name, StringComparison.OrdinalIgnoreCase)), ct).ConfigureAwait(false)).Where(f => f.Sha != null && loggers.GetValueOrDefault(f.Name) != f.Sha).Select(f => f.Name));
        return newer;
    }

    /// <summary>Which files each platform file was split into, so an update can clear away the ones that are gone upstream.</summary>
    private const string ManifestName = "installed.json";

    /// <summary>
    /// Moves one platform's split files from <paramref name="staged"/> into the live folder. Nothing in the live folder is
    /// touched until the whole platform has arrived and been read, so a dropped download leaves the old definitions working.
    /// Files an earlier update put there that this platform no longer has are removed; any other file is left alone.
    /// </summary>
    public static int InstallPlatform(string staged, string platform, string targetDir)
    {
        var names = System.IO.Directory.GetFiles(staged, "*.xml").Select(f => System.IO.Path.GetFileName(f)).ToList();
        if (names.Count == 0) throw new System.IO.InvalidDataException("the file has no calibrations in it");
        System.IO.Directory.CreateDirectory(targetDir);
        foreach (var n in names)
        {
            var to = System.IO.Path.Combine(targetDir, n);
            System.IO.File.Copy(System.IO.Path.Combine(staged, n), to + ".new", overwrite: true);
            System.IO.File.Move(to + ".new", to, overwrite: true);
        }

        var manifest = System.IO.Path.Combine(targetDir, ManifestName);
        Dictionary<string, List<string>> all;
        try { all = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(System.IO.File.ReadAllText(manifest)) ?? new(); }
        catch { all = new(); }   // none yet, or unreadable: then nothing is known to be old, and nothing is removed
        var before = all.GetValueOrDefault(platform) ?? new();
        all[platform] = names;
        var current = all.Values.SelectMany(v => v).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in before.Where(n => !current.Contains(n) && n == System.IO.Path.GetFileName(n)))
            try { System.IO.File.Delete(System.IO.Path.Combine(targetDir, gone)); } catch { /* in use: it stays, which does no harm */ }
        System.IO.File.WriteAllText(manifest + ".new", JsonSerializer.Serialize(all));
        System.IO.File.Move(manifest + ".new", manifest, overwrite: true);
        return names.Count;
    }

    /// <summary>
    /// Lists and downloads every current platform file into <paramref name="targetDir"/> (defaults to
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

        int totalCals = 0, platforms = 0;
        var problems = new List<string>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            onStep?.Invoke($"Downloading {f.Name}…");
            var staged = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "raytuned-definitions-" + Guid.NewGuid().ToString("N"));
            try
            {
                await DownloadAndSplitAsync(client, f, staged, ct).ConfigureAwait(false);
                int n = InstallPlatform(staged, f.Name, targetDir);
                NoteVersion(targetDir, f);
                totalCals += n;
                platforms++;
                onStep?.Invoke($"{f.Name}: {n} calibrations.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                problems.Add($"{f.Name}: {e.Message}");
            }
            finally { try { System.IO.Directory.Delete(staged, true); } catch { } }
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
