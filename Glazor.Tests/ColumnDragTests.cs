using Bunit;
using Glazor.Grds;
using Glazor.Grds.Mdls;
using Microsoft.AspNetCore.Components;

namespace Glazor.Tests;

/// <summary>
/// Moving a column by dragging its header, on a Layoutable grid with ColumnDragEnabled: the header cells the script reads, a
/// drop as the script reports it, and the scroll steps while a drag hovers an arrow. The script itself runs against a fake
/// header in JsModuleTests, and is checked in a browser.
/// </summary>
public class ColumnDragTests
{
    private sealed record Product(string Code, string Name, decimal Price);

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

    private static Task DropAsync(IRenderedComponent<Grigliaria<Product>> cut, string column, int insertIdx) =>
        cut.InvokeAsync(() => cut.FindComponent<ColumnDrag>().Instance.DropAsync(column, insertIdx));

    /// <summary>The cells a drag moves carry the column's name and place; a fixed column carries none, and nor does a grid without the drag.</summary>
    [Test]
    public void HeaderCellsCarryWhatTheScriptReadsTest()
    {
        using BunitContext ctx = NewContext();
        var cut = RenderGrid(ctx, ModelOf());
        var cells = cut.FindAll("thead th[data-glazor-col]").Select(th => (th.GetAttribute("data-glazor-col"), th.GetAttribute("data-glazor-col-idx"))).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(cells, Is.EqualTo(new (string?, string?)[] { ("Name", "1"), ("Price", "2") }), "the fixed Code is not dragged");
            Assert.That(cut.FindAll("thead th[data-glazor-col] > span.glazor.icon.grip"), Has.Count.EqualTo(2), "the grip a touch drags by");
            Assert.That(cut.FindComponents<ColumnDrag>(), Has.Count.EqualTo(1));
        });

        var off = RenderGrid(ctx, ModelOf(), ps => ps.Add(g => g.ColumnDragEnabled, false));
        var notLayoutable = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Spinner, new NoSpinner()));
        Assert.Multiple(() =>
        {
            Assert.That(off.FindAll("thead th[data-glazor-col]"), Is.Empty);
            Assert.That(off.FindComponents<ColumnDrag>(), Is.Empty);
            Assert.That(notLayoutable.FindAll("thead th[data-glazor-col]"), Is.Empty);
            Assert.That(notLayoutable.FindComponents<ColumnDrag>(), Is.Empty);
        });
    }

    /// <summary>A drop moves the column before the place given, never among the fixed ones, and is a layout change.</summary>
    [Test]
    public async Task ADropMovesTheColumnTest()
    {
        using BunitContext ctx = NewContext();
        int layoutChanges = 0;
        var cut = RenderGrid(ctx, ModelOf("Extra"), ps => ps.Add(g => g.OnLayoutChanged, () => layoutChanges++));

        await DropAsync(cut, "Name", 4);   // after the last
        Assert.That(cut.Instance.GetColumnsToShow(), Is.EqualTo(new[] { "Code", "Price", "Extra", "Name" }));
        await DropAsync(cut, "Name", 0);   // before the fixed Code: just after it
        Assert.That(cut.Instance.GetColumnsToShow(), Is.EqualTo(new[] { "Code", "Name", "Price", "Extra" }));
        await DropAsync(cut, "Extra", 2);   // before Price
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.GetColumnsToShow(), Is.EqualTo(new[] { "Code", "Name", "Extra", "Price" }));
            Assert.That(cut.Instance.GetLayout()!.ColumnsToShow, Is.EqualTo(new[] { "Code", "Name", "Extra", "Price" }), "the layout saved");
            Assert.That(layoutChanges, Is.EqualTo(3));
        });

        await DropAsync(cut, "Extra", 3);   // just after itself: where it is
        await DropAsync(cut, "Code", 3);   // fixed
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.GetColumnsToShow(), Is.EqualTo(new[] { "Code", "Name", "Extra", "Price" }));
            Assert.That(layoutChanges, Is.EqualTo(3), "nothing moved, no layout change");
        });
    }

    /// <summary>
    /// A drop arriving once an edit holds the row changes nothing, as the column menu's shift does not, and the grips show that
    /// nothing can be dragged.
    /// </summary>
    [Test]
    public async Task ADropDuringAnEditChangesNothingTest()
    {
        using BunitContext ctx = NewContext();
        EditableDataGridModel<Product>? model = null;
        model = new(() => ValueTask.FromResult<IList<Product>>(model!.GetData().ToList())) { ItemKeyFn = p => p.Code };
        model.GetData().Set([new("C1", "N1", 1)]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Fixed = true }, p => p.Code);
        model.AddColumn("Name", new Column<Product, string>("Name"), p => p.Name);
        model.AddColumn("Price", new Column<Product, decimal>("Price"), p => p.Price);
        var cut = RenderGrid(ctx, model);
        var drag = cut.FindComponent<ColumnDrag>();
        Assert.That(cut.FindAll("thead span.glazor.icon.grip.disabled"), Is.Empty, "before the edit");

        await cut.InvokeAsync(() => model.EditAsync().AsTask());
        cut.Render();
        await cut.InvokeAsync(() => drag.Instance.DropAsync("Name", 3));
        Assert.Multiple(() =>
        {
            Assert.That(drag.Instance.Enabled, Is.False, "off while the row is edited");
            Assert.That(cut.FindAll("thead span.glazor.icon.grip.disabled"), Has.Count.EqualTo(2), "the grips say so");
            Assert.That(cut.Instance.GetColumnsToShow(), Is.EqualTo(new[] { "Code", "Name", "Price" }));
        });
    }

    /// <summary>
    /// With a horizontal resizer a drag beyond the columns in view scrolls them one step at a time, saying when no step can follow,
    /// and never for no direction; a column dropped out of the window is brought into it and made current.
    /// </summary>
    [Test]
    public async Task HoveringAnArrowScrollsTheColumnsTest()
    {
        using BunitContext ctx = NewContext();
        var cut = RenderGrid(ctx, ModelOf("E1", "E2", "E3"), ps => ps.Add(g => g.HorzResizer, GridHorzResizers.Fixed(25)));
        var drag = cut.FindComponent<ColumnDrag>();
        Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(new[] { "Code", "Name" }), "the fixed Code and one column fit");

        List<bool> more = [];
        for (int i = 0; i < 5; i++)
            more.Add(await cut.InvokeAsync(() => drag.Instance.Scroll(1)));
        Assert.Multiple(() =>
        {
            Assert.That(more, Is.EqualTo(new[] { true, true, true, false, false }), "Price, E1, E2, then E3 is the last");
            Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(new[] { "Code", "E3" }));
        });

        await DropAsync(cut, "Name", 6);   // dragged from the start, dropped after E3
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.GetColumnsToShow(), Is.EqualTo(new[] { "Code", "Price", "E1", "E2", "E3", "Name" }));
            Assert.That(cut.Instance.GetShownColumns(), Does.Contain("Name"), "in view");
            Assert.That(cut.Instance.GetCurrentCol(), Is.EqualTo("Name"), "the current column, with the cell cursor");
            Assert.That(cut.Instance.CanPrevCol(), Is.True);
        });
        Assert.That(await cut.InvokeAsync(() => drag.Instance.Scroll(-1)), Is.True);
        string[] shown = cut.Instance.GetShownColumns().ToArray();
        Assert.Multiple(async () =>
        {
            Assert.That(await cut.InvokeAsync(() => drag.Instance.Scroll(0)), Is.False);
            Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(shown), "no direction, no step");
        });
    }

    /// <summary>The wrapper grids pass ColumnDragEnabled on to the grid inside.</summary>
    [Test]
    public void WrapperGridsPassItOnTest()
    {
        using BunitContext ctx = NewContext();
        var on = ctx.Render<MultiSelGrid<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Layoutable, true)
            .Add(g => g.SelectionModel, new SetSelectionModel<Product>()).Add(g => g.Spinner, new NoSpinner()));
        var off = ctx.Render<MultiSelGrid<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Layoutable, true)
            .Add(g => g.ColumnDragEnabled, false).Add(g => g.SelectionModel, new SetSelectionModel<Product>()).Add(g => g.Spinner, new NoSpinner()));
        Assert.Multiple(() =>
        {
            Assert.That(on.FindAll("thead th[data-glazor-col]").Select(th => th.GetAttribute("data-glazor-col")),
                Is.EqualTo(new[] { "Name", "Price" }), "the selection column is fixed");
            Assert.That(off.FindComponents<ColumnDrag>(), Is.Empty);
        });
    }
}
