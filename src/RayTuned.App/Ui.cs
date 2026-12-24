using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RayTuned.App;

/// <summary>Short helpers for building themed UI in code.</summary>
public static class Ui
{
    public static Brush B(string key) => (Brush)Application.Current.Resources[key];
    public static Style S(string key) => (Style)Application.Current.Resources[key];
    public static FontFamily Mono => (FontFamily)Application.Current.Resources["Mono"];
    public static FontFamily Icons => (FontFamily)Application.Current.Resources["Icons"];

    public static T Frozen<T>(this T f) where T : Freezable { f.Freeze(); return f; }
    public static SolidColorBrush Rgb(byte r, byte g, byte b, byte a = 255) => new SolidColorBrush(Color.FromArgb(a, r, g, b)).Frozen();

    public static TextBlock Text(string text, string color = "Text", double size = 12.5, bool bold = false, bool wrap = false) => new()
    {
        Text = text, Foreground = B(color), FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Icon(string glyph, string color = "Muted", double size = 13) => new()
    {
        Text = glyph, FontFamily = Icons, Foreground = B(color), FontSize = size, VerticalAlignment = VerticalAlignment.Center,
    };

    public static T With<T>(this T e, double l = 0, double t = 0, double r = 0, double b = 0) where T : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }

    /// <summary>Sets a message line, hiding it when there's nothing to say.</summary>
    public static void Say(this TextBlock t, string text, string color = "Muted") { t.Text = text; t.Foreground = B(color); t.Show(text.Length > 0); }

    public static bool Show(this UIElement e, bool on) { e.Visibility = on ? Visibility.Visible : Visibility.Collapsed; return on; }

    /// <summary>A name / value line for the details panels.</summary>
    public static Grid Row(string name, string value, string color = "Text", double nameWidth = 96)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(nameWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(Text(name, "Muted"));
        var v = Text(value, color);
        v.ToolTip = value;
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        return g;
    }

    public static bool Ask(Window owner, string title, string text, string yes, bool danger = false, string no = "Cancel") =>
        new AskWindow(title, text, yes, no, danger) { Owner = owner }.ShowDialog() == true;

    public static void Tell(Window owner, string title, string text)
    {
        Note(title, text);
        new AskWindow(title, text, "OK", null, false) { Owner = owner }.ShowDialog();
    }

    /// <summary>Says that something went wrong with the car or the cable, and offers to report it.</summary>
    public static void TellProblem(MainWindow owner, string title, string text)
    {
        Note(title, text);
        var w = new AskWindow(title, text, "OK", null, false, "Report a problem…") { Owner = owner };
        w.ShowDialog();
        if (w.Other) ReportWindow.Open(owner);
    }

    /// <summary>Messages go in the app log, so a report can say what was on the screen.</summary>
    private static void Note(string title, string text) => RayTuned.Core.Journal.Add($"Message: {title}. {text.Split("\n\n")[0]}");
}

/// <summary>A plain question or message in the app's own style.</summary>
public sealed class AskWindow : RtDialog
{
    /// <summary>The extra button was chosen.</summary>
    public bool Other { get; private set; }

    public AskWindow(string title, string text, string yes, string? no, bool danger, string? other = null) : base(title, 480)
    {
        Para(text, false);
        if (other != null) AddButton(other, () => { Other = true; DialogResult = false; });
        if (no != null) { var c = AddButton(no, () => DialogResult = false); c.IsCancel = true; }
        var ok = AddButton(yes, () => DialogResult = true, primary: !danger);
        if (danger) ok.Style = Ui.S("Danger");
        else ok.IsDefault = true;   // a dangerous choice needs a deliberate click, not a stray Enter
        if (no == null) ok.IsCancel = true;
    }
}

/// <summary>Gives a window a dark title bar that matches the app.</summary>
public static class DarkTitle
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Apply(Window w) => w.SourceInitialized += (_, _) =>
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        int on = 1, caption = 0x001C1511;   // the panel colour, as BGR
        try { DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref caption, 4); } catch { /* older Windows keeps its own title bar */ }
    };
}
