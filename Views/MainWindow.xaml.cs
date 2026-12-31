using System.Windows.Threading;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace SuckMyDisk.Windows;

public partial class MainWindow : Window
{
    private readonly SettingsStore _settingsStore;
    private AppSettings _settings;
    private readonly string _startupLanguage;
    private MainViewModel _model;
    private ResultsViewModel? _results;
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private DriveOption[] _drives = [];
    private ScanResult? _result => _model.Result;
    private readonly List<MapLevel> _mapHistory = [];
    private bool _mapListMode;
    private CancellationTokenSource? _scan;
    private string? _drillPath;
    private long _timelineRequest;
    private readonly Dictionary<string, string> _timelineSaveErrors = new(StringComparer.OrdinalIgnoreCase);
    private ListCollectionView? _view => _results?.Items;
    private bool _isVolumeScan;

    public MainWindow() : this(SettingsStore.ForCurrentUser()) { }

    internal MainWindow(SettingsStore settingsStore, Action<string, Action>? moveToBin = null)
    {
        _moveToBin = moveToBin ?? WindowsRecycleBin.Move;
        _settingsStore = settingsStore;
        _settings = settingsStore.Load();
        _startupLanguage = _settings.Language;
        _mapListMode = _settings.ListView;
        CultureInfo.CurrentUICulture = _settings.ResolveLanguage(CultureInfo.CurrentUICulture);
        _model = new();
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(Strings.LanguageTag);
        InitializeComponent();
        Preferences.CloseRequested += CloseSettings;
        _searchDelay.Tick += (_, _) => ApplySearch();
        DiskTiles.Activated += async entry => await OpenMapEntry(entry);
        Navigation.Items.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Page.Section)));
        SetPages(_model);
        Loaded += async (_, _) =>
        {
            _drives = await Task.Run(() => VolumeInfo.GetDrives()
                .Select(drive => new DriveOption(drive.Root, drive.Free, drive.Total)).ToArray());
            DriveList.ItemsSource = _drives;
            VolumePicker.ItemsSource = _drives;
            VolumePicker.SelectedIndex = _drives.Length == 0 ? -1 : 0;
            VolumePicker.IsEnabled = VolumeStart.IsEnabled = _drives.Length > 0;
            ShowDrive();
        };
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_scan is not null || Preferences.Visibility == Visibility.Visible) return;
        Preferences.Edit(_settings);
        Sidebar.IsEnabled = Workspace.IsEnabled = false;
        Preferences.Visibility = Visibility.Visible;
        Preferences.LanguagePicker.Focus();
    }

    private void CloseSettings(AppSettings? updated)
    {
        if (updated is not null)
        {
            if (!_settingsStore.TrySave(updated))
            {
                Preferences.SaveError.Visibility = Visibility.Visible;
                Preferences.Save.Focus();
                return;
            }

            var previous = _settings;
            _settings = updated;
            if (previous.ListView != updated.ListView)
            {
                _mapListMode = updated.ListView;
                if (DiskView.Visibility == Visibility.Visible) DrawDiskMap();
            }
            if (previous.SaveHistory != updated.SaveHistory && TimelineView.Visibility == Visibility.Visible)
                _ = ShowTimelineAsync();
            SetStatus(updated.Language == _startupLanguage ? Strings.SettingsSaved : Strings.LanguagePending, true);
        }
        Preferences.Visibility = Visibility.Collapsed;
        Sidebar.IsEnabled = Workspace.IsEnabled = true;
        SettingsButton.Focus();
    }

    private void DriveButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DriveOption drive }) ChooseFolder(drive.Root);
    }

    private async void VolumeScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DriveOption drive }) await StartScan(drive.Root, wholeVolume: true);
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e) => ChooseFolder(ScanPathBox.Text);

    private void ChooseFolder(string path)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Strings.ChooseScanFolder,
            InitialDirectory = _drives.Any(d => path.StartsWith(d.Root, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(path)
                ? path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog(this) != true) return;
        Navigation.SelectedValue = PageId.Overview;
        ScanPathBox.Text = dialog.FolderName;
        ScanPathBox.CaretIndex = ScanPathBox.Text.Length;
        ScanPathBox.Focus();
    }

    private void ScanPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_result is null && _scan is null)
        {
            if (ScanError.IsVisible)
            {
                ScanError.Visibility = Visibility.Collapsed;
                ScanHeading.Text = Strings.ChooseScanFolder;
                ScopeLabel.Text = Strings.ScanInstructions;
                ScopeLabel.ToolTip = null;
            }
            ShowDrive();
            SetStatus(ScanPathBox.Text.Length == 0 ? Strings.WaitingForFolder : Strings.ReadyToScan, false);
        }
    }

    private void ShowDrive()
    {
        if (_result is not null || _scan is not null || _drives.Length == 0) return;
        var drive = _drives.FirstOrDefault(d => ScanPathBox.Text.StartsWith(d.Root, StringComparison.OrdinalIgnoreCase)) ?? _drives[0];
        ShowDriveFor(drive);
    }

    private void SetMetric(long bytes)
    {
        (MetricValue.Text, MetricUnit.Text) = DisplayText.SizeParts(bytes);
    }

    private void ShowSegments(IEnumerable<Segment> segments)
    {
        Legend.Children.Clear();
        CapacityBar.Children.Clear();
        CapacityBar.ColumnDefinitions.Clear();
        foreach (var segment in segments.Where(s => s.Bytes > 0))
        {
            var brush = (Brush)new BrushConverter().ConvertFromString(segment.Color)!;
            var label = string.Format(Strings.LabelWithSize, segment.Label, DiskScanner.FormatBytes(segment.Bytes));
            var part = new Border { Background = brush, ToolTip = label,
                Margin = new Thickness(CapacityBar.Children.Count == 0 ? 0 : 1, 0, 0, 0) };
            Grid.SetColumn(part, CapacityBar.ColumnDefinitions.Count);
            CapacityBar.ColumnDefinitions.Add(new() { Width = new GridLength(segment.Bytes, GridUnitType.Star) });
            CapacityBar.Children.Add(part);
            var entry = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 19, 0) };
            entry.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = brush, Margin = new Thickness(0, 0, 6, 0) });
            entry.Children.Add(new TextBlock { Text = label, FontSize = 13 });
            Legend.Children.Add(entry);
        }
    }

    private void CapacityBar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        CapacityBar.Clip = new RectangleGeometry(new Rect(e.NewSize), 8, 8);

    private void SetPages(MainViewModel model)
    {
        _model = model;
        DataContext = model;
        Navigation.SelectedValue = PageId.Overview;
        ShowSegments(model.Segments);
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e) => await StartScan(ScanPathBox.Text.Trim().Trim('"'));
    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        if (_result is not null) await StartScan(_result.RootPath, _isVolumeScan, _result.Cache);
    }

    private async void ScanSelectedVolume_Click(object sender, RoutedEventArgs e)
    {
        if (VolumePicker.SelectedItem is DriveOption drive) await StartScan(drive.Root, wholeVolume: true);
    }

    private void VolumePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Navigation.SelectedValue is PageId.Timeline) _ = ShowTimelineAsync();
        if (Navigation.SelectedValue is PageId.DiskMap) UpdateMapSummary();
        if (_result is null && _scan is null && VolumePicker.SelectedItem is DriveOption drive) ShowDriveFor(drive);
    }

    private void ShowDriveFor(DriveOption drive)
    {
        MetricTitle.Text = string.Format(Strings.DriveFreeSpaceTitle, drive.Root);
        SetMetric(drive.Free);
        MetricDetail.Text = string.Format(Strings.DriveCapacity, DiskScanner.FormatBytes(drive.Total));
        MetricNote.Text = string.Format(Strings.UsedSize, DiskScanner.FormatBytes(drive.Total - drive.Free));
        ShowSegments([new(Strings.Used, drive.Total - drive.Free, "#3386F9"), new(Strings.Free, drive.Free, "#DDE2EB")]);
    }

    private async Task StartScan(string path, bool wholeVolume = false, RescanCache? previous = null,
        bool afterRecycle = false)
    {
        if (_scan is not null) return;
        if (path.Length == 0)
        {
            ScanPathBox.Focus();
            SetStatus(Strings.ChooseFolderFirst, true);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _scan = cancellation;
        _isVolumeScan = wholeVolume;
        _mapListMode = _settings.ListView;
        if (wholeVolume) SelectVolume(path);
        _mapHistory.Clear();
        ClearDiskMap();
        _searchDelay.Stop();
        CleanupBar.Visibility = Visibility.Collapsed;
        _results = null;
        GroupByProject.Visibility = ProjectTypePicker.Visibility = Visibility.Collapsed;
        ProjectTypePicker.ItemsSource = null;
        FindingsList.ItemsSource = null;
        ScanPathBox.Text = path;
        SetPages(new());
        StatusStats.ToolTip = null;
        MetricTitle.Text = Strings.ScannedSize;
        SetMetric(0);
        MetricDetail.Text = MetricNote.Text = StatusStats.Text = AccountingNote.Text = "";
        ScanHeading.Text = Strings.Scanning;
        ScopeLabel.Text = path;
        ScopeLabel.ToolTip = path;
        ScanError.Visibility = ReviewButton.Visibility = RescanButton.Visibility = Visibility.Collapsed;
        SetScanning(true);
        SetStatus(Strings.ReadingFiles, true);
        try
        {
            var progress = new Progress<ScanProgress>(state =>
            {
                if (_scan != cancellation || cancellation.IsCancellationRequested) return;
                SetMetric(state.Bytes);
                SetCounts(state.Files, state.Directories, state.Skipped);
                SetStatus(state.CurrentPath, false);
            });
            var result = await DiskScanner.ScanAsync(path, wholeVolume, progress, cancellation.Token, previous);
            CancelButton.IsEnabled = false;
            if (cancellation.IsCancellationRequested) result = result with { WasCancelled = true };
            var model = await Task.Run(() => new MainViewModel(result));
            _mapHistory.Add(MapLevel.FromScan(result));
            SetPages(model);
            SetMetric(result.Bytes);
            SetCounts(result.Files, result.Directories, result.Skipped);
            MetricTitle.Text = result.WasCancelled ? Strings.PartialLogicalSize : Strings.LogicalFileSize;
            ScanHeading.Text = string.Format(result.WasCancelled ? Strings.PartialItemsFound : Strings.ItemsFound,
                DisplayText.Items(result.Findings.Count));
            ScopeLabel.Text = string.Format(Strings.ScanScope, result.RootPath);
            ScopeLabel.ToolTip = result.RootPath;
            ReviewButton.Visibility = RescanButton.Visibility = Visibility.Visible;
            AccountingNote.Text = MainViewModel.Accounting(result.Allocation);
            StatusStats.ToolTip = MainViewModel.SkipDetails(result.SkipDetails);
            var state = result.WasCancelled ? Strings.CancelledPartial : Strings.ScanComplete;
            SetStatus(string.Format(Strings.ScanDuration, state, result.Elapsed.TotalSeconds), true);
            if (afterRecycle) return;
            if (wholeVolume && _settings.OpenMap) Navigation.SelectedValue = PageId.DiskMap;
            if (_settings.ShouldRecord(wholeVolume, result.WasCancelled || cancellation.IsCancellationRequested))
                await RecordTimelineAsync(result);
        }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is NotSupportedException)
        {
            MetricTitle.Text = Strings.ScanFailed;
            MetricValue.Text = Strings.NoValue;
            MetricUnit.Text = MetricDetail.Text = MetricNote.Text = StatusStats.Text = "";
            ScanHeading.Text = Strings.CannotScanHere;
            ScanError.Text = ex.Message;
            ScanError.ToolTip = ex.Message;
            ScanError.Visibility = Visibility.Visible;
            SetStatus(Strings.CheckScanPath, true);
        }
        finally
        {
            _scan = null;
            SetScanning(false);
        }
    }

    private void ClearDiskMap()
    {
        Crumbs.Children.Clear();
        DiskList.ItemsSource = null;
        DiskTiles.SetEntries([]);
    }

    private void DrawDiskMap()
    {
        ClearDiskMap();
        UpdateMapControls();
        UpdateMapSummary();
        DiskTiles.Visibility = _mapListMode ? Visibility.Collapsed : Visibility.Visible;
        DiskList.Visibility = _mapListMode ? Visibility.Visible : Visibility.Collapsed;
        DiskMode.Content = _mapListMode ? Strings.TileMode : Strings.ListMode;

        if (_mapHistory.Count == 0)
        {
            DiskEmpty.Text = Strings.EmptyMap;
            DiskEmpty.Visibility = Visibility.Visible;
            return;
        }

        for (int index = 0; index < _mapHistory.Count; index++)
        {
            var level = _mapHistory[index];
            var label = index == 0 ? level.Path : Path.GetFileName(Path.TrimEndingDirectorySeparator(level.Path));
            if (index > 0)
                Crumbs.Children.Add(new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("Secondary") });
            var caption = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = index == 0 ? 360 : 220 };
            if (index == _mapHistory.Count - 1)
            {
                caption.Margin = new Thickness(7, 4, 7, 4);
                caption.FontWeight = FontWeights.SemiBold;
                caption.ToolTip = level.Path;
                Crumbs.Children.Add(caption);
                continue;
            }
            var crumb = new Button { Content = caption, Padding = new Thickness(7, 4, 7, 4),
                Foreground = (Brush)FindResource("Blue"), ToolTip = level.Path, Tag = index };
            AutomationProperties.SetName(crumb, label);
            crumb.Click += MapCrumb_Click;
            Crumbs.Children.Add(crumb);
        }
        Dispatcher.InvokeAsync(() => DiskBreadcrumb.ScrollToRightEnd(), System.Windows.Threading.DispatcherPriority.Loaded);

        var current = _mapHistory[^1];
        if (_mapListMode)
            DiskList.ItemsSource = current.Entries.Select(entry => new MapRow(entry)).ToArray();
        else
        {
            DiskTiles.SetEntries(current.Entries);
        }
        var empty = _mapListMode ? current.Entries.Count == 0 : !DiskTiles.HasEntries;
        DiskEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        DiskEmpty.Text = current.Entries.Count > 0 ? Strings.ZeroSizeMap
            : current.IsPartial ? Strings.CancelledEmptyMap : Strings.EmptyFolder;
    }

    private void UpdateMapControls()
    {
        var canBrowse = _scan is null && _mapHistory.Count > 0;
        DiskBackButton.IsEnabled = canBrowse && _mapHistory.Count > 1;
        Crumbs.IsEnabled = DiskMode.IsEnabled = DiskTiles.IsEnabled = DiskList.IsEnabled = canBrowse;
    }

    private void UpdateMapSummary()
    {
        DiskSummary.ToolTip = null;
        if (_drillPath is not null)
        {
            DiskSummary.Text = string.Format(Strings.ReadingPath, _drillPath);
            return;
        }
        if (_mapHistory.Count == 0)
        {
            DiskSummary.Text = Strings.MapExplanation;
            return;
        }
        var level = _mapHistory[^1];
        var root = _mapHistory[0].Path;
        var scope = _isVolumeScan ? string.Format(Strings.DriveScanScope, root) : Strings.FolderScanScope;
        if (level.Counts is { } details) DiskSummary.ToolTip = MainViewModel.SkipDetails(details.Skips);
        var counts = level.Counts is { } c
            ? string.Format(Strings.MapReadCounts, DisplayText.Files(c.Files), DisplayText.Folders(c.Directories), c.Skips.Total)
            : null;
        var selection = VolumePicker.SelectedItem is DriveOption drive &&
            !drive.Root.Equals(Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase)
            ? string.Format(Strings.NextDrive, drive.Root) : null;
        DiskSummary.Text = DisplayText.JoinDetails(scope, level.IsPartial ? Strings.PartialResults : null,
            string.Format(Strings.MapUsage, level.Entries.Count, DiskScanner.FormatBytes(level.Bytes)), counts, selection);
    }

    private async Task OpenMapEntry(DiskBrowseEntry entry)
    {
        if (_scan is not null || _mapHistory.Count == 0 || entry.IsGroup) return;
        if (!entry.IsDirectory)
        {
            try { ExplorerService.Reveal(new DiskFinding(entry.Name, entry.Path, entry.Kind ?? FindingKind.LargeFile, entry.Bytes, DateTime.MinValue, 1, false, Strings.ReadOnlyMapEntry)); }
            catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is InvalidOperationException)
            { MessageBox.Show(this, ex.Message, Strings.RevealFailed, MessageBoxButton.OK, MessageBoxImage.Warning); }
            return;
        }
        if (entry.Children is { } children)
        {
            _mapHistory.Add(new(entry.Path, children, entry.Bytes, _mapHistory[^1].IsPartial));
            DrawDiskMap();
            DiskBackButton.Focus();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _scan = cancellation;
        _drillPath = entry.Path;
        StopDrill.Visibility = Visibility.Visible;
        StopDrill.IsEnabled = true;
        SetScanning(true);
        UpdateMapSummary();
        var advanced = false;
        try
        {
            var result = await DiskScanner.ScanAsync(entry.Path, null, cancellation.Token);
            if (result.WasCancelled)
            {
                SetStatus(Strings.FolderReadCancelled, true);
                return;
            }
            _mapHistory.Add(MapLevel.FromScan(result));
            advanced = true;
            SetStatus(string.Format(Strings.FolderReadComplete, result.Elapsed.TotalSeconds), true);
        }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is NotSupportedException)
        {
            SetStatus(Strings.CannotReadHere, true);
            MessageBox.Show(this, ex.Message, Strings.FolderReadFailed, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _drillPath = null;
            _scan = null;
            StopDrill.Visibility = Visibility.Collapsed;
            SetScanning(false);
            if (advanced)
            {
                DrawDiskMap();
                DiskBackButton.Focus();
            }
            else UpdateMapSummary();
        }
    }

    private async void MapEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MapRow row }) await OpenMapEntry(row.Entry);
    }

    private void DiskBack_Click(object sender, RoutedEventArgs e) => GoMapTo(_mapHistory.Count - 2);

    private void MapCrumb_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int index }) GoMapTo(index);
    }

    private void GoMapTo(int index)
    {
        if (_scan is not null || index < 0 || index >= _mapHistory.Count - 1) return;
        _mapHistory.RemoveRange(index + 1, _mapHistory.Count - index - 1);
        DrawDiskMap();
        if (DiskBackButton.IsEnabled) DiskBackButton.Focus();
        else DiskMode.Focus();
    }

    private void DiskMode_Click(object sender, RoutedEventArgs e)
    {
        _mapListMode = !_mapListMode;
        DrawDiskMap();
    }

    private void SelectVolume(string root)
    {
        var selected = _drives.FirstOrDefault(d => d.Root.Equals(root, StringComparison.OrdinalIgnoreCase));
        if (selected is not null) VolumePicker.SelectedItem = selected;
    }

    private async Task RecordTimelineAsync(ScanResult result)
    {
        var root = Path.GetPathRoot(result.RootPath) ?? result.RootPath;
        SetStatus(Strings.SavingSnapshot, true);
        CancelButton.IsEnabled = false;
        try
        {
            await Task.Run(() => SpaceTimeline.Record(result));
            _timelineSaveErrors.Remove(root);
            SetStatus(string.Format(Strings.SnapshotSaved, result.Elapsed.TotalSeconds), true);
        }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is WaitHandleCannotBeOpenedException)
        {
            _timelineSaveErrors[root] = ex.Message;
            SetStatus(Strings.SnapshotFailed, true);
        }
    }

    private async Task ShowTimelineAsync()
    {
        var request = ++_timelineRequest;
        if (VolumePicker.SelectedItem is not DriveOption drive)
        {
            TimelineNotice.Text = Strings.NoDriveSelected;
            Timeline.ShowState(Strings.SelectDriveTitle, Strings.SelectDriveMessage);
            return;
        }
        var root = drive.Root;
        var saveNotice = !_settings.SaveHistory ? Strings.HistoryDisabled :
            _timelineSaveErrors.TryGetValue(root, out var error) ? string.Format(Strings.SnapshotError, error) : null;
        TimelineNotice.Text = DisplayText.JoinDetails(root, saveNotice);
        Timeline.ShowState(Strings.LoadingHistory, Strings.LoadingSnapshots);
        try
        {
            var history = await Task.Run(() => SpaceTimeline.ReadHistory(root));
            if (request != _timelineRequest || Navigation.SelectedValue is not PageId.Timeline) return;
            if (history.Days.Count == 0 && !_settings.SaveHistory)
            {
                Timeline.ShowState(Strings.NoHistory, Strings.HistoryDisabled);
                saveNotice = null;
            }
            else Timeline.ShowHistory(history.Days);
            var legacy = history.UnassignedDays == 0 ? null : string.Format(Strings.LegacyHistory, history.UnassignedDays);
            TimelineNotice.Text = DisplayText.JoinDetails(string.Format(Strings.HistorySummary, root, history.Days.Count), legacy, saveNotice);
        }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is WaitHandleCannotBeOpenedException)
        {
            if (request != _timelineRequest || Navigation.SelectedValue is not PageId.Timeline) return;
            Timeline.ShowState(Strings.HistoryReadFailed, ex.Message);
        }
    }

    private void SetCounts(long files, long directories, long skipped)
    {
        MetricDetail.Text = DisplayText.Files(files);
        MetricNote.Text = DisplayText.Folders(directories);
        StatusStats.Text = string.Format(Strings.ScanStats, MetricDetail.Text, skipped);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _scan?.Cancel();
        CancelButton.IsEnabled = false;
        StopDrill.IsEnabled = false;
        SetStatus(Strings.Cancelling, true);
    }

    protected override void OnClosed(EventArgs e)
    {
        _scan?.Cancel();
        _checkingRecycle?.Cancel();
        _searchDelay.Stop();
        base.OnClosed(e);
    }

    private void SetScanning(bool scanning)
    {
        Navigation.IsEnabled = Cards.IsEnabled = BrowseButton.IsEnabled = ScanPathBox.IsEnabled = DriveList.IsEnabled = !scanning;
        SettingsButton.IsEnabled = VolumeTools.IsEnabled = !scanning;
        UpdateMapControls();
        var scanInOverview = scanning && _drillPath is null;
        ScanProgressBar.IsIndeterminate = scanInOverview && SystemParameters.ClientAreaAnimation;
        ScanProgressBar.Visibility = ScanProgressBar.IsIndeterminate ? Visibility.Visible : Visibility.Collapsed;
        ScanButton.Visibility = scanInOverview ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = scanInOverview ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = scanInOverview;
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        Navigation.SelectedValue = PageId.Overview;
        ScanPathBox.Focus();
        ScanPathBox.SelectAll();
    }
    private void Review_Click(object sender, RoutedEventArgs e) => Navigation.SelectedValue = PageId.AllResults;
    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Page page })
            Navigation.SelectedValue = page.Id;
    }

    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateHeader();

    private void UpdateHeader()
    {
        var compact = Workspace.ActualWidth < 750;
        HomeButton.Visibility = compact ? Visibility.Collapsed : SearchPanel.Visibility;
        SearchPanel.Width = compact ? 170 : 204;
    }

    private void CardGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.Primitives.UniformGrid grid)
            grid.Columns = e.NewSize.Width >= 800 && Cards.Items.Count > 6 ? 4 : e.NewSize.Width >= 570 ? 3 : 2;
    }

    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Navigation.SelectedItem is not Page page) return;
        PageTitle.Text = page.Title;
        var home = page.Id == PageId.Overview;
        var isDisk = page.Id == PageId.DiskMap;
        var isTimeline = page.Id == PageId.Timeline;
        Overview.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        DiskView.Visibility = isDisk ? Visibility.Visible : Visibility.Collapsed;
        TimelineView.Visibility = isTimeline ? Visibility.Visible : Visibility.Collapsed;
        Results.Visibility = !home && !isDisk && !isTimeline ? Visibility.Visible : Visibility.Collapsed;
        SearchPanel.Visibility = Results.Visibility;
        UpdateHeader();
        _searchDelay.Stop();
        CleanupBar.Visibility = Visibility.Collapsed;
        _results = null;
        GroupByProject.Visibility = ProjectTypePicker.Visibility = Visibility.Collapsed;
        ProjectTypePicker.ItemsSource = null;
        FindingsList.ItemsSource = null;
        SearchBox.Clear();
        if (home)
        {
            Overview.ScrollToHome();
            return;
        }
        if (isDisk)
        {
            DrawDiskMap();
            return;
        }
        if (isTimeline)
        {
            _ = ShowTimelineAsync();
            return;
        }
        CategoryDescription.Text = page.Description;
        ListHeadline.Text = _result is null ? page.Title : page.Size;
        var rows = _model.Rows(page.Id);
        if (page.IsDevelopment && _result is { } scan)
        {
            rows = rows.Select(row => new Row(row.Item, page, RecycleService.CanOffer(scan, row.Item))).ToArray();
            if (rows.Length > 0 && !rows.Any(row => row.CanRecycle))
                CategoryDescription.Text = scan.WasCancelled ? Strings.PartialResultsOnly :
                    rows.Length == 1 && rows[0].Path.Equals(scan.RootPath, StringComparison.OrdinalIgnoreCase)
                        ? Strings.CleanupRoot : Strings.CleanupReadOnly;
        }
        if (page.IsDevelopment && rows.Length > 0)
        {
            var filters = ProjectTypes.Filters(rows);
            if (filters.Length > 2)
            {
                ProjectTypePicker.ItemsSource = filters;
                ProjectTypePicker.SelectedIndex = 0;
                ProjectTypePicker.Visibility = Visibility.Visible;
            }
        }
        _results = new ResultsViewModel(rows);
        SortButton.Content = Strings.SortDescending;
        FindingsList.ItemsSource = page.IsDevelopment ? _results.ProjectRows() : _results.Items;
        GroupByProject.IsChecked = _results.Groups.Length > 0;
        if (GroupByProject.IsChecked == true) GroupByProject.Visibility = Visibility.Visible;
        UpdateCount();
    }

    private void GroupByProject_Click(object sender, RoutedEventArgs e)
    {
        if (_results is null) return;
        FindingsList.ItemsSource = _results.ProjectRows(GroupByProject.IsChecked == true);
        UpdateCount();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDelay.Stop();
        if (_results is null) return;
        if (string.IsNullOrWhiteSpace(SearchBox.Text)) ApplySearch();
        else _searchDelay.Start();
    }

    private void ApplySearch()
    {
        _searchDelay.Stop();
        if (_results is null) return;
        if (_results.Search(SearchBox.Text, (ProjectTypePicker.SelectedItem as ProjectFilter)?.Type) &&
            Navigation.SelectedItem is Page { IsDevelopment: true })
            FindingsList.ItemsSource = _results.ProjectRows(GroupByProject.IsChecked == true);
        UpdateCount();
    }

    private void ProjectTypePicker_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplySearch();

    private void ToggleGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProjectGroup group }) ToggleGroup(group);
    }

    private void ToggleGroup(ProjectGroup group)
    {
        if (_results is null || !_results.Groups.Contains(group)) return;
        group.Expanded = !group.Expanded;
        FindingsList.ItemsSource = _results.DisplayRows();
        FindingsList.ScrollIntoView(group);
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (_results is null) return;
        _results.ToggleSort();
        SortButton.Content = _results.Ascending ? Strings.SortAscending : Strings.SortDescending;
        if (Navigation.SelectedItem is Page { IsDevelopment: true })
            FindingsList.ItemsSource = _results.ProjectRows(GroupByProject.IsChecked == true);
        if (FindingsList.Items.Count > 0) FindingsList.ScrollIntoView(FindingsList.Items[0]);
    }

    private void UpdateCount()
    {
        if (_view is null) return;
        var development = Navigation.SelectedItem is Page { IsDevelopment: true };
        if (development && _results is not null && _result is not null)
            ListHeadline.Text = DiskScanner.FormatBytes(_results.FilteredBytes);
        var count = development ? DisplayText.Folders(_view.Count) : DisplayText.Items(_view.Count);
        ResultCountText.Text = _result is null ? Strings.NotScanned : string.Format(Strings.ResultCount, count, _result.RootPath);
        ResultCountText.ToolTip = _result?.RootPath;
        EmptyPanel.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        SortButton.IsEnabled = _view.Count > 1;
        UpdateCleanupBar();
        CleanupHint.Visibility = CleanupBar.Visibility;
        if (CleanupHint.Visibility == Visibility.Visible)
        {
            var bytecodeOnly = Navigation.SelectedValue is PageId.Caches && _view.Cast<Row>().All(row => row.IsBytecode);
            if (Navigation.SelectedValue is PageId.Caches)
                CategoryDescription.Text = bytecodeOnly ? Strings.BytecodeDescription : Strings.CacheDescription;
            CleanupHintText.Text = Navigation.SelectedValue switch
            {
                PageId.Dependencies => Strings.DependencyHint,
                PageId.Builds => Strings.BuildHint,
                PageId.Environments => Strings.EnvironmentHint,
                PageId.Caches when bytecodeOnly => Strings.BytecodeHint,
                _ => Strings.CacheHint
            };
        }
        if (!_view.IsEmpty) return;
        var searching = _results?.Query.Length > 0;
        EmptyTitle.Text = searching ? Strings.NoMatches : _result is null ? Strings.StartWithFolder :
            _result.WasCancelled ? Strings.ScanCancelled : Strings.NoFindings;
        EmptyDetail.Text = searching ? Strings.TryAnotherQuery : _result is null ? Strings.ResultsInstructions :
            _result.WasCancelled ? Strings.PartialResultsOnly : Strings.MatchingItemsOnly;
        EmptyAction.Content = searching ? Strings.ClearSearch : Strings.ChooseFolder;
    }

    private void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (_results?.Query.Length > 0) SearchBox.Clear();
        else ChooseFolder(ScanPathBox.Text);
    }

    private void FindingsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FindingsList.SelectedItem is not Row row)
        {
            SelectionPanel.Visibility = Visibility.Collapsed;
            return;
        }
        var finding = row.Item;
        SelectionPanel.Visibility = Visibility.Visible;
        SelectedText.Text = string.Format(Strings.SelectedItem, finding.Name, finding.SizeLabel, DisplayText.Files(finding.FileCount));
        SelectedText.ToolTip = finding.Path;
        SelectedNote.Text = finding.Note;
    }

    private void FindingsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(FindingsList, source) is ListBoxItem container)
        {
            for (var current = source; current is Visual && current != container; current = VisualTreeHelper.GetParent(current))
                if (current is CheckBox or Button) return;
            RevealSelected();
        }
    }

    private void RevealButton_Click(object sender, RoutedEventArgs e) => RevealSelected();

    private void RevealSelected()
    {
        if (FindingsList.SelectedItem is not Row row) return;
        try { ExplorerService.Reveal(row.Item); }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, Strings.RevealFailed, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (RecyclePanel.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape && RecycleCancel.IsEnabled)
            {
                RecycleCancel_Click(sender, e);
                e.Handled = true;
            }
            return;
        }
        if (Preferences.Visibility == Visibility.Visible || ProjectTypePicker.IsDropDownOpen || VolumePicker.IsDropDownOpen || Timeline.DateJump.IsDropDownOpen)
            return;
        if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Settings_Click(sender, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _scan is not null &&
            (_drillPath is not null ? StopDrill.IsEnabled : CancelButton.IsEnabled)) CancelButton_Click(sender, e);
        else if (_scan is not null) return;
        else if ((e.Key == Key.System ? e.SystemKey : e.Key) == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt && DiskView.IsVisible)
            GoMapTo(_mapHistory.Count - 2);
        else if (e.Key == Key.F5 && _result is not null) Rescan_Click(sender, e);
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) BrowseButton_Click(sender, e);
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (Navigation.SelectedValue is PageId.Overview) Navigation.SelectedValue = PageId.AllResults;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused) SearchBox.Clear();
        else if (e.Key == Key.Enter && ScanPathBox.IsKeyboardFocused) ScanButton_Click(sender, e);
        else if (e.Key == Key.Enter && FindingsList.IsKeyboardFocusWithin && Keyboard.FocusedElement is not (Button or CheckBox))
        {
            if (FindingsList.SelectedItem is ProjectGroup group) ToggleGroup(group);
            else RevealSelected();
        }
        else return;
        e.Handled = true;
    }

    private void SetStatus(string message, bool announce)
    {
        StatusText.Text = message;
        StatusText.ToolTip = message;
        if (!announce) return;
        var peer = UIElementAutomationPeer.FromElement(StatusText) ?? UIElementAutomationPeer.CreatePeerForElement(StatusText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
