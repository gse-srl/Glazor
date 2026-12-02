# Changelog

What changed in each release of `Glazor` and `Glazor.EntityFrameworkCore`, which are released together at the same version.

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
