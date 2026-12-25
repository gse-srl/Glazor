using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.EntityFrameworkCore;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// Provides an editable data grid model for Entity Framework-backed collections, supporting row editing and insertion
/// operations.
/// </summary>
/// <remarks>This class extends the base EF data grid model to enable editing and inserting rows within the grid.
/// It manages edit and insert states, ensuring that only one edit or insert operation is pending at a time. Use this
/// model when you need to allow users to modify or add items directly in a data grid bound to an Entity Framework data
/// source.</remarks>
/// <typeparam name="TDbContext">The EF Core context type the model queries through <c>DbContextFactory</c>.</typeparam>
/// <typeparam name="TGridItem">The type of items displayed and managed in the data grid. Must be a reference type.</typeparam>
public class EditableEFDataGridModel<TDbContext, TGridItem> : EFDataGridModel<TDbContext, TGridItem>, IEditableDataGridModel<TGridItem> 
    where TDbContext : DbContext where TGridItem : class
{
    private readonly Editing _editing;

    /// <summary>A model with no filter and nothing being edited; set up as <see cref="EFDataGridModel{TDbContext, TGridItem}"/> is.</summary>
    public EditableEFDataGridModel()
    {
        _editing = new(this);
    }

    /// <inheritdoc/>
    public async ValueTask CancelAsync(CancellationToken ct = default)
    {
        await _editing.CancelAsync(ct);
    }

    /// <inheritdoc/>
    public async ValueTask<TGridItem> EditAsync()
    {
        if (!IsCurrentRowEditable())
            throw new InvalidOperationException("The current row is not editable");
        return await _editing.EditAsync();
    }

    /// <inheritdoc/>
    public override void ForceReload(bool restoreCurrentRow)
    {
        base.ForceReload(restoreCurrentRow);
        _editing.Unpin();
    }

    private protected override bool ShownDespiteTheFilter(TGridItem item) => _editing.IsPinned(item);

    /// <summary>
    /// A row the filter no longer admits stays shown where it was, pinned until the next query. A new query puts in its place a
    /// row whose value in the order the database pages by changed, and a pinned one the filter the database applies admits again.
    /// </summary>
    protected internal override ValueTask<bool> ReloadItemAsync(int rowIndex, object pk, CancellationToken ct = default) => _editing.ReloadItemAsync(rowIndex, pk, ct);

    /// <inheritdoc/>
    public async ValueTask<TGridItem> InsertAsync(TGridItem newItemProto, bool afterCurrentRow)
    {
        return await _editing.InsertAsync(newItemProto, afterCurrentRow);
    }

    /// <inheritdoc/>
    public async ValueTask PostAsync(CancellationToken ct = default)
    {
        await _editing.PostAsync(ct);
    }

    /// <inheritdoc/>
    public virtual bool IsEditPending()
    {
        return _editing.IsEditPending();
    }

    /// <inheritdoc/>
    public virtual bool IsInsertPending()
    {
        return _editing.IsInsertPending();
    }

    // The row being inserted is not in the list: _editing maps the rows the grid sees to the rows the list holds
    /// <inheritdoc/>
    protected override int GetCurrentRowCountNoSync() => _editing.CountWithPending(base.GetCurrentRowCountNoSync());

    /// <inheritdoc/>
    public override TGridItem GetItem(int rowIndex)
        => _editing.IsPendingRow(rowIndex) ? _editing.InsertingItem().RequireNotNull() : base.GetItem(_editing.BackingIndex(rowIndex));

    /// <inheritdoc/>
    protected override int GetRowCountNoSync() => _editing.CountWithPending(base.GetRowCountNoSync());

    /// <inheritdoc/>
    public override async ValueTask<int> FetchRowsAsync(int rowIndex, int count, CancellationToken ct = default)
    {
        return IsInsertPending() && count >= 0 ? await _editing.FetchRowsAsync(rowIndex, count, ct) : await base.FetchRowsAsync(rowIndex, count, ct);
    }

    /// <inheritdoc/>
    public virtual bool IsCurrentRowEditable()
    {
        return true;
    }

    /// <inheritdoc/>
    public override bool IsCurrentRowFrozen()
    {
        return IsEditPending() || IsInsertPending() || base.IsCurrentRowFrozen();
    }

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
