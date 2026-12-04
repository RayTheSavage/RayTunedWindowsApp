using System.Windows;
using System.Windows.Threading;

namespace RayTuned.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // A crash should explain itself instead of closing silently. Unsaved work is lost either way, so say so.
        DispatcherUnhandledException += (_, ev) =>
        {
            MessageBox.Show($"Something went wrong:\n\n{ev.Exception.Message}\n\nRayTuned will try to keep going. If it keeps happening, save your work under a new name and restart.",
                "RayTuned", MessageBoxButton.OK, MessageBoxImage.Error);
            ev.Handled = true;
        };
        base.OnStartup(e);
    }
}
