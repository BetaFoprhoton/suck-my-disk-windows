using System.ComponentModel;
using System.IO;
using System.Security;

namespace SuckMyDisk.Windows;

// Reuse only the expected identity, never sizes, permissions or an open handle.
// Every directory still passes OpenDirectory and the scope guard on this scan.
internal sealed class RescanCache(FileIdentity root)
{
    private readonly Dictionary<string, FileIdentity> _verified = new(StringComparer.Ordinal);
    private int _remaining = 2_000_000;

    public void Remember(string path, FileIdentity id)
    {
        var cost = path.Length + 64;
        if (cost > _remaining) return;
        _remaining -= cost;
        _verified[path] = id;
    }

    public bool Matches(FileIdentity currentRoot, string path, UInt128 id) =>
        currentRoot == root && id != 0 && _verified.TryGetValue(path, out var expected) &&
        expected.VolumeSerialNumber == root.VolumeSerialNumber && expected.Id == id;
}

internal sealed class ProtectedPathException : IOException;

internal sealed class DirectoryChecks(FileIdentity root, Func<string, bool> guard, int workers, RescanCache? previous)
{
    internal readonly record struct Child(string Path, UInt128 Id, bool Extended);
    internal readonly record struct Verified(string Path, FileIdentity Identity);
    private readonly ParallelOptions _options = new() { MaxDegreeOfParallelism = workers };
    public RescanCache Cache { get; } = new(root);
    public int Reused { get; private set; }
    public SkipSummary Skips { get; } = new();

    public void Record(Exception error)
    {
        if (error is ProtectedPathException) Skips.Protected++;
        else if (error is UnauthorizedAccessException or SecurityException or Win32Exception { NativeErrorCode: 5 })
            Skips.AccessDenied++;
        else Skips.ReadError++;
    }

    // Only metadata reads run concurrently. Merge in enumeration order so
    // classification, memory budgets, progress and counters have one owner.
    public IEnumerable<Verified> Verify(List<Child> children, CancellationToken token)
    {
        if (children.Count == 0) yield break;
        const int batch = 64;
        var results = new (FileIdentity? Id, Exception? Error, bool Reused)[Math.Min(batch, children.Count)];
        for (int start = 0; start < children.Count && !token.IsCancellationRequested; start += batch)
        {
            var count = Math.Min(batch, children.Count - start);
            if (workers > 1 && count >= 4) Parallel.For(0, count, _options, Inspect);
            else for (var i = 0; i < count; i++) Inspect(i);

            for (var i = 0; i < count && !token.IsCancellationRequested; i++)
            {
                var (id, error, reused) = results[i];
                if (error is not null) Record(error);
                else if (id is null) Skips.LinkOrOffline++;
                else
                {
                    if (reused) Reused++;
                    yield return new(children[start + i].Path, id.Value);
                }
            }

            void Inspect(int index)
            {
                if (token.IsCancellationRequested) return;
                var child = children[start + index];
                try
                {
                    if (child.Extended && previous?.Matches(root, child.Path, child.Id) == true)
                    {
                        results[index] = (new FileIdentity(root.VolumeSerialNumber, (ulong)child.Id,
                            (ulong)(child.Id >> 64)), null, true);
                        return;
                    }
                    var file = WindowsFileSystem.Inspect(child.Path, guard);
                    if (file.IsReparsePoint || file.IsOffline) results[index] = default;
                    else if (!file.IsDirectory || file.Identity.VolumeSerialNumber != root.VolumeSerialNumber ||
                        (child.Extended && child.Id != 0 && file.Identity.Id != child.Id))
                        results[index] = (null, new IOException(Strings.FolderIdentityChanged), false);
                    else results[index] = (file.Identity, null, false);
                }
                catch (Exception ex) when (DiskScanner.IsFileSystemError(ex))
                {
                    results[index] = (null, ex, false);
                }
            }
        }
    }
}
