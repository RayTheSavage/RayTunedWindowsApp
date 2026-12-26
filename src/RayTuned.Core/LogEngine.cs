namespace RayTuned.Core;

/// <summary>One moment of logged data: a timestamp and a value per parameter that answered this cycle.</summary>
public sealed record LogSample(double TimeMs, IReadOnlyDictionary<string, double> Values);

/// <summary>
/// Polls the ECU for a chosen set of parameters, over and over, turning each round of raw bytes into a
/// <see cref="LogSample"/>. Read-only: it only ever asks the ECU for values (OBD-II mode 01 and SSM address
/// reads), never writes. OBD PIDs go out up to 6 per request; SSM addresses go out in one 0xA8 request;
/// derived values are computed last from the ones they depend on.
/// </summary>
public sealed class LogEngine
{
    /// <summary>SSM reads one byte per address; this caps how many go in a single 0xA8 request.</summary>
    private const int SsmBatchMax = 60;

    private readonly EcuClient _ecu;

    /// <summary>The parameters logged each cycle (chosen plus their derived inputs), in output order.</summary>
    public IReadOnlyList<LogParam> Parameters { get; }

    private readonly List<int[]> _obdBatches = new();
    private readonly List<LogParam> _derived = new();

    // SSM: one flat address list per request batch, and where each param's bytes sit within it.
    private readonly List<int[]> _ssmBatches = new();
    private readonly List<(LogParam Param, int Batch, int Offset, int Bytes)> _ssmSlots = new();

    // SUBUDS (UDS RAM-by-address) and mode-22 DID reads: stateful readers reused across samples.
    private readonly List<(LogParam Param, SubUds.Need Need)> _subUds = new();
    private readonly SubUdsReader? _subUdsReader;
    private bool _subUdsFailed;
    private readonly List<(LogParam Param, int Did, int Len)> _dids = new();
    private readonly Mode22Reader? _mode22Reader;

    public int SampleCount { get; private set; }

    /// <summary>How long the last full read took, in ms — the adapter + bus round-trip for one sample.</summary>
    public double LastReadMs { get; private set; }

    // Four different speeds. Only the first is how fast new data comes from the car, and it's the one to show.
    private readonly RateMeter _new = new(), _messages = new(), _others = new(), _rows = new();

    /// <summary>
    /// The true speed: how many times a second the ECU had <b>new</b> values for the main channels. The WRX sends its fast
    /// channels 100 times a second but only works out new values about every 40 ms, so three messages in four repeat the one
    /// before (measured on a 2020 WRX: 100 a second sent, 25.0 new). Repeats, log rows and the slower channels aren't counted.
    /// Null while too little changes to tell, as with the engine off: a repeat and a new reading of the same value look alike.
    /// </summary>
    public double? NewHz
    {
        get
        {
            double fresh = _new.PerSecond(NowMs()), all = MessageHz;
            return fresh >= 10 || (all > 0 && fresh >= all * 0.6) ? fresh : null;
        }
    }

    /// <summary>Readings are arriving, but too few of the values in them change to measure <see cref="NewHz"/>.</summary>
    public bool Steady => _new.Settled(NowMs()) && NewHz == null && MessageHz > 0;

    /// <summary>How many times a second the main channels arrive, repeats included: fast-stream sweeps, or complete polls.</summary>
    public double MessageHz => _messages.PerSecond(NowMs());

    /// <summary>On the fast stream, how many times a second the channels outside it are read. Otherwise 0: they're all read together.</summary>
    public double OthersHz => _others.PerSecond(NowMs());

    /// <summary>Rows handed to the log per second. A row is written when any value changes, so this isn't the cable's speed.</summary>
    public double RowHz => _rows.PerSecond(NowMs());

    /// <summary>On the fast stream, how many of the channels are in it.</summary>
    public int FastChannels { get; private set; }

    // ---- hybrid fast path (UDS 0x2A periodic + 0x22 overflow), 2015–2021 WRX ----

    /// <summary>Background refresh period for everything that isn't in a 100 Hz slot (0x22 overflow, OBD, SSM).</summary>
    public const int SlowPeriodMs = 50;
    /// <summary>With nothing changing (engine off), still write a row this often so the log never looks dead.</summary>
    public const int HeartbeatMs = 500;
    /// <summary>After an interruption, log the plain way this long before trying the fast stream again.</summary>
    public const int FastRetryCooldownMs = 3000;

    private readonly EngineProfile? _fastProfile;
    private bool _fastBlocked;

    /// <summary>True while the 0x2A stream is running.</summary>
    public bool FastActive { get; private set; }
    /// <summary>What the fast stream is carrying, e.g. "0x2A 5 slots (9 values) + 14 at 20 Hz".</summary>
    public string? FastNote { get; private set; }
    /// <summary>Why fast logging isn't running, when it was tried and gave up (or is cooling down).</summary>
    public string? FastFallbackReason { get; private set; }

    /// <summary>The fast path can be tried: SUBUDS values, a level-5 key for this calibration, and a cable that keeps periodic frames apart.</summary>
    public bool FastEligible =>
        !_fastBlocked && !_subUdsFailed && _fastProfile != null && _subUds.Count > 0 && Bus?.SupportsPeriodic == true;

    private ICanTransport? Bus => (_ecu.Link as CanLink)?.Transport;

    public LogEngine(EcuClient ecu, EcuInfo info, IReadOnlyList<LogParam> parameters)
    {
        _ecu = ecu;
        Parameters = parameters;
        _ethanol = parameters.Where(EthanolChannels.Is).Select(p => p.Id).ToList();
        _rpmId = ChannelMap.ForParams(parameters).Col("rpm") is >= 0 and var c ? parameters[c].Id : null;
        _fastProfile = EngineProfile.ForCalId(info.CalId) is { } prof && prof.KeysByLevel.ContainsKey(5) ? prof : null;

        var obdPids = new List<int>();
        var ssmAddrs = new List<int>();
        var pending = new List<(LogParam Param, int Start, int Bytes)>();

        foreach (var p in parameters)
        {
            switch (p.Source)
            {
                case ParamSource.Obd o:
                    if (!obdPids.Contains(o.Pid)) obdPids.Add(o.Pid);
                    break;
                case ParamSource.Ssm s:
                    int? addr = SsmAddressBook.Address(info.RomId, s.Key, info.CalId);
                    if (addr is int a)
                    {
                        pending.Add((p, ssmAddrs.Count, s.Bytes));
                        for (int i = 0; i < s.Bytes; i++) ssmAddrs.Add(a + i);
                    }
                    break;
                case ParamSource.SubUds u:
                    _subUds.Add((p, new SubUds.Need(p.Id, u.Address, u.Length)));
                    break;
                case ParamSource.Did d:
                    _dids.Add((p, d.Identifier, d.Length));
                    break;
                case ParamSource.Derived:
                    _derived.Add(p);
                    break;
            }
        }

        if (_subUds.Count > 0) _subUdsReader = new SubUdsReader(ecu);
        if (_dids.Count > 0) _mode22Reader = new Mode22Reader(ecu);

        for (int i = 0; i < obdPids.Count; i += 6)
            _obdBatches.Add(obdPids.Skip(i).Take(6).ToArray());

        // Split the SSM address list into request-sized batches, keeping each param's bytes in one batch.
        var batchStart = new List<int> { 0 };
        foreach (var (param, start, bytes) in pending)
        {
            int curStart = batchStart[^1];
            if (start - curStart + bytes > SsmBatchMax) { batchStart.Add(start); curStart = start; }
            _ssmSlots.Add((param, batchStart.Count - 1, start - curStart, bytes));
        }
        for (int bi = 0; bi < batchStart.Count; bi++)
        {
            int from = batchStart[bi];
            int to = bi + 1 < batchStart.Count ? batchStart[bi + 1] : ssmAddrs.Count;
            if (to > from) _ssmBatches.Add(ssmAddrs.GetRange(from, to - from).ToArray());
        }
    }

    public bool HasAnything => _obdBatches.Count > 0 || _ssmBatches.Count > 0 || _subUds.Count > 0 || _dids.Count > 0 || _derived.Count > 0;

    /// <summary>One full read of every selected value. Values the ECU doesn't answer this cycle are left out.</summary>
    public async Task<Dictionary<string, double>> ReadOnceAsync(CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var raw = new Dictionary<string, byte[]>();

        await ReadSlowIntoAsync(raw, ct).ConfigureAwait(false);

        // SUBUDS: one UDS read covers every selected RAM value. If the ECU refuses the whole set (addresses
        // it won't log), stop trying it — the rest of the sample still comes back.
        if (_subUdsReader != null && !_subUdsFailed)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var got = await _subUdsReader.ReadAsync(_subUds.Select(s => s.Need).ToList(), ct).ConfigureAwait(false);
                foreach (var (param, need) in _subUds)
                    if (got.TryGetValue(need.Key, out var data)) raw[param.Id] = data;
            }
            catch (OperationCanceledException) { throw; }
            catch (SubUdsException) { _subUdsFailed = true; }
            catch { /* transient; try again next sample */ }
        }

        var values = Finish(raw);
        LastReadMs = sw.Elapsed.TotalMilliseconds;
        if (values.Count > 0)
        {
            long now = NowMs();
            _messages.Count(now);
            if (IsNew(raw)) _new.Count(now);
        }
        return values;
    }

    private readonly Dictionary<string, byte[]> _known = new();

    /// <summary>Does any of these values differ from the last one known for it? Compared as the ECU sent them.</summary>
    private bool IsNew(Dictionary<string, byte[]> raw)
    {
        bool isNew = false;
        foreach (var (key, bytes) in raw)
        {
            if (_known.TryGetValue(key, out var old))
            {
                if (old.AsSpan().SequenceEqual(bytes)) continue;
                isNew = true;
            }
            _known[key] = bytes;
        }
        return isNew;
    }

    private void StartMeters()
    {
        long now = NowMs();
        _known.Clear();
        _new.Start(now); _messages.Start(now); _rows.Start(now);
    }

    /// <summary>Raw bytes → values, then the derived values from the ones they depend on. What isn't a number is left out.</summary>
    private Dictionary<string, double> Finish(Dictionary<string, byte[]> raw)
    {
        var values = new Dictionary<string, double>();
        foreach (var p in Parameters)
            if (p.Source is not ParamSource.Derived && raw.TryGetValue(p.Id, out var data) && p.Decode(data) is var v && double.IsFinite(v))
                values[p.Id] = v;
        if (_ethanol.Count > 0 && !EngineRuns(values)) foreach (var id in _ethanol) values.Remove(id);

        foreach (var p in _derived)
            if (p.Source is ParamSource.Derived d && d.Inputs.All(values.ContainsKey))
                values[p.Id] = d.Compute(d.Inputs.Select(i => values[i]).ToArray());
        return values;
    }

    /// <summary>How long the engine has to run before the ethanol values count: they're read less often than the engine speed, so the first may be from before the start.</summary>
    private const int EthanolSettleMs = 500;
    private readonly List<string> _ethanol;
    private readonly string? _rpmId;
    private bool? _running;
    private long _runningSince = long.MinValue / 2;

    private bool EngineRuns(Dictionary<string, double> values)
    {
        long now = NowMs();
        if (_rpmId != null && values.TryGetValue(_rpmId, out var rpm))
        {
            bool on = rpm >= EthanolChannels.AwakeRpm;
            if (on && _running == false) _runningSince = now;   // seen to start; one that already ran has nothing old in it
            _running = on;
        }
        return _running != false && now - _runningSince >= EthanolSettleMs;
    }

    private bool HasSlowReads => _obdBatches.Count > 0 || _ssmBatches.Count > 0 || _mode22Reader != null;

    /// <summary>The OBD-II, SSM and mode-22 reads (everything but SUBUDS) into <paramref name="raw"/>. Misses are left out.</summary>
    private async Task ReadSlowIntoAsync(Dictionary<string, byte[]> raw, CancellationToken ct)
    {
        foreach (var batch in _obdBatches)
        {
            ct.ThrowIfCancellationRequested();
            Dictionary<int, byte[]> map;
            try { map = await Obd2.ReadPidsAsync(_ecu, batch, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { continue; }
            foreach (var p in Parameters)
                if (p.Source is ParamSource.Obd o && map.TryGetValue(o.Pid, out var data))
                    raw[p.Id] = data;
        }

        var ssmResults = new byte[]?[_ssmBatches.Count];
        for (int bi = 0; bi < _ssmBatches.Count; bi++)
        {
            ct.ThrowIfCancellationRequested();
            try { ssmResults[bi] = await Ssm.ReadAddressesAsync(_ecu, _ssmBatches[bi], ct: ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { ssmResults[bi] = null; }
        }
        foreach (var (param, batch, offset, bytes) in _ssmSlots)
        {
            var resp = ssmResults[batch];
            if (resp != null && offset + bytes <= resp.Length)
                raw[param.Id] = resp[offset..(offset + bytes)];
        }

        if (_mode22Reader != null)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var got = await _mode22Reader.ReadAsync(_dids.Select(d => (d.Did, d.Len)).ToList(), ct).ConfigureAwait(false);
                foreach (var (param, did, _) in _dids)
                    if (got.TryGetValue(did, out var data)) raw[param.Id] = data;
            }
            catch (OperationCanceledException) { throw; }
            catch { /* transient */ }
        }
    }

    /// <summary>
    /// Logs until cancelled, calling <paramref name="onSample"/> with each sample. On a 2015–2021 WRX over a cable
    /// that keeps periodic frames apart, this runs the hybrid fast stream (UDS 0x2A, ~100 Hz sweeps); anywhere else,
    /// or if the ECU refuses it, it polls as fast as the bus allows (or at <paramref name="minPeriodMs"/>, whichever is
    /// slower). <paramref name="startMs"/> sets the clock the sample timestamps are measured from (defaults to now).
    /// </summary>
    public async Task RunAsync(Action<LogSample> onSample, int minPeriodMs = 0, long startMs = -1, CancellationToken ct = default)
    {
        long t0 = startMs >= 0 ? startMs : NowMs();
        while (!ct.IsCancellationRequested)
        {
            if (FastEligible)
            {
                try
                {
                    await RunFastAsync(onSample, t0, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (PeriodicLoggingException e) when (e.Permanent)
                {
                    // This ECU / parameter set can't stream: stay on plain 0x22 for the rest of this run.
                    _fastBlocked = true;
                    FastFallbackReason = e.Message;
                }
                catch (Exception e)
                {
                    // An interruption, not a refusal: log the plain way for a moment, then try the stream again.
                    FastFallbackReason = $"{e.Message} — retrying fast logging in {FastRetryCooldownMs / 1000} s";
                    await RunClassicAsync(onSample, minPeriodMs, t0, NowMs() + FastRetryCooldownMs, ct).ConfigureAwait(false);
                    continue;
                }
            }
            await RunClassicAsync(onSample, minPeriodMs, t0, untilMs: -1, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The request-per-sample loop (OBD-II, SSM, SUBUDS 0x22, mode 22), until cancelled or <paramref name="untilMs"/>.</summary>
    private async Task RunClassicAsync(Action<LogSample> onSample, int minPeriodMs, long t0, long untilMs, CancellationToken ct)
    {
        _subUdsReader?.Reset(); // the fast path (or its teardown) changed the session: define again before reading
        StartMeters();
        while (!ct.IsCancellationRequested && (untilMs < 0 || NowMs() < untilMs))
        {
            long before = NowMs();
            Dictionary<string, double> values;
            try { values = await ReadOnceAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            // Nothing answered (key off, cable out): no row. Blank rows would fill the log and look like live data.
            if (values.Count > 0)
            {
                SampleCount++;
                _rows.Count(NowMs());
                onSample(new LogSample(before - t0, values));
            }

            if (minPeriodMs > 0)
            {
                int rest = minPeriodMs - (int)(NowMs() - before);
                if (rest > 0)
                {
                    try { await Task.Delay(rest, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }
    }

    /// <summary>
    /// The hybrid stream: the five most important RAM windows arrive every 10 ms by themselves (0x2A, no request per
    /// sample), while a background task refreshes everything else every <see cref="SlowPeriodMs"/> — the 0x22 overflow,
    /// OBD-II and SSM — which also keeps the ECU's session alive. A row is written whenever a value changes (with a
    /// <see cref="HeartbeatMs"/> heartbeat when nothing does), so the stock ECU's ~25 Hz RAM refresh isn't logged 4×.
    /// Returns only by exception; always tears the stream down.
    /// </summary>
    private async Task RunFastAsync(Action<LogSample> onSample, long t0, CancellationToken ct)
    {
        var bus = Bus!;
        var names = Parameters.ToDictionary(p => p.Id, p => p.Name);
        var plan = SubUdsPeriodicPlan.Build(_subUds.Select(s => s.Need).ToList(),
            key => FastSlotPriority.Weight(names.TryGetValue(key, out var n) ? n : key));

        var stream = await SubUdsPeriodicStream.StartAsync(_ecu, bus, _fastProfile!, plan, ct).ConfigureAwait(false);
        using var slowCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var slowLock = new object();
        var latestSlow = new Dictionary<string, byte[]>();
        bool slowChanged = false;
        Exception? slowFault = null;
        Task? slowTask = null;

        try
        {
            int fastValues = plan.KeysByWindow.Sum(k => k.Count);
            FastNote = plan.Overflow == null
                ? $"0x2A {plan.Windows.Count} slots ({fastValues} values)"
                : $"0x2A {plan.Windows.Count} slots ({fastValues} values) + {plan.OverflowNeeds.Count} at {1000 / SlowPeriodMs} Hz";
            FastFallbackReason = null;
            FastChannels = fastValues;
            _others.Start(NowMs());

            slowTask = Task.Run(async () =>
            {
                var token = slowCts.Token;
                long lastKeepAlive = NowMs();
                while (!token.IsCancellationRequested)
                {
                    long start = NowMs();
                    var raw = new Dictionary<string, byte[]>();
                    try
                    {
                        if (plan.Overflow != null)
                            foreach (var kv in await stream.ReadOverflowAsync(token).ConfigureAwait(false)) raw[kv.Key] = kv.Value;
                        if (HasSlowReads) await ReadSlowIntoAsync(raw, token).ConfigureAwait(false);
                        // Without a 0x22 refresh nothing else keeps the session open: a quiet keep-alive every second.
                        if (plan.Overflow == null && NowMs() - lastKeepAlive >= 1000)
                        {
                            await stream.KeepAliveAsync(token).ConfigureAwait(false);
                            lastKeepAlive = NowMs();
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch (PeriodicLoggingException e) { slowFault = e; return; }
                    catch { /* a missed refresh: the next one will do */ }
                    if (raw.Count > 0) _others.Count(NowMs());

                    lock (slowLock)
                    {
                        foreach (var (k, v) in raw)
                            if (!latestSlow.TryGetValue(k, out var old) || !old.AsSpan().SequenceEqual(v)) { latestSlow[k] = v; slowChanged = true; }
                    }
                    int rest = SlowPeriodMs - (int)(NowMs() - start);
                    try { if (rest > 0) await Task.Delay(rest, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }, CancellationToken.None);

            // The stream must actually start: an ECU that accepts the setup but never sends frames can't do this.
            var sweep = await stream.NextSweepAsync(1500, ct).ConfigureAwait(false)
                ?? throw new PeriodicLoggingException("The ECU accepted the fast-logging setup but never streamed.", permanent: true);
            FastActive = true;
            StartMeters();

            long lastEmit = 0, lastSweep = NowMs();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (slowFault != null) throw slowFault;

                long now = NowMs();
                _messages.Count(now);
                bool first = _known.Count == 0, fresh = IsNew(sweep.Values);
                if (fresh) _new.Count(now);
                LastReadMs = now - lastSweep;
                lastSweep = now;

                Dictionary<string, byte[]> raw;
                bool slowNew;
                lock (slowLock)
                {
                    raw = new Dictionary<string, byte[]>(latestSlow);
                    slowNew = slowChanged;
                    slowChanged = false;
                }

                if (first || fresh || slowNew || now - lastEmit >= HeartbeatMs)
                {
                    foreach (var (k, v) in sweep.Values) raw[k] = v;
                    var values = Finish(raw);
                    SampleCount++;
                    _rows.Count(now);
                    onSample(new LogSample(now - t0, values));
                    lastEmit = now;
                }

                sweep = await stream.NextSweepAsync(1000, ct).ConfigureAwait(false)
                    ?? throw new PeriodicLoggingException("The fast-logging stream stopped (no frames for 1 s).", permanent: false);
            }
        }
        finally
        {
            FastActive = false;
            _others.Stop();
            slowCts.Cancel();
            if (slowTask != null) { try { await slowTask.ConfigureAwait(false); } catch { /* already reported */ } }
            await stream.StopAsync().ConfigureAwait(false);
        }
    }

    private static long NowMs() => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;
}
