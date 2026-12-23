namespace RayTuned.Core;

/// <summary>How many times a second something happens, over the last few seconds. Safe to read from another thread.</summary>
public sealed class RateMeter
{
    private const int WindowMs = 3000, LeastMs = 500;
    private readonly Queue<long> _times = new();
    private long _start = -1;

    /// <summary>Forget everything and start timing now.</summary>
    public void Start(long nowMs) { lock (_times) { _times.Clear(); _start = nowMs; } }

    public void Stop() { lock (_times) { _times.Clear(); _start = -1; } }

    public void Count(long nowMs)
    {
        lock (_times)
        {
            if (_start < 0) _start = nowMs;
            _times.Enqueue(nowMs);
            Trim(nowMs);
        }
    }

    /// <summary>The rate now. It falls to 0 when nothing happens any more. 0 too until there's half a second to go on.</summary>
    public double PerSecond(long nowMs)
    {
        lock (_times)
        {
            Trim(nowMs);
            long span = _start < 0 ? 0 : Math.Min(WindowMs, nowMs - _start);
            return span < LeastMs ? 0 : _times.Count * 1000.0 / span;
        }
    }

    /// <summary>There has been time for a full measurement.</summary>
    public bool Settled(long nowMs) { lock (_times) return _start >= 0 && nowMs - _start >= WindowMs; }

    private void Trim(long now) { while (_times.Count > 0 && now - _times.Peek() >= WindowMs) _times.Dequeue(); }
}
