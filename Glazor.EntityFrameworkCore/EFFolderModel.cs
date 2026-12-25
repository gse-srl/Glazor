using Glazor.Grds;
using Glazor.Grds.Mdls;
using Glazor.Misc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Linq.Expressions;

namespace Glazor.EntityFrameworkCore;

/// <summary>
/// A tree for <see cref="Treegliaria{TGridItem}"/> over an EF Core store, where folders hold folders and leaves as in a file
/// system. The roots come from <see cref="RootsQueryFn"/>, read in passes of <see cref="AFolderGridModel{TGridItem}.MinRowsToRead"/> as the grid pages; a
/// folder's children come from <see cref="ChildrenQueryFn"/>, read the first time the folder is expanded, a page of
/// <see cref="AFolderGridModel{TGridItem}.ChildrenPageSize"/> at a time, and kept until <see cref="AFolderGridModel{TGridItem}.ForceReload"/>. Beside the rows read, the host may put
/// virtual folders of its own, <see cref="AFolderGridModel{TGridItem}.VirtualChildrenFn"/>. A row may sit under several parents: each place it has is
/// expanded on its own, and its children are read once for all.
/// </summary>
/// <remarks>
/// Filters apply in memory, to the rows read: a folder stays shown, collapsed or not, while a row read below it matches.
/// Siblings are sorted in memory; a level read a page at a time, the roots or a folder's paged children, is sorted by the
/// database when the sorted column has an <c>EFProperty</c>, and read whole to be sorted in memory otherwise. After every change
/// the current row is put back by its path, the levels on it read as far as they must, or on its nearest ancestor still shown.
/// The search on the sorted column is not supported, since a tree's rows are not in one order.
/// </remarks>
/// <typeparam name="TDbContext">The EF Core context type the model queries through <see cref="DbContextFactory"/>.</typeparam>
/// <typeparam name="TGridItem">The type of the rows, folders and leaves alike.</typeparam>
public class EFFolderModel<TDbContext, TGridItem> : AFolderGridModel<TGridItem>
    where TDbContext : DbContext where TGridItem : class
{
    private static readonly ILogger<EFFolderModel<TDbContext, TGridItem>> logger = LoggerSupport.Logger<EFFolderModel<TDbContext, TGridItem>>();

    /// <summary>Gives the context the queries of each read share, disposed when the read ends.</summary>
    public required IDbContextFactory<TDbContext> DbContextFactory { get; init; }

    /// <summary>
    /// The roots. Order it for the order they are shown in when no column is sorted; the model adds the key after the last
    /// <c>OrderBy</c> or <c>ThenBy</c>, as <see cref="EFDataGridModel{TDbContext, TGridItem}"/> does, so that the passes page over a
    /// total order.
    /// </summary>
    public required Func<TDbContext, IQueryable<TGridItem>> RootsQueryFn { get; init; }

    /// <summary>
    /// The children of a folder, a virtual one included. Order it for the order they are shown in when no column is sorted; the
    /// model adds the key after the last <c>OrderBy</c> or <c>ThenBy</c>, so that the pages read follow a total order.
    /// </summary>
    public required Func<TDbContext, TGridItem, IQueryable<TGridItem>> ChildrenQueryFn { get; init; }

    /// <summary>
    /// The parent of a row, null for a root: a row read with the context given, or a virtual folder of the host's own. Only
    /// <see cref="AFolderGridModel{TGridItem}.GoToAsync"/> needs it.
    /// </summary>
    public Func<TDbContext, TGridItem, CancellationToken, ValueTask<TGridItem?>>? ParentFn { get; init; }

    /// <summary>
    /// The key of a row, unique in the whole tree, as an expression so that it can take part in queries: a column, or several as
    /// an anonymous type, a record, a class whose constructor takes its properties, or a tuple, as
    /// <see cref="EFDataGridModel{TDbContext, TGridItem}.ItemKeyExpr"/>.
    /// </summary>
    public required Expression<Func<TGridItem, object>> ItemKeyExpr { get; init; }

    private ItemKeyHelper<TGridItem>? _itemKey;
    private ItemKeyHelper<TGridItem> ItemKey => _itemKey ??= new(ItemKeyExpr);

    private bool _nullsLast;   // going up, as the database orders them: a level sorted in memory follows it
    private bool _nanOverNumbers;   // the same

    /// <summary>A tree with nothing read yet; the host sets <see cref="DbContextFactory"/>, the queries and the key.</summary>
    public EFFolderModel() : base(logger)
    {
    }

    /// <inheritdoc/>
    public sealed override Func<TGridItem, object> GetItemKeyFn() => ItemKey.KeyFn;

    private protected override Type KeyType => ItemKey.KeyType;

    private protected override bool HasParentFn => ParentFn != null;

    private protected override bool SourceNullsLast => _nullsLast;

    private protected override IComparer<object>? ComparerInSourceOrder(int columnIdx) => _nanOverNumbers
        ? NaNOrder.OverNumbers(GetColumn(columnIdx).GetValueType(), GetComparerForColumn(columnIdx)) : GetComparerForColumn(columnIdx);

    private protected override SourceRead OpenRead() => new QueryRead(this);

    // One context for the queries of a build, opened by the first
    private sealed class QueryRead(EFFolderModel<TDbContext, TGridItem> model) : SourceRead
    {
        private TDbContext? _db;

        private async ValueTask<TDbContext> DbAsync(CancellationToken ct) => _db ??= await model.DbContextFactory.CreateDbContextAsync(ct);

        internal override async Task<List<TGridItem>> ReadChildrenAsync(TGridItem? parent, IReadOnlyList<SortedColumn>? order, int offset, int count,
            CancellationToken ct)
        {
            TDbContext db = await DbAsync(ct);
            model._nullsLast = DatabaseTraits.Of(db).NullsLast ?? false;
            model._nanOverNumbers = DatabaseTraits.Of(db).StoresNaN;
            IQueryable<TGridItem> query = model.Ordered(parent == null ? model.RootsQueryFn(db) : model.ChildrenQueryFn(db, parent), order).Skip(offset);
            if (count != int.MaxValue)
                query = query.Take(count);
            return await query.ToListAsync(ct);
        }

        internal override async Task<TGridItem?> ReadRowAsync(TGridItem? parent, object key, CancellationToken ct)
        {
            TDbContext db = await DbAsync(ct);
            IQueryable<TGridItem> query = parent == null ? model.RootsQueryFn(db) : model.ChildrenQueryFn(db, parent);
            return await query.Where(ItemKeyHelper<TGridItem>.Predicate(model.ItemKeyExpr, key)).FirstOrDefaultAsync(ct);
        }

        internal override async ValueTask<TGridItem?> ReadParentAsync(TGridItem item, CancellationToken ct) => await model.ParentFn!(await DbAsync(ct), item, ct);

        public override ValueTask DisposeAsync() => _db?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    private IQueryable<TGridItem> Ordered(IQueryable<TGridItem> query, IReadOnlyList<SortedColumn>? order)
    {
        if (order is { Count: > 0 })
            return ItemKey.OrderBy(query, [.. order.Select(k => (GetColumnInfo(GetColumnIndex(k.Name)).PropertyExpression!, k.Asc))]);
        return typeof(IOrderedQueryable<TGridItem>).IsAssignableFrom(query.Expression.Type)
            ? ItemKey.AfterTheHostOrder((IOrderedQueryable<TGridItem>)query)
            : ItemKey.WithTheKeyAfterTheLastOrdering(query)   // an AsNoTracking or a Where may follow the OrderBy
                ?? (ItemKeyHelper<TGridItem>.HasOrdering(query.Expression) ? query : ItemKey.OrderBy(query));   // ordered before a projection from another type: left as it is
    }
}
