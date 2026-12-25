namespace Glazor.Grds.Filters;

/// <summary>
/// A filter by a set of selected values whatever their type, <see cref="EnumDef"/>, <see cref="SetDef{VT}"/> and the
/// <see cref="DistinctDef{SELF, VT}"/> ones among them: what a source of the host's own, a SQL text or a web service, asks to apply it.
/// </summary>
public interface ISetDef
{
    /// <summary>Whether a null value passes the filter.</summary>
    bool MustIncludeNull();

    /// <summary>
    /// The keys of the values selected; null when every value is, those added since the set was read included, but for an
    /// <see cref="EnumDef"/>, which gives its members.
    /// </summary>
    IReadOnlyCollection<object>? GetSelectedKeys();
}
