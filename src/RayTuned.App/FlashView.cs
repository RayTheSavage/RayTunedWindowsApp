using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// Reading the ROM out of the car and writing a tune into it. The steps run top to bottom: a backup, the file, the
/// checks, then the write. <see cref="EcuFlasher"/> enforces its own gates again; this screen explains them first.
/// </summary>
public sealed class FlashView : ScrollViewer, IWorkspace
{
    private readonly MainWindow _main;
    private AppConnection Conn => _main.Connection;

    private RomBackup? _backup;
    private string? _backupPath;
    private byte[]? _file;
    private string? _filePath;
    private bool _useOpenTune = true;
    private double? _volts;
    private int? _rpm;
    private bool _reading, _writing;
    private bool _erased;            // an unfinished write left the ECU without a program
    private IDisposable? _hold;      // keeps logging off an erased ECU
    private CancellationTokenSource? _cts;
    private bool _okVolts, _okBackup, _okCal, _okAdded;

    private readonly StackPanel _car = new(), _checks = new(), _recover = new();
    private readonly TextBlock _backupText = Ui.Text("", "Muted", wrap: true), _fileText = Ui.Text("", "Muted", wrap: true), _writeText = Ui.Text("", "Muted", wrap: true);
    private readonly Button _read = new() { Content = "Read from the car" }, _load = new() { Content = "Use a saved backup…" }, _stopRead = new() { Content = "Stop" }, _openBackup = new() { Content = "Open in Tune" }, _showBackup = new() { Content = "Show file" };
    private readonly RadioButton _openTune = new() { IsChecked = true }, _otherFile = new() { Content = "Another file" };
    /// <summary>Which file it is and what to do about it, kept under the option that's picked.</summary>
    private readonly StackPanel _choose = new(), _fileBox = new() { Margin = new Thickness(24, 1, 0, 6) };
    private readonly Button _pick = new() { Content = "Choose file…" }, _saveFirst = new() { Content = "Save tune" };
    private readonly Button _write = new() { Content = "Write to the car…", Style = Ui.S("Primary"), Padding = new Thickness(18, 8, 18, 8) }, _stop = new() { Content = "Stop", Padding = new Thickness(14, 8, 14, 8) };
    private readonly Button _test = new() { Content = "Test write", Padding = new Thickness(14, 8, 14, 8), ToolTip = "Goes through every step up to the erase, then stops. Nothing in the car is changed." };
    private readonly Button _restore = new() { Content = "Write the backup back…" }, _recoverBtn = new() { Content = "Recover a stuck ECU…" };
    private readonly ProgressBar _readBar = new() { Height = 6, Maximum = 1 }, _writeBar = new() { Height = 8, Maximum = 1 };
    private readonly TextBlock _notes = Ui.Text("", "Faint", 11.5, wrap: true);
    /// <summary>Shown in a real car whose kind of ECU hasn't been read or written yet.</summary>
    private readonly TextBlock _readBeta = Ui.Text("", "Warn", wrap: true), _writeBeta = Ui.Text("", "Warn", wrap: true);
    private readonly Border _writeBetaBox;
    private readonly Button _reportRead = new() { Content = "Report a problem…" }, _reportWrite = new() { Content = "Report a problem…", Padding = new Thickness(14, 8, 14, 8) };
    private bool _readFailed, _writeFailed;
    private readonly Border _alarm = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 11, 14, 11), Margin = new Thickness(0, 0, 0, 12) };

    public FlashView(MainWindow main)
    {
        _main = main;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Background = Ui.B("Bg");
        _notes.FontFamily = Ui.Mono;

        StackPanel Row(params UIElement[] c) { var s = new StackPanel { Orientation = Orientation.Horizontal }; foreach (var x in c) { if (s.Children.Count > 0) ((FrameworkElement)x).Margin = new Thickness(6, 0, 0, 0); s.Children.Add(x); } return s; }
        Border Card(string n, string title, params UIElement[] c)
        {
            var s = new StackPanel();
            var h = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
            if (n.Length > 0) h.Children.Add(new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Ui.B("AccentSoft"), Margin = new Thickness(0, 0, 9, 0), Child = new TextBlock { Text = n, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.B("Accent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
            h.Children.Add(Ui.Text(title, size: 14, bold: true));
            s.Children.Add(h);
            foreach (var x in c) s.Children.Add(x);
            return new Border { Style = Ui.S("CardBox"), Child = s, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(16, 13, 16, 14) };
        }

        _fileBox.Children.Add(_fileText.With(0, 0, 0, 7));
        _fileBox.Children.Add(Row(_pick, _saveFirst));
        _saveFirst.Margin = default;   // only one of the two shows
        _choose.Children.Add(_openTune.With(0, 2, 0, 4));
        _choose.Children.Add(_otherFile.With(0, 2, 0, 4));
        _choose.Children.Add(_fileBox);

        var left = new StackPanel();
        left.Children.Add(_alarm);
        _writeBetaBox = new Border { Background = Ui.B("WarnSoft"), CornerRadius = new CornerRadius(5), Padding = new Thickness(11, 8, 11, 9), Margin = new Thickness(0, 0, 0, 10), Child = _writeBeta };
        left.Children.Add(Card("1", "Back up the car's ROM", _backupText.With(0, 0, 0, 10), _readBeta.With(0, 0, 0, 10), _readBar.With(0, 0, 0, 10), Row(_read, _load, _stopRead, _openBackup, _showBackup, _reportRead)));
        left.Children.Add(Card("2", "Choose what to write", _choose));
        left.Children.Add(Card("3", "Check", _checks));
        left.Children.Add(Card("4", "Write", _writeBetaBox, _writeText.With(0, 0, 0, 10), _writeBar.With(0, 0, 0, 10), Row(_write, _test, _stop, _reportWrite), _notes.With(0, 10)));

        var right = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        var again = new Button { Content = "Check again" }; again.Click += async (_, _) => await ReadStateAsync();
        right.Children.Add(Card("", "ECU", _car, again.With(0, 10)));
        again.HorizontalAlignment = HorizontalAlignment.Left;
        right.Children.Add(Card("", "Before you write",
            Ui.Text("Put a charger on the battery. Ignition on, engine off.\n\nTurn off the fans, lights and radio, and keep the laptop plugged in.\n\nDon't touch the cable or the key until it's finished. It takes a few minutes.", "Muted", wrap: true)));
        _recover.Children.Add(Ui.Text("Puts the backup from step 1 back into the car.", "Muted", wrap: true).With(0, 0, 0, 7));
        _restore.HorizontalAlignment = _recoverBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _recover.Children.Add(_restore);
        _recover.Children.Add(Ui.Text("If a write was cut off and the ECU won't connect any more, load your backup in step 1, disconnect, and use this:", "Muted", wrap: true).With(0, 12, 0, 7));
        _recover.Children.Add(_recoverBtn);
        right.Children.Add(Card("", "Go back or recover", _recover));

        // Both columns fill the window up to a readable width, and stay put whatever the cards say.
        var g = new Grid { Margin = new Thickness(18, 14, 18, 18) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.05, GridUnitType.Star), MaxWidth = 760 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300, MaxWidth = 360 });
        Grid.SetColumn(right, 1);
        g.Children.Add(left); g.Children.Add(right);
        var frame = new Grid();
        frame.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 1156 });
        frame.Children.Add(g);
        Content = frame;

        _read.Click += async (_, _) => await BackupAsync();
        _stopRead.Click += (_, _) => _cts?.Cancel();
        _load.Click += (_, _) => LoadBackup();
        _openBackup.Click += (_, _) => { if (_backupPath != null) _main.OpenRom(_backupPath); };
        _showBackup.Click += (_, _) => { if (_backupPath != null) MainWindow.Reveal(_backupPath); };
        _openTune.Click += (_, _) => { _useOpenTune = true; FileChanged(); };
        _otherFile.Click += (_, _) => { _useOpenTune = false; if (_file == null) PickFile(); FileChanged(); };
        _pick.Click += (_, _) => PickFile();
        _saveFirst.Click += (_, _) => { _main.SaveTune(false); FileChanged(); };
        _write.Click += async (_, _) => await WriteAsync();
        _test.Click += async (_, _) => await TestAsync();
        _stop.Click += (_, _) => { _cts?.Cancel(); _stop.IsEnabled = false; };
        _restore.Click += async (_, _) => await RestoreAsync();
        _recoverBtn.Click += async (_, _) => await RecoverAsync();
        _reportRead.Click += (_, _) => ReportWindow.Open(_main);
        _reportWrite.Click += (_, _) => ReportWindow.Open(_main);
        Conn.Changed += OnConnection;
        main.Tune.DocStateChanged += () => { if (IsVisible) Update(); };
        Update();
    }

    private EcuSession? _lastSession;

    private void OnConnection()
    {
        if (!ReferenceEquals(Conn.Session, _lastSession))
        {
            _lastSession = Conn.Session;
            _volts = Conn.Volts;
            _rpm = null;
            _okVolts = _okCal = _okAdded = false;
            if (IsVisible && Conn.IsConnected) _ = ReadStateAsync();
        }
        Update();
    }

    public async void Shown()
    {
        Update();
        await ReadStateAsync();
    }

    private Task _state = Task.CompletedTask;
    /// <summary>The battery and engine speed are being read. Until they're known, nothing can be written.</summary>
    private bool _checking;

    /// <summary>Battery voltage and engine speed, fresh. A check that's already under way (one starts by itself on connecting) is waited for, not started twice.</summary>
    private Task ReadStateAsync() => _state.IsCompleted ? _state = ReadStateNowAsync() : _state;

    private async Task ReadStateNowAsync()
    {
        if (Conn.Session is not { } s || _reading || _writing || _erased || _main.Log.BusyWith != null) return;
        _checking = true;
        Update();
        try
        {
            using (await _main.Log.PauseAsync("checking the car"))
            {
                try { _volts = await Obd2.ReadVoltageAsync(s.Ecu); } catch { _volts = null; }
                _rpm = await WritePreflight.ReadRpmAsync(s.Ecu);
            }
        }
        catch { /* busy or gone; the checks below say what's missing */ }
        finally { _checking = false; }
        Update();
    }

    // ------------------------------------------------------------ step 1

    private static string BackupFolder { get { var d = Path.Combine(AppPaths.DataRoot, "backups"); Directory.CreateDirectory(d); return d; } }

    private async Task BackupAsync()
    {
        await _state;
        if (Conn.Session is not { } session || _reading || _writing) return;
        _reading = true;
        _readFailed = false;
        _cts = new CancellationTokenSource();
        _readBar.Value = 0;
        Update();
        try
        {
            using (await _main.Log.PauseAsync("reading the ROM"))
            {
                Say(_backupText, "Starting…");
                LogStep($"Reading the ROM. {Setup(session)}");
                var b = await session.BackupRomAsync(
                    s => Dispatcher.BeginInvoke(() => { if (!_reading) return; Say(_backupText, s); LogStep(s); }),
                    (step, f) => Dispatcher.BeginInvoke(() => { if (!_reading) return; _readBar.Value = f; Say(_backupText, $"{step}, {f * 100:0}%"); }), _cts.Token);
                // Saved straight away, so it can't be lost by closing a dialog.
                var name = (RomLayout.For(b.Rom)?.CalId(b.Rom) ?? Conn.Info?.CalId ?? Conn.Info?.RomId ?? "rom").Trim();
                var path = Path.Combine(BackupFolder, $"{string.Concat(name.Split(Path.GetInvalidFileNameChars()))}_{(Conn.Simulated ? "simulated" : "backup")}_{DateTime.Now:yyyyMMdd_HHmmss}.bin");
                await File.WriteAllBytesAsync(path, b.Rom);
                SetBackup(b, path);
                _readFailed = b.StoppedAt != null;
                LogStep(b.StoppedAt is int stop ? $"The read is incomplete: the ECU stopped answering at 0x{stop:X6}." : $"The read finished: {b.Rom.Length / 1024:N0} KB, {RomCheck.Classify(b.Rom, StockStore.Default).Kind}.");
                if (b.StoppedAt == null) _main.Remember(HistoryKind.Read, b.Rom, path);
                // The Denso cars are read from inside a loader, and may stay there until the ignition is cycled.
                if (session.Info?.Layout?.Method is EcuMethod.DensoKernel or EcuMethod.DensoUpload && await WritePreflight.ReadRpmAsync(session.Ecu) == null)
                    _backupText.Text += " The ECU is still in its reading mode. Write now, or turn the ignition off for ten seconds and connect again.";
            }
        }
        catch (OperationCanceledException) { Say(_backupText, "Stopped. Nothing was saved."); LogStep("The read was stopped by hand."); }
        catch (Exception ex) { Say(_backupText, "The read failed: " + ex.Message, "Bad"); LogStep($"The read failed: {ex.GetType().Name}: {ex.Message}"); _readFailed = true; }
        finally { _reading = false; _cts = null; Update(); }
    }

    /// <summary>Adds a line to flash-log.txt, which has every read and write.</summary>
    private void LogStep(string s)
    {
        try { File.AppendAllText(Path.Combine(AppPaths.DataRoot, "flash-log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {(Conn.LastSimulated ? "[simulator] " : "")}{s}\n"); } catch { }
    }

    /// <summary>The program, the car and the cable, for the first line of a read or a write in the log.</summary>
    private string Setup(EcuSession s) =>
        $"RayTuned {App.Version}{(App.Build is { } b ? $" ({b})" : "")}, {s.Info?.Vehicle.Name ?? "a car that isn't identified"}, {s.Info?.CalId ?? s.Info?.RomId ?? "no calibration reported"}{(s.Info?.CalIdFromEcuId == true ? $" (by its ECU ID, {s.Info.RomId})" : "")}, {Conn.Mode ?? (Conn.Adapter ?? Conn.Selected)?.Name}{(_volts is double v ? $", {v:0.0} V" : "")}";

    private void SetBackup(RomBackup b, string path)
    {
        _backup = b;
        _backupPath = path;
        _okBackup = false;
        if (!Conn.Simulated) StockStore.Default.Remember(b.Rom);
        var kind = RomCheck.Classify(b.Rom, StockStore.Default).Kind;
        string what = kind switch { RomKind.Stock => "factory ROM", RomKind.RayTune or RomKind.Tuned => "a tuned ROM, not factory", RomKind.Damaged => "damaged: its checksums don't match", RomKind.Partial => "incomplete", _ => "not on the factory list" };
        string cal = RomLayout.For(b.Rom)?.CalId(b.Rom) ?? "unknown calibration";
        if (b.StoppedAt is int at) Say(_backupText, $"Incomplete: the ECU stopped answering at 0x{at:X6}. {Path.GetFileName(path)} was saved, but it can't restore the car.", "Bad");
        else Say(_backupText, $"{Path.GetFileName(path)}: {cal}, {b.Rom.Length / 1024:N0} KB, {what}. Copy it somewhere safe as well.", kind is RomKind.Damaged or RomKind.Partial ? "Bad" : "Ok");
    }

    private void LoadBackup()
    {
        var dlg = new OpenFileDialog { Title = "Your backup of this car", Filter = "ROM files (*.bin;*.rom)|*.bin;*.rom|All files (*.*)|*.*", InitialDirectory = BackupFolder };
        if (dlg.ShowDialog(_main) == true) LoadBackupFile(dlg.FileName);
    }

    public void LoadBackupFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > RomFile.MostBytes) throw new InvalidDataException("it's too big to be an ECU ROM.");
            var bytes = RomFile.Read(path).Rom;
            if (RomLayout.For(bytes) is not { Method: not EcuMethod.None } l) throw new InvalidDataException("it isn't a full ROM of a car RayTuned reads and writes.");
            if (Conn.Info?.Layout is { } car && car != l) throw new InvalidDataException($"it's a {l.SizeText} ROM, but the connected car's is {car.SizeText}.");
            SetBackup(new RomBackup(bytes, null), path);
        }
        catch (Exception ex) { _backup = null; _backupPath = null; Say(_backupText, $"Can't use {Path.GetFileName(path)}: {ex.Message}", "Bad"); }
        Update();
    }

    // ------------------------------------------------------------ step 2

    private void PickFile()
    {
        var dlg = new OpenFileDialog { Title = "Choose the tune to write", Filter = "ROM files (*.bin;*.rom)|*.bin;*.rom|All files (*.*)|*.*" };
        if (dlg.ShowDialog(_main) != true) return;
        UseFile(dlg.FileName);
    }

    public void UseFile(string path)
    {
        try
        {
            _file = RomFile.Read(path).Rom;
            _filePath = path;
            _useOpenTune = false;
        }
        catch (Exception ex) { Ui.Tell(_main, "Couldn't read that file", ex.Message); }
        FileChanged();
    }

    private void FileChanged() { _okCal = false; Update(); }

    private TuneDocument? OpenDoc => _main.Tune.Session?.Doc;

    /// <summary>The bytes that would be written, or null with the reason they can't be.</summary>
    private (byte[]? Bytes, string Name, string? Problem) Chosen()
    {
        if (!_useOpenTune) return _file == null ? (null, "", "Choose the file to write.") : (_file, Path.GetFileName(_filePath)!, null);
        if (OpenDoc is not { } d) return (null, "", "Open a tune, or choose a file.");
        if (d.HasUnsavedEdits) return (null, Path.GetFileName(d.FilePath), "Save the open tune first, so there's a file of exactly what goes in the car.");
        try { return (RomFile.Read(d.FilePath).Rom, Path.GetFileName(d.FilePath), null); }
        catch (Exception e) { return (null, Path.GetFileName(d.FilePath), $"Couldn't read {Path.GetFileName(d.FilePath)}: {e.Message}"); }
    }

    // ------------------------------------------------------------ step 3

    private static void Say(TextBlock t, string s, string color = "Muted") { t.Text = s; t.Foreground = Ui.B(color); }

    private void Update()
    {
        bool on = Conn.IsConnected, busy = _reading || _writing;
        var info = Conn.Info;
        _car.Children.Clear();
        if (info == null) _car.Children.Add(Ui.Text("Not connected", "Muted"));
        else
        {
            _car.Children.Add(Ui.Row("Car", info.Vehicle.Name));
            _car.Children.Add(Ui.Row("Calibration", info.CalIdFromEcuId ? $"{info.CalId}, going by its ECU ID" : info.CalId ?? info.RomId ?? "Not reported"));
            _car.Children.Add(Ui.Row("Cable", Conn.Mode ?? ""));
            _car.Children.Add(Ui.Row("Battery", _volts is double v ? $"{v:0.0} V" : _checking ? "Reading…" : "Not reported", _volts is double b && b < WritePreflight.MinVolts ? "Bad" : _volts == null ? "Warn" : "Text"));
            _car.Children.Add(Ui.Row("Engine", _rpm is int r ? r > 0 ? $"Running, {r} rpm" : "Off" : _checking ? "Reading…" : "Not reported", _rpm > 0 ? "Bad" : "Text"));
        }

        if (_backup == null && !_reading && _backupText.Foreground != Ui.B("Bad"))
            Say(_backupText, "Reads the whole ROM out of the car and saves it. This only reads; nothing in the car changes. Without a backup there may be no way back from a bad write.");
        bool readable = info?.Layout is not { Method: EcuMethod.None };
        _read.IsEnabled = on && readable && !busy && !_erased;
        _read.ToolTip = !on ? "Connect to the car first" : !readable ? "RayTuned can't read this car's ECU yet" : null;
        _read.Show(!_reading); _load.Show(!_reading); _stopRead.Show(_reading); _readBar.Show(_reading);
        _load.IsEnabled = !busy;
        _reportRead.Show(_readFailed && !busy); _reportWrite.Show(_writeFailed && !busy && !_erased);   // an erased ECU needs its program first
        bool car = on && !Conn.Simulated && !_erased;
        _readBeta.Say(car && readable && !_reading && _backup == null ? Proven.ReadNote(info?.Family, info?.Layout) ?? "" : "", "Warn");
        _writeBeta.Text = car && info?.NoWrite == null && !_writing ? Proven.WriteNote(info?.Family, info?.Layout) ?? "" : "";
        _writeBetaBox.Show(_writeBeta.Text.Length > 0);
        _openBackup.Show(_backup is { StoppedAt: null } && !_reading); _showBackup.Show(_backup != null && !_reading);
        _openBackup.IsEnabled = !busy;

        var doc = OpenDoc;
        _openTune.Content = doc == null ? "The open tune (none open)" : $"The open tune: {Path.GetFileName(doc.FilePath)}";
        _openTune.IsEnabled = !busy && doc != null; _otherFile.IsEnabled = !busy;
        if (_openTune.IsChecked != _useOpenTune) { _openTune.IsChecked = _useOpenTune; _otherFile.IsChecked = !_useOpenTune; }
        int at = _choose.Children.IndexOf(_useOpenTune ? _openTune : _otherFile) + 1;
        if (_choose.Children.IndexOf(_fileBox) != at)
        {
            _choose.Children.Remove(_fileBox);
            _choose.Children.Insert(_choose.Children.IndexOf(_useOpenTune ? _openTune : _otherFile) + 1, _fileBox);
        }
        _pick.Show(!_useOpenTune); _pick.IsEnabled = !busy;
        _saveFirst.Show(_useOpenTune && doc?.HasUnsavedEdits == true);

        bool ready = Check(on);
        _write.IsEnabled = ready && !busy;
        _test.IsEnabled = ready && !busy && !_erased;
        _test.Show(!_writing);
        _stop.Show(_writing); _writeBar.Show(_writing);
        if (!busy && !_erased && !_finished) Say(_writeText, _checking ? "Checking the car…" : ready ? "Ready. The ECU type and engine speed are checked once more before anything is erased. If RayTuned has never written to this car, do a test write first." : "Finish the steps above first.");
        bool goodBackup = _backup is { StoppedAt: null };
        _restore.IsEnabled = on && goodBackup && !busy && !_checking;
        _restore.ToolTip = !goodBackup ? "Load your backup in step 1 first" : !on ? "Connect to the car first" : null;
        _recoverBtn.IsEnabled = goodBackup && !busy && (!on || _erased);
        _recoverBtn.ToolTip = !goodBackup ? "Load your backup in step 1 first" : on && !_erased ? "The ECU is connected and answering, so it isn't stuck" : null;
        ToolTipService.SetShowOnDisabled(_recoverBtn, true); ToolTipService.SetShowOnDisabled(_restore, true); ToolTipService.SetShowOnDisabled(_read, true);

        _alarm.Show(_erased || Conn.Simulated);
        (string text, string tone) = _erased ? ("The ECU was erased and the write didn't finish, so the car can't start yet. Leave the ignition on and the charger connected, and write again now. If it has lost the connection, use Recover a stuck ECU.", "Bad")
            : ("This is the simulator. You can practice the whole process here; no car is changed.", "Warn");
        _alarm.Background = Ui.B(tone + "Soft");
        var msg = new DockPanel();
        if (Conn.Simulated && !_writing && !_erased)
        {
            var key = new Button { Content = Conn.SimulatedEngineOff ? "Start the engine" : "Turn the engine off", VerticalAlignment = VerticalAlignment.Center }.With(14);
            key.Click += async (_, _) => { Conn.SimulatedEngineOff = !Conn.SimulatedEngineOff; await Task.Delay(120); await _state; await ReadStateAsync(); };
            DockPanel.SetDock(key, Dock.Right);
            msg.Children.Add(key);
        }
        msg.Children.Add(Ui.Text(text, tone, 13, wrap: true));
        _alarm.Child = msg;
    }

    private bool _finished;

    private ulong _tuneKey;
    /// <summary>What the tune checks said about the chosen file, or null while they're running.</summary>
    private List<string>? _tuneNotes;
    /// <summary>Whether the chosen file has map switching, launch control or rolling launch in it. Worked out with the notes.</summary>
    private (AddedCode? Code, FeatureState State) _tuneAdded;
    private string? _tuneNotProven, _tuneLightNotProven;
    /// <summary>The same for the DAM warning light, which can be there beside any of them.</summary>
    private (DamLight? Code, FeatureState State) _tuneLight;

    /// <summary>Runs the same checks as saving does, once per file, away from the screen.</summary>
    private void CheckTune(byte[] file)
    {
        var backup = _backup is { StoppedAt: null } b ? b.Rom : null;
        var hash = new HashCode();
        hash.AddBytes(file);
        ulong key = ((ulong)(uint)hash.ToHashCode() << 1) | (backup == null ? 0ul : 1ul);
        if (key == _tuneKey) return;
        _tuneKey = key;
        _tuneNotes = null;
        _tuneAdded = AddedCode.In(file);
        _tuneNotProven = _tuneAdded.Code?.NotProvenIn(file);
        _tuneLight = DamLight.For(file) is { } light ? (light, light.StateOf(file)) : (null, FeatureState.Off);
        _tuneLightNotProven = _tuneLight.Code?.NotProvenIn(file);
        _okAdded = false;
        _ = Task.Run(() =>
        {
            var layout = RomLayout.For(file);
            var id = layout?.CalId(file);
            MainWindow.Library.Refresh();
            if (MainWindow.Library.MatchesFor(file).FirstOrDefault() is not { } def) return new List<string> { $"There's no definition for {id}, so the tune's fuel, timing and boost can't be checked." };
            var doc = new TuneDocument("", file, MainWindow.Library.Resolve(def), StockStore.Default);
            // With no factory ROM of it on this PC, what's in the car now is the thing to compare with.
            bool sameCar = backup != null && layout!.CalId(backup) == id;
            return TuneChecks.Run(doc, doc.Status.Kind == RomKind.Unverified && sameCar ? backup : null);
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (_tuneKey != key) return;
            _tuneNotes = t.IsCompletedSuccessfully ? t.Result : new List<string> { "The tune couldn't be checked: " + t.Exception?.GetBaseException().Message };
            if (!_writing && !_reading) Update();
        }));
    }

    private bool Check(bool on)
    {
        _checks.Children.Clear();
        bool ok = true;
        void Line(bool? good, string text, CheckBox? ack = null)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            var i = Ui.Icon(good == true ? "\uE73E" : good == null ? "\uE7BA" : "\uE711", good == true ? "Ok" : good == null ? "Warn" : "Bad", 12); i.VerticalAlignment = VerticalAlignment.Top; i.Margin = new Thickness(0, 2, 0, 0); g.Children.Add(i);
            var s = new StackPanel(); s.Children.Add(Ui.Text(text, good == true ? "Muted" : "Text", wrap: true)); if (ack != null) s.Children.Add(ack);
            Grid.SetColumn(s, 1); g.Children.Add(s);
            _checks.Children.Add(g);
            if (good == false || (ack != null && ack.IsChecked != true)) ok = false;
        }
        CheckBox Ack(string text, bool value, Action<bool> set) { var c = new CheckBox { Content = Ui.Text(text, wrap: true), IsChecked = value, Margin = new Thickness(0, 5, 0, 3), IsEnabled = !_writing && !_reading }; c.Click += (_, _) => { set(c.IsChecked == true); Update(); }; return c; }

        var (bytes, name, problem) = Chosen();
        WriteImage? image = null;
        if (bytes == null) { Line(false, problem!); Say(_fileText, name.Length > 0 && problem != null ? "Not saved yet" : ""); }
        else if (WritePreflight.IsOtherToolsEncryptedFile(bytes)) { Line(false, $"{name} is encrypted by another tuning tool. RayTuned can't write it."); Say(_fileText, name); }
        else if ((image = WritePreflight.PrepareImage(bytes)) == null) { Line(false, $"{name} isn't a ROM RayTuned can write. {WritePreflight.WhyNotWritable(bytes)}"); Say(_fileText, name); }
        else
        {
            var kind = RomCheck.Classify(image.Full, StockStore.Default).Kind;
            Say(_fileText, $"{(_useOpenTune ? "" : name + ": ")}{image.CalId}, {image.Layout.Name}{(kind == RomKind.Stock ? ", factory ROM" : "")}");
            bool asIs = image.Layout.Checksum.IsValid(image.Full);
            image.Layout.Checksum.Fix(image.Full);
            bool good = image.Layout.Checksum.IsValid(image.Full);
            Line(good && !asIs ? null : good, asIs ? "The file is a complete ROM and its checksums are right."
                : good ? "The file's checksums don't match its contents. That's normal for a tune another program saved, and they're corrected as it's written. If you didn't expect it, the file may be damaged."
                : "The file's checksums can't be made right. It's damaged or saved by another tool.");
            if ((image.NoWrite ?? Conn.Info?.NoWrite) is { } no) Line(false, no);
            else if (kind != RomKind.Stock) TuneLines(bytes);
        }

        // Big changes to fuel, timing, rev limit and boost. They never block the write.
        void TuneLines(byte[] file)
        {
            CheckTune(file);
            var (code, state) = _tuneAdded;
            // Everything that adds code gets its line, and the last of them the one question that goes for all.
            var added = new[] { state == FeatureState.On ? _tuneNotProven : null, _tuneLight.State == FeatureState.On ? _tuneLightNotProven : null }.OfType<string>().ToList();
            foreach (var a in added) Line(null, a, a == added[^1] ? Ack("I have a way to recover this ECU if it doesn't start", _okAdded, v => _okAdded = v) : null);
            if (state == FeatureState.Damaged) Line(false, code!.NotWhole);
            if (_tuneLight.State == FeatureState.Damaged) Line(false, _tuneLight.Code!.Broken);
            if (_tuneNotes == null) Line(null, "Looking through the tune…");
            else if (_tuneNotes.All(added.Contains)) Line(true, "No large change to fuel, timing, rev limit or boost stands out.");
            else foreach (var w in _tuneNotes.Where(w => !added.Contains(w) && w != code?.NotWhole && w != _tuneLight.Code?.Broken)) Line(null, w);
        }

        if (!on || Conn.Session is not { } session) { Line(false, "Connect to the car at the top right."); return false; }

        if (image != null)
        {
            var ecu = Conn.Info?.CalId;
            if (string.IsNullOrWhiteSpace(ecu)) Line(null, "The ECU didn't report its calibration, so the file can't be matched to it.", Ack($"I'm sure {image.CalId} is right for this car", _okCal, v => _okCal = v));
            else if (EcuFlasher.IsOtherKindOfEcu(ecu, image)) Line(false, $"The file is for {image.Cars}, but this ECU has {ecu}, a different kind of ECU.");
            else if (EcuFlasher.IsDifferentCalId(ecu, image.CalId)) Line(null, $"The file is for calibration {image.CalId}, but this ECU has {ecu}. The wrong one can stop the car from running.", Ack($"I'm sure {image.CalId} is right for this car", _okCal, v => _okCal = v));
            else Line(true, $"The file matches this ECU's calibration, {ecu}{(Conn.Info?.CalIdFromEcuId == true ? ", going by its ECU ID" : "")}.");
        }

        Line(session.Link.Wired && session.Link.CanWriteTunes, session.Link.Wired ? "Connected by a wired cable." : "Writing needs a wired cable, never Bluetooth.");

        if (_checking) { Line(null, "Reading the battery voltage and engine speed…"); ok = false; }
        else if (_volts is double v) Line(v >= WritePreflight.MinVolts, v >= WritePreflight.MinVolts ? $"The battery is at {v:0.0} V." : $"The battery is at {v:0.0} V. It needs at least {WritePreflight.MinVolts:0.0} V. Put a charger on it and check again.");
        else Line(null, "The ECU didn't report the battery voltage.", Ack("I measured 12 V or more, with a charger connected", _okVolts, x => _okVolts = x));

        if (_checking) { }
        else if (_rpm > 0) Line(false, $"The engine is running at {_rpm} rpm. Turn it off, then put the ignition back on.");
        else Line(_rpm == null ? null : true, _rpm == null ? "Engine speed isn't reported. Make sure the engine is off." : "The engine is off.");

        if (_backup is { StoppedAt: null } b)
        {
            var bad = image is not { NoWrite: null } ? null : WritePreflight.Problem(session.Link, image, b, null);
            var bcal = RomLayout.For(b.Rom)?.CalId(b.Rom);
            if (bad != null) Line(false, bad.Replace(" Nothing was changed.", ""));
            else if (EcuFlasher.IsDifferentCalId(Conn.Info?.CalId, bcal ?? "")) Line(null, $"The backup is {bcal ?? "of an unknown calibration"}, not this ECU's {Conn.Info?.CalId}. It may be from another car.", Ack("I'm sure it's the right backup for this car", _okBackup, x => _okBackup = x));
            else Line(true, "There's a complete backup to go back to.");
        }
        else Line(null, "There's no backup loaded. If the write fails or the tune is bad, you'd need one to get the car back.", Ack("I have a backup of this car somewhere else, or accept the risk", _okBackup, x => _okBackup = x));
        return ok;
    }

    // ------------------------------------------------------------ step 4

    private async Task WriteAsync()
    {
        if (Conn.Session is not { } session) return;
        if (!_erased) await ReadStateAsync();   // the voltage from a while ago isn't good enough
        if (!Check(true)) { NotStarted(); return; }
        var (bytes, name, _) = Chosen();
        if (bytes == null || WritePreflight.PrepareImage(bytes) is not { } image) return;
        string beta = Beta(image.Family);
        string look = _tuneNotes is { Count: > 0 } n ? $"The check found {(n.Count == 1 ? "something" : $"{n.Count} things")} in this tune to look at first. Read step 3 before you go on.\n\n" : "";
        if (!Ui.Ask(_main, "Write to the car?", $"{beta}{look}This erases the engine computer and writes {name} ({image.CalId}).\n\nOnce the erase starts it can't be stopped, and the car can't start until it finishes. Keep the ignition on, the engine off and the charger connected, and don't touch the cable.", "Erase and write", danger: true)) return;
        bool ownTune = _useOpenTune;
        await RunAsync(session, bytes, (note, prog, ct) => EcuFlasher.FlashAsync(session, bytes, _backup, _volts, note, prog, ct, allowDifferentCalId: _okCal), name, ownTune);
    }

    /// <summary>What to know before the first write to one of these cars, for the top of the question that comes before one.</summary>
    private string Beta(CalFamily? cars) => Conn.Simulated || _erased || Proven.WriteNote(cars) is not { } n ? "" : n + "\n\n";

    /// <summary>The last check before a write found something. Says so, so a press never seems to do nothing.</summary>
    private void NotStarted()
    {
        _finished = false;
        Update();
        Say(_writeText, "Not started. Something changed since the last check: step 3 shows what.", "Warn");
    }

    /// <summary>Everything a write does up to the erase, then stops.</summary>
    private async Task TestAsync()
    {
        if (Conn.Session is not { } session) return;
        await ReadStateAsync();
        if (!Check(true)) { NotStarted(); return; }
        var (bytes, name, _) = Chosen();
        if (bytes == null) return;
        await RunAsync(session, bytes, async (note, prog, ct) => { await EcuFlasher.TestAsync(session, bytes, _backup, _volts, note, prog, ct, allowDifferentCalId: _okCal); return 0; }, name, false, test: true);
    }

    private async Task RestoreAsync()
    {
        if (Conn.Session is not { } session || _backup is not { } b) return;
        if (!_erased) await ReadStateAsync();
        var cal = RomLayout.For(b.Rom)?.CalId(b.Rom) ?? "?";
        var image = WritePreflight.PrepareImage(b.Rom);
        if ((image?.NoWrite ?? Conn.Info?.NoWrite) is { } no) { Ui.Tell(_main, "Not written", no + " Nothing was changed."); return; }
        if (image != null && EcuFlasher.IsOtherKindOfEcu(Conn.Info?.CalId, image)) { Ui.Tell(_main, "That backup is from another car", $"It's for {image.Cars}, but this ECU has {Conn.Info?.CalId}."); return; }
        bool other = EcuFlasher.IsDifferentCalId(Conn.Info?.CalId, cal);
        if (!Ui.Ask(_main, "Write the backup back?", Beta(CalFamily.For(cal)) + (other ? $"Careful: the backup is {cal}, but this ECU reports {Conn.Info?.CalId}. Only go on if you're sure it's from this car.\n\n" : "") +
            $"This erases the engine computer and writes {Path.GetFileName(_backupPath)} ({cal}).\n\nOnce the erase starts it can't be stopped. Ignition on, engine off, charger connected." + (_volts == null ? "\n\nThe battery voltage couldn't be read. Measure it first: it should be 12 V or more." : ""), "Erase and restore", danger: true)) return;
        await RunAsync(session, b.Rom, (note, prog, ct) => EcuFlasher.RestoreAsync(session, b, _volts, note, prog, ct, allowDifferentCalId: other), Path.GetFileName(_backupPath)!, false);
    }

    private async Task RecoverAsync()
    {
        if (_backup is not { } b || (Conn.IsConnected && !_erased)) return;
        if (!Ui.Ask(_main, "Recover a stuck ECU?", $"Use this only if a write was cut off and the ECU won't connect. RayTuned checks that it's waiting for a program, then writes {Path.GetFileName(_backupPath)} ({RomLayout.For(b.Rom)?.CalId(b.Rom) ?? "unknown calibration"}) into it. Make sure it came from this car. If the ECU is running normally, nothing is written.\n\nIgnition on, engine off, charger connected.", "Recover", danger: true)) return;
        EcuSession session;
        try { session = await Conn.OpenForRecoveryAsync(); }
        catch (Exception ex) { Ui.TellProblem(_main, "Couldn't open the cable", ex.Message); return; }
        try { await RunAsync(session, b.Rom, (note, prog, ct) => EcuFlasher.RecoverAsync(session, b, note, prog, ct), Path.GetFileName(_backupPath)!, false); }
        finally { try { await session.CloseAsync(); } catch { } }
    }

    private async Task RunAsync(EcuSession session, byte[] rom, Func<Action<string>, Action<double>, CancellationToken, Task<int>> write, string name, bool ownTune, bool test = false)
    {
        if (_writing) return;
        try { _hold ??= await _main.Log.PauseAsync("writing to the ECU"); }
        catch (Exception ex) { Ui.Tell(_main, "Not started", ex.Message); return; }
        _writing = true;
        _finished = false;
        _writeFailed = false;
        bool simulated = Conn.Simulated;
        _cts = new CancellationTokenSource();
        _main.SetWriting(true);
        _notes.Text = "";
        _writeBar.Value = 0;
        _stop.IsEnabled = true;
        bool erasing = false, done = false;
        void Note(string s)
        {
            if (s == SubaruFlasher.ErasingNote) { erasing = true; _erased = true; _stop.IsEnabled = false; }
            Say(_writeText, s, "Text");
            _notes.Text += $"{DateTime.Now:HH:mm:ss}  {s}\n";
            LogStep(s);
        }
        Update();
        LogStep(Setup(session));
        Note(test ? $"Test write of {name}. Nothing in the car will change." : $"Writing {name}");
        try
        {
            int n = await write(s => Dispatcher.BeginInvoke(() => Note(s)), f => Dispatcher.BeginInvoke(() => { if (!_writing) return; _writeBar.Value = f; Say(_writeText, $"Writing, {f * 100:0}%. Don't touch the cable or the key.", "Text"); }), _cts.Token);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);   // let queued notes land first
            _erased = false;
            _finished = done = true;
            if (test)
            {
                Note("The test write passed.");
                Say(_writeText, "The test passed: the ECU unlocked and took every step up to the erase. Nothing was changed. " + (simulated ? "This was the simulator." : "Turn the ignition off, wait ten seconds, turn it back on, then connect again to write."), "Ok");
                return;
            }
            _main.Remember(HistoryKind.Written, rom, name, n == 0 ? "The ECU already had exactly this ROM." : "");
            Note(n == 0 ? "Finished: the ECU already had exactly this ROM." : $"Finished: {n / 1024:N0} KB written and the ECU's checksum is right.");
            Say(_writeText, simulated ? "Finished. This was the simulator, so no car was changed." : "Finished, and the ECU's checksum is right. Turn the ignition off, wait ten seconds, turn it back on, then connect again.", "Ok");
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            _finished = true;
            _writeFailed = ex is not OperationCanceledException;
            if (!test && (erasing || _erased)) _main.Remember(HistoryKind.Failed, rom, name, ex.Message);
            Note("Failed: " + (ex is OperationCanceledException ? "stopped" : ex.Message));
            if (erasing || _erased) Say(_writeText, ex.Message, "Bad");
            else Say(_writeText, ex is OperationCanceledException ? "Stopped before the erase. Nothing in the car was changed." : ex.Message, ex is OperationCanceledException ? "Muted" : "Bad");
        }
        finally
        {
            _writing = false;
            _cts = null;
            _main.SetWriting(false);
            if (!_erased) { _hold?.Dispose(); _hold = null; }   // an erased ECU must only hear the next write
            if (done)
            {
                if (ownTune) _main.Tune.Session?.Flashed();
                if (Conn.IsConnected) await Conn.DisconnectAsync();   // it restarted; what it reported before no longer holds
            }
            Update();
        }
    }
}
