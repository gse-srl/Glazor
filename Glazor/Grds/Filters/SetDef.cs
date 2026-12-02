using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Glazor.Grds.Filters;

/// <summary>
/// A multi-select over a fixed set of values, <see cref="AllValues"/>, persisted as the values themselves. A restored one holds
/// deserialized copies, so <typeparamref name="VT"/> must compare by value: a string, a record, or a type overriding
/// <c>Equals</c> and <c>GetHashCode</c>. Over entities, derive from <see cref="DynaSetDef{SELF, VT, KT}"/> with a key instead.
/// </summary>
public class SetDef<VT> : DynaSetDef<SetDef<VT>, VT, VT> where VT : class
{
    private static readonly ILogger<SetDef<VT>> logger = LoggerSupport.Logger<SetDef<VT>>();

    /// <summary>The candidate values, in the order the dialog lists them; persisted with the selection.</summary>
    public required IEnumerable<VT> AllValues { get => _allValues; init => _allValues = value; }
    private IEnumerable<VT> _allValues = null!;   // Read fills it in place, so that a subclass reads into itself

    static SetDef()
    {
        Type type = typeof(VT);
        Type etype = Nullable.GetUnderlyingType(type) ?? type;
        if (etype.IsEnum)
            throw new ArgumentException($"Please use EnumDef for: {type}");
    }

    /// <summary>
    /// Just the prototype c-tor, we use it upon deserialization: <see cref="FilterDefFactory"/> creates one
    /// through the parameterless c-tor and then lets <see cref="Read"/> build the real instance, so without
    /// this a persisted SetDef could not be restored at all.<br/>
    /// AllValues is left unset on purpose, the prototype is never used as a filter.
    /// </summary>
    private SetDef() : base(v => v, false)
    {
        AllValues = null!;
    }

    /// <summary>A filter with nothing selected, or with every value when <paramref name="startFull"/>, those read later included.</summary>
    public SetDef(bool startFull) : base(v => v, startFull)
    {
    }

    /// <inheritdoc/>
    public override SetDef<VT> Clone()
    {
        return new SetDef<VT>(StartFull())
        {
            AllValues = this.AllValues,
            IncludeNull = this.IncludeNull,
            AllKeys = this.AllKeys == null ? null : new(this.AllKeys),
            Selected = new(this.Selected),
        };
    }

    /// <inheritdoc/>
    protected override DataGridModel<VT> CreateAllValuesModel()
    {
        DataGridModel<VT> model = new(AllValues);
        model.AddColumn("value", new Column<VT, string?>(Texts.Get(TextKeys.Value)) { Filterable = false }, v => v?.ToString());
        return model;
    }

    /// <inheritdoc/>
    protected override ValueTask<IList<VT>> RetrieveAllValuesAsync(CancellationToken ct)
    {
        return ValueTask.FromResult<IList<VT>>(AllValues.Where(v => v != null).Distinct().ToList());   // a repeated value is one candidate, null none
    }

    /// <inheritdoc/>
    protected override IEnumerable<VT>? KnownValues() => AllValues.Where(v => v != null);   // in memory: no dialog needed to know them

    internal override bool SelectsOutsideCandidates() => AllValues != null && !Selected.IsSubsetOf(AllValues.Where(v => v != null));

    /// <inheritdoc/>
    protected override Serialized CreateSerRecord() => new Serialized(AllValues, IncludeNull, GetSelected());   // a start-full set is filled on first use

    /// <inheritdoc/>
    public override SetDef<VT> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        Serialized ser = JsonSerializer.Deserialize<Serialized>(ref reader, options).RequireNotNull();
        // into this very instance, so that a subclass comes back as itself; never startFull upon deserialization
        _allValues = ser.AllKeys.RequireNotNull().Distinct().ToList().AsReadOnly();   // in the order saved, which the dialog shows
        AllKeys = new HashSet<VT>(ser.AllKeys.Where(v => v != null));   // null is no candidate, as for the set saved
        IncludeNull = ser.IncludeNull;
        Selected = new(ser.Selected ?? []);
        // a value its candidates do not hold, which only a store edited by hand has, loses its selection, as EnumDef drops a member
        int outside = Selected.RemoveWhere(v => !AllKeys.Contains(v));
        if (outside > 0)
            logger.LogWarning("Dropped {Count} persisted values of a SetDef<{Type}> not among its candidates", outside, typeof(VT).Name);
        SetStartFull(false);
        return this;
    }
}
