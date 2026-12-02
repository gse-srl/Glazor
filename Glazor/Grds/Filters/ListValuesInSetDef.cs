using Glazor.Grds.Mdls;
using Glazor.Misc;
using System.Linq.Expressions;
using System.Text.Json;

namespace Glazor.Grds.Filters;

/// <summary>
/// A multi-select over a collection column, <see cref="IQueryable{VT}"/>, whose dialog lists rows from a list: the rows
/// <see cref="RowsFn"/> gives, read each time the dialog opens, shown in the columns <see cref="ColumnsFn"/> adds, or without
/// it in one column with each row's text. A row passes when the key of one of its items is selected. Hand it to the
/// column as its <c>FilterDef</c>; it is the in-memory counterpart of <c>EFValuesInSetDef</c>.
/// <code>
/// _castFDef = new(id => id, startFull: true)
/// {
///     RowsFn = () => _actors,
///     RowKeyFn = a => a.Id,
///     ColumnsFn = (model, texts) => model.AddColumn("name", new Column&lt;Actor, string&gt;("Actor"), a => a.Name),
/// };
/// </code>
/// What the page supplies, the item's key expression included, is not persisted: a definition restored from a memento takes it
/// from the column's own, as <see cref="IWithInjectedParams{SELF}"/> describes, and keeps the selection it was saved with.
/// </summary>
/// <typeparam name="VT">The type of the collection's items.</typeparam>
/// <typeparam name="RT">The type of the rows the dialog lists.</typeparam>
/// <typeparam name="KT">The type of the key of an item and of a row, which the selection holds.</typeparam>
public class ListValuesInSetDef<VT, RT, KT> : ADynaValuesInSetDef<ListValuesInSetDef<VT, RT, KT>, VT, RT, KT>,
        IWithInjectedParams<ListValuesInSetDef<VT, RT, KT>>
    where RT : class
{
    /// <summary>The rows to choose from, called each time the dialog opens.</summary>
    public Func<IEnumerable<RT>> RowsFn { get; init; } = null!;

    /// <summary>A row's key: the one the items it stands for give through the constructor's expression.</summary>
    public Func<RT, KT> RowKeyFn { get; init; } = null!;

    /// <summary>
    /// Adds the dialog's columns to its model, one per field of a row to show, labelled with the dialog's texts when they follow
    /// the culture; it may sort the model too. The model finds a row by <see cref="RowKeyFn"/>. Null, the default: one column,
    /// "Value", with each row's <c>ToString()</c>, sorted.
    /// </summary>
    public Action<DataGridModel<RT>, IGlazorTexts>? ColumnsFn { get; init; }

    // The deserializer's prototype: its key expression throws until the column's own definition gives the real one
    /// <summary>The prototype a restore reads into.</summary>
    protected ListValuesInSetDef() : this(NotInjected, false)
    {
    }

    private static readonly Expression<Func<VT, KT>> NotInjected = Expression.Lambda<Func<VT, KT>>(
        Expression.Throw(Expression.New(typeof(InvalidOperationException).GetConstructor([typeof(string)])!, Expression.Constant(
            "A restored ListValuesInSetDef has no key expression: restore it with RestoreMemento, which takes it from the column")), typeof(KT)),
        Expression.Parameter(typeof(VT)));

    /// <summary>A set over a collection column whose rows <see cref="RowsFn"/> gives when its dialog opens.</summary>
    /// <param name="valueToKeyExpr">Gives an item's key, which the selection holds; part of the predicate on an EF model.</param>
    /// <param name="startFull">True selects every row, and lets every collection that is not empty pass until the rows are read.</param>
    /// <param name="alwaysInMemory">True keeps the filter in memory: see <see cref="AValuesInSetDef{SELF, EVT, VT, KT}.AlwaysInMemory"/>.</param>
    public ListValuesInSetDef(Expression<Func<VT, KT>> valueToKeyExpr, bool startFull, bool alwaysInMemory = false)
        : base(alwaysInMemory, valueToKeyExpr, startFull)
    {
    }

    /// <inheritdoc/>
    protected override KT RowToKey(RT row) => RowKeyFn(row);

    /// <inheritdoc/>
    protected override DataGridModel<RT> CreateAllValuesModel()
    {
        DataGridModel<RT> model = new() { ItemKeyFn = r => RowKeyFn(r)! };
        if (ColumnsFn != null)
        {
            ColumnsFn(model, Texts);
            return model;
        }
        model.AddColumn("value", new Column<RT, string>(Texts.Get(TextKeys.Value)), r => r.ToString() ?? "");
        model.SetSortedColumn("value", true);
        return model;
    }

    /// <inheritdoc/>
    protected override ValueTask<IList<RT>> RetrieveAllValuesAsync(CancellationToken ct) =>
        ValueTask.FromResult<IList<RT>>(RowsFn().ToList());

    /// <inheritdoc/>
    public override ListValuesInSetDef<VT, RT, KT> Clone() => new(ValueToKeyExpr, StartFull(), AlwaysInMemory)
    {
        RowsFn = RowsFn,
        RowKeyFn = RowKeyFn,
        ColumnsFn = ColumnsFn,
        IncludeNullOrEmpty = IncludeNullOrEmpty,
        AllKeys = AllKeys == null ? null : new(AllKeys),
        Selected = new(Selected),
    };

    /// <inheritdoc/>
    public override ListValuesInSetDef<VT, RT, KT> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        Serialized ser = JsonSerializer.Deserialize<Serialized>(ref reader, options).RequireNotNull();
        return new(ValueToKeyExpr, ser.StartFull, AlwaysInMemory)
        {
            IncludeNullOrEmpty = ser.IncludeNullOrEmpty,
            AllKeys = ser.AllKeys?.ToHashSet(),
            Selected = (ser.Selected ?? []).ToHashSet(),   // a store written by hand may leave it out
        };
    }

    // From the column's own clone, which keeps a subclass's class, with the user's choices from the one given
    /// <inheritdoc/>
    public ListValuesInSetDef<VT, RT, KT> InjectParamsInto(ListValuesInSetDef<VT, RT, KT> toBeInjected)
    {
        ListValuesInSetDef<VT, RT, KT> res = Clone();
        res.SetStartFull(toBeInjected.StartFull());
        res.IncludeNullOrEmpty = toBeInjected.IncludeNullOrEmpty;
        res.AllKeys = toBeInjected.AllKeys;
        res.Selected = toBeInjected.Selected;
        return res;
    }

    private static readonly FilterDefRendererType<ListValuesInSetDefRenderer<VT, RT, KT>> rendererType = new();

    /// <inheritdoc/>
    public override FilterDefRendererType Renderer() => rendererType;   // a subclass may name its own editor
}

/// <summary>The editor of a <see cref="ListValuesInSetDef{VT, RT, KT}"/>: the "Include null or empty" box and the rows.</summary>
public class ListValuesInSetDefRenderer<VT, RT, KT> : ADynaValuesInSetDefRenderer<ListValuesInSetDef<VT, RT, KT>, VT, RT, KT>
    where RT : class
{
}
