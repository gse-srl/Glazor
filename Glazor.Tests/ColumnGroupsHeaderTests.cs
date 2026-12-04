using Bunit;
using Glazor.Grds;
using Glazor.Grds.Mdls;

namespace Glazor.Tests;

/// <summary>
/// Under ShowColumnGroups, adjacent columns without a group sit under one cell of the group row, fixed and not alike, and every
/// column's header is in the second row: that row is never empty, so the header keeps its height whatever columns a horizontal
/// resizer shows. Above fixed columns alone the cell is the same.
/// </summary>
public class ColumnGroupsHeaderTests
{
    private sealed record Product(string Code, string Name, decimal Price);

    private static DataGridModel<Product> ModelOf(bool withA = true)
    {
        DataGridModel<Product> model = new([new("C1", "N1", 1)]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Fixed = true, PreferredSize = 10 }, p => p.Code);
        if (withA)
            model.AddColumn("A", new Column<Product, string>("A") { PreferredSize = 10 }, p => "a");
        model.AddColumn("B", new Column<Product, string>("B") { PreferredSize = 10 }, p => "b");
        model.AddColumn("Name", new Column<Product, string>("Name") { PreferredSize = 10, GroupId = "G" }, p => p.Name);
        model.AddColumn("Price", new Column<Product, decimal>("Price") { PreferredSize = 10, GroupId = "G" }, p => p.Price);
        model.AddColumn("C", new Column<Product, string>("C") { PreferredSize = 10 }, p => "c");
        return model;
    }

    // The group row's cells but the tool ones, as "kind:colspan"; the column headers of the second row
    private static List<string> GroupRow(IRenderedComponent<Grigliaria<Product>> cut) =>
        cut.FindAll("thead tr:first-child > *").Where(c => !c.ClassList.Contains("tool"))
            .Select(c => (c.TagName == "TD" ? "none" : c.TextContent.Trim()) + ":" + (c.GetAttribute("colspan") ?? "1"))
            .ToList();

    private static int HeaderRowCells(IRenderedComponent<Grigliaria<Product>> cut) =>
        cut.FindAll("thead tr:last-child > th").Count(c => !c.ClassList.Contains("tool"));

    [Test]
    public void ColumnsWithoutAGroupShareAnEmptyCellTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ShowColumnGroups, true));
        Assert.Multiple(() =>
        {
            Assert.That(GroupRow(cut), Is.EqualTo(new[] { "none:3", "G:2", "none:1" }),
                "the fixed Code, A and B together, the group, C after it");
            Assert.That(HeaderRowCells(cut), Is.EqualTo(6), "every column in the second row");
            Assert.That(cut.FindAll("thead th[rowspan='2']").Where(th => !th.ClassList.Contains("tool")), Is.Empty);
        });
    }

    /// <summary>With no grouped column in view the second row still holds the headers, so it keeps its height.</summary>
    [Test]
    public void TheSecondRowIsNeverEmptyTest()
    {
        using BunitContext ctx = NewContext();
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ShowColumnGroups, true).Add(g => g.HorzResizer, GridHorzResizers.Fixed(25)));
        Assert.That(cut.Instance.GetShownColumns(), Is.EqualTo(new[] { "Code", "A" }), "no grouped column in view");
        Assert.Multiple(() =>
        {
            Assert.That(GroupRow(cut), Is.EqualTo(new[] { "none:2" }));
            Assert.That(HeaderRowCells(cut), Is.EqualTo(2));
        });
    }

    /// <summary>Above fixed columns alone the cell is the one other columns with no group have, not one of the fixed colour.</summary>
    [Test]
    public void FixedColumnsAloneTakeTheSameCellTest()
    {
        using BunitContext ctx = NewContext();
        var model = ModelOf(withA: false);
        model.RemoveColumn("B");
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ShowColumnGroups, true));
        Assert.Multiple(() =>
        {
            Assert.That(GroupRow(cut), Is.EqualTo(new[] { "none:1", "G:2", "none:1" }), "Code, then the group straight after it");
            Assert.That(cut.FindAll("thead td.no-group.fixed"), Is.Empty);
        });
    }
}
