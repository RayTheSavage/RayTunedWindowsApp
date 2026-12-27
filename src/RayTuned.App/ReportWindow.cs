using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// Puts together a problem report and shows all of it. Nothing is sent from here: the user copies or saves it, and decides
/// who gets it.
/// </summary>
public sealed class ReportWindow : Window
{
    private static ReportWindow? _open;

    private readonly TextBox _what = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 74, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, MaxLength = 6000 };
    private readonly TextBox _all = new() { IsReadOnly = true, FontFamily = Ui.Mono, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8) };
    private readonly TextBlock _state = Ui.Text("", "Muted", wrap: true);
    private readonly ReportFacts _facts;
    private readonly IReadOnlyList<string> _events, _flash, _crashes;

    /// <summary>The report as it stands, exactly as it would be copied or saved.</summary>
    public string Report { get; private set; } = "";
    public string What { get => _what.Text; set { _what.Text = value; Rebuild(); } }

    public static void Open(MainWindow main)
    {
        if (_open != null) { _open.Activate(); return; }
        _open = new ReportWindow(main);
        _open.Show();
    }

    public ReportWindow(MainWindow main)
    {
        Title = "Report a problem"; Width = 780; Height = 660; MinWidth = 620; MinHeight = 460; Owner = main; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Style = Ui.S("RtWindow");
        DarkTitle.Apply(this);
        _facts = Facts(main);
        _events = Journal.Tail(Journal.DefaultFile, 150);
        _flash = Journal.Tail(Path.Combine(AppPaths.DataRoot, "flash-log.txt"), 150);
        _crashes = Journal.Tail(Path.Combine(AppPaths.DataRoot, "error.txt"), 60);

        var root = new DockPanel { Margin = new Thickness(18, 14, 18, 16) };
        void Top(FrameworkElement e, double t = 0) { DockPanel.SetDock(e, Dock.Top); e.Margin = new Thickness(0, t, 0, 0); root.Children.Add(e); }
        Top(Ui.Text("What did you do, and what happened instead of what you expected?", bold: true));
        Top(_what, 6);
        Top(Ui.Text("This is the whole report", bold: true), 14);
        Top(Ui.Text("It has the version, the car's model, the cable and what RayTuned did last. It has no ROM and no log, and VINs, mail addresses and your Windows folder name are taken out. File names stay in, so read it through.", "Muted", wrap: true), 3);

        var foot = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(foot, Dock.Bottom);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom }.With(14);
        Button B(string text, Action act, bool strong = false) { var b = new Button { Content = text, Margin = new Thickness(buttons.Children.Count == 0 ? 0 : 6, 0, 0, 0) }; if (strong) b.Style = Ui.S("Primary"); b.Click += (_, _) => act(); buttons.Children.Add(b); return b; }
        B("Copy", () => { if (Copy()) _state.Say("Copied.", "Ok"); });
        B("Save…", Save);
        B("Copy and open GitHub", () => { if (!Copy()) return; MainWindow.OpenWeb(ProblemReport.FormUrl(App.SourceUrl, _facts)); _state.Say("Copied. Paste it into the last box on GitHub's page.", "Ok"); }, true);
        DockPanel.SetDock(buttons, Dock.Right);
        foot.Children.Add(buttons);
        var notes = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        notes.Children.Add(Ui.Text("Nothing is sent from here. Anyone can read what's posted on GitHub. Without a GitHub account, save the report and send it to the person who gave you RayTuned.", "Muted", 12, wrap: true));
        notes.Children.Add(_state.With(0, 4));
        foot.Children.Add(notes);
        root.Children.Add(foot.With(0, 12));
        root.Children.Add(_all.With(0, 8));
        Content = new Grid { Children = { root } };

        // Typing shouldn't rebuild a long text on every key.
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        wait.Tick += (_, _) => { wait.Stop(); Rebuild(); };
        _what.TextChanged += (_, _) => { wait.Stop(); wait.Start(); };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        Closed += (_, _) => { wait.Stop(); if (_open == this) _open = null; };
        _state.Say("");
        Rebuild();
        Loaded += (_, _) => _what.Focus();
    }

    private void Rebuild() => _all.Text = Report = ProblemReport.Build(_facts, _what.Text, _events, _flash, _crashes);

    private bool Copy()
    {
        Rebuild();
        try { Clipboard.SetText(Report); return true; }
        catch { _state.Say("Another program is holding the clipboard. Try again, or save the report.", "Warn"); return false; }
    }

    private void Save()
    {
        Rebuild();
        var dlg = new SaveFileDialog { Title = "Save the report", FileName = $"RayTuned report {DateTime.Now:yyyy-MM-dd HHmm}.txt", Filter = "Text files (*.txt)|*.txt" };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllText(dlg.FileName, Report); _state.Say($"Saved as {Path.GetFileName(dlg.FileName)}.", "Ok"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _state.Say("Not saved: " + e.Message, "Bad"); }
    }

    /// <summary>What's known about the program, the car and the cable. After a failed connection it's what was there last.</summary>
    private static ReportFacts Facts(MainWindow main)
    {
        var c = main.Connection;
        var log = main.Log;
        var car = c.Info ?? c.LastInfo;
        string? rom = main.Tune.Session?.Doc is { } d ? $"{RomLayout.For(d.Stock)?.CalId(d.Stock) ?? "unknown calibration"}, {d.Status.Kind switch { RomKind.Stock => "factory", RomKind.RayTune or RomKind.Tuned => "tuned", RomKind.Damaged => "damaged", RomKind.Partial => "incomplete", _ => "not on the factory list" }}{(d.HasUnsavedEdits ? ", with unsaved changes" : "")}" : null;
        int files = 0; DateTime newest = default;
        try { foreach (var f in Directory.EnumerateFiles(AppPaths.Definitions, "*.xml", SearchOption.AllDirectories)) { files++; var t = File.GetLastWriteTime(f); if (t > newest) newest = t; } } catch { }
        return new ReportFacts
        {
            Version = App.Version, Build = App.Build, Portable = AppPaths.IsPortable,
            Windows = $"{Environment.OSVersion.Version}{(Environment.Is64BitOperatingSystem ? ", 64-bit" : ", 32-bit")}",
            Connection = c.State switch { ConnState.Connected => "Connected", ConnState.Connecting => "Connecting", _ => c.Error != null ? "Not connected: " + c.Error.Split('\n')[0] : car != null ? "Not connected now. The car below was connected earlier" : "Not connected" },
            Simulated = c.LastSimulated, Car = car?.Vehicle.Name, CalId = car?.CalId, RomId = car?.RomId, Ecu = car?.Layout?.Name,
            Cable = (c.Adapter ?? c.Selected)?.Name, CableMode = c.Mode ?? c.LastMode, Volts = c.Volts,
            Logging = log.Running ? $"{log.Params.Count} channels, {(log.UsesSubUds ? "the ECU's own values" : "standard OBD-II values")}{(log.Match.Kind switch { EcuMatchKind.Unsure => " (a tune changed the ECU ID)", _ when log.Match.Note.Length > 0 => $" ({log.Match.Note})", _ => "" })}{(log.SpeedText is { Length: > 0 } s ? ", " + s : "")}" : log.Error,
            OpenRom = rom,
            Definitions = files == 0 ? "None" : $"{files} calibrations, updated {newest:yyyy-MM-dd}",
        };
    }
}
