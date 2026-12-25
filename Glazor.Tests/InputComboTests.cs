using Bunit;
using Glazor.Inputs;
using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using System.Linq.Expressions;

namespace Glazor.Tests;

/// <summary>
/// A combo opens a list under its box, narrows it by the text typed in its search box and takes the item chosen with a click
/// or with the arrows and Enter. It is one of Blazor's inputs, bound to the value of the item, the item itself or a key of it;
/// its list comes from memory or from a search function of the host.
/// </summary>
public class InputComboTests
{
    private static readonly string[] Cities = ["Ancona", "Bari", "Como", "Forlì", "Imola"];

    private sealed class Host : ComponentBase
    {
        public string? Value { get; set; }
        [Parameter] public bool Disabled { get; set; }
        [Parameter] public bool Clearable { get; set; }
        [Parameter] public int MaxItemsShown { get; set; } = 100;
        [Parameter] public Func<string, CancellationToken, Task<IReadOnlyList<string>>>? SearchAsync { get; set; }
        [Parameter] public Func<string, bool>? ItemDisabled { get; set; }
        [Parameter] public RenderFragment<string>? ItemTemplate { get; set; }
        public List<string?> Changes = [];
        public List<string> Chosen = [];
        public int Cleared;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<InputCombo<string, string>>(0);
            builder.AddAttribute(10, "OnChosen", EventCallback.Factory.Create<string>(this, item => Chosen.Add(item)));
            builder.AddAttribute(11, "OnCleared", EventCallback.Factory.Create(this, () => Cleared++));
            builder.AddAttribute(1, "Items", SearchAsync == null ? Cities : null);
            builder.AddAttribute(2, "SearchAsync", SearchAsync);
            builder.AddAttribute(3, "Value", Value);
            builder.AddAttribute(4, "disabled", Disabled);
            builder.AddAttribute(5, "Clearable", Clearable);
            builder.AddAttribute(6, "MaxItemsShown", MaxItemsShown);
            builder.AddAttribute(7, "ValueChanged", EventCallback.Factory.Create<string>(this, value =>
            {
                Changes.Add(value);
                Value = value;
            }));
            builder.AddAttribute(8, "ValueExpression", (Expression<Func<string>>)(() => Value!));
            builder.AddAttribute(9, "ItemDisabled", ItemDisabled);
            builder.AddAttribute(12, "ItemTemplate", ItemTemplate);
            builder.CloseComponent();
        }
    }

    /// <summary>The popup and the combo call their modules; here the calls go nowhere, and the popup counts as shown.</summary>
    private static BunitContext NewComboContext()
    {
        BunitContext ctx = NewContext();
        ctx.JSInterop.SetupModule("./_content/Glazor/Misc/Popup.razor.js").Mode = JSRuntimeMode.Loose;
        ctx.JSInterop.SetupModule("./_content/Glazor/Inputs/InputCombo.razor.js").Mode = JSRuntimeMode.Loose;
        return ctx;
    }

    private static Task OpenAsync<T>(IRenderedComponent<T> cut) where T : class, IComponent => cut.Find("button.combo-button").ClickAsync(new MouseEventArgs());

    private static string[] Options<T>(IRenderedComponent<T> cut) where T : class, IComponent => cut.FindAll("[role=option]").Select(o => o.TextContent.Trim()).ToArray();

    private static Task KeyAsync<T>(IRenderedComponent<T> cut, string key) where T : class, IComponent => cut.InvokeAsync(() =>
        cut.FindComponents<KeyAction>().Single(k => k.Instance.Key == key && k.Instance.BindAncestorWithTag == "dialog" && !k.Instance.ShiftKey).Instance.ProcessAsync(null, null, null));

    /// <summary>
    /// The box opens the list with every item; the text typed narrows it, whatever its case and its accents; a click on an
    /// item makes it the value and closes the list.
    /// </summary>
    [Test]
    public async Task TheListOpensNarrowsAndAClickChoosesTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("false"));
        await OpenAsync(cut);
        Assert.Multiple(() =>
        {
            Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("true"));
            Assert.That(Options(cut), Is.EqualTo(Cities));
            Assert.That(cut.Find("[role=listbox]").Id, Is.EqualTo(cut.Find("button.combo-button").GetAttribute("aria-controls")), "the box names its list");
        });
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "LI" });
        Assert.That(Options(cut), Is.EqualTo(new[] { "Forlì" }), "no case, no accent");
        await cut.Find("[role=option]").ClickAsync(new MouseEventArgs());
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "Forlì" }));
            Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("false"), "choosing closes the list");
            Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("Forlì"));
        });
    }

    /// <summary>While the browser opens the list, not filled yet, it shows as loading, not as one with no match; the items take the note's place.</summary>
    [Test]
    public async Task AListThatOpensDoesNotSayNoMatchTest([Values] bool searched)
    {
        using BunitContext ctx = NewComboContext();
        var popup = ctx.JSInterop.SetupModule("./_content/Glazor/Misc/Popup.razor.js");
        var show = popup.SetupVoid("show", _ => true);   // answered below, as over a slow circuit
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> search = (_, _) => Task.FromResult<IReadOnlyList<string>>(Cities);
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, searched ? search : null));
        Task opening = OpenAsync(cut);
        cut.WaitForAssertion(() => Assert.That(show.Invocations, Has.Count.EqualTo(1)));
        Assert.That(cut.Find(".combo-note").TextContent, Is.EqualTo("Loading"));
        show.SetVoidResult();
        await opening;
        Assert.That(cut.FindAll(".combo-note"), Is.Empty);
        Assert.That(Options(cut), Is.EqualTo(Cities));
    }

    /// <summary>
    /// What a screen reader follows: the box says it opens a dialog, the list it holds is shown anew with new option ids, so
    /// an active option at the same place is still a new active descendant, and the notes are in a live region apart from
    /// the list, which holds options only.
    /// </summary>
    [Test]
    public async Task AScreenReaderHearsTheListChangeTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        Assert.That(cut.Find("button.combo-button").GetAttribute("aria-haspopup"), Is.EqualTo("dialog"));
        await OpenAsync(cut);
        string before = cut.Find("input.combo-search").GetAttribute("aria-activedescendant")!;
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "o" });
        string after = cut.Find("input.combo-search").GetAttribute("aria-activedescendant")!;
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "zz" });
        Assert.Multiple(() =>
        {
            Assert.That(after, Is.Not.EqualTo(before), "the first option of another list");
            Assert.That(cut.Find("[role=status] .combo-note").TextContent, Is.EqualTo("No match"));
            Assert.That(cut.FindAll("[role=listbox] .combo-note"), Is.Empty);
        });
    }

    /// <summary>
    /// The first item is the active one, the item chosen when it is in the list; the arrows move it, never past the ends, the
    /// search box names it for a screen reader, and Enter takes it.
    /// </summary>
    [Test]
    public async Task TheArrowsMoveTheActiveOptionAndEnterTakesItTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        cut.Instance.Value = "Como";
        cut.Render();
        await OpenAsync(cut);
        string Active() => cut.Find("[role=option].active").TextContent.Trim();
        Assert.That(Active(), Is.EqualTo("Como"), "the list opens on the item chosen");
        await KeyAsync(cut, "ArrowDown");
        await KeyAsync(cut, "ArrowDown");
        await KeyAsync(cut, "ArrowDown");
        Assert.Multiple(() =>
        {
            Assert.That(Active(), Is.EqualTo("Imola"), "the last item, not past it");
            Assert.That(cut.Find("input.combo-search").GetAttribute("aria-activedescendant"), Is.EqualTo(cut.Find("[role=option].active").Id));
            Assert.That(cut.Find("[role=option][aria-selected=true]").TextContent.Trim(), Is.EqualTo("Como"), "selected is the value, active the one the arrows are on");
        });
        await KeyAsync(cut, "ArrowUp");
        await KeyAsync(cut, "Enter");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "Forlì" }));
            Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("false"));
        });
    }

    /// <summary>
    /// An item the host disables shows greyed and cannot be chosen, by a click or by Enter: the active item is the first the
    /// user can take, and a click on a disabled one leaves the list open and the value as it was.
    /// </summary>
    [Test]
    public async Task ADisabledItemShowsAndIsNotChosenTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.ItemDisabled, city => city == "Ancona"));
        await OpenAsync(cut);
        var options = cut.FindAll("[role=option]");
        Assert.Multiple(() =>
        {
            Assert.That(options[0].GetAttribute("aria-disabled"), Is.EqualTo("true"));
            Assert.That(options[0].ClassList, Does.Contain("refused"));
            Assert.That(options[1].HasAttribute("aria-disabled"), Is.False);
            Assert.That(cut.Find("[role=option].active").TextContent.Trim(), Is.EqualTo("Bari"), "the first item that can be taken");
        });
        await options[0].ClickAsync(new MouseEventArgs());
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.Empty);
            Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("true"), "the list stays open");
        });
        await KeyAsync(cut, "Enter");
        Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "Bari" }));
    }

    /// <summary>A list longer than MaxItemsShown shows that many items and asks to type for the others: it never renders them all.</summary>
    [Test]
    public async Task ALongListShowsItsFirstItemsAndAsksToTypeTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.MaxItemsShown, 3));
        await OpenAsync(cut);
        Assert.Multiple(() =>
        {
            Assert.That(Options(cut), Is.EqualTo(new[] { "Ancona", "Bari", "Como" }));
            Assert.That(cut.Find(".combo-note").TextContent, Is.EqualTo("Type to see the others"));
        });
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "zz" });
        Assert.That(cut.Find(".combo-note").TextContent, Is.EqualTo("No match"));
    }

    /// <summary>
    /// With a search function the list is what the host answers for the text typed; the call for an earlier text is cancelled, and
    /// its answer, arriving late, does not replace the list of the later one.
    /// </summary>
    [Test]
    public async Task ASearchFunctionAnswersTheLatestTextTest()
    {
        using BunitContext ctx = NewComboContext();
        // filled from the renderer's thread once the typing pauses, while the test polls them
        System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<IReadOnlyList<string>>> calls = [];
        System.Collections.Concurrent.ConcurrentDictionary<string, CancellationToken> tokens = [];
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> search = (text, token) =>
        {
            tokens[text] = token;
            return (calls[text] = new()).Task;
        };
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, search));
        Task opening = OpenAsync(cut);
        cut.WaitForAssertion(() => Assert.That(calls.Keys, Is.EqualTo(new[] { "" }), "the list asks for the items of the empty text when it opens"));
        Assert.That(cut.Find(".combo-note").TextContent, Is.EqualTo("Loading"));
        Task typing = cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "b" });
        Assert.That(tokens[""].IsCancellationRequested, Is.True, "the earlier call is told to stop at the key");
        // no render tells of the call: the list changes only when it answers
        Assert.That(() => calls.Keys, Is.EquivalentTo(new[] { "", "b" }).After(5).Seconds.PollEvery(20).MilliSeconds, "asked once the typing pauses");
        calls["b"].SetResult(["Bari"]);
        await typing;
        calls[""].SetResult(Cities);
        await opening;
        cut.Render();
        Assert.That(Options(cut), Is.EqualTo(new[] { "Bari" }), "the late answer of the earlier text is dropped");
    }

    /// <summary>
    /// The search function is called once the user pauses: a key within the wait starts it again, so the host is never asked
    /// for a text the user typed past. The empty text, when the list opens, is asked for at once. While the answer is
    /// awaited no item is active, not even after an arrow: Enter would take one of the list of the earlier text.
    /// </summary>
    [Test]
    public async Task ASearchFunctionIsCalledOnceTheUserPausesTest()
    {
        using BunitContext ctx = NewComboContext();
        List<string> asked = [];
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> search = (text, _) =>
        {
            asked.Add(text);
            return Task.FromResult<IReadOnlyList<string>>(Cities.Where(c => c.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToList());
        };
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, search));
        await OpenAsync(cut);
        Assert.That(asked, Is.EqualTo(new[] { "" }), "the list opens with no wait");
        Task first = cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "b" });
        await KeyAsync(cut, "ArrowDown");
        Assert.Multiple(() =>
        {
            Assert.That(asked, Is.EqualTo(new[] { "" }), "not asked at the key");
            Assert.That(cut.Find(".combo-note").TextContent, Is.EqualTo("Loading"), "the wait shows as loading");
            Assert.That(cut.FindAll("[role=option].active"), Is.Empty, "and Enter has no item of the earlier list to take");
        });
        Task second = cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "ba" });
        await Task.WhenAll(first, second);
        Assert.Multiple(() =>
        {
            Assert.That(asked, Is.EqualTo(new[] { "", "ba" }), "the text typed past is never asked for");
            Assert.That(Options(cut), Is.EqualTo(new[] { "Bari" }));
        });
    }

    /// <summary>
    /// A call that a later text cancelled ends however its provider reports it: SQL Server's throws a SqlException, not an
    /// OperationCanceledException, and the combo ignores it as it ignores the cancellation.
    /// </summary>
    [Test]
    public async Task ACancelledSearchThatThrowsIsIgnoredTest()
    {
        using BunitContext ctx = NewComboContext();
        System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<IReadOnlyList<string>>> calls = [];
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> search = (text, _) => (calls[text] = new()).Task;
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, search));
        Task opening = OpenAsync(cut);
        cut.WaitForAssertion(() => Assert.That(calls.Keys, Is.EqualTo(new[] { "" })));
        Task typing = cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "b" });
        calls[""].SetException(new InvalidOperationException("the provider's own report of the cancellation"));
        await opening;
        Assert.That(() => calls.Keys, Is.EquivalentTo(new[] { "", "b" }).After(5).Seconds.PollEvery(20).MilliSeconds);
        calls["b"].SetResult(["Bari"]);
        await typing;
        Assert.Multiple(() =>
        {
            Assert.That(ctx.Renderer.UnhandledException.IsCompleted, Is.False, "nothing reaches the host");
            Assert.That(Options(cut), Is.EqualTo(new[] { "Bari" }));
        });
    }

    /// <summary>
    /// A search function that throws reaches the host with its exception: the combo does not swallow it.
    /// </summary>
    [Test]
    public async Task ASearchFunctionThatThrowsReachesTheHostTest()
    {
        using BunitContext ctx = NewComboContext();
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> search = (text, _) =>
            text.Length == 0 ? Task.FromResult<IReadOnlyList<string>>(Cities) : throw new InvalidOperationException("the database is gone");
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, search));
        await OpenAsync(cut);
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "b" });
        Exception thrown = await ctx.Renderer.UnhandledException.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(thrown, Is.TypeOf<InvalidOperationException>().With.Message.EqualTo("the database is gone"));
    }

    /// <summary>A search still running when the combo leaves the page is cancelled through its token.</summary>
    [Test]
    public async Task ASearchStillRunningIsCancelledWhenTheComboGoesTest()
    {
        using BunitContext ctx = NewComboContext();
        CancellationToken token = default;
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> search = (_, t) =>
        {
            token = t;
            return new TaskCompletionSource<IReadOnlyList<string>>().Task;   // never answers
        };
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, search));
        _ = OpenAsync(cut);
        cut.WaitForAssertion(() => Assert.That(token.CanBeCanceled, Is.True));
        await ctx.DisposeComponentsAsync();
        Assert.That(token.IsCancellationRequested, Is.True);
    }

    /// <summary>
    /// The template draws the item of the value in the box and each item in the list; the search still goes by the item's
    /// text, not by what the template draws.
    /// </summary>
    [Test]
    public async Task TheTemplateDrawsTheBoxAndTheListTest()
    {
        using BunitContext ctx = NewComboContext();
        RenderFragment<string> template = city => builder =>
        {
            builder.OpenElement(0, "b");
            builder.AddContent(1, city.ToUpperInvariant());
            builder.CloseElement();
        };
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.ItemTemplate, template));
        cut.Instance.Value = "Bari";
        cut.Render();
        Assert.That(cut.Find("button.combo-button b").TextContent, Is.EqualTo("BARI"));
        await OpenAsync(cut);
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "com" });
        Assert.That(cut.FindAll("[role=option] b").Select(e => e.TextContent), Is.EqualTo(new[] { "COMO" }));
    }

    private sealed record City(int Id, string Name);

    private sealed class Trip
    {
        public int? CityId { get; set; } = 2;
    }

    private static readonly City[] CityRows = [new(1, "Ancona"), new(2, "Bari"), new(3, "Como")];

    /// <summary>
    /// With ValueOf the combo is bound to a key of the item, as a form that stores ids is: the box shows the text of the item
    /// with the bound key, a click writes the key of the item clicked, and the host hears which item it was.
    /// </summary>
    [Test]
    public async Task WithValueOfTheBoundValueIsAKeyOfTheItemTest()
    {
        using BunitContext ctx = NewComboContext();
        Trip trip = new();
        List<City?> chosen = [];
        var cut = ctx.Render<InputCombo<City, int?>>(ps => ps
            .Add(c => c.Items, CityRows)
            .Add(c => c.ValueOf, c => c.Id)
            .Add(c => c.TextOf, c => c.Name)
            .Add(c => c.Value, trip.CityId)
            .Add(c => c.ValueChanged, id => trip.CityId = id)
            .Add(c => c.ValueExpression, () => trip.CityId)
            .Add(c => c.OnChosen, city => chosen.Add(city)));
        Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("Bari"), "the item whose key is the value");
        await OpenAsync(cut);
        Assert.That(cut.Find("[role=option][aria-selected=true]").TextContent.Trim(), Is.EqualTo("Bari"));
        await cut.FindAll("[role=option]")[2].ClickAsync(new MouseEventArgs());
        Assert.Multiple(() =>
        {
            Assert.That(trip.CityId, Is.EqualTo(3));
            Assert.That(chosen, Is.EqualTo(new[] { CityRows[2] }), "the item, for a host that keeps more of it than its key");
            Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("Como"));
        });
    }

    /// <summary>
    /// With a search function the combo has no list to find the item of a key in: a value that comes from the host shows the
    /// text the host gives for it, and an item the user chooses shows its own.
    /// </summary>
    [Test]
    public async Task WithASearchFunctionAHostValueShowsTheHostsTextTest()
    {
        using BunitContext ctx = NewComboContext();
        Trip trip = new();
        var cut = ctx.Render<InputCombo<City, int?>>(ps => ps
            .Add(c => c.SearchAsync, (text, _) => Task.FromResult<IReadOnlyList<City>>(CityRows))
            .Add(c => c.ValueOf, c => c.Id)
            .Add(c => c.TextOf, c => c.Name)
            .Add(c => c.TextOfValue, _ => "Bari (as stored)")
            .Add(c => c.Value, trip.CityId)
            .Add(c => c.ValueChanged, id => trip.CityId = id)
            .Add(c => c.ValueExpression, () => trip.CityId));
        Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("Bari (as stored)"));
        await OpenAsync(cut);
        await cut.FindAll("[role=option]")[0].ClickAsync(new MouseEventArgs());
        Assert.Multiple(() =>
        {
            Assert.That(trip.CityId, Is.EqualTo(1));
            Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("Ancona"), "the item chosen is known: its own text");
        });
    }

    /// <summary>
    /// The host may refuse a choice, or a clear, and give the value back: with a search function too the box shows the text of the
    /// item chosen before, however many changes in a row are refused.
    /// </summary>
    [Test]
    public async Task ARefusedChangeKeepsTheTextOfTheItemTest([Values] bool clear)
    {
        using BunitContext ctx = NewComboContext();
        Trip trip = new() { CityId = null };
        var cut = ctx.Render<InputCombo<City, int?>>(ps => ps
            .Add(c => c.SearchAsync, (text, _) => Task.FromResult<IReadOnlyList<City>>(CityRows))
            .Add(c => c.ValueOf, c => c.Id)
            .Add(c => c.TextOf, c => c.Name)
            .Add(c => c.Clearable, true)
            .Add(c => c.Value, trip.CityId)
            .Add(c => c.ValueChanged, _ => { })
            .Add(c => c.ValueExpression, () => trip.CityId));
        async Task ChooseAsync(int at)
        {
            await OpenAsync(cut);
            await cut.FindAll("[role=option]")[at].ClickAsync(new MouseEventArgs());
        }
        void HostGives(int? id) => cut.Render(ps => ps.Add(c => c.Value, id));
        await ChooseAsync(0);
        HostGives(1);
        for (int i = 0; i < 2; i++)
        {
            await (clear ? cut.Find("button.combo-clear").ClickAsync(new MouseEventArgs()) : ChooseAsync(i + 1));
            HostGives(1);
            Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("Ancona"));
        }
    }

    /// <summary>
    /// The clear button shows only with a value on a combo that is clearable, and takes the choice back: the host hears of it
    /// by OnCleared, not by OnChosen. The button goes with the value, so the box takes the focus: it would fall to the page,
    /// where Esc does not reach a grid editing the row.
    /// </summary>
    [Test]
    public async Task TheClearButtonTakesTheChoiceBackTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Clearable, true));
        Assert.That(cut.FindAll("button.combo-clear"), Is.Empty, "nothing to clear yet");
        string? box = cut.Find("button.combo-button").GetAttribute("blazor:elementReference");   // bUnit drops it at the next render
        cut.Instance.Value = "Bari";
        cut.Render();
        var clear = cut.Find("button.combo-clear");
        Assert.That(clear.GetAttribute("aria-label"), Is.EqualTo("Clear"), "an icon button has a name");
        await clear.ClickAsync(new MouseEventArgs());
        string? focused = ctx.JSInterop.Invocations.LastOrDefault(i => i.Identifier.EndsWith("focus")).Arguments?.OfType<ElementReference>().Single().Id;
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new string?[] { null }));
            Assert.That(focused, Is.Not.Null.And.EqualTo(box), "the box has the focus");
            Assert.That(cut.Instance.Cleared, Is.EqualTo(1));
            Assert.That(cut.Instance.Chosen, Is.Empty, "a clear is no choice");
            Assert.That(cut.FindAll("button.combo-clear"), Is.Empty);
        });
    }

    /// <summary>
    /// A page may hold a hundred combos: one that is closed draws its box and nothing else, no search box, no list and no key
    /// handler of its own, and its calls to the browser are two imports, its popup's module and its own, which takes the keys
    /// of every box.
    /// </summary>
    [Test]
    public async Task AClosedComboCostsTwoImportsTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        Assert.Multiple(() =>
        {
            Assert.That(cut.FindComponents<KeyAction>(), Is.Empty, "no key handler registered for a closed combo");
            Assert.That(cut.FindAll("input.combo-search"), Is.Empty);
            Assert.That(cut.FindAll("[role=listbox]"), Is.Empty);
            Assert.That(ctx.JSInterop.Invocations.Select(i => i.Identifier), Is.EqualTo(new[] { "import", "import" }));
        });
        await OpenAsync(cut);
        Assert.That(cut.FindAll("input.combo-search"), Has.Count.EqualTo(1), "the list's content comes with the list");
    }

    /// <summary>The host disables the combo with the disabled attribute, as one of Blazor's inputs: it does not open, and offers nothing to clear.</summary>
    [Test]
    public async Task ADisabledComboDoesNotOpenTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Disabled, true).Add(h => h.Clearable, true));
        cut.Instance.Value = "Bari";
        cut.Render();
        await OpenAsync(cut);
        Assert.Multiple(() =>
        {
            Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("false"));
            Assert.That(cut.Find("button.combo-button").HasAttribute("disabled"), Is.True);
            Assert.That(cut.FindAll("button.combo-clear"), Is.Empty);
        });
    }

    /// <summary>
    /// A combo the host disables while its list is open refuses a choice itself: the list's handlers stay on the circuit,
    /// where a client that does not follow the page can still call them.
    /// </summary>
    [Test]
    public async Task ADisabledComboRefusesAChoiceFromItsOpenListTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        await OpenAsync(cut);
        cut.Render(ps => ps.Add(h => h.Disabled, true));
        await cut.FindAll("[role=option]").Single(o => o.TextContent.Trim() == "Bari").ClickAsync(new MouseEventArgs());
        Assert.That(cut.Instance.Changes, Is.Empty);
    }

    /// <summary>
    /// The placeholder of an empty combo has a class of the library's own. A class named <c>placeholder</c> is one Bootstrap
    /// styles as a grey loading block, which in a Bootstrap page covered the text.
    /// </summary>
    [Test]
    public void ThePlaceholderHasAClassOfItsOwnTest()
    {
        using BunitContext ctx = NewComboContext();
        Trip trip = new() { CityId = null };
        var cut = ctx.Render<InputCombo<City, int?>>(ps => ps
            .Add(c => c.Items, CityRows)
            .Add(c => c.ValueOf, c => c.Id)
            .Add(c => c.TextOf, c => c.Name)
            .Add(c => c.Placeholder, "Choose a city")
            .Add(c => c.Value, trip.CityId)
            .Add(c => c.ValueExpression, () => trip.CityId));
        var text = cut.Find(".combo-text");
        Assert.Multiple(() =>
        {
            Assert.That(text.TextContent.Trim(), Is.EqualTo("Choose a city"), "an empty combo shows its placeholder");
            Assert.That(text.ClassList, Does.Contain("combo-placeholder"), "under the library's own class");
            Assert.That(text.ClassList, Does.Not.Contain("placeholder"), "and not under the one Bootstrap styles");
        });
    }

    /// <summary>
    /// A page may render first over an empty list and fill that same list when its data arrives: the box then shows the text
    /// of the item of the value, not the value it showed while the list had no item for it.
    /// </summary>
    [Test]
    public void AListFilledInPlaceShowsTheItemOfTheValueTest()
    {
        using BunitContext ctx = NewComboContext();
        Trip trip = new() { CityId = 2 };
        List<City> cities = [];
        var cut = ctx.Render<InputCombo<City, int?>>(ps => ps
            .Add(c => c.Items, cities)
            .Add(c => c.ValueOf, c => c.Id)
            .Add(c => c.TextOf, c => c.Name)
            .Add(c => c.Value, trip.CityId)
            .Add(c => c.ValueExpression, () => trip.CityId));
        Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("2"), "no item yet: the value itself");
        cities.AddRange(CityRows);
        cut.Render();
        Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo(CityRows.Single(c => c.Id == 2).Name));
    }

    /// <summary>
    /// A page that gives the combo a new list looks the value up in it: a renamed item shows its new text, and an item the
    /// list no longer has shows as the value.
    /// </summary>
    [Test]
    public void ANewListShowsItsOwnItemOfTheValueTest()
    {
        using BunitContext ctx = NewComboContext();
        Trip trip = new() { CityId = 2 };
        var cut = ctx.Render<InputCombo<City, int?>>(ps => ps
            .Add(c => c.Items, new City[] { new(1, "Ancona"), new(2, "Bari") })
            .Add(c => c.ValueOf, c => c.Id)
            .Add(c => c.TextOf, c => c.Name)
            .Add(c => c.Value, trip.CityId)
            .Add(c => c.ValueExpression, () => trip.CityId));
        Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("Bari"));
        cut.Render(ps => ps.Add(c => c.Items, new City[] { new(1, "Ancona"), new(2, "Barletta") }));
        Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("Barletta"), "a renamed item");
        cut.Render(ps => ps.Add(c => c.Items, new City[] { new(1, "Ancona") }));
        Assert.That(cut.Find(".combo-text").TextContent.Trim(), Is.EqualTo("2"), "an item no longer offered");
    }

    /// <summary>The host's attributes go on the box, which a label of the page can point at by its id: the ARIA ones too.</summary>
    [Test]
    public void TheHostsAttributesGoOnTheBoxTest()
    {
        using BunitContext ctx = NewComboContext();
        Trip trip = new();
        var cut = ctx.Render<InputCombo<City, int?>>(ps => ps
            .Add(c => c.Items, CityRows)
            .Add(c => c.ValueOf, c => c.Id)
            .Add(c => c.ValueExpression, () => trip.CityId)
            .AddUnmatched("id", "city")
            .AddUnmatched("aria-describedby", "city-help")
            .AddUnmatched("aria-required", "true"));
        var box = cut.Find("button.combo-button");
        Assert.Multiple(() =>
        {
            Assert.That(box.Id, Is.EqualTo("city"));
            Assert.That(box.GetAttribute("role"), Is.EqualTo("combobox"));
            Assert.That(box.GetAttribute("aria-describedby"), Is.EqualTo("city-help"));
            Assert.That(box.GetAttribute("aria-required"), Is.EqualTo("true"));
        });
    }
}
