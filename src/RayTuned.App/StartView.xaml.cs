using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

public partial class StartView : UserControl
{
    private readonly MainWindow _main;

    public StartView(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        Refresh();
    }

    private void Refresh()
    {
        var s = Settings.Current;
        Recent.ItemsSource = s.RecentFiles.Where(File.Exists).ToList();
        TxtNoRecent.Visibility = Recent.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Folders.ItemsSource = s.DefinitionFolders.ToList();
        MainWindow.Library.Folders.Clear();
        MainWindow.Library.Folders.AddRange(s.DefinitionFolders);
        TxtDefCount.Text = "Reading definitions…";
        Task.Run(() =>
        {
            MainWindow.Library.Refresh();
            var defs = MainWindow.Library.All.Where(d => !d.IsBase).ToList();
            var problems = MainWindow.Library.Problems.ToList();
            return (defs.Count, problems);
        }).ContinueWith(t =>
        {
            var (count, problems) = t.Result;
            TxtDefCount.Text = s.DefinitionFolders.Count == 0
                ? "No folders yet."
                : $"{count} ROM definition{(count == 1 ? "" : "s")} found." + (problems.Count > 0 ? $" {problems.Count} file(s) couldn't be read: {string.Join("; ", problems.Take(3))}" : "");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void LogCar_Click(object sender, RoutedEventArgs e) => _main.ShowConnect();

    private void ReviewLog_Click(object sender, RoutedEventArgs e) => _main.ShowLogReview();

    private void Knock_Click(object sender, RoutedEventArgs e) => _main.ShowKnock();

    private void Codes_Click(object sender, RoutedEventArgs e) => _main.ShowCodes();

    private void OpenTune_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open a ROM",
            Filter = "ROM files (*.bin;*.hex;*.rom)|*.bin;*.hex;*.rom|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(_main) == true) _main.OpenRom(dlg.FileName);
    }

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path }) _main.OpenRom(path);
    }

    private async void DownloadDefs_Click(object sender, RoutedEventArgs e)
    {
        BtnDownload.IsEnabled = false;
        TxtDownload.Visibility = Visibility.Visible;
        TxtDownload.Text = "Starting…";
        try
        {
            var target = DefinitionsDownloader.DefaultTargetDir;
            void Step(string s) => Dispatcher.Invoke(() => TxtDownload.Text = s);
            var result = await Task.Run(() => DefinitionsDownloader.UpdateAllAsync(target, Step));

            // Make sure RayTuned reads the folder it just filled.
            if (!Settings.Current.DefinitionFolders.Contains(target, StringComparer.OrdinalIgnoreCase))
            {
                Settings.Current.DefinitionFolders.Add(target);
                Settings.Current.Save();
            }

            var msg = $"Downloaded {result.Calibrations} calibrations from {result.Platforms} platform file(s).";
            if (result.Problems.Count > 0) msg += $" Problems: {string.Join("; ", result.Problems)}";
            TxtDownload.Text = msg;
            Refresh();
        }
        catch (Exception ex)
        {
            TxtDownload.Text = $"Couldn't download: {ex.Message}";
        }
        finally
        {
            BtnDownload.IsEnabled = true;
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (PickFolder(_main) is string folder && !Settings.Current.DefinitionFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            Settings.Current.DefinitionFolders.Add(folder);
            Settings.Current.Save();
            Refresh();
        }
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string folder })
        {
            Settings.Current.DefinitionFolders.Remove(folder);
            Settings.Current.Save();
            Refresh();
        }
    }

    public static string? PickFolder(Window owner)
    {
        var dlg = new OpenFolderDialog { Title = "Pick the folder that holds your definition files" };
        return dlg.ShowDialog(owner) == true ? dlg.FolderName : null;
    }
}

/// <summary>Shows just the file name of a path.</summary>
public sealed class FileNameConverter : IValueConverter
{
    public static readonly FileNameConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Path.GetFileName(value as string ?? "");
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
