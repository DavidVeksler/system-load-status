using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SystemLoad.Sensors;

namespace SystemLoad.Ui;

public partial class WorktreesPane : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private CancellationTokenSource? _scan;

    public bool Repositories { get; set; }
    private DateTime _updated;
    private CancellationTokenSource? _measurement;
    private List<Worktree> _rows = [];
    public TableSort Sort { get; }

    private void ShowRows()
    {
        Lines.ItemsSource = Sort.Key switch
        {
            "Repository" => Sort.Order(_rows, r => r.Repository),
            "Name" => Sort.Order(_rows, r => r.Name),
            "Branch" => Sort.Order(_rows, r => r.Branch),
            "Commit" => Sort.Order(_rows, r => r.Commit),
            "Status" => Sort.Order(_rows, r => r.Label),
            "Changes" => Sort.Order(_rows, r => r.ChangeCount),
            "Upstream" => Sort.Order(_rows, r => r.Divergence),
            "Size" => Sort.Order(_rows, r => r.Bytes).OrderBy(r => r.Bytes == null),
            "LastActive" => Sort.Order(_rows, r => r.DisplayDate).OrderBy(r => r.DisplayDate == null),
            "Unmerged" => Sort.Order(_rows, r => r.HistoryCount).OrderBy(r => r.HistoryCount == null),
            _ => _rows
        };
    }

    public WorktreesPane()
    {
        Sort = new(() => { ShowRows(); Scroller.ScrollToTop(); });
        InitializeComponent();
        DataContext = this;
        _timer.Tick += Refresh;
        Loaded += (sender, e) =>
        {
            if (Repositories)
            {
                Resources["CheckoutWidth"] = Resources["SizeWidth"] = new GridLength(0);
                MeasureButton.Visibility = SizeHeader.Visibility = NameHeader.Visibility = Visibility.Collapsed;
                DateHeader.Content = "Last commit";
                DateHeader.ToolTip = "Commit date of the checked-out revision";
                HistoryHeader.Content = "Stale";
                HistoryHeader.ToolTip = "Other local branches whose latest commit is over 90 days old. Hover a count for names.";
                ChangesHeader.ToolTip = "Changed paths. Each new directory counts once.";
                Reload.ToolTip = "Check primary checkouts again. Uses local refs only.";
                if (DateTime.Now - _updated < TimeSpan.FromMinutes(5)) return;
            }
            Refresh(sender, e);
        };
        Unloaded += (_, _) => { _timer.Stop(); _scan?.Cancel(); _measurement?.Cancel(); };
    }

    private async void Refresh(object? sender, EventArgs e)
    {
        _timer.Stop();
        _scan?.Cancel();
        using var scan = new CancellationTokenSource();
        _scan = scan;
        Reload.IsEnabled = false;
        MeasureButton.IsEnabled = false;
        Summary.Text = Repositories ? "Checking repositories…" : "Checking worktrees…";
        var progress = new Progress<int>(count =>
        {
            if (_scan == scan) Summary.Text = $"Checking repositories…     {count} checked";
        });
        try
        {
            var (rows, failed) = await Task.Run(() => Repositories
                ? Worktrees.RepositoriesAsync(scan.Token, progress)
                : Worktrees.ReadAsync(scan.Token));
            if (scan.IsCancellationRequested) return;
            _updated = DateTime.Now;
            var previous = _rows.DistinctBy(r => r.Folder).ToDictionary(r => r.Folder);
            _rows = rows.Select(r => !Repositories && previous.TryGetValue(r.Folder, out var old) && r.Status is "Changed" or "Clean" or "Conflict"
                ? r with { Bytes = old.Bytes, Partial = old.Partial } : r).ToList();
            ShowRows();
            int changed = rows.Count(r => r.Status is "Changed" or "Conflict");
            if (Repositories)
            {
                Summary.Text = $"{rows.Count} repositories     ·     {changed} with changes     ·     {rows.Count(r => r.Divergence?.Ahead > 0)} ahead     ·     {rows.Count(r => r.Status == "Unavailable")} unavailable     ·     Updated {_updated:t}";
                return;
            }
            Summary.Text = rows.Count == 0 ? $"No linked worktrees found under {Worktrees.Root}" :
                $"{rows.Count} linked worktrees     ·     {rows.Select(r => r.Repository).Distinct().Count()} repositories     ·     {changed} with changes     ·     Updated {DateTime.Now:t}";
            if (failed > 0) Summary.Text += $"     ·     Could not read {failed} repositories";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            if (scan.IsCancellationRequested) return;
            _rows = [];
            Lines.ItemsSource = null;
            Summary.Text = ex is Win32Exception ? "Could not start Git. Check your PATH." : $"Could not read {Worktrees.Root}";
        }
        finally
        {
            if (_scan == scan)
            {
                _scan = null;
                Reload.IsEnabled = true;
                MeasureButton.IsEnabled = _rows.Count > 0;
                if (IsLoaded && !Repositories) _timer.Start();
            }
        }
    }

    private async void MeasureSizes(object sender, RoutedEventArgs e)
    {
        if (_measurement != null) { _measurement.Cancel(); return; }
        using var scan = new CancellationTokenSource();
        _measurement = scan;
        _timer.Stop();
        Reload.IsEnabled = false;
        try
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                MeasureLabel.Text = $"Cancel sizing ({i + 1}/{_rows.Count})";
                var row = _rows[i];
                var (bytes, partial) = await Task.Run(() => FolderSize.MeasureAsync(row.Folder, scan.Token));
                scan.Token.ThrowIfCancellationRequested();
                _rows[i] = row with { Bytes = bytes, Partial = partial };
                ShowRows();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _measurement = null;
            MeasureLabel.Text = "Measure sizes";
            Reload.IsEnabled = _scan == null;
            if (IsLoaded && _scan == null) _timer.Start();
        }
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        var row = (Worktree)((Button)sender).DataContext;
        if (!Directory.Exists(row.Folder)) Summary.Text = "Worktree folder unavailable";
        else if (new Tool("File Explorer", row.Folder).Launch() is { } error) Summary.Text = error;
    }
}
