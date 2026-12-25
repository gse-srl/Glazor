using Dapper;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Data.SqlClient;
using System.Reflection;

namespace Glazor.Tests;

/// <summary>
/// The sources for SQL Server that docs/data-models.md writes with Dapper, taken from the page, compiled as they are printed and
/// run, one under a <see cref="PagedDataGridModel{TGridItem}"/>, the other in its <see cref="PagedFolderModel{TGridItem}"/>: hosts
/// copy them, so what they read must be what the filters and the sort say.
/// Skipped unless the environment variable GLAZOR_SQLSERVER holds the connection string of a server the tests may create a
/// database on.
/// </summary>
public class DapperSampleTests
{
    public enum State { New, Paid, Sent, Lost }

    public sealed class Order
    {
        public int Id { get; set; }
        public string? Customer { get; set; }
        public string Country { get; set; } = "";
        public bool Urgent { get; set; }
        public State State { get; set; }
        public int Quantity { get; set; }
        public decimal? Price { get; set; }
        public double Weight { get; set; }
        public DateTime At { get; set; }
        public DateTime Seen { get; set; }
    }

    public sealed class Folder
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; } = "";
        public bool IsFolder { get; set; }
    }

    private const int RowCount = 600;

    private const string Usings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Text.Json;
        global using System.Text.RegularExpressions;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Dapper;
        global using Glazor.Grds;
        global using Glazor.Grds.Filters;
        global using Glazor.Grds.Mdls;
        global using Microsoft.Data.SqlClient;
        global using Folder = Glazor.Tests.DapperSampleTests.Folder;
        global using Order = Glazor.Tests.DapperSampleTests.Order;
        """;

    private string _server = "", _database = "", _connectionString = "";
    private Func<PageRequest, CancellationToken, ValueTask<IReadOnlyList<Order>>> _readPage = null!;
    private Func<RowRequest<Order>, CancellationToken, ValueTask<Order?>> _readRow = null!;
    private Func<string, PagedFolderModel<Folder>> _newFolderModel = null!;

    private static List<Order> Rows() => Enumerable.Range(1, RowCount).Select(i => new Order
    {
        Id = i, Customer = i % 9 == 0 ? null : i % 4 == 0 ? $"50%_[{i % 7}] off" : i % 4 == 2 ? $"50 off_[{i % 7}]" : $"cust{i * 37 % 100:D2}",
        Country = i % 5 == 0 ? "Italy" : i % 5 == 1 ? "France" : "Spain",
        Urgent = i % 3 == 0, State = (State)(i % 4), Quantity = i % 10, Price = i % 11 == 0 ? null : i % 20 + 0.5m, Weight = i % 8 / 4d,
        At = new DateTime(2026, 1, 1).AddMinutes(i),
    }).ToList();

    // More roots than a read asks for, and names that many share
    private static List<Folder> FolderRows() => Enumerable.Range(1, 700).Select(i => new Folder
    {
        Id = i, ParentId = i <= 600 ? null : i % 2 == 0 ? 100 : 550, Name = $"name{i * 37 % 100:D2}", IsFolder = i % 50 == 0,
    }).ToList();

    [OneTimeSetUp]
    public void CompileTheSampleAndCreateTheDatabase()
    {
        if (Environment.GetEnvironmentVariable("GLAZOR_SQLSERVER") is not { Length: > 0 } server)
        {
            Assert.Ignore("GLAZOR_SQLSERVER is not set");
            return;
        }
        string code = Sample("class OrdersSource");
        string folderCode = $$"""
            public static class FolderSample
            {
                public static PagedFolderModel<Folder> NewModel(string connectionString)
                {
                    PagedFolderModel<Folder> _model;
            {{Sample("new PagedFolderModel<Folder>")}}
                    return _model;
                }
            }
            """;
        CSharpCompilation compilation = CSharpCompilation.Create("DapperSample",
            [CSharpSyntaxTree.ParseText(code), CSharpSyntaxTree.ParseText(folderCode), CSharpSyntaxTree.ParseText(Usings)],
            DocSamplesTests.References.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                specificDiagnosticOptions: [new("CS1701", ReportDiagnostic.Suppress)]));   // as the SDK does: a package built for an earlier .NET
        using MemoryStream assembly = new();
        var result = compilation.Emit(assembly);
        Assert.That(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty);
        Assembly samples = Assembly.Load(assembly.ToArray());
        Type type = samples.GetType("OrdersSource")!;

        _server = server;
        _database = "GlazorTests_" + Guid.NewGuid().ToString("N");   // a name of its own: the two frameworks' runs may share the server
        _connectionString = new SqlConnectionStringBuilder(server) { InitialCatalog = _database }.ConnectionString;
        using (SqlConnection connection = new(_server))
            connection.Execute($"CREATE DATABASE {_database}");
        using (SqlConnection connection = new(_connectionString))
        {
            connection.Execute("""
                CREATE TABLE Orders (Id int PRIMARY KEY, Customer nvarchar(40) NULL, Country nvarchar(40) NOT NULL, Urgent bit NOT NULL,
                    State int NOT NULL, Quantity int NOT NULL, Price decimal(10, 2) NULL, Weight float NOT NULL, At datetime2 NOT NULL,
                    Seen AS DATEADD(ns, 1234500, At))
                """);
            connection.Execute("INSERT Orders VALUES (@Id, @Customer, @Country, @Urgent, @State, @Quantity, @Price, @Weight, @At)", Rows());
            connection.Execute("CREATE TABLE Folders (Id int PRIMARY KEY, ParentId int NULL, Name nvarchar(40) NOT NULL, IsFolder bit NOT NULL)");
            connection.Execute("INSERT Folders VALUES (@Id, @ParentId, @Name, @IsFolder)", FolderRows());
        }
        object source = Activator.CreateInstance(type, _connectionString)!;
        _readPage = type.GetMethod("ReadPageAsync")!.CreateDelegate<Func<PageRequest, CancellationToken, ValueTask<IReadOnlyList<Order>>>>(source);
        _readRow = type.GetMethod("ReadRowAsync")!.CreateDelegate<Func<RowRequest<Order>, CancellationToken, ValueTask<Order?>>>(source);
        _newFolderModel = samples.GetType("FolderSample")!.GetMethod("NewModel")!.CreateDelegate<Func<string, PagedFolderModel<Folder>>>();

        static string Sample(string marker) => DocSamplesTests.Fences("docs/data-models.md").Single(f => f.Code.Contains(marker)).Code;
    }

    [OneTimeTearDown]
    public void DropDatabase()
    {
        if (_database.Length == 0)
            return;
        SqlConnection.ClearAllPools();
        using SqlConnection connection = new(_server);
        connection.Execute($"DROP DATABASE IF EXISTS {_database}");
    }

    private static M WithColumns<M>(M model) where M : AGridModel<Order>
    {
        model.AddEFColumn("Id", new Column<Order, int>("Id"), o => o.Id);
        model.AddEFColumn("Customer", new Column<Order, string?>("Customer"), o => o.Customer);
        model.AddEFColumn("Country", new Column<Order, string>("Country"), o => o.Country);
        model.AddEFColumn("Urgent", new Column<Order, bool>("Urgent"), o => o.Urgent);
        model.AddEFColumn("State", new Column<Order, State>("State"), o => o.State);
        model.AddEFColumn("Quantity", new Column<Order, int>("Quantity"), o => o.Quantity);
        model.AddEFColumn("Price", new Column<Order, decimal?>("Price"), o => o.Price);
        model.AddEFColumn("Weight", new Column<Order, double>("Weight"), o => o.Weight);
        model.AddEFColumn("At", new Column<Order, DateTime>("At"), o => o.At);
        return model;
    }

    private PagedDataGridModel<Order> NewModel() => WithColumns(new PagedDataGridModel<Order>
    {
        ItemKeyExpr = o => o.Id, ReadPageFn = _readPage, ReadRowFn = _readRow, MinRowsToRead = 50,
    });

    private static async Task<List<int>> IdsAsync(PagedDataGridModel<Order> model)
    {
        while (!model.AllDataRead())
            await model.FetchRowsAsync(model.GetCurrentRowCount(), 50);
        return [.. model.GetDataView().Select(o => o.Id)];
    }

    // A filter of each kind, each leaving rows out; the enum's list second, as a list's values take names that later parameters could have
    private static List<KeyValuePair<string, AFilterDef>> Filters()
    {
        EnumDef states = new(typeof(State), false);
        states.Selected.Add(State.New);
        states.Selected.Add(State.Sent);
        SetDef<string> countries = new(false) { AllValues = ["France", "Italy", "Spain"] };
        countries.Selected.Add("Italy");
        countries.Selected.Add("Spain");
        return
        [
            new("Urgent", new BoolDef { Value = BoolDef.BoolValue.False, IncludeNull = false }),
            new("State", states),
            new("Customer", new DefaultDef { Value = "0%_[", Contains = true, IncludeNull = true }),   // LIKE's own characters
            new("Id", new NumberDef<int> { From = 5, To = 595 }),
            new("Price", new NumberDef<decimal> { From = 1.5m, To = 18.5m, IncludeNull = true }),
            new("Weight", new NumberDef<double> { From = 0, To = 1.5 }),
            new("At", new DateDef<DateTime> { From = new DateTime(2026, 1, 1, 0, 8, 0), To = new DateTime(2026, 1, 1, 9, 43, 0) }),   // a row the filters before admit is at 9:44
            new("Quantity", new NumberDef<int> { From = 1, To = 8 }),
            new("Country", countries),
        ];
    }

    /// <summary>The filters added one at a time, up to all of them together: the source reads the rows memory keeps under the same ones.</summary>
    [Test]
    public async Task TheFiltersTogetherReadWhatMemoryKeepsTest()
    {
        List<KeyValuePair<string, AFilterDef>> filters = Filters();
        for (int count = 1; count <= filters.Count; count++)
        {
            DataGridModel<Order> inMemory = WithColumns(new DataGridModel<Order>(Rows()));
            inMemory.ApplyFilters(filters.Take(count));
            List<int> expected = [.. inMemory.GetDataView().Select(o => o.Id)];
            using PagedDataGridModel<Order> model = NewModel();
            model.ApplyFilters(filters.Take(count));
            Assert.That(expected, Has.Count.InRange(1, RowCount - 1));
            Assert.That(await IdsAsync(model), Is.EqualTo(expected), $"with {string.Join(", ", filters.Take(count).Select(f => f.Key))}");
        }
    }

    /// <summary>A set of more values than the 2,100 parameters SQL Server takes reads what memory keeps, whatever the values' type.</summary>
    [Test]
    public async Task ASetOfManyValuesReadsWhatMemoryKeepsTest()
    {
        const int many = 3_000;
        List<Order> rows = Rows();
        await CheckAsync("Customer", o => o.Customer, i => $"none{i}");
        await CheckAsync("Quantity", o => o.Quantity, i => 1_000 + i);
        await CheckAsync("Price", o => o.Price, i => 1_000m + i);
        await CheckAsync("Weight", o => o.Weight, i => 1_000d + i);
        await CheckAsync("At", o => o.At, i => new DateTime(2030, 1, 1).AddMinutes(i));

        // the column's values but the first, among others no row has
        async Task CheckAsync<T>(string column, Func<Order, T> value, Func<int, T> other)
        {
            List<T> values = [.. rows.Select(value).Where(v => v != null).Distinct(), .. Enumerable.Range(0, many).Select(other)];
            ListDistinctDef<T, T> filter = new(startFull: true) { ItemsFn = () => values, ValueFn = v => v };
            await filter.PopulateAsync();
            filter.Selected.Remove(values[0]);
            filter.IncludeNull = false;
            KeyValuePair<string, AFilterDef>[] filters = [new(column, filter)];
            DataGridModel<Order> inMemory = WithColumns(new DataGridModel<Order>(rows));
            inMemory.ApplyFilters(filters);
            List<int> expected = [.. inMemory.GetDataView().Select(o => o.Id)];
            using PagedDataGridModel<Order> model = NewModel();
            model.ApplyFilters(filters);
            Assert.That(expected, Has.Count.InRange(1, RowCount - 1));
            Assert.That(await IdsAsync(model), Is.EqualTo(expected), column);
        }
    }

    /// <summary>A set of a few times finds their rows: Dapper sends a DateTime as SQL Server's datetime, rounded, which a datetime2 differs from.</summary>
    [Test]
    public async Task ASetOfAFewTimesReadsTheirRowsTest()
    {
        PageRequest page = new() { RowIndex = 0, Count = 3, Sort = [], Filters = new Dictionary<string, AFilterDef>() };
        List<DateTime> times = [.. (await _readPage(page, default)).Select(o => o.Seen)];
        ListDistinctDef<DateTime, DateTime> filter = new(startFull: false) { ItemsFn = () => [.. times, DateTime.MaxValue], ValueFn = v => v };
        await filter.PopulateAsync();
        filter.Selected.UnionWith(times);
        PageRequest filtered = new() { RowIndex = 0, Count = 10, Sort = [], Filters = new Dictionary<string, AFilterDef> { ["Seen"] = filter } };
        Assert.That((await _readPage(filtered, default)).Select(o => o.Id), Is.EqualTo(new[] { 1, 2, 3 }));
    }

    /// <summary>The pages follow the sort, the key among the columns sorted by or not, and a row read again is the one stored, null once a filter leaves it out.</summary>
    [Test]
    public async Task ThePagesFollowTheSortAndARowIsReadAgainTest([Values("Customer", "Id")] string second)
    {
        SortedColumn[] sort = [new("Quantity", false), new(second, true)];
        DataGridModel<Order> inMemory = WithColumns(new DataGridModel<Order>(Rows()));
        inMemory.SetSortedColumns(sort);
        using PagedDataGridModel<Order> model = NewModel();
        model.SetSortedColumns(sort);
        Assert.That(await IdsAsync(model), Is.EqualTo(inMemory.GetDataView().Select(o => o.Id)));

        RowRequest<Order> request = new() { Key = 6, Filters = new Dictionary<string, AFilterDef>() };
        Order? row = await _readRow(request, default);
        Assert.That((row?.Id, row?.State), Is.EqualTo((6, State.Sent)));
        Assert.That(await _readRow(new() { Key = 6, Filters = Filters().ToDictionary() }, default), Is.Null, "an urgent order");
    }

    /// <summary>The tree's roots, read in pages, and the children of the folders opened come once each, by name and then by key, or by the column sorted.</summary>
    [Test]
    public async Task TheFoldersFollowTheSortTest([Values] bool sortedByKey)
    {
        using PagedFolderModel<Folder> model = _newFolderModel(_connectionString);
        model.AddEFColumn("Id", new Column<Folder, int>("Id"), f => f.Id);
        model.AddEFColumn("Name", new Column<Folder, string>("Name"), f => f.Name);
        if (sortedByKey)
            model.SetSortedColumn("Id", false);
        List<Folder> rows = FolderRows();
        foreach (int id in new[] { 100, 550 })
        {
            await model.FetchRowsAsync(0, rows.Count);
            await model.SetExpandedAsync(model.GetDataView().Select(f => f.Id).ToList().IndexOf(id), true);
        }
        await model.FetchRowsAsync(0, rows.Count);
        Assert.That(model.GetDataView().Select(f => f.Id), Is.EqualTo(Below(null)));

        IEnumerable<int> Below(int? parent)
        {
            IEnumerable<Folder> children = rows.Where(f => f.ParentId == parent);
            children = sortedByKey ? children.OrderByDescending(f => f.Id) : children.OrderBy(f => f.Name).ThenBy(f => f.Id);
            return children.SelectMany(f => Below(f.Id).Prepend(f.Id));
        }
    }
}
