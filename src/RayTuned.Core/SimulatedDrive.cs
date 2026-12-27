namespace RayTuned.Core;

/// <summary>
/// A pretend drive for the simulator: idle, cruising, a full-throttle pull with a touch of knock, then lifting off, on a
/// 45-second loop. It moves the fake ECU's RAM so the live gauges, map trace and auto-tune can be tried without a car.
/// </summary>
public sealed class SimulatedDrive : IDisposable
{
    private readonly SimulatedEcu _ecu;
    private readonly Timer _timer;
    private readonly long _t0 = Environment.TickCount64;

    /// <summary>Where in the loop a new drive begins, in seconds. The screen checks start nearer the pull.</summary>
    public static double StartAt { get; set; }
    /// <summary>With flex fuel: the ethanol sensor has stopped working. For the screen checks.</summary>
    public static bool EthanolLost { get; set; }

    private readonly FlexSettings? _flex;
    private readonly long _ethanol = EthanolChannels.Ram;

    /// <param name="flex">How flex fuel is set in the tune it pretends to drive on, if it has it, and the map switching it's part of.</param>
    public SimulatedDrive(SimulatedEcu ecu, (FlexSettings Set, MapSwitching Car)? flex = null)
    {
        _ecu = ecu;
        _flex = flex?.Set;
        if (flex?.Car is { Turbo: false } brz) (ecu.FlexMark, _ethanol) = (brz.FlexMark, EthanolChannels.BrzRam);
        else ecu.FlexFuel = flex != null;
        _timer = new Timer(_ => Apply(StartAt + (Environment.TickCount64 - _t0) / 1000.0), null, 0, 40);
    }

    public sealed record State(double Rpm, double Load, double Pedal, double Boost, double TargetBoost, double Lambda, double Stft, double Fbkc, double Timing, double TorqueFtLb);

    public static State At(double seconds)
    {
        double t = seconds % 45;
        double wobble = Math.Sin(seconds * 2.1), slow = Math.Sin(seconds * 0.45);
        if (t < 5) return new(780 + 15 * wobble, 0.42 + 0.01 * wobble, 0, -9.8, 0, 1.0 + 0.005 * wobble, 3 + wobble, 0, 12, 25);
        if (t < 22 || t >= 34)
        {
            double k = t < 22 ? (t - 5) / 17 : (45 - t) / 11;
            double rpm = 1500 + 1500 * k + 60 * slow, load = 0.45 + 0.55 * k + 0.05 * slow;
            return new(rpm, load, 9 + 14 * k + slow, -8 + 7 * k, 0, 1.0 + 0.008 * wobble, 4 - 2 * k + wobble, 0, 34 - 8 * k, 60 + 70 * k);
        }
        if (t < 30.5)
        {
            double k = (t - 22) / 8.5, rpm = 2500 + 4000 * k, spool = Math.Min(1, k * 4.5);
            double boost = 16.8 * spool - 4 * Math.Max(0, k - 0.6), knock = rpm is > 4250 and < 4650 ? -2.1 : 0;
            return new(rpm, 0.9 + 1.45 * spool - 0.35 * Math.Max(0, k - 0.5), 100, boost, 17 - 4 * Math.Max(0, k - 0.6), 0.92 - 0.155 * spool, 0, knock, 6 + 13 * k + knock, 150 + 140 * spool);
        }
        double down = (t - 30.5) / 3.5;
        return new(6300 - 3200 * down, 0.2, 0, -10, 0, 1.5, 0, 0, 20, 0);
    }

    /// <summary>
    /// Where the ECU wants the cams: straight up at idle, then close to a 2020 WRX's own targets. The intake cam is well advanced at
    /// low revs, less so at high load, and back to nothing by 4500 rpm.
    /// </summary>
    private static (double In, double Ex) Cams(State s)
    {
        if (s.Rpm < 1200) return (0, 0);
        static double Part(double v, double from, double to) => Math.Clamp((v - from) / (to - from), 0, 1);
        return (Math.Clamp((4500 - s.Rpm) / 65, 0, 20 + 5 * Part(s.Load, 0.6, 0.9) - 12 * Part(s.Load, 1.8, 2.2)),
            10 + 5 * Part(s.Load, 0.8, 1.0) * Part(s.Rpm, 3600, 3200));
    }

    private void Apply(double seconds)
    {
        var s = EngineOff ? new State(0, 0, 0, 0, 0, 1, 0, 0, 0, 0) : At(seconds);
        _ecu.EngineRpm = (int)s.Rpm;
        double maf = s.Load * s.Rpm / 60;
        void B(long a, double v) => _ecu.PokeRam(a, (byte)Math.Clamp(Math.Round(v), 0, 255));
        void W(long a, double v) { int i = (int)Math.Clamp(Math.Round(v), 0, 65535); _ecu.PokeRam(a, (byte)(i >> 8)); _ecu.PokeRam(a + 1, (byte)i); }
        W(0xFFF8B496, s.Rpm * 4);
        W(0xFFF8B4A0, maf * 100);
        B(0xFFF8B4A4, 90 + 40);
        B(0xFFF8B4A5, Math.Min(78.8, s.Pedal) * 2.55);
        B(0xFFF8B4A6, 128 + s.Boost / 0.145038);
        W(0xFFF8B4A8, (0.8 + 3.4 * Math.Pow(maf / 300, 0.45)) * 1000);
        B(0xFFF8B4AA, 16);
        B(0xFFF8B4AB, s.TargetBoost * 10);
        W(0xFFF8B4AC, s.Lambda * 10000);
        B(0xFFF8B4AE, 128 + s.Stft * 1.28);
        B(0xFFF8B4AF, 128 + 2 * 1.28);
        W(0xFFF8B4B0, s.TorqueFtLb);
        B(0xFFF8B4B2, 64 + s.Timing * 2);
        B(0xFFF8B4B3, s.Pedal * 2.55);
        B(0xFFF8A79A, s.Fbkc / 0.3515625 + (s.Fbkc < 0 ? 256 : 0));
        B(0xFFF8A7A7, 0);
        var cam = Cams(s);
        var was = EngineOff ? cam : Cams(At(Math.Max(0, seconds - 0.2)));   // the cams take a moment to get there
        double rail = s.Rpm < 100 ? 0 : 500 + 750 * s.Load;
        W(0xFFF8B600, s.TargetBoost > 0 ? (38 + 18 * s.Rpm / 6500) * 100 : 0);
        W(0xFFF8B610, (s.TargetBoost > 0 ? 0.963 : 1) * 10000);
        W(0xFFF8B620, rail - 12 * s.Load);
        W(0xFFF8B630, rail);
        W(0xFFF8B640, s.Load * 260);
        B(0xFFF8B650, was.In + 50);
        B(0xFFF8B651, was.Ex + 50);
        W(0xFFF8B660, cam.In * 65536 / 180);
        W(0xFFF8B662, cam.Ex * 65536 / 180);
        B(0xFFF8B670, 31 + 40);
        B(0xFFF8B671, 100);
        B(0xFFF8B672, s.Rpm < 1200 ? 0 : s.Rpm * 0.0265);
        if (_flex is not { } f || EngineOff) return;   // with the engine off the last ones stay, as in a real ECU
        const double ethanol = 26;
        bool can = f.Input == EthanolInput.Can;
        B(_ethanol, ethanol);
        B(_ethanol + 1, EthanolLost ? 2 : ethanol > f.Limit ? 3 : 1);
        B(_ethanol + 2, EthanolLost || ethanol > f.Limit ? 0 : Math.Clamp((ethanol - f.Start) / (f.Full - f.Start), 0, 1) * 100);
        B(_ethanol + 3, can ? 0 : (f.LowVolts + (f.HighVolts - f.LowVolts) * ethanol / 100) * 256 / 5);
        B(_ethanol + 4, 107);   // what a real program adds for 26%
        B(_ethanol + 5, can ? _ethanol == EthanolChannels.BrzRam ? 1 : 3 : 0);
    }

    /// <summary>Ignition on, engine off: what a flash needs.</summary>
    public bool EngineOff { get; set; }

    public void Dispose() => _timer.Dispose();
}
