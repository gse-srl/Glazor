using Bunit;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using System.Text.Json;

namespace Glazor.Tests;

/// <summary>
/// <see cref="FolderModel{TGridItem}"/> over a small tree in memory: each level sorted among siblings, filters that
/// keep the parents of a match loaded below them, children asked for when a folder first opens, expand and collapse under
/// sort and filter, the current row following its node, and the folders expanded saved and restored.
/// </summary>
public class FolderModelTests
{
    public sealed class Item
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public int? Size { get; init; }
        public bool Folder { get; init; }
        public List<Item> Children { get; init; } = [];
    }

    // beta / delta / apple, banana; beta / cherry; alpha / empty (a folder with nothing in it); gamma
    private const int R1 = 1, A = 2, A1 = 3, A2 = 4, B = 5, R2 = 6, C = 7, R3 = 8;

    private List<Item> _roots = null!;
    private List<int> _asked = null!;   // the rows asked for their children
    private int _rootsAsked;

    [SetUp]
    public void Setup()
    {
        _roots =
        [
            new() { Id = R1, Name = "beta", Size = 30, Folder = true, Children =
            [
                new() { Id = A, Name = "delta", Size = null, Folder = true, Children =
                [
                    new() { Id = A1, Name = "apple", Size = 1 },
                    new() { Id = A2, Name = "banana", Size = 2 },
                ] },
                new() { Id = B, Name = "cherry", Size = 3 },
            ] },
            new() { Id = R2, Name = "alpha", Size = 10, Folder = true, Children =
            [
                new() { Id = C, Name = "empty", Size = null, Folder = true },
            ] },
            new() { Id = R3, Name = "gamma", Size = null },
        ];
        _asked = [];
        _rootsAsked = 0;
    }

    private FolderModel<Item> NewModel(bool isFolderFn = true)
    {
        FolderModel<Item> model = new()
        {
            RootsFn = () =>
            {
                _rootsAsked++;
                return _roots;
            },
            ChildrenFn = i =>
            {
                _asked.Add(i.Id);
                return i.Children;
            },
            IsFolderFn = isFolderFn ? i => i.Folder : null,
            ItemKeyFn = i => i.Id,
        };
        model.AddColumn("Name", new Column<Item, string>("Name"), i => i.Name);
        model.AddColumn("Size", new Column<Item, int?>("Size"), i => i.Size);
        model.AddColumn("Folder", new Column<Item, bool>("Folder"), i => i.Folder);
        return model;
    }

    private static int[] Ids(FolderModel<Item> model) => model.GetDataView().Select(i => i.Id).ToArray();

    private static int RowOf(FolderModel<Item> model, int id) => Ids(model).ToList().IndexOf(id);

    private static int[] Levels(FolderModel<Item> model) =>
        Enumerable.Range(0, model.GetRowCount()).Select(r => model.GetTreeNode(r).GetLevel()).ToArray();

    private static async Task ExpandAllAsync(FolderModel<Item> model)
    {
        for (int r = 0; r < model.GetRowCount(); r++)
        {
            if (!model.GetTreeNode(r).IsLeaf() && !model.GetTreeNode(r).IsExpanded())
                await model.SetExpandedAsync(r, true);
        }
    }

    [Test]
    public async Task LevelsAreSortedAmongSiblingsTest()
    {
        var model = NewModel();
        await ExpandAllAsync(model);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, A2, B, R2, C, R3 }), "the order the host gives");
        model.SetSortedColumn("Name", true);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R2, C, R1, B, A, A1, A2, R3 }), "alpha, empty, beta, cherry, delta, apple, banana, gamma");
            Assert.That(Levels(model), Is.EqualTo(new[] { 0, 1, 0, 1, 1, 2, 2, 0 }), "the children stay under their parent");
        });
        model.SetSortedColumn("Name", false);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R3, R1, A, A2, A1, B, R2, C }), "gamma, beta, delta, banana, apple, cherry, alpha, empty");
            Assert.That(Levels(model), Is.EqualTo(new[] { 0, 0, 1, 2, 2, 1, 0, 1 }));
        });
        model.SetSortedColumns([]);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, A2, B, R2, C, R3 }), "unsorted, the host's order again");
    }

    /// <summary>Folders first, then by name descending: the first key decides among siblings, the second among its ties.</summary>
    [Test]
    public async Task SeveralKeysSortEachLevelTest()
    {
        var model = NewModel();
        await ExpandAllAsync(model);
        model.SetSortedColumns([new("Folder", false), new("Name", false)]);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A2, A1, B, R2, C, R3 }),
            "beta and alpha, folders, before gamma; delta, a folder, before cherry; banana before apple");
    }

    /// <summary>
    /// A folder stays while a row loaded below it matches, collapsed too; a folder never opened has nothing loaded below it to
    /// match, as on EFFolderModel.
    /// </summary>
    [Test]
    public async Task FilterKeepsTheAncestorsOfAMatchTest()
    {
        var model = NewModel();
        await model.SetExpandedAsync(RowOf(model, R1), true);
        await model.SetExpandedAsync(RowOf(model, A), true);
        model.ApplyFilters([new("Name", new DefaultDef { Value = "apple" })]);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1 }));
        await model.SetExpandedAsync(RowOf(model, R1), false);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1 }), "collapsed, beta still holds the match two levels down");
        model.ApplyFilters([]);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, R2, R3 }));

        var fresh = NewModel();
        fresh.ApplyFilters([new("Name", new DefaultDef { Value = "apple" })]);
        Assert.That(Ids(fresh), Is.Empty, "nothing loaded below the roots");
    }

    /// <summary>
    /// Without <c>IsFolderFn</c> the rows shown are asked for their children, to know whether they are folders, and no other: a
    /// filter searching below a collapsed folder asks nothing.
    /// </summary>
    [Test]
    public void WithoutIsFolderFnOnlyTheRowsShownAreAskedTest()
    {
        var model = NewModel(isFolderFn: false);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R1, R2, R3 }));
            Assert.That(_asked, Is.EquivalentTo(new[] { R1, R2, R3 }));
        });
        model.ApplyFilters([new("Name", new DefaultDef { Value = "apple" })]);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.Empty, "apple is below delta, never asked");
            Assert.That(_asked, Is.EquivalentTo(new[] { R1, R2, R3 }), "beta's children are searched, not asked for theirs");
        });
    }

    /// <summary>
    /// A folder's children are asked for the first time it opens, and kept through a collapse, a sort and a filter until
    /// <c>ForceReload</c>, which asks again for those of the folders expanded only.
    /// </summary>
    [Test]
    public async Task ChildrenAreAskedForWhenAFolderFirstOpensTest()
    {
        var model = NewModel();
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R1, R2, R3 }));
            Assert.That(_asked, Is.Empty, "nothing open");
            Assert.That(model.GetTreeNode(RowOf(model, R1)).HasChildren(), Is.True, "not asked yet: it may have some");
        });
        await model.SetExpandedAsync(RowOf(model, R1), true);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, B, R2, R3 }));
        Assert.That(_asked, Is.EqualTo(new[] { R1 }));
        await model.SetExpandedAsync(RowOf(model, R1), false);
        await model.SetExpandedAsync(RowOf(model, R1), true);
        model.SetSortedColumn("Name", false);
        model.ApplyFilters([new("Name", new DefaultDef { Value = "e", Contains = true })]);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, B }), "beta, delta, cherry: gamma and alpha do not match");
            Assert.That(_asked, Is.EqualTo(new[] { R1 }), "kept");
            Assert.That(_rootsAsked, Is.EqualTo(1));
        });
        model.ForceReload(true);
        model.GetRowCount();
        Assert.Multiple(() =>
        {
            Assert.That(_asked, Is.EqualTo(new[] { R1, R1 }), "beta, the folder expanded, asked again");
            Assert.That(_rootsAsked, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// <c>ReloadItemAsync</c> asks again for the children of the row's parent: a row taken out there returns false, and the
    /// current row goes to the parent. The model is reloadable, for the grid's Reload button.
    /// </summary>
    [Test]
    public async Task ReloadItemAsksForItsParentsChildrenAgainTest()
    {
        var model = NewModel();
        await ExpandAllAsync(model);
        Assert.That(model, Is.InstanceOf<IReloadableGridModel<Item>>());
        _roots[0].Children[0].Children.Add(new() { Id = 9, Name = "cherimoya", Size = 4 });
        Assert.That(await model.ReloadItemAsync(RowOf(model, A1)), Is.True);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, A2, 9, B, R2, C, R3 }), "delta asked again");
        model.SetCurrentRow(RowOf(model, 9));
        _roots[0].Children[0].Children.RemoveAt(2);
        bool stays = await model.ReloadItemAsync(RowOf(model, 9));
        Assert.Multiple(() =>
        {
            Assert.That(stays, Is.False);
            Assert.That(model.GetCurrentItem()?.Id, Is.EqualTo(A));
        });
    }

    /// <summary>
    /// The expander shows that a folder has children whether or not the filter shows them; a folder with none shows no expander,
    /// and without <c>IsFolderFn</c> it is a leaf.
    /// </summary>
    [Test]
    public async Task TheExpanderShowsChildrenTheFilterHidesTest()
    {
        var model = NewModel();
        model.ApplyFilters([new("Name", new DefaultDef { Value = "beta" })]);
        await model.SetExpandedAsync(RowOf(model, R1), true);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R1 }), "kept by its own name, its children all hidden");
            Assert.That(model.GetTreeNode(0).IsExpanded(), Is.True);
            Assert.That(model.GetTreeNode(0).HasChildren(), Is.True);
        });

        model.ApplyFilters([]);
        await model.SetExpandedAsync(RowOf(model, R2), true);
        Assert.Multiple(() =>
        {
            Assert.That(model.GetTreeNode(RowOf(model, C)).IsLeaf(), Is.False, "a folder");
            Assert.That(model.GetTreeNode(RowOf(model, C)).HasChildren(), Is.True, "not asked yet: it may have some");
            Assert.That(model.GetTreeNode(RowOf(model, R3)).IsLeaf(), Is.True);
        });
        await model.SetExpandedAsync(RowOf(model, C), true);
        Assert.That(model.GetTreeNode(RowOf(model, C)).HasChildren(), Is.False, "asked, and empty");

        var noFolderFn = NewModel(isFolderFn: false);
        await noFolderFn.SetExpandedAsync(RowOf(noFolderFn, R2), true);
        Assert.That(noFolderFn.GetTreeNode(RowOf(noFolderFn, C)).IsLeaf(), Is.True, "no children: a leaf");
    }

    [Test]
    public async Task ExpandAndCollapseUnderSortAndFilterTest()
    {
        var model = NewModel();
        model.SetSortedColumn("Name", false);
        model.ApplyFilters([new("Name", new DefaultDef { Value = "a", Contains = true })]);   // not cherry, not empty
        Assert.That(Ids(model), Is.EqualTo(new[] { R3, R1, R2 }));
        await model.SetExpandedAsync(RowOf(model, R1), true);
        Assert.That(Ids(model), Is.EqualTo(new[] { R3, R1, A, R2 }));
        await model.SetExpandedAsync(RowOf(model, A), true);
        Assert.That(Ids(model), Is.EqualTo(new[] { R3, R1, A, A2, A1, R2 }));
        await model.SetExpandedAsync(RowOf(model, R1), false);
        Assert.That(Ids(model), Is.EqualTo(new[] { R3, R1, R2 }));
        await model.SetExpandedAsync(RowOf(model, R1), true);
        Assert.That(Ids(model), Is.EqualTo(new[] { R3, R1, A, A2, A1, R2 }), "delta is still expanded");
        await model.SetExpandedAsync(RowOf(model, R2), true);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R3, R1, A, A2, A1, R2 }), "empty is filtered out");
            Assert.That(model.GetTreeNode(RowOf(model, R2)).IsExpanded(), Is.True);
        });
        model.SetSortedColumn("Name", true);
        Assert.That(Ids(model), Is.EqualTo(new[] { R2, R1, A, A1, A2, R3 }), "a new sort keeps what is expanded");
    }

    /// <summary>
    /// The current row stays on its node through a sort, and goes to its nearest ancestor shown when a filter hides it or a
    /// folder above it collapses.
    /// </summary>
    [Test]
    public async Task TheCurrentRowFollowsItsNodeTest()
    {
        var model = NewModel();
        await ExpandAllAsync(model);
        model.SetCurrentRow(RowOf(model, A1));
        model.SetSortedColumn("Name", false);
        Assert.Multiple(() =>
        {
            Assert.That(model.GetCurrentRow(), Is.EqualTo(4), "moved with its node");
            Assert.That(model.GetCurrentItem()?.Id, Is.EqualTo(A1));
            Assert.That(model.GetCurrentTreeNode()?.GetLevel(), Is.EqualTo(2));
        });
        model.ApplyFilters([new("Name", new DefaultDef { Value = "an", Contains = true })]);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A2 }), "banana only, with its parents");
            Assert.That(model.GetCurrentItem()?.Id, Is.EqualTo(A), "apple hidden: its folder");
        });
        model.ApplyFilters([]);
        Assert.That(model.GetCurrentItem()?.Id, Is.EqualTo(A));

        model.SetCurrentRow(RowOf(model, A1));
        await model.SetExpandedAsync(RowOf(model, R1), false);
        Assert.That(model.GetCurrentItem()?.Id, Is.EqualTo(R1), "collapsed above it: the folder collapsed");
    }

    /// <summary>A row under two folders has a place under each: expanded on its own, and the current row keeps its place.</summary>
    [Test]
    public async Task ARowUnderTwoParentsHasAPlaceUnderEachTest()
    {
        _roots[1].Children.Add(_roots[0].Children[0]);   // delta under alpha too
        var model = NewModel();
        await model.SetExpandedAsync(RowOf(model, R1), true);
        await model.SetExpandedAsync(RowOf(model, A), true);
        await model.SetExpandedAsync(RowOf(model, R2), true);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, A2, B, R2, C, A, R3 }), "delta expanded under beta only");
            Assert.That(model.GetTreeNode(7).IsExpanded(), Is.False);
        });
        model.SetCurrentRow(3);   // banana, under beta
        await model.SetExpandedAsync(7, true);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, A2, B, R2, C, A, A1, A2, R3 }));
            Assert.That(model.GetCurrentRow(), Is.EqualTo(3), "still the place under beta");
            Assert.That(_asked.Count(id => id == A), Is.EqualTo(1), "asked once for both places");
        });
    }

    /// <summary>A row reloaded at one of its places is read again at the others too, when the host builds new objects.</summary>
    [Test]
    public async Task ReloadItemUpdatesTheRowUnderEveryParentTest()
    {
        string name = "old";
        FolderModel<Item> model = new()
        {
            RootsFn = () => [new() { Id = R1, Folder = true }, new() { Id = R2, Folder = true }],
            ChildrenFn = _ => [new() { Id = A1, Name = name }],
            IsFolderFn = i => i.Folder,
            ItemKeyFn = i => i.Id,
        };
        await ExpandAllAsync(model);
        name = "new";
        Assert.That(await model.ReloadItemAsync(1), Is.True);
        Assert.That(model.GetDataView().Where(i => i.Id == A1).Select(i => i.Name), Is.EqualTo(new[] { "new", "new" }));
    }

    /// <summary>A change to the data shows after <c>ForceReload</c>; a current row taken out goes to its parent.</summary>
    [Test]
    public async Task ForceReloadAsksForTheDataAgainTest()
    {
        var model = NewModel();
        await ExpandAllAsync(model);
        model.SetCurrentRow(RowOf(model, B));
        _roots[0].Children.RemoveAt(1);
        _roots[1].Children[0].Children.Add(new() { Id = 9, Name = "full", Size = 4 });
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, A2, B, R2, C, R3 }), "not asked again yet");
        model.ForceReload(true);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, A2, R2, C, 9, R3 }), "the folders stay expanded");
            Assert.That(model.GetCurrentItem()?.Id, Is.EqualTo(R1));
        });
        model.ForceReload(false);
        Assert.That(model.GetCurrentRow(), Is.EqualTo(-1));
    }

    /// <summary>
    /// Nulls go first going up and last going down, on each level; a filter that leaves them out keeps a folder with a null
    /// value while a row below it matches.
    /// </summary>
    [Test]
    public async Task NullsSortAndFilterOnEachLevelTest()
    {
        var model = NewModel();
        await ExpandAllAsync(model);
        model.SetSortedColumn("Size", true);
        Assert.That(Ids(model), Is.EqualTo(new[] { R3, R2, C, R1, A, A1, A2, B }), "gamma, alpha, empty, beta, delta, apple, banana, cherry");
        model.SetSortedColumn("Size", false);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, B, A, A2, A1, R2, C, R3 }));

        model.SetSortedColumns([]);
        model.ApplyFilters([new("Size", new NumberDef<int> { To = 1, IncludeNull = false })]);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1 }), "apple only: delta, null, kept by it");
        model.ApplyFilters([new("Size", new NumberDef<int> { To = 1, IncludeNull = true })]);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, R2, C, R3 }), "the nulls too: alpha kept by empty");
    }

    private static string[] Expanded(TreeState state) => state.Expanded.Select(p => string.Join("/", p.Keys)).ToArray();

    private static TreeState ThroughJson(TreeState state) => JsonSerializer.Deserialize<TreeState>(JsonSerializer.Serialize(state))!;

    /// <summary>The folders expanded come back from JSON, one below a collapsed folder too, and ask for their children again.</summary>
    [Test]
    public async Task TheTreeStateRoundTripsThroughJsonTest()
    {
        var model = NewModel();
        await model.SetExpandedAsync(RowOf(model, R1), true);
        await model.SetExpandedAsync(RowOf(model, A), true);
        await model.SetExpandedAsync(RowOf(model, R2), true);
        await model.SetExpandedAsync(RowOf(model, R1), false);
        TreeState state = ThroughJson(model.GetTreeState());
        Assert.That(Expanded(state), Is.EquivalentTo(new[] { $"{R1}/{A}", $"{R2}" }));

        var other = NewModel();
        await ExpandAllAsync(other);
        other.SetCurrentRow(RowOf(other, B));
        other.RestoreTreeState(state);
        Assert.Multiple(() =>
        {
            Assert.That(Ids(other), Is.EqualTo(new[] { R1, R2, C, R3 }), "what was expanded before is replaced");
            Assert.That(other.GetCurrentItem()?.Id, Is.EqualTo(R1), "cherry hidden: its folder");
            Assert.That(other.GetTreeState(), Is.EqualTo(state));
        });
        await other.SetExpandedAsync(RowOf(other, R1), true);
        Assert.That(Ids(other), Is.EqualTo(new[] { R1, A, A1, A2, B, R2, C, R3 }), "delta is still expanded");
    }

    /// <summary>
    /// A page may restore its state before its data is there: the state waits for the first roots, and a save meanwhile gives it
    /// back whole.
    /// </summary>
    [Test]
    public async Task ATreeStateRestoredBeforeTheDataWaitsForItTest()
    {
        var saved = NewModel();
        await saved.SetExpandedAsync(RowOf(saved, R1), true);
        await saved.SetExpandedAsync(RowOf(saved, A), true);
        TreeState state = ThroughJson(saved.GetTreeState());

        List<Item> data = _roots;
        _roots = [];
        var model = NewModel();
        model.RestoreTreeState(state);
        Assert.Multiple(() =>
        {
            Assert.That(model.GetRowCount(), Is.Zero);
            Assert.That(model.CanSaveTreeState(), Is.True);
            Assert.That(model.GetTreeState(), Is.EqualTo(state));
        });
        _roots = data;
        model.ForceReload(true);
        Assert.That(Ids(model), Is.EqualTo(new[] { R1, A, A1, A2, B, R2, R3 }));

        _roots = [];
        model.ForceReload(true);
        Assert.That(model.GetTreeState(), Is.EqualTo(state), "the data away for a moment: nothing is gone");
    }

    /// <summary>A folder gone since leaves the state, with those below it, and a saved key of another type is skipped.</summary>
    [Test]
    public async Task AFolderGoneIsLeftOutOfTheStateTest()
    {
        var model = NewModel();
        await ExpandAllAsync(model);
        Assert.That(Expanded(model.GetTreeState()), Is.EquivalentTo(new[] { $"{R1}", $"{R1}/{A}", $"{R2}", $"{R2}/{C}" }));
        _roots.RemoveAt(0);
        model.ForceReload(true);
        Assert.That(Expanded(model.GetTreeState()), Is.EquivalentTo(new[] { $"{R2}", $"{R2}/{C}" }));

        model.RestoreTreeState(JsonSerializer.Deserialize<TreeState>($$"""{"Expanded":[["x"],[{{R2}}]],"Zoom":null}""")!);
        Assert.That(Ids(model), Is.EqualTo(new[] { R2, C, R3 }));
    }

    /// <summary>The tree grid saves the folders expanded in its memento, and puts them back on another grid.</summary>
    [Test]
    public async Task TheGridsMementoHoldsTheFoldersExpandedTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        var model = NewModel();
        var cut = RenderTree(ctx, model);
        await cut.InvokeAsync(async () => await model.SetExpandedAsync(RowOf(model, R1), true));
        Memento memento = await cut.InvokeAsync(() => cut.Instance.CreateMemento());
        Memento? read = JsonSerializer.Deserialize<Memento>(JsonSerializer.Serialize(memento));
        Assert.That(read, Is.TypeOf<TreeMemento>().And.EqualTo(memento));

        var other = NewModel();
        var restoredOn = RenderTree(ctx, other);
        await restoredOn.InvokeAsync(() => restoredOn.Instance.RestoreMemento(read));
        Assert.That(Ids(other), Is.EqualTo(new[] { R1, A, B, R2, R3 }));
    }

    /// <summary>A key JSON cannot give back as itself is not saved: the tree grid's memento is then the plain one.</summary>
    [Test]
    public async Task ACompositeKeySavesThePlainMementoTest()
    {
        using BunitContext ctx = TestSupport.NewContext();
        FolderModel<Item> model = new() { RootsFn = () => _roots, ChildrenFn = i => i.Children, ItemKeyFn = i => new { i.Id, i.Name } };
        model.AddColumn("Name", new Column<Item, string>("Name"), i => i.Name);
        var cut = RenderTree(ctx, model);
        Memento memento = await cut.InvokeAsync(() => cut.Instance.CreateMemento());
        Assert.Multiple(() =>
        {
            Assert.That(model.CanSaveTreeState(), Is.False);
            Assert.That(memento.GetType(), Is.EqualTo(typeof(Memento)));
        });
    }

    private static IRenderedComponent<Treegliaria<Item>> RenderTree(BunitContext ctx, FolderModel<Item> model) =>
        ctx.Render<Treegliaria<Item>>(ps => ps.Add(g => g.Model, model).Add(g => g.PageSize, 10).Add(g => g.RowHeight, 32));
}
