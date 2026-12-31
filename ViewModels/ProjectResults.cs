using System.ComponentModel;

namespace SuckMyDisk.Windows;

internal enum ProjectType { PythonBytecode, PythonEnvironment, NodeDependencies, WebOutput, BuildOutput, TestCache, Coverage }

internal sealed record ProjectFilter(ProjectType? Type, string Title, int Count)
{
    public override string ToString() => $"{Title}  ·  {Count:N0}";
}

internal static class ProjectTypes
{
    public static ProjectType For(string name) => name.ToLowerInvariant() switch
    {
        "__pycache__" => ProjectType.PythonBytecode,
        ".venv" => ProjectType.PythonEnvironment,
        "node_modules" => ProjectType.NodeDependencies,
        ".next" or ".nuxt" => ProjectType.WebOutput,
        ".pytest_cache" => ProjectType.TestCache,
        "coverage" => ProjectType.Coverage,
        _ => ProjectType.BuildOutput
    };

    public static ProjectFilter[] Filters(Row[] rows) =>
    [
        new(null, Strings.AllProjectTypes, rows.Length),
        .. rows.GroupBy(row => row.ProjectType!.Value).OrderBy(group => group.Key)
            .Select(group => new ProjectFilter(group.Key, group.Key switch
            {
                ProjectType.PythonBytecode => Strings.PythonBytecode,
                ProjectType.PythonEnvironment => Strings.PythonEnvironment,
                ProjectType.NodeDependencies => Strings.NodeDependencies,
                ProjectType.WebOutput => Strings.WebOutput,
                ProjectType.TestCache => Strings.TestCache,
                ProjectType.Coverage => Strings.CoverageOutput,
                _ => Strings.BuildOutput
            }, group.Count()))
    ];
}

// A display group never stands in for a DiskFinding. All operations still use
// the individual scanned folders that match the current search and filter.
internal sealed class BytecodeGroup(string? root, Row[] members) : INotifyPropertyChanged
{
    public Row[] Members => members;
    public string? ProjectRoot => root;
    public string Name => root is null ? Strings.UnassignedProject :
        System.IO.Path.GetFileName(root) is { Length: > 0 } name ? name : root;
    public string PathLabel => root ?? Strings.UnassignedBytecode;
    public string Details => DisplayText.Folders(members.Length);
    public string Label => DisplayText.JoinDetails(Strings.PythonBytecode, Name);
    public long Bytes { get; } = members.Aggregate(0L, (sum, row) => DiskScanner.AddSaturating(sum, row.Bytes));
    public string SizeLabel => DiskScanner.FormatBytes(Bytes);
    public bool CanRecycle { get; } = members.Any(row => row.CanRecycle);
    public bool Expanded
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Expanded)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool? IsChecked
    {
        get
        {
            if (!members.Any(row => row.IsChecked)) return false;
            return members.All(row => !row.CanRecycle || row.IsChecked) ? true : null;
        }
        set
        {
            foreach (var row in members) row.IsChecked = value == true;
        }
    }

    public void UpdateSelection() => PropertyChanged?.Invoke(this, new(nameof(IsChecked)));
}
