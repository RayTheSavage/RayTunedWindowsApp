using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// The trouble-codes screen. Reads OBD-II diagnostic trouble codes (stored / pending / permanent) over the one
/// app <see cref="AppConnection"/>, and can clear them. Reading is passive; clearing is a mode-04 write that
/// only ever happens from the explicit "Clear codes" button, after a confirmation.
/// </summary>
public partial class DtcView : UserControl
{
    private readonly MainWindow _main;
    private AppConnection? _conn;
    private bool _busy;

    public DtcView(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        _conn = main.Connection;
        _conn.Changed += OnConnChanged;
        Unloaded += (_, _) => { if (_conn != null) _conn.Changed -= OnConnChanged; };
        Sync();
    }

    private void OnConnChanged() => Sync();

    private void Sync()
    {
        bool connected = _conn?.IsConnected == true;
        BtnRead.IsEnabled = connected && !_busy;
        BtnClear.IsEnabled = connected && !_busy;
        if (!connected)
            TxtStatus.Text = "Connect to the car from the top bar, then press Read codes.";
        else if (!_busy)
            TxtStatus.Text = $"{_conn!.Info?.Vehicle.Name ?? "Connected"} · ready. Press Read codes.";
    }

    /// <summary>Reads all three code types and shows them. Public so the offline demo can drive it.</summary>
    public async Task RunReadAsync()
    {
        var session = _conn?.Session;
        if (session == null || _busy) return;
        _busy = true;
        Sync();
        TxtStatus.Text = "Reading codes…";
        try
        {
            var codes = await Task.Run(() => TroubleCodes.ReadAllAsync(session.Ecu));
            ShowCodes(codes);
            TxtStatus.Text = $"Read {codes.Count} code{(codes.Count == 1 ? "" : "s")} · {DateTime.Now:t}.";
        }
        catch (Exception ex) { TxtStatus.Text = $"Couldn't read codes: {ex.Message}"; }
        finally { _busy = false; Sync(); }
    }

    private async void Read_Click(object sender, RoutedEventArgs e) => await RunReadAsync();

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var session = _conn?.Session;
        if (session == null || _busy) return;

        var ok = MessageBox.Show(_main,
            "Clear all stored trouble codes and turn off the check-engine light?\n\n" +
            "This also erases freeze-frame data and readiness monitors. If a fault is still present, the code will come back. " +
            "Permanent codes only clear once the fault is actually gone.",
            "Clear trouble codes", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (ok != MessageBoxResult.OK) return;

        _busy = true;
        Sync();
        TxtStatus.Text = "Clearing codes…";
        try
        {
            bool cleared = await Task.Run(() => TroubleCodes.ClearAsync(session.Ecu));
            if (!cleared)
            {
                TxtStatus.Text = "The ECU didn't accept the clear. Try again with the engine off and ignition on.";
                return;
            }
            var codes = await Task.Run(() => TroubleCodes.ReadAllAsync(session.Ecu));
            ShowCodes(codes);
            TxtStatus.Text = codes.Count == 0
                ? $"Cleared. No codes remaining · {DateTime.Now:t}."
                : $"Cleared, but {codes.Count} code(s) came back (fault still present) · {DateTime.Now:t}.";
        }
        catch (Exception ex) { TxtStatus.Text = $"Couldn't clear codes: {ex.Message}"; }
        finally { _busy = false; Sync(); }
    }

    private void ShowCodes(IReadOnlyList<Dtc> codes)
    {
        CodeGrid.ItemsSource = codes;
        CodeGrid.Visibility = codes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtEmpty.Visibility = codes.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        TxtListHeader.Text = codes.Count > 0 ? $"Codes ({codes.Count})" : "Codes";
        if (codes.Count == 0)
        {
            TxtEmpty.Text = "No trouble codes. 🎉";
            SetBanner("No trouble codes", ok: true);
        }
        else
        {
            int stored = codes.Count(c => c.Kind == DtcKind.Stored);
            int pending = codes.Count(c => c.Kind == DtcKind.Pending);
            int perm = codes.Count(c => c.Kind == DtcKind.Permanent);
            var parts = new List<string>();
            if (stored > 0) parts.Add($"{stored} stored");
            if (pending > 0) parts.Add($"{pending} pending");
            if (perm > 0) parts.Add($"{perm} permanent");
            SetBanner($"{codes.Count} code{(codes.Count == 1 ? "" : "s")}  —  {string.Join(", ", parts)}", ok: false);
        }
    }

    private void SetBanner(string text, bool ok)
    {
        TxtBanner.Text = text;
        var (bg, line) = ok ? ("OkSoft", "Ok") : ("WarnSoft", "Warn");
        Banner.Background = (Brush)FindResource(bg);
        Banner.BorderBrush = (Brush)FindResource(line);
        TxtBanner.Foreground = (Brush)FindResource(line);
    }
}
