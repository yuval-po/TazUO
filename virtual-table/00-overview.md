# Myra Virtualized Table — Implementation Spec

Status: design complete, **Stage 0 validated** (all eight items pass — see `04-stage0-results.md`),
implementation not started. Written so a fresh session can implement it without re-deriving decisions or
guessing.

| File | Contents |
|---|---|
| `00-overview.md` | This file. Intent, modes, tunables, Stage 0, build order, phasing, limitations, testing |
| `01-myra-facts.md` | Verified `file:line` Myra facts, XMMP constraints, why this is not a DataGrid retrofit |
| `02-api.md` | **Every type declaration.** Single source of truth — if prose disagrees, this file wins |
| `03-behaviors.md` | Bind loop, paging, drain, sizing, scrolling, selection, lifecycle. **Mechanism sketch — `02` is authoritative for every signature** |
| `04-stage0-results.md` | Stage 0 verdicts and measurements, the `GridLayout` resolution order to reuse, and two findings that affect build-order steps 6 and 11 |
| `05-deviations.md` | Running log of spec corrections already applied, open issues tagged with the step that resolves them, and limitations found while building |
| `06-pinned-columns.md` | Standalone spec for the one optional P2 item left. Not started |

## Intent

A virtualized table/grid widget for Myra, living in the Myra submodule, intended for eventual upstream.

**Virtualized** means widget count is bounded by **viewport pixels**, never by row count — a 400k-row table
holds ~21 row widgets. Data residency is independent of widget residency.

First consumer: a rewritten journal gump, possibly SQLite-backed. The async/remote path is therefore on
the critical path, not speculative.

**Do not retrofit `Myra.Graphics2D.UI.Data.DataGrid`** — see `01-myra-facts.md` for the evidence. This is a
new widget.

## Location and dependencies

```
external/Myra/src/Myra/Graphics2D/UI/Virtualization/
namespace Myra.Graphics2D.UI.Virtualization
```

A new folder and namespace, so upstream-align merge conflict surface is near zero. Starting in Myra rather
than TazUO makes dependency discipline **mechanical**: it will not compile if you reach for a TazUO type.

**Hard rule: no new dependencies.** Only what Myra already references. No Entity Framework, no SQL
packages, no LINQ providers. `System.Collections.Concurrent` and `System.Threading.Tasks` are fine (BCL,
no platform tie).

TazUO-side pieces live in `src/ClassicUO.Client/Game/UI/MyraWindows/Widgets/` and may use the existing
`Microsoft.Data.Sqlite` 10.0.12 (`ClassicUO.Client.csproj:74`) and `MainThreadQueue`. That is where
`SqliteFilterVisitor<T>` belongs — a UI toolkit emitting SQL is a scope smell even without a dependency,
and dialect handling (identifier quoting, `LIKE` escaping, `@`/`:`/`?` parameter prefixes) has no natural
end. It may move upstream later as an optional piece; that direction is easy, the reverse is not.

## Modes — two orthogonal axes, not three modes

|  | Resident always | Resident on demand |
|---|---|---|
| `TotalCount` known | greedy | **on-demand** (count from the DB, rows fetched lazily) |
| `TotalCount == null` | — (unreachable) | fetch-more / infinite |

The empty cell is unreachable for both shipped sources — `InMemoryRowSource<T>` always knows its count,
and anything with an unknown count is by definition still fetching. Nothing in `ITableSource<T>` *enforces*
it, so a third implementation could combine them; the table would simply treat that as fetch-more. One
nullable and one `TryGetRow` cover every case — the modes are **values, not code paths**.

`TotalCount` is chosen **per query, not per app**. A cheap count (indexed, small table) → return it and get
an honest thumb plus jump-anywhere. An expensive count → return null. A source may return null initially
and supply the real count on a later page; the extent upgrades provisional → exact. Under an active filter
`TotalCount` means **matching** rows, so the count query carries the same `WHERE`.

## Tunables

| Property | Owner | Default | Notes |
|---|---|---|---|
| `PageSize` | `AsyncRowSource<T>` | 50 | Fixed block size: the unit of fetch, cache, dedup and eviction. **Never auto-adjusted** |
| `PrefetchBlocks` | `AsyncRowSource<T>` | 1 | Blocks fetched either side of the requested range |
| `MaxCachedPages` | `AsyncRowSource<T>` | 8 | LRU over row **payloads** only, never over keys |
| `MaxPendingPages` | `AsyncRowSource<T>` | 32 | Mailbox bound. Stops issuing fetches when the undrained queue is this deep — a hidden table never drains |
| `FetchDebounce` | `AsyncRowSource<T>` | `Zero` (off) | Opt-in. Placeholders render immediately; only the settled position fetches |
| `Overscan` | `VirtualTable<T>` | 2 rows | Extra rows bound either side of the visible range |
| `StickThresholdPx` | `VirtualTable<T>` | 4 px | How close to an edge counts as "at" it |
| `Comparison` | `TextColumn<T>` | `OrdinalIgnoreCase` | Default for that column's text clauses; resolved into the clause at construction |
| `AsyncRebuildThreshold` | `InMemoryRowSource<T>` | 10,000 | Rows past which a filter/sort rebuild moves to the thread pool. 0 keeps every rebuild inline |
| `BusyDelay` | `VirtualTable<T>` | 150 ms | How long `IsBusy` must persist before `BusyContent` is drawn over the rows |
| `PageRepeatDelay` / `PageRepeatInterval` | `VirtualTable<T>` | 400 ms / 60 ms | Held track-click repeat |
| `ScrollMultiplier` | `VirtualTable<T>` | 10 | Wheel step; forwarded to `ScrollBars` |

Pad headroom in unknown-count mode is **derived, not configured**: one viewport's worth of rows at
`IRowExtentMap.MinRowHeight` (`03-behaviors.md`).

**All fetching policy sits on the source**, not the widget. The table calls `EnsureRows(query)` and the
source decides page size, block alignment, dedup, prefetch widening and cancellation — the transport layer
is the only thing that knows latency and round-trip cost. This matches Qt
(`QAbstractItemModel.fetchMore` takes no count), UIKit (`prefetchRowsAt`) and Android Paging 3
(`pageSize` in `PagingConfig`). AG Grid puts `cacheBlockSize` on the grid instead, but only because its
datasource is a bare callback with nowhere to hold a cache; ours is a class that already owns one.

The query itself rides on the call — `TableQuery<T>` carries offset, limit, filter, sorts and version — so
the source holds no UI state. A version change cancels in-flight work and flushes the cache.

## Reference usage

```csharp
// sealed record Entry(string Name, int Level, bool Flagged);
// IList<Entry> entries = ...;

var name    = TableColumn.Text<Entry>      ("Name",    e => e.Name,    ColumnSizing.Fill(),     "name");
var level   = TableColumn.Number<Entry,int>("Level",   e => e.Level,   ColumnSizing.Pixels(60), "level");
var flagged = TableColumn.Bool<Entry>      ("Flagged", e => e.Flagged, ColumnSizing.Auto(),     "flagged");

var table = new VirtualTable<Entry>
{
    RowSizing     = RowSizing.Auto(),          // measures a page of real widgets; no pixel guessing
    ScrollUnit    = ScrollUnit.Pixel,
    StickEdges    = StickEdges.None,
    SelectionMode = SelectionMode.Multi,
    Source        = new InMemoryRowSource<Entry>(entries),
};
table.Columns.Add(name);
table.Columns.Add(level);
table.Columns.Add(flagged);

table.Filter = (level.GreaterOrEqual(3) & name.Contains("boat")) | flagged.IsTrue();
table.Sort.Add(level.Descending());      // ObservableCollection, get-only: mutate, never assign
table.Sort.Add(name.Ascending());

Entry? picked = table.SelectedItems.FirstOrDefault();   // needs System.Linq
```

Swapping to a lazy source changes only the `Source` line. `T` may be an interface — `VirtualTable<IEntry>`
mixes implementations freely. Columns are declared once and apply to every row, so a common shape must
exist regardless; `T` names it.

## Stage 0 — validate before writing production code

**Done — all eight pass. Verdicts, numbers and consequences are in `04-stage0-results.md`; the items below
are kept as the record of what was asked.** Three of these would have forced a redesign if they failed, and
all were established by reading the Myra source, none by running it.

**Tier 1 — redesign if wrong**

1. **Scissor clips children arranged partially outside the parent.** The entire partial-row mechanism.
   Scene: a `ClipToBounds` panel with a child arranged at negative Y; confirm visual truncation.
   **If it fails, `ScrollUnit.Row` becomes mandatory and `Pixel` is dropped.**
2. **Hit-testing stops at the clip boundary.** Reuse item 1's scene — the `ClipToBounds` panel with a
   child arranged at negative Y — and add a sibling widget above the panel. Pass condition: with the mouse
   over the sibling at a point that falls inside the clipped-away part of the child's bounds,
   `child.IsMouseInside` is `false`. `ContainsGlobalPoint` uses bounds, not the scissor rect, so this
   depends entirely on the ancestor setting `ParentContainsMouse = false`. **If it fails, pixel scrolling
   is unsafe** and clipped overflow is clickable under the header.
3. **`SuppressInvalidateMeasure` truncates the cascade at the table.** The flag is `protected`
   (`Widget.cs:902`), so the subject must be a test-only `Widget` subclass exposing it. **`Desktop` cannot
   be instrumented** — `InvalidateLayout()` is not virtual and `_layoutDirty` is private (`Desktop.cs:872`,
   `:48`) — so observe one hop lower: make the test-only subclass the **root** widget (no `Parent`) and
   have it count its own `InvalidateMeasure()` calls. That is the last hop before
   `Desktop.InvalidateLayout()`, which `Widget.cs:1414-1418` reaches only when `Parent` is null. Pass
   condition: with the flag set, changing a descendant `Label.Text` leaves the count unchanged; with it
   clear, the count increments. Then count the residual cell→row→viewport hops below the subject, which
   **do** still run, and record that as the per-scroll baseline. **If truncation does not work, the bind
   loop needs a different mitigation and per-scroll cost must be re-estimated.**

**Tier 2 — cheap, removes assumptions**

4. **Per-frame re-Arrange cost.** On scroll every pooled row takes new bounds → `UpdateArrange` →
   `InvalidateTransform` recursing all children (~rows x cols widgets per frame). Pass condition is a
   *comparison*, not an absolute: measure one scroll pass with binding active against the same pass with
   the bind body stubbed out, and confirm the arrange/transform overhead is not the dominant term. No
   frame-budget argument — the project forbids reasoning from one.
5. **Confirm the headless NUnit harness runs.** Build-order steps 1–4 and 8 all depend on it.
6. **Skeleton the `ScrollBars` extraction**, per the port table in `03-behaviors.md`. Pass condition:
   driving it from synthetic `(Extent, Viewport, Position)` triples reproduces the same thumb rectangles
   `ScrollViewer` computes for an equivalent content size, with no `Widget` or `Content` reference anywhere
   in the class.
7. **XMMP shim load test.** Confirm `VirtualTable : VirtualTable<object>` actually loads from markup.
   **If it does not, delete the shim** rather than maintain a decorative type.

**Tier 3 — research, not validation**

8. **Read `GridLayout.Measure`'s proportion resolution order** (`Layouts/GridLayout.cs:275+`) and reuse the
   algorithm for mixed `Pixels`/`Auto`/`Part`/`Fill`. We do not use `GridLayout`, but its ordering is
   already correct — do not reinvent it.

## Build order

Steps marked **done** are implemented and covered; the rest are untouched.

1. **done** — `RowVirtualizer`, `UniformExtentMap`, `PrefixSumExtentMap`, window computation. Headless; test immediately.
2. **done** — Filter AST (all seven nodes) + `PredicateVisitor<T>`. Headless; test immediately.
3. **done** — Columns: `TableColumn<T>` / `<T,TValue>`, the four leaves, factories, `SortSpec<T>`, builders, comparers.
   Steps 2 and 3 land together: a clause node holds a column and a column builds clauses, so neither
   compiles without the other. `RowSizing`/`ColumnSizing` came along as value types; their *resolution*
   is still step 7.
4. **done** — `ITableSource<T>` + `InMemoryRowSource<T>` — completes the greedy path end to end before async exists.
5. **done** — `ScrollBars`, ported per `03-behaviors.md`. Touches neither `ScrollViewer` nor `DataGrid`.
6. **done** — `VirtualTable<T>` + `VirtualTableRow`: viewport widget, pool, `InternalMeasure`/`InternalArrange`, the
   bind loop. **First visible render.** Both invariants verified — `Children` immutable on scroll, pool
   rows parented to the clipping viewport. Also added `VirtualTableStyle` plus `Stylesheet.VirtualTableStyles`
   and both skin entries, the `VirtualTable : VirtualTable<object>` shim, the state overlays and the
   mailbox drain. Still absent from the class: selection, header, context menu, column resize, and the
   scroll behaviours of step 10.
7. **done** — Sizing: `RowSizing`/`ColumnSizing`, the one-pass sampler, `ColumnWidths` resolution,
   extent-map selection.
8. **done** — Selection: three modes, shift-range, `TableSelection`, inverted model, `TableSelectionState`,
   pending entries over non-resident rows, click handling and selection painting.
9. **done** — `AsyncRowSource<T>`: block cache, mailbox, query versions, per-block cancellation, LRU,
   debounce, page relocation handling.
10. **done** — Scroll behaviors: quantization, `StickEdges`, anchoring, `ScrollToIndex`, `TryScrollToKey`.
    Wheel, thumb drag and track paging landed early, during manual testing.
11. **done** — Chrome: header outside the clip region, header click-to-sort, context menu, templates,
    events. No "status label" was ever specified beyond this line and nothing in `02-api.md` declares one;
    the state overlays cover user-facing messaging.
12. **done** — Column resize, cribbed from `DataGrid.cs:1611`+. One `Desktop` handler pair serves both
    drag machines rather than two, so there is only one unsubscribe to miss.
13. **done** — TazUO side: `SqliteFilterVisitor<T>` and a virtualized journal window. The window mirrors
    `JournalManager.Entries` into a UI-thread list (the deque is not thread safe and `Add` does not promise
    the UI thread) and keys rows on a new `JournalEntry.Sequence`, since the deque recycles entry objects at
    the history cap. Wrapping message text is **not** covered - see the limitation below.

Steps 1–4 and 8 are fully headless, so roughly half the logic is testable before a graphics device is involved.

## Phasing

**P1** — build-order steps 1–13 above, including column resize and the inverted-selection **data model**.
**All done.**

**P2, done** — header checkbox UI (tri-state rendering, click semantics, unknown-count labelling); column
reorder (header drag affordance and drop indicator); keyboard navigation (arrows, Home/End, PageUp/Down,
type-ahead).

**P2, optional, deferred** — pinned/frozen columns: specced standalone in `06-pinned-columns.md`. Deferred
by choice; nothing asks for it yet and its open behaviours want a real consumer rather than a guess. The
filter pane is deferred the same way, unspecced.

**Deferred, explicitly non-precluded** — grouping / tree.

## Limitations (document these in XMLDocs)

1. **Homogeneous rows only.** Recycling assumes identical cell widget types per row. Heterogeneous rows
   need keyed pools per template (RecyclerView view types). Do not add a custom-row-renderer escape hatch
   without keyed pools, or recycling will bind a text cell into an image column.
2. **No horizontal (column) virtualization.** Out of scope by decision.
3. **`ColumnSizing.Auto` is sampled, not exact.** True size-to-content is O(n).
4. **No row-height estimation.** Uniform or `PerItem` only.
5. **Known count + on-demand + `PerItem` heights is unsupported** — unloaded items cannot supply heights.
   Uniform height is required in that combination. Enforced by the table's layout code, which throws
   `InvalidOperationException` rather than invoking `RowHeightProvider` for a row it cannot supply an item
   for (`03-behaviors.md`).
6. **Client-side column aggregates are impossible** over non-resident rows. Physics, not design. Consumers
   run their own `SUM`/`AVG` query and pass the number in; the footer is then just a label. Row *count* is
   unaffected — that is `TotalCount`.
7. **Inverted selection cannot be enumerated.** `SelectedRows` is partial whenever `IsInverted`, and
   producing even that much walks every loaded row.
8. **XMMP cannot express** generic widgets, polymorphic properties, `Widget`-typed properties, or delegates
   (`RowHeightProvider`, templates, `KeySelector`, `ContextMenuFactory`). Markup names the concrete
   `VirtualTable` shim, where `T = object` boxes value-type rows — moot for reference-type rows and not
   worth designing around.

## Non-goals, with reasons

Recorded so a future session does not helpfully add them.

| Item | Why out | Still achievable? |
|---|---|---|
| Joins / navigation in the filter AST | Ownership boundary | **Yes** — `FetchAsync` joins freely; the consumer flattens into `T` |
| Projection / `SELECT` shaping | Does not apply | **Already yours** — `T` *is* the projection |
| Aggregates as data | Ownership boundary | **Yes** — the source returns aggregated rows and `T` is the aggregate shape |
| Aggregates as a table feature | **Technical** (limitation 6) | Consumer supplies the number |
| Identity map / change tracking / unit of work | Ownership boundary | Yes, outside the table |
| A string query language | **Design refusal** — a DSL needs a parser, and that is where scope dies | The AST is the query representation |
| Grouping / tree | **Deferred, non-precluded** | `RowVirtualizer` exists partly for this: a flattened visible-node list is a different index space over the same extent map |

**The ORM line:** in scope is *boolean predicates over scalar fields of a single entity type*. Seven node
types over one entity's scalars cannot grow into an ORM — there is nowhere for it to go. If a clause type
ever needs a second entity, stop and reconsider rather than adding a node.

## Testing

Headless, no graphics device — cover with NUnit in Myra's existing suite, which runs headless in this
environment: `RowVirtualizer`, both extent maps, window computation, the two index ranges
(`rowCount`/`bindableMax`) including the pad, page-relocation and exhaustion handling, epoch staleness,
block dedup, inverted-selection bookkeeping, the filter AST and `PredicateVisitor<T>`, and comparer
composition for multi-column sort.

Needs a UI harness, therefore not covered: pool rebinding against real widgets, scissor-clipped partial
rows, thumb drag, context-menu capture-by-value, focus-on-recycle, and the sizing sampler.
