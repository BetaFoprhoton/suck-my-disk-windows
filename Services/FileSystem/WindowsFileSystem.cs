using System.Buffers;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SuckMyDisk.Windows;

internal readonly record struct FileIdentity(ulong VolumeSerialNumber, ulong FileIdLow, ulong FileIdHigh)
{
    public UInt128 Id => ((UInt128)FileIdHigh << 64) | FileIdLow;
}

internal readonly record struct FileSnapshot(
    string FinalPath,
    FileIdentity Identity,
    FileAttributes Attributes,
    long Length,
    DateTime LastWriteTimeUtc)
{
    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    public bool IsReparsePoint => (Attributes & FileAttributes.ReparsePoint) != 0;
    public bool IsOffline => (Attributes & FileAttributes.Offline) != 0;
}

internal readonly record struct EnumeratedEntry(
    string Name,
    FileAttributes Attributes,
    long Length,
    long LastWriteFileTime,
    long AllocationSize,
    UInt128 FileId,
    bool ExtendedId)
{
    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    public bool IsReparsePoint => (Attributes & FileAttributes.ReparsePoint) != 0;
    public bool IsOffline => (Attributes & FileAttributes.Offline) != 0;
    public DateTime LastWriteTimeUtc => DateTime.FromFileTimeUtc(LastWriteFileTime);
}

internal static class WindowsFileSystem
{
    private const uint FileListDirectory = 0x0001;
    private const uint FileReadAttributes = 0x0080;
    private const uint ShareRead = 0x0001;
    private const uint ShareWrite = 0x0002;
    private const uint ShareDelete = 0x0004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const int FileBasicInfoClass = 0;
    private const int FileStandardInfoClass = 1;
    private const int FileCompressionInfoClass = 8;
    private const int FileIdExtdDirectoryInfoClass = 19;
    private const int FileIdExtdDirectoryRestartInfoClass = 20;
    private const int FileIdExtdDirectoryFileNameOffset = 88;
    private const int FileIdInfoClass = 18;
    private const int FileIdBothDirectoryInfoClass = 10;
    private const int FileIdBothDirectoryRestartInfoClass = 11;
    private const int ErrorNoMoreFiles = 18;
    private const int FileIdBothDirectoryFileNameOffset = 104;
    private const int InitialFinalPathBufferSize = 512;

    internal sealed class OpenedDirectory(SafeFileHandle handle, FileSnapshot snapshot) : IDisposable
    {
        public SafeFileHandle Handle { get; } = handle;
        public FileSnapshot Snapshot { get; } = snapshot;
        public void Dispose() => Handle.Dispose();
    }

    public static FileSnapshot Inspect(string path, Func<string, bool>? finalPathGuard = null)
    {
        using var handle = Open(path, FileReadAttributes);
        return InspectHandle(handle, path, finalPathGuard);
    }

    public static OpenedDirectory OpenDirectory(string path, Func<string, bool>? finalPathGuard = null)
    {
        var handle = Open(path, FileReadAttributes | FileListDirectory);
        try
        {
            var snapshot = InspectHandle(handle, path, finalPathGuard);
            if (!snapshot.IsDirectory)
                throw new IOException(string.Format(Strings.NotDirectory, path));
            return new OpenedDirectory(handle, snapshot);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static IEnumerable<EnumeratedEntry> EnumerateDirectoryEntries(SafeFileHandle directoryHandle, CancellationToken cancellationToken)
    {
        const int bufferSize = 64 * 1024;
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var firstQuery = true;
            var extended = true;
            while (!cancellationToken.IsCancellationRequested)
            {
                // Each successful query ends its entry chain at NextEntryOffset == 0.
                var informationClass = extended
                    ? (firstQuery ? FileIdExtdDirectoryRestartInfoClass : FileIdExtdDirectoryInfoClass)
                    : (firstQuery ? FileIdBothDirectoryRestartInfoClass : FileIdBothDirectoryInfoClass);
                if (!GetFileInformationByHandleExBuffer(directoryHandle, informationClass, pin.AddrOfPinnedObject(), bufferSize))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (extended && firstQuery && error is 1 or 50 or 87 or 120 or 124)
                    {
                        // Older providers only support FILE_ID_BOTH_DIR_INFO (64-bit ID).
                        extended = false;
                        continue;
                    }
                    if (error == ErrorNoMoreFiles) yield break;
                    throw new Win32Exception(error, Strings.CannotEnumerate);
                }

                firstQuery = false;
                var nameOffset = extended ? FileIdExtdDirectoryFileNameOffset : FileIdBothDirectoryFileNameOffset;
                var entryOffset = 0;
                while (entryOffset <= bufferSize - nameOffset &&
                       !cancellationToken.IsCancellationRequested)
                {
                    var nextOffset = BitConverter.ToUInt32(buffer, entryOffset);
                    var nameLength = BitConverter.ToUInt32(buffer, entryOffset + 60);
                    if ((nameLength & 1) != 0 || nameLength > bufferSize - entryOffset - nameOffset ||
                        (nextOffset != 0 && nextOffset < nameOffset + nameLength))
                        throw new IOException(Strings.InvalidDirectoryEntry);

                    var name = Encoding.Unicode.GetString(buffer, entryOffset + nameOffset, (int)nameLength);
                    if (name.Length > 0 && name is not "." and not ".." && name.IndexOfAny(['\\', '/', '\0']) < 0)
                        yield return new(
                            name,
                            (FileAttributes)BitConverter.ToUInt32(buffer, entryOffset + 56),
                            BitConverter.ToInt64(buffer, entryOffset + 40),
                            BitConverter.ToInt64(buffer, entryOffset + 24),
                            BitConverter.ToInt64(buffer, entryOffset + 48),
                            extended ? BitConverter.ToUInt128(buffer, entryOffset + 72)
                                     : BitConverter.ToUInt64(buffer, entryOffset + 96),
                            extended);

                    if (nextOffset == 0) break;
                    if (nextOffset < nameOffset || nextOffset > bufferSize - entryOffset - nameOffset)
                        throw new IOException(Strings.InvalidEntryOffset);
                    entryOffset += (int)nextOffset;
                }
            }
        }
        finally
        {
            pin.Free();
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Only compressed and sparse files need a second query. Match the opened
    // object to the validated enumeration before using its compressed size.
    public static long? SpecialAllocation(string path, EnumeratedEntry entry, ulong serial, Func<string, bool> guard)
    {
        using var handle = Open(path, FileReadAttributes);
        var file = InspectHandle(handle, path, guard);
        if (file.IsDirectory || file.IsOffline || file.IsReparsePoint || file.Identity.VolumeSerialNumber != serial ||
            file.Identity.Id != entry.FileId || file.Length != entry.Length || file.LastWriteTimeUtc != entry.LastWriteTimeUtc)
            return null;
        return GetCompressionInfo(handle, FileCompressionInfoClass, out var info, (uint)Marshal.SizeOf<FileCompressionInfo>())
            ? info.CompressedFileSize : null;
    }

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct FileCompressionInfo
    {
        public long CompressedFileSize;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true, ExactSpelling = true)]
    private static extern bool GetCompressionInfo(SafeFileHandle file, int infoClass, out FileCompressionInfo info, uint size);

    private static SafeFileHandle Open(string path, uint desiredAccess)
    {
        var handle = CreateFile(
            path.Length >= 260 && !path.StartsWith(@"\\?\", StringComparison.Ordinal) ? @"\\?\" + path : path,
            desiredAccess,
            ShareRead | ShareWrite | ShareDelete,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, string.Format(Strings.OpenDirectoryFailed, new Win32Exception(error).Message, path));
        }
        return handle;
    }

    private static FileSnapshot InspectHandle(SafeFileHandle handle, string path, Func<string, bool>? finalPathGuard)
    {
        // Resolve the final path before reading size, timestamps, or file identity. Callers that
        // have a containment policy can reject a redirected path without collecting its metadata.
        var finalPath = GetFinalPath(handle);
        if (finalPathGuard is not null && !finalPathGuard(finalPath))
            throw new IOException(string.Format(Strings.PathOutsideScope, path));

        if (!GetFileInformationByHandleEx(handle, FileBasicInfoClass, out FileBasicInfo basic, (uint)Marshal.SizeOf<FileBasicInfo>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), string.Format(Strings.ReadAttributesFailed, path));
        if (!GetFileInformationByHandleEx(handle, FileStandardInfoClass, out FileStandardInfo standard, (uint)Marshal.SizeOf<FileStandardInfo>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), string.Format(Strings.ReadSizeFailed, path));
        if (!GetFileInformationByHandleEx(handle, FileIdInfoClass, out FileIdInfo identity, (uint)Marshal.SizeOf<FileIdInfo>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), string.Format(Strings.ReadIdentityFailed, path));

        return new FileSnapshot(
            finalPath,
            new FileIdentity(identity.VolumeSerialNumber, identity.FileId.Low, identity.FileId.High),
            (FileAttributes)basic.FileAttributes,
            standard.EndOfFile,
            DateTime.FromFileTimeUtc(basic.LastWriteTime));
    }

    public static string NormalizeFinalPath(string path) =>
        Path.TrimEndingDirectorySeparator(path);

    public static bool IsWithin(string candidateFinalPath, string rootFinalPath)
    {
        var candidate = NormalizeFinalPath(candidateFinalPath);
        var root = NormalizeFinalPath(rootFinalPath);
        return candidate.Equals(root, StringComparison.OrdinalIgnoreCase) ||
               candidate.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static string GetFinalPath(SafeFileHandle handle)
    {
        var pool = ArrayPool<char>.Shared;
        var buffer = pool.Rent(InitialFinalPathBufferSize);
        try
        {
            while (true)
            {
                var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                uint length;
                int error;
                try
                {
                    length = GetFinalPathNameByHandle(handle, pin.AddrOfPinnedObject(), (uint)buffer.Length, 0);
                    error = length == 0 ? Marshal.GetLastWin32Error() : 0;
                }
                finally
                {
                    pin.Free();
                }

                if (length == 0)
                    throw new Win32Exception(error, Strings.ResolvePathFailed);
                if (length < (uint)buffer.Length)
                    return NormalizeFinalPath(new string(buffer, 0, (int)length));
                if (length > int.MaxValue)
                    throw new PathTooLongException(Strings.ResolvedPathTooLong);

                var largerBuffer = pool.Rent((int)length);
                pool.Return(buffer);
                buffer = largerBuffer;
            }
        }
        finally
        {
            pool.Return(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId128
    {
        public ulong Low;
        public ulong High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public FileId128 FileId;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int fileInformationClass,
        out FileBasicInfo fileInformation,
        uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true, EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int fileInformationClass,
        out FileStandardInfo fileInformation,
        uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true, EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int fileInformationClass,
        out FileIdInfo fileInformation,
        uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true, EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleExBuffer(
        SafeFileHandle file,
        int fileInformationClass,
        IntPtr fileInformation,
        int bufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle file,
        IntPtr filePath,
        uint filePathSize,
        uint flags);
}
