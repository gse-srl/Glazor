using Glazor.EntityFrameworkCore;
using Glazor.Grds;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace Glazor.Tests;

/// <summary>
/// <see cref="EFDataGridModel{TDbContext, TGridItem}.KeysetPaging"/> on SQL Server, whose types, collations and orders SQLite
/// does not have: every column pages the rows paging by offset reads, in the same order. Skipped unless the environment
/// variable GLAZOR_SQLSERVER holds the connection string of a server the tests may create a database on.
/// </summary>
public class KeysetPagingSqlServerTests
{
    private const int RowCount = 240;
    private const int Page = 10;

    private string? _connectionString;
    private DbContextOptions<TypesDb> _options = null!;

    public sealed class TypesRow
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public string? SqlCollationText { get; set; }
        public string FixedText { get; set; } = "";
        public string? ConvertedText { get; set; }
        public byte Byte { get; set; }
        public short Short { get; set; }
        public long? Long { get; set; }
        public uint UInt { get; set; }
        public float? Float { get; set; }
        public double? Double { get; set; }
        public decimal? Decimal { get; set; }
        public decimal Money { get; set; }
        public DateTime? DateTime2 { get; set; }
        public DateTime DateTime { get; set; }
        public DateTimeOffset? DateTimeOffset { get; set; }
        public DateOnly? Date { get; set; }
        public TimeOnly Time { get; set; }
        public TimeSpan? Span { get; set; }
        public Guid? Guid { get; set; }
        public Guid Key { get; set; }

        // One name, under each kind of collation
        public string Name { get; set; } = "";
        public string WindowsName { get; set; } = "";
        public string SqlCollationName { get; set; } = "";
        public string BinaryName { get; set; } = "";
        public string NumberText { get; set; } = "";
        public string EnumText { get; set; } = "";

        // Of another type in the database than the EF model says
        public decimal WrongDecimal { get; set; }
        public DateTime WrongDateTime { get; set; }
    }

    public sealed class TypesDb(DbContextOptions<TypesDb> options) : DbContext(options)
    {
        public DbSet<TypesRow> Rows => Set<TypesRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var row = modelBuilder.Entity<TypesRow>();
            row.Property(r => r.Text).HasMaxLength(50).UseCollation("Latin1_General_CI_AS");
            row.Property(r => r.SqlCollationText).HasColumnType("varchar(50)").UseCollation("SQL_Latin1_General_CP1_CI_AS");
            row.Property(r => r.FixedText).HasColumnType("nchar(12)");
            row.Property(r => r.ConvertedText).HasMaxLength(50).HasConversion(v => "~" + v, v => v.Substring(1));
            row.Property(r => r.Name).HasMaxLength(50).UseCollation("Latin1_General_CI_AS");
            row.Property(r => r.WindowsName).HasColumnType("varchar(50)").UseCollation("Latin1_General_CI_AS");
            row.Property(r => r.SqlCollationName).HasColumnType("varchar(50)").UseCollation("SQL_Latin1_General_CP1_CI_AS");
            row.Property(r => r.BinaryName).HasMaxLength(50).UseCollation("Latin1_General_BIN2");
            row.Property(r => r.NumberText).HasConversion<int>();
            row.Property(r => r.EnumText).HasConversion(v => (int)Enum.Parse<DayOfWeek>(v), v => ((DayOfWeek)v).ToString());
            row.Property(r => r.Decimal).HasPrecision(18, 4);
            row.Property(r => r.Money).HasColumnType("money");
            row.Property(r => r.DateTime).HasColumnType("datetime");
            row.Property(r => r.WrongDecimal).HasPrecision(18, 2);
        }
    }

    private sealed class Factory(DbContextOptions<TypesDb> options) : IDbContextFactory<TypesDb>
    {
        public TypesDb CreateDbContext() => new(options);
    }

    // A host's own comparer, if any
    private sealed class TestModel(IComparer<object>? comparer) : EFDataGridModel<TypesDb, TypesRow>
    {
        protected override IComparer<object>? GetComparerForColumn(int columnIdx) => comparer ?? base.GetComparerForColumn(columnIdx);
    }

    private sealed class StatementSpy : DbCommandInterceptor
    {
        public readonly List<string> Statements = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Statements.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    [OneTimeSetUp]
    public void CreateDatabase()
    {
        if (Environment.GetEnvironmentVariable("GLAZOR_SQLSERVER") is not { Length: > 0 } server)
        {
            Assert.Ignore("GLAZOR_SQLSERVER is not set");
            return;
        }
        // a name of its own: the two frameworks' runs may share the server
        _connectionString = new SqlConnectionStringBuilder(server) { InitialCatalog = "GlazorTests_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        _options = new DbContextOptionsBuilder<TypesDb>().UseSqlServer(_connectionString).Options;
        using TypesDb db = new(_options);
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("ALTER TABLE Rows ALTER COLUMN WrongDecimal decimal(18,4) NOT NULL");
        db.Database.ExecuteSqlRaw("ALTER TABLE Rows ALTER COLUMN WrongDateTime datetime NOT NULL");
        string?[] texts = ["alfa", "Alfa", "ALFA", "alfa ", "al-fa", "\u00e1lfa", "O'Brien", "OBrien", "a_b", "a-b", "ab", "zeta", "", null];
        string[] names = ["d'angelo", "dangelo", "dallara", "dante", "de luca", "dell'acqua", "dellera", "o'brien", "obrien", "olivieri",
            "co-op", "coop", "rossi", "nico\u2013rossi"];
        DateTime day = new(2020, 1, 1);
        Random random = new(5);
        for (int i = 0; i < RowCount; i++)
        {
            bool isNull = i % 6 == 0;
            string name = $"{names[i % names.Length]} {(char)('a' + i / names.Length)}";
            db.Rows.Add(new TypesRow
            {
                Text = texts[random.Next(texts.Length)],
                SqlCollationText = texts[random.Next(texts.Length)],
                FixedText = texts[random.Next(texts.Length)] ?? "",
                ConvertedText = isNull ? null : $"v{random.Next(12)}",
                Byte = (byte)random.Next(5),
                Short = (short)random.Next(-5, 5),
                Long = isNull ? null : random.Next(9),
                UInt = (uint)random.Next(6),
                Float = isNull ? null : random.Next(20) / 7f,
                Double = isNull ? null : random.Next(20) / 7d,
                Decimal = isNull ? null : random.Next(30_000) / 10_000m,
                Money = random.Next(30_000) / 10_000m,
                DateTime2 = isNull ? null : day.AddTicks(random.Next(9) * 1_234_567L),
                DateTime = day.AddMilliseconds(random.Next(90) * 10),
                DateTimeOffset = isNull ? null : new DateTimeOffset(day.AddHours(random.Next(5)), TimeSpan.FromHours(random.Next(-3, 3))),
                Date = isNull ? null : new DateOnly(2020, 1, 1).AddDays(random.Next(9)),
                Time = new TimeOnly(random.Next(5), 0).Add(TimeSpan.FromTicks(random.Next(3))),
                Span = isNull ? null : TimeSpan.FromTicks(random.Next(5) * 77),
                Guid = isNull ? null : Guid.NewGuid(),
                Key = Guid.NewGuid(),
                Name = name,
                WindowsName = name,
                SqlCollationName = name,
                BinaryName = name,
                NumberText = $"{i % 9}",
                EnumText = $"{(DayOfWeek)(i % 7)}",
                WrongDateTime = day,
            });
        }
        db.SaveChanges();
        // through SQL, so that the values keep the digits the EF model would round away
        db.Database.ExecuteSqlRaw("UPDATE Rows SET WrongDecimal = (Id * 7919 % 30011) / 10000.0, WrongDateTime = DATEADD(ms, (Id * 7919 % 997) * 3, '2020-01-01')");
    }

    [OneTimeTearDown]
    public void DropDatabase()
    {
        if (_connectionString == null)
            return;
        using TypesDb db = new(_options);
        db.Database.EnsureDeleted();
    }

    private EFDataGridModel<TypesDb, TypesRow> NewModel(bool keyset, StatementSpy? spy = null, bool guidKey = false,
        Func<TypesDb, IQueryable<TypesRow>>? baseQuery = null, IComparer<object>? comparer = null)
    {
        DbContextOptions<TypesDb> options = spy == null ? _options
            : new DbContextOptionsBuilder<TypesDb>().UseSqlServer(_connectionString).AddInterceptors(spy).Options;
        EFDataGridModel<TypesDb, TypesRow> model = new TestModel(comparer)
        {
            DbContextFactory = new Factory(options),
            BaseQueryFn = (db, _) => baseQuery != null ? baseQuery(db) : db.Rows.AsNoTracking(),
            ItemKeyExpr = guidKey ? r => r.Key : r => r.Id,
            MinRowsToRead = Page,
            KeysetPaging = keyset,
        };
        model.AddEFColumn("Text", new Column<TypesRow, string?>("Text"), r => r.Text);
        model.AddEFColumn("SqlCollationText", new Column<TypesRow, string?>("SqlCollationText"), r => r.SqlCollationText);
        model.AddEFColumn("FixedText", new Column<TypesRow, string>("FixedText"), r => r.FixedText);
        model.AddEFColumn("ConvertedText", new Column<TypesRow, string?>("ConvertedText"), r => r.ConvertedText);
        model.AddEFColumn("Name", new Column<TypesRow, string>("Name"), r => r.Name);
        model.AddEFColumn("WindowsName", new Column<TypesRow, string>("WindowsName"), r => r.WindowsName);
        model.AddEFColumn("SqlCollationName", new Column<TypesRow, string>("SqlCollationName"), r => r.SqlCollationName);
        model.AddEFColumn("BinaryName", new Column<TypesRow, string>("BinaryName"), r => r.BinaryName);
        model.AddEFColumn("NumberText", new Column<TypesRow, string>("NumberText"), r => r.NumberText);
        model.AddEFColumn("EnumText", new Column<TypesRow, string>("EnumText"), r => r.EnumText);
        model.AddEFColumn("Byte", new Column<TypesRow, byte>("Byte"), r => r.Byte);
        model.AddEFColumn("Short", new Column<TypesRow, short>("Short"), r => r.Short);
        model.AddEFColumn("Long", new Column<TypesRow, long?>("Long"), r => r.Long);
        model.AddEFColumn("UInt", new Column<TypesRow, uint>("UInt"), r => r.UInt);
        model.AddEFColumn("Float", new Column<TypesRow, float?>("Float"), r => r.Float);
        model.AddEFColumn("Double", new Column<TypesRow, double?>("Double"), r => r.Double);
        model.AddEFColumn("Decimal", new Column<TypesRow, decimal?>("Decimal"), r => r.Decimal);
        model.AddEFColumn("Money", new Column<TypesRow, decimal>("Money"), r => r.Money);
        model.AddEFColumn("DateTime2", new Column<TypesRow, DateTime?>("DateTime2"), r => r.DateTime2);
        model.AddEFColumn("DateTime", new Column<TypesRow, DateTime>("DateTime"), r => r.DateTime);
        model.AddEFColumn("DateTimeOffset", new Column<TypesRow, DateTimeOffset?>("DateTimeOffset"), r => r.DateTimeOffset);
        model.AddEFColumn("Date", new Column<TypesRow, DateOnly?>("Date"), r => r.Date);
        model.AddEFColumn("Time", new Column<TypesRow, TimeOnly>("Time"), r => r.Time);
        model.AddEFColumn("Span", new Column<TypesRow, TimeSpan?>("Span"), r => r.Span);
        model.AddEFColumn("Guid", new Column<TypesRow, Guid?>("Guid"), r => r.Guid);
        model.AddEFColumn("WrongDecimal", new Column<TypesRow, decimal>("WrongDecimal"), r => r.WrongDecimal);
        model.AddEFColumn("WrongDateTime", new Column<TypesRow, DateTime>("WrongDateTime"), r => r.WrongDateTime);
        return model;
    }

    // Stops past twice the rows there are, where a page that starts too early would read on for good
    private static async Task<List<int>> ReadByPages(EFDataGridModel<TypesDb, TypesRow> model)
    {
        while (!model.AllDataRead() && model.GetCurrentRowCount() < 2 * RowCount)
            await model.FetchRowsAsync(model.GetCurrentRowCount(), Page);
        return [.. model.GetDataView().Select(r => r.Id)];
    }

    [Test]
    public async Task EveryTypePagesAsByOffsetTest(
        [Values("Text", "SqlCollationText", "FixedText", "ConvertedText", "Byte", "Short", "Long", "UInt", "Float", "Double", "Decimal",
            "Money", "DateTime2", "DateTime", "DateTimeOffset", "Date", "Time", "Span", "Guid")] string column, [Values] bool asc)
    {
        StatementSpy spy = new();
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, spy);
        using EFDataGridModel<TypesDb, TypesRow> byOffset = NewModel(false);
        model.SetSortedColumn(column, asc);
        byOffset.SetSortedColumn(column, asc);
        List<int> read = await ReadByPages(model);
        List<int> expected = await ReadByPages(byOffset);
        Assert.Multiple(() =>
        {
            Assert.That(read, Has.Count.EqualTo(RowCount));
            Assert.That(read, Is.EqualTo(expected));
            Assert.That(spy.Statements.Skip(1).Where(s => s.Contains("OFFSET")), Is.Empty, "no OFFSET after the first page");
        });
    }

    // The parameter is rounded to the type the EF model says, so the last row read does not come back by its own value
    [Test]
    public async Task AColumnOfAnotherTypeThanTheModelsPagesByOffsetTest([Values("WrongDecimal", "WrongDateTime")] string column, [Values] bool asc)
    {
        StatementSpy spy = new();
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, spy);
        using EFDataGridModel<TypesDb, TypesRow> byOffset = NewModel(false);
        model.SetSortedColumn(column, asc);
        byOffset.SetSortedColumn(column, asc);
        List<int> read = await ReadByPages(model);
        List<int> expected = await ReadByPages(byOffset);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(expected));
            Assert.That(spy.Statements[^1], Does.Contain("OFFSET"));
        });
    }

    // SQL Server orders a uniqueidentifier by its last bytes first
    [TestCase("key")]
    [TestCase("several keys")]
    [TestCase("base query")]
    [TestCase("base query, Take")]
    public async Task AGuidKeyEndsEveryOrderTest(string order)
    {
        EFDataGridModel<TypesDb, TypesRow> NewOrderedModel(bool keyset, StatementSpy? spy)
        {
            Func<TypesDb, IQueryable<TypesRow>>? baseQuery = order switch
            {
                "base query" => db => db.Rows.AsNoTracking().OrderByDescending(r => r.DateTime2).ThenBy(r => r.Text),
                "base query, Take" => db => db.Rows.AsNoTracking().OrderByDescending(r => r.DateTime2).Take(RowCount / 2),
                _ => null,
            };
            EFDataGridModel<TypesDb, TypesRow> res = NewModel(keyset, spy, guidKey: true, baseQuery);
            if (order == "several keys")
                res.SetSortedColumns([new("SqlCollationText", false), new("Decimal", true)]);
            return res;
        }
        StatementSpy spy = new();
        using EFDataGridModel<TypesDb, TypesRow> model = NewOrderedModel(true, spy);
        using EFDataGridModel<TypesDb, TypesRow> byOffset = NewOrderedModel(false, null);
        List<int> read = await ReadByPages(model);
        List<int> expected = await ReadByPages(byOffset);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(expected));
            Assert.That(spy.Statements.Skip(1).Where(s => s.Contains("OFFSET")), Is.Empty);
        });
    }

    [TestCase(true, "zeta")]
    [TestCase(false, null)]
    public async Task ASearchBeyondTheRowsReadIsOneReadTest(bool asc, string? value)
    {
        StatementSpy spy = new();
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, spy);
        model.SetSortedColumn("Text", asc);
        int row = await model.SearchOnSortedColumnAsync(value);
        Assert.Multiple(() =>
        {
            Assert.That(row, Is.GreaterThan(Page));
            Assert.That(model.GetItem(row).Text, Is.EqualTo(value));
            Assert.That(spy.Statements, Has.Count.EqualTo(4),
                "how the database sorts the column, the first page, the count of the rows before it, the read up to it");
        });
    }

    // A Windows collation sets the apostrophes, the hyphens and the dashes aside; a SQL collation on a varchar and a binary one do not
    [Test]
    public async Task EveryNameIsFoundTest([Values("Name", "WindowsName", "SqlCollationName", "BinaryName")] string column, [Values] bool asc)
    {
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true);
        model.SetSortedColumn(column, asc);
        await ReadByPages(model);
        List<string> missed = [];
        foreach (string name in model.GetDataView().Select(r => r.Name).ToList())
        {
            int row = await model.SearchOnSortedColumnAsync(name);
            if (row < 0 || model.GetItem(row).Name != name)
                missed.Add(name);
        }
        Assert.That(missed, Is.Empty);
    }

    [Test]
    public async Task ANameBeyondTheRowsReadIsFoundTest([Values("Name", "WindowsName", "SqlCollationName", "BinaryName")] string column,
        [Values] bool asc, [Values("o'brien c", "co-op k", "dangelo q")] string name)
    {
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true);
        model.SetSortedColumn(column, asc);
        int row = await model.SearchOnSortedColumnAsync(name);
        Assert.That(row, Is.Not.Negative);
        Assert.That(model.GetItem(row).Name, Is.EqualTo(name));
    }

    [Test]
    public async Task ATextStoredAsANumberIsFoundTest()
    {
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true);
        model.SetSortedColumn("NumberText", true);
        await ReadByPages(model);
        int row = await model.SearchOnSortedColumnAsync("7");
        Assert.That(model.GetItem(row).NumberText, Is.EqualTo("7"));
    }

    [Test]
    public async Task ATextTheConverterRefusesIsSearchedInMemoryTest([Values("NumberText", "EnumText")] string column)
    {
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true);
        model.SetSortedColumn(column, true);
        Assert.That(await model.SearchOnSortedColumnAsync("zz"), Is.LessThan(0));
    }

    // Memory sorts by the database's key again before its own
    [Test]
    public async Task ASortInMemoryKeepsTheDatabasesOrderOfTextTest([Values("Name", "WindowsName", "SqlCollationName", "BinaryName")] string column)
    {
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true);
        using EFDataGridModel<TypesDb, TypesRow> inDatabase = NewModel(true);
        model.AddColumn("InMemory", new Column<TypesRow, int>("InMemory"), r => -r.Id);
        model.SetSortedColumns([new(column, true), new("InMemory", true)]);
        inDatabase.SetSortedColumn(column, true);
        Assert.That(await ReadByPages(model), Is.EqualTo(await ReadByPages(inDatabase)));
    }

    [Test]
    public async Task AHostsComparerIsUsedAsItIsTest()
    {
        List<object> compared = [];
        StatementSpy spy = new();
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, spy, comparer: Comparer<object>.Create((x, y) =>
        {
            compared.Add(x);
            return string.Compare((string)x, (string)y, StringComparison.CurrentCulture);
        }));
        model.SetSortedColumn("Name", true);
        await ReadByPages(model);
        int statements = spy.Statements.Count;
        await model.SearchOnSortedColumnAsync("d'angelo c");
        Assert.Multiple(() =>
        {
            Assert.That(compared, Has.Some.Contains("'").Or.Some.Contains("-"));
            Assert.That(spy.Statements, Has.Count.EqualTo(statements), "the database is not asked how it sorts the column");
        });
    }
}
