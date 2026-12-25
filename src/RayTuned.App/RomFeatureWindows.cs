using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>What the map switching, launch control and rolling launch dialogs have in common: how it works in the car, what hasn't been proven, and turning it on and off.</summary>
public abstract class RomFeatureWindow : RtDialog
{
    protected readonly TuneDocument Doc;
    protected readonly StackPanel State = new();
    /// <summary>It was turned on here, so its tables are worth showing.</summary>
    public bool TurnedOn { get; private set; }

    protected RomFeatureWindow(TuneDocument doc, string title, double width) : base(title, width) => Doc = doc;

    protected void InTheCar(params (string What, string How)[] lines)
    {
        Body.Children.Add(Ui.Text("In the car", "Muted", 11.5, true).With(0, 6, 0, 3));
        foreach (var (what, how) in lines)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            var n = Ui.Text(what, "Muted"); n.VerticalAlignment = VerticalAlignment.Top; g.Children.Add(n);
            var h = Ui.Text(how, wrap: true); Grid.SetColumn(h, 1); g.Children.Add(h);
            Body.Children.Add(g);
        }
    }

    protected void Warn(string text)
    {
        Body.Children.Add(new Border
        {
            Background = Ui.B("WarnSoft"), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 12, 0, 12),
            Child = Ui.Text(text, "Warn", wrap: true),
        });
        Body.Children.Add(State);
    }

    protected void Say(string text, string color = "Text") => State.Children.Add(Ui.Text(text, color, wrap: true).With(0, 4, 0, 6));

    /// <summary>Starts the changing part of the dialog again. False if there's nothing to set up here, and it has said why.</summary>
    protected bool Begin(AddedCode code)
    {
        State.Children.Clear();
        Buttons.Children.Clear();
        AddButton("Close", () => DialogResult = TurnedOn).IsCancel = true;
        if (Doc.StateOf(code) == FeatureState.On) return true;
        if (Doc.WhyNot(code) is not { } no) return true;
        Say(no, Doc.CanEdit ? "Bad" : "Muted");
        return false;
    }

    protected void TurnOnButton(Action act) => AddButton("Turn on", () => Try(() => { act(); TurnedOn = true; DialogResult = true; }), primary: true).IsDefault = true;

    protected void TurnOffButton(string question, string what, Action act, Action again)
    {
        var off = new Button { Content = "Turn off…", MinWidth = 90, IsEnabled = Doc.CanEdit }.With(8);
        off.Click += (_, _) =>
        {
            if (!Ui.Ask(this, question, what + "\n\nCtrl+Z brings it back until you close the tune.", "Turn off", danger: true)) return;
            Try(() => { act(); TurnedOn = false; again(); });
        };
        Buttons.Children.Insert(0, off);
    }

    protected void Try(Action act)
    {
        try { act(); }
        catch (InvalidOperationException e) { Ui.Tell(this, "Nothing was changed", e.Message); }
    }

    /// <summary>A box for an engine speed, with the range that works in this tune beside it.</summary>
    protected TextBox RpmBox(StackPanel into, FrameworkElement label, double value)
    {
        var box = new TextBox { Width = 72, Height = 28, Text = value.ToString("0", CultureInfo.InvariantCulture), IsEnabled = Doc.CanEdit };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        label.Width = 120; label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label); row.Children.Add(box);
        row.Children.Add(Ui.Text($"rpm, from {AddedCode.LowestLaunchRpm:N0} to {Doc.Launch!.HighestRpm(Doc.Work):N0}", "Muted").With(8));
        into.Children.Add(row);
        return box;
    }

    /// <summary>The tick that lets a phone set the launch rpm, and what it means.</summary>
    protected CheckBox PhoneTick(StackPanel into)
    {
        var tick = new CheckBox { Content = "Let a phone set the launch rpm", IsChecked = Doc.PhoneRpm, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 5, 0, 3) };
        into.Children.Add(tick);
        return tick;
    }

    protected static string PhoneNote(AddedCode code) => $"A phone app that supports it can then pick another one{(code is MapSwitching ? " for each map" : "")}, from {AddedCode.LowestPhoneRpm:N0} to {AddedCode.HighestPhoneRpm:N0} rpm, without writing the ROM again. {code.PhoneTried}";

    /// <summary>What's in the box. Anything that isn't a number comes back as 0, which is out of range.</summary>
    protected static double Rpm(TextBox box) => double.TryParse(box.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
}

/// <summary>What launch control and rolling launch have in common: the launch rpm, flat-foot shift if it's wanted, and turning it on and off.</summary>
public abstract class LaunchCodeWindow : RomFeatureWindow
{
    protected LaunchCodeWindow(TuneDocument doc, string title, double width) : base(doc, title, width) { }

    protected abstract LaunchCode Code { get; }
    protected abstract void Set(LaunchSettings? settings, bool phone);
    /// <summary>Said under the boxes before it's turned on.</summary>
    protected abstract string Before { get; }
    protected abstract string OffWarning { get; }

    protected void Fill()
    {
        if (!Begin(Code)) return;
        bool on = Doc.Added == Code;
        var now = Doc.Added is LaunchCode had ? had.Read(Doc.Work) : new LaunchSettings(4000);
        var rpm = RpmBox(State, Ui.Text("Launch rpm"), now.Rpm);
        var flat = new CheckBox { Content = "Flat-foot shift", IsChecked = now.FlatFootRpm != null, IsEnabled = Doc.CanEdit };
        var flatRpm = RpmBox(State, flat, now.FlatFootRpm ?? 4500);
        void Show() => flatRpm.IsEnabled = Doc.CanEdit && flat.IsChecked == true;
        flat.Checked += (_, _) => Show(); flat.Unchecked += (_, _) => Show();
        Show();
        var phone = Code.CanHavePhone ? PhoneTick(State) : null;
        if (phone != null) Say(PhoneNote(Code), "Muted");
        LaunchSettings Wanted() => new(Rpm(rpm), flat.IsChecked == true ? Rpm(flatRpm) : null);
        if (!on)
        {
            Say(Before, "Muted");
            TurnOnButton(() => Set(Wanted(), phone?.IsChecked == true));
            return;
        }
        Say($"It's on. The other settings are in the {Code.Folder} folder in the table list.", "Muted");
        TurnOffButton($"Turn off {Code.Name.ToLowerInvariant()}?", OffWarning, () => Set(null, false), Fill);
        var save = AddButton("Apply", () => Try(() => { Set(Wanted(), phone?.IsChecked == true); DialogResult = true; }), primary: true);
        save.IsDefault = true; save.IsEnabled = Doc.CanEdit;
    }
}

/// <summary>Launch control on its own.</summary>
public sealed class LaunchControlWindow : LaunchCodeWindow
{
    public LaunchControlWindow(TuneDocument doc) : base(doc, "Launch control", 560)
    {
        Para("Holds the engine at the rpm you pick while you wait to launch. It's for cars with a manual gearbox.", false);
        InTheCar(("Launch", "Stopped, clutch in, foot flat. Let the clutch out to go."),
            ("Flat-foot shift", "If you turn it on: while driving, keep your foot flat and push the clutch in to change gear."));
        Warn($"{Code.Tried} It adds very little code. {Code.IfItFails}");
        Fill();
    }

    protected override LaunchCode Code => Doc.Launch!;
    protected override void Set(LaunchSettings? settings, bool phone) => Doc.SetLaunchControl(settings);
    protected override string Before => "This cuts fuel to hold the rpm and doesn't build extra boost. The launch control in rolling launch and in map switching does.";
    protected override string OffWarning => "The launch settings are removed from this tune. Everything else stays as it is.";
}

/// <summary>Rolling launch, with the launch control and flat-foot shift that come with it.</summary>
public sealed class RollingLaunchWindow : LaunchCodeWindow
{
    public RollingLaunchWindow(TuneDocument doc) : base(doc, "Rolling launch", 600)
    {
        Para("Builds boost while you're already moving, then lets it go. It comes with launch control that builds boost too, and flat-foot shift. It's for cars with a manual gearbox.", false);
        InTheCar(("Rolling launch", "In gear between 25 and 110 mph, hold the cruise Cancel button and floor it. The engine stays at that rpm and builds boost. Let go of Cancel for full power."),
            ("It ends by itself", "When you brake, push the clutch in or lift off. It also ends after 5 seconds, and if your foot is still down then, full power comes back at once. To use it again, let go of Cancel first."),
            ("Launch", "Stopped, clutch in, foot flat. It holds the launch rpm and pulls timing to build boost."),
            ("Flat-foot shift", "If you turn it on: while driving, keep your foot flat and push the clutch in to change gear."));
        Warn($"{Code.Tried} It cuts all four cylinders at once while the car is in gear, so it jerks. That's hard on the clutch, gearbox and axles. {Code.IfItFails}");
        Fill();
    }

    protected override LaunchCode Code => Doc.Rolling!;
    protected override void Set(LaunchSettings? settings, bool phone) => Doc.SetRollingLaunch(settings, phone);
    protected override string Before => (Doc.LaunchOn ? "It takes the place of the launch control that's on now, and keeps its settings. " : "") + "The boost targets, speeds and time limits are tables you can change once it's on.";
    protected override string OffWarning => "Rolling launch, launch control and their settings are removed from this tune. Everything else stays as it is.";
}

/// <summary>Map switching, with the launch control, rolling launch and flat-foot shift that come with it: what they do, turning them on and off, and copying one map to another.</summary>
public sealed class MapSwitchingWindow : RomFeatureWindow
{
    private const string LastMap = "Start on the last map used", LastMapNote = "If you tick this, the rev counter shows the map at every start. Check it after you change fuel, because the car starts on the map you left it on.";

    public MapSwitchingWindow(TuneDocument doc) : base(doc, "Map switching and launch control", 600)
    {
        var m = doc.MapSwitching!;
        Para($"Puts {m.Maps} maps in the ECU, so you can change between them from the driver's seat. It also adds launch control that builds boost, flat-foot shift, and rolling launch if you want it. It's for cars with a manual gearbox.", false);
        InTheCar(("Change the map", "Stopped, with the engine running and your foot off the gas, hold the cruise Cancel button. The rev counter jumps to the new map's number: 1,000 rpm for map 1, 2,000 for map 2" + (m.Maps > 2 ? ", and so on." : ".")),
            ("See the map", "Tap Cancel while stopped. The engine always starts on map 1, unless you tick the option below."),
            ("Launch", "Stopped, clutch in, foot flat. It holds the launch rpm and pulls timing to build boost."),
            ("Rolling launch", "If you turn it on: in gear between 25 and 110 mph, hold Cancel and floor it to build boost, then let go of Cancel. It ends by itself after 5 seconds, and full power comes back at once. It may jerk hard."),
            ("Flat-foot shift", "While driving, keep your foot flat and push the clutch in to change gear."));
        Warn($"{m.Tried} {m.IfItFails}");
        Fill();
    }

    private void Fill()
    {
        var m = Doc.MapSwitching!;
        if (!Begin(m)) return;
        if (!Doc.MapsOn)
        {
            Say($"It's off. Turning it on copies this tune's tables to {m.OtherMaps}, so {(m.Maps == 2 ? "both" : $"all {m.Maps}")} start the same. Ctrl+Z undoes it.");
            if (Doc.Added is LaunchCode now) Say($"It takes the place of the {now.Name.ToLowerInvariant()} that's on now, and keeps its settings.");
            TextBox? rpm = Doc.Launch == null ? null : RpmBox(State, Ui.Text("Launch rpm"), Doc.Added is LaunchCode had ? had.Read(Doc.Work).Rpm : 4000);
            if (rpm != null) Say("Every map starts with this launch rpm. You can change each one later.", "Muted");
            var rolling = new CheckBox { Content = "Rolling launch", IsChecked = Doc.RollingOn, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 3, 0, 5) };
            State.Children.Add(rolling);
            var last = new CheckBox { Content = LastMap, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 3, 0, 5) };
            State.Children.Add(last);
            Say(LastMapNote, "Muted");
            var app = m.CanHavePhone ? PhoneTick(State) : null;
            if (app != null) Say(PhoneNote(m), "Muted");
            TurnOnButton(() => Doc.SetMapSwitching(true, rpm == null ? null : Rpm(rpm), rolling.IsChecked == true, last.IsChecked == true, app?.IsChecked == true));
            return;
        }
        Say($"It's on. The tables you already know are map 1. {(m.Maps == 2 ? "Map 2 has its own folder" : $"Maps 2 to {m.Maps} have their own folders")} in the table list, and the launch settings are under {MapSwitching.Category}.");
        Say("Each map has its own boost, torque, timing and fuel tables. The rev limit, MAF scaling, injectors and cam timing are shared, and so is what the ECU has learned about knock. Don't use maps for different fuels without allowing for that.", "Muted");
        var roll = new CheckBox { Content = "Rolling launch", IsChecked = Doc.RollingWorks, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 3, 0, 3) };
        roll.Click += (_, _) => Try(() => Doc.SetMapRolling(roll.IsChecked == true));
        State.Children.Add(roll);
        var start = new CheckBox { Content = LastMap, IsChecked = Doc.StartsOnLastMap, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 3, 0, 3) };
        start.Click += (_, _) => Try(() => Doc.SetStartOnLastMap(start.IsChecked == true));
        State.Children.Add(start);
        Say(LastMapNote, "Muted");
        if (m.CanHavePhone)
        {
            var phone = PhoneTick(State);
            phone.Click += (_, _) => { bool before = Doc.OnePhoneRpm; Try(() => Doc.SetPhoneRpm(phone.IsChecked == true)); if (before) Fill(); };
            if (Doc.OnePhoneRpm)
            {
                Say("In this tune the phone sets one launch rpm for all maps. It can have one for each map now. The phone app has to support that too, so update it first.", "Muted");
                var each = new Button { Content = "Give each map its own", IsEnabled = Doc.CanEdit, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 8) };
                each.Click += (_, _) => { Try(() => Doc.SetPhoneRpm(true)); Fill(); };
                State.Children.Add(each);
            }
            else Say(PhoneNote(m), "Muted");
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        ComboBox Pick(int at) { var c = new ComboBox { Width = 90, IsEnabled = Doc.CanEdit }; for (int i = 1; i <= m.Maps; i++) c.Items.Add($"Map {i}"); c.SelectedIndex = at; return c; }
        var from = Pick(0); var to = Pick(1);
        var copy = new Button { Content = "Copy", IsEnabled = Doc.CanEdit }.With(10);
        var done = Ui.Text("", "Ok").With(12);
        row.Children.Add(Ui.Text("Copy all of").With(0, 0, 8)); row.Children.Add(from); row.Children.Add(Ui.Text("to").With(8, 0, 8)); row.Children.Add(to); row.Children.Add(copy); row.Children.Add(done);
        void Check() { copy.IsEnabled = Doc.CanEdit && from.SelectedIndex != to.SelectedIndex; done.Text = ""; }
        from.SelectionChanged += (_, _) => Check(); to.SelectionChanged += (_, _) => Check();
        copy.Click += (_, _) => Try(() => { Doc.CopyMap(from.SelectedIndex + 1, to.SelectedIndex + 1); done.Text = $"Map {to.SelectedIndex + 1} now matches map {from.SelectedIndex + 1}."; });
        State.Children.Add(row);
        TurnOffButton("Turn off map switching?", $"{(m.Maps == 2 ? "Map 2" : $"Maps 2 to {m.Maps}")} and the launch settings are removed from this tune. Map 1 stays as it is.", () => Doc.SetMapSwitching(false), Fill);
    }
}

/// <summary>Boost by gear. There's nothing to turn on: it says how the factory's table works and what boost its numbers come to, and opens it.</summary>
public sealed class BoostByGearWindow : RtDialog
{
    public BoostByGearWindow(TuneDocument doc) : base(GearTorque.Name, 600)
    {
        var limits = doc.GearLimits!;
        Para("Gives you less boost in the gears you pick, so 1st and 2nd don't just spin the tires.", false);
        Para($"Your ECU already has a torque limit for each gear, set too high to do anything. Boost follows torque, so a lower limit means less boost in that gear, and a little less throttle. No code is added to the ROM: {limits.Name} is a table like any other.", false);

        int maps = doc.MapsOn ? doc.MapSwitching!.Maps : 1;
        double[] torque = doc.Values(limits);
        var boost = Enumerable.Range(1, maps).Select(m => torque.Select(t => GearTorque.BoostWith(doc, t, m)?.Max(b => b.Boost)).ToArray()).ToArray();
        string units = doc.Table("Target Boost")?.Codec.Units.Split(' ')[0] ?? "";
        var g = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        foreach (double w in new double[] { 90, 120 }.Concat(Enumerable.Repeat(maps > 1 ? 78.0 : 200, maps))) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        void Cell(int row, int col, string text, string color = "Text")
        {
            while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var t = Ui.Text(text, color).With(0, 2, 0, 2); Grid.SetRow(t, row); Grid.SetColumn(t, col); g.Children.Add(t);
        }
        Cell(0, 0, "Gear", "Muted"); Cell(0, 1, "Torque limit", "Muted");
        for (int m = 0; m < maps; m++) Cell(0, 2 + m, maps > 1 ? $"Map {m + 1}" : "Highest boost target", "Muted");
        for (int r = 0; r < limits.Rows; r++)
        {
            Cell(r + 1, 0, GearTorque.Rows[r]);
            Cell(r + 1, 1, $"{limits.Codec.Format(torque[r])} {limits.Codec.Units}");
            for (int m = 0; m < maps; m++) Cell(r + 1, 2 + m, boost[m][r] is { } b ? $"{b:0.0} {units}" : "–");
        }
        Body.Children.Add(g);
        Para((maps > 1 ? "The boost is the highest each map's Target Boost table asks for with that torque. All maps share the torque limits. " : "The boost is the highest your Target Boost table asks for with that torque. ")
            + "The ECU still adjusts it for intake temperature and altitude, as it always does. Stopped also counts while you pull away, and for a launch.");
        Para("It has worked on one 2020 WRX so far. To see it work, log Target Boost, Engine Speed and Vehicle Speed.");
        AddButton("Close", () => DialogResult = false).IsCancel = true;
        AddButton("Open the table", () => DialogResult = true, primary: true).IsDefault = true;
    }
}
