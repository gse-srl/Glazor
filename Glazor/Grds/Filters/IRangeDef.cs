namespace Glazor.Grds.Filters;

/// <summary>
/// A range filter whatever its values' type, <see cref="NumberDef{VT}"/> and <see cref="DateDef{VT}"/> among them: what a source
/// of the host's own, a SQL text or a web service, asks to apply it.
/// </summary>
public interface IRangeDef
{
    /// <summary>Whether a null value passes the filter.</summary>
    bool MustIncludeNull();

    /// <summary>
    /// The bounds as the filter applies them, each null for none. The end is not always the "To" the user picked: a date to the
    /// minute or to the day ends before the next one, <see cref="RangeBounds.EndExcluded"/>, so that the whole minute or day passes.
    /// </summary>
    RangeBounds GetBounds();
}

/// <summary>The bounds of an <see cref="IRangeDef"/>.</summary>
// Not positional: a member added later would change its constructor and its deconstruction
public readonly record struct RangeBounds
{
    /// <summary>The lower bound, included; null for none.</summary>
    public object? From { get; init; }

    /// <summary>The upper bound; null for none.</summary>
    public object? End { get; init; }

    /// <summary>Whether <see cref="End"/> itself is out of the range.</summary>
    public bool EndExcluded { get; init; }
}
