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

    /// <summary>Achieved sample rate over the last ~2 s, in Hz. Low = the adapter/connection is the bottleneck.</summary>
    public double RecentHz { get; private set; }

    private readonly Queue<long> _readTimes = new();

    public LogEngine(EcuClient ecu, EcuInfo info, IReadOnlyList<LogParam> parameters)
    {
        _ecu = ecu;
        Parameters = parameters;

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

        var values = new Dictionary<string, double>();
        foreach (var p in Parameters)
            if (p.Source is not ParamSource.Derived && raw.TryGetValue(p.Id, out var data))
                values[p.Id] = p.Decode(data);

        foreach (var p in _derived)
            if (p.Source is ParamSource.Derived d && d.Inputs.All(values.ContainsKey))
                values[p.Id] = d.Compute(d.Inputs.Select(i => values[i]).ToArray());

        LastReadMs = sw.Elapsed.TotalMilliseconds;
        long now = NowMs();
        _readTimes.Enqueue(now);
        while (_readTimes.Count > 1 && now - _readTimes.Peek() > 2000) _readTimes.Dequeue();
        RecentHz = _readTimes.Count >= 2 ? (_readTimes.Count - 1) * 1000.0 / (now - _readTimes.Peek()) : 0;

        return values;
    }

    /// <summary>
    /// Polls as fast as the bus allows (or at <paramref name="minPeriodMs"/>, whichever is slower), calling
    /// <paramref name="onSample"/> with each sample until cancelled. <paramref name="startMs"/> sets the
    /// clock the sample timestamps are measured from (defaults to now).
    /// </summary>
    public async Task RunAsync(Action<LogSample> onSample, int minPeriodMs = 0, long startMs = -1, CancellationToken ct = default)
    {
        long t0 = startMs >= 0 ? startMs : NowMs();
        while (!ct.IsCancellationRequested)
        {
            long before = NowMs();
            var values = await ReadOnceAsync(ct).ConfigureAwait(false);
            SampleCount++;
            onSample(new LogSample(before - t0, values));

            if (minPeriodMs > 0)
            {
                int rest = minPeriodMs - (int)(NowMs() - before);
                if (rest > 0) await Task.Delay(rest, ct).ConfigureAwait(false);
            }
        }
    }

    private static long NowMs() => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;
}
