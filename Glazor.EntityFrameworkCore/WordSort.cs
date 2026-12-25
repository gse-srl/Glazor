using Microsoft.EntityFrameworkCore;
using System.Buffers;
using System.Data.Common;
using System.Linq.Expressions;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// SQL Server's Windows collations, and any collation on an <c>nvarchar</c> but the binary ones, set apostrophes, hyphens
/// and dashes aside, which only order texts equal without them; .NET takes them as any other character.
/// </summary>
internal static class WordSort
{
    // The apostrophe, the hyphens and the dashes, in the order the database puts them
    private static readonly SearchValues<char> marks = SearchValues.Create("'-\u2010\u2011\u2012\u2013\u2014\u2015");

    // The column where it can be, so that the literals take its type and its collation; with another text than the one after it,
    // or EF Core 11 leaves the column out
    private static readonly Expression<Func<string?, bool>> isByWord = s => string.Compare(s == "co-ops" ? s : "co-op", "coop") > 0;

    /// <summary>Whether the database sorts the column so, as a row of the query tells; null with no row.</summary>
    internal static async Task<bool?> IsUsedAsync<TGridItem>(IQueryable<TGridItem> query, Expression<Func<TGridItem, object?>> column, CancellationToken ct)
    {
        LambdaExpression text = ColumnParameter.Typed(column);
        try
        {
            return await query.OrderBy(r => 1)   // in place of the query's own order, not needed for one row
                .Select(Expression.Lambda<Func<TGridItem, bool?>>(Expression.Convert(Expression.Invoke(isByWord, text.Body), typeof(bool?)), text.Parameters))
                .FirstOrDefaultAsync(ct);
        }
        catch (Exception e) when (e is not (OperationCanceledException or DbException))
        {
            return false;   // the host's value converter, to a number, a Guid or an enum, refuses the literals
        }
    }

    /// <summary>The comparer of texts with the marks set aside.</summary>
    internal static IComparer<object> Comparer(IComparer<object> comparer) => Comparer<object>.Create((x, y) =>
    {
        string text1 = (string)x, text2 = (string)y;
        int res = comparer.Compare(WithoutMarks(text1), WithoutMarks(text2));
        return res != 0 ? res : CompareMarks(text1, text2);
    });

    private static string WithoutMarks(string text) => text.AsSpan().ContainsAny(marks) ? string.Concat(text.Where(c => !marks.Contains(c))) : text;

    // The text whose marks end first comes first, then the one with the earlier mark
    private static int CompareMarks(string text1, string text2)
    {
        for (int from = 0; ; from++)
        {
            int mark1 = text1.AsSpan(from).IndexOfAny(marks);
            int mark2 = text2.AsSpan(from).IndexOfAny(marks);
            if (mark1 < 0 || mark2 < 0)
                return (mark1 >= 0).CompareTo(mark2 >= 0);
            if (mark1 != mark2)
                return mark1.CompareTo(mark2);
            from += mark1;
            if (text1[from] != text2[from])
                return text1[from].CompareTo(text2[from]);
        }
    }
}
