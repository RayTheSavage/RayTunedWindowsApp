using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// The live knock / DAM safety monitor. It reflects the app's single <see cref="AppConnection"/>: when the car
/// is connected it logs the knock channels (DAM, Feedback Knock Correction, Fine Knock Learning) over SUBUDS
/// where available, else OBD/SSM, and feeds them to <see cref="KnockMonitor"/> — which classifies the state,
/// tracks the session's worst values and logs each knock event. Read-only; it never writes to the ECU.
/// </summary>
public partial class KnockView : UserControl
{
    private readonly MainWindow _main;
    private AppConnection? _conn;
    private CancellationTokenSource? _pollCts;
    private int _runId;
    private DateTime _lastUi = DateTime.MinValue;

    private KnockMonitor _monitor = new();
    private int _shownEvents;
    private LogParam? _rpmP, _loadP, _mafP, _damP, _fbkcP, _flkcP;
    private bool _haveCorrections;

    public KnockView(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        _conn = main.Connection;
        _conn.Changed += OnConnChanged;
        Unloaded += (_, _) => { if (_conn != null) _conn.Changed -= OnConnChanged; Stop(); };
        Sync();
    }

    private void OnConnChanged() => Sync();

    private void Sync()
    {
        bool connected = _conn?.IsConnected == true;
        if (connected && _pollCts == null) _ = StartAsync();
        else if (!connected && _pollCts != null) StopMonitoring();
        else if (!connected) { TxtStatus.Text = "Connect to the car from the top bar to start the knock monitor."; SetBanner(KnockLevel.Good, "Not connected", ""); }
    }

    private async Task StartAsync()
    {
        var session = _conn!.Session;
        var info = _conn.Info;
        if (session == null || info == null) return;
        TxtStatus.Text = "Starting…";
        try
        {
            var udsId = info.UdsEcuId ?? await SubUds.IdentifyWithRetryAsync(session.Ecu) ?? info.RomId;
            var subuds = udsId == "53494D3031"
                ? SubUdsDef.SimulatorParams()
                : SubUdsDef.ForEcu(SubUdsDef.LoadFromFolders(Settings.Current.DefinitionFolders), udsId);
            bool usingSubuds = subuds.Count > 0;
            var catalog = usingSubuds ? subuds : StandardParams.Available(info.SupportedPids, info.RomId, info.CalId);

            _rpmP = CellTracking.RoleParam("rpm", catalog);
            _loadP = CellTracking.RoleParam("load", catalog);
            _mafP = CellTracking.RoleParam("maf", catalog);
            _damP = KnockMonitor.PickParam("dam", catalog);
            _fbkcP = KnockMonitor.PickParam("fbkc", catalog);
            _flkcP = KnockMonitor.PickParam("flkc", catalog);
            _haveCorrections = _fbkcP != null || _flkcP != null;

            var want = new[] { _rpmP, _loadP, _mafP, _damP, _fbkcP, _flkcP }
                .Where(p => p != null).Select(p => p!).Distinct().ToList();
            var logged = StandardParams.WithInputs(want);
            if (logged.Count == 0 || (_damP == null && !_haveCorrections))
            {
                TxtStatus.Text = usingSubuds
                    ? "This ECU's SUBUDS definition has no DAM or knock-correction channels to watch."
                    : "No knock channels on this connection. SUBUDS (the logging definition) exposes DAM, Feedback Knock Correction and Fine Knock Learning — get SUBUDS working to watch them.";
                SetBanner(KnockLevel.Good, "No knock data", "");
                return;
            }

            _monitor = new KnockMonitor();
            _shownEvents = 0;
            string src = usingSubuds ? "SUBUDS" : "OBD/SSM";
            string missing = _haveCorrections ? "" : "  ·  FBKC/FLKC not on this connection — DAM only";
            TxtStatus.Text = $"{info.Vehicle.Name} · {src} · watching {(_damP != null ? "DAM " : "")}{(_fbkcP != null ? "FBKC " : "")}{(_flkcP != null ? "FLKC" : "")}{missing}";
            SetBanner(KnockLevel.Good, "Good", "No timing being pulled.");

            StartPolling(session, info, logged);
        }
        catch (Exception ex) { TxtStatus.Text = $"Couldn't start the monitor: {ex.Message}"; }
    }

    private void StartPolling(EcuSession session, EcuInfo info, IReadOnlyList<LogParam> logged)
    {
        _pollCts?.Cancel();
        var engine = new LogEngine(session.Ecu, info, logged);
        if (!engine.HasAnything) return;
        var cts = new CancellationTokenSource();
        _pollCts = cts;
        int runId = ++_runId;
        _ = Task.Run(async () =>
        {
            try { await engine.RunAsync(s => OnSample(runId, engine, s), minPeriodMs: 20, ct: cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _ = Dispatcher.BeginInvoke(() => TxtStatus.Text = $"Monitor stopped: {ex.Message}"); }
        });
    }

    private void OnSample(int runId, LogEngine engine, LogSample sample)
    {
        if (runId != _runId) return;
        double? Get(LogParam? p) => p != null && sample.Values.TryGetValue(p.Id, out var v) ? v : null;

        double? rpm = Get(_rpmP);
        double? load = Get(_loadP) ?? (Get(_mafP) is double maf && rpm is double r && r > 200 ? maf * 60.0 / r : null);
        var level = _monitor.Push(new KnockReading(sample.TimeMs / 1000.0, rpm, load, Get(_damP), Get(_fbkcP), Get(_flkcP)));

        _ = Dispatcher.BeginInvoke(() =>
        {
            if (runId != _runId) return;

            // A new knock event: refresh the list and (optionally) sound the alert immediately.
            if (_monitor.EventCount > _shownEvents)
            {
                _shownEvents = _monitor.EventCount;
                RefreshEvents();
                if (ChkSound.IsChecked == true)
                    try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
            }

            if ((DateTime.UtcNow - _lastUi).TotalMilliseconds < 120) return; // throttle the readouts
            _lastUi = DateTime.UtcNow;

            TxtDam.Text = _monitor.LatestDam is double d ? d.ToString("F2") : "—";
            TxtDamMin.Text = _monitor.MinDam is double md ? $"session min {md:F2}" : "session min —";
            TxtFbkc.Text = _monitor.LatestFbkc is double fb ? $"{fb:+0.0;-0.0;0.0}°" : "—";
            TxtFbkcWorst.Text = _monitor.WorstFbkc is double wf ? $"worst {wf:+0.0;-0.0;0.0}°" : "worst —";
            TxtFlkc.Text = _monitor.LatestFlkc is double fl ? $"{fl:+0.0;-0.0;0.0}°" : "—";
            TxtFlkcWorst.Text = _monitor.WorstFlkc is double wl ? $"worst {wl:+0.0;-0.0;0.0}°" : "worst —";
            ColorTiles();

            TxtBannerRpm.Text = $"{rpm ?? 0:F0} rpm · {engine.RecentHz:F0} Hz";
            _conn?.ReportRate(engine.RecentHz, engine.LastReadMs);
            SetBanner(level, level switch
            {
                KnockLevel.Knock => "Knock",
                KnockLevel.Caution => "Caution",
                _ => "Good",
            }, level switch
            {
                KnockLevel.Knock => $"Timing pulled past −2.5°. {_monitor.EventCount} event{(_monitor.EventCount == 1 ? "" : "s")} this session.",
                KnockLevel.Caution => "Some correction or DAM below full — keep an eye on it.",
                _ => "No timing being pulled.",
            });
        });
    }

    private void SetBanner(KnockLevel level, string title, string sub)
    {
        TxtBanner.Text = sub.Length > 0 ? $"{title}  —  {sub}" : title;
        var (bg, line) = level switch
        {
            KnockLevel.Knock => ("BadSoft", "Bad"),
            KnockLevel.Caution => ("WarnSoft", "Warn"),
            _ => ("OkSoft", "Ok"),
        };
        Banner.Background = (Brush)FindResource(bg);
        Banner.BorderBrush = (Brush)FindResource(line);
        TxtBanner.Foreground = (Brush)FindResource(line);
    }

    private void ColorTiles()
    {
        var t = _monitor.Thresholds;
        Brush For(double? v, bool isDam)
        {
            if (v is not double d) return (Brush)FindResource("Text");
            if (isDam) return d < t.DamFull ? (Brush)FindResource("Warn") : (Brush)FindResource("Ok");
            if (d <= t.KnockCorrection) return (Brush)FindResource("Bad");
            if (d <= t.CautionCorrection) return (Brush)FindResource("Warn");
            return (Brush)FindResource("Ok");
        }
        TxtDam.Foreground = For(_monitor.LatestDam, true);
        TxtFbkc.Foreground = For(_monitor.LatestFbkc, false);
        TxtFlkc.Foreground = For(_monitor.LatestFlkc, false);
    }

    private sealed record EventRow(string Time, string Rpm, string Load, string Channel, string Degrees);

    private void RefreshEvents()
    {
        var rows = _monitor.Events
            .OrderByDescending(e => e.TimeS)
            .Select(e => new EventRow($"{e.TimeS:F1}s", $"{e.Rpm:F0}", $"{e.Load:F2}", e.Channel, $"{e.Degrees:+0.0;-0.0;0.0}°"))
            .ToList();
        EventGrid.ItemsSource = rows;
        EventGrid.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtEventsEmpty.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        TxtEventsHeader.Text = rows.Count > 0 ? $"Knock events ({rows.Count})" : "Knock events";
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _monitor = new KnockMonitor();
        _shownEvents = 0;
        RefreshEvents();
        TxtDam.Text = TxtFbkc.Text = TxtFlkc.Text = "—";
        TxtDamMin.Text = "session min —";
        TxtFbkcWorst.Text = TxtFlkcWorst.Text = "worst —";
        ColorTiles();
    }

    private void StopMonitoring()
    {
        Stop();
        TxtStatus.Text = "Disconnected.";
        SetBanner(KnockLevel.Good, "Not connected", "");
    }

    private void Stop()
    {
        _pollCts?.Cancel();
        _pollCts = null;
        _runId++;
        _conn?.ReportRate(null);
    }
}
