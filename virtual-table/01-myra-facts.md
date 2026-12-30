# Myra Facts — Verified Against Source

Companion to `00-overview.md`. **Do not re-derive these; do not contradict them.**
Paths are relative to `external/Myra/src/Myra/Graphics2D/UI/`, **except `MML/*` and `Properties/*`,
which sit one level up at `external/Myra/src/Myra/`.**

## Layout, render, input

| Fact | Where | Consequence for us |
|---|---|---|
| Render walks `ChildrenCopy` | `Widget.cs:1169` | Pool size caps per-frame render cost |
| Input recursion walks the private `_childrenCopy` **field** (no `UpdateChildren()` call) | `Widget.Input.cs:379-383` | Same bound for input. Note it is the field, not the property |
| Transform invalidation walks `ChildrenCopy` | `Widget.cs:1392` | Same bound again |
| Child search walks `ChildrenCopy` | `Widget.Children.cs:246`, `:276`, `:298` | Same bound again |
| `InvalidateChildren` → `InvalidateMeasure` → `Parent.InvalidateMeasure()` to root → `Desktop.InvalidateLayout()` | `Widget.Children.cs:158`, `Widget.cs:1401-1420` (the `Desktop.InvalidateLayout()` call is at `:1418`) | **`Children` must never mutate during scroll** — it blows the whole ancestor chain's measure cache every tick |
| `OnChildRemoved` sets `Desktop = null; Parent = null` | `Widget.Children.cs:130-131` | Detach/reattach closes context menus and drops focus. The file's own comment at `:79` records this |
| `InvalidateMeasure` checks `SuppressInvalidateMeasure` **before** calling `Parent.InvalidateMeasure()` | `Widget.cs:1403` | Set on the table, it stops the walk **at** the table — the hops below it (cell→row→viewport) still run their own invalidate logic, since the flag is per-instance. Mandatory around the bind loop; Stage 0 measures the residual. Note it is `protected` (`Widget.cs:902`), so a test needs a subclass to set it |
| **`Label.Text` setter calls `InvalidateMeasure()`** | `Simple/Label.cs:77` | **Every cell rebind would otherwise cascade to `Desktop.InvalidateLayout()`.** This is why the line above matters |
| Default `InternalMeasure` / `InternalArrange` delegate to `ChildrenLayout` over `ChildrenCopy` | `Widget.cs:1359`, `:1344` | **Both must be overridden.** With no `ChildrenLayout` assigned the default returns `Point.Zero` (`Widget.cs:1356`), so the table would report zero height — obviously broken rather than subtly wrong, but broken either way |
| `Arrange` (public, takes a `Rectangle`) early-outs when `!_arrangeDirty && _containerBounds == containerBounds` | `Widget.cs:1266` (signature), `:1268` (check) | Rows that do not move cost nothing. **Also why an arrange-only mailbox drain never fires while idle** |
| `Desktop.RenderVisual` calls `widget.Render()` every frame with **no dirty check**, but gated on `Visible` | `Desktop.cs:680` (gate), `:688` (call); `Widget.cs:1053` (second `!Visible` early-out) | `InternalRender` is the only per-frame hook that ignores layout staleness — but it is **not** reached while the table or any ancestor is hidden. The drain lives there; `MaxPendingPages` bounds what accumulates meanwhile |
| `Render` intersects `context.Scissor` with absolute bounds (`:1079`) and early-returns on an empty intersection (`:1081-1086`) | `Widget.cs:1079-1086` | Partial first/last row rendering is free. The row is arranged at **full natural height**, positioned so part falls outside the clip rect. **Never resize a row to force clipping** |
| `ClipToBounds` is a virtual `Widget` property | `Widget.cs:797` | Set on the viewport widget to establish the clip rect |
| `ContainsGlobalPoint` tests `BorderBounds.Contains(localPos)` — bounds, **not** scissor | `Widget.cs:1761` | A half-clipped row's hidden half still hit-tests. Saved only by the ancestor setting `ParentContainsMouse = false` (`Widget.Input.cs:331-341`). **Pool rows must be children of the clipping viewport widget** |
| `IsMouseInside => _localMousePosition != null` | `Widget.Input.cs:37` | What the Stage 0 hit-test probe asserts on |
| `Widget.Render` returns immediately on `!Visible` | `Widget.cs:1053` | **This** is why parking a pool slot with `Visible = false` is free: the row is never rendered, and the bind loop also skips calling `Arrange()` on it. (An earlier revision credited `GridLayout`'s `_visibleWidgets` filtering for this — irrelevant, since neither the viewport nor `VirtualTableRow` is ever given a `ChildrenLayout`.) |
| `GridLayout.Measure` re-resolves proportions over every visible widget, and `Arrange` re-runs `Measure` first | `Layouts/GridLayout.cs:281-286`, `:460`, `:630` | **Never route row internals through `GridLayout`** — per-instance resolution gives O(rows x cols). We borrow only its *ordering algorithm* for mixed Pixels/Auto/Part/Fill |
| `Label` has `Wrap` and `AutoEllipsisMethod`; `IImage` is `Myra.Graphics2D.IImage` as used for scrollbar art | `Simple/Label.cs:103`, `:127`; `Containers/ScrollViewer.cs:129`, `:138`, `:147`, `:156` | Cell truncation is already solved. **Do not build it** |
| Desktop-level drag idiom: override the `Desktop` setter, `-=` old then `+=` new | `Containers/ScrollViewer.cs:290-310` | Needed for thumb drag and column resize. A missing `-=` leaks a live reference to a removed table through `Desktop`'s event. `Widget.cs:1643` and `DataGrid.cs:663` use the same idiom; `DataGrid.cs:1425` solves the same risk via a `TouchUp` unsubscribe instead |
| `ScrollViewer` scrolls by setting `Content.Left/Top` negative, and its `InternalArrange` gives `Content` its own **full measured size** as bounds | `Containers/ScrollViewer.cs:76-100`, and `InternalArrange` ~`:620-700` | **Structurally incompatible with virtualization**, and the decisive reason is the second half: the table would receive its own virtual extent as `ActualBounds` and never learn the true visible pixel height, which is the one input `RowVirtualizer.ComputeWindow` needs |

## XMMP (markup) constraints

| Fact | Where | Consequence |
|---|---|---|
| Element name → type via `pair.Key.GetType(ns + "." + widgetName)` | `MML/LoadContext.cs:367` | **Generic widgets are unloadable** — the CLR name is `` VirtualTable`1 `` and backtick is not a valid XML name character |
| `Activator.CreateInstance(type, stylesheet, styleName)` | `Project.cs:476` | Throws on open generics even if one were resolved |
| Single-object complex property: `ObjectCreator(property.PropertyType, child)` | `MML/LoadContext.cs:258` | **No polymorphic complex properties.** A property typed as an interface or abstract base cannot be instantiated from markup |
| List complex property: item type from `property.PropertyType.GenericTypeArguments[0]` | `MML/LoadContext.cs:220` | The element name inside a list property is decorative and ignored. No polymorphism in lists either |
| `Widget` is **not** abstract | `Widget.cs:48` | A `Widget`-typed property set from markup yields a **bare `Widget`**, never a subclass. Fails quietly, not loudly |
| Real list syntax | `samples/Myra.Samples.AllWidgets/allControls.xmmp` | `<Grid.ColumnsProportions><Proportion Type="Auto" /></Grid.ColumnsProportions>` |

Consequences enacted in the API: `RowSizing` / `ColumnSizing` are concrete discriminated classes rather than
interface hierarchies; `VirtualTable : VirtualTable<object>` exists purely as a markup-loadable shim;
templates, `RowHeightProvider`, `KeySelector` and `ContextMenuFactory` are code-only.

TazUO uses no XMMP today — `find src -name "*.xmmp"` and `grep -rn "Project.LoadFromXml\|Myra.Graphics2D.UI.Project" src/` both return nothing.
Design for markup, do not contort for it. Upstream may move toward WPF-like markup later, which would
lift the polymorphism limit.

## Why this is a new widget, not a DataGrid retrofit

`Data/DataGrid.cs` — 1656 lines, landed upstream in `19aaa181` (2026-07-18, issue #524). It virtualizes
widgets badly and does not virtualize data at all.

| Defect | Where |
|---|---|
| Destroys and reconstructs **every visible cell widget** per scroll tick (`new Label(...)`, `column.CreateWidget(...)`) | `:1140-1215` |
| `StartRow` setter → `Invalidate(false)` → `_lastArrangeSize = null` → defeats `Update()`'s size early-return → full rebuild | `:120`, `:1607`, `:1108` |
| `_grid.Measure(size)` **inside** the per-row loop (measure-until-overflow) → O(rows² x cols) per rebuild | `:1213` |
| `_sourceData = new RowData[_data.Count]` — eager projection of the entire dataset; each `RowData` holds `object[] GridValues`, boxing value types | `:1091`, `:983-1007` |
| `type.GetProperty(...)` per cell per row, **uncached** | `:997` |
| `Property` is mandatory; `CreateWidget` receives only that one property's value and **never sees the row item** | `:992-995` |

Not a defect: `SuppressInvalidateMeasure = true` at `:1125` is the **correct** tool — `Label.Text` forces the
cascade and truncating it at the table is the only fix. We need the same thing.

Also not a defect: scroll churns widgets only. `Invalidate(false)` defaults to `InvalidateLevelData.None`,
so `_sourceData`/`_visualData` survive and sort/filter is not re-run per tick (`:1589-1605`).

Retrofit was rejected because each required capability breaks a different **public** API:

| Capability | Breaks | Where |
|---|---|---|
| Row-aware cells | `CreateWidget(object value, …)` — the column never receives the row item | `Data/DataGridColumnBase.cs:149` |
| Fetch-more | `IList Data` + eager `_sourceData` projection | `DataGrid.cs:554`, `:1091` |
| Pixel scrolling | `StartRow`-as-index and all index-proportional thumb math | `DataGrid.cs:1238`, `:1329`, `:1382`, `:1444` |

A bounded DataGrid perf fix (pool + rebind, keeping row-snapped scrolling, ~250 lines) is viable and
**explicitly out of scope here**. Do not bundle it.

## The rebind mechanism — why the mailbox drain works

Load-bearing and non-obvious: Myra has **two independent invalidation systems**, and the drain depends on
the local one, not the global one.

| Step | Where | Behavior |
|---|---|---|
| `InvalidateArrange()` sets `_arrangeDirty = true` and **nothing else** | `Widget.cs:1366-1369` | Purely local. Unlike `InvalidateMeasure`, it never walks to `Parent` and never calls `Desktop.InvalidateLayout()` |
| `Desktop.UpdateLayout()` gates on its own `_layoutDirty` | `Desktop.cs:891` | `InvalidateArrange` never touches `_layoutDirty`, so this path is **irrelevant** to the drain |
| **`Widget.Render()` calls `UpdateArrange()` on itself before `InternalRender()`** | **`Widget.cs:1068`** (call), `:1133` (`InternalRender`) | This is the actual trigger. Every visible widget self-checks its local `_arrangeDirty` every frame |

So calling `InvalidateArrange()` from inside `InternalRender` is sufficient: the next frame's `Render`
re-arranges this widget before rendering it. **Do not "simplify" the drain by calling `InvalidateMeasure()`
instead** — that would walk to the root and defeat the entire `SuppressInvalidateMeasure` discipline. And
do not move the drain out of `InternalRender` without re-deriving this trace.

## Claims resting on absence of a mechanism

These are true but are **not** supported by any citation above — they hold because the mechanism does not
exist, which is weaker evidence than a cited line:

- **Delegate-typed properties cannot be set from markup.** `MML/LoadContext.cs` has no `Delegate` or
  `Func<>` handling at all (`grep -n "Delegate\|Func<" MML/LoadContext.cs` returns nothing). So
  `RowHeightProvider`, the templates, `KeySelector` and `ContextMenuFactory` are code-only.
- **`Desktop.ShowContextMenu(menu, position)`** is used by the design but has no verified citation here.
  Confirm it before relying on the exact signature.
