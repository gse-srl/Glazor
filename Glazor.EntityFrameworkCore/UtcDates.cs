using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Linq.Expressions;
using System.Reflection;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// Npgsql refuses a date that is not UTC for a <c>timestamp with time zone</c>, and a UTC one for a <c>timestamp without time
/// zone</c>: a date typed in a filter, with no kind or at the server's offset, goes as UTC to the first alone.
/// </summary>
internal static class UtcDates
{
    /// <summary>The predicate over a column with its dates in UTC where the column takes no other, else as it is.</summary>
    internal static Expression<Func<TGridItem, bool>> For<TGridItem>(DbContext dbContext, IQueryable<TGridItem> query,
        Expression<Func<TGridItem, object?>> column, Expression<Func<TGridItem, bool>> predicate) =>
        DatabaseTraits.Of(dbContext).MayTakeUtcDatesOnly && TakesUtcOnly(query, column) ? (Expression<Func<TGridItem, bool>>)new ToUtc().Visit(predicate) : predicate;

    private static bool TakesUtcOnly<TGridItem>(IQueryable<TGridItem> query, Expression<Func<TGridItem, object?>> column)
    {
        Type type = ColumnParameter.TypeOf(column);
        object? notUtc = type == typeof(DateTime) ? new DateTime(2000, 1, 1)
            : type == typeof(DateTimeOffset) ? new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.FromHours(1)) : null;
        // under this switch Npgsql takes every date, and gives a meaning of its own to the kind
        if (notUtc == null || (AppContext.TryGetSwitch("Npgsql.EnableLegacyTimestampBehavior", out bool legacy) && legacy))
            return false;
        // a value converter of the host's may have made it UTC already
        return ColumnParameter.Any(query, column, notUtc, p => p.DbType == DbType.DateTime
            && p.Value is DateTime { Kind: not DateTimeKind.Utc } or DateTimeOffset { Offset.Ticks: not 0 });
    }

    // The clock time of a DateTime is kept, as Includes compares it; a DateTimeOffset keeps its instant
    private sealed class ToUtc : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node is not { Expression: ConstantExpression { Value: { } box }, Member: FieldInfo field })
                return base.VisitMember(node);
            return field.GetValue(box) switch
            {
                DateTime { Kind: not DateTimeKind.Utc } date => ColumnParameter.Boxed(node.Type, DateTime.SpecifyKind(date, DateTimeKind.Utc)),
                DateTimeOffset { Offset.Ticks: not 0 } date => ColumnParameter.Boxed(node.Type, date.ToUniversalTime()),
                _ => node,
            };
        }
    }
}
