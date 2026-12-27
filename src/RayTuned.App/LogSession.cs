using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Threading;
using RayTuned.App.Hardware;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// The app's one stream of live data. It starts when the car connects, feeds every screen (gauges, table trace,
/// auto-tune) from one buffer, and writes a log file while recording. Anything else that needs the ECU to itself
/// (codes, backup, flash) calls <see cref="PauseAsync"/> first.
/// </summary>
public sealed class LogSession
{
    private readonly AppConnection _conn;
    private readonly ConcurrentQueue<LogSample> _queue = new();
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private LogEngine? _engine;
    private LogWriter? _writer;
    private SerialWidebandReader? _wideband;
    private LogParam? _widebandColumn;
    private EcuSession? _forSession;
    private long _t0, _lastSample;
    private double _recordFromMs = -1;
    private int _pauses;
    private bool _starting;
    private string? _recordError;

    /// <summary>Everything this ECU can log.</summary>
    public IReadOnlyList<LogParam> Catalog { get; private set; } = Array.Empty<LogParam>();
    /// <summary>What's being read now.</summary>
    public IReadOnlyList<LogParam> Params { get; private set; } = Array.Empty<LogParam>();
    public LiveBuffer? Buffer { get; private set; }
    /// <summary>How the car was found in the logger definitions.</summary>
    public EcuMatch Match { get; private set; }
    public bool UsesSubUds => Match.Found;

    public bool Running => _cts != null;
    public bool Recording => _writer != null;
    public string? Error { get => _error; private set { if (value != null && value != _error) Journal.Add("Logging: " + value); _error = value; } }
    private string? _error;
    public string? RecordingPath { get; private set; }
    public string? LastPath { get; private set; }
    public int RecordedSamples => _writer?.Samples ?? 0;
    public TimeSpan RecordedFor => _recordStarted is { } s ? s.Elapsed : TimeSpan.Zero;
    private Stopwatch? _recordStarted;

    /// <summary>The speed for the bar at the bottom: new readings from the car, never repeats or log rows. Empty until it's known.</summary>
    public string SpeedText => _engine is not { } e ? "" : e.NewHz is { } hz ? $"{hz:0} new readings/s" : e.Steady ? "values not changing" : "";

    /// <summary>What <see cref="SpeedText"/> counts, and the other speeds it could be mistaken for.</summary>
    public string SpeedTip
    {
        get
        {
            if (_engine is not { } e || e.MessageHz <= 0) return "";
            var s = new List<string> { e.NewHz is { } hz ? $"New readings from the car: {hz:0} a second, over the last 3 seconds. Repeats aren't counted."
                : "Readings are arriving, but the values in them aren't changing, so RayTuned can't tell new ones from repeats. Start the engine to see the speed." };
            if (e.FastActive)
            {
                s.Add($"{e.FastChannels} fast channels: sent {e.MessageHz:0} times a second. The ECU repeats each reading until it has a new one.");
                if (e.OthersHz > 0) s.Add($"The other channels: read {e.OthersHz:0} times a second.");
            }
            else s.Add($"All channels: read {e.MessageHz:0} times a second.");
            s.Add($"Rows for the log: {e.RowHz:0} per second. A row is written when any value changes.");
            return string.Join("\n", s);
        }
    }

    /// <summary>True when polling runs but nothing has arrived for a few seconds.</summary>
    public bool Stalled => Running && NowMs() - Interlocked.Read(ref _lastSample) > 3000;

    /// <summary>Started, stopped, recording on or off (UI thread).</summary>
    public event Action? Changed;
    /// <summary>New rows are in <see cref="Buffer"/> (UI thread, up to 25 times a second).</summary>
    public event Action? Tick;
    /// <summary>A recording finished and was saved (its path).</summary>
    public event Action<string>? Saved;

    public LogSession(AppConnection conn)
    {
        _conn = conn;
        conn.Changed += OnConnection;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
        _timer.Tick += (_, _) => Drain();
    }

    private static long NowMs() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    private void OnConnection()
    {
        if (_conn.IsConnected && !ReferenceEquals(_conn.Session, _forSession)) { _forSession = _conn.Session; Buffer = null; _ = StartAsync(); }
        else if (!_conn.IsConnected && _forSession != null) { _forSession = null; StopRecording(); _ = StopAsync(); Catalog = Params = Array.Empty<LogParam>(); }
    }

    /// <summary>The channels a calibration can log, worked out without a car.</summary>
    public static List<LogParam> CatalogFor(string? udsId, string? calId, IReadOnlySet<int>? pids, string? romId, out EcuMatch match)
    {
        bool simulated = udsId == SubUdsDef.SimulatorEcuId;
        var defs = simulated ? new() : SubUdsDef.LoadFromFolders(LoggerFolders());
        match = simulated ? new(EcuMatchKind.Exact, udsId) : EcuMatch.Find(defs, udsId, calId);
        var found = simulated ? SubUdsDef.SimulatorDriveParams(Channels.DamWord(calId)) : SubUdsDef.For(defs, match);
        if (simulated && CalFamily.For(calId)?.Layout.Method is EcuMethod.DensoKernel or EcuMethod.DensoUpload)
            found.RemoveAll(p => p.Name.Contains("Boost") || p.Name.Contains("Wastegate") || p.Name == "Manifold Relative Pressure"); // the Denso cars have no turbo
        if (found.Count > 0) return found;
        return pids == null ? new() : StandardParams.Available(pids, romId, calId);
    }

    /// <summary>RayTuned's own updated logger files first, then the user's definition folders.</summary>
    private static IEnumerable<string> LoggerFolders() => new[] { AppPaths.SubUds }.Concat(Settings.Current.DefinitionFolders);

    /// <summary>The set used until the user picks one.</summary>
    public static List<LogParam> Automatic(IReadOnlyList<LogParam> catalog) => DefaultChannels.Pick(catalog);

    public static List<LogParam> Selected(IReadOnlyList<LogParam> catalog)
    {
        // A pick made for another car that matches nothing here falls back to the automatic set.
        var ids = Settings.Current.LogChannelIds;
        // One made before the tune had flex fuel can't have the ethanol in it. Without that, nobody would hear that the sensor was lost.
        if (ids.Count > 0 && !Settings.Current.NoEthanol && !catalog.Any(p => EthanolChannels.Is(p) && ids.Contains(p.Id)))
            ids = ids.Append(EthanolChannels.ContentId).Append(EthanolChannels.StatusId).ToList();
        return ids.Count > 0 && StandardParams.Chosen(catalog, ids) is { Count: > 0 } chosen ? chosen : Automatic(catalog);
    }

    private async Task StartAsync()
    {
        if (Running || _starting || _pauses > 0 || _conn.Session is not { } session || _conn.Info is not { } info) return;
        _starting = true;
        Error = null;
        Changed?.Invoke();
        try
        {
            if (Catalog.Count == 0)
            {
                var udsId = info.UdsEcuId ?? await SubUds.IdentifyWithRetryAsync(session.Ecu) ?? info.RomId;
                EcuMatch match = default;
                var found = await Task.Run(() => CatalogFor(udsId, info.CalId, info.SupportedPids, info.RomId, out match));
                // A write ends the connection, so this is asked again after every one.
                if (match.Found && MapSwitching.For(info.CalId) is { CanHaveFlex: true } maps && await EthanolChannels.AreInAsync(session.Ecu, maps)) { found.AddRange(EthanolChannels.For(maps)); Journal.Add("The tune in the car has flex fuel"); }
                Catalog = found;
                Match = match;
                Journal.Add($"{Catalog.Count} channels to log, from {(match.Found ? "the ECU's own values" : "standard OBD-II")}. Logger definitions: {match.Kind}, ECU ID {udsId ?? "none"}{(match.Found && match.EcuId != udsId ? $", read as {match.EcuId}" : "")}");
            }
            if (_pauses > 0 || !ReferenceEquals(session, _conn.Session)) return; // something else took the ECU meanwhile
            var chosen = Selected(Catalog);
            var engine = new LogEngine(session.Ecu, info, chosen);
            if (chosen.Count == 0 || !engine.HasAnything) { Error = "This ECU has no channels RayTuned can log."; return; }

            StartWideband();
            var columns = _widebandColumn == null ? chosen : chosen.Append(_widebandColumn).ToList();
            if (Buffer == null || !columns.Select(c => c.Id).SequenceEqual(Params.Select(c => c.Id))) { Buffer = new LiveBuffer(columns); _t0 = NowMs(); }
            Params = columns;
            _engine = engine;
            Interlocked.Exchange(ref _lastSample, NowMs());
            var cts = _cts = new CancellationTokenSource();
            long t0 = _t0;
            _task = Task.Run(async () =>
            {
                try { await engine.RunAsync(OnSample, minPeriodMs: 20, startMs: t0, ct: cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception e) { _ = App.Current.Dispatcher.BeginInvoke(() => { if (_cts == cts) { Error = e.Message; StopRecording(); _ = StopAsync(); } }); }
            });
            _timer.Start();
        }
        catch (Exception e) { Error = e.Message; }
        finally { _starting = false; Changed?.Invoke(); }
    }

    private async Task StopAsync()
    {
        var cts = _cts;
        _cts = null;
        cts?.Cancel();
        // Wait for the last request to finish, so whoever asked for the ECU doesn't talk over it.
        try { await Task.WhenAny(_task, Task.Delay(4000)); } catch { }
        _timer.Stop();
        Drain();
        _wideband?.Dispose();
        _wideband = null;
        _widebandColumn = null;
        _engine = null;
        Changed?.Invoke();
    }

    /// <summary>What has the ECU to itself now, e.g. "reading a backup", or null.</summary>
    public string? BusyWith { get; private set; }

    /// <summary>Stops live reading until the result is disposed, so another job can have the ECU to itself.
    /// Two jobs would talk over each other, so a second one is refused.</summary>
    public async Task<IDisposable> PauseAsync(string what)
    {
        if (BusyWith != null) throw new InvalidOperationException($"RayTuned is busy {BusyWith}. Wait for that to finish or stop it first.");
        BusyWith = what;
        _pauses++;
        while (_starting) await Task.Delay(20);
        if (Running) await StopAsync();
        return new Resume(this);
    }

    private sealed class Resume(LogSession owner) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            owner.BusyWith = null;
            if (--owner._pauses == 0 && owner._conn.IsConnected) _ = owner.StartAsync();
        }
    }

    /// <summary>Apply a new channel choice: finishes any recording (its columns can't change) and restarts.</summary>
    public async Task RestartAsync()
    {
        if (!Running) return;
        StopRecording();
        if (BusyWith != null) return;   // the new choice is used when that job hands the ECU back
        using (await PauseAsync("changing channels")) { }
    }

    private void OnSample(LogSample s)
    {
        Interlocked.Exchange(ref _lastSample, NowMs());
        // No fresh reading leaves the cell empty; the log must never show an old one as if it were live.
        if (_widebandColumn is { } wb && _wideband?.Latest is { Valid: true } r)
            s = s with { Values = new Dictionary<string, double>(s.Values) { [wb.Id] = r.Afr } };
        if (_writer is { } w)
        {
            if (_recordFromMs < 0) _recordFromMs = s.TimeMs;
            try { w.Write(s with { TimeMs = s.TimeMs - _recordFromMs }); }
            catch (Exception e)
            {
                // Disk full or the drive was pulled: say so instead of pretending to record.
                _recordError ??= e.Message;
            }
        }
        _queue.Enqueue(s);
    }

    private void Drain()
    {
        bool any = false;
        while (_queue.TryDequeue(out var s)) { Buffer?.Add(s); any = true; }
        if (_recordError is { } err) { _recordError = null; StopRecording(); Error = $"Recording stopped: {err}"; Changed?.Invoke(); }
        if (any) Tick?.Invoke();
    }

    public void ToggleRecording() { if (Recording) StopRecording(); else StartRecording(); }

    public void StartRecording()
    {
        if (Recording || !Running) return;
        try
        {
            _recordFromMs = -1;
            _marksByHand = 0;
            _writer = new DataLogger(DataLogger.DefaultDir).Start(Params, _conn.Info, App.Version);
            RecordingPath = _writer.CsvPath;
            _recordStarted = Stopwatch.StartNew();
            Error = null;
        }
        catch (Exception e) { Error = $"Couldn't start the log file: {e.Message}"; }
        Changed?.Invoke();
    }

    public int Markers => _writer?.Markers ?? 0;

    /// <summary>Marks this moment in the log being recorded. False if none is.</summary>
    public bool Mark(string text, bool alarm = false)
    {
        if (_writer?.Mark(text, alarm) != true) return false;
        if (!alarm) Changed?.Invoke();
        return true;
    }

    /// <summary>A marker by hand, numbered so it can be found again.</summary>
    public void MarkNow() { if (Recording) Mark($"Marker {++_marksByHand}"); }
    private int _marksByHand;

    public void StopRecording()
    {
        if (_writer is not { } w) return;
        _writer = null;
        _recordStarted = null;
        try { w.Close(); } catch (Exception e) { Error = $"The log may be incomplete: {e.Message}"; }
        var path = RecordingPath;
        RecordingPath = null;
        if (!w.Discarded) LastPath = path;
        Changed?.Invoke();
        if (!w.Discarded && path != null) Saved?.Invoke(path);
    }

    private void StartWideband()
    {
        var s = Settings.Current;
        if (s.AfrSource != AfrSource.ExternalWideband || s.WidebandComPort is not { Length: > 0 } port) return;
        var preset = WidebandControllers.Find(s.WidebandController);
        if (preset == null || WidebandControllers.Create(preset.Key, s.WidebandStoich) is not { } parser) return;
        try
        {
            _wideband = new SerialWidebandReader(port, s.WidebandBaud, parser);
            _wideband.Start();
            _widebandColumn = new LogParam("wbafr", "Wideband AFR", "AFR", new ParamSource.External(preset.Display), 2, "Fueling", true);
        }
        catch (Exception e)
        {
            Error = $"Wideband on {port}: {e.Message} Using the ECU's own sensor.";
            _wideband?.Dispose();
            _wideband = null;
            _widebandColumn = null;
        }
    }
}
