using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// The total order a paged query reads by, member by member, so that a read can go on from the values of the last row read
/// in place of skipping the rows read. Nulls come first going up, as SQL Server orders them, or last, as PostgreSQL does.
/// </summary>
internal sealed class KeysetOrder<TGridItem>
{
    private static readonly HashSet<Type> comparable =
    [
        typeof(string), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long),
        typeof(ulong), typeof(float), typeof(double), typeof(decimal), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly),
        typeof(TimeOnly), typeof(TimeSpan), typeof(Guid),
    ];

    private static readonly ConcurrentDictionary<MemberInfo, Func<TGridItem, object?>> getters = new();

    private readonly (LambdaExpression Member, Func<TGridItem, object?> Value, bool Asc)[] _members;
    private readonly bool _nullsLast;
    private readonly bool _seeksNullsApart;

    private KeysetOrder((LambdaExpression Member, Func<TGridItem, object?> Value, bool Asc)[] members, bool nullsLast, bool seeksNullsApart)
    {
        _members = members;
        _nullsLast = nullsLast;
        _seeksNullsApart = seeksNullsApart;
    }

    /// <returns>null when a member is missing or of a type the comparison cannot take, an enum or a bool among them.</returns>
    internal static KeysetOrder<TGridItem>? Of(IEnumerable<(LambdaExpression? Member, Func<TGridItem, object?> Value, bool Asc)> members, bool nullsLast,
        bool seeksNullsApart)
    {
        List<(LambdaExpression Member, Func<TGridItem, object?> Value, bool Asc)> res = [];
        foreach ((LambdaExpression? member, Func<TGridItem, object?> value, bool asc) in members)
        {
            if (member == null || !comparable.Contains(Nullable.GetUnderlyingType(member.ReturnType) ?? member.ReturnType))
                return null;
            res.Add((member, value, asc));
        }
        return new([.. res], nullsLast, seeksNullsApart);
    }

    /// <summary>
    /// A column's own member, as its <c>EFProperty</c> reads it: <c>r =&gt; r.Name</c>, or <c>r =&gt; (int?)r.Count</c>. Null
    /// for anything computed, whose value read in memory may differ from the one the database computes.
    /// </summary>
    internal static LambdaExpression? ColumnMember(Expression<Func<TGridItem, object?>> propertyExpression) =>
        Typed(propertyExpression) is { } typed && RowMember(typed.Body, typed.Parameters[0]) != null ? typed : null;

    /// <summary>
    /// The rows a column orders before <paramref name="value"/>, nulls first or last going up: computed in the database, as the
    /// column is sorted there. Null for a type the comparison cannot take, or a value of another type than the column's.
    /// </summary>
    internal static Expression<Func<TGridItem, bool>>? Before(Expression<Func<TGridItem, object?>> propertyExpression, object? value, bool asc,
        bool nullsLast)
    {
        if (Typed(propertyExpression) is not { } typed)
            return null;
        Type type = Nullable.GetUnderlyingType(typed.ReturnType) ?? typed.ReturnType;
        if (!comparable.Contains(type) || (value != null && value.GetType() != type))
            return null;
        ParameterExpression row = Expression.Parameter(typeof(TGridItem), "row");
        Expression member = Expression.Invoke(typed, row);
        // before the value going up is beyond it going down
        Expression? before = Beyond(member, value == null ? null : Parameter(member.Type, value), !asc, nullsLast);
        return Expression.Lambda<Func<TGridItem, bool>>(before ?? Expression.Constant(false), row);
    }

    // The column's own lambda, which its EFProperty invokes
    private static LambdaExpression? Typed(Expression<Func<TGridItem, object?>> propertyExpression)
    {
        Expression body = propertyExpression.Body is UnaryExpression { NodeType: ExpressionType.Convert } boxed ? boxed.Operand : propertyExpression.Body;
        return body is InvocationExpression { Expression: LambdaExpression { Parameters.Count: 1 } typed } ? typed : null;
    }

    /// <summary>A member of the key, as <see cref="ItemKeyHelper{TGridItem}"/> boxes it, with its own type; null as for a column.</summary>
    internal static LambdaExpression? KeyMember(Expression<Func<TGridItem, object>> part)
    {
        Expression body = part.Body is UnaryExpression { NodeType: ExpressionType.Convert } boxed ? boxed.Operand : part.Body;
        return RowMember(body, part.Parameters[0]) != null ? Expression.Lambda(body, part.Parameters) : null;
    }

    /// <summary>A key of the base query's own order: its member with a getter for it; null as for a column.</summary>
    internal static (LambdaExpression? Member, Func<TGridItem, object?> Value) OrderMember(LambdaExpression selector) =>
        RowMember(selector.Body, selector.Parameters[0]) is { } member
            ? (selector, getters.GetOrAdd(member.Member, QueryOrder.Getter<TGridItem>))
            : (null, _ => null);

    private static MemberExpression? RowMember(Expression body, ParameterExpression row)
    {
        Expression member = body is UnaryExpression { NodeType: ExpressionType.Convert } lifted
            && Nullable.GetUnderlyingType(lifted.Type) == lifted.Operand.Type ? lifted.Operand : body;
        return member is MemberExpression { Expression: { } owner } rowMember && owner == row ? rowMember : null;
    }

    /// <summary>Whether the values are of the members' own types: those of a row read in another order may not be.</summary>
    internal bool Takes(IReadOnlyList<object?> values) => values.Count == _members.Length && _members.Zip(values).All(p =>
        p.Second == null ? IsNullable(p.First.Member.ReturnType)
            : p.Second.GetType() == (Nullable.GetUnderlyingType(p.First.Member.ReturnType) ?? p.First.Member.ReturnType));

    internal object?[] ValuesOf(TGridItem item) => [.. _members.Select(m => m.Value(item))];

    /// <summary>
    /// The row with <paramref name="values"/> and those after it: beyond them on a member, the members before it being equal, or
    /// equal on all, as <c>a &gt;= @a AND (a &gt; @a OR (a = @a AND b &gt; @b) OR (a = @a AND b = @b))</c>. Each value goes as
    /// one parameter; the leading bound, which the rest implies, lets the database seek the index, where the OR alone scans it.
    /// Without the nulls where <see cref="NullsFollow"/>.
    /// </summary>
    internal Expression<Func<TGridItem, bool>> From(IReadOnlyList<object?> values)
    {
        ParameterExpression row = Expression.Parameter(typeof(TGridItem), "row");
        Expression? after = null;
        Expression? equalBefore = null;
        Expression? bound = null;
        for (int i = 0; i < _members.Length; i++)
        {
            Expression member = Expression.Invoke(_members[i].Member, row);
            Expression? value = values[i] == null ? null : Parameter(member.Type, values[i]!);
            bool nullsLast = _nullsLast && !(i == 0 && NullsFollow(values));
            Expression? beyond = Beyond(member, value, _members[i].Asc, nullsLast);
            if (beyond != null)
            {
                Expression term = equalBefore == null ? beyond : Expression.AndAlso(equalBefore, beyond);
                after = after == null ? term : Expression.OrElse(after, term);
            }
            Expression equal = value == null ? IsNull(member) : Expression.Equal(member, value);
            if (i == 0)
            {
                bound = value != null ? Beyond(member, value, _members[i].Asc, nullsLast, orEqual: true)
                    : beyond == null ? equal : Expression.OrElse(beyond, equal);
            }
            equalBefore = equalBefore == null ? equal : Expression.AndAlso(equalBefore, equal);
        }
        Expression from = after == null ? equalBefore! : Expression.OrElse(after, equalBefore!);
        return Expression.Lambda<Func<TGridItem, bool>>(_members.Length > 1 ? Expression.AndAlso(bound!, from) : from, row);
    }

    /// <summary>
    /// Whether the rows from <paramref name="values"/> on end with nulls on the first member that <see cref="From"/> leaves to
    /// <see cref="Nulls"/>, as <see cref="DatabaseTraits.SeeksNullsApart"/> asks.
    /// </summary>
    internal bool NullsFollow(IReadOnlyList<object?> values) =>
        _seeksNullsApart && _nullsLast && _members[0].Asc && values[0] != null && IsNullable(_members[0].Member.ReturnType);

    /// <summary>The rows with a null on the first member.</summary>
    internal Expression<Func<TGridItem, bool>> Nulls()
    {
        ParameterExpression row = Expression.Parameter(typeof(TGridItem), "row");
        return Expression.Lambda<Func<TGridItem, bool>>(IsNull(Expression.Invoke(_members[0].Member, row)), row);
    }

    // null when no row comes after the value on this member: null itself, in the direction where nulls come last
    private static Expression? Beyond(Expression member, Expression? value, bool asc, bool nullsLast, bool orEqual = false)
    {
        bool nullsBefore = asc != nullsLast;
        if (value == null)
            return nullsBefore ? Expression.NotEqual(member, Expression.Constant(null, member.Type)) : null;
        Expression beyond = Compare(asc ? orEqual ? ExpressionType.GreaterThanOrEqual : ExpressionType.GreaterThan
            : orEqual ? ExpressionType.LessThanOrEqual : ExpressionType.LessThan, member, value);
        return nullsBefore || !IsNullable(member.Type) ? beyond : Expression.OrElse(beyond, IsNull(member));
    }

    private static bool IsNullable(Type type) => !type.IsValueType || Nullable.GetUnderlyingType(type) != null;

    // A string has no > operator: string.Compare, which EF translates to one
    private static Expression Compare(ExpressionType type, Expression member, Expression value) => member.Type == typeof(string)
        ? Expression.MakeBinary(type, Expression.Call(typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!, member, value),
            Expression.Constant(0))
        : Expression.MakeBinary(type, member, value);

    private static Expression IsNull(Expression member) => Expression.Equal(member, Expression.Constant(null, member.Type));

    // Read from a box, so that EF sends it as a parameter, as ItemKeyHelper.Predicate does
    private static Expression Parameter(Type type, object value) =>
        Expression.Convert(Expression.Field(Expression.Constant(new StrongBox<object?>(value)), nameof(StrongBox<object?>.Value)), type);
}
