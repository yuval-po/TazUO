# Header cell factory

Implemented. See deviation 109 for what the implementation settled.

Lets a consumer replace or decorate the whole header cell. Needed before the filter pane: the per-column
filter glyph lives in the header cell, and there is no seam to put it through today.

## Today

`VirtualTable.Chrome.cs` builds every header cell itself (`CreateHeaderCell`, private): a `Panel` holding
a `HorizontalStackPanel` of caption `Label` + sort marker. The table keeps four parallel arrays
(`_headerCaptions`, `_headerMarkers`, `_headerMarkerKeys`, `_headerGroups`) and reads them from
`RefreshHeaderText`, `ApplyMarker`, `MarkerReserve`, `HeaderNaturalWidth`.

`SortMarkerFactory` is the only hook, and it supplies the sort glyph alone.

## Shape

```csharp
// VirtualTable<T>
public Func<TableHeaderContext<T>, Widget>? HeaderCellFactory { get; set; }

public readonly record struct TableHeaderContext<T>(
    TableColumn<T> Column,
    int Index,
    SortSpec<T>? Sort,      // null when unsorted; carries rank for multi-sort
    Widget Caption,         // what the table would have built
    Widget? SortMarker);
```

Hand back `Caption` untouched, wrap it, or ignore both and return your own widget. **Decoration and
replacement stop being separate features** - that is the whole point of handing the built widgets over
rather than only describing them.

Same idea as the other widget factories (`TableRowSelection<T>.CheckFactory`, `SortMarkerFactory`), minus
their bind phase: header cells are one per column and not pooled, so nothing recycles across rows.

## Why no `Bind`

The table keeps the widgets it handed over, so it goes on driving them:

- `RefreshHeaderText` writes `Caption.Text`, its `MaxWidth` cap and the group alignment.
- `ApplyMarker` swaps `SortMarker` when the sort state moves.
- `HeaderNaturalWidth` measures the caption to size `Auto` columns (`VirtualTable.Binding.cs:244`).

All of that keeps working for a cell that reuses the handed widgets, which is the common case. A cell that
ignores them is on its own - no text updates, no ellipsis cap - and only needs the table to measure the
returned widget instead of a caption it no longer has.

## Consequences

- `SortMarkerFactory` becomes redundant: a marker-only override returns `Caption` + its own glyph. Remove
  it (no BC concerns) or keep as sugar - decide at implementation.
- `CreateHeaderCell` splits: build caption and marker as now, then either wrap them itself or pass them to
  the factory.
- The context needs **no filter member**. The glyph asks the table
  (`table.ClausesFor(column)`, see `07-filter-pane.md`). The earlier answer - "`column.Filter` hangs off
  the column already" - is stale: `07` settled on the table holding no per-column filter state.

## Settled at implementation

- **`Sort` stays a create-time snapshot.** The factory runs when the column set changes, not per click.
  The table swaps the marker itself, so a cell keeping it follows the sort without reading `Sort` at all;
  one that wants more reads `table.Sort` live.
- **The table keeps header clicks.** A cell that swallowed them would break sort-on-click for everyone
  decorating for one glyph. A filter glyph will need its own click not to reach the sort handler.
- **The selection column's header is not built here** - `CheckFactory` owns that widget.
- **No `Bind`, no cell base class.** The table goes on driving the caption and marker it handed over; a
  cell that drops them is measured whole instead.
- **`SortMarkerFactory` stays** as the narrower seam.

## Measuring a cell

`HeaderNaturalWidth` answers three ways, by what the cell is:

- **No caption in it** - measured whole; there is nothing else to ask.
- **The header's own cell** - arithmetic, a free gauge label plus the marker's reserved room, because its
  caption is capped to the column's width and asking it answers with the number being computed.
- **A cell that kept the caption and added beside it** - measured whole with the cap lifted and put straight
  back. The only way to count what it added; without it the extra silently overflows the column.

The lift is reached while sampling auto widths, not per pass. An unsorted column's marker is hidden, so the
measure passes over it and the reserve is added anyway - which is what stops a column re-ellipsizing the
moment it is sorted.
