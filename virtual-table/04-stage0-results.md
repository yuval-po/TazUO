# Stage 0 — Results

Executed 2026-12-21. **All eight items pass.** No design change is required; the facts in
`01-myra-facts.md` hold under execution.

**The probe file is gone.** It was throwaway validation, and most of it was superseded once the real code
landed: the `ScrollBars` skeleton by `ScrollBarsTests.VerticalGeometryMatchesScrollViewer`, the markup
check by `VirtualTableTests.TheNonGenericShimLoadsFromMarkup`, and probe 4 was a one-off measurement that
cost ~800 ms per run.

What survived is in `src/Myra.Tests/Virtualization/MyraAssumptionsTests.cs`: items 1, 2 and 3, the three
that would force a redesign and that nothing else in the suite covers. They are regression guards for an
upstream merge, not validation any more.

## Tier 1 — redesign if wrong

| # | Item | Verdict | Evidence |
|---|---|---|---|
| 1 | Scissor clips children arranged partially outside the parent | **PASS** | `Probe1` |
| 2 | Hit-testing stops at the clip boundary | **PASS** | `Probe2a/b/c` |
| 3 | `SuppressInvalidateMeasure` truncates the cascade at the table | **PASS** | `Probe3`, `Probe3b` |

### 1 — scissor

Scene: a 200x200 root (`Lime`), a 100x100 `ClipToBounds` panel at (50,50) (`Blue`), holding a 100x60 child
(`Red`) with `Top = -30`, so the child's absolute bounds are (50,20)-(150,80) and 30 px of it sit above the
clipper. Rendered to a `RenderTarget2D` and read back with `GetData`.

| Sample | Pixel | Meaning |
|---|---|---|
| (60, 60) | `R255 G0 B0` | child's visible half rendered |
| (60, 30) | `R0 G255 B0` | child's clipped half did **not** render — root background instead |
| (60, 140) | `R0 G0 B255` | clipper background intact below the child |

`Probe1b` is the negative control: with `MyraEnvironment.DisableClipping = true` the same (60,30) pixel comes
back `R255 G0 B0`. The child does reach that pixel; the scissor is what removes it.

`ScrollUnit.Pixel` stays. Rows are arranged at full natural height and positioned so part falls outside the
clip rect — never resized to force clipping.

### 2 — hit-testing

With the mouse at (60,30) — inside the child's bounds, above the clipper — `overflow.IsMouseInside` is
`false` and so is `clipper.IsMouseInside`. `Probe2b` is the control: the mouse at (60,60) does give
`IsMouseInside == true`, so the scene is wired. `Probe2c` adds a sibling panel over the overflow area and
confirms the sibling takes the mouse while the clipped child does not.

Confirms the mechanism `01-myra-facts.md` names: `ContainsGlobalPoint` tests bounds rather than the scissor
rect, and the ancestor's `ParentContainsMouse = false` is what saves it. **Pool rows must be children of
the clipping viewport widget** — that parenting is the load-bearing part, not an arbitrary choice.

### 3 — invalidation truncation

Chain: `above` → `subject` → `viewport` → `row` → `Label`, each container a `CountingPanel` that counts its
own `InvalidateMeasure` entries. `Desktop` is not instrumented (`InvalidateLayout` is not virtual), so
`above` stands in for the hop the flag is supposed to protect.

| Flag on `subject` | `above` | `subject` | `viewport` | `row` |
|---|---|---|---|---|
| clear | 1 | 1 | 1 | 1 |
| set | **0** | 1 | 1 | 1 |

**Per-scroll baseline: 3 `InvalidateMeasure` hops per cell rebind** (`row` + `viewport` + `subject`), all
below or at the table, none escaping it. `Probe3b` confirms the ratio is exactly linear over 100 rebinds —
100/100/100, no amplification.

So the flag does what the design needs, and the residual is a constant 3 hops per rebound cell, times
columns, times pool rows, per scroll tick.

## Tier 2 — cheap, removes assumptions

| # | Item | Verdict | Evidence |
|---|---|---|---|
| 4 | Per-frame re-Arrange cost is not the dominant term | **PASS** | `Probe4` |
| 5 | Headless NUnit harness runs | **PASS** | 139/139 |
| 6 | `ScrollBars` extraction skeleton | **PASS** | `Probe6` |
| 7 | XMMP shim loads from markup | **PASS** | `Probe7`, `Probe7b` |

### 4 — arrange cost

400 scroll passes over 21 rows x 4 `Label` cells (84 cell widgets), each pass arranging every row at a new
offset. Second round read; first round discarded as JIT-biased.

| Variant | Per pass | Share |
|---|---|---|
| bind + arrange | 968 us | 100% |
| arrange only (bind body stubbed) | 7.5 us | **1%** |

`Arrange` → `UpdateArrange` → `InvalidateTransform` recursion costs ~71 ns per widget and is not the term
that matters. Binding is — specifically `Label.Text` plus the font measurement it forces, ~11.5 us per cell
in a Debug build. Optimisation attention belongs on rebinding, not on arrangement.

Debug build, so the absolute numbers are pessimistic; the ratio is what the probe establishes.

### 5 — harness

`external/Myra/src/Myra.Tests` stands up a real FNA `GraphicsDevice` headless (Vulkan/RADV here) and
supports render-target readback, which is what made probes 1 and 2 executable rather than theoretical.
Build-order steps 1-4 and 8 are unblocked.

The suite reports `TearDown failed for test fixture Myra.Tests.FnaTestsEnvironment:
System.ArgumentNullException` on every run. **Pre-existing** — present on the 126-test baseline before any
probe was added, from `MyraEnvironment.Game = null` in `[OneTimeTearDown]`. It does not fail the run.

### 6 — ScrollBars skeleton

A throwaway skeleton holding only `(Extent, Viewport, Position)` plus the two style images — no `Widget`,
no `Content`, no `Desktop` reference — reproduces `ScrollViewer`'s geometry exactly for a 200x200 viewer
over 1000 px of content, at positions 0, 123 and 800:

| Position | Frame | Positioned thumb | ScrollMaximum |
|---|---|---|---|
| 0 | (183,0,17,200) | (183,0,17,40) | 800 |
| 123 | (183,0,17,200) | (183,24,17,40) | 800 |
| 800 | (183,0,17,200) | (183,160,17,40) | 800 |

The extraction is clean. Mapping for the port:

```
VerticalWidth  = max(VerticalBackground.Size.X, VerticalKnob.Size.X)
VerticalFrame  = (bounds.Right - VerticalWidth, bounds.Top, VerticalWidth, bh)
VerticalThumb  = (bounds.Right - VerticalWidth, bounds.Top, VerticalKnob.Size.X,
                  max(VerticalKnob.Size.Y, bh * bh / Extent))
thumbMaximumY  = max(1, bh - VerticalThumb.Height)
thumb.Y       += Position * thumbMaximumY / (Extent - Viewport)
```

`bh` is the viewer's full height less the horizontal gutter when one is shown. `ScrollViewer` guards
`Extent == 0` and `thumbMaximumY == 0` by substituting 1; keep both — the first is a divide-by-zero, the
second is reached whenever the thumb fills the track.

### 7 — XMMP shim

`ProbeTable<T> : Widget` plus `ProbeTable : ProbeTable<object>` in the test assembly, registered via
`Project.ExtraWidgetAssembliesAndNamespaces`. `<Project><ProbeTable /></Project>` loads and
`project.Root` is a `ProbeTable`, which is also a `ProbeTable<object>`. `Assembly.GetType("ns.ProbeTable")`
resolves the non-generic type, not the generic one — co-existing arities are not ambiguous to the loader.

`Probe7b` confirms the premise from the other side: `typeof(ProbeTable<>).Name` is ``ProbeTable`1`` and
`XElement.Parse` rejects that as an element name, so no markup spelling reaches the open generic.

**Keep the shim.** `VirtualTable : VirtualTable<object>` is markup-loadable.

## Tier 3 — research

### 8 — `GridLayout`'s proportion resolution order

Reuse this ordering for `_columnWidths`; do not reinvent it. Line numbers are
`Graphics2D/UI/Layouts/GridLayout.cs`.

**Measure** (`:275`), producing per-column content widths:

1. Zero every column width (`:317`).
2. `Pixels` → width is the declared value, verbatim (`:366`). A widget whose row *and* column are both
   `Pixels` is **not measured at all** (`:384`).
3. Everything else → measure the widget against `availableSize` (already reduced by total spacing, `:354`)
   and raise the column to the largest measured width, skipping `Pixels` columns (`:407`).
4. `LayoutProcessFixedPart` (`:208`) normalises `Part` columns against each other: take the largest
   measured width among `Part` columns, then set each to `max * Value`. This is a measure-time
   normalisation, **not** the final share.
5. Desired width = sum of column widths + spacing (`:425`).

`Fill` is treated exactly like `Auto` during measure — it keeps its measured content width.

**Arrange** (`:460`), three passes over the real bounds:

1. `availableWidth = bounds.Width - (n-1) * ColumnSpacing`; subtract the measured width of every `Auto` and
   `Pixels` column; accumulate `totalPart += prop.Value` for everything else (`:481`).
2. If `totalPart != 0`, each `Part` column takes `(int)(Value * availableWidth / totalPart)`, and the sum
   taken is subtracted from `availableWidth` (`:505`).
3. The **first** `Fill` column takes all of what remains, then the loop breaks (`:519`).

Three things to decide deliberately rather than inherit:

- **`Fill` pays into `totalPart` but is never paid out of it.** Pass 1's else branch covers `Part` *and*
  `Fill`, and `Proportion._value` defaults to `1.0f` (`Containers/Proportion.cs:49`), so
  `Proportion.Fill.Value == 1`. One `Part(1)` next to one `Fill` therefore splits the space evenly rather
  than `Part` taking its share first. Our `ColumnSizing.Fill()` must either carry `Value = 0` or be
  excluded from the total explicitly — pick one and state it.
- **Only the first `Fill` column is satisfied.** Any further `Fill` column silently stays at its measured
  width.
- **Per-column `(int)` truncation.** Rounding loss accumulates into whatever the `Fill` column receives,
  because it is paid last from the remainder.

## Incidental findings

Not Stage 0 items; surfaced while probing and relevant to later build-order steps.

**`VirtualTableStyle` has no home on `Stylesheet`** — affects build-order steps 6 and 11.
`Widget.SetStyle` → `GetStyle` **throws** when `GetStylesDictionary` returns null
(`Graphics2D/UI/Widget.cs:1426-1432`), and throws again when the dictionary exists but lacks the style name
unless `CanStyleBeNull` is overridden (`:1434-1443`). A styleable widget therefore needs three things, as
`ScrollViewer` has them:

| Piece | Where, for `ScrollViewer` |
|---|---|
| `Dictionary<string, XStyle> XStyles { get; }` | `Styles/Stylesheet.cs:489` |
| `CloneStylesTo` entry | `Styles/Stylesheet.cs:632` |
| An entry in both default skins | `Resources/default_ui_skin.xmms:110`, and the `_2x` variant |

So either add `Stylesheet.VirtualTableStyles` with skin entries, or override `CanStyleBeNull => true` and
accept a null style. The `(Stylesheet, styleName)` ctor pair in `02-api.md` cannot work as written without
one of the two.

`MMLUtility.IsStyleable` (`MML/MMLUtility.cs:8`) keys off the *existence* of a `(Stylesheet, string)` ctor,
not off styleability, so markup will call that ctor regardless — the probe shim only loads because its ctor
deliberately skips `SetStyle`.
