using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace SuckMyDisk.Windows;

public partial class MainWindow
{
    private readonly Action<string, Action> _moveToBin;
    private DiskFinding[]? _pendingRecycle;
    private CancellationTokenSource? _checkingRecycle;
    private bool _movingToBin;
    private IInputElement? _previousFocus;

    private IEnumerable<Row> VisibleCandidates() =>
        _view?.Cast<Row>().Where(row => row.CanRecycle) ?? [];

    private void UpdateCleanupBar()
    {
        if (Navigation.SelectedItem is not Page { IsDevelopment: true }) return;
        var eligible = 0;
        var count = 0;
        long bytes = 0;
        foreach (var row in VisibleCandidates())
        {
            eligible++;
            if (!row.IsChecked) continue;
            count++;
            bytes = DiskScanner.AddSaturating(bytes, row.Bytes);
        }
        if (_results is not null)
            foreach (var group in _results.Groups) group.UpdateSelection();
        CleanupBar.Visibility = eligible > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectVisible.IsChecked = count == 0 ? false : count == eligible ? true : null;
        RecycleButton.IsEnabled = count > 0;
        CleanupSummary.Text = string.Format(Strings.RecycleSummary, DisplayText.Folders(count), DiskScanner.FormatBytes(bytes));
    }

    private void SelectVisible_Click(object sender, RoutedEventArgs e)
    {
        var value = SelectVisible.IsChecked == true;
        ApplySearch();
        foreach (var row in VisibleCandidates()) row.IsChecked = value;
        UpdateCleanupBar();
    }

    private void CleanupCheck_Click(object sender, RoutedEventArgs e) => UpdateCleanupBar();

    private void RecycleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_result is not { } scan || _scan is not null || RecyclePanel.Visibility == Visibility.Visible ||
            CleanupBar.Visibility != Visibility.Visible || Preferences.Visibility == Visibility.Visible) return;
        ApplySearch();
        var items = VisibleCandidates().Where(row => row.IsChecked && RecycleService.CanOffer(scan, row.Item))
            .Select(row => row.Item).ToArray();
        if (items.Length == 0) return;

        _pendingRecycle = items;
        _previousFocus = Keyboard.FocusedElement;
        RecycleTitle.Text = Strings.RecycleTitle;
        RecyclePath.Text = string.Join(Environment.NewLine, items.Select(item => $"{item.SizeLabel}  ·  {item.Path}"));
        RecycleDetails.Text = CleanupSummary.Text;
        RecycleWarning.Text = Navigation.SelectedValue switch
        {
            PageId.Caches when items.All(item => ProjectTypes.For(item) == ProjectType.PythonBytecode)
                => Strings.RecycleBytecode,
            PageId.Caches => Strings.RecycleCache,
            PageId.Environments => Strings.RecycleEnvironment,
            _ => Strings.RecycleProject
        };
        RecycleRefresh.Visibility = Visibility.Visible;
        RecycleScroll.ScrollToTop();
        RecycleMessage.Visibility = Visibility.Collapsed;
        RecycleCancel.Content = Strings.RecycleCancel;
        RecycleCancel.IsEnabled = RecycleConfirm.IsEnabled = true;
        RecycleConfirm.Visibility = RecyclePanel.Visibility = Visibility.Visible;
        Sidebar.IsEnabled = Workspace.IsEnabled = false;
        RecycleCancel.Focus();
    }

    private void RecycleCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_movingToBin) return;
        if (_checkingRecycle is not null)
        {
            _checkingRecycle.Cancel();
            return;
        }
        HideRecyclePrompt();
    }

    private void HideRecyclePrompt()
    {
        _pendingRecycle = null;
        RecyclePanel.Visibility = Visibility.Collapsed;
        Sidebar.IsEnabled = Workspace.IsEnabled = true;
        _previousFocus?.Focus();
        _previousFocus = null;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_movingToBin) e.Cancel = true;
        base.OnClosing(e);
    }

    private async void RecycleConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingRecycle is not { } items || _result is not { } scan || _checkingRecycle is not null ||
            !RecycleConfirm.IsEnabled) return;
        using var cancellation = new CancellationTokenSource();
        _checkingRecycle = cancellation;
        RecycleConfirm.IsEnabled = false;
        RecycleMessage.Visibility = Visibility.Visible;
        var failures = new List<string>();
        var moved = 0;
        try
        {
            // Validate each folder immediately before its move, even in a long batch.
            foreach (var item in items)
            {
                if (cancellation.IsCancellationRequested) break;
                var index = moved + failures.Count + 1;
                RecycleMessage.Text = string.Format(Strings.RecycleChecking, index, items.Length);
                try
                {
                    await Task.Run(() => RecycleService.Validate(scan, item, cancellation.Token));
                    cancellation.Token.ThrowIfCancellationRequested();
                    _movingToBin = true;
                    RecycleCancel.IsEnabled = false;
                    RecycleMessage.Text = string.Format(Strings.RecycleMoving, index, items.Length);
                    await MoveOnShellThread(scan, item);
                    moved++;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
                catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is COMException or
                    InvalidOperationException or InvalidCastException or NotSupportedException)
                {
                    failures.Add($"{item.Path}{Environment.NewLine}{(_movingToBin ? Strings.RecycleFailed : ex.Message)}");
                }
                finally
                {
                    _movingToBin = false;
                    RecycleCancel.IsEnabled = true;
                }
            }
        }
        finally { _checkingRecycle = null; }

        var remaining = items.Length - moved - failures.Count;
        HideRecyclePrompt();
        if (moved > 0) await RefreshAfterCleanup(scan, sender, e, moved);
        if (failures.Count == 0 && (remaining == 0 || moved == 0)) return;

        _previousFocus = Keyboard.FocusedElement;
        RecycleTitle.Text = Strings.RecycleReport;
        RecycleDetails.Text = string.Format(Strings.RecycleCounts, moved, failures.Count, remaining);
        RecyclePath.Text = string.Join(Environment.NewLine + Environment.NewLine, failures);
        RecycleScroll.ScrollToTop();
        RecycleWarning.Text = remaining > 0 ? Strings.RecycleStopped : "";
        RecycleRefresh.Visibility = RecycleMessage.Visibility = RecycleConfirm.Visibility = Visibility.Collapsed;
        RecycleCancel.Content = Strings.RecycleClose;
        RecyclePanel.Visibility = Visibility.Visible;
        Sidebar.IsEnabled = Workspace.IsEnabled = false;
        RecycleCancel.Focus();
    }

    private async Task RefreshAfterCleanup(ScanResult scan, object sender, RoutedEventArgs e, int moved)
    {
        var page = (PageId)Navigation.SelectedValue;
        var grouped = GroupByProject.IsChecked == true;
        var search = SearchBox.Text;
        var ascending = _results?.Ascending == true;
        var projectType = _results?.Type;
        await StartScan(scan.RootPath, _isVolumeScan, scan.Cache, afterRecycle: true);
        if (_result is not { WasCancelled: false })
        {
            SetStatus(Strings.RecyclePartial, true);
            return;
        }

        // The last folder in this category may have been removed.
        if (!_model.Pages.Any(candidate => candidate.Id == page))
        {
            SetStatus(string.Format(Strings.RecycleDone, DisplayText.Folders(moved)), true);
            return;
        }
        Navigation.SelectedValue = page;
        if (!grouped && GroupByProject.IsChecked == true)
        {
            GroupByProject.IsChecked = false;
            GroupByProject_Click(sender, e);
        }
        if (projectType is not null && ProjectTypePicker.Items.Cast<ProjectFilter>()
            .FirstOrDefault(option => option.Type == projectType) is { } filter)
            ProjectTypePicker.SelectedItem = filter;
        if (search.Length > 0)
        {
            SearchBox.Text = search;
            ApplySearch();
        }
        if (ascending && _results is not null) Sort_Click(sender, e);
        SetStatus(string.Format(Strings.RecycleDone, DisplayText.Folders(moved)), true);
    }

    private Task MoveOnShellThread(ScanResult scan, DiskFinding item)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                _moveToBin(item.Path, () => RecycleService.VerifyPath(scan, item));
                completion.SetResult();
            }
            catch (Exception error) { completion.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
