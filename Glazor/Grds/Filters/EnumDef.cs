using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.Extensions.Logging;
using System.Collections.Immutable;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glazor.Grds.Filters;

/// <summary>
/// The filter of an enum column: the members selected out of <see cref="AllValues"/>, and whether a null value passes. Membership
/// is exact, so a <c>[Flags]</c> combination passes only when that very value is selected.
/// </summary>
public class EnumDef : ASetDef<EnumDef, Enum>
{
    private static readonly ILogger<EnumDef> logger = LoggerSupport.Logger<EnumDef>();

    /// <summary>The column's type as given to the constructor, the enum or its nullable.</summary>
    public Type EnumType { get; private set; }

    /// <summary>Whether a null value passes the filter; true by default.</summary>
    public bool IncludeNull { get; set; } = true;
    /// <summary>The members selected; given at construction, then changed in place, as the dialog selects into this very set.</summary>
    public HashSet<Enum> Selected { get => _selected; init => _selected = value; }
    private HashSet<Enum> _selected;   // Read fills it in place, so that a subclass reads into itself

    /// <summary>Every member of the enum, the candidates the dialog offers.</summary>
    public IReadOnlySet<Enum> AllValues { get; private set; }

    /// <summary>
    /// Just the prototype c-tor, we use it upon deserialization
    /// </summary>
    internal EnumDef()
    {
        EnumType = typeof(bool);
        AllValues = null!;
        _selected = null!;
    }

    /// <summary>A filter over the members of <paramref name="enumType"/>, the enum or its nullable; <paramref name="startFull"/> selects them all.</summary>
    public EnumDef(Type enumType, bool startFull)
    {
        SetEnumType(enumType);
        _selected = startFull ? new(AllValues) : new();
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(EnumType), nameof(AllValues))]
    private void SetEnumType(Type enumType)
    {
        Type etype = Nullable.GetUnderlyingType(enumType) ?? enumType;
        if (!etype.IsEnum)
            throw new ArgumentException($"Not an enum: {enumType}");
        HashSet<Enum> avs = new();
        foreach (Enum e in Enum.GetValues(etype))
        {
            avs.Add(e);
        }
        AllValues = avs.ToImmutableHashSet();
        EnumType = enumType;
    }

    /// <inheritdoc/>
    public override Type GetValueType() => EnumType;

    /// <inheritdoc/>
    public override EnumDef Clone()
    {
        return new EnumDef(EnumType, false)
        {
            IncludeNull = this.IncludeNull,
            Selected = new(this.Selected),
        };
    }
    /// <summary>A selection model over <see cref="AllValues"/> that selects into <see cref="Selected"/> itself, not a copy.</summary>
    public SetSelectionModelWithSelectAll<Enum> CreateSetSelectionModel()
    {
        return new SetSelectionModelWithSelectAll<Enum>(AllValues, this.Selected, defensiveCopy: false);   // the dialog selects into the definition's own set
    }

    /// <inheritdoc/>
    public override bool IsVoid()
    {
        return MustIncludeNull() && Selected.SetEquals(AllValues);
    }

    /// <inheritdoc/>
    protected internal override bool IsVoidButForNull() => Selected.SetEquals(AllValues);

    internal override bool SelectsOutsideCandidates() => AllValues != null && !Selected.IsSubsetOf(AllValues);

    /// <inheritdoc/>
    public override bool MustIncludeNull() => IncludeNull;

    /// <inheritdoc/>
    public override IReadOnlySet<Enum> GetSelected()
    {
        return Selected;
    }

    private static readonly MethodInfo typedContainsMethod =
        typeof(EnumDef).GetMethod(nameof(TypedContains), BindingFlags.NonPublic | BindingFlags.Static).RequireNotNull();

    // As a list of the enum's own type: PostgreSQL's provider refuses a parameter that is a collection of Enum
    private protected override Expression SelectedContains(IReadOnlySet<Enum> selected, UnaryExpression value) =>
        (Expression)typedContainsMethod.MakeGenericMethod(Nullable.GetUnderlyingType(EnumType) ?? EnumType).Invoke(null, [selected, value.Operand])!;

    // Nullable: run in memory, a cast of a null column to the plain enum throws
    private static MethodCallExpression TypedContains<ET>(IReadOnlySet<Enum> selected, Expression column) where ET : struct, Enum =>
        Expression.Call(ValueExpr<List<ET?>>([.. selected.Cast<ET?>()]), nameof(List<ET?>.Contains), null, Expression.Convert(column, typeof(ET?)));

    private static readonly FilterDefRendererType<EnumDefRenderer> rendererType = new();

    /// <inheritdoc/>
    public override FilterDefRendererType Renderer() => rendererType;   // a subclass may name its own editor

    // Always written: strict options require them, and options that skip nulls or defaults would leave them out

    /// <summary>The definition as a memento stores it.</summary>
    /// <param name="EnumType">The enum's type name.</param>
    /// <param name="IncludeNull">Whether a null value passes.</param>
    /// <param name="Selected">The names of the members that pass.</param>
    public record Serialized(string EnumType, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool IncludeNull, IEnumerable<string> Selected) : AFilterDefSer
    {
        /// <summary>The equality the record's <c>Equals</c> uses.</summary>
        protected static readonly IEqualityComparer<Serialized> comparer = EqComparers.Combo<Serialized>(l => l
             .Add(l => l?.EnumType)
             .Add(l => l?.IncludeNull)
             .Add(l => l?.Selected, EqComparers.ForSet<string>()));   // Selected is a set

        /// <inheritdoc/>
        public virtual bool Equals(Serialized? other)
        {
            if (!base.Equals(other)) 
                return false;
            return comparer.Equals(this, other);
        }

        //public override bool Equals(object? obj) Not needed, generated by the compiler ...

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return HashCode.Combine(base.GetHashCode(), comparer.GetHashCode(this));
        }
    }

    /// <inheritdoc/>
    protected override Serialized CreateSerRecord() => new Serialized(FilterDefFactory.TypeName(EnumType),
            IncludeNull, Selected.Select(e => e.ToString()).ToArray());

    /// <inheritdoc/>
    public override EnumDef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        Serialized ser = JsonSerializer.Deserialize<Serialized>(ref reader, options).RequireNotNull();
        // the factory reading this definition, however the host attached it: its allow-list applies here too
        Type enumType = FilterDefFactory.ResolvePersistedEnumType(ser.EnumType);
        Type etype = Nullable.GetUnderlyingType(enumType) ?? enumType;
        // into this very instance, so that a subclass comes back as itself
        SetEnumType(enumType);
        IncludeNull = ser.IncludeNull;
        _selected = new();
        foreach (string ename in ser.Selected ?? [])
        {
            // a name the enum declares, an alias kept for a renamed member included; a number or a list is refused
            if (Enum.IsDefined(etype, ename))
                _selected.Add((Enum)Enum.Parse(etype, ename));
            else   // a renamed member loses its selection, not the whole memento
                logger.LogWarning("Persisted member {Member} of {EnumType} no longer exists: dropped", ename, etype.Name);
        }
        return this;
    }
}
