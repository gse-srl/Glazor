using Glazor.Grds.Filters;

namespace Glazor.Grds.Mdls;

/// <summary>What a <see cref="PagedDataGridModel{TGridItem}"/> asks of its source for a page.</summary>
public sealed class PageRequest
{
    /// <summary>The rows to skip, counted under <see cref="Filters"/> and in the order of <see cref="Sort"/>.</summary>
    public required int RowIndex { get; init; }

    /// <summary>The rows to give, up to <see cref="int.MaxValue"/> for all those left; fewer only at the end of the data.</summary>
    public required int Count { get; init; }

    /// <summary>
    /// The columns to sort by, the first deciding, and after them the row's key, so that every page follows the one before; empty
    /// for the key alone.
    /// </summary>
    public required IReadOnlyList<SortedColumn> Sort { get; init; }

    /// <summary>The filters to apply, by column name, none of them void; empty for every row.</summary>
    public required IReadOnlyDictionary<string, AFilterDef> Filters { get; init; }
}

/// <summary>What a <see cref="PagedFolderModel{TGridItem}"/> asks of its source for the children of a folder.</summary>
/// <typeparam name="TGridItem">The type of the rows.</typeparam>
public sealed class ChildrenRequest<TGridItem> where TGridItem : class
{
    /// <summary>The folder, a virtual one of the host's own included; null for the roots.</summary>
    public required TGridItem? Parent { get; init; }

    /// <summary>The children to skip, in the order of <see cref="Sort"/>.</summary>
    public required int RowIndex { get; init; }

    /// <summary>The children to give, up to <see cref="int.MaxValue"/> for all those left; fewer only at the end.</summary>
    public required int Count { get; init; }

    /// <summary>
    /// The columns to sort by, the first deciding, and after them the row's key, so that every page follows the one before: those
    /// the grid is sorted by, when all have an <c>EFProperty</c>. Empty for the order they are shown in when no column is sorted,
    /// which ends with the key too.
    /// </summary>
    public required IReadOnlyList<SortedColumn> Sort { get; init; }
}

/// <summary>What a <see cref="PagedFolderModel{TGridItem}"/> asks of its source for one row of a folder.</summary>
/// <typeparam name="TGridItem">The type of the rows.</typeparam>
public sealed class ChildRequest<TGridItem> where TGridItem : class
{
    /// <summary>The folder the row is looked for in; null for the roots.</summary>
    public required TGridItem? Parent { get; init; }

    /// <summary>The key of the row, as <see cref="PagedFolderModel{TGridItem}.ItemKeyExpr"/> gives it.</summary>
    public required object Key { get; init; }
}

/// <summary>What a <see cref="PagedDataGridModel{TGridItem}"/> asks of its source for one row.</summary>
/// <typeparam name="TGridItem">The type of the rows.</typeparam>
public sealed class RowRequest<TGridItem> where TGridItem : class
{
    /// <summary>The key of the row, as <see cref="PagedDataGridModel{TGridItem}.ItemKeyExpr"/> gives it.</summary>
    public required object Key { get; init; }

    /// <summary>The filters the row must pass, as in <see cref="PageRequest.Filters"/>; empty when it is wanted all the same.</summary>
    public required IReadOnlyDictionary<string, AFilterDef> Filters { get; init; }

    /// <summary>What <see cref="Admits"/> asks: the model sets it, and so does a test of a <c>ReadRowFn</c> that makes a request of its own.</summary>
    public Func<TGridItem, bool>? AdmitsFn { get; init; }

    /// <summary>
    /// Whether <paramref name="item"/> passes <see cref="Filters"/>, compared in memory: for a source that reads a row by its key
    /// alone. One that can apply the filters itself does, as its own comparison of text may differ.
    /// </summary>
    public bool Admits(TGridItem item) => AdmitsFn?.Invoke(item) ?? (Filters.Count == 0 ? true
        : throw new InvalidOperationException($"A request with filters that the model did not make needs {nameof(AdmitsFn)}"));
}
