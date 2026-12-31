namespace SuckMyDisk.Windows;

internal sealed class MainViewModel
{
    public Page[] Pages { get; } =
    [
        new(PageId.Overview, Strings.Overview, "M3,18 A10,10 0 1 1 21,18 Z M12,14 L17,8 M5,12 H6 M12,5 V6 M18,12 H19", "#2779EE", ""),
        new(PageId.DiskMap, Strings.DiskMap, "M2,4 H10 V11 H2 Z M13,4 H22 V8 H13 Z M13,11 H22 V20 H13 Z M2,14 H10 V20 H2 Z", "#2779EE", Strings.DiskMapDescription),
        new(PageId.AllResults, Strings.AllResults, "M2,3 H5 V6 H2 Z M9,4 H22 M2,11 H5 V14 H2 Z M9,12 H22 M2,19 H5 V22 H2 Z M9,20 H22", "#2779EE", Strings.AllResultsDescription, Strings.SearchByNameOrPath),
        new(PageId.Timeline, Strings.Timeline, "M2,20 H22 M4,17 V11 M9,17 V6 M14,17 V9 M19,17 V3", "#2779EE", Strings.TimelineDescription),
        new(PageId.Dependencies, Strings.Dependencies, "M12,1 L22,6 V18 L12,23 L2,18 V6 Z M2,6 L12,11 L22,6 M12,11 V23 M7,3.5 L17,8.5", "#2381F6",
            Strings.DependenciesDescription, Strings.NodeDependencies),
        new(PageId.Builds, Strings.BuildOutput, "M2,19 L13,8 L16,11 L5,22 Z M9,4 L12,1 Q17,2 20,6 L22,9 L18,13 L15,9 L11,5 Z", "#079887",
            Strings.BuildsDescription, Strings.BuildsCaption),
        new(PageId.Environments, Strings.Environments, "M2,4 H22 V20 H2 Z M6,9 L9,12 L6,15 M12,15 H18", "#6655DA",
            Strings.EnvironmentsDescription, Strings.PythonEnvironment),
        new(PageId.Caches, Strings.DeveloperCache, "M2,6 Q12,-1 22,6 Q12,13 2,6 V18 Q12,25 22,18 V6 M2,12 Q12,19 22,12", "#E68514",
            Strings.CacheDescription, Strings.CacheCaption),
        new(PageId.Models, Strings.Models, "M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M9,2 V5 M15,2 V5 M9,19 V22 M15,19 V22 M2,9 H5 M2,15 H5 M19,9 H22 M19,15 H22", "#BA37D7", Strings.ModelsDescription, Strings.ModelsCaption),
        new(PageId.Frames, Strings.Frames, "M2,4 H22 V20 H2 Z M6,4 V20 M18,4 V20 M2,9 H6 M18,9 H22 M2,15 H6 M18,15 H22 M6,12 H18", "#F53462", Strings.FramesDescription, Strings.FramesCaption),
        new(PageId.LargeFiles, Strings.LargeFiles, "M5,1 H14 L20,7 V23 H5 Z M14,1 V7 H20 M9,13 H16 M9,17 H14", "#A16C42", Strings.LargeFilesDescription, Strings.LargeFilesCaption)
    ];

    private readonly Row[] _all = [];
    private readonly Dictionary<PageId, Row[]> _byPage = [];
    public ScanResult? Result { get; }
    public List<Segment> Segments { get; } = [];
    public IEnumerable<Page> Cards => Pages.Where(page => page.IsCategory)
        .Append(Pages.Single(page => page.Id == PageId.AllResults));

    public MainViewModel(ScanResult? result = null)
    {
        Result = result;
        if (result is null) return;
        var categories = Pages.ToDictionary(page => page.Id);
        _all = result.Findings.Select(f => new Row(f, categories[CategoryFor(f)])).ToArray();
        if (result.WasCancelled) Array.Sort(_all, (a, b) => b.Bytes.CompareTo(a.Bytes));
        _byPage = _all.GroupBy(row => row.Category.Id).ToDictionary(g => g.Key, g => g.ToArray());
        var remaining = result.Bytes;
        var visible = new List<Page>();
        foreach (var page in Pages)
        {
            if (!page.IsCategory)
            {
                visible.Add(page.Id == PageId.AllResults
                    ? page with { Size = DisplayText.Items(_all.Length), Caption = Strings.AllCategories }
                    : page);
                continue;
            }
            var rows = Rows(page.Id);
            if (rows.Length == 0) continue;
            long bytes = 0, counted = 0;
            foreach (var row in rows)
            {
                bytes = DiskScanner.AddSaturating(bytes, row.Bytes);
                if (!row.Item.IncludedInFolder) counted = DiskScanner.AddSaturating(counted, row.Bytes);
            }
            counted = Math.Min(remaining, counted);
            remaining -= counted;
            Segments.Add(new(page.Title, counted, page.Color));
            visible.Add(page with { Size = DiskScanner.FormatBytes(bytes), Caption = DisplayText.Items(rows.Length) });
        }
        Pages = visible.ToArray();
        Segments.Add(new(Strings.OtherFiles, remaining, "#B9BFCA"));
    }

    // Navigation is finer-grained than the stable scan and timeline format.
    private static PageId CategoryFor(DiskFinding item) => item.Kind switch
    {
        FindingKind.ProjectOutput => ProjectTypes.For(item) switch
        {
            ProjectType.NodeDependencies => PageId.Dependencies,
            ProjectType.PythonEnvironment => PageId.Environments,
            ProjectType.PythonBytecode or ProjectType.TestCache => PageId.Caches,
            _ => PageId.Builds
        },
        FindingKind.DeveloperCache => PageId.Caches,
        FindingKind.ModelData => PageId.Models,
        FindingKind.FrameSequence => PageId.Frames,
        FindingKind.LargeFile => PageId.LargeFiles,
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };

    public Row[] Rows(PageId id) => id == PageId.AllResults ? _all : _byPage.GetValueOrDefault(id) ?? [];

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
