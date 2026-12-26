using System.Globalization;

namespace RayTuned.Core;

/// <summary>What an alarm is about, most urgent first.</summary>
public enum AlarmKind { Knock, Lean, Boost, Heat, Ethanol }

/// <summary>Which alarms are on and where they go off. The same limits as the log check, so both agree.</summary>
public sealed class AlarmSettings
{
    public bool Sound { get; set; } = true;
    /// <summary>Put a marker in the log each time one goes off.</summary>
    public bool MarkLog { get; set; } = true;

    public bool Knock { get; set; } = true;
    /// <summary>Degrees of timing the ECU takes out. Negative.</summary>
    public double KnockDeg { get; set; } = -2.1;

    public bool Lean { get; set; } = true;
    /// <summary>Air/fuel ratio on the gasoline scale (14.7 = lambda 1), under load. A car without a turbo runs leaner, so it gets one more.</summary>
    public double LeanAfr { get; set; } = 12.5;

    public bool Boost { get; set; } = true;
    public double BoostPsi { get; set; } = 22;

    public bool Heat { get; set; } = true;
    public double CoolantF { get; set; } = 225;
    public double OilF { get; set; } = 265;
    /// <summary>Only under load: intake air is always hot after sitting in traffic.</summary>
    public double IntakeF { get; set; } = 140;

    /// <summary>Flex fuel's sensor was lost, or there's more ethanol than the tune allows.</summary>
    public bool Ethanol { get; set; } = true;

    public bool IsOn(AlarmKind k) => k switch { AlarmKind.Knock => Knock, AlarmKind.Lean => Lean, AlarmKind.Boost => Boost, AlarmKind.Heat => Heat, _ => Ethanol };
}

/// <summary>An alarm going off. <paramref name="Again"/> means it was already on and is being repeated.</summary>
public sealed record Alarm(AlarmKind Kind, double TimeS, string Text, bool Again = false);

/// <summary>
/// Watches live samples for the things worth lifting off for. An alarm goes off once the trouble has lasted a moment, so one noisy
/// reading doesn't set it off, and repeats while the trouble lasts. Pure logic: the app plays the sound and shows the text.
/// </summary>
public sealed class AlarmMonitor
{
    private sealed class State { public double Since = double.NaN, LastTrue = double.NaN, LastRaised = double.NaN; public string Text = ""; }

    private readonly State[] _s = Enum.GetValues<AlarmKind>().Select(_ => new State()).ToArray();
    private double _worstLearned = double.NaN, _last = double.NegativeInfinity;

    /// <summary>How long the trouble has to last first, and how often the alarm repeats while it goes on, in seconds.</summary>
    private static (double Hold, double Repeat) Pace(AlarmKind k) => k switch
    {
        AlarmKind.Knock => (0, 2), AlarmKind.Lean => (0.25, 2), AlarmKind.Boost => (0.1, 2), AlarmKind.Heat => (1, 30),
        _ => (2, 30),   // a CAN box that restarts is gone for a moment
    };

    /// <summary>The trouble has to be gone for this long before the alarm can go off fresh.</summary>
    private const double ClearS = 1;

    public AlarmSettings Settings { get; set; }

    public AlarmMonitor(AlarmSettings settings) => Settings = settings;

    /// <summary>What's wrong now, most urgent first, or null.</summary>
    public (AlarmKind Kind, string Text)? Active
    {
        get
        {
            for (int i = 0; i < _s.Length; i++)
                if (!double.IsNaN(_s[i].LastRaised) && !double.IsNaN(_s[i].LastTrue) && _last - _s[i].LastTrue <= ClearS) return ((AlarmKind)i, _s[i].Text);
            return null;
        }
    }

    public void Reset()
    {
        for (int i = 0; i < _s.Length; i++) _s[i] = new();
        _worstLearned = double.NaN;
        _last = double.NegativeInfinity;
    }

    /// <summary>Looks at one sample and returns the alarms it sets off, most urgent first.</summary>
    public List<Alarm> Push(IChannelRows d, int row)
    {
        double t = d.TimeOf(row);
        if (t < _last) Reset();   // the live data was cleared and started again
        _last = t;
        var raised = new List<Alarm>();
        for (int i = 0; i < _s.Length; i++)
        {
            var kind = (AlarmKind)i;
            var s = _s[i];
            if (!Settings.IsOn(kind)) { if (!double.IsNaN(s.LastTrue)) _s[i] = new(); continue; }
            if (Trouble(kind, d, row) is not { } text)
            {
                // A short gap (one sample back inside the limit) doesn't restart the count, but it doesn't add to it either.
                if (!double.IsNaN(s.LastTrue) && t - s.LastTrue > (double.IsNaN(s.LastRaised) ? 0.15 : ClearS)) _s[i] = new();
                continue;
            }
            if (double.IsNaN(s.Since)) s.Since = t;
            s.LastTrue = t;
            s.Text = text;
            var (hold, repeat) = Pace(kind);
            if (t - s.Since < hold) continue;
            bool again = !double.IsNaN(s.LastRaised);
            if (again && t - s.LastRaised < repeat) continue;
            s.LastRaised = t;
            raised.Add(new(kind, t, text, again));
        }
        return raised;
    }

    private string? Trouble(AlarmKind kind, IChannelRows d, int row)
    {
        double? Get(string role) => d.Get(role, row);
        string at = Get("rpm") is double rpm ? $" at {rpm.ToString("N0", CultureInfo.InvariantCulture)} rpm" : "";
        static string F(double v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
        var o = Settings;
        switch (kind)
        {
            case AlarmKind.Knock:
                // Half a step of room: the ECU counts in steps of about 0.35° and 1.4°, so -2.1 can arrive as -2.09.
                if (Get("fbkc") is double fb && fb <= o.KnockDeg + 0.05) return $"Knock: {F(fb, "0.0")}°{at}";
                // The learned value stays in its cell for good, so only a new low counts. Otherwise it would go off at every visit.
                if (Get("flkc") is double fl && !(fl >= _worstLearned - 0.05))
                {
                    bool first = double.IsNaN(_worstLearned);   // what was learned before the session began isn't news
                    _worstLearned = fl;
                    if (fl <= o.KnockDeg + 0.05 && !first) return $"Learned knock: {F(fl, "0.0")}°{at}";
                }
                return null;

            case AlarmKind.Lean:
                // Up to about 10 psi at part throttle these engines run 14.7 on purpose, so that isn't news.
                if (!((Get("rpm") ?? 0) >= 3000 && d.IsWideOpen(row) || Get("boost") >= 10) || Get("afr") is not (> 0.5 and < 1.6) || Get("afr") is not double l) return null;
                double limit = d.Has("boost") ? o.LeanAfr : o.LeanAfr + 1;
                return l * Channels.GasolineStoich > limit + 1e-6 ? $"Lean: {F(l * Channels.GasolineStoich, "0.0")} AFR{at}" : null;

            case AlarmKind.Boost:
                if (Get("boost") is not double b) return null;
                if (b >= o.BoostPsi) return $"Boost: {F(b, "0.0")} psi{at}";
                return UnderLoad(d, row) && Get("targetBoost") is double tb && tb > 5 && b - tb >= 4 ? $"Boost: {F(b, "0.0")} psi, {F(b - tb, "0.0")} over target{at}" : null;

            case AlarmKind.Heat:
                if (Get("coolant") is double c && c >= o.CoolantF) return $"Coolant: {F(c, "0")} °F";
                if (Get("oil") is double oil && oil >= o.OilF) return $"Oil: {F(oil, "0")} °F";
                return UnderLoad(d, row) && Get("iat") is double iat && iat >= o.IntakeF ? $"Intake air: {F(iat, "0")} °F" : null;

            default:
                return Get("ethanolStatus") switch
                {
                    2 => "Ethanol sensor lost. Check its wiring",
                    3 => $"Ethanol{(Get("ethanol") is double e ? $" {F(e, "0")}%" : "")}: more than the tune allows",
                    _ => null,
                };
        }
    }

    private static bool UnderLoad(IChannelRows d, int r) => (d.Get("rpm", r) ?? 0) >= 2500 && (d.IsWideOpen(r) || d.Get("boost", r) >= 5);
}

/// <summary>The alarm sounds, made here so there's nothing to ship: 16-bit mono WAV data, one pattern each so they can be told apart without looking.</summary>
public static class AlarmTones
{
    private const int Rate = 44100;

    public static byte[] Wav(AlarmKind kind) => Build(kind switch
    {
        AlarmKind.Knock => new[] { (1760, 80), (0, 45), (1760, 80), (0, 45), (1760, 80) },
        AlarmKind.Lean => new[] { (988, 150), (740, 150), (988, 150), (740, 150) },
        AlarmKind.Boost => new[] { (660, 110), (880, 110), (1175, 190) },
        AlarmKind.Heat => new[] { (440, 260), (0, 120), (440, 260) },
        _ => new[] { (1175, 170), (0, 60), (880, 170), (0, 60), (587, 260) },
    });

    private static byte[] Build((int Hz, int Ms)[] notes)
    {
        int samples = notes.Sum(n => Rate * n.Ms / 1000);
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(samples * 2);
        foreach (var (hz, ms) in notes)
        {
            int n = Rate * ms / 1000, edge = Rate * 5 / 1000;   // a 5 ms fade at each end, so notes don't click
            for (int i = 0; i < n; i++)
            {
                double x = 2 * Math.PI * hz * i / Rate, env = Math.Min(1, Math.Min(i, n - 1 - i) / (double)edge);
                w.Write((short)(hz == 0 ? 0 : 32000 * 0.75 * env * (Math.Sin(x) + 0.3 * Math.Sin(2 * x)) / 1.3));
            }
        }
        w.Flush();
        return m.ToArray();
    }
}
