namespace Glazor.Grds.Mdls;

public abstract partial class APagedGridModel<TGridItem>
{
    /// <summary>
    /// What an editable paged model adds to its base: the edit or the insert pending, and the rows kept shown although the filter
    /// excludes them. The model's own overrides call it.
    /// </summary>
    private protected sealed class Editing
    {
        private readonly APagedGridModel<TGridItem> _model;
        private readonly EditSupport<TGridItem> _support;

        // Rows shown although the filter excludes them, by key, until the next query. True when the source still counts the row
        // among those read, because only a filter applied in memory excludes it
        private readonly Dictionary<object, bool> _pinned = new();

        // The form changes the item itself, so what the reload compares with is taken when the edit starts
        private (TGridItem Item, object Key, object?[]? Order)? _editStart;

        internal Editing(APagedGridModel<TGridItem> model)
        {
            _model = model;
            // While the key is unchanged the public overload reloads the row, and an override of it runs
            _support = new(async (idx, key, ct) => await (key == null || Equals(key, KeyOf(model.GetItem(idx)))
                    ? model.ReloadItemAsync(idx, ct) : model.ReloadItemAsync(idx, key, ct)),
                InsertPostedAsync,
                model);
        }

        internal bool IsEditPending() => _support.IsEditPending();

        internal bool IsInsertPending() => _support.IsInsertPending();

        internal ValueTask CancelAsync(CancellationToken ct) => _support.CancelAsync(ct);

        internal ValueTask PostAsync(CancellationToken ct) => _support.PostAsync(ct);

        internal ValueTask<TGridItem> InsertAsync(TGridItem newItemProto, bool afterCurrentRow) => _support.InsertAsync(newItemProto, afterCurrentRow);

        internal async ValueTask<TGridItem> EditAsync()
        {
            // Read before the edit starts: a base query that throws here leaves nothing pending
            object?[]? order = _model.GetCurrentItem() is { } current ? await _model.PagingOrderValuesAsync(current) : null;
            TGridItem item = await _support.EditAsync();
            _editStart = (item, KeyOf(item), order);
            return item;
        }

        // The row being inserted is not in the list: EditSupport maps the rows the grid sees to the rows the list holds
        internal int CountWithPending(int count) => _support.CountWithPending(count);

        internal bool IsPendingRow(int rowIndex) => _support.IsPendingRow(rowIndex);

        internal TGridItem? InsertingItem() => _support.InsertingItem();

        internal int BackingIndex(int rowIndex) => _support.BackingIndex(rowIndex);

        internal bool IsPendingItem(TGridItem item) => _support.IsPendingItem(item);

        internal int InsertRow() => _support.InsertRow();

        internal int CurrentRow(int baseCurrentRow) => _support.CurrentRow(baseCurrentRow);

        /// <summary>The fetch while an insert is pending.</summary>
        internal async ValueTask<int> FetchRowsAsync(int rowIndex, int count, CancellationToken ct)
        {
            // The pending row is not in the backing list: ask for one row less when the window covers it, and count it in the answer
            int insertRow = _support.InsertRow();
            bool covered = rowIndex <= insertRow && insertRow < rowIndex + count;
            int baseIndex = rowIndex > insertRow ? rowIndex - 1 : rowIndex;
            int baseCount = covered ? count - 1 : count;
            int fetched = baseCount > 0 ? await _model.FetchPocosAsync(baseIndex, baseCount, ct) : 0;
            return fetched + (covered ? 1 : 0);
        }

        internal bool IsPinned(TGridItem item) => _pinned.Count > 0 && _pinned.ContainsKey(KeyOf(item));

        /// <summary>A new query drops the rows the filter excludes.</summary>
        internal void Unpin() => _pinned.Clear();

        /// <summary>
        /// A row the filter no longer admits stays shown where it was, pinned until the next query. A new query puts in its place a
        /// row whose value in the order the source pages by changed, and a pinned one the filter the source applies admits again.
        /// </summary>
        internal async ValueTask<bool> ReloadItemAsync(int rowIndex, object pk, CancellationToken ct)
        {
            if (_model.IsCurrentRowFrozen())
                throw new InvalidOperationException("A pending edit or insert holds the current row");
            TGridItem item = _model.GetItem(rowIndex);
            int reloads = _model.ReloadsSoFar();
            // by key too: a row read back from disk during the edit is a copy of the edited item
            (TGridItem Item, object Key, object?[]? Order) start = _editStart is { } editStart
                    && (ReferenceEquals(editStart.Item, item) || Equals(editStart.Key, KeyOf(item)))
                ? editStart : (item, KeyOf(item), await _model.PagingOrderValuesAsync(item, ct));
            _editStart = null;
            bool counted = !_pinned.TryGetValue(start.Key, out bool pinnedInTheQuery) || pinnedInTheQuery;   // among the rows the offset counts
            TGridItem? nitem = await _model.ReadItemAsync(item, pk, throughTheFilter: true, ct);
            _pinned.Remove(start.Key);   // after the query: one that fails leaves the row as the offset counts it
            _model.ThrowIfReloadOvertaken(reloads);
            if (nitem != null)
            {
                if (!counted || MovedInTheOrder(start.Order, await _model.PagingOrderValuesAsync(nitem, ct)))
                {
                    _model.ForceReload(true);
                    if (!_model.PassesTheMemoryFilters(nitem))
                        _pinned[KeyOf(nitem)] = true;
                    return true;
                }
                _model.ThrowIfReloadOvertaken(reloads);
                _model.Set(rowIndex, nitem);
                if (!_model.PassesTheMemoryFilters(nitem))
                    _pinned[KeyOf(nitem)] = true;
                return true;
            }
            // Deleted, or out of the filter the source applies: no longer among the rows read either way
            if (counted)
                _model.LeftTheRowsRead();
            _pinned[start.Key] = false;   // no longer counted, also if the query below fails
            TGridItem? shown = _model.FiltersInTheSource() ? await _model.ReadItemAsync(item, pk, throughTheFilter: false, ct) : default;
            _model.ThrowIfReloadOvertaken(reloads);
            if (shown == null)
            {
                _model.Remove(rowIndex);
                return false;
            }
            _model.Set(rowIndex, shown);
            _pinned[KeyOf(shown)] = false;
            return true;
        }

        // A new row the filter the source applies excludes stays where it was inserted; any other takes its place in a new query
        private async ValueTask InsertPostedAsync(TGridItem newItem, CancellationToken ct)
        {
            object key = KeyOf(newItem);
            if (_model.FiltersInTheSource())
            {
                if (await _model.ReadItemAsync(newItem, key, throughTheFilter: true, ct) == null)
                {
                    TGridItem? shown = await _model.ReadItemAsync(newItem, key, throughTheFilter: false, ct);
                    int rowIndex = _model.RowIndexOf(newItem);
                    if (shown != null && rowIndex >= 0)
                    {
                        _model.Set(rowIndex, shown);
                        _pinned[KeyOf(shown)] = false;   // never among the rows read
                        return;
                    }
                }
            }
            _model.ForceReload(true);
            _pinned[key] = true;   // a filter applied in memory may read what the source's refining supplies, which the posted item lacks
        }

        private object KeyOf(TGridItem item) => _model.GetItemKeyFn().Invoke(item);
    }
}
