using Bunit;
using Glazor.Grds;
using Glazor.Grds.Filters;
using Glazor.Grds.Mdls;
using Microsoft.AspNetCore.Components;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Glazor.Tests;

/// <summary>
/// The rules a filter follows whatever brings it, the dialog, the setters or a restore: the column's definition decides what it
/// takes, a filter that filters nothing on a column is dropped, and a definition comes back from a memento as it was saved.
/// </summary>
public class FilterRulesTests
{
    private sealed record Product(string Code, string Name, decimal Price, decimal? Discount);

    private static DataGridModel<Product> ModelOf()
    {
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, 5), new("C3", "c", 3, 10)]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Fixed = true }, p => p.Code);
        model.AddColumn("Name", new Column<Product, string>("Name"), p => p.Name);
        model.AddColumn("Price", new Column<Product, decimal>("Price"), p => p.Price);
        model.AddColumn("Discount", new Column<Product, decimal?>("Discount"), p => p.Discount);
        return model;
    }

    private static IRenderedComponent<Grigliaria<Product>> RenderGrid(BunitContext ctx, IDataGridModel<Product> model)
        => ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()));

    /// <summary>
    /// A filter of another kind than its column's, put on the model directly, opens the dialog on the column's own kind: OK
    /// applies it instead of throwing from the click.
    /// </summary>
    [Test]
    public async Task TheDialogOpensOnTheColumnsKindOverAFilterOfAnotherKindTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        model.ApplyFilters([new("Price", new DefaultDef { Value = "2" })]);
        var cut = RenderGrid(ctx, model);
        await cut.InvokeAsync(() => cut.Instance.ShowFilterDialogAsync("Price", null));
        var dialog = cut.FindComponent<FilterDefDlg>();
        Assert.That(dialog.FindComponents<NumberDefRenderer<decimal>>(), Has.Count.EqualTo(1), "the column's own editor");
        await dialog.FindAll("button.ok")[^1].ClickAsync(new());
        Assert.That(cut.Instance.GetFilter("Price"), Is.Null, "an untouched number filter is void");
    }

    /// <summary>On a column that holds no null, a filter whose only effect is to leave out null filters nothing: it is dropped.</summary>
    [Test]
    public async Task AFilterThatOnlyLeavesOutNullIsVoidOnAColumnWithoutNullTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        var cut = RenderGrid(ctx, model);
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Price", new NumberDef<decimal> { IncludeNull = false }));
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Discount", new NumberDef<decimal> { IncludeNull = false }));
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.HasFilter("Price"), Is.False, "Price holds no null");
            Assert.That(cut.Instance.HasFilter("Discount"), Is.True, "Discount does");
            Assert.That(model.GetRowCount(), Is.EqualTo(2));
        });

        Memento saved = new(null, new Dictionary<string, AFilterDef> { ["Price"] = new NumberDef<decimal> { IncludeNull = false } }, []);
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(saved));
        Assert.That(cut.Instance.GetFilters(), Is.Empty, "nor does a restore keep one");
    }

    // A host's subclass with state of its own that filters something
    private sealed class NonZeroDef : NumberDef<decimal>
    {
        public bool ExcludeZero { get; set; }

        public override bool IsVoid() => !ExcludeZero && base.IsVoid();

        // protected internal only because the tests see the library's internals: a host writes protected
        protected internal override bool IsVoidButForNull() => !ExcludeZero && base.IsVoidButForNull();

        public override bool Includes(object? value) => !(ExcludeZero && value is decimal d && d == 0) && base.Includes(value);

        public override NonZeroDef Clone() => new() { ExcludeZero = ExcludeZero, IncludeNull = IncludeNull, From = From, To = To };
    }

    // A factory of the host's own that gives Price the subclass
    private sealed class NonZeroFactory : FilterDefFactory
    {
        public override AFilterDef CreateDefinition<TGridItem>(IDataGridModel<TGridItem> model, string columnName, IColumn<TGridItem> column) =>
            columnName == "Price" ? new NonZeroDef() : base.CreateDefinition(model, columnName, column);
    }

    /// <summary>
    /// A subclass whose own state filters something, with null left out and no bound, is not void on a column that holds no
    /// null: its IsVoidButForNull says so.
    /// </summary>
    [Test]
    public async Task ASubclassWithStateOfItsOwnIsNotVoidOnAColumnWithoutNullTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C0", "z", 0, null), new("C1", "a", 1, null), new("C2", "b", 2, 5)]);
        model.AddColumn("Price", new Column<Product, decimal>("Price"), p => p.Price);
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.FilterDefFactory, new NonZeroFactory()));
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Price", new NonZeroDef { ExcludeZero = true, IncludeNull = false }));
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.HasFilter("Price"), Is.True);
            Assert.That(model.GetRowCount(), Is.EqualTo(2));
        });
    }

    /// <summary>
    /// A SetDef built in code with a value its candidates do not hold is a mistake: the setters refuse it rather than drop the
    /// value, which left a filter showing no row, or, with no candidates, every row.
    /// </summary>
    [Test]
    public void ASetDefSelectingOutsideItsCandidatesIsRefusedTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null)]);
        model.AddColumn("Name", new Column<Product, string>("Name") { FilterDef = new SetDef<string>(false) { AllValues = ["a", "b"] } }, p => p.Name);
        var cut = RenderGrid(ctx, model);
        SetDef<string> outside = new(false) { AllValues = ["a", "b"] };
        outside.Selected.Add("c");
        SetDef<string> noCandidates = new(false) { AllValues = [] };
        noCandidates.Selected.Add("a");
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentException>(() => cut.InvokeAsync(() => cut.Instance.SetFilter("Name", outside)).GetAwaiter().GetResult());
            Assert.Throws<ArgumentException>(() => cut.InvokeAsync(() => cut.Instance.SetFilters(new Dictionary<string, AFilterDef> { ["Name"] = noCandidates }))
                .GetAwaiter().GetResult());
            Assert.That(cut.Instance.GetFilters(), Is.Empty);
        });
    }

    /// <summary>
    /// A definition passed to a setter without what the page supplies, as one read back from JSON, takes it from the column's own,
    /// as a restore gives it: its dialog lists the values instead of failing in the render.
    /// </summary>
    [Test]
    public async Task ASetterInjectsWhatTheColumnsDefinitionSuppliesTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        ListDistinctDef<Product, string> own = new(false) { ItemsFn = () => model.GetData(), ValueFn = p => p.Name };
        model.AddColumn("Name", new Column<Product, string>("Name") { FilterDef = own }, p => p.Name);
        var cut = RenderGrid(ctx, model);
        ListDistinctDef<Product, string> bare = new(false);   // no ItemsFn, as JSON gives it
        bare.Selected.Add("a");
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Name", bare));
        Assert.That(((ListDistinctDef<Product, string>)cut.Instance.GetFilter("Name")!).ItemsFn, Is.Not.Null);
        await cut.InvokeAsync(() => cut.Instance.ShowFilterDialogAsync("Name", null));
        Assert.That(cut.FindComponent<FilterDefDlg>().Markup, Does.Contain("b"), "the values listed");
    }

    /// <summary>SetFilters replaces every filter, those a restore set aside for a column not registered yet too.</summary>
    [Test]
    public async Task SetFiltersDropsWhatARestoreSetAsideTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = ModelOf();
        var cut = RenderGrid(ctx, model);
        Memento saved = new(null, new Dictionary<string, AFilterDef> { ["Later"] = new DefaultDef { Value = "a" } }, []);
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(saved));
        await cut.InvokeAsync(() => cut.Instance.SetFilters(new Dictionary<string, AFilterDef>()));
        model.AddColumn("Later", new Column<Product, string>("Later"), p => p.Name);
        cut.Render();
        Assert.That(cut.Instance.GetFilters(), Is.Empty);
    }

    /// <summary>
    /// A markup column that registers again as not filterable loses its filter, as a restore drops it: the user could no longer
    /// clear it. A filter the host puts on the model for a column the user never could filter stays.
    /// </summary>
    [Test]
    public async Task AColumnThatTurnsUnfilterableLosesItsFilterTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Filterable = false }, p => p.Code);
        model.ApplyFilters([new("Code", new DefaultDef { Value = "C1" })]);
        static RenderFragment Columns(bool filterable) => builder =>
        {
            builder.OpenComponent<GridColumn<Product, string>>(0);
            builder.AddAttribute(1, "Name", "Name");
            builder.AddAttribute(2, "Property", (Func<Product, string>)(p => p.Name));
            builder.AddAttribute(3, "Filterable", filterable);
            builder.CloseComponent();
        };
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ChildContent, Columns(true)));
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Name", new DefaultDef { Value = "a" }));
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns(false)));
        cut.Render();
        Assert.That(cut.Instance.GetFilters().Keys, Is.EqualTo(new[] { "Code" }));
    }

    private sealed record Reading(double? Value);

    /// <summary>
    /// NaN is not a value to filter on: a range or a set takes it as it takes null, by "Include null", a NaN bound is no bound,
    /// and the values a DistinctDef offers leave it out as they leave out null.
    /// </summary>
    [Test]
    public async Task NaNPassesAsNullTest()
    {
        ListDistinctDef<Reading, double?> distinct = new(true) { ItemsFn = () => [new(1), new(double.NaN), new(null)], ValueFn = r => r.Value };
        var offered = (await distinct.PopulateAsync()).Select(r => r.Value).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(new NumberDef<double> { From = 0 }.Includes(double.NaN), Is.True, "Include null on");
            Assert.That(new NumberDef<double> { To = 5, IncludeNull = false }.Includes(double.NaN), Is.False, "Include null off");
            Assert.That(new NumberDef<float> { From = 0, IncludeNull = false }.Includes(float.NaN), Is.False);
            Assert.That(new NumberDef<double> { From = double.NaN }.IsVoid(), Is.True, "a NaN bound is no bound");
            Assert.That(new NumberDef<double> { From = double.NaN, IncludeNull = false }.Includes(5.0), Is.True);
            Assert.That(offered, Is.EqualTo(new double?[] { 1 }), "NaN is not a value offered");
            distinct.IncludeNull = false;
            Assert.That(distinct.Includes(double.NaN), Is.False, "a set leaves it out with null");
            distinct.IncludeNull = true;
            Assert.That(distinct.Includes(double.NaN), Is.True);
        });
    }

    private enum Colour { Red, Green, Blue }

    private sealed class ColourDef : EnumDef
    {
        public ColourDef() : base(typeof(Colour), false)
        {
        }

        public override ColourDef Clone()
        {
            ColourDef res = new() { IncludeNull = IncludeNull };
            res.Selected.UnionWith(Selected);
            return res;
        }
    }

    private sealed class TagDef : SetDef<string>
    {
        [SetsRequiredMembers]
        public TagDef() : base(false)
        {
            AllValues = [];
        }
    }

    /// <summary>
    /// A subclass of EnumDef or SetDef comes back from a memento as itself and equal to what was saved, as the other definitions
    /// do; a ListDistinctDef saved without its selection, as a store written by hand may hold it, reads as none selected.
    /// </summary>
    [Test]
    public void ADefinitionComesBackAsItsOwnClassTest()
    {
        ColourDef colours = new();
        colours.Selected.Add(Colour.Red);
        TagDef tags = new() { AllValues = ["a", "b"] };
        tags.Selected.Add("a");
        Memento saved = new(null, new Dictionary<string, AFilterDef> { ["Colour"] = colours, ["Tag"] = tags }, []);
        Memento read = JsonSerializer.Deserialize<Memento>(JsonSerializer.Serialize(saved))!;
        Assert.Multiple(() =>
        {
            Assert.That(read.FiltersDefs["Colour"], Is.TypeOf<ColourDef>().And.EqualTo(colours));
            Assert.That(read.FiltersDefs["Tag"], Is.TypeOf<TagDef>().And.EqualTo(tags));
            Assert.That(((TagDef)read.FiltersDefs["Tag"]).StartFull(), Is.False);
        });

        string json = JsonSerializer.Serialize(new Memento(null, new Dictionary<string, AFilterDef> { ["Name"] = new ListDistinctDef<Product, string>(false) }, []));
        string noSelection = System.Text.RegularExpressions.Regex.Replace(json, @",?""Selected"":\[[^\]]*\]", "");
        Assert.That(((ListDistinctDef<Product, string>)JsonSerializer.Deserialize<Memento>(noSelection)!.FiltersDefs["Name"]).Selected, Is.Empty);
    }

    /// <summary>A definition whose type name runs past the parser's default of 20 nodes, a few nullable or generic types, restores.</summary>
    [Test]
    public void ADefinitionWithALongTypeNameRestoresTest()
    {
        var def = new ListValuesInSetDef<int?, Tuple<int?, long?, decimal?, DateTime?>, ValueTuple<int?, long?>>(v => new ValueTuple<int?, long?>(v, null), false);
        Memento saved = new(null, new Dictionary<string, AFilterDef> { ["Any"] = def }, []);
        Memento read = JsonSerializer.Deserialize<Memento>(JsonSerializer.Serialize(saved))!;
        Assert.That(read.FiltersDefs["Any"].GetType(), Is.EqualTo(def.GetType()));
    }

    /// <summary>
    /// A filter of another kind than its column's is refused even when it would filter nothing there: a text filter that only
    /// leaves out null, on a number column that holds none, throws as it does elsewhere.
    /// </summary>
    [Test]
    public void AFilterOfAnotherKindIsRefusedThoughVoidOnTheColumnTest()
    {
        using BunitContext ctx = NewContext();
        var cut = RenderGrid(ctx, ModelOf());
        Assert.Throws<ArgumentException>(() => cut.InvokeAsync(() => cut.Instance.SetFilter("Price", new DefaultDef { IncludeNull = false }))
            .GetAwaiter().GetResult());
    }

    private sealed class NameDistinctDef : ListDistinctDef<Product, string>
    {
        public NameDistinctDef(bool startFull) : base(startFull)
        {
        }

        public override NameDistinctDef Clone()
        {
            NameDistinctDef res = new(StartFull()) { ItemsFn = ItemsFn, ValueFn = ValueFn, IncludeNull = IncludeNull };
            res.Selected.UnionWith(Selected);
            return res;
        }
    }

    /// <summary>
    /// A definition given without what the page supplies takes it from a clone of the column's own, so a column whose definition
    /// is a subclass keeps that class, from a setter as from a restore, with the selection that was given.
    /// </summary>
    [Test]
    public async Task AnInjectedFilterKeepsTheClassOfTheColumnsDefinitionTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        model.AddColumn("Name", new Column<Product, string>("Name") { FilterDef = new NameDistinctDef(false) { ItemsFn = () => model.GetData(), ValueFn = p => p.Name } },
            p => p.Name);
        var cut = RenderGrid(ctx, model);
        ListDistinctDef<Product, string> bare = new(false);
        bare.Selected.Add("a");
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Name", bare));
        Assert.That(cut.Instance.GetFilter("Name"), Is.TypeOf<NameDistinctDef>());
        Assert.That(((NameDistinctDef)cut.Instance.GetFilter("Name")!).Selected, Is.EquivalentTo(new[] { "a" }));

        bare.Selected.Clear();
        bare.Selected.Add("b");
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(new Memento(null, new Dictionary<string, AFilterDef> { ["Name"] = bare }, [])));
        Assert.That(cut.Instance.GetFilter("Name"), Is.TypeOf<NameDistinctDef>());
        Assert.That(((NameDistinctDef)cut.Instance.GetFilter("Name")!).Selected, Is.EquivalentTo(new[] { "b" }));
    }

    /// <summary>
    /// A markup column that registers again with another type loses a filter it can no longer take, as one turned unfilterable
    /// does: the grid renders on, with the filter gone.
    /// </summary>
    [Test]
    public async Task AColumnThatChangesTypeLosesAFilterItNoLongerTakesTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        static RenderFragment Columns(bool asNumber) => builder =>
        {
            if (asNumber)
            {
                builder.OpenComponent<GridColumn<Product, decimal>>(0);
                builder.AddAttribute(1, "Name", "Value");
                builder.AddAttribute(2, "Property", (Func<Product, decimal>)(p => p.Price));
            }
            else
            {
                builder.OpenComponent<GridColumn<Product, string>>(3);
                builder.AddAttribute(4, "Name", "Value");
                builder.AddAttribute(5, "Property", (Func<Product, string>)(p => p.Name));
            }
            builder.CloseComponent();
        };
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ChildContent, Columns(true)));
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Value", new NumberDef<decimal> { From = 2 }));
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns(false)));
        cut.Render();
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.GetFilters(), Is.Empty);
            Assert.That(model.GetRowCount(), Is.EqualTo(2));
        });
    }

    private sealed record NumberHolder(NumberDef<int> Def);

    /// <summary>A property typed by a definition's own class refuses a stored definition of another class with a JsonException.</summary>
    [Test]
    public void APropertyTypedByADefinitionsClassRefusesAnotherTest()
    {
        JsonSerializerOptions options = new() { Converters = { FilterDefFactory.Default } };
        string json = JsonSerializer.Serialize(new Dictionary<string, AFilterDef> { ["Def"] = new BoolDef { Value = BoolDef.BoolValue.True } }, options);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<NumberHolder>(json, options));
    }

    private sealed class MonthDef : DateDef<DateOnly>
    {
        protected internal override Microsoft.AspNetCore.Components.Forms.InputDateType GetInputDateType() => Microsoft.AspNetCore.Components.Forms.InputDateType.Month;

        public override MonthDef Clone() => new() { IncludeNull = IncludeNull, From = From, To = To };
    }

    /// <summary>With a month input, a To on a month's first day covers that whole month, December 9999 included.</summary>
    [Test]
    public void AMonthInputCoversTheWholeToMonthTest()
    {
        MonthDef february = new() { To = new DateOnly(2026, 2, 1) };
        MonthDef last = new() { To = new DateOnly(9999, 12, 1) };
        Assert.Multiple(() =>
        {
            Assert.That(february.Includes(new DateOnly(2026, 2, 28)), Is.True);
            Assert.That(february.Includes(new DateOnly(2026, 3, 1)), Is.False);
            Assert.That(last.Includes(new DateOnly(9999, 12, 31)), Is.True);
        });
    }

    private sealed record Painted(string Code, Colour Colour);

    /// <summary>An EnumDef selecting a value that is not a member of its enum is refused by the setters, as a SetDef is.</summary>
    [Test]
    public void AnEnumDefSelectingAnUndefinedValueIsRefusedTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Painted> model = new([new("P1", Colour.Red)]);
        model.AddColumn("Colour", new Column<Painted, Colour>("Colour"), p => p.Colour);
        var cut = ctx.Render<Grigliaria<Painted>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()));
        EnumDef undefined = new(typeof(Colour), false);
        undefined.Selected.Add((Colour)7);
        Assert.Throws<ArgumentException>(() => cut.InvokeAsync(() => cut.Instance.SetFilter("Colour", undefined)).GetAwaiter().GetResult());
    }

    private enum Size { Small, Large }

    /// <summary>
    /// An EnumDef must be over its column's enum: on a column typed <see cref="Enum"/>, which does not tell, the setters refuse
    /// one over another enum and a restore drops it, and the dialog over one the model holds opens on the column's own.
    /// </summary>
    [Test]
    public async Task AnEnumDefOverAnotherEnumIsRefusedTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Painted> model = new([new("P1", Colour.Red)]);
        model.AddColumn("Colour", new Column<Painted, Enum>("Colour") { FilterDef = new EnumDef(typeof(Colour), true) }, p => p.Colour);
        model.AddColumn("Plain", new Column<Painted, Colour>("Plain"), p => p.Colour);
        var cut = ctx.Render<Grigliaria<Painted>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()));
        EnumDef sizes = new(typeof(Size), false);
        sizes.Selected.Add(Size.Small);
        Assert.Throws<ArgumentException>(() => cut.InvokeAsync(() => cut.Instance.SetFilter("Colour", sizes)).GetAwaiter().GetResult());
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(new Memento(null, new Dictionary<string, AFilterDef> { ["Colour"] = sizes }, [])));
        Assert.That(cut.Instance.GetFilters(), Is.Empty, "a restore drops it");

        model.ApplyFilters([new("Plain", sizes)]);
        await cut.InvokeAsync(() => cut.Instance.ShowFilterDialogAsync("Plain", null));
        var dialog = cut.FindComponent<FilterDefDlg>();
        Assert.That(dialog.Markup, Does.Contain("Red").And.Not.Contain("Small"), "the column's own members");
        await dialog.FindAll("button.ok")[^1].ClickAsync(new());
        Assert.That(cut.Instance.GetFilter("Plain"), Is.Null, "every member selected is void");
    }

    /// <summary>
    /// The dialog over a filter takes what the page supplies from the column's definition now: a markup column registered again
    /// with another one lists the values the new one reads, as a restore would give them.
    /// </summary>
    [Test]
    public async Task TheDialogInjectsFromTheColumnsCurrentDefinitionTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null)]);
        static RenderFragment Columns(string other) => builder =>
        {
            builder.OpenComponent<GridColumn<Product, string>>(0);
            builder.AddAttribute(1, "Name", "Name");
            builder.AddAttribute(2, "Property", (Func<Product, string>)(p => p.Name));
            builder.AddAttribute(3, "FilterDef", (AFilterDef<string>)new ListDistinctDef<Product, string>(false)
            {
                ItemsFn = () => [new("C1", "a", 1, null), new("C2", other, 2, null)],
                ValueFn = p => p.Name,
            });
            builder.CloseComponent();
        };
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ChildContent, Columns("alpha")));
        ListDistinctDef<Product, string> bare = new(false);
        bare.Selected.Add("a");
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Name", bare));
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns("beta")));
        await cut.InvokeAsync(() => cut.Instance.ShowFilterDialogAsync("Name", null));
        Assert.That(cut.FindComponent<FilterDefDlg>().Markup, Does.Contain("beta").And.Not.Contain("alpha"));
    }

    /// <summary>
    /// A markup column registered again as one that holds no null loses a filter that only leaves out null, as the setters and a
    /// restore drop it: it would show as a filter and filter nothing.
    /// </summary>
    [Test]
    public async Task AColumnThatTurnsNonNullableLosesANullOnlyFilterTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, 5)]);
        static RenderFragment Columns(bool nullable) => builder =>
        {
            if (nullable)
            {
                builder.OpenComponent<GridColumn<Product, decimal?>>(0);
                builder.AddAttribute(1, "Name", "Value");
                builder.AddAttribute(2, "Property", (Func<Product, decimal?>)(p => p.Discount));
            }
            else
            {
                builder.OpenComponent<GridColumn<Product, decimal>>(3);
                builder.AddAttribute(4, "Name", "Value");
                builder.AddAttribute(5, "Property", (Func<Product, decimal>)(p => p.Price));
            }
            builder.CloseComponent();
        };
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ChildContent, Columns(true)));
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Value", new NumberDef<decimal> { IncludeNull = false }));
        Assert.That(cut.Instance.HasFilter("Value"), Is.True);
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns(false)));
        cut.Render();
        Assert.That(cut.Instance.GetFilters(), Is.Empty);

        // a host's own on the model, void there already, stays: on a column registered again, and when a grid takes the model
        model.ApplyFilters([new("Value", new NumberDef<decimal> { IncludeNull = false })]);
        cut.Render();
        cut.Render();
        Assert.That(cut.Instance.HasFilter("Value"), Is.True, "a markup column");
        DataGridModel<Product> coded = ModelOf();
        coded.ApplyFilters([new("Price", new NumberDef<decimal> { IncludeNull = false })]);
        var other = RenderGrid(ctx, coded);
        other.Render();
        Assert.That(other.Instance.HasFilter("Price"), Is.True, "a column added in code");
    }

    /// <summary>
    /// A stored SetDef selecting a value its candidates do not hold, as only a store edited by hand has, restores without it, as
    /// an EnumDef drops a member: the grid then holds a filter its own setters take back.
    /// </summary>
    [Test]
    public async Task ARestoredSetDefDropsValuesOutsideItsCandidatesTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        model.AddColumn("Name", new Column<Product, string>("Name") { FilterDef = new SetDef<string>(false) { AllValues = ["a", "b"] } }, p => p.Name);
        var cut = RenderGrid(ctx, model);
        SetDef<string> saved = new(false) { AllValues = ["a", "b"] };
        saved.Selected.Add("a");
        string json = JsonSerializer.Serialize(new Memento(null, new Dictionary<string, AFilterDef> { ["Name"] = saved }, []));
        string edited = json.Replace("\"Selected\":[\"a\"]", "\"Selected\":[\"a\",\"z\"]");
        Assert.That(edited, Is.Not.EqualTo(json));
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(JsonSerializer.Deserialize<Memento>(edited)!));
        Assert.That(((SetDef<string>)cut.Instance.GetFilter("Name")!).Selected, Is.EquivalentTo(new[] { "a" }));
        await cut.InvokeAsync(() => cut.Instance.SetFilters(cut.Instance.GetFilters()));
        Assert.That(model.GetRowCount(), Is.EqualTo(1));
    }

    /// <summary>
    /// An EnumDef selecting a value outside its enum, which only code can build, is dropped by a restore as the setters refuse
    /// it, and the dialog over one the model holds opens on the column's own: OK applied the held one and threw from the click.
    /// </summary>
    [Test]
    public async Task AnEnumDefOutsideItsMembersIsDroppedByARestoreAndSkippedByTheDialogTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Painted> model = new([new("P1", Colour.Red), new("P2", Colour.Green)]);
        model.AddColumn("Colour", new Column<Painted, Colour>("Colour"), p => p.Colour);
        var cut = ctx.Render<Grigliaria<Painted>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()));
        EnumDef undefined = new(typeof(Colour), false);
        undefined.Selected.Add(Colour.Red);
        undefined.Selected.Add((Colour)7);
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(new Memento(null, new Dictionary<string, AFilterDef> { ["Colour"] = undefined }, [])));
        Assert.That(cut.Instance.GetFilters(), Is.Empty, "a restore drops it");

        model.ApplyFilters([new("Colour", undefined)]);
        await cut.InvokeAsync(() => cut.Instance.ShowFilterDialogAsync("Colour", null));
        await cut.FindComponent<FilterDefDlg>().FindAll("button.ok")[^1].ClickAsync(new());
        Assert.That(cut.Instance.GetFilter("Colour"), Is.Null, "the column's own, every member selected, is void");
    }

    /// <summary>A void filter of another kind is refused as any other of that kind, rather than clearing the column's filter.</summary>
    [Test]
    public async Task AVoidFilterOfAnotherKindIsRefusedTest()
    {
        using BunitContext ctx = NewContext();
        var cut = RenderGrid(ctx, ModelOf());
        await cut.InvokeAsync(() => cut.Instance.SetFilter("Price", new NumberDef<decimal> { From = 2 }));
        Assert.Throws<ArgumentException>(() => cut.InvokeAsync(() => cut.Instance.SetFilter("Price", new DefaultDef())).GetAwaiter().GetResult());
        Assert.Throws<ArgumentException>(() => cut.InvokeAsync(() => cut.Instance.SetFilters(new Dictionary<string, AFilterDef> { ["Price"] = new DefaultDef() }))
            .GetAwaiter().GetResult());
        Assert.That(cut.Instance.HasFilter("Price"), Is.True);
    }

    /// <summary>
    /// A restore built in code drops a SetDef selecting outside its candidates whatever its "Include null": the void test that
    /// comes first trimmed it, and the filter was kept.
    /// </summary>
    [Test]
    public async Task ARestoreDropsASetDefOutsideItsCandidatesWithIncludeNullTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        model.AddColumn("Name", new Column<Product, string>("Name") { FilterDef = new SetDef<string>(false) { AllValues = ["a", "b"] } }, p => p.Name);
        var cut = RenderGrid(ctx, model);
        SetDef<string> outside = new(false) { AllValues = ["a", "b"] };
        outside.Selected.Add("a");
        outside.Selected.Add("z");
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(new Memento(null, new Dictionary<string, AFilterDef> { ["Name"] = outside }, [])));
        Assert.That(cut.Instance.GetFilters(), Is.Empty);
    }

    /// <summary>
    /// A restore puts back the layout last, so a host that saves a memento on OnLayoutChanged saves the filters restored with it,
    /// not those the grid held before.
    /// </summary>
    [Test]
    public async Task OnLayoutChangedDuringARestoreSeesTheRestoredFiltersTest()
    {
        using BunitContext ctx = NewContext();
        List<int> seen = [];
        IRenderedComponent<Grigliaria<Product>>? cut = null;
        cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, ModelOf()).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.Layoutable, true).Add(g => g.OnLayoutChanged, () => seen.Add(cut!.Instance.GetFilters().Count)));
        Memento saved = new(new GridLayout(["Code", "Name"], []), new Dictionary<string, AFilterDef> { ["Name"] = new DefaultDef { Value = "a" } }, []);
        seen.Clear();
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(saved));
        Assert.That(seen, Is.Not.Empty.And.All.EqualTo(1));
    }

    /// <summary>
    /// A markup column registering after a restore gets the filter set aside for it before the layout change it raises, so a
    /// memento saved on OnLayoutChanged holds that filter.
    /// </summary>
    [Test]
    public async Task OnLayoutChangedSeesTheFilterOfAColumnRegisteredAfterARestoreTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Fixed = true }, p => p.Code);
        static RenderFragment Columns(bool later) => builder =>
        {
            if (later)
            {
                builder.OpenComponent<GridColumn<Product, string>>(0);
                builder.AddAttribute(1, "Name", "Later");
                builder.AddAttribute(2, "Property", (Func<Product, string>)(p => p.Name));
                builder.CloseComponent();
            }
        };
        List<int> seen = [];
        IRenderedComponent<Grigliaria<Product>>? cut = null;
        cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.Layoutable, true).Add(g => g.ChildContent, Columns(false))
            .Add(g => g.OnLayoutChanged, () => seen.Add(cut!.Instance.CreateMemento().FiltersDefs.Count)));
        Memento saved = new(new GridLayout(["Code", "Later"], []), new Dictionary<string, AFilterDef> { ["Later"] = new DefaultDef { Value = "a" } }, []);
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(saved));
        seen.Clear();
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns(true)));
        Assert.That(seen, Is.Not.Empty.And.All.EqualTo(1));
    }

    /// <summary>
    /// A markup column registering again with another type loses the filter it can no longer take before the layout change it
    /// raises, so a memento saved on OnLayoutChanged does not hold it.
    /// </summary>
    [Test]
    public async Task OnLayoutChangedSeesTheFilterAColumnNoLongerTakesDroppedTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        static RenderFragment Columns(bool asNumber) => builder =>
        {
            if (asNumber)
            {
                builder.OpenComponent<GridColumn<Product, decimal>>(0);
                builder.AddAttribute(1, "Name", "Value");
                builder.AddAttribute(2, "Property", (Func<Product, decimal>)(p => p.Price));
            }
            else
            {
                builder.OpenComponent<GridColumn<Product, string>>(3);
                builder.AddAttribute(4, "Name", "Value");
                builder.AddAttribute(5, "Property", (Func<Product, string>)(p => p.Name));
            }
            builder.CloseComponent();
            if (!asNumber)
            {
                builder.OpenComponent<GridColumn<Product, string>>(6);   // a column shown: the change is a layout change
                builder.AddAttribute(7, "Name", "Extra");
                builder.AddAttribute(8, "Property", (Func<Product, string>)(p => p.Code));
                builder.CloseComponent();
            }
        };
        List<int> seen = [];
        IRenderedComponent<Grigliaria<Product>>? cut = null;
        cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.Layoutable, true).Add(g => g.ChildContent, Columns(true))
            .Add(g => g.OnLayoutChanged, () => seen.Add(cut!.Instance.CreateMemento().FiltersDefs.Count)));
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(new Memento(new GridLayout(["Value"], []),
            new Dictionary<string, AFilterDef> { ["Value"] = new NumberDef<decimal> { From = 2 } }, [])));
        seen.Clear();
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns(false)));
        Assert.That(seen, Is.Not.Empty.And.All.EqualTo(0));
    }

    /// <summary>A filter cleared in code on a column added after a restore stays cleared: the one the restore set aside does not come back.</summary>
    [Test]
    public async Task AFilterClearedInCodeWinsOverOneARestoreSetAsideTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null), new("C2", "b", 2, null)]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Fixed = true }, p => p.Code);
        var cut = RenderGrid(ctx, model);
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(
            new Memento(null, new Dictionary<string, AFilterDef> { ["Name"] = new DefaultDef { Value = "a" } }, [])));
        await cut.InvokeAsync(() =>
        {
            model.AddColumn("Name", new Column<Product, string>("Name"), p => p.Name);
            cut.Instance.SetFilter("Name", null);
        });
        cut.Render();
        Assert.That(cut.Instance.GetFilters(), Is.Empty);
    }

    /// <summary>On a grid that is not layoutable, a column leaving after a restore raises OnLayoutChanged, as it does without one.</summary>
    [Test]
    public async Task AColumnLeavingARestoredGridNotLayoutableRaisesOnLayoutChangedTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "a", 1, null)]);
        static RenderFragment Columns(bool withName) => builder =>
        {
            builder.OpenComponent<GridColumn<Product, string>>(0);
            builder.AddAttribute(1, "Name", "Code");
            builder.AddAttribute(2, "Property", (Func<Product, string>)(p => p.Code));
            builder.CloseComponent();
            if (withName)
            {
                builder.OpenComponent<GridColumn<Product, string>>(3);
                builder.AddAttribute(4, "Name", "Name");
                builder.AddAttribute(5, "Property", (Func<Product, string>)(p => p.Name));
                builder.CloseComponent();
            }
        };
        int raised = 0;
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ChildContent, Columns(true)).Add(g => g.OnLayoutChanged, () => raised++));
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(cut.Instance.CreateMemento()));
        raised = 0;
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns(false)));
        Assert.Multiple(() =>
        {
            Assert.That(cut.Instance.GetColumnsToShow(), Is.EqualTo(new[] { "Code" }));
            Assert.That(raised, Is.EqualTo(1));
        });
    }

    /// <summary>A SetFilter a pending edit refuses changes nothing: the filter a restore set aside still applies once the edit ends.</summary>
    [Test]
    public async Task ASetFilterRefusedDuringAnEditKeepsWhatARestoreSetAsideTest()
    {
        using BunitContext ctx = NewContext();
        List<Product> rows = [new("C1", "a", 1, null), new("C2", "b", 2, null)];
        EditableDataGridModel<Product> model = new(() => ValueTask.FromResult<IList<Product>>([.. rows])) { ItemKeyFn = p => p.Code };
        model.GetData().Set([.. rows]);
        model.AddColumn("Code", new Column<Product, string>("Code") { Fixed = true }, p => p.Code);
        var cut = RenderGrid(ctx, model);
        await cut.InvokeAsync(() => cut.Instance.RestoreMemento(
            new Memento(null, new Dictionary<string, AFilterDef> { ["Name"] = new DefaultDef { Value = "a" } }, [])));
        await cut.InvokeAsync(async () => await model.EditAsync());
        await cut.InvokeAsync(() => model.AddColumn("Name", new Column<Product, string>("Name"), p => p.Name));
        Assert.ThrowsAsync<InvalidOperationException>(() => cut.InvokeAsync(() => cut.Instance.SetFilter("Name", new DefaultDef { Value = "b" })));
        await cut.InvokeAsync(async () => await model.CancelAsync());
        cut.Render();
        Assert.That(cut.Instance.GetFilter("Name"), Is.EqualTo(new DefaultDef { Value = "a" }));
    }
    /// <summary>A SetDef whose AllValues hold a null comes back from a memento filtering as it did: null is no candidate there either.</summary>
    [Test]
    public void ASetDefWithANullValueRoundTripsAsTheSameFilterTest([Values] bool includeNull)
    {
        SetDef<string> def = new(true) { AllValues = ["a", null!, "b"], IncludeNull = includeNull };
        AFilterDef restored = JsonSerializer.Deserialize<AFilterDef>(JsonSerializer.Serialize<AFilterDef>(def))!;
        Assert.Multiple(() =>
        {
            Assert.That(restored.IsVoid(), Is.EqualTo(def.IsVoid()));
            Assert.That(restored.Includes("zzz"), Is.EqualTo(def.Includes("zzz")), "a value it does not list");
        });
    }

    private sealed record Tag(string V);

    /// <summary>
    /// A sorted markup column that registers again with values that cannot be compared loses its sort, as it loses a filter it can
    /// no longer take: kept, the next change of the rows would sort on it and throw in the render.
    /// </summary>
    [Test]
    public async Task AColumnRetypedToValuesThatCannotBeComparedLosesItsSortTest()
    {
        using BunitContext ctx = NewContext();
        DataGridModel<Product> model = new([new("C1", "ab", 2, null), new("C2", "aa", 1, null), new("C3", "x", 3, null)]);
        model.AddColumn("Name", new Column<Product, string>("Name"), p => p.Name);
        static RenderFragment Columns(bool asTag) => builder =>
        {
            if (!asTag)
            {
                builder.OpenComponent<GridColumn<Product, decimal>>(0);
                builder.AddAttribute(1, "Name", "Value");
                builder.AddAttribute(2, "Property", (Func<Product, decimal>)(p => p.Price));
            }
            else
            {
                builder.OpenComponent<GridColumn<Product, Tag>>(3);
                builder.AddAttribute(4, "Name", "Value");
                builder.AddAttribute(5, "Property", (Func<Product, Tag>)(p => new Tag(p.Name)));
                builder.AddAttribute(6, "Sortable", false);
            }
            builder.CloseComponent();
        };
        var cut = ctx.Render<Grigliaria<Product>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ChildContent, Columns(false)));
        await cut.InvokeAsync(() => model.SetSortedColumn("Value", true));
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns(true)));
        Assert.That(model.GetSortedColumns().FirstOrDefault()?.Name, Is.Null);
        Assert.DoesNotThrowAsync(async () =>
        {
            await cut.InvokeAsync(() => cut.Instance.SetFilter("Name", new DefaultDef { Value = "a" }));
            cut.Render();
        }, "the next change of the rows");
    }

    private sealed record Money(decimal Amount, string Currency);

    private sealed record Item(int Id, string Name, Money Price);

    // A model that compares a type of its own, which is not IComparable
    private sealed class PriceModel(IEnumerable<Item> items) : DataGridModel<Item>(items)
    {
        protected override IComparer<object>? GetComparerForColumn(int columnIdx) => GetColumnName(columnIdx) == "Price"
            ? Comparer<object>.Create((a, b) => ((Money)a).Amount.CompareTo(((Money)b).Amount))
            : base.GetComparerForColumn(columnIdx);
    }

    /// <summary>
    /// A sort set in code on a column the user cannot sort, whose values the model's own comparer compares, stays through the
    /// first render and a column added beside it: only a column that comes back unable to compare its values loses its sort.
    /// </summary>
    [Test]
    public async Task ASortInCodeOnAColumnTheModelComparesStaysTest()
    {
        using BunitContext ctx = NewContext();
        PriceModel model = new([new(1, "B", new(20, "EUR")), new(2, "C", new(5, "EUR")), new(3, "A", new(12, "EUR"))]);
        model.AddColumn("Name", new Column<Item, string>("Name"), i => i.Name);
        model.AddColumn("Price", new Column<Item, Money>("Price") { Sortable = false }, i => i.Price);
        model.SetSortedColumn("Price", true);
        var cut = ctx.Render<Grigliaria<Item>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner()));
        Assert.That(model.GetSortedColumns().FirstOrDefault()?.Name, Is.EqualTo("Price"), "the first render");
        await cut.InvokeAsync(() => model.AddColumn("Id", new Column<Item, int>("Id"), i => i.Id));
        cut.Render();
        Assert.That(model.GetSortedColumns().FirstOrDefault()?.Name, Is.EqualTo("Price"), "a column added beside it");
    }
    public enum Renamed
    {
        Open = 1,
        Closed = 2,
        Shut = 2,   // the name it had before, kept for what was saved under it
    }

    /// <summary>
    /// A saved EnumDef selecting a name its enum keeps as an alias of a renamed member restores that member; a number or a list
    /// is still no member name.
    /// </summary>
    [Test]
    public void AnEnumDefRestoresANameKeptAsAnAliasTest()
    {
        string Json(string member) => "{\"defType\":\"" + FilterDefFactory.TypeName(typeof(EnumDef)) + "\",\"def\":{\"EnumType\":\""
            + FilterDefFactory.TypeName(typeof(Renamed)) + "\",\"IncludeNull\":false,\"Selected\":[\"" + member + "\"]}}";
        EnumDef Read(string member) => (EnumDef)JsonSerializer.Deserialize<AFilterDef>(Json(member))!;
        Assert.Multiple(() =>
        {
            Assert.That(Read("Shut").Selected, Is.EquivalentTo(new Enum[] { Renamed.Closed }));
            Assert.That(Read("Closed").Selected, Is.EquivalentTo(new Enum[] { Renamed.Closed }));
            Assert.That(Read("2").Selected, Is.Empty, "a number");
            Assert.That(Read("Open, Closed").Selected, Is.Empty, "a list");
        });
    }

    /// <summary>
    /// A sorted markup column the model compares with a comparer of its own registers again as not sortable, its type unchanged:
    /// the model still compares it, so the sort stays.
    /// </summary>
    [Test]
    public async Task ASortStaysWhenItsColumnOnlyTurnsUnsortableTest()
    {
        using BunitContext ctx = NewContext();
        PriceModel model = new([new(1, "B", new(20, "EUR")), new(2, "C", new(5, "EUR")), new(3, "A", new(12, "EUR"))]);
        static RenderFragment Columns(bool sortable) => builder =>
        {
            builder.OpenComponent<GridColumn<Item, Money>>(0);
            builder.AddAttribute(1, "Name", "Price");
            builder.AddAttribute(2, "Property", (Func<Item, Money>)(i => i.Price));
            builder.AddAttribute(3, "Sortable", sortable);
            builder.AddAttribute(4, "Filterable", false);
            builder.CloseComponent();
        };
        var cut = ctx.Render<Grigliaria<Item>>(ps => ps.Add(g => g.Model, model).Add(g => g.Spinner, new NoSpinner())
            .Add(g => g.ChildContent, Columns(true)));
        await cut.InvokeAsync(() => model.SetSortedColumn("Price", true));
        cut.Render(ps => ps.Add(g => g.ChildContent, Columns(false)));
        Assert.That(model.GetSortedColumns().FirstOrDefault()?.Name, Is.EqualTo("Price"));
    }
}
