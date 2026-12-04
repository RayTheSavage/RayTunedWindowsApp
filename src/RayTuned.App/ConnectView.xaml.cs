using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// The "Your car" screen: shows what the shared <see cref="AppConnection"/> found and offers ROM backup and a
/// way into flashing. It doesn't connect — the one connect control lives in the top bar; this screen just
/// reflects that one connection.
/// </summary>
public partial class ConnectView : UserControl
{
    private readonly MainWindow _main;
    private readonly AppConnection _conn;
    private CancellationTokenSource? _backupCts;

    public ConnectView(MainWindow main)
    {
        _main = main;
        _conn = main.Connection;
        InitializeComponent();
        _conn.Changed += Render;
        Unloaded += (_, _) => { _conn.Changed -= Render; _backupCts?.Cancel(); };
        Render();
    }

    private void Render()
    {
        bool connected = _conn.IsConnected;
        NotConnected.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        CarPanel.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        BackupPanel.Visibility = connected && _conn.Session?.Link.CanReadRom == true ? Visibility.Visible : Visibility.Collapsed;
        if (!connected || _conn.Info is not { } info) return;

        var v = info.Vehicle;
        TxtVehicle.Text = v.Name;
        TxtVin.Text = info.Vin ?? "(not read)";
        TxtRomId.Text = info.RomId ?? "(none — not a Subaru, or no SSM)";
        TxtCalId.Text = info.CalId ?? "(not read)";
        TxtVolts.Text = _conn.Volts is double d ? $"{d:F1} V" : "(not reported)";
        TxtSupport.Text = $"{v.Platform.Family()} — {v.Platform.SupportNote()}  ·  {info.SupportedPids.Count} OBD-II PIDs";
    }

    private void Flash_Click(object sender, RoutedEventArgs e) => _main.ShowFlash();

    private void Knock_Click(object sender, RoutedEventArgs e) => _main.ShowKnock();

    /// <summary>Probes the ECU for its id every way we know and shows the raw replies, so a car that falls back
    /// to OBD/SSM can be diagnosed from ground truth (screenshot it, or send the saved trace).</summary>
    private async void Diagnose_Click(object sender, RoutedEventArgs e) => await RunDiagnosticAsync();

    /// <summary>Runs the ECU-id probe and shows the raw replies. Public so an offline demo run can drive it too.</summary>
    public async Task RunDiagnosticAsync()
    {
        if (_conn.Session is not { } session) return;
        DiagPanel.Visibility = Visibility.Visible;
        BtnDiag.IsEnabled = false;
        TxtDiag.Text = "Probing the ECU…";
        TxtDiagSaved.Text = "";
        try
        {
            var diag = await EcuDiag.ProbeIdsAsync(session.Ecu);
            TxtDiag.Text = diag;
            try
            {
                var path = Path.Combine(Path.GetTempPath(), "raytuned-ecuid.txt");
                await File.WriteAllTextAsync(path, diag);
                TxtDiagSaved.Text = $"Saved to {path}";
            }
            catch { /* showing it on screen is enough; the file is a convenience */ }
        }
        catch (Exception ex) { TxtDiag.Text = $"Diagnostic failed: {ex.Message}"; }
        finally { BtnDiag.IsEnabled = true; }
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (_conn.Session is not { } session) return;
        _backupCts = new CancellationTokenSource();
        BtnBackup.IsEnabled = false;
        BtnCancelBackup.IsEnabled = true;
        BackupProgress.Visibility = Visibility.Visible;
        BackupProgress.Value = 0;
        TxtBackupNote.Text = "Starting…";
        try
        {
            void Note(string s) => Dispatcher.Invoke(() => TxtBackupNote.Text = s);
            void Progress(string step, double frac) => Dispatcher.Invoke(() =>
            {
                BackupProgress.Value = frac;
                TxtBackupNote.Text = $"{step}… {frac * 100:F0}%";
            });

            var backup = await session.BackupRomAsync(Note, Progress, _backupCts.Token);

            var name = (_conn.Info?.CalId ?? _conn.Info?.RomId ?? "rom").Trim();
            var dlg = new SaveFileDialog
            {
                Title = "Save ROM backup",
                Filter = "ROM backup (*.bin)|*.bin|All files (*.*)|*.*",
                FileName = $"{name}_backup_{DateTime.Now:yyyyMMdd_HHmmss}.bin",
            };
            if (dlg.ShowDialog(_main) == true)
            {
                await File.WriteAllBytesAsync(dlg.FileName, backup.Rom);
                var stopped = backup.StoppedAt is int s ? $" (ECU stopped at 0x{s:X6}; saved everything up to there)" : "";
                TxtBackupNote.Text = $"Saved {backup.Rom.Length / 1024} KB to {dlg.FileName}{stopped}.";
                Settings.Current.AddRecent(dlg.FileName);
            }
            else
            {
                TxtBackupNote.Text = "Read finished. Save cancelled.";
            }
        }
        catch (OperationCanceledException) { TxtBackupNote.Text = "Backup stopped."; }
        catch (RomReadException ex) { TxtBackupNote.Text = ex.Message; }
        catch (Exception ex) { TxtBackupNote.Text = $"Backup failed: {ex.Message}"; }
        finally
        {
            BtnBackup.IsEnabled = true;
            BtnCancelBackup.IsEnabled = false;
            _backupCts = null;
        }
    }

    private void CancelBackup_Click(object sender, RoutedEventArgs e) => _backupCts?.Cancel();
}
