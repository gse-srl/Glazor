using Bunit;
using Glazor.Inputs;
using Microsoft.Extensions.DependencyInjection;
using System.Linq.Expressions;

namespace Glazor.Tests;

/// <summary>
/// InputDateTime shows the box its value's type asks for and holds the text the browser writes for it, with no seconds when
/// they are zero: another text would be set in the box again while the user types.
/// </summary>
public class InputDateTimeTests
{
    private static (string? Type, string? Value) BoxOf<TValue>(TValue value)
    {
        using BunitContext ctx = new();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddLogging();
        Expression<Func<TValue>> field = () => value;
        var box = ctx.Render<InputDateTime<TValue>>(ps => ps.Add(c => c.Value, value).Add(c => c.ValueExpression, field)).Find("input");
        return (box.GetAttribute("type"), box.GetAttribute("value"));
    }

    [Test]
    public void TheBoxFollowsTheTypeOfTheValueTest()
    {
        DateTime time = new(2025, 6, 1, 9, 0, 0);
        Assert.Multiple(() =>
        {
            Assert.That(BoxOf(time), Is.EqualTo(("datetime-local", "2025-06-01T09:00")));
            Assert.That(BoxOf<DateTime?>(time), Is.EqualTo(("datetime-local", "2025-06-01T09:00")));
            Assert.That(BoxOf(time.AddSeconds(30)), Is.EqualTo(("datetime-local", "2025-06-01T09:00:30")), "seconds that are not zero stay");
            Assert.That(BoxOf(new DateTimeOffset(time, TimeSpan.Zero)), Is.EqualTo(("datetime-local", "2025-06-01T09:00")));
            Assert.That(BoxOf(new TimeOnly(9, 0)), Is.EqualTo(("time", "09:00")));
            Assert.That(BoxOf<TimeOnly?>(new TimeOnly(9, 0, 30)), Is.EqualTo(("time", "09:00:30")));
        });
    }
}
