using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SuckMyDisk.Windows;

public partial class SettingsPanel : UserControl
{
    private static readonly string[] Languages = ["", "en", "zh-Hans"];
    internal event Action<AppSettings?>? CloseRequested;

    public SettingsPanel()
    {
        InitializeComponent();
        LanguagePicker.ItemsSource = new[] { Strings.LanguageSystem, Strings.LanguageEnglish, Strings.LanguageChinese };
        ViewPicker.ItemsSource = new[] { Strings.TileMode, Strings.ListMode };
    }

    internal void Edit(AppSettings settings)
    {
        SaveError.Visibility = Visibility.Collapsed;
        LanguagePicker.SelectedIndex = Array.IndexOf(Languages, settings.Language);
        ViewPicker.SelectedIndex = settings.ListView ? 1 : 0;
        OpenMap.IsChecked = settings.OpenMap;
        SaveHistory.IsChecked = settings.SaveHistory;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // An open ComboBox handles Escape before it bubbles up to the panel.
        if (e.Handled || e.Key != Key.Escape) return;
        e.Handled = true;
        CloseRequested?.Invoke(null);
    }

    private void Defaults_Click(object sender, RoutedEventArgs e) => Edit(new());
    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(null);
    private void Backdrop_Click(object sender, MouseButtonEventArgs e) => CloseRequested?.Invoke(null);

    private void Save_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(new AppSettings
    {
        Language = Languages[LanguagePicker.SelectedIndex],
        ListView = ViewPicker.SelectedIndex == 1,
        OpenMap = OpenMap.IsChecked == true,
        SaveHistory = SaveHistory.IsChecked == true
    });
}
