using Bunit;
using Glazor.Grds;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace Glazor.Tests;

public class TouchScrollerTests
{
    /// <summary>
    /// A new element to scroll replaces the old one: the old is released before the new is registered, or a drag on it keeps
    /// scrolling the grid; a render on the same element releases nothing; and disposing releases the element last registered.
    /// </summary>
    [Test]
    public async Task NewScrollableElementReleasesThePreviousOneTest()
    {
        using BunitContext ctx = new();
        ctx.Services.AddLogging();
        var module = ctx.JSInterop.SetupModule("./_content/Glazor/Grds/TouchScroller.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var cut = ctx.Render<TouchScroller>(ps => ps.Add(t => t.PageSize, 5).Add(t => t.ScrollableRef, new ElementReference("first")));
        cut.Render(ps => ps.Add(t => t.ScrollableRef, new ElementReference("second")));
        cut.Render();
        IEnumerable<string> Ids(string function) => module.Invocations[function].Select(i => ((ElementReference)i.Arguments[0]!).Id);
        Assert.Multiple(() =>
        {
            Assert.That(Ids("registerScrollerCallback"), Is.EqualTo(new[] { "first", "second" }));
            Assert.That(Ids("cleanup"), Is.EqualTo(new[] { "first" }), "the first element is released when the second is registered");
        });
        await ctx.DisposeComponentsAsync();
        Assert.That(Ids("cleanup"), Is.EqualTo(new[] { "first", "second" }), "disposing releases the element last registered");
    }

    /// <summary>The browser is called when something it was told changes, not by every render.</summary>
    [Test]
    public void OnlyAChangeIsRegisteredTest()
    {
        using BunitContext ctx = new();
        ctx.Services.AddLogging();
        var module = ctx.JSInterop.SetupModule("./_content/Glazor/Grds/TouchScroller.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        var cut = ctx.Render<TouchScroller>(ps => ps.Add(t => t.PageSize, 5).Add(t => t.ScrollableRef, new ElementReference("grid")));
        cut.Render();
        cut.Render(ps => ps.Add(t => t.PageSize, 8));
        cut.Render(ps => ps.Add(t => t.Fingers, TouchScroller.FingerCount.One));
        cut.Render();
        cut.Render(ps => ps.Add(t => t.Enabled, false));
        cut.Render();
        cut.Render(ps => ps.Add(t => t.Enabled, true));
        Assert.That(module.Invocations["registerScrollerCallback"].Select(i => (i.Arguments[3], i.Arguments[4], i.Arguments[5])), Is.EqualTo(new (object?, object?, object?)[]
        {
            (5, TouchScroller.FingerCount.Two, true),
            (8, TouchScroller.FingerCount.Two, true),
            (8, TouchScroller.FingerCount.One, true),
            (8, TouchScroller.FingerCount.One, false),
            (8, TouchScroller.FingerCount.One, true),
        }));
    }

    /// <summary>Never turned on it loads no script; turned on later it loads it once, and registers what the last render passed.</summary>
    [Test]
    public void TheScriptLoadsWhenTurnedOnTest()
    {
        using BunitContext ctx = new();
        PendingImportJSRuntime js = new();
        ctx.Services.AddSingleton<IJSRuntime>(js);
        ctx.Services.AddLogging();
        var cut = ctx.Render<TouchScroller>(ps => ps.Add(t => t.PageSize, 5).Add(t => t.ScrollableRef, new ElementReference("grid")).Add(t => t.Enabled, false));
        cut.Render();
        Assert.That(js.Imports, Is.Empty);
        cut.Render(ps => ps.Add(t => t.Enabled, true));
        cut.Render();
        Assert.That(js.Imports, Has.Count.EqualTo(1), "a render joins the import in flight");
        cut.Render(ps => ps.Add(t => t.PageSize, 8));
        js.CompleteAll();
        cut.WaitForAssertion(() => Assert.That(js.Modules.Single().Calls, Is.EqualTo(new[] { "registerScrollerCallback" })));
        cut.Render();
        Assert.Multiple(() =>
        {
            Assert.That(js.Imports, Has.Count.EqualTo(1));
            Assert.That(js.Modules.Single().Calls, Has.Count.EqualTo(1), "the page size of the render during the import went with it");
        });
    }
}
