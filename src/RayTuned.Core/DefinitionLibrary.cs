namespace RayTuned.Core;

/// <summary>
/// The definition files RayTuned knows about: every .xml in the folders the user added. When a ROM is opened,
/// the one whose ID matches is picked automatically. Nothing is bundled; the user decides what's in here.
/// </summary>
public sealed class DefinitionLibrary
{
    private readonly Dictionary<string, (DateTime Stamp, List<Definition> Defs)> _cache = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Folders { get; } = new();
    public List<string> Problems { get; } = new();

    private readonly object _lock = new();

    public IEnumerable<Definition> All
    {
        get { lock (_lock) return _cache.Values.SelectMany(v => v.Defs).ToList(); }
    }

    /// <summary>Reads (or re-reads changed) files in every folder. Safe to call often, from any thread.</summary>
    public void Refresh()
    {
        lock (_lock) RefreshLocked();
    }

    private void RefreshLocked()
    {
        Problems.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Folders.Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.xml", SearchOption.AllDirectories))
            {
                seen.Add(file);
                var stamp = File.GetLastWriteTimeUtc(file);
                if (_cache.TryGetValue(file, out var c) && c.Stamp == stamp) continue;
                try
                {
                    if (new FileInfo(file).Length > 40_000_000) throw new InvalidDataException("file is too big");
                    _cache[file] = (stamp, DefinitionReader.ParseFile(file));
                }
                catch (Exception e)
                {
                    _cache[file] = (stamp, new List<Definition>());
                    // Logger definitions and other XML files are fine to skip quietly.
                    if (!e.Message.Contains("Not an EcuFlash")) Problems.Add($"{Path.GetFileName(file)}: {e.Message}");
                }
            }
        }
        foreach (var gone in _cache.Keys.Where(k => !seen.Contains(k)).ToList()) _cache.Remove(gone);
    }

    /// <summary>Definitions for this ROM, best first: RayTuned's own, then EcuFlash, then RomRaider.</summary>
    public List<Definition> MatchesFor(byte[] rom, IEnumerable<Definition>? extra = null)
    {
        var pool = All.Concat(extra ?? Enumerable.Empty<Definition>()).ToList();
        return DefinitionResolver.Matching(rom, pool)
            .OrderByDescending(d => Path.GetFileName(d.SourceFile ?? "").StartsWith("RayTuned_", StringComparison.OrdinalIgnoreCase))
            .ThenBy(d => d.Format == "EcuFlash" ? 0 : 1)
            .ToList();
    }

    public ResolvedDefinition Resolve(Definition d, IEnumerable<Definition>? extra = null) =>
        DefinitionResolver.Resolve(d, All.Concat(extra ?? Enumerable.Empty<Definition>()));
}
