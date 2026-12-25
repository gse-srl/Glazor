using Bunit;
using Glazor.Inputs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;

namespace Glazor.Tests;

/// <summary>
/// A choice input is a group of radio buttons bound to the value of the item chosen, the item itself or a key of it: one of
/// Blazor's inputs, which shows the host's value, not the last click.
/// </summary>
public class InputChoiceTests
{
    private static readonly string[] Items = ["A", "B", "C"];

    /// <summary>A host that binds the input to a member of its own and takes a change only when told to.</summary>
    private sealed class Host : ComponentBase
    {
        public string? Value { get; set; } = "A";
        public bool TakeChanges = true;
        [Parameter] public bool Clearable { get; set; }
        [Parameter] public bool Disabled { get; set; }
        [Parameter] public Func<string, bool>? ItemDisabled { get; set; }
        [Parameter] public RenderFragment<string>? ItemTemplate { get; set; }
        public List<string?> Changes = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<InputChoice<string, string>>(0);
            builder.AddAttribute(1, "Items", Items);
            builder.AddAttribute(2, "Value", Value);
            builder.AddAttribute(3, "Clearable", Clearable);
            builder.AddAttribute(4, "ValueChanged", EventCallback.Factory.Create<string>(this, value =>
            {
                Changes.Add(value);
                if (TakeChanges)
                    Value = value;
            }));
            builder.AddAttribute(5, "ValueExpression", (Expression<Func<string>>)(() => Value!));
            builder.AddAttribute(6, "disabled", Disabled);
            builder.AddAttribute(7, "ItemDisabled", ItemDisabled);
            builder.AddAttribute(8, "ItemTemplate", ItemTemplate);
            builder.CloseComponent();
        }
    }

    /// <summary>A click on an item makes its value the bound one, and the item shows chosen.</summary>
    [Test]
    public void AClickChoosesTheItemTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>();
        cut.FindAll("input[type=radio]")[1].Change("on");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "B" }), "the change carries the item's value");
            Assert.That(cut.FindAll("label.selected"), Has.Count.EqualTo(1), "one item shows chosen");
            Assert.That(cut.Find("label.selected").TextContent.Trim(), Is.EqualTo("B"));
        });
    }

    /// <summary>A browser sends a radio button's change as text: one raised with a bool, as a bUnit test may, is ignored.</summary>
    [Test]
    public void AChangeRaisedWithABoolIsIgnoredTest([Values] bool clearable)
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Clearable, clearable));
        cut.FindAll("input[type=radio]")[1].Change(true);
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.Empty, "the host is not asked");
            Assert.That(cut.Find("label.selected").TextContent.Trim(), Is.EqualTo("A"));
        });
    }

    /// <summary>The template draws each item beside its radio button, in place of its text; a click still chooses the item.</summary>
    [Test]
    public void TheTemplateDrawsEachItemTest()
    {
        using BunitContext ctx = NewContext();
        RenderFragment<string> template = item => builder =>
        {
            builder.OpenElement(0, "b");
            builder.AddContent(1, $"Size {item}");
            builder.CloseElement();
        };
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.ItemTemplate, template));
        cut.FindAll("input[type=radio]")[2].Change("on");
        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll("label b").Select(b => b.TextContent), Is.EqualTo(new[] { "Size A", "Size B", "Size C" }));
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "C" }));
            Assert.That(cut.Find("label.selected b").TextContent, Is.EqualTo("Size C"));
        });
    }

    /// <summary>
    /// A click the host does not take leaves the browser showing the item clicked, while the attribute rendered is unchanged:
    /// the "checked" of the host's item changes its value at each render, so the diff applies it again.
    /// </summary>
    [Test]
    public void AChangeTheHostDoesNotTakeShowsTheHostsValueAgainTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>();
        cut.Instance.TakeChanges = false;
        string? before = cut.Find("input[checked]").GetAttribute("checked");
        cut.FindAll("input[type=radio]")[1].Change("on");
        var chosen = cut.FindAll("input[checked]");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { "B" }), "the host was asked");
            Assert.That(chosen, Has.Count.EqualTo(1));
            Assert.That(cut.Find("label.selected").TextContent.Trim(), Is.EqualTo("A"), "the host's value stays chosen");
            Assert.That(chosen[0].GetAttribute("checked"), Is.Not.EqualTo(before), "an attribute that changed is applied to the element again");
        });
    }

    /// <summary>The input, keeping what each radio button's change handler says it updates.</summary>
    private sealed class ProbedChoice : InputChoice<string, string>
    {
        public List<string?> Updated = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            base.BuildRenderTree(builder);
#pragma warning disable BL0006   // the frame is the only place that says it
            var frames = builder.GetFrames();
            Updated = [.. frames.Array.Take(frames.Count).Where(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "onchange")
                .Select(f => f.AttributeEventUpdatesAttributeName)];
#pragma warning restore BL0006
        }
    }

    /// <summary>
    /// With no choice yet, a click the host does not take leaves no attribute that changes: the change handler tells Blazor
    /// that the click checked the radio button, so that it unchecks it again.
    /// </summary>
    [Test]
    public void AClickTellsBlazorWhatItCheckedTest([Values] bool clearable)
    {
        using BunitContext ctx = NewContext();
        Answer model = new();
        var cut = ctx.Render<ProbedChoice>(ps => ps.Add(c => c.Items, Items).Add(c => c.Clearable, clearable).Add(c => c.ValueExpression, () => model.Choice!));
        Assert.That(cut.Instance.Updated, Is.EqualTo(new[] { "checked", "checked", "checked" }));
    }

    /// <summary>
    /// With Clearable the keyboard takes the choice back too, with Delete on the item chosen: Space, which a browser does
    /// not send for a radio button already checked, cannot.
    /// </summary>
    [Test]
    public void DeleteOnTheItemChosenTakesTheChoiceBackTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Clearable, true));
        cut.FindAll("input[type=radio]")[1].KeyDown(new KeyboardEventArgs { Key = "Delete" });
        Assert.That(cut.Instance.Changes, Is.Empty, "not on an item that is not the one chosen");
        cut.FindAll("input[type=radio]")[0].KeyDown(new KeyboardEventArgs { Key = "Delete" });
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.Changes, Is.EqualTo(new string?[] { null }));
            Assert.That(cut.FindAll("label.selected"), Is.Empty);
        });
    }

    /// <summary>A click on the item chosen takes the choice back only with Clearable; without it the click changes nothing.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void AClickOnTheItemChosenTakesTheChoiceBackOnlyWhenAllowedTest(bool clearable)
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Clearable, clearable));
        var first = cut.FindAll("input[type=radio]")[0];
        bool handlesClick = first.HasAttribute("blazor:onclick");
        if (clearable)
            first.Click();
        Assert.Multiple(() =>
        {
            Assert.That(handlesClick, Is.EqualTo(clearable), "no click handler, and no round trip, unless it can deselect");
            Assert.That(cut.Instance.Changes, clearable ? Is.EqualTo(new string?[] { null }) : Is.Empty);
            Assert.That(cut.FindAll("label.selected"), Has.Count.EqualTo(clearable ? 0 : 1));
        });
    }

    /// <summary>
    /// The host disables the input with the disabled attribute, as one of Blazor's: it reaches every radio button, not the
    /// group's div, where it would mean nothing.
    /// </summary>
    [Test]
    public void TheDisabledAttributeReachesEveryRadioButtonTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Disabled, true));
        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll("input[type=radio][disabled]"), Has.Count.EqualTo(3));
            Assert.That(cut.Find("[role=radiogroup]").HasAttribute("disabled"), Is.False);
            Assert.That(cut.Find("[role=radiogroup]").GetAttribute("aria-disabled"), Is.EqualTo("true"));
        });
    }

    /// <summary>
    /// A disabled radio button sends nothing, but its handlers are still on the circuit, where a client that does not follow
    /// the page can call them: a disabled input refuses every item, whether the call would choose it or take the choice back.
    /// </summary>
    [Test]
    public void ADisabledInputRefusesWhateverTheClientSendsTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Clearable, true).Add(h => h.Disabled, true));
        cut.FindAll("input[type=radio]")[2].Change("on");
        cut.FindAll("input[type=radio]")[0].Click();
        cut.FindAll("input[type=radio]")[0].KeyDown(new KeyboardEventArgs { Key = "Delete" });
        cut.FindAll("input[type=radio]")[1].Change("on");
        Assert.That(cut.Instance.Changes, Is.Empty, "C and B are not chosen, and A, the item chosen, is not taken back");
    }

    /// <summary>
    /// An item the host disabled is refused while it is not the one chosen, also when a client that does not follow the page
    /// sends the change; the item chosen stays enabled, so Clearable takes it back, as InputCombo's clear button does.
    /// </summary>
    [Test]
    public void ADisabledItemIsRefusedButTheChosenOneIsTakenBackTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Host>(ps => ps.Add(h => h.Clearable, true).Add(h => h.ItemDisabled, item => item != "B"));
        bool[] disabledAtFirst = cut.FindAll("input[type=radio]").Select(r => r.HasAttribute("disabled")).ToArray();
        cut.FindAll("input[type=radio]")[2].Change("on");
        Assert.That(cut.Instance.Changes, Is.Empty, "C is not chosen");
        cut.FindAll("input[type=radio]")[0].Click();
        cut.FindAll("input[type=radio]")[0].Change("on");
        cut.FindAll("input[type=radio]")[1].Change("on");
        Assert.Multiple(() =>
        {
            Assert.That(disabledAtFirst, Is.EqualTo(new[] { false, false, true }), "A, chosen, is enabled; C is not");
            Assert.That(cut.Instance.Changes, Is.EqualTo(new[] { null, "B" }), "A is taken back and not chosen again; B is chosen");
            Assert.That(cut.FindAll("input[type=radio]")[0].HasAttribute("disabled"), Is.True, "A, no longer chosen, is disabled");
        });
    }

    private sealed record Size(int Id, string Name);

    private sealed class Shirt
    {
        public int? SizeId { get; set; } = 2;
    }

    /// <summary>
    /// With ValueOf the input is bound to a key of the item, as a form that stores ids is: the item with the bound key shows
    /// chosen, and a click writes the key of the item clicked.
    /// </summary>
    [Test]
    public void WithValueOfTheBoundValueIsAKeyOfTheItemTest()
    {
        using BunitContext ctx = NewContext();
        Size[] sizes = [new(1, "Small"), new(2, "Medium"), new(3, "Large")];
        Shirt shirt = new();
        var cut = ctx.Render<InputChoice<Size, int?>>(ps => ps
            .Add(c => c.Items, sizes)
            .Add(c => c.ValueOf, s => s.Id)
            .Add(c => c.TextOf, s => s.Name)
            .Add(c => c.Value, shirt.SizeId)
            .Add(c => c.ValueChanged, id => shirt.SizeId = id)
            .Add(c => c.ValueExpression, () => shirt.SizeId));
        Assert.That(cut.Find("label.selected").TextContent.Trim(), Is.EqualTo("Medium"), "the item whose key is the value");
        cut.FindAll("input[type=radio]")[2].Change("on");
        Assert.That(shirt.SizeId, Is.EqualTo(3));
    }

    private sealed class Answer
    {
        [Required(ErrorMessage = "Choose one")]
        public string? Choice { get; set; }
    }

    /// <summary>
    /// Inside an EditForm the input shows the field's validation state and tells the edit context about a change, as Blazor's
    /// own inputs do.
    /// </summary>
    [Test]
    public async Task InsideAnEditFormItFollowsTheFieldsValidationTest()
    {
        using BunitContext ctx = NewContext();
        Answer model = new();
        EditContext? editContext = null;
        List<string> changed = [];
        RenderFragment<EditContext> content = context => builder =>
        {
            editContext = context;
            builder.OpenComponent<DataAnnotationsValidator>(0);
            builder.CloseComponent();
            builder.OpenComponent<InputChoice<string, string>>(1);
            builder.AddAttribute(2, "Items", Items);
            builder.AddAttribute(3, "Value", model.Choice);
            builder.AddAttribute(4, "ValueChanged", EventCallback.Factory.Create<string>(this, value => model.Choice = value));
            builder.AddAttribute(5, "ValueExpression", (Expression<Func<string>>)(() => model.Choice!));
            builder.CloseComponent();
        };
        var cut = ctx.Render<EditForm>(ps => ps.Add(f => f.Model, model).Add(f => f.ChildContent, content));
        editContext!.OnFieldChanged += (_, e) => changed.Add(e.FieldIdentifier.FieldName);
#pragma warning disable CS0618   // ValidateAsync, which replaces it, is not in .NET 10
        await cut.InvokeAsync(() => editContext.Validate());
#pragma warning restore CS0618
        Assert.Multiple(() =>
        {
            Assert.That(cut.Find("[role=radiogroup]").GetAttribute("aria-invalid"), Is.EqualTo("true"), "a required field with no choice is invalid after a validation");
            Assert.That(cut.Find("[role=radiogroup]").ClassList, Does.Contain("invalid"));
        });
        cut.FindAll("input[type=radio]")[2].Change("on");
        Assert.Multiple(() =>
        {
            Assert.That(model.Choice, Is.EqualTo("C"));
            Assert.That(changed, Is.EqualTo(new[] { nameof(Answer.Choice) }), "the edit context hears of the change");
            Assert.That(cut.Find("[role=radiogroup]").HasAttribute("aria-invalid"), Is.False, "the choice made the field valid");
        });
    }

    /// <summary>
    /// Choices drawn in a loop bind the same expression text, yet each is a radio group of its own, or a choice in one row would
    /// change another; a name of the host's own is kept.
    /// </summary>
    [TestCase(null)]
    [TestCase("size")]
    public void EachChoiceOfALoopIsAGroupOfItsOwnTest(string? hostName)
    {
        using BunitContext ctx = NewContext();
        Answer[] rows = [new() { Choice = "A" }, new() { Choice = "A" }];
        RenderFragment<EditContext> content = _ => builder =>
        {
            foreach (Answer row in rows)
            {
                builder.OpenComponent<InputChoice<string, string>>(0);
                builder.AddAttribute(1, "Items", Items);
                builder.AddAttribute(2, "Value", row.Choice);
                builder.AddAttribute(3, "ValueExpression", (Expression<Func<string>>)(() => row.Choice!));
                if (hostName != null)
                    builder.AddAttribute(4, "name", hostName + Array.IndexOf(rows, row));
                builder.CloseComponent();
            }
        };
        var cut = ctx.Render<EditForm>(ps => ps.Add(f => f.Model, rows).Add(f => f.ChildContent, content));
        string?[] names = [.. cut.FindAll("[role=radiogroup]").Select(g => g.QuerySelectorAll("input").Select(i => i.GetAttribute("name")).Distinct().Single())];
        Assert.That(names, Is.Unique);
        if (hostName != null)
            Assert.That(names, Is.EqualTo(new[] { "size0", "size1" }));
    }

    /// <summary>
    /// The host's attributes go on the group: its id, and the ARIA ones that name it by a label of the page, a group being no
    /// control a label's "for" can point at, and that name its help and mark it required.
    /// </summary>
    [Test]
    public void TheHostsAttributesGoOnTheGroupTest()
    {
        using BunitContext ctx = NewContext();
        Answer model = new();
        var cut = ctx.Render<InputChoice<string, string>>(ps => ps
            .Add(c => c.Items, Items)
            .Add(c => c.ValueExpression, () => model.Choice!)
            .AddUnmatched("id", "size")
            .AddUnmatched("aria-labelledby", "size-label")
            .AddUnmatched("aria-describedby", "size-help")
            .AddUnmatched("aria-required", "true"));
        var group = cut.Find("[role=radiogroup]");
        Assert.Multiple(() =>
        {
            Assert.That(group.Id, Is.EqualTo("size"));
            Assert.That(group.GetAttribute("aria-labelledby"), Is.EqualTo("size-label"));
            Assert.That(group.GetAttribute("aria-describedby"), Is.EqualTo("size-help"));
            Assert.That(group.GetAttribute("aria-required"), Is.EqualTo("true"));
        });
    }
}
