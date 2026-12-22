using System.IO;
using System.IO.Ports;
using RayTuned.Core;

namespace RayTuned.App.Hardware;

/// <summary>
/// Reads an external wideband controller off a serial (COM) port and keeps the latest <see cref="WidebandReading"/>
/// available for the live gauges and — once the live CSV recorder is wired — for logging as its own column.
/// The byte→reading decode lives in a <see cref="IWidebandParser"/> in Core (unit-tested); this class is only the
/// serial I/O and the reader thread around it, mirroring <see cref="ObdxDviTransport"/>. For dyno/bench use where
/// a reference wideband is wanted; the ECU's own A/F sensor (over SUBUDS) stays the default and needs none of this.
/// </summary>
public sealed class SerialWidebandReader : IDisposable
{
    private readonly string _portName;
    private readonly int _baud;
    private readonly IWidebandParser _parser;
    private SerialPort? _port;
    private Thread? _reader;
    private volatile bool _running;

    public SerialWidebandReader(string portName, int baud, IWidebandParser parser)
    {
        _portName = portName;
        _baud = baud > 0 ? baud : parser.DefaultBaud;
        _parser = parser;
    }

    private readonly WidebandLatch _latest = new();

    /// <summary>The reading now, or <see cref="WidebandReading.None"/> before the first one and once they stop coming.</summary>
    public WidebandReading Latest => _latest.At(Environment.TickCount64);

    /// <summary>Raised on the reader thread each time a new reading is decoded.</summary>
    public event Action<WidebandReading>? ReadingReceived;

    /// <summary>True once bytes have been decoded into at least one reading since opening.</summary>
    public bool HasData { get; private set; }

    /// <summary>Available serial ports, newest naming first (so a freshly-plugged USB adapter tends to sort up).</summary>
    public static IReadOnlyList<string> Ports()
    {
        try { return SerialPort.GetPortNames().Distinct().OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    public void Start()
    {
        if (_running) return;
        _parser.Reset();
        _port = new SerialPort(_portName, _baud, Parity.None, 8, StopBits.One) { ReadTimeout = 200, DtrEnable = true };
        try { _port.Open(); }
        catch (UnauthorizedAccessException)
        {
            _port = null;
            throw new IOException($"{_portName} is already in use. Close any other program using the wideband, then try again — only one program can own the port.");
        }
        _running = true;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "WidebandReader" };
        _reader.Start();
    }

    private void ReadLoop()
    {
        var buf = new byte[256];
        while (_running)
        {
            int n;
            try { n = _port!.Read(buf, 0, buf.Length); }
            catch (TimeoutException) { continue; }
            catch { _latest.Clear(); break; } // port closed or unplugged: no reading is better than an old one
            if (n <= 0) continue;
            foreach (var r in _parser.Feed(buf.AsSpan(0, n)))
            {
                if (!r.Valid) continue; // skip warm-up / out-of-range frames so a gauge never flashes garbage
                _latest.Set(r, Environment.TickCount64);
                HasData = true;
                ReadingReceived?.Invoke(r);
            }
        }
    }

    public void Stop()
    {
        _running = false;
        try { _reader?.Join(500); } catch { /* ignore */ }
        try { _port?.Close(); } catch { /* ignore */ }
        _port?.Dispose();
        _port = null;
    }

    public void Dispose() => Stop();
}
