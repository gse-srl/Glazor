namespace Glazor.Grds.Decs;

/// <summary>
/// The grid's own header cell, with its sort and filter controls: an <c>HCellTemplate</c> draws it to fall back to it.
/// </summary>
public partial class DefaultHCell<TGridItem>
{
    // A click sorts by the column alone; on the column that is already the only key it turns descending, then unsorted
    internal static List<SortedColumn> ClickedSort(IReadOnlyList<SortedColumn> keys, string column)
    {
        if (keys.Count == 1 && keys[0].Name == column)
            return keys[0].Asc ? [new(column, false)] : [];
        return [new(column, true)];
    }

    // A Shift+click adds the column after the keys, ascending; on a key it turns it descending, then takes it out
    internal static List<SortedColumn> ShiftClickedSort(IReadOnlyList<SortedColumn> keys, string column)
    {
        int pos = IndexOf(keys, column);
        if (pos < 0)
            return [.. keys, new(column, true)];
        if (keys[pos].Asc)
            return [.. keys.Select((k, i) => i == pos ? k with { Asc = false } : k)];
        return [.. keys.Where(k => k.Name != column)];
    }

    // The menu's Then sort: the column after the keys, or in its place when it is one already
    internal static List<SortedColumn> ThenSort(IReadOnlyList<SortedColumn> keys, string column, bool asc)
    {
        int pos = IndexOf(keys, column);
        if (pos < 0)
            return [.. keys, new(column, asc)];
        return [.. keys.Select((k, i) => i == pos ? k with { Asc = asc } : k)];
    }

    internal static int IndexOf(IReadOnlyList<SortedColumn> keys, string column)
    {
        for (int i = 0; i < keys.Count; i++)
        {
            if (keys[i].Name == column)
                return i;
        }
        return -1;
    }
}
