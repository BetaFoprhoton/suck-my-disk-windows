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

internal sealed record Row(DiskFinding Item, Page Category)
{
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
