namespace RayTuned.Core;

/// <summary>
/// The definition files RayTuned knows about: every .xml in the folders the user added. When a ROM is opened, the one whose
/// ID matches is picked automatically. Nothing is bundled; the user decides what's in here. Only the ROM IDs are kept in
/// memory: the full set for every supported car is hundreds of megabytes, and one ROM needs two or three files of it.
/// </summary>
public sealed class DefinitionLibrary
{
    private readonly Dictionary<string, (DateTime Stamp, List<DefinitionHeader> Roms)> _index = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Folders { get; } = new();
    public List<string> Problems { get; } = new();

    private readonly object _lock = new();

    /// <summary>Every definition there is, by ID only.</summary>
    public IReadOnlyList<DefinitionHeader> All
    {
        get { lock (_lock) return _index.Values.SelectMany(v => v.Roms).ToList(); }
    }

    /// <summary>Goes through new and changed files in every folder. Safe to call often, from any thread.</summary>
    public void Refresh()
    {
        lock (_lock)
        {
            Problems.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in Folders.Where(Directory.Exists))
            {
                foreach (var info in new DirectoryInfo(folder).EnumerateFiles("*.xml", SearchOption.AllDirectories))
                {
                    if (!seen.Add(info.FullName)) continue;
                    var stamp = info.LastWriteTimeUtc;
                    if (_index.TryGetValue(info.FullName, out var c) && c.Stamp == stamp) continue;
                    try { _index[info.FullName] = (stamp, DefinitionReader.Headers(info.FullName)); }
                    catch (Exception e)
                    {
                        _index[info.FullName] = (stamp, new List<DefinitionHeader>());
                        // Logger definitions and other XML files are fine to skip quietly.
                        if (!e.Message.Contains("Not an EcuFlash")) Problems.Add($"{info.Name}: {e.Message}");
                    }
                }
            }
            foreach (var gone in _index.Keys.Where(k => !seen.Contains(k)).ToList()) _index.Remove(gone);
        }
    }

    /// <summary>
    /// Definitions for this ROM, best first: RayTuned's own, then EcuFlash, then RomRaider. A file that turns out to be
    /// unreadable is left out and named in <see cref="Problems"/>.
    /// </summary>
    public List<Definition> MatchesFor(byte[] rom, IEnumerable<Definition>? extra = null)
    {
        var found = new List<Definition>();
        foreach (var h in All.Where(h => !h.IsBase && h.RomId.MatchesRom(rom)))
            try { found.Add(DefinitionReader.Read(h)); }
            catch (Exception e) { lock (_lock) Problems.Add($"{Path.GetFileName(h.File)}: {e.Message}"); }
        found.AddRange((extra ?? Enumerable.Empty<Definition>()).Where(d => !d.IsBase && d.RomId.MatchesRom(rom)));
        return found
            .OrderByDescending(d => Path.GetFileName(d.SourceFile ?? "").StartsWith("RayTuned_", StringComparison.OrdinalIgnoreCase))
            .ThenBy(d => d.Format == "EcuFlash" ? 0 : 1)
            .ToList();
    }

    /// <summary>Merges in the base definitions a definition is built on.</summary>
    public ResolvedDefinition Resolve(Definition d, IEnumerable<Definition>? extra = null)
    {
        var all = All;
        var more = extra?.ToList() ?? new();
        // Exact first: LF9C000B and LF9C000b are different calibrations. A hand-made file that got the case wrong still resolves.
        Definition? Find(string id)
        {
            foreach (var how in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
            {
                if (all.FirstOrDefault(h => string.Equals(h.RomId.XmlId, id, how)) is { } h) return DefinitionReader.Read(h);
                if (more.FirstOrDefault(x => string.Equals(x.RomId.XmlId, id, how)) is { } x) return x;
            }
            return null;
        }
        return DefinitionResolver.Resolve(d, Find);
    }
}
