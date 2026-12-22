using Glazor.EntityFrameworkCore;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Tests.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using System.Linq.Expressions;

namespace Glazor.Tests;

/// <summary>
/// <see cref="EFDataGridModel{TDbContext, TGridItem}.KeysetPaging"/> reads the rows paging by offset reads, in the same order,
/// with no <c>OFFSET</c> after the first page where the order allows it, and pages by offset where it does not.
/// </summary>
public class KeysetPagingTests
{
    private const int RowCount = 250;
    private const int Page = 10;

    private SqliteConnection _connection = null!;
    private DbContextOptions<MGADbContext> _options = null!;

    private sealed class StatementSpy : DbCommandInterceptor
    {
        public readonly List<string> Statements = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Statements.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Statements.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    [SetUp]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<MGADbContext>().UseSqlite(_connection).Options;
        using MGADbContext dbCtx = new(_options);
        dbCtx.Database.EnsureCreated();
        for (int i = 0; i < RowCount; i++)
        {
            dbCtx.MGAAdesione.Add(new MGAAdesione
            {
                NumeroPolizza = $"P{i % 4}",
                NumeroAdesione = (uint)(RowCount - i),
                Cognome = $"Cognome{i % 7}",
                Nome = $"Nome{i:D4}",
                CodiceFiscaleSocio = i % 5 == 0 ? null : $"CF{i % 11:D2}",
                DataNascita = new DateOnly(1980, 1, 1),
                DataInizio = i % 3 == 0 ? null : new DateOnly(2020, 1, 1).AddDays(i % 13),
                Tariffa = i % 2 == 0 ? MGAAdesione.TipoTariffa.Azienda : MGAAdesione.TipoTariffa.GruppoOmogeneo,
                Legame = MGAAdesione.TipoLegame.Titolare,
            });
        }
        dbCtx.SaveChanges();
    }

    [TearDown]
    public void TearDown() => _connection?.Dispose();

    private EFDataGridModel<MGADbContext, MGAAdesione> NewModel(bool keyset, bool readAll = false, StatementSpy? spy = null,
        Func<MGADbContext, IQueryable<MGAAdesione>>? baseQuery = null, Expression<Func<MGAAdesione, object>>? key = null, bool editable = false)
    {
        DbContextOptions<MGADbContext> options = spy == null ? _options
            : new DbContextOptionsBuilder<MGADbContext>().UseSqlite(_connection).AddInterceptors(spy).Options;
        EFDataGridModel<MGADbContext, MGAAdesione> model = editable
            ? new EditableEFDataGridModel<MGADbContext, MGAAdesione>()
            {
                DbContextFactory = new MockMGADbContextFactory(options),
                BaseQueryFn = (dbCtx, _) => baseQuery != null ? baseQuery(dbCtx) : dbCtx.MGAAdesione,
                ItemKeyExpr = key ?? (a => a.Id),
                MinRowsToRead = Page,
                ReadAll = readAll,
                KeysetPaging = keyset,
            }
            : new EFDataGridModel<MGADbContext, MGAAdesione>()
            {
                DbContextFactory = new MockMGADbContextFactory(options),
                BaseQueryFn = (dbCtx, _) => baseQuery != null ? baseQuery(dbCtx) : dbCtx.MGAAdesione,
                ItemKeyExpr = key ?? (a => a.Id),
                MinRowsToRead = Page,
                ReadAll = readAll,
                KeysetPaging = keyset,
            };
        model.AddEFColumn("Cognome", new Column<MGAAdesione, string>("Cognome"), a => a.Cognome);
        model.AddEFColumn("CodiceFiscale", new Column<MGAAdesione, string?>("Codice fiscale"), a => a.CodiceFiscaleSocio);
        model.AddEFColumn("DataInizio", new Column<MGAAdesione, DateOnly?>("Inizio"), a => a.DataInizio);
        model.AddEFColumn("NumeroAdesione", new Column<MGAAdesione, uint>("Numero") { Filterable = false }, a => a.NumeroAdesione);
        model.AddEFColumn("Tariffa", new Column<MGAAdesione, MGAAdesione.TipoTariffa?>("Tariffa"), a => a.Tariffa);
        model.AddEFColumn("Nominativo", new Column<MGAAdesione, string>("Nominativo"), a => a.Cognome + " " + a.Nome);
        return model;
    }

    // Page by page, as the grid reads on
    private static async Task<List<int>> ReadByPages(EFDataGridModel<MGADbContext, MGAAdesione> model)
    {
        while (!model.AllDataRead())
            await model.FetchRowsAsync(model.GetCurrentRowCount(), Page);
        return [.. model.GetDataView().Select(a => a.Id)];
    }

    private List<int> ReadInOneQuery(Action<EFDataGridModel<MGADbContext, MGAAdesione>> setUp,
        Func<MGADbContext, IQueryable<MGAAdesione>>? baseQuery = null, Expression<Func<MGAAdesione, object>>? key = null)
    {
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(false, readAll: true, baseQuery: baseQuery, key: key);
        setUp(model);
        return [.. model.GetDataView().Select(a => a.Id)];
    }

    [TestCase(null, true)]
    [TestCase("Cognome", true)]
    [TestCase("Cognome", false)]
    [TestCase("CodiceFiscale", true)]
    [TestCase("CodiceFiscale", false)]
    [TestCase("DataInizio", true)]
    [TestCase("DataInizio", false)]
    [TestCase("NumeroAdesione", false)]
    public async Task ReadsAfterTheLastRowTest(string? column, bool asc)
    {
        void SetUp(EFDataGridModel<MGADbContext, MGAAdesione> m)
        {
            if (column != null)
                m.SetSortedColumn(column, asc);
        }
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, spy: spy);
        SetUp(model);
        List<int> read = await ReadByPages(model);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(ReadInOneQuery(SetUp)), "the rows offset paging reads, in its order");
            Assert.That(spy.Statements, Has.Count.GreaterThan(RowCount / (Page + 1)));
            Assert.That(spy.Statements.Skip(1).Where(s => s.Contains("OFFSET")), Is.Empty, "no OFFSET after the first page");
        });
    }

    private static readonly Expression<Func<MGAAdesione, object>> CompositeKey = a => new { a.NumeroPolizza, a.Id };

    [Test]
    public async Task ReadsAfterTheLastRowUnderSeveralKeysAndACompositeKeyTest()
    {
        static void SetUp(EFDataGridModel<MGADbContext, MGAAdesione> m) =>
            m.SetSortedColumns([new("DataInizio", false), new("CodiceFiscale", true)]);
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, spy: spy, key: CompositeKey);
        SetUp(model);
        List<int> read = await ReadByPages(model);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(ReadInOneQuery(SetUp, key: CompositeKey)));
            Assert.That(spy.Statements.Skip(1).Where(s => s.Contains("OFFSET")), Is.Empty);
        });
    }

    // The next page starts after the last row the database returned, not after the last one the filter kept
    [Test]
    public async Task ReadsAfterTheLastRowUnderAFilterInMemoryTest()
    {
        static void SetUp(EFDataGridModel<MGADbContext, MGAAdesione> m)
        {
            m.AddColumn("Kept", new Column<MGAAdesione, string>("Kept, in memory"), a => a.Id % 3 == 0 ? "yes" : "no");
            m.ApplyFilters([new("Kept", new DefaultDef() { Value = "yes" })]);
            m.SetSortedColumn("Cognome", true);
        }
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, spy: spy);
        SetUp(model);
        List<int> read = await ReadByPages(model);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(ReadInOneQuery(SetUp)));
            Assert.That(spy.Statements.Skip(1).Where(s => s.Contains("OFFSET")), Is.Empty);
        });
    }

    [Test]
    public async Task ADeleteAheadOfTheRowsReadSkipsNoRowTest()
    {
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true);
        model.SetSortedColumn("Cognome", true);
        await model.FetchRowsAsync(0, Page);
        int first = model.GetItem(0).Id;
        using (MGADbContext dbCtx = new(_options))
        {
            dbCtx.MGAAdesione.Remove(dbCtx.MGAAdesione.Single(a => a.Id == first));
            dbCtx.SaveChanges();
        }
        List<int> read = await ReadByPages(model);
        Assert.That(read.Distinct().Count(), Is.EqualTo(RowCount), "every row once, the deleted one read before the delete");
    }

    // The last row read, deleted and reloaded, leaves the list; the next page still starts after it
    [TestCase(false)]
    [TestCase(true)]
    public async Task TheLastRowReadDeletedAndReloadedTest(bool editable)
    {
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, editable: editable);
        model.SetSortedColumn("DataInizio", false);
        await model.FetchRowsAsync(0, 3 * Page);
        int last = model.GetCurrentRowCount() - 1;
        int deleted = model.GetItem(last).Id;
        using (MGADbContext dbCtx = new(_options))
        {
            dbCtx.MGAAdesione.Remove(dbCtx.MGAAdesione.Single(a => a.Id == deleted));
            dbCtx.SaveChanges();
        }
        Assert.That(await model.ReloadItemAsync(last), Is.False);
        List<int> read = await ReadByPages(model);
        Assert.That(read, Is.EqualTo(ReadInOneQuery(m => m.SetSortedColumn("DataInizio", false))));
    }

    // A reload, or a sort, while rows are read starts again from the first row
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task AReloadWhileReadingStartsAgainTest(bool editable, bool sortAgain)
    {
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, editable: editable);
        model.SetSortedColumn("CodiceFiscale", true);
        await model.FetchRowsAsync(0, 3 * Page);
        model.SetCurrentRow(2 * Page);
        if (sortAgain)
            model.SetSortedColumn("CodiceFiscale", false);
        else
            model.ForceReload(true);
        List<int> read = await ReadByPages(model);
        Assert.That(read, Is.EqualTo(ReadInOneQuery(m => m.SetSortedColumn("CodiceFiscale", !sortAgain))));
    }

    [Test]
    public async Task OnByDefaultTest()
    {
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = new()
        {
            DbContextFactory = new MockMGADbContextFactory(new DbContextOptionsBuilder<MGADbContext>().UseSqlite(_connection).AddInterceptors(spy).Options),
            BaseQueryFn = (dbCtx, _) => dbCtx.MGAAdesione,
            ItemKeyExpr = a => a.Id,
            MinRowsToRead = Page,
        };
        List<int> read = await ReadByPages(model);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(ReadInOneQuery(_ => { })));
            Assert.That(spy.Statements.Skip(1).Where(s => s.Contains("OFFSET")), Is.Empty);
        });
    }

    // The search counts the rows before the value as the database orders them, nulls first going up
    [TestCase(true, "CF09")]
    [TestCase(true, "CF09a")]
    [TestCase(false, "CF01")]
    [TestCase(false, "CF01a")]
    public async Task SortedSearchBeyondTheRowsReadUnderNullsTest(bool asc, string value)
    {
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true);
        model.SetSortedColumn("CodiceFiscale", asc);
        _ = model.GetRowCount();
        using EFDataGridModel<MGADbContext, MGAAdesione> whole = NewModel(false, readAll: true);
        whole.SetSortedColumn("CodiceFiscale", asc);
        List<string?> all = [.. whole.GetDataView().Select(a => a.CodiceFiscaleSocio)];
        int before = asc ? all.Count(v => v == null || string.CompareOrdinal(v, value) < 0) : all.Count(v => v != null && string.CompareOrdinal(v, value) > 0);
        int res = await model.SearchOnSortedColumnAsync(value);
        if (all.Contains(value))
            Assert.That(model.GetItem(res).CodiceFiscaleSocio, Is.EqualTo(value));
        else
            Assert.That(~res, Is.EqualTo(before));
        Assert.That(model.GetCurrentRowCount(), Is.LessThan(RowCount), "read up to the value, not to the end");
    }

    // SQL Server keeps one plan for each statement text: a long read's must not serve the pages
    [TestCase(true)]
    [TestCase(false)]
    public async Task ALongReadHasAStatementOfItsOwnTest(bool keyset)
    {
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(keyset, spy: spy);
        model.SetSortedColumn("Cognome", true);
        foreach (int count in new[] { Page, Page, 10 * Page, Page })
            await model.FetchRowsAsync(model.GetCurrentRowCount(), count);
        string page = spy.Statements[^3], longRead = spy.Statements[^2];
        Assert.Multiple(() =>
        {
            Assert.That(longRead, Is.Not.EqualTo(page));
            Assert.That(spy.Statements[^1], Is.EqualTo(page), "the page after the long read");
        });
    }

    // Each value goes as a parameter: the pages after the first share one statement
    [Test]
    public async Task ThePagesShareOneStatementTest()
    {
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, spy: spy);
        model.SetSortedColumn("Cognome", true);
        await ReadByPages(model);
        Assert.That(spy.Statements.Skip(1).Distinct().Count(), Is.EqualTo(1));
    }

    // An enum and a computed EFProperty page by offset, as without the option
    [TestCase("Tariffa")]
    [TestCase("Nominativo")]
    public async Task PagesByOffsetWhereTheOrderDoesNotAllowItTest(string order)
    {
        void SetUp(EFDataGridModel<MGADbContext, MGAAdesione> m) => m.SetSortedColumn(order, true);
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, spy: spy);
        SetUp(model);
        List<int> read = await ReadByPages(model);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(ReadInOneQuery(SetUp)));
            Assert.That(spy.Statements.Skip(1).All(s => s.Contains("OFFSET")), Is.True);
        });
    }

    // The base query's own order pages by keyset on plain members, after any call that keeps the row; computed, on an enum or
    // followed by a Select it pages by offset. Either way the rows are those paging by offset reads, in its order.
    [TestCase("Cognome", true)]
    [TestCase("DataInizio desc, CodiceFiscale", true)]
    [TestCase("Where, DataInizio desc, AsNoTracking", true)]
    [TestCase("Cognome, Id desc", true)]
    [TestCase("Cognome + Nome", false)]
    [TestCase("Tariffa", false)]
    [TestCase("Cognome, Select", false)]
    public async Task TheBaseQueryOwnOrderTest(string order, bool byKeyset)
    {
        Func<MGADbContext, IQueryable<MGAAdesione>> baseQuery = order switch
        {
            "Cognome" => db => db.MGAAdesione.OrderBy(a => a.Cognome),
            "DataInizio desc, CodiceFiscale" => db => db.MGAAdesione.OrderByDescending(a => a.DataInizio).ThenBy(a => a.CodiceFiscaleSocio),
            "Where, DataInizio desc, AsNoTracking" => db => db.MGAAdesione.Where(a => a.Id % 2 == 0).OrderByDescending(a => a.DataInizio).AsNoTracking(),
            "Cognome, Id desc" => db => db.MGAAdesione.OrderBy(a => a.Cognome).ThenByDescending(a => a.Id),
            "Cognome + Nome" => db => db.MGAAdesione.OrderBy(a => a.Cognome + a.Nome),
            "Tariffa" => db => db.MGAAdesione.OrderBy(a => a.Tariffa),
            _ => db => db.MGAAdesione.OrderBy(a => a.Cognome).Select(a => a),
        };
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, spy: spy, baseQuery: baseQuery);
        using EFDataGridModel<MGADbContext, MGAAdesione> byOffset = NewModel(false, baseQuery: baseQuery);
        List<int> expected = await ReadByPages(byOffset);
        List<int> read = await ReadByPages(model);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(expected));
            Assert.That(spy.Statements.Skip(1).Count(s => s.Contains("OFFSET")), Is.EqualTo(byKeyset ? 0 : spy.Statements.Count - 1));
        });
    }

    // The key follows the base query's first OrderBy in its direction, as it follows a sort's first key
    [TestCase(false)]
    [TestCase(true)]
    public async Task TheKeyFollowsTheBaseQueryDirectionTest(bool keyset)
    {
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(keyset, baseQuery: db => db.MGAAdesione.OrderByDescending(a => a.Cognome));
        await ReadByPages(model);
        List<(string Cognome, int Id)> rows = [.. model.GetDataView().Select(a => (a.Cognome, a.Id))];
        Assert.That(rows.Zip(rows.Skip(1)).Where(p => p.First.Cognome == p.Second.Cognome).All(p => p.First.Id > p.Second.Id), Is.True,
            "rows that tie on Cognome come by key going down");
    }

    private sealed class ReorderingModel(string where) : EFDataGridModel<MGADbContext, MGAAdesione>
    {
        protected override IQueryable<MGAAdesione> RefineQueryBeforeExec(MGADbContext dbContext, bool singleItemReload, IQueryable<MGAAdesione> query) =>
            where == "RefineQueryBeforeExec" && !singleItemReload ? query.OrderByDescending(a => a.Id) : query;

        protected override IQueryable<MGAAdesione> CompleteQueryable(MGADbContext dbContext, IQueryable<MGAAdesione> query, ReadRequest request) =>
            where == "CompleteQueryable" ? base.CompleteQueryable(dbContext, query, request).OrderByDescending(a => a.Id) : base.CompleteQueryable(dbContext, query, request);
    }

    // An override that orders the query again pages by offset: the rows after the last one read are not the next page in its order
    [TestCase("RefineQueryBeforeExec")]
    [TestCase("CompleteQueryable")]
    public async Task AQueryOrderedAgainPagesByOffsetTest(string where)
    {
        StatementSpy spy = new();
        ReorderingModel NewReorderingModel(bool keyset, StatementSpy? statements) => new(where)
        {
            DbContextFactory = new MockMGADbContextFactory(statements == null ? _options
                : new DbContextOptionsBuilder<MGADbContext>().UseSqlite(_connection).AddInterceptors(statements).Options),
            BaseQueryFn = (dbCtx, _) => dbCtx.MGAAdesione,
            ItemKeyExpr = a => a.Id,
            MinRowsToRead = Page,
            KeysetPaging = keyset,
        };
        using ReorderingModel model = NewReorderingModel(true, spy);
        using ReorderingModel byOffset = NewReorderingModel(false, null);
        List<int> read = await ReadByPages(model);
        Assert.Multiple(async () =>
        {
            Assert.That(read, Is.EqualTo(await ReadByPages(byOffset)));
            Assert.That(spy.Statements.Skip(1).All(s => s.Contains("OFFSET")), Is.True);
        });
    }

    private class RefiningModel(string how) : EFDataGridModel<MGADbContext, MGAAdesione>
    {
        protected override IQueryable<MGAAdesione> RefineQueryBeforeExec(MGADbContext dbContext, bool singleItemReload, IQueryable<MGAAdesione> query) => how switch
        {
            "shortened" => query.Select(a => new MGAAdesione { Id = a.Id, Nome = a.Nome.Substring(0, 5) }),
            "left out" => query.Select(a => new MGAAdesione { Id = a.Id }),
            _ => query,
        };

        protected override IQueryable<MGAAdesione> CompleteQueryable(MGADbContext dbContext, IQueryable<MGAAdesione> query, ReadRequest request) => how switch
        {
            "ordered before the base" => base.CompleteQueryable(dbContext, query.OrderByDescending(a => a.Cognome), request),
            "ordered before the base by another type" => base.CompleteQueryable(dbContext, query.OrderByDescending(a => a.DataInizio), request),
            _ => base.CompleteQueryable(dbContext, query, request),
        };
    }

    private sealed class SoftRow
    {
        private string? _codice;

        public int Id { get; set; }
        public string? Codice { get => _codice ?? ""; set => _codice = value; }
    }

    // The rows do not carry the values the database orders by, so that the last row read is not where they say
    [TestCase("shortened", true)]
    [TestCase("shortened", false)]
    [TestCase("left out", true)]
    [TestCase("left out", false)]
    [TestCase("reversed", true)]
    [TestCase("reversed", false)]
    [TestCase("ordered before the base", true)]
    [TestCase("ordered before the base by another type", true)]
    public async Task AQueryTheRowsDoNotFollowPagesByOffsetTest(string how, bool asc)
    {
        RefiningModel NewRefiningModel(bool keyset) => new(how)
        {
            DbContextFactory = new MockMGADbContextFactory(_options),
            BaseQueryFn = (dbCtx, _) =>
            {
                IQueryable<MGAAdesione> query = asc ? dbCtx.MGAAdesione.OrderBy(a => a.Nome) : dbCtx.MGAAdesione.OrderByDescending(a => a.Nome);
                return how == "reversed" ? query.Reverse() : query;
            },
            ItemKeyExpr = a => a.Id,
            MinRowsToRead = Page,
            KeysetPaging = keyset,
        };
        using RefiningModel model = NewRefiningModel(true);
        using RefiningModel byOffset = NewRefiningModel(false);
        Assert.That(await ReadIds(model, a => a.Id), Is.EqualTo(await ReadIds(byOffset, a => a.Id)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AGetterThatChangesTheValuePagesByOffsetTest(bool asc)
    {
        EFDataGridModel<MGADbContext, SoftRow> NewSoftModel(bool keyset)
        {
            EFDataGridModel<MGADbContext, SoftRow> res = new()
            {
                DbContextFactory = new MockMGADbContextFactory(_options),
                BaseQueryFn = (dbCtx, _) => dbCtx.MGAAdesione.Select(a => new SoftRow { Id = a.Id, Codice = a.CodiceFiscaleSocio }),
                ItemKeyExpr = r => r.Id,
                MinRowsToRead = Page,
                KeysetPaging = keyset,
            };
            res.AddEFColumn("Codice", new Column<SoftRow, string?>("Codice"), r => r.Codice);
            res.SetSortedColumn("Codice", asc);
            return res;
        }
        using EFDataGridModel<MGADbContext, SoftRow> model = NewSoftModel(true);
        using EFDataGridModel<MGADbContext, SoftRow> byOffset = NewSoftModel(false);
        Assert.That(await ReadIds(model, r => r.Id), Is.EqualTo(await ReadIds(byOffset, r => r.Id)));
    }

    // Stops past twice the rows there are, where a page that starts too early would read on for good
    private static async Task<List<int>> ReadIds<T>(EFDataGridModel<MGADbContext, T> model, Func<T, int> id) where T : class
    {
        while (!model.AllDataRead() && model.GetCurrentRowCount() < 2 * RowCount)
            await model.FetchRowsAsync(model.GetCurrentRowCount(), Page);
        return [.. model.GetDataView().Select(id)];
    }

    // The last row read, deleted by another user, is no longer there to start from: the page is right all the same
    [Test]
    public async Task TheLastRowReadDeletedByAnotherUserTest()
    {
        StatementSpy spy = new();
        using EFDataGridModel<MGADbContext, MGAAdesione> model = NewModel(true, spy: spy);
        model.SetSortedColumn("Cognome", true);
        await model.FetchRowsAsync(0, Page);
        int last = model.GetItem(model.GetCurrentRowCount() - 1).Id;
        using (MGADbContext dbCtx = new(_options))
        {
            dbCtx.MGAAdesione.Remove(dbCtx.MGAAdesione.Single(a => a.Id == last));
            dbCtx.SaveChanges();
        }
        List<int> read = await ReadByPages(model);
        Assert.Multiple(() =>
        {
            Assert.That(read, Is.Unique.And.Count.EqualTo(RowCount), "every row once, the deleted one read before the delete");
            Assert.That(spy.Statements.Skip(1).Where(s => s.Contains("OFFSET")), Is.Empty);
        });
    }

    public sealed class GuidRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
    }

    public sealed class GuidDb(DbContextOptions<GuidDb> options) : DbContext(options)
    {
        public DbSet<GuidRow> Rows => Set<GuidRow>();
    }

    private sealed class GuidFactory(DbContextOptions<GuidDb> options) : IDbContextFactory<GuidDb>
    {
        public GuidDb CreateDbContext() => new(options);
    }

    [Test]
    public async Task ReadsAfterTheLastRowByAGuidKeyTest()
    {
        using SqliteConnection connection = new("Filename=:memory:");
        connection.Open();
        DbContextOptions<GuidDb> options = new DbContextOptionsBuilder<GuidDb>().UseSqlite(connection).Options;
        using (GuidDb db = new(options))
        {
            db.Database.EnsureCreated();
            for (int i = 0; i < 55; i++)
                db.Rows.Add(new GuidRow { Id = Guid.NewGuid(), Name = $"N{i}" });
            db.SaveChanges();
        }
        StatementSpy spy = new();
        using EFDataGridModel<GuidDb, GuidRow> paged = new()
        {
            DbContextFactory = new GuidFactory(new DbContextOptionsBuilder<GuidDb>().UseSqlite(connection).AddInterceptors(spy).Options),
            BaseQueryFn = (db, _) => db.Rows,
            ItemKeyExpr = r => r.Id,
            MinRowsToRead = Page,
            KeysetPaging = true,
        };
        while (!paged.AllDataRead())
            await paged.FetchRowsAsync(paged.GetCurrentRowCount(), Page);
        List<Guid> expected;
        using (GuidDb db = new(options))
            expected = [.. db.Rows.OrderBy(r => r.Id).Select(r => r.Id)];
        Assert.Multiple(() =>
        {
            Assert.That(paged.GetDataView().Select(r => r.Id), Is.EqualTo(expected));
            Assert.That(spy.Statements.Skip(1).Where(s => s.Contains("OFFSET")), Is.Empty);
        });
    }
}
