using Bunit;
using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace Glazor.Tests;

/// <summary>
/// The checkbox keeps two DOM properties in step with Value through JS on every render. The case that matters is
/// indeterminate -> unchecked: the browser sets checked=true on the click, Value becomes false, and the rendered
/// checked attribute is false as it was before, so Blazor emits no DOM edit; only the JS call puts it right.
/// </summary>
public class TriStateCheckboxTests
{
    // A page that holds the value, and takes a change or not, at once or after an await
    private sealed class Host : ComponentBase
    {
        public bool? Value;
        public Func<bool?, Task<bool>> TakesAsync = _ => Task.FromResult(true);

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<TriStateCheckbox>(0);
            builder.AddAttribute(1, "Value", Value);
            builder.AddAttribute(2, "ValueChanged", EventCallback.Factory.Create<bool?>(this, async value =>
            {
                if (await TakesAsync(value))
                    Value = value;
            }));
            builder.CloseComponent();
        }
    }

    // What the last render left in the DOM
    private static (bool Indeterminate, bool Checked) Shown(BunitJSModuleInterop module)
    {
        var last = module.Invocations["setState"].Last();
        return ((bool)last.Arguments[1]!, (bool)last.Arguments[2]!);
    }

    private static (bool Indeterminate, bool Checked) Of(bool? value) => (value == null, value == true);

    [Test]
    public async Task IndeterminateToUncheckedPushesCheckedFalseToTheDomTest()
    {
        using BunitContext ctx = new();
        ctx.Services.AddLogging();
        var module = ctx.JSInterop.SetupModule("./_content/Glazor/Misc/TriStateCheckbox.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var cut = ctx.Render<Host>();
        var first = module.Invocations["setState"].Last();
        Assert.That(first.Arguments[1], Is.True, "indeterminate at start");
        Assert.That(first.Arguments[2], Is.False, "not checked at start");

        await cut.InvokeAsync(() => cut.Find("input").ChangeAsync(new ChangeEventArgs { Value = true }));   // what the browser does on the click
        Assert.That(cut.Instance.Value, Is.False, "indeterminate toggles to unchecked");
        cut.WaitForAssertion(() =>
        {
            var last = module.Invocations["setState"].Last();
            Assert.That(last.Arguments[1], Is.False, "indeterminate cleared");
            Assert.That(last.Arguments[2], Is.False, "checked pushed to false, because the attribute did not change");
        });
    }

    [Test]
    public async Task UncheckedToCheckedToIndeterminateTest()
    {
        using BunitContext ctx = new();
        ctx.Services.AddLogging();
        var module = ctx.JSInterop.SetupModule("./_content/Glazor/Misc/TriStateCheckbox.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var cut = ctx.Render<Host>();
        cut.Instance.Value = false;
        cut.Render();
        await cut.InvokeAsync(() => cut.Find("input").ChangeAsync(new ChangeEventArgs { Value = true }));
        Assert.That(cut.Instance.Value, Is.True);
        cut.WaitForAssertion(() => Assert.That(module.Invocations["setState"].Last().Arguments[2], Is.True, "checked"));
        await cut.InvokeAsync(() => cut.Find("input").ChangeAsync(new ChangeEventArgs { Value = false }));
        Assert.That(cut.Instance.Value, Is.Null);
        cut.WaitForAssertion(() => Assert.That(module.Invocations["setState"].Last().Arguments[1], Is.True, "indeterminate"));
    }

    /// <summary>
    /// A change the host does not take goes back, at once or when the host has made up its mind; until then the box shows what the
    /// user asked for. Blazor does not pass an unchanged value again, so the box puts it back itself.
    /// </summary>
    [Test]
    public async Task AChangeTheHostRefusesGoesBackTest([Values] bool? held, [Values] bool later)
    {
        using BunitContext ctx = new();
        ctx.Services.AddLogging();
        var module = ctx.JSInterop.SetupModule("./_content/Glazor/Misc/TriStateCheckbox.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var cut = ctx.Render<Host>();
        cut.Instance.Value = held;
        cut.Render();
        bool? next = held switch { false => true, true => null, _ => false };
        for (int i = 0; i < 2; i++)   // refused twice in a row, then taken
        {
            TaskCompletionSource<bool> answer = new();
            cut.Instance.TakesAsync = _ => answer.Task;
            if (!later)
                answer.SetResult(false);
            Task click = cut.InvokeAsync(() => cut.Find("input").ChangeAsync(new ChangeEventArgs()));
            if (later)
            {
                cut.WaitForAssertion(() => Assert.That(Shown(module), Is.EqualTo(Of(next)), "while the host decides"));
                answer.SetResult(false);
            }
            await click;
            cut.WaitForAssertion(() => Assert.That(Shown(module), Is.EqualTo(Of(held)), "refused"));
        }
        cut.Instance.TakesAsync = _ => Task.FromResult(true);
        await cut.InvokeAsync(() => cut.Find("input").ChangeAsync(new ChangeEventArgs()));
        cut.WaitForAssertion(() => Assert.That(Shown(module), Is.EqualTo(Of(next)), "taken"));
        Assert.That(cut.Instance.Value, Is.EqualTo(next));
    }

    /// <summary>
    /// A host's ToggleFn replaces the default cycle: here a two-state box that never turns indeterminate. A toggle that returns
    /// the value it was given changes nothing and raises nothing.
    /// </summary>
    [Test]
    public async Task ToggleFnReplacesTheCycleTest()
    {
        using BunitContext ctx = new();
        ctx.Services.AddLogging();
        ctx.JSInterop.SetupModule("./_content/Glazor/Misc/TriStateCheckbox.razor.js").Mode = JSRuntimeMode.Loose;
        List<bool?> raised = [];
        var cut = ctx.Render<TriStateCheckbox>(ps => ps
            .Add(c => c.ToggleFn, v => v != true)
            .Add(c => c.ValueChanged, v => raised.Add(v)));   // with no Value the box keeps its own
        await cut.InvokeAsync(() => cut.Find("input").ChangeAsync(new ChangeEventArgs { Value = true }));
        await cut.InvokeAsync(() => cut.Find("input").ChangeAsync(new ChangeEventArgs { Value = false }));
        var stuck = ctx.Render<TriStateCheckbox>(ps => ps
            .Add(c => c.Value, true)
            .Add(c => c.ToggleFn, v => v)
            .Add(c => c.ValueChanged, v => raised.Add(v)));
        await stuck.InvokeAsync(() => stuck.Find("input").ChangeAsync(new ChangeEventArgs { Value = false }));
        Assert.That(raised, Is.EqualTo(new bool?[] { true, false }), "unchecked, checked, unchecked; the stuck one raises nothing");
    }

    /// <summary>
    /// The attributes a host passes reach the input, so a page can name the box or point a label at it; the type stays the
    /// checkbox's own.
    /// </summary>
    [Test]
    public void HostAttributesReachTheInputTest()
    {
        using BunitContext ctx = new();
        ctx.Services.AddLogging();
        ctx.JSInterop.SetupModule("./_content/Glazor/Misc/TriStateCheckbox.razor.js").Mode = JSRuntimeMode.Loose;
        var input = ctx.Render<TriStateCheckbox>(ps => ps
            .AddUnmatched("id", "all")
            .AddUnmatched("aria-label", "Select every row")
            .AddUnmatched("type", "text")).Find("input");
        Assert.Multiple(() =>
        {
            Assert.That(input.Id, Is.EqualTo("all"));
            Assert.That(input.GetAttribute("aria-label"), Is.EqualTo("Select every row"));
            Assert.That(input.GetAttribute("type"), Is.EqualTo("checkbox"));
        });
    }
}
