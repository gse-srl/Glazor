using Glazor.Grds.Filters;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Linq.Expressions;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// PostgreSQL stores NaN, equal to itself and over every number, where .NET puts it under them: a filter takes it as
/// <c>Includes</c> does in memory. What is compared in memory puts it where the database does by <see cref="Glazor.Grds.Mdls.NaNOrder"/>.
/// </summary>
internal static class NaNOverNumbers
{
    /// <summary>The predicate over a column that can hold NaN passing it when the filter includes it, else as it is.</summary>
    internal static Expression<Func<TGridItem, bool>> For<TGridItem>(DbContext dbContext, IQueryable<TGridItem> query,
        Expression<Func<TGridItem, object?>> column, AFilterDef filter, Expression<Func<TGridItem, bool>> predicate)
    {
        Type type = ColumnParameter.TypeOf(column);
        object? nan = type == typeof(double) ? double.NaN : type == typeof(float) ? float.NaN : null;
        // the host may store it as a type with no NaN
        if (nan == null || !DatabaseTraits.Of(dbContext).StoresNaN
                || !ColumnParameter.Any(query, column, Convert.ChangeType(1, type), p => p.DbType is DbType.Double or DbType.Single))
            return predicate;
        ParameterExpression row = predicate.Parameters[0];
        Expression member = Expression.Invoke(ColumnParameter.Typed(column), row);
        Expression value = ColumnParameter.Boxed(member.Type, nan);
        return Expression.Lambda<Func<TGridItem, bool>>(filter.Includes(nan)
            ? Expression.OrElse(Expression.Equal(member, value), predicate.Body)
            : Expression.AndAlso(Expression.NotEqual(member, value), predicate.Body), row);
    }
}
