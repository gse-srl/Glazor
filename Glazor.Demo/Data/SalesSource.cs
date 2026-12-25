using Dapper;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

namespace Glazor.Demo.Data;

/// <summary>A line of an invoice, with what the grid shows of its invoice, customer and track.</summary>
public class SaleRow
{
    public int Id { get; set; }
    public DateTime Date { get; set; }
    public string Customer { get; set; } = "";
    public string Country { get; set; } = "";
    public string Track { get; set; } = "";
    public double UnitPrice { get; set; }
    public int Quantity { get; set; }
}

/// <summary>The sales of the Chinook store, read and saved with SQL and Dapper: what a PagedDataGridModel's two functions ask.</summary>
public class SalesSource(string connectionString)
{
    // The columns by the names the grid gives them; a cast, as SQLite types each value on its own and Dapper by the first one
    private const string Sales = """
        SELECT l.InvoiceLineId AS Id, i.InvoiceDate AS Date, c.FirstName || ' ' || c.LastName AS Customer, i.BillingCountry AS Country,
            t.Name AS Track, CAST(l.UnitPrice AS REAL) AS UnitPrice, l.Quantity
        FROM InvoiceLine l JOIN Invoice i ON i.InvoiceId = l.InvoiceId JOIN Customer c ON c.CustomerId = i.CustomerId JOIN Track t ON t.TrackId = l.TrackId
        """;

    public async ValueTask<IReadOnlyList<SaleRow>> ReadPageAsync(PageRequest request, CancellationToken ct)
    {
        DynamicParameters args = new(new { skip = request.RowIndex, count = request.Count });
        string where = Where(request.Filters, args);
        string order = string.Join(", ", request.Sort.Select(k => $"[{k.Name}] {(k.Asc ? "ASC" : "DESC")}").Append("Id"));   // the key makes the order total
        await using SqliteConnection connection = new(connectionString);
        return (await connection.QueryAsync<SaleRow>(new CommandDefinition(
            $"SELECT * FROM ({Sales}) WHERE {where} ORDER BY {order} LIMIT @count OFFSET @skip", args, cancellationToken: ct))).AsList();
    }

    public async ValueTask<SaleRow?> ReadRowAsync(RowRequest<SaleRow> request, CancellationToken ct)
    {
        DynamicParameters args = new(new { key = request.Key });
        string where = Where(request.Filters, args);
        await using SqliteConnection connection = new(connectionString);
        return await connection.QuerySingleOrDefaultAsync<SaleRow>(new CommandDefinition(
            $"SELECT * FROM ({Sales}) WHERE Id = @key AND {where}", args, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<string>> CountriesAsync()
    {
        await using SqliteConnection connection = new(connectionString);
        return (await connection.QueryAsync<string>("SELECT DISTINCT BillingCountry FROM Invoice ORDER BY BillingCountry")).AsList();
    }

    /// <summary>Saves what the grid edits of a line; false when the line is no longer there.</summary>
    public async Task<bool> SaveAsync(SaleRow row)
    {
        await using SqliteConnection connection = new(connectionString);
        return await connection.ExecuteAsync("UPDATE InvoiceLine SET UnitPrice = @UnitPrice, Quantity = @Quantity WHERE InvoiceLineId = @Id", row) > 0;
    }

    public async Task RemoveAsync(SaleRow row)
    {
        await using SqliteConnection connection = new(connectionString);
        await connection.ExecuteAsync("DELETE FROM InvoiceLine WHERE InvoiceLineId = @Id", row);
    }

    // The names are those of the columns the page declares; every value is a parameter
    private static string Where(IReadOnlyDictionary<string, AFilterDef> filters, DynamicParameters args)
    {
        string where = "1 = 1";
        int n = 0;
        foreach (var (name, filter) in filters)
        {
            string column = $"[{name}]";
            (string condition, bool includeNull) = filter switch
            {
                DefaultDef text => (Like(column, text), text.IncludeNull),
                IRangeDef range => (Between(column, range.GetBounds()), range.MustIncludeNull()),
                ISetDef set => (set.GetSelectedKeys() is { } keys ? $"{column} IN {Param(keys)}" : "1 = 1", set.MustIncludeNull()),
                _ => throw new NotSupportedException($"No SQL for a {filter.GetType().Name}"),
            };
            where += includeNull ? $" AND ({condition} OR {column} IS NULL)" : $" AND ({condition} AND {column} IS NOT NULL)";
        }
        return where;

        string Param(object value)
        {
            string name = $"p{n++}_";   // Dapper names a list's values p1_1, p1_2: as p11, p12 they could be other parameters
            args.Add(name, value);
            return "@" + name;
        }

        string Between(string column, RangeBounds bounds) =>
            (bounds.From == null ? "1 = 1" : $"{column} >= {Param(bounds.From)}")
            + (bounds.End == null ? "" : $" AND {column} {(bounds.EndExcluded ? "<" : "<=")} {Param(bounds.End)}");

        string Like(string column, DefaultDef text)
        {
            if (text.GetValue() is not { } value)
                return "1 = 1";
            string literal = Regex.Replace(value, @"[\\%_]", @"\$0");   // LIKE's own characters
            return $@"{column} LIKE {Param((text.Contains ? "%" : "") + literal + "%")} ESCAPE '\'";
        }
    }
}
