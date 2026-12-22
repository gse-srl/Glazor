using Microsoft.AspNetCore.Components.Forms;

namespace Glazor.Inputs;

/// <summary>
/// An <see cref="InputDate{TValue}"/> for a value with a time: a <see cref="DateTime"/> or a <see cref="DateTimeOffset"/>, as a
/// date and time, or a <see cref="TimeOnly"/>, nullable or not. It leaves out the seconds when they are zero, as the browser
/// does. Blazor's own writes them: a change made while typing comes back as another text and is set in the box again, which in
/// Chrome and Edge drops the digits typed so far, and the year 2025 becomes 0025. Dates only take <see cref="InputDate{TValue}"/>.
/// </summary>
/// <typeparam name="TValue">The type of the value.</typeparam>
public class InputDateTime<TValue> : InputDate<TValue>
{
    /// <summary>Creates the input, which shows a time for a <see cref="TimeOnly"/>, a date and time for the others, unless its <c>Type</c> is set.</summary>
    public InputDateTime()
    {
        Type = (Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue)) == typeof(TimeOnly) ? InputDateType.Time : InputDateType.DateTimeLocal;
    }

    /// <inheritdoc/>
    protected override string FormatValueAsString(TValue? value)
    {
        string text = base.FormatValueAsString(value);
        return Type is InputDateType.DateTimeLocal or InputDateType.Time && text.EndsWith(":00") ? text[..^3] : text;
    }
}
