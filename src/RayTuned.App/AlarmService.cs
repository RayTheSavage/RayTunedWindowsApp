using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Runs the alarms on live data whichever screen is open: a sound, a banner over the window, and a marker in the log.</summary>
public sealed class AlarmService
{
    /// <summary>No sounds at all. For running the app unattended.</summary>
    public static bool Silent { get; set; }

    private static readonly Dictionary<AlarmKind, SoundPlayer> Players = new();
    private static AlarmKind _playing;
    private static long _playedAt = -1;

    private readonly LogSession _log;
    private readonly AlarmMonitor _monitor = new(Settings.Current.Alarms);
    private readonly TextBlock _text = Ui.Text("", "Text", 17, true);
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(3) };
    private LiveBuffer? _buffer;
    private long _seen;

    /// <summary>The banner, for the main window to lay over its screens.</summary>
    public Border Banner { get; }
    /// <summary>Everything that has gone off since the last <see cref="Clear"/>, repeats left out.</summary>
    public List<Alarm> History { get; } = new();
    /// <summary>Goes up when <see cref="History"/> changes.</summary>
    public int Revision { get; private set; }

    public AlarmService(LogSession log)
    {
        _log = log;
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(Ui.Icon("\uE7BA", "Text", 18).With(0, 0, 10));
        line.Children.Add(_text);
        Banner = new Border { Background = Ui.B("BadSolid"), CornerRadius = new CornerRadius(6), Padding = new Thickness(18, 9, 20, 10), Child = line, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _hide.Tick += (_, _) => { _hide.Stop(); Banner.Show(false); };
        log.Tick += OnTick;
        log.Changed += () => { if (!log.Running) { _hide.Stop(); Banner.Show(false); } };
    }

    public void Clear() { History.Clear(); Revision++; _monitor.Reset(); }

    private void OnTick()
    {
        if (_log.Buffer is not { } b) return;
        if (!ReferenceEquals(b, _buffer)) { _buffer = b; _seen = 0; _monitor.Reset(); }
        _monitor.Settings = Settings.Current.Alarms;
        for (_seen = Math.Max(_seen, b.Dropped); _seen < b.Dropped + b.RowCount; _seen++)
        {
            var raised = _monitor.Push(b, (int)(_seen - b.Dropped));
            foreach (var a in raised.Where(a => !a.Again))
            {
                History.Add(a);
                if (History.Count > 500) History.RemoveAt(0);
                Revision++;
                if (Settings.Current.Alarms.MarkLog) _log.Mark(a.Text, alarm: true);
            }
            if (raised.Count == 0) continue;
            _text.Text = raised[0].Text;
            Banner.Show(true);
            _hide.Stop(); _hide.Start();
            if (Settings.Current.Alarms.Sound) Play(raised[0].Kind);
        }
    }

    /// <summary>Plays an alarm's sound. A less urgent one doesn't cut off one that has just started.</summary>
    public static void Play(AlarmKind kind)
    {
        if (Silent) return;
        long now = Stopwatch.GetTimestamp();
        if (_playedAt >= 0 && (now - _playedAt) / (double)Stopwatch.Frequency < 0.7 && kind >= _playing) return;
        (_playing, _playedAt) = (kind, now);
        try
        {
            if (!Players.TryGetValue(kind, out var p)) { Players[kind] = p = new SoundPlayer(new MemoryStream(AlarmTones.Wav(kind))); p.Load(); }
            p.Play();
        }
        catch { /* no sound device: the banner still shows */ }
    }
}

/// <summary>Which alarms are on and where they go off.</summary>
public sealed class AlarmsWindow : RtDialog
{
    private readonly List<Func<bool>> _read = new();

    public AlarmsWindow(AlarmSettings now) : base("Alarms", 560)
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<AlarmSettings>(System.Text.Json.JsonSerializer.Serialize(now))!;
        Result = s;
        Para("They go off on any screen while the car is connected, with a sound and a banner across the top.");
        void Line(AlarmKind kind, string name, bool on, Action<bool> setOn, params (string Before, double Value, string Unit, double Min, double Max, Action<double> Set)[] limits)
        {
            var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) }); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var box = new CheckBox { Content = name, IsChecked = on, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
            g.Children.Add(box);
            var stack = new StackPanel();
            if (limits.Length == 0) stack.Children.Add(Ui.Text("Flex fuel lost its sensor, or found more ethanol than the tune allows", "Muted", wrap: true).With(0, 5, 10));
            foreach (var l in limits)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 3) };
                var t = new TextBox { Width = 62, Height = 26, Text = l.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) };
                row.Children.Add(Ui.Text(l.Before, "Muted").With(0, 0, 7)); row.Children.Add(t); row.Children.Add(Ui.Text(l.Unit, "Muted").With(7));
                stack.Children.Add(row);
                _read.Add(() =>
                {
                    bool good = double.TryParse(t.Text.Replace(',', '.').Replace('−', '-'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= l.Min && v <= l.Max;
                    t.BorderBrush = Ui.B(good ? "Line" : "Bad");
                    t.ToolTip = good ? null : $"A number from {l.Min:0.##} to {l.Max:0.##}";
                    if (good) l.Set(v);
                    return good;
                });
            }
            _read.Add(() => { setOn(box.IsChecked == true); return true; });
            Grid.SetColumn(stack, 1); g.Children.Add(stack);
            var hear = new Button { Content = "Hear it", VerticalAlignment = VerticalAlignment.Top }; hear.Click += (_, _) => AlarmService.Play(kind);
            Grid.SetColumn(hear, 2); g.Children.Add(hear);
            Body.Children.Add(g);
        }
        Line(AlarmKind.Knock, "Knock", s.Knock, v => s.Knock = v, ("Timing pulled past", s.KnockDeg, "°", -15, -0.3, v => s.KnockDeg = v));
        Line(AlarmKind.Lean, "Lean fuel", s.Lean, v => s.Lean = v, ("Under load, above", s.LeanAfr, "AFR (gasoline scale)", 10, 16, v => s.LeanAfr = v));
        Line(AlarmKind.Boost, "High boost", s.Boost, v => s.Boost = v, ("Above", s.BoostPsi, "psi, or 4 psi over target", 5, 60, v => s.BoostPsi = v));
        Line(AlarmKind.Heat, "Heat", s.Heat, v => s.Heat = v, ("Coolant from", s.CoolantF, "°F", 180, 280, v => s.CoolantF = v), ("Oil from", s.OilF, "°F", 200, 340, v => s.OilF = v), ("Intake air under load from", s.IntakeF, "°F", 80, 300, v => s.IntakeF = v));
        Line(AlarmKind.Ethanol, "Ethanol", s.Ethanol, v => s.Ethanol = v);
        var sound = new CheckBox { Content = "Play a sound", IsChecked = s.Sound, Margin = new Thickness(0, 10, 0, 4) };
        var mark = new CheckBox { Content = "Put a marker in the log when one goes off", IsChecked = s.MarkLog };
        Body.Children.Add(sound); Body.Children.Add(mark);
        Body.Children.Add(Ui.Text("A car without a turbo runs leaner at full throttle, so its fuel alarm goes off 1 AFR later. An alarm needs its channel to be logged: see Channels.", "Faint", 12, wrap: true).With(0, 12));
        AddButton("Cancel", () => DialogResult = false).IsCancel = true;
        AddButton("Save", () =>
        {
            bool ok = true;
            foreach (var r in _read) ok &= r();
            if (!ok) return;
            s.Sound = sound.IsChecked == true; s.MarkLog = mark.IsChecked == true;
            DialogResult = true;
        }, primary: true).IsDefault = true;
    }

    public AlarmSettings Result { get; }
}
