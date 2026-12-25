using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Diagnostics.CodeAnalysis;

namespace Glazor.Inputs;

/// <summary>
/// Several choices from a list: a box with the items chosen that opens the list under it, each item with its tick, and a
/// search box that narrows it. One of Blazor's inputs, bound with <c>@bind-Value</c> to the list of the values chosen, in
/// the order they were chosen: keys of the items through <see cref="ValueOf"/>, or the items themselves. The list stays
/// open while the user ticks. See docs/inputs.md.
/// </summary>
public partial class InputMultiCombo<TItem, TValue> : InputBase<IReadOnlyList<TValue>>, IAsyncDisposable
{
    /// <summary>A line of the list: an item, or a value chosen that no item has, kept there so it can be taken back.</summary>
    private readonly record struct Option(TItem? Item, bool HasItem, TValue Value, string? Text);

    [Inject] private IJSRuntime JS { get; init; } = null!;
    [Inject] private ILogger<InputMultiCombo<TItem, TValue>> Logger { get; init; } = null!;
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

    /// <summary>The value of an item, what the bound list holds: a key of it, say. Without it the item is its own value.</summary>
    [Parameter]
    public Func<TItem, TValue?>? ValueOf { get; set; }

    /// <summary>The text of an item, shown and searched; its <c>ToString</c> by default.</summary>
    [Parameter]
    public Func<TItem, string?>? TextOf { get; set; }

    /// <summary>
    /// The text of a value chosen that no item has: one whose item the host no longer offers, or with <see cref="SearchAsync"/>
    /// one the user did not tick in this input. Its <c>ToString</c> by default. Such a value still shows in the box and, ticked,
    /// at the top of the list, where the user can take it back.
    /// </summary>
    [Parameter]
    public Func<TValue, string?>? TextOfValue { get; set; }

    /// <summary>The content of an item in the list; the search and the box still go by <see cref="TextOf"/>.</summary>
    [Parameter]
    public RenderFragment<TItem>? ItemTemplate { get; set; }

    /// <summary>The text shown in the box while nothing is chosen.</summary>
    [Parameter]
    public string? Placeholder { get; set; }

    /// <summary>The most values the user can choose; none by default. At the limit the items not chosen are refused, those chosen can still be taken back.</summary>
    [Parameter]
    public int? MaxSelected { get; set; }

    /// <summary>The items the user cannot choose: they show, greyed. One already chosen can still be taken back.</summary>
    [Parameter]
    public Func<TItem, bool>? ItemDisabled { get; set; }

    /// <summary>Shows each value chosen in a box of its own, on as many lines as they take; by default they are one line of text, separated by commas.</summary>
    [Parameter]
    public bool Chips { get; set; }

    /// <summary>The most items the list shows at once, 1 or more, 100 by default; beyond them it asks the user to type.</summary>
    [Parameter]
    public int MaxItemsShown { get; set; } = 100;

    /// <summary>
    /// Raised with the item when the user ticks one, also when the host refuses it: for a host that keeps more of the items than
    /// their values, the names beside the keys that <see cref="TextOfValue"/> shows, say. Unticking raises nothing: the value
    /// tells it, and <see cref="OnCleared"/> when no value is left.
    /// </summary>
    [Parameter]
    public EventCallback<TItem> OnChosen { get; set; }

    /// <summary>
    /// Raised when the user unticks the last value chosen, once the host has been given the empty list, also when it refuses it:
    /// for a host that clears what it filled from the items. A value the host sets raises nothing.
    /// </summary>
    [Parameter]
    public EventCallback OnCleared { get; set; }

    private readonly ComboList<TItem, Option> _list;
    // the items the user ticked, whose text a search function gives no list to find
    private readonly List<Option> _ticked = [];
    // the items of the values chosen, found once for a value and a list, not at every render
    private IReadOnlyList<Option> _optionsOfValue = [];
    private IReadOnlyList<TValue>? _valueSeen;
    private int _valueCountSeen;
    private IReadOnlyList<TItem>? _itemsSeen;
    private int _countSeen;

    /// <summary>Creates the input; its parameters come from the page.</summary>
    public InputMultiCombo()
    {
        _list = new(StateHasChanged, RefreshAsync);
    }

    private static bool Same(TValue? one, TValue? other) => EqualityComparer<TValue>.Default.Equals(one, other);

    private TValue ValueFor(TItem item) => (ValueOf != null ? ValueOf(item) : InputSupport.ItemAsValue<TItem, TValue>(item, GetType()))!;

    private string? TextFor(TItem item) => TextOf != null ? TextOf(item) : item?.ToString();

    private bool IsSelected(TValue value) => Value?.Any(chosen => Same(chosen, value)) == true;

    private Option OptionOf(TValue value)
    {
        foreach (TItem item in Items ?? [])
        {
            if (Same(ValueFor(item), value))
                return new Option(item, true, value, TextFor(item));
        }
        foreach (Option ticked in _ticked)
        {
            if (Same(ticked.Value, value))
                return ticked;
        }
        return new Option(default, false, value, HostTextOf(value));
    }

    private string? HostTextOf(TValue value) => TextOfValue != null ? TextOfValue(value) : value?.ToString();

    private IReadOnlyList<string?> TextsOfValue()
    {
        // a list the host fills after a first render over it empty is the same list, with another count
        if (!ReferenceEquals(Value, _valueSeen) || (Value?.Count ?? 0) != _valueCountSeen
            || !ReferenceEquals(Items, _itemsSeen) || (Items?.Count ?? 0) != _countSeen)
        {
            _valueSeen = Value;
            _valueCountSeen = Value?.Count ?? 0;
            _itemsSeen = Items;
            _countSeen = Items?.Count ?? 0;
            _optionsOfValue = (Value ?? []).Select(OptionOf).ToList();
        }
        // a value with no item takes the host's text at each render, as InputCombo's box does: the names may come after the ids
        return _optionsOfValue.Select(option => option.HasItem ? option.Text : HostTextOf(option.Value)).ToList();
    }

    // An item the host disabled, or any item once the limit is reached: refused only while it is not chosen
    private bool IsRefused(Option option) =>
        option.HasItem && ItemDisabled?.Invoke(option.Item!) == true || MaxSelected is int max && (Value?.Count ?? 0) >= max;

    private Task ToggleListAsync() => _list.ToggleAsync(InputSupport.IsDisabled(AdditionalAttributes));

    private Task RefreshAsync(bool typed) => _list.RefreshAsync(SearchAsync, () => Show(Items ?? []), Show, typed);

    // The values chosen that no item of the list has come first, then the items: narrowed by the text typed, but for the
    // items a search function gave for it. Enter takes the first item the user can tick or untick.
    private void Show(IReadOnlyList<TItem> list)
    {
        IEnumerable<Option> orphans = (Value ?? [])
            .Where(value => !list.Any(item => Same(ValueFor(item), value)))
            .Select(OptionOf)
            .Where(option => _list.Matches(option.Text));
        IEnumerable<Option> items = list.Select(item => new Option(item, true, ValueFor(item), TextFor(item)));
        if (SearchAsync == null)
            items = items.Where(option => _list.Matches(option.Text));
        _list.Show(orphans.Concat(items), MaxItemsShown, shown => shown.FindIndex(option => IsSelected(option.Value) || !IsRefused(option)));
    }

    private async Task ToggleActiveAsync()
    {
        if (_list.TryGetActive(out Option option))
            await ToggleAsync(option);
    }

    // The list stays open. The value is a new list each time: InputBase tells the host of a change by comparing the two
    private async Task ToggleAsync(Option option)
    {
        // the list's handlers stay on the circuit, where a client that does not follow the page can still call them
        if (InputSupport.IsDisabled(AdditionalAttributes))
            return;
        List<TValue> values = [.. Value ?? []];
        int at = values.FindIndex(chosen => Same(chosen, option.Value));
        if (at >= 0)
        {
            values.RemoveAt(at);
            CurrentValue = values;
            if (values.Count == 0)
                await OnCleared.InvokeAsync();
            return;
        }
        if (IsRefused(option))
            return;
        values.Add(option.Value);
        if (option.HasItem && !_ticked.Any(ticked => Same(ticked.Value, option.Value)))
            _ticked.Add(option);
        CurrentValue = values;
        if (option.HasItem)
            await OnChosen.InvokeAsync(option.Item!);
    }

    /// <summary>Not supported: the value is the list of the values of the items chosen, never read from a text.</summary>
    protected override bool TryParseValueFromString(string? value, [MaybeNullWhen(false)] out IReadOnlyList<TValue> result, [NotNullWhen(false)] out string? validationErrorMessage) =>
        throw new NotSupportedException($"{GetType()} does not read its value from a text: it sets {nameof(CurrentValue)} to the values of the items chosen.");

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
