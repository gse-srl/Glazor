using Microsoft.EntityFrameworkCore;
using System.Data.Common;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// The parameter EF makes for a value compared with a column, in a command built and not run: it tells how the database stores
/// the column, which the EF model does not know of a projected one.
/// </summary>
internal static class ColumnParameter
{
    /// <summary>Whether a parameter of the query compared with the column is as <paramref name="condition"/> says.</summary>
    internal static bool Any<TGridItem>(IQueryable<TGridItem> query, Expression<Func<TGridItem, object?>> column, object value,
        Func<DbParameter, bool> condition)
    {
        Expression member = Member(column);
        using DbCommand command = query.Where(Expression.Lambda<Func<TGridItem, bool>>(
            Expression.Equal(member, Boxed(member.Type, value)), column.Parameters)).CreateDbCommand();
        return command.Parameters.Cast<DbParameter>().Any(condition);
    }

    /// <summary>The column's type, without its nullability.</summary>
    internal static Type TypeOf<TGridItem>(Expression<Func<TGridItem, object?>> column) =>
        Nullable.GetUnderlyingType(Member(column).Type) ?? Member(column).Type;

    // Read from a box, as KeysetOrder does; one already boxed is not converted again, which EF would not translate
    internal static Expression Boxed(Type type, object value)
    {
        Expression boxed = Expression.Field(Expression.Constant(new StrongBox<object?>(value)), nameof(StrongBox<object?>.Value));
        return type == typeof(object) ? boxed : Expression.Convert(boxed, type);
    }

    /// <summary>The column with its own type, not boxed.</summary>
    internal static LambdaExpression Typed<TGridItem>(Expression<Func<TGridItem, object?>> column) => Expression.Lambda(Member(column), column.Parameters);

    private static Expression Member<TGridItem>(Expression<Func<TGridItem, object?>> column) =>
        column.Body is UnaryExpression { NodeType: ExpressionType.Convert } boxed ? boxed.Operand : column.Body;
}
