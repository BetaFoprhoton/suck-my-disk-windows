using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace SuckMyDisk.Windows;

public sealed record SpaceSnapshot(DateOnly Day, string RootPath, long UsedBytes, long FreeBytes,
    long CapacityBytes, IReadOnlyDictionary<string, long> Categories);

public static class SpaceTimeline
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static string HistoryPath()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length == 0) throw new IOException("无法定位时间线数据目录。");
        return Path.Combine(local, "SuckMyDisk.Windows", "space-timeline.json");
    }

    private static string VolumeKey(string path) =>
        (path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path).Replace('/', '\\').ToUpperInvariant();

    public static IReadOnlyList<SpaceSnapshot> Read(string rootPath) => Access(VolumeKey(rootPath), null);

    public static IReadOnlyList<SpaceSnapshot> Record(ScanResult scan, long freeBytes, long capacityBytes)
    {
        if (scan.WasCancelled) return Read(scan.RootPath);
        var root = VolumeKey(scan.RootPath);
        var snapshot = new SpaceSnapshot(DateOnly.FromDateTime(DateTime.Now), root, scan.Bytes,
            freeBytes, capacityBytes, Classify(scan));
        if (!IsValid(snapshot)) throw new IOException("卷空间数据无效，未保存时间线。");
        return Access(root, snapshot);
    }

    private static SpaceSnapshot[] Access(string rootPath, SpaceSnapshot? update)
    {
        // Windows can deny replacement while a reader holds the destination open.
        using var gate = new Mutex("SuckMyDisk.Windows.SpaceTimeline",
            new NamedWaitHandleOptions { CurrentSessionOnly = false });
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("时间线正忙，请稍后重试。");
        }
        catch (AbandonedMutexException) { /* Ownership transferred. Validate the file as usual. */ }
        try
        {
            var path = HistoryPath();
            var snapshots = Load(path);
            if (update is not null)
            {
                snapshots.RemoveAll(s => s.Day == update.Day && VolumeKey(s.RootPath) == rootPath);
                snapshots.Add(update);
                Save(path, snapshots);
            }
            return snapshots.Where(s => VolumeKey(s.RootPath) == rootPath).OrderBy(s => s.Day).ToArray();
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
            if (item.Bytes < 0) throw new IOException("发现项大小无效，未保存时间线。");
            var bytes = Math.Min(remaining, item.Bytes);
            var key = item.Kind.ToString();
            categories[key] = categories.GetValueOrDefault(key) + bytes;
            remaining -= bytes;
        }
        categories["Other"] = remaining;
        return categories;
    }

    private static bool IsValid(SpaceSnapshot s) =>
        s is not null && s.Day != default && !string.IsNullOrEmpty(s.RootPath) &&
        VolumeKey(s.RootPath) is [var drive, ':', '\\'] && char.IsAsciiLetter(drive) &&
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
                var seen = new HashSet<(DateOnly, string)>();
                if (snapshots is null || snapshots.Any(s => !IsValid(s) || !seen.Add((s.Day, VolumeKey(s.RootPath)))))
                    throw new JsonException("时间线记录无效或重复。");
                return snapshots;
            }
            catch (JsonException ex) { throw new IOException("空间时间线格式无效，已保留原文件。", ex); }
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
