using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static SuckMyDisk.Windows.DiskScanner;

namespace SuckMyDisk.Windows;

public partial class SpaceHistoryView : UserControl
{
    private sealed record Category(string Key, string Name, Brush Color);
    private readonly record struct AxisScale(int Unit, double Tick, double MaxBytes, int Divisions);
    private readonly Category[] _known =
    [
        new(nameof(FindingKind.ProjectOutput), Strings.Projects, Paint(35, 129, 246)),
        new(nameof(FindingKind.FrameSequence), Strings.Frames, Paint(245, 52, 98)),
        new(nameof(FindingKind.DeveloperCache), Strings.DeveloperCache, Paint(243, 138, 23)),
        new(nameof(FindingKind.ModelData), Strings.Models, Paint(186, 55, 215)),
        new(nameof(FindingKind.LargeFile), Strings.LargeFiles, Paint(161, 108, 66)),
        new("Other", Strings.Other, Paint(32, 187, 202))
    ];

    private static readonly Brush Green = Paint(15, 177, 73);
    private static readonly Brush Increase = Paint(182, 81, 0);
    private static readonly Brush Decrease = Paint(0, 125, 63);
    private SpaceSnapshot[] _days = [];
    private Category[] _categories = [];
    private AxisScale _usageAxis, _freeAxis;
    private int _selected, _first, _end, _pageSize;

    public SpaceHistoryView()
    {
        InitializeComponent();
        ShowState(Strings.NoHistory, Strings.NoHistoryMessage);
    }

    public void ShowState(string title, string message)
    {
        _days = [];
        _categories = [];
        _selected = -1;
        _first = _end = _pageSize = 0;
        _usageAxis = _freeAxis = default;
        History.Visibility = Visibility.Collapsed;
        DateJump.IsDropDownOpen = false;
        DateJump.ItemsSource = null;
        Details.ItemsSource = Legend.ItemsSource = null;
        RangeLabel.Text = ChartHint.Text = DetailsTitle.Text = Comparison.Text = string.Empty;
        FreeSize.Text = FreeChange.Text = TotalSize.Text = TotalChange.Text = string.Empty;
        ClearPlots();
        StateTitle.Text = title;
        StateMessage.Text = message;
        EmptyState.Visibility = Visibility.Visible;
    }

    public void ShowHistory(IReadOnlyList<SpaceSnapshot> snapshots)
    {
        if (snapshots.Count == 0)
        {
            ShowState(Strings.NoHistory, Strings.NoHistoryMessage);
            return;
        }

        _days = snapshots.OrderBy(s => s.Day).ToArray();
        _selected = _days.Length - 1;
        var keys = new HashSet<string>();
        long maxUsed = 0, maxFree = 0;
        foreach (var day in _days)
        {
            keys.UnionWith(day.Categories.Keys);
            maxUsed = Math.Max(maxUsed, day.UsedBytes);
            maxFree = Math.Max(maxFree, day.FreeBytes);
        }
        _usageAxis = GetAxisScale(maxUsed, 4);
        _freeAxis = GetAxisScale(maxFree, 3);

        var extra = keys.Except(_known.Select(c => c.Key)).Order();
        _categories = _known.Where(c => keys.Contains(c.Key))
            .Concat(extra.Select(key => new Category(key, key, Brushes.SlateGray))).ToArray();
        DateJump.ItemsSource = _days.Select(day => day.Day.ToString("d")).ToArray();
        Legend.ItemsSource = _categories;
        History.ScrollToTop();
        ChartHint.Text = _days.Length == 1
            ? Strings.SingleScanHint
            : Strings.HistoryHint;
        EmptyState.Visibility = Visibility.Collapsed;
        History.Visibility = Visibility.Visible;
        ShowPage();
    }

    private void View_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.HeightChanged) return;
        UsagePlot.Height = Math.Clamp(e.NewSize.Height * .31, 146, 265);
        FreePlot.Height = Math.Clamp(e.NewSize.Height * .20, 108, 172);
    }

    private void UsagePlot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_days.Length > 0) ShowPage();
    }

    private void ClearPlots()
    {
        UsageDays.Children.Clear();
        FreeDays.Children.Clear();
        Bars.Children.Clear();
        Trend.Children.Clear();
    }

    private void ShowPage()
    {
        // Anchor pages at the newest sample. Only visible days need controls and geometry.
        _pageSize = Math.Max(1, (int)((UsagePlot.ActualWidth - UsageDays.Margin.Right) / 80));
        _end = _days.Length - (_days.Length - 1 - _selected) / _pageSize * _pageSize;
        _first = Math.Max(0, _end - _pageSize);
        Navigation.Visibility = _days.Length > _pageSize ? Visibility.Visible : Visibility.Collapsed;
        RangeLabel.Text = string.Format(Strings.DayRange, _first + 1, _end, _days.Length);
        Earlier.IsEnabled = _first > 0;
        Later.IsEnabled = _end < _days.Length;
        ClearPlots();
        for (var i = _first; i < _end; i++)
        {
            var day = _days[i];
            var amounts = _categories.Where(c => day.Categories.GetValueOrDefault(c.Key) > 0)
                .Select(c => string.Format(Strings.LabelWithSize, c.Name, FormatBytes(day.Categories[c.Key])));
            AddDay(UsageDays, i, string.Format(Strings.LogicalSize, FormatBytes(day.UsedBytes)), string.Join("\n", amounts));
            AddDay(FreeDays, i, string.Format(Strings.FreeSize, FormatBytes(day.FreeBytes)), string.Format(Strings.VolumeCapacity, FormatBytes(day.CapacityBytes)));
        }
        ShowSelection();
    }

    private void AddDay(UniformGrid grid, int index, string value, string summary)
    {
        var date = _days[index].Day;
        var button = new Button
        {
            Tag = index, Content = date.ToString("d"), FontSize = 11, Padding = new Thickness(0, 0, 0, 2),
            VerticalContentAlignment = VerticalAlignment.Bottom,
            ToolTip = string.Format(Strings.DayTip, date, value, summary).TrimEnd()
        };
        System.Windows.Automation.AutomationProperties.SetName(button, string.Format(Strings.DaySummary, date, value));
        button.Click += Day_Click;
        grid.Children.Add(button);
    }

    private void Earlier_Click(object sender, RoutedEventArgs e) => SelectDay(_first - 1);
    private void Later_Click(object sender, RoutedEventArgs e) => SelectDay(_end + _pageSize - 1);
    private void Latest_Click(object sender, RoutedEventArgs e) => SelectDay(_days.Length - 1);
    private void Day_Click(object sender, RoutedEventArgs e) => SelectDay((int)((Button)sender).Tag);

    private void DateJump_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DateJump.SelectedIndex >= 0) SelectDay(DateJump.SelectedIndex);
    }

    private void Days_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        var index = e.Key switch
        {
            Key.Left => _selected - 1,
            Key.Right => _selected + 1,
            Key.Home => 0,
            Key.End => _days.Length - 1,
            _ => -1
        };
        if (index < 0 || index >= _days.Length) return;
        SelectDay(index);
        ((UniformGrid)sender).Children[_selected - _first].Focus();
        e.Handled = true;
    }

    private void SelectDay(int index)
    {
        if (index < 0 || index >= _days.Length || index == _selected) return;
        _selected = index;
        if (index < _first || index >= _end) ShowPage();
        else ShowSelection();
    }

    private void ShowSelection()
    {
        DateJump.SelectedIndex = _selected;
        Latest.IsEnabled = _selected != _days.Length - 1;
        foreach (var grid in new[] { UsageDays, FreeDays })
        {
            foreach (Button button in grid.Children)
            {
                bool selected = (int)button.Tag == _selected;
                button.Foreground = (Brush)FindResource(selected ? "Blue" : "Secondary");
                button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
                button.IsTabStop = selected;
            }
        }
        DrawCharts();
        var day = _days[_selected];
        var prior = _selected > 0 ? _days[_selected - 1] : null;
        DetailsTitle.Text = string.Format(Strings.DayDetails, day.Day);
        Comparison.Text = prior is null
            ? Strings.FirstScanHint
            : string.Format(Strings.PreviousScan, prior.Day);
        FreeSize.Text = string.Format(Strings.DayFreeSpace, day.Day, FormatBytes(day.FreeBytes));
        TotalSize.Text = string.Format(Strings.LogicalSize, FormatBytes(day.UsedBytes));
        var freeDiff = day.FreeBytes - prior?.FreeBytes;
        var totalDiff = day.UsedBytes - prior?.UsedBytes;
        FreeChange.Text = Signed(freeDiff);
        FreeChange.Foreground = DeltaBrush(-freeDiff);
        TotalChange.Text = Signed(totalDiff);
        TotalChange.Foreground = DeltaBrush(totalDiff);
        Details.ItemsSource = _categories.Select(category =>
        {
            var size = day.Categories.GetValueOrDefault(category.Key);
            var diff = size - prior?.Categories.GetValueOrDefault(category.Key);
            return new { Category = category, Size = FormatBytes(size), Change = Signed(diff),
                ChangeColor = DeltaBrush(diff), Magnitude = Math.Abs(diff ?? 0) };
        }).OrderByDescending(row => row.Magnitude).ToArray();
    }

    private static string Signed(long? diff) => diff switch
    {
        null => Strings.NoValue,
        0 => Strings.NoChange,
        > 0 => string.Format(Strings.SizeIncrease, FormatBytes(diff.Value)),
        _ => string.Format(Strings.SizeDecrease, FormatBytes(-diff.Value))
    };

    private Brush DeltaBrush(long? diff) => diff switch
    {
        > 0 => Increase, < 0 => Decrease, _ => (Brush)FindResource("Secondary")
    };

    private void DrawCharts()
    {
        Bars.Children.Clear();
        Trend.Children.Clear();
        var width = UsagePlot.ActualWidth - UsageDays.Margin.Right;
        if (width <= 0) return;
        var count = _end - _first;
        var step = width / count;
        var barWidth = Math.Min(72, step * .70);
        var barScale = DrawAxis(Bars, width, UsagePlot.Height, _usageAxis, count);
        var freeScale = DrawAxis(Trend, width, FreePlot.Height, _freeAxis, count);
        var line = new Polyline { Stroke = Green, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        Trend.Children.Add(line);
        for (var i = _first; i < _end; i++)
        {
            var x = step * (i - _first + .5);
            var day = _days[i];
            var y = UsagePlot.Height - LabelSpace;
            foreach (var category in _categories)
            {
                var h = day.Categories.GetValueOrDefault(category.Key) * barScale;
                if (h <= 0) continue;
                y -= h;
                Add(Bars, new Rectangle { Width = barWidth, Height = h, Fill = category.Color,
                    Opacity = i == _selected ? 1 : .50 }, x - barWidth / 2, y);
            }
            var freeY = FreePlot.Height - LabelSpace - day.FreeBytes * freeScale;
            line.Points.Add(new Point(x, freeY));
            var radius = i == _selected ? 5 : 4;
            Add(Trend, new Ellipse { Width = radius * 2, Height = radius * 2, Stroke = Green,
                StrokeThickness = 2, Fill = i == _selected ? Green : Brushes.White }, x - radius, freeY - radius);
        }
    }

    private const double LabelSpace = 23;

    private static AxisScale GetAxisScale(long max, int divisions)
    {
        var unit = 0;
        double peak = max;
        while (peak >= 1024 && unit < DisplayText.Units.Length - 1) { peak /= 1024; unit++; }
        var desired = Math.Max(peak / divisions, unit == 0 ? 1 : .1);
        var order = Math.Pow(10, Math.Floor(Math.Log10(desired)));
        var tick = new[] { 1, 2, 2.5, 5, 10 }.First(t => t * order >= desired) * order;
        return new AxisScale(unit, tick, divisions * tick * Math.Pow(1024, unit), divisions);
    }

    private double DrawAxis(Canvas canvas, double width, double height, AxisScale axis, int days)
    {
        const double top = 20;
        var bottom = height - LabelSpace;
        var rule = (Brush)FindResource("Line");
        var text = (Brush)FindResource("Secondary");
        Add(canvas, new TextBlock { Text = DisplayText.Units[axis.Unit], FontSize = 11, Foreground = text }, width + 6, 0);
        for (int j = 0; j <= axis.Divisions; j++)
        {
            var y = bottom - j * (bottom - top) / axis.Divisions;
            canvas.Children.Add(new Line { X2 = width, Y1 = y, Y2 = y, Stroke = rule });
            Add(canvas, new TextBlock { Text = (j * axis.Tick).ToString("0.##"), FontSize = 11, Foreground = text }, width + 6, y - 8);
        }
        for (int j = 0; j <= days; j++)
        {
            var x = j * width / days;
            canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = top, Y2 = bottom,
                Stroke = rule, StrokeDashArray = new DoubleCollection { 3, 3 } });
        }
        return (bottom - top) / axis.MaxBytes;
    }

    private static void Add(Canvas canvas, UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        canvas.Children.Add(element);
    }

    private static Brush Paint(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
