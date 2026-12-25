using Dapper;
using Glazor.Grds.Mdls;
using Microsoft.Data.Sqlite;

namespace Glazor.Demo.Data;

/// <summary>A row of the store's tree: a country, a customer, an invoice or a sale, each kind with keys of its own.</summary>
public class StoreNode
{
    public string Key { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public int Items { get; set; }
    public double Total { get; set; }

    /// <summary>The key without its kind.</summary>
    public string Id => Key[(Key.IndexOf('/') + 1)..];
}

/// <summary>The Chinook store as a tree, read a folder at a time with SQL and Dapper: what a PagedFolderModel's functions ask.</summary>
public class StoreTreeSource(string connectionString)
{
    // The children of each kind of row, the roots for null
    private static string ChildrenOf(string? kind) => kind switch
    {
        null => """
            SELECT 'country/' || BillingCountry AS Key, 'Country' AS Kind, BillingCountry AS Name, COUNT(DISTINCT CustomerId) AS Items, CAST(SUM(Total) AS REAL) AS Total
            FROM Invoice GROUP BY BillingCountry
            """,
        "Country" => """
            SELECT 'customer/' || c.CustomerId AS Key, 'Customer' AS Kind, c.FirstName || ' ' || c.LastName AS Name, COUNT(*) AS Items, CAST(SUM(i.Total) AS REAL) AS Total
            FROM Invoice i JOIN Customer c ON c.CustomerId = i.CustomerId WHERE i.BillingCountry = @parent GROUP BY c.CustomerId
            """,
        "Customer" => """
            SELECT 'invoice/' || i.InvoiceId AS Key, 'Invoice' AS Kind, date(i.InvoiceDate) || ', invoice ' || i.InvoiceId AS Name, COUNT(*) AS Items, CAST(i.Total AS REAL) AS Total
            FROM Invoice i JOIN InvoiceLine l ON l.InvoiceId = i.InvoiceId WHERE i.CustomerId = @parent GROUP BY i.InvoiceId
            """,
        _ => """
            SELECT 'sale/' || l.InvoiceLineId AS Key, 'Sale' AS Kind, t.Name, 0 AS Items, CAST(l.UnitPrice * l.Quantity AS REAL) AS Total
            FROM InvoiceLine l JOIN Track t ON t.TrackId = l.TrackId WHERE l.InvoiceId = @parent
            """,
    };

    public async ValueTask<IReadOnlyList<StoreNode>> ReadChildrenAsync(ChildrenRequest<StoreNode> request, CancellationToken ct)
    {
        string order = string.Join(", ", request.Sort.Select(k => $"[{k.Name}] {(k.Asc ? "ASC" : "DESC")}").DefaultIfEmpty("Name").Append("Key"));
        await using SqliteConnection connection = new(connectionString);
        return (await connection.QueryAsync<StoreNode>(new CommandDefinition(
            $"SELECT * FROM ({ChildrenOf(request.Parent?.Kind)}) ORDER BY {order} LIMIT @count OFFSET @skip",
            new { parent = request.Parent?.Id, count = request.Count, skip = request.RowIndex }, cancellationToken: ct))).AsList();
    }
}
