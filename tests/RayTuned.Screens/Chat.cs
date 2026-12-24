using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using RayTuned.App;
using RayTuned.App.Hardware;
using RayTuned.Core;

namespace RayTuned.Screens;

/// <summary>The chat in the window, from turning it on to a change in the tune, with real programs on the other end of it.</summary>
static class Chat
{
    private static void Check(bool ok, string what) => Program.Check(ok, what);
    private static Task Until(Func<bool> done, string what, double seconds = 12) => Program.Until(done, what, seconds);
    private static bool Shows(DependencyObject root, string text) => Program.Find<TextBlock>(root).Any(t => t.IsVisible && new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text.Contains(text));
    private static Button? B(DependencyObject root, string text) => Program.ButtonNamed(root, text);
    private static void Click(DependencyObject root, string text) { if (B(root, text) is { } b) Program.Click(b); else Check(false, $"chat: there's a button called {text}"); }

    /// <summary>Types into the chat and sends it.</summary>
    internal static void Type(MainWindow main, string text)
    {
        Program.Find<TextBox>(main.Chat).Last().Text = text;
        Program.Click(Program.Find<Button>(main.Chat).First(b => b.IsVisible && (b.ToolTip as string)?.StartsWith("Send") == true));
    }

    /// <summary>A change to the open tune that takes timing out where the log knocked, as arguments for the tool.</summary>
    internal static object Cut(TuneDocument doc)
    {
        var names = new[] { "Primary Ignition (TGV Open, AVCS Active)", "Primary Ignition (TGV Open, AVCS Inactive)" };
        var t = doc.Table(names[0])!;
        double V(string s) => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        string[] rpm = t.Y!.Labels(doc.Work), load = t.X!.Labels(doc.Work);
        int r = Array.FindIndex(rpm, x => V(x) >= 4000), c = load.Length - 6;
        object[] edits = { new { row_from = V(rpm[r]), row_to = V(rpm[r + 3]), col_from = V(load[c]), col_to = V(load[^1]), add = -1.4 } };
        return new
        {
            summary = "Takes 1.4° of timing out from 4,000 to 5,200 rpm at high load, where the log knocked.",
            changes = new[] { new { table = names[0], reason = "The ECU pulled timing here on more than one pull.", edits }, new { table = names[1], reason = "Kept in step with the table above.", edits } },
        };
    }

    public static async Task Run(MainWindow main, TuneDocument doc, string? log)
    {
        ChatAgent.Set(signedIn: false);
        bool installed = false;
        AiLink.Agent = (_, _) => null;
        var ai = main.Ai.Chat;

        // Turned on, and what's missing
        main.Go("logs");
        await main.Logs.OpenAsync(log!);
        await Program.Shot(main, "95-chat-closed");
        Click(main.Logs, "Ask AI");
        await Until(() => main.ChatOpen && Shows(main.Chat, "Ask an AI about your tune and logs"), "chat: the first time, it says what it is", 3);
        await Program.Shot(main, "95-chat-off");
        Settings.Current.Ai.Agreed = true;
        Click(main.Chat, "Turn it on");
        await Until(() => ai.State == AiChatState.NotInstalled, "chat: Antigravity's program isn't there");
        await Program.Shot(main, "95-chat-install");
        Check(Program.Find<TextBox>(main.Chat).Any(t => t.IsVisible && t.Text == AgentProcess.InstallCommand) && Shows(main.Chat, "Waiting to be asked: \"Check the log"), "chat: it gives Google's line to install it, and keeps the question");
        ChatAgent.Use(); installed = true;
        Click(main.Chat, "I've installed it");
        await Until(() => ai.State == AiChatState.SignedOut, "chat: installed, but nobody is signed in: " + ai.Problem);
        await Program.Shot(main, "95-chat-sign-in");
        Click(main.Chat, "Sign in");
        await Until(() => ai.State == AiChatState.Ready && ai.Items.Any(i => i.Part == AiChatPart.Ai), "chat: signed in, the question goes out by itself and is answered");
        Check(installed && ai.Guarded && ai.Items.Count(i => i.Part == AiChatPart.Step) == 3 && ai.Items.All(i => i.Part is not AiChatPart.Refused), "chat: through the real guard and the real connector");
        await Program.Shot(main, "96-chat-answer");

        // What it mustn't do
        Type(main, "[command]");
        await Until(() => ai.State == AiChatState.Ready && ai.Items.Any(i => i.Part == AiChatPart.Refused), "chat: a command is turned down by the real guard");
        await Until(() => Shows(main.Chat, "run_command"), "chat: and the user sees it", 5);

        // While it answers
        Type(main, "[slow]");
        await Until(() => ai.State == AiChatState.Working && Shows(main.Chat, "0 1 2"), "chat: an answer comes in as it's written");
        await Program.Shot(main, "96-chat-working");
        Program.Click(Program.Find<Button>(main.Chat).First(b => (b.ToolTip as string) == "Stop"));
        await Until(() => ai.State == AiChatState.Ready && Shows(main.Chat, "Stopped."), "chat: and can be stopped");

        // A change
        main.Chat.PickModel("thorough");
        await Until(() => ai.Model == "thorough" && Settings.Current.Ai.ChatModel == "thorough", "chat: the model is picked and remembered");
        main.Go("tune");
        ai.Stop();
        ChatAgent.Set(proposal: Cut(doc), steps: new (string, object?)[] { ("read_guide", null), ("tune_summary", null), ("review_log", new { log = Path.GetFileName(log) }), ("read_table", new { table = "Primary Ignition (TGV Open, AVCS Active)" }) },
            final: "The log has **one spot to fix** before anything else:\n\n- Feedback knock of −2.1° at 4,410 rpm\n- It came back on the second pull, at the same place\n\nI'd take 1.4° out around it and log again. Boost and fueling look fine.");
        await ai.StartAsync(Settings.Current.Ai.ChatModel);
        Check(ai.Model == "thorough", "chat: and is there again next time");
        await Program.Shot(main, "97-chat-empty");
        Click(main.Chat, "What should I change?");
        await Until(() => ai.State == AiChatState.Ready && ai.Items.Any(i => i.Part == AiChatPart.Change), "chat: a suggested change shows up in it");
        await Program.Shot(main, "97-chat-change");
        Check(!main.Ai.Notice.IsVisible && B(main.Chat, "Review") != null && !doc.HasUnsavedEdits, "chat: as a card, with no second notice, and not in the tune");
        AiLink.BeforeShow = w =>
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -20000; w.Top = 0; w.ShowActivated = false;
            w.Loaded += (_, _) => w.Dispatcher.BeginInvoke(w.Apply, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        Click(main.Chat, "Review");
        await Until(() => doc.HasUnsavedEdits && Shows(main.Chat, "In the tune. Save it"), "chat: reviewed and accepted, it's in the tune and the card says so", 5);
        await Program.Shot(main, "97-chat-applied");
        while (doc.CanUndo) doc.Undo();

        // From a table
        main.Tune.OpenTable("Target Boost")!.Select(4, 2, 6, 3);
        await Task.Delay(150);
        Check(main.WhatsOpen().Contains("the table Target Boost open and the 6 cells from "), "chat: the AI is told what's selected: " + main.WhatsOpen());
        int before = ai.Items.Count;
        Click(main.Tune, "Ask AI about these cells");
        await Until(() => ai.State == AiChatState.Ready && ai.Items.Skip(before).FirstOrDefault()?.Text.StartsWith("Look at the 6 cells from ") == true, "chat: cells can be asked about from the table");
        Click(main.Chat, "Skip");
        await Until(() => Shows(main.Chat, "Skipped"), "chat: a change can be skipped in the chat", 5);

        // After a recording
        SimulatedDrive.StartAt = 13;
        main.SelectSimulator();
        await main.ConnectAsync();
        await Until(() => main.Log.Buffer?.RowCount > 5, "chat: live data");
        main.Log.StartRecording();
        await Until(() => main.Log.RecordedSamples > 30, "chat: a log is recorded");
        main.Log.StopRecording();
        await Until(() => B(main, "Ask AI about this log") != null && B(main.Chat, "Check the log I just recorded") != null, "chat: when a recording stops, it offers to look at it", 5);
        await Program.Shot(main, "97-chat-recorded");
        await main.ConnectAsync();
        before = ai.Items.Count;
        Click(main, "Ask AI about this log");
        await Until(() => ai.State == AiChatState.Ready && ai.Items.Skip(before).FirstOrDefault()?.Text.StartsWith("Check the log I just recorded, raytuned_") == true && B(main, "Ask AI about this log") == null, "chat: and does");

        // In a small window
        double w0 = main.Width, h0 = main.Height;
        main.Width = 1080; main.Height = 620;
        foreach (var page in new[] { "tune", "live", "logs", "flash", "history", "options" }) { main.Go(page); await Program.Shot(main, "98-chat-small-" + page); }
        main.Width = 1340; await Program.Shot(main, "98-chat-1340");
        main.Width = w0; main.Height = h0;

        // Something that ends it
        main.Go("tune");
        Type(main, "[die]");
        await Until(() => ai.State == AiChatState.Stopped && Shows(main.Chat, "The chat has stopped"), "chat: a crash is told, and can be started again from there");
        await Program.Shot(main, "99-chat-stopped");
        Click(main.Chat, "Start again");
        await Until(() => ai.State == AiChatState.Ready, "chat: which works");
        Type(main, "[noguard tool]");
        await Until(() => ai.State == AiChatState.Stopped && Shows(main.Chat, "closed the chat to be safe"), "chat: a program that skips the guard is closed");
        await Program.Shot(main, "99-chat-closed-to-be-safe");
        Click(main.Chat, "Start again");
        await Until(() => ai.State == AiChatState.Ready, "chat: started again");
        main.Options.TurnAi(false);
        await Until(() => ai.State == AiChatState.Off && Shows(main.Chat, "Turn it on") | B(main.Chat, "Turn it on") != null, "chat: turning the AI helper off ends it", 5);
        main.Options.TurnAi(true);
        main.Chat.Opened();
        await Until(() => ai.State == AiChatState.Ready, "chat: and on again");
        Type(main, "[slow]");
        await Until(() => ai.State == AiChatState.Working, "chat: closing RayTuned in the middle of an answer");
        main.Close();
        await Task.Delay(1500);
        Check(!Process.GetProcesses().Any(p => { try { return p.Id != Environment.ProcessId && p.MainModule?.FileName is { } f && f.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase); } catch (Exception) { return false; } }), "chat: leaves nothing running");
    }
}
