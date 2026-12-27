using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;
using System.ComponentModel;

namespace SuckMyDisk.Windows;

public enum FindingKind { ProjectOutput, DeveloperCache, ModelData, FrameSequence, LargeFile }

public sealed record DiskFinding(string Name, string Path, FindingKind Kind, long Bytes,
    DateTime LastWriteTime, long FileCount, bool IsDirectory, string Note)
{
    // A large file can also be part of a folder aggregate.
    public bool IncludedInFolder { get; init; }
    public string KindLabel => Kind switch
    {
        FindingKind.ProjectOutput => "项目输出 / 依赖",
        FindingKind.DeveloperCache => "开发缓存",
        FindingKind.ModelData => "模型数据",
        FindingKind.FrameSequence => "疑似帧序列",
        _ => "大文件"
    };
    public string SizeLabel => DiskScanner.FormatBytes(Bytes);
    public string ModifiedLabel => LastWriteTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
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
    public IReadOnlyList<DiskBrowseEntry> BrowseEntries { get; init; } = [];
}

public static partial class DiskScanner
{
    private const long LargeFileThreshold = 512L * 1024 * 1024;
    private static readonly HashSet<string> ExcludedFolders = new(StringComparer.OrdinalIgnoreCase)
        { "$Recycle.Bin", "System Volume Information", ".git", ".hg", ".svn" };
    private static readonly HashSet<string> ProjectMarkerDependentFolders = new(StringComparer.OrdinalIgnoreCase)
        { "target", "obj", "bin", "dist", "build", "coverage" };

    private sealed class Aggregate(FindingKind kind, string note)
    {
        public FindingKind Kind => kind;
        public long Bytes { get; private set; }
        public long Count { get; private set; }
        public DateTime Latest { get; private set; }
        public void Add(long length, DateTime modified)
        {
            Bytes = AddSaturating(Bytes, length);
            Count = AddSaturating(Count, 1);
            if (modified > Latest) Latest = modified;
        }
        public DiskFinding Finding(string name, string path) => new(name, path, kind, Bytes, Latest, Count, true, note);
    }

    // Bound the map independently of findings. Reserve space per level so that a deep
    // subtree encountered first cannot consume the budget for the next click at the root.
    private sealed class BrowseFolder(string path, FindingKind? kind, BrowseFolder? parent, int depth)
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
                    entries.Add(new($"其他文件（{_otherCount:N0} 个）", path, _otherBytes, kind, false) { IsGroup = true });
                if (_otherLargeCount > 0)
                    entries.Add(new($"其他大文件（{_otherLargeCount:N0} 个）", path, _otherLargeBytes, FindingKind.LargeFile, false) { IsGroup = true });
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

    public static Task<ScanResult> ScanAsync(string rootPath, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken) => Task.Run(() => Scan(rootPath, progress, cancellationToken, allowVolumeRoot: false));

    public static Task<ScanResult> ScanVolumeAsync(string volumeRoot, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken) => Task.Run(() => Scan(volumeRoot, progress, cancellationToken, allowVolumeRoot: true));

    private static ScanResult Scan(string rootPath, IProgress<ScanProgress>? progress, CancellationToken token, bool allowVolumeRoot)
    {
        if (token.IsCancellationRequested)
            return new(rootPath, Array.Empty<DiskFinding>(), 0, 0, 0, 0, true, TimeSpan.Zero);
        if (!Path.IsPathFullyQualified(rootPath)) throw new IOException("请输入完整的本地路径，例如 D:\\Projects。");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var driveRoot = Path.GetPathRoot(root) ?? throw new IOException("无法识别所选磁盘。");
        var isVolumeRoot = root.Equals(Path.TrimEndingDirectorySeparator(driveRoot), StringComparison.OrdinalIgnoreCase);
        if (allowVolumeRoot && !isVolumeRoot)
            throw new IOException("全盘扫描只接受磁盘根目录。");
        if (!allowVolumeRoot && isVolumeRoot)
            throw new IOException("不能扫描整个磁盘根目录；请选择一个具体文件夹。");
        var driveInfoRoot = driveRoot.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase)
            ? driveRoot[4..]
            : driveRoot;
        if (driveInfoRoot.Length != 3 || driveInfoRoot[1] != ':' ||
            new DriveInfo(driveInfoRoot).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("仅支持固定或可移动盘符下的具体文件夹；网络共享不受支持。");

        var rootInfo = new DirectoryInfo(root);
        FileSnapshot rootSnapshot = default;
        try
        {
            // Check ancestors from the volume root down; each component is checked before
            // it is used to resolve the next component in the supplied path.
            var ancestors = new Stack<DirectoryInfo>();
            for (DirectoryInfo? ancestor = rootInfo; ancestor is not null; ancestor = ancestor.Parent)
                ancestors.Push(ancestor);

            while (ancestors.TryPop(out var ancestor))
            {
                if (token.IsCancellationRequested)
                    return new(root, Array.Empty<DiskFinding>(), 0, 0, 0, 0, true, TimeSpan.Zero);
                var snapshot = WindowsFileSystem.Inspect(ancestor.FullName);
                if (!snapshot.IsDirectory || snapshot.IsReparsePoint || snapshot.IsOffline)
                    throw new IOException("扫描路径经过重解析点或离线目录。请选择不经过链接的实际目标位置。");
                if (ancestor.FullName.Equals(rootInfo.FullName, StringComparison.OrdinalIgnoreCase))
                    rootSnapshot = snapshot;
            }
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            throw new IOException($"无法安全验证所选文件夹：{ex.Message}", ex);
        }

        var canonicalRoot = WindowsFileSystem.NormalizeFinalPath(rootSnapshot.FinalPath);
        if (token.IsCancellationRequested)
            return new(root, Array.Empty<DiskFinding>(), 0, 0, 0, 0, true, TimeSpan.Zero);
        var protectedRoots = ResolveProtectedRoots();
        if (token.IsCancellationRequested)
            return new(root, Array.Empty<DiskFinding>(), 0, 0, 0, 0, true, TimeSpan.Zero);
        if (IsProtected(canonicalRoot, protectedRoots))
            throw new IOException("此目录解析到 Windows、共享应用数据、回收站或版本控制元数据，不能扫描。");

        var timer = Stopwatch.StartNew();
        var findings = new List<DiskFinding>();
        var folders = new Dictionary<string, Aggregate>(StringComparer.OrdinalIgnoreCase);
        var nugetPackages = ConfiguredCache("NUGET_PACKAGES");
        var nugetHttpCache = ConfiguredCache("NUGET_HTTP_CACHE_PATH");
        var pending = new Stack<(string Path, FileIdentity Identity, Aggregate? Owner, BrowseFolder? Parent)>();
        // Recognize an explicitly selected cache or project-output directory, but
        // don't inspect siblings outside the scope to infer a project marker.
        var rootOwner = Classify(rootInfo, false, explicitlySelected: true);
        var map = new BrowseFolder(root, rootOwner?.Kind, null, 0);
        pending.Push((root, rootSnapshot.Identity, rootOwner, null));
        long files = 0, bytes = 0, directories = 0, skipped = 0, lastUpdate = 0;

        while (pending.TryPop(out var work))
        {
            if (token.IsCancellationRequested) break;
            var (directoryPath, expectedIdentity, owner, parent) = work;
            // An uncached descendant contributes bytes to the closest retained node,
            // but must never add files to it or invalidate its children on failure.
            var browse = parent is null ? map : parent.Enter(directoryPath, owner?.Kind);
            var totals = browse ?? parent!;
            long directBytes = 0;
            directories++;
            var frames = new Dictionary<(string Prefix, string Extension, int Digits), Aggregate>();
            var childDirectories = new List<(string Path, FileIdentity Identity)>();
            var hasProjectMarker = false;
            try
            {
                if (token.IsCancellationRequested) break;
                using var openedDirectory = WindowsFileSystem.OpenDirectory(directoryPath,
                    finalPath => WindowsFileSystem.IsWithin(finalPath, canonicalRoot) && !IsProtected(finalPath, protectedRoots));
                var directorySnapshot = openedDirectory.Snapshot;
                if (directorySnapshot.IsReparsePoint || directorySnapshot.IsOffline ||
                    directorySnapshot.Identity != expectedIdentity)
                {
                    throw new IOException("目录身份或可用状态已发生变化，请重新选择后扫描。");
                }

                // Enumerate file metadata from the validated directory handle. A path replacement cannot
                // redirect enumeration or make the scan open a different file for metadata.
                foreach (var entry in WindowsFileSystem.EnumerateDirectoryEntries(openedDirectory.Handle, token))
                {
                    if (token.IsCancellationRequested) break;
                    ReportProgress(directoryPath);
                    var entryName = entry.Name;
                    try
                    {
                        if (entry.IsReparsePoint || entry.IsOffline)
                        {
                            skipped++;
                            continue;
                        }

                        long fileLength;
                        DateTime fileLastWriteTimeUtc;
                        if (entry.IsDirectory)
                        {
                            // Reopen directories to validate their final path and identity before traversal.
                            var entryPath = Path.Combine(directoryPath, entryName);
                            var snapshot = WindowsFileSystem.Inspect(entryPath,
                                finalPath => WindowsFileSystem.IsWithin(finalPath, canonicalRoot) && !IsProtected(finalPath, protectedRoots));
                            if (snapshot.IsReparsePoint || snapshot.IsOffline)
                            {
                                skipped++;
                                continue;
                            }
                            if (snapshot.IsDirectory)
                            {
                                if (owner is null && !hasProjectMarker && ProjectMarkerDependentFolders.Contains(entryName))
                                    childDirectories.Add((entryPath, snapshot.Identity));
                                else
                                    pending.Push((entryPath, snapshot.Identity,
                                        owner ?? Classify(new DirectoryInfo(entryPath), hasProjectMarker), totals));
                                continue;
                            }

                            // If a directory changed into a file after enumeration, use the opened file snapshot.
                            fileLength = snapshot.Length;
                            fileLastWriteTimeUtc = snapshot.LastWriteTimeUtc;
                        }
                        else
                        {
                            // The parent-handle enumeration already returned the file size and modification time.
                            fileLength = entry.Length;
                            fileLastWriteTimeUtc = entry.LastWriteTimeUtc;
                        }

                        if (!hasProjectMarker && owner is null && IsProjectMarkerName(entryName)) hasProjectMarker = true;
                        files = AddSaturating(files, 1);
                        bytes = AddSaturating(bytes, fileLength);
                        if (owner is not null) owner.Add(fileLength, fileLastWriteTimeUtc);
                        directBytes = AddSaturating(directBytes, fileLength);
                        browse?.AddFile(entryName, fileLength);
                        if (fileLength >= LargeFileThreshold)
                            findings.Add(new(entryName, Path.Combine(directoryPath, entryName), FindingKind.LargeFile, fileLength,
                                fileLastWriteTimeUtc, 1, false,
                                "单个文件达到 512 MiB。文件大不代表可以删除；大小和时间也不是文件身份。")
                                { IncludedInFolder = owner is not null });
                        else if (owner is null)
                        {
                            var match = NumberedFrame().Match(entryName);
                            if (match.Success)
                            {
                                var key = (match.Groups[1].Value, match.Groups[3].Value.ToLowerInvariant(), match.Groups[2].Length);
                                if (!frames.TryGetValue(key, out var group))
                                    frames[key] = group = new(FindingKind.FrameSequence,
                                        "按同目录下同前缀、同位数编号及同扩展名的图片分组。请在目录内检查具体帧；整目录不等于帧序列。");
                                group.Add(fileLength, fileLastWriteTimeUtc);
                            }
                        }
                    }
                    catch (Exception ex) when (IsFileSystemError(ex)) { skipped++; }
                }
            }
            // Root failures must reach the caller. A skipped root would look like a
            // successful empty volume and could replace a valid daily snapshot.
            catch (Exception ex) when (parent is not null && IsFileSystemError(ex))
            {
                browse?.DiscardChildren();
                skipped++;
            }

            totals.AddBytes(directBytes);
            ReportProgress(directoryPath);
            foreach (var child in childDirectories)
            {
                if (token.IsCancellationRequested) break;
                pending.Push((child.Path, child.Identity, Classify(new DirectoryInfo(child.Path), hasProjectMarker), totals));
            }

            foreach (var (key, group) in frames)
                if (group.Count >= 12)
                    findings.Add(group.Finding(key.Prefix + new string('#', key.Digits) + key.Extension, directoryPath));
        }

        foreach (var (path, folder) in folders)
            if (folder.Count > 0)
                findings.Add(folder.Finding(Path.GetFileName(path), path));

        progress?.Report(new(files, bytes, directories, skipped, root));
        var browseEntries = map.Entries(token) ?? [];
        if (!token.IsCancellationRequested) findings.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return new ScanResult(root, findings, files, bytes,
            directories, skipped, token.IsCancellationRequested, timer.Elapsed) { BrowseEntries = browseEntries };

        void ReportProgress(string path)
        {
            if (progress is null || timer.ElapsedMilliseconds - lastUpdate < 200) return;
            lastUpdate = timer.ElapsedMilliseconds;
            progress.Report(new(files, bytes, directories, skipped, path));
        }

        Aggregate? Classify(DirectoryInfo directory, bool parentHasProjectMarker, bool explicitlySelected = false)
        {
            var name = directory.Name.ToLowerInvariant();
            var parent = directory.Parent?.Name.ToLowerInvariant();
            if ((name == "models" && parent is ".ollama" or ".lmstudio") ||
                (name == "hub" && parent == "huggingface"))
                return Register(FindingKind.ModelData, "命中 Ollama、LM Studio 或 Hugging Face 的常见模型目录；可能包含需要重新下载的权重。");
            if (directory.FullName.Equals(nugetPackages, StringComparison.OrdinalIgnoreCase) ||
                directory.FullName.Equals(nugetHttpCache, StringComparison.OrdinalIgnoreCase))
                return Register(FindingKind.DeveloperCache, "此目录与当前用户的 NuGet 缓存环境变量匹配。请确认是否仍有项目依赖这些包。");
            if ((parent, name) is (".gradle", "caches") or (".nuget", "packages") or (".cargo", "registry") or
                ("nuget", "v3-cache") or
                ("npm-cache", "_cacache") or ("pip", "cache") || name is "npm-cache" or ".pnpm-store")
                return Register(FindingKind.DeveloperCache, "命中常见开发工具缓存路径；处理前请退出相关工具并核对内容。");
            if (explicitlySelected && ProjectMarkerDependentFolders.Contains(name))
                return Register(FindingKind.ProjectOutput, "已直接选择常见项目产物或依赖目录；规则不能证明内容可重建，请先核对其所属项目。");
            if (name is "node_modules" or "__pycache__" or ".venv" or ".next" or ".nuxt" or ".pytest_cache" ||
                ProjectMarkerDependentFolders.Contains(name) && parentHasProjectMarker)
                return Register(FindingKind.ProjectOutput, "命中常见项目产物或依赖目录名。规则不能证明内容可重建，也不检查 Git 跟踪状态。");
            return null;

            Aggregate Register(FindingKind kind, string note) => folders[directory.FullName] = new(kind, note);
        }
    }

    // Compare against directories already inside the scan. Do not open configured paths.
    private static string? ConfiguredCache(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        return path is not null && Path.IsPathFullyQualified(path)
            ? Path.TrimEndingDirectorySeparator(path.Replace('/', Path.DirectorySeparatorChar)) : null;
    }

    private static bool IsProjectMarkerName(string name) =>
        name is "package.json" or "Cargo.toml" or "pyproject.toml" or "go.mod" or "CMakeLists.txt" or
            "pom.xml" or "build.gradle" or "build.gradle.kts" or "Makefile" or "Directory.Build.props" ||
        name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);

    private static string[] ResolveProtectedRoots()
    {
        var configured = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        }.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);

        var roots = new List<string>();
        foreach (var path in configured)
        {
            try
            {
                var snapshot = WindowsFileSystem.Inspect(path);
                if (snapshot.IsDirectory && !snapshot.IsReparsePoint && !snapshot.IsOffline)
                    roots.Add(WindowsFileSystem.NormalizeFinalPath(snapshot.FinalPath));
                else
                    throw new IOException("A protected Windows directory could not be verified.");
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                throw new IOException($"无法验证受保护目录，已停止扫描：{path}", ex);
            }
        }
        return roots.ToArray();
    }

    private static bool IsProtected(string finalPath, IReadOnlyList<string> protectedRoots)
    {
        var normalized = WindowsFileSystem.NormalizeFinalPath(finalPath);
        foreach (var part in normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            if (ExcludedFolders.Contains(part)) return true;
        return protectedRoots.Any(root => WindowsFileSystem.IsWithin(normalized, root));
    }

    private static long AddSaturating(long value, long amount) =>
        amount > 0 && value > long.MaxValue - amount ? long.MaxValue : value + amount;

    internal static bool IsFileSystemError(Exception exception) =>
        exception is UnauthorizedAccessException or IOException or SecurityException or ArgumentException or Win32Exception;

    [GeneratedRegex(@"^(.*?)([0-9]{3,8})(\.(?:png|exr|tiff?|dpx|jpe?g))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedFrame();

    public static string FormatBytes(long value)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double size = Math.Max(0, value);
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return unit == 0 ? $"{size:0} B" : $"{size:0.0} {units[unit]}";
    }
}
