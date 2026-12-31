using System.IO;

namespace SuckMyDisk.Windows;

// A scan is confined to one volume. File IDs identify hard links across
// different directories. The logical map deliberately retains every name.
internal sealed class AllocationCounter(ulong volume, Func<string, bool> guard)
{
    // Keep the common NTFS case compact while retaining all bits on other volumes.
    private readonly HashSet<ulong> _shortIds = [];
    private readonly HashSet<UInt128> _longIds = [];
    private long _bytes, _duplicates, _unknown;
    public AllocationSummary Summary => new(_bytes, _duplicates, _unknown);

    public void Add(string directory, EnumeratedEntry entry)
    {
        if (entry.FileId == 0)
        {
            _unknown++;
            return;
        }

        var compact = entry.FileId <= ulong.MaxValue;
        var added = compact ? _shortIds.Add((ulong)entry.FileId) : _longIds.Add(entry.FileId);
        if (!added)
        {
            _duplicates++;
            return;
        }

        long? allocation = entry.AllocationSize;
        if ((entry.Attributes & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0)
        {
            try
            {
                allocation = WindowsFileSystem.SpecialAllocation(Path.Combine(directory, entry.Name), entry, volume, guard);
            }
            catch (Exception ex) when (DiskScanner.IsFileSystemError(ex)) { allocation = null; }
        }
        if (allocation is null or < 0)
        {
            if (compact) _shortIds.Remove((ulong)entry.FileId);
            else _longIds.Remove(entry.FileId);
            _unknown++;
            return;
        }
        _bytes = DiskScanner.AddSaturating(_bytes, allocation.Value);
    }
}
