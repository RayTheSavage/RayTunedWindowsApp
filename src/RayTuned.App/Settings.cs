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

/// <summary>Whether an AI app may work with RayTuned, and what it's told about the car.</summary>
public sealed class AiSettings
{
    public bool On { get; set; }
    /// <summary>What the AI helper sends has been read and agreed to.</summary>
    public bool Agreed { get; set; }
    public RayTuned.Core.AiCar Car { get; set; } = new();
    /// <summary>A text file about the car that the AI may read.</summary>
    public string? NotesFile { get; set; }
    /// <summary>The chat's model, if the user picked one, and how wide it is.</summary>
    public string? ChatModel { get; set; }
    public double ChatWidth { get; set; } = 350;
}

/// <summary>Small things RayTuned remembers between runs, in the RayTuned data folder (see <see cref="RayTuned.Core.AppPaths"/>).</summary>
public sealed class Settings
{
    public List<string> DefinitionFolders { get; set; } = new();
    public List<string> RecentFiles { get; set; } = new();
    public List<string> Starred { get; set; } = new();
    public bool ShowAllTables { get; set; }
    /// <summary>Set once the essential WRX tuning tables have been auto-starred, so it isn't redone every open.</summary>
    public bool StarredEssentials { get; set; }

    /// <summary>Parked: the old "fast logging" lean-set toggle is gone from the UI (the channel picker replaces it).
    /// The field stays so old settings files still load and the feature can return.</summary>
    public bool FastLogging { get; set; } = true;

    /// <summary>The channels the user hand-picked to log (LogParam ids). Empty = let RayTuned choose automatically.
    /// When non-empty it overrides the automatic choice.</summary>
    public List<string> LogChannelIds { get; set; } = new();

    /// <summary>The user unticked every ethanol channel. Otherwise a hand-picked set gets the main two when the tune has flex fuel.</summary>
    public bool NoEthanol { get; set; }

    /// <summary>Named channel sets the user saved.</summary>
    public Dictionary<string, List<string>> ChannelSets { get; set; } = new();

    /// <summary>Channels worked out from others, added to every log that has what they need.</summary>
    public List<RayTuned.Core.MathChannel> MathChannels { get; set; } = new()
    {
        new("Total fuel trim", "%", "stft + ltft"), new("Boost error", "psi", "boost - targetboost"), new("Fuel error", "%", "(lambda / targetlambda - 1) * 100"),
    };

    /// <summary>Ask GitHub once a day whether there are newer definitions.</summary>
    public bool CheckDefinitions { get; set; } = true;
    public DateTime DefinitionsChecked { get; set; }
    public bool DefinitionsBehind { get; set; }

    /// <summary>Ask GitHub once a day whether there's a newer RayTuned.</summary>
    public bool CheckUpdates { get; set; } = true;
    public DateTime UpdatesChecked { get; set; }
    /// <summary>The newer version the last check found.</summary>
    public string? UpdateFound { get; set; }

    /// <summary>Which live alarms are on and where they go off.</summary>
    public RayTuned.Core.AlarmSettings Alarms { get; set; } = new();

    /// <summary>The AI helper, off until the user turns it on.</summary>
    public AiSettings Ai { get; set; } = new();

    /// <summary>Window and panel layout.</summary>
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool Maximized { get; set; }
    /// <summary>The definition level the table list shows up to (1 Beginner to 5 Debug).</summary>
    public int TableLevel { get; set; } = 2;
    public double TreeWidth { get; set; } = 290;
    public double InspectorWidth { get; set; } = 292;
    public bool ShowInspector { get; set; } = true;
    public bool ShowGraph { get; set; } = true;

    /// <summary>The cable used last, so it's picked again next time.</summary>
    public string? LastAdapter { get; set; }

    /// <summary>The "use at your own risk" note has been read and accepted.</summary>
    public bool RiskAccepted { get; set; }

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

    public static string Folder => RayTuned.Core.AppPaths.DataRoot;
    private static string FilePath => RayTuned.Core.AppPaths.SettingsFile;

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
            // Written beside the old file and swapped in, so a crash halfway through can't lose every setting.
            File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(FilePath + ".new", FilePath, overwrite: true);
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
