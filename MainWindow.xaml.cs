using System.ComponentModel;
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
    private sealed record DriveOption(string Root, long Free, long Total)
    {
        public string FreeLabel => DiskScanner.FormatBytes(Free) + " 可用";
        public string Details => $"{Root}  {FreeLabel}，共 {DiskScanner.FormatBytes(Total)}。点击选择文件夹。";
    }

    private sealed record Page(string Title, string Icon, string Color, string Description,
        FindingKind? Kind = null, string Size = "", string Caption = "", string? Special = null)
    {
        public bool IsFirstKind => Kind == FindingKind.ProjectOutput;
    }

    private static readonly Page[] Pages =
    [
        new("概览", "M3,18 A10,10 0 1 1 21,18 Z M12,14 L17,8 M5,12 H6 M12,5 V6 M18,12 H19", "#2779EE", ""),
        new("全部结果", "M2,3 H5 V6 H2 Z M9,4 H22 M2,11 H5 V14 H2 Z M9,12 H22 M2,19 H5 V22 H2 Z M9,20 H22", "#2779EE",
            "按名称或路径查找。选择一项查看识别依据，双击可在资源管理器中定位。"),
        new("全盘", "M2,4 H10 V11 H2 Z M13,4 H22 V8 H13 Z M13,11 H22 V20 H13 Z M2,14 H10 V20 H2 Z", "#2779EE",
            "查看卷或所选目录的逻辑大小分布。双击图块或点击列表条目逐层浏览。", Special: "disk"),
        new("时间线", "M2,20 H22 M4,17 V11 M9,17 V6 M14,17 V9 M19,17 V3", "#2779EE",
            "成功扫描卷后保存每日空间快照，并对比类别逻辑大小与卷可用空间。", Special: "timeline"),
        new("项目", "M2,19 L13,8 L16,11 L5,22 Z M9,4 L12,1 Q17,2 20,6 L22,9 L18,13 L15,9 L11,5 Z", "#2381F6",
            "项目依赖与构建产物。bin、obj 等目录需要同级项目标记，识别结果不保证可以重建。", FindingKind.ProjectOutput, Caption: "依赖与构建产物"),
        new("作品", "M2,4 H22 V20 H2 Z M6,4 V20 M18,4 V20 M2,9 H6 M18,9 H22 M2,15 H6 M18,15 H22 M6,12 H18", "#F53462",
            "同一文件夹中前缀、编号位数与扩展名相同的至少 12 张图片。仅提示可能的帧序列。", FindingKind.FrameSequence, Caption: "疑似渲染帧序列"),
        new("开发缓存", "M12,1 L22,6 V18 L12,23 L2,18 V6 Z M2,6 L12,11 L22,6 M12,11 V23 M7,3.5 L17,8.5", "#F38A17",
            "按常见工具路径识别的缓存。NuGet 包、npm 与其他依赖仍可能在使用中。", FindingKind.DeveloperCache, Caption: "NuGet、npm 等缓存"),
        new("模型", "M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M9,2 V5 M15,2 V5 M9,19 V22 M15,19 V22 M2,9 H5 M2,15 H5 M19,9 H22 M19,15 H22", "#BA37D7",
            "Ollama、LM Studio 和 Hugging Face 的常见模型目录，可能包含本地权重。", FindingKind.ModelData, Caption: "本地模型与权重"),
        new("大文件", "M5,1 H14 L20,7 V23 H5 Z M14,1 V7 H20 M9,13 H16 M9,17 H14", "#A16C42",
            "单个文件的逻辑大小达到 512 MiB。已计入其他目录的大文件仍会在这里列出。", FindingKind.LargeFile, Caption: "单个文件 ≥ 512 MiB")
    ];

    private sealed record Row(DiskFinding Item, Page Category)
    {
        public string Icon => Category.Icon;
        public string Color => Category.Color;
        public string KindLabel => Category.Title;
        public string Name => Item.Name;
        public string Path => Item.Path;
        public string SizeLabel => Item.SizeLabel;
        public string ModifiedLabel => Item.ModifiedLabel;
        public long Bytes => Item.Bytes;
    }

    private sealed record MapRow(DiskBrowseEntry Entry)
    {
        public string Name => Entry.Name;
        public string Path => Entry.Path;
        public string SizeLabel => DiskScanner.FormatBytes(Entry.Bytes);
        public string TypeLabel => Entry.IsDirectory ? "文件夹" : Entry.IsGroup ? "汇总" : Entry.Kind is { } kind ? Pages.FirstOrDefault(p => p.Kind == kind)?.Title ?? "文件" : "文件";
        public bool CanOpen => !Entry.IsGroup;
    }

    private readonly record struct MapCounts(long Files, long Directories, long Skipped);
    private sealed record MapLevel(string Path, IReadOnlyList<DiskBrowseEntry> Entries, long Bytes,
        bool IsPartial, MapCounts? Counts = null)
    {
        public static MapLevel FromScan(ScanResult scan) => new(scan.RootPath, scan.BrowseEntries, scan.Bytes,
            scan.WasCancelled, new(scan.Files, scan.Directories, scan.Skipped));
    }

    private readonly record struct Segment(string Label, long Bytes, string Color);
    private DriveOption[] _drives = [];
    private ScanResult? _result;
    private readonly List<MapLevel> _mapHistory = [];
    private DiskBrowseEntry[] _mapTileEntries = [];
    private bool _mapListMode;
    private CancellationTokenSource? _scan;
    private string? _drillPath;
    private long _timelineRequest;
    private readonly Dictionary<string, string> _timelineSaveErrors = new(StringComparer.OrdinalIgnoreCase);
    private ListCollectionView? _view;
    private string _query = "";
    private bool _ascending;
    private bool _isVolumeScan;

    public MainWindow()
    {
        InitializeComponent();
        SetPages(null);
        Loaded += async (_, _) =>
        {
            _drives = await Task.Run(() => GetDrives().ToArray());
            DriveList.ItemsSource = _drives;
            VolumePicker.ItemsSource = _drives;
            VolumePicker.SelectedIndex = _drives.Length == 0 ? -1 : 0;
            ShowDrive();
        };
    }

    private static IEnumerable<DriveOption> GetDrives()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            DriveOption option;
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                option = new(drive.Name, drive.AvailableFreeSpace, drive.TotalSize);
            }
            catch (Exception ex) when (DiskScanner.IsFileSystemError(ex)) { continue; }
            yield return option;
        }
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
            Title = "选择要扫描的文件夹",
            InitialDirectory = _drives.Any(d => path.StartsWith(d.Root, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(path)
                ? path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog(this) != true) return;
        Navigation.SelectedIndex = 0;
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
                ScanHeading.Text = "选择要扫描的文件夹";
                ScopeLabel.Text = "只读取文件名、大小和修改时间。请选择本地磁盘中的具体文件夹。";
                ScopeLabel.ToolTip = null;
            }
            ShowDrive();
            SetStatus(ScanPathBox.Text.Length == 0 ? "等待选择文件夹" : "准备扫描", false);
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
        var parts = DiskScanner.FormatBytes(bytes).Split(' ');
        MetricValue.Text = parts[0];
        MetricUnit.Text = parts[1];
    }

    private void ShowSegments(IEnumerable<Segment> segments)
    {
        Legend.Children.Clear();
        CapacityBar.Children.Clear();
        CapacityBar.ColumnDefinitions.Clear();
        foreach (var segment in segments.Where(s => s.Bytes > 0))
        {
            var brush = (Brush)new BrushConverter().ConvertFromString(segment.Color)!;
            var label = $"{segment.Label}  {DiskScanner.FormatBytes(segment.Bytes)}";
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

    private void SetPages(ScanResult? result)
    {
        var pages = Pages.ToArray();
        if (result is not null)
        {
            var segments = new List<Segment>();
            var groups = result.Findings.ToLookup(f => f.Kind);
            long remaining = result.Bytes;
            for (var i = 4; i < pages.Length; i++)
            {
                var page = pages[i];
                var items = groups[page.Kind!.Value];
                var bytes = items.Sum(f => (decimal)f.Bytes);
                var counted = (long)Math.Min(remaining, items.Where(f => !f.IncludedInFolder).Sum(f => (decimal)f.Bytes));
                remaining -= counted;
                segments.Add(new(page.Title, counted, page.Color));
                pages[i] = page with { Size = DiskScanner.FormatBytes((long)Math.Min(bytes, long.MaxValue)), Caption = $"{items.Count():N0} 项" };
            }
            segments.Add(new("其他文件", remaining, "#B9BFCA"));
            ShowSegments(segments);
            pages[1] = pages[1] with { Size = $"{result.Findings.Count:N0} 项" };
        }
        Navigation.ItemsSource = pages;
        Navigation.SelectedIndex = 0;
        Cards.ItemsSource = pages.Skip(4).Append(pages[1] with { Caption = result is null ? "按名称或路径搜索" : "浏览所有类别" });
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e) => await StartScan(ScanPathBox.Text.Trim().Trim('"'));
    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        if (_result is not null) await StartScan(_result.RootPath, _isVolumeScan);
    }

    private async void ScanSelectedVolume_Click(object sender, RoutedEventArgs e)
    {
        if (VolumePicker.SelectedItem is DriveOption drive) await StartScan(drive.Root, wholeVolume: true);
    }

    private void VolumePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Navigation.SelectedIndex == 3) _ = ShowTimelineAsync();
        if (Navigation.SelectedIndex == 2) UpdateMapSummary();
        if (_result is null && _scan is null && VolumePicker.SelectedItem is DriveOption drive) ShowDriveFor(drive);
    }

    private void ShowDriveFor(DriveOption drive)
    {
        MetricTitle.Text = $"{drive.Root}  可用空间";
        SetMetric(drive.Free);
        MetricDetail.Text = $"磁盘容量  {DiskScanner.FormatBytes(drive.Total)}";
        MetricNote.Text = $"已用  {DiskScanner.FormatBytes(drive.Total - drive.Free)}";
        ShowSegments([new("已用", drive.Total - drive.Free, "#3386F9"), new("可用", drive.Free, "#DDE2EB")]);
    }

    private async Task StartScan(string path, bool wholeVolume = false)
    {
        if (_scan is not null) return;
        if (path.Length == 0)
        {
            ScanPathBox.Focus();
            SetStatus("请先选择或输入要扫描的文件夹。", true);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _scan = cancellation;
        _isVolumeScan = wholeVolume;
        if (wholeVolume) SelectVolume(path);
        _result = null;
        _mapHistory.Clear();
        ClearDiskMap();
        _view = null;
        FindingsList.ItemsSource = null;
        ScanPathBox.Text = path;
        SetPages(null);
        ShowSegments([]);
        MetricTitle.Text = "已扫描的文件大小";
        SetMetric(0);
        MetricDetail.Text = MetricNote.Text = StatusStats.Text = AccountingNote.Text = "";
        ScanHeading.Text = "正在扫描…";
        ScopeLabel.Text = path;
        ScopeLabel.ToolTip = path;
        ScanError.Visibility = ReviewButton.Visibility = RescanButton.Visibility = Visibility.Collapsed;
        SetScanning(true);
        SetStatus("正在读取文件信息…", true);
        try
        {
            var progress = new Progress<ScanProgress>(state =>
            {
                if (_scan != cancellation || cancellation.IsCancellationRequested) return;
                SetMetric(state.Bytes);
                SetCounts(state.Files, state.Directories, state.Skipped);
                SetStatus(state.CurrentPath, false);
            });
            var result = wholeVolume
                ? await DiskScanner.ScanVolumeAsync(path, progress, cancellation.Token)
                : await DiskScanner.ScanAsync(path, progress, cancellation.Token);
            _result = result;
            _mapHistory.Add(MapLevel.FromScan(result));
            SetPages(result);
            SetMetric(result.Bytes);
            SetCounts(result.Files, result.Directories, result.Skipped);
            MetricTitle.Text = result.WasCancelled ? "已扫描部分的逻辑大小" : "文件逻辑大小";
            ScanHeading.Text = $"发现 {result.Findings.Count:N0} 项" + (result.WasCancelled ? "（部分结果）" : "");
            ScopeLabel.Text = $"扫描范围  {result.RootPath}";
            ScopeLabel.ToolTip = result.RootPath;
            ReviewButton.Visibility = RescanButton.Visibility = Visibility.Visible;
            AccountingNote.Text = "容量条中，大文件优先计入所属目录。分类可能重叠，逻辑大小不代表可释放空间。";
            var state = result.WasCancelled ? "已取消 · 仅显示部分结果" : "扫描完成";
            SetStatus($"{state}  ·  {result.Elapsed.TotalSeconds:0.00} 秒", true);
            if (wholeVolume)
            {
                Navigation.SelectedIndex = 2;
                if (!result.WasCancelled) await RecordTimelineAsync(result);
            }
        }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is NotSupportedException)
        {
            MetricTitle.Text = "扫描失败";
            MetricValue.Text = "—";
            MetricUnit.Text = MetricDetail.Text = MetricNote.Text = StatusStats.Text = "";
            ScanHeading.Text = "无法扫描此位置";
            ScanError.Text = ex.Message;
            ScanError.ToolTip = ex.Message;
            ScanError.Visibility = Visibility.Visible;
            SetStatus("扫描失败，请检查路径或访问权限。", true);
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
        _mapTileEntries = [];
        DiskTilesCanvas.Children.Clear();
    }

    private void DrawDiskMap()
    {
        ClearDiskMap();
        UpdateMapControls();
        UpdateMapSummary();
        DiskTilesCanvas.Visibility = _mapListMode ? Visibility.Collapsed : Visibility.Visible;
        DiskList.Visibility = _mapListMode ? Visibility.Visible : Visibility.Collapsed;
        DiskMode.Content = _mapListMode ? "图块" : "列表";

        if (_mapHistory.Count == 0)
        {
            DiskEmpty.Text = "选择上方磁盘并点击全盘扫描，也可以在概览中扫描指定文件夹。";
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
            _mapTileEntries = current.Entries.Where(entry => entry.Bytes > 0).ToArray();
            DrawDiskTiles();
        }
        var empty = _mapListMode ? current.Entries.Count == 0 : _mapTileEntries.Length == 0;
        DiskEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        DiskEmpty.Text = current.Entries.Count > 0 ? "此处没有占用空间的条目。可切换到列表浏览。"
            : current.IsPartial ? "已取消扫描，此处暂无可显示的条目。" : "此范围内未读取到文件或文件夹。";
    }

    private void UpdateMapControls()
    {
        var canBrowse = _scan is null && _mapHistory.Count > 0;
        DiskBackButton.IsEnabled = canBrowse && _mapHistory.Count > 1;
        Crumbs.IsEnabled = DiskMode.IsEnabled = DiskTilesCanvas.IsEnabled = DiskList.IsEnabled = canBrowse;
    }

    private void UpdateMapSummary()
    {
        if (_drillPath is not null)
        {
            DiskSummary.Text = $"正在读取 {_drillPath}…";
            return;
        }
        if (_mapHistory.Count == 0)
        {
            DiskSummary.Text = "按逻辑大小显示，扫描会跳过受保护或无法访问的位置。";
            return;
        }
        var level = _mapHistory[^1];
        var root = _mapHistory[0].Path;
        var scope = _isVolumeScan ? $"卷扫描 {root}" : "文件夹扫描";
        var counts = level.Counts is { } c ? $"  ·  已读取 {c.Files:N0} 个文件、{c.Directories:N0} 个文件夹  ·  跳过 {c.Skipped:N0} 项" : "";
        var partial = level.IsPartial ? "  ·  部分结果" : "";
        var selection = VolumePicker.SelectedItem is DriveOption drive &&
            !drive.Root.Equals(Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase)
            ? $"  ·  下次全盘扫描目标 {drive.Root}" : "";
        DiskSummary.Text = $"{scope}{partial}  ·  {level.Entries.Count:N0} 个地图条目  ·  {DiskScanner.FormatBytes(level.Bytes)} 逻辑大小{counts}{selection}";
    }

    private void DrawDiskTiles()
    {
        DiskTilesCanvas.Children.Clear();
        var items = _mapTileEntries;
        var width = DiskTilesCanvas.ActualWidth;
        var height = DiskTilesCanvas.ActualHeight;
        if (items.Length == 0 || width <= 0 || height <= 0) return;
        var prefix = new decimal[items.Length + 1];
        for (var i = 0; i < items.Length; i++) prefix[i + 1] = prefix[i] + items[i].Bytes;
        Draw(0, items.Length, new Rect(0, 0, width, height));

        void Draw(int start, int end, Rect area)
        {
            if (area.Width < 2 || area.Height < 2) return;
            if (end - start == 1)
            {
                var item = items[start];
                var details = DiskScanner.FormatBytes(item.Bytes);
                var labels = new StackPanel();
                if (area.Width >= 50 && area.Height >= 29)
                    labels.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis });
                if (area.Width >= 61 && area.Height >= 48)
                    labels.Children.Add(new TextBlock { Text = details, FontSize = 11, Margin = new Thickness(0, 3, 0, 0) });
                var tile = new Button { Style = (Style)FindResource("DiskTile"), Background = MapBrush(item),
                    Width = area.Width, Height = area.Height, Content = labels, IsEnabled = !item.IsGroup,
                    ToolTip = $"{item.Name}  ·  {details}\n{item.Path}", Tag = item };
                AutomationProperties.SetName(tile, item.Name);
                AutomationProperties.SetHelpText(tile, $"{details}，{item.Path}");
                tile.Click += DiskTile_Click;
                Canvas.SetLeft(tile, area.X);
                Canvas.SetTop(tile, area.Y);
                DiskTilesCanvas.Children.Add(tile);
                return;
            }

            // Split near half the bytes. Each side receives its share of the area.
            var bytes = prefix[end] - prefix[start];
            var middle = prefix[start] + bytes / 2;
            var split = Array.BinarySearch(prefix, start + 1, end - start - 1, middle);
            if (split < 0)
            {
                var next = ~split;
                split = Math.Clamp(next, start + 1, end - 1);
                if (next == split && split > start + 1 && middle - prefix[split - 1] < prefix[split] - middle) split--;
            }
            var ratio = (double)((prefix[split] - prefix[start]) / bytes);
            if (area.Width >= area.Height)
            {
                var offset = area.Width * ratio;
                Draw(start, split, new Rect(area.X, area.Y, offset, area.Height));
                Draw(split, end, new Rect(area.X + offset, area.Y, area.Width - offset, area.Height));
            }
            else
            {
                var offset = area.Height * ratio;
                Draw(start, split, new Rect(area.X, area.Y, area.Width, offset));
                Draw(split, end, new Rect(area.X, area.Y + offset, area.Width, area.Height - offset));
            }
        }
    }

    private Brush MapBrush(DiskBrowseEntry item) => (Brush)FindResource(item.Kind switch
    {
        FindingKind.ProjectOutput => "MapProject",
        FindingKind.FrameSequence => "MapFrames",
        FindingKind.DeveloperCache => "MapCache",
        FindingKind.ModelData => "MapModel",
        FindingKind.LargeFile => "MapLargeFile",
        _ when item.IsDirectory => "MapFolder",
        _ => "MapFile"
    });

    private async Task OpenMapEntry(DiskBrowseEntry entry)
    {
        if (_scan is not null || _mapHistory.Count == 0 || entry.IsGroup) return;
        if (!entry.IsDirectory)
        {
            try { ExplorerService.Reveal(new DiskFinding(entry.Name, entry.Path, entry.Kind ?? FindingKind.LargeFile, entry.Bytes, DateTime.MinValue, 1, false, "只读空间地图条目。")); }
            catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is InvalidOperationException)
            { MessageBox.Show(this, ex.Message, "无法在资源管理器中查看", MessageBoxButton.OK, MessageBoxImage.Warning); }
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
                SetStatus("已取消目录读取。", true);
                return;
            }
            _mapHistory.Add(MapLevel.FromScan(result));
            advanced = true;
            SetStatus($"目录读取完成  ·  {result.Elapsed.TotalSeconds:0.00} 秒", true);
        }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is NotSupportedException)
        {
            SetStatus("无法读取此目录。", true);
            MessageBox.Show(this, ex.Message, "无法读取目录", MessageBoxButton.OK, MessageBoxImage.Warning);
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

    private async void DiskTiles_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (DependencyObject? current = e.OriginalSource as DependencyObject; current is Visual; current = VisualTreeHelper.GetParent(current))
        {
            if (current is not Button { Tag: DiskBrowseEntry entry } tile) continue;
            e.Handled = true;
            if (!tile.IsEnabled) return;
            tile.Focus();
            if (e.ClickCount == 2) await OpenMapEntry(entry);
            return;
        }
    }

    private async void DiskTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DiskBrowseEntry entry }) await OpenMapEntry(entry);
    }

    private void DiskTiles_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_mapListMode && _mapTileEntries.Length > 0) DrawDiskTiles();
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
        SetStatus("扫描完成，正在保存时间线快照…", true);
        CancelButton.IsEnabled = false;
        try
        {
            await Task.Run(() =>
            {
                var drive = new DriveInfo(root);
                SpaceTimeline.Record(result, drive.AvailableFreeSpace, drive.TotalSize);
            });
            _timelineSaveErrors.Remove(root);
            SetStatus($"扫描完成  ·  {result.Elapsed.TotalSeconds:0.00} 秒  ·  已保存时间线快照", true);
        }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is WaitHandleCannotBeOpenedException)
        {
            _timelineSaveErrors[root] = ex.Message;
            SetStatus("扫描完成，时间线快照未保存。可在时间线查看原因。", true);
        }
    }

    private async Task ShowTimelineAsync()
    {
        var request = ++_timelineRequest;
        if (VolumePicker.SelectedItem is not DriveOption drive)
        {
            TimelineNotice.Text = "没有选中的本地磁盘。";
            Timeline.ShowState("请选择磁盘", "选定磁盘后可查看已有的空间记录。");
            return;
        }
        var root = drive.Root;
        var saveNotice = _timelineSaveErrors.TryGetValue(root, out var error) ? $"  ·  最近的快照未保存。{error}" : "";
        TimelineNotice.Text = root + saveNotice;
        Timeline.ShowState("正在读取空间记录", "正在加载此磁盘的历史快照。");
        try
        {
            var snapshots = await Task.Run(() => SpaceTimeline.Read(root));
            if (request != _timelineRequest || Navigation.SelectedIndex != 3) return;
            Timeline.ShowHistory(snapshots);
            TimelineNotice.Text = $"{root}  ·  {snapshots.Count:N0} 天的手动扫描记录{saveNotice}";
        }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is WaitHandleCannotBeOpenedException)
        {
            if (request != _timelineRequest || Navigation.SelectedIndex != 3) return;
            Timeline.ShowState("无法读取空间记录", ex.Message);
        }
    }

    private void SetCounts(long files, long directories, long skipped)
    {
        MetricDetail.Text = $"{files:N0} 个文件";
        MetricNote.Text = $"{directories:N0} 个文件夹";
        StatusStats.Text = $"{files:N0} 个文件  ·  跳过 {skipped:N0} 项";
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _scan?.Cancel();
        CancelButton.IsEnabled = false;
        StopDrill.IsEnabled = false;
        SetStatus("正在取消，等待当前文件系统操作结束…", true);
    }

    protected override void OnClosed(EventArgs e)
    {
        _scan?.Cancel();
        base.OnClosed(e);
    }

    private void SetScanning(bool scanning)
    {
        Navigation.IsEnabled = Cards.IsEnabled = BrowseButton.IsEnabled = ScanPathBox.IsEnabled = DriveList.IsEnabled = !scanning;
        VolumeTools.IsEnabled = !scanning;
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
        Navigation.SelectedIndex = 0;
        ScanPathBox.Focus();
        ScanPathBox.SelectAll();
    }
    private void Review_Click(object sender, RoutedEventArgs e) => Navigation.SelectedIndex = 1;
    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Page page })
            Navigation.SelectedIndex = Array.FindIndex(Pages, p => p.Title == page.Title);
    }

    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Navigation.SelectedItem is not Page page) return;
        PageTitle.Text = page.Title;
        var home = Navigation.SelectedIndex == 0;
        var isDisk = page.Special == "disk";
        var isTimeline = page.Special == "timeline";
        Overview.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        DiskView.Visibility = isDisk ? Visibility.Visible : Visibility.Collapsed;
        TimelineView.Visibility = isTimeline ? Visibility.Visible : Visibility.Collapsed;
        Results.Visibility = !home && !isDisk && !isTimeline ? Visibility.Visible : Visibility.Collapsed;
        SearchPanel.Visibility = HomeButton.Visibility = !home && !isDisk && !isTimeline ? Visibility.Visible : Visibility.Collapsed;
        _view = null;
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
        var rows = (_result?.Findings ?? []).Where(f => page.Kind is null || page.Kind == f.Kind)
            .Select(f => new Row(f, Pages.First(p => p.Kind == f.Kind))).ToArray();
        // Cancelled scans skip sorting. Sort only when their results are opened.
        if (_result?.WasCancelled == true) Array.Sort(rows, (a, b) => b.Bytes.CompareTo(a.Bytes));
        _query = "";
        _view = new ListCollectionView(rows) { Filter = FilterRow };
        _ascending = false;
        SortButton.Content = "大小 ↓";
        FindingsList.ItemsSource = _view;
        UpdateCount();
    }

    private bool FilterRow(object item) => item is Row row && (_query.Length == 0 ||
        row.Name.Contains(_query, StringComparison.OrdinalIgnoreCase) || row.Path.Contains(_query, StringComparison.OrdinalIgnoreCase));

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_view is null) return;
        _query = SearchBox.Text.Trim();
        _view.Refresh();
        UpdateCount();
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (_view is null) return;
        _ascending = !_ascending;
        SortButton.Content = _ascending ? "大小 ↑" : "大小 ↓";
        using (_view.DeferRefresh())
        {
            _view.SortDescriptions.Clear();
            if (_ascending) _view.SortDescriptions.Add(new SortDescription(nameof(Row.Bytes), ListSortDirection.Ascending));
        }
        if (!_view.IsEmpty) FindingsList.ScrollIntoView(_view.GetItemAt(0));
    }

    private void UpdateCount()
    {
        if (_view is null) return;
        ResultCountText.Text = _result is null ? "尚未扫描" : $"{_view.Count:N0} 项  ·  {_result.RootPath}";
        ResultCountText.ToolTip = _result?.RootPath;
        EmptyPanel.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        SortButton.IsEnabled = _view.Count > 1;
        if (!_view.IsEmpty) return;
        var searching = _query.Length != 0;
        EmptyTitle.Text = searching ? "没有匹配的结果" : _result is null ? "从一个文件夹开始" :
            _result.WasCancelled ? "扫描已取消" : "未发现符合条件的项目";
        EmptyDetail.Text = searching ? "请尝试其他名称或路径。" : _result is null ? "选择本地文件夹并开始扫描后，结果会显示在这里。" :
            _result.WasCancelled ? "这里只包含取消前扫描到的部分结果。" : "仅显示命中识别规则的项目。";
        EmptyAction.Content = searching ? "清除搜索" : "选择文件夹";
    }

    private void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (_query.Length != 0) SearchBox.Clear();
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
        SelectedText.Text = $"{finding.Name}  ·  {finding.SizeLabel}  ·  {finding.FileCount:N0} 个文件";
        SelectedText.ToolTip = finding.Path;
        SelectedNote.Text = finding.Note;
    }

    private void FindingsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(FindingsList, source) is ListBoxItem) RevealSelected();
    }

    private void RevealButton_Click(object sender, RoutedEventArgs e) => RevealSelected();

    private void RevealSelected()
    {
        if (FindingsList.SelectedItem is not Row row) return;
        try { ExplorerService.Reveal(row.Item); }
        catch (Exception ex) when (DiskScanner.IsFileSystemError(ex) || ex is InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "无法在资源管理器中查看", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _scan is not null &&
            (_drillPath is not null ? StopDrill.IsEnabled : CancelButton.IsEnabled)) CancelButton_Click(sender, e);
        else if (_scan is not null) return;
        else if ((e.Key == Key.System ? e.SystemKey : e.Key) == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt && DiskView.IsVisible)
            GoMapTo(_mapHistory.Count - 2);
        else if (e.Key == Key.F5 && _result is not null) Rescan_Click(sender, e);
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) BrowseButton_Click(sender, e);
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (Navigation.SelectedIndex == 0) Navigation.SelectedIndex = 1;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused) SearchBox.Clear();
        else if (e.Key == Key.Enter && ScanPathBox.IsKeyboardFocused) ScanButton_Click(sender, e);
        else if (e.Key == Key.Enter && FindingsList.IsKeyboardFocusWithin) RevealSelected();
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
