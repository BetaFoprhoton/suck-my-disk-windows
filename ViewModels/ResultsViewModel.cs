using System.Collections;
using System.ComponentModel;
using System.Windows.Data;

namespace SuckMyDisk.Windows;

internal sealed class ResultsViewModel(Row[] rows)
{
    public ListCollectionView Items { get; } = new(rows);
    public string Query { get; private set; } = "";
    public bool Ascending { get; private set; }

    public ProjectType? Type { get; private set; }
    public ProjectGroup[] Groups { get; private set; } = [];
    public long FilteredBytes { get; private set; }
    private object[] _topLevel = [];

    public bool Search(string text, ProjectType? type = null)
    {
        var query = text.Trim();
        if (type == Type && StringComparer.OrdinalIgnoreCase.Equals(query, Query)) return false;
        Query = query;
        Type = type;
        Items.Filter = query.Length == 0 && type is null ? null : item => item is Row row &&
            (type is null || row.FolderType == type) &&
            (row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.Path.Contains(query, StringComparison.OrdinalIgnoreCase));
        foreach (Row row in Items.SourceCollection)
            if (row.IsChecked && !Items.PassesFilter(row)) row.IsChecked = false;
        return true;
    }

    // Keep the filtered leaf view for totals and cleanup. Flatten expanded groups
    // into one virtualized list so a large Python installation stays scrollable.
    public IEnumerable ProjectRows(bool groupByProject = true)
    {
        var expanded = Groups.Where(group => group.Expanded).Select(group => group.ProjectRoot).ToHashSet();
        var folders = Items.Cast<Row>().ToArray();
        FilteredBytes = folders.Aggregate(0L, (sum, row) => DiskScanner.AddSaturating(sum, row.Bytes));
        Groups = groupByProject ? folders
            .Where(row => row.Item.ProjectRoot is not null || row.IsBytecode)
            .GroupBy(row => row.Item.ProjectRoot, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => new ProjectGroup(group.Key, group.ToArray())).ToArray() : [];
        foreach (var row in folders) row.IsGroupMember = false;
        if (Groups.Length == 0)
        {
            _topLevel = [];
            return Items;
        }

        foreach (var group in Groups)
        {
            group.Expanded = expanded.Contains(group.ProjectRoot);
            foreach (var row in group.Members) row.IsGroupMember = true;
        }
        var entries = folders.Where(row => !row.IsGroupMember).Cast<object>().Concat(Groups);
        static long Size(object entry) => entry is Row row ? row.Bytes : ((ProjectGroup)entry).Bytes;
        _topLevel = (Ascending ? entries.OrderBy(Size) : entries.OrderByDescending(Size)).ToArray();
        return DisplayRows();
    }

    public object[] DisplayRows()
    {
        var result = new List<object>(_topLevel.Length);
        foreach (var entry in _topLevel)
        {
            result.Add(entry);
            if (entry is ProjectGroup { Expanded: true } group) result.AddRange(group.Members);
        }
        return result.ToArray();
    }

    public void ToggleSort()
    {
        Ascending = !Ascending;
        using (Items.DeferRefresh())
        {
            Items.SortDescriptions.Clear();
            if (Ascending) Items.SortDescriptions.Add(new SortDescription(nameof(Row.Bytes), ListSortDirection.Ascending));
        }
    }
}
