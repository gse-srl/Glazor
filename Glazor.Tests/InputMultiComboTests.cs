using Bunit;
using Glazor.Inputs;
using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using System.Linq.Expressions;

namespace Glazor.Tests;

/// <summary>
/// A combo of several choices opens a list where each item has a tick, and stays open while the user ticks. It is one of
/// Blazor's inputs, bound to the list of the values chosen, in the order they were chosen: a new list at every change.
/// </summary>
public class InputMultiComboTests
{
    private sealed record City(int Id, string Name);

    private static readonly City[] Cities = [new(1, "Ancona"), new(2, "Bari"), new(3, "Como"), new(4, "Forlì")];

    private sealed class Host : ComponentBase
    {
        public IReadOnlyList<int> Value { get; set; } = [];
        [Parameter] public bool Disabled { get; set; }
        [Parameter] public bool Chips { get; set; }
        [Parameter] public int? MaxSelected { get; set; }
        [Parameter] public Func<City, bool>? ItemDisabled { get; set; }
        [Parameter] public Func<string, CancellationToken, Task<IReadOnlyList<City>>>? SearchAsync { get; set; }
        [Parameter] public RenderFragment<City>? ItemTemplate { get; set; }
        public List<string> Changes = [];
        public List<string> Chosen = [];
        public int Cleared;
        public string HostTextPrefix = "City";

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<InputMultiCombo<City, int>>(0);
            builder.AddAttribute(1, "Items", SearchAsync == null ? (IReadOnlyList<City>)Cities : null);
            builder.AddAttribute(13, "SearchAsync", SearchAsync);
            builder.AddAttribute(14, "OnChosen", EventCallback.Factory.Create<City>(this, city => Chosen.Add(city.Name)));
            builder.AddAttribute(15, "OnCleared", EventCallback.Factory.Create(this, () => Cleared++));
            builder.AddAttribute(2, "ValueOf", (Func<City, int>)(c => c.Id));
            builder.AddAttribute(3, "TextOf", (Func<City, string?>)(c => c.Name));
            builder.AddAttribute(4, "TextOfValue", (Func<int, string?>)(id => $"{HostTextPrefix} {id}"));
            builder.AddAttribute(5, "Placeholder", "Choose the cities");
            builder.AddAttribute(6, "Value", Value);
            builder.AddAttribute(7, "disabled", Disabled);
            builder.AddAttribute(8, "Chips", Chips);
            builder.AddAttribute(9, "MaxSelected", MaxSelected);
            builder.AddAttribute(10, "ItemDisabled", ItemDisabled);
            builder.AddAttribute(11, "ValueChanged", EventCallback.Factory.Create<IReadOnlyList<int>>(this, value =>
            {
                Changes.Add(string.Join(",", value));
                Value = value;
            }));
            builder.AddAttribute(12, "ValueExpression", (Expression<Func<IReadOnlyList<int>>>)(() => Value));
            builder.AddAttribute(16, "ItemTemplate", ItemTemplate);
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

    private static Task OpenAsync(IRenderedComponent<Host> cut) => cut.Find("button.combo-button").ClickAsync(new MouseEventArgs());

    private static string[] Ticked(IRenderedComponent<Host> cut) => cut.FindAll("[role=option][aria-selected=true]").Select(o => o.TextContent.Trim()).ToArray();

    private static Task ClickAsync(IRenderedComponent<Host> cut, string text) =>
        cut.FindAll("[role=option]").Single(o => o.TextContent.Trim() == text).ClickAsync(new MouseEventArgs());

    private static Task KeyAsync(IRenderedComponent<Host> cut, string key) => cut.InvokeAsync(() =>
        cut.FindComponents<KeyAction>().Single(k => k.Instance.Key == key && k.Instance.BindAncestorWithTag == "dialog" && !k.Instance.ShiftKey).Instance.ProcessAsync(null, null, null));

    /// <summary>
    /// A click ticks an item and the list stays open for the next; the value is the keys of the items in the order they were
    /// chosen, not the order of the list, and a click on a ticked item takes it back. The box shows the texts on one line.
    /// </summary>
    [Test]
    public async Task ClicksTickItemsAndTheListStaysOpenTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        Assert.That(cut.Find(".combo-text").TextContent, Is.EqualTo("Choose the cities"), "nothing chosen: the placeholder");
        await OpenAsync(cut);
        await ClickAsync(cut, "Como");
        await ClickAsync(cut, "Ancona");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Find("[role=listbox]").GetAttribute("aria-multiselectable"), Is.EqualTo("true"), "a list of several choices");
            Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("true"), "the list is still open");
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "3", "3,1" }), "the keys, in the order chosen; a new list each time");
            Assert.That(Ticked(cut), Is.EqualTo(new[] { "Ancona", "Como" }), "both ticked in the list");
            Assert.That(cut.Find("button.combo-button .combo-text").TextContent, Is.EqualTo("Como, Ancona"), "the box shows them on one line");
        });
        await ClickAsync(cut, "Como");
        Assert.That(cut.Instance.Changes[^1], Is.EqualTo("1"), "a click on a ticked item takes it back");
    }

    /// <summary>
    /// At the limit the items not chosen are refused, and so is an item the host disabled; an item already chosen can always
    /// be taken back, also when the host disables it afterwards.
    /// </summary>
    [Test]
    public async Task TheLimitAndDisabledItemsRefuseOnlyNewChoicesTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.MaxSelected, 2).Add(h => h.ItemDisabled, c => c.Name == "Bari"));
        cut.Instance.Value = [2];
        cut.Render();
        await OpenAsync(cut);
        await ClickAsync(cut, "Como");
        await ClickAsync(cut, "Forlì");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "2,3" }), "the third choice is refused at the limit of two");
            Assert.That(cut.FindAll("[role=option][aria-disabled=true]").Select(o => o.TextContent.Trim()), Is.EqualTo(new[] { "Ancona", "Forlì" }), "the items not chosen are shown as refused");
        });
        await ClickAsync(cut, "Bari");
        Assert.That(cut.Instance.Changes[^1], Is.EqualTo("3"), "a disabled item that is chosen can be taken back");
        await ClickAsync(cut, "Bari");
        Assert.That(cut.Instance.Changes[^1], Is.EqualTo("3"), "but not chosen again");
    }

    /// <summary>The active item, the one Enter ticks, is the first the user can tick or untick, not a refused one.</summary>
    [Test]
    public async Task TheActiveItemIsTheFirstTheUserCanTakeTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.ItemDisabled, c => c.Name == "Ancona"));
        await OpenAsync(cut);
        Assert.That(cut.Find("[role=option].active").TextContent.Trim(), Is.EqualTo("Bari"));
        await KeyAsync(cut, "Enter");
        Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "2" }));
    }

    /// <summary>
    /// A combo the host disables while its list is open refuses a tick itself, and taking one back too: the list's handlers
    /// stay on the circuit, where a client that does not follow the page can still call them.
    /// </summary>
    [Test]
    public async Task ADisabledComboRefusesATickFromItsOpenListTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        cut.Instance.Value = [2];
        cut.Render();
        await OpenAsync(cut);
        cut.Render(ps => ps.Add(h => h.Disabled, true));
        await ClickAsync(cut, "Como");
        await ClickAsync(cut, "Bari");
        Assert.That(cut.Instance.Changes, Is.Empty);
    }

    private static Task<IReadOnlyList<City>> StartingWith(List<string> asked, string text)
    {
        asked.Add(text);
        return Task.FromResult<IReadOnlyList<City>>(Cities.Where(c => c.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    private static string[] Options(IRenderedComponent<Host> cut) => cut.FindAll("[role=option]").Select(o => o.TextContent.Trim()).ToArray();

    /// <summary>
    /// With a search function the list is what the host answers for the text typed, asked for once the user pauses. An item
    /// the user ticked is known by its text: it shows in the box, and at the top of the list of a later text that it matches
    /// but the host's answer does not hold, where it can be taken back.
    /// </summary>
    [Test]
    public async Task ASearchFunctionGivesTheListAndATickedItemStaysKnownTest()
    {
        using BunitContext ctx = NewComboContext();
        List<string> asked = [];
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, (text, _) => StartingWith(asked, text)));
        await OpenAsync(cut);
        Assert.That(Options(cut), Is.EqualTo(new[] { "Ancona", "Bari", "Como", "Forlì" }));
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "b" });
        Assert.That(Options(cut), Is.EqualTo(new[] { "Bari" }));
        await ClickAsync(cut, "Bari");
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "a" });
        Assert.Multiple(() =>
        {
            Assert.That(asked, Is.EqualTo(new[] { "", "b", "a" }));
            Assert.That(Options(cut), Is.EqualTo(new[] { "Bari", "Ancona" }), "the item ticked first, though the answer for the text does not hold it");
            Assert.That(Ticked(cut), Is.EqualTo(new[] { "Bari" }));
            Assert.That(cut.Find("button.combo-button .combo-text").TextContent, Is.EqualTo("Bari"), "the box knows the item ticked");
        });
        await ClickAsync(cut, "Bari");
        Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "2", "" }), "and takes it back");
    }

    /// <summary>
    /// While the answer for a text is awaited no item is active, not even after an arrow: Enter ticks nothing of the list of
    /// the earlier text.
    /// </summary>
    [Test]
    public async Task WhileASearchIsAwaitedEnterTicksNothingTest()
    {
        using BunitContext ctx = NewComboContext();
        List<string> asked = [];
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, (text, _) => StartingWith(asked, text)));
        await OpenAsync(cut);
        Task typing = cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "c" });
        await KeyAsync(cut, "ArrowDown");
        await KeyAsync(cut, "Enter");
        Assert.That(cut.Instance.Changes, Is.Empty, "nothing of the earlier list is ticked");
        await typing;
        Assert.That(Options(cut), Is.EqualTo(new[] { "Como" }));
    }

    /// <summary>
    /// A search for an earlier text that throws once cancelled is ignored, whatever it throws: SQL Server's provider reports a
    /// query cancelled while it runs as a SqlException. The answer for the later text shows.
    /// </summary>
    [Test]
    public async Task ACancelledSearchThatThrowsIsIgnoredTest()
    {
        using BunitContext ctx = NewComboContext();
        System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<IReadOnlyList<City>>> calls = [];
        Func<string, CancellationToken, Task<IReadOnlyList<City>>> search = (text, _) => (calls[text] = new()).Task;
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, search));
        Task opening = OpenAsync(cut);
        cut.WaitForAssertion(() => Assert.That(calls.Keys, Is.EqualTo(new[] { "" })));
        Task typing = cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "b" });
        calls[""].SetException(new InvalidOperationException("the provider's own report of the cancellation"));
        await opening;
        Assert.That(() => calls.Keys, Is.EquivalentTo(new[] { "", "b" }).After(5).Seconds.PollEvery(20).MilliSeconds);
        calls["b"].SetResult([Cities[1]]);
        await typing;
        Assert.Multiple(() =>
        {
            Assert.That(ctx.Renderer.UnhandledException.IsCompleted, Is.False, "nothing reaches the host");
            Assert.That(Options(cut), Is.EqualTo(new[] { "Bari" }));
        });
    }

    /// <summary>A search function that throws reaches the host with its exception: the combo does not swallow it.</summary>
    [Test]
    public async Task ASearchFunctionThatThrowsReachesTheHostTest()
    {
        using BunitContext ctx = NewComboContext();
        Func<string, CancellationToken, Task<IReadOnlyList<City>>> search = (text, _) =>
            text.Length == 0 ? Task.FromResult<IReadOnlyList<City>>(Cities) : throw new InvalidOperationException("the database is gone");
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
        Func<string, CancellationToken, Task<IReadOnlyList<City>>> search = (_, t) =>
        {
            token = t;
            return new TaskCompletionSource<IReadOnlyList<City>>().Task;   // never answers
        };
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, search));
        _ = OpenAsync(cut);
        cut.WaitForAssertion(() => Assert.That(token.CanBeCanceled, Is.True));
        await ctx.DisposeComponentsAsync();
        Assert.That(token.IsCancellationRequested, Is.True);
    }

    /// <summary>
    /// The template draws the items of the list; a value chosen that no item has keeps its text there, and the box shows the
    /// items' texts, not the template.
    /// </summary>
    [Test]
    public async Task TheTemplateDrawsTheItemsOfTheListTest()
    {
        using BunitContext ctx = NewComboContext();
        RenderFragment<City> template = city => builder =>
        {
            builder.OpenElement(0, "b");
            builder.AddContent(1, city.Name.ToUpperInvariant());
            builder.CloseElement();
        };
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.ItemTemplate, template));
        cut.Instance.Value = [2, 99];
        cut.Render();
        Assert.That(cut.Find("button.combo-button .combo-text").TextContent, Is.EqualTo("Bari, City 99"));
        await OpenAsync(cut);
        Assert.Multiple(() =>
        {
            Assert.That(Options(cut), Is.EqualTo(new[] { "City 99", "ANCONA", "BARI", "COMO", "FORLÌ" }));
            Assert.That(cut.FindAll("[role=option] b"), Has.Count.EqualTo(4), "the value with no item is drawn as text");
        });
    }

    /// <summary>
    /// The host hears of each item the user ticks, by a click or by Enter, after the value has changed; unticking raises
    /// nothing, the value tells it, but unticking the last value chosen raises OnCleared.
    /// </summary>
    [Test]
    public async Task TheHostHearsOfEachItemTickedTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        await OpenAsync(cut);
        await ClickAsync(cut, "Bari");
        await ClickAsync(cut, "Bari");
        Assert.That(cut.Instance.Cleared, Is.EqualTo(1), "the last value unticked");
        await KeyAsync(cut, "Enter");
        await ClickAsync(cut, "Como");
        await ClickAsync(cut, "Como");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Chosen, Is.EqualTo(new[] { "Bari", "Ancona", "Como" }));
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "2", "", "1", "1,3", "1" }));
            Assert.That(cut.Instance.Cleared, Is.EqualTo(1), "a value is left: not cleared");
        });
    }

    /// <summary>
    /// With a search function a value that comes from the host has no item to give its text: the box shows the host's text
    /// for it, and the list ticks the item when the host's answer holds it.
    /// </summary>
    [Test]
    public async Task WithASearchFunctionAHostValueShowsTheHostsTextTest()
    {
        using BunitContext ctx = NewComboContext();
        List<string> asked = [];
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.SearchAsync, (text, _) => StartingWith(asked, text)));
        cut.Instance.Value = [2];
        cut.Render();
        Assert.That(cut.Find("button.combo-button .combo-text").TextContent, Is.EqualTo("City 2"));
        await OpenAsync(cut);
        Assert.Multiple(() =>
        {
            Assert.That(Options(cut), Is.EqualTo(new[] { "Ancona", "Bari", "Como", "Forlì" }), "no line of its own: the answer holds its item");
            Assert.That(Ticked(cut), Is.EqualTo(new[] { "Bari" }));
        });
    }

    /// <summary>
    /// The box follows the host: a text of a value with no item that changes after the first render, the names a model reads
    /// after the ids, and a value the host adds to the list it gave.
    /// </summary>
    [Test]
    public void TheBoxFollowsTheHostsTextsAndListTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        List<int> ids = [9];
        cut.Instance.Value = ids;
        cut.Render();
        Assert.That(cut.Find("button.combo-button .combo-text").TextContent, Is.EqualTo("City 9"));
        cut.Instance.HostTextPrefix = "Town";
        cut.Render();
        Assert.That(cut.Find("button.combo-button .combo-text").TextContent, Is.EqualTo("Town 9"), "the host's text read again");
        ids.Add(2);
        cut.Render();
        Assert.That(cut.Find("button.combo-button .combo-text").TextContent, Is.EqualTo("Town 9, Bari"), "the value added to the same list");
    }

    /// <summary>
    /// A value chosen that no item has, one the host no longer offers, still shows in the box with its own text and, ticked,
    /// at the top of the list, where the user can take it back. With Chips each value has a box of its own.
    /// </summary>
    [Test]
    public async Task AValueWithoutItemShowsAndCanBeTakenBackTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Chips, true));
        cut.Instance.Value = [9, 2];
        cut.Render();
        Assert.That(cut.FindAll("button.combo-button .combo-chip").Select(c => c.TextContent), Is.EqualTo(new[] { "City 9", "Bari" }), "a chip for each value, the unknown one with the host's text");
        await OpenAsync(cut);
        Assert.That(cut.FindAll("[role=option]").Select(o => o.TextContent.Trim()), Is.EqualTo(new[] { "City 9", "Ancona", "Bari", "Como", "Forlì" }), "the unknown value comes first");
        await ClickAsync(cut, "City 9");
        Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "2" }), "and can be taken back");
    }

    /// <summary>The text typed narrows the list, Enter ticks the active item without closing, and Esc closes.</summary>
    [Test]
    public async Task TheSearchNarrowsAndEnterTicksTheActiveItemTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>();
        await OpenAsync(cut);
        await cut.Find("input.combo-search").InputAsync(new ChangeEventArgs { Value = "forli" });
        Assert.That(cut.FindAll("[role=option]").Select(o => o.TextContent.Trim()), Is.EqualTo(new[] { "Forlì" }), "whatever its case and its accents");
        await KeyAsync(cut, "Enter");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "4" }), "Enter ticks the active item");
            Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("true"), "and the list stays open");
        });
        await KeyAsync(cut, "Escape");
        Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("false"), "Esc closes it");
    }

    /// <summary>
    /// A page may render first over an empty list and fill that same list when its data arrives: the box then shows the texts
    /// of the items chosen, not the values it showed while the list had no item for them.
    /// </summary>
    [Test]
    public void AListFilledInPlaceShowsTheItemsChosenTest()
    {
        using BunitContext ctx = NewComboContext();
        IReadOnlyList<int> value = [2];
        List<City> cities = [];
        var cut = ctx.Render<InputMultiCombo<City, int>>(ps => ps
            .Add(c => c.Items, cities)
            .Add(c => c.ValueOf, c => c.Id)
            .Add(c => c.TextOf, c => c.Name)
            .Add(c => c.Value, value)
            .Add(c => c.ValueExpression, () => value));
        Assert.That(cut.Find(".combo-text").TextContent, Is.EqualTo("2"), "no item yet: the value itself");
        cities.AddRange(Cities);
        cut.Render();
        Assert.That(cut.Find(".combo-text").TextContent, Is.EqualTo("Bari"));
    }

    /// <summary>A disabled combo does not open.</summary>
    [Test]
    public async Task ADisabledComboDoesNotOpenTest()
    {
        using BunitContext ctx = NewComboContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Disabled, true));
        await OpenAsync(cut);
        Assert.Multiple(() =>
        {
            Assert.That(cut.Find("button.combo-button").GetAttribute("aria-expanded"), Is.EqualTo("false"));
            Assert.That(cut.Find("button.combo-button").HasAttribute("disabled"), Is.True);
        });
    }
}
