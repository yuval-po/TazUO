# Deviations, Open Issues and Limitations

Running log kept during implementation. **Applied** entries are already in the code and the other docs
were corrected to match. **Open** entries are not yet actionable at the step that found them.

## Applied — spec was wrong

### 1. `ClampOffset` left the last row unreachable — step 1

`02-api.md` specified `OffsetOf(k)` for the largest `k` with `Extent - OffsetOf(k) >= viewportHeight`.
That is one row too conservative: 20 px rows in a 190 px viewport stop at offset 1800 when the extent is
2000, so the bottom 10 px of the last row can never be scrolled to.

Now `clamp(raw, 0, max(0, Extent - viewportHeight))` — no row knowledge, no binary search. Snapping is
`QuantizeOffset`'s job, and in `Row` mode the order is clamp first, then quantize.
Guarded by `RowVirtualizerTests.TheLastRowIsFullyReachableWhenTheViewportIsNotARowMultiple`.

### 2. `ColumnSizing.Fill()` must carry no weight — step 3

`GridLayout.Arrange` adds a `Fill` proportion's `Value` into the `Part` total it is then never paid from
(`Layouts/GridLayout.cs:481`), and `Proportion._value` defaults to `1.0f`
(`Containers/Proportion.cs:49`). One `Part(1)` beside one `Fill` therefore splits the space evenly rather
than paying `Part` first. `ColumnSizing.Fill()` sets `Value = 0` so our resolution cannot inherit that.
Guarded by `SizingTests.FillCarriesNoWeight`.

### 3. The filter node set was not actually closed — step 2

`FilterClause<T>` is public and abstract with a public abstract `Accept`, so any consumer could add an
eighth node that no `IFilterVisitor<T>` could handle — the design's compile-time guarantee held only for
nodes added inside Myra. Its constructor is now `private protected`, which makes the claim true.

### 4. The table-level `FilterStringComparison` was the wrong owner — step 4

`02-api.md` put a `FilterStringComparison` on the table and made `TextClause<T>.Comparison` nullable,
meaning "inherit it". `PredicateVisitor<T>.Compile` needs the resolved value and `EnsureRows(query)` is a
source's only channel to the table, so step 4 first carried it on `TableQuery<T>`. **Reverted** — the
setting itself was misplaced:

- **A remote source cannot honour it.** `StringComparison` has no SQL meaning; SQLite's knob is
  `COLLATE NOCASE` versus `COLLATE BINARY`, and the culture-aware members have no mapping at all. A
  table-wide value riding to a remote source would be ignored, which is silently wrong results.
- **It broke the clause's self-description.** `TableSelection.Scope` captures a `FilterClause<T>` so a
  selection outlives the UI state that produced it. A clause whose meaning depends on a table property is
  incomplete the moment it leaves the table — the same defect the design avoids everywhere else.
- **Case sensitivity is a property of the data, not of the table.** A display name and a hex identifier in
  the same table reasonably want different answers, which one table-wide switch cannot express.

Now: `TextColumn<T>.Comparison` holds the per-column default, the builders take
`StringComparison? comparison = null` and resolve it against that default **at construction**, and
`TextClause<T>.Comparison` is a concrete `StringComparison`. `TableQuery<T>.Comparison`,
`VirtualTable<T>.FilterStringComparison` and `PredicateVisitor<T>`'s comparison parameter are all gone, so
`Compile(clause)` takes the clause alone. Guarded by
`FilterClauseCompositionTests` / `PredicateVisitorTests.AClauseResolvesItsComparisonAtConstruction` and
`InMemoryRowSourceTests.AClauseCarriesItsOwnComparison`.

### 5. `VirtualTableStyle` has no home on `Stylesheet` — due at step 6

`Widget.GetStyle` throws both for a null styles dictionary (`Graphics2D/UI/Widget.cs:1426`) and for a
missing style name, so the `(Stylesheet, styleName)` constructor pair cannot work as written.
**Decided: add a dedicated `Stylesheet.VirtualTableStyles`**, mirroring `ScrollViewer` in all three places
(dictionary, `CloneStylesTo` entry, both default skins). Recorded in `02-api.md`.

### 6. `ScrollBars` was declared with one axis but two bars — step 5

`02-api.md` gave it a single `Extent`/`Viewport`/`Position` triple while also declaring
`HorizontalFrame`, `HorizontalThumb`, `HorizontalHeight` and an `Orientation` parameter on two methods.
One triple cannot drive two bars.

Split into `ScrollBars.Vertical` and `ScrollBars.Horizontal`, each a `ScrollAxis` carrying
`Extent`/`Viewport`/`Position` plus derived `Maximum` and `IsScrollable` — the nested-sub-struct shape the
house rules ask for at three-plus related options. Also added, because `Render` and the owner both need
them: `IsVerticalVisible`/`IsHorizontalVisible`, and both thumb properties return rectangles with the
position offset **already applied**, so moving the view needs no fresh `Layout`.

Two further changes while porting:

- **Thumb length is `track * Viewport / Extent`**, not `ScrollViewer`'s `track * track / Extent`
  (`Containers/ScrollViewer.cs:644`). The two agree whenever the viewport equals the track, which is
  always true for a scroll viewer and is what `ScrollBarsTests.VerticalGeometryMatchesScrollViewer` still
  pins. They diverge for a table, whose vertical viewport excludes the header, and there the original
  formula overstates the thumb.
- **`ScrollMultiplier` dropped from `ScrollBars`.** It has no part in geometry and `ScrollViewerStyle`
  does not carry it, so on this class it would be a second copy of a value the owner already has. It stays
  on `VirtualTable<T>`, where step 10 defines its unit.

### 7. `RowSizing.PerItem` needs the consumer to state its floor — steps 6-7

`IRowExtentMap.MinRowHeight` divides the pool size, and `PrefixSumExtentMap` raises any height below it so
that bound stays honest. The first implementation seeded the per-item map from
`VirtualTableStyle.DefaultRowHeight`, which silently turned every 10 px row into a 20 px one — caught by
`VirtualTableTests.PerItemSizingGivesEachRowItsOwnHeight`.

`RowSizing.PerItem(int minRowHeight = 1)` now carries the floor in `RowSizing.Value`. The default of 1 is
always safe and sizes the pool for one row per pixel — about 205 slots for a 200 px viewport — so a
consumer who knows their provider's smallest answer should say so. Wasteful beats wrong: a floor that is
too high rewrites heights, while one that is too low only over-provisions.

### 12. A text column had two equalities — step 3 revisited

`TextColumn<T>` inherited `Equal`/`NotEqual` from `TableColumn<T, string>`, which are ordinal, while
`TextEquals` honoured the column's comparison. Two spellings of one operation, with the obvious name
carrying the surprising behaviour — and a base-typed reference saw only the ordinal pair.

`Equal` and `NotEqual` are now `virtual` on the generic base, `TextColumn<T>` overrides both to produce a
`TextClause` under its own `Comparison`, and `TextEquals` is gone. Explicit-comparison overloads
`Equal(value, comparison)` and `NotEqual(value, comparison)` sit alongside. Virtual rather than shadowed
matters: `ATextColumnsEqualProducesATextNodeEvenThroughTheBaseType` pins that a
`TableColumn<Entry, string>` reference does not fall back to ordinal.

The two nodes still differ, and that is the point: `CompareClause` emits a bare `=` for a remote source to
collate as it likes, `TextClause` emits one with an explicit collation decision. In memory they coincide
whenever the comparison is `Ordinal`.

### 13. `SelectionMode` collided with Myra's own — step 8

`Myra.Graphics2D.UI.SelectionMode` already exists as `{ Single, Multiple }` for the selector widgets, and
`Virtualization` is a nested namespace, so any consumer importing both namespaces could not write the
bare name. Reuse was not an option either: the table needs `None`, which Myra's does not have.

Renamed to `TableSelectionMode`, with `SelectionState` following to `TableSelectionState` for symmetry —
both are table-wide, which is what the design's own `Table*` naming rule covers.
`ContextMenuSelectionMode` does not collide and keeps its name.

### 14. `VirtualTable<T>.KeySelector` dropped — step 8

`02-api.md` declared it as "assigned through to `InMemoryRowSource<T>.KeySelector` when `Source` is set,
if non-null; ignored by `AsyncRowSource<T>`". That is a type test against one concrete source, silently
doing nothing for every other implementation — an API that looks general and works for one case.

Identity belongs to the source, which already exposes it: `new InMemoryRowSource<Entry>(rows) { KeySelector = e => e.Id }`
is one line, and the table reads `GetKey(index)` through the interface either way. The property is simply
not implemented.

## Open — resolve at the step named

### 8. `EnsureRows` has to run *before* the bind loop — step 6 (**applied**)

`03-behaviors.md` puts the single `EnsureRows` call at the end of the arrange pass, after the loop has
already read `TryGetRow`. On a query version bump that pass therefore binds the pre-change view and only
then tells the source, leaving one stale frame by construction.

Resolution: call `EnsureRows` first, with the **previous** pass's window as the range. Offset and limit
are advisory for every source, and the window is widened by overscan and prefetch anyway, so a one-frame-old
range costs nothing — whereas a one-frame-old *view* is visible. The window still has to be computed after,
because it needs `bindableMax` and therefore `TotalCount`.

`InMemoryRowSource` happens to self-correct today, because a version bump also scrolls to top and that
re-invalidates arrange. Do not rely on it.

**Applied at step 6.** `VirtualTable<T>.InternalArrange` calls `EnsureRows` first, before sampling, the
extent update and the bind loop, with `_lastWindowOffset`/`_lastWindowLimit` from the previous pass — and
a first screenful from `RequiredPoolSize` when there is no previous pass.
`VirtualTableTests.AFilterReachesTheSourceInTheSamePass` pins it.

### 9. `TableQuery.Sorts` is held by reference — step 9 (**applied**)

The table passes its live `ObservableCollection<SortSpec<T>>`, and one query is built per layout pass, so
copying it there would be per-frame waste. `AsyncRowSource<T>` must snapshot the list before handing a
query to a background thread, or it will read the collection while the UI thread mutates it.
`InMemoryRowSource` already snapshots, on version change only.

**Applied at step 9.** `AsyncRowSource.StartNewQuery` snapshots the sort terms before any block query is
built, so nothing handed to a worker thread aliases the table's live collection.

### 10. Columns report no changes — step 11 (**applied**)

`TableColumn<T>.Header` and `.Sizing` are settable with no notification. `02-api.md` declares them that
way, and the `ObservableCollection<TableColumn<T>>` only covers add, remove and reorder.

Partly moot as built: the table re-reads every column's `Sizing` once per layout pass, which costs a loop
over a handful of columns and no allocation, so a width-mode change is picked up on the next frame.
`Header` is not read at all until the header row exists, so step 11 has to decide then - a change event on
the column, or an explicit refresh entry point.

**Applied.** `TableColumn<T>` raises an internal `Changed` from `Header`, `Sizing`, `MinWidth` and
`MaxWidth`; the table subscribes per column and invalidates arrange. It only has to *schedule* a pass,
since the table already re-reads all four every pass. Columns outlive the table that shows them, so the
subscriptions are re-hooked on every collection change rather than left to accumulate. Found when a test
assigned `Sizing` and nothing happened.

## Limitations found while building

- **`NumberColumn.Bind` allocates per rebind** — a string always, plus a box when `Format` is set, since
  `string.Format` takes `object`. Inherent to formatting. Stage 0 probe 4 measured `Label.Text` plus font
  measurement at ~99% of a scroll pass, so this is not the term that matters.
- **Sort builders cannot produce an unorderable term.** `Ascending()`/`Descending()` live on
  `TableColumn<T, TValue>`, and `ImageColumn<T>` derives from the untyped base, so
  `CreateComparer() == null` is reachable only through the explicit `SortSpec<T>` constructor or a future
  custom column. The null handling in `InMemoryRowSource` is not dead code, but it is not reachable from
  the fluent path either.
- **`UniformExtentMap.Extent` is an `int`** — `Count * RowHeight` overflows past roughly 107 million rows
  at 20 px. `IRowExtentMap` declares `int`, so the ceiling is the interface's, not this implementation's.
- **`InMemoryRowSource` references its list rather than observing it.** A consumer that adds, removes or
  reorders rows must call `Refresh()`; nothing else notices.
- **A throwing filter or accessor keeps throwing.** `InMemoryRowSource` assigns the rebuilt view only on
  success, so a broken `Predicate` surfaces on every read rather than settling into serving the previous
  view silently. Loud beats stale.

### 11. A failed block is matched to the window by its start alone — step 9

A failure page carries no length, so the table decides whether to blank itself by testing whether
`RowPage.Start` falls inside the last bound window. A block starting just above the window but spanning it
is therefore treated as a prefetch failure: reported through `FetchFailed`, but the table keeps rendering
whatever it has.

That errs the way `03-behaviors.md` wants - a block the user cannot see must not blank a healthy table -
but it is an approximation, not the stated rule. Resolving it properly needs the page to carry the range
it was asked for, which only `AsyncRowSource<T>` can supply.

### 15. Retiring a pending selection entry is approximate — step 9

A selection made over rows with no keys yet is recorded as a pending entry carrying how many of its rows
are still unresolved, and the entry retires when that reaches zero. The count is decremented per row whose
key resolves as a page lands, so a page redelivering rows already counted retires the entry early.

The only visible effect is `TableSelectionState` settling one step sooner than it should — the keys
themselves are added to a `HashSet` and so are idempotent. `AsyncRowSource<T>` dedups in-flight blocks,
which is what keeps duplicates from happening in the first place; confirm that holds when it lands.

### 16. The markup shim was unreachable — step 6

`Project.CreateLoadContext` registers only `Myra.Graphics2D.UI` and the `PropertyGrid` namespace for
element-name resolution (`Graphics2D/UI/Project.cs:310`), so `<VirtualTable />` resolved to nothing and the
shim was decorative. Added `typeof(Virtualization.VirtualTable).Namespace` to that list - the one change
this work makes to a Myra file outside the new namespace, besides `Stylesheet` and the two skins.
`VirtualTableTests.TheNonGenericShimLoadsFromMarkup` now loads the real type rather than a test stand-in.

### 17. Scroll input was never wired — found by manual testing

Steps 6-8 shipped a table that could not be scrolled by hand at all. `ScrollBars` computed correct
geometry and the table clamped offsets, but nothing handled the wheel or the thumb, so the only way to
move the view was `SetScrollOffset` from code. The headless tests all drove it that way and so never
noticed.

Pulled step 10's input forward into `VirtualTable.Scrolling.cs`: `AcceptsMouseWheel`, `OnMouseWheel`,
thumb drag through `Desktop.TouchMoved`/`TouchUp`, and track clicks paging by one viewport. Scroll input
is tested before selection input, so dragging a thumb never also picks a row. `ScrollToIndex`,
`ScrollToStart`, `ScrollToEnd` and a real horizontal offset came along with it, since they were all
blocked on the same plumbing.

**`ScrollMultiplier` is rows per wheel notch, default 3** — not the declared 10. As pixels, 10 is unusably
slow; as rows, 10 overshoots. Rows scale with the row height, which pixels cannot.

Covered by `VirtualTableScrollingTests`. Only `AThumbDragIsMeasuredFromWhereItStarted` actually
distinguishes a drag from a track click - a mutation check confirmed the other drag assertions passed with
the thumb path removed, because a track click also scrolls and also does not select.

### 18. Row brushes were style-only and hovering a selected row looked like deselecting it

Two faults in one place. The brushes lived in `VirtualTableStyle` with no way to set them per table, and
there was no hover brush for unselected rows at all - so hovering any row did nothing, while hovering a
*selected* row swapped in `SelectionHoverBackground`, which the skin had set to `button-over`. That reads
as the unselected hover colour, so a freshly clicked row looked unselected until the mouse left it.

`AlternateRowBackground`, `RowHoverBackground`, `SelectionBackground` and `SelectionHoverBackground` are
now settable on the table, seeded from the style, and each schedules a rebind on assignment - the brushes
are applied per row during binding rather than read back per paint, so a plain auto-property changed
nothing until something else happened to rebind. The skin now supplies `RowHoverBackground` and leaves
`SelectionHoverBackground` unset, which falls back to `SelectionBackground`.

### 19. The state overlay was not centred — found by manual testing

`EmptyTemplate` and friends were arranged into the whole table but kept their own default alignment, so a
`Label` sat in the top-left corner. The table now sets `Center`/`Center` on whatever a template returns; a
template wanting otherwise wraps itself in a panel. `TableTemplates.Text`, declared in `02-api.md` and
never built, now exists.

## Open — raised, not resolved

### 21. `RowCount` reported the last layout pass, not the truth — found by manual testing

`RowCount` returned the field the bind loop had last bound against, so reading it straight after assigning
`Filter` gave the pre-filter number until something triggered another layout pass. Consumer-facing API
reporting stale state.

Now live: the getter hands the source the current query - which is the only way a source learns of a filter
change - and then reads `TotalCount ?? LoadedCount`. Version-gated, so repeated reads are free. Measured
over 400k rows in Debug: **0.04 us** steady-state, **11 ms** for the first read after a filter change. That
11 ms is the rebuild the next layout pass would have done anyway, not new work, and it stops blocking once
the async rebuild below lands. The layout field is now `_boundRowCount`, named apart so the two cannot be
confused.

Two neighbours documented rather than changed, both inherent:

- **`ScrollOffset`** reads back what was last requested until layout clamps it. The clamp needs a viewport
  height only a layout pass knows.
- **`PoolSize`** is last-layout state. The pool only ever resizes during layout, so there is no live value.

### 20. Bool cells look interactive and are not

`BoolColumn` renders a `CheckButton` that swallows its own click, so the check box looks live and does
nothing. Disabling it is not the fix: `Widget.Enabled` cascades to children and would take the check glyph
with it, and it does not stop touch dispatch anyway.

The real question is whether a bool cell should be editable at all. Editing needs a write-back path, and
the recycling model rules out the per-row delegate that would normally carry one - a pooled row is rebound
to a different index every scroll tick. The shape that fits is a table-level event carrying a row index
and a column, the same way clicks are already handled. Not built; needs a decision.

## Deferred set — **applied**

Raised during manual testing, settled by discussion, now built. Notes on what the implementation
changed from the sketch.

### After step 9, riding the same mailbox machinery

| Where | What |
|---|---|
| `ITableSource<T>` | `bool IsBusy { get; }` — true while a **query-level** operation is in flight: a version change, a `Refresh()`, or an in-memory rebuild. Deliberately **not** per-block prefetch, which would flicker an overlay throughout normal scrolling. AG Grid draws the same line: overlay on datasource change and first load, not on block fetch. |
| `VirtualTable<T>` | `IsBusy => Source?.IsBusy ?? false`, so a consumer never reaches through to the source for UI-facing state |
| `InMemoryRowSource<T>` | `AsyncRebuildThreshold` (rows, default 10,000; 0 disables). Above it, the rebuild copies the item **references** to a `T[]` on the UI thread, runs filter and sort on the thread pool, and delivers through the mailbox it already implements — the continuation enqueues and does nothing else, so the view swap still happens on the UI thread during the drain. Reads serve the previous view meanwhile. The snapshot is what makes a concurrent `rows.Add(...)` safe. |
| `VirtualTable<T>` | `BusyDelay` (~150 ms) and `BusyContent`, drawn **over** stale rows rather than replacing them. Below the threshold no busy state exists at all, so a 5 ms rebuild cannot flash. |
| new `TableContent` | Readonly struct with implicit conversions from `string` and `Func<Widget>`, replacing `EmptyTemplate`/`LoadingTemplate`/`ErrorTemplate` with `EmptyContent`/`LoadingContent`/`ErrorContent`. Halves the surface versus a parallel `*Text` property per state, and makes it impossible to set both and wonder which wins. Any string the table shows must be replaceable for localization. `BusyContent` defaults to `"Loading..."`, overridden with one assignment. |

### Bugs, unscheduled

- **Shift-click unions instead of replacing.** `SetSelectedRange` only ever adds, so selecting 10–15 then
  shift-clicking 20 then shift-clicking 5 leaves 5–20 rather than 5–10. Standard behaviour is that a plain
  click sets the anchor and a base selection, and each shift-click replaces the previous shift range. Fix
  is to snapshot the selection on plain and ctrl click and restore it before applying each range.
- **A held track click does not repeat.** One page per press; browsers repeat while held.
- **Placeholder rows read as broken.** `BindPlaceholder` empties a cell, so an unloaded row is
  indistinguishable from a row of blanks. It needs to *look* provisional - a dash, dimmed text, something.

### Not started, already phased in `00-overview.md`

Keyboard navigation (P2). Right-click does nothing at all yet, including clearing the selection; the
context menu is step 11.

## Step 9 notes

### 22. `LoadedCount` means "rows known to exist", not "rows cached"

`ITableSource<T>` originally documented it as "rows currently held in memory". For a block cache that is
wrong in a way the table cannot survive: `rowCount = TotalCount ?? LoadedCount` drives the extent, so a
figure that shrank when a payload was evicted would make the scrollbar jump mid-scroll.

`AsyncRowSource` reports the highest index any page has reached, reset only by a query change. The
interface doc now says so. Guarded by `EvictionDoesNotShrinkTheKnownRowCount`.

### 23. Blocks carry a presence mask

`RowPage.Start` is authoritative and may differ from the requested offset, so a page can arrive relocated,
short, or straddling two blocks. Rather than assume a block is exactly `PageSize` contiguous rows, each
block carries a `bool[]` presence mask and rows are filed by index. Costs one byte per row and removes the
whole class of misalignment bug. `ARelocatedPageIsFiledWhereItSaysItStarts` and
`APageSpanningTwoBlocksLandsInBoth` cover it.

### 24. Two ways to stop tracking a block

A block whose page arrived is *retired* - the token is disposed but never signalled, since the work
finished and cancelling it would fire the consumer's cancellation callbacks after a success. A block that
left the prefetch window or belongs to a superseded query is *cancelled*. Separate paths on purpose;
`ADeliveredFetchIsRetiredWithoutBeingCancelled` pins it.

### 25. `PageSize` flushes the cache when it changes

Block keys derive from it, so every cached block is mis-keyed afterwards. Stale blocks could only ever
miss - the slot bounds check prevents wrong data - but keeping dead entries is sloppy, so the setter drops
them.

### 26. Debounce dispatches from the drain, not the timer

The timer callback runs on a pool thread and dispatching touches UI-thread state, so the callback only
sets a volatile flag and raises `RowsAvailable`; `TryDequeuePage` does the dispatch. A `CancelAll` racing
that callback can leave one spurious dispatch queued - its page is then dropped on version mismatch or
simply never drained. Not worth a generation counter for that consequence.

### 27. `TableContent` needs a constructor, not only implicit conversion

A bare lambda will not convert through a user-defined operator, so `EmptyContent = () => new Spinner()`
does not compile. Text converts implicitly - the common case, and the one localization needs - but a
widget takes `new TableContent(() => ...)`.

### 28. In-memory async rebuild: what it actually does

As sketched, with three details worth recording:

- **A generation counter, not the query version.** `Predicate` and `Refresh` trigger rebuilds without a
  version change, so results are tagged with a monotonic generation and anything stale is dropped at the
  drain. `CancelAll` just bumps the generation: the work is a CPU loop with nothing to interrupt, so it
  runs to completion and its result is discarded on arrival.
- **`IsExhausted` is now `!IsBusy`.** It used to be unconditionally true. During the first async rebuild
  the view is empty, and an exhausted-and-empty source means the table shows *Empty* - "no rows" flashing
  before the data appears. Reporting not-exhausted while busy makes it show *Loading* instead.
- **The rebuild captures everything it reads** into a request struct on the UI thread: the item
  references, the predicate, the filter and the sorts. All four are settable or consumer-owned, and a
  worker reading any of them live would tear.

Tests that construct a 400k-row table and assert immediately now have to pin `AsyncRebuildThreshold` to 0,
since the default of 10,000 sends that rebuild to the pool. `VirtualTableTests.ForceSynchronousRebuild`
does it.

### 29. The busy overlay's grace period is driven by arrange, not a timer

While inside `BusyDelay` the table re-invalidates its own arrange each pass, so the delay elapses without a
timer and without a per-frame cost once settled. The overlay widget is built on first use and then only
toggled, so a busy spell costs no `Children` mutation.

Table-side busy tests drive `IsBusy` through a fake source rather than racing a real rebuild. An
unfiltered, unsorted rebuild is just an array copy and finishes before the assertion - the three tests
written that way all failed, correctly.

### 30. Placeholder rows show an en dash

`BindPlaceholder` emptied the cell, which read as a broken row rather than a pending one.
`TableColumn<T>.PlaceholderText` is now an en dash, used by the text and number columns.

### 31. Track-click repeat is driven from render

A held mouse button produces no further input events, so the repeat is advanced from `InternalRender` -
the only per-frame hook that ignores layout staleness, and the same one the mailbox drain uses. A release
outside the table never reaches `TouchUp`, so the button is re-read each frame rather than trusted.
`PageRepeatDelay` (400 ms) and `PageRepeatInterval` (60 ms) are both settable.

### 32. Shift-click replaces its range

A plain or ctrl click now snapshots the selection as a base; each shift-click restores that base before
applying the new range. Selecting 2-5, shift-clicking 7, then shift-clicking 0 gives 0-2, where it used to
give 0-7 - every range the run had passed through, unioned.

## Steps 10-11 notes

### 33. Sticky engagement is evaluated every layout pass

First cut only re-evaluated it when the offset changed, so assigning `StickEdges` while already parked at
an edge never took hold - and `ScrollToStart` on a view already at zero early-returns without touching it.
`ClampScroll` now calls `UpdateSticking` unconditionally, and the `StickEdges` setter invalidates arrange
so an assignment schedules the pass that notices it. Per spec, that also means a manual `IsSticking` is
overwritten by the next pass; the design says the automatic rules still apply afterwards.

### 34. The header is its own type, and so is its host

Reusing `VirtualTableRow` for the header gets the column slicing for free, but it made the header
indistinguishable from a data row to anything walking the widget tree - and `RowIndex == -1` is no
discriminator, since a parked pool row reports that too. Same for the clipping host, which wanted
identical behaviour to the row viewport but a different identity.

`VirtualTableHeaderRow : VirtualTableRow` and `VirtualTableHeaderHost : VirtualTableViewport` are both
empty subclasses existing only to be told apart. Caught by two tests that compared the wrong widget.

### 35. Header click-to-sort is an addition, not a requirement

Nothing in the design asks for it - `00-overview.md` lists only "header outside the clip region" and the
P2 list covers reorder, not sorting. A header you cannot click to sort is half a header, so
`SortOnHeaderClick` (default true) cycles ascending, descending, off, and replaces the whole sort rather
than appending, since a header click is a single-column gesture. Columns whose `CreateComparer` returns
null consume the click and do nothing.

### 36. Every row-focused test fixture now turns the header off

`ShowHeader` defaults to true, which shrinks the viewport, so sixteen tests written before the header broke
on row counts, click coordinates and clamp limits. They set `ShowHeader = false`; chrome has its own
fixture. Worth knowing before adding a test: a table built with defaults has a header taking height off the
rows.

## Step 12 notes

### 37. Rows never re-sliced when a column width changed

The bug a resize exposed, and the one that would have bitten any consumer assigning `Sizing` at runtime.
Rows slice the shared width array inside their own `InternalArrange`, and `Widget.Arrange` early-outs when
the widget's own rectangle has not moved. Widening a column while the row keeps the same bounds - which is
exactly what dragging a boundary does, since row width is `max(totalColumnWidth, viewportWidth)` and the
viewport usually wins - meant the cells kept their old slices forever.

`ResolveColumnWidths` now compares against the previous pass and reports a change; the header row and every
pooled row get an explicit `InvalidateArrange` when it does. A mutation check confirms the three resize
tests fail without it.

### 38. One `Desktop` handler pair, not two

`03-behaviors.md` calls for unsubscribing "both `Desktop.TouchMoved`/`TouchUp` handler pairs", assuming the
scrollbar drag and the column resize each subscribe their own. One pair serving both is strictly better:
half the subscriptions, and only one unsubscribe to miss. A missed one leaks the whole table through
`Desktop`'s event.

### 39. Resize settles a column on an exact width

Dragging a boundary converts that column's `Sizing` to `Pixels`, whatever it was. A `Fill` or `Part` share
cannot survive being given an exact width, and leaving it a share would mean the next layout pass undid the
drag. `MinColumnWidth` (16) is the floor - any narrower and the boundary becomes impossible to grab again.

`ResizeHandlePx` (4) is the grab zone, and it takes precedence over the header click, so a click within
four pixels of a boundary resizes rather than sorts. Standard, but it caught a test clicking too near a
cell's left edge.

## Manual round 2 — fixed

### 40. A sort scrolled to the bottom

A query version bump resets the offset to zero, but the drain that followed still ran anchoring: it
captured the row that had been on top, found it at its new sorted position, and scrolled there. On a
descending sort that is the far end.

`BumpQueryVersion` now sets a one-shot flag that suppresses anchoring and sticking for the next drain.
Guarded by `ASortDoesNotAnchorTheOldTopRowToItsNewPosition`.

### 41. Anchoring snapped to the row's top edge

With pixel scrolling the top row is usually partly hidden, and pinning its top edge shifted the view by
however much was hidden - which read as "prepend scrolls me up one row". The offset within the anchor row
is now preserved too, so a prepend is exactly offset-neutral.
`AnchoringKeepsThePositionWithinThePartiallyScrolledRow` pins it.

### 42. The vertical track spanned the header

`ScrollBars.Layout` got the table's whole rectangle while `Vertical.Viewport` was the row area, so the
track was taller than what it scrolls. The thumb mapped to the wrong place and a drag straying over the
header snapped back. The track now starts at the top of the rows.

### 43. Cells could draw over their neighbours

Only the viewport clipped, so a cell measuring wider than its slice spilled into the next column - visible
once several columns were dragged down to the minimum. Every built-in cell now sets `ClipToBounds`.

### 44. The header had no sort indicator

Not in the design at all. `AscendingMarker` and `DescendingMarker` (default the small triangles) are
appended to the sorted column's caption, rewritten per layout pass - cheap, since an unchanged
`Label.Text` assignment does nothing. `HeaderBackground` was added at the same time, as a table property
and a style field with a default in both skins, because the header otherwise read as data.

### 45. Columns can carry their own width bounds

`TableColumn<T>.MinWidth` and `.MaxWidth`, both optional and in pixels. Applied in `ColumnWidths.Resolve`
so every mode is clamped rather than only a dragged one, and a column with no minimum of its own inherits
the table's. A relative bound is not offered: a share is already derived from the leftover space, so there
is no fixed point for it to be relative to.

## Deferred, agreed — second batch

- **Resize cursor art.** `SizeWE` is clear but does not fit the UO theme. Needs custom cursor art, or a
  different stock cursor.
- **Grid lines.** No brushes for row, column or header borders. A proper table wants them, and the resize
  boundary has nothing to grab visually.
- **Column reorder.** P2 in the plan; header drag affordance and drop indicator.
- **Context menu placement and margins.** The popup opens under the cursor with no offset. A margin
  matters more than placement control.
- **In-memory append/refresh asymmetry.** With a synchronous rebuild, `source.Refresh()` never goes
  through the drain, so neither sticking nor anchoring runs; past `AsyncRebuildThreshold` they do. Same
  consumer action, different behaviour depending on a performance threshold. Arguably `Refresh` should
  always deliver through the mailbox.
- **Keyboard navigation.** P2, untouched.

## Manual round 3 — fixed

### 46. Header cells were the one kind left unclipped

Data cells got `ClipToBounds` in round 2; the header's did not, so narrow columns drew their captions over
each other - the "NaLeFlag" in the screenshot. Both ellipsis and clipping now, like every other cell.

### 47. The thumb snapped to the far end on a long drag

`ThumbDeltaToScrollDelta` was pure `int`: a few hundred pixels of drag times a 7.2-million-pixel extent
overflows, and the wrap flips the sign. Widened to `long`, which is what `ThumbOffset` already did.
`DragConversionSurvivesAVeryLargeExtent` pins both directions.

### 48. The table shrank by its own scrollbar on every measure

`InternalMeasure` reported the previous pass's resolved column total, which had itself been derived from
the offered width less the vertical gutter - so a parent that sizes to content lost the gutter's width
each time it re-measured. That is the window narrowing by 20px on a prepend.

`NaturalWidth` now computes from the sizing modes alone: fixed columns plus the gutter, or zero when any
column takes a share, since a share wants whatever it is offered.

### 49. Sort markers were display-sized

U+25B2/25BC add 17px next to a caption. The small-triangle pair U+25B4/25BE adds 5px and is the glyph grid
chrome normally uses; both render in Myra's default font, measured rather than assumed. Still plain
strings on the table, so a consumer can replace them.

### 51. Natural width must be finite *and* independent of the offer

Round 3 fixed the ratchet by not reporting the previous pass's resolved total, but returned 0 when any
column filled - and `Cap(0, available)` means "take everything offered", which for a parent measuring
unconstrained is the screen. The window went from losing 20px per prepend to spanning the monitor.

A share now contributes only its floor (`MinWidth` or the table's minimum) to the natural width.
Expanding is what arrange is for; measure only has to answer something finite that does not depend on
what it was just handed.

### 52. Anchor suppression is held against a version, not a drain

A one-shot flag can be consumed by any drain that happens to run first, including one carrying nothing
relevant. It is now held against the query version that raised it and cleared only when a drain actually
applies a page of that version - so a sort cannot be anchored by a stale arrival in between.

Side effect worth knowing: the first drain after a `Source` assignment no longer anchors or sticks, which
is correct - there is nothing to anchor *to* across a source change - but it means a test doing its first
append on that drain needs a settling drain first.

## Resolved without a reproduction

### 50. A sort over 400k scrolled to the bottom

Reported after the round-2 suppression fix, and I cannot reproduce it headlessly: 400k rows, `RowSizing.Auto`,
header on, three columns, the test bed's exact `Sort.Clear()` then `Sort.Add()` sequence, from offset 0 and
from mid-scroll, synchronous and asynchronous rebuild. The offset stays 0 every time, and the suppression
flag is consumed by the one drain that follows the version bump.

Re-attempted in round 4 against the test bed's exact sequence - fresh table, assign a 400k source, read
`RowCount` as the status line does, `Sort.Clear()` then `Sort.Add()`, pumping frames throughout. Offset
stays 0.

**Fixed by #52**, confirmed in the client: the offset now stays 0 throughout and the rows match the sort.
The one-shot suppression flag was being consumed by a drain other than the one carrying the sorted rows,
so the sort's own drain found anchoring enabled and re-pinned the old top row at its new position - the
far end of a descending sort. Holding the suppression against the query version closed it.

Never reproduced headlessly, including against the test bed's exact call sequence. The intervening drain
only occurs under the client's real frame timing.

## Manual round 5

### 53. The sort glyph had no glyph

U+25B4/U+25BE measure five pixels wide and draw **nothing** - Myra's default font has no entry for them.
Round 4 picked them on the strength of that measured width, which is no evidence at all.

Settled by rendering each candidate to a target and counting lit pixels, against a capital X at 54:

| glyph | ink |
|---|---|
| U+25B2 / U+25BC solid triangle | 105 |
| U+25B3 / U+25BD hollow triangle | 71 |
| **U+2191 / U+2193 arrow** | **46** |
| U+02C4 / U+02C5 modifier chevron | 23 / 21 |
| U+25B4 / U+25BE small triangle | **0** |

Arrows: 56% less ink than the solid triangles, which is what "too large" meant, and idiomatic for sort
direction. Still plain strings, so a consumer can replace them.

### 54. `RowsAppended` fired for a prepend

Detection was purely count-based, and a prepend grows the count just as an append does. The tell is the
top row having moved down, which the drain already resolves for anchoring - so the anchor key is now
captured even when anchoring is suppressed, and used to tell the two apart.
`PrependingDoesNotRaiseRowsAppended` pins it.

### 55. The test bed's status label was sizing the window

Not a table bug. `MyraLabel` wraps by default, so the status label's desired width moved with its text,
and the window sizes to its content - a prepend replaced the long status with a short "appended N" and the
window narrowed to match. The label no longer wraps, and event text is appended to the one status line
rather than replacing it.

## Manual round 6

### 56. The sort marker is its own widget, travelling with the caption

Appending the marker to the caption makes it the first thing an ellipsis eats, so a column too narrow for
its own title silently lost the only indication of which way it was sorted - visible on a 50px column.

A header cell is a clipping `Panel` holding a `HorizontalStackPanel` of caption and marker. The caption
ellipsizes, the marker does not, and the caption's `MaxWidth` is capped each layout pass at what the
marker leaves - capping rather than padding, so the two stay adjacent instead of the marker pinning to the
column's far edge with a gap between.

The stack takes the column's `HeaderAlignment`, so the pair moves as a unit. `ANarrowColumnKeepsItsSortMarker`,
`TheMarkerSitsNextToTheCaptionNotAtTheColumnEdge` and `AColumnChoosesHowItsHeaderIsAligned` cover it.

The marker being a separate `Label` also makes its font settable, which is the only way to get an
intermediate glyph size out of a font that has no intermediate glyph.

### 57. What the default font actually has

Measured by ink, against a capital X at 54. Only three pairs have **both** directions:

| pair | ink |
|---|---|
| U+25B2 / U+25BC solid triangle | 105 |
| U+2191 / U+2193 arrow | 46 |
| U+02C4 / U+02C5 modifier chevron | 23 / 21 |

Everything else tried draws nothing for at least one direction: the small triangles U+25B4/U+25BE and
U+25B5/U+25BF, the dashed arrows U+21E1/U+21E3, the header triangles U+2B9D/U+2B9F, the syllabics, and
U+2304 (its partner U+2303 renders, which makes it a trap). There is no pair between 46 and 23, so a
request for "slightly smaller than the arrow" cannot be met by swapping the glyph.

### 58. The test bed's window sized to a toggling caption

Not a table bug. Append and prepend force the in-memory source async, which flipped the state button from
`off` to `on` - one character narrower - and the window sizes to its content. `Reset` rebuilt the source
with the default threshold, flipping it back, which is why the width returned. State captions are now
fixed-width `[x]` / `[ ]`.

## Manual round 7

### 59. Header alignment is a column's own choice

`TableColumn<T>.HeaderAlignment`, defaulting to `Left`. The caption and its sort marker move together
under it, since pinning the marker to the column edge left a gap that read as a separate element rather
than an annotation on the title.

The marker strings lost their leading space in favour of a margin on the marker widget, so the gap is a
layout constant rather than part of a string a consumer might replace.

### 60. Overlays had no background of their own

Not in the spec - `VirtualTableStyle` listed brushes for selection and row banding but nothing for the
state messages, so a loading message was bare text over whatever was behind it with no way to say
otherwise.

`OverlayBackground` fills the table behind an empty, loading or error message; `BusyBackground` is a scrim
over the stale rows a busy spell leaves visible. Both default to null, so nothing changes for anyone who
does not set them. Each overlay is now hosted in a panel that fills the table, with the message centred
inside - the message itself could only ever have painted its own text box.

`VirtualTableStyle` in `02-api.md` was also missing `RowHoverBackground` and `HeaderBackground`, both
added earlier; the declaration now lists all of them.

## Step 13 notes

### 61. `LIKE COLLATE BINARY` is not case-sensitive

SQLite's `LIKE` ignores collation outright and always folds ASCII case, so the obvious translation of a
case-sensitive `Contains` matched case-insensitively and nothing in the SQL text said so. `GLOB` is the
case-sensitive matcher. Verified against a real connection, not from memory:

```
LIKE '%boat%'                 -> Boat, boat, BOAT
LIKE COLLATE BINARY '%boat%'  -> Boat, boat, BOAT     <- silently wrong
GLOB '*boat*'                 -> boat
= COLLATE BINARY 'boat'       -> boat                 <- equality does honour it
```

So `Ordinal` matching emits `GLOB`, `OrdinalIgnoreCase` emits plain `LIKE`, and only equality takes a
`COLLATE`. GLOB has no `ESCAPE` clause, so a literal `*`, `?` or `[` is spelled as a one-character class.

**The lesson is in the tests, not the fix.** Asserting generated SQL only proves the translator is
self-consistent. `SqliteFilterVisitorExecutionTests` runs every clause against an in-memory database and
checks which rows come back, which is the only thing that could have caught an operator that does not mean
what it reads like.

### 62. Null semantics follow the in-memory visitor, not SQL

A clause must mean the same thing wherever it runs, and three-valued logic disagrees: `col <> 'x'` drops
rows where `col` is NULL, while `!Equals` keeps them. Both negation forms are wrapped in
`COALESCE(..., 1)` so an unknown stays true. Covered end to end, not just in the SQL text.

This closes the open question raised with deviation #4: the visitor picks matching the table over matching
SQL convention.

### 63. A column with no `RemoteKey` is refused, not skipped

Dropping an untranslatable clause would return rows the user filtered out. `SqliteFilterVisitor` throws
`NotSupportedException` naming the column. Culture-aware `StringComparison` is refused the same way -
SQLite offers byte-wise comparison and ASCII case folding and nothing else, and guessing a mapping would
make the same clause behave differently in different places.

### 64. The sort indicator stays a glyph, with a widget hook beside it

`AscendingMarker` / `DescendingMarker` stay as the default and keep U+2191 / U+2193, which Myra's own font
carries. The constraint is that the default may only use glyphs Myra natively supports - a host that picks
its own font is a host concern, not a reason to change what the component ships with.

`SortMarkerFactory` - `Func<SortSpec<T>, int, Widget>?` - lets a host replace it. The `int` is the column's
rank in `Sort`, so a multi-column sort can show which key ranks where; the factory runs when a column's
sort state moves, never per pass, and the table owns the gap to the caption. `SortMarkerWidget` is the
built-in alternative it can return: a filled triangle drawn as one-pixel rows, font-independent, for a host
whose font carries no arrow. Shared instances are not an option - `Sort` is a list, so several columns can
carry a marker at once, and a Myra widget has one parent.

Marker spacing went 3px to 5px.

**What the round did leave behind is the test.** `TheDefaultSortMarkerIsVisibleInMyrasOwnFont` reads pixels
back from a render target and counts ink inside the marker's own rect, with an unsorted column as the
negative control; `TheTwoDirectionsDrawDifferently` compares per-scanline profiles. A glyph the font does
not carry still measures a few pixels of advance: it lays out, clips and aligns correctly while drawing
nothing, so every structural assertion passes with no indicator on screen. Only a readback separates
"present in the layout" from "visible", and that is what pins the default to glyphs Myra ships.

Measured, for the record: of TazUO's shipped fonts, Roboto-Regular has neither the arrows nor
U+25B2/U+25BC, and Noto Sans Symbols 2 carries only the triangles. That is what the factory is for.

### 65. Desired width must not move with the row set

`GrowingTheRowSetDoesNotMoveTheDesiredWidth` pins it. A host that sizes to its content re-measures on every
change, so width that drifts with rows resizes the window whenever rows land. `NaturalWidth` already only
reads column sizings; the test keeps it that way.

### 66. Marker space is reserved whether or not the column is sorted

The caption's cap used to be `columnWidth - marker` only while the column was sorted, and `columnWidth`
otherwise - so a header sitting just inside its column ellipsized the moment it was first sorted, and
un-ellipsized when the sort cleared. `MarkerReserve` now holds the width back in both states: a header that
fits does so always, and one that does not says so immediately instead of on first click.

A caption losing a few pixels loses most of its text, because the ellipsis glyph has to fit inside the
remainder too - which is why a 4-character title renders as `F ...` rather than `Fla...`. That is Myra's
behaviour, not something the reservation can recover; the reservation only decides whether it happens at
all, and now it decides that once.

The reserve is the wider of the two markers plus `MarkerSpacingPx`, measured on a free label and cached;
the cache drops when either marker string changes or a restyle brings a new header font. A widget from
`SortMarkerFactory` cannot be measured for an unsorted column - there is no `SortSpec` to build it from -
so that path reserves nothing until the column is sorted.

### 67. The journal needed a row identity the journal did not have

`JournalManager.Entries` is a `Deque<JournalEntry>` capped at `MAX_JOURNAL_HISTORY_COUNT`, and at the cap
`Add` refills the oldest entry rather than allocating. An entry reference therefore names a slot, not a
message, so reference identity cannot key a row: selection and `TryScrollToKey` would follow the slot.
`JournalEntry.Sequence` (monotonic, from 1) was added for this and is what `KeySelector` reads.

The deque is also not thread safe - `Add` already carries a comment about readers tearing its state - and
nothing promises `Add` runs on the UI thread. A layout pass enumerating it directly could read a torn
state, so `JournalWindow` mirrors it into its own list inside `Update`, and the rebuild only walks the
mirror. The journal-added event does nothing but set a flag.

### 68. A synchronous rebuild defeats StickEdges

`InMemoryRowSource` publishes a synchronous rebuild without going through the mailbox, and sticking and
anchor preservation both run on the drain - so under the default `AsyncRebuildThreshold` of 10,000 a
thousand-row journal would never follow new messages. `JournalWindow` sets the threshold to 1 to force
every rebuild through the drain.

Fixed in #95; `JournalWindow` no longer sets the threshold.

### 69. The selection column is the table's, not the collection's

`ShowSelectionColumn` builds a `SelectionColumn<T>` the table holds in a field. It is deliberately **not**
in `Columns`: that collection stays exactly what the consumer put in it, so turning the column on shifts no
index a consumer holds. Every internal index is an index into the *effective* set - the selection column,
then `Columns` - read through `EffectiveColumnCount` / `EffectiveColumn(int)`.

The alternative was inserting it into `Columns`, which is what AG Grid and MUI both do and which would have
cost no new code. It was rejected because `Columns[0]` would stop being the consumer's first column while
the flag was on - the trap that had already caught the test bed's own `Reset`.

The price is that the column is pinned leading and cannot be reordered. A per-column `Movable` flag would
let it move into `Columns` later without touching the accessor's callers.

The sweep behind this was 44 call sites across six partials, where a missed one is an off-by-one visible
only with the column shown. `SortingStillTargetsTheClickedColumn` and `ResizingStillTargetsTheDraggedColumn`
guard it - both fail when the accessor drops its offset.

### 69a. Tri-state always, and no degraded mode

A consumer wanting two states builds its own box outside the table: `State`, `SelectAll()`,
`ClearSelection()` and the count are public. Configuring the table down to two states would have meant
`SelectAll()` materialising keys instead of inverting, which cannot name rows the source has not loaded.

Rendering uses `TableCheckBox`, which draws the stylesheet's own check art rather than being a
`CheckButton` - that widget swaps between exactly two images and has no third state. `Some` is the checked
image at `PartialOpacity`, so a skin needs no new art and no existing Myra file is touched.

Unknown-count labelling is the box's tooltip. An inverted selection over a source that cannot say how many
rows match has no number, and reporting one would mean guessing, so the tooltip says so in words.

A click inside the column is arbitrated before the header and row handlers: a row's box toggles that row
alone, the way ctrl-click does, where the ordinary row click would have cleared everything else. The header
box hides under `Single` and `None` - there is no "all" to offer - while the row boxes stay under `Single`,
so a row still shows whether it is the selected one.

### 70. TableSelectionMode did not repaint

It was an auto-property, so assigning it changed nothing on screen. Harmless while nothing rendered per
mode; the selection marks and the select-all box both do, so it now invalidates arrange. The selection
itself is left alone - a mode change is not a command to drop what is selected.

### 71. Header sort moved from press to release

A press on a header cannot be classified until the button comes up: travel past `ReorderThresholdPx` makes
it a drag, and anything less leaves it a click. `HandleHeaderTouch` now only reports that the header owns
the press; `EndColumnReorder` either moves the column or calls `SortByHeaderColumn`.

This changes an existing behaviour - the sort used to fire on touch-down - and three chrome tests failed
because they simulated a press without a release. They now release, which is the faithful gesture; the
shared `Click` helper does press-then-release and says why.

### 72. Reorder is an insertion model, not a swap

The spec asks for a "drop indicator", which is an insertion line, so a drop is aimed at a **boundary**
rather than at the column under the cursor. Each column's midpoint decides which side of it the drop lands
on, and `MoveColumn` converts the boundary to a destination index: a drop to the right of where the column
came from names a slot one past where it lands, because the boundary is measured with the column still in
place.

AG Grid uses the other model - the dragged column takes the hovered column's index and the rest shuffle
live. That reads better for a grid that animates, and worse for one that draws a static line.

A drop in front of the selection column is clamped to the slot after it, and the selection column itself
cannot be dragged: it is not in `Columns`, so there is no element to move.

### 73a. Turning reorder off took the header sort with it

`ArmColumnReorder` bailed before recording the column when `ReorderableColumns` was false, and the sort
runs off exactly that record - so with reorder off, a header click did nothing. The press now records which
header it landed on regardless; `CanDragArmedColumn` is what gates picking the column up. A header that
cannot be dragged can still be sorted.

`TurningReorderOffLeavesTheHeaderSortWorking` pins it, and fails when arming bails again.

### 73b. One threshold: marked and will-not-sort are the same condition

A press takes hold of a column once it has travelled past `ReorderThresholdPx` **or** been held past
`ReorderGrabDelay` (200ms). While held, `DraggedColumnBrush` marks the column and the release does not sort.
Releasing a held column that was aimed nowhere does nothing at all - deliberately, since it is neither a
move nor a click.

The first attempt had two thresholds: 100ms to show the mark, 5px to suppress the sort. That made the mark
a lie - the column was shown as grabbed while the release was still going to sort it. Collapsing them is
what makes "marked" mean "will not sort". 200ms is the compromise: a deliberate click runs 80-150ms, so
anything shorter would stop slow clicks from sorting, and anything longer delays the feedback.

A column that cannot move is never marked, so the mark means "this will move", not "you pressed here".

Two mutations survived this and both turned out to be redundant code rather than untested behaviour: the
hold could never promote a target the distance threshold had not already promoted - the distance is measured
from where the press landed - and `MoveColumn` already refuses the -1 an unaimed grab leaves behind. Both
removed.

### 73. Reorder shares the one drag handler pair

`UpdateColumnReorder` and `EndColumnReorder` hang off the same `Desktop.TouchMoved`/`TouchUp` pair as the
scrollbar thumb and the column resize, per the lifecycle rule - a third subscription would be a third
chance to miss an unsubscribe. The cursor is arbitrated the same way: the resize handle wins, because it is
the narrow strip inside the header cell a drag would otherwise start from.

### 74. Grid lines are painted by the table, not bordered on the row

`TableGridLines` carries a brush and a width for row, column and header rules; every brush is null by
default, so a table draws none unless asked. Exposed as `VirtualTable.GridLines` and on the style.

A border on the row widget would have been the obvious route and is wrong: a row is a pool slot, its
neighbours change on every scroll tick, and a border would travel with the slot rather than staying between
two rows. The table draws them over its own content instead, taking row edges from the pool's arranged
bounds so a partial row at either edge is bounded by the geometry it was actually drawn with.

Row rules are dropped rather than clipped when they fall outside the viewport - the header sits above it
and the scrollbars below. Column rules run the full height, header included, and skip the table's own
trailing edge.

Every assertion is a pixel readback: a brush that is configured but never reaches the renderer is exactly
the failure these exist to catch.

### 75. Translucent brushes must be scaled, not alpha'd

The renderer blends premultiplied, and `Color(r, g, b, a)` does not premultiply - so
`new Color(120, 190, 255, 45)` arrives at nearly full intensity rather than at 18%, which is why the first
drag highlight was blinding. `new Color(120, 190, 255) * 0.14f` scales all four channels, which is what
premultiplied alpha wants.

Worth knowing beyond this widget: the earlier overlay brushes looked correct only because they were black,
where premultiplication changes nothing.

### 76. The keyboard cursor is not the selection

`FocusedRowIndex` is a row cursor the arrows move; the selection follows it only when no modifier says
otherwise. Plain arrow replaces the selection, shift extends from the anchor, **ctrl moves the cursor and
leaves the selection alone** - which is the whole reason the two are separate state. Space toggles the
cursor's row under `TableSelectionMode.Multi`.

`FocusedRowBorder` outlines it, rather than a background brush: a row can be both the cursor and selected,
and one `Background` cannot say both.

`KeyboardNavigation` (default on) gates the lot and drives `AcceptsKeyboardFocus` with it, so a host that
wants an in-cell editor to keep focus can turn the table's own keyboard handling off.

### 77. ScrollIntoView, distinct from ScrollToIndex

`ScrollToIndex` parks the row at the top, which is what a jump wants and the wrong thing for a cursor -
walking down with the arrow keys would re-align the view on every press. `ScrollIntoView` moves the least
distance that brings a row fully into view, and nothing at all when it is already there.

Paging reads its step off the extent map rather than dividing the viewport by a row height, so a table of
uneven rows pages by what is actually on screen.

### 78. Type-ahead is off until a host asks for it

`TypeAheadAccessor` is null by default and null means no type-ahead - there is no fallback to the first
text column. A table that answers typing swallows every letter while it holds focus, so a host with its own
keyboard shortcuts loses them for as long as the table is focused. That is a thing to opt into, not to
inherit; naming the accessor is the opt-in, and the text need not be anything a column displays.

Searches resident rows only. A row the source has not delivered has no text to compare, and fetching a
whole table to answer a keystroke is the one thing a virtualized table must not do.

Repeating a letter walks the rows beginning with it rather than searching for the letter doubled - what
every file manager does, and what nobody means by typing "rr".

Two of the first three failures here were mine, and both are worth recording: a plain arrow called
`Select`, which **adds** to the selection, where the click path uses `SelectOnly`, which replaces; and the
repeat-letter rule was missing entirely.

### 79. The keyboard cursor had no way to learn where the mouse had been

`HandleSelectionTouch` never set `_focusedRow`, so the cursor stayed at -1 however much the table was
clicked, and the first arrow press moved to row 0 rather than from the clicked row - in either direction,
from any row. Clicks now place the cursor, which is what makes the keyboard carry on from the mouse.

`BumpQueryVersion` resets it alongside the selection: every recorded index refers to the old ordering, so
the same reasoning that drops the selection rule drops the cursor. That is also what stops the focus
outline surviving a reload.

Space needed a rule of its own. Myra maps it to `' '` and raises `OnKeyDown` and `OnChar` for the same
keystroke, so the row toggle and a type-ahead for `" "` both fired. A prefix cannot usefully begin with a
space, so a space that would *start* a search is left to the toggle while one *inside* a search still
belongs to it - "row 7" keeps working.

The first test written for that passed against the bug: the damage a swallowed space does is to the search
buffer, not to the cursor, and the symptom only appears on the next letter typed.

### 80. No propagation control on the component

Myra already has `MyraEventArgs.StopPropagation`, an `EventCapturing`/`EventBubbling` strategy, and
`KeyDown`/`KeyUp`/`CharInput` event types - but keyboard dispatch goes straight to the focused widget, so
there is no chain to stop, and `Widget.OnKeyDown`/`OnChar` take raw values with no args.

The real gap is Myra to host, not widget to widget, and it is not the table's to close. A host embedding
Myra beside its own input pump has two systems polling the same keyboard: Myra reads the hardware during
`Desktop.Render`, after the host's event pump has already dispatched. A per-event "handled" signal would
arrive a frame late even if one existed, so closing it means rewiring where Myra gets keys at all -
`MyraEnvironment.DownKeysGetter` is the single chokepoint.

A `ConsumedInputs` declaration was considered and rejected: everything a widget wants is a `KeyDown`, so it
could not separate a table from a text box, and a taxonomy fine enough to be useful is a Myra-wide design
rather than something one widget should settle. `KeyboardNavigation` already gives a host one switch, and
that is the whole of the component's obligation.

### 81. Styling is three objects, not fifteen properties

`RowStyle`, `ColumnStyle` and `HeaderStyle` on the table, mirrored on `VirtualTableStyle`. Two shared value
types: `LineStyle(IBrush, int)` for dividers, which have one direction and no sides, and
`BorderStyle(IBrush, Thickness)` for outlines, which have four. Conflating them would have made "top and
right only" unsayable.

No base class between the three. `Background` appears in all three and `Padding` in two, but a base would
carry two properties, exist only to save text, and nothing ever treats them uniformly - each has its own
`CopyFrom` and no loop walks them.

They raise `Changed`, which is what `SetRowBrush` used to do: brushes are pushed onto rows at bind time, so
a style assigned later needs a pass to reach them.

### 82. Alignment resolves column, then table, then column default

`column.HorizontalAlignment ?? ColumnStyle.HorizontalAlignment ?? column.DefaultHorizontalAlignment`, and
the same for vertical. Nulls at every level mean a `NumberColumn` keeps right-aligning without the table
knowing anything about numbers - the default moved out of `CreateCell` and onto a virtual
`DefaultHorizontalAlignment`, so the header can follow the cells without building one.

`HeaderAlignment` is nullable and defaults to `Left`: a caption reads left whatever its column does, and
**null is the opt-in to following the cells**. MUI has it the other way round - an unset header tracks its
column - but a caption that moves because someone right-aligned a number column is rarely what is wanted.
`SelectionColumn` sets null in its constructor, since its header is a check box rather than a caption and
belongs over the ones beneath it.

Unlike `TextStyle`, which only reaches cells that are a `Label`, alignment is a `Widget` property - so a
custom column returning anything at all gets it honoured.

### 83. The first visible row never had a separator

`RenderRowSeparators` took a pool row's `ContainerBounds.Y`, which is relative to the **viewport**, and
compared it against a threshold relative to the **table**. The first row's separator therefore fell below
the threshold and was dropped on every frame; every other separator drew one row later than it looked.

It hid behind an arithmetic coincidence: while the header measured exactly its default height, the test
checking "the first row's lower edge" was really looking at the second row's. Giving the header default
padding moved the header by two pixels and the coincidence broke.

The test now reads the row's own screen position rather than computing it from the header's height.

### 84. Which defaults belong on the stylesheet

Audited. Each value sorted into *skin value* (two skins ship, 1x and 2x, and a pixel constant in the code
cannot differ between them), *consumer knob* (changes what the table does, so a skin author must not be
able to set it), or *rightly fixed*.

**Moved onto the style** (#96)

| Was | Now |
|---|---|
| `MarkerSpacingPx` const, `Chrome.cs` | `TableHeaderStyle.SortMarkerSpacing` |
| `AscendingMarker` / `DescendingMarker`, table props | `TableHeaderStyle.SortMarkerAscending` / `SortMarkerDescending` |
| `SelectionColumn.DefaultWidthPx` | `VirtualTableStyle.SelectionColumnWidth` |
| `SelectionCheckBox.PartialOpacity` | `VirtualTableStyle.PartialCheckOpacity` |
| `ResizeHandlePx` | `VirtualTableStyle.ResizeHandleWidth`, property renamed to match |
| `MinColumnWidth` | `VirtualTableStyle.MinColumnWidth` |

The glyphs are on the style because whether a glyph has ink is a property of the skin's font - the one
thing only the skin knows.

**Consumer knobs, deliberately not skinnable** - `Overscan`, `ScrollMultiplier`, `BusyDelay`,
`PageRepeatDelay`, `PageRepeatInterval`, `ReorderGrabDelay`, `TypeAheadWindow`, every feature gate
(`KeyboardNavigation`, `ReorderableColumns`, `ResizableColumns`, `RowSelection.*`, `ContextMenu.*`), the
text content (`SelectionCountFormat`, `SelectionUnknownCountText`, `EmptyContent`, `LoadingContent`,
`BusyContent` - localisation, not skin), and the source tunables `AsyncRebuildThreshold`, `PrefetchBlocks`,
`MaxCachedPages`, `MaxPendingPages`, `FetchDebounce`.

**Rightly fixed** - `SortMarkerWidget`'s 7x4 and `TableCheckBox`'s 12px stand in only until a font or
skin image arrives, so reading them from the skin would mask the path that normally supplies them;
`DefaultSampleRows` is a cost ceiling, not a look; a column type's `DefaultHorizontalAlignment` is
semantics - numbers right-align because they are numbers.

**Pixel-valued behaviour, still unresolved** - `StickThresholdPx` (4) and `ReorderThresholdPx` (5) are
gesture tolerances in pixels. They need to double at 2x, but a skin is the wrong owner: a behaviour change
must not be reachable by editing art. Both want a DPI scale applied at read time, which is a Myra-wide gap
rather than a table one.

**Not done** - the shipped skins still set no `FocusOutline`, `Border`, `AlternateBackground`, `Separator`
or `DropIndicator`, so those features are invisible until a consumer sets a brush in code. Seeding them
changes default appearance, which is a design call rather than an audit finding.

### 85. Header and cell padding must agree horizontally

The header shipped with padding and the cells with none, so every caption sat three pixels inside its own
column while the values below it sat flush - left-aligned text starting at two different x, right-aligned
numbers ending at two. Only a centred column hid it.

AG Grid has one knob for both (`cellHorizontalPadding` covers "grid cells and header cells") for exactly
this reason. Both now ship at 6px horizontal, and a style test asserts they agree so they cannot drift
apart again. Vertical is deliberately not matched: the header takes 1px, cells take none, because rows are
a fixed height and cells centre within them.

### 85a. The sort-marker reserve spent padding it did not have

`caption.MaxWidth` was `columnWidth - markerWidth`, but the caption sits inside a cell that carries
`HeaderStyle.Padding`, so its real room is `columnWidth - padding.Width - markerWidth`. The cap was too
generous by the padding, which let the caption grow past what the cell could show and push the marker out
of view - exactly the failure the reservation exists to prevent. Invisible while header padding was zero.

### 85b. An Auto column did not fit its own caption

`SampleIfNeeded` measures sampled **rows**, so an `Auto` column sized itself to its values and ignored its
header entirely. A column of short values under a long title auto-sized to the values and then ellipsized
the title - the one thing an auto column exists to avoid.

`Auto` now takes the wider of its sampled cells and `HeaderNaturalWidth`: the caption measured free of any
cap, plus the marker reserve, plus the header's padding. Measured on a throwaway label rather than the
header's own, whose width is already capped to what the column allows - asking it would answer with the
number this is meant to replace.

This also removes the arithmetic a consumer would otherwise have to do by hand. A fixed-width column still
has to be sized for its title plus roughly 28px of marker and padding at the default skin; an `Auto` one
now works it out.

### 86. Margins, because padding sits inside the border

`HeaderStyle.Margin` and `RowStyle.Margin`. Padding cannot open a gap between the header's lower edge and
the first row - it sits inside the border and under the background, so it moves the caption and leaves the
edge where it was.

The header's margin counts towards `_headerHeight`, so the rows start below the gap rather than under it
and every hit test comparing against that height still agrees. A row's margin insets the row inside the
band it was given; the band keeps its pitch, so scrolling is unaffected.

### 87. The context menu knows what was clicked

`ContextMenuFactory` takes a `TableContextMenuContext<T>` rather than a bare row list:

- `Rows` - what the menu acts on
- `Target` - the row actually clicked, which differs from `Rows` whenever
  `ContextMenuSelectionMode.UseSelection` keeps a multi-selection
- `Column` - the column under the pointer, which nothing could tell before, so "hide this column" or
  "copy this cell" were unbuildable
- `ClickPositionGlobal` / `ClickPositionLocal` - both, since a host wanting either should not have to
  convert

`ContextMenuOffset` shifts the menu from the pointer, applied before the desktop clamps it on screen.

**Rejected: a placement enum.** `Desktop.FixOverWidgetPosition` already clamps a menu inside the screen, so
a direction would be advisory - honoured when the menu fits and silently overridden when it does not, which
is exactly when it was asked for. A flags form also admits `Top | Bottom`, which means nothing.

**Rejected: an anchor enum** (`Pointer | Row | Cell`). It immediately begs a second property for which
corner of the anchor, and neither AG Grid nor MUI anchors to anything but the pointer.

**Rejected: a post-open hook.** AG Grid's `postProcessPopup` exists because the web has no better option.
It is additive if a case ever turns up; shipping an escape hatch before anything needs it is how two ways
to do one thing start.

### 88. Type-ahead stays an accessor

`TypeAheadWindow` is now settable (1s default). The semantics that cannot be read off the signature are
documented on `TypeAheadAccessor` as bullets: prefix not substring, `CurrentCultureIgnoreCase` so casing
follows the locale, resident rows only, off by default.

A single search callback - `(prefix, source, out index) => bool` - was considered and deferred. It is the
right escape hatch for fuzzy matching or a remote index, but it pushes wrap-around, the resident-row rule
and the repeat-letter walk onto every consumer who only wanted "find by name". If it lands, it should be
one property with the prefix search as a named factory, not a second property beside the accessor.

### 89. Selection and context-menu config are grouped

`table.RowSelection` - `Mode`, `ShowColumn`, `ClickDeselects`, `ClearOnEscape` - and
`table.ContextMenu` - `Factory`, `Offset`, `SelectionMode`. The read-only state (`Selection`,
`SelectedRows`, `SelectedItems`, `State`) and the methods stay on the table.

`RowSelection` rather than `Selection` because the latter is the read-only snapshot, and it is AG Grid's
own name for the same group.

### 90. The focus outline reserves its space on every row

A row is laid out inside its own border - `VirtualTableRow.InternalArrange` slices cells from
`ActualBounds`, which is `Bounds - margin - border - padding`. An outline only the cursor row carried
shifted that row's cells down and right by its thickness, so the columns stopped lining up against every
other row, and reflowed on every arrow press.

`BorderThickness` is now set on every row from `FocusOutline` (falling back to `RowStyle.Border`), while
only the cursor row gets a brush. `ActualBounds` reads the thickness and the renderer reads the brush, so a
null brush at non-zero thickness reserves without drawing. Nothing is reserved when neither is configured.

The two share a thickness, since both are the row's own border; the outline's wins when both are set.

Painting the outline instead was considered and rejected: it works, but it bypasses `Widget.Border` for
something the border mechanism does correctly once the reservation is uniform.

### 91. A right-click did not move the cursor

`HandleContextMenu` selected the clicked row but left `_focusedRow` where it was, so the focus outline
stayed on whatever had been left-clicked before while the highlight moved. Most visible under
`CollapseToRow`. The same defect was fixed in `HandleSelectionTouch` earlier and this second call site was
missed.

### 92. Deselection

- **Ctrl-click now toggles under `Single` too.** It was gated to `Multi`, which left `Single` with no way
  to deselect at all unless the check box column was shown.
- **`RowSelection.ClickDeselects`** (default false) - a plain click on the *only* selected row clears it.
  AG Grid's `enableClickSelection: 'enableDeselection'`, second clause.
- **`RowSelection.ClearOnEscape`** (default true) - needs `KeyboardNavigation`, which delivers the key.

Right-click deselects nothing, here or anywhere else: AG Grid selects the clicked row when it is not
already selected and preserves a selection that contains it, which is what `UseSelection` already did.

### 93. Reallocating the column arrays must force a re-sample

`EnsureColumnArrays` throws `_autoWidths` away whenever the cells are dirty. A caller that dirtied the
cells without also asking for a re-sample left every `Auto` column at zero, which clamps to
`MinColumnWidth` - a column collapsed to 16px with its header gone, and nothing to say why.
`OnHeaderStyleChanged` was exactly that caller.

`_sampleDirty` is now set where the arrays are reallocated, rather than left to each caller to remember.

### 94. An automatic row height has to allow for the row's border

The sampler measures a stand-in row, which carried neither the border nor the margin a real row does -
so an automatic height came out short by the reservation, and every row squeezed its content into a box
smaller than it had asked for. Read as bottom-aligned text.

The stand-in now takes the same `BorderThickness` and `Margin` before it is measured, and `RowStyle`
changes re-sample rather than only repainting, since both count towards a row's height.

Both of these only became reachable when the focus outline started reserving space on every row (#90).

### 95. A synchronous rebuild now reports through the mailbox

Resolves #68. `InMemoryRowSource.RequestRebuild` only published past the threshold; below it the view was
marked stale and the next read rebuilt it, with nothing told. Everything the table does about a change -
`RowsAppended`, stick-to-edge, anchor restore, lifting the anchor suppression a sort imposes, the arrange
that follows - sits behind the drain's `if (!applied) return;`, so none of it ran below the threshold.
`AsyncRebuildThreshold` was documented as a performance knob and was in fact a behaviour switch.

An inline rebuild now raises `RowsAvailable` and records that it owes a delivery; `TryDequeuePage` hands
over a page of the view, building it first if no read has. The laziness is deliberate and is why the flag
exists rather than a built view: a consumer that refreshes several times between two frames pays for one
filter-and-sort of the list, not one per refresh, and the list is unbounded.

Three things fell out of it:

- **The mailbox holds one result, not a queue.** Every rebuild supersedes the last, so a queue only pinned
  dead copies of the view. The slot is written under a compare-exchange that refuses an older generation,
  which is what the queue's skip-the-stale loop was doing.
- **The drain measures against a baseline captured at the end of each pass**, not against what the source
  reports when it runs. An inline rebuild can have swapped its view in by then - the bind reads rows, which
  builds it - so the live row count is the one *after* the change, and the key at the anchor index belongs
  to whichever row took that place. Anchor restore had silently become a no-op.
- **The drain also runs at the top of arrange**, ahead of `UpdateRowCounts`, for the case where a pass is
  already due when the change lands: it would otherwise lay the new rows out before anything measured them.
  The scroll offset a stick sets there is clamped later in the same pass, against the new extent, so it
  takes hold without waiting for another - and the drain skips its usual `InvalidateArrange` when called
  from arrange, since the pass it is already inside applies everything it changed.

A rebuild on the pool that throws now publishes the exception as a failed page, which the table already
renders. Nothing awaited that task, so the exception was dropped and the table left waiting on a view that
was never coming. An inline rebuild still surfaces at the read, as before.

### 96. The table's pixel metrics come from the skin

Per the #84 audit. Six values moved out of the code and onto `VirtualTableStyle` / `TableHeaderStyle`, and
the `VirtualTableStyle` block in `default_ui_skin_2x.xmms` - which was a byte-for-byte copy of the 1x one,
while every other style in that file doubles - now carries the doubled values.

`ApplyStyle` leaves a metric alone when the skin is silent about it (the properties are nullable), so a
third-party skin cannot flatten a column to nothing by omitting an attribute.

### 97. A skin could not express a grouped style value

`LineStyle` and `BorderStyle` are nullable record structs, so the MML loader treats them as complex
properties and builds them with `Activator.CreateInstance(property.PropertyType)` - which for
`Nullable<T>` hands back a null box, and `LoadContext.Load` dereferences it. Every grouped value we added
was therefore unreachable from a skin, which is why none of the shipped ones set `FocusOutline`, `Border`,
`Separator`, `ColumnSeparator` or `DropIndicator`.

`LoadComplexProperty` now unwraps the nullable before creating the value. General rather than per-property:
any nullable-struct style value is skinnable from here on. `IBrush` is already an external-asset type, so a
nested `<DropIndicator Brush="White" Thickness="2" />` resolves the brush through `MyraAssets.LoadBrush`,
which takes a colour name or `#RRGGBB` as well as an atlas region.

Two traps that come with it:

- **A parameter default never applies.** The loader constructs through the parameterless constructor, so
  `LineStyle`'s `Thickness = 1` does not hold - a skin that states the brush and not the thickness draws
  nothing. Asserted in the style test rather than left to be discovered.
- **A colour string is not premultiplied.** `SolidBrush` takes the colour as given and the renderer blends
  premultiplied, so a translucent skin colour renders wrong. Skin values stay opaque.

`DropIndicator` now ships in both skins (white, 2px, doubled at 2x). `FocusOutline` deliberately does not -
see #98.

### 98. A row's border misplaced its cells

Found while giving `FocusOutline` a skin default. A row lays its cells out inside its own border, and the
columns were measured against the table's width rather than the row's - so a border, which #90 made the
mechanism for the focus cursor, broke two things that no test caught because #90's own test only compared
rows against each other. Measured under a 4px outline:

```
header cells:  x=0   x=100  x=200 (83 wide, ends 283)
data cells:    x=4   x=104  x=204 (83 wide, ends 287)   row inside: 275 wide
```

- Every value sat beside its caption rather than under it, by the border's width.
- A `Fill` column overhung the row's inside, its right edge being the part lost.
- A content-sized host was told a width the columns then had to share with the border, so they came up
  short by it. `NaturalWidth` now counts the reservation.
- `RowStyle` changes only invalidated arrange, so the width above never re-measured. Now both.

Fixed: the columns are resolved against what a row leaves them, the header row starts where a row's cells
start, and a row's rectangle carries the reservation on top of the columns. One number, `RowReservation`,
is taken out in one place and added back in one place.

With the geometry right, both skins now ship the outline: a 1px `#909090` border, with the default row
height raised from 20 to 22 to carry it. The old 20 was exactly the default font's line height, leaving a
border nowhere to go but into the text. A style test pins the pair together - the skin's row height has to
leave a cell the height it asks for - because the two are only correct in relation to each other.

### 99. One axis for the columns

The bug above was a two-line arithmetic error that took nine edits to fix, because "where does column *i*
start" and "which column is at *x*" were derived by hand in nine places - column backgrounds, column
separators, `ColumnAt`, the reorder index, the drop slot, the drop indicator, the dragged column's bounds,
the resize grab zone, and the selection-column hit test. Two of them were the same function returning
different types. All nine assumed the columns started at the row's outer edge, which is exactly what was
wrong, so the assumption had been encoded nine times.

`ColumnAxis` now owns it: `LeftOf`, `WidthOf`, `IndexAt`, `Contains`, `EdgeNear`, `NearestBoundary`, with
the scroll offset and the row's inset folded in. A readonly struct over the width array by reference, so
taking one costs nothing and it cannot go stale against a resize. Tested directly - nine call sites share
its edge cases.

Same shape, folded the same way: `HeaderChrome` (the marker reserve plus the cell's padding, previously
written out at both call sites) and `ApplyRowReservation` (the border and margin a row carries, previously
set in two places with the cursor refresh setting one of them again).

### 100. A pixel test must not remember where a boundary was

Shipping the outline moved every column a pixel right, and four grid-line tests scanned a hard-coded
x. They were testing the default skin rather than the rule they were named for. Each now reads the
boundary off the cells (`Boundary`, `TrailingEdge`), so the skin can move the columns without the test
noticing. Three others measured against a table with no outline and now say so rather than assuming it.

### 101. The selection column ignored the selection mode

Two defects in `HandleSelectionColumnTouch`, both from it toggling the clicked row and nothing else:

- **Under `Single` the boxes behaved like `Multi`.** Ticking a second row left the first ticked, so the
  column could hold a selection the mode says is impossible. The box now moves the selection: ticking
  selects that row alone, unticking clears it.
- **Shift-click toggled rather than extending.** The row path has taken the range from the anchor since
  the beginning; the box path never read the modifier, so a shift-click behaved like a ctrl-click. It now
  mirrors the row path exactly.

Clicking anywhere in the column, rather than on the box itself, is deliberate - the column is 33px for a
12px box precisely so there is room to click either side of it.

### 102. A table taller than the window believes the rows down there are visible

The reported symptom - walking the cursor to the bottom left it below the viewport, a line of its
highlight showing - was the bed's own layout. The table carried a fixed `Height = 320` inside a stack
panel, which hands a child the height it asks for; the space left under the controls was about 300, so
roughly a row of the table ran under the window's frame. The table scrolled the cursor flush to *its*
viewport's bottom, which was no longer the bottom anyone could see.

Nothing tells a widget that an ancestor is clipping it, so the table cannot defend against this. The bed's
height is now one that fits.

A fill row in a grid was tried first and was worse: the table answers a height offer with its whole extent
capped to it, and `MyraControl` measures its window against a 2000px probe, so the fill row handed the
table most of that - a viewport half again taller than the window could ever show. Any container that
sizes a table from a measurement rather than from a rectangle has the same problem. A table wants to be
given a height, not asked for one.

### 102a. The cursor scrolled against the viewport it used to have

Walking the cursor down with the arrows left the focused row just below the viewport - a line or two of
its highlight showing at the bottom edge, the rest cut off. `ScrollIntoView` measured against
`_viewportBounds`, which belongs to the last layout pass, and a key is handled outside one. Anything that
resizes the viewport between the two - the header arriving, a scrollbar taking its gutter, the window
itself - left the row short by exactly that much.

The request is now also recorded and re-applied at the next pass, once the viewport is settled. Applying
it twice is harmless: the second run starts from where the first left the view and moves nothing if the
row is already in.

### 103. The selection box ignored most of the skin's check style

It read `Image` and `PressedImage` and nothing else. Myra's own check box draws its frame as the widget's
*background* (`vis-check`, hovering to `vis-check-over`) and uses `PressedImage` only for the tick - so
under a stock Myra skin the boxes had no frame at all, and under any skin they had no hover state.

The style's `Background`/`OverBackground` now go to the widget, where `Widget.UseOverBackground` handles
the hover on its own, and `OverImage` is drawn in place of the unchecked image while the pointer is
inside. A skin that carries hover art gets hover for free; TazUO's own check style sets none yet, which is
its own to fix.

### 104. A consumer's own selection box

`TableRowSelection<T>.CheckFactory` builds the boxes. A consumer derives from `TableCheckBox<T>`,
overrides `Bind` to decorate from the row, and overrides `InternalRender`/`InternalMeasure` to draw
something that is not a check box at all.

The shape follows the frameworks rather than the earlier sketch here: AG Grid's cell renderer is
`init`/`refresh`, MUI's `baseCheckbox` slot takes `checked`/`indeterminate` props, WPF's
`DataGridCheckBoxColumn` hands you a `CheckBox` with a three-state `IsChecked`. All of them build one
widget and tell it what to show; none hands over one widget per state. A base class rather than an
interface because our own box already *is* the base, so the default path and a consumer's path are the
same code.

- **The factory is called once per pooled cell**, not per row - a factory taking the row would allocate a
  widget for every row scrolled into view, which is what the pool exists to avoid. What varies per row
  travels in `TableCheckContext<T>`, pushed through `Apply` on every bind.
- **The context carries the row**, like the context menu's does: kind, state, index, item, and whether
  there is an item at all (a placeholder row is bound before its page arrives).
- **`Bind` is public**, which reads oddly for something only the table calls - but `protected internal`
  can only be overridden as `protected` outside the assembly, and the first thing a consumer would hit is
  a compiler error about changing access modifiers.
- **`TableRowSelection` became generic** to hold the factory. Selection configuration stays in one place
  rather than the factory living on the table beside `SortMarkerFactory`.
- **The style is applied once, at construction**, not on every bind as before. A style change rebuilds the
  cells anyway, and re-applying it per bind overwrote the `Background` a custom box may have set itself.
- Any change to `TableRowSelection<T>` now rebuilds the cells, since the factory is one of the things that
  can have changed and the handler is not in the business of guessing which property moved.

The bed's **Custom box** toggle swaps in a drawn box tinted by the row's `Flagged`, which is the case the
context exists for.

### 105. The three-state box is a widget, not a table part

A check box with three states is nothing to do with tables - the table is only its first consumer - so
the drawing, the state and the style now live in `Myra.Graphics2D.UI.TriStateCheckBox`, beside the other
simple widgets. `TableCheckBox<T>` is what remains of it here: the `Bind` seam and the translation
from `TableSelectionState` to the widget's own `CheckState` (`Unchecked`/`Indeterminate`/`Checked`, named
after `System.Windows.Forms.CheckState`, which is the same three).

It is deliberately **not** a `CheckButton`. That widget owns its clicks and carries a label through a
layout of its own; this one only draws, which is what lets the table make a whole column the hit target
for the box inside it, and keeps a pooled cell to one widget. An interactive three-state button is a
separate widget for whoever needs one.

All four pieces of art are properties - `UncheckedImage`, `OverImage`, `CheckedImage`,
`IndeterminateImage` - and the box takes the stylesheet's check art in its constructor, through Myra's
own style path (`GetStylesDictionary` -> `CheckBoxStyles`, `ApplyStyle`) rather than a method of its own.
Anything else was arbitrary: three of them hidden because a `CheckButtonStyle` happens to name them, the
fourth public because it does not.

A style fills gaps and never overwrites. The constructor runs before a subclass's own, so art set there
wins; and a host that skins a box after building it - which the table does the moment the factory returns
one - cannot take away what the box came with.

`IndeterminateOpacity` applies to whichever image the third state draws, rather than being ignored when
there is a dedicated one. Two knobs that silently excluded each other was the complaint; one rule - *the
third state is `IndeterminateImage ?? CheckedImage`, at `IndeterminateOpacity`* - has none. A union type
would have encoded the exclusion properly, but it could not survive the skin: the MML loader needs a
parameterless constructor and settable properties, so it can always build the invalid combination anyway.

The widget is otherwise what a check box is expected to be: `StateChanged` carrying both states through
Myra's own `ValueChangedEventArgs<CheckState>`, `IsChecked` as the nullable bool a binding wants, `Toggle()`, `ToggleOnClick` (which the table turns off, since the column owns the
clicks) and `CyclesIndeterminate` for whether a click can reach the third state at all - off by default,
because that state says something about a scope rather than something a user asked for.

Standing on its own: `new TriStateCheckBox()` skins itself from `Stylesheet.Current.CheckBoxStyle` with
nothing handed to it.

### 106. A check style that had replaced half of itself

Hovering a selection box on a selected row painted a dark frame over the row's highlight. The frame was
Myra's `vis-check-over`: TazUO's `MyraStyle` replaces the check images with its own and nulls the
background, but left the hover background belonging to the frame it had replaced. The style was
inconsistent with itself, and the box drew what it was told.

Fixed at the time in `MyraStyle`, by dropping the orphaned hover frame. #107 made that unnecessary - the
box stopped reading the check box style at all - and the line went with it, leaving TazUO's check boxes
exactly as they were before any of this. A pairing rule in the widget - take a hover look only alongside the
resting one it varies - was tried first and reverted: `Background` and `OverBackground` are independent
everywhere else in Myra, "nothing at rest, lit on hover" is a look a style is entitled to ask for, and a
widget quietly dropping half of what a style says is a worse surprise than the one it prevents.

TazUO's check boxes now have no hover look at all, which is the art gap already noted on that side.

### 107. The three-state box has a style of its own

It wore `CheckBoxStyle`, which is how Myra handles a variant widget - `ToggleButton` wears `ButtonStyle`,
`PropertyGrid` wears `TreeStyle`. The cost showed up in #106: anyone editing the check box style edits
this widget too, in a vocabulary built for two states, where the frame is a `Background` and the mark is
a `PressedImage`.

`TriStateCheckBoxStyle` names the four pieces of art for the states they draw, and
`Stylesheet.TriStateCheckBoxStyles` carries it. A skin saying nothing about this widget still gets a box
that matches its check boxes: the constructor takes the check box art instead.

Whole style or the other, never a mixture. A per-property cascade - this style, then the check box style,
then the widget's own values - was the other candidate and was dropped: `??=` cannot tell "this layer did
not mention it" from "this layer says none", which is invisible with one source and wrong with two. CSS
needs `unset` for the same reason, and the machinery that would take (an `Optional<T>` per property, plus
the loader mapping an absent attribute differently from an empty one) is out of proportion to a check box.

`VirtualTableStyle.SelectionCheckStyle` is a `TriStateCheckBoxStyle` now, which absorbs the
`CheckIndeterminateImage` / `CheckIndeterminateOpacity` pair added earlier in the session - the third
state belongs to the box's own style, not to the table's.

TazUO says its check art twice as a result, in `MyraStyle`: the global check box style for ordinary boxes,
and the three-state style for a table's selection column. That is the decoupling working - a consumer that
restyles check boxes now chooses whether three-state boxes follow.

### 108. The check context speaks the box's language

`TableCheckContext.State` was a `TableSelectionState`, which every box then had to translate. It carries
a `CheckState` now, so `TableCheckBox.Bind` is one line and a consumer overriding it never meets the
table's vocabulary for something it is only being asked to draw.

The translation did not disappear - the header's box shows `VirtualTable.State`, which is genuinely about
a selection - it moved to the table, where that type belongs.

### 109. Consumer-built header cells

`HeaderCellFactory` is handed the caption and the sort marker the table built, and returns whatever cell
it likes. Decoration and replacement are the same feature: hand the caption back, put it inside something,
or ignore both.

The split that falls out of it - a cell keeping the caption stays driven by the header, one dropping it
answers for its own width - is what let the hook stay a single `Func` returning a `Widget`, with no bind
phase and no cell base class. Two things follow from it:

- `HeaderNaturalWidth` measures the returned cell whole once the caption is gone, since the label it
  normally measures is no longer in anything. A cell that *kept* the caption is still measured by the
  caption, so an auto column does not count whatever was added beside it.
- `ReplaceMarker` swaps the marker wherever it actually sits rather than in the header's own stack, so a
  cell that took the marker somewhere of its own still follows the sort.

`SortMarkerFactory` stays. It is now expressible through the general hook, but it is the narrower seam and
costs nothing to keep.

A `SelectionColumn<T>`'s header does not go through the factory - its select-all box comes from
`TableRowSelection<T>.CheckFactory`, and two seams onto one widget is worse than the gap.

### 110. The filter surface the pane will route through

`BaseFilter` joins `Filter`, and `EffectiveFilter` is the two ANDed - the only filter a source is ever
given. Three properties, three events: a pane routes `FilterChanged`, anything wanting "the rows are about
to change" takes `EffectiveFilterChanged`, and `BaseFilter` is never shown to a pane.

`EffectiveFilter` is composed once and cached, because a query is built per layout pass and a fresh
`AndClause` each time would defeat a source comparing the filter against the last one it saw.

`ClausesFor(column)` answers "what is this column filtered by" by walking the tree, so the table holds no
per-column filter state. The walk reads two new members on `FilterClause<T>` - `TargetColumn` and
`Parts` - rather than testing for each kind of clause, so a clause type added later is walked without the
table hearing about it.

`TableState` is public, with `State` and a `StateChanged` carrying both states, and `ShowError` /
`ClearError` drive the error template from outside for a failure the table could not have seen. `ShowError`
raises no `FetchFailed`: nothing fetched. `LastError` went internal - the exception reaches a consumer
through the event and `State` says what came of it, and two public ways to ask would eventually disagree.

`VirtualTable.State` was the *selection* state. Renamed to `SelectionState`, which is what it always meant.

### 111. A set clause carries its operator

`InClause` means "any value satisfies this operator" rather than equality alone, and `TextInClause` is its
text counterpart - the same split `TextClause` and `CompareClause` already make, because a substring test
takes a `StringComparison` and an ordering test has nothing to do with one.

The point is that each adapter lowers the intent it was handed: `IN` for equality, a disjunction for the
rest, `LIKE ANY` where a dialect has it, `terms` on a document store. Flattened into an `OrClause` instead,
every adapter would have to recover the intent by pattern-matching the tree for same-column same-operator
children.

Equality still builds a hash set, which is the reason a set test exists at all; it now hashes with the
column's own comparer, so `In` on a text column matches the way that column's other tests do.

### 112. Columns say whether null means anything for them

`TableColumn<T>.AllowsNull`, answered in `TableColumn<T, TValue>` where `TValue` is known
(`default(TValue) is null`). A pane offers "is null" only where it is true - on an `int` column the
operator would say nothing. Virtual rather than abstract, so a column carrying no value at all
(`SelectionColumn`, `ImageColumn`) inherits false.

Needs no visitor and no boxing, which is what an earlier round had assumed.

### 113. A text column orders the way it matches

`CompareOp.Less` and friends on a text column went through `Comparer<string>.Default` - the machine's
current culture - while every other test honoured `TextColumn.Comparison`. So one column matched one way
and ordered another, and the in-memory answer moved with the machine's locale.

Both halves now read the column's comparison, and `SqliteFilterVisitor` appends the matching
`COLLATE BINARY` / `NOCASE` so a filter keeps the same rows whichever source answers it. A string column
that is not a `TextColumn` has nowhere to state a comparison and falls to ordinal, which is what its
equality did anyway.

### 114. The operator catalogue

`FilterSupport<T>` holds what a column offers a filtering UI - its operators, which to open on, and where a
list of its values comes from. `FilterOperator<T>` is a name, a label, the inputs it wants, and a `Build`
delegate closing over the column, so whoever collected values gets a clause back without naming a clause
type.

Operators are identified by **name**, not by an enum per column type. The name is what a stored filter
carries regardless, so a second identity would only have to be mapped onto it; `FilterOperators` collects
the built-in ones.

`TextFilters`, `NumberFilters` and `BoolFilters` vend the defaults, and each column type's **constructor**
calls its own - not the factory, so a column built directly offers the same tests. Assigning null is how a
column opts out, and `IsFilterable` folds that together with having a `RemoteKey`. A column carrying no
value (`ImageColumn`, `SelectionColumn`) offers nothing without anyone saying so.

Eager, not lazy: a lazy getter cannot tell "never touched" from "deliberately nulled", so making null stick
would need a second suppression flag - the kill switch the single nullable property exists to avoid. The
cost is one operator list per column at construction, bounded by column count.

`FilterSupport` is immutable and its shaping methods (`Only`, `WithLabel`, `OpeningOn`, `WithTerms`, `And`)
return copies, so narrowing a column cannot disturb the catalogue it came from. Two operators sharing a
name throw: a stored filter naming one could not say which.

`TableColumn<T, TValue>.ConvertValue` turns a value a UI collected into the column's own type - the one
place that knows `TValue`, parsing under `InvariantCulture` so a filter means the same thing on every
machine, and virtual for a column whose users type dates their own way.

### 115. An escape hatch for tests the DSL cannot say

`PredicateClause<T>` carries a delegate, and `TableColumn<T, TValue>.Matches` builds one over a cell value.
Without it the third tier of the catalogue - "construct an operator for something genuinely new" - could
only recombine the built-in clauses, which is not new.

In-memory only by construction. `PredicateVisitor` pushes the delegate; a visitor that has to send the
filter somewhere throws `NotSupportedException`, which is the contract - silently matching every row would
hand back the wrong answer. It also will not serialise, which the converter has to report rather than drop.

### 116. Free text as a third input

`VirtualTable.FreeText` is a `FreeTextFilter<T>`, never null, ANDed into `EffectiveFilter` beside
`BaseFilter` and `Filter`. Separate from `Filter` because it is a different kind of input - one box over
many columns rather than a test on one - which is how both grids this follows arrange it.

`Value` is the only member that moves as a user types; config sits beside it and is set once. Columns are
opt-out: naming none searches every filterable text column, so a column added later joins the search
without anyone remembering to list it.

Semantics follow MUI - terms AND, columns OR, a term matching any one column. AG Grid matches against a
concatenation of the row's values instead, which lets a term match across the boundary between two columns
("sal 20" hitting the join of Name and Level). A test pins that this one does not.

**The builder returns a clause, never a bool.** Both grids return booleans because they filter in memory;
this has to reach a source, and only a clause travels. Nothing in the search ever sees a row.

`FreeTextClause` is one node rather than a fan-out of per-column tests: a plain visitor lowers it to the
AND-of-ORs it would have been written as, while a source with full text behind it emits one predicate
instead of having to recognise a fan-out. It is also the shape that multiplies query nodes when flattened.

No merging pass, and none wanted: `PredicateVisitor` compiles the tree once per filter change, so the
per-row cost is the compiled delegate chain either way. AG Grid's `cacheQuickFilter` caches a per-row
concatenation past about 10k rows; that is the only optimisation worth having here, and only in memory.

### 117. A decorating header cell is measured whole

An `Auto` column fitted the caption and the sort marker but not what a `HeaderCellFactory` cell had added
beside them, so the extra overflowed with nothing to say it had. Found in the bed: a sorted narrow column
clipped its own arrow.

The caption cannot be measured where it stands - it is capped to the width the column already has, so
asking it answers with the number being computed. So the cell is measured whole with that cap lifted and
restored, which only happens while sampling auto widths. An unsorted column's marker is hidden and so
missed by the measure; its reserve is added separately, keeping the rule that sorting a column never
re-ellipsizes its caption.

### 118. Sorting a column must not resize it

The measure in deviation 117 counted the live sort marker, whose width moves with the sort - an ascending
glyph, a wider descending one, nothing at all when unsorted - so every header click resized the column.

The marker is now hidden for the duration of the measure and its *reserved* room added back instead, which
is the same room the header's own cell reserves whether or not it is sorted. Width is a function of the
caption and whatever the cell added, and nothing else.

### 119. Scroll bars do not outlive the rows

A table showing its error, loading or empty content kept live scroll bars over the hidden viewport, so a
drag moved an offset with nothing on screen to show for it. `UpdateScrollBars` now zeroes both extents
unless the rows are what is being shown, which also settles the state before the bars rather than after.

### 120. The header was placed a pass behind the rows

`ClampHorizontalScroll` ran after `LayoutChrome`, which is where the header is arranged at
`-_horizontalOffset`. So the header took the raw offset and the rows took the clamped one: scrolled past
the last column the rows stopped while the header carried on sliding, out of the table entirely, and a
second drag brought it back in from the far side.

Clamping now happens inside `LayoutChrome`, after the column widths resolve and before the header is
placed - and against the width the columns are laid out in rather than the viewport's, which is a couple of
pixels wider.

### 121. Gutters follow the bars that need them

The vertical gutter was reserved whenever the extent exceeded the height, independently of whether a bar
would be drawn. With bars suppressed outside `TableState.Rows` (deviation 119) that left a strip of
nothing down the right of the rows while the header ran past it - a visibly jagged edge where the two
disagreed. Both gutters now take the same condition the bars do.
