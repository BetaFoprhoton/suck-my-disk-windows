using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace SuckMyDisk.Windows;

public static class SpaceTimeline
{
    private static string HistoryPath()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length == 0) throw new IOException(Strings.TimelineFolderMissing);
        return Path.Combine(local, "SuckMyDisk.Windows", "space-timeline.json");
    }

    private static TimelineStore Store => new(HistoryPath(), VolumeInfo.Current);

    public static IReadOnlyList<SpaceSnapshot> Read(string rootPath) => Store.Read(rootPath);
    internal static TimelineHistory ReadHistory(string rootPath) => Store.ReadHistory(rootPath);

    internal static void Record(ScanResult scan)
    {
        if (scan.WasCancelled) return;
        var drive = new DriveInfo(scan.RootPath);
        Record(scan, drive.AvailableFreeSpace, drive.TotalSize);
    }

    public static IReadOnlyList<SpaceSnapshot> Record(ScanResult scan, long freeBytes, long capacityBytes) =>
        Store.Record(scan, freeBytes, capacityBytes);
}

internal sealed record TimelineHistory(IReadOnlyList<SpaceSnapshot> Days, int UnassignedDays);

internal sealed class TimelineStore(string path, Func<string, VolumeIdentity> identify)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static string NormalizeRoot(string path) =>
        (path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path).Replace('/', '\\').ToUpperInvariant();

    public IReadOnlyList<SpaceSnapshot> Read(string rootPath) => ReadHistory(rootPath).Days;
    public TimelineHistory ReadHistory(string rootPath) => Access(NormalizeRoot(rootPath), null);

    public IReadOnlyList<SpaceSnapshot> Record(ScanResult scan, long freeBytes, long capacityBytes)
    {
        if (scan.WasCancelled) return Read(scan.RootPath);
        var root = NormalizeRoot(scan.RootPath);
        if (scan.Volume is null) throw new IOException(Strings.SnapshotDriveUnknown);
        var snapshot = new SpaceSnapshot(DateOnly.FromDateTime(DateTime.Now), root, scan.Bytes,
            freeBytes, capacityBytes, Classify(scan)) { Volume = scan.Volume };
        if (!IsValid(snapshot)) throw new IOException(Strings.SnapshotSpaceInvalid);
        return Access(root, snapshot).Days;
    }

    private TimelineHistory Access(string rootPath, SpaceSnapshot? update)
    {
        // Windows can deny replacement while a reader holds the destination open.
        using var gate = new Mutex("SuckMyDisk.Windows.SpaceTimeline",
            new NamedWaitHandleOptions { CurrentSessionOnly = false });
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException(Strings.TimelineBusy);
        }
        catch (AbandonedMutexException) { /* Ownership transferred. Validate the file as usual. */ }
        try
        {
            var volume = identify(rootPath);
            if (update is not null && update.Volume != volume)
                throw new IOException(Strings.SnapshotDriveChanged);
            var snapshots = Load(path);
            if (update is not null)
            {
                snapshots.RemoveAll(s => s.Day == update.Day && s.Volume == volume);
                snapshots.Add(update);
                Save(path, snapshots);
            }
            var days = snapshots.Where(s => s.Volume == volume).OrderBy(s => s.Day).ToArray();
            var unassigned = snapshots.Count(s => s.Volume is null && NormalizeRoot(s.RootPath) == rootPath);
            return new(days, unassigned);
        }
        finally { gate.ReleaseMutex(); }
    }

    private static Dictionary<string, long> Classify(ScanResult scan)
    {
        var categories = new Dictionary<string, long>();
        var remaining = scan.Bytes;
        foreach (var item in scan.Findings)
        {
            // Folder totals already include their large files. Frame groups are disjoint.
            if (item.IncludedInFolder) continue;
            if (item.Bytes < 0) throw new IOException(Strings.SnapshotSizeInvalid);
            var bytes = Math.Min(remaining, item.Bytes);
            var key = item.Kind.ToString();
            categories[key] = categories.GetValueOrDefault(key) + bytes;
            remaining -= bytes;
        }
        categories["Other"] = remaining;
        return categories;
    }

    private static bool IsValid(SpaceSnapshot s) =>
        s is not null && (s.Volume is null || s.Volume.Guid != Guid.Empty) && s.Day != default && !string.IsNullOrEmpty(s.RootPath) &&
        NormalizeRoot(s.RootPath) is [var drive, ':', '\\'] && char.IsAsciiLetter(drive) &&
        s.FreeBytes >= 0 && s.FreeBytes <= s.CapacityBytes && s.Categories is not null &&
        s.Categories.All(c => !string.IsNullOrWhiteSpace(c.Key) && c.Value >= 0) &&
        s.Categories.Values.Sum(value => (decimal)value) == s.UsedBytes;

    // A missing file or directory at open time is a normal first run.
    private static List<SpaceSnapshot> Load(string path)
    {
        FileStream file;
        try { file = File.OpenRead(path); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }

        using (file)
        {
            try
            {
                var snapshots = JsonSerializer.Deserialize<List<SpaceSnapshot>>(file, JsonOptions);
                var seen = new HashSet<(DateOnly, VolumeIdentity?, string?)>();
                if (snapshots is null || snapshots.Any(s => !IsValid(s) ||
                    !seen.Add((s.Day, s.Volume, s.Volume is null ? NormalizeRoot(s.RootPath) : null))))
                    throw new JsonException(Strings.TimelineRecordInvalid);
                return snapshots;
            }
            catch (JsonException ex) { throw new IOException(Strings.TimelineFormatInvalid, ex); }
        }
    }

    private static void Save(string path, List<SpaceSnapshot> snapshots)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                JsonSerializer.Serialize(file, snapshots, JsonOptions);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
