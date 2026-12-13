using System.ComponentModel;
using System.IO;
using System.Windows;
using RayTuned.Core;

namespace RayTuned.App;

public partial class MainWindow : Window
{
    public static DefinitionLibrary Library { get; } = new();
    private TuneView? _tune;

    /// <summary>The one connection to the car, shared by every screen (editor live dock, backup, flash, codes).</summary>
    public AppConnection Connection { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        ConnBar.Bind(this);
        // --editdemo is an offline screenshot run: use only the folder it's given, not the user's whole set.
        if (!Environment.GetCommandLineArgs().Contains("--editdemo"))
            Library.Folders.AddRange(Settings.Current.DefinitionFolders);
        ShowTuning();
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) OpenRom(files[0]);
        };
        Closing += OnClosing;
        Loaded += (_, _) => HandleCommandLine();
    }

    /// <summary>
    /// "RayTuned.exe tune.bin" opens that ROM (e.g. from "Open with"). For checking screens:
    /// --defs folder (extra definitions, not saved), --table name, --select r1,c1,r2,c2, --shot out.png (save a picture and close).
    /// </summary>
    private void HandleCommandLine()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        string? Opt(string name) { int i = args.IndexOf(name); return i >= 0 && i + 1 < args.Count ? args[i + 1] : null; }
        if (Opt("--defs") is string defs) Library.Folders.Add(defs);
        if (args.Contains("--subudsdiag")) { RunSubUdsDiag(); return; }
        if (args.Contains("--flashdemo")) { ShowFlashDemo(Opt("--shot")); return; }
        if (args.Contains("--review")) { ShowReviewDemo(Opt("--shot")); return; }
        if (args.Contains("--timelinedemo")) { ShowTimelineDemo(Opt("--shot")); return; }
        if (args.Contains("--analysisdemo")) { ShowAnalysisDemo(Opt("--shot")); return; }
        if (args.Contains("--autotunedemo")) { ShowAutoTuneDemo(Opt("--shot")); return; }
        if (args.Contains("--comparedemo")) { ShowCompareDemo(Opt("--shot")); return; }
        if (args.Contains("--knockdemo")) { ShowKnockDemo(Opt("--shot")); return; }
        if (args.Contains("--dtcdemo")) { ShowDtcDemo(Opt("--shot")); return; }
        if (args.Contains("--cardemo")) { ShowCarDemo(Opt("--shot")); return; }
        if (args.Contains("--connect")) ShowConnect();
        var rom = args.FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a) && args.IndexOf(a) is int i && (i == 0 || !args[i - 1].StartsWith("--")));
        if (rom != null) OpenRom(rom);
        if (args.Contains("--editdemo") && _tune != null) { RunEditDemo(Opt("--shot")); return; }
        if (Opt("--table") is string table) _tune?.SelectTable(table, Opt("--select"));
        if (Opt("--shot") is string shot)
            Dispatcher.InvokeAsync(() => { CaptureWindow(shot); _tune?.Doc.MarkSaved(); Close(); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// "--subudsdiag" writes exactly what the SUBUDS logger-def load does against the saved definition folders,
    /// per folder (exists? SUBUDS file found? how many defs parsed, or the exception), then closes. Lets the real
    /// app binary + real settings be checked headlessly when logging falls back to OBD/SSM. Read-only.
    /// </summary>
    private void RunSubUdsDiag()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"SUBUDS diag @ {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}  cwd={Environment.CurrentDirectory}");
        var folders = Settings.Current.DefinitionFolders;
        sb.AppendLine($"DefinitionFolders.Count={folders.Count}");
        foreach (var f in folders)
        {
            sb.AppendLine($"  folder=\"{f}\" (len={f.Length})");
            try { sb.AppendLine($"    Directory.Exists={Directory.Exists(f)}"); } catch (Exception e) { sb.AppendLine($"    Directory.Exists THREW {e.GetType().Name}: {e.Message}"); }
            string? file = null;
            try { file = Directory.EnumerateFiles(f, "*SUBUDS*.xml", SearchOption.AllDirectories).FirstOrDefault(); sb.AppendLine($"    SUBUDS file={file ?? "(none)"}"); }
            catch (Exception e) { sb.AppendLine($"    EnumerateFiles THREW {e.GetType().Name}: {e.Message}"); }
            if (file != null)
            {
                try { sb.AppendLine($"    ParseFile -> {SubUdsDef.ParseFile(file).Count} defs"); }
                catch (Exception e) { sb.AppendLine($"    ParseFile THREW {e.GetType().FullName}: {e.Message}" + (e.InnerException is Exception ie ? $" | inner {ie.GetType().Name}: {ie.Message}" : "")); }
            }
        }
        try
        {
            var all = SubUdsDef.LoadFromFolders(folders);
            sb.AppendLine($"LoadFromFolders -> {all.Count} defs");
            sb.AppendLine($"ForEcu(CD29B07087) -> {SubUdsDef.ForEcu(all, "CD29B07087").Count} params");
        }
        catch (Exception e) { sb.AppendLine($"LoadFromFolders THREW {e.GetType().FullName}: {e.Message}"); }
        var outPath = Path.Combine(Path.GetTempPath(), "raytuned-subudsdiag.txt");
        try { File.WriteAllText(outPath, sb.ToString()); } catch { /* best effort */ }
        Close();
    }

    /// <summary>Opens the live dock on the simulator and traces a cell on the open map, for an offline screenshot.</summary>
    private async void RunEditDemo(string? shot)
    {
        if (_tune == null) return;
        await _tune.StartLiveDemoAsync();
        if (shot == null) return;
        await Task.Delay(1200); // let live samples arrive so a cell lights up
        CaptureWindow(shot);
        Close();
    }

    private void CaptureWindow(string shot)
    {
        UpdateLayout();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render((System.Windows.Media.Visual)Content);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = File.Create(shot);
        enc.Save(f);
    }

    /// <summary>The default view: the tuning screen. With no ROM loaded it shows an empty-state prompt
    /// (open a ROM, connect, or drop a file); opening a ROM replaces it with the full editor.</summary>
    public void ShowTuning()
    {
        if (!ConfirmLeave()) return;
        _tune = null;
        TxtDoc.Text = "";
        Host.Content = new TuneEmptyView(this);
    }

    /// <summary>The Home / start screen: the launcher (open, connect, review a log, codes, definitions).</summary>
    public void ShowStart()
    {
        if (!ConfirmLeave()) return;
        _tune = null;
        TxtDoc.Text = "";
        Host.Content = new StartView(this);
    }

    /// <summary>Opens the Connect / live-data / ROM-backup screen.</summary>
    public void ShowConnect()
    {
        if (!ConfirmLeave()) return;
        _tune = null;
        TxtDoc.Text = "Your car";
        Host.Content = new ConnectView(this);
    }

    /// <summary>Shows the "Review a log" screen: virtual dyno and MAF auto-tune from a saved log (no car needed).</summary>
    public void ShowLogReview(bool autoNewest = false)
    {
        if (!ConfirmLeave()) return;
        _tune = null;
        TxtDoc.Text = "Review a log";
        var view = new LogReviewView(this) { AutoLoadNewest = autoNewest };
        Host.Content = view;
    }

    /// <summary>"--review [--shot path]" opens the log-review screen on the newest saved log, for an offline screenshot.</summary>
    private async void ShowReviewDemo(string? shot)
    {
        ShowLogReview(autoNewest: true);
        if (shot != null)
        {
            await Task.Delay(800); // let the dyno chart lay out and draw
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>"--timelinedemo [--shot path]" opens the log-review screen on the newest log and scrolls to the
    /// "Channels over time" panel, for an offline screenshot.</summary>
    private async void ShowTimelineDemo(string? shot)
    {
        ShowLogReview(autoNewest: true);
        if (shot != null)
        {
            await Task.Delay(900); // let the log load and the chart lay out
            if (Host.Content is LogReviewView lv) lv.ScrollToTimeline();
            await Task.Delay(300);
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>"--analysisdemo [--shot path]" opens the newest log and scrolls to the "Log analysis" charts, for an offline screenshot.</summary>
    private async void ShowAnalysisDemo(string? shot)
    {
        ShowLogReview(autoNewest: true);
        if (shot != null)
        {
            await Task.Delay(900);
            if (Host.Content is LogReviewView lv) lv.ScrollToAnalysis();
            await Task.Delay(300);
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>"--autotunedemo [--shot path]" opens the newest log and scrolls to the "Auto-tune a table" panel, for an offline screenshot.</summary>
    private async void ShowAutoTuneDemo(string? shot)
    {
        ShowLogReview(autoNewest: true);
        if (shot != null)
        {
            await Task.Delay(900);
            if (Host.Content is LogReviewView lv) lv.ScrollToAutoTune();
            await Task.Delay(300);
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>"--comparedemo [--shot path]" opens the newest log, overlays the second-newest, and scrolls to the
    /// "Channels over time" panel, for an offline screenshot of the before/after overlay.</summary>
    private async void ShowCompareDemo(string? shot)
    {
        ShowLogReview(autoNewest: true);
        if (shot != null)
        {
            await Task.Delay(900);
            if (Host.Content is LogReviewView lv) { lv.CompareWithSecondNewestForDemo(); lv.ScrollToTimeline(); }
            await Task.Delay(300);
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>"--knockdemo [--shot path]" opens the knock monitor against the simulator for an offline screenshot.</summary>
    private async void ShowKnockDemo(string? shot)
    {
        await Connection.ConnectSimulatedAsync();
        ShowKnock();
        if (shot != null)
        {
            await Task.Delay(1500); // let a few samples arrive so the tiles fill in
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>"--cardemo [--shot path]" connects the simulator, shows the "Your car" screen and runs the ECU-id
    /// diagnostic, for an offline screenshot.</summary>
    private async void ShowCarDemo(string? shot)
    {
        await Connection.ConnectSimulatedAsync();
        ShowConnect();
        if (Host.Content is ConnectView cv) await cv.RunDiagnosticAsync();
        if (shot != null)
        {
            await Task.Delay(400);
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>Shows the live knock / DAM safety monitor, on the one app connection.</summary>
    public void ShowKnock()
    {
        if (!ConfirmLeave()) return;
        _tune = null;
        TxtDoc.Text = "Knock monitor";
        Host.Content = new KnockView(this);
    }

    /// <summary>Shows the trouble-codes screen (read / clear DTCs), on the one app connection.</summary>
    public void ShowCodes()
    {
        if (!ConfirmLeave()) return;
        _tune = null;
        TxtDoc.Text = "Trouble codes";
        Host.Content = new DtcView(this);
    }

    /// <summary>"--dtcdemo [--shot path]" connects the simulator, shows the codes screen and reads the seeded
    /// codes, for an offline screenshot.</summary>
    private async void ShowDtcDemo(string? shot)
    {
        await Connection.ConnectSimulatedAsync();
        ShowCodes();
        if (Host.Content is DtcView dv) await dv.RunReadAsync();
        if (shot != null)
        {
            await Task.Delay(400);
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>Shows the write / flash screen. It uses the one app connection; connect from the top bar first.</summary>
    public void ShowFlash()
    {
        _tune = null;
        TxtDoc.Text = "Write / flash";
        Host.Content = new FlashView(this);
    }

    /// <summary>"--flashdemo [--shot path]" opens the flash screen against the simulator so it can be seen offline.</summary>
    private async void ShowFlashDemo(string? shot)
    {
        await Connection.ConnectSimulatedAsync();
        ShowFlash();
        if (shot != null)
        {
            await Task.Delay(500);
            CaptureWindow(shot);
            Close();
        }
    }

    /// <summary>Opens a live view of the raw adapter / CAN traffic (for diagnosing a connection), alongside the app.</summary>
    public void ShowTraffic()
    {
        var box = new System.Windows.Controls.TextBox
        {
            IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 11,
            Background = (System.Windows.Media.Brush)Application.Current.Resources["Panel"],
            Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Muted"],
            BorderThickness = new Thickness(0), TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
        };
        void Update() => Dispatcher.Invoke(() => { box.Text = Connection.Traffic; box.ScrollToEnd(); });
        Connection.TrafficChanged += Update;
        // Capturing frames costs a UI-thread hop per CAN frame, so it only runs while this window is open.
        Connection.SetTrafficCapture(true);
        var w = new Window
        {
            Title = "Raw traffic", Width = 760, Height = 520, Owner = this,
            Background = (System.Windows.Media.Brush)Application.Current.Resources["Bg"],
            Content = new System.Windows.Controls.Border { Padding = new Thickness(10), Child = box },
        };
        w.Closed += (_, _) => { Connection.TrafficChanged -= Update; Connection.SetTrafficCapture(false); };
        Update();
        w.Show();
    }

    private void Home_Click(object sender, RoutedEventArgs e) => ShowStart();

    private bool ConfirmLeave()
    {
        if (_tune?.Doc.HasUnsavedEdits != true) return true;
        return MessageBox.Show(this, "You have changes that aren't saved as a tune yet. Leave anyway and lose them?",
            "Unsaved changes", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmLeave()) e.Cancel = true;
    }

    /// <summary>Opens a ROM: finds its definition (asking if there are several) and shows the editor.</summary>
    public void OpenRom(string path, Definition? chosen = null, IEnumerable<Definition>? extra = null)
    {
        if (!ConfirmLeave()) return;
        byte[] rom;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 8_000_000) throw new InvalidDataException("That file is too big to be an ECU ROM.");
            rom = File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't open {Path.GetFileName(path)}:\n{ex.Message}", "RayTuned", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Library.Refresh();
        var matches = Library.MatchesFor(rom, extra);
        var def = chosen;
        if (def == null)
        {
            if (matches.Count == 0)
            {
                var w = new NoDefinitionWindow(rom) { Owner = this };
                if (w.ShowDialog() != true) return;
                if (w.AddedFolder) { OpenRom(path); return; }
                if (w.LoadedDefinitions != null) { OpenRom(path, null, w.LoadedDefinitions); return; }
                return;
            }
            def = matches[0];
            if (matches.Count > 1)
            {
                var pick = new PickDefinitionWindow(matches) { Owner = this };
                if (pick.ShowDialog() != true || pick.Chosen == null) return;
                def = pick.Chosen;
            }
        }

        var resolved = Library.Resolve(def, extra);
        var doc = new TuneDocument(path, rom, resolved);
        _tune = new TuneView(this, doc);
        Host.Content = _tune;
        TxtDoc.Text = $"{Path.GetFileName(path)}  ·  {resolved.RomId.XmlId}";
        Settings.Current.AddRecent(path);
    }
}
