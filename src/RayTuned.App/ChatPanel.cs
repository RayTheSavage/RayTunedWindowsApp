using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>The chat beside the pages: what was said, what the AI looked at, the changes it suggests, and getting it going the first time.</summary>
public sealed class ChatPanel : DockPanel
{
    private readonly MainWindow _main;
    private AiChat Chat => _main.Ai.Chat;

    private readonly StackPanel _items = new() { Margin = new Thickness(14, 12, 14, 6) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly WrapPanel _quick = new() { Margin = new Thickness(12, 8, 6, 0) };
    private readonly TextBox _text = new()
    {
        Tag = "Ask about your tune or a log", AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinHeight = 34, MaxHeight = 132, MaxLength = 8000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly Button _send = new() { Style = Ui.S("Primary"), Content = "\uE724", FontFamily = Ui.Icons, FontWeight = FontWeights.Normal, Width = 36, Height = 34, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly ProgressBar _busy = new() { IsIndeterminate = true, Height = 2, Visibility = Visibility.Collapsed };
    private readonly Button _new = new() { Style = Ui.S("IconBtn"), Content = "\uE710", ToolTip = "New chat. The AI forgets this one." };
    private readonly Button _more = new() { Style = Ui.S("IconBtn"), Content = "\uE712", ToolTip = "Model and more" };

    /// <summary>What's on screen, in step with the chat's own list.</summary>
    private readonly List<(AiChatItem Item, FrameworkElement View, Action? Refresh)> _shown = new();
    private FrameworkElement? _setup;
    private string _setupFor = "";
    /// <summary>The log that was just recorded, until it's been asked about.</summary>
    public string? Recorded { get; private set; }
    private int _pending;

    public ChatPanel(MainWindow main)
    {
        _main = main;
        Background = Ui.B("Panel");

        var head = new DockPanel { Height = 40, Margin = new Thickness(14, 0, 6, 0) };
        var close = new Button { Style = Ui.S("IconBtn"), Content = "\uE711", ToolTip = "Close (Ctrl+I)" }; close.Click += (_, _) => _main.ShowChat(false);
        foreach (var b in new[] { close, _more, _new }) { b.VerticalAlignment = VerticalAlignment.Center; SetDock(b, Dock.Right); head.Children.Add(b); }
        head.Children.Add(Ui.Text("AI helper", bold: true, size: 13.5));
        var by = Ui.Text("Antigravity", "Faint", 11.5).With(8, 2); by.ToolTip = "Runs on Google's Antigravity, signed in to your own account"; head.Children.Add(by);
        var top = new Border { Child = head, BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
        SetDock(top, Dock.Top); Children.Add(top);
        _new.Click += async (_, _) => { _shown.Clear(); _items.Children.Clear(); await Chat.NewChatAsync(); };
        _more.Click += (_, _) => More();

        var foot = new StackPanel();
        foot.Children.Add(_busy);
        foot.Children.Add(_quick);
        var line = new DockPanel { Margin = new Thickness(12, 8, 12, 0) };
        SetDock(_send, Dock.Right); line.Children.Add(_send); line.Children.Add(_text);
        foot.Children.Add(line);
        foot.Children.Add(Ui.Text("AI makes mistakes. Check what it tells you.", "Faint", 11).With(13, 5, 12, 9));
        SetDock(foot, Dock.Bottom); Children.Add(foot);
        _send.Click += (_, _) => { if (Chat.State == AiChatState.Working) Chat.Cancel(); else SendTyped(); };
        _text.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { int at = _text.CaretIndex; _text.Text = _text.Text.Insert(at, "\n"); _text.CaretIndex = at + 1; }
            else SendTyped();
        };
        _text.TextChanged += (_, _) => Buttons();

        _scroll.Content = _items;
        Children.Add(_scroll);

        _main.Ai.Chat.Changed += Later;
        _main.Ai.Changed += Later;
        _main.Tune.DocStateChanged += Later;
        _main.Log.Saved += path => { Recorded = path; _main.UpdateLog(); Later(); };
    }

    /// <summary>Redraws once the window has time, however much came in.</summary>
    private void Later() { if (Interlocked.Exchange(ref _pending, 1) == 0) Dispatcher.BeginInvoke(() => { Interlocked.Exchange(ref _pending, 0); Render(); }, DispatcherPriority.Background); }

    /// <summary>The panel has just been opened.</summary>
    public void Opened()
    {
        if (Settings.Current.Ai.On && _main.Ai.Problem == null && Chat.State is (AiChatState.Off or AiChatState.NotInstalled)) Start();
        Render();
        Dispatcher.BeginInvoke(() => { if (_text.IsEnabled) _text.Focus(); }, DispatcherPriority.Input);
    }

    private void Start() => _ = Chat.StartAsync(Settings.Current.Ai.ChatModel);

    // ------------------------------------------------------------ asking

    private void SendTyped()
    {
        var t = _text.Text.Trim();
        if (t.Length == 0 || Chat.State == AiChatState.Working) return;
        _text.Clear();
        Ask(t);
    }

    /// <summary>Asks something, or keeps it until the chat has been set up.</summary>
    public void Ask(string question)
    {
        if (Chat.State == AiChatState.Working) { _text.Text = question; return; }
        Chat.Send(question, _main.WhatsOpen());
        _scroll.ScrollToEnd();
    }

    public void AskRecorded()
    {
        if (Recorded is not { } r) return;
        Recorded = null;
        _main.UpdateLog();
        Ask($"Check the log I just recorded, {Path.GetFileName(r)}.");
    }

    private void Quick(string label, Action ask, string? tip = null)
    {
        var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
        b.Click += (_, _) => ask();
        _quick.Children.Add(b);
    }

    private string _quickFor = "";

    private void Quicks()
    {
        // Only when something has changed, so a button isn't swapped out from under a click.
        string key = $"{Chat.State == AiChatState.Ready} {Recorded} {_main.Tune.Session != null}";
        if (key == _quickFor) return;
        _quickFor = key;
        _quick.Children.Clear();
        if (!_quick.Show(Chat.State == AiChatState.Ready)) return;
        if (Recorded is { } r && File.Exists(r)) Quick("Check the log I just recorded", AskRecorded, Path.GetFileName(r));
        else Quick("Check my newest log", () => Ask("Check my newest log."));
        if (_main.Tune.Session == null) return;
        Quick("What should I change?", () => Ask("Going by my logs, what should I change in this tune next?"), "Going by my logs, what should I change in this tune next?");
        Quick("Ready for more timing?", () => Ask("Is this tune ready for more timing? Go by the logs of this revision."), "Is this tune ready for more timing? Go by the logs of this revision.");
    }

    private void Buttons()
    {
        bool working = Chat.State == AiChatState.Working;
        _send.Content = working ? "\uE71A" : "\uE724";
        _send.ToolTip = working ? "Stop" : "Send (Enter). Shift+Enter starts a new line.";
        _send.IsEnabled = working || (Chat.State == AiChatState.Ready && _text.Text.Trim().Length > 0);
        _text.IsEnabled = Chat.State is AiChatState.Ready or AiChatState.Working;
        _new.IsEnabled = Chat.State == AiChatState.Ready && _shown.Count > 0;
        _busy.Show(Chat.State is AiChatState.Working or AiChatState.Starting);
    }

    private void More()
    {
        var m = new ContextMenu { PlacementTarget = _more, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Add(ItemsControl to, string text, Action act, bool on = true) { var i = new MenuItem { Header = text.Replace("_", "__"), IsEnabled = on }; i.Click += (_, _) => act(); to.Items.Add(i); return i; }
        var models = Chat.Models;
        if (models.Count > 1)
        {
            var sub = new MenuItem { Header = "Model", IsEnabled = Chat.State == AiChatState.Ready };
            foreach (var (id, name) in models) Add(sub, name, () => PickModel(id)).IsChecked = id == Chat.Model;
            m.Items.Add(sub);
        }
        Add(m, "Copy this chat", () => Copy(Transcript()), _shown.Count > 0);
        Add(m, "About the car, and what's shared…", () => _main.ShowAiOptions());
        m.Items.Add(new Separator());
        Add(m, "Stop Antigravity", () => { _shown.Clear(); _items.Children.Clear(); Chat.Stop(); }, Chat.State is not (AiChatState.Off or AiChatState.NotInstalled or AiChatState.Stopped));
        m.IsOpen = true;
    }

    public void PickModel(string id) { Settings.Current.Ai.ChatModel = id; Settings.Current.Save(); _ = Chat.UseModelAsync(id); }

    private string Transcript() => string.Join("\n\n", _shown.Select(s => s.Item.Part switch { AiChatPart.You => "You: ", AiChatPart.Ai => "AI: ", AiChatPart.Change => "Suggested change: ", _ => "" } + s.Item.Text.Trim()));

    private static void Copy(string text) { try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.COMException) { /* another program has the clipboard */ } }

    // ------------------------------------------------------------ what's on screen

    private void Render()
    {
        if (!IsVisible) return;
        bool atEnd = _scroll.VerticalOffset >= _scroll.ScrollableHeight - 24;
        var now = Chat.Items;
        int same = 0;
        while (same < _shown.Count && same < now.Count && ReferenceEquals(_shown[same].Item, now[same])) same++;
        if (_setup != null) { _items.Children.Remove(_setup); }
        while (_shown.Count > same) { _items.Children.Remove(_shown[^1].View); _shown.RemoveAt(_shown.Count - 1); }
        foreach (var i in now.Skip(same)) { var (view, refresh) = Draw(i); _shown.Add((i, view, refresh)); _items.Children.Add(view); }
        foreach (var s in _shown) s.Refresh?.Invoke();
        Setup();
        Quicks();
        Buttons();
        if (atEnd) _scroll.ScrollToEnd();
    }

    private (FrameworkElement, Action?) Draw(AiChatItem i)
    {
        switch (i.Part)
        {
            case AiChatPart.You:
                return (new Border { Child = Ui.Text(i.Text, wrap: true), Background = Ui.B("AccentSoft"), CornerRadius = new CornerRadius(8, 8, 2, 8), Padding = new Thickness(11, 7, 11, 8), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(34, 8, 0, 10) }, null);
            case AiChatPart.Ai:
                var v = ChatText.Draw(i.Text).With(0, 4, 0, 10);
                var copy = new MenuItem { Header = "Copy" }; copy.Click += (_, _) => Copy(i.Text);
                v.ContextMenu = new ContextMenu { Items = { copy } };
                v.Background = Brushes.Transparent;
                return (v, null);
            case AiChatPart.Change when i.Change is { } p: return Card(p);
            default:
                (string g, string c) = i.Part switch { AiChatPart.Step => ("\uE73E", "Faint"), AiChatPart.Refused => ("\uE72E", "Warn"), AiChatPart.Problem => ("\uE7BA", "Warn"), _ => ("\uE946", "Faint") };
                var d = new DockPanel { Margin = new Thickness(0, 2, 0, 3) };
                var icon = Ui.Icon(g, c, 11).With(0, 3, 8); icon.VerticalAlignment = VerticalAlignment.Top; d.Children.Add(icon);
                d.Children.Add(Ui.Text(i.Text, i.Part == AiChatPart.Step ? "Faint" : "Muted", 12, wrap: true));
                return (d, null);
        }
    }

    /// <summary>A change the AI suggests. It says what became of it once the user has decided.</summary>
    private (FrameworkElement, Action?) Card(AiProposal p)
    {
        var s = new StackPanel();
        s.Children.Add(Ui.Text($"Suggested {AiLimits.Name(p.Kind)} change", bold: true, size: 13, wrap: true));
        s.Children.Add(Ui.Text(p.Summary, "Muted", wrap: true).With(0, 4, 0, 6));
        foreach (var c in p.Changes) s.Children.Add(Ui.Text($"{c.Table}, {c.Cells.Count} {(c.Cells.Count == 1 ? "cell" : "cells")}", "Text", 12, wrap: true).With(0, 1));
        var review = new Button { Content = "Review", Style = Ui.S("Primary"), MinWidth = 78 }; review.Click += (_, _) => { if (_main.Ai.Helper.Waiting == p) _main.Ai.Review(); };
        var skip = new Button { Content = "Skip", MinWidth = 64, ToolTip = "Leaves the tune as it is and tells the AI you skipped it" }; skip.Click += (_, _) => { if (_main.Ai.Helper.Waiting == p) _main.Ai.Helper.Skip(p); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) }; buttons.Children.Add(review); buttons.Children.Add(skip.With(6));
        var end = Ui.Text("", "Muted", 12, wrap: true).With(0, 8);
        s.Children.Add(buttons); s.Children.Add(end);
        var card = new Border { Child = s, Background = Ui.B("Panel2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(13, 11, 13, 12), Margin = new Thickness(0, 8, 0, 10) };
        return (card, () =>
        {
            bool open = p.State == AiProposalState.Waiting;
            card.BorderBrush = Ui.B(open ? "Accent" : "Line");
            buttons.Show(open);
            var (t, c) = p.State switch
            {
                AiProposalState.Applied => ("In the tune. Save it before you flash it.", "Ok"),
                AiProposalState.PartlyApplied => ($"Partly in the tune: {string.Join(", ", p.Applied)}. Save it before you flash it.", "Ok"),
                AiProposalState.Skipped => ("Skipped", "Faint"),
                AiProposalState.Replaced => ("A later suggestion took its place", "Faint"),
                _ => ("", "Faint"),
            };
            end.Say(t, c);
        });
    }

    // ------------------------------------------------------------ getting it going

    /// <summary>What's shown in place of an answer while the chat can't answer yet, or nothing.</summary>
    private void Setup()
    {
        var state = Chat.State;
        string key = !Settings.Current.Ai.On ? "off" : _main.Ai.Problem is { } p ? "p" + p : state is AiChatState.Ready or AiChatState.Working ? (_shown.Count == 0 && state == AiChatState.Ready ? "hello" : "") : $"{state} {Chat.Problem} {Chat.Next}";
        if (key != _setupFor || _setup == null) { _setupFor = key; _setup = key.Length == 0 ? null : Build(state); }
        if (_setup != null) _items.Children.Add(_setup);
    }

    private FrameworkElement Build(AiChatState state)
    {
        var s = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
        void Title(string t) => s.Children.Add(Ui.Text(t, bold: true, size: 14, wrap: true).With(0, 0, 0, 6));
        void Para(string t, string c = "Muted") => s.Children.Add(Ui.Text(t, c, wrap: true).With(0, 0, 0, 10));
        Button B(string t, Action a, bool primary = true) { var b = new Button { Content = t, Margin = new Thickness(0, 0, 6, 6) }; if (primary) b.Style = Ui.S("Primary"); b.Click += (_, _) => a(); return b; }
        void Row(params Button[] all) { var w = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) }; foreach (var b in all) w.Children.Add(b); s.Children.Add(w); }

        if (!Settings.Current.Ai.On)
        {
            Title("Ask an AI about your tune and logs");
            Para("It can go through a log, explain a table, and suggest a change for you to review. Nothing goes into the tune unless you put it there, and it can't reach the car.");
            Para("It runs on Google's Antigravity, with your own account.");
            Row(B("Turn it on", () => { _main.Options.TurnAi(true); if (Settings.Current.Ai.On) Opened(); }));
        }
        else if (_main.Ai.Problem is { } p) { Title("Not available in this window"); Para(p); }
        else switch (state)
        {
            case AiChatState.Ready:
                Title("What would you like to know?");
                Para(_main.Tune.Session is { } t ? $"It can see {Path.GetFileName(t.Doc.FilePath)}, your logs and this car's history. It looks things up as it needs them." : "No tune is open, so it can only see your logs. Open the tune the car is running to get more out of it.");
                break;
            case AiChatState.Starting: Para("Starting Antigravity…"); break;
            case AiChatState.NotInstalled:
                Title("One thing to install first");
                Para("The chat uses Antigravity's command-line program. It's free, it comes from Google, and it's separate from the Antigravity app.");
                Para("Open PowerShell, paste this line and press Enter:", "Text");
                var cmd = new TextBox { Text = AgentProcess.InstallCommand, IsReadOnly = true, FontFamily = Ui.Mono, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6, 6, 6, 6), Margin = new Thickness(0, 0, 0, 8) };
                s.Children.Add(cmd);
                var copy = B("Copy", () => Copy(AgentProcess.InstallCommand), false);
                Row(copy, B("Google's page", () => Browse(AgentProcess.InstallPage), false));
                Para("Then come back here.");
                Row(B("I've installed it", Start));
                break;
            case AiChatState.SignedOut:
                Title("Sign in to Antigravity");
                Para("Google's program opens your browser and signs you in there, with your own Google account. RayTuned doesn't see the account or keep anything about it.");
                if (Chat.Problem is { } bad) Para(bad, "Warn");
                Row(B("Sign in", () => _ = Chat.SignInAsync()));
                break;
            case AiChatState.SigningIn:
                Title("Finish signing in in your browser");
                Para("Come back here when Google says you're done.");
                Row(B("Cancel", Chat.Stop, false));
                break;
            case AiChatState.Stopped:
                Title("The chat has stopped");
                Para(Chat.Problem ?? "");
                Row(B("Start again", Start));
                break;
            default: Para("Antigravity isn't running."); Row(B("Start it", Start)); break;
        }
        if (Chat.Next is { } next && state is not AiChatState.Ready)
        {
            Para($"Waiting to be asked: \"{(next.Length > 160 ? next[..159] + "…" : next)}\"", "Faint");
        }
        return s;
    }

    private static void Browse(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { } }
}

/// <summary>An AI's answer as text: paragraphs, lists and bold. Anything fancier comes out plain.</summary>
public static class ChatText
{
    private static readonly Regex Bullet = new(@"^\s*(?:[-*•]|(\d{1,2})[.)])\s+(.*)$"), Heading = new(@"^\s*#{1,6}\s+(.*?)\s*#*$"), Rule = new(@"^\s*(?:-{3,}|\*{3,}|\|?[\s:|-]{3,}\|)\s*$");
    private static readonly Regex Inline = new(@"\*\*(.+?)\*\*|__(.+?)__|`([^`]+)`|\[([^\]]+)\]\(([^)\s]+)\)");

    public static StackPanel Draw(string text)
    {
        var s = new StackPanel();
        bool gap = false;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Trim().Length == 0) { gap = s.Children.Count > 0; continue; }
            if (Rule.IsMatch(line) || line.TrimStart().StartsWith("```")) continue;
            double top = gap ? 8 : s.Children.Count > 0 ? 2 : 0;
            gap = false;
            if (Heading.Match(line) is { Success: true } h) { s.Children.Add(Line(h.Groups[1].Value, true).With(0, top)); continue; }
            if (Bullet.Match(line) is { Success: true } b)
            {
                var d = new DockPanel { Margin = new Thickness(0, Math.Max(top, 2), 0, 0) };
                var mark = Ui.Text(b.Groups[1].Success ? b.Groups[1].Value + "." : "•", "Muted"); mark.Width = b.Groups[1].Success ? 20 : 14; mark.VerticalAlignment = VerticalAlignment.Top;
                d.Children.Add(mark); d.Children.Add(Line(b.Groups[2].Value));
                s.Children.Add(d);
                continue;
            }
            s.Children.Add(Line(line.Trim()).With(0, top));
        }
        return s;
    }

    private static TextBlock Line(string text, bool bold = false)
    {
        var t = new TextBlock { Foreground = Ui.B("Text"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 18, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        int at = 0;
        foreach (Match m in Inline.Matches(text))
        {
            if (m.Index > at) t.Inlines.Add(new Run(text[at..m.Index]));
            // A link comes out as its words: where it leads is the AI's idea, not RayTuned's.
            if (m.Groups[1].Success || m.Groups[2].Success) t.Inlines.Add(new Run(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) { FontWeight = FontWeights.SemiBold });
            else if (m.Groups[3].Success) t.Inlines.Add(new Run(m.Groups[3].Value));
            else t.Inlines.Add(new Run(m.Groups[4].Value));
            at = m.Index + m.Length;
        }
        if (at < text.Length) t.Inlines.Add(new Run(text[at..]));
        return t;
    }
}
