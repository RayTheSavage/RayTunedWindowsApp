using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RayTuned.App;
using RayTuned.App.Hardware;
using RayTuned.Core;
using static RayTuned.Screens.Program;

namespace RayTuned.Screens;

/// <summary>What a tester meets: a connection that fails, the notes on a real car, a refused write, the report, and a newer version.</summary>
internal static class Beta
{
    private sealed class Releases : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"tag_name\":\"v9.8.7\",\"draft\":false,\"assets\":[{\"name\":\"RayTuned-9.8.7-portable.zip\"}]}]", Encoding.UTF8, "application/json") });
    }

    /// <summary>Presses a button in the next question that has it, and keeps what the question said.</summary>
    private static Func<string?> Press(string button)
    {
        string? said = null;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        t.Tick += (_, _) =>
        {
            foreach (Window w in Application.Current.Windows)
                if (w is AskWindow && ButtonNamed(w, button) is { } b) { t.Stop(); said = string.Join("\n", Find<TextBlock>(w).Select(x => x.Text)); Click(b); return; }
        };
        t.Start();
        return () => said;
    }

    private static bool Shows(DependencyObject root, string text) => Find<TextBlock>(root).Any(x => x.IsVisible && x.Text.Contains(text));
    private static ReportWindow? Report => Application.Current.Windows.OfType<ReportWindow>().SingleOrDefault();

    private const string NotWritten = "Beta: RayTuned hasn't written to";

    /// <summary>A Legacy XT or Outback XT, which can be read but not written: the Flash page says why, before anything is sent. Needs the ROM of one.</summary>
    public static async Task NotYet(MainWindow main, string rom)
    {
        var bytes = File.ReadAllBytes(rom);
        var flashing = new List<string>();   // connecting starts live data, which unlocks the ECU for that, so only what a write sends counts
        var ecu = new SimulatedEcu(() => bytes) { EngineRpm = 0 };
        ecu.Answer = q => { if (q is [0x10, 0x02 or 0x42 or 0x43, ..] or [0x34 or 0x31 or 0xB6 or 0x37, ..]) lock (flashing) flashing.Add(Convert.ToHexString(q)); return null; };
        var cable = (ComboBox)main.FindName("CmbCable");
        var pretend = new AdapterChoice { Name = "Test cable (COM9)", Detail = "", Wired = true, Create = () => new SimulatedTransport(ecu) };
        cable.ItemsSource = new[] { pretend, Adapters.Simulator }; cable.SelectedItem = pretend;
        await main.ConnectAsync();
        main.Go("flash");
        main.Flash.LoadBackupFile(rom);
        main.Flash.UseFile(rom);
        await Until(() => Shows(main.Flash, CalFamily.NoWriteLegacyXt), "not yet: the Flash page says why this car isn't written", 10);
        await Task.Delay(500);
        Check(Find<TextBlock>(main.Flash).Count(x => x.IsVisible && x.Text.Contains(CalFamily.NoWriteLegacyXt)) == 1 && !Shows(main.Flash, NotWritten), "not yet: once, and without a note about trying it");
        Check(new[] { "Write to the car", "Test write" }.All(b => ButtonNamed(main.Flash, b) is not { IsEnabled: true }) && ButtonNamed(main.Flash, "Read from the car") is { IsEnabled: true }, "not yet: it can be read, but not written or test-written");
        await Shot(main, "85-not-yet");
        var said = Press("OK");
        Click(ButtonNamed(main.Flash, "Write the backup back")!);
        await Until(() => said() != null, "not yet: writing the backup back answers", 10);
        Check(said()!.Contains(CalFamily.NoWriteLegacyXt) && !said()!.Contains("This erases"), "not yet: with a no, not a question");
        await main.ConnectAsync();
        Check(flashing.Count == 0 && ecu.WrittenCode().Length == 0, $"not yet: nothing of a write was sent {string.Join(" ", flashing)}");
        main.Go("tune");
    }

    /// <summary>The note about a kind of ECU that hasn't been written in a real car. Needs the ROM of one.</summary>
    public static async Task Note(MainWindow main, string rom)
    {
        var bytes = File.ReadAllBytes(rom);
        var cable = (ComboBox)main.FindName("CmbCable");
        var pretend = new AdapterChoice { Name = "Test cable (COM9)", Detail = "", Wired = true, Create = () => new SimulatedTransport(new SimulatedEcu(() => bytes) { EngineRpm = 0 }) };
        cable.ItemsSource = new[] { pretend, Adapters.Simulator }; cable.SelectedItem = pretend;
        await main.ConnectAsync();
        main.Go("flash");
        await Until(() => Shows(main.Flash, NotWritten), "note: the Flash page says writing isn't proven on this kind of ECU", 10);
        Check(Shows(main.Flash, "Beta: RayTuned hasn't read"), "note: nor reading");
        main.Flash.LoadBackupFile(rom);
        main.Flash.UseFile(rom);
        var write = ButtonNamed(main.Flash, "Write to the car")!;
        await Until(() => write.IsEnabled, "note: it doesn't block the write", 10);
        await Shot(main, "81-beta-write");
        foreach (var button in new[] { "Write to the car", "Write the backup back" })
        {
            var said = Press("Cancel");
            Click(ButtonNamed(main.Flash, button)!);
            await Until(() => said() != null, $"note: {button} asks first", 10);
            Check(said()!.Contains("Beta: RayTuned hasn't written") && said()!.Contains("This erases the engine computer") && !main.Connection.Writing, $"note: {button} starts with the same note, and Cancel writes nothing");
        }
        await main.ConnectAsync();   // connected, so this disconnects
        Check(!Shows(main.Flash, NotWritten), "note: it goes when the car does");
        await ById(main, bytes, rom);
        main.SelectSimulator();
        await main.ConnectAsync();
        await Task.Delay(300);
        Check(main.Connection.IsConnected && !Shows(main.Flash, NotWritten), "note: the simulator doesn't get it");
        await main.ConnectAsync();
        main.Go("tune");
    }

    /// <summary>A car with zeros for a VIN that doesn't say which calibration it has either: the Flash page says how it was found.</summary>
    private static async Task ById(MainWindow main, byte[] bytes, string rom)
    {
        var cal = RomLayout.For(bytes)!.CalId(bytes)!;
        if (EcuIds.ForCalibration(cal) is not { Length: > 0 } id) return;
        var ecu = new SimulatedEcu(() => bytes)
        {
            EngineRpm = 0, NoSsm = true,
            Answer = q => q switch
            {
                [0x09, 0x02] => new byte[] { 0x49, 2, 1 }.Concat(Encoding.ASCII.GetBytes(new string('0', 17))).ToArray(),
                [0x09, 0x04] => new byte[] { 0x7F, 9, 0x12 },
                [0x22, 0xF1, 0x82] => new byte[] { 0x62, 0xF1, 0x82 }.Concat(Convert.FromHexString(id)).ToArray(),
                _ => null,
            },
        };
        var cable = (ComboBox)main.FindName("CmbCable");
        var pretend = new AdapterChoice { Name = "Test cable (COM9)", Detail = "", Wired = true, Create = () => new SimulatedTransport(ecu) };
        cable.ItemsSource = new[] { pretend, Adapters.Simulator }; cable.SelectedItem = pretend;
        await main.ConnectAsync();
        await Until(() => Shows(main.Flash, $"The file matches this ECU's calibration, {cal}, going by its ECU ID."), "no VIN: the file is matched by the ECU ID, and the page says so", 10);
        Check(Shows(main.Flash, $"{cal}, going by its ECU ID") && Shows(main.Flash, "Unknown vehicle") && !Shows(main.Flash, "VIN 000"), "no VIN: so does the ECU card, and zeros aren't shown as a VIN");
        await Shot(main, "82-by-ecu-id");
        await main.ConnectAsync();
    }

    public static async Task Run(MainWindow main, string rom)
    {
        var cable = (ComboBox)main.FindName("CmbCable");
        void Plug(AdapterChoice a) { cable.ItemsSource = new[] { a, Adapters.Simulator }; cable.SelectedItem = a; }

        // ---- the cable doesn't open
        Plug(new AdapterChoice { Name = "Test cable (COM9)", Detail = "", Wired = true, Create = () => throw new IOException("COM9 is already in use.") });
        var said = Press("Report a problem");
        await main.ConnectAsync();
        Check(said()?.Contains("COM9 is already in use") == true, "a failed connection offers a report");
        await Until(() => Report != null, "and the report opens from there", 5);
        var w = Report!;
        Check(w.Report.Contains("Connection: Not connected: COM9 is already in use.") && w.Report.Contains("Cable: Test cable (COM9)") && w.Report.Contains($"RayTuned: {App.App.Version}"), "the report says what failed, with which cable and version");
        Check(w.Report.Contains("Couldn't connect: IOException") && w.Report.Contains("Message: Couldn't connect."), "and what RayTuned did last");
        w.What = "I selected Connect with the ignition on.\nMy VIN is JF1VA1C60L9812345.";
        Check(w.Report.Contains("I selected Connect") && !w.Report.Contains("JF1VA1C60L9812345"), "a VIN that's typed in is taken out");
        await Shot(w, "80-report");
        Check(Find<TextBox>(w).Any(t => t.IsReadOnly && t.Text == w.Report), "all of it is on the screen");
        w.Close();
        ReportWindow.Open(main); ReportWindow.Open(main);
        Check(Application.Current.Windows.OfType<ReportWindow>().Count() == 1, "there's one report window at a time");
        Report!.Close();

        // ---- a pretend cable that isn't marked as the simulator, so the app takes it for a real car
        var bytes = File.ReadAllBytes(rom);
        var ecu = new SimulatedEcu(() => bytes) { EngineRpm = 0 };
        var vin = ecu.ReportedVin;
        Plug(new AdapterChoice { Name = "Test cable (COM9)", Detail = "", Wired = true, Create = () => new SimulatedTransport(ecu) });
        await main.ConnectAsync();
        Check(main.Connection.IsConnected && !main.Connection.Simulated, "the pretend car connects as a real one");
        main.Go("flash");
        await Until(() => ButtonNamed(main.Flash, "Write to the car") != null, "the Flash page opens", 10);
        main.Flash.LoadBackupFile(rom);
        main.Flash.UseFile(rom);
        var write = ButtonNamed(main.Flash, "Write to the car")!;
        await Until(() => write.IsEnabled, "the car can be written", 10);
        Check(!Shows(main.Flash, "Beta: RayTuned"), "there's no note about this one, which has been read and written in a real car");
        said = Press("Cancel");
        Click(write);
        await Until(() => said() != null, "the write asks first", 10);
        Check(!said()!.Contains("Beta: RayTuned") && said()!.Contains("This erases the engine computer") && !main.Connection.Writing, "nor in the question, and Cancel writes nothing");
        said = Press("Cancel");
        Click(ButtonNamed(main.Flash, "Write the backup back")!);
        await Until(() => said() != null, "writing the backup back asks too", 10);
        Check(!said()!.Contains("Beta: RayTuned") && !main.Connection.Writing, "without a note as well");

        // ---- the ECU refuses
        Check(ButtonNamed(main.Flash, "Report a problem") == null, "there's no report button before anything has gone wrong");
        ecu.RejectKey = true;
        Click(ButtonNamed(main.Flash, "Test write")!);
        await Until(() => ButtonNamed(main.Flash, "Report a problem") != null, "a refused test write offers a report", 60);
        await Shot(main, "82-beta-refused");
        Click(ButtonNamed(main.Flash, "Read from the car")!);
        await Until(() => Find<Button>(main.Flash).Count(b => b.IsVisible && b.Content as string == "Report a problem…") == 2, "so does a refused read", 60);
        Click(ButtonNamed(main.Flash, "Report a problem")!);
        w = Report!;
        Check(w.Report.Contains("Test write of") && w.Report.Contains("Failed: ") && w.Report.Contains("Reading the ROM. RayTuned") && w.Report.Contains("The read failed: "), "the report has every step of both");
        Check(w.Report.Contains("Calibration: " + main.Connection.Info!.CalId) && w.Report.Contains("Connection: Connected") && w.Report.Contains("Car: "), "and the car they happened on");
        await Shot(w, "83-report-write");
        var files = Directory.GetFiles(AppPaths.DataRoot, "*.txt").Select(File.ReadAllText).ToList();
        Check(files.Count >= 2 && !w.Report.Contains(vin) && files.All(t => !t.Contains(vin)), "the car's VIN isn't in the report, nor in the files it's made from");
        w.Close();
        ecu.RejectKey = false;

        await main.ConnectAsync();   // connected, so this disconnects
        ReportWindow.Open(main);
        Check(Report!.Report.Contains("connected earlier") && Report.Report.Contains("Calibration: "), "after disconnecting, the report still knows the car");
        Report.Close();
        main.SelectSimulator();
        await main.ConnectAsync();
        await Task.Delay(300);
        await main.ConnectAsync();
        Plug(new AdapterChoice { Name = "Test cable (COM9)", Detail = "", Wired = true, Create = () => throw new IOException("COM9 is already in use.") });
        said = Press("OK");
        await main.ConnectAsync();
        ReportWindow.Open(main);
        Check(said() != null && !Report!.Report.Contains("\nCar: ") && !Report.Report.Contains("\nCalibration: "), "after the simulator, a failed connection doesn't put the simulator's car in the report");
        Report!.Close();

        // ---- a newer RayTuned
        var notice = (Button)main.FindName("StUpdate");
        Check(!notice.IsVisible, "no notice when there's nothing newer");
        using var net = new HttpClient(new Releases());
        await main.CheckUpdatesAsync(now: true, net);
        Check(notice.IsVisible && notice.Content as string == "RayTuned 9.8.7 is out", "a newer version is named at the bottom of the window");
        main.Go("options"); main.Options.ScrollToEnd();
        await Task.Delay(200);
        Check(Shows(main.Options, "RayTuned 9.8.7 is out"), "and under Options");
        await Shot(main, "84-options-testers");
        Settings.Current.UpdateFound = App.App.Version;
        Check(MainWindow.NewVersion == null, "it goes away once that version is running");
        var doc = main.Tune.Session!.Doc;
        while (doc.CanUndo) doc.Undo();
        doc.MarkSaved();
        main.Close();
    }
}
