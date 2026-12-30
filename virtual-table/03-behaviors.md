# Behaviors

All types referenced here are declared in `02-api.md`. **Nothing is redeclared in this file.**
Myra facts cited as `01:` refer to `01-myra-facts.md`.

**The pseudocode below is a mechanism sketch, not transcribable code.** Where it disagrees with
`02-api.md`, the API file wins — check every member against it before writing the real thing. Five review
rounds found that prose drifts from declarations faster than it can be kept in sync; treat the control
flow as intent and the signatures as authority.

## Vocabulary

| Term | Meaning |
|---|---|
| Viewport | Visible rect of the scrollable area: `ActualBounds` minus header minus scrollbar gutters |
| Extent | Total scrollable content height in pixels |
| Scroll offset | Pixels from the top of the extent to the top of the viewport |
| Window | Row-index range intersecting the viewport, **inclusive of overscan** |
| Overscan | Extra rows bound just outside the visible range so fast scrolling shows no gaps |
| Pool | Fixed set of `VirtualTableRow`s that are permanent `Children` of the viewport widget. Size driven by **viewport height, never row count** |
| Bind | Fill a row's cells from data **and** apply its visual state (selection, hover, alternating background) |
| Recycle | Rebind a pooled row from one index to another. No allocation, no `Children` mutation |
| Block | A page-aligned range of `PageSize` rows. The source's unit of fetching, caching, dedup and eviction |

## Pool

**Size**: `RowVirtualizer.RequiredPoolSize(viewportHeight, Overscan)`, computed from
`IRowExtentMap.MinRowHeight` rather than the average or current row height. Using the minimum
over-provisions the pool, so scrolling from tall rows into short ones can never need more slots than
exist — the case that would otherwise force a resize mid-scroll under `RowSizing.PerItem`.

**Construction**: for each slot, call `column.CreateCell()` once per column, hand the array to
`BuildCells`, then `AttachColumnWidths(_columnWidths)` so the row reads the table's shared array in place.

**`Children` mutates only** when the viewport resizes (pool grow or shrink) or when `Columns` changes
shape. **Never on scroll.** `01:` records that any `Children` mutation blows the entire ancestor chain's
measure cache.

**Column collection changes**: `Columns` is an `ObservableCollection`, so add/remove/reorder raises a
change event. The handler calls `BuildCells` on every pooled row with a fresh cell array, re-resolves
widths, and re-samples if any column is `Auto`. This is the one path that rebuilds cells after pool
construction; it is not a scroll-path operation.

**Parenting**: pool rows are children of the **clipping viewport widget**, never of the table directly.
`01:` records that `ContainsGlobalPoint` tests bounds rather than the scissor rect, so a clipped row's
hidden half would otherwise stay clickable under the header.

## Index ranges — two of them

Unknown-count mode needs headroom past the loaded edge so that scrolling into it triggers the next fetch.
Without headroom the scrollbar bottoms out at the last loaded row and nothing prompts a fetch.

```
rowCount    = TotalCount ?? LoadedCount                        // indices known to hold data
padRows     = (TotalCount is null && !IsExhausted)
                 ? ceil(viewportHeight / extentMap.MinRowHeight)
                 : 0
bindableMax = rowCount + padRows
```

**Pad rows are placeholder rows.** A pad index means "past what is loaded, may or may not exist, fetch
pending" — which is behaviourally identical to "not resident, fetch pending". They take the same
`BindPlaceholderRow` branch and need no distinct template or bind path. An earlier revision gave them a
separate sentinel bound from `LoadingTemplate`, which did not fit the per-column cell model, allocated a
widget per recycle, and made the whole-table Loading state unreachable.

`UnknownCountPad` is expressed in **rows**, derived from one viewport's worth at the map's minimum row
height — `MinRowHeight` is always defined (`02-api.md`), so this works under `PerItem` sizing too. The pad
exists only while the count is unknown and the source is not exhausted; once exhausted it collapses to
zero and the sentinel disappears, which is what distinguishes "reached the end" from "more is coming".

`extentMap.SetRowCount(bindableMax)` is the single mutator; extent follows from it. Both numbers derive
from the same place, so they cannot drift.

## The bind loop

Runs inside `VirtualTable<T>.InternalArrange`, after viewport layout and width resolution. There is no
base class and no abstract seam — the whole loop lives in one generic class.

```
if Source is null:  return            // nothing to bind; state overlay handles the visuals

SuppressInvalidateMeasure = true;
try:
    virtualizer.ComputeWindow(viewportH, Overscan, bindableMax, out first, out last)
    // first/last ALREADY include overscan — do not subtract Overscan again here

    for k in 0 .. pool.Count-1:
        index = first + k

        if index > last or index >= bindableMax:
            pool[k].Visible  = false          // park: costs nothing in layout (01:)
            pool[k].RowIndex = -1
            continue

        pool[k].Visible = true

        if index < rowCount and source.TryGetRow(index, out item):
            BindRow(pool[k], index, item)
        else:
            BindPlaceholderRow(pool[k], index)   // covers both non-resident and pad rows

        pool[k].Arrange(rect at extentMap.OffsetOf(index) - scrollOffset)

    // One call per pass, only when there is actually a window to fill.
    if pool.Count > 0:
        source.EnsureRows(new TableQuery<T>(first, last - first + 1, Filter, Sort, QueryVersion))
finally:
    SuppressInvalidateMeasure = false;
```

**`index` is viewport-bounded by construction.** `k` iterates pool slots, not rows, so `index` never
leaves the window. Row 500,000 is untouched unless the window is actually there. A programmatic jump
relocates the window, so a jump fetches **at the destination only** — never a walk through everything in
between.

`ComputeWindow` returns the window already widened by overscan. The loop adds nothing further; applying
overscan twice would silently double the pool's reach and waste fetches.

`SuppressInvalidateMeasure` is mandatory, not an optimisation. `01:` records that `Label.Text` calls
`InvalidateMeasure`, which would otherwise cascade to `Desktop.InvalidateLayout()` once per cell per tick.
The flag is checked before the parent walk, so it truncates the cascade at the table — each cell→row→
viewport hop below the table still runs, which is why Stage 0 measures the residual.

Bind helpers:

```csharp
private void BindRow(VirtualTableRow row, int index, T item)
{
    for (int c = 0; c < Columns.Count; c++)
        Columns[c].Bind(row.GetCell(c), item);
    row.RowIndex = index;
    ApplyRowVisualState(row, index);
}

// Same shape as BindRow: calls Columns[c].BindPlaceholder, then sets RowIndex and visual state.
// Setting RowIndex matters — click-to-anchor on an unresolved row depends on it.
private void BindPlaceholderRow(VirtualTableRow row, int index);
private void ApplyRowVisualState(VirtualTableRow row, int index);  // selection, hover, alternating bg
```

### Non-row states

The bind loop handles three row states. Three table-level states bypass it entirely and render a template
in place of the pool, which is hidden:

| State | Condition | Renders |
|---|---|---|
| Error | `LastError != null` | `ErrorTemplate` |
| Loading | `rowCount == 0 && !IsExhausted` | `LoadingTemplate` |
| Empty | `rowCount == 0 && IsExhausted` | `EmptyTemplate` |

Gated on **`rowCount`**, not `bindableMax` — the pad inflates `bindableMax` above zero precisely when the
table is empty and fetching, which would make Loading unreachable. Loading means exactly "no data
available and a query is in progress"; it has nothing to do with the bind loop.

Precedence: Error beats Loading beats Empty. Showing "nothing here" for a database error is wrong, and so
is showing it while the first page is still in flight.

The template widget is created **once on state entry**, held in `_stateOverlay`, and toggled with
`Visible` — it is not re-invoked per frame, and entering or leaving a state does not add or remove
`Children` on the scroll path. The pool is hidden wholesale via the viewport's `Visible` while an overlay
is up.

## Paging — owned entirely by the source

The table makes **one call per bind pass**: `source.EnsureRows(query)`. It never computes blocks, never
reads `PageSize`, never inspects cache state.

Rationale: the transport layer is the only thing that knows latency, round-trip cost and whether ranged
reads are even supported. Precedent — Qt's `QAbstractItemModel.fetchMore` takes no count at all, UIKit's
`prefetchRowsAt(indexPaths:)` states need and lets the source satisfy it, Android Paging 3 puts `pageSize`
in `PagingConfig`. (AG Grid is the counter-example, putting `cacheBlockSize` on the grid — but its
datasource is a bare callback with nowhere to hold a cache, which ours is not.)

`AsyncRowSource<T>.EnsureRows`:

```
if query.Version != lastVersion:
    cancel all in-flight          // CTS; cooperative, see below
    flush block cache and pending mailbox
    lastVersion = query.Version

widen  = [query.Offset - PrefetchBlocks*PageSize, query.Offset + query.Limit + PrefetchBlocks*PageSize]
blocks = page-aligned blocks covering widen, clamped to >= 0
for each block not cached and not in flight:
    if pendingCount >= MaxPendingPages: break      // backpressure, see below
    mark in flight
    FetchAsync(new TableQuery<T>(block.Start, PageSize, query.Filter, query.Sorts, query.Version), ct)
cancel in-flight blocks that fell outside widen
```

`PageSize` is **fixed**. It is never auto-adjusted to the requested range — an earlier revision clamped it
up to the range width, which made the effective page size vary with viewport size and shifted the block
grid out from under the cache. A `PageSize` smaller than a viewport costs extra round-trips per screen;
that is a misconfiguration, not something to silently correct.

In-flight tracking lives here and **only** here. `RowVirtualizer` deliberately holds no request state; two
trackers would mean two answers to "is this fetch pending".

### Threading invariant — the one rule that matters

**A `FetchAsync` continuation enqueues to the mailbox and does nothing else.** It does not write the
payload cache, does not populate the key cache, does not touch `LoadedCount`/`TotalCount`/`IsExhausted`.
All of that happens on the UI thread inside the drain, when the table calls `TryDequeuePage` and the
source applies the page.

Consequence: there is **no concurrent reader/writer** on any cache, so no locks are needed on the read
path that the bind loop exercises every arrange pass. The mailbox is the only shared mutable state, and it
is a `ConcurrentQueue`.

The alternative — background threads writing the caches under a lock — is a materially different widget.
Do not drift into it.

### Debounce

With `FetchDebounce > 0`, `EnsureRows` does not dispatch immediately. It records the requested range,
(re)starts a timer for `FetchDebounce`, and dispatches only when the timer elapses without a newer
`EnsureRows` call. A newer call replaces the pending range and restarts the timer. Placeholders render
throughout, because binding never waits on fetching. With `FetchDebounce == Zero` the timer is skipped
entirely and dispatch is synchronous with the call.

### Version is not redundant with cancellation

| Mechanism | Job | Guarantee |
|---|---|---|
| `CancellationToken` | Stop work early, save the round-trip | Best-effort, cooperative |
| `TableQuery.Version` | Reject whatever slipped through | Absolute, checked at drain |

A `FetchAsync` already past its last cancellation check still completes and enqueues. Without the version
tag, a late page from the previous filter binds under the new one.

### Returned pages may be relocated

`RowPage<T>.Start` is **authoritative and may differ from the requested `Offset`.** Request offset 500,000
against a source holding 1,000 rows and a correct response is `Start = 950, Rows = 50, IsExhausted = true`.

On every dequeued page the table must:

1. Drop it if `page.Version != QueryVersion`.
2. If `page.Error != null`: raise `FetchFailed` always. Set `LastError` and enter the Error state **only
   if `page.Start` overlaps the current window** — a failed prefetch or overscan block the user cannot see
   must not blank an otherwise healthy table. A non-visible failure clears its in-flight mark so the block
   can be retried when it next enters the window.
3. Trust `page.Start`, not the request, when placing rows.
4. When `page.IsExhausted`, the last row is `page.Start + page.Rows.Length - 1`.
5. Recompute `rowCount` / `bindableMax`, then `extentMap.SetRowCount(bindableMax)`.
6. **Clamp the scroll offset** to the new extent, so a jump past the end lands at the real end.
7. Adopt `page.TotalCount` if non-null, upgrading extent from provisional to exact.

## Mailbox drain

`01:` records that `Arrange` early-outs while idle, so an arrange-only drain never runs when a fetch
completes against an idle viewport. `Render` is reached every frame **while the table and its ancestors are
`Visible`** — `Desktop.RenderVisual` applies no dirty check, but it does gate on `Visible`
(`Desktop.cs:680`), and `Widget.Render` returns early on `!Visible` (`Widget.cs:1053`). So:

```csharp
private void OnRowsAvailable(object? sender, EventArgs e) => _pagesPending = true;   // touches nothing else

public override void InternalRender(RenderContext context)
{
    if (_pagesPending)
    {
        _pagesPending = false;
        while (Source is not null && Source.TryDequeuePage(out RowPage<T> page))
            ApplyPage(page);               // the seven rules above
        InvalidateArrange();               // rebind next arrange — does NOT mutate Children
    }
    base.InternalRender(context);
}
```

`volatile bool` is the entire synchronisation, which is why `RowsAvailable` is specified as a "drain me"
signal that must not touch widget state. Idle cost is one bool read per frame. A page landing mid-frame
appears one frame later.

**Hidden tables do not drain.** `_pagesPending` is durable so nothing is lost, but a table in a collapsed
panel or unfocused tab accumulates pages it never dequeues. `MaxCachedPages` bounds the payload LRU, not
the pending queue — hence `MaxPendingPages` on the source, which stops issuing new fetches once the
mailbox is that deep. Without it, a background prefetch against a long-hidden table grows without bound.

### Version discipline

`QueryVersion` increments on: `Filter` assignment, any `Sort` mutation, `Source` assignment, and
`Refresh()`. `Sort` is an `ObservableCollection` precisely so in-place mutation is observable — an
`IList` would make `table.Sort.Add(...)` invisible and the bump would only fire on reassignment.

Every bump also clears the selection and scrolls to top.

## Sizing

Resolution order, once per layout pass, into `_columnWidths`: `Pixels` first, then `Auto` from its frozen
sample, then `Part`/`Fill` share what remains. Reuse the ordering logic in `GridLayout.Measure`
(`Layouts/GridLayout.cs:275+`) rather than inventing one — we do not use `GridLayout`, but its order is
correct.

### The sampler

One pass collects **row height and per-column width together** — measure the row, then read
`VirtualTableRow.LastCellSizes` for the per-column figures.

- Use **one scratch `VirtualTableRow`**, bound N times and measured N times. No pool growth.
- Sampling a page **verifies** uniformity rather than assuming it, which a single sample cannot.
- **Short-circuit**: sample height only if `RowSizing.Type == Auto`; sample widths only if some column is
  `ColumnSizing.Type == Auto`. Neither → **no sampling pass at all**.

**Re-sample triggers are exactly**: stylesheet change, UI scale change, `Columns` collection change,
`Source` assignment, and query version bump (filter/sort). **Not** on page arrival. An appended page is
not a re-sample trigger — for a streaming journal every append would otherwise re-run the sampler and
columns would visibly jitter, which is the exact failure the frozen-`Auto` rule exists to prevent.

### Row height

Default `RowSizing.Auto()`: measure a representative page against the real configured widgets. A **real
measurement**, not an estimate, adapting to style, font and UI scale automatically.

Uniform height holds only if cells are single-line (`Wrap = false` plus `AutoEllipsisMethod`, `01:`).
Wrapping cells require `PerItem`.

`RowSizing.PerItem()` requires `RowHeightProvider`; throw `InvalidOperationException` at layout time if it
is null. **`PerItem` with a known `TotalCount` and a non-resident row also throws** — the provider needs
the item, which is absent. That is the enforcement point for the limitation in `00-overview.md`.

**There is no height estimation anywhere in this design.**

## Scrolling

### Pixel versus snap

One quantization at the single place the offset is set, independent of the height model:

```
Pixel: offset = raw
Row:   offset = extentMap.OffsetOf(extentMap.IndexAt(raw))
```

Default `Pixel`. Both pass through `ClampOffset`, whose maximum is `Extent - viewportHeight` — the
offset that puts the end of the content against the bottom of the viewport. **When
`Extent <= viewportHeight` the clamp returns 0**: all content fits, so there is nothing to scroll.

An earlier revision clamped to `OffsetOf(k)` for the largest `k` with
`Extent - OffsetOf(k) >= viewportHeight`, which is **off by one row and leaves the tail unreachable** —
with 20 px rows in a 190 px viewport it stops 10 px short of the extent, so the bottom of the last row can
never be scrolled into view. The clamp carries no row knowledge at all; snapping is `QuantizeOffset`'s
job, and in `Row` mode the order is clamp first, then quantize.

### Sticky edges

Engagement is **automatic and bidirectional**, using `StickThresholdPx`:

- Offset within `StickThresholdPx` of the edge when data arrives → follow it.
- User scrolls away → sticky disengages automatically.
- User returns within the threshold → sticky re-engages automatically.

`Both` means "follow whichever edge you are parked at" — you cannot occupy both unless content fits the
viewport, in which case it is moot. `Start` covers the descending-sort feed where new rows appear on top.

`IsSticking` engages or disengages **now**; the automatic rules still apply afterwards. It is not forced
stick. Forced stick — snapping on every append regardless of user position — is deliberately not built;
consumers wanting it handle `RowsAppended` and call `ScrollToEnd()`.

### Anchoring on data change

| Change | Behavior |
|---|---|
| Query version bumped (sort/filter/source/refresh) | **Scroll to top.** Position is meaningless after a reorder |
| Insertion above the viewport, same query | **Preserve the anchor item**: record the top row's key before, resolve it after via `TryGetIndexOf`, scroll there. Falls back to pixel offset when the key cannot be resolved |
| Append at the end | **Preserve pixel offset.** Nothing above moved |

Anchor preservation deliberately does **not** apply to `Refresh()`. `Refresh()` bumps the version, which
both clears the key cache and scrolls to top — so there is no stale key to resolve against, and no attempt
to resolve one. Sticky-to-edge overrides anchoring while engaged.

## Selection

Identity, not index. Index-based selection silently retargets: select row 5 ("Bob"), sort by name
descending, and row 5 is now "Zara" — the selection became a different record.

`InMemoryRowSource<T>.GetKey(index)` is `KeySelector(items[index])`, default `static x => x`, so greedy
consumers configure nothing. The selector is set on the **source**, not the table — see `05-deviations.md`. `AsyncRowSource<T>` cannot apply a `Func<T,…>` to a non-resident row, so it
declares `GetKeyForItem(T)` for resident rows and caches each page's keys — named distinctly from
`GetKey(int)` because for `T = int` the two signatures would otherwise collide.

**The key cache is independent of the payload LRU.** `MaxCachedPages` evicts row payloads only; evicting
keys would silently drop members of a selection made thousands of rows ago. Keys are small, payloads are
not. The key cache clears only on a query version bump.

Rows never loaded have no key: `GetKey` returns null, and they cannot be added to `TableSelection.Keys`.

### Input

`OnTouchDown` is the entry point. Plain click selects and sets the range anchor; ctrl-click toggles one
row; shift-click selects the anchor-to-clicked range. A click on a placeholder or sentinel row — no key
available — sets the anchor and moves focus but adds nothing to the selection.

**Shift-range across non-resident rows**: the range may cover rows with no key, which therefore cannot
enter `Keys`. Inversion cannot express a sub-range — it is whole-scope by construction — so the rule is:

1. Every row in the range that has a key enters `Keys` immediately.
2. The index range itself is recorded as a **pending range** alongside the selection.
3. `ApplyPage` adds keys for any row falling inside a pending range as its page arrives, so the selection
   completes itself as data loads.
4. Pending ranges clear on any query version bump.

`TableSelectionState` reports `Some` while a pending range is still incomplete. A consumer that needs the
whole range immediately should use `SelectAll()` plus exclusions instead, which is O(1) and exact.

**Single non-resident rows** use the same machinery: `Select(index)` on a row with no key records a
one-element pending range and fetches the block. `Deselect(index)` while inverted does the same but
records a **pending exclusion** — needed because `SelectAll()` followed by deselecting one unloaded row is
an ordinary interaction on a million-row table, and there is no key to add to `Keys` until the page
lands. Both pending lists clear on a query version bump.

### Rule versus materialized

| Question | Member | Cost |
|---|---|---|
| *What is selected?* | `TableSelection` — "these keys" or "everything except these keys" | O(1), always answerable |
| *Which selected rows can I enumerate now?* | `SelectedRows` | O(selected and keyed); **partial under inversion** |
| *Which selected rows have data?* | `SelectedItems` | loaded only |

### Inverted selection

| Operation | Effect | Cost |
|---|---|---|
| `SelectAll()` | flip to inverted, exclusions empty | O(1), no fetching |
| `Deselect(index)` while inverted | add key to exclusions | O(1) |
| `Select(index)` while inverted | remove key from exclusions | O(1) |
| `ClearSelection()` | flip to normal, empty | O(1) |

`Count` is `Keys.Count` when normal, `TotalCount - Keys.Count` when inverted, and **null** when inverted
with `TotalCount` unknown — report unknown, never guess.

Consumers translate the rule to a query: `DELETE WHERE <Scope> AND key NOT IN (<Keys>)`. `Scope` and
`ScopeSort` are captured so the selection is self-describing when it outlives the UI state.

`TableSelectionState` drives the header checkbox: `None`, `Some` (includes inverted-with-exclusions), `All`.

## Context menu

Capture index, key and item **by value** at open time. A pool slot rebinds under an open menu, so a menu
holding a row reference would act on the wrong row.

Under `UseSelection`: right-clicking a row **not** in the selection selects it and clears the rest, then
opens the menu; right-clicking a row **in** the selection preserves it. Explorer/Finder behavior. Under
`CollapseToRow` the selection always reduces to the clicked row. A right-click on a placeholder or
sentinel row opens no menu — there is nothing to act on.

Show via `Desktop.ShowContextMenu(menu, position)`.

## ScrollBars — what to port from ScrollViewer

`ScrollBars` is new and standalone. It does **not** seam into `ScrollViewer` and does not refactor it
(`01:` — `ScrollViewer` is structurally incompatible with virtualization). Port these pieces, all of which
are independent of the `Content.Left/Top` offset trick:

| Piece | Source |
|---|---|
| Scrollbar width/height derived from style images | `Containers/ScrollViewer.cs:313` (`HorizontalScrollbarHeight`), `:332` (`VerticalScrollbarWidth`) |
| Thumb rect and `_thumbMaximum*` geometry | `Containers/ScrollViewer.cs:~630-700` (inside `InternalArrange`) |
| `ThumbPosition` — scroll position to pixel mapping | `Containers/ScrollViewer.cs:104` |
| Thumb hit-test on touch down | `Containers/ScrollViewer.cs:433` (`OnTouchDown`) |
| Drag via `Desktop.TouchMoved` | `Containers/ScrollViewer.cs:732` (`DesktopTouchMoved`) |
| Wheel step | `Containers/ScrollViewer.cs:466` (`OnMouseWheel`) |
| Four-image render | `Containers/ScrollViewer.cs:492` (`InternalRender`) |
| `ScrollViewerStyle` application | `Containers/ScrollViewer.cs:534` (`ApplyStyle`) |

The only thing not portable is `ScrollMaximum`/`ScrollPosition`, which read `Content.Bounds` and
`Content.Left/Top`. `ScrollBars` takes `(Extent, Viewport, Position)` as plain values instead.

## Lifecycle

- **Teardown** runs in the `Desktop` setter when the incoming value is null: `Source.CancelAll()`,
  unsubscribe `RowsAvailable`, and unsubscribe **both** `Desktop.TouchMoved`/`TouchUp` handler pairs —
  there are two independent drag machines (scrollbar thumb and column resize), and each subscribes
  separately. Without the first, completions land in a mailbox nobody drains; without the last,
  `Desktop`'s event holds a live reference to a removed table (`01:`).
- **Subscription** happens in the same setter on a non-null value, and whenever `Source` is assigned.
- No GC or finalization concerns otherwise. Myra widgets have no finalizers; disposing data is the owner's
  job.
- **Focus on recycle — decided: drop focus.** When a pool slot holding keyboard focus is rebound to a
  different index, clear keyboard focus before binding. Rejected alternative: pinning the focused row out
  of the pool, which makes pool size variable and breaks the fixed-slot invariant. Document that an
  in-cell editor loses focus when scrolled out of view.

## Edge cases

| Case | Behavior |
|---|---|
| `Source == null` | Bind loop returns immediately; Empty overlay; no fetch |
| Zero rows, exhausted | `EmptyTemplate`; viewport hidden |
| Zero rows, not exhausted | `LoadingTemplate`; viewport hidden (gated on `rowCount`, so the pad cannot suppress it) |
| Visible-range fetch faulted | `ErrorTemplate` + `FetchFailed`; beats Loading and Empty |
| Prefetch/overscan fetch faulted | `FetchFailed` only; table keeps rendering; block retried when it enters the window |
| Fewer rows than pool slots | Surplus slots parked `Visible = false` |
| Viewport taller than all content | `ClampOffset` returns 0 by its explicit floor; no scrollbar; surplus slots parked |
| Zero-height viewport | `RequiredPoolSize` returns 0; loop does not execute; `EnsureRows` skipped by the `pool.Count > 0` guard |
| Source immediately exhausted with zero rows | `EmptyTemplate`; `bindableMax == 0`; no pad |
| Rapid repeated `Refresh()` | Each bumps the version, cancels in flight, flushes cache and mailbox. Late pages from any earlier version are dropped on version mismatch |
| Table hidden while fetching | Pages accumulate up to `MaxPendingPages`, then fetching stops. Drains on the next visible frame |
