using Glazor.Grds.Filters;
using Glazor.Misc;
using Microsoft.Extensions.Logging;
using System.Linq.Expressions;

namespace Glazor.Grds.Mdls;

/// <summary>
/// A paged model over a source of the host's own, a SQL query run with Dapper or a web service, that two functions read: a page
/// of rows, and one row. Columns declared with <c>EFProperty</c> are sorted and filtered by the source, through what
/// <see cref="ReadPageFn"/> is asked; those with <c>Property</c> in memory, a sort among the rows read so far only.
/// </summary>
/// <typeparam name="TGridItem">The type of the rows. Must be a reference type.</typeparam>
public class PagedDataGridModel<TGridItem> : APagedGridModel<TGridItem> where TGridItem : class
{
    private static readonly ILogger<PagedDataGridModel<TGridItem>> logger = LoggerSupport.Logger<PagedDataGridModel<TGridItem>>();

    /// <summary>
    /// Reads a page: the rows the filters admit, in the order asked and then by the key, from <see cref="PageRequest.RowIndex"/>
    /// on. It gives <see cref="PageRequest.Count"/> of them, fewer only at the end of the data, never more. It runs off the
    /// circuit's dispatcher while the grid waits, so it must not reach a component.
    /// </summary>
    public required Func<PageRequest, CancellationToken, ValueTask<IReadOnlyList<TGridItem>>> ReadPageFn { get; init; }

    /// <summary>
    /// Reads one row by its key, null when there is none or the filters asked do not admit it: it reloads a row, after an edit too,
    /// and tells whether the current row is still there to be found after a sort or a filter.
    /// </summary>
    public required Func<RowRequest<TGridItem>, CancellationToken, ValueTask<TGridItem?>> ReadRowFn { get; init; }

    /// <summary>
    /// The key of a row, which must compare by value: a member, or several as a tuple or a record. It is what
    /// <see cref="ReadRowFn"/> is asked for, as an <see cref="object"/> to cast: an anonymous type has no name to cast it to. An
    /// expression, as on the other models that read a source, so that its type is known: a
    /// key that does not compare by value throws at the first read.
    /// </summary>
    public required Expression<Func<TGridItem, object>> ItemKeyExpr { get; init; }

    private Func<TGridItem, object>? _keyFn;
    private Comparison<TGridItem>? _compareKeys;

    private readonly int _maxPageSize = int.MaxValue;
    /// <summary>
    /// The most rows <see cref="ReadPageFn"/> is asked for at once, for a service that caps its pages: a longer read calls it more
    /// than once. No limit by default.
    /// </summary>
    public int MaxPageSize
    {
        get => _maxPageSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxPageSize = value;
        }
    }

    /// <summary>
    /// Whether the source puts nulls last going up, as PostgreSQL and Oracle do, not first, as SQL Server, MySQL and SQLite: the
    /// search on the sorted column and the sorts in memory follow it. NaN goes with them, over every number and before the
    /// nulls. Default false.
    /// </summary>
    public bool NullsLast { get; init; }

    /// <summary>A model with nothing read yet.</summary>
    public PagedDataGridModel() : base(logger)
    {
    }

    /// <inheritdoc/>
    public sealed override Func<TGridItem, object> GetItemKeyFn() => _keyFn ??= ItemKeys.GetterOf(ItemKeyExpr);

    private protected override bool SourceNullsLast => NullsLast;

    private protected override IComparer<object>? ComparerInSourceOrder(int columnIdx) => NullsLast
        ? NaNOrder.OverNumbers(GetColumn(columnIdx).GetValueType(), GetComparerForColumn(columnIdx)) : GetComparerForColumn(columnIdx);

    // Those InMemoryFilter leaves to the source
    private Dictionary<string, AFilterDef> SourceFilters() => GetFilters()
        .Where(f => !f.Value.IsVoid() && f.Value.CanCreatePredicate() && GetColumnInfo(GetColumnIndex(f.Key)).QueryPushDownEnabled)
        .ToDictionary();

    private protected override bool FiltersInTheSource() => SourceFilters().Count > 0;

    private protected override ValueTask<SourceRead> OpenReadAsync(CancellationToken ct)
    {
        GetItemKeyFn();   // refuses the key before any row is read
        return ValueTask.FromResult<SourceRead>(new FunctionRead(this));
    }

    private sealed class FunctionRead(PagedDataGridModel<TGridItem> model) : SourceRead
    {
        internal override Func<Task<List<TGridItem>>> Pass(int rowIndex, int count, Action throwIfOvertaken, CancellationToken ct)
        {
            if (model.ReadAll)
                count = int.MaxValue;
            IReadOnlyList<SortedColumn> sort = model.GetSortedColumns();
            sort = [.. sort.Take(model.KeysSortedInSource(sort))];
            Dictionary<string, AFilterDef> filters = model.SourceFilters();
            return () => CappedPages.ReadAsync(
                (skip, take) => model.ReadPageFn.Invoke(new PageRequest { RowIndex = skip, Count = take, Sort = sort, Filters = filters }, ct),
                rowIndex, count, model.MaxPageSize, nameof(ReadPageFn), throwIfOvertaken, ct);
        }
    }

    private protected override async ValueTask<TGridItem?> ReadItemAsync(TGridItem item, object pk, bool throughTheFilter, CancellationToken ct) =>
        await ReadRowAsync(pk, throughTheFilter ? SourceFilters() : [], ct);

    private protected override async Task<bool> KeyIsInSourceAsync(object pk, CancellationToken ct)
    {
        ItemKeys.CheckComparesByValue(pk.GetType());   // of a key typed object the expression does not tell
        return await ReadRowAsync(pk, SourceFilters(), ct) != null;
    }

    private ValueTask<TGridItem?> ReadRowAsync(object key, Dictionary<string, AFilterDef> filters, CancellationToken ct) => ReadRowFn.Invoke(new RowRequest<TGridItem>
    {
        Key = key,
        Filters = filters,
        AdmitsFn = row => filters.All(f => f.Value.Includes(GetValue(row, GetColumnIndex(f.Key)))),
    }, ct);

    // By the key alone, which the base adds
    private protected override ValueTask<IReadOnlyList<Func<TGridItem, object?>>?> SourceOrderAsync(CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<Func<TGridItem, object?>>?>([]);

    private protected override int CompareKeys(TGridItem item1, TGridItem item2) => (_compareKeys ??= ItemKeys.ComparisonOf(ItemKeyExpr)).Invoke(item1, item2);
}
