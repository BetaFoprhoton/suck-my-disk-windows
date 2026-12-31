using System.IO;

namespace SuckMyDisk.Windows;

internal readonly record struct ItemStamp(FileIdentity Identity, DateTime LastWriteTimeUtc, FolderSummary Contents = default);

// A rescan may enumerate in a different order. Compare metadata, without reading
// file contents or keeping a second copy of every path in the tree.
internal record struct FolderSummary
{
    public long Files { get; private set; }
    public long Folders { get; private set; }
    private long _metadata;

    public void AddDirectory(FileSnapshot folder)
    {
        Folders++;
        _metadata = unchecked(_metadata + HashCode.Combine(folder.FinalPath, folder.Identity, folder.LastWriteTimeUtc));
    }

    public void AddFile(EnumeratedEntry entry)
    {
        Files++;
        _metadata = unchecked(_metadata + HashCode.Combine(entry.Name, entry.FileId, entry.Length, entry.LastWriteFileTime));
    }
}

internal static class RecycleService
{
    public static bool CanOffer(ScanResult scan, DiskFinding item) =>
        !scan.WasCancelled && item.IsDirectory &&
        item.Kind is FindingKind.ProjectOutput or FindingKind.DeveloperCache &&
        scan.CleanupCandidates.Contains(item) && item.Stamp.Identity.Id != 0 &&
        item.Stamp.Identity.VolumeSerialNumber == scan.Stamp.Identity.VolumeSerialNumber &&
        !Path.TrimEndingDirectorySeparator(item.Path).Equals(scan.RootPath, StringComparison.OrdinalIgnoreCase) &&
        WindowsFileSystem.IsWithin(item.Path, scan.RootPath);

    public static void Validate(ScanResult scan, DiskFinding item, CancellationToken token)
    {
        VerifyPath(scan, item);
        var current = DiskScanner.Scan(item.Path, null, token, false);
        token.ThrowIfCancellationRequested();
        if (current.Skipped != 0) throw new IOException(Strings.RecycleSkipped);
        if (current.Stamp != item.Stamp || current.Bytes != item.Bytes)
            throw new IOException(Strings.RecycleChanged);
    }

    internal static void VerifyPath(ScanResult scan, DiskFinding item)
    {
        var path = item.Path;
        if (!CanOffer(scan, item) || !Path.IsPathFullyQualified(path) || Path.GetPathRoot(path) is not { Length: 3 } root ||
            new DriveInfo(root).DriveType != DriveType.Fixed || !Path.GetFullPath(path).Equals(path, StringComparison.Ordinal) ||
            path.AsSpan(3).Contains(':') || path.Split('\\').Any(part => part.EndsWith(' ') || part.EndsWith('.')))
            throw new IOException(Strings.RecycleProtected);

        var protectedRoots = DiskScanner.ResolveProtectedRoots();
        if (DiskScanner.IsProtected(@"\\?\" + path, protectedRoots) ||
            protectedRoots.Any(p => WindowsFileSystem.IsWithin(p, @"\\?\" + path)) ||
            IsSpecialFolder(path))
            throw new IOException(Strings.RecycleProtected);

        var drive = WindowsFileSystem.Inspect(root);
        if (drive.IsReparsePoint || drive.IsOffline || drive.Identity.VolumeSerialNumber != scan.Stamp.Identity.VolumeSerialNumber ||
            (root.Equals(scan.RootPath, StringComparison.OrdinalIgnoreCase) && drive.Identity != scan.Stamp.Identity))
            throw new IOException(Strings.RecycleChanged);

        var current = root;
        foreach (var part in path[3..].Split('\\'))
        {
            current = Path.Combine(current, part);
            var info = WindowsFileSystem.Inspect(current);
            if (info.IsReparsePoint || info.IsOffline ||
                !info.FinalPath.Equals(@"\\?\" + current, StringComparison.OrdinalIgnoreCase))
                throw new IOException(Strings.RecycleProtected);
            if (current.Equals(scan.RootPath, StringComparison.OrdinalIgnoreCase) &&
                info.Identity != scan.Stamp.Identity)
                throw new IOException(Strings.RecycleChanged);
            if (current != path) continue;
            if (info.Attributes.HasFlag(FileAttributes.System)) throw new IOException(Strings.RecycleProtected);
            if (info.Identity != item.Stamp.Identity || !info.IsDirectory ||
                info.LastWriteTimeUtc != item.Stamp.LastWriteTimeUtc)
                throw new IOException(Strings.RecycleChanged);
        }
    }

    private static bool IsSpecialFolder(string path)
    {
        if (WindowsFileSystem.IsWithin(AppContext.BaseDirectory, path) ||
            Environment.ProcessPath is { } exe && WindowsFileSystem.IsWithin(exe, path)) return true;
        foreach (var folder in Enum.GetValues<Environment.SpecialFolder>())
        {
            var location = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (location.Length > 0 && WindowsFileSystem.IsWithin(location, path)) return true;
        }
        return false;
    }
}
