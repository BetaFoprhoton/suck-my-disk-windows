using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SuckMyDisk.Windows;

internal static partial class Program
{
    [STAThread]
    private static int Main()
    {
        Action[] cases = [ScanAndRescan, MapBudget, HardLinks, SparseFile, SmallSparseFile, CompressedFile, UnknownAllocation, Classification, SidebarCategories, ProjectGrouping, CancellationAndScope,
            SkipReasons, VolumeIdentification, History, DuplicateHistory, Results, Treemap, TranslationCoverage, RegionalFormatting, SettingsPersistence, RecycleChecks, WindowIntegration];
        var failures = 0;
        foreach (var test in cases)
        {
            var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"sample-{Guid.NewGuid():N}"));
            _root = dir.FullName;
            try
            {
                test();
                Console.WriteLine($"PASS {test.Method.Name}");
            }
            catch (Exception e)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {test.Method.Name} {e}");
            }
            finally { dir.Delete(recursive: true); }
        }
        Console.WriteLine($"{cases.Length - failures}/{cases.Length} passed");
        return failures == 0 ? 0 : 1;
    }

    private static string _root = "";
    private static string Local(string name) => Path.Combine(_root, name);

    private static string Create(string name, int bytes)
    {
        var path = Local(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (IOException) { return; }
        throw new Exception("Expected an IOException");
    }

    private static ScanResult Scan(int? workers = null, RescanCache? cache = null) =>
        DiskScanner.Scan(_root, null, default, false, cache, workers);

    private static void ScanAndRescan()
    {
        for (int i = 0; i < 70; i++) Create($"d{i}/data", 100);
        Create(".git/hidden", 50);
        var first = Scan(1);
        var parallel = Scan(4);
        Check(first.Files == 70 && first.Bytes == 7000 && first.SkipDetails.Protected == 1 &&
            first.Skipped == first.SkipDetails.Total, $"invalid totals {first}");
        Check(parallel.Bytes == first.Bytes && parallel.BrowseEntries.Sum(e => e.Bytes) == first.Bytes &&
            parallel.Allocation == first.Allocation && parallel.Directories == first.Directories, "parallel totals");
        Create("d0/data", 101);
        File.Delete(Local("d1/data"));
        Create("d2/extra", 23);
        Directory.Move(Local("d3"), Local("moved"));
        Create("d3/replacement", 1);
        var next = DiskScanner.ScanAsync(first.RootPath, false, null, default, first.Cache).GetAwaiter().GetResult();
        Check(next.Bytes == 6925 && next.Files == 71 && next.SkipDetails.Protected == 1, $"stale results {next}");
        Check(next.ReusedDirectories == 69, $"matched {next.ReusedDirectories} directories");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);

    private static void MapBudget()
    {
        var root = new BrowseFolder(_root, null, null, 0);
        long total = 0;
        for (int i = 1; i <= 4096; i++)
        {
            root.AddFile(i.ToString(), i);
            total += i;
        }
        var child = root.Enter(Local("deep"), null)!;
        for (int i = 0; i < 2100; i++) child.AddFile(i.ToString(), 1);
        child.AddBytes(2100);
        var map = root.Entries(default)!;
        Check(map.Count(e => e.IsGroup) == 1 && map.Sum(e => e.Bytes) == total + 2100,
            "map overflow dropped bytes");
        Check(map.Single(e => e.IsDirectory).Children is null, "incomplete child directory cached");
    }

    private static void HardLinks()
    {
        var original = Create("sub/data", 9200);
        var before = Scan();
        if (!CreateHardLink(Local("alias"), original, IntPtr.Zero)) throw new Win32Exception();
        var after = Scan();
        Check(after.Bytes == 18400 && after.Allocation.DuplicateLinks == 1 &&
            after.Allocation.UnknownFiles == 0 && after.Allocation.Bytes >= 9200 &&
            after.Allocation.Bytes == before.Allocation.Bytes, $"hard link accounting {after}");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint control, IntPtr input, int inputSize,
        IntPtr output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSize(string name, out uint high);

    private static long OnDisk(string path)
    {
        var low = GetCompressedFileSize(path, out var high);
        if (low == uint.MaxValue && Marshal.GetLastWin32Error() != 0) throw new Win32Exception();
        return ((long)high << 32) | low;
    }

    private static void CompressedFile()
    {
        var path = Local("compressed");
        using (var file = File.Create(path))
        {
            const uint compress = 0x9C040;
            var input = Marshal.AllocHGlobal(2);
            try
            {
                Marshal.WriteInt16(input, 1);
                if (!DeviceIoControl(file.SafeFileHandle, compress, input, 2, IntPtr.Zero, 0, out _, IntPtr.Zero))
                    throw new Win32Exception();
            }
            finally { Marshal.FreeHGlobal(input); }
            file.Write(Enumerable.Repeat((byte)42, 256 * 1024).ToArray());
            file.Flush(true);
        }
        var expected = OnDisk(path);
        var s = Scan();
        Check(expected > 0 && expected < s.Bytes && s.Allocation.Bytes == expected && s.Allocation.UnknownFiles == 0,
            $"compressed expected {expected}, got {s.Allocation}");
    }

    private static void SparseFile() => CheckSparse(65536);
    private static void SmallSparseFile() => CheckSparse(1);

    private static void CheckSparse(int written)
    {
        using (var file = File.Create(Create("node_modules/large", 0)))
        {
            const uint markSparse = 0x900C4;
            if (!DeviceIoControl(file.SafeFileHandle, markSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception();
            file.SetLength(DiskScanner.LargeFileThreshold);
            file.Write(Enumerable.Repeat((byte)123, written).ToArray());
            file.Flush(true);
        }
        var s = Scan();
        var expected = OnDisk(Local("node_modules/large"));
        Check(s.Bytes == DiskScanner.LargeFileThreshold && s.Allocation.UnknownFiles == 0 &&
            (written == 1 || expected > 0) && expected < s.Bytes && s.Allocation.Bytes == expected, $"sparse expected {expected}, got {s.Allocation}");
        Check(!RecycleService.CanOffer(s, s.Findings.Single(f => f.Kind == FindingKind.LargeFile)), "large file cleanup");
        Check(s.Findings.Single(f => f.Kind == FindingKind.LargeFile).IncludedInFolder &&
            s.Findings.Single(f => f.Kind == FindingKind.ProjectOutput).Bytes == s.Bytes, "overlap");
    }

    private static void UnknownAllocation()
    {
        var count = new AllocationCounter(1, _ => false);
        count.Add(_root, new("missing", FileAttributes.SparseFile, 500, 0, 900, 1, true));
        count.Add(_root, new("unknown-id", FileAttributes.Normal, 50, 0, 300, 0, true));
        count.Add(_root, new("normal", FileAttributes.Normal, 2500, 0, 4096, 5, true));
        count.Add(_root, new("another", FileAttributes.Normal, 2500, 0, 4096, ((UInt128)1 << 64) + 5, true));
        Check(count.Summary == new AllocationSummary(8192, 0, 2), "unknown, 128-bit file IDs");
    }

    private static void Classification()
    {
        Create("project/bin/app", 42);
        Create("project/z.csproj", 5);
        Create("plain/bin/other", 17);
        Create(".ollama/models/data", 31);
        Create(".nuget/packages/x", 11);
        for (int n = 1; n <= 12; n++) Create($"frame{n:D4}.png", 2);
        var findings = Scan().Findings;
        Check(findings.Count == 4 && findings.Single(f => f.Kind == FindingKind.ProjectOutput).Bytes == 42 &&
            findings.Single(f => f.Kind == FindingKind.DeveloperCache).Bytes == 11 &&
            findings.Single(f => f.Kind == FindingKind.ModelData).Bytes == 31 &&
            findings.Single(f => f.Kind == FindingKind.FrameSequence).Bytes == 24, "classification");
    }

    private sealed class StopOnProgress(CancellationTokenSource cancellation) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value)
        {
            if (value.Files > 0) cancellation.Cancel();
        }
    }

    private static void CancellationAndScope()
    {
        var cancelled = DiskScanner.ScanAsync(_root, null, new(true)).GetAwaiter().GetResult();
        Check(cancelled.WasCancelled && cancelled.Files == 0, "cancelled");
        Create("sub/data", 128);
        using var stop = new CancellationTokenSource();
        var partial = DiskScanner.Scan(_root, new StopOnProgress(stop), stop.Token, false);
        Check(partial.WasCancelled && partial.Bytes == 128 && partial.BrowseEntries.Sum(e => e.Bytes) == partial.Bytes,
            "late cancellation lost partial totals");
        Reject(() => DiskScanner.Scan(Path.GetPathRoot(_root)!, null, default, false));
        Reject(() => DiskScanner.Scan(_root, null, default, true));
        Directory.CreateDirectory(Local(".git"));
        Reject(() => DiskScanner.Scan(Local(".git"), null, default, false));
        Reject(() => DiskScanner.Scan(Local("missing"), null, default, false));
    }

    private static void SkipReasons()
    {
        var checks = new DirectoryChecks(default, _ => true, 1, null);
        checks.Record(new Win32Exception(5));
        checks.Record(new UnauthorizedAccessException());
        checks.Record(new ProtectedPathException());
        checks.Record(new IOException());
        Check(checks.Skips is { Total: 4, AccessDenied: 2, Protected: 1, ReadError: 1 }, "skip counters");
    }

    private static void VolumeIdentification()
    {
        var drive = Path.GetPathRoot(_root)!;
        var identity = VolumeInfo.Current(drive);
        Check(identity.Guid != Guid.Empty && identity.SerialNumber == WindowsFileSystem.Inspect(_root).Identity.VolumeSerialNumber,
            "volume GUID or serial");
    }

    private static void DuplicateHistory()
    {
        var path = Local("history.json");
        var volume = new VolumeIdentity(Guid.NewGuid(), 1);
        var store = new TimelineStore(path, _ => volume);
        var day = new SpaceSnapshot(new(2026, 1, 1), @"C:\", 5, 5, 10, new Dictionary<string, long> { ["Other"] = 5 })
            { Volume = volume };
        var json = System.Text.Json.JsonSerializer.Serialize(new[] { day, day with { RootPath = @"D:\" } });
        File.WriteAllText(path, json);
        Reject(() => store.Read(@"D:\"));
        Check(File.ReadAllText(path) == json, "duplicate volume/day was overwritten");
    }

    private static void History()
    {
        var path = Local("history.json");
        var a = new VolumeIdentity(Guid.NewGuid(), 1);
        var b = new VolumeIdentity(Guid.NewGuid(), 2);
        var current = a;
        var store = new TimelineStore(path, _ => current);
        File.WriteAllText(path, """[{"Day":"2020-01-01","RootPath":"D:\\","UsedBytes":1,"FreeBytes":3,"CapacityBytes":4,"Categories":{"Other":1}}]""");
        var scan = new ScanResult(@"D:\", [], 1, 9, 1, 0, false, default) { Volume = a };
        Check(store.ReadHistory(scan.RootPath) is { Days.Count: 0, UnassignedDays: 1 }, "legacy history attributed to current drive");
        Reject(() => store.Record(scan with { Volume = null }, 10, 20));
        Reject(() => store.Record(scan, 21, 20));
        store.Record(scan, 10, 20);
        store.Record(scan with { RootPath = @"E:\", Bytes = 11 }, 9, 20);
        Check(store.Read(@"E:\").Single().UsedBytes == 11, "drive letter changed");
        current = b;
        Check(store.Read(@"D:\").Count == 0, "drive letter reused");
        Reject(() => store.Record(scan, 10, 20));
        store.Record(scan with { Volume = b }, 10, 20);
        var saved = File.ReadAllText(path);
        Check(saved.Contains("2020-01-01"), "legacy history lost");
        store.Record(scan with { Volume = b, WasCancelled = true }, 8, 20);
        Check(saved == File.ReadAllText(path), "cancel overwrote history");
        current = a;
        Check(store.Read(@"D:\").Single().UsedBytes == 11, "wrong volume replaced");
        File.WriteAllText(path, "broken");
        Reject(() => store.Record(scan, 9, 20));
        Check(File.ReadAllText(path) == "broken", "corrupt file overwritten");
    }
}
