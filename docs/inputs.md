# Inputs

The form inputs of `Glazor.Inputs`: a choice among a few items, an amount, a date and time, a combo with a search box and a
combo of several choices.

They are Blazor inputs: `InputChoice`, `InputCombo` and `InputMultiCombo` derive from `InputBase`, `InputAmount` from
`InputNumber`, `InputDateTime` from `InputDate`. They are used as `InputText` or `InputSelect` are: bound with `@bind-Value` inside an `EditForm`, where
each tells the edit context about a change and shows the field's validation state, with a `PopupValidationMessage` beside
it for the field's messages. The form needs no model class: [values kept by name](#values-kept-by-name) bind the same way.

They need `@using Glazor.Inputs` in `_Imports.razor`: without it a page that names one builds with only warning RZ10012,
and the input renders nothing.

The demo's Inputs page has a form over a model, one over values kept by name and one in a modal `DialogBox`; its In-place
edit grid page uses the combo as a cell editor.

## Contents

- [What every input has](#what-every-input-has)
- [Labels and help texts](#labels-and-help-texts)
- [InputChoice](#inputchoice)
- [InputAmount](#inputamount)
- [InputDateTime](#inputdatetime)
- [InputCombo](#inputcombo)
- [InputMultiCombo](#inputmulticombo)
- [Values kept by name](#values-kept-by-name)
- [In a grid](#in-a-grid)
- [Theming](#theming)
- [Rendering cost](#rendering-cost)

## What every input has

What `InputBase` gives every Blazor input:

- **`@bind-Value` is required,** as for `InputText`: an input without it throws at its first render.
- **`disabled`, `class`, `id` and any other attribute** go on the input, as HTML attributes: there is no `Disabled`
  parameter. `InputChoice`, which is a group, passes `disabled` on to each of its radio buttons.
- **`DisplayName`** names the field in a message.
- **The classes `valid`, `invalid` and `modified`** follow the field in the edit context, and `aria-invalid` with them.

**The host's value is what shows.** An input does not keep what the user did against the host: when the binding does not
take a change, or a rule of the page changes the value while the field is in use, the next render shows the host's value.

## Labels and help texts

The label, the help text and the mark of a required field are the page's own markup, as around `InputText`: the inputs
draw none. An attribute the page sets goes on the input's main element, so the usual ties work:

```razor
<label for="price">Price</label>
<InputAmount id="price" aria-describedby="price-help" aria-required="true" @bind-Value="_order.Price" />
<PopupValidationMessage For="@(() => _order.Price)" />
<small id="price-help">Tax included</small>

<span id="size-label">Size</span>
<InputChoice Items="_sizes" aria-labelledby="size-label" @bind-Value="_order.Size" />
```

- **`id`** goes on the amount's `input` and on a combo's box, so a `label` points at it with `for` and a click on the
  label puts the focus in the field. A combo's open list takes the focus into its search box, and gives the search box,
  the list and their dialog the box's name, from its `label`, `aria-labelledby` or `aria-label`, so that a screen reader
  still says which field it is.
- **An `InputChoice` is a group of radio buttons,** and a label's `for` names one control: name the group with
  `aria-labelledby`, which goes on its `radiogroup` element, as its `id` does.
- **`aria-describedby` and `aria-required`** go there too. `aria-invalid` is set by the input, while the field has a
  message in the edit context.

**The field's messages are shown by a [`PopupValidationMessage`](Technical_Documentation.md#popupvalidationmessage)**
beside the input, as in the sample above.

## InputChoice

One choice among a few items all in view. It is bound to the value of the item chosen: the item itself, or with `ValueOf`
a key of it.

```razor
<InputChoice Items="_sizes" @bind-Value="_order.Size" />

<InputChoice Items="_yesNo" TextOf="@(b => b == true ? "Yes" : "No")" Look="ChoiceLook.Buttons" Clearable="true" @bind-Value="_order.Gift" />

<InputChoice Items="_carriers" ValueOf="c => (int?)c.Id" TextOf="c => c.Name" @bind-Value="_order.CarrierId" />

@code {
    private static readonly string[] _sizes = ["S", "M", "L"];
    private static readonly bool?[] _yesNo = [true, false];
}
```

| Parameter | Type | Default | Description |
| --- | --- | --- | --- |
| `Items` | `IReadOnlyList<TItem>` | required | The items. |
| `ValueOf` | `Func<TItem, TValue?>?` | the item | The value of an item, what the input is bound to. |
| `TextOf` | `Func<TItem, string?>?` | `ToString` | The text of an item. |
| `ItemTemplate` | `RenderFragment<TItem>?` | `null` | The content of an item, for one that is more than text. |
| `ItemDisabled` | `Func<TItem, bool>?` | `null` | The items that cannot be chosen; one that is the value stays chosen, and `Clearable` can take it back. |
| `Look` | `ChoiceLook` | `Radios` | Radio buttons, or `Buttons` side by side with the chosen one pressed. |
| `Vertical` | `bool` | `false` | Puts the items one under the other. |
| `Clearable` | `bool` | `false` | A click on the item chosen, or `Delete` or `Backspace` on it, takes the choice back. |

The component has two type parameters, the items' and the value's: both are inferred from `Items` and `@bind-Value`, and
a page that names one names both. Without `ValueOf` the two must be the same type, give or take nullability.

The items are radio buttons in both looks, so the arrow keys move the choice and Tab reaches the group once.

For a choice whose "none yet" must differ from every item, bind a nullable value: with a `bool` an unset value is
`false`, the second item; with a `bool?` it is null, no item.

A bUnit test raises the change of a radio button as a browser does, with text, `Change("on")`: one raised with a `bool` is
ignored.

## InputAmount

An amount: Blazor's `InputNumber` over a `decimal?`, written and read as its culture writes a number, with the thousands
separated and a fixed count of decimals, where `InputNumber` shows the bare number. A plain number, a count or a year,
needs no more than `InputNumber` itself.

```razor
<InputAmount @bind-Value="_order.Amount" />
<InputAmount @bind-Value="_order.Quantity" Decimals="0" AllowNegative="false" disabled="@_locked" />
```

| Parameter | Type | Default | Description |
| --- | --- | --- | --- |
| `Decimals` | `int` | `2` | The decimals shown and kept, from 0 to 28; a text with more is rounded, half away from zero. |
| `Grouping` | `bool` | `true` | Shows the thousands separated. They are read either way. |
| `AllowNegative` | `bool` | `true` | With it off a number below zero is not read. |
| `Culture` | `CultureInfo?` | current culture | The culture whose separators are written and read. |
| `Placeholder` | `string?` | `null` | The field's placeholder. |

It overrides how `InputNumber` writes and reads the value, and the rest is `InputNumber`'s, `ParsingErrorMessage`
included.

**The bound member is a `decimal?`,** not a `decimal`: an emptied field is null, no amount, where a `decimal` could only
show it as zero. A `decimal` member does not compile under `@bind-Value`; make it nullable, and leave "required" to the
model's validation.

**The text is read on change,** when the user leaves the field or presses Enter, and shown again formatted: nothing
travels at each key, and the value is never a half-typed number.

**A text that is no number never becomes a value.** The value stays as it was, the text stays in the field to be
corrected, and the field gets a validation message, so the form does not validate over the old value. The message is the
library's "Not a number", in the page's language, unless the host sets `ParsingErrorMessage`. A thousands separator is
taken only where it belongs: under a culture whose decimal separator is the comma, `1.5` is refused rather than read as 15.

**The numeric keypad's decimal key writes the culture's separator.** That key types a point on any keyboard, so under a
culture that writes a comma an amount typed on the keypad would be refused: the input's module writes the comma instead.
One listener serves every amount of the page, and an input whose separator is the point asks for no module.

## InputDateTime

A date and time, or a time: Blazor's `InputDate` over a `DateTime`, a `DateTimeOffset` or a `TimeOnly`, nullable or not. The
date filter and the grid's cell editors use it for those types. A date alone needs no more than `InputDate` itself.

```razor
<InputDateTime @bind-Value="_order.ShipAt" />
<InputDateTime @bind-Value="_order.OpensAt" step="1" />
```

It shows a time for a `TimeOnly` and a date and time for the others, unless `Type` says otherwise. The rest is
`InputDate`'s, its look included: it takes the page's own styles, not the theme's.

**It keeps the digits as they are typed.** Chrome and Edge report a date after each digit of its year. `InputDate` gives it
back with the seconds, `09:00:00` where the browser has `09:00`, so the box is set again while the user types, and `2025`
typed over another year can become `0025`, the more so the slower the server answers. `InputDateTime` leaves out the seconds
when they are zero, as the browser does, and the box is left alone. Seconds that are not zero show, and `step="1"` lets the
user type them.

## InputCombo

One choice from a list too long to show whole: a box with the item chosen, which opens the list under it with a search
box. It is bound to the value of the item chosen: with `ValueOf` a key of it, as a form that stores ids wants, or the item
itself.

```razor
<InputCombo Items="_countries" @bind-Value="_order.Country" Placeholder="Choose a country" Clearable="true" />

<InputCombo Items="_carriers" ValueOf="c => (int?)c.Id" TextOf="c => c.Name" @bind-Value="_order.CarrierId" />

<InputCombo TItem="Customer" TValue="int?" SearchAsync="SearchCustomersAsync" ValueOf="c => c.Id" TextOf="c => c.Name"
            TextOfValue="@(_ => _order.CustomerName)" OnChosen="c => _order.CustomerName = c.Name" Clearable="true"
            OnCleared="() => _order.CustomerName = null" @bind-Value="_order.CustomerId" />

@code {
    private async Task<IReadOnlyList<Customer>> SearchCustomersAsync(string text, CancellationToken cancellationToken)
    {
        await using ShopContext db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Customers.Where(c => c.Name.Contains(text)).OrderBy(c => c.Name).Take(101).ToListAsync(cancellationToken);
    }
}
```

| Parameter | Type | Default | Description |
| --- | --- | --- | --- |
| `Items` | `IReadOnlyList<TItem>?` | `null` | The items, searched in memory by their text, whatever its case and its accents; under `InvariantGlobalization`, its case only. |
| `SearchAsync` | `Func<string, CancellationToken, Task<IReadOnlyList<TItem>>>?` | `null` | The items for a text typed, the empty one when the list opens. It takes the place of `Items`: the input throws when both are set. |
| `ValueOf` | `Func<TItem, TValue?>?` | the item | The value of an item, what the input is bound to. |
| `TextOf` | `Func<TItem, string?>?` | `ToString` | The text of an item, shown and searched. |
| `TextOfValue` | `Func<TValue, string?>?` | `ToString` | The text of a value whose item the input does not know: see below. |
| `ItemTemplate` | `RenderFragment<TItem>?` | `null` | The content of an item, in the list and, for the item of the value, in the box. |
| `ItemDisabled` | `Func<TItem, bool>?` | `null` | The items the user cannot choose; they show, greyed. |
| `Placeholder` | `string?` | `null` | The text in the box while there is no value. |
| `Clearable` | `bool` | `false` | Shows a button that takes the choice back. |
| `MaxItemsShown` | `int` | `100` | The most items the list shows at once, 1 or more; beyond them it asks the user to type. |
| `OnChosen` | `EventCallback<TItem>` | | Raised with the item the user chose. |
| `OnCleared` | `EventCallback` | | Raised when the user takes the choice back with the clear button. |

As for `InputChoice`, the two type parameters are inferred from `Items` and `@bind-Value`; with a search function and a
callback, name them.

**Bind a nullable value.** The box shows the placeholder, and `Clearable` takes the choice back, only for a null value:
over an `int` the box shows `0` until an item is chosen, and the clear button sets `0` again. Bind an `int?`, with
`ValueOf="c => (int?)c.Id"`.

**What the box shows for a value.** With `Items` it is the text of the item whose value is the bound one, found in the
list. The item is looked for once, and again when the value, the list or the list's count changes: a list the page fills
after the first render is found, while one whose items change and whose count does not must be given as a new list. With
`SearchAsync` there is no list to find it in: an item the user chose in this combo is known and shows its own
text, and a value that comes from the host shows the text `TextOfValue` gives it, the name a model keeps beside an id, or without it the
value's `ToString`. `OnChosen` gives the host the item, to keep that name up to date or to fill other fields from it, and
`OnCleared` tells it the user took the choice back, to clear them. Both are raised once the host has been given the new value,
whether it takes it or not, and only for what the user does: a value the host sets raises neither. A page that may refuse a
change looks at its own value first, or it keeps the name of the item refused beside the value it still has:

```razor
OnChosen="c => { if (_order.CustomerId == c.Id) _order.CustomerName = c.Name; }"
```

One that refuses later, after asking its server say, puts back what it filled together with the value.

**A search function** is called with the empty text when the list opens, and with the text typed once the user pauses
for 300 ms, as the grid's search box waits: a key within the pause starts it again, so a word typed is one call, a query
for one, not one a letter. A call still running when the text changes is cancelled through its token, and its answer,
should it arrive, is dropped; until the answer comes the list shows "Loading" and Enter takes no item. Return one item
more than `MaxItemsShown` to have the list say there are others.

**An item `ItemDisabled` names** shows greyed in the list and is not chosen, by a click or by `Enter`: the active item
is the first the user can take. One that is the value stays shown as chosen, in the box and in the list.

**The list never renders more than `MaxItemsShown` items,** however long `Items` is: over a circuit a list of thousands
would travel whole at each key.

| Key | On the box | In the list |
| --- | --- | --- |
| `Enter`, `↓`, `↑` | Opens the list | `↓` `↑` move the active item, `Enter` takes it |
| A character | Opens the list searching for it | Narrows the list |
| `Esc`, `Tab` | Left to the page | Close the list, the focus back on the box |

The box and the list take these keys for themselves: a dialog's Enter or a grid row's keys around the combo do not see them.
The list is a [`Popup`](Technical_Documentation.md#popup), so opening another popup beside it closes it. A combo inside a
`Popup` of the page opens its list over that popup, which stays open: Esc, or a click outside the list, closes the list
first.

**A closed combo is its box.** The search box, the list and their key handlers are drawn when the list opens, and the keys
of every box of a page are taken by one listener of the combo's module, so a combo registers nothing of its own: a page
with a hundred of them pays two module imports each when it loads. Characters typed on a box while its list opens are
kept and reach the search box.

## InputMultiCombo

Several choices from a list: a box with the items chosen, which opens the list under it with a search box; each item has
a tick, and the list stays open while the user ticks. It is bound to the list of the values chosen, in the order they were
chosen: with `ValueOf` keys of the items, as a form that stores ids wants, or the items themselves. The items come from a
list in memory or, as for `InputCombo`, from a search function of the host.

```razor
<InputMultiCombo Items="_genres" @bind-Value="_album.Genres" Placeholder="Choose the genres" MaxSelected="3" />

<InputMultiCombo Items="_types" ValueOf="t => t.Id" TextOf="t => t.Description" ItemDisabled="t => _usedElsewhere.Contains(t.Id)"
                 Chips="true" @bind-Value="_file.TypeIds" />

<InputMultiCombo TItem="Customer" TValue="int" SearchAsync="SearchCustomersAsync" ValueOf="c => c.Id" TextOf="c => c.Name"
                 TextOfValue="@(id => _order.CustomerNames.GetValueOrDefault(id))" OnChosen="c => _order.CustomerNames[c.Id] = c.Name"
                 OnCleared="() => _order.CustomerNames.Clear()" @bind-Value="_order.CustomerIds" />
```

| Parameter | Type | Default | Description |
| --- | --- | --- | --- |
| `Items` | `IReadOnlyList<TItem>?` | `null` | The items, searched in memory by their text, whatever its case and its accents; under `InvariantGlobalization`, its case only. |
| `SearchAsync` | `Func<string, CancellationToken, Task<IReadOnlyList<TItem>>>?` | `null` | The items for a text typed, the empty one when the list opens. It takes the place of `Items`: the input throws when both are set. |
| `ValueOf` | `Func<TItem, TValue?>?` | the item | The value of an item, what the bound list holds. |
| `TextOf` | `Func<TItem, string?>?` | `ToString` | The text of an item, shown and searched. |
| `TextOfValue` | `Func<TValue, string?>?` | `ToString` | The text of a value chosen that no item has: see below. |
| `ItemTemplate` | `RenderFragment<TItem>?` | `null` | The content of an item in the list. |
| `Placeholder` | `string?` | `null` | The text in the box while nothing is chosen. |
| `MaxSelected` | `int?` | `null` | The most values the user can choose. |
| `ItemDisabled` | `Func<TItem, bool>?` | `null` | The items the user cannot choose; they show, greyed. |
| `Chips` | `bool` | `false` | Shows each value chosen in a box of its own; by default they are one line of text. |
| `MaxItemsShown` | `int` | `100` | The most items the list shows at once, 1 or more; beyond them it asks the user to type. |
| `OnChosen` | `EventCallback<TItem>` | | Raised with the item the user ticks; unticking raises nothing. |
| `OnCleared` | `EventCallback` | | Raised when the user unticks the last value chosen. |

**The bound value is an `IReadOnlyList<TValue>`,** and so must be the property `@bind-Value` names: the input gives the
host a new list at every change, with the values in the order they were chosen, and never changes the list it was given.
A property of another type, a `List<T>` of a model, is bound with the three parameters `@bind-Value` stands for, the
change copying the list:

```razor
<InputMultiCombo Items="_genres" Value="_album.GenreIds" ValueChanged="(IReadOnlyList<string> ids) => _album.GenreIds = [.. ids]"
                 ValueExpression="() => _album.GenreIds" />
```

`@bind-Value:get` and `@bind-Value:set` do not serve here: the setter they build takes the property's own type.

**The box** shows the texts of the values chosen on one line, separated by commas and cut when they do not fit, so a
form's fields keep one height; with `Chips` each has a box of its own and the input grows by as many lines as they take.

**What is refused is a new choice, never taking one back.** At `MaxSelected` the items not chosen are greyed, and so are
those `ItemDisabled` names; an item already chosen can still be unticked, also when the host disables it afterwards.

**A value chosen that no item has,** one whose item the host no longer offers, still shows in the box, with the text
`TextOfValue` gives it, and ticked at the top of the list, where the user can take it back.

**A search function** is called as `InputCombo`'s is: with the empty text when the list opens, and once the user pauses
for the text typed, the call for an earlier text cancelled. The list is its answer, with the values chosen that the answer
does not hold at the top, ticked, when their text matches. An item the user ticked in this input is known and shows its
own text; a value that comes from the host has no item to show, so it shows the text `TextOfValue` gives it, the names a
model keeps beside the ids, or without it the value's `ToString`. `OnChosen` gives the host each item the user ticks, to
keep those names up to date or to fill other fields from it, and `OnCleared` tells it the user unticked the last one, as
`InputCombo`'s does for its clear button. Both are raised as `InputCombo`'s are, also for a change the host refuses.

The keys are those of [`InputCombo`](#inputcombo), with one difference: in the list `Enter` ticks or unticks the active
item and the list stays open; `Esc` or `Tab` close it. A value is taken back in the list, not in the box.

## Values kept by name

A page whose fields are not the members of a class, a form built from a definition for one, still uses an `EditForm`: each
value goes in a holder with a `Value` property, kept by the field's name, and the inputs bind to it. The edit context
knows the field as the holder and `Value`, so the page's own checks put their messages there and a
`PopupValidationMessage` shows them.

```razor
<EditForm EditContext="_editContext" OnValidSubmit="SaveAsync">
    <label for="country">Country</label>
    <InputCombo id="country" Items="_countries" @bind-Value="Country.Value" />
    <PopupValidationMessage For="@(() => Country.Value)" />
</EditForm>

@code {
    private sealed class Holder<T>
    {
        public T? Value { get; set; }
    }

    private readonly Dictionary<string, object> _fields = new() { ["Country"] = new Holder<string>() };
    private EditContext _editContext = null!;
    private ValidationMessageStore _errors = null!;

    private Holder<string> Country => (Holder<string>)_fields["Country"];

    protected override void OnInitialized()
    {
        _editContext = new(_fields);
        _errors = new(_editContext);
        _editContext.OnValidationRequested += (_, _) =>
        {
            _errors.Clear();
            if (Country.Value == null)
                _errors.Add(new FieldIdentifier(Country, nameof(Holder<string>.Value)), "Choose a country");
            _editContext.NotifyValidationStateChanged();
        };
    }
}
```

A rule that changes other fields goes in `OnFieldChanged` of the edit context: it sets the holders' values and calls
`StateHasChanged`, and each input shows its holder's value at the render that follows.

## In a grid

An input is the editor of a column through its `EditTemplate`, bound to the row under the row's edit context:

```razor
<GridColumn EFProperty="@(x => x.Album)" Name="Album" Label="Album">
    <EditTemplate>
        <InputCombo Items="_albums" ValueOf="a => (int?)a.Id" TextOf="a => a.Title" aria-label="Album" @bind-Value="context.Item.AlbumId" />
    </EditTemplate>
</GridColumn>
```

Give it an `aria-label`, as here: a screen reader does not name it after the column, as it does the grid's own editors.

Enter on the box opens its list and Enter in the list takes an item; the row is posted by Enter anywhere else in it, and
Esc with the list closed cancels the row.

## Theming

The inputs, but for `InputDateTime`, take the editors' properties, each with the fallback an editor in a grid has, and the
theme's own for the rest.

| Property | Falls back to | Used for |
| --- | --- | --- |
| `--glazor-editor-bg` | `--glazor-popup-bg` | The background of a box and of a button of a choice |
| `--glazor-fg` | | The text of a box and of a button of a choice; by default the page's own colour |
| `--glazor-editor-border` | `--glazor-header-border` | Their border |
| `--glazor-editor-focus` | `--glazor-primary-bg` | The focus ring, and the radio buttons' accent |
| `--glazor-message-border` | | An invalid input |
| `--glazor-primary-bg`, `--glazor-primary-fg` | | The button chosen of a choice |
| `--glazor-row-current-bg`, `--glazor-popup-hover-bg` | | The active item of a list, and the one under the mouse |
| `--glazor-no-data-fg` | | A placeholder, a help text, a disabled input |

A host styled by another framework maps them once, on `:root` or on an ancestor of its forms. For Bootstrap:

```css
:root {
    --glazor-editor-bg: var(--bs-body-bg);
    --glazor-editor-border: var(--bs-border-color);
    --glazor-editor-focus: var(--bs-primary);
}
```

## Rendering cost

An input renders again whenever its parent does, as any component whose parameters include a list, a template or a
callback. In a form of a few fields that is nothing. A page with hundreds of inputs wraps each in a component of its own
that renders only when its field changed, by overriding `ShouldRender`: an input under it is then not asked at all.
