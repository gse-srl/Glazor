using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace Glazor.Grds;

/// <summary>
/// Glazor's data grid: one page of rows at a time over an <see cref="Mdls.IDataGridModel{TGridItem}"/>, with per-column
/// filters, sort, a layout the user arranges and a <see cref="Memento"/> to persist them. Its columns are
/// <see cref="GridColumn{TGridItem, VT}"/> components in its markup, or columns the model declares in code. See docs/grigliaria.md.
/// </summary>
[CascadingTypeParameter(nameof(TGridItem))]
public partial class Grigliaria<TGridItem> : ADataGrid<TGridItem>, IGrigliaria<TGridItem>
{
    [Inject] private ILogger<Grigliaria<TGridItem>> Logger { get; init; } = null!;

    /// <summary>The row source. See docs/data-models.md.</summary>
    [Parameter, EditorRequired]
    public IDataGridModel<TGridItem> Model { get; set; } = null!;

    /// <inheritdoc/>
    public override IDataGridModel<TGridItem> GetModel() => Model;

    /// <inheritdoc/>
    protected override void OnParametersSet()
    {
        Model.RequireNotNull();   // named, as the wrapper grids do: AGrid tolerates a null model
        base.OnParametersSet();
    }

    /// <summary>
    /// Each row has td that shows the current state of the row itself, ie. if it is the current one, if it is in edit, ..., use this to
    /// replace how it is drawn.
    /// </summary>
    [Parameter]
    public RenderFragment<IGrigliaria<TGridItem>.RowHeadingTemplateParam>? RowHeadingTemplate { get; set; }

    /// <summary>
    /// Use this to replace how a cell with data is drawn.
    /// </summary>
    [Parameter]
    public RenderFragment<IGrigliaria<TGridItem>.CellTemplateParam>? CellTemplate { get; set; }

    /// <summary>
    /// A row was double-clicked; not raised when the grid edits in place, where a double-click edits the row.
    /// ColIdx is set only if IsCellCursorEnabled().
    /// </summary>
    [Parameter]
    public EventCallback<DblClickEvent> OnDblClick { get; set; }

    /// <summary>The <c>GridColumn</c> and <c>EnrichGridColumn</c> declarations, directly or under <c>@if</c> and <c>@foreach</c>, not inside components of the host's own.</summary>
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    /// <summary>The outer element, whose height the vertical resizer measures.</summary>
    protected ElementReference vertHeightRef;
    /// <summary>The focusable element that takes the grid's keys and touch scrolling.</summary>
    protected ElementReference mainDivRef;
    /// <summary>The table body, whose drawn size sets the page size and the columns that fit.</summary>
    protected ElementReference bodyRef;
    /// <summary>The table head, whose cells a column drag moves.</summary>
    protected ElementReference headRef;

    // A drop arriving after an edit started, or the drag turned off, changes nothing
    private void ColumnDropped(ColumnDrag.DropEvent drop)
    {
        if (IsColumnDragActive())
            MoveColumnToShow(drop.ColumnName, drop.InsertIdx);
    }

    // The list of a filter dialog whose values are being read, which its MultiSelGrid wraps
    private static bool IsLoading(IGridModel<TGridItem> model) =>
        model is IWrapsHostModel<TGridItem> { HostModel: NotFilterableModel<TGridItem> { Loading: true } };

    private bool IsColumnSizingActive() => Layoutable && ColumnResizeEnabled && ShowHeader && !Model.IsCurrentRowFrozen();

    // While a border is dragged the column is shown at the size the pointer asks for, measured, as the widths the script sends
    // are, against the drag's start: measured against each step's own result, a window that refills would bounce the size back
    // and forth. A drag after an edit started, or on a column that left the view, changes nothing
    private void PreviewColumnSize(ColumnSizer.SizeEvent sized)
    {
        if (!IsColumnSizingActive() || sized.OldWidth <= 0 || !GetShownColumns().Contains(sized.ColumnName)
            || _sizePreview != null && _sizePreview.Column != sized.ColumnName)
            return;
        int shown = GetColumn(Model.GetColumnIndex(sized.ColumnName)).GetPreferredSize();
        SizePreview start = _sizePreview ?? new(sized.ColumnName, shown, GetDeltaColIdx(), shown,
            GetShownColumns().Sum(name => Math.Max(0, GetColumn(Model.GetColumnIndex(name)).GetPreferredSize())),
            GetShownColumns().Count() == GetColumnsToShow().Count());
        if (start.StartSize < 1)
            return;
        int newSize = SizeAfterDrag(start.StartSize, start.StartShownSum, sized.NewWidth / sized.OldWidth, GetHorzDisplayedUnits(),
            start.StartAllShown);
        if (newSize == shown)
            return;
        _sizePreview = start with { Size = newSize };
        EnsureColumnIsShown(sized.ColumnName);   // a wider column could leave the window it was the last of
        StateHasChanged();
    }

    // The release keeps the size shown, as a layout change; back at the size it started from, nothing changes
    private void CommitColumnSize(string columnName)
    {
        if (_sizePreview == null || _sizePreview.Column != columnName)
            return;
        if (!IsColumnSizingActive() || !GetColumnsToShow().Contains(columnName))
        {
            CancelColumnSize(columnName);
            return;
        }
        SizePreview preview = _sizePreview;
        _sizePreview = null;
        if (GetColumn(Model.GetColumnIndex(columnName)).GetPreferredSize() == preview.Size)
        {
            ScrollToCol(preview.DeltaIdx);
            StateHasChanged();
            return;
        }
        SetPreferredSize(columnName, preview.Size);
        EnsureColumnIsShown(columnName);
    }

    // Esc puts back the size and the columns in view the drag started from
    private void CancelColumnSize(string columnName)
    {
        if (_sizePreview == null || _sizePreview.Column != columnName)
            return;
        int deltaIdx = _sizePreview.DeltaIdx;
        _sizePreview = null;
        ScrollToCol(deltaIdx);
        StateHasChanged();
    }

    // A preview the script did not end, as when an edit starts or the column leaves mid-drag, goes at the next render
    private void DropStaleSizePreview()
    {
        if (_sizePreview != null && (!IsColumnSizingActive() || !GetColumnsToShow().Contains(_sizePreview.Column)))
            _sizePreview = null;
    }

    /// <summary>
    /// The size that makes a column <paramref name="ratio"/> times as wide. The shown columns divide the width by their sizes, so
    /// while the same columns stay in view the column takes that share of it from the others. With a horizontal resizer, when
    /// columns would leave the window or come into it, the window fills up again to about the same units, so the size goes in
    /// proportion instead, a unit keeping its width.
    /// </summary>
    /// <param name="size">The column's size as it is shown.</param>
    /// <param name="shownSum">The sizes of the columns in view, the column's included.</param>
    /// <param name="ratio">The width asked for over the width shown.</param>
    /// <param name="windowUnits">The units the horizontal resizer shows, negative without one.</param>
    /// <param name="allShown">Whether every column to show is in view, so that none can come in.</param>
    internal static int SizeAfterDrag(int size, int shownSum, double ratio, int windowUnits, bool allShown)
    {
        double target = ratio * size;
        if (shownSum > size)
        {
            double share = Math.Min(target / shownSum, 0.95);   // the others keep some room
            double shared = share * (shownSum - size) / (1 - share);
            bool sameColumns = windowUnits < 0 || shownSum - size + shared <= windowUnits && (shared >= size || allShown);
            if (sameColumns)
                target = shared;
        }
        return Math.Max(1, (int)Math.Round(target));
    }

    // One step of the scroll a drag hovering an arrow asks for; whether another can follow
    private bool ScrollWhileDragging(int direction)
    {
        if (!IsColumnDragActive() || direction == 0)
            return false;
        if (direction < 0)
        {
            PrevCol();
            return CanPrevCol();
        }
        NextCol();
        return CanNextCol();
    }

    private string? _searchText;
    private ElementReference _searchPopupAnchor;
    private Popup? _searchPopup;
    private InputTextOnInput? _searchInput;

    /// <inheritdoc/>
    public override async ValueTask FocusAsync()
    {
        if (!_cancellationTokenSource.IsCancellationRequested)   // disposed, as when OnPost took the grid off the page: its element is gone
            await mainDivRef.FocusAsync();
    }

    private bool CanSearchOnCurrentSortedColumn()
    {
        if (!Stopped && Model.CanSearchOnSortedColumn() && Model.GetRowCount() > 0 &&   // stopped, the search timer reads nothing
            Model.IsSortable() && !Model.IsCurrentRowFrozen())
        {
            var sortedColumn = FirstSortedColumn();
            if (sortedColumn != null)
            {
                int colIdx = Model.GetColumnIndex(sortedColumn);
                return typeof(string).IsAssignableFrom(Model.GetColumn(colIdx).GetValueType());
            }
        }
        return false;
    }

    // The incremental search searches the first key
    private string? FirstSortedColumn() => Model.GetSortedColumns().FirstOrDefault()?.Name;

    private async ValueTask SearchOnCurrentSortedColumnAsync(KeyAction.KeyEvent evt)
    {
        if (Logger.IsEnabled(LogLevel.Debug))
            Logger.LogDebug("SearchOnSortedColumn: {evt}", evt);
        if (evt.Chars != null && _searchPopup.RequireNotNull().IsVisible)
        {
            SearchText = _searchText + evt.Chars;   // typed while the popup opened: they follow the characters that opened it
            return;
        }
        _searchText = evt.Chars;
        if (_searchText == null)
            return;
        await _searchPopup.RequireNotNull().ShowAsync();
        SearchOnCurrentSortedColumnImpl(_searchText);
    }

    private async ValueTask SearchOnCurrentSortedColumnAsync()
    {
        var current = Model.GetCurrentItem();
        if (current != null)
        {
            string sortedColumn = FirstSortedColumn().RequireNotNull();
            _searchText = Model.GetValue(current, Model.GetColumnIndex(sortedColumn))?.ToString() ?? "";
        }
        else
            _searchText = "";
        await _searchPopup.RequireNotNull().ShowAsync();
        _lastSearchedText = _searchText;   // the current row already starts with it
    }

    private ValueTask SearchPopupClosedAsync()
    {
        // Required NOP so the KeyAction enabled state is refreshed
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Typing in the search box is debounced: on a paged model every search may fetch rows, so a burst of
    /// keystrokes must cost one search, not one per character.
    /// </summary>
    private readonly System.Timers.Timer _searchTimer = new(300) { AutoReset = false };
    private string? _lastSearchedText;

    /// <summary>Sets up the timer that runs the incremental search once typing pauses.</summary>
    public Grigliaria()
    {
        _searchTimer.Elapsed += (_, _) => InvokeAsync(async () =>
        {
            if (_cancellationTokenSource.IsCancellationRequested)
                return;   // see the stabilizer timer in AGrid: the callback may be queued when the grid is disposed
            try
            {
                string txt = _searchText ?? "";
                if (txt != _lastSearchedText)
                    SearchOnCurrentSortedColumnImpl(txt);
                StateHasChanged();
            }
            catch (Exception ex)
            {
                await DispatchExceptionAsync(ex);   // as from a key: a timeout OnTimeout declined, or a failed query, ends the circuit
            }
        });
    }

    private string? SearchText
    {
        get => _searchText;
        set
        {
            _searchText = value;
            _searchTimer.Stop();
            _searchTimer.Start();
        }
    }

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        _searchTimer.Stop();
        _searchTimer.Dispose();
        DropEditContext();
        await base.DisposeAsync();
    }

    // Descending, the rows that start with the text come before the insertion point; an exact match is any of its equals
    private int FirstStartingWith(int idx, string txt)
    {
        int colIdx = Model.GetColumnIndex(FirstSortedColumn().RequireNotNull());
        int first = idx;
        // The order puts "É" among the "E"s: a row that differs only by an accent is stepped over, not the end of the block
        while (idx > 0 && Model.GetValue(Model.GetItem(idx - 1), colIdx) is string prev
            && CultureInfo.CurrentCulture.CompareInfo.IsPrefix(prev, txt, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace))
        {
            idx--;
            if (prev.StartsWith(txt, StringComparison.CurrentCultureIgnoreCase))
                first = idx;
        }
        // Ascending, those rows come between the insertion point and the first that starts with the text
        for (int i = first; i < Model.GetCurrentRowCount() && Model.GetValue(Model.GetItem(i), colIdx) is string next
            && CultureInfo.CurrentCulture.CompareInfo.IsPrefix(next, txt, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace); i++)
        {
            if (next.StartsWith(txt, StringComparison.CurrentCultureIgnoreCase))
                return i;
        }
        return first;
    }

    private void SearchOnCurrentSortedColumnImpl(string txt)
    {
        if (!CanSearchOnCurrentSortedColumn())
            return;   // a key or the timer may come after an edit started, or the sort changed, before the render that disables them
        _lastSearchedText = txt;
        if (Model.RequiresFetch())
        {
            try
            {
                var mres = _spinnerHelper.Monitor<int>(Spinner.RequireNotNull(), (ct) => Task.Run<int>(async () =>
                    {
                        return await Model.SearchOnSortedColumnAsync(txt, ct);
                    }),
                    _cancellationTokenSource.Token
                );
                int idx = mres.Task.Result;
                if (idx < 0)
                    idx = (-idx) - 1;
                idx = FirstStartingWith(idx, txt);
                int currentRow = Math.Min(idx, Model.GetRowCount() - 1);
                Model.SetCurrentRow(currentRow);
                if (mres.EndMode == SpinnerHelper.EndMode.OUT_OF_TIME)
                {
                    StateHasChanged();
                }
            }
            catch (GridTimeoutException e)
            {
                if (!StopOnTimeout(e))
                    throw;
            }
        }
        else
        {
            int idx = AsyncHelper.RunSync(() => Model.SearchOnSortedColumnAsync(txt).AsTask());
            if (idx < 0)
                idx = (-idx) - 1;
            idx = FirstStartingWith(idx, txt);
            int currentRow = Math.Min(idx, Model.GetRowCount() - 1);
            Model.SetCurrentRow(currentRow);
        }
    }
}
