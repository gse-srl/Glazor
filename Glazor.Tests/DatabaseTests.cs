using Glazor.EntityFrameworkCore;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace Glazor.Tests;

/// <summary>
/// The EF models on a database whose types, collations and place for nulls SQLite does not have: keyset paging, the search on
/// the sorted column, the sorts in memory and the filters follow the database. Skipped unless the environment variable a
/// subclass names holds the connection string of a server the tests may create a database on.
/// </summary>
public abstract class DatabaseTests
{
    protected const int RowCount = 240;
    protected const int Page = 10;

    private string? _connectionString;
    private DbContextOptions<TypesDb> _options = null!;

    /// <summary>The environment variable with the server's connection string.</summary>
    protected abstract string ServerVariable { get; }

    /// <summary>Whether the database puts nulls last going up.</summary>
    protected abstract bool NullsLast { get; }

    protected virtual bool StoresNaN => true;

    /// <summary>A column whose values do not equal the parameter they are sent as: the rows are right, read by offset.</summary>
    protected virtual string? PagesByOffset => null;

    protected abstract string ConnectionString(string server, string database);

    protected abstract void Use(DbContextOptionsBuilder<TypesDb> builder, string connectionString);

    protected abstract void Configure(ModelBuilder modelBuilder);

    protected TypesDb NewContext() => new(_options, Configure);

    public enum Status { Open, Held, Closed }

    public sealed class TypesRow
    {
        public int Id { get; set; }
        public string? CText { get; set; }
        public string? IcuText { get; set; }
        public string? NoCaseText { get; set; }
        public string FixedText { get; set; } = "";
        public byte Byte { get; set; }
        public short Short { get; set; }
        public long? Long { get; set; }
        public float? Float { get; set; }
        public float? ShortFloat { get; set; }
        public float? FloatAsDouble { get; set; }
        public float? FloatAsDecimal { get; set; }
        public double? Double { get; set; }
        public double PlainDouble { get; set; }
        public decimal? Decimal { get; set; }
        public DateTime? Utc { get; set; }
        public DateTime? Local { get; set; }
        public DateTime? UtcConverted { get; set; }
        public DateTime? DayOnly { get; set; }
        public DateTimeOffset? DateTimeOffset { get; set; }
        public DateTimeOffset? OffsetConverted { get; set; }
        public DateOnly? Date { get; set; }
        public TimeOnly Time { get; set; }
        public TimeSpan? Span { get; set; }
        public Guid? Guid { get; set; }
        public Guid Key { get; set; }
        public Status Status { get; set; }
        public Status? StatusByName { get; set; }
    }

    public sealed class TypesDb(DbContextOptions<TypesDb> options, Action<ModelBuilder> configure) : DbContext(options)
    {
        public DbSet<TypesRow> Rows => Set<TypesRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var row = modelBuilder.Entity<TypesRow>();
            row.Property(r => r.DayOnly).HasColumnType("date");
            row.Property(r => r.StatusByName).HasConversion<string>();
            row.Property(r => r.FloatAsDouble).HasConversion<double?>();
            // rounded: .NET 11 converts a float to a decimal with all its digits
            row.Property(r => r.FloatAsDecimal).HasConversion(v => Math.Round((decimal)v!.Value, 4), v => (float)v).HasPrecision(10, 4);
            // a host that saves other kinds and offsets than UTC converts them itself
            row.Property(r => r.UtcConverted).HasConversion(v => DateTime.SpecifyKind(v!.Value, DateTimeKind.Utc), v => v);
            row.Property(r => r.OffsetConverted).HasConversion(v => v!.Value.ToUniversalTime(), v => v);
            configure(modelBuilder);
        }
    }

    private sealed class Factory(DbContextOptions<TypesDb> options, Action<ModelBuilder> configure) : IDbContextFactory<TypesDb>
    {
        public TypesDb CreateDbContext() => new(options, configure);
    }

    protected sealed class StatementSpy : DbCommandInterceptor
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
        if (Environment.GetEnvironmentVariable(ServerVariable) is not { Length: > 0 } server)
        {
            Assert.Ignore(ServerVariable + " is not set");
            return;
        }
        // a name of its own: the two frameworks' runs may share the server
        _connectionString = ConnectionString(server, "glazor_tests_" + Guid.NewGuid().ToString("N"));
        _options = NewOptions(null);
        using TypesDb db = NewContext();
        db.Database.EnsureCreated();
        string?[] texts = ["alfa", "Alfa", "ALFA", "alfa ", "al-fa", "\u00e1lfa", "O'Brien", "OBrien", "a_b", "a-b", "ab", "zeta", "", null];
        DateTime day = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Random random = new(5);
        for (int i = 0; i < RowCount; i++)
        {
            bool isNull = i % 6 == 0;
            db.Rows.Add(new TypesRow
            {
                CText = texts[random.Next(texts.Length)],
                IcuText = texts[random.Next(texts.Length)],
                NoCaseText = texts[random.Next(texts.Length)],
                FixedText = texts[random.Next(texts.Length)] ?? "",
                Byte = (byte)random.Next(5),
                Short = (short)random.Next(-5, 5),
                Long = isNull ? null : random.Next(9),
                Float = isNull ? null : random.Next(20) / 7f,
                ShortFloat = isNull ? null : i % 13 == 0 && StoresNaN ? float.NaN : random.Next(20) / 10f,   // MySQL hands a float back with six digits
                FloatAsDouble = isNull ? null : random.Next(20) / 10f,
                FloatAsDecimal = isNull ? null : random.Next(20) / 10f,
                Double = isNull ? null : i % 11 == 0 && StoresNaN ? double.NaN : random.Next(20) / 7d,
                PlainDouble = i % 17 == 0 && StoresNaN ? double.NaN : random.Next(20) / 7d,
                Decimal = isNull ? null : random.Next(30_000) / 10_000m,
                Utc = isNull ? null : day.AddMicroseconds(random.Next(9) * 123_456L),
                Local = isNull ? null : DateTime.SpecifyKind(day, DateTimeKind.Unspecified).AddMicroseconds(random.Next(9) * 123_456L),
                DateTimeOffset = isNull ? null : new DateTimeOffset(day.AddHours(random.Next(5))),
                UtcConverted = isNull ? null : day.AddMicroseconds(random.Next(9) * 123_456L),
                DayOnly = isNull ? null : day.AddDays(random.Next(9)),
                OffsetConverted = isNull ? null : new DateTimeOffset(day.AddHours(random.Next(5))),
                Date = isNull ? null : new DateOnly(2020, 1, 1).AddDays(random.Next(9)),
                Time = new TimeOnly(random.Next(5), 0).Add(TimeSpan.FromMicroseconds(random.Next(3))),
                Span = isNull ? null : TimeSpan.FromMicroseconds(random.Next(5) * 77),
                Guid = isNull ? null : Guid.NewGuid(),
                Key = Guid.NewGuid(),
                Status = (Status)random.Next(3),
                StatusByName = isNull ? null : (Status)random.Next(3),
            });
        }
        db.SaveChanges();
    }

    [OneTimeTearDown]
    public void DropDatabase()
    {
        if (_connectionString == null)
            return;
        using TypesDb db = NewContext();
        db.Database.EnsureDeleted();
    }

    private DbContextOptions<TypesDb> NewOptions(StatementSpy? spy)
    {
        DbContextOptionsBuilder<TypesDb> builder = new();
        Use(builder, _connectionString!);
        if (spy != null)
            builder.AddInterceptors(spy);
        return builder.Options;
    }

    protected EFDataGridModel<TypesDb, TypesRow> NewModel(bool keyset, StatementSpy? spy = null, bool guidKey = false,
        Func<TypesDb, IQueryable<TypesRow>>? baseQuery = null, int page = Page, bool editable = false)
    {
        Factory factory = new(spy == null ? _options : NewOptions(spy), Configure);
        EFDataGridModel<TypesDb, TypesRow> model = editable ? new EditableEFDataGridModel<TypesDb, TypesRow>()
        {
            DbContextFactory = factory,
            BaseQueryFn = (db, _) => db.Rows.AsNoTracking(),
            ItemKeyExpr = r => r.Id,
            MinRowsToRead = page,
        } : new()
        {
            DbContextFactory = factory,
            BaseQueryFn = (db, _) => baseQuery != null ? baseQuery(db) : db.Rows.AsNoTracking(),
            ItemKeyExpr = guidKey ? r => r.Key : r => r.Id,
            MinRowsToRead = page,
            KeysetPaging = keyset,
        };
        model.AddEFColumn("CText", new Column<TypesRow, string?>("CText"), r => r.CText);
        model.AddEFColumn("IcuText", new Column<TypesRow, string?>("IcuText"), r => r.IcuText);
        model.AddEFColumn("NoCaseText", new Column<TypesRow, string?>("NoCaseText"), r => r.NoCaseText);
        model.AddEFColumn("FixedText", new Column<TypesRow, string>("FixedText"), r => r.FixedText);
        model.AddEFColumn("Byte", new Column<TypesRow, byte>("Byte"), r => r.Byte);
        model.AddEFColumn("Short", new Column<TypesRow, short>("Short"), r => r.Short);
        model.AddEFColumn("Long", new Column<TypesRow, long?>("Long"), r => r.Long);
        model.AddEFColumn("Float", new Column<TypesRow, float?>("Float"), r => r.Float);
        model.AddEFColumn("ShortFloat", new Column<TypesRow, float?>("ShortFloat"), r => r.ShortFloat);
        model.AddEFColumn("FloatAsDouble", new Column<TypesRow, float?>("FloatAsDouble"), r => r.FloatAsDouble);
        model.AddEFColumn("FloatAsDecimal", new Column<TypesRow, float?>("FloatAsDecimal"), r => r.FloatAsDecimal);
        model.AddEFColumn("Double", new Column<TypesRow, double?>("Double"), r => r.Double);
        model.AddEFColumn("PlainDouble", new Column<TypesRow, double>("PlainDouble"), r => r.PlainDouble);
        model.AddEFColumn("Decimal", new Column<TypesRow, decimal?>("Decimal"), r => r.Decimal);
        model.AddEFColumn("Utc", new Column<TypesRow, DateTime?>("Utc"), r => r.Utc);
        model.AddEFColumn("Local", new Column<TypesRow, DateTime?>("Local"), r => r.Local);
        model.AddEFColumn("DateTimeOffset", new Column<TypesRow, DateTimeOffset?>("DateTimeOffset"), r => r.DateTimeOffset);
        model.AddEFColumn("UtcConverted", new Column<TypesRow, DateTime?>("UtcConverted"), r => r.UtcConverted);
        model.AddEFColumn("DayOnly", new Column<TypesRow, DateTime?>("DayOnly"), r => r.DayOnly);
        model.AddEFColumn("OffsetConverted", new Column<TypesRow, DateTimeOffset?>("OffsetConverted"), r => r.OffsetConverted);
        model.AddEFColumn("Date", new Column<TypesRow, DateOnly?>("Date"), r => r.Date);
        model.AddEFColumn("Time", new Column<TypesRow, TimeOnly>("Time"), r => r.Time);
        model.AddEFColumn("Span", new Column<TypesRow, TimeSpan?>("Span"), r => r.Span);
        model.AddEFColumn("Guid", new Column<TypesRow, Guid?>("Guid"), r => r.Guid);
        model.AddEFColumn("Status", new Column<TypesRow, Status>("Status"), r => r.Status);
        model.AddEFColumn("StatusByName", new Column<TypesRow, Status?>("StatusByName"), r => r.StatusByName);
        model.AddColumn("InMemoryLong", new Column<TypesRow, long?>("InMemoryLong"), r => r.Long);
        model.AddColumn("InMemoryDouble", new Column<TypesRow, double?>("InMemoryDouble"), r => r.Double);
        return model;
    }

    // Stops past twice the rows there are, where a page that starts too early would read on for good
    protected static async Task<List<int>> ReadByPages(EFDataGridModel<TypesDb, TypesRow> model)
    {
        while (!model.AllDataRead() && model.GetCurrentRowCount() < 2 * RowCount)
            await model.FetchRowsAsync(model.GetCurrentRowCount(), Page);
        return [.. model.GetDataView().Select(r => r.Id)];
    }

    [Test]
    public async Task EveryTypePagesAsByOffsetTest(
        [Values("CText", "IcuText", "NoCaseText", "FixedText", "Byte", "Short", "Long", "Float", "Double", "Decimal", "Utc", "Local",
            "DateTimeOffset", "Date", "Time", "Span", "Guid")] string column, [Values] bool asc)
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
            Assert.That(spy.Statements.Skip(1).Any(s => s.Contains("OFFSET")), Is.EqualTo(column == PagesByOffset), "OFFSET after the first page");
        });
    }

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
                "base query" => db => db.Rows.AsNoTracking().OrderByDescending(r => r.Utc).ThenBy(r => r.CText),
                "base query, Take" => db => db.Rows.AsNoTracking().OrderByDescending(r => r.Utc).Take(RowCount / 2),
                _ => null,
            };
            EFDataGridModel<TypesDb, TypesRow> res = NewModel(keyset, spy, guidKey: true, baseQuery);
            if (order == "several keys")
                res.SetSortedColumns([new("IcuText", false), new("Decimal", true)]);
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

    /// <summary>The search finds every value, null too, wherever the nulls are, over the rows read and beyond them.</summary>
    [Test]
    public async Task TheSearchFindsEveryValueTest([Values("Long", "Double", "Decimal", "Date", "Utc")] string column, [Values] bool asc,
        [Values(Page, RowCount)] int page)
    {
        using EFDataGridModel<TypesDb, TypesRow> all = NewModel(false, page: RowCount);
        int colIdx = all.GetColumnIndex(column);
        List<object?> missed = [];
        foreach (object? value in all.GetDataView().Select(r => all.GetValue(r, colIdx)).Distinct().ToList())
        {
            using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, page: page);
            model.SetSortedColumn(column, asc);
            int row = await model.SearchOnSortedColumnAsync(value);
            if (row < 0 || !Equals(model.GetValue(model.GetItem(row), colIdx), value))
                missed.Add(value ?? "null");
        }
        Assert.That(missed, Is.Empty);
    }

    [Test]
    public async Task ASearchBeyondTheRowsReadIsOneReadTest([Values] bool asc)
    {
        StatementSpy spy = new();
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, spy);
        model.SetSortedColumn("Long", asc);
        long value = asc ? 8 : 0;
        int row = await model.SearchOnSortedColumnAsync(value);
        Assert.Multiple(() =>
        {
            Assert.That(row, Is.GreaterThan(Page));
            Assert.That(model.GetItem(row).Long, Is.EqualTo(value));
            Assert.That(spy.Statements, Has.Count.EqualTo(3), "the first page, the count of the rows before it, the read up to it");
        });
    }

    /// <summary>A later key sorted in memory moves rows only among those the database leaves equal: its nulls stay where it put them.</summary>
    [Test]
    public async Task ALaterKeyInMemoryKeepsTheDatabaseOrderTest([Values("Decimal", "Double")] string column, [Values] bool asc)
    {
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true);
        using EFDataGridModel<TypesDb, TypesRow> byDatabase = NewModel(false);
        int colIdx = model.GetColumnIndex(column);
        model.SetSortedColumns([new(column, asc), new("InMemoryLong", true)]);
        byDatabase.SetSortedColumn(column, asc);
        await ReadByPages(model);
        await ReadByPages(byDatabase);
        Assert.That(model.GetDataView().Select(r => model.GetValue(r, colIdx)), Is.EqualTo(byDatabase.GetDataView().Select(r => model.GetValue(r, colIdx))));
    }

    /// <summary>A row posted with a null in the sorted column goes where the database puts nulls, and stays current.</summary>
    [Test]
    public async Task ARowPostedWithANullMovesToTheNullsTest([Values] bool asc)
    {
        using var model = (EditableEFDataGridModel<TypesDb, TypesRow>)NewModel(true, editable: true);
        model.SetSortedColumn("Long", asc);
        int index = await model.SearchOnSortedColumnAsync(4L);
        model.SetCurrentRow(index);
        TypesRow row = await model.EditAsync();
        using TypesDb db = NewContext();
        try
        {
            row.Long = null;
            await db.Rows.Where(r => r.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Long, (long?)null));
            await model.PostAsync();
            int current = model.GetCurrentRow();
            Assert.Multiple(() =>
            {
                Assert.That(model.GetItem(current).Id, Is.EqualTo(row.Id));
                Assert.That(model.GetItem(asc == NullsLast ? RowCount - 1 : 0).Long, Is.Null);
                Assert.That(current, asc == NullsLast ? Is.GreaterThan(index) : Is.LessThan(index));
            });
        }
        finally
        {
            await db.Rows.Where(r => r.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Long, (long?)4));
        }
    }

    /// <summary>The filters the database applies find the rows that <c>Includes</c> finds.</summary>
    [Test]
    public void AFilterPushedDownFindsTheRowsIncludesFindsTest(
        [Values("Status", "StatusByName", "Utc", "UtcConverted", "Local", "DayOnly", "DateTimeOffset", "OffsetConverted",
            "Date", "ShortFloat", "FloatAsDouble", "FloatAsDecimal", "Decimal", "NoCaseText")] string column, [Values] bool includeNull)
    {
        DateTime bound = new(2020, 1, 1, 0, 0, 0);
        AFilterDef def = column switch
        {
            "Status" => new EnumDef(typeof(Status), false) { Selected = [Status.Open, Status.Closed], IncludeNull = includeNull },
            "StatusByName" => new EnumDef(typeof(Status?), false) { Selected = [Status.Held], IncludeNull = includeNull },
            // as the dialog gives them: no kind, or the server's offset
            "Utc" or "UtcConverted" or "Local" => new DateDef<DateTime> { From = bound.AddMilliseconds(200), To = bound.AddMilliseconds(800), IncludeNull = includeNull },
            "DayOnly" => new DateDef<DateTime> { From = bound.AddDays(2), To = bound.AddDays(5).AddMilliseconds(1), IncludeNull = includeNull },
            "DateTimeOffset" or "OffsetConverted" => new DateDef<DateTimeOffset>
                { From = new DateTimeOffset(2020, 1, 1, 3, 0, 0, TimeSpan.FromHours(2)), To = new DateTimeOffset(2020, 1, 1, 5, 0, 0, TimeSpan.FromHours(2)), IncludeNull = includeNull },
            "Date" => new DateDef<DateOnly> { From = new(2020, 1, 3), To = new(2020, 1, 5), IncludeNull = includeNull },
            "ShortFloat" or "FloatAsDouble" or "FloatAsDecimal" => new NumberDef<float> { From = 0.3f, To = 1.1f, IncludeNull = includeNull },
            "Decimal" => new NumberDef<decimal> { From = 0.5m, To = 2.5m, IncludeNull = includeNull },
            _ => new DefaultDef { Value = "ALF", IncludeNull = includeNull },
        };
        using EFDataGridModel<TypesDb, TypesRow> all = NewModel(true, page: RowCount);
        int colIdx = all.GetColumnIndex(column);
        List<int> expected = [.. all.GetDataView().Where(r => def.Includes(all.GetValue(r, colIdx))).Select(r => r.Id)];
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, page: RowCount);
        model.ApplyFilters([new(column, def)]);
        Assert.That(expected, Has.Count.InRange(1, RowCount - 1));
        Assert.That(model.GetDataView().Select(r => r.Id), Is.EqualTo(expected));
    }

    /// <summary>NaN passes a filter as null does, whatever place the database gives it among the numbers.</summary>
    [Test]
    public void NaNPassesAFilterAsNullDoesTest([Values("Double", "ShortFloat", "PlainDouble")] string column, [Values] bool includeNull,
        [Values("from", "to", "both", "set")] string kind)
    {
        AFilterDef Def<T>() where T : struct, System.Numerics.INumber<T>
        {
            if (kind != "set")
                return new NumberDef<T> { From = kind == "to" ? null : T.CreateChecked(0.5), To = kind == "from" ? null : T.CreateChecked(1.5), IncludeNull = includeNull };
            EFDistinctDef<TypesDb, TypesRow, T?> set = new(false) { IncludeNull = includeNull };
            set.Selected.Add(T.One);
            return set;
        }
        AFilterDef def = column == "ShortFloat" ? Def<float>() : Def<double>();
        using EFDataGridModel<TypesDb, TypesRow> all = NewModel(true, page: RowCount);
        int colIdx = all.GetColumnIndex(column);
        List<int> expected = [.. all.GetDataView().Where(r => def.Includes(all.GetValue(r, colIdx))).Select(r => r.Id)];
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, page: RowCount);
        model.ApplyFilters([new(column, def)]);
        Assert.That(expected, Has.Count.InRange(1, RowCount - 1));
        Assert.That(model.GetDataView().Select(r => r.Id), Is.EqualTo(expected));
    }

    /// <summary>A number selected in a set finds its rows, whatever type the column stores it as.</summary>
    [Test]
    public void ANumberInASetFindsItsRowsTest([Values("ShortFloat", "FloatAsDouble", "FloatAsDecimal")] string column, [Values] bool includeNull)
    {
        using EFDataGridModel<TypesDb, TypesRow> all = NewModel(true, page: RowCount);
        int colIdx = all.GetColumnIndex(column);
        EFDistinctDef<TypesDb, TypesRow, float?> def = new(false) { IncludeNull = includeNull };
        foreach (float? value in all.GetDataView().Select(r => (float?)all.GetValue(r, colIdx)).Where(v => v > 0.5f).Distinct())
            def.Selected.Add(value);
        List<int> expected = [.. all.GetDataView().Where(r => def.Includes(all.GetValue(r, colIdx))).Select(r => r.Id)];
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, page: RowCount);
        model.ApplyFilters([new(column, def)]);
        Assert.That(expected, Has.Count.InRange(1, RowCount - 1));
        Assert.That(model.GetDataView().Select(r => r.Id), Is.EqualTo(expected));
    }

    /// <summary>A date bound with no kind filters a column the base query computes, and a row reloaded through that filter stays.</summary>
    [Test]
    public async Task ADateFilterOnAProjectedColumnTest([Values] bool withoutTimeZone)
    {
        DateTime from = new(2020, 1, 1);
        // the host's own bound beside the filter's
        DateTime since = new(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, baseQuery: db => db.Rows.AsNoTracking().Where(r => r.Utc >= since)
            .Select(r => new TypesRow { Id = r.Id, Utc = withoutTimeZone ? r.Local : r.Utc ?? r.UtcConverted }), page: RowCount);
        List<int> expected = [.. model.GetDataView().Where(r => r.Utc >= from.AddMilliseconds(200)).Select(r => r.Id)];
        model.ApplyFilters([new("Utc", new DateDef<DateTime> { From = from.AddMilliseconds(200) })]);
        List<int> read = [.. model.GetDataView().Select(r => r.Id)];
        bool stays = await model.ReloadItemAsync(0);
        Assert.Multiple(() =>
        {
            Assert.That(expected, Has.Count.InRange(1, RowCount - 1));
            Assert.That(read, Is.EqualTo(expected));
            Assert.That(stays, Is.True);
        });
    }

    /// <summary>A date searched beyond the rows read, with no kind or at another offset, is found in one read.</summary>
    [Test]
    public async Task ADateNotInUtcIsSearchedInOneReadTest([Values("Utc", "UtcConverted", "Local", "DateTimeOffset", "OffsetConverted")] string column)
    {
        StatementSpy spy = new();
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true, spy);
        object value = column.Contains("Offset") ? (object)new DateTimeOffset(2020, 1, 1, 6, 0, 0, TimeSpan.FromHours(2))
            : new DateTime(2020, 1, 1).AddMicroseconds(8 * 123_456L);
        model.SetSortedColumn(column, true);
        int row = await model.SearchOnSortedColumnAsync(value);
        Assert.Multiple(() =>
        {
            Assert.That(row, Is.GreaterThan(Page));
            Assert.That(model.GetValue(model.GetItem(row), model.GetColumnIndex(column)), Is.EqualTo(value));
            Assert.That(spy.Statements, Has.Count.EqualTo(3), "the first page, the count of the rows before it, the read up to it");
        });
    }

    /// <summary>A level of a tree sorted in memory has its nulls, and its NaN, where one the database sorts has them.</summary>
    [Test]
    public async Task ATreeLevelSortedInMemoryPutsNullsWhereTheDatabaseDoesTest([Values("Long", "Double")] string column, [Values] bool asc)
    {
        async Task<List<object?>> Read(string sorted)
        {
            using EFFolderModel<TypesDb, TypesRow> model = new()
            {
                DbContextFactory = new Factory(_options, Configure),
                RootsQueryFn = db => db.Rows.AsNoTracking(),
                ChildrenQueryFn = (db, _) => db.Rows.AsNoTracking().Where(r => false),
                IsFolderFn = _ => false,
                ItemKeyExpr = r => r.Id,
                MinRowsToRead = RowCount,
            };
            model.AddEFColumn("Long", new Column<TypesRow, long?>("Long"), r => r.Long);
            model.AddColumn("InMemoryLong", new Column<TypesRow, long?>("InMemoryLong"), r => r.Long);
            model.AddEFColumn("Double", new Column<TypesRow, double?>("Double"), r => r.Double);
            model.AddColumn("InMemoryDouble", new Column<TypesRow, double?>("InMemoryDouble"), r => r.Double);
            model.SetSortedColumn(sorted, asc);
            await model.FetchRowsAsync(0, RowCount);
            return [.. model.GetDataView().Select(r => model.GetValue(r, model.GetColumnIndex(sorted)))];
        }
        Assert.That(await Read("InMemory" + column), Is.EqualTo(await Read(column)));
    }

    /// <summary>A column sorted in memory puts nulls, and NaN, where the database puts those of its own columns.</summary>
    [Test]
    public async Task AColumnSortedInMemoryPutsNullsWhereTheDatabaseDoesTest([Values("Long", "Double")] string column, [Values] bool asc)
    {
        using EFDataGridModel<TypesDb, TypesRow> model = NewModel(true);
        using EFDataGridModel<TypesDb, TypesRow> byDatabase = NewModel(false);
        model.SetSortedColumn("InMemory" + column, asc);
        byDatabase.SetSortedColumn(column, asc);
        Assert.That(await ReadByPages(model), Is.EqualTo(await ReadByPages(byDatabase)));
    }
}
