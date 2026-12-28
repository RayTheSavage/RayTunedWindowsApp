using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Every tune saved, read or written, car by car: when, what changed, and what the user wrote about it. Any of them can be opened again.</summary>
public sealed class HistoryView : Grid, IWorkspace
{
    private readonly MainWindow _main;
    private TuneHistory History => _main.History;
    private readonly ComboBox _car = new() { Margin = new Thickness(10, 10, 10, 4) };
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0) };
    private readonly TextBlock _title = Ui.Text("", size: 15, bold: true), _sub = Ui.Text("", "Muted"), _where = Ui.Text("", "Faint", 11.5), _changed = Ui.Text("", bold: true, wrap: true), _empty = Ui.Text("", "Muted", 13, wrap: true), _problem = Ui.Text("", "Warn", wrap: true);
    private readonly DataGrid _grid = new() { IsReadOnly = true };
    private readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 74, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Button _open = new() { Content = "Open this version", Style = Ui.S("Primary") }, _compare = new() { Content = "Compare with the open tune" }, _copy = new() { Content = "Save a copy…" }, _remove = new() { Content = "Remove…" };
    private readonly DockPanel _body = new() { Margin = new Thickness(18, 14, 18, 14) };
    private HistoryEntry? _entry;
    private bool _loading;
    /// <summary>Entries being compared now, or tried already with no result.</summary>
    private readonly HashSet<string> _tried = new();
    private Task _work = Task.CompletedTask;

    public HistoryView(MainWindow main)
    {
        _main = main;
        Background = Ui.B("Bg");
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320), MinWidth = 220, MaxWidth = 480 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        ColumnDefinitions.Add(new ColumnDefinition());
        var left = new DockPanel { Background = Ui.B("Panel") };
        DockPanel.SetDock(_car, Dock.Top); left.Children.Add(_car);
        DockPanel.SetDock(_problem, Dock.Top); left.Children.Add(_problem.With(12, 4, 12, 4));
        left.Children.Add(_list); Children.Add(left);
        var sp = new GridSplitter { ResizeBehavior = GridResizeBehavior.PreviousAndNext }; SetColumn(sp, 1); Children.Add(sp);

        void Top(FrameworkElement e) { DockPanel.SetDock(e, Dock.Top); _body.Children.Add(e); }
        Top(_title); Top(_sub.With(0, 2)); Top(_where.With(0, 2));
        var bar = new WrapPanel { Margin = new Thickness(0, 12, 0, 14) };
        foreach (var b in new[] { _open, _compare, _copy, _remove }) { b.Margin = new Thickness(0, 0, 6, 4); bar.Children.Add(b); }
        Top(bar);
        Top(Ui.Text("Notes", "Muted", 11.5, true).With(0, 0, 0, 4)); Top(_note.With(0, 0, 0, 14));
        Top(_changed.With(0, 0, 0, 6));
        void Col(string h, string path, double w, bool star = false) => _grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(path), Width = star ? new DataGridLength(w, DataGridLengthUnitType.Star) : new DataGridLength(w) });
        Col("Table", "Table", 3, true); Col("Cells", "Cells", 90); Col("Largest change", "Most", 2, true);
        _body.Children.Add(_grid);
        SetColumn(_body, 2); Children.Add(_body);
        _empty.HorizontalAlignment = HorizontalAlignment.Center; _empty.MaxWidth = 430; _empty.TextAlignment = TextAlignment.Center;
        SetColumn(_empty, 2); Children.Add(_empty);

        _car.SelectionChanged += (_, _) => { if (!_loading) Fill(null); };
        _list.SelectionChanged += (_, _) => { if (!_loading) ShowEntry((_list.SelectedItem as ListBoxItem)?.Tag as HistoryEntry); };
        _note.LostKeyboardFocus += (_, _) => KeepNote();
        _open.Click += async (_, _) => { if (Rom() is { } r) await _main.OpenCopyAsync(r, CopyName()); };
        _compare.Click += async (_, _) => { if (Rom() is { } r) await _main.CompareWithAsync(r, CopyName()); };
        _copy.Click += (_, _) => SaveCopy();
        _remove.Click += (_, _) => Remove();
        History.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) Shown(); });
        IsVisibleChanged += (_, _) => { if (!IsVisible) KeepNote(); };
        main.Closing += (_, _) => KeepNote();
    }

    private sealed record Row(HistoryChange C)
    {
        public string Table => C.Table;
        public string Cells => C.Text.Length > 0 ? "switch" : $"{C.Cells}";
        public string Most => C.Text.Length > 0 ? C.Text : C.Largest == 0 ? "" : $"{C.Largest:+0.###;-0.###} {C.Units}";
    }

    public void Shown()
    {
        var cars = History.Cars();
        var key = (_car.SelectedItem as ComboBoxItem)?.Tag as string;
        // The connected car first; otherwise the one looked at last.
        if (key == null && _main.Connection is { IsConnected: true, Info: { } info }) key = _main.Connection.Simulated ? "sim" : LogMeta.EndOf(info.Vin) is { } end ? "vin:" + end : info.CalId is { } cal ? "cal:" + cal.Trim() : null;
        _loading = true;
        _car.Items.Clear();
        foreach (var c in cars) _car.Items.Add(new ComboBoxItem { Content = c.Name, Tag = c.Key });
        _car.SelectedItem = _car.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == key) ?? _car.Items.Cast<ComboBoxItem>().FirstOrDefault();
        _loading = false;
        _car.Show(cars.Count > 0);
        _problem.Say(History.Problem ?? "", "Warn");
        Fill(_entry?.Id);
    }

    private void Fill(string? select)
    {
        var car = History.Cars().FirstOrDefault(c => c.Key == (_car.SelectedItem as ComboBoxItem)?.Tag as string);
        _loading = true;
        _list.Items.Clear();
        foreach (var e in car?.Entries ?? Array.Empty<HistoryEntry>())
        {
            var (word, colour) = Kind(e);
            var p = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
            var top = new DockPanel(); var w = Ui.Text(word, colour, 11.5, true); DockPanel.SetDock(w, Dock.Right); top.Children.Add(w); top.Children.Add(Ui.Text(Path.GetFileNameWithoutExtension(e.File)));
            p.Children.Add(top);
            p.Children.Add(Ui.Text($"{e.When:d MMM yyyy, HH:mm}" + (e.Changes is { } c ? c.Count == 0 ? "   no table changed" : c.Count == 1 ? "   1 table changed" : $"   {c.Count} tables changed" : ""), "Faint", 11.5).With(0, 1));
            if (e.Note.Length > 0) p.Children.Add(Ui.Text(e.Note.Split('\n')[0], "Muted", 11.5).With(0, 1));
            _list.Items.Add(new ListBoxItem { Content = p, Tag = e, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = e.File });
        }
        _list.SelectedItem = _list.Items.Cast<ListBoxItem>().FirstOrDefault(i => ((HistoryEntry)i.Tag).Id == select) ?? _list.Items.Cast<ListBoxItem>().FirstOrDefault();
        _loading = false;
        ShowEntry((_list.SelectedItem as ListBoxItem)?.Tag as HistoryEntry);
        WorkOut(car);
    }

    private static (string, string) Kind(HistoryEntry e) => e.Kind switch
    {
        HistoryKind.Written => ("Written to the car", "Ok"), HistoryKind.Failed => ("Write failed", "Bad"), HistoryKind.Read => ("Read from the car", "Accent"), _ => ("Saved", "Muted"),
    };

    private void ShowEntry(HistoryEntry? e)
    {
        if (e != _entry) KeepNote();
        bool same = e != null && e == _entry;
        _entry = e;
        _body.Show(e != null); _empty.Show(e == null);
        if (e == null) { _empty.Text = "Nothing here yet. From now on, every tune you save, read from a car or write to one is kept here with a list of what changed, so you can always go back to it."; return; }
        _title.Text = Path.GetFileName(e.File);
        _sub.Text = string.Join("   ", new[] { Kind(e).Item1, $"{e.When:dddd d MMMM yyyy, HH:mm}", e.CalId, $"{e.Size / 1024:N0} KB" }.Where(s => s.Length > 0));
        _where.Say(Path.GetDirectoryName(e.File) is { Length: > 0 } d ? d : "", "Faint");
        if (!same || !_note.IsKeyboardFocused) _note.Text = e.Note;
        _compare.IsEnabled = _main.Tune.Session != null; _compare.ToolTip = _compare.IsEnabled ? null : "Open a tune first";
        ToolTipService.SetShowOnDisabled(_compare, true);
        _grid.ItemsSource = e.Changes?.Select(c => new Row(c)).ToList();
        _grid.Show(e.Changes is { Count: > 0 });
        _changed.Text = e.Changes switch
        {
            { Count: 0 } => $"No table is different from {e.Against}.",
            { } c => $"{(c.Count == 1 ? "1 table" : $"{c.Count} tables")} changed from {e.Against}",
            null when _tried.Contains(e.Id) && !_busy.Contains(e.Id) => History.Before(e) == null ? "This is the first one, and there's no factory ROM of it on this PC to compare it with." : "What changed can't be shown: there's no definition for this ROM, or a copy is missing.",
            _ => "Working out what changed…",
        };
        _changed.Foreground = Ui.B(e.Changes == null ? "Muted" : "Text");
    }

    private readonly HashSet<string> _busy = new();

    /// <summary>Works out what changed in each entry that hasn't been done yet, one at a time and off this thread.</summary>
    private void WorkOut(HistoryCar? car)
    {
        foreach (var e in car?.Entries.Where(e => e.Changes == null && _tried.Add(e.Id)).ToList() ?? new())
        {
            _busy.Add(e.Id);
            _work = _work.ContinueWith(_ =>
            {
                try { History.WorkOut(e, rom => { MainWindow.Library.Refresh(); return MainWindow.Library.MatchesFor(rom).FirstOrDefault() is { } d ? MainWindow.Library.Resolve(d) : null; }, StockStore.Default); }
                catch { /* a ROM its definition doesn't fit: the entry says it can't be shown */ }
                Dispatcher.BeginInvoke(() => { _busy.Remove(e.Id); if (IsVisible) Fill(_entry?.Id); });
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Tries again the entries that had no definition, after new ones were installed.</summary>
    public void DefinitionsChanged() => _tried.RemoveWhere(id => !_busy.Contains(id));

    private void KeepNote() { if (_entry is { } e) History.SetNote(e, _note.Text); }

    private RomFile? Rom()
    {
        KeepNote();
        if (_entry is not { } e) return null;
        if (History.FileOf(e) is { } rom) return rom;
        Ui.Tell(_main, "Its copy is gone", "The copy of this ROM is missing from the history folder, or it's damaged.");
        return null;
    }

    private string CopyName() => $"{Path.GetFileNameWithoutExtension(_entry!.File)} from {_entry.When:yyyy-MM-dd HH-mm}.bin";

    private void SaveCopy()
    {
        if (Rom() is not { } rom) return;
        var dlg = new SaveFileDialog { Title = "Save a copy", Filter = "ROM (*.bin)|*.bin", FileName = CopyName() };
        if (dlg.ShowDialog(_main) != true) return;
        try { MainWindow.WriteSafely(dlg.FileName, rom.ToBytes()); } catch (Exception ex) { Ui.Tell(_main, "Not saved", ex.Message); }
    }

    private void Remove()
    {
        if (_entry is not { } e) return;
        if (!Ui.Ask(_main, "Remove it from the history?", $"{Path.GetFileName(e.File)}, {e.When:d MMM yyyy, HH:mm}, comes off the list and its copy here is deleted. The file you saved yourself stays where it is.", "Remove", danger: true)) return;
        _entry = null;
        History.Remove(e);
    }
}
