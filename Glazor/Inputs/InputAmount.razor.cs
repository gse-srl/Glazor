using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Glazor.Inputs;

/// <summary>
/// An amount: Blazor's <c>InputNumber</c> over a <c>decimal?</c>, written and read as its culture writes a number, with the
/// thousands separated and a fixed count of decimals, where <c>InputNumber</c> shows the bare number. All the rest is
/// <c>InputNumber</c>'s: it is bound with <c>@bind-Value</c>, read on change, and a text that is no number leaves the value
/// as it was and is a validation message of the field. A plain number needs no more than <c>InputNumber</c> itself. See
/// docs/inputs.md.
/// </summary>
public partial class InputAmount : InputNumber<decimal?>, IAsyncDisposable
{
    // InputNumber's default, which names the property bound: the library's own text takes its place, unless the host set another
    private const string BlazorParsingErrorMessage = "The {0} field must be a number.";

    [Inject] private IJSRuntime JS { get; init; } = null!;
    [Inject] private ILogger<InputAmount> Logger { get; init; } = null!;
    [Inject] private IServiceProvider Services { get; init; } = null!;
    private IGlazorTexts? _texts;
    private IGlazorTexts Texts => _texts ??= GlazorTexts.Resolve(Services);

    /// <summary>The decimals shown, and kept: a text with more is rounded, half away from zero. Two by default, from 0 to 28.</summary>
    [Parameter]
    public int Decimals { get; set; } = 2;

    /// <summary>Shows the thousands separated, as the culture does; on by default. They are read either way.</summary>
    [Parameter]
    public bool Grouping { get; set; } = true;

    /// <summary>Takes a number below zero; on by default. With it off such a text is not read.</summary>
    [Parameter]
    public bool AllowNegative { get; set; } = true;

    /// <summary>The culture whose separators are written and read; <see cref="CultureInfo.CurrentCulture"/> by default.</summary>
    [Parameter]
    public CultureInfo? Culture { get; set; }

    /// <summary>The <c>input</c>'s <c>placeholder</c>.</summary>
    [Parameter]
    public string? Placeholder { get; set; }

    private bool _unreadable;
    private decimal? _valueWhenUnreadable;
    private bool _takingHostValue;
    private IJSObjectReference? _module;
    private bool _moduleAsked;
    private bool _disposed;

    private CultureInfo CultureInUse => Culture ?? CultureInfo.CurrentCulture;

    // The culture's decimal separator, for the module to write at the numeric keypad's decimal key, which types a point
    // whatever the keyboard's language; null where the separator is the point
    private string? KeypadSeparator => CultureInUse.NumberFormat.NumberDecimalSeparator is string separator && separator != "." ? separator : null;

    /// <inheritdoc/>
    protected override void OnParametersSet()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Decimals, 28);   // a decimal rounds to 28 digits at most
        // A text that could not be read stays for the user to correct, until the host changes the value: InputBase has no
        // way to drop it but a text that parses, so the parse hands back the host's value as it is, unrounded
        if (!_unreadable || Value == _valueWhenUnreadable)
            return;
        _takingHostValue = true;
        try
        {
            CurrentValueAsString = FormatValueAsString(Value);
        }
        finally
        {
            _takingHostValue = false;
            _unreadable = false;
        }
    }

    /// <inheritdoc/>
    protected override string? FormatValueAsString(decimal? value) =>
        value?.ToString((Grouping ? "N" : "F") + Decimals.ToString(CultureInfo.InvariantCulture), CultureInUse);

    /// <inheritdoc/>
    protected override bool TryParseValueFromString(string? value, [MaybeNullWhen(false)] out decimal? result, [NotNullWhen(false)] out string? validationErrorMessage)
    {
        validationErrorMessage = null;
        if (_takingHostValue)
        {
            result = Value;
            return true;
        }
        if (TryRead(value ?? "", out result))
        {
            _unreadable = false;
            return true;
        }
        _unreadable = true;
        _valueWhenUnreadable = Value;
        validationErrorMessage = ParsingErrorMessage == BlazorParsingErrorMessage
            ? Texts.Get(TextKeys.NotANumber)
            : string.Format(CultureInfo.InvariantCulture, ParsingErrorMessage, DisplayName ?? FieldIdentifier.FieldName);
        return false;
    }

    /// <summary>
    /// Reads a text as the culture writes a number: thousands separators are taken only where they belong, so that "1.5"
    /// under a culture whose decimal separator is the comma is refused rather than read as 15.
    /// </summary>
    private bool TryRead(string text, out decimal? value)
    {
        value = null;
        text = text.Trim();
        if (text.Length == 0)
            return true;
        NumberFormatInfo format = CultureInUse.NumberFormat;
        // a space typed where the culture groups by a no-break space
        if (format.NumberGroupSeparator is "\u00A0" or "\u202F")
        {
            char group = format.NumberGroupSeparator[0];
            text = text.Replace(' ', group).Replace('\u00A0', group).Replace('\u202F', group);
        }
        // an apostrophe typed where the culture groups by the typographic one
        if (format.NumberGroupSeparator is "\u2019")
            text = text.Replace('\'', '\u2019');
        // a hyphen typed where the culture's minus is another character, or comes with a direction mark
        if (format.NegativeSign != "-" && text.StartsWith('-'))
            text = string.Concat(format.NegativeSign, text.AsSpan(1));
        if (!GroupsAreInPlace(text, format))
            return false;
        // the sign where the culture's NumberNegativePattern puts it: after the number, apart from it or as parentheses
        NumberStyles styles = NumberStyles.Number | NumberStyles.AllowParentheses;
        if (!decimal.TryParse(text, styles, format, out decimal number))
            return false;
        if (number < 0 && !AllowNegative)
            return false;
        value = Math.Round(number, Decimals, MidpointRounding.AwayFromZero);
        return true;
    }

    // decimal.TryParse takes a thousands separator anywhere; here each one must be followed by a group of the culture's size
    // or, where the sizes differ, as en-IN's 3 then 2, by thousands throughout: 1,23,456 or 123,456
    private static bool GroupsAreInPlace(string text, NumberFormatInfo format)
    {
        string separator = format.NumberGroupSeparator;
        if (separator.Length == 0 || !text.Contains(separator, StringComparison.Ordinal))
            return true;
        if (format.NumberGroupSizes is not [int size, ..] || size <= 0)
            return true;
        int decimalAt = text.IndexOf(format.NumberDecimalSeparator, StringComparison.Ordinal);
        string whole = decimalAt >= 0 ? text[..decimalAt] : text;
        if (decimalAt >= 0 && text.IndexOf(separator, decimalAt, StringComparison.Ordinal) >= 0)
            return false;
        string[] groups = whole.Split(separator);
        // the digits are counted, not the characters: a culture's minus may be U+2212, come with a direction mark, or follow
        // the last group
        int[] digits = [.. groups.Select(g => g.Count(char.IsAsciiDigit))];
        return Fit(digits, format.NumberGroupSizes) || Fit(digits, [size]);
    }

    // The sizes go from the last group back, the last size for all the groups left; 0 leaves the rest in one group
    private static bool Fit(int[] digits, int[] sizes)
    {
        for (int i = 0; i < digits.Length; i++)
        {
            int size = sizes[Math.Min(i, sizes.Length - 1)];
            int count = digits[^(i + 1)];
            bool first = i == digits.Length - 1;
            if (count == 0 || (size == 0 ? !first : first ? count > size : count != size))
                return false;
        }
        return true;
    }

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // the module takes the keypad's decimal key for every amount of the page: asked for once, where the culture needs it
        if (_moduleAsked || KeypadSeparator == null)
            return;
        _moduleAsked = true;
        IJSObjectReference imported = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/Glazor/Inputs/InputAmount.razor.js");
        if (_disposed)
        {
            await imported.DisposeAsync();   // disposed while the import was in flight
            return;
        }
        _module = imported;
    }

    // The renderer calls this alone on a component that is disposable both ways: InputBase's own Dispose, which leaves the
    // edit context and takes the parsing message with it, is called from here
    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _disposed = true;
        ((IDisposable)this).Dispose();
        if (_module != null)
        {
            try
            {
                await _module.DisposeAsync();
            }
            catch (Exception ex) when (ex is JSDisconnectedException or TaskCanceledException)
            {
                // Ignore
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Error while disposing InputAmount");
            }
            _module = null;
        }
        GC.SuppressFinalize(this);
    }
}
