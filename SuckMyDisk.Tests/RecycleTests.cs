using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SuckMyDisk.Windows;

internal static partial class Program
{
    private static void RecycleChecks()
    {
        var file = Create("Users/sample/Documents/keep.txt", 16);
        Create("Users/sample/bin/keep", 8);
        var nested = Create("app/node_modules/sub/example", 64);
        Create("app/package.json", 10);
        Create("app/dist/out", 24);
        Create("Users/sample/.nuget/packages/example", 12);
        Create("Users/sample/.ollama/models/model", 6);
        Create("ignored/.venv/.git/metadata", 2);
        Create("ignored/.venv/visible", 8);
        for (var i = 1; i <= 12; i++) Create($"frames/pic{i:D4}.png", 3);
        Create("misc/notes", 5);
        var configured = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        ScanResult scan;
        try
        {
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", Local("misc"));
            scan = Scan();
        }
        finally { Environment.SetEnvironmentVariable("NUGET_PACKAGES", configured); }
        Check(scan.Findings.Any(x => x.Name == "misc" && x.Kind == FindingKind.DeveloperCache),
            "custom cache should remain visible");
        var project = scan.Findings.Single(x => x.Name == "node_modules");
        Check(project.Stamp.Contents.Files == 1 && scan.CleanupCandidates.Count == 3, "cleanup scope");
        foreach (var item in scan.Findings)
        {
            if (item.Name is "node_modules" or "packages" or "dist")
                RecycleService.Validate(scan, item, default);
            else Reject(() => RecycleService.Validate(scan, item, default));
        }
        Check(!RecycleService.CanOffer(scan with { WasCancelled = true }, project), "partial scan");
        var root = DiskScanner.Scan(project.Path, null, default, false);
        Check(!RecycleService.CanOffer(root, root.Findings.Single()), "scan root");
        Reject(() => RecycleService.Validate(scan, project with { Path = Local("Users") }, default));
        Reject(() => RecycleService.Validate(scan, project with { Path = Local(@"Users\sample\bin") }, default));
        Reject(() => RecycleService.Validate(scan, project with { Path = file, IsDirectory = false }, default));
        Reject(() => RecycleService.Validate(scan, project with { Path = Local("../outside") }, default));
        Reject(() => RecycleService.Validate(scan, project with { }, default));
        var originalTime = File.GetLastWriteTimeUtc(nested);
        File.SetLastWriteTimeUtc(nested, originalTime.AddSeconds(-5));
        Reject(() => RecycleService.Validate(scan, project, default));
        File.SetLastWriteTimeUtc(nested, originalTime);
        Create("app/node_modules/sub/.git/config", 1);
        Reject(() => RecycleService.Validate(scan, project, default));
        Check(File.Exists(file) && File.Exists(nested), "validation modified files");
    }

    private static void RecycleWindow()
    {
        // All moves stay inside the test fixture.
        var sample = Local("recycle-ui");
        var first = Path.Combine(sample, "first", "node_modules");
        var second = Path.Combine(sample, "second", "node_modules");
        Create("recycle-ui/first/node_modules/example", 24);
        Create("recycle-ui/second/node_modules/example", 12);
        Create("recycle-ui/npm-cache/package", 18);
        Create("recycle-ui/keep", 10);
        var calls = 0;
        var window = new MainWindow(new SettingsStore(Local("recycle.json")), (path, verify) =>
        {
            verify();
            Check(path == first || path == second, "wrong target");
            calls++;
            if (path == second && calls == 2) throw new IOException("simulated shell error");
            Directory.Move(path, Local($"simulated-bin-{calls}"));
        });
        static void Click(System.Windows.Controls.Primitives.ButtonBase button) =>
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static CheckBox? FindCheck(DependencyObject root)
        {
            if (root is CheckBox box) return box;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindCheck(VisualTreeHelper.GetChild(root, i)) is { } result) return result;
            return null;
        }
        void ChooseAll()
        {
            window.SelectVisible.IsChecked = true;
            Click(window.SelectVisible);
        }
        try
        {
            window.ScanPathBox.Text = sample;
            window.Dispatcher.InvokeAsync(() => Click(window.ScanButton));
            PumpUntil(() => window.RescanButton.Visibility == Visibility.Visible);
            window.Navigation.SelectedValue = PageId.AllResults;
            window.FindingsList.SelectedIndex = 0;
            Check(window.CleanupBar.Visibility == Visibility.Collapsed &&
                window.FindingsList.Items.Cast<Row>().All(row => !row.CanRecycle), "all results must be read-only");
            window.Navigation.SelectedValue = PageId.Caches;
            Check(window.CleanupBar.Visibility == Visibility.Visible && !window.RecycleButton.IsEnabled, "cache defaults");
            var root = (FrameworkElement)window.Content;
            var size = new Size(window.MinWidth, window.MinHeight);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var checkbox = FindCheck(window.FindingsList)!;
            checkbox.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            Click(checkbox);
            Check(window.RecycleButton.IsEnabled && window.SelectVisible.IsChecked == true, "individual checkbox binding");
            Click(window.RecycleButton);
            Check(window.RecyclePath.Text.Contains("npm-cache") && window.RecycleWarning.Text == Strings.RecycleCache,
                "cache confirmation");
            Click(window.RecycleCancel);
            window.Navigation.SelectedValue = PageId.Dependencies;
            window.FindingsList.SelectedIndex = 0;
            Check(!window.RecycleButton.IsEnabled, "viewing details selected a cleanup target");
            ChooseAll();
            window.SearchBox.Text = "first";
            Click(window.RecycleButton);
            Check(window.RecyclePanel.Visibility == Visibility.Visible && window.RecyclePath.Text.Contains(first) &&
                !window.RecyclePath.Text.Contains(second) && !window.Sidebar.IsEnabled && !window.Workspace.IsEnabled,
                "pending search leaked hidden targets");
            Click(window.RecycleCancel);
            window.SearchBox.Clear();
            Check(window.FindingsList.Items.Cast<Row>().Count(row => row.IsChecked) == 1 &&
                calls == 0 && window.Workspace.IsEnabled && Directory.Exists(first), "cancel or filter");
            ChooseAll();
            Click(window.RecycleButton);
            Check(window.RecyclePath.Text.Contains(first) && window.RecyclePath.Text.Contains(second), "batch paths");
            window.Dispatcher.InvokeAsync(() => Click(window.RecycleConfirm));
            window.Dispatcher.InvokeAsync(() => Click(window.RecycleConfirm));
            PumpUntil(() => window.RecycleTitle.Text == Strings.RecycleReport);
            Check(calls == 2 && window.RecyclePath.Text.Contains(second) && window.RecyclePath.Text.Contains(Strings.RecycleFailed)
                && window.FindingsList.Items.Count == 1 && !Directory.Exists(first) && Directory.Exists(second), "batch outcomes");
            Click(window.RecycleCancel);
            window.SearchBox.Text = "second";
            Click(window.SortButton);
            ChooseAll();
            Click(window.RecycleButton);
            window.Dispatcher.InvokeAsync(() => Click(window.RecycleConfirm));
            PumpUntil(() => calls == 3 && window.DataContext is MainViewModel { Result.Bytes: 28 });
            Check(window.Navigation.SelectedValue is PageId.Overview && window.FindingsList.Items.Count == 0 &&
                !window.Navigation.Items.Cast<SuckMyDisk.Windows.Page>().Any(page => page.Id == PageId.Dependencies) &&
                window.CleanupBar.Visibility == Visibility.Collapsed, "empty category after refresh");
            window.Navigation.SelectedValue = PageId.DiskMap;
            Click(window.DiskMode);
            Check(window.CleanupBar.Visibility == Visibility.Collapsed &&
                window.DiskList.Items.Cast<MapRow>().Any(row => row.Name == "keep"), "read-only map");
        }
        finally { window.Close(); }
    }
}
