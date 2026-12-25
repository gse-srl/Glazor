using Microsoft.EntityFrameworkCore;

namespace Glazor.EntityFrameworkCore;

/// <summary>What differs from a database to another for the models, one entry for each EF provider the tests run on.</summary>
internal sealed record DatabaseTraits
{
    private static readonly DatabaseTraits nullsFirst = new() { NullsLast = false };

    private static readonly DatabaseTraits sqlServer = new() { NullsLast = false, MaySortTextByWord = true };

    private static readonly DatabaseTraits mySql = new() { NullsLast = false, ReadsFloatsAsDoubles = true };

    private static readonly DatabaseTraits postgreSql = new() { NullsLast = true, SeeksNullsApart = true, MayTakeUtcDatesOnly = true, StoresNaN = true };

    private static readonly DatabaseTraits unknown = new();

    /// <summary>
    /// Whether nulls come last going up, and so first going down. Null for a provider not known: they are taken as first, and
    /// the model pages by offset.
    /// </summary>
    internal bool? NullsLast { get; private init; }

    /// <summary>Whether no index serves a range and the nulls after it together, but one serves each alone.</summary>
    internal bool SeeksNullsApart { get; private init; }

    /// <summary>Whether a date column may refuse a date that is not UTC; <see cref="UtcDates"/> asks which ones do.</summary>
    internal bool MayTakeUtcDatesOnly { get; private init; }

    /// <summary>Whether a <c>float</c> sent to the database is not the one a column holds; <see cref="FloatsAsDoubles"/> compares them.</summary>
    internal bool ReadsFloatsAsDoubles { get; private init; }

    /// <summary>Whether a column can hold NaN, over every number: see <see cref="NaNOverNumbers"/>. SQLite makes it null.</summary>
    internal bool StoresNaN { get; private init; }

    /// <summary>Whether a text column may sort with apostrophes, hyphens and dashes set aside; <see cref="WordSort"/> asks which ones do.</summary>
    internal bool MaySortTextByWord { get; private init; }

    internal static DatabaseTraits Of(DbContext dbContext) => dbContext.Database.ProviderName switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => sqlServer,
        "Microsoft.EntityFrameworkCore.Sqlite" => nullsFirst,
        "Microting.EntityFrameworkCore.MySql" => mySql,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => postgreSql,
        _ => unknown,
    };
}
