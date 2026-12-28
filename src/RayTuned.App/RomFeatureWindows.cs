using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>What the map switching, launch control, rolling launch and DAM warning light dialogs have in common: how it works in the car, what hasn't been proven, and turning it on and off.</summary>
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
    protected override string Before => Code.Turbo ? "This cuts fuel to hold the rpm and doesn't build extra boost. The launch control in rolling launch and in map switching does." : "This cuts fuel to hold the rpm. Map switching has the same launch control, with an rpm for each map.";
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

/// <summary>Map switching, with the launch control, rolling launch and flat-foot shift that come with it on a manual car: what they do, turning them on and off, and copying one map to another.</summary>
public sealed class MapSwitchingWindow : RomFeatureWindow
{
    private const string LastMap = "Start on the last map used", LastMapNote = "If you tick this, the rev counter shows the map at every start. Check it after you change fuel, because the car starts on the map you left it on.";

    public MapSwitchingWindow(TuneDocument doc) : base(doc, doc.MapSwitching!.Automatic ? "Map switching" : "Map switching and launch control", 600)
    {
        var m = doc.MapSwitching!;
        Para($"Puts {m.Maps} maps in the ECU, so you can change between them from the driver's seat. " + (m.Automatic ? $"This is the version for a car with {m.Gearbox}. {m.NoLaunch}" : m.Turbo ? "It also adds launch control that builds boost, flat-foot shift, and rolling launch if you want it. It's for cars with a manual gearbox." : "It also adds launch control and flat-foot shift, with their own settings for each map. It's for cars with a manual gearbox."), false);
        var lines = new List<(string, string)> { ("Change the map", "Stopped, with the engine running and your foot off the gas, hold the cruise Cancel button. The rev counter jumps to the new map's number: 1,000 rpm for map 1, 2,000 for map 2" + (m.Maps > 2 ? ", and so on." : ".")),
            ("See the map", "Tap Cancel while stopped. The engine always starts on map 1, unless you tick the option below.") };
        if (!m.Automatic) lines.Add(("Launch", "Stopped, clutch in, foot flat. It holds the launch rpm" + (m.Turbo ? " and pulls timing to build boost." : ". Let the clutch out to go.")));
        if (m.CanRoll) lines.Add(("Rolling launch", "If you turn it on: in gear between 25 and 110 mph, hold Cancel and floor it to build boost, then let go of Cancel. It ends by itself after 5 seconds, and full power comes back at once. It may jerk hard."));
        if (!m.Automatic) lines.Add(("Flat-foot shift", (m.Turbo ? "While" : "If you set an rpm for it once it's on: while") + " driving, keep your foot flat and push the clutch in to change gear."));
        InTheCar(lines.ToArray());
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
            if (m.CanRoll) State.Children.Add(rolling);
            var last = new CheckBox { Content = LastMap, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 3, 0, 5) };
            State.Children.Add(last); Say(LastMapNote, "Muted");
            var app = m.CanHavePhone ? PhoneTick(State) : null;
            if (app != null) Say(PhoneNote(m), "Muted");
            TurnOnButton(() => Doc.SetMapSwitching(true, rpm == null ? null : Rpm(rpm), m.CanRoll ? rolling.IsChecked == true : null, last.IsChecked == true, app?.IsChecked == true));
            return;
        }
        bool flex = Doc.FlexOn;
        string Map(int i) => flex && i == m.Maps ? "Ethanol map" : $"Map {i}";
        string others = flex ? (m.Maps == 2 ? "The ethanol map has its own folder" : $"Maps {string.Join(", ", Enumerable.Range(2, m.Maps - 2))} and the ethanol map have their own folders") : m.Maps == 2 ? "Map 2 has its own folder" : $"Maps 2 to {m.Maps} have their own folders";
        Say($"It's on. The tables you already know are map 1. {others} in the table list, and {(m.Automatic ? "its own" : "the launch")} settings are under {MapSwitching.Category}.");
        Say((m.Turbo ? "Each map has its own boost, torque, timing and fuel tables. The rev limit, MAF scaling, injectors and cam timing are shared" : "Each map has its own torque, timing, fuel and cam tables. The rev limit, MAF scaling and injectors are shared") + ", and so is what the ECU has learned about knock. "
            + (flex ? "Flex fuel is on, so you can't pick the ethanol map with Cancel: the ECU mixes it in by itself." : "Don't use maps for different fuels without allowing for that" + (m.CanHaveFlex ? ", or turn on flex fuel." : ".")), "Muted");
        var roll = new CheckBox { Content = "Rolling launch", IsChecked = Doc.RollingWorks, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 3, 0, 3) };
        roll.Click += (_, _) => Try(() => Doc.SetMapRolling(roll.IsChecked == true));
        if (m.CanRoll) State.Children.Add(roll);
        var start = new CheckBox { Content = LastMap, IsChecked = Doc.StartsOnLastMap, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 3, 0, 3) };
        start.Click += (_, _) => Try(() => Doc.SetStartOnLastMap(start.IsChecked == true));
        State.Children.Add(start); Say(LastMapNote, "Muted");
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
        ComboBox Pick(int at) { var c = new ComboBox { Width = flex ? 110 : 90, IsEnabled = Doc.CanEdit }; for (int i = 1; i <= m.Maps; i++) c.Items.Add(Map(i)); c.SelectedIndex = at; return c; }
        var from = Pick(0); var to = Pick(1);
        var copy = new Button { Content = "Copy", IsEnabled = Doc.CanEdit }.With(10);
        var done = Ui.Text("", "Ok").With(12);
        row.Children.Add(Ui.Text("Copy all of").With(0, 0, 8)); row.Children.Add(from); row.Children.Add(Ui.Text("to").With(8, 0, 8)); row.Children.Add(to); row.Children.Add(copy); row.Children.Add(done);
        void Check() { copy.IsEnabled = Doc.CanEdit && from.SelectedIndex != to.SelectedIndex; done.Text = ""; }
        from.SelectionChanged += (_, _) => Check(); to.SelectionChanged += (_, _) => Check();
        copy.Click += (_, _) => Try(() => { Doc.CopyMap(from.SelectedIndex + 1, to.SelectedIndex + 1); done.Text = $"{(Map(to.SelectedIndex + 1) is ['E', ..] ? "The ethanol map" : Map(to.SelectedIndex + 1))} now matches {(Map(from.SelectedIndex + 1) is ['E', ..] ? "the ethanol map" : $"map {from.SelectedIndex + 1}")}."; });
        State.Children.Add(row);
        TurnOffButton("Turn off map switching?", $"{(flex && m.Maps == 2 ? "The ethanol map" : m.Maps == 2 ? "Map 2" : $"Maps 2 to {m.Maps}")}{(m.Automatic ? $"{(flex ? " and flex fuel" : "")} {(m.Maps == 2 && !flex ? "is" : "are")}" : $"{(flex ? ", flex fuel" : "")} and the launch settings are")} removed from this tune. Map 1 stays as it is.", () => Doc.SetMapSwitching(false), Fill);
    }
}

/// <summary>Flex fuel: where the ethanol content comes from, when the ethanol map mixes in, and turning it on and off. It turns map switching on too.</summary>
public sealed class FlexFuelWindow : RomFeatureWindow
{
    private const int Zeitronix = 0, Mission = 1, OtherBox = 2, LeftTumble = 3, RightTumble = 4, RearO2 = 5, Evap = 6;
    private static readonly string[] Inputs =
    {
        "CAN box: Zeitronix ECA-2 CAN, or Total Racing Products kit", "CAN box: Total Racing Products Mission Control", "CAN box: another one",
        "0–5 V sensor on the left tumble valve wire", "0–5 V sensor on the right tumble valve wire", "0–5 V sensor on the rear O2 wire",
        "0–5 V sensor on the EVAP pressure sensor wire",
    };
    private static EthanolInput InputOf(int i) => i switch { LeftTumble => EthanolInput.LeftTumbleValve, RightTumble => EthanolInput.RightTumbleValve, RearO2 => EthanolInput.RearO2, Evap => EthanolInput.EvapPressure, _ => EthanolInput.Can };
    /// <summary>The ones this car can have, in the order they're listed.</summary>
    private int[] Offered => Enumerable.Range(0, Inputs.Length).Where(i => Doc.MapSwitching!.Takes(InputOf(i))).ToArray();

    public FlexFuelWindow(TuneDocument doc) : base(doc, "Flex fuel", 620)
    {
        var m = doc.MapSwitching!;
        Para($"Reads how much ethanol is in the tank from a sensor you add. The engine gets the fuel that mixture needs, and the ECU mixes in an ethanol map as the content goes up. It's part of map switching: map {m.Maps} becomes the ethanol map, so the Cancel button {(m.Maps == 2 ? "keeps map 1" : $"goes through maps 1 to {m.Maps - 1}")}.", false);
        InTheCar(("See the ethanol", "Tap Cancel while stopped, with the engine running. The rev counter shows the map, then the ethanol content: 1,000 rpm for each 10%, up to 8,000. Without a reading it drops to 0."),
            ("Lost reading", "The fuel amount stays as it was, and the ECU goes back to the map you picked."),
            ("Cold starts", $"Cranking fuel isn't changed. At 30% ethanol it's about 8% short{(m.Turbo ? ". For more than that, raise the Cranking Fuel Pulse Width tables yourself." : ", and at 85% about 29%. For more than 30%, raise the Cranking Fuel Multiplier (RPM) table yourself.")}"));
        Warn($"{MapSwitching.FlexTried} {MapSwitching.IfFlexFails}");
        Fill();
    }

    private void Fill()
    {
        var m = Doc.MapSwitching!;
        if (!Begin(m)) return;
        if (!Doc.FlexOn && Doc.WhyNoFlex() is { } no) { Say(no, Doc.CanEdit ? "Bad" : "Muted"); return; }
        var now = Doc.Flex ?? m.UsualFlex;
        var offered = Offered;
        bool edit = Doc.CanEdit;

        StackPanel Row(string label)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            var l = Ui.Text(label); l.Width = 140; l.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(l);
            State.Children.Add(row);
            return row;
        }
        TextBox Box(StackPanel row, string text, string after, double width = 56)
        {
            var box = new TextBox { Width = width, Height = 28, Text = text, IsEnabled = edit };
            row.Children.Add(box);
            var a = Ui.Text(after, "Muted"); a.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(a.With(6, 0, 14));
            return box;
        }
        static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        var from = Row("Ethanol sensor");
        var input = new ComboBox { Width = 400, IsEnabled = edit };
        foreach (int i in offered) input.Items.Add(Inputs[i]);
        input.SelectedIndex = Array.IndexOf(offered, now.Input switch
        {
            EthanolInput.LeftTumbleValve => LeftTumble, EthanolInput.RightTumbleValve => RightTumble, EthanolInput.RearO2 => RearO2, EthanolInput.EvapPressure => Evap,
            _ => now.Box == CanBox.Zeitronix ? Zeitronix : now.Box == CanBox.MissionControl ? Mission : OtherBox,
        });
        from.Children.Add(input);

        var volts = Row("Sensor voltage");
        var low = Box(volts, N(now.LowVolts), "V at 0% ethanol"); var high = Box(volts, N(now.HighVolts), "V at 100%");
        var message = Row("CAN message");
        var id = Box(message, now.Box.Id.ToString("X3"), "ID"); var at = Box(message, now.Box.Byte.ToString(), "ethanol byte, from 0", 40);
        var worth = Row("One count is");
        var per = Box(worth, N(now.Box.PercentPerCount), "%, and a 0 means"); var zero = Box(worth, N(now.Box.PercentAtZero), "% ethanol");
        var status = Row("Sensor is OK when");
        var statusAt = Box(status, now.Box.StatusByte?.ToString() ?? "", "is the byte, and it holds", 40); var good = Box(status, now.Box.StatusGood.ToString(), "", 40);
        var note = Ui.Text("", "Muted", wrap: true).With(0, 4, 0, 8);
        State.Children.Add(note);

        var mix = Row("Ethanol map");
        var start = Box(mix, now.Start.ToString(), "% starts to mix in", 46); var full = Box(mix, now.Full.ToString(), "% and up, by itself", 46);
        var most = Row("Highest ethanol");
        var limit = Box(most, now.Limit.ToString(), "%. Above it the ECU goes back to the map you picked.", 46);
        Say(m.Turbo ? "The factory fuel system can feed the engine up to about 30% ethanol. Set these higher only if yours has been upgraded." : MapSwitching.FuelNotTested, "Muted");

        void Show()
        {
            int i = offered[input.SelectedIndex];
            volts.Show(i >= LeftTumble); message.Show(i == OtherBox); worth.Show(i == OtherBox); status.Show(i == OtherBox);
            note.Text = i switch
            {
                Zeitronix => "Leave the box on its usual CAN ID, 0EC. It has to be on the same CAN bus as the ECU, and its maker can tell you where to connect it.",
                Mission => "It sends on CAN ID 0E1. It has to be on the same CAN bus as the ECU, and its maker can tell you where to connect it.",
                OtherBox => "For any box that sends the ethanol content in one byte, on an 11-bit ID at 500 kbit/s. Its maker can tell you what the message looks like. If it has no byte that says the sensor is OK, leave that one empty.",
                Evap => "The ethanol sensor takes the place of the pressure sensor in the EVAP leak check pump, and the ECU sees a steady normal pressure there. It can't check the fuel tank for leaks any more, so EVAP codes may come on, and the car may not pass an emissions test. With a CAN box every factory sensor keeps working.",
                RearO2 => "The sensor takes the place of the rear O2 sensor's signal, so the ECU can't check the catalytic converter any more. Codes for the rear O2 sensor or the catalyst may come on, and the car may not pass an emissions test.",
                _ => "The sensor takes the place of that side's tumble valve position signal. The ECU goes by the other side for both, so that one has to stay connected and work.",
            };
        }
        input.SelectionChanged += (_, _) => Show();
        Show();

        FlexSettings Wanted()
        {
            static double Num(TextBox b, string what) => double.TryParse(b.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw new InvalidOperationException($"{what} isn't a number.");
            static int Whole(TextBox b, string what) => int.TryParse(b.Text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var v) ? v : throw new InvalidOperationException($"{what} isn't a whole number.");
            int i = offered[input.SelectedIndex];
            var s = now with
            {
                Input = InputOf(i),
                Start = Whole(start, "Where the ethanol map starts"), Full = Whole(full, "Where the ethanol map is by itself"), Limit = Whole(limit, "The highest ethanol"),
            };
            if (i >= LeftTumble) return s with { LowVolts = Math.Round(Num(low, "The voltage at 0%"), 2), HighVolts = Math.Round(Num(high, "The voltage at 100%"), 2) };
            if (i != OtherBox) return s with { Box = i == Zeitronix ? CanBox.Zeitronix : CanBox.MissionControl };
            if (!int.TryParse(id.Text.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int x)) throw new InvalidOperationException("The CAN ID isn't a hex number, like 0EC.");
            int? check = statusAt.Text.Trim().Length == 0 ? null : Whole(statusAt, "The sensor check byte");
            return s with { Box = new CanBox(x, Whole(at, "The ethanol byte"), Num(per, "What one count is"), Num(zero, "What a 0 means"), check, check == null ? 0 : Whole(good, "What the check byte holds")) };
        }
        if (m.Turbo) Say((!m.Takes(EthanolInput.Can) ? MapSwitching.NoCanBox + " " : "") + "The EGR valve can't be used: it's a stepper motor, so it has no 0–5 V wire.", "Muted");
        if (!Doc.FlexOn)
        {
            Say(Doc.MapsOn ? $"Map {m.Maps} keeps the tables it has now. {(m.Maps == 2 ? "You won't be able to pick it any more." : "You won't be able to pick it with Cancel any more.")} Ctrl+Z undoes it."
                : "Turning it on turns on map switching too. Every map starts as a copy of this tune's tables, so nothing but the fuel changes until you edit the ethanol map. Ctrl+Z undoes it.");
            TurnOnButton(() => Doc.SetFlexFuel(Wanted()));
            return;
        }
        Say($"It's on. The ethanol map's tables are in the Ethanol Map folder in the table list, and the fuel for each ethanol content is under {MapSwitching.FlexFolder}.");
        TurnOffButton("Turn off flex fuel?", $"The fuel goes back to what the injector scaling says, for pump gas. {(m.Maps == 2 ? "Map 2 keeps the ethanol map's tables, but the driver can't pick it until you raise Number of Maps." : $"Map {m.Maps} keeps the ethanol map's tables, so Cancel skips it until you raise Number of Maps.")} Map switching stays on.", () => Doc.SetFlexFuel(null), Fill);
        var save = AddButton("Apply", () => Try(() => { Doc.SetFlexFuel(Wanted()); DialogResult = true; }), primary: true);
        save.IsDefault = true; save.IsEnabled = edit;
    }
}

/// <summary>The DAM warning light: what it says to the driver, turning it on and off, and the starting DAM it needs.</summary>
public sealed class DamLightWindow : RomFeatureWindow
{
    /// <summary>The user wants to go to the table with the starting DAM.</summary>
    public bool ToStart { get; private set; }

    public DamLightWindow(TuneDocument doc) : base(doc, doc.Light!.Name, 560)
    {
        var dam = doc.DamWord;
        Para($"Flashes the check engine light while {dam} is under 1.00, so you know the engine has knocked without watching a log.", false);
        InTheCar(("Flashing", $"{dam} is under 1.00. Lift, and look for the knock in a log. It stops when {dam} is back at 1.00."),
            ("At every start", "It flashes three times once the engine runs, which shows that it works."),
            ("A misfire", $"The car flashes the same light for a bad misfire. Lift then too, and check for codes. Low {dam} doesn't store one."));
        Warn(doc.Light!.Tried(doc.Work));
        Fill();
    }

    private void Fill()
    {
        State.Children.Clear();
        Buttons.Children.Clear();
        AddButton("Close", () => DialogResult = false).IsCancel = true;
        bool on = Doc.LightState == FeatureState.On;
        if (!on && Doc.WhyNoLight() is { } no) { Say(no, Doc.CanEdit ? "Bad" : "Muted"); return; }
        var start = DamLight.AboutStart(Doc);
        Say(start ?? $"This tune starts {Doc.DamWord} at 1.00, so the light only flashes when {Doc.DamWord} drops. Leave {DamLight.StartTableIn(Doc)} at 1.", start == null ? "Muted" : "Warn");
        if (start != null && DamLight.StartIn(Doc) != null) AddButton("Open the table", () => { ToStart = true; DialogResult = true; });
        if (!on) { TurnOnButton(() => Doc.SetDamLight(true)); return; }
        Say("It's on. It has no settings of its own.", "Muted");
        TurnOffButton($"Turn off the {Doc.Light!.Name}?", "The check engine light works the way the factory has it again. Everything else stays as it is.", () => Doc.SetDamLight(false), Fill);
    }
}

/// <summary>Pops and bangs: one pick from Off to Extreme, with what each of them sets beside it.</summary>
public sealed class PopsAndBangsWindow : RomFeatureWindow
{
    public PopsAndBangsWindow(TuneDocument doc) : base(doc, PopsAndBangs.Name, 580)
    {
        bool brz = doc.Pops is BrzPops;
        Para("Keeps the fuel on for a moment after you lift off the gas, and fires it so late that it's still burning when it reaches the exhaust.", false);
        Para($"No code is added to the ROM. A level changes numbers in tables the ECU already has, and Off puts the factory numbers back.{(doc.MapsOn ? " All maps share it." : "")}", false);
        InTheCar(("When it pops", $"Each time you lift all the way off the gas, until the fuel is cut. {(doc.Pops!.Automatic ? "It has to be in Drive or manual mode" : "The car has to be in gear")}{(brz && doc.Pops.Automatic ? "." : " and the engine warm.")} {(brz ? "It doesn't pop in neutral or when the car stands still." : "In neutral it's shorter.")}"),
            ("Slowing down", "The engine holds the car back less until the fuel is cut."),
            ("Cruise control", "Loud and Extreme can also pop when cruise control lets off, such as downhill."));
        Warn($"{doc.Pops!.Wear} {PopsAndBangs.Tried} How loud it gets also depends on your exhaust. Factory catalytic converters make it quieter.");

        var now = doc.PopsNow;
        var no = doc.WhyNoPops();
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        foreach (double w in new double[] { 120, 130, 90, 170 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        void Cell(int row, int col, FrameworkElement what) { while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Grid.SetRow(what, row); Grid.SetColumn(what, col); g.Children.Add(what); }
        string[] heads = { "Level", "Fuel stays on for", "Fired at", "When you lift above" };
        for (int c = 0; c < heads.Length; c++) Cell(0, c, Ui.Text(heads[c], "Muted", 11.5).With(0, 0, 0, 3));
        PopsLevel? picked = now;
        AddButton("Cancel", () => DialogResult = false).IsCancel = true;
        var set = AddButton("Set", () => { if (picked is { } p) Try(() => { Doc.SetPops(p); DialogResult = true; }); }, primary: true);
        (set.IsDefault, set.IsEnabled) = (true, false);
        void Row(int row, PopsLevel level, params string[] what)
        {
            var pick = new RadioButton { Content = level.ToString(), GroupName = "pops", IsChecked = now == level, IsEnabled = no == null, Margin = new Thickness(0, 4, 0, 4) };
            pick.Checked += (_, _) => { picked = level; set.IsEnabled = level != now; };
            Cell(row, 0, pick);
            for (int c = 0; c < what.Length; c++) { var t = Ui.Text(what[c], level == PopsLevel.Off ? "Muted" : "Text"); t.VerticalAlignment = VerticalAlignment.Center; Cell(row, c + 1, t); }
        }
        Row(1, PopsLevel.Off, "Factory", "Factory", "Factory");
        foreach (var (l, i) in doc.Pops!.Levels.Select((l, i) => (l, i))) Row(i + 2, l.Level, $"{l.Seconds:0.0} s", $"{l.Timing}°", $"{l.From:N0} rpm");
        State.Children.Add(g);
        if (no != null) Say(no, doc.CanEdit ? "Bad" : "Muted");
        else if (now == null) Say("These tables have other numbers in this tune, so it has none of the levels. Picking one replaces those numbers.", "Warn");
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
        string Map(int m) => doc.FlexOn && m == maps ? "Ethanol" : $"Map {m}";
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
        for (int m = 0; m < maps; m++) Cell(0, 2 + m, maps > 1 ? Map(m + 1) : "Highest boost target", "Muted");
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
