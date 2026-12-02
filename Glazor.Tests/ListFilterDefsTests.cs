using Bunit;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Glazor.Misc;
using System.Text.Json;

namespace Glazor.Tests;

/// <summary>
/// ListDistinctDef and ListValuesInSetDef, the multi-selects whose values come from a list rather than a query.
/// <para>
/// Rows: owner 1 has the statuses open, closed and none and the ranks 10, 2 and none; owner 2 has the status held and the rank
/// 7. Films: Alpha cast by Ann (1) and Bob (2), Beta by Bob, Gamma by nobody; Cy (3) is in no film.
/// </para>
/// </summary>
public class ListFilterDefsTests
{
    public sealed class Row
    {
        public int Id { get; init; }
        public int Owner { get; init; }
        public string? Status { get; init; }
        public int? Rank { get; init; }
    }

    public sealed record Film(string Title, int[] Cast);

    public sealed record Actor(int Id, string Name)
    {
        public override string ToString() => Name;
    }

    private static readonly List<Row> Rows = Build();

    private static List<Row> Build()
    {
        string?[] statuses = ["open", "closed", null];
        int?[] ranks = [10, 2, null];   // in this order, so a dialog that lists 2 first has sorted them
        List<Row> rows = [];
        for (int i = 0; i < 6; i++)
            rows.Add(new Row { Id = rows.Count + 1, Owner = 1, Status = statuses[i % 3], Rank = ranks[i % 3] });
        for (int i = 0; i < 3; i++)
            rows.Add(new Row { Id = rows.Count + 1, Owner = 2, Status = "held", Rank = 7 });
        return rows;
    }

    private static readonly List<Film> Films = [new("Alpha", [1, 2]), new("Beta", [2]), new("Gamma", [])];

    private List<Actor> _actors = null!;

    [SetUp]
    public void Setup() => _actors = [new(2, "Bob"), new(1, "Ann"), new(3, "Cy")];

    private static ListDistinctDef<Row, VT> OwnerOne<VT>(Func<Row, VT?> value, bool startFull = true) => new(startFull)
    {
        ItemsFn = () => Rows.Where(r => r.Owner == 1),
        ValueFn = value,
    };

    private ListValuesInSetDef<int, Actor, int> CastDef(bool startFull = false) => new(id => id, startFull)
    {
        RowsFn = () => _actors,
        RowKeyFn = a => a.Id,
    };

    private static List<string> Titles(AFilterDef def)
    {
        DataGridModel<Film> model = new(Films);
        model.AddColumn("Cast", new Column<Film, IQueryable<int>>("Cast") { Sortable = false }, f => f.Cast.AsQueryable());
        model.ApplyFilters([new("Cast", def)]);
        return Enumerable.Range(0, model.GetRowCount()).Select(i => model.GetItem(i).Title).ToList();
    }

    private static List<string> Cells<T>(IRenderedComponent<T> cut) where T : Microsoft.AspNetCore.Components.IComponent =>
        cut.FindAll("tr.current td, tr.even td, tr.odd td").Select(td => td.TextContent.Trim()).Where(t => t.Length > 0).ToList();

    /// <summary>The values offered are those of the rows ItemsFn gives, each once and without the null, of any type.</summary>
    [Test]
    public async Task OffersTheDistinctValuesOfTheItemsTest()
    {
        var statuses = OwnerOne(r => r.Status);
        var ranks = OwnerOne(r => r.Rank);

        IList<DistinctRowValue<string>> offered = await statuses.PopulateAsync();
        IList<DistinctRowValue<int?>> offeredRanks = await ranks.PopulateAsync();

        Assert.Multiple(() =>
        {
            Assert.That(offered.Select(v => v.Value), Is.EquivalentTo(new[] { "open", "closed" }), "not held, which is of owner 2");
            Assert.That(offeredRanks.Select(v => v.Value), Is.EquivalentTo(new int?[] { 2, 10 }), "a value type column too");
            Assert.That(statuses.Selected, Is.EquivalentTo(new[] { "open", "closed" }), "started full: every value selected");
            Assert.That(statuses.IsVoid(), Is.True, "so it filters nothing");
        });
    }

    /// <summary>On an in-memory model the selection keeps the rows whose value is selected, and the nulls by IncludeNull.</summary>
    [Test]
    public async Task FiltersTheModelOnTheValuesSelectedTest([Values] bool includeNull)
    {
        var def = OwnerOne(r => r.Rank);
        await def.PopulateAsync();
        def.Selected.Remove(2);
        def.IncludeNull = includeNull;
        DataGridModel<Row> model = new(Rows);
        model.AddColumn("Rank", new Column<Row, int?>("Rank"), r => r.Rank);

        model.ApplyFilters([new("Rank", def)]);

        List<int> ids = Enumerable.Range(0, model.GetRowCount()).Select(i => model.GetItem(i).Id).ToList();
        Assert.That(ids, Is.EqualTo(Rows.Where(r => r.Rank == 10 || (includeNull && r.Rank == null)).Select(r => r.Id)));
    }

    /// <summary>
    /// A definition read back from a memento has the selection and none of what the page supplied: the column's own definition
    /// gives that back, and the restored one opens again. A clone and an injected one keep ColumnsFn.
    /// </summary>
    [Test]
    public async Task ARestoredDistinctDefTakesWhatThePageSuppliedFromTheColumnsTest()
    {
        var ofTheColumn = new ListDistinctDef<Row, int?>(true)
        {
            ItemsFn = () => Rows.Where(r => r.Owner == 1),
            ValueFn = r => r.Rank,
            ColumnsFn = (model, texts) => model.AddColumn("value", new Column<DistinctRowValue<int?>, int?>("Rank"), r => r.Value),
        };
        var edited = ofTheColumn.Clone();
        await edited.PopulateAsync();
        edited.Selected.Remove(2);
        edited.IncludeNull = false;

        AFilterDef restored = JsonSerializer.Deserialize<AFilterDef>(JsonSerializer.Serialize<AFilterDef>(edited)).RequireNotNull();
        var injected = ofTheColumn.InjectParamsInto((ListDistinctDef<Row, int?>)restored);

        Assert.Multiple(async () =>
        {
            Assert.That(restored, Is.EqualTo(edited), "the same definition after the round trip");
            Assert.That((injected.Selected, injected.IncludeNull), Is.EqualTo((edited.Selected, false)), "the user's choices");
            Assert.That(injected.ColumnsFn, Is.SameAs(ofTheColumn.ColumnsFn));
            Assert.That(edited.ColumnsFn, Is.SameAs(ofTheColumn.ColumnsFn), "kept by Clone");
            Assert.That((await injected.PopulateAsync()).Select(v => v.Value), Is.EquivalentTo(new int?[] { 2, 10 }), "it reads its values again");
            Assert.That(injected.Selected, Is.EquivalentTo(new int?[] { 10 }), "keeping the selection");
        });
    }

    /// <summary>The dialog lists the values one per row, in their own order: 2 before 10.</summary>
    [Test]
    public void DistinctDialogListsTheValuesInTheirOwnOrderTest()
    {
        using BunitContext ctx = NewContext();
        var def = OwnerOne(r => r.Rank);

        var cut = ctx.Render<DistinctDefRenderer<ListDistinctDef<Row, int?>, int?>>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 4);   // include-null, select-all, one per value

        Assert.Multiple(() =>
        {
            Assert.That(Cells(cut), Is.EqualTo(new[] { "2", "10" }));
            Assert.That(cut.FindAll("input[type=checkbox]").Select(i => i.HasAttribute("checked")), Is.All.True, "started full");
        });
    }

    /// <summary>The films kept are those cast by an actor selected, with those of no cast by IncludeNullOrEmpty.</summary>
    [Test]
    public async Task FiltersTheCollectionByTheRowsSelectedTest()
    {
        var def = CastDef();
        IList<Actor> rows = await def.PopulateAsync();
        def.Selected.Add(1);
        var noEmpty = def.Clone();
        noEmpty.IncludeNullOrEmpty = false;

        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(r => r.Name), Is.EquivalentTo(new[] { "Ann", "Bob", "Cy" }));
            Assert.That(Titles(def), Is.EqualTo(new[] { "Alpha", "Gamma" }), "Ann's film, and the one with no cast");
            Assert.That(Titles(noEmpty), Is.EqualTo(new[] { "Alpha" }), "without the empty cast");
        });
    }

    /// <summary>Every row selected, opened again once a row was added to the list, shows that row selected too.</summary>
    [Test]
    public async Task ReopenedWithEveryRowSelectedSelectsARowAddedSinceTest()
    {
        var def = CastDef(startFull: true);
        await def.PopulateAsync();
        _actors.Add(new(4, "Dee"));
        var reopened = def.Clone();   // as the dialog does
        await reopened.PopulateAsync();

        Assert.That(reopened.Selected, Is.EquivalentTo(new[] { 1, 2, 3, 4 }));
    }

    /// <summary>
    /// A definition read back from a memento has the selection and none of what the page supplied, the key expression
    /// included: the column's own gives that back, and the restored one reads and filters again. Not given back, it fails when
    /// it filters rather than filtering on a key it does not have.
    /// </summary>
    [Test]
    public async Task ARestoredValuesInSetDefTakesWhatThePageSuppliedFromTheColumnsTest()
    {
        var ofTheColumn = CastDef(startFull: true);
        var edited = ofTheColumn.Clone();
        await edited.PopulateAsync();
        edited.Selected.Remove(1);

        AFilterDef restored = JsonSerializer.Deserialize<AFilterDef>(JsonSerializer.Serialize<AFilterDef>(edited)).RequireNotNull();
        var injected = ofTheColumn.InjectParamsInto((ListValuesInSetDef<int, Actor, int>)restored);

        Assert.Multiple(async () =>
        {
            Assert.That(restored, Is.EqualTo(edited), "the same definition after the round trip");
            Assert.That(() => restored.Includes(new[] { 2 }.AsQueryable()),
                Throws.InvalidOperationException.With.Message.Contains("RestoreMemento"), "not given back");
            Assert.That(injected.Selected, Is.EquivalentTo(new[] { 2, 3 }), "the user's choices");
            Assert.That((await injected.PopulateAsync()).Select(r => r.Id), Is.EquivalentTo(new[] { 1, 2, 3 }), "it reads its rows again");
            Assert.That(Titles(injected), Is.EqualTo(new[] { "Alpha", "Beta", "Gamma" }), "and filters on the items' keys");
        });
    }

    /// <summary>Without ColumnsFn the dialog lists each row's text in one column, sorted.</summary>
    [Test]
    public void ValuesInSetDialogWithoutColumnsFnListsTheRowsTextTest()
    {
        using BunitContext ctx = NewContext();
        var def = CastDef(startFull: true);

        var cut = ctx.Render<ListValuesInSetDefRenderer<int, Actor, int>>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 5);   // include-null, select-all, one per row

        Assert.Multiple(() =>
        {
            Assert.That(Cells(cut), Is.EqualTo(new[] { "Ann", "Bob", "Cy" }), "listed unsorted, shown sorted");
            Assert.That(cut.Markup, Does.Contain("Value"), "the column's label");
        });
    }

    /// <summary>The dialog lists the rows in the columns ColumnsFn adds, in the order it sets.</summary>
    [Test]
    public void ValuesInSetDialogShowsTheColumnsGivenTest()
    {
        using BunitContext ctx = NewContext();
        var def = new ListValuesInSetDef<int, Actor, int>(id => id, startFull: true)
        {
            RowsFn = () => _actors,
            RowKeyFn = a => a.Id,
            ColumnsFn = (model, texts) =>
            {
                model.AddColumn("name", new Column<Actor, string>("Actor"), a => a.Name);
                model.SetSortedColumn("name", false);
            },
        };

        var cut = ctx.Render<ListValuesInSetDefRenderer<int, Actor, int>>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 5);

        Assert.Multiple(() =>
        {
            Assert.That(Cells(cut), Is.EqualTo(new[] { "Cy", "Bob", "Ann" }), "sorted by name, descending");
            Assert.That(cut.Markup, Does.Contain("Actor"), "the column's label");
        });
    }

    public enum Genre
    {
        Drama,
        Comedy,
        Horror,
    }

    public sealed record GenreRow(Genre Value);

    public sealed record Show(string Title, Genre[] Genres);

    /// <summary>
    /// A collection of enums takes a values-in-set filter like any other collection: EnumDef filters one value per row, so
    /// it cannot take the column.
    /// </summary>
    [Test]
    public async Task FiltersACollectionOfEnumsTest()
    {
        ListValuesInSetDef<Genre, GenreRow, Genre> def = new(g => g, false)
        {
            RowsFn = () => Enum.GetValues<Genre>().Select(g => new GenreRow(g)).ToList(),
            RowKeyFn = r => r.Value,
            IncludeNullOrEmpty = false,
        };
        IList<GenreRow> rows = await def.PopulateAsync();
        def.Selected.Add(Genre.Comedy);
        DataGridModel<Show> model = new([new("Alpha", [Genre.Drama, Genre.Comedy]), new("Beta", [Genre.Horror]), new("Gamma", [])]);
        model.AddColumn("Genres", new Column<Show, IQueryable<Genre>>("Genres") { Sortable = false }, s => s.Genres.AsQueryable());

        model.ApplyFilters([new("Genres", def)]);

        AFilterDef restored = JsonSerializer.Deserialize<AFilterDef>(JsonSerializer.Serialize<AFilterDef>(def)).RequireNotNull();
        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(r => r.Value), Is.EqualTo(Enum.GetValues<Genre>()));
            Assert.That(Enumerable.Range(0, model.GetRowCount()).Select(i => model.GetItem(i).Title), Is.EqualTo(new[] { "Alpha" }));
            Assert.That(restored, Is.EqualTo(def), "it persists");
        });
    }

    /// <summary>
    /// The dialog's list offers no filter of its own, so a column the host adds through ColumnsFn of a type the factory has no
    /// definition for, a byte here, opens the dialog.
    /// </summary>
    [Test]
    public void TheValuesInSetDialogsListTakesNoFilterTest()
    {
        using BunitContext ctx = NewContext();
        var def = new ListValuesInSetDef<int, Actor, int>(id => id, startFull: true)
        {
            RowsFn = () => _actors,
            RowKeyFn = a => a.Id,
            ColumnsFn = (model, texts) => model.AddColumn("rank", new Column<Actor, byte>("Rank"), a => (byte)a.Id),
        };

        var cut = ctx.Render<ListValuesInSetDefRenderer<int, Actor, int>>(ps => ps.Add(r => r.FilterDef, def));
        cut.WaitForState(() => cut.FindAll("input[type=checkbox]").Count >= 5);   // include-null, select-all, one per row

        Assert.That(cut.FindAll(".icon.filter"), Is.Empty);
    }

    /// <summary>A model that cannot filter asks no definition for its columns: a collection column without one registers.</summary>
    [Test]
    public void ACollectionColumnOnAModelThatCannotFilterRegistersTest()
    {
        using BunitContext ctx = NewContext();
        GridModel<Film> model = new([.. Films]);
        model.AddColumn("Title", new Column<Film, string>("Title"), f => f.Title);
        model.AddColumn("Cast", new Column<Film, IQueryable<int>>("Cast") { Sortable = false }, f => f.Cast.AsQueryable());

        var cut = ctx.Render<MultiSelGrid<Film>>(ps => ps.Add(g => g.Model, model)
            .Add(g => g.SelectionModel, new SetSelectionModel<Film>(new HashSet<Film>(), defensiveCopy: false)).Add(g => g.Spinner, new NoSpinner()));

        Assert.That(cut.Markup, Does.Contain("Alpha"));
    }
}
