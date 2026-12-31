using System.Windows;

namespace SuckMyDisk.Windows;

internal sealed class TreemapLayout
{
    internal readonly record struct Tile(DiskBrowseEntry Entry, Rect Bounds);
    private readonly DiskBrowseEntry[] _items;
    private readonly decimal[] _prefix;
    private readonly List<Tile> _tiles = [];
    private Size _size = Size.Empty;
    public bool HasEntries => _items.Length > 0;

    public TreemapLayout(IReadOnlyList<DiskBrowseEntry> entries)
    {
        _items = entries.Where(e => e.Bytes > 0).ToArray();
        _prefix = new decimal[_items.Length + 1];
        for (var i = 0; i < _items.Length; i++) _prefix[i + 1] = _prefix[i] + _items[i].Bytes;
    }

    public IReadOnlyList<Tile> Arrange(Size size)
    {
        if (_size == size) return _tiles;
        _size = size;
        _tiles.Clear();
        if (HasEntries) Draw(0, _items.Length, new Rect(size));
        return _tiles;

        void Draw(int start, int end, Rect area)
        {
            if (area.Width < 2 || area.Height < 2) return;
            if (end - start == 1)
            {
                _tiles.Add(new(_items[start], area));
                return;
            }

            // Split near half the bytes. Each side receives its share of the area.
            var bytes = _prefix[end] - _prefix[start];
            var middle = _prefix[start] + bytes / 2;
            var split = Array.BinarySearch(_prefix, start + 1, end - start - 1, middle);
            if (split < 0)
            {
                var next = ~split;
                split = Math.Clamp(next, start + 1, end - 1);
                if (next == split && split > start + 1 && middle - _prefix[split - 1] < _prefix[split] - middle) split--;
            }
            var ratio = (double)((_prefix[split] - _prefix[start]) / bytes);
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
}
