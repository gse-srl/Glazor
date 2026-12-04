using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace Glazor.Grds;

/// <summary>
/// Sizes a column by dragging the right border of its header cell: the grid's own, rendered when its <c>Layoutable</c> and
/// <c>ColumnResizeEnabled</c> are both set. While the border moves it reports the cell's width and the one the pointer asks for,
/// and then the release or the cancel.
/// </summary>
public partial class ColumnSizer : ComponentBase, IAsyncDisposable
{
    [Inject] IJSRuntime JS { get; init; } = null!;
    [Inject] ILogger<ColumnSizer> Logger { get; init; } = null!;

    /// <summary>Required. The header whose cells are sized, by a <c>span.glazor.col-sizer</c> with a <c>data-glazor-sizer</c>
    /// attribute, the column's name, placed directly in the cell.</summary>
    [Parameter, EditorRequired]
    public ElementReference HeaderRef { get; set; }

    /// <summary>
    /// Required. Called while a border is dragged, with the column's name, its cell's width and the one the pointer asks for. An
    /// <c>Action</c>, not an <c>EventCallback</c>, which would re-render the grid on every call: the grid renders only when the
    /// size it shows changes.
    /// </summary>
    [Parameter, EditorRequired]
    public Action<SizeEvent> OnPreview { get; set; } = null!;

    /// <summary>Required. Raised when the border is released, with the column's name.</summary>
    [Parameter, EditorRequired]
    public EventCallback<string> OnCommit { get; set; }

    /// <summary>Required. Raised when the drag ends with no release, by <c>Esc</c> or the pointer lost, with the column's name.</summary>
    [Parameter, EditorRequired]
    public EventCallback<string> OnCancel { get; set; }

    /// <summary>Turns sizing off without unmounting it; a drag in progress ends.</summary>
    [Parameter]
    public bool Enabled { get; set; } = true;

    private IJSObjectReference? module;
    private DotNetObjectReference<ColumnSizer>? dotNetObjRef;
    private ElementReference _lastHeaderRef;
    private bool? _lastEnabled;
    private bool _disposed;

    /// <inheritdoc/>
    protected override void OnInitialized()
    {
        dotNetObjRef = DotNetObjectReference.Create(this);
    }

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && module == null)
        {
            IJSObjectReference imported = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/Glazor/Grds/ColumnSizer.razor.js");
            if (_disposed)
            {
                await imported.DisposeAsync();   // disposed while the import was in flight
                return;
            }
            module = imported;
        }
        if (module != null && !string.IsNullOrEmpty(HeaderRef.Id) && (HeaderRef.Id != _lastHeaderRef.Id || Enabled != _lastEnabled))
        {
            ElementReference previous = _lastHeaderRef;
            _lastHeaderRef = HeaderRef;
            _lastEnabled = Enabled;
            try
            {
                if (!string.IsNullOrEmpty(previous.Id) && previous.Id != HeaderRef.Id)
                    await module.InvokeVoidAsync("cleanup", previous);
                await module.InvokeVoidAsync("register", HeaderRef, dotNetObjRef.RequireNotNull(), Enabled);
            }
            catch (ObjectDisposedException e)
            {
                if (Logger.IsEnabled(LogLevel.Trace))
                    Logger.LogTrace("As far as I know this can be safely ignored: {msg}", e.Message);
            }
        }
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _disposed = true;
        if (module != null)
        {
            try
            {
                try
                {
                    if (!string.IsNullOrEmpty(_lastHeaderRef.Id))
                        await module.InvokeVoidAsync("cleanup", _lastHeaderRef);
                }
                finally
                {
                    await module.DisposeAsync();
                }
            }
            catch (Exception ex) when (ex is JSDisconnectedException or TaskCanceledException)
            {
                // Ignore
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Error while disposing ColumnSizer");
            }
            module = null;
        }
        dotNetObjRef?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Called by the JS side while a border is dragged.</summary>
    [JSInvokable, System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]   // for the JS side, not for hosts
    public async Task PreviewAsync(string columnName, double oldWidth, double newWidth)
    {
        try
        {
            OnPreview(new SizeEvent(columnName, oldWidth, newWidth));
        }
        catch (Exception ex) when (!_disposed)
        {
            await DispatchExceptionAsync(ex);
        }
    }

    /// <summary>Called by the JS side when the border is released.</summary>
    [JSInvokable, System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]   // for the JS side, not for hosts
    public Task CommitAsync(string columnName) => RaiseAsync(OnCommit, columnName);

    /// <summary>Called by the JS side when the drag ends with no release.</summary>
    [JSInvokable, System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]   // for the JS side, not for hosts
    public Task CancelAsync(string columnName) => RaiseAsync(OnCancel, columnName);

    private async Task RaiseAsync<T>(EventCallback<T> callback, T arg)
    {
        try
        {
            await callback.InvokeAsync(arg);
        }
        catch (Exception ex) when (!_disposed)
        {
            await DispatchExceptionAsync(ex);
        }
    }

    /// <summary>A border dragged, as <c>OnPreview</c> reports it.</summary>
    /// <param name="ColumnName">The column sized.</param>
    /// <param name="OldWidth">Its cell's width when the drag started, in pixels.</param>
    /// <param name="NewWidth">The width the pointer asks for, from the cell's left edge when the drag started, in pixels.</param>
    public record SizeEvent(string ColumnName, double OldWidth, double NewWidth);
}
