using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace SuckMyDisk.Windows;

public sealed partial class TreemapControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new MapPeer(this);

    private sealed class MapPeer(TreemapControl map) : FrameworkElementAutomationPeer(map)
    {
        public void UpdateTiles()
        {
            ResetChildrenCache();
            InvalidatePeer();
        }

        protected override string GetClassNameCore() => nameof(TreemapControl);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override List<AutomationPeer> GetChildrenCore() =>
            map._tiles.Select((t, index) => (AutomationPeer)new TilePeer(map, index, t.Entry)).ToList();
    }

    // Only instantiate virtual buttons when an accessibility client asks.
    private sealed class TilePeer(TreemapControl map, int index, DiskBrowseEntry entry) : AutomationPeer, IInvokeProvider
    {
        private bool Current => index < map._tiles.Count && ReferenceEquals(entry, map._tiles[index].Entry);

        public void Invoke()
        {
            if (!Current) throw new ElementNotAvailableException();
            if (!IsEnabledCore()) throw new ElementNotEnabledException();
            map.Dispatcher.InvokeAsync(() => { if (Current) map.Activate(index); });
        }

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke && !entry.IsGroup ? this : null;
        protected override string GetClassNameCore() => "Button";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override string GetNameCore() => entry.Name;
        protected override string GetHelpTextCore() => string.Format(Strings.TileHelp, DiskScanner.FormatBytes(entry.Bytes), entry.Path);
        protected override string GetAutomationIdCore() => $"Tile-{index}";
        protected override bool IsEnabledCore() => Current && !entry.IsGroup && map.IsEnabled;
        protected override bool IsKeyboardFocusableCore() => IsEnabledCore();
        protected override bool HasKeyboardFocusCore() => Current && map.IsKeyboardFocused && map._focus == index;
        protected override void SetFocusCore() { if (Current) map.FocusTile(index); }
        protected override bool IsOffscreenCore() => !Current || !map.IsVisible;
        protected override Rect GetBoundingRectangleCore()
        {
            if (IsOffscreenCore() || PresentationSource.FromVisual(map) is null) return Rect.Empty;
            var bounds = map._tiles[index].Bounds;
            bounds.Scale(map.ScaleX, map.ScaleY);
            return new(map.PointToScreen(bounds.TopLeft), map.PointToScreen(bounds.BottomRight));
        }
        protected override Point GetClickablePointCore()
        {
            var box = GetBoundingRectangleCore();
            return box.IsEmpty ? new(double.NaN, double.NaN) : new(box.X + box.Width / 2, box.Y + box.Height / 2);
        }
        protected override List<AutomationPeer>? GetChildrenCore() => null;
        protected override AutomationPeer? GetLabeledByCore() => null;
        protected override string GetItemStatusCore() => "";
        protected override string GetItemTypeCore() => "";
        protected override string GetAccessKeyCore() => "";
        protected override string GetAcceleratorKeyCore() => "";
        protected override AutomationOrientation GetOrientationCore() => AutomationOrientation.None;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
        protected override bool IsPasswordCore() => false;
        protected override bool IsRequiredForFormCore() => false;
    }
}
