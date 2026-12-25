using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Glazor.Grds.Props;
using Glazor.Misc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data.Common;
using System.Linq.Expressions;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// Represents a data grid model backed by Entity Framework, providing support for paging, sorting, filtering, and
/// asynchronous data operations for a collection of items of type TGridItem.
/// </summary>
/// <remarks>EFDataGridModel enables efficient data virtualization and manipulation for large datasets by
/// integrating with Entity Framework queries. It supports both paged and full data loading, in-memory and database-side
/// sorting/filtering, and provides mechanisms for updating, reloading, and tracking changes to the grid data. The model
/// is designed for use in UI data grids that require dynamic, responsive data access and manipulation. Thread safety is
/// not guaranteed; access from multiple threads should be synchronized externally if needed.</remarks>
/// <typeparam name="TDbContext">The EF Core context type the model queries through <c>DbContextFactory</c>.</typeparam>
/// <typeparam name="TGridItem">The type of the items managed by the data grid model. Must be a reference type.</typeparam>
public class EFDataGridModel<TDbContext, TGridItem> : APagedGridModel<TGridItem>
    where TDbContext : DbContext where TGridItem : class
{
    private static readonly ILogger<EFDataGridModel<TDbContext, TGridItem>> logger = LoggerSupport.Logger<EFDataGridModel<TDbContext, TGridItem>>();

    private (object?[] Values, object Key)? _lastRead;   // the last row the query returned, by its values in the keyset order: the next page starts at it
    private bool _keysetRefused;   // until the next query: the rows do not follow the keyset order
    private bool _keysetRefusedLogged;
    private bool _nullsLast;   // going up, as the database orders them: what is compared in memory follows it
    private bool _nanOverNumbers;   // the same
    private readonly Dictionary<string, bool> _sortedByWord = [];   // the same, for the text columns the database was asked about since the last reload
    private IReadOnlyList<Func<TGridItem, object?>>? _baseQueryOrder;   // the getters of the row members the base query orders by
    private bool _baseQueryOrderRead;

    /// <summary>
    /// Default true. Each page starts at the last row read, by its values in the order the database pages by, in place of
    /// skipping the rows read: with an index on that order a page deep in a table costs as one near its start, and rows other
    /// users insert or delete ahead of the rows read no longer shift the next page. It applies on SQL Server, PostgreSQL,
    /// MySQL and SQLite, whose place for nulls the comparison knows, when that order is the sort pushed down, or with none the base
    /// query's own order or the key alone, and reads only plain members of the types it can compare: another provider, an enum,
    /// a <c>bool</c>, a computed key, a base query whose order a <c>Select</c> follows or a query an override of
    /// <see cref="CompleteQueryable"/> or <see cref="RefineQueryBeforeExec"/> orders again page by offset, as false does. So do
    /// rows that do not carry the value the database orders by, seen when the last row read does not come back first: a column
    /// whose type the EF model gets wrong, a member left out by a projection. This makes sense only if ReadAll is false.
    /// </summary>
    public bool KeysetPaging { get; init; } = true;

    /// <summary>
    /// Gives the context of each query and each row reload, disposed when it ends; <see cref="RefineItemAsync"/> gets the same one.
    /// </summary>
    public required IDbContextFactory<TDbContext> DbContextFactory { get; init; }

    /// <summary>
    /// The optional parameter is set when the model needs to refresh a single entity to let you,
    /// for example, detach the entity from the DbContext, if needed, something like dbContext.Entry(myEntity).State = EntityState.Detached.
    /// </summary>
    public required Func<TDbContext, TGridItem?, IQueryable<TGridItem>> BaseQueryFn { get; init; }

    /// <summary>
    /// The key of a row, as an expression so it can take part in queries: a column, or several as an anonymous type, a record, a
    /// class whose constructor takes its properties, or a tuple (<c>a => new { a.Policy, a.Number }</c>). Each member must be comparable, and the key as a whole must compare by value:
    /// an array, or a class that does not, throws <see cref="InvalidOperationException"/> on first use, also as a member.
    /// </summary>
    public required Expression<Func<TGridItem, object>> ItemKeyExpr { get; init; }

    private ItemKeyHelper<TGridItem>? _itemKey;
    private ItemKeyHelper<TGridItem> ItemKey => _itemKey ??= new(ItemKeyExpr);

    /// <summary>A model with no filter; the host sets <see cref="DbContextFactory"/>, <see cref="BaseQueryFn"/> and the key before the first read.</summary>
    public EFDataGridModel() : base(logger)
    {
    }

    /// <inheritdoc/>
    public sealed override Func<TGridItem, object> GetItemKeyFn() => ItemKey.KeyFn;

    /// <summary>Whether the model reads every row at its first query: <see cref="APagedGridModel{TGridItem}.ReadAll"/>.</summary>
    public bool IsReadingAllData() => ReadAll;

    /// <summary>Whether the rows read are held in memory only, not in an <see cref="OnDiskChunkedList{T}"/> that spills them to disk.</summary>
    public bool IsDataStoredInMem() => HoldsRowsInMemory();

    /// <summary>Whether the row must be fetched before it is read: it has not been read yet, or its chunk is on disk.</summary>
    public bool MustBeFetched(int rowIndex) => IsToBeFetched(rowIndex);

    /// <summary>
    /// Here you can change the IQueryable just before its execution and after Where filters were applied, for example to avoid the fetching of some
    /// heavy fields that have to be queryable, ie. included in a where condition.
    /// It is also called once after each <see cref="ForceReload"/>, on the base query with no filters, to read the order a reloaded
    /// row is compared with; that query is not run.
    /// </summary>
    protected virtual IQueryable<TGridItem> RefineQueryBeforeExec(TDbContext dbContext, bool singleItemReload, IQueryable<TGridItem> query)
    {
        return query;
    }

    /// <summary>The point in a read at which <see cref="RefineItemAsync"/> is called, as its documentation details.</summary>
    protected enum RefineItemPhase
    {
        /// <summary>Every row the query returned, before the filters applied in memory.</summary>
        BeforeFiltering,
        /// <summary>The rows those filters kept, before they are added to the list.</summary>
        AfterFiltering,
        /// <summary>One row re-read on its own.</summary>
        SingleItemReload,
    }

    /// <summary>
    /// Redefine it if you want, for example, to remove some data after loading so that you can keep the
    /// rows cheaper to hold: on a paged model what an item still carries at
    /// <see cref="RefineItemPhase.AfterFiltering"/> is what gets stored in the backing list, and therefore
    /// what is MessagePack-serialized when a chunk is swapped to disk. A row re-read on its own is stored as
    /// <see cref="RefineItemPhase.SingleItemReload"/> returns it.
    /// </summary>
    /// <param name="dbContext">The DbContext to use for any additional queries.</param>
    /// <param name="item">The item just read, or the replacement just re-read for a single row.</param>
    /// <param name="phase">
    /// Which point in the read is calling, since the cost and the purpose differ:
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="RefineItemPhase.BeforeFiltering"/> — every row the query returned, before the in-memory
    /// filters look at it. Supply here whatever those filters need to read. Runs for rows that are about
    /// to be discarded too, so keep it cheap.
    /// </description></item>
    /// <item><description>
    /// <see cref="RefineItemPhase.AfterFiltering"/> — only the rows that survived, immediately before they
    /// are added to the list. The place for anything expensive, and for trimming what will be held.
    /// </description></item>
    /// <item><description>
    /// <see cref="RefineItemPhase.SingleItemReload"/> — one row being re-read on its own. It has passed the filters the database applies, or, on the editable model, is
    /// re-read without them to stay shown when they no longer admit it; those applied in memory may read what this returns,
    /// so supply what they need here too. What it returns is stored as it is: trim here what
    /// <see cref="RefineItemPhase.AfterFiltering"/> trims, but for what those filters read.
    /// </description></item>
    /// </list>
    /// </param>
    /// <param name="ct">Cancels the read this item belongs to; observe it in anything that awaits.</param>
    /// <returns>The item to use in place of <paramref name="item"/>.</returns>
    protected virtual async ValueTask<TGridItem> RefineItemAsync(TDbContext dbContext, TGridItem item, RefineItemPhase phase, CancellationToken ct)
    {
        return item;
    }

    /// <summary>Reads the first page when nothing is read yet, or after a reload reads back to the rows read before it and finds the current row again.</summary>
    protected void SyncImpl(CancellationToken ct = default) => SyncRows(ct);

    /// <summary>
    /// What a read asks of the database, as <see cref="CompleteQueryable"/> receives it. An override passes it on to the base one
    /// as it is: the model finds the end of the data and the next offset from <c>RowIndex</c> and <c>RequestedCount</c>, and
    /// applies the same filters and sort in memory and to single-row reloads. Change the filters through
    /// <see cref="FilterQueryable"/>.
    /// </summary>
    protected sealed record ReadRequest
    {
        /// <summary>Every row, with no <c>Skip</c> or <c>Take</c>.</summary>
        public required bool ReadAll { get; init; }

        /// <summary>The first row of the page, its <c>Skip</c>; not used with <see cref="APagedGridModel{TGridItem}.ReadAll"/>, nor with <see cref="From"/>.</summary>
        public required int RowIndex { get; init; }

        /// <summary>
        /// Under <see cref="KeysetPaging"/>, the last row read, by its values in the order the database pages by: the page
        /// starts at it, one row longer, in place of skipping <c>RowIndex</c> rows, when that order allows it: the model checks
        /// that this row comes back first, and drops it. Null on the first page.
        /// </summary>
        public IReadOnlyList<object?>? From { get; init; }

        // The page's rest, once the values from From on have ended: the first rows with a null there
        internal bool OnlyNulls { get; init; }

        /// <summary>How many rows the page asks for, its <c>Take</c>; not used with <see cref="APagedGridModel{TGridItem}.ReadAll"/>.</summary>
        public required int RequestedCount { get; init; }

        /// <summary>The filters by column name; <see cref="FilterQueryable"/> adds those the database applies.</summary>
        public required IReadOnlyDictionary<string, AFilterDef> FilterDefs { get; init; }

        /// <summary>
        /// The columns sorted by, the first deciding; on a paged read the database sorts the leading <c>EFProperty</c> ones, up
        /// to the first that is not, and, when one is not, memory sorts the rows read by all of them. Empty for none.
        /// </summary>
        public IReadOnlyList<SortedColumn> SortedColumns { get; init; } = [];
    }

    /// <summary>
    /// Builds the query a read runs from the base query: the key appended to its order so that paging by offset is stable, the
    /// filters <see cref="FilterQueryable"/> adds, the rows from <see cref="ReadRequest.From"/> on, the sort pushed down,
    /// <see cref="RefineQueryBeforeExec"/>, then the page's <c>Skip</c>, unless it starts at a row, and <c>Take</c>, unless
    /// <see cref="ReadRequest.ReadAll"/>. An override calls the base one.
    /// </summary>
    protected virtual IQueryable<TGridItem> CompleteQueryable(TDbContext dbContext, IQueryable<TGridItem> query, ReadRequest request)
    {
        (bool readAll, int rowIndex, int requestedCount) = (request.ReadAll, request.RowIndex, request.RequestedCount);
        IReadOnlyList<SortedColumn> keys = request.SortedColumns;
        int inDatabase = KeysSortedInSource(keys);
        // read from the query as it comes, before the key completes its order
        KeysetOrder<TGridItem>? keyset = !readAll && request.From is { } from && KeysetOrderOf(dbContext, query, keys) is { } order
            && order.Takes(from) ? order : null;
        if (!readAll && inDatabase == 0)
        {
            // Paging by offset needs a total order; done before the filters, whose Where would hide the host's OrderBy from ThenBy
            if (typeof(IOrderedQueryable<TGridItem>).IsAssignableFrom(query.Expression.Type))
                query = ItemKey.AfterTheHostOrder((IOrderedQueryable<TGridItem>)query);
            else if (!ItemKeyHelper<TGridItem>.HasOrdering(query.Expression))
                query = ItemKey.OrderBy(query);
            else if (ItemKey.WithTheKeyAfterTheLastOrdering(query) is { } completed)
                query = completed;
            // ordered before a projection from another type: left as it is
        }
        query = FilterQueryable(dbContext, query, request.FilterDefs);
        if (keyset != null)
            query = query.Where(request.OnlyNulls ? keyset.Nulls() : keyset.From(request.From!));
        if (inDatabase > 0)
        {
            if (logger.IsEnabled(LogLevel.Debug))
                logger.LogDebug("Sorting data on db: {colNames}", string.Join(", ", keys.Take(inDatabase).Select(k => k.Name)));
            query = ItemKey.OrderBy(query, [.. keys.Take(inDatabase).Select(k => (GetColumnInfo(GetColumnIndex(k.Name)).PropertyExpression!, k.Asc))]);
        }
        query = RefineQueryBeforeExec(dbContext, false, query);
        if (!readAll)
        {
            int count = Math.Min(requestedCount, int.MaxValue - rowIndex);
            if (logger.IsEnabled(LogLevel.Debug))
                logger.LogDebug("Requested: {requestedCount} really fetching: {count}", requestedCount, count);
            query = keyset == null ? query.Skip(rowIndex).Take(count)
                : query.Take(request.OnlyNulls ? count : Math.Min(count, int.MaxValue - 1) + 1);
            // SQL Server keeps one plan for each statement text, and the one it makes for a long read, which scans and sorts the
            // table, is slow for a page: the tag gives long reads a text, and so a plan, of their own. A search reads up to 4 windows
            if (count > 5L * MinRowsToRead)
                query = query.TagWith("Glazor: long read");
        }
        return query;
    }

    // The order a read can go on from the last row read in: the keys the database sorts, or with none the base query's own
    // order, if it has one, then the key in the first key's direction; null when the read pages by offset
    private KeysetOrder<TGridItem>? KeysetOrderOf(TDbContext dbContext, IQueryable<TGridItem> query, IReadOnlyList<SortedColumn> keys)
    {
        DatabaseTraits database = DatabaseTraits.Of(dbContext);
        if (!KeysetPaging || ReadAll || database.NullsLast is not { } nullsLast)
            return null;
        int inDatabase = KeysSortedInSource(keys);
        IEnumerable<(LambdaExpression?, Func<TGridItem, object?>, bool)> columns;
        bool asc = inDatabase == 0 || keys[0].Asc;
        if (inDatabase > 0)
        {
            columns = keys.Take(inDatabase).Select(k =>
            {
                IColumnInfo<TGridItem> cinfo = GetColumnInfo(GetColumnIndex(k.Name));
                return (KeysetOrder<TGridItem>.ColumnMember(cinfo.PropertyExpression!), (Func<TGridItem, object?>)cinfo.Property.GetterFunc, k.Asc);
            });
        }
        else if (ItemKeyHelper<TGridItem>.HasOrdering(query.Expression))
        {
            // the base query's own order, which CompleteQueryable follows with the key in its first key's direction
            if (QueryOrder.Keys(query.Expression, typeof(TGridItem)) is not { } hostKeys)
                return null;
            asc = hostKeys[0].Asc;
            columns = hostKeys.Select(k =>
            {
                (LambdaExpression? member, Func<TGridItem, object?> value) = KeysetOrder<TGridItem>.OrderMember(k.Selector);
                return (member, value, k.Asc);
            });
        }
        else
            columns = [];
        IEnumerable<(LambdaExpression?, Func<TGridItem, object?>, bool)> key = ItemKey.Parts.Select((part, i) =>
            (KeysetOrder<TGridItem>.KeyMember(part), (Func<TGridItem, object?>)ItemKey.PartFns[i], asc));
        return KeysetOrder<TGridItem>.Of(columns.Concat(key), nullsLast, database.SeeksNullsApart);
    }

    /// <summary>
    /// Adds the filters the database applies. The paged query and a single-row reload both go through it, so an override that
    /// changes which rows a filter admits holds for both.
    /// </summary>
    protected virtual IQueryable<TGridItem> FilterQueryable(TDbContext dbContext, IQueryable<TGridItem> query,
        IReadOnlyDictionary<string, AFilterDef> filterDefs)
    {
        if (PushedDownFilter(filterDefs, dbContext, query) is { } combined)
        {
            if (logger.IsEnabled(LogLevel.Debug))
                logger.LogDebug("Adding where condition: {combined}", combined);   // not the query: a logger that enumerates its arguments would run it
            query = query.Where(combined);
        }
        return query;
    }

    // The filters the database applies, null if none, their values as its columns take them when the query is given; the
    // others are applied in memory
    private Expression<Func<TGridItem, bool>>? PushedDownFilter(IReadOnlyDictionary<string, AFilterDef> filterDefs,
        TDbContext? dbContext = null, IQueryable<TGridItem>? query = null)
    {
        List<Expression<Func<TGridItem, bool>>> efPreds = new(filterDefs.Count);
        foreach (var en in filterDefs)
        {
            string colName = en.Key;
            AFilterDef fdef = en.Value;
            if (!fdef.CanCreatePredicate())
            {
                if (logger.IsEnabled(LogLevel.Debug))
                    logger.LogDebug("Skipping column (due to filter-definition): {colName}", colName);
                continue;
            }
            int colIdx = GetColumnIndex(colName);
            if (colIdx < 0)
                throw new ArgumentException($"Column {colName} not found");
            var cinfo = GetColumnInfo(colIdx);
            if (!cinfo.QueryPushDownEnabled)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                    logger.LogDebug("Skipping column: {colName}", colName);
                continue;
            }
            var predicate = fdef.CreatePredicate<TGridItem>(cinfo.PropertyExpression.RequireNotNull());
            if (dbContext != null && query != null)
            {
                predicate = UtcDates.For(dbContext, query, cinfo.PropertyExpression!, predicate);
                predicate = FloatsAsDoubles.For(dbContext, query, cinfo.PropertyExpression!, predicate);
                predicate = NaNOverNumbers.For(dbContext, query, cinfo.PropertyExpression!, fdef, predicate);
            }
            efPreds.Add(predicate);
        }
        return efPreds.Count > 0 ? ExprUtils.CombineExpressions<TGridItem, bool>(efPreds, (e1, e2) => Expression.AndAlso(e1, e2)) : null;
    }

    private protected override async Task<bool> KeyIsInSourceAsync(object pk, CancellationToken ct)
    {
        await using TDbContext dbContext = await DbContextFactory.CreateDbContextAsync(ct);
        IQueryable<TGridItem> query = CompleteQueryable(dbContext, BaseQueryFn.Invoke(dbContext, null),
            new ReadRequest { ReadAll = true, RowIndex = 0, RequestedCount = 0, FilterDefs = GetFilters() });
        bool res = await query.Where(CreateKeyPredicate(ItemKeyExpr, pk)).AnyAsync(ct);
        if (logger.IsEnabled(LogLevel.Debug))
            logger.LogDebug("Executed KeyIsInSourceAsync for key: {pk} result: {res}", pk, res);
        return res;
    }

    /// <summary>Blocks on <see cref="QueryDataAsync"/>.</summary>
    protected void QueryData(int requestedCount, CancellationToken ct = default) => ReadRows(requestedCount, ct);

    /// <summary>Reads at least <paramref name="requestedCount"/> rows, never fewer than <see cref="APagedGridModel{TGridItem}.MinRowsToRead"/>: the first ones on a new query, else those after the rows read.</summary>
    protected ValueTask QueryDataAsync(int requestedCount, CancellationToken ct) => ReadRowsAsync(requestedCount, ct);

    private protected override void QueryStarts()
    {
        _lastRead = null;
        _keysetRefused = false;
    }

    private protected override async ValueTask<SourceRead> OpenReadAsync(CancellationToken ct)
    {
        TDbContext dbContext = await DbContextFactory.CreateDbContextAsync(ct);
        _nullsLast = DatabaseTraits.Of(dbContext).NullsLast ?? false;
        _nanOverNumbers = DatabaseTraits.Of(dbContext).StoresNaN;
        return new QueryRead(this, dbContext);
    }

    // One context for the whole read: RefineItemAsync gets it too
    private sealed class QueryRead(EFDataGridModel<TDbContext, TGridItem> model, TDbContext dbContext) : SourceRead
    {
        private KeysetOrder<TGridItem>? _keyset;
        private bool _started;
        private (object?[] Values, object Key)? _rowRead;

        internal override Func<Task<List<TGridItem>>> Pass(int rowIndex, int count, Action throwIfOvertaken, CancellationToken ct)
        {
            if (!_started && model.KeysetPaging && !model.ReadAll && !model._keysetRefused)
                _keyset = model.KeysetOrderOf(dbContext, model.BaseQueryFn.Invoke(dbContext, null), model.GetSortedColumns());
            _started = true;
            (object?[] Values, object Key)? lastRead = _keyset != null ? model._lastRead : null;
            IQueryable<TGridItem> query = Query(lastRead?.Values);
            // An override ordered the query again: the rows from the last one read on are not the next page in its order
            if (_keyset != null && !model.ItemKey.IsOrderedLastByTheKey(query.Expression))
            {
                RefuseKeyset("CompleteQueryable or RefineQueryBeforeExec ordered the query again. Order the base query instead");
                lastRead = null;
                query = Query(null);
            }
            return async () =>
            {
                List<TGridItem> rows = await query.ToListAsync(ct);  // No .AsAsyncEnumerable() otherwise we may get an exception in RefineItemAsync()
                if (lastRead is { } last)
                {
                    // The last row read comes first, or its values do not say where the database has it, and the page is not the next one
                    if (rows.Count > 0 && Equals(model.ItemKey.KeyFn(rows[0]), last.Key))
                        rows.RemoveAt(0);
                    else if (await model.KeyIsInSourceAsync(last.Key, ct))   // else deleted, or out of the filter: the page starts right after it
                    {
                        throwIfOvertaken();
                        RefuseKeyset("the last row read does not come back by its own values, as when a column's type in the EF model is not the database's, the row carries another value than the one ordered by, or another user moved it");
                        rows = await Query(null).ToListAsync(ct);
                    }
                    if (_keyset != null && rows.Count < count && _keyset.NullsFollow(last.Values))
                        rows.AddRange(await Query(last.Values, count - rows.Count).ToListAsync(ct));
                }
                return rows;
            };

            IQueryable<TGridItem> Query(IReadOnlyList<object?>? from, int? nulls = null) => model.CompleteQueryable(dbContext, model.BaseQueryFn.Invoke(dbContext, null), new ReadRequest
            {
                ReadAll = model.ReadAll, RowIndex = rowIndex, RequestedCount = nulls ?? count, FilterDefs = model.GetFilters(),
                SortedColumns = model.GetSortedColumns(), From = from, OnlyNulls = nulls != null,
            });

            void RefuseKeyset(string reason)
            {
                _keyset = null;
                model._keysetRefused = true;
                if (!model._keysetRefusedLogged)
                    logger.LogWarning("Paging by offset, not by keyset: {reason}", reason);
                model._keysetRefusedLogged = true;
            }
        }

        internal override void RowRead(TGridItem item) => _rowRead = _keyset != null ? (_keyset.ValuesOf(item), model.ItemKey.KeyFn(item)) : null;

        internal override void RowCounted() => model._lastRead = _rowRead;

        internal override ValueTask<TGridItem> RefineAsync(TGridItem item, bool afterFiltering, CancellationToken ct) =>
            model.RefineItemAsync(dbContext, item, afterFiltering ? RefineItemPhase.AfterFiltering : RefineItemPhase.BeforeFiltering, ct);

        public override ValueTask DisposeAsync() => dbContext.DisposeAsync();
    }

    private protected override bool SourceNullsLast => _nullsLast;

    private protected override IComparer<object>? ComparerInSourceOrder(int colIdx)
    {
        IComparer<object>? comparer = GetComparerForColumn(colIdx);
        if (_nanOverNumbers)
            return NaNOrder.OverNumbers(GetColumn(colIdx).GetValueType(), comparer);
        return PocoColumnComparer.IsDefaultForText(comparer) && _sortedByWord.GetValueOrDefault(GetColumnName(colIdx)) ? WordSort.Comparer(comparer!) : comparer;
    }

    // Asks how the database sorts the text columns among the keys
    private protected override async ValueTask AskSourceOrderAsync(IEnumerable<SortedColumn> keys, CancellationToken ct)
    {
        List<(string Name, Expression<Func<TGridItem, object?>> Column)> columns = [.. keys
            .Where(k => !_sortedByWord.ContainsKey(k.Name) && PocoColumnComparer.IsDefaultForText(GetComparerForColumn(GetColumnIndex(k.Name))))
            .Select(k => (k.Name, GetColumnInfo(GetColumnIndex(k.Name)).PropertyExpression!))];
        if (columns.Count == 0)
            return;
        await using TDbContext dbContext = await DbContextFactory.CreateDbContextAsync(ct);
        foreach (var (name, column) in columns)
        {
            if (!DatabaseTraits.Of(dbContext).MaySortTextByWord)
                _sortedByWord[name] = false;
            else if (await WordSort.IsUsedAsync(BaseQueryFn.Invoke(dbContext, null), column, ct) is { } byWord)
                _sortedByWord[name] = byWord;
        }
    }

    /// <summary>
    /// Sorts the specified list of items in memory by every sort key, then the key, when the database does not sort them all.
    /// </summary>
    /// <remarks>Over rows the database ordered by the leading keys it sorts, only rows equal on those move. The operation
    /// modifies the input list directly.</remarks>
    /// <param name="pocos">The list of items to be sorted in place. Must not be null.</param>
    protected void SortInMemory(ISortableList<TGridItem> pocos) => SortRows(pocos);

    private protected override int CompareKeys(TGridItem item1, TGridItem item2) => ItemKey.Compare(item1, item2);

    /// <summary>The list the rows read are kept in: <see cref="APagedGridModel{TGridItem}.CreateItemsListFn"/>'s, else a <see cref="SortableList{T}"/> under <see cref="APagedGridModel{TGridItem}.ReadAll"/> and an <see cref="OnDiskChunkedList{T}"/> otherwise.</summary>
    protected ValueTask<ISortableList<TGridItem>> CreateItemsListAsync(int size) => NewRowsListAsync(size);

    /// <summary>The rows read so far, without the sync <see cref="APagedGridModel{TGridItem}.GetCurrentRowCount"/> runs first; a subclass counts here the rows it adds.</summary>
    protected virtual int GetCurrentRowCountNoSync() => base.RowsReadNoSync();

    private protected sealed override int RowsReadNoSync() => GetCurrentRowCountNoSync();

    /// <summary>The row count once every row is read, <see cref="int.MaxValue"/> before, without the sync <see cref="APagedGridModel{TGridItem}.GetRowCount"/> runs first.</summary>
    protected virtual int GetRowCountNoSync() => base.RowsNoSync();

    private protected sealed override int RowsNoSync() => GetRowCountNoSync();

    // The rows the database puts before the value on the key, under the filters it applies; null where that is not the count of
    // rows to read: a filter applied in memory, a value the comparison cannot take
    private protected override async ValueTask<int?> RowsBeforeAsync(SortedColumn key, object? value, CancellationToken ct)
    {
        if (!new InMemoryFilter<TGridItem>(this, true, GetFilters()).IsVoid())
            return null;
        Expression<Func<TGridItem, object?>> column = GetColumnInfo(GetColumnIndex(key.Name)).PropertyExpression!;
        if (KeysetOrder<TGridItem>.Before(column, value, key.Asc, _nullsLast) is not { } before)
            return null;
        await using TDbContext dbContext = await DbContextFactory.CreateDbContextAsync(ct);
        IQueryable<TGridItem> query = CompleteQueryable(dbContext, BaseQueryFn.Invoke(dbContext, null),
            new ReadRequest { ReadAll = true, RowIndex = 0, RequestedCount = 0, FilterDefs = GetFilters() });
        try
        {
            int res = await query.Where(UtcDates.For(dbContext, query, column, before)).CountAsync(ct);
            if (logger.IsEnabled(LogLevel.Debug))
                logger.LogDebug("Rows before the value searched: {res}", res);
            return res;
        }
        catch (Exception e) when (e is not (OperationCanceledException or DbException))
        {
            return null;   // the host's value converter refuses the text typed: read on, and compare in memory
        }
    }

    /// <inheritdoc/>
    public override void ForceReload(bool restoreCurrentRow)
    {
        base.ForceReload(restoreCurrentRow);
        _baseQueryOrderRead = false;
        _sortedByWord.Clear();
    }

    private protected override async ValueTask<TGridItem?> ReadItemAsync(TGridItem item, object pk, bool throughTheFilter, CancellationToken ct)
    {
        await using TDbContext dbContext = await DbContextFactory.CreateDbContextAsync(ct);
        IQueryable<TGridItem> query = BaseQueryFn.Invoke(dbContext, item);
        query = query.Where(CreateKeyPredicate(ItemKeyExpr, pk));
        if (throughTheFilter)
            query = FilterQueryable(dbContext, query, GetFilters());
        query = RefineQueryBeforeExec(dbContext, true, query);
        TGridItem? nitem = await query.SingleOrDefaultAsync(ct);
        if (nitem == null)
            return default;
        return await RefineItemAsync(dbContext, nitem, RefineItemPhase.SingleItemReload, ct);
    }

    private protected override bool FiltersInTheSource() => PushedDownFilter(GetFilters()) != null;

    // Read once until the next ForceReload, which is where a new base query takes effect; the context only builds the expression
    private protected override async ValueTask<IReadOnlyList<Func<TGridItem, object?>>?> SourceOrderAsync(CancellationToken ct)
    {
        if (!_baseQueryOrderRead)
        {
            await using TDbContext dbContext = await DbContextFactory.CreateDbContextAsync(ct);
            _baseQueryOrder = QueryOrder.RowMembers(RefineQueryBeforeExec(dbContext, false, BaseQueryFn.Invoke(dbContext, null)).Expression, typeof(TGridItem))
                ?.Select(QueryOrder.Getter<TGridItem>).ToList();
            _baseQueryOrderRead = true;
        }
        return _baseQueryOrder;
    }

    private Expression<Func<TGridItem, bool>> CreateKeyPredicate(Expression<Func<TGridItem, object>> prop, object value)
    {
        Expression<Func<TGridItem, bool>> res = ItemKeyHelper<TGridItem>.Predicate(prop, value);
        if (logger.IsEnabled(LogLevel.Debug))
            logger.LogDebug("Expression<Func<{TGridItem}, bool>> = {expr}", typeof(TGridItem), res);
        return res;
    }

    /// <summary>Records how many rows are read and the current row with its key, reading up to the current row first when it lies beyond them.</summary>
    protected internal RestorePoint CreateRestorePoint()
    {
        ReadBack point = CreateReadBack();
        return new RestorePoint(point.Size, point.CurrentRow, point.CurrentPK);
    }

    /// <summary>What a reload reads back to and restores.</summary>
    /// <param name="Size">The rows a reload reads back to: those read, and one more when every row was, so that it finds the
    /// end again; -1 when none were.</param>
    /// <param name="CurrentRow">The index of the current row.</param>
    /// <param name="CurrentPK">The key of the current row; null when there was none.</param>
    protected internal readonly record struct RestorePoint(int Size, int CurrentRow, object? CurrentPK)
    {
    }
}
