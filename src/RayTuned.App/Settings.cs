using System.IO;
using System.Text.Json;

namespace RayTuned.App;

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
