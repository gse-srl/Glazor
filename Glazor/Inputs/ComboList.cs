using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Globalization;

namespace Glazor.Inputs;

/// <summary>
/// The list of a combo, what <see cref="InputCombo{TItem, TValue}"/> and <see cref="InputMultiCombo{TItem, TValue}"/> share:
/// the popup opened and closed, the text typed in its search box, the host's search function waited for and cancelled, the
/// options shown and the active one, and the module that takes the keys of the box. The combo makes its options of the items
/// and decides which is active.
/// </summary>
/// <param name="stateHasChanged">The combo's own.</param>
/// <param name="refreshAsync">The combo's refresh of its list, told whether the text was typed.</param>
internal sealed class ComboList<TItem, TOption>(Action stateHasChanged, Func<bool, Task> refreshAsync)
{
    // Typing is debounced by the pause the grid's search box waits: the host's search may be a query, so a burst of keys
    // must cost one call, not one a character
    private const int SearchDelayMilliseconds = 300;

    private int _shownCount;
    private bool _revealPending;
    private CancellationTokenSource? _searching;
    private IJSObjectReference? _module;
    private bool _open;
    private bool _disposed;

    public string Anchor { get; } = "--glazor-" + Guid.NewGuid().ToString("N");
    public string ListId { get; } = "glazor-combo-" + Guid.NewGuid().ToString("N");
    public Popup? Popup { get; set; }
    public ElementReference ListRef { get; set; }
    public string Search { get; private set; } = "";
    public List<TOption> Shown { get; private set; } = [];
    public bool HasMore { get; private set; }
    public bool Loading { get; private set; }
    public int Active { get; private set; } = -1;

    public bool IsOpen => _open && Popup?.IsVisible == true;

    // A list shown anew gives its options new ids: an active option at the same place is still a new aria-activedescendant,
    // which a screen reader reads
    public string OptionId(int index) => $"{ListId}-{_shownCount}-{index}";

    public bool Matches(string? text) =>
        Search.Length == 0
        || text != null && CultureInfo.CurrentCulture.CompareInfo.IndexOf(text, Search, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    public async Task ToggleAsync(bool disabled)
    {
        if (IsOpen)
            await CloseAsync();
        else
            await OpenAsync(disabled);
    }

    private async Task OpenAsync(bool disabled)
    {
        if (disabled || Popup == null || _open)
            return;
        Search = "";
        _open = true;
        Loading = true;   // until the refresh below fills it: an empty list would say that nothing matches
        stateHasChanged();   // the list's content, which the popup draws as it shows
        if (!await Popup.ShowAsync())
        {
            Closed();
            return;
        }
        await refreshAsync(false);
    }

    public async Task CloseAsync()
    {
        if (Popup != null)
            await Popup.CloseAsync();
        Closed();
    }

    // also when the popup closed by Esc or by a press outside
    public void Closed()
    {
        _open = false;
        _searching?.Cancel();
        Search = "";
        Shown = [];
        HasMore = false;
        Loading = false;
        Active = -1;
    }

    public async Task SearchChangedAsync(string? text)
    {
        Search = text ?? "";
        await refreshAsync(true);
    }

    /// <summary>
    /// Shows the items of the host's search function for the text, once the user pauses if it was typed; without a function
    /// shows the items in memory at once.
    /// </summary>
    public async Task RefreshAsync(Func<string, CancellationToken, Task<IReadOnlyList<TItem>>>? searchAsync, Action showInMemory,
        Action<IReadOnlyList<TItem>> showFound, bool typed)
    {
        _searching?.Cancel();
        if (searchAsync == null)
        {
            Loading = false;
            showInMemory();
            return;
        }
        CancellationTokenSource searching = _searching = new();
        Loading = true;
        Active = -1;   // Enter takes nothing from the list of the earlier text
        stateHasChanged();
        try
        {
            // a key that follows cancels the wait, as it cancels the call
            if (typed)
                await Task.Delay(SearchDelayMilliseconds, searching.Token);
            IReadOnlyList<TItem> found = await searchAsync(Search, searching.Token);
            if (searching.IsCancellationRequested)
                return;
            Loading = false;
            showFound(found);
        }
        catch (Exception) when (searching.IsCancellationRequested)
        {
            // a later text, or the list closed, took its place: SQL Server's provider reports a query cancelled while it ran
            // as a SqlException, not as an OperationCanceledException
        }
        catch
        {
            Loading = false;
            throw;
        }
    }

    /// <summary>Shows the first options, one more saying there are others, with the one <paramref name="activeOf"/> picks active.</summary>
    public void Show(IEnumerable<TOption> options, int maxItemsShown, Func<List<TOption>, int> activeOf)
    {
        Shown = options.Take(maxItemsShown + 1).ToList();
        _shownCount++;
        HasMore = Shown.Count > maxItemsShown;
        if (HasMore)
            Shown.RemoveAt(maxItemsShown);
        Active = activeOf(Shown);
        _revealPending = true;
        stateHasChanged();
    }

    public void MoveActive(int delta)
    {
        // while an answer is awaited the list is the earlier text's: no item of it becomes active
        if (Shown.Count == 0 || Loading)
            return;
        Active = Math.Clamp(Active + delta, 0, Shown.Count - 1);
        _revealPending = true;
    }

    public bool TryGetActive(out TOption option)
    {
        if (Active >= 0 && Active < Shown.Count)
        {
            option = Shown[Active];
            return true;
        }
        option = default!;
        return false;
    }

    public async Task AfterRenderAsync(bool firstRender, IJSRuntime js)
    {
        // at the first render, not when the list first opens: the module takes the keys of the box
        if (firstRender)
        {
            IJSObjectReference imported = await js.InvokeAsync<IJSObjectReference>("import", "./_content/Glazor/Inputs/InputCombo.razor.js");
            if (_disposed)
            {
                await imported.DisposeAsync();   // disposed while the import was in flight
                return;
            }
            _module = imported;
        }
        if (!_revealPending || !IsOpen || Active < 0 || _module == null)
            return;
        _revealPending = false;
        if (!string.IsNullOrEmpty(ListRef.Id))
            await _module.InvokeVoidAsync("reveal", ListRef, Active);
    }

    public async ValueTask DisposeAsync(ILogger logger)
    {
        _disposed = true;
        _searching?.Cancel();
        if (_module != null)
        {
            try
            {
                await _module.DisposeAsync();
            }
            catch (Exception ex) when (ex is JSDisconnectedException or TaskCanceledException)
            {
                // Ignore
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error while disposing a combo");
            }
            _module = null;
        }
        ListRef = default;
    }
}
