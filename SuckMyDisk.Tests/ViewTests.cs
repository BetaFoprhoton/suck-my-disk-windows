using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SuckMyDisk.Windows;

internal static partial class Program
{
    private static void Results()
    {
        DiskFinding[] items =
        [
            new("output", @"D:\proj\out", FindingKind.ProjectOutput, 50, default, 2, true, ""),
            new("big.bin", @"D:\proj\out\big.bin", FindingKind.LargeFile, 40, default, 1, false, "") { IncludedInFolder = true },
            new("models", @"D:\weights\models", FindingKind.ModelData, 30, default, 1, true, "")
        ];
        var model = new MainViewModel(new(@"D:\", items, 3, 90, 4, 0, false, default));
        var rows = model.Rows(PageId.Builds);
        Check(ReferenceEquals(rows, model.Rows(PageId.Builds)) && ReferenceEquals(rows[0], model.Rows(PageId.AllResults)[0]),
            "category index not reused");
        Check(model.Segments.Sum(s => s.Bytes) == 90 && model.Segments.Last().Bytes == 10, "overlap in capacity bar");
        var results = new ResultsViewModel(model.Rows(PageId.AllResults));
        results.Search("  PROJ ");
        Check(results.Items.Count == 2, "path filter");
        results.ToggleSort();
        Check(((Row)results.Items.GetItemAt(0)).Bytes == 40, "ascending");
        results.Search("BiG");
        Check(results.Items.Count == 1, "name filter");
        results.Search("");
        results.ToggleSort();
        Check(results.Items.Count == 3 && ((Row)results.Items.GetItemAt(0)).Bytes == 50, "reset filter and sort");
    }

    private static void Treemap()
    {
        var layout = new TreemapLayout([
            new("a", "a", 3, null, false), new("b", "b", 1, null, false), new("zero", "zero", 0, null, false)]);
        var tiles = layout.Arrange(new Size(200, 100));
        Check(tiles.Count == 2 && tiles[0].Bounds.Width == 150 && tiles[1].Bounds.Width == 50, "tile areas");
        Check(layout.Arrange(new Size(100, 200))[0].Bounds.Height == 150, "resized");
        Check(layout.Arrange(new Size(1, 1)).Count == 0, "tiny viewport");
        var many = new TreemapLayout(Enumerable.Range(0, 2048)
            .Select(i => new DiskBrowseEntry($"{i}", $"{i}", long.MaxValue, null, false)).ToArray());
        var grid = many.Arrange(new Size(1024, 512));
        Check(grid.Count == 2048 && grid.Sum(tile => tile.Bounds.Width * tile.Bounds.Height) == 1024 * 512,
            "large map overflowing");
    }

    private static void PumpUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var timeout = DateTime.UtcNow.AddSeconds(8);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => frame.Continue = !done() && DateTime.UtcNow < timeout;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Check(done(), "WPF operation timed out");
    }

    private static void WindowIntegration()
    {
        // Exercise the compiled XAML and dispatcher without showing a window,
        // reading a user volume or touching the user's history.
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
            Resources = new ResourceDictionary
            {
                Source = new Uri("/SuckMyDisk.Windows;component/Resources/Styles/Controls.xaml", UriKind.Relative)
            }
        };
        try
        {
            InCulture("en-US", "en-US", () => TestWindow("Start scan", "Projects"));
            InCulture("zh-CN", "zh-CN", () => TestWindow("开始扫描", "项目"));
            InCulture("en-US", "en-US", SettingsPanelIntegration);
            CheckScrollBars();
            InCulture("zh-CN", "zh-CN", RecycleWindow);
            InCulture("zh-CN", "zh-CN", ProjectWindow);
        }
        finally { app.Shutdown(); }
    }

    private static void CheckScrollBars()
    {
        var viewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border { Width = 1600, Height = 1200 }
        };
        var size = new Size(400, 300);
        viewer.Measure(size);
        viewer.Arrange(new Rect(size));
        viewer.UpdateLayout();

        foreach (var orientation in new[] { Orientation.Vertical, Orientation.Horizontal })
        {
            var vertical = orientation == Orientation.Vertical;
            var bar = (ScrollBar)viewer.Template.FindName($"PART_{orientation}ScrollBar", viewer);
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            Check(track.Orientation == orientation && track.IsDirectionReversed == vertical, $"direction {orientation}");
            Check(track.ViewportSize > 0 && track.Maximum > 0 && track.Thumb.ActualWidth > 0 &&
                  track.Thumb.ActualHeight > 0, $"scroll range {orientation}");
            var thickness = vertical ? track.Thumb.ActualWidth : track.Thumb.ActualHeight;
            Check(Math.Abs(thickness - 15) < 1 && track.ValueFromDistance(10, 10) > 0, $"thumb size and drag direction {orientation}");
            double Offset() => vertical ? viewer.VerticalOffset : viewer.HorizontalOffset;
            static void Page(RepeatButton part) => ((RoutedCommand)part.Command).Execute(null, part);
            Page(track.IncreaseRepeatButton);
            PumpUntil(() => Offset() > 0 && track.Value == Offset());
            Page(track.DecreaseRepeatButton);
            PumpUntil(() => Offset() == 0 && track.Value == 0);
        }
    }

    private static void CheckDriveTemplate(MainWindow window)
    {
        window.DriveList.ItemsSource = new DriveOption[] { new(@"C:\", 1350000000, 2000000000) };
        var root = (FrameworkElement)window.Content;
        var size = new Size(window.MinWidth, window.MinHeight);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var drive = window.DriveList.ItemContainerGenerator.ContainerFromIndex(0);
        var driveButtons = (Grid)VisualTreeHelper.GetChild(drive, 0);
        var scanDrive = (Button)driveButtons.Children[1];
        Check(AutomationProperties.GetName(scanDrive) == string.Format(Strings.ScanDriveName, @"C:\"), "drive scan name");
    }

    private static void TestWindow(string startScan, string projects)
    {
        var window = new MainWindow(new SettingsStore(Local(startScan + ".json")));
        try
        {
            Check(Equals(window.ScanButton.Content, startScan) && window.ScanHeading.Text == Strings.ChooseScanFolder,
                $"initial window for {startScan}");
            Check(AutomationProperties.GetName(window.SearchBox) == Strings.SearchByNameOrPath, "accessible search name");
            Check(window.Timeline.StateTitle.Text == Strings.NoHistory, "empty timeline");
            CheckDriveTemplate(window);
            Check(window.Language.IetfLanguageTag.Equals(Strings.LanguageTag, StringComparison.OrdinalIgnoreCase), "WPF language");
            var sample = CultureInfo.CurrentUICulture.Name;
            Create($"{sample}/node_modules/test", 20);
            Create($"{sample}/.ollama/models/model", 80);
            window.ScanPathBox.Text = Local(sample);
            window.Dispatcher.InvokeAsync(() => window.ScanButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            PumpUntil(() => window.RescanButton.Visibility == Visibility.Visible || window.ScanError.Visibility == Visibility.Visible);
            Check(window.RescanButton.Visibility == Visibility.Visible, window.ScanError.Text);
            Check(window.AccountingNote.Text.Contains(Strings.AccountingNote) && window.Cards.Items.Count == 3, "overview");
            Check(window.ScanHeading.Text == string.Format(Strings.ItemsFound, DisplayText.Items(2)), "localized scan summary");
            var model = (MainViewModel)window.DataContext;
            var project = model.Rows(PageId.Dependencies).Single();
            Check(project.KindLabel == Strings.Dependencies && project.Item.Note == Strings.ProjectReason, "category and detection reason");
            window.Navigation.SelectedValue = PageId.AllResults;
            Check(window.FindingsList.Items.Count == 2, "results page");
            window.FindingsList.SelectedIndex = 0;
            Check(window.SelectedNote.Text == Strings.ModelReason &&
                window.SelectedText.Text.Contains(DisplayText.Files(1)), "selected item");
            window.SearchBox.Text = "bad";
            window.SearchBox.Text = "model";
            Check(window.FindingsList.Items.Count == 2, "refresh before debounce");
            PumpUntil(() => window.FindingsList.Items.Count == 1);
            window.SearchBox.Text = "missing";
            window.Navigation.SelectedValue = PageId.Dependencies;
            Check(window.SearchBox.Text == "" && window.FindingsList.Items.Count == 1, "stale results");
            Create($"{sample}/node_modules/extra", 12);
            window.Dispatcher.InvokeAsync(() => window.RescanButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            PumpUntil(() => window.DataContext is MainViewModel { Result.Bytes: 112 });
            Check(window.Navigation.SelectedValue is PageId.Overview && window.SearchBox.Text == "", "rescan state");
            window.Navigation.SelectedValue = PageId.DiskMap;
            Check(window.DiskTiles.HasEntries && window.DiskSummary.Text.Contains(Strings.FolderScanScope), "map binding");

            var day = new DateOnly(2026, 6, 30);
            var sizes = new Dictionary<string, long> { [nameof(FindingKind.ProjectOutput)] = 20 };
            window.Timeline.ShowHistory([
                new(day.AddDays(-1), "test", 20, 80, 100, sizes),
                new(day, "test", 20, 80, 100, sizes)
            ]);
            var label = (Button)window.Timeline.UsageDays.Children[^1];
            Check(Equals(label.Content, day.ToString("d")) && Equals(label.Content, window.Timeline.DateJump.SelectedItem),
                "localized chart date");
            Check(label.ToolTip.ToString()!.Contains(projects) && window.Timeline.TotalChange.Text == Strings.NoChange &&
                window.Timeline.DetailsTitle.Text == string.Format(Strings.DayDetails, day), "localized timeline");

            var map = new TreemapControl();
            map.SetEntries([new("folder", "p", 20, null, true), new("group", "g", 80, null, false) { IsGroup = true }]);
            map.Measure(new Size(600, 240));
            map.Arrange(new Rect(0, 0, 600, 240));
            var bitmap = new RenderTargetBitmap(600, 240, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(map);
            Check(VisualTreeHelper.GetChildrenCount(map) == 0, "one control per tile");
            var peer = UIElementAutomationPeer.CreatePeerForElement(map);
            var children = peer.GetChildren();
            Check(children.Count == 2 && children[0].GetName() == "folder" && !children[1].IsEnabled(), "virtual buttons");
            Check(children[0].GetHelpText() == string.Format(Strings.TileHelp, DiskScanner.FormatBytes(20), "p"), "tile help");
            DiskBrowseEntry? opened = null;
            map.Activated += item => opened = item;
            ((IInvokeProvider)children[0].GetPattern(PatternInterface.Invoke)).Invoke();
            PumpUntil(() => opened?.Name == "folder");
            map.Arrange(new Rect(0, 0, 1, 1));
            bitmap.Render(map);
            PumpUntil(() =>
            {
                map.Measure(new Size(1, 1));
                map.Arrange(new Rect(0, 0, 1, 1));
                map.UpdateLayout();
                bitmap.Render(map);
                return peer.GetChildren() is not { Count: > 0 };
            });
        }
        finally { window.Close(); }
    }
}
