using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// The live-data panel docked beside the tune editor. It owns no connection of its own — it reflects the
/// app's single <see cref="AppConnection"/>: when the car is connected (from the top bar) and this dock is
/// shown, it logs (SUBUDS where available, else OBD/SSM), shows a few gauges and the adapter read-speed, and
/// raises <see cref="Sample"/> so the editor can trace cells on the open table. Read-only.
/// </summary>
public partial class LiveDock : UserControl
{
    private AppConnection? _conn;
    private bool _active;                 // the dock is shown in the editor
    private CancellationTokenSource? _pollCts;
    private int _runId;
    private DateTime _lastUi = DateTime.MinValue;
    private readonly Dictionary<string, TextBlock> _valueBlocks = new();

    private LogWriter? _writer;                       // writes the RomRaider-style CSV + .meta.json while logging
    private Hardware.SerialWidebandReader? _wbReader;  // external wideband, when that AFR source is selected
    private LogParam? _wbColumn;                        // the "Wideband AFR" column added to the CSV, if any

    /// <summary>Fired on each live sample (UI thread). The editor uses it for cell tracking.</summary>
    public event Action<LogSample>? Sample;

    /// <summary>The "show hit counts" box was toggled; the editor drives the grid overlay from it.</summary>
    public event Action<bool>? ShowCountsChanged;
    /// <summary>"Reset" on the map trace was clicked; the editor clears the traced cells.</summary>
    public event Action? ResetTrace;

    /// <summary>Whether the map-trace hit counts are currently shown.</summary>
    public bool ShowCounts => ChkShowCounts.IsChecked == true;

    /// <summary>Shows or hides the map-trace controls (only while a table is open and live).</summary>
    public void SetTracePanelVisible(bool on) => TracePanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Updates the trace readout from the grid's counts.</summary>
    public void SetTraceStats(int cells, int max) =>
        TxtTrace.Text = cells == 0
            ? "The map shades green where the engine spends time. Drive to fill it in."
            : $"{cells} cells traced · up to {max} samples in the busiest. Greener = more time there.";

    /// <summary>Sets the "show hit counts" box (e.g. for the offline demo); doesn't raise the event.</summary>
    public void SetShowCounts(bool on) => ChkShowCounts.IsChecked = on;

    private void ShowCounts_Click(object sender, RoutedEventArgs e) => ShowCountsChanged?.Invoke(ShowCounts);
    private void ResetTrace_Click(object sender, RoutedEventArgs e) => ResetTrace?.Invoke();

    /// <summary>The parameters currently being logged, for mapping to table axes.</summary>
    public IReadOnlyList<LogParam> LoggedParams { get; private set; } = Array.Empty<LogParam>();

    /// <summary>Everything the connected ECU can log, from the last start. Empty until connected and logging. The channel picker chooses from this.</summary>
    private IReadOnlyList<LogParam> _catalog = Array.Empty<LogParam>();

    /// <summary>The open tune's calibration id, so the channel picker can build the channel list offline (no car needed).</summary>
    private string? _offlineCalId;

    /// <summary>Tells the dock which ROM is open, so "Choose channels to log…" works before the car is connected.</summary>
    public void SetContext(string? calId) => _offlineCalId = calId;

    public bool Connected => _conn?.IsConnected == true;

    private bool _wbReady;                // wideband controls populated; ignore their change events until then
    private Hardware.SerialWidebandReader? _wbTest;

    public LiveDock()
    {
        InitializeComponent();
        InitWidebandControls();
    }

    // ---- Wideband AFR source ------------------------------------------------------------------------------

    private void InitWidebandControls()
    {
        CmbAfrSource.Items.Add("ECU A/F sensor (SUBUDS) — no extra hardware");
        CmbAfrSource.Items.Add("External wideband controller (serial)");
        CmbAfrSource.SelectedIndex = Settings.Current.AfrSource == AfrSource.ExternalWideband ? 1 : 0;

        CmbWbController.ItemsSource = WidebandControllers.All;
        CmbWbController.SelectedItem = WidebandControllers.Find(Settings.Current.WidebandController) ?? WidebandControllers.All[^1];

        if (Settings.Current.WidebandComPort is { } p) { CmbWbPort.Items.Add(p); CmbWbPort.SelectedItem = p; }
        TxtWbBaud.Text = Settings.Current.WidebandBaud > 0 ? Settings.Current.WidebandBaud.ToString() : "";
        _wbReady = true;
        UpdateWidebandVisibility();
    }

    private void UpdateWidebandVisibility()
    {
        bool external = CmbAfrSource.SelectedIndex == 1;
        WbExternal.Visibility = external ? Visibility.Visible : Visibility.Collapsed;
        if (CmbWbController.SelectedItem is WidebandControllers.Preset p)
            TxtWbNotes.Text = p.Notes + (WidebandControllers.Create(p.Key) == null ? "  (Not decodable in this build yet.)" : "");
    }

    private void AfrSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_wbReady) return;
        Settings.Current.AfrSource = CmbAfrSource.SelectedIndex == 1 ? AfrSource.ExternalWideband : AfrSource.Ecu;
        Settings.Current.Save();
        UpdateWidebandVisibility();
    }

    private void WbController_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_wbReady) return;
        if (CmbWbController.SelectedItem is WidebandControllers.Preset p)
        {
            Settings.Current.WidebandController = p.Key;
            Settings.Current.Save();
        }
        UpdateWidebandVisibility();
    }

    private void WbPort_Opened(object sender, EventArgs e)
    {
        var sel = CmbWbPort.SelectedItem as string;
        CmbWbPort.Items.Clear();
        foreach (var p in Hardware.SerialWidebandReader.Ports()) CmbWbPort.Items.Add(p);
        if (sel != null && !CmbWbPort.Items.Contains(sel)) CmbWbPort.Items.Add(sel);
        CmbWbPort.SelectedItem = sel;
    }

    private void WbPort_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_wbReady) return;
        Settings.Current.WidebandComPort = CmbWbPort.SelectedItem as string;
        Settings.Current.Save();
    }

    private void WbBaud_Changed(object sender, RoutedEventArgs e)
    {
        if (!_wbReady) return;
        Settings.Current.WidebandBaud = int.TryParse(TxtWbBaud.Text, out var b) && b > 0 ? b : 0;
        Settings.Current.Save();
    }

    private async void WbTest_Click(object sender, RoutedEventArgs e)
    {
        if (_wbTest != null) { _wbTest.Dispose(); _wbTest = null; BtnWbTest.Content = "Test"; TxtWbReading.Text = "—"; return; }
        if (CmbWbController.SelectedItem is not WidebandControllers.Preset preset) return;
        if (CmbWbPort.SelectedItem is not string port) { TxtWbReading.Text = "Pick a COM port first."; return; }
        var parser = WidebandControllers.Create(preset.Key, Settings.Current.WidebandStoich);
        if (parser == null) { TxtWbReading.Text = $"{preset.Display}: decoder not available in this build yet."; return; }

        try
        {
            var reader = new Hardware.SerialWidebandReader(port, Settings.Current.WidebandBaud, parser);
            reader.ReadingReceived += r => Dispatcher.BeginInvoke(() =>
                TxtWbReading.Text = $"λ {r.Lambda:F3} · {r.Afr:F1} AFR");
            reader.Start();
            _wbTest = reader;
            BtnWbTest.Content = "Stop";
            TxtWbReading.Text = $"Listening on {port}…";
            await Task.Delay(6000);
            if (_wbTest == reader)
            {
                if (!reader.HasData) TxtWbReading.Text = $"No data on {port}. Check the port, baud and that serial output is on.";
                reader.Dispose(); _wbTest = null; BtnWbTest.Content = "Test";
            }
        }
        catch (Exception ex) { TxtWbReading.Text = ex.Message; _wbTest?.Dispose(); _wbTest = null; BtnWbTest.Content = "Test"; }
    }

    public void Bind(AppConnection conn)
    {
        _conn = conn;
        _conn.Changed += OnConnChanged;
        Unloaded += (_, _) => { _conn.Changed -= OnConnChanged; Stop(); };
        Sync();
    }

    /// <summary>The editor calls this when the dock is shown/hidden, so logging only runs while it's visible.</summary>
    public void SetActive(bool on)
    {
        _active = on;
        Sync();
    }

    private void OnConnChanged() => Sync();

    private void Sync()
    {
        bool shouldLog = _active && _conn?.IsConnected == true;
        if (shouldLog && _pollCts == null) _ = StartLoggingAsync();
        else if (!shouldLog && _pollCts != null) StopLogging();
        else if (!shouldLog) TxtStatus.Text = _conn?.IsConnected == true ? "Open the Live panel to log." : "Connect to the car (top bar) to log.";
    }

    private async Task StartLoggingAsync()
    {
        var session = _conn!.Session;
        var info = _conn.Info;
        if (session == null || info == null) return;
        TxtStatus.Text = "Starting…";
        try
        {
            // SUBUDS is keyed by the UDS ECU id (22 F182), read straight from the ECU — present even when the
            // SSM init reports no ROM id. A Cobb/flashed ID shift is handled by ForEcu's prefix + CAL ID match.
            var udsId = info.UdsEcuId ?? await SubUds.IdentifyWithRetryAsync(session.Ecu) ?? info.RomId;
            var subuds = udsId == "53494D3031"
                ? SubUdsDef.SimulatorParams()
                : SubUdsDef.ForEcu(SubUdsDef.LoadFromFolders(Settings.Current.DefinitionFolders), udsId, info.CalId);
            bool usingSubuds = subuds.Count > 0;
            var catalog = usingSubuds ? subuds : StandardParams.Available(info.SupportedPids, info.RomId, info.CalId);
            _catalog = catalog;
            LoggedParams = SelectForLogging(catalog);

            if (LoggedParams.Count == 0) { TxtStatus.Text = "Nothing to log on this ECU."; return; }

            TxtStatus.Text = usingSubuds
                ? $"{info.Vehicle.Name} · SUBUDS · {LoggedParams.Count} values"
                : $"{info.Vehicle.Name} · OBD/SSM · {LoggedParams.Count} values · ECU {udsId ?? "no id"}";

            if (!usingSubuds)
            {
                try
                {
                    // Why did SUBUDS not engage? Capture the decision AND walk the def-load the same way
                    // LoadFromFolders does, per folder (exists? SUBUDS file? parse count or exception), so a
                    // failure that only shows in this running process (not a cold start) is pinned down.
                    var hb = new System.Text.StringBuilder();
                    hb.AppendLine($"SUBUDS decision: udsId={udsId ?? "(null)"}  calId={info.CalId ?? "(null)"}  subudsParams={subuds.Count}  cwd={Environment.CurrentDirectory}");
                    var defFolders = Settings.Current.DefinitionFolders;
                    hb.AppendLine($"DefinitionFolders.Count={defFolders.Count}");
                    foreach (var f in defFolders)
                    {
                        hb.AppendLine($"  folder=\"{f}\" (len={f.Length})");
                        try { hb.AppendLine($"    Directory.Exists={Directory.Exists(f)}"); } catch (Exception e) { hb.AppendLine($"    Directory.Exists THREW {e.GetType().Name}: {e.Message}"); }
                        try { hb.AppendLine($"    GetFiles(*.xml)={Directory.GetFiles(f, "*.xml").Length}  File.Exists(DIT_Logger_SUBUDS.xml)={File.Exists(Path.Combine(f, "DIT_Logger_SUBUDS.xml"))}"); }
                        catch (Exception e) { hb.AppendLine($"    GetFiles THREW {e.GetType().Name}: {e.Message}"); }
                        string? file = null;
                        try { file = Directory.EnumerateFiles(f, "*SUBUDS*.xml", SearchOption.AllDirectories).FirstOrDefault(); hb.AppendLine($"    glob *SUBUDS*.xml={file ?? "(none)"}"); }
                        catch (Exception e) { hb.AppendLine($"    glob EnumerateFiles THREW {e.GetType().Name}: {e.Message}"); }
                        try { hb.AppendLine($"    FindSubUdsFile={SubUdsDef.FindSubUdsFile(f) ?? "(none)"}"); }
                        catch (Exception e) { hb.AppendLine($"    FindSubUdsFile THREW {e.GetType().Name}: {e.Message}"); }
                        if (file != null)
                        {
                            try { hb.AppendLine($"    ParseFile -> {SubUdsDef.ParseFile(file).Count} defs"); }
                            catch (Exception e) { hb.AppendLine($"    ParseFile THREW {e.GetType().FullName}: {e.Message}" + (e.InnerException is Exception ie ? $" | inner {ie.GetType().Name}: {ie.Message}" : "")); }
                        }
                    }
                    try { hb.AppendLine($"LoadFromFolders -> {SubUdsDef.LoadFromFolders(defFolders).Count} defs"); } catch (Exception e) { hb.AppendLine($"LoadFromFolders THREW {e.GetType().Name}: {e.Message}"); }
                    hb.AppendLine();
                    var header = hb.ToString();
                    var diag = await EcuDiag.ProbeIdsAsync(session.Ecu);
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "raytuned-ecuid.txt"), header + diag);
                    TxtStatus.Text += " · id trace saved";
                }
                catch { /* diagnostics are best-effort */ }
            }

            BuildGauges();
            StartRecorder(info);
            StartPolling(session, info);
        }
        catch (Exception ex) { TxtStatus.Text = $"Couldn't start logging: {ex.Message}"; }
    }

    /// <summary>
    /// What to actually log for this ECU: the user's hand-picked channels if they've chosen any (and at least one
    /// is available on this ECU), otherwise the automatic set. A saved pick that matches nothing here quietly
    /// falls back to automatic, so a selection made for a different car never leaves the log empty.
    /// </summary>
    private List<LogParam> SelectForLogging(IReadOnlyList<LogParam> catalog)
    {
        var ids = Settings.Current.LogChannelIds;
        if (ids.Count > 0 && StandardParams.Chosen(catalog, ids) is { Count: > 0 } chosen) return chosen;
        return PickForLogging(catalog);
    }

    /// <summary>"Choose channels to log…": pick exactly which of this ECU's channels get logged. Works while
    /// logging (the live catalog) and offline with a tune open (the catalog built from its calibration).</summary>
    private void Channels_Click(object sender, RoutedEventArgs e)
    {
        var catalog = _catalog.Count > 0 ? _catalog : BuildOfflineCatalog();
        if (catalog.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this),
                "RayTuned doesn't have a channel list to choose from yet. Open a tune for your car (or connect the car), then try again.",
                "Choose channels to log", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Pre-tick what's logged now: the live set if logging, else a saved custom pick, else the automatic set.
        var current = LoggedParams.Count > 0 ? LoggedParams.Select(p => p.Id)
            : Settings.Current.LogChannelIds.Count > 0 ? Settings.Current.LogChannelIds
            : SelectForLogging(catalog).Select(p => p.Id);

        var dlg = new ChannelPickerWindow(catalog, current, Settings.Current.LogChannelIds.Count > 0)
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;

        Settings.Current.LogChannelIds = dlg.UseAutomatic ? new List<string>() : dlg.ChosenIds;
        Settings.Current.Save();
        // Re-pick the logged set with the new choice: if we're logging, stop and let Sync restart it.
        if (_pollCts != null) { StopLogging(); Sync(); }
        else if (_catalog.Count > 0) { LoggedParams = SelectForLogging(_catalog); BuildGauges(); }
    }

    /// <summary>The channels this ECU can log, worked out from the open tune's calibration (no connection needed):
    /// the SUBUDS set for that cal id, or the standard OBD/SSM catalog if there's no SUBUDS match.</summary>
    private IReadOnlyList<LogParam> BuildOfflineCatalog()
    {
        if (string.IsNullOrEmpty(_offlineCalId)) return Array.Empty<LogParam>();
        try
        {
            var subuds = SubUdsDef.ForEcu(SubUdsDef.LoadFromFolders(Settings.Current.DefinitionFolders), null, _offlineCalId);
            if (subuds.Count > 0) return subuds;
        }
        catch { /* fall back to the standard catalog */ }
        return StandardParams.All.ToList();
    }

    /// <summary>The automatic logging set when the user hasn't hand-picked channels: the gauges + cell-tracking
    /// inputs (rpm/map/throttle/maf), AFR and the knock channels, plus the temperatures and everything the
    /// catalog marks on-by-default. Use "Choose channels to log…" to log a leaner or different set.</summary>
    private static List<LogParam> PickForLogging(IReadOnlyList<LogParam> available)
    {
        var want = new List<LogParam>();
        void Add(LogParam? p) { if (p != null && !want.Contains(p)) want.Add(p); }
        LogParam? Role(string r) => CellTracking.RoleParam(r, available) ?? KnockMonitor.PickParam(r, available);

        foreach (var role in new[] { "rpm", "map", "throttle", "maf", "afr", "dam", "fbkc", "flkc", "coolant", "iat" }) Add(Role(role));
        foreach (var p in available.Where(p => p.DefaultOn)) Add(p);
        return want.Count > 0 ? want : available.Take(10).ToList();
    }

    private void BuildGauges()
    {
        Gauges.Children.Clear();
        _valueBlocks.Clear();
        foreach (var p in LoggedParams)
        {
            var value = new TextBlock { Text = "—", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Text"), TextAlignment = TextAlignment.Right };
            _valueBlocks[p.Id] = value;
            var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
            var name = new TextBlock { Text = p.Name, Foreground = (Brush)FindResource("Muted"), FontSize = 11, VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis };
            DockPanel.SetDock(value, Dock.Right);
            var unit = new TextBlock { Text = " " + p.Unit, Foreground = (Brush)FindResource("Muted"), FontSize = 10, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1) };
            DockPanel.SetDock(unit, Dock.Right);
            row.Children.Add(value);
            row.Children.Add(unit);
            row.Children.Add(name);
            Gauges.Children.Add(row);
        }
    }

    private static string AppVersion =>
        typeof(LiveDock).Assembly.GetName().Version?.ToString() ?? "0.1.0";

    /// <summary>Begin writing this logging run to a RomRaider-style CSV (+ .meta.json) in the RayTuned logs folder,
    /// and, when the external wideband is the chosen AFR source, start its serial reader and add a Wideband column
    /// so the gauge, the saved log and the auto-tuner all see the same value.</summary>
    private void StartRecorder(EcuInfo info)
    {
        _writer = null; _wbColumn = null;
        var columns = new List<LogParam>(LoggedParams);

        if (Settings.Current.AfrSource == AfrSource.ExternalWideband && TryStartWideband() is { } col)
            columns.Add(_wbColumn = col);

        try { _writer = new DataLogger(DataLogger.DefaultDir).Start(columns, info, AppVersion); }
        catch (Exception ex) { TxtStatus.Text += $" · couldn't start the log file: {ex.Message}"; }
    }

    /// <summary>Open the external wideband on its serial port and return the Wideband column to log, or null if it
    /// isn't configured / can't be decoded (then logging just carries on with the ECU's own AFR).</summary>
    private LogParam? TryStartWideband()
    {
        var preset = WidebandControllers.Find(Settings.Current.WidebandController);
        var port = Settings.Current.WidebandComPort;
        if (preset == null || string.IsNullOrEmpty(port)) return null;
        var parser = WidebandControllers.Create(preset.Key, Settings.Current.WidebandStoich);
        if (parser == null) { TxtStatus.Text += $" · {preset.Display} isn't decodable yet; logging ECU AFR"; return null; }
        try
        {
            _wbReader = new Hardware.SerialWidebandReader(port, Settings.Current.WidebandBaud, parser);
            _wbReader.Start();
            return new LogParam("wbafr", "Wideband AFR", "AFR", new ParamSource.External(preset.Display), 2, "Fueling", true);
        }
        catch (Exception ex)
        {
            TxtStatus.Text += $" · wideband on {port}: {ex.Message}";
            _wbReader?.Dispose(); _wbReader = null;
            return null;
        }
    }

    private void StartPolling(EcuSession session, EcuInfo info)
    {
        _pollCts?.Cancel();
        var engine = new LogEngine(session.Ecu, info, LoggedParams);
        if (!engine.HasAnything) return;
        var cts = new CancellationTokenSource();
        _pollCts = cts;
        int runId = ++_runId;
        _ = Task.Run(async () =>
        {
            try { await engine.RunAsync(s => OnSample(runId, engine, s), minPeriodMs: 20, ct: cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _ = Dispatcher.BeginInvoke(() => TxtStatus.Text = $"Logging stopped: {ex.Message}"); }
        });
    }

    private void OnSample(int runId, LogEngine engine, LogSample sample)
    {
        if (runId != _runId) return;

        // Record to disk on the polling thread (LogWriter is thread-safe), before marshaling UI work. When an
        // external wideband is logging, fold its latest reading into the sample as the Wideband column so the
        // saved CSV — and the Sample event the editor overlays from — carry it too.
        if (_writer is { } writer)
        {
            if (_wbColumn is { } wb && _wbReader is { Latest.Valid: true } rdr)
                sample = sample with { Values = new Dictionary<string, double>(sample.Values) { [wb.Id] = rdr.Latest.Afr } };
            writer.Write(sample);
        }

        _ = Dispatcher.BeginInvoke(() =>
        {
            if (runId != _runId) return;
            // Gauge text at ~30 fps at most: the fast stream can deliver rows faster than anyone can read them,
            // and redrawing every one would only load the UI thread. Every row still reaches the log and overlays.
            if ((DateTime.UtcNow - _lastGauges).TotalMilliseconds >= 33)
            {
                _lastGauges = DateTime.UtcNow;
                foreach (var (id, block) in _valueBlocks)
                {
                    var p = LoggedParams.FirstOrDefault(x => x.Id == id);
                    block.Text = p != null && sample.Values.TryGetValue(id, out var v) ? p.Format(v) : "—";
                }
            }
            if ((DateTime.UtcNow - _lastUi).TotalMilliseconds > 250)
            {
                _lastUi = DateTime.UtcNow;
                TxtSpeed.Text = SpeedText(engine);
                _conn?.ReportRate(engine.RecentHz, engine.LastReadMs);
            }
            Sample?.Invoke(sample);
        });
    }

    private DateTime _lastGauges = DateTime.MinValue;

    /// <summary>"25.0 Hz · fast 100 Hz stream (0x2A 5 slots …)", or the plain rate — with why, if fast logging gave up.</summary>
    private static string SpeedText(LogEngine engine)
    {
        if (engine.FastActive)
            return $"{engine.RecentHz:F1} Hz · fast stream {engine.StreamHz:F0} Hz · {engine.FastNote}";
        var basic = $"{engine.RecentHz:F1} Hz · {engine.LastReadMs:F0} ms/read";
        return engine.FastFallbackReason is { } why ? $"{basic} · standard logging ({why})" : basic;
    }

    private void StopLogging()
    {
        Stop();
        _valueBlocks.Clear();
        Gauges.Children.Clear();
        TxtSpeed.Text = "";
        _conn?.ReportRate(null);
    }

    private void Stop()
    {
        _pollCts?.Cancel();
        _pollCts = null;
        _runId++;
        try { _writer?.Close(); } catch { /* flush best-effort */ }
        _writer = null; _wbColumn = null;
        _wbReader?.Dispose(); _wbReader = null;
    }
}