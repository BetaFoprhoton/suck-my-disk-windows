using System.IO;
using System.Runtime.InteropServices;

namespace SuckMyDisk.Windows;

internal static class WindowsRecycleBin
{
    private static readonly Guid TransferHandler = new("d5e346a1-f753-4932-b403-4574800e2498");
    private static readonly Guid RecycleBinFolder = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");

    // Ask the file system's shell handler specifically for RecycleItem. Never fall
    // back to RemoveItem, recursive deletion or an automatic "Yes to all".
    internal static void Move(string path, Action validate)
    {
        IShellItem? item = null, parent = null, bin = null, recycled = null;
        ITransferSource? source = null;
        try
        {
            SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out item);
            item.GetParent(out parent);
            parent.BindToHandler(0, TransferHandler, typeof(ITransferSource).GUID, out source);
            SHGetKnownFolderItem(RecycleBinFolder, 0, 0, typeof(IShellItem).GUID, out bin);
            validate();
            source.RecycleItem(item, bin, 0, out recycled);
            if (recycled is null || Path.Exists(path)) throw new IOException(Strings.RecycleFailed);
        }
        finally
        {
            if (recycled is not null) Marshal.ReleaseComObject(recycled);
            if (bin is not null) Marshal.ReleaseComObject(bin);
            if (source is not null) Marshal.ReleaseComObject(source);
            if (parent is not null) Marshal.ReleaseComObject(parent);
            if (item is not null) Marshal.ReleaseComObject(item);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, out IShellItem item);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHGetKnownFolderItem(in Guid folder, uint flags, nint token, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid, out ITransferSource source);
        void GetParent(out IShellItem parent);
    }

    [ComImport, Guid("00adb003-bde9-45c6-8e29-d09f9353e108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITransferSource
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetProperties(nint properties);
        void OpenItem(IShellItem item, uint flags, in Guid iid, out nint result);
        void MoveItem(IShellItem item, IShellItem parent, nint name, uint flags, out IShellItem result);
        void RecycleItem(IShellItem item, IShellItem bin, uint flags, out IShellItem? result);
    }
}
