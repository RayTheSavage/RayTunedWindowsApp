using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// The write / flash screen. Takes over the connected session, requires a verified stock backup, then writes
/// a RayTune to the ECU over the SH72543/SH72544 bootloader. Writing is unlocked (no bench gate), but the
/// other gates — wired cable, a complete backup, no foreign ROM, checksums fixed and verified — still apply;
/// <see cref="EcuFlasher"/> enforces them and refuses with a plain reason, changing nothing on a failed gate.
/// </summary>
public partial class FlashView : UserControl
{
    private readonly MainWindow _main;
    private readonly AppConnection _conn;

    private EcuSession? _session => _conn.Session;
    private EcuInfo? _info => _conn.Info;

    private RomBackup? _backup;
    private byte[]? _writeBytes;
    private string? _writePath;
    private double? _volts;

    private CancellationTokenSource? _backupCts;
    private CancellationTokenSource? _flashCts;
    private bool _flashing;

    public FlashView(MainWindow main)
    {
        _main = main;
        _conn = main.Connection;
        InitializeComponent();

        var info = _conn.Info;
        var v = info?.Vehicle;
        TxtCar.Text = info != null
            ? $"{v!.Name}  ·  {info.CalId ?? info.RomId ?? "unknown cal"}  ·  {_conn.Mode}"
            : "Not connected — connect your car from the top bar.";
        _volts = _conn.Volts;
        Unloaded += (_, _) => { if (!_flashing) _backupCts?.Cancel(); };
        _ = ReadVoltageAsync();
    }

    private async Task ReadVoltageAsync()
    {
        if (_session == null) return;
        try { _volts = await Obd2.ReadVoltageAsync(_session.Ecu); } catch { _volts = _conn.Volts; }
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        var session = _session;
        if (session == null) return;
        _backupCts = new CancellationTokenSource();
        BtnBackup.IsEnabled = false;
        BtnCancelBackup.IsEnabled = true;
        BackupProgress.Visibility = Visibility.Visible;
        BackupProgress.Value = 0;
        TxtBackup.Text = "Starting…";
        try
        {
            void Progress(string step, double frac) => Dispatcher.Invoke(() =>
            {
                BackupProgress.Value = frac;
                TxtBackup.Text = $"{step}… {frac * 100:F0}%";
            });
            var backup = await session.BackupRomAsync(s => Dispatcher.Invoke(() => TxtBackup.Text = s), Progress, _backupCts.Token);

            var name = (_info?.CalId ?? _info?.RomId ?? "rom").Trim();
            var dlg = new SaveFileDialog
            {
                Title = "Save the stock backup (keep this file safe)",
                Filter = "ROM backup (*.bin)|*.bin|All files (*.*)|*.*",
                FileName = $"{name}_backup_{DateTime.Now:yyyyMMdd_HHmmss}.bin",
            };
            if (dlg.ShowDialog(_main) == true)
            {
                await File.WriteAllBytesAsync(dlg.FileName, backup.Rom);
                Settings.Current.AddRecent(dlg.FileName);
            }
            _backup = backup;
            var kind = RomCheck.Classify(backup.Rom).Kind;
            TxtBackup.Text = $"Backed up {backup.Rom.Length / 1024} KB (current ROM: {kind}). Restore point saved.";
            UpdateChecklist();
        }
        catch (OperationCanceledException) { TxtBackup.Text = "Backup stopped."; }
        catch (Exception ex) { TxtBackup.Text = $"Backup failed: {ex.Message}"; }
        finally
        {
            BtnBackup.IsEnabled = true;
            BtnCancelBackup.IsEnabled = false;
            _backupCts = null;
        }
    }

    private void CancelBackup_Click(object sender, RoutedEventArgs e) => _backupCts?.Cancel();

    private void LoadBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Load the stock backup (from the owner's RayTuned Android app)",
            Filter = "ROM backup (*.bin;*.rom)|*.bin;*.rom|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(_main) != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dlg.FileName);
            if (WritePreflight.PrepareImage(bytes) == null)
            {
                TxtBackup.Text = $"{Path.GetFileName(dlg.FileName)} — not a 2 MB / 2.5 MB FA20DIT ROM, so it can't be a restore point for this car.";
                _backup = null;
                UpdateChecklist();
                return;
            }
            _backup = new RomBackup(bytes, null);
            var kind = RomCheck.Classify(bytes).Kind;
            TxtBackup.Text = $"Loaded {Path.GetFileName(dlg.FileName)} ({bytes.Length / 1024} KB, {kind}). Kept as the restore point.";
            UpdateChecklist();
        }
        catch (Exception ex)
        {
            TxtBackup.Text = $"Couldn't read that file: {ex.Message}";
            _backup = null;
            UpdateChecklist();
        }
    }

    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose the tune to write",
            Filter = "ROM / RayTune (*.bin;*.rom)|*.bin;*.rom|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(_main) != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dlg.FileName);
            if (WritePreflight.IsOtherToolsEncryptedFile(bytes))
            {
                TxtFile.Text = $"{Path.GetFileName(dlg.FileName)} — this is another tool's encrypted ROM. RayTuned can't write it.";
                _writeBytes = null;
                UpdateChecklist();
                return;
            }
            var image = WritePreflight.PrepareImage(bytes);
            if (image == null)
            {
                TxtFile.Text = $"{Path.GetFileName(dlg.FileName)} — not a 2 MB FA20DIT ROM RayTuned can write.";
                _writeBytes = null;
                UpdateChecklist();
                return;
            }
            _writeBytes = bytes;
            _writePath = dlg.FileName;
            var kind = RomCheck.Classify(image.Full).Kind;
            TxtFile.Text = $"{Path.GetFileName(dlg.FileName)}  ·  {image.CalId}  ·  {kind}";
            UpdateChecklist();
        }
        catch (Exception ex)
        {
            TxtFile.Text = $"Couldn't read that file: {ex.Message}";
            _writeBytes = null;
            UpdateChecklist();
        }
    }

    private void UpdateChecklist()
    {
        // FR-S / BRZ / 86 (FA20 Denso SH72531): reading a backup is wired, but writing isn't — the flash path
        // is still being verified on the bench. Keep the write controls off so nothing can start a write.
        bool denso = DensoSh72531Flasher.IsFa20Sh72531(_info?.CalId);
        BtnRestore.IsEnabled = _backup != null && !_flashing && _session != null && !denso;
        // Recovery is for an ECU that WON'T connect; a connected ECU is healthy — that's what Restore is for.
        BtnRecover.IsEnabled = _backup != null && !_flashing && !_conn.IsConnected;
        TxtRecover.Text = _conn.IsConnected
            ? "The ECU is connected and answering, so it isn't stuck — use Restore in step 1 instead."
            : _backup == null ? "Load your stock backup in step 1 first." : "";
        if (denso)
        {
            BtnFlash.IsEnabled = false;
            TxtChecklist.Text = _backup != null
                ? "FR-S / BRZ / 86: stock backup read. Writing this ECU isn't enabled yet, so there's nothing to flash here."
                : "FR-S / BRZ / 86: you can read a stock backup (step 1). Writing this ECU isn't enabled yet.";
            return;
        }
        if (_session is not { } session) { TxtChecklist.Text = "Not connected — connect your car from the top bar."; BtnFlash.IsEnabled = false; return; }
        if (_writeBytes == null) { TxtChecklist.Text = "Choose a tune to write (step 2)."; BtnFlash.IsEnabled = false; return; }

        var image = WritePreflight.PrepareImage(_writeBytes)!;
        var problem = WritePreflight.Problem(session.Link, image, _backup, _volts);
        if (problem != null)
        {
            TxtChecklist.Text = "✗ " + problem;
            BtnFlash.IsEnabled = false;
            return;
        }
        var voltNote = _volts is double v ? $"{v:F1} V" : "voltage not reported";
        var backupNote = _backup != null ? "✓ backup loaded" : "⚠ no backup loaded (recommended)";
        TxtChecklist.Text = $"✓ ROM valid for {image.Region.Name} · ✓ wired cable · ✓ {voltNote} · {backupNote}. " +
                            "The ECU type and key are checked once more at the start of the write.";
        BtnFlash.IsEnabled = true;
    }

    private void Flash_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _writeBytes == null) return;
        var image = WritePreflight.PrepareImage(_writeBytes)!;

        var backupLine = _backup != null
            ? "If it fails, restore the backup from step 1."
            : "⚠ No backup is loaded — if this fails you need the owner's stock backup to recover the ECU.";
        var confirm = MessageBox.Show(_main,
            $"Write {Path.GetFileName(_writePath)} (cal {image.CalId}, {image.Region.Name}) to the ECU?\n\n" +
            $"This ERASES the engine computer and rewrites it. {backupLine} " +
            "Make sure the engine is OFF with a charger on the battery.\n\nContinue?",
            "Write to ECU", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        _ = RunWriteAsync((s, note, prog, ct) => EcuFlasher.FlashAsync(s, _writeBytes!, _backup, _volts, note, prog, ct));
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _backup == null) return;
        var confirm = MessageBox.Show(_main,
            "Write the loaded backup back to the ECU (restore to stock)?\n\n" +
            "This ERASES the engine computer and rewrites it with the backup from step 1 — the recovery after a bad or failed write. " +
            "Make sure the engine is OFF with a charger on the battery.\n\nContinue?",
            "Restore backup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        _ = RunWriteAsync((s, note, prog, ct) => EcuFlasher.RestoreAsync(s, _backup!, _volts, note, prog, ct));
    }

    private async void Recover_Click(object sender, RoutedEventArgs e)
    {
        if (_backup == null || _conn.IsConnected) return;
        var confirm = MessageBox.Show(_main,
            "Recover the ECU by writing the loaded backup straight back?\n\n" +
            "Use this only when a write was interrupted and the ECU no longer answers a normal connect. RayTuned first " +
            "checks the ECU is sitting in its flash kernel — if it's running normally, nothing is written.\n\n" +
            "Ignition ON, engine off, charger on the battery. Continue?",
            "Recover stuck ECU", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        EcuSession session;
        try { session = await _conn.OpenForRecoveryAsync(); }
        catch (Exception ex)
        {
            TxtRecover.Foreground = (System.Windows.Media.Brush)FindResource("Bad");
            TxtRecover.Text = $"Couldn't open the cable: {ex.Message}";
            return;
        }
        try
        {
            await RunWriteAsync(session, (s, note, prog, ct) => EcuFlasher.RecoverAsync(s, _backup!, note, prog, ct));
        }
        finally
        {
            try { await session.CloseAsync(); } catch { /* ignore */ }
        }
    }

    /// <summary>Shared machinery for a write (flash or restore): disable controls, show progress, report the outcome.</summary>
    private Task RunWriteAsync(Func<EcuSession, Action<string>, Action<double>, CancellationToken, Task<int>> write)
        => _session is { } session ? RunWriteAsync(session, write) : Task.CompletedTask;

    private async Task RunWriteAsync(EcuSession session, Func<EcuSession, Action<string>, Action<double>, CancellationToken, Task<int>> write)
    {
        _flashCts = new CancellationTokenSource();
        _flashing = true;
        BtnFlash.IsEnabled = false;
        BtnRestore.IsEnabled = false;
        BtnRecover.IsEnabled = false;
        BtnBackup.IsEnabled = false;
        BtnLoadBackup.IsEnabled = false;
        BtnPick.IsEnabled = false;
        BtnCancelFlash.IsEnabled = true;
        FlashProgress.Visibility = Visibility.Visible;
        FlashProgress.Value = 0;
        TxtFlash.Foreground = (System.Windows.Media.Brush)FindResource("Muted");
        TxtFlash.Text = "Starting…";
        try
        {
            void Note(string s) => Dispatcher.Invoke(() => TxtFlash.Text = s);
            void Progress(double f) => Dispatcher.Invoke(() =>
            {
                FlashProgress.Value = f;
                TxtFlash.Text = $"Writing… {f * 100:F0}%";
            });
            int written = await write(session, Note, Progress, _flashCts.Token);
            TxtFlash.Foreground = (System.Windows.Media.Brush)FindResource("Ok");
            TxtFlash.Text = $"Done — wrote {written / 1024} KB and the ECU verified its checksum. " +
                            "Turn the ignition off, wait a few seconds, then back on before starting.";
        }
        catch (OperationCanceledException)
        {
            TxtFlash.Foreground = (System.Windows.Media.Brush)FindResource("Warn");
            TxtFlash.Text = "Write stopped. If the ECU was already erased, re-flash or restore the backup before starting the car.";
        }
        catch (FlashException ex)
        {
            TxtFlash.Foreground = (System.Windows.Media.Brush)FindResource("Bad");
            TxtFlash.Text = ex.Message;
        }
        catch (Exception ex)
        {
            TxtFlash.Foreground = (System.Windows.Media.Brush)FindResource("Bad");
            TxtFlash.Text = $"Write failed: {ex.Message}. If the ECU was erased, restore the backup before starting the car.";
        }
        finally
        {
            _flashing = false;
            BtnBackup.IsEnabled = true;
            BtnLoadBackup.IsEnabled = true;
            BtnPick.IsEnabled = true;
            BtnCancelFlash.IsEnabled = false;
            _flashCts = null;
            UpdateChecklist();
        }
    }

    private void CancelFlash_Click(object sender, RoutedEventArgs e) => _flashCts?.Cancel();

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_flashing)
        {
            MessageBox.Show(_main, "A write is in progress. Stop it first.", "RayTuned", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _backupCts?.Cancel();
        // The connection stays — it's the app's, not this screen's — so just go back.
        _main.ShowConnect();
    }
}
