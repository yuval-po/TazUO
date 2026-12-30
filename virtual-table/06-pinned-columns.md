# Pinned / Frozen Columns — Spec

Status: **optional P2, not started.** Self-contained: a fresh session can implement from this file plus
`02-api.md` and `03-behaviors.md`.

Deferred by choice, not by blocker. Nothing in the tree asks for it — the journal has three columns, the
test bed four — and the open behavioural questions below are better answered by a real consumer than
guessed at. Everything else in P2 is done.

## What it is

Columns that do not move when the table is scrolled horizontally. The row splits into three regions:

```
        pinned │   scrolls horizontally    │ pinned
      ┌────────┼───────────────────────────┼────────┐
      │ Name   │ Str  Dex  Int  HP  Mana … │ Action │
      ├────────┼───────────────────────────┼────────┤
      │ Zog    │  80   45   20  95   40  … │  [x]   │
      └────────┴───────────────────────────┴────────┘
```

Excel *Freeze Panes*; AG Grid *column pinning*. The point is keeping the column that identifies a row
visible while scrolling through many data columns.

Cell contents never scroll independently. A cell narrower than its text clips or ellipsizes exactly as it
does today.

## API

Per column, matching AG Grid's `colDef.pinned`:

```csharp
public enum ColumnPin { None, Left, Right }

column.Pinned = ColumnPin.Left;
```

`TableColumn<T>` already carries per-column layout state (`Sizing`, `MinWidth`, `MaxWidth`,
`HeaderAlignment`) and already raises `Changed`, which is the re-layout trigger. One settable property is
the whole API.

**Deliberately not ported from AG Grid:**

| Theirs | Why not |
|---|---|
| `applyColumnState({state, defaultState})` | Assigning the property is the runtime API. No virtual-DOM round trip to defend against |
| `initialPinned` | Exists only because their re-render can clobber user changes |
| `lockPinned` | Same concept as the per-column `Movable` flag already deferred; land them together |
| `processUnpinnedColumns` | Their answer to pinned-exceeds-viewport. See *Degradation* below for a cheaper one |

## Decision: pinning reorders `Columns`

AG Grid auto-reorders so left-pinned columns come first and right-pinned last. **Do the same.**

The alternative — keep `Columns` in the consumer's order and derive the three regions by scanning — was
rejected. `Columns` is the display order, and reorder depends on that: `MoveColumn` converts a drop
boundary straight into a `Columns.Move`. Break the equality and every geometry site has to translate
through a grouping.

The cost is that setting `Pinned` reshuffles a collection the consumer owns, which is surprising from a
plain setter. Document it on the property.

### This converges with the selection column

`_selectionColumn` is held outside `Columns` at effective slot 0 — it is already pinned left by fiat, the
same way AG Grid locks theirs to the left edge.

Because pinned columns sort to the ends, effective order stays `[selection] + Columns`, so
`EffectiveColumn(int)` and `EffectiveColumnCount` need **no change**. That is the main reason this
decision is the cheap one.

Once `ColumnPin` exists the selection column should become `Pinned = Left` and shed its special case —
two mechanisms for "pinned left" is one too many.

## Layout model

Today: one offset, one strip. `row.Arrange(new Rectangle(-_horizontalOffset, …))` moves every column
together; the viewport clips.

After: three regions, three origins.

| Region | Origin | Clipped by |
|---|---|---|
| Left | `0` | its own right edge |
| Centre | `-_horizontalOffset` | both pinned regions |
| Right | `viewportWidth - rightWidth` | its own left edge |

Horizontal scroll range becomes the **centre** region's width against the centre's visible width, not
`_totalColumnWidth` against the viewport.

`NaturalWidth()` still sums every column plus the gutter; pinning changes where columns sit, not what they
want.

## The actual work

Volume is moderate. Risk is concentrated in one place: **every site below encodes the same assumption —
one offset, one strip, walk from zero.** Pinning invalidates all of them at once, and the failures are
geometric (wrong region, wrong origin, clipped at the wrong edge), which is harder to spot than the
index arithmetic the selection column needed.

19 `_horizontalOffset` sites across 8 files, plus 8 loops walking `_columnWidths`:

```
Layout.cs:104,106,146     ClampHorizontalScroll, scrollbar position
Scrolling.cs:15,80,199,204,303,434   the offset itself, drag, paging
Binding.cs:287            row arrange            <- splits into three
Chrome.cs:522             header arrange         <- splits into three
Chrome.cs:565             ColumnAt
GridLines.cs:66           column rule x
Resize.cs:102             TryResizeHandleAt
Reorder.cs:198,226,255,317  EffectiveColumnIndexAt, DropSlotAt, BoundaryPosition, ColumnSlice
Selection.cs:343          IsWithinColumn
```

A region-aware helper pair should replace the open-coded arithmetic rather than each site growing its own
branch — something like `RegionOf(int column)` and `ColumnOriginX(int column)`, with every site asking
instead of computing.

**`Children` mutation:** per-region clipping most naturally wants region host panels. `03-behaviors.md`
is explicit that `Children` mutates only on pool or column changes, never on scroll — any `Children`
mutation blows the whole ancestor chain's measure cache. Region hosts must be built with the cells, not
per pass.

## Open behaviour, to settle with a real consumer

1. **Pinned wider than the viewport.** The centre collapses to nothing and there is nothing to scroll. AG
   Grid force-unpins, capped at `grid − 50px`. Cheaper and less surprising: clamp the centre to a minimum
   and let the pinned regions clip — degrade rather than silently rewrite the consumer's config.
2. **Reorder across regions.** AG Grid lets a drag carry a column in and out of a pinned region, re-pinning
   it. Simpler first cut: drops stay within the dragged column's own region.
3. **Pinning a middle column.** Under this decision it moves to the end of its region. Confirm that reads
   right before shipping it.
4. **Right-pinned and the vertical gutter.** The right region sits inside the viewport, so it must not
   overlap the vertical scrollbar.

## Testing

Mirror what the selection column needed, with geometry in place of indices:

- Re-run the existing chrome, resize and reorder fixtures with a pinned column present. That is what caught
  the off-by-one sweep last time and it is the highest-value test here too.
- Pixel readback for the region clipping: a centre cell scrolled under a pinned region must not draw over
  it. Structural assertions cannot see that — same reason the sort marker needed a readback.
- Scroll range: with columns pinned, the horizontal maximum must shrink by the pinned widths.
- Hit testing at the seams: a click one pixel either side of a region boundary must land in the right
  column at every scroll offset.

Budget ~400-500 lines of production code and ~500-700 of tests.
