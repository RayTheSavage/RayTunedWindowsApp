using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Base for RayTuned's small dialogs: dark, centred on the owner, built in code.</summary>
public class RtDialog : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(22) };
    protected readonly StackPanel Buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };

    public RtDialog(string title, double width = 520)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Style = (Style)Application.Current.Resources["RtWindow"];
        var root = new DockPanel();
        DockPanel.SetDock(Buttons, Dock.Bottom);
        var wrap = new StackPanel();
        wrap.Children.Add(Body);
        Body.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["H2"], Margin = new Thickness(0, 0, 0, 10) });
        Content = wrap;
        wrap.Children.Add(new Border { Child = Buttons, Margin = new Thickness(22, 0, 22, 20) });
    }

    protected TextBlock Para(string text, bool muted = true)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), LineHeight = 19 };
        if (muted) t.Style = (Style)Application.Current.Resources["MutedText"];
        Body.Children.Add(t);
        return t;
    }

    protected Button AddButton(string text, Action onClick, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
        if (primary) b.Style = (Style)Application.Current.Resources["Primary"];
        b.Click += (_, _) => onClick();
        Buttons.Children.Add(b);
        return b;
    }
}

/// <summary>Shown when no definition in the library matches the ROM.</summary>
public sealed class NoDefinitionWindow : RtDialog
{
    public bool AddedFolder { get; private set; }
    public List<Definition>? LoadedDefinitions { get; private set; }

    public NoDefinitionWindow(byte[] rom) : base("No definition for this ROM")
    {
        var layout = RomLayout.For(rom);
        var id = layout?.CalId(rom);
        Para(id != null
            ? $"This ROM's ID is {id} ({layout!.Car}). None of your definition folders has a definition for it."
            : layout != null
                ? $"This looks like a {layout.Car} ROM, but RayTuned couldn't read its ID, and none of your definitions match it."
                : $"RayTuned doesn't recognise this file ({rom.Length:N0} bytes), and none of your definitions match it.");
        Para("Add the folder that holds the right definition, or open the definition file just for this time. " +
             "Definitions come as EcuFlash or RomRaider .xml files made for this exact ROM ID.");
        AddButton("Cancel", () => DialogResult = false);
        AddButton("Open a definition file…", OpenFile);
        AddButton("Add a definitions folder…", AddFolder, primary: true);
    }

    private void AddFolder()
    {
        if (StartView.PickFolder(this) is not string folder) return;
        if (!Settings.Current.DefinitionFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            Settings.Current.DefinitionFolders.Add(folder);
            Settings.Current.Save();
            MainWindow.Library.Folders.Add(folder);
        }
        AddedFolder = true;
        DialogResult = true;
    }

    private void OpenFile()
    {
        var dlg = new OpenFileDialog { Title = "Open definition files", Filter = "Definitions (*.xml)|*.xml", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        var defs = new List<Definition>();
        var problems = new List<string>();
        foreach (var f in dlg.FileNames)
        {
            try { defs.AddRange(DefinitionReader.ParseFile(f)); }
            catch (Exception e) { problems.Add($"{Path.GetFileName(f)}: {e.Message}"); }
        }
        if (problems.Count > 0) MessageBox.Show(this, string.Join("\n", problems), "Some files couldn't be read", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (defs.Count == 0) return;
        LoadedDefinitions = defs;
        DialogResult = true;
    }
}

/// <summary>Shown when several definitions match the ROM.</summary>
public sealed class PickDefinitionWindow : RtDialog
{
    public Definition? Chosen { get; private set; }

    public PickDefinitionWindow(List<Definition> matches) : base("Pick a definition", 620)
    {
        Para("More than one definition fits this ROM. The first is RayTuned's suggestion (your own RayTuned definitions come first).");
        var list = new ListBox { MaxHeight = 320, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var d in matches)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
            sp.Children.Add(new TextBlock { Text = Path.GetFileName(d.SourceFile ?? d.RomId.XmlId), FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock
            {
                Text = $"{d.Format} · {d.Tables.Count} tables · {d.RomId.CarText}",
                Style = (Style)Application.Current.Resources["MutedText"],
            });
            sp.Children.Add(new TextBlock
            {
                Text = Path.GetDirectoryName(d.SourceFile ?? "") ?? "",
                Style = (Style)Application.Current.Resources["MutedText"], FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            list.Items.Add(new ListBoxItem { Content = sp, Tag = d });
        }
        list.SelectedIndex = 0;
        list.MouseDoubleClick += (_, _) => Done(list);
        Body.Children.Add(list);
        AddButton("Cancel", () => DialogResult = false);
        AddButton("Open", () => Done(list), primary: true);
    }

    private void Done(ListBox list)
    {
        if (list.SelectedItem is ListBoxItem { Tag: Definition d }) { Chosen = d; DialogResult = true; }
    }
}

/// <summary>"Choose channels to log…": tick exactly which of the connected ECU's channels get logged.</summary>
public sealed class ChannelPickerWindow : RtDialog
{
    private readonly List<(string Id, CheckBox Box)> _boxes = new();

    /// <summary>The ticked channel ids — valid when the dialog returns true and <see cref="UseAutomatic"/> is false.</summary>
    public List<string> ChosenIds { get; private set; } = new();

    /// <summary>True if the user chose to hand the channel choice back to RayTuned's automatic set.</summary>
    public bool UseAutomatic { get; private set; }

    public ChannelPickerWindow(IReadOnlyList<LogParam> catalog, IEnumerable<string> currentIds, bool customActive)
        : base("Choose channels to log", 560)
    {
        var current = currentIds.ToHashSet();
        Para(customActive
            ? "These are the channels your ECU can log. Tick the ones you want. You're on a custom set now; \"Use automatic\" hands the choice back to RayTuned."
            : "These are the channels your ECU can log — RayTuned is choosing them for you now. Tick exactly the ones you want to log instead, or leave it to keep the automatic set.");
        Para("Fewer channels read faster (higher Hz). For the live map-trace to work, keep engine speed and the load/MAP channels ticked.");

        var quick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
        var all = new Button { Content = "Select all", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 8, 0) };
        var none = new Button { Content = "Select none", Padding = new Thickness(8, 2, 8, 2) };
        all.Click += (_, _) => { foreach (var (_, b) in _boxes) b.IsChecked = true; };
        none.Click += (_, _) => { foreach (var (_, b) in _boxes) b.IsChecked = false; };
        quick.Children.Add(all);
        quick.Children.Add(none);
        Body.Children.Add(quick);

        var list = new StackPanel();
        foreach (var group in catalog.GroupBy(p => p.Group))
        {
            list.Children.Add(new TextBlock
            {
                Text = group.Key, FontWeight = FontWeights.SemiBold, FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["Muted"], Margin = new Thickness(0, 8, 0, 3),
            });
            foreach (var p in group)
            {
                var box = new CheckBox
                {
                    Content = $"{p.Name}  ({p.Unit})",
                    IsChecked = current.Contains(p.Id),
                    Foreground = (Brush)Application.Current.Resources["Text"],
                    Margin = new Thickness(6, 2, 0, 2), FontSize = 12,
                };
                _boxes.Add((p.Id, box));
                list.Children.Add(box);
            }
        }
        Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        AddButton("Cancel", () => DialogResult = false);
        AddButton("Use automatic", () => { UseAutomatic = true; DialogResult = true; });
        AddButton("Log selected", Accept, primary: true);
    }

    private void Accept()
    {
        ChosenIds = _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Id).ToList();
        if (ChosenIds.Count == 0)
        {
            MessageBox.Show(this, "Tick at least one channel, or choose \"Use automatic\".", "Nothing selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}

/// <summary>Asks before turning on expert mode for a ROM RayTuned doesn't recognise.</summary>
public sealed class ExpertWindow : RtDialog
{
    public ExpertWindow() : base("Expert mode")
    {
        Para("RayTuned doesn't recognise this ROM, so it can't confirm it's a factory ROM. Its checksums are fine, but it might " +
             "already be tuned, or be a version nobody has checked yet.", false);
        Para("In expert mode you can edit and save it anyway. The saved tune still records the original bytes, so this exact file can be rebuilt. " +
             "Only do this if you know where the file came from.");
        var box = new CheckBox { Content = "I know where this ROM came from and accept the risk", Foreground = (Brush)Application.Current.Resources["Text"], Margin = new Thickness(0, 6, 0, 0) };
        Body.Children.Add(box);
        AddButton("Cancel", () => DialogResult = false);
        var ok = AddButton("Turn on expert mode", () => DialogResult = true, primary: true);
        ok.IsEnabled = false;
        box.Checked += (_, _) => ok.IsEnabled = true;
        box.Unchecked += (_, _) => ok.IsEnabled = false;
    }
}
