using Bunit;
using Glazor.Grds;
using Glazor.Grds.Decs;
using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.AspNetCore.Components;

namespace Glazor.Tests;

/// <summary>
/// Sizing a column by its header's right border, on a Layoutable grid: the handles the script reads, a release as the script
/// reports it, and the column menu's Default size. The script itself runs against a fake header in JsModuleTests, and is
/// checked in a browser.
/// </summary>
public class ColumnSizerTests
{
    private sealed record Product(string Code, string Name, decimal Price);

    private sealed record Node(string Name, bool Children) : ITreeNode
    {
        public bool IsExpanded() => false;
        public int GetLevel() => 0;
        public bool IsLeaf() => !Children;
        public bool IsSubTotal() => false;
        public bool HasChildren() => Children;
    }

    private static DataGridModel<Product> ModelOf(params string[] extraColumns)
    {
        DataGridModel<Product> model = new([new("C1", "N1", 1), new("C2", "N2", 2)]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Fixed = true, PreferredSize = 10 }, p => p.Code);
        model.AddColumn("Name", new Column<Product, string>("Name") { PreferredSize = 10 }, p => p.Name);
        model.AddColumn("Price", new Column<Product, decimal>("Price") { PreferredSize = 10 }, p => p.Price);
        foreach (string extra in extraColumns)
            model.AddColumn(extra, new Column<Product, string>(extra) { PreferredSize = 10 }, p => extra);
        return model;
    }

    private static IRenderedComponent<Grigliaria<Product>> RenderGrid(BunitContext ctx, IDataGridModel<Product> model,
        Action<ComponentParameterCollectionBuilder<Grigliaria<Product>>>? extra = null)
        => ctx.Render<Grigliaria<Product>>(ps =>
        {
            ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()).Add(g => g.Layoutable, true);
            extra?.Invoke(ps);
        });

    private static Task PreviewAsync(IRenderedComponent<Grigliaria<Product>> cut, string column, double oldWidth, double newWidth) =>
        cut.InvokeAsync(() => cut.FindComponent<ColumnSizer>().Instance.PreviewAsync(column, oldWidth, newWidth));

    private static Task CommitAsync(IRenderedComponent<Grigliaria<Product>> cut, string column) =>
        cut.InvokeAsync(() => cut.FindComponent<ColumnSizer>().Instance.CommitAsync(column));

    // One move of the border, then the release
    private static async Task SizeAsync(IRenderedComponent<Grigliaria<Product>> cut, string column, double oldWidth, double newWidth)
    {
        await PreviewAsync(cut, column, oldWidth, newWidth);
        await CommitAsync(cut, column);
    }

    private static int ShownSize(IRenderedComponent<Grigliaria<Product>> cut, string column) =>
        cut.Instance.GetColumn(cut.Instance.GetModel().GetColumnIndex(column)).GetPreferredSize();

    private static int? LayoutSize(IRenderedComponent<Grigliaria<Product>> cut, string column) =>
        cut.Instance.GetLayout()!.Attributes.TryGetValue(column, out var attr) ? attr.PreferredSize : null;

    /// <summary>
    /// Every column with a size has a handle, the fixed ones too; a sizeless column, a grid that is not layoutable, and the
    /// selection and expansion columns have none.
    /// </summary>
    [Test]
    public async Task HeaderCellsCarryTheHandleTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        model.AddColumn("Sizeless", new Column<Product, string>("Sizeless") { PreferredSize = 0 }, p => "");
        var cut = RenderGrid(ctx, model);
        await cut.InvokeAsync(() => cut.Instance.SetColumnsToShow(["Code", "Name", "Price", "Sizeless"]));
        var notLayoutable = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Spinner, new NoSpinner()));
        var multiSel = ctx.Render<MultiSelGrid<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Layoutable, true)
            .Add(g => g.SelectionModel, new SetSelectionModel<Product>()).Add(g => g.Spinner, new NoSpinner()));
        TreeGridModel<Node> tree = new([new("root", true), new("leaf", false)]) { OnSetExpand = (_, _) => ValueTask.CompletedTask };
        tree.AddColumn("Name", new Column<Node, string>("Name") { PreferredSize = 10 }, n => n.Name);
        var treeGrid = ctx.Render<Treegliaria<Node>>(ps => ps.Add(g => g.Model, tree).Add(g => g.Layoutable, true).Add(g => g.Spinner, new NoSpinner()));
        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll("thead th > span.glazor.col-sizer").Select(s => s.GetAttribute("data-glazor-sizer")),
                Is.EqualTo(new[] { "Code", "Name", "Price" }));
            Assert.That(cut.FindComponents<ColumnSizer>(), Has.Count.EqualTo(1));
            Assert.That(notLayoutable.FindAll("thead span.glazor.col-sizer"), Is.Empty);
            Assert.That(notLayoutable.FindComponents<ColumnSizer>(), Is.Empty);
            Assert.That(multiSel.FindAll("thead span.glazor.col-sizer").Select(s => s.GetAttribute("data-glazor-sizer")),
                Is.EqualTo(new[] { "Code", "Name", "Price" }), "not the selection column");
            Assert.That(treeGrid.FindAll("thead span.glazor.col-sizer").Select(s => s.GetAttribute("data-glazor-sizer")),
                Is.EqualTo(new[] { "Name" }), "not the expansion column");
        });
    }

    /// <summary>
    /// While the border moves the column is shown at the share of the width the pointer asks for, taken from the other columns,
    /// with no layout change; the release keeps it, as one layout change. A drag back to where it started changes nothing.
    /// </summary>
    [Test]
    public async Task TheReleaseKeepsTheSizeShownTest()
    {
        using BunitContext ctx = NewContext();
        int layoutChanges = 0;
        var cut = RenderGrid(ctx, ModelOf(), ps => ps.Add(g => g.OnLayoutChanged, () => layoutChanges++));

        await PreviewAsync(cut, "Name", 100, 200);   // a third of the width to two thirds: 40 of 60
        int renders = cut.RenderCount;
        await PreviewAsync(cut, "Name", 100, 200);   // the same again: nothing
        Assert.Multiple(() =>
        {
            Assert.That(cut.RenderCount, Is.EqualTo(renders), "the same size, no render");
            Assert.That(ShownSize(cut, "Name"), Is.EqualTo(40), "shown");
            Assert.That(LayoutSize(cut, "Name"), Is.Null, "not in the layout yet");
            Assert.That(layoutChanges, Is.Zero);
        });

        await CommitAsync(cut, "Name");
        Assert.Multiple(() =>
        {
            Assert.That(LayoutSize(cut, "Name"), Is.EqualTo(40));
            Assert.That(layoutChanges, Is.EqualTo(1));
        });

        await PreviewAsync(cut, "Price", 100, 200);
        await PreviewAsync(cut, "Price", 100, 100);   // back to the width it started from
        await CommitAsync(cut, "Price");
        Assert.Multiple(() =>
        {
            Assert.That(LayoutSize(cut, "Price"), Is.Null);
            Assert.That(layoutChanges, Is.EqualTo(1), "back where it started, no layout change");
        });
    }

    /// <summary>A cancel puts back the size and the columns in view the drag started from.</summary>
    [Test]
    public async Task ACancelPutsBackSizeAndWindowTest()
    {
        using BunitContext ctx = NewContext();
        int layoutChanges = 0;
        var cut = RenderGrid(ctx, ModelOf("E1"), ps => ps.Add(g => g.HorzResizer, GridHorzResizers.Fixed(35))
            .Add(g => g.OnLayoutChanged, () => layoutChanges++));

        await PreviewAsync(cut, "Price", 100, 200);
        Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(new[] { "Code", "Price" }), "Name scrolled out");

        await cut.InvokeAsync(() => cut.FindComponent<ColumnSizer>().Instance.CancelAsync("Price"));
        Assert.Multiple(() =>
        {
            Assert.That(ShownSize(cut, "Price"), Is.EqualTo(10));
            Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(new[] { "Code", "Name", "Price" }));
            Assert.That(LayoutSize(cut, "Price"), Is.Null);
            Assert.That(layoutChanges, Is.Zero);
        });
    }

    /// <summary>
    /// A drag under way when an edit holds the row is dropped at the next render, and its release changes nothing, as a drop
    /// does not; the handles show it.
    /// </summary>
    [Test]
    public async Task AReleaseDuringAnEditChangesNothingTest()
    {
        using BunitContext ctx = NewContext();
        EditableDataGridModel<Product>? model = null;
        model = new(() => ValueTask.FromResult<IList<Product>>(model!.GetData().ToList())) { ItemKeyFn = p => p.Code };
        model.GetData().Set([new("C1", "N1", 1)]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Fixed = true, PreferredSize = 10 }, p => p.Code);
        model.AddColumn("Name", new Column<Product, string>("Name") { PreferredSize = 10 }, p => p.Name);
        var cut = RenderGrid(ctx, model);
        var sizer = cut.FindComponent<ColumnSizer>();
        await PreviewAsync(cut, "Name", 100, 150);   // half the width to three quarters: 30 of 40
        Assert.That(ShownSize(cut, "Name"), Is.EqualTo(30));

        await cut.InvokeAsync(() => model.EditAsync().AsTask());
        cut.Render();
        await cut.InvokeAsync(() => sizer.Instance.CommitAsync("Name"));
        Assert.Multiple(() =>
        {
            Assert.That(sizer.Instance.Enabled, Is.False, "off while the row is edited");
            Assert.That(cut.FindAll("thead span.glazor.col-sizer.disabled"), Has.Count.EqualTo(2));
            Assert.That(ShownSize(cut, "Name"), Is.EqualTo(10), "the drag dropped");
            Assert.That(LayoutSize(cut, "Name"), Is.Null);
        });
    }

    /// <summary>
    /// With a horizontal resizer a release takes the share of the width too while the columns in view still fit, and goes in
    /// proportion when they do not; a column that no longer fits where it was is brought into view.
    /// </summary>
    [Test]
    public async Task AWiderColumnStaysInViewTest()
    {
        using BunitContext ctx = NewContext();
        var cut = RenderGrid(ctx, ModelOf("E1"), ps => ps.Add(g => g.HorzResizer, GridHorzResizers.Fixed(35)));
        Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(new[] { "Code", "Name", "Price" }));

        await SizeAsync(cut, "Price", 100, 125);   // a third of the width to 5/12: 14 of 34
        Assert.Multiple(() =>
        {
            Assert.That(LayoutSize(cut, "Price"), Is.EqualTo(14));
            Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(new[] { "Code", "Name", "Price" }), "the 35 units fit them");
        });

        await SizeAsync(cut, "Price", 100, 200);
        Assert.Multiple(() =>
        {
            Assert.That(LayoutSize(cut, "Price"), Is.EqualTo(28), "Name would leave: in proportion");
            Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(new[] { "Code", "Price" }), "Name scrolled out, not Price");
        });
    }

    /// <summary>
    /// The size a release asks for: the share of the width while the same columns stay in view, the others always keeping some,
    /// and in proportion when a horizontal resizer's window would change its columns; never below 1.
    /// </summary>
    [TestCase(10, 30, 1.5, -1, true, 20)]
    [TestCase(30, 100, 2, -1, true, 105)]
    [TestCase(10, 10, 2, -1, true, 20)]
    [TestCase(10, 20, 10, -1, true, 190)]
    [TestCase(10, 30, 0.01, -1, true, 1)]
    [TestCase(10, 30, 1.5, 40, false, 20)]   // the window has room for it
    [TestCase(10, 30, 1.5, 35, false, 15)]   // a column leaves
    [TestCase(10, 30, 0.5, 35, false, 5)]   // a column may come in
    [TestCase(10, 30, 0.5, 35, true, 4)]   // none is left to come in
    public void SizeAfterDragTest(int size, int shownSum, double ratio, int windowUnits, bool allShown, int expected)
    {
        Assert.That(Grigliaria<Product>.SizeAfterDrag(size, shownSum, ratio, windowUnits, allShown), Is.EqualTo(expected));
    }

    /// <summary>The column menu's Default size puts back the column's own size, and is disabled while the layout holds none.</summary>
    [Test]
    public async Task TheMenuPutsBackTheOwnSizeTest()
    {
        using BunitContext ctx = NewContext();
        var cut = RenderGrid(ctx, ModelOf());
        AngleSharp.Dom.IElement Item() => cut.Find("thead [data-glazor-sizer=Name]").ParentElement!.QuerySelectorAll("a")
            .Single(a => a.TextContent.Trim() == "Default size");
        Assert.That(Item().HasAttribute("href"), Is.False, "disabled with no size set");

        await SizeAsync(cut, "Name", 100, 200);
        var popup = cut.FindComponents<DefaultHCell<Product>>().Single(c => c.Instance.Param.Column.GetLabel() == "Name").FindComponent<Popup>();
        await cut.InvokeAsync(() => popup.Instance.ShowAsync());   // the menu renders while open, as on a right click
        Assert.That(Item().HasAttribute("href"), Is.True);
        await Item().ClickAsync(new());
        Assert.That(LayoutSize(cut, "Name"), Is.Null);
    }

    /// <summary>ColumnResizeEnabled off takes away the handles and the menu's Default size, and the wrapper grids pass it on.</summary>
    [Test]
    public void SwitchedOffTest()
    {
        using BunitContext ctx = NewContext();
        var cut = RenderGrid(ctx, ModelOf(), ps => ps.Add(g => g.ColumnResizeEnabled, false));
        var multiSel = ctx.Render<MultiSelGrid<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Layoutable, true)
            .Add(g => g.ColumnResizeEnabled, false).Add(g => g.SelectionModel, new SetSelectionModel<Product>()).Add(g => g.Spinner, new NoSpinner()));
        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll("thead span.glazor.col-sizer"), Is.Empty);
            Assert.That(cut.FindComponents<ColumnSizer>(), Is.Empty);
            Assert.That(cut.FindAll("thead a").Where(a => a.TextContent.Trim() == "Default size"), Is.Empty);
            Assert.That(cut.FindAll("thead a").Where(a => a.TextContent.Trim() == "Shift left"), Is.Not.Empty, "the rest of the menu stays");
            Assert.That(multiSel.FindAll("thead span.glazor.col-sizer"), Is.Empty);
            Assert.That(multiSel.FindComponents<ColumnSizer>(), Is.Empty);
        });
    }
}
