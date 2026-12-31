namespace SuckMyDisk.Windows;

internal sealed record DriveOption(string Root, long Free, long Total)
{
    public string FreeLabel => string.Format(Strings.DriveFreeLabel, DiskScanner.FormatBytes(Free));
    public string Details => string.Format(Strings.DriveDetails, Root, DiskScanner.FormatBytes(Free), DiskScanner.FormatBytes(Total));
}

internal sealed record Page(string Title, string Icon, string Color, string Description,
    FindingKind? Kind = null, string Size = "", string Caption = "", string? Special = null)
{
    public bool IsFirstKind => Kind == FindingKind.ProjectOutput;
}

internal sealed class Row(DiskFinding item, Page category, bool canRecycle = false) : System.ComponentModel.INotifyPropertyChanged
{
    public DiskFinding Item => item;
    public Page Category => category;
    public bool CanRecycle => canRecycle;
    public ProjectType? ProjectType { get; } = item.Kind == FindingKind.ProjectOutput ? ProjectTypes.For(item.Name) : null;
    public bool IsGroupMember { get; set; }
    public string Label => IsGroupMember
        ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path)) ?? Name
        : Name;
    public string ContextLabel => IsGroupMember ? Name : CanRecycle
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
