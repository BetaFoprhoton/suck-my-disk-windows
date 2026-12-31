using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using SuckMyDisk.Windows;

internal static partial class Program
{
    private static void SettingsPersistence()
    {
        var path = Local("preferences/settings.json");
        var store = new SettingsStore(path);
        var defaults = store.Load();
        Check(defaults == new AppSettings() && !File.Exists(path), "missing settings");
        Check(defaults.ShouldRecord(true, false) && !defaults.ShouldRecord(true, true) &&
              !defaults.ShouldRecord(false, false), "only completed full scans are saved");
        var settings = new AppSettings { Language = "zh-Hans", ListView = true, SaveHistory = false, OpenMap = false };
        Check(!settings.ShouldRecord(true, false), "history disabled");
        Check(store.TrySave(settings) && new SettingsStore(path).Load() == settings, "settings round trip");
        File.WriteAllText(path, """{"Language":"unknown","ListView":true}""");
        var fallback = store.Load();
        var system = CultureInfo.GetCultureInfo("en-US");
        Check(fallback == (defaults with { ListView = true }) && fallback.ResolveLanguage(system) == system, "unknown language");
        File.WriteAllText(path, "{");
        Check(store.Load() == defaults && store.TrySave(defaults) && store.Load() == defaults, "repair invalid settings");
        Check(!new SettingsStore(Path.Combine(path, "blocked.json")).TrySave(settings), "unwritable settings");
    }

    private static void SettingsPanelIntegration()
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void OpenMap(MainWindow main)
        {
            PumpUntil(() => main.Navigation.Items.Count > 2);
            main.Navigation.SelectedValue = PageId.DiskMap;
            Check(main.DiskView.Visibility == Visibility.Visible, "map navigation");
        }
        var path = Local("window/settings.json");
        var store = new SettingsStore(path);
        var window = new MainWindow(store);
        try
        {
            OpenMap(window);
            var panel = window.Preferences;
            Click(window.SettingsButton);
            Check(panel.Visibility == Visibility.Visible && !window.Sidebar.IsEnabled && !window.Workspace.IsEnabled,
                "settings should block background controls");
            panel.ViewPicker.SelectedIndex = 1;
            Click(panel.Cancel);
            Check(!File.Exists(path) && window.Workspace.IsEnabled && window.Sidebar.IsEnabled, "cancel changed settings");
            Click(window.SettingsButton);
            Check(panel.ViewPicker.SelectedIndex == 0 && panel.LanguagePicker.SelectedIndex == 0 &&
                  panel.OpenMap.IsChecked == true && panel.SaveHistory.IsChecked == true, "defaults");
            panel.ViewPicker.SelectedIndex = 1;
            panel.LanguagePicker.SelectedIndex = 2;
            panel.OpenMap.IsChecked = panel.SaveHistory.IsChecked = false;
            Click(panel.Save);
            Check(store.Load() == new AppSettings { Language = "zh-Hans", ListView = true, OpenMap = false, SaveHistory = false },
                "saved settings");
            Check(panel.Visibility == Visibility.Collapsed && window.DiskList.Visibility == Visibility.Visible &&
                  window.DiskTiles.Visibility == Visibility.Collapsed, "immediate map update");
            Check(window.StatusText.Text == Strings.LanguagePending && Strings.StartScan == "Start scan", "pending language");
        }
        finally { window.Close(); }

        var reopened = new MainWindow(store);
        try
        {
            Check(Equals(reopened.ScanButton.Content, "开始扫描") && CultureInfo.CurrentCulture.Name == "en-US",
                "language override must preserve regional formats");
            OpenMap(reopened);
            Check(reopened.DiskList.Visibility == Visibility.Visible, "default list view");
            Click(reopened.SettingsButton);
            var panel = reopened.Preferences;
            Check(panel.LanguagePicker.SelectedIndex == 2 && panel.SaveHistory.IsChecked == false, "reopen preferences");
            Click(panel.Defaults);
            Check(panel.LanguagePicker.SelectedIndex == 0 && panel.SaveHistory.IsChecked == true && !store.Load().SaveHistory,
                "defaults should wait for Save");
            Click(panel.Save);
            Check(store.Load() == new AppSettings() && reopened.DiskTiles.Visibility == Visibility.Visible, "restore defaults");
        }
        finally { reopened.Close(); }

        var blocked = new MainWindow(new SettingsStore(Path.Combine(path, "blocked.json")));
        try
        {
            Click(blocked.SettingsButton);
            blocked.Preferences.ViewPicker.SelectedIndex = 1;
            Click(blocked.Preferences.Save);
            Check(blocked.Preferences.SaveError.Visibility == Visibility.Visible &&
                  blocked.Preferences.Visibility == Visibility.Visible && !blocked.Workspace.IsEnabled, "failed save");
            Click(blocked.Preferences.Cancel);
            OpenMap(blocked);
            Check(blocked.DiskTiles.Visibility == Visibility.Visible, "failed save changed map view");
        }
        finally { blocked.Close(); }
    }
}
