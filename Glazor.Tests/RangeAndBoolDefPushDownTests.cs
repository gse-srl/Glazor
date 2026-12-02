using System.Linq.Expressions;
using Glazor.EntityFrameworkCore;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Glazor.Tests;

/// <summary>
/// NumberDef, DateDef and BoolDef pushed down on an EF model find the rows Includes finds in memory, null values included.
/// </summary>
public class RangeAndBoolDefPushDownTests
{
    public class Row
    {
        public int Id { get; set; }
        public int? Num { get; set; }
        public DateTime? When { get; set; }
        public bool? Flag { get; set; }
    }

    public class RowsContext(DbContextOptions<RowsContext> options) : DbContext(options)
    {
        public DbSet<Row> Rows => Set<Row>();
    }

    private sealed class RowsContextFactory(DbContextOptions<RowsContext> options) : IDbContextFactory<RowsContext>
    {
        public RowsContext CreateDbContext() => new(options);
    }

    private SqliteConnection _connection = null!;
    private RowsContextFactory _factory = null!;
    private List<Row> _rows = null!;

    [SetUp]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _factory = new RowsContextFactory(new DbContextOptionsBuilder<RowsContext>().UseSqlite(_connection).Options);
        using (RowsContext ctx = _factory.CreateDbContext())
        {
            ctx.Database.EnsureCreated();
            for (int i = 0; i < 12; i++)
                ctx.Rows.Add(new Row
                {
                    Num = i % 4 == 0 ? null : i,
                    When = i % 5 == 0 ? null : new DateTime(2026, 1, 1, i, 30, 0),
                    Flag = i % 3 == 0 ? null : i % 2 == 0,
                });
            ctx.SaveChanges();
        }
        using (RowsContext ctx = _factory.CreateDbContext())
            _rows = ctx.Rows.AsNoTracking().OrderBy(r => r.Id).ToList();
    }

    [TearDown]
    public void TearDown() => _connection.Dispose();

    private async Task<(List<int> Found, List<int> Expected)> FilterAsync<VT>(Func<Row, VT> value, Expression<Func<Row, VT>> expr,
        AFilterDef<VT> def)
    {
        var model = new EFDataGridModel<RowsContext, Row>()
        {
            DbContextFactory = _factory,
            BaseQueryFn = (ctx, _) => ctx.Rows.OrderBy(r => r.Id),
            ItemKeyExpr = r => r.Id,
        };
        model.AddEFColumn("C", new Column<Row, VT>("C"), expr);
        List<int> expected = _rows.Where(r => def.Includes(value(r))).Select(r => r.Id).ToList();
        model.ApplyFilters([new("C", def)]);
        await model.ReadAllDataAsync(CancellationToken.None);
        return (Enumerable.Range(0, model.GetRowCount()).Select(i => model.GetItem(i).Id).ToList(), expected);
    }

    [Test]
    public async Task NumberDefPushedDownFindsTheRowsIncludesFindsTest(
        [Values] bool includeNull,
        [Values(null, 3)] int? from,
        [Values(null, 9)] int? to)
    {
        var (found, expected) = await FilterAsync(r => r.Num, r => r.Num,
            new NumberDef<int> { IncludeNull = includeNull, From = from, To = to });
        Assert.That(found, Is.EqualTo(expected), "pushed down, the same rows as in memory");
    }

    [Test]
    public async Task DateDefPushedDownFindsTheRowsIncludesFindsTest([Values] bool includeNull)
    {
        var (found, expected) = await FilterAsync(r => r.When, r => r.When,
            new DateDef<DateTime> { IncludeNull = includeNull, From = new DateTime(2026, 1, 1, 3, 0, 0), To = new DateTime(2026, 1, 1, 8, 30, 0) });
        Assert.That(found, Is.EqualTo(expected), "pushed down, the same rows as in memory");
    }

    [Test]
    public async Task BoolDefPushedDownFindsTheRowsIncludesFindsTest([Values] bool includeNull, [Values] BoolDef.BoolValue value)
    {
        var (found, expected) = await FilterAsync(r => r.Flag, r => r.Flag,
            new BoolDef { IncludeNull = includeNull, Value = value });
        Assert.That(found, Is.EqualTo(expected), "pushed down, the same rows as in memory");
    }

    public class Flagged
    {
        public int Id { get; set; }
        public bool Flag { get; set; }
    }

    public class FlaggedContext(DbContextOptions<FlaggedContext> options) : DbContext(options)
    {
        public DbSet<Flagged> Rows => Set<Flagged>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Flagged>().Property(r => r.Flag).HasConversion(b => b ? "Y" : "N", s => s == "Y");
    }

    private sealed class FlaggedContextFactory(DbContextOptions<FlaggedContext> options) : IDbContextFactory<FlaggedContext>
    {
        public FlaggedContext CreateDbContext() => new(options);
    }

    /// <summary>
    /// A bool stored through a value converter, as "Y" and "N" here, is compared as a bool, so EF converts the value it is
    /// compared with: a cast of the stored text found no row, and failed on SQL Server.
    /// </summary>
    [Test]
    public async Task BoolDefPushedDownOnAConvertedBoolTest([Values] BoolDef.BoolValue value)
    {
        using SqliteConnection connection = new("Filename=:memory:");
        connection.Open();
        FlaggedContextFactory factory = new(new DbContextOptionsBuilder<FlaggedContext>().UseSqlite(connection).Options);
        using (FlaggedContext ctx = factory.CreateDbContext())
        {
            ctx.Database.EnsureCreated();
            ctx.Rows.AddRange(new Flagged { Id = 1, Flag = true }, new Flagged { Id = 2, Flag = false }, new Flagged { Id = 3, Flag = true });
            ctx.SaveChanges();
        }
        using var model = new EFDataGridModel<FlaggedContext, Flagged>()
        {
            DbContextFactory = factory,
            BaseQueryFn = (ctx, _) => ctx.Rows.OrderBy(r => r.Id),
            ItemKeyExpr = r => r.Id,
        };
        model.AddEFColumn("Flag", new Column<Flagged, bool>("Flag"), r => r.Flag);
        model.ApplyFilters([new("Flag", new BoolDef { Value = value })]);
        await model.ReadAllDataAsync(CancellationToken.None);
        int[] expected = value switch
        {
            BoolDef.BoolValue.True => [1, 3],
            BoolDef.BoolValue.False => [2],
            _ => [1, 2, 3],
        };
        Assert.That(Enumerable.Range(0, model.GetRowCount()).Select(i => model.GetItem(i).Id), Is.EqualTo(expected));
    }

    public readonly record struct CustId(int Value);

    public class Converted
    {
        public int Id { get; set; }
        public DateTime When { get; set; }
        public DateTime? MaybeWhen { get; set; }
        public CustId Cust { get; set; }
        public CustId? MaybeCust { get; set; }
        public TimeSpan Lap { get; set; }
    }

    public class ConvertedContext(DbContextOptions<ConvertedContext> options) : DbContext(options)
    {
        public DbSet<Converted> Rows => Set<Converted>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var rows = modelBuilder.Entity<Converted>();
            rows.Property(r => r.When).HasConversion(d => d.Ticks, t => new DateTime(t));
            rows.Property(r => r.MaybeWhen).HasConversion(d => d!.Value.Ticks, t => new DateTime(t));
            rows.Property(r => r.Cust).HasConversion(c => c.Value, v => new CustId(v));
            rows.Property(r => r.MaybeCust).HasConversion(c => c!.Value.Value, v => new CustId(v));
            rows.Property(r => r.Lap).HasConversion(t => t.Ticks, v => new TimeSpan(v));
        }
    }

    private sealed class ConvertedContextFactory(DbContextOptions<ConvertedContext> options) : IDbContextFactory<ConvertedContext>
    {
        public ConvertedContext CreateDbContext() => new(options);
    }

    /// <summary>
    /// A range or a set over a column stored through a value converter, a date as ticks or an id as an int here, compares the
    /// column as its own type, so EF converts the value it is compared with: a cast of the stored value found no row, or could
    /// not be translated. A text filter matches the stored value's text, a duration's ticks.
    /// </summary>
    [TestCase("When", new[] { 2, 3 })]
    [TestCase("MaybeWhen", new[] { 2 })]
    [TestCase("MaybeWhenOrNull", new[] { 1, 2 })]
    [TestCase("Cust", new[] { 1, 3 })]
    [TestCase("MaybeCust", new[] { 2 })]
    [TestCase("MaybeCustOrNull", new[] { 1, 2 })]
    [TestCase("Lap", new[] { 2 })]
    public async Task RangeAndSetPushedDownOnAConvertedColumnTest(string filter, int[] expected)
    {
        using SqliteConnection connection = new("Filename=:memory:");
        connection.Open();
        ConvertedContextFactory factory = new(new DbContextOptionsBuilder<ConvertedContext>().UseSqlite(connection).Options);
        DateTime day = new(2026, 1, 1);
        using (ConvertedContext ctx = factory.CreateDbContext())
        {
            ctx.Database.EnsureCreated();
            ctx.Rows.AddRange(
                new Converted { Id = 1, When = day.AddHours(1), MaybeWhen = null, Cust = new(1), MaybeCust = null, Lap = TimeSpan.FromHours(1) },
                new Converted { Id = 2, When = day.AddHours(3), MaybeWhen = day.AddHours(3), Cust = new(2), MaybeCust = new(1), Lap = TimeSpan.FromHours(2) },
                new Converted { Id = 3, When = day.AddHours(7), MaybeWhen = day.AddHours(1), Cust = new(3), MaybeCust = new(2), Lap = TimeSpan.FromHours(3) });
            ctx.SaveChanges();
        }
        using var model = new EFDataGridModel<ConvertedContext, Converted>()
        {
            DbContextFactory = factory,
            BaseQueryFn = (ctx, _) => ctx.Rows.OrderBy(r => r.Id),
            ItemKeyExpr = r => r.Id,
        };
        model.AddEFColumn("When", new Column<Converted, DateTime>("When"), r => r.When);
        model.AddEFColumn("MaybeWhen", new Column<Converted, DateTime?>("MaybeWhen"), r => r.MaybeWhen);
        model.AddEFColumn("Cust", new Column<Converted, CustId>("Cust") { Sortable = false }, r => r.Cust);
        model.AddEFColumn("MaybeCust", new Column<Converted, CustId?>("MaybeCust") { Sortable = false }, r => r.MaybeCust);
        model.AddEFColumn("Lap", new Column<Converted, TimeSpan>("Lap"), r => r.Lap);
        ListDistinctDef<Converted, CustId> custs = new(false) { ItemsFn = () => [], ValueFn = r => r.Cust };
        custs.Selected.UnionWith([new(1), new(3)]);
        ListDistinctDef<Converted, CustId?> maybeCusts = new(false) { ItemsFn = () => [], ValueFn = r => r.MaybeCust, IncludeNull = filter == "MaybeCustOrNull" };
        maybeCusts.Selected.Add(new(1));
        (string column, AFilterDef def) = filter switch
        {
            "When" => ("When", new DateDef<DateTime> { From = day.AddHours(2), To = day.AddHours(7) }),
            "MaybeWhen" => ("MaybeWhen", new DateDef<DateTime> { From = day.AddHours(2), IncludeNull = false }),
            "MaybeWhenOrNull" => ("MaybeWhen", new DateDef<DateTime> { From = day.AddHours(2) }),
            "Cust" => ("Cust", custs),
            "Lap" => ("Lap", new DefaultDef { Value = TimeSpan.FromHours(2).Ticks.ToString() }),   // the stored value's text
            _ => ("MaybeCust", (AFilterDef)maybeCusts),
        };
        model.ApplyFilters([new(column, def)]);
        await model.ReadAllDataAsync(CancellationToken.None);
        Assert.That(Enumerable.Range(0, model.GetRowCount()).Select(i => model.GetItem(i).Id), Is.EqualTo(expected));
    }
}
