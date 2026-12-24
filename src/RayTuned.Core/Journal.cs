namespace RayTuned.Core;

/// <summary>
/// A short list of what happened, kept in app-log.txt, so a problem can still be reported after its message has left the
/// screen. VINs, mail addresses and the Windows user's folder name are taken out as each line is written.
/// </summary>
public static class Journal
{
    /// <summary>When the file passes this size, the older half goes.</summary>
    public const int MaxBytes = 200_000;
    private static readonly object Gate = new();

    public static string DefaultFile => System.IO.Path.Combine(AppPaths.DataRoot, "app-log.txt");

    /// <summary>Adds a line. It never throws: failing to note a problem mustn't cause another.</summary>
    public static void Add(string text, string? file = null, DateTime? when = null)
    {
        try
        {
            var line = $"{when ?? DateTime.Now:yyyy-MM-dd HH:mm:ss}  {OneLine(AiHelper.Clean(text))}{Environment.NewLine}";
            lock (Gate)
            {
                file ??= DefaultFile;
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes) Halve(file);
                File.AppendAllText(file, line);
            }
        }
        catch { /* a full or read-only disk */ }
    }

    private static string OneLine(string s) => string.Join(" | ", s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static void Halve(string file)
    {
        var lines = File.ReadAllLines(file);
        File.WriteAllLines(file + ".new", lines.Skip(lines.Length / 2));
        File.Move(file + ".new", file, overwrite: true);
    }

    /// <summary>The last lines of a text file, or nothing if there's no such file.</summary>
    public static IReadOnlyList<string> Tail(string file, int lines)
    {
        try
        {
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            f.Seek(-Math.Min(f.Length, 400L * lines), SeekOrigin.End);
            bool cut = f.Position > 0;
            using var r = new StreamReader(f);
            var all = r.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            if (cut) all.RemoveAt(0);   // it starts in the middle of a line
            if (all.Count > 0 && all[^1].Length == 0) all.RemoveAt(all.Count - 1);
            return all.Skip(Math.Max(0, all.Count - lines)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }
}
