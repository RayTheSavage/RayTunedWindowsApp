using System.IO;

namespace RayTuned.Core;

/// <summary>
/// The single source of truth for where RayTuned keeps its data — definitions, SUBUDS logger defs,
/// ROM features, logs and settings. Everything that used to hard-code <c>%AppData%\RayTuned</c> now
/// comes through here.
///
/// RayTuned can run portable: when a <c>RayTuned</c> data folder (or a <c>RayTuned.portable</c> marker
/// file) already sits next to the running .exe, data is kept in that folder — so the whole app runs
/// from a thumb drive and carries its definitions, logs and settings with it. Otherwise data lives in
/// <c>%AppData%\RayTuned</c>, the normal per-user location.
///
/// The marker (rather than a bare "is the exe folder writable?" test) is deliberate: the owner's own
/// build folder is writable too, and it gets wiped on every republish, so keying portability off
/// writability alone would quietly delete a desktop user's data each time they updated the app. A
/// portable copy is made by dropping a <c>RayTuned.portable</c> file (empty is fine) next to the exe;
/// the data folder it then creates keeps the app portable from that point on.
/// </summary>
public static class AppPaths
{
    private static readonly Lazy<(string Root, bool Portable)> _resolved = new(Resolve);

    /// <summary>The data root: <c>&lt;exe-dir&gt;\RayTuned</c> when portable, else <c>%AppData%\RayTuned</c>.</summary>
    public static string DataRoot => _resolved.Value.Root;

    /// <summary>True when data is kept next to the exe (portable / thumb-drive) rather than in %AppData%.</summary>
    public static bool IsPortable => _resolved.Value.Portable;

    /// <summary>Downloaded calibration/table definitions live here (per-source subfolders below).</summary>
    public static string Definitions => Sub("definitions");

    /// <summary>SUBUDS logger definitions live here.</summary>
    public static string SubUds => Sub("subuds");

    /// <summary>ROM feature packs (rom-features.xml and friends) live here.</summary>
    public static string RomFeatures => Sub("rom-features");

    /// <summary>Copies of factory ROMs seen on this PC, so a tune of one can be compared against its real stock.</summary>
    public static string StockRoms => Sub("stock");

    /// <summary>Every tune saved, read or written, with a copy of each ROM.</summary>
    public static string History => Sub("history");

    /// <summary>Saved logging sessions live here.</summary>
    public static string Logs => Sub("logs");

    /// <summary>The settings file, in the root of the data folder.</summary>
    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");

    /// <summary>The marker file name that forces portable mode when present next to the exe.</summary>
    public const string PortableMarker = "RayTuned.portable";

    private static string Sub(string name)
    {
        var p = Path.Combine(DataRoot, name);
        try { Directory.CreateDirectory(p); } catch { /* resolved lazily again on use */ }
        return p;
    }

    private static string AppDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RayTuned");

    /// <summary>The folder the running .exe sits in — resolved even under a single-file self-contained publish,
    /// where <see cref="AppContext.BaseDirectory"/> points at a temp extraction folder instead.</summary>
    private static string? ExeDir
    {
        get
        {
            try
            {
                var exe = Environment.ProcessPath;
                var dir = string.IsNullOrEmpty(exe) ? AppContext.BaseDirectory : Path.GetDirectoryName(exe);
                return string.IsNullOrEmpty(dir) ? null : dir;
            }
            catch { return null; }
        }
    }

    private static (string, bool) Resolve()
    {
        var exeDir = ExeDir;
        if (exeDir != null)
        {
            var portableRoot = Path.Combine(exeDir, "RayTuned");
            var markerPresent = File.Exists(Path.Combine(exeDir, PortableMarker));
            var folderPresent = Directory.Exists(portableRoot);
            if ((markerPresent || folderPresent) && TryEnsureWritable(portableRoot))
                return (portableRoot, true);
        }

        var appData = AppDataRoot;
        try { Directory.CreateDirectory(appData); } catch { /* best effort */ }
        return (appData, false);
    }

    private static bool TryEnsureWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".writetest");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}
