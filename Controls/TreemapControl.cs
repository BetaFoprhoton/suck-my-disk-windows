using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SuckMyDisk.Windows;

public sealed partial class TreemapControl : FrameworkElement
{
    private TreemapLayout _layout = new([]);
    private IReadOnlyList<TreemapLayout.Tile> _tiles = [];
    private DrawingGroup? _content;
    private Size _drawnSize;
    private readonly DispatcherTimer _resize = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private int _hover = -1, _focus = -1;
    private static readonly Pen Outline = new(Brushes.White, 1);
    private static readonly Brush Tint = new SolidColorBrush(Color.FromArgb(16, 30, 66, 121));
    public bool HasEntries => _layout.HasEntries;
    public event Action<DiskBrowseEntry>? Activated;

    public TreemapControl()
    {
        _resize.Tick += (_, _) => InvalidateDrawing();
    }

    public void SetEntries(IReadOnlyList<DiskBrowseEntry> entries)
    {
        _layout = new(entries);
        _tiles = [];
        _focus = -1;
        Hover(-1);
        Focusable = false;
        (UIElementAutomationPeer.FromElement(this) as MapPeer)?.UpdateTiles();
        InvalidateDrawing();
    }

    private void InvalidateDrawing()
    {
        _resize.Stop();
        _content = null;
        InvalidateVisual();
    }

    // Stretch the existing drawing during rapid resize, then recompute exact
    // boundaries at most once per interval. Hit testing uses the same transform.
    private double ScaleX => _drawnSize.Width > 0 ? ActualWidth / _drawnSize.Width : 1;
    private double ScaleY => _drawnSize.Height > 0 ? ActualHeight / _drawnSize.Height : 1;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateDrawing();
    }

    // WPF coalesces invalidations into a render pass. Mouse and focus changes
    // reuse the same drawing, with no Button or TextBlock per visible tile.
    protected override void OnRender(DrawingContext dc)
    {
        if (!HasEntries || ActualWidth <= 0 || ActualHeight <= 0) return;
        if (_content is null)
        {
            var focused = _focus >= 0 ? _tiles[_focus].Entry : null;
            _drawnSize = RenderSize;
            _tiles = _layout.Arrange(_drawnSize);
            _focus = -1;
            Hover(-1);
            var group = new DrawingGroup();
            var nameFace = new Typeface(TextBlock.GetFontFamily(this), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var sizeFace = new Typeface(TextBlock.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ink = (Brush)FindResource("Ink");
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            using (var g = group.Open())
            {
                for (var i = 0; i < _tiles.Count; i++)
                {
                    var (item, box) = _tiles[i];
                    if (ReferenceEquals(focused, item)) _focus = i;
                    var inner = Rect.Inflate(box, -0.5, -0.5);
                    g.DrawRoundedRectangle(MapBrush(item), Outline, inner, 5, 5);
                    if (box.Width < 50 || box.Height < 29) continue;
                    Label(item.Name, nameFace, TextBlock.GetFontSize(this), 8);
                    if (box.Width >= 61 && box.Height >= 48)
                        Label(DiskScanner.FormatBytes(item.Bytes), sizeFace, 11, 30);

                    void Label(string text, Typeface face, double fontSize, int top)
                    {
                        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            face, fontSize, ink, dpi)
                        {
                            MaxTextWidth = box.Width - 20, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
                        };
                        g.DrawText(formatted, new Point(box.X + 10, box.Y + top));
                    }
                }
            }
            if (group.CanFreeze) group.Freeze();
            _content = group;
            Focusable = _tiles.Any(t => !t.Entry.IsGroup);
            if (IsKeyboardFocused && _focus == -1) _focus = Next(-1, 1);
            (UIElementAutomationPeer.FromElement(this) as MapPeer)?.UpdateTiles();
        }
        var scaled = _drawnSize != RenderSize;
        if (scaled)
        {
            if (!_resize.IsEnabled) _resize.Start();
            dc.PushTransform(new ScaleTransform(ScaleX, ScaleY));
        }
        dc.DrawDrawing(_content);
        if (_hover >= 0) dc.DrawRoundedRectangle(Tint, null, _tiles[_hover].Bounds, 5, 5);
        if (IsKeyboardFocused && _focus >= 0)
            dc.DrawRoundedRectangle(null, new Pen((Brush)FindResource("Ink"), 2),
                Rect.Inflate(_tiles[_focus].Bounds, -1, -1), 5, 5);
        if (scaled) dc.Pop();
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

    private int Hit(Point point)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return -1;
        point = new Point(point.X / ScaleX, point.Y / ScaleY);
        if (_hover >= 0 && _tiles[_hover].Bounds.Contains(point)) return _hover;
        for (int i = 0; i < _tiles.Count; i++)
            if (_tiles[i].Bounds.Contains(point)) return i;
        return -1;
    }

    private void Hover(int index)
    {
        if (_hover == index) return;
        _hover = index;
        var entry = index < 0 ? null : _tiles[index].Entry;
        Cursor = entry is { IsGroup: false } ? Cursors.Hand : Cursors.Arrow;
        ToolTip = entry is null ? null : string.Format(Strings.TileTip, entry.Name, DiskScanner.FormatBytes(entry.Bytes), entry.Path);
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e) => Hover(Hit(e.GetPosition(this)));
    protected override void OnMouseLeave(MouseEventArgs e) => Hover(-1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var index = Hit(e.GetPosition(this));
        if (!FocusTile(index)) return;
        e.Handled = true;
        if (e.ClickCount == 2) Activate(index);
    }

    private void Activate(int index)
    {
        if (IsEnabled && index >= 0 && !_tiles[index].Entry.IsGroup) Activated?.Invoke(_tiles[index].Entry);
    }

    private int Next(int index, int direction)
    {
        for (int i = index + direction; i >= 0 && i < _tiles.Count; i += direction)
            if (!_tiles[i].Entry.IsGroup) return i;
        return -1;
    }

    private bool FocusTile(int index)
    {
        if (index < 0 || _tiles[index].Entry.IsGroup) return false;
        _focus = index;
        Focus();
        InvalidateVisual();
        return true;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (_focus < 0) _focus = Next(-1, 1);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            Activate(_focus);
        }
        else if (e.Key == Key.Tab)
            e.Handled = FocusTile(Next(_focus, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1));
        else base.OnKeyDown(e);
    }
}
