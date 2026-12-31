using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SuckMyDisk.Windows;

internal static partial class Program
{
    private static void SidebarCategories()
    {
        Create("app/package.json", 2);
        Create("app/node_modules/lib", 10);
        Create("app/dist/build.js", 11);
        Create("app/.next/index.js", 12);
        Create("app/coverage/report", 13);
        Create("app/.venv/lib/__pycache__/lib.pyc", 14);
        Create("app/.pytest_cache/state", 15);
        Create("app/a/__pycache__/a.pyc", 16);
        Create("npm-cache/package", 17);
        Create(".ollama/models/data", 18);
        var scan = Scan();
        var model = new MainViewModel(scan);
        Check(model.Pages.Select(p => p.Id).SequenceEqual(new[] { PageId.Overview, PageId.DiskMap,
            PageId.AllResults, PageId.Timeline, PageId.Dependencies, PageId.Builds, PageId.Environments,
            PageId.Caches, PageId.Models }), "sidebar order or empty categories");
        Check(model.Rows(PageId.Dependencies).Single().Bytes == 10 &&
            model.Rows(PageId.Environments).Single().Bytes == 14 &&
            model.Rows(PageId.Models).Single().Bytes == 18, "single-category folders");
        var builds = model.Rows(PageId.Builds);
        Check(builds.Length == 3 && new ResultsViewModel(builds).ProjectRows().Cast<ProjectGroup>().Single().Bytes == 36,
            "build and coverage outputs grouped by project");
        var caches = model.Rows(PageId.Caches);
        Check(caches.Length == 3 && caches.Sum(row => row.Bytes) == 48 &&
            ProjectTypes.Filters(caches).Length == 4, "Python and package caches");
        var leaves = model.Pages.Where(p => p.IsCategory).SelectMany(p => model.Rows(p.Id)).ToArray();
        Check(leaves.Length == scan.Findings.Count && leaves.Distinct().Count() == leaves.Length &&
            leaves.All(row => !row.CanRecycle) && model.Segments.Sum(s => s.Bytes) == scan.Bytes &&
            model.Segments.Last().Bytes == 2, "single assignment, totals and read-only results");
        Check(new MainViewModel(scan with { Findings = [] }).Pages.All(page => !page.IsCategory),
            "empty scan should retain only analysis pages");
    }

    private static void ProjectGrouping()
    {
        Create("alpha/app/pyproject.toml", 4);
        Create("alpha/app/src/a/__pycache__/a.pyc", 15);
        Create("alpha/app/src/b/__pycache__/b.pyc", 25);
        Create("alpha/app/nested/app/requirements.txt", 1);
        Create("alpha/app/nested/app/bin/keep", 99);
        Create("alpha/app/nested/app/c/__pycache__/c.pyc", 2);
        Create("alpha/app/nested/app/d/__pycache__/d.pyc", 3);
        Create("alpha/app/.venv/lib/__pycache__/in-env.pyc", 16);
        Create("alpha/app/.pytest_cache/state", 7);
        Create("alpha/app/dist/output", 28);
        Create("other/a/__pycache__/a.pyc", 12);
        Create("other/b/__pycache__/b.pyc", 14);
        Create("other/b/__pycache__/.git/ignored", 4);
        var scan = Scan();
        var model = new MainViewModel(scan);
        var rows = model.Rows(PageId.Caches)
            .Select(row => new Row(row.Item, row.Category, RecycleService.CanOffer(scan, row.Item))).ToArray();
        Check(rows.Length == 7 && rows.Sum(row => row.Bytes) == 78, "nested outputs or extra cleanup targets");
        var results = new ResultsViewModel(rows);
        var entries = results.ProjectRows().Cast<object>().ToArray();
        Check(entries.Length == 3 && entries[0] is ProjectGroup { Bytes: 47 } && results.FilteredBytes == 78,
            "group by project and sort by group total");
        Check(results.Groups.Length == 3 && results.Groups.Count(group => group.Name == "app") == 2,
            "same name must not merge projects");
        var unknown = results.Groups.Single(group => group.Members[0].Item.ProjectRoot is null);
        unknown.IsChecked = true;
        Check(unknown.Members.Count(row => row.IsChecked) == 1 && unknown.Bytes == 26, "skipped folders in group");
        results.Search("alpha", ProjectType.PythonBytecode);
        Check(!unknown.Members.Any(row => row.IsChecked), "hidden selection");
        results.ToggleSort();
        var sorted = results.ProjectRows().Cast<ProjectGroup>().ToArray();
        Check(sorted.Length == 2 && sorted[0].Bytes == 5 && results.FilteredBytes == 45, "filtered sort or total");
        results.Search("src", ProjectType.PythonEnvironment);
        Check(!results.ProjectRows().Cast<object>().Any() && results.FilteredBytes == 0, "empty combined filter");
        Check(ProjectTypes.Filters(rows).Single(filter => filter.Type == ProjectType.PythonBytecode).Count == 6,
            "bytecode count includes virtual environment");
    }

    private static void ProjectWindow()
    {
        const string scope = "group-ui";
        Create($"{scope}/app/pyproject.toml", 1);
        Create($"{scope}/app/core/__pycache__/a.pyc", 10);
        Create($"{scope}/app/tests/__pycache__/b.pyc", 20);
        Create($"{scope}/app/.venv/package", 4);
        Create($"{scope}/npm-cache/data", 5);
        var window = new MainWindow(new SettingsStore(Local("groups.json")),
            (_, _) => throw new Exception("Unexpected move"));
        static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static T? Find<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T found) return found;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (Find<T>(VisualTreeHelper.GetChild(root, i)) is { } result) return result;
            return null;
        }
        try
        {
            window.ScanPathBox.Text = Local(scope);
            window.Dispatcher.InvokeAsync(() => Click(window.ScanButton));
            PumpUntil(() => window.RescanButton.Visibility == Visibility.Visible);
            window.Navigation.SelectedValue = PageId.Caches;
            var list = window.FindingsList;
            Check(list.Items.Count == 2 && list.Items[0] is ProjectGroup, "collapsed by default");
            var picker = window.ProjectTypePicker;
            picker.SelectedItem = picker.Items.Cast<ProjectFilter>().Single(filter => filter.Type == ProjectType.PythonBytecode);
            Check(window.ListHeadline.Text == DiskScanner.FormatBytes(30) && list.Items.Count == 1 &&
                window.CleanupHintText.Text == Strings.BytecodeHint, "type totals and hint");
            var root = (FrameworkElement)window.Content;
            var size = new Size(window.MinWidth, window.MinHeight);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var check = Find<CheckBox>(list)!;
            check.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            Click(check);
            Check(window.SelectVisible.IsChecked == true && window.RecycleButton.IsEnabled, "select bytecode group");
            Click(Find<Button>(list.ItemContainerGenerator.ContainerFromIndex(0))!);
            Check(list.Items.Count == 3 && list.Items[1] is Row { Label: "tests" } &&
                  list.Items.Cast<object>().OfType<Row>().All(row => row.IsChecked), "expand checked group");
            Click(window.RecycleButton);
            Check(window.RecycleWarning.Text == Strings.RecycleBytecode &&
                  window.RecyclePath.Text.Split(Environment.NewLine).Length == 2 &&
                  window.RecyclePath.Text.Split(Environment.NewLine).All(line => line.EndsWith("__pycache__")), "only leaf paths");
            Click(window.RecycleCancel);
            window.SearchBox.Text = "core";
            Click(window.RecycleButton);
            Check(window.RecyclePath.Text.Contains("core") && !window.RecyclePath.Text.Contains("tests"), "search inside group");
            Click(window.RecycleCancel);
            window.SearchBox.Clear();
            Check(list.Items[0] is ProjectGroup { IsChecked: null }, "partial group selection");
            window.GroupByProject.IsChecked = false;
            Click(window.GroupByProject);
            Check(list.Items.Count == 2 && list.Items.Cast<Row>().Single(row => row.IsChecked).Path.Contains("core"),
                "flat view preserves selection");
            picker.SelectedItem = picker.Items.Cast<ProjectFilter>().Single(filter => filter.Type == ProjectType.ToolCache);
            Check(!window.RecycleButton.IsEnabled && list.Items[0] is Row { Name: "npm-cache" }, "type switch clears hidden checks");
            picker.SelectedIndex = 0;
            window.SelectVisible.IsChecked = true;
            Click(window.SelectVisible);
            Click(window.RecycleButton);
            Check(window.RecycleWarning.Text == Strings.RecycleCache &&
                window.RecyclePath.Text.Split(Environment.NewLine).Length == 3 &&
                !window.RecyclePath.Text.Contains(".venv"), "mixed cache cleanup warning and scope");
            Click(window.RecycleCancel);
            window.Navigation.SelectedValue = PageId.Environments;
            Check(picker.Visibility == Visibility.Collapsed && window.GroupByProject.Visibility == Visibility.Collapsed &&
                !window.RecycleButton.IsEnabled && window.CleanupHintText.Text == Strings.EnvironmentHint,
                "environment page must reset selections and hide irrelevant filters");
            window.SelectVisible.IsChecked = true;
            Click(window.SelectVisible);
            Click(window.RecycleButton);
            Check(window.RecycleWarning.Text == Strings.RecycleEnvironment &&
                window.RecyclePath.Text.EndsWith(".venv"), "environment warning and scope");
            Click(window.RecycleCancel);
            window.Navigation.SelectedValue = PageId.AllResults;
            Check(picker.Visibility == Visibility.Collapsed && list.Items.Count == 4, "other pages stay flat");
        }
        finally { window.Close(); }
    }
}
