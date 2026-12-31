using System.ComponentModel;
using System.Windows.Data;

namespace SuckMyDisk.Windows;

internal sealed class ResultsViewModel(Row[] rows)
{
    public ListCollectionView Items { get; } = new(rows);
    public string Query { get; private set; } = "";
    public bool Ascending { get; private set; }

    public void Search(string text)
    {
        var query = text.Trim();
        if (StringComparer.OrdinalIgnoreCase.Equals(query, Query)) return;
        Query = query;
        Items.Filter = query.Length == 0 ? null : item => item is Row row &&
            (row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.Path.Contains(query, StringComparison.OrdinalIgnoreCase));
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
