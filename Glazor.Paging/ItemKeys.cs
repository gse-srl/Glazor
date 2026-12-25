using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Glazor.Grds.Mdls;

/// <summary>What the paged models ask of a row's key.</summary>
internal static class ItemKeys
{
    /// <summary>The type of the key, its own rather than <see cref="object"/>.</summary>
    internal static Type TypeOf<TGridItem>(Expression<Func<TGridItem, object>> itemKeyExpr) => Unboxed(itemKeyExpr.Body).Type;

    private static Expression Unboxed(Expression expr) => expr is UnaryExpression { NodeType: ExpressionType.Convert } boxed ? boxed.Operand : expr;

    /// <summary>The key's getter, once its type is known to compare by value.</summary>
    internal static Func<TGridItem, object> GetterOf<TGridItem>(Expression<Func<TGridItem, object>> itemKeyExpr)
    {
        CheckComparesByValue(TypeOf(itemKeyExpr));
        return itemKeyExpr.Compile();
    }

    /// <summary>The order of the keys: their own, or member by member for an anonymous type or a record, which have none.</summary>
    internal static Comparison<TGridItem> ComparisonOf<TGridItem>(Expression<Func<TGridItem, object>> itemKeyExpr)
    {
        Func<TGridItem, object>[] parts = [.. Parts(itemKeyExpr.Body)
            .Select(p => Expression.Lambda<Func<TGridItem, object>>(Expression.Convert(p, typeof(object)), itemKeyExpr.Parameters).Compile())];
        return (item1, item2) => Compare(parts, item1, item2);
    }

    /// <summary>Compares the keys of two rows by their members, the key itself for a plain one; the EF models do too.</summary>
    internal static int Compare<TGridItem>(IReadOnlyList<Func<TGridItem, object>> parts, TGridItem item1, TGridItem item2)
    {
        foreach (Func<TGridItem, object> part in parts)
        {
            object v1 = part(item1), v2 = part(item2);
            int res = Object.ReferenceEquals(v1, v2) ? 0     // both null too
                : v1 is IComparable c1 ? c1.CompareTo(v2)
                : v2 is IComparable c2 ? -c2.CompareTo(v1)
                : throw new InvalidOperationException("ItemKeyExpr must be IComparable, member by member for a composite key");
            if (res != 0)
                return res;
        }
        return 0;
    }

    private static IEnumerable<Expression> Parts(Expression expr)
    {
        if (expr.Type == typeof(object))   // a cast of the host's own stays
            expr = Unboxed(expr);
        return typeof(IComparable).IsAssignableFrom(expr.Type) ? [expr] : expr switch
        {
            NewExpression { Arguments.Count: > 0 } n => n.Arguments.SelectMany(Parts),
            MemberInitExpression mi => mi.NewExpression.Arguments.Concat(mi.Bindings.OfType<MemberAssignment>().Select(b => b.Expression)).SelectMany(Parts),
            _ => [expr],
        };
    }

    /// <summary>Refuses a key that never equals the one read again: the row it names would be looked for to the end of the source.</summary>
    internal static void CheckComparesByValue(Type type) => CheckComparesByValue(type, []);

    private static void CheckComparesByValue(Type type, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!seen.Add(type))   // a record with a member of its own type
            return;
        if (type != typeof(object) && !type.IsValueType && type.GetMethod(nameof(Equals), [typeof(object)])?.DeclaringType == typeof(object))
            throw new InvalidOperationException($"ItemKeyExpr: {type.Name} must compare by value, as a number, a string, a tuple, a record or a type overriding Equals and GetHashCode does");
        if (!ComparesMemberByMember(type))
            return;
        for (Type? t = type; t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
        {
            foreach (FieldInfo field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                CheckComparesByValue(field.FieldType, seen);
        }
    }

    // An anonymous type, a tuple, a record or a struct with the Equals the compiler or the runtime gives it: one the host wrote may
    // compare an array by its items
    private static bool ComparesMemberByMember(Type type) => typeof(ITuple).IsAssignableFrom(type)
        || type.IsDefined(typeof(CompilerGeneratedAttribute), false)
        || type.GetMethod(nameof(Equals), [type])?.IsDefined(typeof(CompilerGeneratedAttribute), false) == true
        || type.IsValueType && type.GetMethod(nameof(Equals), [typeof(object)])?.DeclaringType == typeof(ValueType);
}
