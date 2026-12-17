namespace Glazor.Inputs;

/// <summary>
/// What the inputs of this namespace share and cannot inherit: each derives from one of Blazor's own, <c>InputBase</c> or
/// <c>InputNumber</c>.
/// </summary>
internal static class InputSupport
{
    /// <summary>
    /// Whether the host disabled the input, with the <c>disabled</c> attribute as on Blazor's own inputs: an input that is
    /// more than one element reads it here, and refuses the changes itself.
    /// </summary>
    public static bool IsDisabled(IReadOnlyDictionary<string, object>? attributes)
    {
        if (attributes == null)
            return false;
        foreach (KeyValuePair<string, object> attribute in attributes)
        {
            if (attribute.Key.Equals("disabled", StringComparison.OrdinalIgnoreCase))
                return attribute.Value is not (null or false) && !"false".Equals(attribute.Value as string, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>The value of an item when the input has no <c>ValueOf</c>: the item itself, where the two types allow it.</summary>
    public static TValue? ItemAsValue<TItem, TValue>(TItem item, Type input)
    {
        if (item is null)
            return default;
        if (item is TValue value)
            return value;
        throw new InvalidOperationException($"{input} needs ValueOf: its items are {typeof(TItem)} and its value is {typeof(TValue)}");
    }
}
