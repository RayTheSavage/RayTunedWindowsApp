using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using RayTuned.Core;

namespace RayTuned.App;

public partial class App : Application
{
    public static string Version => typeof(App).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0";
    /// <summary>The start of the commit this copy was built from, so two builds of one version can be told apart.</summary>
    public static string? Build => typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+') is [_, { Length: >= 7 } id] ? id[..7] : null;
    /// <summary>Where the source of this program is. The GPL asks for it to be easy to find.</summary>
    public const string SourceUrl = "https://github.com/RayTheSavage/RayTunedWindowsApp";

    /// <summary>Lets the screen tests place the window off screen before it appears.</summary>
    public static Action<MainWindow>? BeforeShow { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        // A crash explains itself and leaves a file to look at, instead of closing silently.
        DispatcherUnhandledException += (_, ev) =>
        {
            var file = Path.Combine(AppPaths.DataRoot, "error.txt");
            try { File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} RayTuned {Version}\n{ev.Exception}\n\n"); } catch { }
            Journal.Add($"Crash: {ev.Exception.GetType().Name}: {ev.Exception.Message}");
            MessageBox.Show($"Something went wrong:\n\n{ev.Exception.Message}\n\nDetails were written to {file}. Save your tune under a new name, then restart RayTuned.\n\nHelp, Report a problem puts them in a report you can send.",
                "RayTuned", MessageBoxButton.OK, MessageBoxImage.Error);
            ev.Handled = true;
        };
        base.OnStartup(e);
        Journal.Add($"RayTuned {Version}{(Build is { } b ? $" ({b})" : "")} started on Windows {Environment.OSVersion.Version}{(AppPaths.IsPortable ? ", portable" : "")}");
        var main = new MainWindow();
        MainWindow = main;
        BeforeShow?.Invoke(main);
        main.Show();
    }
}
