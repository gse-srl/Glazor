# Changelog

What changed in each release of `Glazor`, `Glazor.Paging` and `Glazor.EntityFrameworkCore`, which are released together at the same version.

## 1.2.0 (2026-12-25)

### Added

- PostgreSQL support in the EF models: keyset paging, the sorted search, the sorts in memory, the enum and the date filters
  work on it. See [what the host sets](docs/data-models.md#requirements-and-gotchas).
- MySQL support in the EF models, keyset paging included, with the `Microting.EntityFrameworkCore.MySql` provider. See
  [what the host sets](docs/data-models.md#requirements-and-gotchas).
- `Glazor.Paging`, a new package: paged models over a source other than EF Core, Dapper or a web service, that functions of the
  host read. The demo has a page for each with Dapper.
  - [`PagedDataGridModel`](docs/data-models.md#pageddatagridmodelt) and `EditablePagedDataGridModel`, for the grids.
  - [`PagedFolderModel`](docs/data-models.md#pagedfoldermodelt), a tree read one folder at a time, as `EFFolderModel` is.
  - [`IRangeDef` and `ISetDef`](docs/data-models.md#the-two-functions), in `Glazor`, give the source the bounds of a range filter and the
    values of a set, whatever their type.

### Changed

- `OnDiskChunkedList` and `MessagePackConf` are in the `Glazor.Paging` package, which `Glazor.EntityFrameworkCore` brings; their
  namespace is the same.
- `Glazor.EntityFrameworkCore` references `Microsoft.EntityFrameworkCore.Relational` too, 10.0.0 or later, as the EF providers for
  relational databases do.
- `EFDataGridModel` and `EFFolderModel` refuse an `ItemKeyExpr` that gives an array, such as a `byte[]`, or a class with no
  `Equals` of its own, also as a member of a composite key: such a key never equals the one read again, so each sort
  or reload lost the current row.
- A grid whose touch scroller is off no longer loads its script, nor calls the browser for it at every render.

### Fixed

- On SQL Server the type-ahead on an `EFDataGridModel` finds its row in a column with apostrophes or hyphens, such as
  `D'Angelo`, which most collations there sort otherwise than .NET.
- A column with a `FilterDef` of its own over a number, a date, a `bool` or an enum property gets its editor when the grid edits
  rows in place: with `EFProperty` it showed its value only, and with `EditProperty` the grid threw.
- A `TriStateCheckbox` goes back to the value the page holds when the page does not take a change, as Blazor's own checkbox does:
  a page that gives it a `Value` and handles `ValueChanged` writes the new value back, or uses `@bind-Value`.

## 1.1.6 (2026-12-22)

### Added

- `EFDataGridModel.KeysetPaging`, on by default: each page is read after the last row read instead of skipping the rows
  read, so with a matching index a page deep in a table costs as one near its start, and other users' inserts and deletes no
  longer shift the pages. It applies on SQL Server and SQLite; other cases page by offset as before. See
  [Keyset paging](docs/data-models.md#keyset-paging).
- `FolderModel`, an in-memory tree that asks for a folder's children when it first opens, sorts each level among
  siblings, keeps the parents of a match under a filter and saves the folders expanded in the grid's memento; the demo's
  Tree page uses it. See [`FolderModel<T>`](docs/data-models.md#foldermodelt).
- [`InputDateTime`](docs/inputs.md#inputdatetime), Blazor's `InputDate` for values with a time, without its loss of digits
  while typing in Chrome and Edge. The date filter and the grid's cell editors use it.

### Changed

- The type-ahead on a paged `EFDataGridModel` reaches a row far down with a count and one read instead of many reads.
- `EFDataGridModel` and `EFFolderModel` add the key after the base query's own order in the direction of its first `OrderBy`:
  under an `OrderByDescending`, rows with equal values now come by descending key, where they came by ascending key.
- The grid's cells are 1 px apart whatever the host sets on its tables.

### Fixed

- Under `EditMode.OnClick` and `EditMode.OnMove` a click on the row heading's Cancel or Post works, `InputChoice`s drawn in
  a loop no longer share one radio group, an `OnPost` that takes the grid off the page no longer ends the circuit, and the
  text of the inputs takes the theme's colour, as their background does.

## 1.1.5 (2026-12-17)

### Added

- `Glazor.Inputs`, Blazor inputs for an `EditForm`, bound with `@bind-Value` as `InputText` is: `InputChoice`, one choice as
  radio buttons or as buttons side by side; `InputAmount`, Blazor's `InputNumber` showing an amount as its culture writes it,
  thousands separated and decimals fixed, with the numeric keypad's decimal key writing the culture's separator; `InputCombo`,
  a list with a search box, from memory or from a search function of the host, bound to the item chosen or to a key of it;
  and `InputMultiCombo`, the same list with a tick on each item, bound to the list of the values chosen, with a limit and
  items the host disables. They take the editors' theme properties. See
  [Inputs](docs/inputs.md); the demo has an Inputs page, and its In-place edit grid page uses the combo as a cell editor.

### Changed

- `glazor-very-light.css` is now `glazor-light.css`: an app that links it changes the link. The defaults in `glazor.css` are
  the classic theme, as the demo's theme picker calls them.

### Fixed

- `PopupValidationMessage`'s icon sets no `position` again, so a host's `Class` can place it, absolute in the corner of its
  input: since 1.0.45, which drew the icon without Font Awesome, the library's `position: relative` beat a host rule of one
  class and the icon fell under the input, on a line of its own.

## 1.1.4 (2026-12-09)

### Added

- A sort key that orders only the rows read so far shows its arrow hollow in the header, with a title saying so: on a paged
  `EFDataGridModel`, a key the database does not sort, until the last row is read. Before a sort, the header's title and the
  column menu's hollow arrows say which sorts would do so. `IDataGridModel.IsSortedAmongRowsRead` says it for any keys,
  false by default.
- `FilterDefFactory.ResolvePersistedEnumType` resolves an enum's persisted type name through `GetEnumType` of the factory
  reading the filter, so a definition of the host's own that persists one is covered by the host's allow-list, as `EnumDef` is.
- .NET 11 hosts are supported: the packages still target `net10.0`, and the tests run on .NET 10 and on .NET 11 with EF Core 11.

### Changed

- Under a sort by several columns a paged `EFDataGridModel` has the database sort the leading `EFProperty` keys, over the
  whole table, when a later key is not one; memory sorts the rows read by every key. Before, one key the database could not
  sort sent every key to memory.

### Fixed

- A paged `EFDataGridModel` that has read every row still knows it after a sort change, a reload or the same filters applied
  again: the header no longer draws a key's arrow hollow, nor `aria-rowcount` as unknown, over rows all read.
- `Glazor.EntityFrameworkCore` takes MessagePack below 4.0: MessagePack 4 changed the API the spill to disk uses, so a host
  that resolved it failed at the first spill; it now gets warning NU1608 at restore.

## 1.1.3 (2026-12-04)

### Added

- A `Layoutable` grid lets the user size a column: by dragging the right border of its header, where the column follows the
  pointer, or with the layout dialog's size field; the column menu's and the dialog's Default size put back the column's
  own. `ColumnResizeEnabled`, on by default, turns all of them off.
- Sorting by several columns: a Shift+click on a header adds its column as a further key, and the column menu's Then sort
  and Remove from sort do the same; each key shows its place. `SetSortedColumns` and `GetSortedColumns` on the models take
  and give the keys, and the memento saves them all. On an EF model the database sorts when every key is an `EFProperty`
  column.
- The `glazor-very-light.css` theme: white, with near-white greys, a soft blue for the current row and the main buttons and
  amber for the accents.

### Changed

- Under `ShowColumnGroups` the cell above columns without a group is hatched and has no border, alike above fixed columns,
  so it reads apart from a group with no label.
- `IDataGridModel` gives and takes the sort as keys: a model of the host's own implements `GetSortedColumns` and
  `SetSortedColumns`, and `SetSortedColumn` is a default member that calls `SetSortedColumns`, as the
  `DataGridModelWrapper`'s, no longer virtual, does: a wrapper that changes the sort overrides `SetSortedColumns`.

### Removed

- `GetSortedColumn`, `GetSortType` and the `SortType` enum: `GetSortedColumns` gives the keys, the first one with its
  direction. `EFDataGridModel.ReadRequest`'s `SortedColumn` and `SortedAsc`: `SortedColumns` carries every key.

## 1.1.2 (2026-12-02)

### Added

- A `Layoutable` grid moves a column by dragging its header. A marker shows where it will go, a drop is a layout change, and
  past the columns in view the drag scrolls them. `ColumnDragEnabled`, on by default, turns it off. A header that can move
  shows a grip at its left: with a mouse on hover, while the whole header drags; on a touch screen always, and only the grip
  starts a drag.
- `ListDistinctDef` and `ListValuesInSetDef`, the in-memory counterparts of `EFDistinctDef` and `EFValuesInSetDef`, read the
  values to choose from a list.

### Changed

- The column menu offers Shift left and Shift right only on a `Layoutable` grid, since moving a column is a layout change.
- Under `ShowColumnGroups` every header sits in the second row, and adjacent columns without a group share one empty cell of
  the group row, so the header keeps its height whatever columns are in view.
- Column widths are written with decimals, so the sized columns take their whole share and the edge cells keep their width
  as the columns scroll.
- After a timeout the host handles in `OnTimeout`, the grid shows a "Reload the data" button in its place, at the height it
  took, and reads nothing until the user acts; its dialogs close.
- Filters are stricter and more consistent: a filter must be of its column's kind, and `SetFilter`, `SetFilters`, the filter
  dialog and `RestoreMemento` check it alike, throwing for or dropping what the column cannot take; NaN counts as null;
  several edge cases in the filter definitions, their persistence, the sorted-column search and `EqComparers` are fixed.

### Removed

- The `glazor-aurora.css` theme.

## 1.1.1 (2026-11-25)

### Fixed

- `AppLoading`'s wheel gives way to Blazor's error bar when the circuit fails before the layout arrives; getting started
  asks for the bar in `App.razor`.
- The default of `TouchScrollerEnabled` is read from `Grigliaria:TouchScrollerEnabled` and logged once, not once per row
  type.
- The README's screenshots show on nuget.org.

## 1.1.0 (2026-11-23)

The first public release.
