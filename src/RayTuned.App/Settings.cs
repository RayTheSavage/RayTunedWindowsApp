using System.IO;
using System.Text.Json;

namespace RayTuned.App;

/// <summary>Which wideband source feeds the fuel tuner.</summary>
public enum AfrSource
{
    /// <summary>The ECU's own A/F sensor, logged over SUBUDS (or OBD-II). No extra hardware. Default.</summary>
    Ecu,
    /// <summary>An external wideband controller on a serial port (Innovate, AEM, 14Point7, Zeitronix…).</summary>
    ExternalWideband,
}

/// <summary>Small things RayTuned remembers between runs, in %AppData%\RayTuned\settings.json.</summary>
public sealed class Settings
{
    public List<string> DefinitionFolders { get; set; } = new();
    public List<string> RecentFiles { get; set; } = new();
    public List<string> Starred { get; set; } = new();
    public bool ShowAllTables { get; set; }
    /// <summary>Set once the essential WRX tuning tables have been auto-starred, so it isn't redone every open.</summary>
    public bool StarredEssentials { get; set; }

    /// <summary>Log a lean set of values (fewer bytes per ECU read = fewer CAN frames = a higher sample rate). Default on.</summary>
    public bool FastLogging { get; set; } = true;

    /// <summary>The channels the user hand-picked to log (LogParam ids). Empty = let RayTuned choose automatically
    /// (the <see cref="FastLogging"/> set). When non-empty it overrides the automatic choice.</summary>
    public List<string> LogChannelIds { get; set; } = new();

    /// <summary>Where the AFR/lambda used for fuel tuning comes from. The ECU's own sensor (over SUBUDS/OBD) is the
    /// default and needs no extra hardware; an external wideband controller is for dyno/bench work.</summary>
    public AfrSource AfrSource { get; set; } = AfrSource.Ecu;

    /// <summary>Which external wideband controller is connected (a <see cref="RayTuned.Core.WidebandControllers"/> key),
    /// used only when <see cref="AfrSource"/> is <see cref="AfrSource.ExternalWideband"/>.</summary>
    public string WidebandController { get; set; } = "generic";

    /// <summary>Serial port the external wideband is on, e.g. "COM5". Null until the user picks one.</summary>
    public string? WidebandComPort { get; set; }

    /// <summary>Baud for the wideband serial port; 0 means use the controller preset's default baud.</summary>
    public int WidebandBaud { get; set; }

    /// <summary>Stoichiometric AFR of the fuel (14.7 petrol, ~9.8 E85), so lambda converts to AFR correctly.</summary>
    public double WidebandStoich { get; set; } = RayTuned.Core.WidebandReading.Gasoline;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RayTuned");
    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings Current { get; } = Load();

    private static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* a broken settings file just means starting fresh */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* not worth bothering the user about */ }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 8) RecentFiles.RemoveRange(8, RecentFiles.Count - 8);
        Save();
    }
}
