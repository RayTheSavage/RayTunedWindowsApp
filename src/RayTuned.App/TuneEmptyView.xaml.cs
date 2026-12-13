using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace RayTuned.App;

/// <summary>
/// The default landing screen when no ROM is open: the tuning view's empty state. Prompts to open a ROM,
/// connect the car, or review a log, and lists recent files. Opening a ROM replaces this with the editor.
/// </summary>
public partial class TuneEmptyView : UserControl
{
    private readonly MainWindow _main;

    public TuneEmptyView(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        var recent = Settings.Current.RecentFiles.Where(File.Exists).ToList();
        Recent.ItemsSource = recent;
        TxtNoRecent.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenRom_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open a ROM",
            Filter = "ROM files (*.bin;*.hex;*.rom)|*.bin;*.hex;*.rom|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(_main) == true) _main.OpenRom(dlg.FileName);
    }

    private void Connect_Click(object sender, RoutedEventArgs e) => _main.ShowConnect();

    private void ReviewLog_Click(object sender, RoutedEventArgs e) => _main.ShowLogReview();

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path }) _main.OpenRom(path);
    }
}
