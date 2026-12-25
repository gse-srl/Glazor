using Glazor.Grds.Filters;
using Glazor.Grds.Props;
using Glazor.Misc;
using Microsoft.Extensions.Logging;
using System.Collections.Immutable;

namespace Glazor.Grds.Mdls;

/// <summary>
/// The base of the paged models, <see cref="PagedDataGridModel{TGridItem}"/> and <c>EFDataGridModel</c>: it holds the rows read so far and reads on from its source
/// as the grid asks, keeps the current row across a sort, a filter or a reload, and sorts and filters in memory what the source
/// does not. Its constructor is internal: a source of the host's own goes to a <see cref="PagedDataGridModel{TGridItem}"/>.
/// </summary>
/// <typeparam name="TGridItem">The type of the rows. Must be a reference type.</typeparam>
public abstract partial class APagedGridModel<TGridItem> : AGridModel<TGridItem>, IDataGridModel<TGridItem>, IReloadableGridModel<TGridItem>,
        IAsyncGridModel<TGridItem>, IUpdatableModel<TGridItem>, IDisposable
    where TGridItem : class
{
    private readonly ILogger _logger;   // the derived model's, so that its lines keep the name a host filters by

    private ISortableList<TGridItem>? _pocos;
    private bool _allDataRead;
    private int _notInMemFilteredPocosCount;

    private int _currentRow;

    /// <summary>
    /// Default is false, when false paging is activated.
    /// </summary>
    public bool ReadAll { get; init; } = false;

    /// <summary>
    /// Default true that means that we try to restore the current row via its PK even if it requires extra data to be queried.
    /// </summary>
    public bool AlwaysRestoreCurrentPK { get; init; } = true;

    /// <summary>
    /// Where the paged model spills the chunks of rows it evicts from memory, as plaintext MessagePack files.
    /// Default null, meaning the OS temp directory. This makes sense only if ReadAll is false.
    /// </summary>
    public string? SpillDirectory { get; init; }

    private int _minRowsToRead = 1024;
    /// <summary>
    /// default 1024 and never less than 10, this makes sense only if ReadAll is false
    /// </summary>
    public int MinRowsToRead
    {
        get => _minRowsToRead;
        init
        {
            _minRowsToRead = Math.Max(10, value);
        }
    }

    private ReadBack? _memento;
    private int _version;

    private IReadOnlyList<SortedColumn> _sort = [];
    private bool _unsortedInMemory;   // a row set at its index, or a read that failed: the type-ahead sorts the rows read again before it searches them

    private readonly FiltersDefs _filtersDefs = new();

    /// <summary>
    /// Creates the list that holds the rows read, given a capacity hint. Without it a paged model holds them in an
    /// <see cref="OnDiskChunkedList{T}"/>, which spills to <see cref="SpillDirectory"/>, and a <see cref="ReadAll"/> one in memory.
    /// </summary>
    public Func<int, ValueTask<ISortableList<TGridItem>>>? CreateItemsListFn { get; init; }

    private bool _disposed;
    private int _reloads;   // bumped by a reload, a Dispose and each read: a read in flight that sees it change was overtaken

    /// <summary>Hosts derive from the models built on it: what they share with it is internal.</summary>
    /// <param name="logger">The derived model's.</param>
    private protected APagedGridModel(ILogger logger)
    {
        _logger = logger;
    }

    // ─────────────────────────── what the source answers ───────────────────────────

    /// <summary>One read, from what it opens to its end: a pass for each window an in-memory filter leaves short.</summary>
    private protected abstract class SourceRead : IAsyncDisposable
    {
        /// <summary>
        /// Prepares the rows from <paramref name="rowIndex"/> on, counted before the filters applied in memory, or all of them
        /// under <see cref="ReadAll"/>, and gives what reads them: fewer than <paramref name="count"/> means the end.
        /// </summary>
        /// <param name="rowIndex">The rows read before.</param>
        /// <param name="count">The rows asked for.</param>
        /// <param name="throwIfOvertaken">To call after each await.</param>
        /// <param name="ct">Cancels the read.</param>
        internal abstract Func<Task<List<TGridItem>>> Pass(int rowIndex, int count, Action throwIfOvertaken, CancellationToken ct);

        /// <summary>A row as it was read, before <see cref="RefineAsync"/> may change it.</summary>
        internal virtual void RowRead(TGridItem item)
        {
        }

        /// <summary>The row last given to <see cref="RowRead"/> is counted among those read.</summary>
        internal virtual void RowCounted()
        {
        }

        /// <summary>The row to use in place of the one read, before the filters applied in memory and again after them.</summary>
        internal virtual ValueTask<TGridItem> RefineAsync(TGridItem item, bool afterFiltering, CancellationToken ct) => ValueTask.FromResult(item);

        public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private protected abstract ValueTask<SourceRead> OpenReadAsync(CancellationToken ct);

    /// <summary>The next read starts from the first row.</summary>
    private protected virtual void QueryStarts()
    {
    }

    /// <summary>The row stored under <paramref name="pk"/>, through the filters the source applies or without them; null when there is none.</summary>
    private protected abstract ValueTask<TGridItem?> ReadItemAsync(TGridItem item, object pk, bool throughTheFilter, CancellationToken ct);

    /// <summary>Whether the filters the source applies admit the row stored under <paramref name="pk"/>.</summary>
    private protected abstract Task<bool> KeyIsInSourceAsync(object pk, CancellationToken ct);

    private protected abstract bool FiltersInTheSource();

    /// <summary>The order the source gives the rows when it sorts them by no column, without the key; null when it is not known, so that any change may move a row.</summary>
    private protected abstract ValueTask<IReadOnlyList<Func<TGridItem, object?>>?> SourceOrderAsync(CancellationToken ct);

    private protected abstract int CompareKeys(TGridItem item1, TGridItem item2);

    /// <summary>Whether the source puts nulls last going up: what is compared in memory follows it.</summary>
    private protected virtual bool SourceNullsLast => false;

    /// <summary>The column's comparer in the order the source sorts it.</summary>
    private protected virtual IComparer<object>? ComparerInSourceOrder(int columnIdx) => GetComparerForColumn(columnIdx);

    /// <summary>Before memory compares columns the source sorts: what it has to know of their order.</summary>
    private protected virtual ValueTask AskSourceOrderAsync(IEnumerable<SortedColumn> keys, CancellationToken ct) => ValueTask.CompletedTask;

    /// <summary>The rows the source puts before the value on the key, under its filters; null where that is not the count of rows to read.</summary>
    private protected virtual ValueTask<int?> RowsBeforeAsync(SortedColumn key, object? value, CancellationToken ct) => ValueTask.FromResult<int?>(null);

    /// <summary>Releases the rows read, with those spilled to disk; a subclass that holds state of its own overrides it and calls the base.</summary>
    public virtual void Dispose()
    {
        if (_logger.IsEnabled(LogLevel.Debug))
            _logger.LogDebug("Disposing: {thisType}", this.GetType());
        _disposed = true;
        if (_pocos is IDisposable disposable)
            disposable.Dispose();
        _pocos = null;
        ++_reloads;
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public abstract override Func<TGridItem, object> GetItemKeyFn();

    void IUpdatableModel<TGridItem>.Set(int index, TGridItem element)
    {
        this.Set(index, element);
    }

    void IUpdatableModel<TGridItem>.Insert(int index, TGridItem element)
    {
        this.Insert(index, element);
    }

    TGridItem IUpdatableModel<TGridItem>.Remove(int index)
    {
        return this.Remove(index);
    }

    private protected void Set(int index, TGridItem element)
    {
        _pocos![index] = element;
        ++_version;
        _unsortedInMemory = true;
    }

    private protected void Insert(int index, TGridItem element)
    {
        _pocos!.Insert(index, element);
        ++_version;
        _currentRow = index;
    }

    private protected TGridItem Remove(int index)
    {
        TGridItem res = _pocos![index];
        _pocos!.RemoveAt(index);
        ++_version;
        if (index < _currentRow || (index == _currentRow && index == _pocos.Count && _allDataRead))   // else the next row, still to read
            --_currentRow;
        return res;
    }

    /// <summary>Whether every row of the query has been read, so <c>GetRowCount</c> is the real count.</summary>
    public bool AllDataRead() => _allDataRead && _pocos != null;

    /// <summary>
    /// Calling this method ensures that all rows are read from the source.
    /// </summary>
    public async ValueTask ReadAllDataAsync(CancellationToken ct = default)
    {
        if (AllDataRead())
            return;
        await ReadRowsAsync(int.MaxValue, ct);
    }

    private protected bool HoldsRowsInMemory() => _pocos is not OnDiskChunkedList<TGridItem>;

    /// <inheritdoc/>
    public override bool RequiresFetch() => RowsReadNoSync() < RowsNoSync() || !HoldsRowsInMemory();

    // It has not been read yet, or it is on disk
    private protected bool IsToBeFetched(int rowIndex)
    {
        if (!RequiresFetch())
            return false;
        if (_pocos != null)
        {
            if (_allDataRead)
            {
                if (rowIndex >= _pocos.Count)
                    throw new ArgumentOutOfRangeException(nameof(rowIndex), $"rowIndex: {rowIndex} >= {_pocos.Count}");
                return _pocos is OnDiskChunkedList<TGridItem> cl && !cl.IsInMemory(rowIndex);
            }
            if (rowIndex != int.MaxValue && rowIndex < _pocos.Count)
            {
                return _pocos is OnDiskChunkedList<TGridItem> cl && !cl.IsInMemory(rowIndex);
            }
        }
        return true;
    }

    /// <inheritdoc/>
    public override ValueTask<int> FetchRowsAsync(int rowIndex, int count, CancellationToken ct = default) => FetchPocosAsync(rowIndex, count, ct);

    // By index into the rows read: a subclass that shows rows of its own maps its indexes in FetchRowsAsync, before calling here
    private int FetchPocos(int rowIndex, int count)
    {
        return AsyncHelper.RunSync(() => FetchPocosAsync(rowIndex, count, CancellationToken.None).AsTask());
    }

    private async ValueTask<int> FetchPocosAsync(int rowIndex, int count, CancellationToken ct)
    {
        if (rowIndex < 0 || count < 0 || rowIndex + count < 0)
            throw new ArgumentException($"Invalid parameters, rowIndex: {rowIndex} count: {count}");
        SyncRows(ct);
        if (_pocos != null)
        {
            if (_allDataRead)
            {
                if (rowIndex < _pocos.Count && _pocos is OnDiskChunkedList<TGridItem> oncl)
                    oncl.EnsureIsInMemory(rowIndex);
                return Math.Max(0, Math.Min(count, _pocos.Count - rowIndex));
            }
            // already fetched
            // to respect the "contract" we always try to fetch the next row
            if ((rowIndex + count != int.MaxValue) && (rowIndex + count + 1) <= _pocos.Count)
            {
                if (rowIndex < _pocos.Count && _pocos is OnDiskChunkedList<TGridItem> oncl)
                {
                    oncl.EnsureIsInMemory(rowIndex);
                    if (rowIndex + 1 < _pocos.Count)
                        oncl.EnsureIsInMemory(rowIndex + 1);
                }
                return count;
            }
        }
        int toBeFetched = count;
        if (_pocos != null && rowIndex >= _pocos.Count)
            toBeFetched = rowIndex - _pocos.Count + count;
        await ReadRowsAsync(toBeFetched == int.MaxValue ? toBeFetched : toBeFetched + 1, ct);
        if (rowIndex < _pocos.RequireNotNull().Count && _pocos is OnDiskChunkedList<TGridItem> cl)
            cl.EnsureIsInMemory(rowIndex);
        if ((rowIndex + count) > 0 && (rowIndex + count) <= _pocos.Count)
        {
            return count;
        }
        return Math.Max(0, _pocos.RequireNotNull().Count - rowIndex);
    }

    /// <summary>The rows read, with the sort and the filters applied.</summary>
    /// <returns>A snapshot list reflecting any sort order or filter applied, it is 
    ///   unmodifiable but can change if the backend collection changes.<br/>
    ///   Since the returned list may be backed by an <see cref="OnDiskChunkedList{T}"/> do not use .ToList(), .ToArray(), etc on the result, you
    ///   won't be able to load all data in memory.
    /// </returns>
    public sealed override IReadOnlyList<TGridItem> GetDataView()
    {
        SyncRows();
        if (_pocos == null)
            return ImmutableList<TGridItem>.Empty;
        return _pocos.AsReadOnly();
    }

    /// <inheritdoc/>
    public override void Sync()
    {
        SyncRows();
    }

    /// <inheritdoc/>
    public override int GetDataVersion()
    {
        return _version;
    }

    // The getters call this with no token and must keep doing so: a getter loading data on a cold model is
    // the contract EFCoreTests pins. FetchRowsAsync and the two searches pass theirs through, so the first
    // page's walk can be cancelled from the same token as every later page.
    /// <summary>Reads the first page when nothing is read yet, or after a reload reads back to the rows read before it and finds the current row again.</summary>
    private protected void SyncRows(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);   // a query now would fill a spill list nobody disposes
        if (_memento == null)
        {
            if (_pocos == null)
                ReadRows(MinRowsToRead, ct);
            return;
        }
        ReadBack memento = _memento.Value;
        _memento = null;
        if (memento.Size < 0)
        {
            if (_pocos == null)
                ReadRows(MinRowsToRead, ct);
            return;
        }
        // all data read means every row is here, though fewer than the memento recorded
        if (_pocos == null || (!_allDataRead && _pocos.Count < memento.Size))
        {
            ReadRows(memento.Size, ct);
        }
        int currentRow = -1;
        // try to restore the pk as current row
        if (memento.CurrentPK != null)
        {
            Func<TGridItem, object> keyFn = GetItemKeyFn();
            bool found = false;
            int idx = 0;
            foreach (TGridItem item in _pocos!)
            {
                object otherPK = keyFn.Invoke(item);
                if (Object.Equals(memento.CurrentPK, otherPK))
                {
                    currentRow = idx;
                    found = true;
                    break;
                }
                idx++;
            }
            if (!found && AlwaysRestoreCurrentPK && !_allDataRead && KeyIsInSource(memento.CurrentPK, ct))
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                    _logger.LogDebug("Querying more data to reposition the PK: {pk}", memento.CurrentPK);
                bool sortsInMemory = SortsInMemory();
                while (!found && !_allDataRead)
                {
                    ReadRows(MinRowsToRead, ct);
                    // an in-memory sort re-sorts the whole list on every fetch: the new rows can be anywhere
                    for (idx = sortsInMemory ? 0 : idx; !found && idx < _pocos.Count; idx++)
                    {
                        TGridItem item = _pocos[idx];
                        object otherPK = keyFn.Invoke(item);
                        if (Object.Equals(memento.CurrentPK, otherPK))
                        {
                            currentRow = idx;
                            found = true;
                        }
                    }
                }
            }
        }
        if (currentRow < 0)
            currentRow = memento.CurrentRow;
        if (currentRow < 0)
            return;
        currentRow = Math.Min(currentRow, _pocos!.Count - 1);
        _currentRow = currentRow;
    }

    /// <summary>
    /// Whether the key can be in the filtered source at all: false spares the walk to the end of the table that a key the filter
    /// excludes would cause. The source answers for the filters it applies; a key it admits may still be excluded by one
    /// applied in memory, and then the walk runs.
    /// </summary>
    private bool KeyIsInSource(object pk, CancellationToken ct) => AsyncHelper.RunSync(() => KeyIsInSourceAsync(pk, ct));

    /// <summary>Blocks on <see cref="ReadRowsAsync"/>.</summary>
    private protected void ReadRows(int requestedCount, CancellationToken ct = default)
    {
        AsyncHelper.RunSync(() => ReadRowsAsync(requestedCount, ct).AsTask());
    }

    /// <summary>Reads at least <paramref name="requestedCount"/> rows, never fewer than <see cref="MinRowsToRead"/>: the first ones on a new query, else those after the rows read.</summary>
    private protected async ValueTask ReadRowsAsync(int requestedCount, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (AllDataRead())
            return;
        ++_version;
        int count = Math.Max(requestedCount, MinRowsToRead);
        if (_pocos == null || ReadAll)
        {
            _filtersDefs.Sync();   // on a fresh query only: the pages appended later are counted under the same filters
            _notInMemFilteredPocosCount = 0;
            QueryStarts();
            _pocos?.Clear();   // a ReadAll query reads every row again
        }
        object? currentKey = CurrentKeyUnderASortInMemory();
        _unsortedInMemory = true;   // until the sort at the end: a read that fails keeps the rows it added, unsorted
        int rowIndex = _notInMemFilteredPocosCount;
        int fetchCount = 1;
        int added = 0;
        int reloads = ++_reloads;   // a read appends from the offset it started at: one that overtakes it ends it
        await using SourceRead source = await OpenReadAsync(ct);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            ThrowIfOvertaken();
            Func<Task<List<TGridItem>>> pass = source.Pass(rowIndex, count, ThrowIfOvertaken, ct);
            // The size is a capacity hint only
            if (_pocos == null)
            {
                ISortableList<TGridItem> pocos = (await NewRowsListAsync(Math.Min(count, MinRowsToRead))).RequireNotNull();
                if (reloads != _reloads)
                    (pocos as IDisposable)?.Dispose();
                ThrowIfOvertaken();
                _pocos = pocos;
            }
            InMemoryFilter<TGridItem> memFilter = new(this, true, _filtersDefs.Definitions);
            int read = 0;
            int filtered = 0;
            List<TGridItem> rows = await pass();
            foreach (var item in rows)
            {
                ct.ThrowIfCancellationRequested();
                ++read;
                source.RowRead(item);
                var nitem1 = await source.RefineAsync(item, afterFiltering: false, ct);
                ThrowIfOvertaken();
                if (memFilter.Includes(nitem1) || ShownDespiteTheFilter(nitem1))
                {
                    ++filtered;
                    var nitem2 = await source.RefineAsync(nitem1, afterFiltering: true, ct);
                    ThrowIfOvertaken();
                    _pocos.Add(nitem2);
                }
                _notInMemFilteredPocosCount++;
                source.RowCounted();
            }
            ThrowIfOvertaken();
            _allDataRead = ReadAll || read < count;
            if (_allDataRead && _currentRow >= _pocos.Count)
                _currentRow = _pocos.Count - 1;
            rowIndex += read;
            added += filtered;
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Fetched: {read} filtered: {filtered} total: {total}", read, filtered, _pocos.Count);
            // Exit on the rows added over all the passes, not on this pass alone: an in-memory filter that drops a few rows
            // per window would otherwise never let a single pass reach requestedCount and the loop would read on and on.
            if (_allDataRead || added >= requestedCount)
            {
                break;
            }
            fetchCount++;
            if (fetchCount >= 100 && fetchCount >= requestedCount)
                _logger.LogError("Too many fetches, filter data on the db side, {fetchCount}", fetchCount);
            else if (fetchCount >= 50)  // heuristic
                _logger.LogWarning("Too many fetches, filter data on the db side, {fetchCount}", fetchCount);
            else if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Fetching again {fetchCount}", fetchCount);
        }
        if (SortsInMemory())
        {
            await AskSourceOrderAsync(_sort.Take(KeysSortedInSource(_sort)), ct);
            ThrowIfOvertaken();
        }
        SortInMemoryFollowing(currentKey);

        // A ForceReload, a Dispose or another read during an await: the list, the offset and the current row now belong to another read
        void ThrowIfOvertaken()
        {
            if (reloads != _reloads)
                throw new OperationCanceledException("The model was reloaded or read on while this read was in flight");
        }
    }

    // An in-memory sort moves the rows read so far: the current row, if one of them, follows its key
    private object? CurrentKeyUnderASortInMemory() =>
        SortsInMemory() && _currentRow >= 0 && _currentRow < (_pocos?.Count ?? 0) ? GetItemKeyFn().Invoke(_pocos![_currentRow]) : null;

    private void SortInMemoryFollowing(object? currentKey)
    {
        ISortableList<TGridItem> pocos = _pocos!;
        SortRows(pocos);
        if (currentKey != null && Equals(GetItemKeyFn().Invoke(pocos[_currentRow]), currentKey))
            return;   // it did not move
        for (int i = 0; currentKey != null && i < pocos.Count; i++)
        {
            if (Equals(GetItemKeyFn().Invoke(pocos[i]), currentKey))
            {
                _currentRow = i;
                break;
            }
        }
    }

    // The leading keys the source sorts, up to the first it cannot; memory sorts by every key, which moves rows only among
    // those the source leaves equal on these
    private protected int KeysSortedInSource(IReadOnlyList<SortedColumn> keys)
    {
        int count = 0;
        while (count < keys.Count && GetColumnInfo(GetColumnIndex(keys[count].Name)).QueryPushDownEnabled)
            count++;
        // Under ReadAll memory sorts every row by every key: the source's order would only make a reload read them all again
        return ReadAll && count < keys.Count ? 0 : count;
    }

    private bool SortsInMemory() => KeysSortedInSource(_sort) < _sort.Count;

    private bool SortsFirstKeyInMemory() => _sort.Count > 0 && KeysSortedInSource(_sort) == 0;

    /// <summary>
    /// Sorts the specified list of items in memory by every sort key, then the key, when the source does not sort them all.
    /// </summary>
    /// <remarks>Over rows the source ordered by the leading keys it sorts, only rows equal on those move. The operation
    /// modifies the input list directly.</remarks>
    /// <param name="pocos">The list of items to be sorted in place. Must not be null.</param>
    private protected void SortRows(ISortableList<TGridItem> pocos)
    {
        _unsortedInMemory = false;
        if (SortsInMemory())
        {
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Sorting data in memory: {colNames}", string.Join(", ", _sort.Select(k => k.Name)));
            bool asc = _sort[0].Asc;   // the key follows the first key's direction, as in the query
            IComparer<TGridItem> comparer =
                Comparers.Combo(SortKeys.Comparer(this, _sort, ComparerInSourceOrder, SourceNullsLast), Comparer<TGridItem>.Create((gi1, gi2) =>
                {
                    int res = CompareKeys(gi1, gi2);
                    return asc ? res : -Math.Sign(res);   // -int.MinValue is int.MinValue
                }));
            pocos.Sort(comparer);
        }
    }

    private protected async ValueTask<ISortableList<TGridItem>> NewRowsListAsync(int size)
    {
        if (CreateItemsListFn != null)
            return await CreateItemsListFn.Invoke(size);
        if (ReadAll)
            return new SortableList<TGridItem>(size);
        int chunksInMemory = Math.Max(OnDiskChunkedList.MinChunksInMemory, 32);   // the budget data-models.md states
        int chunkSize = Math.Max(OnDiskChunkedList.MinChunkSize, MinRowsToRead);
        _logger.LogDebug("Using OnDiskChunkedList chunksInMemory: {chunksInMemory} ; chunkSize: {chunkSize}", chunksInMemory, chunkSize);
        return new OnDiskChunkedList<TGridItem>(chunksInMemory, chunkSize, SpillDirectory);
    }

    /// <summary>
    /// Used for in memory local sorting.
    /// </summary>
    protected virtual IComparer<object>? GetComparerForColumn(int columnIdx)
    {
        return PocoColumnComparer.GetComparerForColumn(GetColumn(columnIdx));
    }

    // Also for a column sorted in the source: the search on the sorted column compares in memory
    /// <inheritdoc/>
    protected override void ValidateStoredColumn(int columnIndex)
    {
        if (GetColumn(columnIndex).IsSortable())
            PocoColumnComparer.CheckCanSort(GetColumnName(columnIndex), GetColumn(columnIndex).GetValueType(), GetComparerForColumn(columnIndex));
    }

    /// <inheritdoc/>
    public override void SetCurrentRow(int rowIndex)
    {
        SyncRows();
        if (rowIndex == _currentRow)
            return;
        if (IsCurrentRowFrozen())
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        int rowCount = GetRowCount();
        if (rowIndex < -1 || rowIndex >= rowCount)
            throw new ArgumentOutOfRangeException(nameof(rowIndex), $"Row index {rowIndex} out of range: {rowCount}");
        _currentRow = rowIndex;
        FireModelChanged(GridModelChangeType.Other);
    }

    /// <inheritdoc/>
    public override int GetCurrentRow()
    {
        SyncRows();
        return _currentRow;
    }

    /// <inheritdoc/>
    public override TGridItem? GetCurrentItem()
    {
        int idx = GetCurrentRow();
        if (idx < 0)
            return default;
        if (idx >= GetCurrentRowCount() && idx < GetRowCount())
        {
            // Past the loaded rows: a paged model whose total is still unknown accepts any current row. Fetching up to it
            // either loads it or finds the end, and finding the end clamps the current row, so re-read it.
            FetchPocos(idx, 1);
            idx = GetCurrentRow();
            if (idx < 0 || idx >= GetCurrentRowCount())
                return default;
        }
        return GetItem(idx);
    }

    /// <inheritdoc/>
    public override TGridItem GetItem(int rowIndex)
    {
        SyncRows();
        if (IsToBeFetched(rowIndex))
        {
            if (FetchPocos(rowIndex, 1) < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(rowIndex), $"rowIndex: {rowIndex} size: {_pocos?.Count}");
            }
        }
        return _pocos![rowIndex];
    }

    /// <inheritdoc/>
    public override sealed int GetCurrentRowCount()
    {
        SyncRows();
        return RowsReadNoSync();
    }

    private protected virtual int RowsReadNoSync() => _pocos?.Count ?? 0;

    /// <inheritdoc/>
    public override sealed int GetRowCount()
    {
        SyncRows();
        return RowsNoSync();
    }

    // int.MaxValue until every row is read
    private protected virtual int RowsNoSync() => _pocos == null || !_allDataRead ? int.MaxValue : _pocos.Count;

    /// <inheritdoc/>
    public bool IsFilterable()
    {
        return true;
    }

    /// <inheritdoc/>
    public void ApplyFilters(IEnumerable<KeyValuePair<string, AFilterDef>> filters)
    {
        if (IsCurrentRowFrozen())
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        var checkedFilters = CheckFilterColumns(filters);
        _memento ??= CreateReadBack();   // under the current filters
        _filtersDefs.Clear();
        foreach (var entry in checkedFilters)
        {
            _filtersDefs.Add(entry.Key, entry.Value.Clone());
        }
        ForceReload(true);
    }

    /// <summary>
    /// Like <see cref="DataGridModel{TGridItem}.RemoveColumn"/>: a sort or a filter on the removed column would otherwise
    /// be composed into the next query and fail there.
    /// </summary>
    public override IColumn<TGridItem>? RemoveColumn(string columnName)
    {
        bool sorted = _sort.Any(k => k.Name == columnName);
        bool changed = sorted || _filtersDefs.Definitions.ContainsKey(columnName);
        if (changed && IsCurrentRowFrozen())
            // before anything changes: ForceReload would refuse it anyway
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        if (changed)
            _memento ??= CreateReadBack();   // while the column can still be queried
        IColumn<TGridItem>? res = base.RemoveColumn(columnName);
        if (res == null)
            return null;
        if (sorted)
            _sort = [.. _sort.Where(k => k.Name != columnName)];
        _filtersDefs.Remove(columnName);
        if (changed)
            ForceReload(true);
        return res;
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, AFilterDef> GetFilters()
    {
        return _filtersDefs.Definitions;
    }

    /// <inheritdoc/>
    public bool IsFiltered()
    {
        return _filtersDefs.IsFiltered();
    }

    /// <inheritdoc/>
    public bool IsSortable()
    {
        return true;
    }

    /// <inheritdoc/>
    public void SetSortedColumn(string? columnName, bool ascending)
    {
        SetSortedColumns(columnName == null ? [] : [new(columnName, ascending)]);
    }

    /// <inheritdoc/>
    public IReadOnlyList<SortedColumn> GetSortedColumns() => _sort;

    /// <inheritdoc/>
    /// <remarks>Paged, the source sorts the leading <c>EFProperty</c> columns, up to the first that is not, over the whole
    /// table, and the rest are sorted in memory, among the rows read; under <see cref="ReadAll"/> one that is not sorts them
    /// all in memory.</remarks>
    public void SetSortedColumns(IEnumerable<SortedColumn> columns)
    {
        IReadOnlyList<SortedColumn> keys = [.. columns];
        if (keys.SequenceEqual(_sort))
            return;
        if (IsCurrentRowFrozen())
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        keys = SortKeys.Checked(this, keys, GetComparerForColumn);
        _memento ??= CreateReadBack();   // under the current order: it may have to fetch the current row
        _sort = keys;
        if (!ReadAll && SortsInMemory())
            _logger.LogWarning("Sorting {colNames} in memory: only the rows read so far are sorted by them, and they are sorted again as more are read. Give each sorted column an EFProperty expression, or set ReadAll", string.Join(", ", keys.Skip(KeysSortedInSource(keys)).Select(k => k.Name)));
        ForceReload(true);
    }

    /// <inheritdoc/>
    public bool IsMultiSortable() => true;

    /// <inheritdoc/>
    /// <remarks>A key after those the source sorts, until the last row is read; never under <see cref="ReadAll"/>.</remarks>
    /// <exception cref="ArgumentException">A key names no column of the model.</exception>
    public bool IsSortedAmongRowsRead(IReadOnlyList<SortedColumn> keys, string columnName)
    {
        foreach (SortedColumn key in keys)
        {
            if (GetColumnIndex(key.Name) < 0)
                throw new ArgumentException($"Column not found: {key.Name}", nameof(keys));
        }
        if (ReadAll || _allDataRead)
            return false;
        int pos = keys.ToList().FindIndex(k => k.Name == columnName);
        return pos >= 0 && pos >= KeysSortedInSource(keys);
    }

    /// <inheritdoc/>
    public async ValueTask<int> SearchOnSortedColumnAsync(object? value, CancellationToken ct = default)
    {
        if (IsCurrentRowFrozen())
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        if (_sort.Count == 0)
            throw new InvalidOperationException($"No sorted column");
        await AskSourceOrderAsync(_sort.Take(SortsInMemory() ? KeysSortedInSource(_sort) : 1), ct);
        SyncRows(ct);
        if (_unsortedInMemory && SortsInMemory())
        {
            SortInMemoryFollowing(CurrentKeyUnderASortInMemory());
            ++_version;
        }
        // on the first key: the rows are in its order whatever the later keys
        int colIdx = GetColumnIndex(_sort[0].Name);
        bool asc = _sort[0].Asc;
        var comparator = ComparerInSourceOrder(colIdx);
        double multiplier = 1.0;
        bool counted = false;
        while (true)
        {
            var data = GetDataView();
            int res = PocoColumnComparer.BinarySearch(data, this, colIdx, value, asc, comparator, SourceNullsLast);
            // ~res is the insertion point: before a loaded row means final; a first key sorted in memory covers only the rows read
            if (res >= 0 || ~res < data.Count || _allDataRead || SortsFirstKeyInMemory())
                return res;
            // Beyond the rows read: one read up to the first row the source puts at or after the value, where reading on would
            // take a query per window. Memory compares again, so a value it places further on reads on from there.
            if (!counted && await RowsBeforeAsync(_sort[0], value, ct) is { } before && before >= _notInMemFilteredPocosCount)
            {
                counted = true;
                await FetchPocosAsync(data.Count, before + 1 - _notInMemFilteredPocosCount, ct);
                continue;
            }
            counted = true;
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Fetching rows because of incomplete search {size}. ", data.Count);
            await FetchPocosAsync(data.Count, (int)(MinRowsToRead * multiplier), ct);
            if (multiplier < 4)
                multiplier += 0.5;  // If still not found we progressively load more data
        }
    }

    /// <inheritdoc/>
    public bool CanSearchOnSortedColumn()
    {
        return true;
    }

    /// <inheritdoc/>
    public async ValueTask<int> ContainsSearchAsync(string columnName, string value, bool forward, int startFrom, CancellationToken ct = default)
    {
        if (IsCurrentRowFrozen())
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        int colIdx = GetColumnIndex(columnName);
        if (colIdx < 0)
            throw new ArgumentException($"Column not found: {columnName}");
        SyncRows(ct);
        if (!forward && !_allDataRead && startFrom >= GetDataView().Count)   // a backward search from a row not read reads up to its start
            await FetchPocosAsync(GetDataView().Count, Math.Min(startFrom, int.MaxValue - 1) + 1 - GetDataView().Count, ct);
        double multiplier = 1.0;
        while (true)
        {
            var data = GetDataView();
            int res = PocoColumnComparer.ContainsSearch(data, this, colIdx, value, forward, startFrom);
            // Rows are loaded from the beginning, so everything before startFrom is already here: a backward miss is final.
            if (res >= 0 || _allDataRead || !forward)
                return res;
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Fetching rows because of incomplete search {size}. ", data.Count);
            if (!SortsInMemory())
                startFrom = Math.Max(startFrom, data.Count);   // else the rows a fetch adds can land before those searched: scan again from the start
            await FetchPocosAsync(data.Count, (int)(MinRowsToRead * multiplier), ct);
            if (multiplier < 4)
                multiplier += 0.5;  // If still not found we progressively load more data
        }
    }

    /// <inheritdoc/>
    public bool CanDoContainsSearch()
    {
        return true;
    }

    /// <inheritdoc/>
    public virtual void ForceReload(bool restoreCurrentRow)
    {
        if (IsCurrentRowFrozen())
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        if (restoreCurrentRow)
        {
            if (_memento == null)
                _memento = CreateReadBack();
        }
        else
            _memento = null;
        if (_pocos is IDisposable disposable)
            disposable.Dispose();
        _pocos = null;
        ++_reloads;   // after CreateReadBack, whose own fetch must not be cut off
        _allDataRead = false;
        _currentRow = -1;
    }

    /// <inheritdoc/>
    public virtual ValueTask<bool> ReloadItemAsync(int rowIndex, CancellationToken ct = default) =>
        ReloadItemAsync(rowIndex, GetItemKeyFn().Invoke(GetItem(rowIndex)), ct);

    /// <summary>
    /// Reloads the row stored under <paramref name="pk"/> into <paramref name="rowIndex"/>.
    /// <see cref="ReloadItemAsync(int, CancellationToken)"/> passes the row's own key; a cancelled edit of key members passes
    /// the key the row had when the edit started. Override this one to hook every reload of a single row.<br/>
    /// A row the filter the source applies no longer admits leaves the list, as a deleted one does. A row whose value in the
    /// order the source pages by changed is put in its place by a new query, <see cref="ForceReload"/> restoring the current
    /// row; if a filter applied in memory now excludes it, it leaves the list first, and the current row goes to the next one.
    /// </summary>
    /// <exception cref="OperationCanceledException">A sort, a filter or a reload while the row was read again: the list it was
    /// read for is gone, and the new one reads the row anew.</exception>
    // In the same class as the overload above: declared in a derived one, it would take a call that passes a token as its key
    protected internal virtual async ValueTask<bool> ReloadItemAsync(int rowIndex, object pk, CancellationToken ct = default)
    {
        if (IsCurrentRowFrozen())
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        TGridItem item = GetItem(rowIndex);
        int reloads = ReloadsSoFar();
        object?[]? orderBefore = await PagingOrderValuesAsync(item, ct);
        TGridItem? nitem = await ReadItemAsync(item, pk, throughTheFilter: true, ct);
        ThrowIfReloadOvertaken(reloads);
        if (nitem == null)
        {
            Remove(rowIndex);
            LeftTheRowsRead();
            return false;
        }
        if (MovedInTheOrder(orderBefore, await PagingOrderValuesAsync(nitem, ct)))
        {
            ThrowIfReloadOvertaken(reloads);
            // The new query drops a row a filter applied in memory excludes, and the restore would read on looking for it
            bool dropped = !PassesTheMemoryFilters(nitem);
            if (dropped)
            {
                bool lastReadCurrent = rowIndex == _currentRow && rowIndex == _pocos!.Count - 1 && !_allDataRead;
                Remove(rowIndex);
                if (lastReadCurrent)   // the next row is not read yet, and a key restore would land on the one before
                    _memento = new ReadBack(rowIndex + 1, rowIndex, null);
            }
            ForceReload(true);
            return !dropped;
        }
        ThrowIfReloadOvertaken(reloads);
        Set(rowIndex, nitem);
        return true;
    }

    // A ForceReload, a Dispose or a read while a single-row reload awaited: its row index belongs to another list
    private protected int ReloadsSoFar() => _reloads;

    private protected void ThrowIfReloadOvertaken(int reloads)
    {
        if (reloads != _reloads)
            throw new OperationCanceledException("The model was reloaded or read on while this row was read again");
    }

    private protected bool PassesTheMemoryFilters(TGridItem item) => new InMemoryFilter<TGridItem>(this, true, _filtersDefs.Definitions).Includes(item);

    // A row read, deleted or taken out of the filter the source applies: the rows after it moved up one, and so must the paging offset
    private protected void LeftTheRowsRead() => _notInMemFilteredPocosCount--;

    // Asked for each row read that a filter applied in memory excludes
    private protected virtual bool ShownDespiteTheFilter(TGridItem item) => false;

    /// <summary>
    /// The values the source pages by: the keys it sorts, or else the source's own order, then the key.
    /// </summary>
    /// <returns>null when that order reads more than the row's own members, so that any change may move the row.</returns>
    private protected async ValueTask<object?[]?> PagingOrderValuesAsync(TGridItem item, CancellationToken ct = default)
    {
        List<object?> values = new(_sort.Count + 2);
        int inSource = KeysSortedInSource(_sort);
        if (inSource > 0)
        {
            foreach (SortedColumn key in _sort.Take(inSource))
                values.Add(GetColumnInfo(GetColumnIndex(key.Name)).Property.GetterFunc(item));
        }
        else
        {
            if (await SourceOrderAsync(ct) is not { } baseOrder)
                return null;
            foreach (Func<TGridItem, object?> getter in baseOrder)
                values.Add(getter(item));
        }
        values.Add(GetItemKeyFn().Invoke(item));
        return values.ToArray();
    }

    private protected static bool MovedInTheOrder(object?[]? before, object?[]? after) =>
        before == null || after == null || !before.SequenceEqual(after);

    void IUpdatableModel<TGridItem>.FireModelChanged(GridModelChangeType changeType)
    {
        FireModelChanged(changeType);
    }

    /// <summary>Records how many rows are read and the current row with its key, reading up to the current row first when it lies beyond them.</summary>
    private protected ReadBack CreateReadBack()
    {
        if (_pocos != null && _currentRow >= _pocos.Count && !_allDataRead)
            FetchPocos(_currentRow, 1);   // the current row may lie past the loaded window; its key is what finds it again
        int size = _pocos == null ? -1 : _pocos.Count;
        object? currentPK = _currentRow >= 0 && _currentRow < size ? GetItemKeyFn().Invoke(_pocos![_currentRow]) : null;
        // one row more when every row is read, so that the reload finds the end again
        return new ReadBack(_allDataRead && size >= 0 ? size + 1 : size, _currentRow, currentPK);
    }

    /// <summary>What a reload reads back to and restores.</summary>
    /// <param name="Size">The rows a reload reads back to: those read, and one more when every row was, so that it finds the
    /// end again; -1 when none were.</param>
    /// <param name="CurrentRow">The index of the current row.</param>
    /// <param name="CurrentPK">The key of the current row; null when there was none.</param>
    private protected readonly record struct ReadBack(int Size, int CurrentRow, object? CurrentPK);
}
