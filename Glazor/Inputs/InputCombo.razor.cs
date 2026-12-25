using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Diagnostics.CodeAnalysis;

namespace Glazor.Inputs;

/// <summary>
/// One choice from a list too long to show whole: a box with the item chosen that opens the list under it, with a search
/// box that narrows it as the user types. One of Blazor's inputs, bound with <c>@bind-Value</c> to the value of the item
/// chosen, a key of it through <see cref="ValueOf"/> or the item itself. The items come from a list in memory or from a
/// search function of the host, a query for one. See docs/inputs.md.
/// </summary>
public partial class InputCombo<TItem, TValue> : InputBase<TValue>, IAsyncDisposable
{
    [Inject] private IJSRuntime JS { get; init; } = null!;
    [Inject] private ILogger<InputCombo<TItem, TValue>> Logger { get; init; } = null!;
    [Inject] private IServiceProvider Services { get; init; } = null!;
    private IGlazorTexts? _texts;
    private IGlazorTexts Texts => _texts ??= GlazorTexts.Resolve(Services);

    /// <summary>The items to choose from, searched in memory by their text; or <see cref="SearchAsync"/>.</summary>
    [Parameter]
    public IReadOnlyList<TItem>? Items { get; set; }

    /// <summary>
    /// The items for a text typed, the empty one when the list opens: for a list the host reads on demand. It is called
    /// once the user pauses, as the grid's search box searches, and a call still running when the text changes is cancelled
    /// through its token. It takes the place of <see cref="Items"/>: the input throws when both are set.
    /// </summary>
    [Parameter]
    public Func<string, CancellationToken, Task<IReadOnlyList<TItem>>>? SearchAsync { get; set; }

    /// <summary>The value of an item, what the input is bound to: a key of it, say. Without it the item is its own value.</summary>
    [Parameter]
    public Func<TItem, TValue?>? ValueOf { get; set; }

    /// <summary>The text of an item, shown and searched; its <c>ToString</c> by default.</summary>
    [Parameter]
    public Func<TItem, string?>? TextOf { get; set; }

    /// <summary>
    /// The text of a value whose item the input does not know: with <see cref="SearchAsync"/> it knows the item of a value
    /// only once the user chose it, so a value that comes from the host shows this, the title kept beside a key say. Its
    /// <c>ToString</c> by default.
    /// </summary>
    [Parameter]
    public Func<TValue, string?>? TextOfValue { get; set; }

    /// <summary>The content of an item, in the list and, for the item of the value, in the box; the search still goes by <see cref="TextOf"/>.</summary>
    [Parameter]
    public RenderFragment<TItem>? ItemTemplate { get; set; }

    /// <summary>The items the user cannot choose: they show, greyed. One that is the value stays shown as chosen.</summary>
    [Parameter]
    public Func<TItem, bool>? ItemDisabled { get; set; }

    /// <summary>The text shown in the box while there is no value.</summary>
    [Parameter]
    public string? Placeholder { get; set; }

    /// <summary>Shows a button that takes the choice back, leaving the value at its default.</summary>
    [Parameter]
    public bool Clearable { get; set; }

    /// <summary>The most items the list shows at once, 1 or more, 100 by default; beyond them it asks the user to type.</summary>
    [Parameter]
    public int MaxItemsShown { get; set; } = 100;

    /// <summary>
    /// Raised with the item when the user chooses one, once the host has been given its value, also when it refuses it: for a
    /// host that keeps more of the item than its value, its text or other fields it fills from it.
    /// </summary>
    [Parameter]
    public EventCallback<TItem> OnChosen { get; set; }

    /// <summary>
    /// Raised when the user takes the choice back with the clear button, once the host has been given no value, also when it
    /// refuses it: for a host that clears what it filled from the item. A value the host sets raises nothing.
    /// </summary>
    [Parameter]
    public EventCallback OnCleared { get; set; }

    private readonly ComboList<TItem, TItem> _list;
    // the item of the value, as far as the input knows it: the one the user chose, or the one found among Items
    private TItem? _itemOfValue;
    private TValue? _valueOfItem;
    private bool _itemKnown;
    private (TItem Item, TValue? Value)? _itemBefore;   // the item shown before the user's last change, which the host may refuse
    private IReadOnlyList<TItem>? _itemsSearched;
    private int _countSearched;
    private ElementReference _box;

    /// <summary>Creates the input; its parameters come from the page.</summary>
    public InputCombo()
    {
        _list = new(StateHasChanged, RefreshAsync);
    }

    private TValue? ValueFor(TItem item) => ValueOf != null ? ValueOf(item) : InputSupport.ItemAsValue<TItem, TValue>(item, GetType());

    private bool IsSelected(TItem item) => Value is not null && EqualityComparer<TValue>.Default.Equals(ValueFor(item), Value);

    private string? TextFor(TItem item) => TextOf != null ? TextOf(item) : item?.ToString();

    // An item the host disabled, refused only while it is not the one chosen: taking that again changes nothing
    private bool IsRefused(TItem item) => ItemDisabled?.Invoke(item) == true && !IsSelected(item);

    // Found once for a value and a list, not at every render: a list in memory may be thousands of items long
    private bool TryGetItemOfValue([MaybeNullWhen(false)] out TItem item)
    {
        bool sameValue = EqualityComparer<TValue>.Default.Equals(_valueOfItem, Value);
        // a list the host fills after a first render over it empty is the same list, with another count
        bool sameList = Items == null || ReferenceEquals(Items, _itemsSearched) && Items.Count == _countSearched;
        if (_itemKnown && sameValue && sameList)
        {
            item = _itemOfValue!;
            return true;
        }
        if (Items != null && !(sameValue && sameList))
        {
            _itemsSearched = Items;
            _countSearched = Items.Count;
            _valueOfItem = Value;
            _itemKnown = false;
            foreach (TItem candidate in Items)
            {
                if (IsSelected(candidate))
                {
                    _itemOfValue = candidate;
                    _itemKnown = true;
                    item = candidate;
                    return true;
                }
            }
        }
        if (Items == null && _itemBefore is { } before && EqualityComparer<TValue>.Default.Equals(before.Value, Value))
        {
            item = before.Item;
            return true;
        }
        item = default;
        return false;
    }

    private void KeepTheItemShown()
    {
        if (_itemKnown && EqualityComparer<TValue>.Default.Equals(_valueOfItem, Value))
            _itemBefore = (_itemOfValue!, Value);
    }

    private Task ToggleAsync() => _list.ToggleAsync(InputSupport.IsDisabled(AdditionalAttributes));

    private Task RefreshAsync(bool typed) =>
        _list.RefreshAsync(SearchAsync, () => Show(Items?.Where(item => _list.Search.Length == 0 || _list.Matches(TextFor(item))) ?? []), Show, typed);

    // Enter takes the item chosen while it is in the list, or else the first it can take
    private void Show(IEnumerable<TItem> items) => _list.Show(items, MaxItemsShown, shown =>
    {
        int active = shown.FindIndex(IsSelected);
        return active >= 0 ? active : shown.FindIndex(item => !IsRefused(item));
    });

    private async Task ChooseActiveAsync()
    {
        if (_list.TryGetActive(out TItem item))
            await ChooseAsync(item);
    }

    private async Task ChooseAsync(TItem item)
    {
        // the list's handlers stay on the circuit, where a client that does not follow the page can still call them
        if (InputSupport.IsDisabled(AdditionalAttributes) || IsRefused(item))
            return;
        await _list.CloseAsync();
        TValue? value = ValueFor(item);
        KeepTheItemShown();
        _itemOfValue = item;
        _valueOfItem = value;
        _itemKnown = true;
        CurrentValue = value;
        await OnChosen.InvokeAsync(item);
    }

    private async Task ClearAsync()
    {
        await _list.CloseAsync();
        await _box.FocusAsync();   // the clear button goes with the value: the focus would fall to the page
        KeepTheItemShown();
        _itemKnown = false;
        _itemOfValue = default;
        _valueOfItem = default;
        CurrentValue = default;
        await OnCleared.InvokeAsync();
    }

    /// <summary>Not supported: the value is the one of an item, never read from a text.</summary>
    protected override bool TryParseValueFromString(string? value, [MaybeNullWhen(false)] out TValue result, [NotNullWhen(false)] out string? validationErrorMessage) =>
        throw new NotSupportedException($"{GetType()} does not read its value from a text: it sets {nameof(CurrentValue)} to the value of the item chosen.");

    /// <inheritdoc/>
    protected override void OnParametersSet()
    {
        if (Items != null && SearchAsync != null)
            throw new InvalidOperationException($"{GetType()} takes {nameof(Items)} or {nameof(SearchAsync)}, not both");
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxItemsShown, 1);
        base.OnParametersSet();
    }

    /// <inheritdoc/>
    protected override Task OnAfterRenderAsync(bool firstRender) => _list.AfterRenderAsync(firstRender, JS);

    // The renderer calls this alone on a component that is disposable both ways: InputBase's own Dispose, which leaves the
    // edit context, is called from here
    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        ((IDisposable)this).Dispose();
        await _list.DisposeAsync(Logger);
        GC.SuppressFinalize(this);
    }
}
