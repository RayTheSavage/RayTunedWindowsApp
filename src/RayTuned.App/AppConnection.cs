using System.Text;
using System.Windows;
using RayTuned.App.Hardware;
using RayTuned.Core;

namespace RayTuned.App;

public enum ConnState { Disconnected, Connecting, Connected }

/// <summary>
/// The app's single connection to the car. Owned by <see cref="MainWindow"/> and shared by every screen —
/// the editor's live dock, ROM backup, flashing, codes — so there's one adapter, one session, no fighting
/// over the port, and the editor and live data stay in sync. Connect once from the top bar; use it anywhere.
/// </summary>
public sealed class AppConnection
{
    public ConnState State { get; private set; } = ConnState.Disconnected;
    public EcuSession? Session { get; private set; }
    public EcuInfo? Info { get; private set; }
    public AdapterChoice? Adapter { get; private set; }
    /// <summary>The cable picked in the top bar, connected or not — boot-loop recovery opens it without connecting.</summary>
    public AdapterChoice? Selected { get; set; }
    /// <summary>The transport's own name, e.g. "OBDX Pro VX (COM7, DVI)" — shows which path connected.</summary>
    public string? Mode { get; private set; }
    public double? Volts { get; private set; }
    public string? Error { get; private set; }
    /// <summary>The car that was connected last, kept after it's gone so a problem report can name it.</summary>
    public EcuInfo? LastInfo { get; private set; }
    public string? LastMode { get; private set; }
    /// <summary>The last cable used was the simulator.</summary>
    public bool LastSimulated => Adapter?.Simulated == true;

    /// <summary>Connected to the practice simulator, not a car.</summary>
    public bool Simulated => Adapter?.Simulated == true && State != ConnState.Disconnected;

    /// <summary>Starts or stops the simulated car's engine.</summary>
    public bool SimulatedEngineOff { get => _drive?.EngineOff == true; set { if (_drive != null) _drive.EngineOff = value; } }

    /// <summary>A write is running: nothing else may touch the cable and the app mustn't close.</summary>
    public bool Writing { get; set; }

    public bool IsConnected => State == ConnState.Connected && Session != null;

    /// <summary>Raised on the UI thread whenever the connection state changes.</summary>
    public event Action? Changed;

    private readonly StringBuilder _traffic = new();
    /// <summary>Raised (UI thread) when a line is added to the raw-traffic log.</summary>
    public event Action? TrafficChanged;
    public string Traffic => _traffic.ToString();
    public void ClearTraffic() { _traffic.Clear(); TrafficChanged?.Invoke(); }

    private ICanTransport? _transport;
    private SimulatedDrive? _drive;
    private EcuSession? _opening;   // a session that opened the cable but hasn't identified the ECU yet
    private bool _captureTraffic;

    /// <summary>
    /// Turn raw-frame capture on ONLY while the traffic window is open. Capturing marshals every TX/RX CAN frame
    /// to the UI thread (a Dispatcher hop + string work per frame), which competes with the gauges and throttles
    /// the logging rate — so it stays off during normal logging.
    /// </summary>
    public void SetTrafficCapture(bool on)
    {
        _captureTraffic = on;
        if (_transport != null) _transport.TrafficListener = on ? OnTraffic : null;
    }

    private void OnTraffic(string line)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _traffic.AppendLine(line);
            if (_traffic.Length > 24000) _traffic.Remove(0, _traffic.Length - 18000);
            TrafficChanged?.Invoke();
        });
    }

    public async Task ConnectAsync(AdapterChoice choice)
    {
        await DisconnectAsync();
        State = ConnState.Connecting;
        if (LastSimulated != choice.Simulated) { LastInfo = null; LastMode = null; }   // the simulator's car says nothing about a real one
        Adapter = choice;
        Error = null;
        Journal.Add($"Connecting through {choice.Name}");
        Changed?.Invoke();
        try
        {
            var transport = choice.Create();
            transport.TrafficListener = _captureTraffic ? OnTraffic : null;
            _transport = transport;
            if (choice.Simulated && transport is SimulatedTransport sim) _drive = new SimulatedDrive(sim.Ecu, Adapters.SimulatorFlex());
            var session = new EcuSession(new CanLink(transport, wired: choice.Wired));
            _opening = session;
            var info = await session.ConnectAsync();
            _opening = null;
            double? volts = null;
            try { volts = await Obd2.ReadVoltageAsync(session.Ecu); } catch { /* optional */ }

            Session = session;
            Info = info;
            Volts = volts;
            Mode = transport.DisplayName;
            LastInfo = info;
            LastMode = Mode;
            State = ConnState.Connected;
            Journal.Add($"Connected to {(choice.Simulated ? "the simulator, " : "")}{info.Vehicle.Name}, {info.CalId ?? info.RomId ?? "no calibration reported"}{(info.CalIdFromEcuId ? $" (by its ECU ID, {info.RomId})" : "")}, through {Mode}{(volts is double v ? $", {v:0.0} V" : "")}");
        }
        catch (Exception ex)
        {
            await DisconnectAsync();
            Error = ex.Message;
            Journal.Add($"Couldn't connect: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        finally
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Opens the selected cable for boot-loop recovery: no identify, and not registered as the app's connection
    /// (a stuck ECU can't be "connected"). The caller closes the returned session.
    /// </summary>
    public async Task<EcuSession> OpenForRecoveryAsync()
    {
        var choice = Selected ?? Adapter ?? throw new InvalidOperationException("Pick your cable in the top bar first.");
        await DisconnectAsync();
        var transport = choice.Create();
        transport.TrafficListener = _captureTraffic ? OnTraffic : null;
        var session = new EcuSession(new CanLink(transport, wired: choice.Wired));
        Adapter = choice;
        Journal.Add($"Opening {choice.Name} to recover an ECU");
        try { await session.OpenForRecoveryAsync(); }
        catch (Exception ex) { Journal.Add($"Couldn't open it: {ex.GetType().Name}: {ex.Message}"); try { await session.CloseAsync(); } catch { } throw; }
        return session;
    }

    public async Task DisconnectAsync()
    {
        var s = Session ?? _opening;
        _opening = null;
        _drive?.Dispose();
        _drive = null;
        Session = null;
        Info = null;
        Volts = null;
        Mode = null;
        _transport = null;
        State = ConnState.Disconnected;
        if (s != null) { Journal.Add("Disconnected"); try { await s.CloseAsync(); } catch { /* ignore */ } }
        Changed?.Invoke();
    }
}
