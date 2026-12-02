using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace Glazor.Grds;

/// <summary>
/// Moves a column by dragging its header cell, and scrolls the columns while the drag hovers the header's scroll arrows: the
/// grid's own, rendered when its <c>ColumnDragEnabled</c> and <c>Layoutable</c> are both set.
/// </summary>
public partial class ColumnDrag : ComponentBase, IAsyncDisposable
{
    [Inject] IJSRuntime JS { get; init; } = null!;
    [Inject] ILogger<ColumnDrag> Logger { get; init; } = null!;

    /// <summary>Required. The header whose cells are dragged, those with a <c>data-glazor-col</c> attribute: left or right of the
    /// ones in view a drag scrolls the columns.</summary>
    [Parameter, EditorRequired]
    public ElementReference HeaderRef { get; set; }

    /// <summary>Required. Raised when a column is dropped, with its name and the place among the columns to show it goes before.</summary>
    [Parameter, EditorRequired]
    public EventCallback<DropEvent> OnDrop { get; set; }

    /// <summary>Required. Scrolls the columns one step, left for a negative direction; returns whether another step can follow.</summary>
    [Parameter, EditorRequired]
    public Func<int, bool> OnScroll { get; set; } = null!;

    /// <summary>Turns dragging off without unmounting it; a drag in progress ends.</summary>
    [Parameter]
    public bool Enabled { get; set; } = true;

    private IJSObjectReference? module;
    private DotNetObjectReference<ColumnDrag>? dotNetObjRef;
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
            IJSObjectReference imported = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/Glazor/Grds/ColumnDrag.razor.js");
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
                Logger.LogWarning(ex, "Error while disposing ColumnDrag");
            }
            module = null;
        }
        dotNetObjRef?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Called by the JS side when a dragged column is dropped.</summary>
    [JSInvokable, System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]   // for the JS side, not for hosts
    public async Task DropAsync(string columnName, int insertIdx)
    {
        try
        {
            await OnDrop.InvokeAsync(new DropEvent(columnName, insertIdx));
        }
        catch (Exception ex) when (!_disposed)
        {
            await DispatchExceptionAsync(ex);
        }
    }

    /// <summary>Called by the JS side while a drag hovers a scroll arrow.</summary>
    [JSInvokable, System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]   // for the JS side, not for hosts
    public bool Scroll(int direction) => Enabled && OnScroll(Math.Sign(direction));

    /// <summary>A column dropped, as <c>OnDrop</c> reports it.</summary>
    /// <param name="ColumnName">The column dragged.</param>
    /// <param name="InsertIdx">The place among the columns to show it goes before; their count puts it last.</param>
    public record DropEvent(string ColumnName, int InsertIdx);
}
