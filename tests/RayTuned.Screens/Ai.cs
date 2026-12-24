using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using RayTuned.App;
using RayTuned.Core;

namespace RayTuned.Screens;

/// <summary>The AI helper from end to end: turned on in Options, asked by the real connector the way an AI app would, and a change reviewed and put in the tune.</summary>
static class Ai
{
    private static void Check(bool ok, string what) => Program.Check(ok, what);

    /// <summary>The connector as an AI app runs it: RayTuned.exe in the background, a line of JSON in and one out.</summary>
    internal sealed class Connector : IDisposable
    {
        private readonly Process _p;
        private int _id;

        public Connector()
        {
            _p = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "RayTuned.exe"), AiConnector.Argument)
            { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 })!;
        }

        public async Task<JsonElement> Send(string method, object? p = null)
        {
            await _p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++_id, method, @params = p ?? new { } }));
            await _p.StandardInput.FlushAsync();
            var line = await _p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            return JsonDocument.Parse(line!).RootElement.GetProperty("result");
        }

        /// <summary>The code at the end of the guide.</summary>
        public string Code = "";

        public async Task<(string Text, bool Error)> Call(string tool, object? args = null)
        {
            var a = JsonSerializer.SerializeToNode(args ?? new { })!;
            if (tool == "propose_change") a["guide_code"] = Code;
            var r = await Send("tools/call", new { name = tool, arguments = a });
            return (r.GetProperty("content")[0].GetProperty("text").GetString()!, r.TryGetProperty("isError", out var e) && e.GetBoolean());
        }

        /// <summary>Hangs up, as an AI app does when it closes. True if the connector then ends by itself.</summary>
        public bool End() { _p.StandardInput.Close(); return _p.WaitForExit(5000) && _p.ExitCode == 0; }
        public void Dispose() { if (!_p.HasExited) _p.Kill(); _p.Dispose(); }
    }

    public static async Task Run(MainWindow main, TuneDocument doc)
    {
        using var ai = new Connector();
        var hello = await ai.Send("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } });
        Check(hello.GetProperty("serverInfo").GetProperty("title").GetString() == "RayTuned", "AI: RayTuned.exe answers an AI app with no window");
        Check(await ai.Call("tune_summary") is { Error: true } off && off.Text.Contains("turned off"), "AI: nothing is given out until it's turned on");

        // Options
        main.Go("options");
        var home = Path.Combine(AppPaths.DataRoot, "home");
        OptionsView.Home = home;
        Settings.Current.Ai.Agreed = true;
        main.Options.TurnAi(true);
        main.Options.AddToAntigravity();
        Check(!Directory.Exists(home), "AI: nothing is made for an app that isn't there");
        Directory.CreateDirectory(Path.Combine(home, ".gemini"));
        main.Options.AddToAntigravity();
        Check(AiSetup.Has(AiSetup.AntigravityFile(home), AiLink.Exe), "AI: one click puts RayTuned in Antigravity's settings");
        var notes = Path.Combine(AppPaths.DataRoot, "my-car.md");
        File.WriteAllText(notes, "Rev 3 logged clean.");
        Settings.Current.Ai.NotesFile = notes;
        var car = Settings.Current.Ai.Car;
        (car.Fuel, car.Intake, car.Solenoid, car.JPipe, car.Intercooler, car.Injectors) = ("93 octane", "Stock", "Stock", "Stock", "Stock", "Stock");
        main.Options.Shown();
        await Program.Shot(main, "90-ai-options-top");
        var box = Program.Find<CheckBox>(main.Options).First(c => (c.Content as string) == "Let an AI app work with RayTuned");
        main.Options.ScrollToVerticalOffset(box.TranslatePoint(new Point(0, 0), main.Options).Y + main.Options.VerticalOffset - 90);
        await Program.Shot(main, "90-ai-options");
        main.Go("tune");

        // Asked and answered
        Check((await ai.Call("propose_change", new { summary = "x", changes = Array.Empty<object>() })).Text.Contains("Read the guide first"), "AI: the guide comes first");
        var guide = (await ai.Call("read_guide")).Text + (await ai.Call("read_guide", new { part = 2 })).Text;
        ai.Code = System.Text.RegularExpressions.Regex.Match(guide, @"The code of this guide is (\d+)").Groups[1].Value;
        Check(guide.Contains("Three clean pulls") && ai.Code.Length > 0, "AI: the guide arrives whole");
        var sum = await ai.Call("tune_summary");
        Check(!sum.Error && sum.Text.Contains("stock_rom.bin") && sum.Text.Contains("93 octane") && !sum.Text.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase), "AI: it sees the tune that's open, and not whose PC it is");
        var ign = doc.Definition.Tables.First(t => t.Name == "Primary Ignition (TGV Open, AVCS Active)").Name;
        var table = doc.Table(ign)!;
        string[] rpm = table.Y!.Labels(doc.Work), load = table.X!.Labels(doc.Work);
        double V(string s) => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        int r1 = Array.FindIndex(rpm, x => V(x) >= 4000), c1 = load.Length - 6;
        var was = doc.Values(table);
        object Edit(double add) => new { row_from = V(rpm[r1]), row_to = V(rpm[r1 + 3]), col_from = V(load[c1]), col_to = V(load[^1]), add };
        var more = await ai.Call("propose_change", new { summary = "More timing.", changes = new[] { new { table = ign, reason = "It might make more power.", edits = new[] { Edit(1) } } } });
        Check(more.Error && more.Text.Contains("evidence_logs") && main.Ai.Helper.Waiting == null, "AI: more timing without a log is turned away");
        var other = "Primary Ignition (TGV Open, AVCS Inactive)";
        var sent = await ai.Call("propose_change", new
        {
            summary = "Takes 1.4° of timing out from 4,000 to 5,200 rpm at high load, where the last log had knock at 4,475 rpm.",
            changes = new[]
            {
                new { table = ign, reason = "The ECU pulled 1.4° at 4,475 rpm and 2.6 g/rev on two pulls. This takes the same amount out there, and in the rows and columns beside it.", edits = new[] { Edit(-1.4) } },
                new { table = other, reason = "Kept in step with the table above.", edits = new[] { Edit(-1.4) } },
            },
        });
        Check(!sent.Error && main.Ai.Helper.Waiting != null, "AI: taking timing out is put to the user: " + (sent.Error ? sent.Text : "yes"));
        await Program.Until(() => main.Ai.Notice.IsVisible, "AI: a notice comes up", 5);
        Check(!doc.HasUnsavedEdits && doc.Values(table).SequenceEqual(was), "AI: and the tune is as it was");
        await Program.Shot(main, "91-ai-notice");

        // Reviewed
        AiLink.BeforeShow = w =>
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -20000; w.Top = 0; w.ShowActivated = false;
            w.Loaded += async (_, _) =>
            {
                try
                {
                    await Program.Shot(w, "92-ai-review");
                    w.ShowChange();
                    await Program.Shot(w, "93-ai-review-change");
                    var put = Program.ButtonNamed(w, "Put it in the tune");
                    Check(put is { IsEnabled: true }, "AI: the change can go in");
                    w.Pick(ign, false); w.Pick(other, false);
                    Check(Program.ButtonNamed(w, "Put 0 of 2 in") is { IsEnabled: false }, "AI: but not with nothing ticked");
                    w.Pick(ign, true);
                    Check(Program.ButtonNamed(w, "Put 1 of 2 in") is { IsEnabled: true }, "AI: one table can go in without the other");
                    w.Apply();
                }
                catch (Exception e) { Check(false, "AI: review finished: " + e); w.Close(); }
            };
        };
        main.Ai.Review();
        var now = doc.Values(table);
        Check(doc.HasUnsavedEdits && doc.UndoText?.StartsWith("AI helper") == true && Enumerable.Range(0, now.Length).Count(i => now[i] < was[i] - 1) == 4 * 6 && !doc.IsChanged(doc.Table(other)!), "AI: what was ticked is in the tune, and nothing else");
        Check((await ai.Call("proposal_status")).Text.Contains("partly accepted"), "AI: and it's told so");
        Check(main.Tune.Active?.Table?.Name == ign && !main.Ai.Notice.IsVisible, "AI: the changed table is opened");
        await Program.Shot(main, "94-ai-applied");
        doc.Undo();
        Check(doc.Values(table).SequenceEqual(was), "AI: one undo takes it back out");

        // Skipped, and turned off
        await ai.Call("propose_change", new { summary = "Less boost.", changes = new[] { new { table = "Target Boost", reason = "Boost went over target.", edits = new[] { new { row_from = V(doc.Table("Target Boost")!.Y!.Labels(doc.Work)[8]), col_from = V(doc.Table("Target Boost")!.X!.Labels(doc.Work)[^1]), add = -1 } } } } });
        await Program.Until(() => main.Ai.Notice.IsVisible, "AI: the next change brings the notice back", 5);
        Program.Click(Program.ButtonNamed(main.Ai.Notice, "Skip")!);
        await Program.Until(() => !main.Ai.Notice.IsVisible, "AI: skipping it puts the notice away", 5);
        Check((await ai.Call("proposal_status")).Text.Contains("skipped by the user"), "AI: and says so");
        main.Options.TurnAi(false);
        Check(await ai.Call("tune_summary") is { Error: true }, "AI: turned off, it stops answering at once");
        Check(ai.End(), "AI: the connector ends when the AI app does");
        main.Close();
    }
}
