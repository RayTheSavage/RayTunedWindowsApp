using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using RayTuned.App.Hardware;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>The one window: the open tune, the car connection, the live data stream and the workspaces around them.</summary>
public partial class MainWindow : Window
{
    public static DefinitionLibrary Library { get; } = new();

    public AppConnection Connection { get; } = new();
    public LogSession Log { get; }
    public AlarmService Alarms { get; }
    public TuneView Tune { get; }
    public LiveView Live { get; }
    public LogsView Logs { get; }
    public CodesView Codes { get; }
    public FlashView Flash { get; }
    public HistoryView HistoryPage { get; }
    public OptionsView Options { get; }
    public TuneHistory History { get; } = new(AppPaths.History);
    public AiLink Ai { get; }
    public ChatPanel Chat { get; }

    private readonly Dictionary<string, FrameworkElement> _views;
    public string Current { get; private set; } = "tune";
    private TuneDocument? Doc => Tune.Session?.Doc;

    public MainWindow()
    {
        InitializeComponent();
        DarkTitle.Apply(this);
        var s = Settings.Current;
        if (s.WindowWidth > 0) { Width = Math.Clamp(s.WindowWidth, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth)); Height = Math.Clamp(s.WindowHeight, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight)); }
        else { Width = Math.Min(Width, SystemParameters.WorkArea.Width); Height = Math.Min(Height, SystemParameters.WorkArea.Height); }
        if (s.Maximized) WindowState = WindowState.Maximized;

        ReloadLibraryFolders();
        Adapters.SimulatorRom = () => Doc?.Stock;
        Adapters.SimulatorFlex = () => Doc?.Flex;
        SizeChanged += (_, e) => FitTopBar(e.NewSize.Width);
        Log = new LogSession(Connection);
        Alarms = new AlarmService(Log);
        Tune = new TuneView(this);
        Live = new LiveView(this);
        Logs = new LogsView(this);
        Codes = new CodesView(this);
        Flash = new FlashView(this);
        HistoryPage = new HistoryView(this);
        Ai = new AiLink(this);
        Options = new OptionsView(this);
        Chat = new ChatPanel(this);
        ChatHost.Child = Chat;
        _views = new() { ["tune"] = Tune, ["live"] = Live, ["logs"] = Logs, ["codes"] = Codes, ["flash"] = Flash, ["history"] = HistoryPage, ["options"] = Options };
        foreach (var v in _views.Values) { v.Show(v == Tune); Host.Children.Insert(0, v); }
        Panel.SetZIndex(Alarms.Banner, 9);
        Host.Children.Add(Alarms.Banner);
        Panel.SetZIndex(Ai.Notice, 8);
        Host.Children.Add(Ai.Notice);

        StVersion.Text = App.Version;
        Connection.Changed += () => { UpdateConnection(); UpdateLog(); };
        Log.Changed += UpdateLog;
        Tune.DocStateChanged += UpdateDoc;
        // Rate, elapsed time and stalls change on their own, so look a few times a second rather than on every sample.
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        clock.Tick += (_, _) => { if (Log.Running || Log.Recording) { UpdateLog(); Tune.LiveTick(); } };
        clock.Start();

        FillCables();
        UpdateConnection();
        UpdateLog();
        UpdateDoc();
        PreviewKeyDown += (_, e) => HandleKey(e);
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !Connection.Writing ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) Dispatcher.BeginInvoke(() => OpenDropped(files[0])); };
        Closing += OnClosing;
        SystemEvents.SessionEnding += OnSessionEnding;
        Closed += (_, _) => SystemEvents.SessionEnding -= OnSessionEnding;
        Loaded += async (_, _) => await StartAsync();
        Ai.Start();
        Closed += (_, _) => Ai.Close();
    }

    private async Task StartAsync()
    {
        var file = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(File.Exists);
        // A factory backup opened in the past is what later tunes get compared with, so keep a copy of each.
        var recent = Settings.Current.RecentFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        try { await Task.Run(() => { foreach (var f in recent) StockStore.Default.RememberFile(f); }); } catch { }
        _ = Task.Run(async () => { try { await Dispatcher.InvokeAsync(() => CheckDefinitionsAsync()).Task.Unwrap(); } catch { /* offline: ask again next time */ } });
        ShowUpdate();
        _ = Task.Run(async () => { try { await Dispatcher.InvokeAsync(() => CheckUpdatesAsync()).Task.Unwrap(); } catch { /* offline: ask again next time */ } });
        if (file != null) { await OpenRomAsync(file); return; }
        if (recent.FirstOrDefault(File.Exists) is { } last && Doc == null) await OpenRomAsync(last, quiet: true);
    }

    /// <summary>Definition files that are newer on GitHub than here, by name. Empty until a check has found some.</summary>
    public IReadOnlyList<string> NewDefinitions { get; private set; } = Array.Empty<string>();

    /// <summary>Asks GitHub once a day whether the definitions have changed. With none installed there's nothing to be newer than.</summary>
    public async Task CheckDefinitionsAsync(bool now = false)
    {
        var s = Settings.Current;
        if (!now && (!s.CheckDefinitions || !HasDefinitions || (DateTime.UtcNow - s.DefinitionsChecked).TotalHours is > 0 and < 20 && !s.DefinitionsBehind)) return;
        var newer = await Task.Run(() => DefinitionsDownloader.NewerAsync());
        s.DefinitionsChecked = DateTime.UtcNow;
        s.DefinitionsBehind = newer.Count > 0;
        s.Save();
        ShowNewDefinitions(newer);
    }

    public void ShowNewDefinitions(IReadOnlyList<string> newer)
    {
        NewDefinitions = newer;
        StDefs.Show(newer.Count > 0);
        StDefs.ToolTip = string.Join("\n", newer);
        Options.ShowNewer();
    }

    /// <summary>The newer RayTuned that can be downloaded, or null.</summary>
    public static string? NewVersion => Settings.Current.UpdateFound is { } v && AppUpdates.IsNewer(v, App.Version) ? v : null;

    /// <summary>Asks GitHub once a day whether there's a newer RayTuned. It only says so; downloading is up to the user.</summary>
    public async Task CheckUpdatesAsync(bool now = false, System.Net.Http.HttpClient? client = null)
    {
        var s = Settings.Current;
        if (!now && (!s.CheckUpdates || (DateTime.UtcNow - s.UpdatesChecked).TotalHours is > 0 and < 20)) return;
        var found = await Task.Run(() => AppUpdates.NewerAsync(App.Version, client));
        s.UpdatesChecked = DateTime.UtcNow;
        s.UpdateFound = found;
        s.Save();
        ShowUpdate();
    }

    private void ShowUpdate()
    {
        StUpdate.Content = $"RayTuned {NewVersion} is out";
        StUpdate.Show(NewVersion != null);
        Options.ShowUpdate();
    }

    private void Update_Click(object s, RoutedEventArgs e) => OpenWeb(AppUpdates.Page);
    private void Report_Click(object s, RoutedEventArgs e) => ReportWindow.Open(this);
    private void NewDefs_Click(object s, RoutedEventArgs e) => Go("options");
    private void Ai_Click(object s, RoutedEventArgs e) => Ai.Review();

    // ------------------------------------------------------------ the chat

    public bool ChatOpen => ChatHost.IsVisible;
    private void Chat_Click(object s, RoutedEventArgs e) => ShowChat(!ChatOpen);

    /// <summary>Opens or closes the chat beside the page that's open.</summary>
    public void ShowChat(bool on)
    {
        bool was = ChatOpen;
        BtnAi.IsChecked = on;
        if (on == was) return;
        if (was) Settings.Current.Ai.ChatWidth = ChatCol.ActualWidth;
        ChatHost.Show(on); ChatSplit.Show(on);
        ChatSplitCol.Width = new GridLength(on ? 4 : 0);
        ChatCol.MinWidth = on ? 290 : 0; ChatCol.MaxWidth = on ? 620 : 0;
        ChatCol.Width = new GridLength(on ? Math.Clamp(Settings.Current.Ai.ChatWidth, 290, 620) : 0);
        if (on) Chat.Opened();
        Ai.Tell();
    }

    /// <summary>Opens the chat and asks it something.</summary>
    public void AskAi(string question)
    {
        ShowChat(true);
        Chat.Ask(question);
    }

    private void AskLog_Click(object s, RoutedEventArgs e) { ShowChat(true); Chat.AskRecorded(); }

    /// <summary>What the user has in front of them, in words for the AI.</summary>
    public string WhatsOpen()
    {
        string page = Current switch { "live" => "the Live page", "logs" => Logs.OpenLog is { } l ? $"the Logs page, with {Path.GetFileName(l)} open" : "the Logs page", "codes" => "the trouble codes page", "flash" => "the Flash page", "history" => "the History page", "options" => "the Options page", _ => "the Tune page" };
        if (Current == "tune" && Tune.Active is { Table: { } t } ed) page += $", with the table {t.Name} open and {Selected(ed)} selected" + (Tune.Session?.LogPath is { } on ? $", and {Path.GetFileName(on)} laid over it" : "");
        return page + (Tune.Session == null ? ". No tune is open." : $". The open tune is {Path.GetFileName(Tune.Session.Doc.FilePath)}{(Tune.Session.Doc.HasUnsavedEdits ? ", with edits that aren't saved" : "")}.");
    }

    /// <summary>The selected cells by the values on the table's axes.</summary>
    public static string Selected(TableEditor ed)
    {
        var s = ed.Selection;
        string first = ed.Where(s.Top, s.Left), last = ed.Where(s.Bottom, s.Right);
        return s.Count == 1 ? $"the cell at {first}" : $"the {s.Count} cells from {first} to {last}";
    }

    public void ShowAiOptions() { Go("options"); Options.ScrollToAi(); }

    // ------------------------------------------------------------ navigation

    /// <summary>In a narrow window the cable list and file name give way, so save, undo and redo always fit.</summary>
    private void FitTopBar(double width)
    {
        bool narrow = width < 1380;
        double cable = CmbCable.Width = width < 1200 ? 100 : narrow ? Math.Clamp(118 + (width - 1200) * 0.6, 118, 178) : 190;
        foreach (var tab in new[] { NavTune, NavLive, NavLogs, NavCodes, NavFlash, NavHistory }) tab.Padding = new Thickness(width < 1200 ? 8 : 14, 0, width < 1200 ? 8 : 14, 0);
        bool words = width >= 1340;
        AiText.Show(words);
        TxtDoc.MaxWidth = Math.Clamp(width - 952 - cable - (words ? 88 : 40) - (narrow ? 0 : 16), 60, 260);
        KindTag.MaxWidth = width < 1200 ? 0 : double.PositiveInfinity;   // ROM details says it too
        KindTag.Margin = new Thickness(width < 1200 ? 0 : 8, 0, 0, 0);
        DocArea.Margin = new Thickness(narrow ? 6 : 14, 0, narrow ? 6 : 14, 0);
    }

    public void Go(string view)
    {
        var b = view switch { "live" => NavLive, "logs" => NavLogs, "codes" => NavCodes, "flash" => NavFlash, "history" => NavHistory, "options" => NavOptions, _ => NavTune };
        b.IsChecked = true;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_views == null || sender is not RadioButton { Tag: string to }) return;
        // Options sits apart from the others, so the pair of groups is kept in step by hand.
        foreach (var r in new[] { NavTune, NavLive, NavLogs, NavCodes, NavFlash, NavHistory, NavOptions }) if (r != sender) r.IsChecked = false;
        Current = to;
        foreach (var (k, v) in _views) v.Show(k == to);
        if (_views[to] is IWorkspace w) w.Shown();
        UpdateDoc();
    }

    /// <summary>Locks everything but the flash screen while the ECU is being written.</summary>
    public void SetWriting(bool on)
    {
        Connection.Writing = on;
        TopBar.IsEnabled = ChatHost.IsEnabled = !on;
        UpdateConnection();
    }

    /// <summary>
    /// The PC going to sleep halfway through a write would leave the ECU without a program, and it would cut a long log or a
    /// ROM read short. The screen stays on too: a laptop on battery can sleep soon after its screen goes off.
    /// </summary>
    private void KeepAwake() => SetThreadExecutionState(Connection.Writing || (Connection.IsConnected && !Connection.Simulated) ? 0x80000003u : 0x80000000u);

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

    public void SetBusy(string? text) { BusyText.Text = text ?? ""; Busy.Show(text != null); }

    // ------------------------------------------------------------ keys

    public void HandleKey(KeyEventArgs e)
    {
        if (Connection.Writing) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mod = Keyboard.Modifiers;
        bool typing = Keyboard.FocusedElement is TextBox;
        if (key == Key.F1) ShowKeys();
        else if (mod == ModifierKeys.Control && key == Key.O) PickRom();
        else if (mod == ModifierKeys.Control && key == Key.S) SaveTune(false);
        else if (mod == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.S) SaveTune(true);
        else if (mod == ModifierKeys.Control && key == Key.Z && !typing) Undo();
        else if (((mod == ModifierKeys.Control && key == Key.Y) || (mod == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z)) && !typing) Redo();
        else if (mod == ModifierKeys.Control && key == Key.F) { Go("tune"); Tune.FocusSearch(); }
        else if (mod == ModifierKeys.Control && key == Key.D) Log.ToggleRecording();
        else if (mod == ModifierKeys.Control && key == Key.M) Log.MarkNow();
        else if (mod == ModifierKeys.Control && key == Key.T) Tune.Active?.ToggleOverlay();
        else if (mod == ModifierKeys.Control && key == Key.I) ShowChat(!ChatOpen);
        else if (mod == ModifierKeys.Control && key == Key.W && Current == "tune") Tune.CloseActive();
        else if (mod == ModifierKeys.Control && key == Key.Tab && Current == "tune") Tune.Cycle(1);
        else if (mod == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Tab && Current == "tune") Tune.Cycle(-1);
        else return;
        e.Handled = true;
    }

    private void ShowKeys() => Ui.Tell(this, "Keyboard shortcuts",
        "Ctrl+O  open a ROM\nCtrl+S  save the tune (Shift: save as)\nCtrl+Z, Ctrl+Y  undo, redo\nCtrl+F  find a table\nCtrl+D  start or stop recording a log\nCtrl+M  mark this moment in the log\nCtrl+I  ask the AI\nCtrl+T  log values in the cells, on or off\nCtrl+W  close the table\nCtrl+Tab  next table\n\n" +
        "In a table\nArrows  move (Shift: select)\nType a number, then Enter  set the selected cells\nE or F2  edit the value\n+ or =, and −  one step up or down (Shift: ten steps)\nH, V  interpolate across, down\nM  multiply by a factor\nS  smooth\nR  put back to stock\nCtrl+C, Ctrl+V  copy and paste, also to and from a spreadsheet");

    // ------------------------------------------------------------ the open tune

    public static void ReloadLibraryFolders()
    {
        Library.Folders.Clear();
        Library.Folders.Add(AppPaths.Definitions);
        string root = Path.GetFullPath(AppPaths.Definitions).TrimEnd('\\') + "\\";
        foreach (var f in Settings.Current.DefinitionFolders)
            if (!(Path.GetFullPath(f).TrimEnd('\\') + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase)) Library.Folders.Add(f);
    }

    public bool HasDefinitions
    {
        get
        {
            try { return Library.Folders.Where(Directory.Exists).Any(f => Directory.EnumerateFiles(f, "*.xml", SearchOption.AllDirectories).Any()); }
            catch { return false; }
        }
    }

    public void PickRom()
    {
        if (Connection.Writing) return;
        var dlg = new OpenFileDialog { Title = "Open a ROM", Filter = "ROM files (*.bin;*.rom;*.hex)|*.bin;*.rom;*.hex|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true) OpenRom(dlg.FileName);
    }

    private void OpenDropped(string path)
    {
        if (Connection.Writing) return;
        if (DataLogger.LooksLikeLog(path)) { Go("logs"); Logs.Open(path); }
        else OpenRom(path);
    }

    public void OpenRom(string path) => _ = OpenRomAsync(path);

    private bool _opening;

    /// <summary>Opens a ROM with the definition that matches its calibration ID, asking if several do.
    /// <paramref name="quiet"/> is for reopening the last file at start: anything unclear and it just doesn't open.</summary>
    public async Task OpenRomAsync(string path, bool quiet = false, IReadOnlyList<Definition>? extra = null)
    {
        if (_opening || Connection.Writing || (!quiet && !ConfirmLeave())) return;
        _opening = true;
        SetBusy($"Opening {Path.GetFileName(path)}…");
        try
        {
            var rom = await ReadRomAsync(path);
            var doc = await ResolveAsync(path, rom, quiet, extra);
            if (doc == null) return;
            if (!quiet) StockStore.Default.Remember(rom);
            Tune.Open(new TuneSession(doc, Log));
            Settings.Current.AddRecent(path);
            if (!quiet) Go("tune");
        }
        catch (Exception ex) { if (!quiet) { SetBusy(null); Ui.Tell(this, $"Couldn't open {Path.GetFileName(path)}", ex.Message); } }
        finally { _opening = false; SetBusy(null); UpdateDoc(); }
    }

    private static async Task<byte[]> ReadRomAsync(string path)
    {
        if (new FileInfo(path).Length > 8_000_000) throw new InvalidDataException("That file is too big to be an ECU ROM.");
        return await File.ReadAllBytesAsync(path);
    }

    /// <summary>Finds the definition for a ROM. Null if there is none and the user gave up.</summary>
    private async Task<TuneDocument?> ResolveAsync(string path, byte[] rom, bool quiet, IReadOnlyList<Definition>? extra)
    {
        while (true)
        {
            var use = extra;
            var matches = await Task.Run(() => { Library.Refresh(); return Library.MatchesFor(rom, use); });
            Definition? def = matches.Count == 1 ? matches[0] : null;
            if (def == null)
            {
                if (quiet) return null;
                SetBusy(null);
                if (matches.Count == 0)
                {
                    var w = new NoDefinitionWindow(rom) { Owner = this };
                    if (w.ShowDialog() != true) return null;
                    if (w.LoadedDefinitions != null) extra = w.LoadedDefinitions;
                    continue;
                }
                var pick = new PickDefinitionWindow(matches) { Owner = this };
                if (pick.ShowDialog() != true || pick.Chosen == null) return null;
                def = pick.Chosen;
            }
            return await Task.Run(() => new TuneDocument(path, rom, Library.Resolve(def, use), StockStore.Default));
        }
    }

    private async Task CompareAsync()
    {
        if (Tune.Session == null) return;
        var dlg = new OpenFileDialog { Title = "Compare with another ROM", Filter = "ROM files (*.bin;*.rom;*.hex)|*.bin;*.rom;*.hex|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true) await CompareWithAsync(dlg.FileName);
    }

    public async Task CompareWithAsync(string path)
    {
        byte[] rom;
        try { rom = await ReadRomAsync(path); }
        catch (Exception ex) { Ui.Tell(this, "Couldn't compare", ex.Message); return; }
        await CompareWithAsync(rom, path);
    }

    /// <summary>True if it's fine to drop the open tune: nothing unsaved, or the user chose to save or discard.</summary>
    private bool ConfirmLeave()
    {
        if (Doc?.HasUnsavedEdits != true) return true;
        var w = new SaveChangesWindow(Path.GetFileName(Doc.FilePath)) { Owner = this };
        w.ShowDialog();
        return w.Choice switch { true => SaveTune(false), false => true, _ => false };
    }

    private void Undo() { if (Doc?.CanUndo == true) Doc.Undo(); }
    private void Redo() { if (Doc?.CanRedo == true) Doc.Redo(); }

    /// <summary>Saves the tune. Never over a factory ROM: that file is the way back.</summary>
    public bool SaveTune(bool saveAs)
    {
        if (Doc is not { } doc) return false;
        byte[] bytes;
        try { bytes = doc.BuildTune(); }
        catch (Exception ex) { Ui.Tell(this, "Not saved", ex.Message); return false; }

        var path = doc.FilePath;
        bool original = IsFactoryFile(path) || IsOnlyCopy(doc, path);
        bool ask = saveAs || !File.Exists(path) || original;
        if (!ask && !doc.HasUnsavedEdits) return true;
        var warnings = TuneChecks.Run(doc);
        string note = "";
        if (ask || warnings.Count > 0)
        {
            var w = new SaveTuneWindow(doc, warnings) { Owner = this };
            if (w.ShowDialog() != true) return false;
            note = w.Note;
        }
        if (ask)
        {
            var id = doc.Status.CalId ?? doc.Definition.RomId.XmlId;
            var dlg = new SaveFileDialog { Title = "Save tune", Filter = "ROM (*.bin)|*.bin", FileName = original ? $"{id}_tune_{DateTime.Now:yyyyMMdd}.bin" : Path.GetFileName(path), InitialDirectory = Path.GetDirectoryName(path) ?? "" };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
            if (IsFactoryFile(path)) { Ui.Tell(this, "Not saved", $"{Path.GetFileName(path)} is a factory ROM. Pick another name, so you keep the original to go back to."); return false; }
        }
        try
        {
            WriteSafely(path, bytes);
            doc.FilePath = path;
            doc.MarkSaved(bytes);
            Settings.Current.AddRecent(path);
            Remember(HistoryKind.Saved, bytes, path, note);
            UpdateDoc();
            return true;
        }
        catch (Exception ex) { Ui.Tell(this, "Not saved", $"{ex.Message}\n\nYour changes are still open here."); return false; }
    }

    /// <summary>Adds a ROM to the history, with the car it belongs to when one of that calibration is connected.</summary>
    public void Remember(HistoryKind kind, byte[] rom, string file, string note = "")
    {
        var info = Connection.IsConnected && !(kind == HistoryKind.Saved && Connection.Simulated) ? Connection.Info : null;
        if (kind == HistoryKind.Saved && info?.CalId?.Trim() != RomLayout.For(rom)?.CalId(rom)?.Trim()) info = null;
        History.Add(kind, rom, file, info?.Vehicle.Name, info?.Vin?.Trim(), kind != HistoryKind.Saved && Connection.Simulated, note);
    }

    /// <summary>Opens a ROM from the history. It has no file of its own, so saving it asks for a name.</summary>
    public async Task OpenCopyAsync(byte[] rom, string name)
    {
        if (_opening || Connection.Writing || !ConfirmLeave()) return;
        _opening = true;
        SetBusy($"Opening {name}…");
        try
        {
            if (await ResolveAsync(name, rom, false, null) is not { } doc) return;
            Tune.Open(new TuneSession(doc, Log));
            Go("tune");
        }
        catch (Exception ex) { SetBusy(null); Ui.Tell(this, $"Couldn't open {name}", ex.Message); }
        finally { _opening = false; SetBusy(null); UpdateDoc(); }
    }

    /// <summary>Compares the open tune with a ROM that isn't a file.</summary>
    public async Task CompareWithAsync(byte[] rom, string name)
    {
        SetBusy("Comparing…");
        try
        {
            if (await ResolveAsync(name, rom, false, null) is not { } other) return;
            Go("tune");
            Tune.OpenCompare(other);
        }
        catch (Exception ex) { SetBusy(null); Ui.Tell(this, "Couldn't compare", ex.Message); }
        finally { SetBusy(null); }
    }

    private static bool IsFactoryFile(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length < 8_000_000 && RomCheck.Classify(File.ReadAllBytes(path), StockStore.Default).Kind == RomKind.Stock; }
        catch { return true; }   // can't tell: treat it as one and ask for a name
    }

    /// <summary>The ROM as it was first opened, when no factory copy of it is known.</summary>
    private static bool IsOnlyCopy(TuneDocument doc, string path)
    {
        try { return File.Exists(path) && doc.IsUnlistedOriginal(File.ReadAllBytes(path)); }
        catch { return true; }
    }

    /// <summary>Writes beside the file, checks what landed on disk, then swaps it in, so a failed save can't ruin the old file.</summary>
    public static void WriteSafely(string path, byte[] bytes)
    {
        var tmp = path + ".saving";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            if (!File.ReadAllBytes(tmp).AsSpan().SequenceEqual(bytes)) throw new IOException("The file on disk doesn't match what was saved. Check the drive.");
            File.Move(tmp, path, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    private void SaveStock()
    {
        if (Doc?.FactoryRom is not { } rom) return;
        var dlg = new SaveFileDialog { Title = "Save the factory ROM", Filter = "ROM (*.bin)|*.bin", FileName = $"{Doc.FactoryRomId}_stock.bin" };
        if (dlg.ShowDialog(this) != true) return;
        try { WriteSafely(dlg.FileName, rom); } catch (Exception ex) { Ui.Tell(this, "Not saved", ex.Message); }
    }

    private void UpdateDoc()
    {
        var d = Doc;
        DocArea.Show(d != null);
        Title = d == null ? "RayTuned" : $"{Path.GetFileName(d.FilePath)} - RayTuned";
        if (d == null) return;
        TxtDoc.Text = Path.GetFileName(d.FilePath);
        TxtDoc.ToolTip = d.FilePath;
        DirtyDot.Show(d.HasUnsavedEdits);
        var (label, tone, why) = Tune.StatusText();
        TxtKind.Text = label;
        TxtKind.Foreground = Ui.B(tone);
        KindTag.Background = Ui.B(tone + "Soft");
        KindTag.ToolTip = why;
        BtnSave.IsEnabled = d.HasUnsavedEdits;
        BtnUndo.IsEnabled = d.CanUndo;
        BtnRedo.IsEnabled = d.CanRedo;
        BtnUndo.ToolTip = d.CanUndo ? $"Undo {d.UndoText} (Ctrl+Z)" : "Nothing to undo";
        BtnRedo.ToolTip = d.CanRedo ? $"Redo {d.RedoText} (Ctrl+Y)" : "Nothing to redo";
        foreach (var b in new[] { BtnSave, BtnUndo, BtnRedo }) b.Show(Current == "tune");
    }

    // ------------------------------------------------------------ logs onto tables

    public void PickLogForTables()
    {
        if (Tune.Session == null) return;
        var dlg = new OpenFileDialog { Title = "Load a log onto the tables", Filter = LogsView.LogFilter, InitialDirectory = DataLogger.DefaultDir };
        if (dlg.ShowDialog(this) == true) UseLogOnTables(dlg.FileName);
    }

    public void UseLogOnTables(string path)
    {
        if (Tune.Session is not { } s) { Ui.Tell(this, "No ROM open", "Open the ROM this log was recorded on first, then load the log onto its tables."); return; }
        try { s.UseLog(path); Go("tune"); }
        catch (Exception ex) { Ui.Tell(this, "Couldn't load that log", ex.Message); }
    }

    // ------------------------------------------------------------ the car

    private bool _filling;

    private void FillCables()
    {
        _filling = true;
        var keep = (CmbCable.SelectedItem as AdapterChoice)?.Name ?? Settings.Current.LastAdapter;
        List<AdapterChoice> found;
        try { found = Adapters.Discover(); } catch { found = new(); }
        found.Add(Adapters.Simulator);
        CmbCable.ItemsSource = found;
        // The simulator is only ever chosen by hand.
        CmbCable.SelectedItem = found.FirstOrDefault(a => a.Name == keep && !a.Simulated) ?? (keep == Adapters.Simulator.Name && CmbCable.IsDropDownOpen ? Adapters.Simulator : found.FirstOrDefault(a => !a.Simulated));
        _filling = false;
        Connection.Selected = CmbCable.SelectedItem as AdapterChoice;
        UpdateConnection();
    }

    private void Cable_Opened(object? sender, EventArgs e) { if (Connection.State == ConnState.Disconnected) FillCables(); }
    private void Cable_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || CmbCable.SelectedItem is not AdapterChoice a) return;
        Connection.Selected = a;
        if (!a.Simulated) { Settings.Current.LastAdapter = a.Name; Settings.Current.Save(); }
        CmbCable.ToolTip = a.Detail;
        UpdateConnection();
    }

    public void SelectSimulator() { CmbCable.SelectedItem = Adapters.Simulator; }

    public async Task ConnectAsync()
    {
        if (Connection.State == ConnState.Connecting || Connection.Writing) return;
        if (Connection.State == ConnState.Connected)
        {
            if (Log.Recording) Log.StopRecording();
            await Connection.DisconnectAsync();
            return;
        }
        if (CmbCable.SelectedItem is not AdapterChoice a)
        {
            Ui.Tell(this, "No cable found", "Plug in a Tactrix OpenPort 2.0 or an OBDX Pro and open the cable list again.\n\nThe OpenPort needs its driver from Tactrix. If the cable is plugged in and still isn't listed, check it in Windows Device Manager.");
            return;
        }
        if (!Settings.Current.RiskAccepted)
        {
            if (!Ui.Ask(this, "Use at your own risk", RiskText, "I understand")) return;
            Settings.Current.RiskAccepted = true;
            Settings.Current.Save();
        }
        try { await Connection.ConnectAsync(a); }
        catch (Exception ex) { Ui.TellProblem(this, "Couldn't connect", ex.Message + "\n\nCheck that the ignition is on and the cable is in the OBD-II port, and that no other tuning software is using it."); }
    }

    public const string RiskText = "RayTuned is free, open tuning software. It comes with no warranty.\n\nChanging an engine's calibration can damage the engine, and a write that's interrupted can leave the car unable to start. You're responsible for what you flash, for keeping a stock backup, and for following the emissions laws where you live.";

    private void UpdateConnection()
    {
        KeepAwake();
        var c = Connection;
        bool idle = c.State == ConnState.Disconnected;
        CmbCable.IsEnabled = idle;
        BtnConnect.Content = c.State switch { ConnState.Connected => "Disconnect", ConnState.Connecting => "Connecting…", _ => "Connect" };
        BtnConnect.IsEnabled = c.State != ConnState.Connecting;
        BtnConnect.Style = idle && CmbCable.SelectedItem != null ? Ui.S("Primary") : (Style)Application.Current.Resources[typeof(Button)];
        StConn.Children.Clear();
        void Add(string s, string color = "Muted", string? tip = null) { var t = Ui.Text(s, color, 11.5).With(0, 0, 16); t.ToolTip = tip; StConn.Children.Add(t); }
        StConn.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center, Fill = Ui.B(c.State switch { ConnState.Connected => c.Simulated ? "Warn" : "Ok", ConnState.Connecting => "Warn", _ => "Faint" }) });
        if (c.State == ConnState.Connected)
        {
            if (c.Simulated) StConn.Children.Add(new Border { Background = Ui.B("WarnSoft"), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Child = Ui.Text("SIMULATOR, not a car", "Warn", 11) });
            Add(c.Info!.Vehicle.Name, "Text");
            if ((c.Info.CalId ?? c.Info.RomId) is { } id) Add(id);
            Add(c.Mode ?? "");
            if (c.Volts is { } v) Add($"{v:F1} V", v < WritePreflight.MinVolts ? "Warn" : "Muted", "Battery voltage when it connected");
            if (c.Writing) Add("Writing to the ECU. Don't unplug anything.", "Warn");
        }
        else if (c.State == ConnState.Connecting) Add($"Connecting through {c.Adapter?.Name}…");
        else if (c.Writing) Add("Writing to the ECU. Don't unplug anything.", "Warn");
        else Add(c.Error != null ? "Not connected: " + c.Error.Split('\n')[0] : "Not connected", c.Error != null ? "Warn" : "Muted", c.Error);
    }

    internal void UpdateLog()
    {
        bool rec = Log.Recording;
        BtnRecord.IsEnabled = Log.Running || rec;
        RecText.Text = rec ? "Stop" : "Record";
        RecDot.Fill = Ui.B(rec ? "Text" : "Bad");
        BtnRecord.Background = Ui.B(rec ? "BadSoft" : "Panel2");
        BtnRecord.BorderBrush = Ui.B(rec ? "Bad" : "Line");
        BtnRecord.ToolTip = Log.Running ? "Start or stop saving a log (Ctrl+D)" : "Connect to the car to record a log";
        StLog.Children.Clear();
        StAsk.Show(Settings.Current.Ai.On && !rec && Chat.Recorded != null);
        void Add(string s, string color = "Muted", string? tip = null, bool mono = false) { var t = Ui.Text(s, color, 11.5).With(16); t.ToolTip = tip; if (mono) t.FontFamily = Ui.Mono; t.MaxWidth = 460; StLog.Children.Add(t); }
        if (Log.Error is { } err) Add(err, "Warn", err);
        if (Log.Stalled) Add("The ECU isn't answering. Is the ignition on and the cable plugged in?", "Warn");
        else if (Log.Running)
        {
            string source = Log.UsesSubUds ? "Reading the ECU's own values (SUBUDS)." : "Reading standard OBD-II values. No logger definition matches this ECU, so knock and some other channels are missing.";
            Add($"{Log.Params.Count} channels{(Log.SpeedText is { Length: > 0 } speed ? $", {speed}" : "")}", "Muted", Log.SpeedTip is { Length: > 0 } tip ? $"{tip}\n\n{source}" : source);
        }
        if (rec) { Add($"● {Log.RecordedFor:m\\:ss}", "Bad", null, true); Add($"{Log.RecordedSamples:N0} samples to {Path.GetFileName(Log.RecordingPath)}", "Text", Log.RecordingPath); if (Log.Markers is > 0 and var m) Add($"{m} marker{(m == 1 ? "" : "s")}"); }
        else if (Log.LastPath is { } last) Add($"Saved {Path.GetFileName(last)}", "Muted", last);
    }

    // ------------------------------------------------------------ closing

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Connection.Writing)
        {
            e.Cancel = true;
            Ui.Tell(this, "The ECU is being written", "Closing now would leave the car unable to start. Wait for the write to finish.");
            return;
        }
        if (!ConfirmLeave()) { e.Cancel = true; return; }
        Log.StopRecording();
        Tune.SaveLayout();
        if (ChatOpen) Settings.Current.Ai.ChatWidth = ChatCol.ActualWidth;
        var s = Settings.Current;
        s.Maximized = WindowState == WindowState.Maximized;
        s.WindowWidth = s.Maximized ? RestoreBounds.Width : Width;
        s.WindowHeight = s.Maximized ? RestoreBounds.Height : Height;
        s.Save();
        Tune.CloseWindows();
        _ = Connection.DisconnectAsync();
    }

    private void OnSessionEnding(object sender, SessionEndingEventArgs e) { if (Connection.Writing) e.Cancel = true; }

    // ------------------------------------------------------------ menus

    private void File_Opened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != sender) return;
        MiRecent.Items.Clear();
        foreach (var f in Settings.Current.RecentFiles.Where(File.Exists))
        {
            var i = new MenuItem { Header = Path.GetFileName(f).Replace("_", "__"), ToolTip = f };
            i.Click += (_, _) => OpenRom(f);
            MiRecent.Items.Add(i);
        }
        MiRecent.IsEnabled = MiRecent.Items.Count > 0;
        MiSave.IsEnabled = MiSaveAs.IsEnabled = Doc?.CanEdit == true;
        MiStock.IsEnabled = Doc?.FactoryRom != null;
        MiCompare.IsEnabled = MiLoadLog.IsEnabled = MiClose.IsEnabled = Doc != null;
    }

    private void Edit_Opened(object sender, RoutedEventArgs e)
    {
        MiUndo.IsEnabled = Doc?.CanUndo == true;
        MiRedo.IsEnabled = Doc?.CanRedo == true;
        MiUndo.Header = Doc?.CanUndo == true ? "_Undo " + Doc.UndoText?.Replace("_", "__") : "_Undo";
        MiRedo.Header = Doc?.CanRedo == true ? "_Redo " + Doc.RedoText?.Replace("_", "__") : "_Redo";
    }

    private void View_Opened(object sender, RoutedEventArgs e) { MiInspector.IsChecked = Settings.Current.ShowInspector; MiChat.IsChecked = ChatOpen; }
    private void Open_Click(object s, RoutedEventArgs e) => PickRom();
    private void Save_Click(object s, RoutedEventArgs e) => SaveTune(false);
    private void SaveAs_Click(object s, RoutedEventArgs e) => SaveTune(true);
    private void SaveStock_Click(object s, RoutedEventArgs e) => SaveStock();
    private async void Compare_Click(object s, RoutedEventArgs e) => await CompareAsync();
    private void LoadLog_Click(object s, RoutedEventArgs e) => PickLogForTables();
    private void CloseRom_Click(object s, RoutedEventArgs e) { if (ConfirmLeave()) { Tune.Close(); UpdateDoc(); } }
    private void Exit_Click(object s, RoutedEventArgs e) => Close();
    private void Undo_Click(object s, RoutedEventArgs e) => Undo();
    private void Redo_Click(object s, RoutedEventArgs e) => Redo();
    private void Find_Click(object s, RoutedEventArgs e) { Go("tune"); Tune.FocusSearch(); }
    private void Inspector_Click(object s, RoutedEventArgs e) => Tune.ShowInspector(MiInspector.IsChecked);
    private void Trace_Click(object s, RoutedEventArgs e) => Tune.Active?.ToggleOverlay();
    private void CloseTab_Click(object s, RoutedEventArgs e) => Tune.CloseActive();
    private void NextTab_Click(object s, RoutedEventArgs e) => Tune.Cycle(1);
    private void Keys_Click(object s, RoutedEventArgs e) => ShowKeys();
    private void Traffic_Click(object s, RoutedEventArgs e) => TrafficWindow.Open(this);
    private void DataFolder_Click(object s, RoutedEventArgs e) => Reveal(AppPaths.DataRoot);
    private void About_Click(object s, RoutedEventArgs e) => Go("options");
    private async void Connect_Click(object s, RoutedEventArgs e) => await ConnectAsync();
    private void Record_Click(object s, RoutedEventArgs e) => Log.ToggleRecording();

    /// <summary>Opens a page in the user's own browser.</summary>
    public static void OpenWeb(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    /// <summary>Opens a folder, or shows a file in its folder.</summary>
    public static void Reveal(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"") { UseShellExecute = true }); } catch { }
    }
}

/// <summary>A workspace that wants to know when it's brought to the front.</summary>
public interface IWorkspace { void Shown(); }
