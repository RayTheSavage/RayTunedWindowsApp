namespace RayTuned.Core;

/// <summary>
/// Request/response channel to the engine ECU. Subaru engine ECU: requests go to CAN id 0x7E0, answers
/// come back on 0x7E8. One request at a time (a lock), with optional TesterPresent keep-alive.
/// </summary>
public sealed class EcuClient
{
    private readonly IEcuLink _link;
    public int RequestId { get; }
    public int ResponseId { get; }

    /// <summary>The underlying link, for the few flows (the Denso in-car gateway unlock) that must send to CAN ids other than the engine ECU's own.</summary>
    public IEcuLink Link => _link;

    private readonly SemaphoreSlim _mutex = new(1, 1);

    /// <summary>TesterPresent with "suppress positive response": keeps the session alive, the ECU answers nothing.</summary>
    private static readonly byte[] TesterPresentQuiet = { 0x3E, 0x80 };

    public EcuClient(IEcuLink link, int requestId = 0x7E0, int responseId = 0x7E8)
    {
        _link = link;
        RequestId = requestId;
        ResponseId = responseId;
    }

    /// <summary>
    /// Sends <paramref name="payload"/> and returns the ECU's answer. With <paramref name="keepAliveMs"/>
    /// above 0, a keep-alive (3E 80) goes out that often while the answer is awaited (used during a flash erase).
    /// </summary>
    public async Task<byte[]> RequestAsync(byte[] payload, long timeoutMs = 1000, long keepAliveMs = 0, CancellationToken ct = default)
    {
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (keepAliveMs <= 0)
                return await ExchangeAsync(payload, timeoutMs, ct).ConfigureAwait(false);

            using var keepAliveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var keepAlive = KeepAliveLoopAsync(keepAliveMs, keepAliveCts.Token);
            try
            {
                return await ExchangeAsync(payload, timeoutMs, ct).ConfigureAwait(false);
            }
            finally
            {
                keepAliveCts.Cancel();
                try { await keepAlive.ConfigureAwait(false); } catch { /* keep-alive end is not an error */ }
            }
        }
        finally
        {
            _mutex.Release();
        }
    }

    private async Task KeepAliveLoopAsync(long everyMs, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay((int)everyMs, ct).ConfigureAwait(false);
            try { await _link.SendUnacknowledgedAsync(RequestId, ResponseId, TesterPresentQuiet, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { /* a missed keep-alive isn't fatal: the real answer (or its timeout) decides */ }
        }
    }

    private async Task<byte[]> ExchangeAsync(byte[] payload, long timeoutMs, CancellationToken ct)
    {
        var response = await _link.RequestAsync(RequestId, ResponseId, payload, timeoutMs, ct).ConfigureAwait(false);
        // 7F <service> 78 = "busy, answer coming" (common during flashing). An erase must not be given up on: the ECU would be
        // left empty. So it doesn't matter how often the ECU says it, and a request that was allowed to take long may stay
        // quiet that long after it too. FastECU waits through both; the Android app has the same 60 seconds in all.
        long deadline = Environment.TickCount64 + BusyLimitMs;
        while (IsResponsePending(response, payload))
        {
            long left = deadline - Environment.TickCount64;
            if (left <= 0) throw new IsoTpException("The ECU stayed busy too long");
            response = await _link.ReceiveAsync(RequestId, ResponseId, Math.Min(Math.Max(timeoutMs, BusyGapMs), left), ct).ConfigureAwait(false);
        }
        return response;
    }

    /// <summary>The longest an ECU may stay busy with one request.</summary>
    private const int BusyLimitMs = 60_000;

    /// <summary>The least time to wait after a busy answer. The standard gives the ECU 5 seconds; this is a little more.</summary>
    private const int BusyGapMs = 5_500;

    private static bool IsResponsePending(byte[] r, byte[] request) =>
        request.Length > 0 && r.Length >= 3 && r.U(0) == 0x7F && r.U(1) == request.U(0) && r.U(2) == 0x78;
}
