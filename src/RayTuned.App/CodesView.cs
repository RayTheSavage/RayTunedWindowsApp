using System.Windows;
using System.Windows.Controls;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Trouble codes: read and clear.</summary>
public sealed class CodesView : DockPanel, IWorkspace
{
    private readonly MainWindow _main;
    private readonly Button _read = new() { Content = "Read codes", Style = Ui.S("Primary") }, _clear = new() { Content = "Clear codes…", IsEnabled = false }, _copy = new() { Content = "Copy", IsEnabled = false };
    private readonly TextBlock _state = Ui.Text("", "Muted", wrap: true);
    private readonly StackPanel _out = new() { Margin = new Thickness(18, 4, 18, 18), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
    private DtcScan? _scan;
    private bool _busy;

    public CodesView(MainWindow main)
    {
        _main = main;
        Background = Ui.B("Bg");
        var head = new StackPanel { Margin = new Thickness(18, 14, 18, 8) };
        head.Children.Add(Ui.Text("Trouble codes", size: 17, bold: true));
        head.Children.Add(_state.With(0, 3, 0, 10));
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Children.Add(_read); bar.Children.Add(_clear.With(6)); bar.Children.Add(_copy.With(6));
        head.Children.Add(bar);
        SetDock(head, Dock.Top);
        Children.Add(head);
        Children.Add(new ScrollViewer { Content = _out, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _read.Click += async (_, _) => await ReadAsync();
        _clear.Click += async (_, _) => await ClearAsync();
        _copy.Click += (_, _) => { try { Clipboard.SetText(string.Join("\n", _scan!.Codes.Select(c => $"{c.Code}  {c.KindLabel}  {c.Description}"))); } catch { } };
        main.Connection.Changed += () => { if (!main.Connection.IsConnected && !_busy) { _scan = null; _out.Children.Clear(); } Update(); };
        Update();
    }

    public void Shown() => Update();

    private void Update()
    {
        bool on = _main.Connection.IsConnected && !_busy;
        _read.IsEnabled = on;
        _clear.IsEnabled = on && _scan != null;
        _copy.IsEnabled = _scan?.Codes.Count > 0;
        if (!_main.Connection.IsConnected) Say("Connect to the car to read its codes.");
        else if (_scan == null && !_busy) Say("Reads stored, pending and permanent codes from the engine computer.");
    }

    private void Say(string s, string color = "Muted") { _state.Text = s; _state.Foreground = Ui.B(color); }

    public async Task ReadAsync()
    {
        if (_main.Connection.Session is not { } session || _busy) return;
        _busy = true;
        Update();
        Say("Reading…");
        try
        {
            using (await _main.Log.PauseAsync("reading codes")) _scan = await TroubleCodes.ScanAsync(session.Ecu);
            Render();
        }
        catch (Exception ex) { _scan = null; _out.Children.Clear(); Say("Couldn't read the codes. " + ex.Message, "Bad"); Journal.Add("Couldn't read the codes: " + ex.Message); }
        finally { _busy = false; Update(); }
    }

    private async Task ClearAsync()
    {
        if (_main.Connection.Session is not { } session || _busy) return;
        if (!Ui.Ask(_main, "Clear all codes?", "This clears the stored codes, the check-engine light and the readiness monitors. The car needs a few drives before it will pass an emissions check again. Clearing doesn't fix the cause.\n\nRead and note the codes first. Ignition on, engine off.", "Clear codes", danger: true)) return;
        _busy = true;
        Update();
        Say("Clearing…");
        try
        {
            using (await _main.Log.PauseAsync("clearing codes"))
            {
                bool ok = await TroubleCodes.ClearAsync(session.Ecu);
                await Task.Delay(400);
                _scan = await TroubleCodes.ScanAsync(session.Ecu);
                Render();
                if (!ok) Say("The ECU didn't accept the clear request. Check the ignition is on and the engine is off.", "Bad");
                else if (_scan.Codes.Count > 0) Say("Cleared, but these came back or can't be cleared by hand. Permanent codes go away once the ECU sees the fault is fixed.", "Warn");
                else Say("Cleared. No codes now.", "Ok");
            }
        }
        catch (Exception ex) { Say("Couldn't clear the codes. " + ex.Message, "Bad"); Journal.Add("Couldn't clear the codes: " + ex.Message); }
        finally { _busy = false; Update(); }
    }

    private void Render()
    {
        _out.Children.Clear();
        var s = _scan!;
        string missing = s.NotAnswered.Count > 0 ? $" The ECU didn't answer for {string.Join(" or ", s.NotAnswered.Select(k => k.ToString().ToLowerInvariant()))} codes." : "";
        Say(s.Codes.Count == 0 ? "No codes." + missing : $"{s.Codes.Count} code{(s.Codes.Count == 1 ? "" : "s")}.{missing}", s.NotAnswered.Contains(DtcKind.Stored) ? "Warn" : s.Codes.Count == 0 ? "Ok" : "Text");
        foreach (var c in s.Codes)
        {
            var g = new Grid();
            foreach (var w in new[] { new GridLength(86), new GridLength(1, GridUnitType.Star), GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var code = Ui.Text(c.Code, size: 15, bold: true); code.FontFamily = Ui.Mono; g.Children.Add(code);
            var d = Ui.Text(c.Description, wrap: true); Grid.SetColumn(d, 1); g.Children.Add(d);
            string tone = c.Kind == DtcKind.Pending ? "Warn" : "Bad";
            var tag = new Border { Background = Ui.B(tone + "Soft"), CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = Ui.Text(c.KindLabel, tone, 11.5, true) };
            Grid.SetColumn(tag, 2); g.Children.Add(tag);
            _out.Children.Add(new Border { Style = Ui.S("CardBox"), Child = g, Margin = new Thickness(0, 0, 0, 6), MinWidth = 640 });
        }
    }
}
