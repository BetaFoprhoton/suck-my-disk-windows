using System.IO;
using static SuckMyDisk.Windows.DiskScanner;

namespace SuckMyDisk.Windows;

// Bound the map independently of findings. Reserve space per level so that a deep
// subtree encountered first cannot consume the budget for the next click at the root.
internal sealed class BrowseFolder(string path, FindingKind? kind, BrowseFolder? parent, int depth)
{
    private const int MaxChildren = 2048;
    private static readonly int[] LevelLimits = [0, 4_000_000, 2_000_000, 1_000_000];
    private readonly int[] _budget = parent?._budget ?? (int[])LevelLimits.Clone();
    private int _reserved;
    private List<BrowseFolder>? _folders;
    private List<DiskBrowseEntry>? _files;
    private bool _cached = depth < LevelLimits.Length;
    private long _bytes;

    // Only the scan root must always have a map. Keep its largest files by name
    // until export, so discarded files never allocate full paths or browse entries.
    private PriorityQueue<string, long>? _rootFiles;
    private readonly int _fileLimit = depth == 0 ? Math.Min(MaxChildren, 2_000_000 / (path.Length + 256)) : 0;
    private long _otherCount, _otherBytes;
    private long _otherLargeCount, _otherLargeBytes;

    public void AddBytes(long bytes)
    {
        for (BrowseFolder? node = this; node is not null; node = node.Parent)
            node._bytes = AddSaturating(node._bytes, bytes);
    }

    private BrowseFolder? Parent => parent;

    public void DiscardChildren()
    {
        if (!_cached) return;
        _budget[depth] += _reserved;
        _cached = false;
        _files = null;
        _folders = null;
    }

    private bool Reserve(int pathLength)
    {
        if (!_cached) return false;
        if (depth == 0) return true;
        // Charge both the path length and a fixed allowance for small entries.
        var cost = pathLength + 128;
        if ((_files?.Count ?? 0) + (_folders?.Count ?? 0) >= MaxChildren || _budget[depth] < cost)
        {
            DiscardChildren();
            return false;
        }
        _budget[depth] -= cost;
        _reserved += cost;
        return true;
    }

    public BrowseFolder? Enter(string childPath, FindingKind? childKind)
    {
        if (!Reserve(childPath.Length)) return null;
        var child = new BrowseFolder(childPath, childKind, this, depth + 1);
        (_folders ??= []).Add(child);
        return child;
    }

    public void AddFile(string name, long length)
    {
        if (!_cached) return;
        if (depth == 0)
        {
            _rootFiles ??= new();
            if (_rootFiles.Count < _fileLimit)
            {
                _rootFiles.Enqueue(name, length);
                return;
            }
            _rootFiles.TryPeek(out _, out var smallest);
            if (length > smallest)
            {
                _rootFiles.DequeueEnqueue(name, length);
                length = smallest;
            }
            if (kind is null && length >= LargeFileThreshold)
            {
                _otherLargeCount++;
                _otherLargeBytes = AddSaturating(_otherLargeBytes, length);
            }
            else
            {
                _otherCount++;
                _otherBytes = AddSaturating(_otherBytes, length);
            }
        }
        else if (Reserve(path.Length + 1 + name.Length))
            (_files ??= []).Add(FileEntry(name, length));
    }

    private DiskBrowseEntry FileEntry(string name, long length) => new(name, Path.Combine(path, name), length,
        kind ?? (length >= LargeFileThreshold ? FindingKind.LargeFile : null), false);

    public IReadOnlyList<DiskBrowseEntry>? Entries(CancellationToken token)
    {
        // On cancellation export just the unsorted root, preserving partial totals.
        if (!_cached || (depth != 0 && token.IsCancellationRequested)) return null;
        if (_files is null && _folders is null && _rootFiles is null) return [];
        var entries = _files ?? [];
        if (_rootFiles is not null)
        {
            foreach (var (name, length) in _rootFiles.UnorderedItems)
                entries.Add(FileEntry(name, length));
            if (_otherCount > 0)
                entries.Add(new(string.Format(Strings.OtherFilesGroup, _otherCount), path, _otherBytes, kind, false) { IsGroup = true });
            if (_otherLargeCount > 0)
                entries.Add(new(string.Format(Strings.OtherLargeFilesGroup, _otherLargeCount), path, _otherLargeBytes, FindingKind.LargeFile, false) { IsGroup = true });
        }
        if (_folders is not null)
            foreach (var folder in _folders)
            {
                if (depth != 0 && token.IsCancellationRequested) return null;
                entries.Add(folder.ToEntry(token));
            }
        if (!token.IsCancellationRequested) entries.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return entries;
    }

    private DiskBrowseEntry ToEntry(CancellationToken token) =>
        new(Path.GetFileName(path), path, _bytes, kind, true) { Children = Entries(token) };
}
