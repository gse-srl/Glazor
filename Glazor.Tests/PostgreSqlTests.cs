using Glazor.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Glazor.Tests;

/// <summary>PostgreSQL puts nulls last going up, and orders text by each column's collation.</summary>
public class PostgreSqlTests : DatabaseTests
{
    protected override string ServerVariable => "GLAZOR_POSTGRES";

    protected override bool NullsLast => true;

    protected override string ConnectionString(string server, string database) =>
        new NpgsqlConnectionStringBuilder(server) { Database = database }.ConnectionString;

    protected override void Use(DbContextOptionsBuilder<TypesDb> builder, string connectionString) => builder.UseNpgsql(connectionString);

    protected override void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCollation("no_case", locale: "en-u-ks-level2", provider: "icu", deterministic: false);
        var row = modelBuilder.Entity<TypesRow>();
        // each its own collation: a server's default one differs between installations
        row.Property(r => r.CText).UseCollation("C");
        row.Property(r => r.IcuText).UseCollation("en-x-icu");
        row.Property(r => r.NoCaseText).UseCollation("no_case");
        row.Property(r => r.FixedText).HasColumnType("character(12)").UseCollation("C");
        row.Property(r => r.Local).HasColumnType("timestamp without time zone");
    }

    /// <summary>
    /// PostgreSQL seeks no index for a range or the nulls after it: a page asks for the values, and for the nulls only when the
    /// values end, on a page's last row or in the middle of one.
    /// </summary>
    [Test]
    public async Task TheNullsAreReadOnlyWhenTheValuesEndTest([Values(10, 15)] int page, [Values("Long", "CText")] string column)
    {
        async Task<(List<int> Read, List<string> Statements)> ReadAll(bool keyset)
        {
            StatementSpy spy = new();
            using EFDataGridModel<TypesDb, TypesRow> model = NewModel(keyset, spy, page: page);
            model.SetSortedColumn(column, true);
            return (await ReadByPages(model), spy.Statements);
        }
        (List<int> read, List<string> statements) = await ReadAll(true);
        (List<int> expected, List<string> byOffset) = await ReadAll(false);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(expected));
            Assert.That(statements.Where(s => s.Contains(">=") && s.Contains("IS NULL")), Is.Empty);
            Assert.That(statements, Has.Count.EqualTo(byOffset.Count + 1), "one more on the page where the values end");
        });
    }

    /// <summary>The nulls still follow when another user deletes the last row with a value, the last one read.</summary>
    [Test]
    public async Task TheNullsFollowADeletedLastRowTest()
    {
        using EFDataGridModel<TypesDb, TypesRow> byOffset = NewModel(false, page: RowCount);
        byOffset.SetSortedColumn("Long", true);
        List<TypesRow> all = [.. byOffset.GetDataView().Select(r => r)];
        int values = all.Count(r => r.Long != null);
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, page: values);
        model.SetSortedColumn("Long", true);
        await model.FetchRowsAsync(0, values);
        using TypesDb db = NewContext();
        TypesRow last = all[values - 1];
        await db.Rows.Where(r => r.Id == last.Id).ExecuteDeleteAsync();
        try
        {
            List<int> read = await ReadByPages(model);
            Assert.That(read, Is.EqualTo(all.Select(r => r.Id)));
        }
        finally
        {
            db.Add(last);
            await db.SaveChangesAsync();
        }
    }
}
