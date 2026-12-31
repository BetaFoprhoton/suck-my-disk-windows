using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SuckMyDisk.Windows;

internal readonly record struct DriveSpace(string Root, long Free, long Total);

internal static class VolumeInfo
{
    public static IEnumerable<DriveSpace> GetDrives()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            DriveSpace option;
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                option = new(drive.Name, drive.AvailableFreeSpace, drive.TotalSize);
            }
            catch (Exception ex) when (DiskScanner.IsFileSystemError(ex)) { continue; }
            yield return option;
        }
    }

    public static VolumeIdentity? Identify(string root, FileIdentity identity)
    {
        var name = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPoint(root, name, name.Capacity)) return null;
        var path = name.ToString();
        const string prefix = @"\\?\Volume";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
               Guid.TryParse(path[prefix.Length..].TrimEnd('\\'), out var guid) && guid != Guid.Empty
            ? new(guid, identity.VolumeSerialNumber) : null;
    }

    public static VolumeIdentity Current(string root) =>
        Identify(root, WindowsFileSystem.Inspect(root).Identity)
        ?? throw new IOException(Strings.VolumeIdentityUnknown);

    public static int ScanWorkers(string root)
    {
        if (new DriveInfo(root).DriveType != DriveType.Fixed || Environment.ProcessorCount < 2) return 1;
        // Query StorageDeviceSeekPenaltyProperty without requesting data access.
        // Unknown and rotational devices stay sequential.
        using var device = CreateFile(@"\\.\" + root[..2], 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (device.IsInvalid) return 1;
        const uint queryProperty = 0x002D1400;
        var query = new byte[12];
        query[0] = 7;
        var descriptor = new byte[12];
        return DeviceIoControl(device, queryProperty, query, query.Length, descriptor, descriptor.Length,
                   out var returned, IntPtr.Zero) && returned >= 9 && BitConverter.ToUInt32(descriptor, 4) >= 9 &&
               descriptor[8] == 0 ? Math.Min(4, Environment.ProcessorCount) : 1;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder name, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] query, int size,
        [Out] byte[] descriptor, int capacity, out int returned, IntPtr overlapped);
}
