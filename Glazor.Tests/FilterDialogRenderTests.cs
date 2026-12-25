using Bunit;
using Glazor.Grds.Filters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Glazor.Tests;

/// <summary>
/// The filter dialogs through their renderers. The set dialogs put a MultiSelGrid over the definition's values model, so
/// what the user sees depends on that model registering a column: the wrapper contributes the selection column only.
/// </summary>
public class FilterDialogRenderTests
{
    /// <summary>
    /// SetDef's values model registered no column, so its dialog was a list of unlabelled checkboxes.
    /// </summary>
    [Test]
    public void SetDefDialogShowsTheValuesTest()
    {
        using BunitContext ctx = NewContext();
        SetDef<string> def = new(true) { AllValues = ["alpha", "beta", "gamma"] };
        var cut = ctx.Render<DynaSetDefRenderer<SetDef<string>, string, string>>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 4);   // include-null, select-all, one per value
        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain("alpha").And.Contain("beta").And.Contain("gamma"), "each row must show its value");
            Assert.That(cut.FindAll("input[type=checkbox]"), Has.Count.EqualTo(5));
        });
    }

    /// <summary>
    /// A set over a collection column lists the candidates its definition reads, every one checked when it starts full, and
    /// binds "Include null or empty" to the definition.
    /// </summary>
    [Test]
    public async Task DynaValuesInSetDefDialogShowsTheCandidatesTest()
    {
        using BunitContext ctx = NewContext();
        DynaValuesInSetDefSubclassTests.ByCompanyRolesFDef def = new(startFull: true);
        var cut = ctx.Render<DynaValuesInSetDefRenderer<DynaValuesInSetDefSubclassTests.ByCompanyRolesFDef, DynaValuesInSetDefSubclassTests.CompanyRole, int>>(
            ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 5);   // include-null, select-all, one per candidate
        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain("admin").And.Contain("user").And.Contain("guest"));
            Assert.That(cut.FindAll("input[type=checkbox]").Select(i => i.HasAttribute("checked")), Is.All.True, "started full");
            Assert.That(def.Selected, Is.EquivalentTo(new[] { 1, 2, 3 }));
        });
        await cut.Find("input[id$=_include]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = false });
        Assert.That(def.IncludeNullOrEmpty, Is.False);
    }

    // Its read ends as SQL Server's provider ends one cancelled while the query runs, not as a cancellation
    private sealed class CancelledQueryDef(TaskCompletionSource read) : DistinctDef<CancelledQueryDef, string>(true)
    {
        protected override async ValueTask<IEnumerable<string?>> RetrieveValuesAsync(CancellationToken ct)
        {
            await read.Task;
            throw new InvalidOperationException("Operation cancelled by user.");
        }

        public override CancelledQueryDef Clone() => new(read);

        public override CancelledQueryDef Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }

    /// <summary>
    /// A dialog closed while its values are read ignores how the read ends; one still open does not.
    /// </summary>
    [Test]
    public async Task ADialogClosedDuringTheReadIgnoresItsFailureTest([Values] bool closed)
    {
        using BunitContext ctx = NewContext();
        using CancellationTokenSource closing = new();
        TaskCompletionSource read = new();
        var cut = ctx.Render<DistinctDefRenderer<CancelledQueryDef, string>>(ps => ps.Add(r => r.FilterDef, new CancelledQueryDef(read))
            .Add(r => r.DialogClosedToken, closing.Token));
        if (closed)
            closing.Cancel();
        Task<Exception> failure = ctx.Renderer.UnhandledException;
        read.SetResult();
        await cut.InvokeAsync(() => { });
        Assert.That(failure.IsCompleted, Is.EqualTo(!closed));
    }

    // Its read waits for the values, or for the cancel
    private sealed class SlowDef(TaskCompletionSource<string[]> read) : DistinctDef<SlowDef, string>(true)
    {
        public CancellationToken ReadToken { get; private set; }

        protected override async ValueTask<IEnumerable<string?>> RetrieveValuesAsync(CancellationToken ct)
        {
            ReadToken = ct;
            return await read.Task.WaitAsync(ct);
        }

        public override SlowDef Clone() => this;

        public override SlowDef Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }

    /// <summary>
    /// While the values are read the list says so, and says that it is empty only once none came.
    /// </summary>
    [Test]
    public async Task TheListSaysThatItsValuesAreLoadingTest([Values] bool none)
    {
        using BunitContext ctx = NewContext();
        TaskCompletionSource<string[]> read = new();
        var cut = ctx.Render<DistinctDefRenderer<SlowDef, string>>(ps => ps.Add(r => r.FilterDef, new SlowDef(read)));
        Assert.That(cut.Find(".noData").TextContent, Is.EqualTo("Loading"));
        await cut.InvokeAsync(() => read.SetResult(none ? [] : ["alpha"]));
        if (none)
            cut.WaitForAssertion(() => Assert.That(cut.Find(".noData").TextContent, Is.EqualTo("...empty...")));
        else
            cut.WaitForAssertion(() => Assert.That(cut.Markup, Does.Contain("alpha").And.Not.Contain("noData")));
    }

    /// <summary>
    /// Leaving the page with the dialog open cancels the read of its values, as closing the dialog does.
    /// </summary>
    [Test]
    public async Task LeavingThePageCancelsTheReadTest()
    {
        using BunitContext ctx = NewContext();
        SlowDef def = new(new());
        var cut = ctx.Render<FilterDefDlg>();
        await cut.InvokeAsync(() => cut.Instance.ShowModalAsync("Name", def, null, null));
        Assert.That(def.ReadToken.IsCancellationRequested, Is.False);
        await ctx.DisposeComponentsAsync();
        Assert.That(def.ReadToken.IsCancellationRequested, Is.True);
    }

    private enum Light { Red, Amber, Green }

    /// <summary>
    /// The editor of an enum column, every one's by default, lists one box per member, every one checked when the definition
    /// starts full, and binds the members and "Include null" to the definition.
    /// </summary>
    [Test]
    public async Task EnumDefDialogListsTheMembersTest()
    {
        using BunitContext ctx = NewContext();
        EnumDef def = new(typeof(Light), true);
        var cut = ctx.Render<EnumDefRenderer>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 5);   // include-null, select-all, one per member
        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain("Red").And.Contain("Amber").And.Contain("Green"));
            Assert.That(cut.FindAll("input[type=checkbox]"), Has.Count.EqualTo(5));
        });
        await cut.FindAll("tr").Single(tr => tr.TextContent.Contains("Amber") && tr.QuerySelector("tr") == null).QuerySelector("input[type=checkbox]")!
            .ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = false });
        await cut.Find("input[id$=_include]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = false });
        Assert.Multiple(() =>
        {
            Assert.That(def.Selected, Is.EquivalentTo(new Enum[] { Light.Red, Light.Green }));
            Assert.That(def.IncludeNull, Is.False);
        });
    }

    /// <summary>A set over a collection whose dialog has rows of their own lists those rows, with the columns its definition gives.</summary>
    [Test]
    public void ADynaValuesInSetDefDialogShowsItsOwnRowsTest()
    {
        using BunitContext ctx = NewContext();
        DynaValuesInSetDefSubclassTests.TagsFDef def = new(startFull: true);
        var cut = ctx.Render<DynaValuesInSetDefSubclassTests.TagsFDefRenderer>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 5);   // include-null, select-all, one per row
        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain("red").And.Contain("green").And.Contain("blue"));
            Assert.That(cut.Markup, Does.Contain("Tag"), "the column the definition gives");
            Assert.That(def.Selected, Is.EquivalentTo(new[] { 1, 2, 3 }));
        });
    }

    private static IEnumerable<string> DateInputTypes<VT>(BunitContext ctx, DateDef<VT> def) where VT : struct, IComparable<VT>
    {
        var cut = ctx.Render<DateDefRenderer<VT>>(ps => ps.Add(r => r.FilterDef, def));
        return cut.FindAll("input").Select(i => i.GetAttribute("type")!).Where(t => t != "checkbox").ToList();
    }

    /// <summary>
    /// A range over a value type that carries a time is edited to the instant, so the bound the user picks is the bound applied;
    /// a date-only or time-only type keeps its own picker.
    /// </summary>
    [Test]
    public void DateEditorMatchesTheValueTypeTest()
    {
        using BunitContext ctx = NewContext();
        Assert.Multiple(() =>
        {
            Assert.That(DateInputTypes(ctx, new DateDef<DateTime>()), Is.EqualTo(new[] { "datetime-local", "datetime-local" }));
            Assert.That(DateInputTypes(ctx, new DateDef<DateTimeOffset>()), Is.EqualTo(new[] { "datetime-local", "datetime-local" }));
            Assert.That(DateInputTypes(ctx, new DateDef<DateOnly>()), Is.EqualTo(new[] { "date", "date" }));
            Assert.That(DateInputTypes(ctx, new DateDef<TimeOnly>()), Is.EqualTo(new[] { "time", "time" }));
        });
    }

    /// <summary>
    /// A date box holds its value as the browser writes it, with no seconds when they are zero: another text for the same time
    /// is set in the box again after each change, and the digits of the year typed so far are lost.
    /// </summary>
    [Test]
    public void ADateBoxHoldsTheTextOfTheBrowserTest()
    {
        using BunitContext ctx = NewContext();
        string? FromOf<VT>(VT from) where VT : struct, IComparable<VT> =>
            ctx.Render<DateDefRenderer<VT>>(ps => ps.Add(r => r.FilterDef, new DateDef<VT> { From = from })).Find("input[id$=_from]").GetAttribute("value");
        Assert.Multiple(() =>
        {
            Assert.That(FromOf(new DateTime(2025, 6, 1, 9, 0, 0)), Is.EqualTo("2025-06-01T09:00"));
            Assert.That(FromOf(new DateTime(2025, 6, 1, 9, 0, 30)), Is.EqualTo("2025-06-01T09:00:30"), "set in code");
            Assert.That(FromOf(new DateTimeOffset(2025, 6, 1, 9, 0, 0, TimeSpan.Zero)), Is.EqualTo("2025-06-01T09:00"));
            Assert.That(FromOf(new TimeOnly(9, 0)), Is.EqualTo("09:00"));
            Assert.That(FromOf(new DateOnly(2025, 6, 1)), Is.EqualTo("2025-06-01"));
        });
    }

    private sealed class DayDef : DateDef<DateTime>
    {
        protected internal override Microsoft.AspNetCore.Components.Forms.InputDateType GetInputDateType()
            => Microsoft.AspNetCore.Components.Forms.InputDateType.Date;
    }

    private sealed class PercentRenderer : AFilterDefRenderer<NumberDef<decimal>>
    {
        protected internal override ValueTask ShownAsync() => ValueTask.CompletedTask;
    }

    private sealed class PercentDef : NumberDef<decimal>
    {
        public override FilterDefRendererType Renderer() => new FilterDefRendererType<PercentRenderer>();
    }

    /// <summary>
    /// A subclass of a built-in definition changes its editor: a DateTime column holding dates only gets the date picker, and a
    /// definition can name an editor of its own.
    /// </summary>
    [Test]
    public void ASubclassOfABuiltInDefinitionChoosesItsEditorTest()
    {
        using BunitContext ctx = NewContext();
        Assert.Multiple(() =>
        {
            Assert.That(DateInputTypes(ctx, new DayDef()), Is.EqualTo(new[] { "date", "date" }));
            Assert.That(new PercentDef().Renderer().RendererType, Is.EqualTo(typeof(PercentRenderer)));
        });
    }

    /// <summary>The enum dialog's list offers no filter of its own.</summary>
    [Test]
    public void TheEnumDialogsListTakesNoFilterTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<EnumDefRenderer>(ps => ps.Add(r => r.FilterDef, new EnumDef(typeof(Light), true)));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 5);   // include-null, select-all, one per member
        Assert.That(cut.FindAll(".icon.filter"), Is.Empty);
    }

    /// <summary>A "To" the column's type cannot hold says why OK does nothing, as a "From" does.</summary>
    [Test]
    public async Task ANumberToThatCannotBeReadShowsAMessageTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<NumberDefRenderer<int>>(ps => ps.Add(r => r.FilterDef, new NumberDef<int>()));
        await cut.Find("input[id$=_to]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "2.5" });
        bool valid = await cut.InvokeAsync(() => cut.Instance.Validate());
        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(cut.FindAll(".validation-message:not([hidden])"), Is.Not.Empty);
        });
    }

    /// <summary>A value repeated in a SetDef's AllValues is one candidate, listed once.</summary>
    [Test]
    public void ARepeatedSetDefValueIsListedOnceTest()
    {
        using BunitContext ctx = NewContext();
        SetDef<string> def = new(false) { AllValues = ["a", "b", "a"] };
        var cut = ctx.Render<DynaSetDefRenderer<SetDef<string>, string, string>>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 4);   // include-null, select-all, one per value
        Assert.That(cut.FindAll("input[type=checkbox]"), Has.Count.EqualTo(4));
    }

    /// <summary>The "Invalid range" message goes as soon as the user fixes the range, not only at the next OK.</summary>
    [Test]
    public async Task TheRangeMessageGoesOnceTheRangeIsFixedTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<NumberDefRenderer<int>>(ps => ps.Add(r => r.FilterDef, new NumberDef<int>()));
        await cut.Find("input[id$=_from]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "5" });
        await cut.Find("input[id$=_to]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "3" });
        await cut.InvokeAsync(() => cut.Instance.Validate());
        cut.Render();
        Assert.That(cut.FindAll(".validation-message:not([hidden])"), Is.Not.Empty, "the range refused");
        await cut.Find("input[id$=_from]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "1" });
        Assert.That(cut.FindAll(".validation-message:not([hidden])"), Is.Empty);
    }

    /// <summary>
    /// A null among a SetDef's AllValues is no candidate: "Include null" decides it, the dialog lists no empty row, and with
    /// every value selected the set stays every value.
    /// </summary>
    [Test]
    public void ANullAmongASetDefsValuesIsNoCandidateTest()
    {
        using BunitContext ctx = NewContext();
        SetDef<string> def = new(true) { AllValues = ["a", null!, "b"] };
        var cut = ctx.Render<DynaSetDefRenderer<SetDef<string>, string, string>>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 4);   // include-null, select-all, one per value
        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll("input[type=checkbox]"), Has.Count.EqualTo(4));
            Assert.That(def.IsVoid(), Is.True, "every value");
            Assert.That(def.Includes("zzz"), Is.True, "a value it does not list included");
        });
    }
    /// <summary>While "To" cannot be read, the range is not checked against the last value it held: its own message shows alone.</summary>
    [Test]
    public async Task ARangeIsNotCheckedAgainstAToThatCannotBeReadTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<NumberDefRenderer<int>>(ps => ps.Add(r => r.FilterDef, new NumberDef<int>()));
        await cut.Find("input[id$=_from]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "5" });
        await cut.Find("input[id$=_to]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "10" });
        await cut.Find("input[id$=_to]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "2.5" });
        await cut.Find("input[id$=_from]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "20" });
        Assert.That(cut.FindAll(".validation-message:not([hidden])"), Has.Count.EqualTo(1), "the To message, no range one");
    }
    /// <summary>
    /// A box that could not be read, read again at the value it kept, raises no field change: the range is checked all the same,
    /// and its message comes back.
    /// </summary>
    [Test]
    public async Task TheRangeIsCheckedWhenABoxIsReadAgainAtItsValueTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<NumberDefRenderer<int>>(ps => ps.Add(r => r.FilterDef, new NumberDef<int>()));
        await cut.Find("input[id$=_from]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "5" });
        await cut.Find("input[id$=_to]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "10" });
        await cut.Find("input[id$=_to]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "2.5" });
        await cut.Find("input[id$=_from]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "20" });
        await cut.Find("input[id$=_to]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "10" });
        Assert.That(cut.FindAll(".validation-message:not([hidden])"), Has.Count.EqualTo(1), "the range message, From 20 over To 10");
    }

    private static async Task<IRenderedComponent<DateDefRenderer<DateOnly>>> TypeDates(BunitContext ctx, params (string Box, string Value)[] typed)
    {
        var cut = ctx.Render<DateDefRenderer<DateOnly>>(ps => ps.Add(r => r.FilterDef, new DateDef<DateOnly>()));
        foreach ((string box, string value) in typed)
            await cut.Find($"input[id$=_{box}]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = value });
        return cut;
    }

    private static IEnumerable<string> Messages(IRenderedComponent<DateDefRenderer<DateOnly>> cut) =>
        cut.FindAll(".validation-message:not([hidden])").Select(m => m.TextContent);

    /// <summary>A browser takes a year of five digits, which no date holds: a "To" with one says why OK does nothing, as a "From" does.</summary>
    [TestCase("from")]
    [TestCase("to")]
    public async Task ADateThatCannotBeReadShowsAMessageTest(string box)
    {
        using BunitContext ctx = NewContext();
        var cut = await TypeDates(ctx, (box, "20265-06-15"));
        bool valid = await cut.InvokeAsync(() => cut.Instance.Validate());
        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(Messages(cut).Count(), Is.EqualTo(1));
        });
    }

    /// <summary>
    /// As for numbers: the range is not checked against the last value of a "To" that cannot be read, and is checked again once it
    /// is read back at that value; its message shows once.
    /// </summary>
    [Test]
    public async Task ADateRangeIsCheckedOnlyWhenBothDatesCanBeReadTest()
    {
        using BunitContext ctx = NewContext();
        var cut = await TypeDates(ctx, ("from", "2026-06-01"), ("to", "2026-07-01"), ("to", "20265-06-15"));
        string unread = Messages(cut).Single();
        await cut.Find("input[id$=_from]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "2026-08-01" });
        Assert.That(Messages(cut), Is.EqualTo(new[] { unread }), "the To message, no range one");
        await cut.Find("input[id$=_to]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "2026-07-01" });
        Assert.That(Messages(cut).Single(), Is.Not.EqualTo(unread), "the range message, August over July");
    }
}
