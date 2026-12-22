using Glazor.Grds.Filters;
using Glazor.Misc;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Glazor.Grds.Mdls;

/// <summary>
/// An in-memory tree for <see cref="Treegliaria{TGridItem}"/> that sorts and filters as a tree, as
/// <c>EFFolderModel</c> does over a database: the host gives the roots and each row's children, and the model keeps the nodes,
/// what is expanded and the children it was given. Each level is sorted among siblings, so children stay under their parent,
/// and a filter keeps a row that matches or that has a match loaded below it, expanded or not, so a match never loses its
/// parents.
/// </summary>
/// <remarks>
/// <see cref="RootsFn"/> is asked at the first build, and <see cref="ChildrenFn"/> the first time a folder opens; what they
/// give is kept until <see cref="ForceReload"/>, which the grid's Reload button calls too. The current row is put back by its
/// path, or on its nearest ancestor still shown. The search on the sorted column is not supported, since a tree's rows are
/// not in one order.
/// </remarks>
/// <typeparam name="TGridItem">The type of the rows, folders and leaves alike.</typeparam>
public class FolderModel<TGridItem> : AGridModel<TGridItem>, ITreeStateGridModel<TGridItem>, IReloadableGridModel<TGridItem>
    where TGridItem : class
{
    private static readonly ILogger<FolderModel<TGridItem>> logger = LoggerSupport.Logger<FolderModel<TGridItem>>();

    /// <summary>The roots, in the order they are shown in when no column is sorted.</summary>
    public required Func<IEnumerable<TGridItem>> RootsFn { get; init; }

    /// <summary>
    /// The children of a row, in the order they are shown in when no column is sorted: asked once per row, the first time it
    /// opens, for all its places under several parents.
    /// </summary>
    public required Func<TGridItem, IEnumerable<TGridItem>> ChildrenFn { get; init; }

    /// <summary>
    /// Whether a row may have children: a leaf shows no expander, and its children are never asked for. Without it a row with
    /// children is a folder, and every row shown is asked for its children to know it.
    /// </summary>
    public Func<TGridItem, bool>? IsFolderFn { get; init; }

    /// <summary>The key of a row, unique in the whole tree: a row under several parents has the same key under each.</summary>
    public required Func<TGridItem, object> ItemKeyFn { get; init; }

    private List<TGridItem>? _roots;
    private readonly Dictionary<object, List<TGridItem>> _children = new();
    private readonly HashSet<PathKey> _expanded = new();
    private IReadOnlyList<NodePath>? _expandedToRestore;   // until there are roots, whose keys tell the type to read them as
    private List<Node>? _rows;   // null until the next build
    private List<TGridItem> _items = new();
    private int _currentRow = -1;
    private PathKey? _pathToRestore;
    private int _version;

    private IReadOnlyList<SortedColumn> _sort = [];
    private readonly FiltersDefs _filtersDefs = new();

    /// <inheritdoc/>
    public sealed override Func<TGridItem, object> GetItemKeyFn() => ItemKeyFn;

    // ---- the rows

    private void SyncImpl()
    {
        if (_rows != null)
            return;
        Build();
        FireModelChanged(GridModelChangeType.AfterSync);
    }

    /// <inheritdoc/>
    public override void Sync() => SyncImpl();

    /// <inheritdoc/>
    public override bool RequiresFetch() => false;

    /// <inheritdoc/>
    public override ValueTask<int> FetchRowsAsync(int rowIndex, int count, CancellationToken ct = default)
    {
        SyncImpl();
        return ValueTask.FromResult(Math.Max(0, Math.Min(count, _rows!.Count - rowIndex)));
    }

    /// <inheritdoc/>
    public override int GetDataVersion() => _version;

    /// <inheritdoc/>
    public override int GetRowCount()
    {
        SyncImpl();
        return _rows!.Count;
    }

    /// <inheritdoc/>
    public override int GetCurrentRowCount() => GetRowCount();

    /// <inheritdoc/>
    public override TGridItem GetItem(int rowIndex)
    {
        SyncImpl();
        return _rows![rowIndex].Item;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<TGridItem> GetDataView()
    {
        SyncImpl();
        return _items.AsReadOnly();
    }

    /// <inheritdoc/>
    public override int GetCurrentRow()
    {
        SyncImpl();
        return _currentRow;
    }

    /// <inheritdoc/>
    public override void SetCurrentRow(int rowIndex)
    {
        SyncImpl();
        if (rowIndex == _currentRow)
            return;
        if (rowIndex < -1 || rowIndex >= _rows!.Count)
            throw new ArgumentOutOfRangeException(nameof(rowIndex), $"Row index {rowIndex} out of range: {_rows!.Count}");
        _currentRow = rowIndex;
        FireModelChanged(GridModelChangeType.Other);
    }

    /// <inheritdoc/>
    public ITreeNode GetTreeNode(int rowIndex)
    {
        SyncImpl();
        return _rows![rowIndex];
    }

    /// <inheritdoc/>
    public ITreeNode? GetCurrentTreeNode()
    {
        SyncImpl();
        return _currentRow < 0 ? null : _rows![_currentRow];
    }

    /// <summary>
    /// Expands or collapses a folder; a current row below a folder collapsed goes to that folder. A folder opened for the first
    /// time is asked for its children at the next sync.
    /// </summary>
    public ValueTask SetExpandedAsync(int rowIndex, bool expanded)
    {
        SyncImpl();
        Node node = _rows![rowIndex];
        if (!node.IsLeaf() && (expanded ? _expanded.Add(node.Path) : _expanded.Remove(node.Path)))
        {
            Invalidate();
            FireModelChanged(GridModelChangeType.Other);
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Drops the roots and the children given so far, asked anew at the next sync, the children of the folders expanded included:
    /// call it when the data changes. The folders stay expanded.
    /// </summary>
    /// <param name="restoreCurrentRow">If true the current row is put back, or its nearest ancestor still shown.</param>
    public void ForceReload(bool restoreCurrentRow)
    {
        _roots = null;
        _children.Clear();
        if (restoreCurrentRow)
        {
            Invalidate();
        }
        else
        {
            _pathToRestore = null;
            _rows = null;
            _currentRow = -1;
        }
    }

    /// <summary>
    /// Asks again for the children of the row's parent, the roots for a root, and of the other parents it is under, and for the
    /// row's own: now for the folders shown expanded, when they open for the others.
    /// </summary>
    /// <returns>false if the row left its parent, or a filter hides it now: the current row then goes to its nearest ancestor
    /// shown.</returns>
    /// <remarks>The token is ignored: nothing is awaited.</remarks>
    public ValueTask<bool> ReloadItemAsync(int rowIndex, CancellationToken ct = default)
    {
        SyncImpl();
        PathKey path = _rows![rowIndex].Path;
        bool IsTheRow(TGridItem item) => Equals(ItemKeyFn(item), path.Key);
        _children.Remove(path.Key);
        foreach (object parent in _children.Where(e => e.Value.Any(IsTheRow)).Select(e => e.Key).ToList())
            _children.Remove(parent);
        if (_roots!.Any(IsTheRow))
            _roots = null;
        Invalidate();
        FireModelChanged(GridModelChangeType.Other);
        SyncImpl();
        return ValueTask.FromResult(_rows!.Any(n => n.Path.Equals(path)));
    }

    // The rows are built again at the next sync, and the current row put back by its path
    private void Invalidate()
    {
        if (_pathToRestore == null && _rows != null && _currentRow >= 0 && _currentRow < _rows.Count)
            _pathToRestore = _rows[_currentRow].Path;
        _rows = null;
    }

    private void Build()
    {
        _filtersDefs.Sync();
        PathKey? path = _pathToRestore;
        _pathToRestore = null;
        InMemoryFilter<TGridItem>? filter = _filtersDefs.IsFiltered() ? new(this, false, _filtersDefs.Definitions) : null;
        IComparer<TGridItem>? comparer = _sort.Count == 0 ? null : SortKeys.Comparer(this, _sort, GetComparerForColumn);
        List<Node> rows = [];
        HashSet<object> onPath = [];
        if (_expandedToRestore != null && Roots.Count > 0)
            RestoreExpanded(_expandedToRestore);
        foreach (TGridItem root in Sorted(Roots, comparer))
            Visit(root, null, rows, onPath, filter, comparer);
        int current = -1;
        for (PathKey? p = path; p != null && current < 0; p = p.Parent)
            current = rows.FindIndex(n => n.Path.Equals(p));
        _rows = rows;
        _items = rows.Select(n => n.Item).ToList();
        _currentRow = current >= 0 ? current : Math.Min(_currentRow, rows.Count - 1);
        ++_version;
    }

    // Adds the row of the item and those of its children shown, if the filter admits the item or a row loaded below it. The
    // rows are null below a collapsed folder, visited only to know whether the filter admits something loaded there
    private bool Visit(TGridItem item, PathKey? parent, List<Node>? rows, HashSet<object> onPath, InMemoryFilter<TGridItem>? filter,
        IComparer<TGridItem>? comparer)
    {
        object key = ItemKeyFn(item);
        if (!onPath.Add(key))
        {
            logger.LogWarning("Row {key} is its own ancestor: skipped", key);
            return false;
        }
        try
        {
            PathKey path = new(parent, key);
            bool admitted = filter == null || filter.Includes(item);
            bool folder = IsFolderFn != null ? IsFolderFn(item)
                : (rows != null ? Children(key, item) : _children.GetValueOrDefault(key))?.Count > 0;   // a search below a collapsed folder asks nothing
            bool expanded = folder && _expanded.Contains(path);
            bool shown = rows != null && expanded;
            List<TGridItem>? children = !folder ? null : shown ? Children(key, item) : _children.GetValueOrDefault(key);
            Node node = new(item, path, folder, expanded, folder && (children == null || children.Count > 0));   // not asked yet: it may have some
            int at = rows?.Count ?? 0;
            rows?.Add(node);
            bool below = false;
            if (children is { Count: > 0 } && (shown || !admitted))
            {
                foreach (TGridItem child in shown ? Sorted(children, comparer) : children)
                {
                    below |= Visit(child, path, shown ? rows : null, onPath, filter, comparer);
                    if (below && !shown)   // only looking for a match
                        break;
                }
            }
            if (admitted || below)
                return true;
            rows?.RemoveRange(at, rows.Count - at);
            return false;
        }
        finally
        {
            onPath.Remove(key);
        }
    }

    private List<TGridItem> Roots => _roots ??= [.. RootsFn()];

    private List<TGridItem> Children(object key, TGridItem item)
    {
        if (!_children.TryGetValue(key, out List<TGridItem>? children))
            _children[key] = children = [.. ChildrenFn(item)];
        return children;
    }

    private static IEnumerable<TGridItem> Sorted(IEnumerable<TGridItem> items, IComparer<TGridItem>? comparer) =>
        comparer == null ? items : items.Order(comparer);   // stable

    // ---- tree state, for a memento

    /// <inheritdoc/>
    /// <remarks>
    /// The key must be a single value, a number, a string, a <see cref="Guid"/> or a date, of one type for every row: false for a
    /// composite <see cref="ItemKeyFn"/>. The first root's key tells the type.
    /// </remarks>
    public bool CanSaveTreeState() => Roots.Count == 0 || TreeKeys.IsSingleValue(ItemKeyFn(Roots[0]).GetType());

    /// <inheritdoc/>
    /// <remarks>The model does not zoom. A folder no longer among those loaded is left out, with a warning.</remarks>
    public TreeState GetTreeState()
    {
        if (!CanSaveTreeState())
            throw new NotSupportedException($"A memento cannot store a key of type {ItemKeyFn(Roots[0]).GetType()}: {nameof(ItemKeyFn)} must give a single value");
        if (_expandedToRestore != null)
            return new(_expandedToRestore, null);
        List<NodePath> expanded = [];
        foreach (PathKey path in _expanded)
        {
            if (IsGone(path))
                logger.LogWarning("Expanded folder {path} is gone: left out of the memento", path);
            else
                expanded.Add(new(path.Keys().ToArray()));
        }
        return new(expanded, null);
    }

    // Gone when a level on its path is loaded and has no row with its key; with no roots, the data is not there yet
    private bool IsGone(PathKey path)
    {
        if (path.Parent != null && IsGone(path.Parent))
            return true;
        List<TGridItem>? level = path.Parent != null ? _children.GetValueOrDefault(path.Parent.Key) : Roots.Count > 0 ? Roots : null;
        return level != null && !level.Any(i => Equals(ItemKeyFn(i), path.Key));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The folders open at the next build, which asks for their children; while there are no roots the state is kept, so it can be
    /// restored before the data is there.
    /// </remarks>
    public void RestoreTreeState(TreeState state)
    {
        _expanded.Clear();
        _expandedToRestore = state.Expanded;
        Invalidate();
    }

    private void RestoreExpanded(IReadOnlyList<NodePath> nodes)
    {
        _expandedToRestore = null;
        Type keyType = ItemKeyFn(Roots[0]).GetType();
        foreach (NodePath node in nodes)
        {
            try
            {
                PathKey? path = null;
                foreach (object key in node.Keys)
                    path = new(path, key is JsonElement json ? json.Deserialize(keyType).RequireNotNull() : key);
                if (path != null)
                    _expanded.Add(path);
            }
            catch (JsonException)   // saved under another key type: that folder is no longer there
            {
                logger.LogWarning("Saved folder {path} does not fit a key of type {type}: skipped", string.Join("/", node.Keys), keyType);
            }
        }
    }

    // ---- filters and sort

    /// <summary>Takes the column out of the model, with its filter and its sort.</summary>
    /// <returns>The column removed, or null when the model has no such column.</returns>
    public override IColumn<TGridItem>? RemoveColumn(string columnName)
    {
        IColumn<TGridItem>? res = base.RemoveColumn(columnName);
        if (res == null)
            return null;
        if (_sort.Any(k => k.Name == columnName))
        {
            _sort = [.. _sort.Where(k => k.Name != columnName)];
            Invalidate();
        }
        if (_filtersDefs.Remove(columnName))
            Invalidate();
        return res;
    }

    /// <summary>The comparer for the values of column <paramref name="columnIdx"/>, as <see cref="PocoColumnComparer.GetComparerForColumn"/> gives it.</summary>
    protected virtual IComparer<object>? GetComparerForColumn(int columnIdx)
    {
        return PocoColumnComparer.GetComparerForColumn(GetColumn(columnIdx));
    }

    /// <inheritdoc/>
    protected override void ValidateStoredColumn(int columnIndex)
    {
        if (GetColumn(columnIndex).IsSortable())
            PocoColumnComparer.CheckCanSort(GetColumnName(columnIndex), GetColumn(columnIndex).GetValueType(), GetComparerForColumn(columnIndex));
    }

    /// <inheritdoc/>
    public bool IsFilterable() => true;

    /// <inheritdoc/>
    public void ApplyFilters(IEnumerable<KeyValuePair<string, AFilterDef>> filters)
    {
        var checkedFilters = CheckFilterColumns(filters);
        _filtersDefs.Clear();
        foreach (var entry in checkedFilters)
            _filtersDefs.Add(entry.Key, entry.Value.Clone());
        Invalidate();
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, AFilterDef> GetFilters() => _filtersDefs.Definitions;

    /// <inheritdoc/>
    public bool IsFiltered() => _filtersDefs.IsFiltered();

    /// <inheritdoc/>
    public bool IsSortable() => true;

    /// <inheritdoc/>
    public void SetSortedColumn(string? columnName, bool ascending) =>
        SetSortedColumns(columnName == null ? [] : [new(columnName, ascending)]);

    /// <inheritdoc/>
    public IReadOnlyList<SortedColumn> GetSortedColumns() => _sort;

    /// <inheritdoc/>
    /// <remarks>Each level is sorted among siblings.</remarks>
    public void SetSortedColumns(IEnumerable<SortedColumn> columns)
    {
        List<SortedColumn> keys = [.. columns];
        if (keys.SequenceEqual(_sort))
            return;
        _sort = SortKeys.Checked(this, keys, GetComparerForColumn);
        Invalidate();
    }

    /// <inheritdoc/>
    public bool IsMultiSortable() => true;

    /// <summary>Not supported on a tree.</summary>
    /// <exception cref="InvalidOperationException">Always: a tree's rows are not in one order to search.</exception>
    public ValueTask<int> SearchOnSortedColumnAsync(object? value, CancellationToken ct = default)
        => throw new InvalidOperationException("A tree's rows are not in one order to search");

    /// <inheritdoc/>
    public bool CanSearchOnSortedColumn() => false;

    /// <inheritdoc/>
    public bool CanDoContainsSearch() => true;

    /// <inheritdoc/>
    /// <remarks>Over the rows shown. The token is ignored: the data is already in memory.</remarks>
    /// <exception cref="ArgumentException">Thrown if the column does not exist.</exception>
    public ValueTask<int> ContainsSearchAsync(string columnName, string value, bool forward, int startFrom, CancellationToken ct = default)
    {
        int colIdx = GetColumnIndex(columnName);
        if (colIdx < 0)
            throw new ArgumentException($"Column not found: {columnName}");
        SyncImpl();
        return ValueTask.FromResult(PocoColumnComparer.ContainsSearch(_items, this, colIdx, value, forward, startFrom));
    }

    // ---- types

    // A row's place: its key under its parent's place, as a row under two parents has two places, each expanded on its own
    private sealed class PathKey(PathKey? parent, object key) : IEquatable<PathKey>
    {
        private readonly int _hash = HashCode.Combine(parent?._hash, key);

        public PathKey? Parent => parent;

        public object Key => key;

        public int Depth { get; } = parent == null ? 0 : parent.Depth + 1;

        // From the root's down to its own
        public IEnumerable<object> Keys() => parent == null ? [key] : parent.Keys().Append(key);

        public bool Equals(PathKey? other) => other != null && (ReferenceEquals(this, other)
            || (_hash == other._hash && Depth == other.Depth && Equals(key, other.Key) && Equals(parent, other.Parent)));

        public override bool Equals(object? obj) => Equals(obj as PathKey);

        public override int GetHashCode() => _hash;

        public override string ToString() => string.Join("/", Keys());
    }

    private sealed class Node(TGridItem item, PathKey path, bool folder, bool expanded, bool hasChildren) : ITreeNode
    {
        public TGridItem Item => item;

        public PathKey Path => path;

        public bool IsExpanded() => expanded;

        public int GetLevel() => path.Depth;

        public bool IsLeaf() => !folder;

        public bool IsSubTotal() => false;

        // whether or not the filter shows them, and true while not asked for
        public bool HasChildren() => hasChildren;
    }
}
