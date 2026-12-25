using Bunit;
using Glazor.EntityFrameworkCore;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Glazor.Tests;

/// <summary>
/// <see cref="PagedFolderModel{TGridItem}"/> over SQL written by hand: it shows what <see cref="EFFolderModel{TDbContext, TGridItem}"/>
/// shows over the same table after the same operations, and asks its functions what they document.
/// </summary>
public class PagedFolderModelTests
{
    public sealed class Entry
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; } = "";
        public bool IsFolder { get; set; }
        public int? Size { get; set; }
    }

    public sealed class FolderDb(DbContextOptions<FolderDb> options) : DbContext(options)
    {
        public DbSet<Entry> Entries => Set<Entry>();
    }

    private sealed class Factory(DbContextOptions<FolderDb> options) : IDbContextFactory<FolderDb>
    {
        public FolderDb CreateDbContext() => new(options);
    }

    private const int Unfiled = 1000;
    private SqliteConnection _connection = null!;
    private Factory _factory = null!;
    private readonly List<ChildrenRequest<Entry>> _asked = [];

    // 30 roots, the even ones folders of 12 rows each, whose first is a folder of 3
    [SetUp]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _factory = new(new DbContextOptionsBuilder<FolderDb>().UseSqlite(_connection).Options);
        using FolderDb db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
        for (int r = 1; r <= 30; r++)
        {
            db.Entries.Add(new Entry { Id = r, Name = $"root{r * 7 % 31:D2}", IsFolder = r % 2 == 0, Size = r % 5 == 0 ? null : r * 3 % 17 });
            for (int c = 1; r % 2 == 0 && c <= 12; c++)
            {
                int id = r * 100 + c;
                db.Entries.Add(new Entry { Id = id, ParentId = r, Name = $"child{c * 5 % 13:D2}", IsFolder = c == 1, Size = c * r % 11 });
                for (int g = 1; c == 1 && g <= 3; g++)
                    db.Entries.Add(new Entry { Id = 100_000 + id * 10 + g, ParentId = id, Name = $"leaf{g}", Size = g });
            }
        }
        db.Entries.Add(new Entry { Id = 9001, ParentId = Unfiled, Name = "loose", Size = 1 });
        db.SaveChanges();
        _asked.Clear();
    }

    [TearDown]
    public void TearDown() => _connection.Dispose();

    private static Entry UnfiledFolder() => new() { Id = Unfiled, Name = "Unfiled", IsFolder = true };

    private List<Entry> Query(string sql, params (string Name, object? Value)[] args)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        using SqliteDataReader r = command.ExecuteReader();
        List<Entry> rows = [];
        while (r.Read())
        {
            rows.Add(new Entry
            {
                Id = r.GetInt32(0), ParentId = r.IsDBNull(1) ? null : r.GetInt32(1), Name = r.GetString(2), IsFolder = r.GetBoolean(3),
                Size = r.IsDBNull(4) ? null : r.GetInt32(4),
            });
        }
        return rows;
    }

    private const string Columns = "SELECT Id, ParentId, Name, IsFolder, Size FROM Entries";

    private ValueTask<IReadOnlyList<Entry>> ReadChildrenAsync(ChildrenRequest<Entry> request, CancellationToken ct)
    {
        _asked.Add(request);
        string order = string.Join(", ", request.Sort.Select(k => $"{k.Name} {(k.Asc ? "ASC" : "DESC")}").DefaultIfEmpty("Name")
            .Append(request.Sort is [{ Asc: false }, ..] ? "Id DESC" : "Id"));   // as the EF tree: the key in the first column's direction
        return ValueTask.FromResult<IReadOnlyList<Entry>>(Query($"{Columns} WHERE ParentId IS @parent ORDER BY {order} LIMIT @count OFFSET @skip",
            ("@parent", request.Parent?.Id), ("@count", request.Count), ("@skip", request.RowIndex)));
    }

    private PagedFolderModel<Entry> NewModel(int childrenPageSize = int.MaxValue, int maxPageSize = int.MaxValue, bool sizeInMemory = false) => WithColumns(new PagedFolderModel<Entry>
    {
        ReadChildrenFn = ReadChildrenAsync,
        ReadChildFn = (request, _) => ValueTask.FromResult(Query($"{Columns} WHERE ParentId IS @parent AND Id = @key", ("@parent", request.Parent?.Id), ("@key", request.Key)).SingleOrDefault()),
        ParentFn = (child, _) => ValueTask.FromResult(child.ParentId == Unfiled ? UnfiledFolder() : Query($"{Columns} WHERE Id = @id", ("@id", child.ParentId)).SingleOrDefault()),
        ItemKeyExpr = e => e.Id, IsFolderFn = e => e.IsFolder, MinRowsToRead = 10, ChildrenPageSize = childrenPageSize, MaxPageSize = maxPageSize,
        VirtualChildrenFn = parent => parent == null ? [UnfiledFolder()] : [],
        MoreRowFn = folder => new Entry { Id = -folder.Id, Name = "more", IsFolder = true },
    }, sizeInMemory);

    private EFFolderModel<FolderDb, Entry> NewEFModel(int childrenPageSize = int.MaxValue, bool sizeInMemory = false) => WithColumns(new EFFolderModel<FolderDb, Entry>
    {
        DbContextFactory = _factory,
        RootsQueryFn = db => db.Entries.AsNoTracking().Where(e => e.ParentId == null).OrderBy(e => e.Name),
        ChildrenQueryFn = (db, parent) => db.Entries.AsNoTracking().Where(e => e.ParentId == parent.Id).OrderBy(e => e.Name),
        ParentFn = async (db, child, ct) => child.ParentId == Unfiled ? UnfiledFolder() : await db.Entries.AsNoTracking().FirstOrDefaultAsync(e => e.Id == child.ParentId, ct),
        ItemKeyExpr = e => e.Id, IsFolderFn = e => e.IsFolder, MinRowsToRead = 10, ChildrenPageSize = childrenPageSize,
        VirtualChildrenFn = parent => parent == null ? [UnfiledFolder()] : [],
        MoreRowFn = folder => new Entry { Id = -folder.Id, Name = "more", IsFolder = true },
    }, sizeInMemory);

    private static T WithColumns<T>(T model, bool sizeInMemory) where T : AGridModel<Entry>
    {
        model.AddEFColumn("Name", new Column<Entry, string>("Name"), e => e.Name);
        if (sizeInMemory)
            model.AddColumn("Size", new Column<Entry, int?>("Size"), e => e.Size);
        else
            model.AddEFColumn("Size", new Column<Entry, int?>("Size"), e => e.Size);
        return model;
    }

    private static async Task<List<string>> ShownAsync(AFolderGridModel<Entry> model)
    {
        while (model.RequiresFetch())
            await model.FetchRowsAsync(model.GetCurrentRowCount(), 10);
        return [.. Enumerable.Range(0, model.GetRowCount()).Select(i => $"{(i == model.GetCurrentRow() ? ">" : "")}{new string(' ', model.GetTreeNode(i).GetLevel())}{model.GetItem(i).Id}")];
    }

    private static int RowOf(AFolderGridModel<Entry> model, int id) => Enumerable.Range(0, model.GetCurrentRowCount()).First(i => model.GetItem(i).Id == id);

    private static Func<AFolderGridModel<Entry>, ValueTask> Now(Action<AFolderGridModel<Entry>> operation) => model =>
    {
        operation(model);
        return ValueTask.CompletedTask;
    };

    // ---- as the EF tree

    /// <summary>The same rows, levels and current row after each operation, whoever sorts and with the children whole or in pages.</summary>
    [Test]
    public async Task ItShowsWhatTheEFTreeShowsTest([Values(int.MaxValue, 5)] int childrenPageSize, [Values] bool sizeInMemory, [Values(int.MaxValue, 4)] int maxPageSize)
    {
        using var paged = NewModel(childrenPageSize, maxPageSize, sizeInMemory);
        using var ef = NewEFModel(childrenPageSize, sizeInMemory);
        (string Name, Func<AFolderGridModel<Entry>, ValueTask> Do)[] operations =
        [
            ("nothing", _ => ValueTask.CompletedTask),
            ("current row", Now(m => m.SetCurrentRow(RowOf(m, 4)))),
            ("expand", m => m.SetExpandedAsync(RowOf(m, 4), true)),
            ("expand below", m => childrenPageSize == 5 ? ValueTask.CompletedTask : m.SetExpandedAsync(RowOf(m, 401), true)),
            ("expand the virtual one", m => m.SetExpandedAsync(RowOf(m, Unfiled), true)),
            ("more", m => childrenPageSize == 5 ? m.SetExpandedAsync(RowOf(m, -4), true) : ValueTask.CompletedTask),
            ("sort by size", Now(m => m.SetSortedColumn("Size", false))),
            ("sort by size and name", Now(m => m.SetSortedColumns([new("Size", true), new("Name", false)]))),
            ("filter", Now(m => m.ApplyFilters([new("Size", new NumberDef<int> { From = 2, To = 6, IncludeNull = false })]))),
            ("reload", Now(m => m.ForceReload(true))),
            ("no filter", Now(m => m.ApplyFilters([]))),
            ("no sort", Now(m => m.SetSortedColumns([]))),
            ("go to a leaf", m => m.GoToAsync(new Entry { Id = 114012, ParentId = 1401 })),
            ("zoom in", m => m.ZoomInAsync()),
            ("zoom out one", m => m.ZoomOutAsync(1)),
            ("zoom out", m => m.ZoomOutAsync(5)),
            ("collapse", m => m.CollapseAllAsync(-1)),
            ("expand all", m => m.ExpandAllAsync(-1)),
        ];
        foreach (var (name, operation) in operations)
        {
            await operation(paged);
            await operation(ef);
            Assert.That(await ShownAsync(paged), Is.EqualTo(await ShownAsync(ef)), name);
        }
        Assert.That(paged.GetRowCount(), Is.GreaterThan(200), "all of it at the end");
    }

    // ---- what it asks

    [Test]
    public async Task TheFunctionIsAskedForPassesOfRootsAndWholeFoldersTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 5);
        await model.SetExpandedAsync(RowOf(model, 18), true);
        await model.FetchRowsAsync(0, 5);
        Assert.That(_asked.Select(a => (a.Parent?.Id, a.RowIndex, a.Count)), Is.EqualTo(new (int?, int, int)[] { (null, 0, 11), (18, 0, int.MaxValue) }));
        _asked.Clear();
        model.SetSortedColumn("Size", true);
        await model.FetchRowsAsync(0, 5);
        Assert.That(_asked[0].Sort, Is.EqualTo(new SortedColumn[] { new("Size", true) }), "the roots, in pages");
        await ShownAsync(model);
        _asked.Clear();
        await model.SetExpandedAsync(RowOf(model, 4), true);
        await model.FetchRowsAsync(0, 5);
        ChildrenRequest<Entry> folder = _asked.Single(a => a.Parent?.Id == 4);
        Assert.That((folder.Count, folder.Sort.Single()), Is.EqualTo((int.MaxValue, new SortedColumn("Size", true))), "a folder opened under the sort, read whole");
    }

    [Test]
    public async Task ASourceThatGivesEveryRootAtOnceTest()
    {
        using PagedFolderModel<Entry> model = new()
        {
            ReadChildrenFn = (request, _) => ValueTask.FromResult<IReadOnlyList<Entry>>(Query($"{Columns} WHERE ParentId IS @parent ORDER BY Name", ("@parent", request.Parent?.Id))),
            ItemKeyExpr = e => e.Id, IsFolderFn = e => e.IsFolder, MinRowsToRead = int.MaxValue,
        };
        await model.FetchRowsAsync(0, 5);
        Assert.That(model.GetRowCount(), Is.EqualTo(30));
        Assert.That(model.RequiresFetch(), Is.False);
    }

    [Test]
    public void AFunctionThatIgnoresCountIsRefusedTest()
    {
        using PagedFolderModel<Entry> model = new()
        {
            ReadChildrenFn = (_, _) => ValueTask.FromResult<IReadOnlyList<Entry>>(Query($"{Columns} WHERE ParentId IS NULL")), ItemKeyExpr = e => e.Id, IsFolderFn = e => e.IsFolder, MinRowsToRead = 10,
        };
        Assert.That(async () => await model.FetchRowsAsync(0, 5), Throws.InvalidOperationException.With.Message.Contains("ReadChildrenFn"));
    }

    [Test]
    public async Task WhatAFunctionThrowsReachesTheCallerTest()
    {
        bool down = true;
        using PagedFolderModel<Entry> model = new()
        {
            ReadChildrenFn = (request, ct) => down ? throw new TimeoutException("children") : ReadChildrenAsync(request, ct),
            ReadChildFn = (_, _) => throw new TimeoutException("child"), ItemKeyExpr = e => e.Id, IsFolderFn = e => e.IsFolder,
        };
        Assert.That(() => model.GetCurrentRowCount(), Throws.TypeOf<TimeoutException>().With.Message.EqualTo("children"));   // the getter, which blocks
        Assert.That(async () => await model.FetchRowsAsync(0, 5), Throws.TypeOf<TimeoutException>().With.Message.EqualTo("children"));
        down = false;
        await model.FetchRowsAsync(0, 5);
        Assert.That(async () => await model.ReloadItemAsync(0), Throws.TypeOf<TimeoutException>().With.Message.EqualTo("child"));
    }

    [Test]
    public async Task ANullGoesWhereTheSourcePutsItTest([Values] bool nullsLast)
    {
        using PagedFolderModel<Entry> model = WithColumns(new PagedFolderModel<Entry>
        {
            ReadChildrenFn = ReadChildrenAsync, ItemKeyExpr = e => e.Id, IsFolderFn = e => e.IsFolder, NullsLast = nullsLast,
        }, sizeInMemory: true);
        model.SetSortedColumn("Size", true);
        await ShownAsync(model);
        Assert.That(model.GetItem(nullsLast ? model.GetRowCount() - 1 : 0).Size, Is.Null);
        Assert.That(model.GetItem(nullsLast ? 0 : model.GetRowCount() - 1).Size, Is.Not.Null);
    }

    public sealed record Measure(int Id, double? Value);

    [Test]
    public async Task NaNGoesWhereTheSourcePutsItTest([Values] bool nullsLast)
    {
        List<Measure> rows = [new(1, 2), new(2, double.NaN), new(3, null), new(4, 1)];
        using PagedFolderModel<Measure> model = new()
        {
            ReadChildrenFn = (request, _) => ValueTask.FromResult<IReadOnlyList<Measure>>([.. rows.Skip(request.RowIndex).Take(request.Count)]),
            ItemKeyExpr = m => m.Id, IsFolderFn = _ => false, NullsLast = nullsLast,
        };
        model.AddColumn("Value", new Column<Measure, double?>("Value"), m => m.Value);
        model.SetSortedColumn("Value", true);
        await model.FetchRowsAsync(0, 4);
        Assert.That(model.GetDataView().Select(m => m.Id), Is.EqualTo(nullsLast ? [4, 1, 2, 3] : new[] { 3, 2, 4, 1 }));
    }

    // ---- reload

    [Test]
    public async Task AReloadedRowIsReadFromItsFolderTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 5);
        await model.SetExpandedAsync(RowOf(model, 18), true);
        await ShownAsync(model);
        using FolderDb db = _factory.CreateDbContext();
        db.Entries.Where(e => e.Id == 1803).ExecuteUpdate(s => s.SetProperty(e => e.Name, "a renamed one"));
        Assert.That(await model.ReloadItemAsync(RowOf(model, 1803)), Is.True);
        await ShownAsync(model);
        Assert.That(model.GetItem(RowOf(model, 18) + 1).Name, Is.EqualTo("a renamed one"), "first in its folder now");
        db.Entries.Where(e => e.Id == 1804).ExecuteUpdate(s => s.SetProperty(e => e.ParentId, 2));
        Assert.That(await model.ReloadItemAsync(RowOf(model, 1804)), Is.False, "moved to another folder");
        Assert.That(await ShownAsync(model), Has.None.EndsWith(" 1804"));
    }

    [Test]
    public async Task WhatAFunctionLeftOutIsForSaysSoTest()
    {
        using PagedFolderModel<Entry> model = new() { ReadChildrenFn = ReadChildrenAsync, ItemKeyExpr = e => e.Id, IsFolderFn = e => e.IsFolder };
        await model.FetchRowsAsync(0, 5);
        Assert.That(async () => await model.ReloadItemAsync(0), Throws.InvalidOperationException.With.Message.Contains("ReadChildFn"));
        Assert.That(async () => await model.GoToAsync(new Entry { Id = 201, ParentId = 2 }), Throws.InvalidOperationException.With.Message.Contains("ParentFn"));
    }

    // ---- a memento

    [Test]
    public async Task TheFoldersExpandedAreSavedAndRestoredTest()
    {
        using var model = NewModel();
        await model.FetchRowsAsync(0, 5);
        await model.SetExpandedAsync(RowOf(model, 18), true);
        List<string> shown = await ShownAsync(model);
        Assert.That(model.CanSaveTreeState(), Is.True);
        string json = JsonSerializer.Serialize(model.GetTreeState());
        using var restored = NewModel();
        restored.RestoreTreeState(JsonSerializer.Deserialize<TreeState>(json)!);
        Assert.That((await ShownAsync(restored)).Select(r => r.Trim('>')), Is.EqualTo(shown.Select(r => r.Trim('>'))));
        using PagedFolderModel<Entry> composite = new() { ReadChildrenFn = ReadChildrenAsync, ItemKeyExpr = e => ValueTuple.Create(e.Id, e.Name), IsFolderFn = e => e.IsFolder };
        Assert.That(composite.CanSaveTreeState(), Is.False, "a memento cannot store a key of several values");
    }

    // ---- in the grid

    [Test]
    public async Task TheGridExpandsAFolderTest()
    {
        using BunitContext ctx = NewContext();
        using var model = NewModel();
        var cut = ctx.Render<Treegliaria<Entry>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.PageSize, 12));
        Assert.That(cut.Markup, Does.Contain("Unfiled").And.Not.Contain("loose"));
        await cut.InvokeAsync(() => model.SetExpandedAsync(0, true));
        cut.Render();
        Assert.That(cut.Markup, Does.Contain("loose"));
    }
}
