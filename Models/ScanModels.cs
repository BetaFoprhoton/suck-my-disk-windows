namespace SuckMyDisk.Windows;

public enum FindingKind { ProjectOutput, DeveloperCache, ModelData, FrameSequence, LargeFile }

public sealed record DiskFinding(string Name, string Path, FindingKind Kind, long Bytes,
    DateTime LastWriteTime, long FileCount, bool IsDirectory, string Note)
{
    internal ItemStamp Stamp { get; init; }
    // Display context only. This folder is never a cleanup target for its children.
    internal string? ProjectRoot { get; init; }
    // A large file can also be part of a folder aggregate.
    public bool IncludedInFolder { get; init; }
    public string KindLabel => Kind switch
    {
        FindingKind.ProjectOutput => Strings.ProjectOutput,
        FindingKind.DeveloperCache => Strings.DeveloperCache,
        FindingKind.ModelData => Strings.ModelData,
        FindingKind.FrameSequence => Strings.PossibleFrames,
        _ => Strings.LargeFiles
    };
    public string SizeLabel => DiskScanner.FormatBytes(Bytes);
    public string ModifiedLabel => LastWriteTime.ToLocalTime().ToString("g");
}

public sealed record ScanProgress(long Files, long Bytes, long Directories, long Skipped, string CurrentPath);
public sealed record DiskBrowseEntry(string Name, string Path, long Bytes, FindingKind? Kind, bool IsDirectory)
{
    // A directory has either a complete cached level (possibly empty), or no cache.
    public IReadOnlyList<DiskBrowseEntry>? Children { get; init; }
    // A root overflow group points to its containing directory, never a single file.
    public bool IsGroup { get; init; }
}
public sealed record ScanResult(string RootPath, IReadOnlyList<DiskFinding> Findings,
    long Files, long Bytes, long Directories, long Skipped, bool WasCancelled, TimeSpan Elapsed)
{
    internal ItemStamp Stamp { get; init; }
    internal IReadOnlySet<DiskFinding> CleanupCandidates { get; init; } = new HashSet<DiskFinding>();
    public VolumeIdentity? Volume { get; init; }
    public AllocationSummary Allocation { get; init; }
    public SkipSummary SkipDetails { get; init; } = new();
    internal RescanCache? Cache { get; init; }
    internal int ReusedDirectories { get; init; }
    public IReadOnlyList<DiskBrowseEntry> BrowseEntries { get; init; } = [];
}

public sealed record VolumeIdentity(Guid Guid, ulong SerialNumber);
public readonly record struct AllocationSummary(long Bytes, long DuplicateLinks, long UnknownFiles);

public sealed class SkipSummary
{
    public long AccessDenied { get; internal set; }
    public long Protected { get; internal set; }
    public long LinkOrOffline { get; internal set; }
    public long ReadError { get; internal set; }
    public long Total => AccessDenied + Protected + LinkOrOffline + ReadError;
}
