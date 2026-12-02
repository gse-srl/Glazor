using Glazor.Grds.Mdls;
using Glazor.Misc;
using System.Text.Json;

namespace Glazor.Grds.Filters;

/// <summary>
/// A multi-select over the distinct values a column has in a list of rows: the values to choose from are read each time the
/// dialog opens, from the rows <see cref="ItemsFn"/> gives, the grid's own list for one. Hand it to the column as its
/// <c>FilterDef</c>; it is the in-memory counterpart of <c>EFDistinctDef</c>.
/// <code>
/// _statusFDef = new(startFull: true)
/// {
///     ItemsFn = () => _orders,
///     ValueFn = o => o.Status,
/// };
/// </code>
/// What the page supplies is not persisted: a definition restored from a memento takes it from the column's own, as
/// <see cref="IWithInjectedParams{SELF}"/> describes, and keeps the selection it was saved with.
/// </summary>
/// <typeparam name="TGridItem">The type of the rows <see cref="ItemsFn"/> gives, the grid's for one.</typeparam>
/// <typeparam name="VT">The type of the column's value, the nullable type when the column is nullable.</typeparam>
public class ListDistinctDef<TGridItem, VT> : DistinctDef<ListDistinctDef<TGridItem, VT>, VT>,
        IWithInjectedParams<ListDistinctDef<TGridItem, VT>>
{
    /// <summary>The rows whose values are offered, called each time they are read: the grid's whole list, not its filtered view.</summary>
    public Func<IEnumerable<TGridItem>> ItemsFn { get; init; } = null!;

    /// <summary>The value read from a row: the column's own, which the selection holds.</summary>
    public Func<TGridItem, VT?> ValueFn { get; init; } = null!;

    /// <summary>
    /// Adds the dialog's columns to its model, each showing what it derives from a row's <c>Value</c>, a label for a code for
    /// instance, labelled with the dialog's texts when they follow the culture; it may sort the model too. The selection holds
    /// the values whatever the columns show. Null, the default: one column, "Value", with the values, sorted when their type
    /// can be compared.
    /// </summary>
    public Action<DataGridModel<DistinctRowValue<VT>>, IGlazorTexts>? ColumnsFn { get; init; }

    /// <summary>The prototype a restore reads into.</summary>
    protected ListDistinctDef() : this(false)
    {
    }

    /// <summary>A filter with nothing selected, or with every value when <paramref name="startFull"/>, those read later included.</summary>
    public ListDistinctDef(bool startFull) : base(startFull)
    {
    }

    /// <inheritdoc/>
    public override ListDistinctDef<TGridItem, VT> Clone() => new(StartFull())
    {
        ItemsFn = ItemsFn,
        ValueFn = ValueFn,
        ColumnsFn = ColumnsFn,
        IncludeNull = IncludeNull,
        AllKeys = AllKeys == null ? null : new(AllKeys),
        Selected = new(Selected),
    };

    /// <inheritdoc/>
    protected override ValueTask<IEnumerable<VT?>> RetrieveValuesAsync(CancellationToken ct) =>
        ValueTask.FromResult<IEnumerable<VT?>>(ItemsFn().Select(ValueFn).ToList());

    /// <inheritdoc/>
    protected override DataGridModel<DistinctRowValue<VT>> CreateAllValuesModel()
    {
        if (ColumnsFn == null)
            return base.CreateAllValuesModel();
        DataGridModel<DistinctRowValue<VT>> model = new();
        ColumnsFn(model, Texts);
        return model;
    }

    /// <inheritdoc/>
    public override ListDistinctDef<TGridItem, VT> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        Serialized ser = JsonSerializer.Deserialize<Serialized>(ref reader, options).RequireNotNull();
        return new(ser.StartFull)
        {
            IncludeNull = ser.IncludeNull,
            AllKeys = ser.AllKeys?.ToHashSet(),
            Selected = (ser.Selected ?? []).ToHashSet(),   // a store written by hand may leave it out
        };
    }

    // From the column's own clone, which keeps a subclass's class, with the user's choices from the one given
    /// <inheritdoc/>
    public ListDistinctDef<TGridItem, VT> InjectParamsInto(ListDistinctDef<TGridItem, VT> toBeInjected)
    {
        ListDistinctDef<TGridItem, VT> res = Clone();
        res.SetStartFull(toBeInjected.StartFull());
        res.IncludeNull = toBeInjected.IncludeNull;
        res.AllKeys = toBeInjected.AllKeys;
        res.Selected = toBeInjected.Selected;
        return res;
    }
}
