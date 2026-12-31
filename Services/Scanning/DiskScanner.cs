using System.Diagnostics;
using System.IO;
using System.Security;
using System.ComponentModel;

namespace SuckMyDisk.Windows;

public static class DiskScanner
{
    internal const long LargeFileThreshold = 512L * 1024 * 1024;
    private static readonly HashSet<string> ExcludedFolders = new(StringComparer.OrdinalIgnoreCase)
        { "$Recycle.Bin", "System Volume Information", ".git", ".hg", ".svn" };

    public static Task<ScanResult> ScanAsync(string rootPath, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken) => ScanAsync(rootPath, false, progress, cancellationToken, null);

    public static Task<ScanResult> ScanVolumeAsync(string volumeRoot, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken) => ScanAsync(volumeRoot, true, progress, cancellationToken, null);

    internal static Task<ScanResult> ScanAsync(string root, bool wholeVolume,
        IProgress<ScanProgress>? progress, CancellationToken token, RescanCache? previous) =>
        Task.Run(() => Scan(root, progress, token, wholeVolume, previous));

    internal static ScanResult Scan(string rootPath, IProgress<ScanProgress>? progress, CancellationToken token,
        bool allowVolumeRoot, RescanCache? previous = null, int? workers = null)
    {
        if (token.IsCancellationRequested)
            return new(rootPath, Array.Empty<DiskFinding>(), 0, 0, 0, 0, true, TimeSpan.Zero);
        if (!Path.IsPathFullyQualified(rootPath)) throw new IOException(Strings.FullPathRequired);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var driveRoot = Path.GetPathRoot(root) ?? throw new IOException(Strings.DriveNotRecognized);
        var isVolumeRoot = root.Equals(Path.TrimEndingDirectorySeparator(driveRoot), StringComparison.OrdinalIgnoreCase);
        if (allowVolumeRoot && !isVolumeRoot)
            throw new IOException(Strings.DriveRootRequired);
        if (!allowVolumeRoot && isVolumeRoot)
            throw new IOException(Strings.FolderRequired);
        var driveInfoRoot = driveRoot.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase)
            ? driveRoot[4..]
            : driveRoot;
        if (driveInfoRoot.Length != 3 || driveInfoRoot[1] != ':')
            throw new IOException(Strings.LocalDriveRequired);
        var driveType = new DriveInfo(driveInfoRoot).DriveType;
        if (driveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException(Strings.LocalDriveRequired);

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
                    throw new IOException(Strings.LinkedPath);
                if (ancestor.FullName.Equals(rootInfo.FullName, StringComparison.OrdinalIgnoreCase))
                    rootSnapshot = snapshot;
            }
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            throw new IOException(string.Format(Strings.VerifyFolderFailed, ex.Message), ex);
        }

        var canonicalRoot = WindowsFileSystem.NormalizeFinalPath(rootSnapshot.FinalPath);
        if (token.IsCancellationRequested)
            return new(root, Array.Empty<DiskFinding>(), 0, 0, 0, 0, true, TimeSpan.Zero);
        var protectedRoots = ResolveProtectedRoots();
        if (token.IsCancellationRequested)
            return new(root, Array.Empty<DiskFinding>(), 0, 0, 0, 0, true, TimeSpan.Zero);
        if (IsProtected(canonicalRoot, protectedRoots))
            throw new IOException(Strings.ProtectedFolder);

        var timer = Stopwatch.StartNew();
        var findings = new List<DiskFinding>();
        var classifier = new FindingClassifier();
        var volume = allowVolumeRoot ? VolumeInfo.Identify(driveInfoRoot, rootSnapshot.Identity) : null;
        var checks = new DirectoryChecks(rootSnapshot.Identity, Guard, workers ?? VolumeInfo.ScanWorkers(driveInfoRoot), previous);
        var skips = checks.Skips;
        var allocation = new AllocationCounter(rootSnapshot.Identity.VolumeSerialNumber, Guard);

        bool Guard(string path)
        {
            if (!WindowsFileSystem.IsWithin(path, canonicalRoot)) return false;
            if (IsProtected(path, protectedRoots)) throw new ProtectedPathException();
            return true;
        }

        var pending = new Stack<(string Path, FileIdentity Identity, Aggregate? Owner, BrowseFolder? Parent, string? ProjectRoot)>();
        // Recognize an explicitly selected cache or project-output directory, but
        // don't inspect siblings outside the scope to infer a project marker.
        var rootOwner = classifier.Classify(rootInfo, false, explicitlySelected: true);
        var map = new BrowseFolder(root, rootOwner?.Kind, null, 0);
        pending.Push((root, rootSnapshot.Identity, rootOwner, null, null));
        long files = 0, bytes = 0, directories = 0, lastUpdate = 0;

        while (pending.TryPop(out var work))
        {
            if (token.IsCancellationRequested) break;
            var (directoryPath, expectedIdentity, owner, parent, projectRoot) = work;
            // An uncached descendant contributes bytes to the closest retained node,
            // but must never add files to it or invalidate its children on failure.
            var browse = parent is null ? map : parent.Enter(directoryPath, owner?.Kind);
            var totals = browse ?? parent!;
            long directBytes = 0;
            var tracked = owner is { TrackContents: true } ? owner : null;
            var skippedBefore = skips.Total;
            directories++;
            var groups = new DirectoryFindings(directoryPath, owner, findings);
            var childDirectories = new List<DirectoryChecks.Child>();
            try
            {
                if (token.IsCancellationRequested) break;
                using var openedDirectory = WindowsFileSystem.OpenDirectory(directoryPath, Guard);
                var directorySnapshot = openedDirectory.Snapshot;
                if (directorySnapshot.IsReparsePoint || directorySnapshot.IsOffline ||
                    directorySnapshot.Identity != expectedIdentity)
                {
                    throw new IOException(Strings.FolderChanged);
                }

                if (tracked is not null)
                {
                    if (tracked.Stamp == default)
                        tracked.Stamp = new(directorySnapshot.Identity, directorySnapshot.LastWriteTimeUtc);
                    tracked.Contents.AddDirectory(directorySnapshot);
                }

                if (parent is not null) checks.Cache.Remember(directoryPath, directorySnapshot.Identity);

                // Read names, lengths and IDs from the verified directory handle.
                foreach (var entry in WindowsFileSystem.EnumerateDirectoryEntries(openedDirectory.Handle, token))
                {
                    if (token.IsCancellationRequested) break;
                    ReportProgress(directoryPath);
                    var entryName = entry.Name;
                    try
                    {
                        if (entry.IsReparsePoint || entry.IsOffline)
                        {
                            skips.LinkOrOffline++;
                            continue;
                        }

                        if (entry.IsDirectory)
                        {
                            childDirectories.Add(new(Path.Combine(directoryPath, entryName), entry.FileId, entry.ExtendedId));
                            continue;
                        }

                        var fileLength = entry.Length;
                        tracked?.Contents.AddFile(entry);
                        groups.Add(entryName, fileLength, entry.LastWriteTimeUtc);
                        allocation.Add(directoryPath, entry);
                        files = AddSaturating(files, 1);
                        bytes = AddSaturating(bytes, fileLength);
                        directBytes = AddSaturating(directBytes, fileLength);
                        browse?.AddFile(entryName, fileLength);
                    }
                    catch (Exception ex) when (IsFileSystemError(ex)) { checks.Record(ex); }
                }
            }
            // Root failures must reach the caller. A skipped root would look like a
            // successful empty volume and could replace a valid daily snapshot.
            catch (Exception ex) when (parent is not null && IsFileSystemError(ex))
            {
                browse?.DiscardChildren();
                checks.Record(ex);
            }

            groups.Finish();
            totals.AddBytes(directBytes);
            ReportProgress(directoryPath);
            if (groups.HasProjectMarker || groups.HasPythonMarker) projectRoot = directoryPath;
            foreach (var child in checks.Verify(childDirectories, token))
            {
                if (token.IsCancellationRequested) break;
                ReportProgress(directoryPath);
                var category = owner ?? classifier.Classify(new DirectoryInfo(child.Path), groups.HasProjectMarker,
                    projectRoot: projectRoot);
                pending.Push((child.Path, child.Identity, category, totals, projectRoot));
            }
            if (tracked is not null && skips.Total != skippedBefore) tracked.Incomplete = true;
        }

        var candidates = new HashSet<DiskFinding>(ReferenceEqualityComparer.Instance);
        foreach (var folder in classifier.FolderFindings)
        {
            findings.Add(folder);
            if (driveInfoRoot == driveRoot && driveType == DriveType.Fixed &&
                folder.Stamp.Identity.Id != 0 && !folder.Path.Equals(root, StringComparison.OrdinalIgnoreCase))
                candidates.Add(folder);
        }

        progress?.Report(new(files, bytes, directories, skips.Total, root));
        var browseEntries = map.Entries(token) ?? [];
        if (!token.IsCancellationRequested) findings.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return new ScanResult(root, findings, files, bytes,
            directories, skips.Total, token.IsCancellationRequested, timer.Elapsed)
        {
            Stamp = new(rootSnapshot.Identity, rootSnapshot.LastWriteTimeUtc, rootOwner?.Contents ?? default),
            CleanupCandidates = candidates,
            BrowseEntries = browseEntries,
            SkipDetails = skips,
            Allocation = allocation.Summary,
            Volume = volume,
            Cache = checks.Cache,
            ReusedDirectories = checks.Reused
        };

        void ReportProgress(string path)
        {
            if (progress is null || timer.ElapsedMilliseconds - lastUpdate < 200) return;
            lastUpdate = timer.ElapsedMilliseconds;
            progress.Report(new(files, bytes, directories, skips.Total, path));
        }
    }

    internal static string[] ResolveProtectedRoots()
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
                    throw new IOException(Strings.ProtectedFolderUnverified);
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                throw new IOException(string.Format(Strings.VerifyProtectedFolderFailed, path), ex);
            }
        }
        return roots.ToArray();
    }

    internal static bool IsProtected(string finalPath, IReadOnlyList<string> protectedRoots)
    {
        var normalized = WindowsFileSystem.NormalizeFinalPath(finalPath);
        var excluded = ExcludedFolders.GetAlternateLookup<ReadOnlySpan<char>>();
        var span = normalized.AsSpan();
        foreach (var range in span.Split(Path.DirectorySeparatorChar))
            if (excluded.Contains(span[range])) return true;
        foreach (var root in protectedRoots)
            if (WindowsFileSystem.IsWithin(normalized, root)) return true;
        return false;
    }

    internal static long AddSaturating(long value, long amount) =>
        amount > 0 && value > long.MaxValue - amount ? long.MaxValue : value + amount;

    internal static bool IsFileSystemError(Exception exception) =>
        exception is UnauthorizedAccessException or IOException or SecurityException or ArgumentException or Win32Exception;

    public static string FormatBytes(long value)
    {
        var (number, unit) = DisplayText.SizeParts(value);
        return string.Format(Strings.ByteSize, number, unit);
    }
}
