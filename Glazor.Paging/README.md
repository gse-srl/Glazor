# Glazor.Paging

**Paged data models for the Glazor data grids over any source: SQL with Dapper, a web service.**

This package adds the models that put a Glazor grid over a source of your own, too large to load whole:

- **`PagedDataGridModel<TGridItem>`** and **`EditablePagedDataGridModel<TGridItem>`** — two functions read the source, a page
  of rows and one row by its key. The source sorts and filters the columns declared with `EFProperty`; the model keeps the
  current row across a sort, a filter or a reload, searches as the user types, and edits rows in place.
- **`PagedFolderModel<TGridItem>`** — a tree for `Treegliaria`, whose folders a function of yours reads when they open.
- **`OnDiskChunkedList<T>`** — the list the rows read are kept in: chunks spilled to disk as plaintext MessagePack, in the OS
  temp directory unless `SpillDirectory` says otherwise, so a grid scrolled far costs a few pages of memory. The rows must be
  serializable by MessagePack; `CreateItemsListFn` keeps them in memory instead.

```csharp
_model = new EditablePagedDataGridModel<Order>
{
    ItemKeyExpr = o => o.Id,
    ReadPageFn = _orders.ReadPageAsync,
    ReadRowFn = _orders.ReadRowAsync,
};
```

For an EF Core query use `Glazor.EntityFrameworkCore`, which is built on this package.

**Server-only.** The paged models fetch rows during rendering and block the circuit while they wait, which the
single-threaded WebAssembly runtime cannot do: use them in a Blazor Server project interactive from the root, with the
application's one `Spinner` in its layout.

## Installation

```bash
dotnet add package Glazor.Paging
```

It pulls in the `Glazor` package at exactly the same version, since it uses its internals, so the two are released and
upgraded together.

## Documentation

The guides are in the [Glazor repository](https://github.com/gse-srl/Glazor): its
[README](https://github.com/gse-srl/Glazor/blob/main/README.md) for the library as a whole,
[Getting started](https://github.com/gse-srl/Glazor/blob/main/docs/getting-started.md) for the wiring, and
[Data models](https://github.com/gse-srl/Glazor/blob/main/docs/data-models.md#pageddatagridmodelt) for these models, with a complete
source for SQL Server written with Dapper.

## License

Copyright © 2025-2026 G.S.E. Servizi Evoluti s.r.l. Licensed under Apache-2.0.

**DISCLAIMER:** This documentation and some tests were generated with the assistance of artificial intelligence (AI). 
The final content has been reviewed, edited, and verified by a human professional to ensure accuracy and quality.
