using System.Windows;
using System.Windows.Controls;
using RayTuned.App.Hardware;

namespace RayTuned.App;

/// <summary>
/// The one place to connect to the car, in the top chrome. Picks an adapter and drives the app's single
/// <see cref="AppConnection"/>; every screen reads that same connection, so there's never a second one
/// fighting for the port.
/// </summary>
public partial class ConnectionBar : UserControl
{
    private MainWindow _main = null!;
    private AppConnection _conn = null!;

    public ConnectionBar()
    {
        InitializeComponent();
    }

    public void Bind(MainWindow main)
    {
        _main = main;
        _conn = main.Connection;
        _conn.Changed += Render;
        _conn.RateChanged += RenderRate;
        RefreshAdapters();
        Render();
    }

    /// <summary>Updates just the live-rate pill (the "cable speed"), fired often while logging.</summary>
    private void RenderRate()
    {
        if (_conn.State == ConnState.Connected && _conn.Hz is double hz)
        {
            RatePill.Visibility = Visibility.Visible;
            var ms = _conn.LastReadMs is double m ? $" · {m:F0} ms" : "";
            TxtRate.Text = $"{hz:F0} Hz{ms}";
        }
        else RatePill.Visibility = Visibility.Collapsed;
    }

    private void RefreshAdapters()
    {
        var list = Adapters.Discover();
        Cmb.ItemsSource = list;
        if (Cmb.SelectedIndex < 0 && list.Count > 0) Cmb.SelectedIndex = 0;
        _conn.Selected = Cmb.SelectedItem as AdapterChoice;
        Cmb.SelectionChanged -= Cmb_SelectionChanged;
        Cmb.SelectionChanged += Cmb_SelectionChanged;
    }

    private void Cmb_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        _conn.Selected = Cmb.SelectedItem as AdapterChoice;
    }

    private void Rescan_Click(object sender, RoutedEventArgs e) => RefreshAdapters();

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (Cmb.SelectedItem is not AdapterChoice choice)
        {
            TxtStatus.Text = "No adapter found. Plug in the cable and press ↻.";
            return;
        }
        try { await _conn.ConnectAsync(choice); }
        catch { /* error is surfaced by Render via _conn.Error */ }
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e) => await _conn.DisconnectAsync();

    private void Raw_Click(object sender, RoutedEventArgs e) => _main.ShowTraffic();

    private void Render()
    {
        switch (_conn.State)
        {
            case ConnState.Connected:
                DiscPanel.Visibility = Visibility.Collapsed;
                ConnPanel.Visibility = Visibility.Visible;
                var i = _conn.Info;
                var volts = _conn.Volts is double v ? $" · {v:F1} V" : "";
                TxtInfo.Text = $"{i?.Vehicle.Name} · {i?.CalId ?? i?.RomId ?? "unknown cal"}{volts} · {_conn.Mode}";
                TxtStatus.Text = "";
                break;
            case ConnState.Connecting:
                DiscPanel.Visibility = Visibility.Collapsed;
                ConnPanel.Visibility = Visibility.Collapsed;
                TxtStatus.Text = "Connecting…";
                break;
            default:
                DiscPanel.Visibility = Visibility.Visible;
                ConnPanel.Visibility = Visibility.Collapsed;
                TxtStatus.Text = _conn.Error is { } err ? $"Couldn't connect: {err}" : "";
                if (Cmb.Items.Count == 0) RefreshAdapters();
                break;
        }
        RenderRate();
    }
}
