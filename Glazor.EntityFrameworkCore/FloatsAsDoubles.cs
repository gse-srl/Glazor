using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Linq.Expressions;
using System.Reflection;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// MySQL's provider writes a <c>float</c> with its few digits, 0.1, which MySQL reads as a <c>double</c>, and the column's own
/// 0.1 is another one: a filter compares the two as doubles, exact for every <c>float</c>.
/// </summary>
internal static class FloatsAsDoubles
{
    /// <summary>The predicate over a column stored as a <c>float</c> comparing doubles, else as it is.</summary>
    internal static Expression<Func<TGridItem, bool>> For<TGridItem>(DbContext dbContext, IQueryable<TGridItem> query,
        Expression<Func<TGridItem, object?>> column, Expression<Func<TGridItem, bool>> predicate) =>
        DatabaseTraits.Of(dbContext).ReadsFloatsAsDoubles && ColumnParameter.TypeOf(column) == typeof(float)
            // the host may store it as a double or a decimal, compared right as they are
            && ColumnParameter.Any(query, column, 0.1f, p => p.DbType == DbType.Single)
            ? (Expression<Func<TGridItem, bool>>)new ToDouble().Visit(predicate) : predicate;

    private sealed class ToDouble : ExpressionVisitor
    {
        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (!IsFloat(node.Left.Type) || !IsFloat(node.Right.Type) || node.Type != typeof(bool) || IsNull(node.Left) || IsNull(node.Right))
                return base.VisitBinary(node);
            return Expression.MakeBinary(node.NodeType, AsDouble(node.Left), AsDouble(node.Right));
        }

        // A set's own Contains, over the values selected
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node is not { Method.Name: nameof(List<double?>.Contains), Arguments: [{ } value], Object: MemberExpression
                    { Expression: ConstantExpression { Value: { } box }, Member: FieldInfo field } } || !IsFloat(value.Type))
                return base.VisitMethodCall(node);
            List<double?>? selected = field.GetValue(box) switch
            {
                IEnumerable<float?> values => [.. values.Select(v => (double?)v)],
                IEnumerable<float> values => [.. values.Select(v => (double?)v)],
                _ => null,
            };
            return selected == null ? base.VisitMethodCall(node)
                : Expression.Call(ColumnParameter.Boxed(typeof(List<double?>), selected), nameof(List<double?>.Contains), null, AsDouble(value));
        }

        private static bool IsFloat(Type type) => type == typeof(float) || type == typeof(float?);

        private static bool IsNull(Expression expr) => expr is ConstantExpression { Value: null };

        private static UnaryExpression AsDouble(Expression expr) => Expression.Convert(expr, typeof(double?));
    }
}
