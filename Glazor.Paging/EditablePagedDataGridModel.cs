using Glazor.Misc;

namespace Glazor.Grds.Mdls;

/// <summary>
/// A <see cref="PagedDataGridModel{TGridItem}"/> whose rows can be edited and inserted, one at a time. The host saves the row,
/// then calls <see cref="PostAsync"/>, which reads it again from the source.
/// </summary>
/// <typeparam name="TGridItem">The type of the rows. Must be a reference type.</typeparam>
public class EditablePagedDataGridModel<TGridItem> : PagedDataGridModel<TGridItem>, IEditableDataGridModel<TGridItem> where TGridItem : class
{
    private readonly Editing _editing;

    /// <summary>A model with nothing read yet and nothing being edited.</summary>
    public EditablePagedDataGridModel()
    {
        _editing = new(this);
    }

    /// <inheritdoc/>
    public virtual bool IsCurrentRowEditable() => true;

    /// <inheritdoc/>
    public virtual bool IsEditPending() => _editing.IsEditPending();

    /// <inheritdoc/>
    public virtual bool IsInsertPending() => _editing.IsInsertPending();

    /// <inheritdoc/>
    public async ValueTask<TGridItem> EditAsync()
    {
        if (!IsCurrentRowEditable())
            throw new InvalidOperationException("The current row is not editable");
        return await _editing.EditAsync();
    }

    /// <inheritdoc/>
    public ValueTask<TGridItem> InsertAsync(TGridItem newItemProto, bool afterCurrentRow) => _editing.InsertAsync(newItemProto, afterCurrentRow);

    /// <inheritdoc/>
    public ValueTask CancelAsync(CancellationToken ct = default) => _editing.CancelAsync(ct);

    /// <inheritdoc/>
    public ValueTask PostAsync(CancellationToken ct = default) => _editing.PostAsync(ct);

    /// <inheritdoc/>
    public override void ForceReload(bool restoreCurrentRow)
    {
        base.ForceReload(restoreCurrentRow);
        _editing.Unpin();
    }

    private protected override bool ShownDespiteTheFilter(TGridItem item) => _editing.IsPinned(item);

    /// <summary>
    /// A row the filter no longer admits stays shown where it was, pinned until the next query. A new query puts in its place a
    /// row whose value in the order the source pages by changed, and a pinned one the filter the source applies admits again.
    /// </summary>
    protected internal override ValueTask<bool> ReloadItemAsync(int rowIndex, object pk, CancellationToken ct = default) => _editing.ReloadItemAsync(rowIndex, pk, ct);

    // The row being inserted is not in the list: _editing maps the rows the grid sees to the rows the list holds
    private protected override int RowsReadNoSync() => _editing.CountWithPending(base.RowsReadNoSync());

    private protected override int RowsNoSync() => _editing.CountWithPending(base.RowsNoSync());

    /// <inheritdoc/>
    public override TGridItem GetItem(int rowIndex)
        => _editing.IsPendingRow(rowIndex) ? _editing.InsertingItem().RequireNotNull() : base.GetItem(_editing.BackingIndex(rowIndex));

    /// <inheritdoc/>
    public override ValueTask<int> FetchRowsAsync(int rowIndex, int count, CancellationToken ct = default) =>
        IsInsertPending() && count >= 0 ? _editing.FetchRowsAsync(rowIndex, count, ct) : base.FetchRowsAsync(rowIndex, count, ct);

    /// <inheritdoc/>
    public override bool IsCurrentRowFrozen() => IsEditPending() || IsInsertPending() || base.IsCurrentRowFrozen();

    /// <inheritdoc/>
    public override int RowIndexOf(TGridItem item) => _editing.IsPendingItem(item) ? _editing.InsertRow() : base.RowIndexOf(item);

    /// <inheritdoc/>
    public override int GetCurrentRow() => _editing.CurrentRow(base.GetCurrentRow());

    /// <inheritdoc/>
    public override void SetCurrentRow(int rowIndex)
    {
        if (IsCurrentRowFrozen() && rowIndex != GetCurrentRow())
            throw new InvalidOperationException("A pending edit or insert holds the current row");
        if (!IsInsertPending())
            base.SetCurrentRow(rowIndex);
    }
}
