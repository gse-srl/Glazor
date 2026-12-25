using Bunit;
using Glazor.Inputs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq.Expressions;

namespace Glazor.Tests;

/// <summary>
/// An amount input is Blazor's InputNumber that writes and reads a number as its culture does: a text that is no number never
/// becomes a value, and the host's value shows again formatted whatever was typed.
/// </summary>
public class InputAmountTests
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    /// <summary>A host that binds the input to a member of its own, under an edit context, and takes a change only when told to.</summary>
    private sealed class Host : ComponentBase
    {
        public decimal? Value { get; set; } = 1234.5m;
        public bool TakeChanges = true;
        [Parameter] public bool AllowNegative { get; set; } = true;
        [Parameter] public int Decimals { get; set; } = 2;
        [Parameter] public CultureInfo Culture { get; set; } = Italian;
        public List<decimal?> Changes = [];
        public EditContext EditContext { get; }

        public Host()
        {
            EditContext = new(this);
        }

        public void Rerender() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<EditContext>>(0);
            builder.AddAttribute(1, "Value", EditContext);
            builder.AddAttribute(2, "IsFixed", true);
            builder.AddAttribute(3, "ChildContent", (RenderFragment)(content =>
            {
                content.OpenComponent<InputAmount>(0);
                content.AddAttribute(1, "Value", Value);
                content.AddAttribute(2, "Culture", Culture);
                content.AddAttribute(3, "AllowNegative", AllowNegative);
                content.AddAttribute(4, "Decimals", Decimals);
                content.AddAttribute(5, "ValueChanged", EventCallback.Factory.Create<decimal?>(this, value =>
                {
                    Changes.Add(value);
                    if (TakeChanges)
                        Value = value;
                }));
                content.AddAttribute(6, "ValueExpression", (Expression<Func<decimal?>>)(() => Value));
                content.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    private static string? Text(IRenderedComponent<Host> cut) => cut.Find("input").GetAttribute("value");

    private static string[] Messages(IRenderedComponent<Host> cut) => cut.Instance.EditContext.GetValidationMessages().ToArray();

    /// <summary>The value shows with the culture's separators and decimals, and a text typed either way is read and rounded.</summary>
    [TestCase("2.000,129", "2000.13", "2.000,13")]
    [TestCase("2000,125", "2000.13", "2.000,13")]
    [TestCase(" -7 ", "-7", "-7,00")]
    [TestCase("", null, "")]
    public void ATextIsReadAsItsCultureWritesItTest(string typed, string? expected, string shown)
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>();
        Assert.Multiple(() =>
        {
            Assert.That(Text(cut), Is.EqualTo("1.234,50"), "the value is written with the culture's separators");
            Assert.That(cut.Find("input").GetAttribute("type"), Is.EqualTo("text"), "a number input shows no separated thousands");
        });
        cut.Find("input").Change(typed);
        decimal? value = expected == null ? null : decimal.Parse(expected, CultureInfo.InvariantCulture);
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { value }));
            Assert.That(Text(cut) ?? "", Is.EqualTo(shown), "what was read shows formatted");
            Assert.That(Messages(cut), Is.Empty);
        });
    }

    /// <summary>
    /// A culture's minus is often not the keyboard's hyphen, U+2212 or a hyphen with a direction mark: a negative amount typed
    /// with the hyphen is read, and so is the text the input then shows, once edited.
    /// </summary>
    [TestCase("sv-SE")]
    [TestCase("he-IL")]
    public void ANegativeAmountIsReadWhateverTheCulturesMinusTest(string culture)
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Culture, CultureInfo.GetCultureInfo(culture)));
        cut.Find("input").Change("-123456");
        string shown = Text(cut)!;
        cut.Find("input").Change(shown.Replace('6', '7'));
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new decimal?[] { -123456m, -123457m }), $"typed, then edited as shown: {shown}");
            Assert.That(Messages(cut), Is.Empty);
        });
    }

    /// <summary>
    /// A culture may put the sign of a negative amount after it, apart from it or as parentheses, as fa-IR and km-KH do under
    /// NLS: the text the input shows is read again once edited.
    /// </summary>
    [TestCase(0)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public void ANegativeAmountIsReadWhateverTheCulturesPatternTest(int pattern)
    {
        using BunitContext ctx = NewContext();
        CultureInfo culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.NumberFormat.NumberNegativePattern = pattern;
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Culture, culture));
        cut.Find("input").Change("-123456");
        string shown = Text(cut)!;
        cut.Find("input").Change(shown.Replace('6', '7'));
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new decimal?[] { -123456m, -123457m }), $"typed, then edited as shown: {shown}");
            Assert.That(Messages(cut), Is.Empty);
        });
    }

    /// <summary>
    /// Where the culture groups by a no-break space, narrow or not, which no keyboard types, an amount typed with a space
    /// is read, and shows with the culture's own.
    /// </summary>
    [TestCase("fr-FR")]
    [TestCase("sv-SE")]
    public void ATypedSpaceIsReadWhereTheCultureGroupsByANoBreakSpaceTest(string culture)
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Culture, CultureInfo.GetCultureInfo(culture)));
        cut.Find("input").Change("2 345,5");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new decimal?[] { 2345.5m }));
            Assert.That(Text(cut), Is.EqualTo(2345.5m.ToString("N2", CultureInfo.GetCultureInfo(culture))), "shown as the culture writes it");
            Assert.That(Messages(cut), Is.Empty);
        });
    }

    /// <summary>
    /// The Swiss cultures group by the typographic apostrophe, which no keyboard types: an amount typed with the keyboard's
    /// apostrophe is read, and shows with the culture's own.
    /// </summary>
    [Test]
    public void ATypedApostropheIsReadWhereTheCultureGroupsByTheTypographicOneTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Culture, CultureInfo.GetCultureInfo("de-CH")));
        cut.Find("input").Change("2'345.5");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new decimal?[] { 2345.5m }));
            Assert.That(Text(cut), Is.EqualTo(2345.5m.ToString("N2", CultureInfo.GetCultureInfo("de-CH"))), "shown as the culture writes it");
            Assert.That(Messages(cut), Is.Empty);
        });
    }

    /// <summary>
    /// A thousands separator out of its place is not skipped: under a culture whose decimal separator is the comma "1.5" would
    /// be read as 15. The text stays for the user to correct, the value does not change, and the field has a message.
    /// </summary>
    [TestCase("1.5")]
    [TestCase("12.34,5")]
    [TestCase("1,2,3")]
    [TestCase("abc")]
    public async Task ATextThatIsNoNumberLeavesTheValueAndIsAMessageTest(string typed)
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>();
        cut.Find("input").Change(typed);
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.Empty, "no value comes from a text that is no number");
            Assert.That(Text(cut), Is.EqualTo(typed), "the text stays to be corrected");
            Assert.That(cut.Find("input").GetAttribute("aria-invalid"), Is.EqualTo("true"));
            Assert.That(Messages(cut), Is.EqualTo(new[] { "Not a number" }), "the library's text, not one that names the property bound");
        });
        await cut.InvokeAsync(cut.Instance.Rerender);
        Assert.That(Text(cut), Is.EqualTo(typed), "a render of the host with the same value keeps the text");
        cut.Find("input").Change("10");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new decimal?[] { 10m }));
            Assert.That(cut.Find("input").HasAttribute("aria-invalid"), Is.False);
            Assert.That(Messages(cut), Is.Empty);
        });
    }

    /// <summary>
    /// Under a culture whose groups have several sizes, en-IN's 3 then 2, a separator out of its place is refused too, and an
    /// amount grouped by thousands is read beside one grouped as the culture does.
    /// </summary>
    [TestCase("1,5", null)]
    [TestCase("12,50", null)]
    [TestCase("1,2,345", null)]
    [TestCase("2,345.5", "2345.5")]
    [TestCase("1,23,456.50", "123456.5")]
    [TestCase("-12,34,567", "-1234567")]
    [TestCase("1,234,567", "1234567")]
    public void ASeparatorOutOfItsPlaceIsRefusedWhereTheGroupsDifferInSizeTest(string typed, string? expected)
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Culture, CultureInfo.GetCultureInfo("en-IN")));
        cut.Find("input").Change(typed);
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, expected == null ? Is.Empty : Is.EqualTo(new decimal?[] { decimal.Parse(expected, CultureInfo.InvariantCulture) }));
            Assert.That(Messages(cut), Has.Length.EqualTo(expected == null ? 1 : 0));
        });
    }

    /// <summary>
    /// A value the host sets while the field holds a text that could not be read replaces that text, and is taken as it is: one
    /// with more decimals than the field shows is not rounded back into the host.
    /// </summary>
    [Test]
    public async Task AValueFromTheHostReplacesATextThatCouldNotBeReadTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>();
        cut.Find("input").Change("abc");
        await cut.InvokeAsync(() =>
        {
            cut.Instance.Value = 5.129m;
            cut.Instance.Rerender();
        });
        Assert.Multiple(() =>
        {
            Assert.That(Text(cut), Is.EqualTo("5,13"));
            Assert.That(cut.Find("input").HasAttribute("aria-invalid"), Is.False);
            Assert.That(Messages(cut), Is.Empty);
            Assert.That(cut.Instance.Changes, Is.Empty, "the host's value is shown, not written back");
            Assert.That(cut.Instance.Value, Is.EqualTo(5.129m));
        });
    }

    /// <summary>With AllowNegative off a number below zero is not read; with no decimals a text with some is rounded.</summary>
    [Test]
    public void NegativeNumbersAndDecimalsFollowTheirParametersTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.AllowNegative, false).Add(h => h.Decimals, 0));
        Assert.That(Text(cut), Is.EqualTo("1.235"), "no decimals, half away from zero");
        cut.Find("input").Change("-3");
        Assert.That(cut.Instance.Changes, Is.Empty);
        cut.Find("input").Change("2,5");
        Assert.That(cut.Instance.Changes, Is.EqualTo(new decimal?[] { 3m }));
    }

    /// <summary>
    /// The keypad's decimal key types a point: where the culture's decimal separator is another, the input carries it for its
    /// module to write instead, and asks for the module; where it is the point there is nothing to do, and nothing is asked.
    /// </summary>
    [TestCase("it-IT", ",")]
    [TestCase("en-US", null)]
    public void TheKeypadSeparatorIsCarriedWhereItIsNotThePointTest(string culture, string? separator)
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Culture, CultureInfo.GetCultureInfo(culture)));
        Assert.Multiple(() =>
        {
            Assert.That(cut.Find("input").GetAttribute("data-glazor-decimal"), Is.EqualTo(separator));
            Assert.That(ctx.JSInterop.Invocations.Count, Is.EqualTo(separator == null ? 0 : 1), "one import of the module, or none");
        });
    }

    private sealed class Probe : InputAmount
    {
        public void Build(RenderTreeBuilder builder) => BuildRenderTree(builder);
    }

    /// <summary>
    /// The same value typed another way, "1234,5" over "1.234,50", changes nothing in what is rendered: the change handler must
    /// tell the renderer it updates the value attribute, as @bind does, or the browser keeps the text typed.
    /// </summary>
    [Test]
    public void TheChangeHandlerUpdatesTheValueAttributeTest()
    {
        RenderTreeBuilder builder = new();
        new Probe().Build(builder);
#pragma warning disable BL0006   // the handler's updated attribute shows only in the render frames
        var frames = builder.GetFrames();
        RenderTreeFrame onChange = frames.Array.Take(frames.Count).Single(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "onchange");
        Assert.That(onChange.AttributeEventUpdatesAttributeName, Is.EqualTo("value"));
#pragma warning restore BL0006
    }

    private sealed class Order
    {
        [System.ComponentModel.DataAnnotations.Range(1, 100, ErrorMessage = "Between 1 and 100")]
        public decimal? Amount { get; set; } = 10;
    }

    /// <summary>
    /// Inside an EditForm a text that is no number keeps the form from validating over the old value, and a number takes the
    /// message away; a host that set its own parsing message gets that one, with the field's display name.
    /// </summary>
    [TestCase(null, "Not a number")]
    [TestCase("{0}: not an amount", "Total: not an amount")]
    public async Task InsideAnEditFormATextThatIsNoNumberIsAValidationMessageTest(string? parsingErrorMessage, string expected)
    {
        using BunitContext ctx = NewContext();
        Order model = new();
        EditContext? editContext = null;
        RenderFragment<EditContext> content = context => builder =>
        {
            editContext = context;
            builder.OpenComponent<DataAnnotationsValidator>(0);
            builder.CloseComponent();
            builder.OpenComponent<InputAmount>(1);
            builder.AddAttribute(2, "Value", model.Amount);
            builder.AddAttribute(3, "Culture", Italian);
            builder.AddAttribute(4, "ValueChanged", EventCallback.Factory.Create<decimal?>(this, value => model.Amount = value));
            builder.AddAttribute(5, "ValueExpression", (Expression<Func<decimal?>>)(() => model.Amount));
            builder.AddAttribute(6, "DisplayName", "Total");
            if (parsingErrorMessage != null)
                builder.AddAttribute(7, "ParsingErrorMessage", parsingErrorMessage);
            builder.CloseComponent();
        };
        var cut = ctx.Render<EditForm>(ps => ps.Add(f => f.Model, model).Add(f => f.ChildContent, content));
        cut.Find("input").Change("ten");
        bool validWithText = true;
#pragma warning disable CS0618   // ValidateAsync, which replaces it, is not in .NET 10
        await cut.InvokeAsync(() => validWithText = editContext!.Validate());
#pragma warning restore CS0618
        Assert.Multiple(() =>
        {
            Assert.That(model.Amount, Is.EqualTo(10m), "the model keeps its value");
            Assert.That(validWithText, Is.False, "the form does not validate over a text that was not read");
            Assert.That(editContext!.GetValidationMessages(editContext.Field(nameof(Order.Amount))), Is.EqualTo(new[] { expected }));
        });
        cut.Find("input").Change("20");
        Assert.Multiple(() =>
        {
            Assert.That(model.Amount, Is.EqualTo(20m));
            Assert.That(editContext!.GetValidationMessages(), Is.Empty);
        });
    }

    /// <summary>
    /// An input taken out of the form leaves the edit context, and takes its message for a text that could not be read with it:
    /// the component is disposable both ways, and the renderer then calls only the asynchronous one.
    /// </summary>
    [Test]
    public async Task AnInputTakenOutOfTheFormLeavesTheEditContextTest()
    {
        using BunitContext ctx = NewContext();
        Order model = new();
        EditContext editContext = new(model);
        bool shown = true;
        RenderFragment<EditContext> content = _ => builder =>
        {
            if (!shown)
                return;
            builder.OpenComponent<InputAmount>(1);
            builder.AddAttribute(2, "Value", model.Amount);
            builder.AddAttribute(3, "Culture", Italian);
            builder.AddAttribute(4, "ValueExpression", (Expression<Func<decimal?>>)(() => model.Amount));
            builder.CloseComponent();
        };
        var cut = ctx.Render<EditForm>(ps => ps.Add(f => f.EditContext, editContext).Add(f => f.ChildContent, content));
        cut.Find("input").Change("ten");
        Assert.That(editContext.GetValidationMessages(), Is.Not.Empty);
        shown = false;
        cut.Render();
        await cut.InvokeAsync(() => { });
        Assert.That(editContext.GetValidationMessages(), Is.Empty, "the message of an input that is gone");
    }

    /// <summary>
    /// The host's attributes go on the input, as on InputText: its id, so a label of the page points at it with "for", and the
    /// ARIA ones that name its help and mark it required.
    /// </summary>
    [Test]
    public void TheHostsAttributesGoOnTheInputTest()
    {
        using BunitContext ctx = NewContext();
        Order model = new();
        var cut = ctx.Render<InputAmount>(ps => ps
            .Add(i => i.Value, model.Amount)
            .Add(i => i.ValueExpression, () => model.Amount)
            .AddUnmatched("id", "amount")
            .AddUnmatched("aria-describedby", "amount-help")
            .AddUnmatched("aria-required", "true"));
        var field = cut.Find("input");
        Assert.Multiple(() =>
        {
            Assert.That(field.Id, Is.EqualTo("amount"));
            Assert.That(field.GetAttribute("aria-describedby"), Is.EqualTo("amount-help"));
            Assert.That(field.GetAttribute("aria-required"), Is.EqualTo("true"));
            Assert.That(field.HasAttribute("aria-invalid"), Is.False);
        });
    }
}
