using Glazor.Misc;
using Microsoft.Extensions.Logging;
using System.Linq.Expressions;

namespace Glazor.Grds.Mdls;

/// <summary>
/// A tree for <see cref="Treegliaria{TGridItem}"/> over a source of the host's own, SQL run with Dapper or a web service, where
/// folders hold folders and leaves as in a file system. <see cref="ReadChildrenFn"/> reads the roots, in passes as the grid
/// pages, and a folder's children the first time it is expanded; they are kept until
/// <see cref="AFolderGridModel{TGridItem}.ForceReload"/>. A row may sit under several parents.
/// </summary>
/// <typeparam name="TGridItem">The type of the rows, folders and leaves alike.</typeparam>
public class PagedFolderModel<TGridItem> : AFolderGridModel<TGridItem> where TGridItem : class
{
    private static readonly ILogger<PagedFolderModel<TGridItem>> logger = LoggerSupport.Logger<PagedFolderModel<TGridItem>>();

    /// <summary>
    /// Reads the children of a folder, or the roots, in the order asked, from <see cref="ChildrenRequest{TGridItem}.RowIndex"/> on. It
    /// gives <see cref="ChildrenRequest{TGridItem}.Count"/> of them, fewer only at the end, never more. It runs off the circuit's
    /// dispatcher while the grid waits, so it must not reach a component.
    /// </summary>
    public required Func<ChildrenRequest<TGridItem>, CancellationToken, ValueTask<IReadOnlyList<TGridItem>>> ReadChildrenFn { get; init; }

    /// <summary>
    /// Reads one row among the children of a folder, or the roots; null when it is not there, deleted or moved. Only
    /// <see cref="AFolderGridModel{TGridItem}.ReloadItemAsync"/> needs it.
    /// </summary>
    public Func<ChildRequest<TGridItem>, CancellationToken, ValueTask<TGridItem?>>? ReadChildFn { get; init; }

    /// <summary>
    /// The parent of a row, null for a root: a row read, or a virtual folder of the host's own. Only
    /// <see cref="AFolderGridModel{TGridItem}.GoToAsync"/> needs it.
    /// </summary>
    public Func<TGridItem, CancellationToken, ValueTask<TGridItem?>>? ParentFn { get; init; }

    /// <summary>
    /// The key of a row, unique in the whole tree, which must compare by value: a member, or several as a tuple or a record. It is
    /// an expression so that its type is known: a memento saves the folders expanded when it is a single value.
    /// </summary>
    public required Expression<Func<TGridItem, object>> ItemKeyExpr { get; init; }

    private readonly int _maxPageSize = int.MaxValue;
    /// <summary>
    /// The most rows <see cref="ReadChildrenFn"/> is asked for at once, for a service that caps its pages: a longer read calls it
    /// more than once. No limit by default.
    /// </summary>
    public int MaxPageSize
    {
        get => _maxPageSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxPageSize = value;
        }
    }

    /// <summary>
    /// Whether the source puts nulls last going up, as PostgreSQL and Oracle do, not first, as SQL Server, MySQL and SQLite: a
    /// level sorted in memory follows it. NaN goes with them, over every number and before the nulls. Default false.
    /// </summary>
    public bool NullsLast { get; init; }

    private Func<TGridItem, object>? _keyFn;

    /// <summary>A tree with nothing read yet.</summary>
    public PagedFolderModel() : base(logger)
    {
    }

    /// <inheritdoc/>
    public sealed override Func<TGridItem, object> GetItemKeyFn() => _keyFn ??= ItemKeys.GetterOf(ItemKeyExpr);

    private protected override Type KeyType => ItemKeys.TypeOf(ItemKeyExpr);

    private protected override bool HasParentFn => ParentFn != null;

    private protected override bool SourceNullsLast => NullsLast;

    private protected override IComparer<object>? ComparerInSourceOrder(int columnIdx) => NullsLast
        ? NaNOrder.OverNumbers(GetColumn(columnIdx).GetValueType(), GetComparerForColumn(columnIdx)) : GetComparerForColumn(columnIdx);

    private protected override SourceRead OpenRead() => new FunctionRead(this);

    private sealed class FunctionRead(PagedFolderModel<TGridItem> model) : SourceRead
    {
        internal override Task<List<TGridItem>> ReadChildrenAsync(TGridItem? parent, IReadOnlyList<SortedColumn>? order, int offset, int count,
            CancellationToken ct) => CappedPages.ReadAsync(
                (skip, take) => model.ReadChildrenFn.Invoke(new ChildrenRequest<TGridItem> { Parent = parent, RowIndex = skip, Count = take, Sort = order ?? [] }, ct),
                offset, count, model.MaxPageSize, nameof(ReadChildrenFn), null, ct);

        internal override Task<TGridItem?> ReadRowAsync(TGridItem? parent, object key, CancellationToken ct) =>
            (model.ReadChildFn ?? throw new InvalidOperationException($"{nameof(ReadChildFn)} is required to reload a row"))
                .Invoke(new ChildRequest<TGridItem> { Parent = parent, Key = key }, ct).AsTask();

        internal override ValueTask<TGridItem?> ReadParentAsync(TGridItem item, CancellationToken ct) => model.ParentFn!.Invoke(item, ct);
    }
}
