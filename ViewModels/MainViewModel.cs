namespace SuckMyDisk.Windows;

internal sealed class MainViewModel
{
    public Page[] Pages { get; } =
    [
        new(Strings.Overview, "M3,18 A10,10 0 1 1 21,18 Z M12,14 L17,8 M5,12 H6 M12,5 V6 M18,12 H19", "#2779EE", ""),
        new(Strings.AllResults, "M2,3 H5 V6 H2 Z M9,4 H22 M2,11 H5 V14 H2 Z M9,12 H22 M2,19 H5 V22 H2 Z M9,20 H22", "#2779EE",
            Strings.AllResultsDescription),
        new(Strings.DiskMap, "M2,4 H10 V11 H2 Z M13,4 H22 V8 H13 Z M13,11 H22 V20 H13 Z M2,14 H10 V20 H2 Z", "#2779EE",
            Strings.DiskMapDescription, Special: "disk"),
        new(Strings.Timeline, "M2,20 H22 M4,17 V11 M9,17 V6 M14,17 V9 M19,17 V3", "#2779EE",
            Strings.TimelineDescription, Special: "timeline"),
        new(DisplayText.Category(FindingKind.ProjectOutput), "M2,19 L13,8 L16,11 L5,22 Z M9,4 L12,1 Q17,2 20,6 L22,9 L18,13 L15,9 L11,5 Z", "#2381F6",
            Strings.ProjectsDescription, FindingKind.ProjectOutput, Caption: Strings.ProjectsCaption),
        new(DisplayText.Category(FindingKind.FrameSequence), "M2,4 H22 V20 H2 Z M6,4 V20 M18,4 V20 M2,9 H6 M18,9 H22 M2,15 H6 M18,15 H22 M6,12 H18", "#F53462",
            Strings.FramesDescription, FindingKind.FrameSequence, Caption: Strings.FramesCaption),
        new(DisplayText.Category(FindingKind.DeveloperCache), "M12,1 L22,6 V18 L12,23 L2,18 V6 Z M2,6 L12,11 L22,6 M12,11 V23 M7,3.5 L17,8.5", "#F38A17",
            Strings.CacheDescription, FindingKind.DeveloperCache, Caption: Strings.CacheCaption),
        new(DisplayText.Category(FindingKind.ModelData), "M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M9,2 V5 M15,2 V5 M9,19 V22 M15,19 V22 M2,9 H5 M2,15 H5 M19,9 H22 M19,15 H22", "#BA37D7",
            Strings.ModelsDescription, FindingKind.ModelData, Caption: Strings.ModelsCaption),
        new(DisplayText.Category(FindingKind.LargeFile), "M5,1 H14 L20,7 V23 H5 Z M14,1 V7 H20 M9,13 H16 M9,17 H14", "#A16C42",
            Strings.LargeFilesDescription, FindingKind.LargeFile, Caption: Strings.LargeFilesCaption)
    ];

    private readonly Row[] _all = [];
    private readonly Dictionary<FindingKind, Row[]> _byKind = [];
    public ScanResult? Result { get; }
    public List<Segment> Segments { get; } = [];
    public IEnumerable<Page> Cards => Pages.Skip(4).Append(Pages[1] with
        { Caption = Result is null ? Strings.SearchByNameOrPath : Strings.AllCategories });

    public MainViewModel(ScanResult? result = null)
    {
        Result = result;
        if (result is null) return;
        var categories = Pages.Where(page => page.Kind.HasValue).ToDictionary(page => page.Kind!.Value);
        _all = result.Findings.Select(f => new Row(f, categories[f.Kind])).ToArray();
        if (result.WasCancelled) Array.Sort(_all, (a, b) => b.Bytes.CompareTo(a.Bytes));
        _byKind = _all.GroupBy(row => row.Item.Kind).ToDictionary(g => g.Key, g => g.ToArray());
        var remaining = result.Bytes;
        for (var i = 0; i < Pages.Length; i++)
        {
            var page = Pages[i];
            if (page.Kind is null) continue;
            var rows = Rows(page.Kind);
            long bytes = 0, counted = 0;
            foreach (var row in rows)
            {
                bytes = DiskScanner.AddSaturating(bytes, row.Bytes);
                if (!row.Item.IncludedInFolder) counted = DiskScanner.AddSaturating(counted, row.Bytes);
            }
            counted = Math.Min(remaining, counted);
            remaining -= counted;
            Segments.Add(new(page.Title, counted, page.Color));
            Pages[i] = page with { Size = DiskScanner.FormatBytes(bytes), Caption = DisplayText.Items(rows.Length) };
        }
        Segments.Add(new(Strings.OtherFiles, remaining, "#B9BFCA"));
        Pages[1] = Pages[1] with { Size = DisplayText.Items(_all.Length) };
    }

    public Row[] Rows(FindingKind? kind) => kind is null ? _all : _byKind.GetValueOrDefault(kind.Value) ?? [];

    public static string SkipDetails(SkipSummary skips) =>
        string.Format(Strings.SkipDetails, skips.AccessDenied, skips.Protected, skips.LinkOrOffline, skips.ReadError);

    public static string Accounting(AllocationSummary allocation)
    {
        var size = DiskScanner.FormatBytes(allocation.Bytes);
        var summary = allocation.UnknownFiles > 0
            ? string.Format(Strings.PartlyAllocated, size, allocation.UnknownFiles)
            : string.Format(Strings.Allocated, size);
        if (allocation.DuplicateLinks > 0)
            summary += " " + string.Format(Strings.LinksDeduplicated, allocation.DuplicateLinks);
        return summary + " " + Strings.AccountingNote;
    }
}
