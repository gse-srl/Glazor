using Bunit;
using Glazor.Grds;
using Glazor.Grds.Decs;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Glazor.Tests;

/// <summary>
/// Sorting by several columns: the in-memory model's order and checks, a model that sorts by one column only, the header's
/// click, Shift+click and menu, and the memento through the grid and the wrapper grids.
/// </summary>
public class MultiSortTests
{
    private sealed record Product(string Code, string Group, decimal Price);

    private sealed record Node(string Name, bool Children) : ITreeNode
    {
        public bool IsExpanded() => false;
        public int GetLevel() => 0;
        public bool IsLeaf() => !Children;
        public bool IsSubTotal() => false;
        public bool HasChildren() => Children;
    }

    // Groups B, A, B, A, B, A with prices that differ within each group
    private static DataGridModel<Product> ModelOf()
    {
        DataGridModel<Product> model = new([
            new("C0", "B", 3), new("C1", "A", 2), new("C2", "B", 1), new("C3", "A", 5), new("C4", "B", 2), new("C5", "A", 4)])
        {
            ItemKeyFn = p => p.Code,
        };
        model.AddColumn("Code", new Column<Product, string>("Code") { PreferredSize = 10 }, p => p.Code);
        model.AddColumn("Group", new Column<Product, string>("Group") { PreferredSize = 10 }, p => p.Group);
        model.AddColumn("Price", new Column<Product, decimal>("Price") { PreferredSize = 10 }, p => p.Price);
        return model;
    }

    private static string[] Codes(IGridModel<Product> model) => [.. Enumerable.Range(0, model.GetRowCount()).Select(i => model.GetItem(i).Code)];

    // A model that sorts by one column, as a host's own may
    private sealed class SingleSortModel(IDataGridModel<Product> wrapped) : DataGridModelWrapper<Product>(wrapped)
    {
        public override bool IsMultiSortable() => false;

        public override void SetSortedColumns(IEnumerable<SortedColumn> columns)
        {
            List<SortedColumn> keys = [.. columns];
            if (keys.Count > 1)
                throw new ArgumentException("One column only");
            base.SetSortedColumns(keys);
        }
    }

    // A model of the host's own on AGridModel that sorts by one column, and leaves SetSortedColumn and IsMultiSortable to the interface
    private sealed class OneKeyModel : AGridModel<Product>, IDataGridModel<Product>
    {
        private readonly List<Product> _rows;
        private IReadOnlyList<SortedColumn> _sort = [];
        private int _version, _current = -1;

        public OneKeyModel(IEnumerable<Product> rows)
        {
            _rows = [.. rows];
            AddColumn("Code", new Column<Product, string>("Code") { PreferredSize = 10 }, p => p.Code);
            AddColumn("Group", new Column<Product, string>("Group") { PreferredSize = 10 }, p => p.Group);
            AddColumn("Price", new Column<Product, decimal>("Price") { PreferredSize = 10 }, p => p.Price);
        }

        public override bool RequiresFetch() => false;
        public override ValueTask<int> FetchRowsAsync(int rowIndex, int count, CancellationToken ct = default) =>
            ValueTask.FromResult(Math.Clamp(_rows.Count - rowIndex, 0, count));
        public override int GetRowCount() => _rows.Count;
        public override int GetCurrentRowCount() => _rows.Count;
        public override IReadOnlyList<Product> GetDataView() => _rows.AsReadOnly();
        public override Product GetItem(int rowIndex) => _rows[rowIndex];
        public override int GetDataVersion() => _version;
        public override Func<Product, object>? GetItemKeyFn() => p => p.Code;
        public override int GetCurrentRow() => _current;
        public override void SetCurrentRow(int rowIndex)
        {
            if (rowIndex == _current)
                return;
            _current = rowIndex;
            FireModelChanged(GridModelChangeType.Other);
        }

        public bool IsSortable() => true;
        public void SetSortedColumns(IEnumerable<SortedColumn> columns)
        {
            List<SortedColumn> keys = [.. columns];
            if (keys.Count > 1)
                throw new ArgumentException("One column only", nameof(columns));
            _sort = keys;
            if (keys.Count == 1)
            {
                int colIdx = GetColumnIndex(keys[0].Name);
                int sign = keys[0].Asc ? 1 : -1;
                _rows.Sort((a, b) => sign * Comparer<object?>.Default.Compare(GetValue(a, colIdx), GetValue(b, colIdx)));
            }
            ++_version;
            FireModelChanged(GridModelChangeType.AfterSync);
        }
        public IReadOnlyList<SortedColumn> GetSortedColumns() => _sort;
        public bool CanSearchOnSortedColumn() => false;
        public ValueTask<int> SearchOnSortedColumnAsync(object? value, CancellationToken ct = default) => throw new NotSupportedException();
        public bool IsFilterable() => false;
        public void ApplyFilters(IEnumerable<KeyValuePair<string, AFilterDef>> filters)
        {
            if (filters.Any())
                throw new NotSupportedException();
        }
        public IReadOnlyDictionary<string, AFilterDef> GetFilters() => new Dictionary<string, AFilterDef>();
        public bool IsFiltered() => false;
    }

    private static IRenderedComponent<Grigliaria<Product>> RenderGrid(BunitContext ctx, IDataGridModel<Product> model) =>
        ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()));

    private static AngleSharp.Dom.IElement SortLink(IRenderedComponent<Grigliaria<Product>> cut, string label) =>
        cut.FindAll("thead th a.sort").Single(a => a.TextContent.Contains(label));

    /// <summary>The first key decides, each next one orders the rows it leaves equal, in its own direction.</summary>
    [Test]
    public void TheKeysSortInOrderTest()
    {
        DataGridModel<Product> model = ModelOf();
        model.SetSortedColumns([new("Group", true), new("Price", false)]);
        Assert.Multiple(() =>
        {
            Assert.That(Codes(model), Is.EqualTo(new[] { "C3", "C5", "C1", "C0", "C4", "C2" }));
            Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Group", true), new("Price", false) }));
        });

        model.SetSortedColumns([new("Group", false), new("Price", true)]);
        Assert.That(Codes(model), Is.EqualTo(new[] { "C2", "C4", "C0", "C1", "C5", "C3" }));
    }

    /// <summary>
    /// A column named twice or one the model does not have is refused; the type-ahead searches the first key; a removed column
    /// leaves the sort, the others staying.
    /// </summary>
    [Test]
    public async Task ChecksSearchAndRemovalTest()
    {
        DataGridModel<Product> model = ModelOf();
        Assert.Multiple(() =>
        {
            Assert.That(() => model.SetSortedColumns([new("Group", true), new("Group", false)]), Throws.ArgumentException);
            Assert.That(() => model.SetSortedColumns([new("Group", true), new("Nope", false)]), Throws.ArgumentException);
            Assert.That(model.GetSortedColumns(), Is.Empty, "nothing applied");
        });

        model.SetSortedColumns([new("Group", true), new("Price", false)]);
        Assert.That(model.GetItem(await model.SearchOnSortedColumnAsync("B")).Group, Is.EqualTo("B"), "a row of the first key's value");

        model.RemoveColumn("Group");
        Assert.Multiple(() =>
        {
            Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Price", false) }));
            Assert.That(Codes(model), Is.EqualTo(new[] { "C3", "C5", "C0", "C1", "C4", "C2" }));
        });
    }

    /// <summary>A model that sorts by one column takes one key, through the interface's own members too.</summary>
    [Test]
    public void ASingleSortModelTakesOneKeyTest()
    {
        IDataGridModel<Product> model = new SingleSortModel(ModelOf());
        model.SetSortedColumns([new("Price", true)]);
        Assert.Multiple(() =>
        {
            Assert.That(model.IsMultiSortable(), Is.False);
            Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Price", true) }));
            Assert.That(() => model.SetSortedColumns([new("Group", true), new("Price", true)]), Throws.ArgumentException);
        });
    }

    /// <summary>A click sorts by the column alone; on the only key it turns descending, then unsorted.</summary>
    [Test]
    public void ClickedSortTest()
    {
        SortedColumn[] two = [new("A", true), new("B", false)];
        Assert.Multiple(() =>
        {
            Assert.That(DefaultHCell<Product>.ClickedSort([], "A"), Is.EqualTo(new SortedColumn[] { new("A", true) }));
            Assert.That(DefaultHCell<Product>.ClickedSort([new("A", true)], "A"), Is.EqualTo(new SortedColumn[] { new("A", false) }));
            Assert.That(DefaultHCell<Product>.ClickedSort([new("A", false)], "A"), Is.Empty);
            Assert.That(DefaultHCell<Product>.ClickedSort(two, "A"), Is.EqualTo(new SortedColumn[] { new("A", true) }), "the others go");
            Assert.That(DefaultHCell<Product>.ClickedSort(two, "C"), Is.EqualTo(new SortedColumn[] { new("C", true) }));
        });
    }

    /// <summary>A Shift+click adds the column, then turns it descending in its place, then takes it out.</summary>
    [Test]
    public void ShiftClickedSortTest()
    {
        SortedColumn[] two = [new("A", true), new("B", false)];
        Assert.Multiple(() =>
        {
            Assert.That(DefaultHCell<Product>.ShiftClickedSort(two, "C"), Is.EqualTo(new SortedColumn[] { new("A", true), new("B", false), new("C", true) }));
            Assert.That(DefaultHCell<Product>.ShiftClickedSort(two, "A"), Is.EqualTo(new SortedColumn[] { new("A", false), new("B", false) }));
            Assert.That(DefaultHCell<Product>.ShiftClickedSort(two, "B"), Is.EqualTo(new SortedColumn[] { new("A", true) }));
            Assert.That(DefaultHCell<Product>.ThenSort(two, "B", true), Is.EqualTo(new SortedColumn[] { new("A", true), new("B", true) }));
            Assert.That(DefaultHCell<Product>.ThenSort(two, "C", false), Is.EqualTo(new SortedColumn[] { new("A", true), new("B", false), new("C", false) }));
        });
    }

    /// <summary>
    /// In the header a click sorts by the column alone and a Shift+click adds it; each key shows its arrow and, with more than
    /// one, its place. aria-sort marks the first key only, and a later one says its place in text a screen reader reads.
    /// </summary>
    [Test]
    public async Task TheHeaderSortsByOneOrMoreColumnsTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        var cut = RenderGrid(ctx, model);

        await SortLink(cut, "Group").ClickAsync(new MouseEventArgs());
        await SortLink(cut, "Price").ClickAsync(new MouseEventArgs { ShiftKey = true });
        await SortLink(cut, "Price").ClickAsync(new MouseEventArgs { ShiftKey = true });
        var group = SortLink(cut, "Group").ParentElement!;
        var price = SortLink(cut, "Price").ParentElement!;
        Assert.Multiple(() =>
        {
            Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Group", true), new("Price", false) }));
            Assert.That(group.GetAttribute("aria-sort"), Is.EqualTo("ascending"));
            Assert.That(price.GetAttribute("aria-sort"), Is.EqualTo("none"), "on the first key only");
            Assert.That(group.QuerySelector(".sort-rank")!.TextContent, Is.EqualTo("1"));
            Assert.That(price.QuerySelector(".sort-rank")!.TextContent, Is.EqualTo("2"));
            Assert.That(price.QuerySelector(".icon.sort-desc"), Is.Not.Null);
            Assert.That(price.QuerySelector(".visually-hidden")!.TextContent, Is.EqualTo("Sort key 2, descending"));
            Assert.That(group.QuerySelector(".visually-hidden"), Is.Null);
        });

        await SortLink(cut, "Code").ClickAsync(new MouseEventArgs());
        Assert.Multiple(() =>
        {
            Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Code", true) }));
            Assert.That(cut.FindAll("thead .sort-rank"), Is.Empty, "one key: no place shown");
        });
    }

    // A paged model whose Price key orders only the rows read so far
    private sealed class PriceAmongRowsReadModel(IDataGridModel<Product> wrapped) : DataGridModelWrapper<Product>(wrapped)
    {
        public override bool IsSortedAmongRowsRead(IReadOnlyList<SortedColumn> keys, string columnName) => columnName == "Price" && keys.Any(k => k.Name == columnName);
    }

    /// <summary>A key sorted among the rows read only shows its arrow hollow, says so in a title and to a screen reader; the others not.</summary>
    [Test]
    public void AKeySortedAmongTheRowsReadShowsItTest()
    {
        using BunitContext ctx = NewContext();
        PriceAmongRowsReadModel model = new(ModelOf());
        model.SetSortedColumns([new("Group", true), new("Price", true)]);
        var cut = RenderGrid(ctx, model);
        var group = SortLink(cut, "Group");
        var price = SortLink(cut, "Price");
        Assert.Multiple(() =>
        {
            Assert.That(price.QuerySelector(".icon.sort-asc.among-rows-read"), Is.Not.Null);
            Assert.That(price.GetAttribute("title"), Is.EqualTo("Sorted among the rows read so far"));
            Assert.That(price.QuerySelectorAll(".visually-hidden").Select(s => s.TextContent), Does.Contain("Sorted among the rows read so far"));
            Assert.That(group.QuerySelector(".among-rows-read"), Is.Null);
            Assert.That(group.HasAttribute("title"), Is.False);
        });
    }

    /// <summary>
    /// Before a sort, a column a click would sort among the rows read only says so in its title, and the menu draws the arrows
    /// of the entries that would do so hollow; a column sorted over the whole table says nothing.
    /// </summary>
    [Test]
    public void AColumnSaysBeforeASortThatItSortsTheRowsReadTest()
    {
        using BunitContext ctx = NewContext();
        PriceAmongRowsReadModel model = new(ModelOf());
        model.SetSortedColumns([new("Group", true)]);
        var cut = RenderGrid(ctx, model);
        var price = SortLink(cut, "Price");
        var priceMenu = price.ParentElement!.QuerySelectorAll("dialog a");
        Assert.Multiple(() =>
        {
            Assert.That(price.GetAttribute("title"), Is.EqualTo("Sorts only the rows read so far"));
            Assert.That(price.QuerySelector(".icon"), Is.Null, "not sorted yet");
            Assert.That(priceMenu.Where(a => a.QuerySelector(".among-rows-read") != null).Select(a => a.TextContent.Trim()),
                Is.EqualTo(new[] { "Sort ascending", "Sort descending", "Then sort ascending", "Then sort descending" }));
            Assert.That(priceMenu.Where(a => a.QuerySelector(".among-rows-read") != null).Select(a => a.GetAttribute("title")),
                Has.All.EqualTo("Sorts only the rows read so far"));
            Assert.That(SortLink(cut, "Code").HasAttribute("title"), Is.False);
            Assert.That(SortLink(cut, "Code").ParentElement!.QuerySelectorAll("dialog .among-rows-read"), Is.Empty);
        });
    }

    /// <summary>The column menu offers Then sort on a column after the first key, and Remove from sort on a key among several.</summary>
    [Test]
    public async Task TheMenuAddsAndRemovesKeysTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        model.SetSortedColumns([new("Group", true), new("Price", false)]);
        var cut = RenderGrid(ctx, model);
        string[] Items(string label) => [.. SortLink(cut, label).ParentElement!.QuerySelectorAll("dialog a").Select(a => a.TextContent.Trim())];
        Assert.Multiple(() =>
        {
            Assert.That(Items("Group"), Does.Not.Contain("Then sort ascending"), "the first key");
            Assert.That(Items("Group"), Does.Contain("Remove from sort"));
            Assert.That(Items("Price"), Does.Contain("Then sort ascending"));
            Assert.That(Items("Code"), Does.Contain("Then sort descending"));
            Assert.That(Items("Code"), Does.Not.Contain("Remove from sort"), "not a key");
        });
    }

    /// <summary>A model that sorts by one column gets no Shift+click and no Then sort.</summary>
    [Test]
    public async Task ASingleSortModelKeepsTheHeaderToOneKeyTest()
    {
        using BunitContext ctx = NewContext();
        IDataGridModel<Product> model = new SingleSortModel(ModelOf());
        var cut = RenderGrid(ctx, model);
        await SortLink(cut, "Group").ClickAsync(new MouseEventArgs());
        await SortLink(cut, "Price").ClickAsync(new MouseEventArgs { ShiftKey = true });
        Assert.Multiple(() =>
        {
            Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Price", true) }), "a plain click");
            Assert.That(SortLink(cut, "Group").ParentElement!.QuerySelectorAll("dialog a").Select(a => a.TextContent.Trim()),
                Does.Not.Contain("Then sort ascending"));
        });
    }

    /// <summary>
    /// The memento saves every key in order and a restore puts them back; a model that sorts by one column takes the first, and a
    /// column named twice counts once.
    /// </summary>
    [Test]
    public async Task TheMementoKeepsEveryKeyTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        var cut = RenderGrid(ctx, model);
        await cut.InvokeAsync(() => model.SetSortedColumns([new("Group", false), new("Price", true)]));
        Memento saved = cut.Instance.CreateMemento();
        Assert.That(saved.SorterColumns, Is.EqualTo(new SortedColumn[] { new("Group", false), new("Price", true) }));

        await cut.InvokeAsync(() => model.SetSortedColumns([]));
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(saved with { SorterColumns = [.. saved.SorterColumns, new("Group", true)] }));
        Assert.That(model.GetSortedColumns(), Is.EqualTo(saved.SorterColumns), "the first of a column named twice");

        IDataGridModel<Product> single = new SingleSortModel(ModelOf());
        var singleCut = RenderGrid(ctx, single);
        await singleCut.InvokeAsync(() => singleCut.Instance.RestoreMemento(saved));
        Assert.That(single.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Group", false) }));
    }

    /// <summary>
    /// A key on a column the model does not have yet is set aside: once the column registers it takes its place in the saved
    /// order, unless the sort has changed since.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AKeySetAsideTakesItsPlaceTest(bool sortedSince)
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        var cut = RenderGrid(ctx, model);
        Memento saved = cut.Instance.CreateMemento() with { SorterColumns = [new("Late", false), new("Group", true)] };
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(saved));
        Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Group", true) }), "the key it knows");

        if (sortedSince)
            await cut.InvokeAsync(() => model.SetSortedColumns([new("Price", true)]));
        await cut.InvokeAsync(() => model.AddColumn("Late", new Column<Product, decimal>("Late") { PreferredSize = 10 }, p => p.Price));
        cut.Render();
        Assert.That(model.GetSortedColumns(), Is.EqualTo(sortedSince
            ? new SortedColumn[] { new("Price", true) }
            : new SortedColumn[] { new("Late", false), new("Group", true) }));
    }

    /// <summary>The wrapper grids pass every key through, to their memento and from it.</summary>
    [Test]
    public async Task TheWrapperGridsKeepEveryKeyTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        var multiSel = ctx.Render<MultiSelGrid<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.SelectionModel, new SetSelectionModel<Product>()));
        SortedColumn[] keys = [new("Group", true), new("Price", false)];
        await multiSel.InvokeAsync(() => model.SetSortedColumns(keys));
        Memento saved = multiSel.Instance.CreateMemento();
        await multiSel.InvokeAsync(() => model.SetSortedColumns([]));
        await multiSel.InvokeAsync(() => multiSel.Instance.RestoreMemento(saved));

        TreeGridModel<Node> tree = new([new("root", true), new("leaf", false)]) { OnSetExpand = (_, _) => ValueTask.CompletedTask };
        tree.AddColumn("Name", new Column<Node, string>("Name"), n => n.Name);
        tree.AddColumn("Kind", new Column<Node, bool>("Kind"), n => n.Children);
        var treeGrid = ctx.Render<Treegliaria<Node>>(ps => ps.Add(g => g.Model, tree).Add(g => g.Spinner, new NoSpinner()));
        SortedColumn[] treeKeys = [new("Kind", false), new("Name", true)];
        await treeGrid.InvokeAsync(() => tree.SetSortedColumns(treeKeys));
        Assert.Multiple(() =>
        {
            Assert.That(saved.SorterColumns, Is.EqualTo(keys));
            Assert.That(model.GetSortedColumns(), Is.EqualTo(keys), "restored through MultiSelGrid");
            Assert.That(treeGrid.Instance.CreateMemento().SorterColumns, Is.EqualTo(treeKeys));
        });
    }

    /// <summary>
    /// A model of the host's own that does not say it sorts by several columns takes one key: the interface's SetSortedColumn
    /// reaches it through its SetSortedColumns, and a restore of a memento with two keys sorts it by the first.
    /// </summary>
    [Test]
    public async Task AHostModelTakesOneKeyThroughTheInterfaceTest()
    {
        using BunitContext ctx = NewContext();
        IDataGridModel<Product> model = new OneKeyModel(ModelOf().GetDataView());
        model.SetSortedColumn("Code", false);
        Assert.Multiple(() =>
        {
            Assert.That(model.IsMultiSortable(), Is.False);
            Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Code", false) }));
            Assert.That(Codes(model), Is.EqualTo(new[] { "C5", "C4", "C3", "C2", "C1", "C0" }));
        });

        var cut = RenderGrid(ctx, model);
        Memento saved = cut.Instance.CreateMemento() with { SorterColumns = [new("Code", true), new("Price", false)] };
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(saved));
        Assert.Multiple(() =>
        {
            Assert.That(model.GetSortedColumns(), Is.EqualTo(new SortedColumn[] { new("Code", true) }));
            Assert.That(Codes(model), Is.EqualTo(new[] { "C0", "C1", "C2", "C3", "C4", "C5" }));
        });
    }

    /// <summary>A memento with two keys goes through JSON and back into a tree grid in order, each key with its direction.</summary>
    [Test]
    public async Task ATwoKeyMementoGoesThroughJsonIntoATreeTest()
    {
        using BunitContext ctx = NewContext();
        TreeGridModel<Node> tree = new([new("root", true), new("leaf", false)]) { OnSetExpand = (_, _) => ValueTask.CompletedTask };
        tree.AddColumn("Name", new Column<Node, string>("Name"), n => n.Name);
        tree.AddColumn("Kind", new Column<Node, bool>("Kind"), n => n.Children);
        var treeGrid = ctx.Render<Treegliaria<Node>>(ps => ps.Add(g => g.Model, tree).Add(g => g.Spinner, new NoSpinner()));
        SortedColumn[] keys = [new("Kind", false), new("Name", true)];
        await treeGrid.InvokeAsync(() => tree.SetSortedColumns(keys));

        string json = System.Text.Json.JsonSerializer.Serialize(treeGrid.Instance.CreateMemento());   // typed Memento, as a store holds it
        Memento read = System.Text.Json.JsonSerializer.Deserialize<Memento>(json).RequireNotNull();
        await treeGrid.InvokeAsync(() => tree.SetSortedColumns([]));
        await treeGrid.InvokeAsync(() => treeGrid.Instance.RestoreMemento(read));
        Assert.Multiple(() =>
        {
            Assert.That(read.SorterColumns, Is.EqualTo(keys));
            Assert.That(tree.GetSortedColumns(), Is.EqualTo(keys));
        });
    }
}
