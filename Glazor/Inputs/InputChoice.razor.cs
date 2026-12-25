using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using System.Diagnostics.CodeAnalysis;

namespace Glazor.Inputs;

/// <summary>How an <see cref="InputChoice{TItem, TValue}"/> draws its items.</summary>
public enum ChoiceLook
{
    /// <summary>Radio buttons with their text beside.</summary>
    Radios,
    /// <summary>Buttons side by side, the chosen one pressed.</summary>
    Buttons,
}

/// <summary>
/// One choice among a few items all in view, as radio buttons or as buttons side by side: one of Blazor's inputs, bound with
/// <c>@bind-Value</c> to the value of the item chosen, which is the item itself unless <see cref="ValueOf"/> says otherwise.
/// The arrow keys move the choice, as in any group of radio buttons. See docs/inputs.md.
/// </summary>
public partial class InputChoice<TItem, TValue> : InputBase<TValue>
{
    /// <summary>Required. The items to choose from.</summary>
    [Parameter, EditorRequired]
    public IReadOnlyList<TItem> Items { get; set; } = null!;

    /// <summary>The value of an item, what the input is bound to: a key of it, say. Without it the item is its own value.</summary>
    [Parameter]
    public Func<TItem, TValue?>? ValueOf { get; set; }

    /// <summary>The text of an item; its <c>ToString</c> by default.</summary>
    [Parameter]
    public Func<TItem, string?>? TextOf { get; set; }

    /// <summary>The content of an item, for one that is more than text; it replaces <see cref="TextOf"/>.</summary>
    [Parameter]
    public RenderFragment<TItem>? ItemTemplate { get; set; }

    /// <summary>The items that cannot be chosen; one of them that is the value stays shown as chosen, and <see cref="Clearable"/> can take it back.</summary>
    [Parameter]
    public Func<TItem, bool>? ItemDisabled { get; set; }

    /// <summary>Radio buttons, the default, or buttons side by side.</summary>
    [Parameter]
    public ChoiceLook Look { get; set; }

    /// <summary>Puts the items one under the other.</summary>
    [Parameter]
    public bool Vertical { get; set; }

    /// <summary>Lets a click on the item chosen, or Delete or Backspace on it, take the choice back, leaving the value at its default.</summary>
    [Parameter]
    public bool Clearable { get; set; }

    private readonly string _groupName = "glazor-choice-" + Guid.NewGuid().ToString("N");
    private bool _checkedToggle;

    // the group's div takes the host's attributes, but for the two that belong to the radio buttons
    private IEnumerable<KeyValuePair<string, object>>? GroupAttributes =>
        AdditionalAttributes?.Where(a => !a.Key.Equals("disabled", StringComparison.OrdinalIgnoreCase) && !a.Key.Equals("name", StringComparison.OrdinalIgnoreCase));

    private TValue? ValueFor(TItem item) => ValueOf != null ? ValueOf(item) : InputSupport.ItemAsValue<TItem, TValue>(item, GetType());

    private bool IsSelected(TItem item) => Value is not null && EqualityComparer<TValue>.Default.Equals(ValueFor(item), Value);

    private string? TextFor(TItem item) => TextOf != null ? TextOf(item) : item?.ToString();

    // The value changes at every render, so the diff applies "checked" again: after a click the host did not take, the
    // browser shows the item clicked while the attribute rendered is still the one of the value. With no value there is none to
    // apply: the binding of "checked" tells Blazor that the click set it, so that it is taken off again. InputRadio does both.
    private string ToggledChecked()
    {
        _checkedToggle = !_checkedToggle;
        return _checkedToggle ? "a" : "b";
    }

    // An item the host disabled, refused only while it is not the one chosen: taking that back is allowed, as in InputCombo
    private bool IsRefused(TItem item) => ItemDisabled?.Invoke(item) == true && !IsSelected(item);

    // A disabled radio button sends nothing, but its handlers stay on the circuit, where a client that does not follow the
    // page can still call them
    private bool Refuses(TItem item) => InputSupport.IsDisabled(AdditionalAttributes) || IsRefused(item);

    private void Choose(TItem item)
    {
        if (!Refuses(item))
            CurrentValue = ValueFor(item);
    }

    // The click comes before the change: on the item chosen it takes the choice back, on another the change that follows chooses
    private void Click(TItem item)
    {
        if (IsSelected(item) && !Refuses(item))
            CurrentValue = default;
    }

    // Space does nothing on a radio button already checked, so the keyboard takes the choice back with Delete or Backspace
    private void KeyDown(KeyboardEventArgs e, TItem item)
    {
        if (e.Key is "Delete" or "Backspace" && IsSelected(item) && !Refuses(item))
            CurrentValue = default;
    }

    /// <summary>Not supported: the value is the one of an item, never read from a text.</summary>
    protected override bool TryParseValueFromString(string? value, [MaybeNullWhen(false)] out TValue result, [NotNullWhen(false)] out string? validationErrorMessage) =>
        throw new NotSupportedException($"{GetType()} does not read its value from a text: it sets {nameof(CurrentValue)} to the value of the item chosen.");
}
