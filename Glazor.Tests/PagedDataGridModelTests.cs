using Bunit;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace Glazor.Tests;

/// <summary>
/// <see cref="PagedDataGridModel{TGridItem}"/> and its editable version over a source of the host's own: SQL written by hand on
/// SQLite, with no EF Core.
/// </summary>
public class PagedDataGridModelTests
{
    private const int RowCount = 400;

    public enum State { New, Paid, Sent }

    public sealed class Order
    {
        public int Id { get; set; }
        public string? Customer { get; set; }
        public int Qty { get; set; }
        public decimal? Price { get; set; }
        public State State { get; set; }
        public bool Urgent { get; set; }
        public DateTime? At { get; set; }
        public DateOnly Day { get; set; }
    }

    private const string Cs = "Data Source=paged-model-tests;Mode=Memory;Cache=Shared";
    private SqliteConnection _keep = null!;   // the database lasts while a connection is open
    private readonly List<PageRequest> _pages = [];
    private int _rowReads;

    [SetUp]
    public void CreateDatabase()
    {
        _keep = new(Cs);
        _keep.Open();
        Execute("CREATE TABLE Orders (Id INTEGER PRIMARY KEY, Customer TEXT, Qty INTEGER, Price REAL, State INTEGER, Urgent INTEGER, At TEXT, Day TEXT)");
        using SqliteTransaction transaction = _keep.BeginTransaction();
        for (int i = 1; i <= RowCount; i++)
        {
            Save(new Order
            {
                Id = i, Customer = i % 25 == 0 ? null : $"cust{i * 37 % 1000:D3}", Qty = i % 10, Price = i % 7 == 0 ? null : i % 20 + 0.5m,
                State = (State)(i % 3), Urgent = i % 2 == 0, At = i % 11 == 0 ? null : new DateTime(2026, 1, 1, 10, 0, 0).AddSeconds(i * 20),
                Day = new DateOnly(2026, 1, 1).AddDays(i % 30),
            }, transaction);
        }
        transaction.Commit();
        _pages.Clear();
        _rowReads = 0;
    }

    [TearDown]
    public void DropDatabase() => _keep.Dispose();

    // ---- the source

    private void Execute(string sql, params (string Name, object? Value)[] args)
    {
        using SqliteCommand command = _keep.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private void Save(Order o, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = _keep.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR REPLACE INTO Orders VALUES (@0, @1, @2, @3, @4, @5, @6, @7)";
        object?[] values = [o.Id, o.Customer, o.Qty, o.Price, (int)o.State, o.Urgent, o.At, o.Day];
        for (int i = 0; i < values.Length; i++)
            command.Parameters.AddWithValue("@" + i, ToDb(values[i]));
        command.ExecuteNonQuery();
    }

    private static object ToDb(object? value) => value switch
    {
        null => DBNull.Value,
        Enum e => Convert.ToInt32(e),
        decimal d => (double)d,
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => value,
    };

    private static async Task<List<Order>> QueryAsync(string sql, Dictionary<string, object?> args, CancellationToken ct)
    {
        await using SqliteConnection connection = new(Cs);
        await connection.OpenAsync(ct);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue("@" + name, ToDb(value));
        await using SqliteDataReader r = await command.ExecuteReaderAsync(ct);
        List<Order> rows = [];
        while (await r.ReadAsync(ct))
        {
            rows.Add(new Order
            {
                Id = r.GetInt32(0), Customer = r.IsDBNull(1) ? null : r.GetString(1), Qty = r.GetInt32(2), Price = r.IsDBNull(3) ? null : r.GetDecimal(3),
                State = (State)r.GetInt32(4), Urgent = r.GetBoolean(5), At = r.IsDBNull(6) ? null : r.GetDateTime(6), Day = DateOnly.Parse(r.GetString(7), CultureInfo.InvariantCulture),
            });
        }
        return rows;
    }

    // The shape of data-models.md's, over SQLite and without Dapper
    private static string Where(IReadOnlyDictionary<string, AFilterDef> filters, Dictionary<string, object?> args)
    {
        List<string> conditions = [];
        string Param(object? value)
        {
            string name = $"p{args.Count}";
            args.Add(name, value);
            return "@" + name;
        }
        foreach (var (column, filter) in filters)
        {
            (string condition, bool includeNull) = filter switch
            {
                DefaultDef text => (text.GetValue() is { } value ? $"{column} LIKE {Param((text.Contains ? "%" : "") + value + "%")}" : "1 = 1", text.IncludeNull),
                BoolDef flag => (flag.GetValue() is { } value ? $"{column} = {Param(value)}" : "1 = 1", flag.IncludeNull),
                IRangeDef range => (Between(column, range.GetBounds()), range.MustIncludeNull()),
                ISetDef set => (set.GetSelectedKeys() is { } keys ? $"{column} IN ({string.Join(", ", keys.Select(Param))})" : "1 = 1", set.MustIncludeNull()),
                _ => throw new NotSupportedException($"No SQL for a {filter.GetType().Name}"),
            };
            conditions.Add(includeNull ? $"({condition} OR {column} IS NULL)" : $"({condition} AND {column} IS NOT NULL)");
        }
        return conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions);

        string Between(string column, RangeBounds bounds) =>
            (bounds.From == null ? "1 = 1" : $"{column} >= {Param(bounds.From)}")
            + (bounds.End == null ? "" : $" AND {column} {(bounds.EndExcluded ? "<" : "<=")} {Param(bounds.End)}");
    }

    private async ValueTask<IReadOnlyList<Order>> ReadPageAsync(PageRequest request, CancellationToken ct)
    {
        _pages.Add(request);
        Dictionary<string, object?> args = [];
        string where = Where(request.Filters, args);
        string order = string.Join(", ", request.Sort.Select(k => $"{k.Name} {(k.Asc ? "ASC" : "DESC")}").Append("Id"));
        args.Add("count", request.Count);
        args.Add("skip", request.RowIndex);
        return await QueryAsync($"SELECT * FROM Orders{where} ORDER BY {order} LIMIT @count OFFSET @skip", args, ct);
    }

    private async ValueTask<Order?> ReadRowAsync(RowRequest<Order> request, CancellationToken ct)
    {
        _rowReads++;
        Dictionary<string, object?> args = [];
        string where = Where(request.Filters, args);
        args.Add("key", request.Key);
        return (await QueryAsync($"SELECT * FROM (SELECT * FROM Orders{where}) WHERE Id = @key", args, ct)).SingleOrDefault();
    }

    private static T WithColumns<T>(T model, string? inMemory = null) where T : AGridModel<Order>
    {
        void Add<V>(string name, System.Linq.Expressions.Expression<Func<Order, V>> value)
        {
            if (name == inMemory)
                model.AddColumn(name, new Column<Order, V>(name), value.Compile());
            else
                model.AddEFColumn(name, new Column<Order, V>(name), value);
        }
        Add("Id", o => o.Id);
        Add("Customer", o => o.Customer);
        Add("Qty", o => o.Qty);
        Add("Price", o => o.Price);
        Add("State", o => o.State);
        Add("Urgent", o => o.Urgent);
        Add("At", o => o.At);
        Add("Day", o => o.Day);
        return model;
    }

    private EditablePagedDataGridModel<Order> NewModel(string? inMemory = null, int maxPageSize = int.MaxValue, bool readAll = false) =>
        WithColumns(new EditablePagedDataGridModel<Order>
        {
            ReadPageFn = ReadPageAsync, ReadRowFn = ReadRowAsync, ItemKeyExpr = o => o.Id, MinRowsToRead = 50, MaxPageSize = maxPageSize, ReadAll = readAll,
        }, inMemory);

    private static async Task<List<Order>> AllRowsAsync(PagedDataGridModel<Order> model)
    {
        while (!model.AllDataRead())
            await model.FetchRowsAsync(model.GetCurrentRowCount(), 50);
        List<Order> rows = [];
        foreach (Order row in model.GetDataView())   // not a spread, which copies: the list may be on disk
            rows.Add(row);
        return rows;
    }

    private static List<Order> InMemory(IEnumerable<Order> rows, IReadOnlyDictionary<string, AFilterDef> filters, params SortedColumn[] sort)
    {
        DataGridModel<Order> model = WithColumns(new DataGridModel<Order>(rows.OrderBy(o => o.Id)));
        model.ApplyFilters(filters);
        model.SetSortedColumns(sort);
        return [.. model.GetDataView()];
    }

    private static Task<List<Order>> TableAsync() => QueryAsync("SELECT * FROM Orders ORDER BY Id", [], default);

    // ---- reading

    [Test]
    public async Task PagesAreReadAsTheyAreAskedForTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 20);
        Assert.Multiple(() =>
        {
            Assert.That(_pages.Select(p => (p.RowIndex, p.Count)), Is.EqualTo(new[] { (0, 50) }));
            Assert.That(model.GetRowCount(), Is.EqualTo(int.MaxValue), "not known yet");
        });
        List<Order> rows = await AllRowsAsync(model);
        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(o => o.Id), Is.EqualTo(Enumerable.Range(1, RowCount)));
            Assert.That(model.GetRowCount(), Is.EqualTo(RowCount));
        });
    }

    /// <summary>A source may add the rows to skip and those to give: with all the rows left asked for, the sum is still an int.</summary>
    [Test]
    public async Task AllTheRowsLeftAreAskedForWithinAnIntTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 20);
        await model.ReadAllDataAsync();
        Assert.Multiple(() =>
        {
            Assert.That(_pages[^1].RowIndex, Is.GreaterThan(0));
            Assert.That((long)_pages[^1].RowIndex + _pages[^1].Count, Is.EqualTo(int.MaxValue));
            Assert.That(model.GetRowCount(), Is.EqualTo(RowCount));
        });
    }

    /// <summary>
    /// The rows read past the budget go to disk, as on the EF models, come back when they are read again, edited ones too, and
    /// their files go when the model is disposed.
    /// </summary>
    [Test]
    public async Task RowsReadFarGoToDiskAndComeBackTest()
    {
        const int count = 3000;   // 32 chunks of 32 rows stay in memory
        Order[] source = [.. Enumerable.Range(0, count).Select(i => new Order { Id = i, Customer = $"cust{i}", Price = i / 4m, State = (State)(i % 3), At = new DateTime(2026, 1, 1).AddMinutes(i), Day = new DateOnly(2026, 1, 1).AddDays(i) })];
        string directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using (EditablePagedDataGridModel<Order> model = WithColumns(new EditablePagedDataGridModel<Order>
            {
                ReadPageFn = (request, _) => ValueTask.FromResult<IReadOnlyList<Order>>([.. source.Skip(request.RowIndex).Take(request.Count)]),
                ReadRowFn = (request, _) => ValueTask.FromResult<Order?>(source[(int)request.Key]),
                ItemKeyExpr = o => o.Id, MinRowsToRead = 32, SpillDirectory = directory,
            }))
            {
                await model.FetchRowsAsync(count - 1, 1);
                Assert.That(Directory.GetFiles(directory), Is.Not.Empty);
                Order first = model.GetItem(1);
                Assert.That(first, Is.Not.SameAs(source[1]), "read back from disk");
                Assert.That((first.Customer, first.Price, first.State, first.At, first.Day), Is.EqualTo((source[1].Customer, source[1].Price, source[1].State, source[1].At, source[1].Day)));
                model.SetCurrentRow(1);
                await model.EditAsync();
                source[1] = new Order { Id = 1, Customer = "edited" };
                await model.PostAsync();
                await model.FetchRowsAsync(count - 1, 1);
                Assert.That(model.GetItem(1).Customer, Is.EqualTo("edited"));
            }
            Assert.That(Directory.GetFiles(directory), Is.Empty);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task AHostsOwnListKeepsTheRowsInMemoryTest()
    {
        using PagedDataGridModel<Order> model = WithColumns(new PagedDataGridModel<Order>
        {
            ReadPageFn = ReadPageAsync, ReadRowFn = ReadRowAsync, ItemKeyExpr = o => o.Id, MinRowsToRead = 50,
            CreateItemsListFn = size => ValueTask.FromResult<ISortableList<Order>>(new SortableList<Order>(size)),
        });
        Assert.That(await AllRowsAsync(model), Has.Count.EqualTo(RowCount));
        Assert.That(model.RequiresFetch(), Is.False, "nothing left to read, nor on disk");
    }

    [Test]
    public async Task ACappedPageIsAskedForMoreThanOnceTest([Values] bool readAll)
    {
        using var model = NewModel(maxPageSize: 30, readAll: readAll);
        await model.FetchRowsAsync(0, 20);
        if (!readAll)
            Assert.That(_pages.Select(p => (p.RowIndex, p.Count)), Is.EqualTo(new[] { (0, 30), (30, 20) }));
        Assert.That((await AllRowsAsync(model)).Select(o => o.Id), Is.EqualTo(Enumerable.Range(1, RowCount)));
        Assert.That(_pages.Select(p => p.Count), Is.All.LessThanOrEqualTo(30));
    }

    [Test]
    public void AFunctionThatIgnoresCountIsRefusedTest()
    {
        using PagedDataGridModel<Order> model = WithColumns(new PagedDataGridModel<Order>
        {
            ReadPageFn = async (_, ct) => await QueryAsync("SELECT * FROM Orders", [], ct), ReadRowFn = ReadRowAsync, ItemKeyExpr = o => o.Id, MinRowsToRead = 50,
        });
        Assert.That(async () => await model.FetchRowsAsync(0, 20), Throws.InvalidOperationException.With.Message.Contains("ReadPageFn"));
    }

    [Test]
    public void TheFetchsTokenReachesTheFunctionTest()
    {
        using CancellationTokenSource cts = new();
        using PagedDataGridModel<Order> model = WithColumns(new PagedDataGridModel<Order>
        {
            ReadPageFn = async (_, ct) =>
            {
                cts.Cancel();
                await Task.Delay(Timeout.Infinite, ct);
                return [];
            },
            ReadRowFn = ReadRowAsync, ItemKeyExpr = o => o.Id,
        });
        Assert.That(async () => await model.FetchRowsAsync(0, 20, cts.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public async Task WhatAFunctionThrowsReachesTheCallerTest()
    {
        bool down = true;
        using PagedDataGridModel<Order> model = WithColumns(new PagedDataGridModel<Order>
        {
            ReadPageFn = (request, ct) => down ? throw new TimeoutException("page") : ReadPageAsync(request, ct),
            ReadRowFn = (_, _) => throw new TimeoutException("row"), ItemKeyExpr = o => o.Id,
        });
        Assert.That(() => model.GetCurrentRowCount(), Throws.TypeOf<TimeoutException>().With.Message.EqualTo("page"));   // the getter, which blocks
        Assert.That(async () => await model.FetchRowsAsync(0, 20), Throws.TypeOf<TimeoutException>().With.Message.EqualTo("page"));
        down = false;
        await model.FetchRowsAsync(0, 20);
        Assert.That(async () => await model.ReloadItemAsync(0), Throws.TypeOf<TimeoutException>().With.Message.EqualTo("row"));
    }

    // ---- sort and filters

    [Test]
    public async Task TheSourceSortsItsColumnsAndMemoryTheOthersTest()
    {
        using var model = NewModel(inMemory: "Qty");
        model.SetSortedColumns([new("State", true), new("Qty", false)]);
        List<Order> rows = await AllRowsAsync(model);
        Assert.Multiple(() =>
        {
            Assert.That(_pages[^1].Sort, Is.EqualTo(new SortedColumn[] { new("State", true) }));
            Assert.That(rows.Select(o => o.Id), Is.EqualTo(rows.OrderBy(o => o.State).ThenByDescending(o => o.Qty).ThenBy(o => o.Id).Select(o => o.Id)));
        });
        _pages.Clear();
        model.SetSortedColumn("Customer", false);
        rows = await AllRowsAsync(model);
        Assert.That(rows.Select(o => o.Customer), Is.EqualTo((await TableAsync()).OrderByDescending(o => o.Customer).Select(o => o.Customer)));
    }

    private static IEnumerable<TestCaseData> Filters()
    {
        TestCaseData Case(string name, string column, AFilterDef filter) => new TestCaseData(column, filter).SetArgDisplayNames(name);
        DateTime at = new(2026, 1, 1, 10, 30, 0);
        yield return Case("text", "Customer", new DefaultDef { Value = "T1" });
        yield return Case("text from the start, no null", "Customer", new DefaultDef { Value = "cust2", Contains = false, IncludeNull = false });
        yield return Case("only not null", "Customer", new DefaultDef { IncludeNull = false });
        yield return Case("int range", "Qty", new NumberDef<int> { From = 3, To = 6 });
        yield return Case("int from", "Qty", new NumberDef<int> { From = 8 });
        yield return Case("decimal range or null", "Price", new NumberDef<decimal> { From = 3, To = 9.5m });
        yield return Case("decimal range, no null", "Price", new NumberDef<decimal> { To = 9.5m, IncludeNull = false });
        yield return Case("to the minute, all of it", "At", new DateDef<DateTime> { From = at, To = at.AddMinutes(5), IncludeNull = false });
        yield return Case("days", "Day", new DateDef<DateOnly> { From = new(2026, 1, 5), To = new(2026, 1, 9) });
        yield return Case("bool", "Urgent", new BoolDef { Value = BoolDef.BoolValue.True });
        yield return Case("enum", "State", new EnumDef(typeof(State), false) { Selected = [State.New, State.Sent] });
        yield return Case("set", "Customer", new SetDef<string>(false) { AllValues = ["cust037", "cust074", "cust111"], Selected = { "cust037", "cust111" } });
        yield return Case("whole set, no null", "Customer", new ListDistinctDef<Order, string>(startFull: true) { ItemsFn = () => [], ValueFn = o => o.Customer, IncludeNull = false });
    }

    [TestCaseSource(nameof(Filters))]
    public async Task ASourceFiltersAsMemoryDoesTest(string column, AFilterDef filter)
    {
        List<Order> table = await TableAsync();
        Dictionary<string, AFilterDef> filters = new() { [column] = filter };
        List<int> expected = [.. InMemory(table, filters).Select(o => o.Id)];
        Assert.That(expected, Has.Count.InRange(1, RowCount - 1));
        using var model = NewModel();
        model.ApplyFilters(filters);
        Assert.That((await AllRowsAsync(model)).Select(o => o.Id), Is.EqualTo(expected));
        Assert.That(_pages[^1].Filters.Keys, Is.EqualTo(new[] { column }));
        using var inMemory = NewModel(inMemory: column);
        inMemory.ApplyFilters(filters);
        Assert.That((await AllRowsAsync(inMemory)).Select(o => o.Id), Is.EqualTo(expected), "the column filtered in memory");
        Assert.That(_pages[^1].Filters, Is.Empty);
    }

    [Test]
    public async Task AVoidFilterIsNotAskedOfTheSourceTest()
    {
        using var model = NewModel();
        model.ApplyFilters([new("Customer", new DefaultDef())]);
        await model.FetchRowsAsync(0, 20);
        Assert.That(_pages[^1].Filters, Is.Empty);
    }

    // ---- the current row

    [Test]
    public async Task TheCurrentRowFollowsItsRecordTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 20);
        model.SetCurrentRow(7);
        model.SetSortedColumn("Customer", false);
        await model.FetchRowsAsync(0, 0);
        Assert.That(model.GetCurrentItem()!.Id, Is.EqualTo(8));
        _pages.Clear();
        model.ApplyFilters([new("Qty", new NumberDef<int> { From = 1, To = 2 })]);   // the row has 8
        await model.FetchRowsAsync(0, 0);
        Assert.That(_pages, Has.Count.LessThanOrEqualTo(2), "a row the filter excludes is not looked for to the end");
    }

    [TestCase("cust999", true, false)]
    [TestCase("cust999", false, false)]
    [TestCase(null, true, false)]
    [TestCase("cust999", true, true)]
    [TestCase(null, true, true)]
    public async Task TheSearchFindsARowFarDownTest(string? value, bool asc, bool nullsLast)
    {
        using PagedDataGridModel<Order> model = WithColumns(new PagedDataGridModel<Order>
        {
            ReadPageFn = async (request, ct) => await QueryAsync($"SELECT * FROM Orders ORDER BY Customer {(asc ? "ASC" : "DESC")} NULLS {(asc == nullsLast ? "LAST" : "FIRST")}, Id"
                + $" LIMIT {request.Count} OFFSET {request.RowIndex}", [], ct),
            ReadRowFn = ReadRowAsync, ItemKeyExpr = o => o.Id, MinRowsToRead = 50, NullsLast = nullsLast,
        });
        Execute("UPDATE Orders SET Customer = 'cust999' WHERE Id = 200");
        model.SetSortedColumn("Customer", asc);
        int row = await model.SearchOnSortedColumnAsync(value);
        Assert.That(row, Is.Not.Negative);
        Assert.That(model.GetItem(row).Customer, Is.EqualTo(value));
    }

    public sealed record Measure(int Id, double? Value);

    /// <summary>NaN goes over the numbers with NullsLast, as PostgreSQL puts it, under them without: for the search and for a sort in memory.</summary>
    [Test]
    public async Task NaNGoesWhereTheSourcePutsItTest([Values] bool nullsLast, [Values] bool asc)
    {
        List<double?> values = [.. Enumerable.Range(1, 20).Select(i => (double?)i)];
        IEnumerable<double?> nans = Enumerable.Repeat<double?>(double.NaN, 100), nulls = [null, null];
        values = nullsLast ? [.. values, .. nans, .. nulls] : [.. nulls, .. nans, .. values];
        if (!asc)
            values.Reverse();
        List<Measure> rows = [.. values.Select((v, i) => new Measure(i, v))];
        List<Measure> source = rows;
        using PagedDataGridModel<Measure> model = new()
        {
            ReadPageFn = (request, _) => ValueTask.FromResult<IReadOnlyList<Measure>>([.. source.Skip(request.RowIndex).Take(request.Count)]),
            ReadRowFn = (request, _) => ValueTask.FromResult(rows.Find(m => m.Id.Equals(request.Key))), ItemKeyExpr = m => m.Id, NullsLast = nullsLast,
        };
        model.AddEFColumn("Value", new Column<Measure, double?>("Value"), m => m.Value);
        model.AddColumn("InMemory", new Column<Measure, double?>("InMemory"), m => m.Value);
        model.SetSortedColumn("Value", asc);
        int row = await model.SearchOnSortedColumnAsync(7.0);
        Assert.That(row, Is.Not.Negative);
        Assert.That(model.GetItem(row).Value, Is.EqualTo(7));
        source = [.. rows.OrderBy(m => m.Id * 7 % rows.Count)];   // in no order of the values
        model.SetSortedColumn("InMemory", asc);
        await model.ReadAllDataAsync();
        Assert.That(model.GetDataView().Select(m => m.Value), Is.EqualTo(values));
    }

    // ---- editing

    private async Task<Order> EditAsync(EditablePagedDataGridModel<Order> model, int row, Action<Order> change)
    {
        model.SetCurrentRow(row);
        Order item = await model.EditAsync();
        change(item);
        Save(item);
        await model.PostAsync();
        return item;
    }

    [Test]
    public async Task APostPutsTheRowInItsPlaceTest()
    {
        using var model = NewModel();
        model.SetSortedColumn("Customer", true);
        await model.FetchRowsAsync(0, 50);
        Order edited = await EditAsync(model, 30, o => o.Customer = "zzz");
        Assert.That(model.GetCurrentItem()!.Id, Is.EqualTo(edited.Id), "the current row follows it");
        List<Order> rows = await AllRowsAsync(model);
        Assert.That(rows[^1].Id, Is.EqualTo(edited.Id));
        Assert.That(rows.Select(o => o.Id).ToList(), Is.Unique.And.Count.EqualTo(RowCount));
    }

    [Test]
    public async Task APostThatMovesNothingReadsTheRowOnlyTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 50);
        _pages.Clear();
        await EditAsync(model, 30, o => o.Customer = "zzz");
        Assert.That(_pages, Is.Empty);
        Assert.That(model.GetItem(30).Customer, Is.EqualTo("zzz"));
    }

    /// <summary>The row stays shown, and the next page neither skips a row nor reads one twice.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ARowEditedOutOfTheFilterStaysShownTest(bool byKeyAlone)
    {
        using EditablePagedDataGridModel<Order> model = WithColumns(new EditablePagedDataGridModel<Order>
        {
            ReadPageFn = ReadPageAsync, ItemKeyExpr = o => o.Id, MinRowsToRead = 50,
            ReadRowFn = byKeyAlone ? async (request, ct) => await ReadRowAsync(new() { Key = request.Key, Filters = new Dictionary<string, AFilterDef>() }, ct) is { } row && request.Admits(row) ? row : null
                : ReadRowAsync,
        });
        model.ApplyFilters([new("Qty", new NumberDef<int> { From = 2, To = 7 })]);
        await model.FetchRowsAsync(0, 40);
        List<int> expected = [.. InMemory(await TableAsync(), model.GetFilters()).Select(o => o.Id)];
        Order edited = await EditAsync(model, 5, o => o.Qty = 9);
        Assert.That(model.GetItem(5).Id, Is.EqualTo(edited.Id));
        Assert.That((await AllRowsAsync(model)).Select(o => o.Id), Is.EqualTo(expected));
        model.ForceReload(true);
        Assert.That((await AllRowsAsync(model)).Select(o => o.Id), Is.EqualTo(expected.Where(id => id != edited.Id)), "until the next query");
    }

    [Test]
    public async Task ACancelledEditReadsTheRowAgainTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 20);
        model.SetCurrentRow(3);
        string? before = model.GetCurrentItem()!.Customer;
        (await model.EditAsync()).Customer = "typed";
        await model.CancelAsync();
        Assert.That(model.GetItem(3).Customer, Is.EqualTo(before));
        Assert.That(_rowReads, Is.EqualTo(1));
    }

    [Test]
    public async Task AnInsertedRowIsFoundWhereItGoesTest()
    {
        using var model = NewModel();
        model.SetSortedColumn("Customer", true);
        await model.FetchRowsAsync(0, 50);
        model.SetCurrentRow(20);
        Order added = await model.InsertAsync(new Order { Customer = "cust500x" }, afterCurrentRow: true);
        Assert.That(model.GetItem(21), Is.SameAs(added));
        added.Id = 5000;
        Save(added);
        await model.PostAsync();
        await model.FetchRowsAsync(0, 0);
        Assert.That(model.GetCurrentItem()!.Id, Is.EqualTo(5000));
        Assert.That((await AllRowsAsync(model)).Select(o => o.Id).ToList(), Is.Unique.And.Count.EqualTo(RowCount + 1));
    }

    [Test]
    public async Task ADeletedRowLeavesTheRowsReadTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 50);
        Execute("DELETE FROM Orders WHERE Id = 4");
        Assert.That(await model.ReloadItemAsync(3), Is.False);
        Assert.That((await AllRowsAsync(model)).Select(o => o.Id), Is.EqualTo(Enumerable.Range(1, RowCount).Where(i => i != 4)));
    }

    public sealed record OrderKey(State State, int Id);

    public sealed record InitKey
    {
        public State State { get; init; }
        public int Id { get; init; }
    }

    private static readonly System.Linq.Expressions.Expression<Func<Order, object>>[] compositeKeys =
    [
        o => new { o.State, o.Id }, o => new OrderKey(o.State, o.Id), o => new InitKey { State = o.State, Id = o.Id }, o => ValueTuple.Create(o.State, o.Id),
    ];

    /// <summary>Rows equal on a column sorted in memory follow the key member by member, in the sort's direction, whatever type holds it.</summary>
    [Test]
    public async Task EqualRowsFollowACompositeKeyTest([Range(0, 3)] int key, [Values] bool asc)
    {
        using PagedDataGridModel<Order> model = WithColumns(new PagedDataGridModel<Order>
        {
            ReadPageFn = ReadPageAsync, ReadRowFn = ReadRowAsync, ItemKeyExpr = compositeKeys[key], MinRowsToRead = 50,
        }, inMemory: "Qty");
        model.SetSortedColumn("Qty", asc);
        IEnumerable<Order> expected = (await TableAsync()).OrderBy(o => o.Qty).ThenBy(o => o.State).ThenBy(o => o.Id);
        Assert.That((await AllRowsAsync(model)).Select(o => o.Id), Is.EqualTo((asc ? expected : expected.Reverse()).Select(o => o.Id)));
    }

    private static IComparable InterfaceKey(Order o) => o.Id;

    [Test]
    public async Task AKeyTypedAsAnInterfaceIsTakenTest()
    {
        using PagedDataGridModel<Order> model = WithColumns(new PagedDataGridModel<Order>
        {
            ReadPageFn = ReadPageAsync, ReadRowFn = ReadRowAsync, ItemKeyExpr = o => InterfaceKey(o), MinRowsToRead = 50,
        });
        await model.FetchRowsAsync(0, 50);
        model.SetCurrentRow(7);
        model.SetSortedColumn("Customer", true);
        Assert.That(model.GetCurrentItem()!.Id, Is.EqualTo(8));
    }

    private static object UnorderedKey(Order o) => new { o.Id };

    /// <summary>A key that has no order of its own, nor members the expression shows, does not sort in memory, as on EFDataGridModel.</summary>
    [Test]
    public void AKeyThatCannotBeComparedThrowsAtASortInMemoryTest()
    {
        using PagedDataGridModel<Order> model = WithColumns(new PagedDataGridModel<Order>
        {
            ReadPageFn = ReadPageAsync, ReadRowFn = ReadRowAsync, ItemKeyExpr = o => UnorderedKey(o), MinRowsToRead = 50,
        }, inMemory: "Qty");
        model.SetSortedColumn("Qty", true);
        Exception e = Assert.ThrowsAsync<InvalidOperationException>(() => AllRowsAsync(model))!;
        Assert.That(e.GetBaseException().Message, Does.StartWith("ItemKeyExpr must be IComparable"));
    }

    // ---- in the grid

    private static readonly RenderFragment Columns = b =>
    {
        b.OpenComponent<GridColumn<Order, int>>(0);
        b.AddAttribute(1, "Label", "Id");
        b.AddAttribute(2, "Property", (Func<Order, int>)(o => o.Id));
        b.CloseComponent();
        b.OpenComponent<GridColumn<Order, string?>>(3);
        b.AddAttribute(4, "Label", "Customer");
        b.AddAttribute(5, "EFProperty", (System.Linq.Expressions.Expression<Func<Order, string?>>)(o => o.Customer));
        b.CloseComponent();
    };

    [Test]
    public async Task TheGridSortsPagesAndEditsInPlaceTest()
    {
        using BunitContext ctx = NewContext();
        using EditablePagedDataGridModel<Order> model = new() { ReadPageFn = ReadPageAsync, ReadRowFn = ReadRowAsync, ItemKeyExpr = o => o.Id, MinRowsToRead = 50 };
        var cut = ctx.Render<Grigliaria<Order>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 10)
            .Add(g => g.ChildContent, Columns).Add(g => g.EditMode, EditMode.Manual).Add(g => g.OnPost, async post =>
            {
                Save(post.Item);
                await model.PostAsync();
            }));
        await cut.InvokeAsync(() => cut.FindAll("th a").First(a => a.TextContent.Trim() == "Customer").Click());
        Assert.That(_pages[^1].Sort, Is.EqualTo(new SortedColumn[] { new("Customer", true) }));
        await cut.InvokeAsync(() => model.SetCurrentRow(120));
        cut.Render();
        string shown = model.GetCurrentItem()!.Customer!;
        Assert.That(cut.Markup, Does.Contain(shown));
        await cut.InvokeAsync(() => cut.Find("button.btnEditRow").Click());
        await cut.InvokeAsync(() => cut.FindAll("td.editing input")[0].ChangeAsync(new ChangeEventArgs { Value = "aaa" }));
        await cut.InvokeAsync(() => cut.Find("button.btnRowPost").Click());
        cut.Render();
        Assert.Multiple(() =>
        {
            Assert.That(model.IsEditPending(), Is.False);
            Assert.That(model.GetCurrentItem()!.Customer, Is.EqualTo("aaa"));
            Assert.That(cut.Markup, Does.Contain("aaa").And.Not.Contain(shown));
        });
    }
}
