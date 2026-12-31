using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SuckMyDisk.Windows;

internal static partial class Program
{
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
        var rows = model.Rows(FindingKind.ProjectOutput)
            .Select(row => new Row(row.Item, row.Category, RecycleService.CanOffer(scan, row.Item))).ToArray();
        Check(rows.Length == 9 && rows.Sum(row => row.Bytes) == 122, "nested outputs or extra cleanup targets");
        var results = new ResultsViewModel(rows);
        var entries = results.ProjectRows().Cast<object>().ToArray();
        Check(entries.Length == 6 && entries[0] is BytecodeGroup { Bytes: 40 } && results.FilteredBytes == 122,
            "group by project and sort by group total");
        Check(results.Groups.Length == 3 && results.Groups.Count(group => group.Name == "app") == 2,
            "same name must not merge projects");
        var unknown = results.Groups.Single(group => group.Members[0].Item.ProjectRoot is null);
        unknown.IsChecked = true;
        Check(unknown.Members.Count(row => row.IsChecked) == 1 && unknown.Bytes == 26, "skipped folders in group");
        results.Search("alpha", ProjectType.PythonBytecode);
        Check(!unknown.Members.Any(row => row.IsChecked), "hidden selection");
        results.ToggleSort();
        var sorted = results.ProjectRows().Cast<BytecodeGroup>().ToArray();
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
            window.Navigation.SelectedIndex = 4;
            var list = window.FindingsList;
            Check(list.Items.Count == 2 && list.Items[0] is BytecodeGroup, "collapsed by default");
            var picker = window.ProjectTypePicker;
            picker.SelectedItem = picker.Items.Cast<ProjectFilter>().Single(filter => filter.Type == ProjectType.PythonBytecode);
            Check(window.ListHeadline.Text == DiskScanner.FormatBytes(30) && list.Items.Count == 1, "type totals");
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
            Check(list.Items[0] is BytecodeGroup { IsChecked: null }, "partial group selection");
            picker.SelectedIndex = 2;
            Check(!window.RecycleButton.IsEnabled && list.Items[0] is Row { Name: ".venv" }, "type switch clears hidden checks");
            window.Navigation.SelectedIndex = 1;
            Check(picker.Visibility == Visibility.Collapsed && list.Items.Count == 3, "other pages stay flat");
        }
        finally { window.Close(); }
    }
}
