namespace SuckMyDisk.Windows;

internal sealed record DriveOption(string Root, long Free, long Total)
{
    public string FreeLabel => string.Format(Strings.DriveFreeLabel, DiskScanner.FormatBytes(Free));
    public string Details => string.Format(Strings.DriveDetails, Root, DiskScanner.FormatBytes(Free), DiskScanner.FormatBytes(Total));
}

internal enum PageId { Overview, DiskMap, AllResults, Timeline, Dependencies, Builds, Environments, Caches, Models, Frames, LargeFiles }

internal sealed record Page(PageId Id, string Title, string Icon, string Color, string Description,
    string Caption = "", string Size = "")
{
    public bool IsDevelopment => Id is PageId.Dependencies or PageId.Builds or PageId.Environments or PageId.Caches;
    public bool IsCategory => IsDevelopment || Id is PageId.Models or PageId.Frames or PageId.LargeFiles;
    public string Section => IsDevelopment ? Strings.Development : IsCategory ? Strings.LocalData : Strings.SpaceAnalysis;
}

internal sealed class Row(DiskFinding item, Page category, bool canRecycle = false) : System.ComponentModel.INotifyPropertyChanged
{
    public DiskFinding Item => item;
    public Page Category => category;
    public bool CanRecycle => canRecycle;
    public ProjectType? FolderType { get; } = ProjectTypes.For(item);
    public bool IsBytecode => FolderType == ProjectType.PythonBytecode;
    public bool IsGroupMember { get; set; }
    public string Label => IsGroupMember && IsBytecode
        ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path)) ?? Name
        : Name;
    public string ContextLabel => IsGroupMember ? ProjectTypes.Title(FolderType!.Value) : CanRecycle
        ? System.IO.Path.GetFileName(Item.ProjectRoot ?? System.IO.Path.GetDirectoryName(Path)) ?? KindLabel
        : KindLabel;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public bool IsChecked
    {
        get;
        set
        {
            if (!CanRecycle || field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsChecked)));
        }
    }

    public string Icon => Category.Icon;
    public string Color => Category.Color;
    public string KindLabel => Category.Title;
    public string Name => Item.Name;
    public string Path => Item.Path;
    public string SizeLabel => Item.SizeLabel;
    public string ModifiedLabel => Item.ModifiedLabel;
    public long Bytes => Item.Bytes;
}

internal sealed record MapRow(DiskBrowseEntry Entry)
{
    public string Name => Entry.Name;
    public string Path => Entry.Path;
    public string SizeLabel => DiskScanner.FormatBytes(Entry.Bytes);
    public string TypeLabel => Entry.IsDirectory ? Strings.Folder : Entry.IsGroup ? Strings.Group : Entry.Kind is { } kind ? DisplayText.Category(kind) : Strings.File;
    public bool CanOpen => !Entry.IsGroup;
}

internal readonly record struct MapCounts(long Files, long Directories, SkipSummary Skips);
internal sealed record MapLevel(string Path, IReadOnlyList<DiskBrowseEntry> Entries, long Bytes,
    bool IsPartial, MapCounts? Counts = null)
{
    public static MapLevel FromScan(ScanResult scan) => new(scan.RootPath, scan.BrowseEntries, scan.Bytes,
        scan.WasCancelled, new(scan.Files, scan.Directories, scan.SkipDetails));
}

internal readonly record struct Segment(string Label, long Bytes, string Color);
