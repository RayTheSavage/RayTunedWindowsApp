using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RayTuned.App;
using RayTuned.Core;
using static RayTuned.Screens.Program;

namespace RayTuned.Screens;

/// <summary>A whole 4 MB file of a 2022+ car: opened, changed, saved, opened again and brought back from the history. Needs a real one.</summary>
internal static class Whole
{
    private static bool Says(DependencyObject root, string text) => Find<TextBlock>(root).Any(x => x.IsVisible && x.Text.Contains(text));

    public static async Task Run(MainWindow main, TuneDocument doc, string rom)
    {
        var original = File.ReadAllBytes(rom);
        var cal = doc.Status.CalId!;
        Check(original.Length == 0x400000 && doc.Front!.Length == RomFile.FrontSize && doc.CanEdit && doc.Status.Layout == RomLayout.Rh850, $"whole: {cal} opens from a 4 MB file, ready to edit");
        await Task.Delay(300);
        Check(Says(main.Tune, cal), "whole: the page shows its calibration");
        Check(!doc.Definition.Tables.Any(t => doc.Table(t.Name) == null && doc.Switch(t.Name) == null), $"whole: all {doc.Definition.Tables.Count} tables open");
        var ign = doc.Table(doc.Definition.Tables.First(t => t.Name.StartsWith("Primary Ignition")).Name)!;
        main.Tune.OpenTable(ign.Name);
        await Shot(main, "160-whole-open");

        void Change(TuneDocument d, int row, double by) { var t = d.Table(ign.Name)!; d.SetValues(t, TableTools.Add(t, d.Values(t), new CellRange(row, 6, row + 1, 9), by), "test"); }
        var file = Path.Combine(AppPaths.DataRoot, "whole_tune.bin");
        Change(doc, 3, -0.7);
        File.WriteAllBytes(file, doc.ToFile(doc.BuildTune()));
        doc.FilePath = file;
        Change(doc, 9, -1.1);
        // A save asks about warnings; press Save if it does.
        var answer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        answer.Tick += (_, _) => { if (Application.Current.Windows.OfType<SaveTuneWindow>().FirstOrDefault(w => w.IsVisible) is { } w && Find<Button>(w).FirstOrDefault(b => b.IsDefault) is { } ok) Click(ok); };
        answer.Start();
        Check(main.SaveTune(false), "whole: the tune saves");
        answer.Stop();
        var saved = File.ReadAllBytes(file);
        Check(saved.Length == original.Length && saved.AsSpan(0, RomFile.FrontSize).SequenceEqual(original.AsSpan(0, RomFile.FrontSize)), "whole: the file is 4 MB again, with the front as it was");
        Check(saved.AsSpan(RomFile.FrontSize).SequenceEqual(doc.BuildTune()) && RomLayout.Rh850.Checksum.IsValid(saved[RomFile.FrontSize..]), "whole: the rest is the tune, with its checksum right");
        int most = 2 * ign.Codec.Count * ign.Codec.BytesPer + 2, differ = Enumerable.Range(0, saved.Length).Count(i => saved[i] != original[i]);
        Check(differ > 2 && differ <= most, $"whole: {differ} bytes differ from the original");
        Check(File.ReadAllBytes(rom).AsSpan().SequenceEqual(original), "whole: the original file is untouched");

        await main.OpenRomAsync(file);
        Check(main.Tune.Session!.Doc is { CanEdit: true, Status.Kind: RomKind.Unverified } two && two != doc && two.Front != null && two.Values(two.Table(ign.Name)!).SequenceEqual(doc.Values(ign)), "whole: the saved tune opens with the changes in it");
        await main.CompareWithAsync(rom);
        await Until(() => Find<TextBlock>(main.Tune).Any(x => x.IsVisible && x.Text.StartsWith("Compare with stock_rom")), "whole: it compares with the original");
        await Shot(main, "161-whole-compare");

        main.Go("history"); await Task.Delay(300);
        Click(ButtonNamed(main.HistoryPage, "Open this version")!);
        await Until(() => main.Tune.Session?.Doc is { } d && !File.Exists(d.FilePath), "whole: the version in the history opens");
        var past = main.Tune.Session!.Doc;
        Check(past.ToFile(past.Work).SequenceEqual(saved), "whole: it's the whole file, so saving it gives 4 MB too");

        main.Go("flash"); main.Flash.UseFile(rom); await Task.Delay(300);
        Check(ButtonNamed(main.Flash, "Write to the car") is not { IsEnabled: true }, "whole: it can't be written to a car");
        await Shot(main, "162-whole-flash");
    }
}
