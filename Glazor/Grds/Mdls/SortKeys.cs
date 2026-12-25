using Glazor.Misc;

namespace Glazor.Grds.Mdls;

// The models' sort keys: the checks SetSortedColumns runs, and the comparer the keys make in memory
internal static class SortKeys
{
    // Each a column the model has, named once, whose values can be compared; a column the user cannot sort may still be sorted in code
    internal static IReadOnlyList<SortedColumn> Checked<T>(IGridModel<T> model, IReadOnlyList<SortedColumn> keys, Func<int, IComparer<object>?> comparerFor)
    {
        HashSet<string> names = [];
        foreach (SortedColumn key in keys)
        {
            ArgumentNullException.ThrowIfNull(key, nameof(keys));
            int colIdx = model.GetColumnIndex(key.Name);
            if (colIdx < 0)
                throw new ArgumentException($"Column not found: {key.Name}", nameof(keys));
            if (!names.Add(key.Name))
                throw new ArgumentException($"Column sorted twice: {key.Name}", nameof(keys));
            PocoColumnComparer.CheckCanSort(key.Name, model.GetColumn(colIdx).GetValueType(), comparerFor(colIdx));
        }
        return [.. keys];
    }

    // The keys in order, each deciding the ties of the ones before; nullsLast as for ColumnComparer
    internal static IComparer<T> Comparer<T>(IGridModel<T> model, IReadOnlyList<SortedColumn> keys, Func<int, IComparer<object>?> comparerFor,
        bool nullsLast = false)
    {
        IComparer<T>? comparer = null;
        foreach (SortedColumn key in keys)
        {
            int colIdx = model.GetColumnIndex(key.Name);
            ColumnComparer<T> next = new(model, comparerFor(colIdx), key.Asc, colIdx, nullsLast);
            comparer = comparer == null ? next : Comparers.Combo(comparer, next);
        }
        return comparer ?? throw new ArgumentException("No sort key", nameof(keys));
    }
}
