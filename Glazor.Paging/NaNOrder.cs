namespace Glazor.Grds.Mdls;

/// <summary>The order of a source that puts NaN over every number, as PostgreSQL does, where .NET puts it under them.</summary>
internal static class NaNOrder
{
    /// <summary>The comparer of a column's values with NaN over the numbers; as it is for a type with no NaN.</summary>
    internal static IComparer<object>? OverNumbers(Type type, IComparer<object>? comparer) =>
        comparer != null && (Nullable.GetUnderlyingType(type) ?? type) is { } number && (number == typeof(double) || number == typeof(float))
            ? Comparer<object>.Create((x, y) => IsNaN(x) || IsNaN(y) ? IsNaN(x).CompareTo(IsNaN(y)) : comparer.Compare(x, y))
            : comparer;

    private static bool IsNaN(object value) => value is double.NaN or float.NaN;
}
