# API — Single Source of Truth

**Every type in the design is declared here and nowhere else.** `03-behaviors.md` references these by name
and never redeclares one. If prose anywhere disagrees with this file, this file wins.

Namespace: `Myra.Graphics2D.UI.Virtualization`. All files `#nullable enable`.

Naming rule: **`Row*`** for per-row things, **`Table*`** for table-wide things.

## Widget hierarchy

```csharp
public class VirtualTable<T> : Widget
public class VirtualTable    : VirtualTable<object>   // XMMP shim; no backtick in the name
```

**There is no non-generic base class.** An earlier revision had one; it produced four separate
private-field access violations, required two abstract seams, and bought nothing — `VirtualTable :
VirtualTable<object>` is legal C# on its own, because a non-generic class may derive from a *constructed*
generic type. The shim needs `VirtualTable<T>` to exist, not a base.

```csharp
public class VirtualTable<T> : Widget
{
    public VirtualTable(Stylesheet stylesheet, string styleName = Stylesheet.DefaultStyleName);
    public VirtualTable(string styleName = Stylesheet.DefaultStyleName);

    // ---- Data ----
    public ITableSource<T>? Source { get; set; }

    // ---- Columns ----
    public ObservableCollection<TableColumn<T>> Columns { get; }

    // ---- Query. Mutating either bumps QueryVersion, clears selection, scrolls to top. ----
    public FilterClause<T>?                     Filter { get; set; }
    public ObservableCollection<SortSpec<T>>    Sort   { get; }

    /// Monotonic counter, not a timestamp. Bumped on any Filter/Sort/Source/Refresh change.
    /// Stamped onto every outgoing TableQuery; pages carrying a stale value are dropped at drain.
    public long QueryVersion { get; }

    // ---- Sizing ----
    public RowSizing     RowSizing         { get; set; } = RowSizing.Auto();
    public Func<T, int>? RowHeightProvider { get; set; }   // required by RowSizing.PerItem()

    // ---- Scrolling ----
    public ScrollUnit ScrollUnit      { get; set; } = ScrollUnit.Pixel;
    public StickEdges StickEdges      { get; set; } = StickEdges.None;
    public bool       IsSticking      { get; set; }
    public int        StickThresholdPx{ get; set; } = 4;    // "at the edge" tolerance
    public int        Overscan        { get; set; } = 2;
    public int        ScrollOffset    { get; }

    public int  ScrollMultiplier { get; set; } = 10;   // wheel step, forwarded to ScrollBars
    public IImage? HorizontalScrollBackground { get; set; }
    public IImage? HorizontalScrollKnob       { get; set; }
    public IImage? VerticalScrollBackground   { get; set; }
    public IImage? VerticalScrollKnob         { get; set; }

    public void ScrollToIndex(int index);
    public void ScrollToStart();
    public void ScrollToEnd();
    public bool TryScrollToKey(object key);

    // ---- Selection ----
    public TableSelectionMode TableSelectionMode { get; set; } = TableSelectionMode.Single;

    public TableSelection                Selection     { get; }
    public IReadOnlyList<SelectedRow<T>> SelectedRows  { get; }   // partial when Selection.IsInverted
    public IEnumerable<T>                SelectedItems { get; }   // loaded rows only
    public TableSelectionState           State         { get; }

    public void SelectAll();
    public void ClearSelection();
    public void Select(int index);
    public void Deselect(int index);
    public void SelectRange(int fromIndex, int toIndex);

    // ---- Chrome ----
    public bool ShowHeader       { get; set; } = true;
    public bool ResizableColumns { get; set; } = true;

    /// Whole-table states only — none of these participate in the bind loop. Null renders nothing
    /// (blank viewport), which is a legitimate choice for a table that should stay silent.
    /// Invoked once per state entry and held in _stateOverlay, not re-invoked per frame.
    public Func<Widget>? EmptyTemplate   { get; set; }
    public Func<Widget>? LoadingTemplate { get; set; }
    public Func<Widget>? ErrorTemplate   { get; set; }

    public Func<IReadOnlyList<SelectedRow<T>>, Widget>? ContextMenuFactory { get; set; }
    public ContextMenuSelectionMode ContextMenuSelection { get; set; } = ContextMenuSelectionMode.UseSelection;

    /// Non-null when a fetch for a **visible** row faulted. A prefetch/overscan failure does not set
    /// this — see 03-behaviors.md. Cleared by Refresh() or a query change.
    public Exception? LastError { get; }

    /// Bumps QueryVersion, clears selection and LastError, flushes the source cache, scrolls to top,
    /// re-fetches. This is the table-level entry point; it calls Source.Refresh() internally.
    public void Refresh();

    // ---- Events ----
    public event EventHandler<RowsChangedEventArgs>? RowsAppended;
    public event EventHandler? RowsLoaded;
    public event EventHandler? SortChanged;
    public event EventHandler? FilterChanged;
    public event EventHandler? SelectionChanged;
    public event EventHandler? ScrollPositionChanged;
    public event EventHandler<TableErrorEventArgs>? FetchFailed;

    // ---- Myra overrides ----
    protected override Point InternalMeasure(Point availableSize);
    protected override void  InternalArrange();
    public    override void  InternalRender(RenderContext context);
    public    override void  OnTouchDown(TouchEventArgs args);   // click / ctrl-click / shift-click select
    public    override Desktop Desktop { get; internal set; }    // subscribe/unsubscribe drag + RowsAvailable

    // Styling. Myra pairs a (Stylesheet, styleName) ctor with these two — see ScrollViewer.cs:534
    // and Widget.cs:1524. Without them the stylesheet argument does nothing.
    protected override void ApplyStyle(WidgetStyle style);
    internal  override IDictionary GetStylesDictionary(Stylesheet stylesheet);

    // P2 only — keyboard navigation is not part of P1 (see 00-overview.md phasing).
    // public override void OnKeyDown(Keys key);

    // ---- Internal state (protected only where a subclass legitimately needs it) ----
    private readonly List<VirtualTableRow> _pool = new();
    private int[] _columnWidths = Array.Empty<int>();
    private readonly RowVirtualizer _virtualizer = new();   // owns the ONLY IRowExtentMap instance
    private readonly ScrollBars _scrollBars = new();
    private Widget _viewport = null!;          // ClipToBounds = true; pool rows parent HERE
    private Widget? _header;
    private Widget? _stateOverlay;             // holds the Empty/Loading/Error template widget
    private volatile bool _pagesPending;       // set from any thread by OnRowsAvailable

    // Selection state
    private bool _inverted;
    private readonly HashSet<object> _selectionKeys = new();
    private int _rangeAnchor = -1;                              // last non-shift click
    private readonly List<(int From, int To)> _pendingRanges = new();
}
```

`VirtualTable<T>` is not abstract and declares no abstract members — there is no seam to get wrong.

**There is exactly one extent map**, owned by `RowVirtualizer.ExtentMap`. The table never holds a second
reference — an earlier revision had both and never said they must be the same instance.

Selection is automatic, not a user choice: `RowSizing.Auto`/`Pixels` install a `UniformExtentMap`;
`RowSizing.PerItem` installs a `PrefixSumExtentMap`. Assigning `RowSizing` replaces the map. Before the
first sampling pass the uniform map is seeded with the stylesheet's default row height, never 0 — a zero
`MinRowHeight` would divide by zero in the pad formula (`03-behaviors.md`).

**Teardown** happens in the `Desktop` setter when the new value is null: cancel in-flight fetches via
`Source`, unsubscribe `RowsAvailable`, unsubscribe `Desktop.TouchMoved`/`TouchUp`. See `01-myra-facts.md`
for the unsubscribe idiom and why a missed `-=` leaks the table.

## The row widget

```csharp
/// One pooled row. Non-generic: holds cells and widths, never data.
/// Reused across many row indices; never constructed per scroll tick.
public class VirtualTableRow : Widget
{
    public int RowIndex { get; internal set; } = -1;        // -1 when parked

    /// Replaces the cell array. Called at pool construction and whenever Columns changes shape.
    internal void BuildCells(Widget[] cells);

    /// Points the row at the table's shared width array. Not copied — the table mutates it in place
    /// each layout pass and the row reads whatever is current.
    internal void AttachColumnWidths(int[] sharedWidths);

    internal Widget GetCell(int columnIndex);
    internal int    CellCount { get; }

    /// Per-cell measured sizes from the last Measure, for the one-pass sampler.
    internal IReadOnlyList<Point> LastCellSizes { get; }

    protected override Point InternalMeasure(Point availableSize);   // max cell height x sum of widths
    protected override void  InternalArrange();                      // slices the shared width array
}
```

## Columns

```csharp
public abstract class TableColumn<T>
{
    protected TableColumn(string header, ColumnSizing? sizing, string? remoteKey);

    public string        Header    { get; set; }
    public string?       RemoteKey { get; set; }   // remote/SQL column name; null = in-memory only
    public ColumnSizing  Sizing    { get; set; }

    public abstract Widget CreateCell();                  // once, per pool slot
    public abstract void   Bind(Widget cell, T item);     // per rebind — receives T, not one property
    public abstract void   BindPlaceholder(Widget cell);  // row not resident

    /// Null when the column cannot be ordered (ImageColumn). Keeps SortSpec<T> free of TValue.
    public abstract IComparer<T>? CreateComparer(bool descending);
}

/// Adds a typed accessor plus sort/filter builders. Abstract — leaves supply the cell widgets.
/// TValue is deliberately UNCONSTRAINED. An `IComparable<TValue>` constraint would make nullable
/// value types impossible — CS0313, "Nullable types can not satisfy any interface constraints" — and
/// nullable INT/DATETIME columns are the norm for a SQL-backed table. Ordering uses
/// Comparer<TValue>.Default, which handles Nullable<T> correctly and throws at runtime only for
/// genuinely incomparable types. Same choice List<T>.Sort makes.
public abstract class TableColumn<T, TValue> : TableColumn<T>
{
    protected TableColumn(string header, Func<T, TValue> accessor,
                          ColumnSizing? sizing, string? remoteKey);

    public Func<T, TValue> Accessor { get; }

    public override IComparer<T>? CreateComparer(bool descending);   // built from Accessor

    public SortSpec<T> Ascending();
    public SortSpec<T> Descending();

    /// Virtual: a text column overrides both so that string equality answers to a StringComparison,
    /// which EqualityComparer<string>.Default cannot express.
    public virtual FilterClause<T> Equal(TValue value);
    public virtual FilterClause<T> NotEqual(TValue value);
    public FilterClause<T> Less(TValue value);
    public FilterClause<T> LessOrEqual(TValue value);
    public FilterClause<T> Greater(TValue value);
    public FilterClause<T> GreaterOrEqual(TValue value);
    public FilterClause<T> Between(TValue low, TValue high);   // sugar for >= low & <= high
    public FilterClause<T> In(params TValue[] values);
    public FilterClause<T> IsNull();
    public FilterClause<T> IsNotNull();
}

public sealed class TextColumn<T> : TableColumn<T, string>
{
    public TextColumn(string header, Func<T, string> accessor,
                      ColumnSizing? sizing = null, string? remoteKey = null,
                      StringComparison comparison = StringComparison.OrdinalIgnoreCase);

    /// Default for this column's text tests. Resolved into the clause at construction, so a clause
    /// never depends on this afterwards.
    public StringComparison Comparison { get; set; }

    public FilterClause<T> Contains(string value,   StringComparison? comparison = null);
    public FilterClause<T> StartsWith(string value, StringComparison? comparison = null);
    public FilterClause<T> EndsWith(string value,   StringComparison? comparison = null);

    // Equality folds into the inherited name rather than sitting beside it under a second one.
    public override FilterClause<T> Equal(string value);                  // uses Comparison
    public override FilterClause<T> NotEqual(string value);               // !Equal(value)
    public          FilterClause<T> Equal(string value,    StringComparison comparison);
    public          FilterClause<T> NotEqual(string value, StringComparison comparison);

    public override Widget CreateCell();              // Label { Wrap = false, AutoEllipsisMethod = ... }
    public override void   Bind(Widget cell, T item);
    public override void   BindPlaceholder(Widget cell);
}

public sealed class BoolColumn<T> : TableColumn<T, bool>
{
    public BoolColumn(string header, Func<T, bool> accessor,
                      ColumnSizing? sizing = null, string? remoteKey = null);

    public FilterClause<T> IsTrue();
    public FilterClause<T> IsFalse();

    public override Widget CreateCell();
    public override void   Bind(Widget cell, T item);
    public override void   BindPlaceholder(Widget cell);
}

public sealed class NumberColumn<T, TValue> : TableColumn<T, TValue>
{
    public NumberColumn(string header, Func<T, TValue> accessor,
                        ColumnSizing? sizing = null, string? remoteKey = null, string? format = null);

    public string? Format { get; set; }               // e.g. "{0:N0}"

    public override Widget CreateCell();
    public override void   Bind(Widget cell, T item);
    public override void   BindPlaceholder(Widget cell);
}

/// Image cells have no ordering, so this derives from the non-generic base — no sort/filter builders.
public sealed class ImageColumn<T> : TableColumn<T>
{
    public ImageColumn(string header, Func<T, IImage?> accessor, ColumnSizing? sizing = null);

    public Func<T, IImage?> ImageAccessor { get; }

    public override Widget        CreateCell();                       // Myra Image widget
    public override void          Bind(Widget cell, T item);
    public override void          BindPlaceholder(Widget cell);
    public override IComparer<T>? CreateComparer(bool descending);    // always null
}

/// Factories on a non-generic holder so type inference works at call sites.
public static class TableColumn
{
    public static TextColumn<T>          Text<T>  (string header, Func<T,string> accessor,
                                                   ColumnSizing? sizing = null, string? remoteKey = null);
    public static BoolColumn<T>          Bool<T>  (string header, Func<T,bool> accessor,
                                                   ColumnSizing? sizing = null, string? remoteKey = null);
    public static NumberColumn<T,TValue> Number<T,TValue>(string header, Func<T,TValue> accessor,
                                                   ColumnSizing? sizing = null, string? remoteKey = null,
                                                   string? format = null);
    public static ImageColumn<T>         Image<T> (string header, Func<T,IImage?> accessor,
                                                   ColumnSizing? sizing = null);
}
```

`IImage` is `Myra.Graphics2D.IImage` — the same type `ScrollViewer` uses for its scrollbar art
(`Containers/ScrollViewer.cs:129`). A `StringComparison?` of `null` on a builder means "use
`TextColumn<T>.Comparison`", and is resolved to a concrete value before the clause is constructed.

## Sizing

Concrete discriminated classes with factories as the intended construction path, because markup cannot
instantiate interfaces or abstract bases (`01-myra-facts.md`). Public parameterless constructors and
settable properties exist solely for the XMMP path.

```csharp
public enum RowSizingType { Auto, Pixels, PerItem }

public sealed class RowSizing
{
    public RowSizingType Type  { get; set; }
    public int           Value { get; set; }   // Pixels: height | Auto: sample count (0 = one page)

    public RowSizing() { }

    public static RowSizing Auto(int sampleCount = 0);
    public static RowSizing Pixels(int height);
    public static RowSizing PerItem();         // requires VirtualTable<T>.RowHeightProvider
}

public enum ColumnSizingType { Auto, Pixels, Part, Fill }

/// Deliberately does NOT wrap Myra's Proportion. Part/Fill are re-declared so resolution order is ours
/// and column sizing carries no dependency on GridLayout's model.
public sealed class ColumnSizing
{
    public ColumnSizingType Type  { get; set; }
    public float            Value { get; set; }   // Pixels: width | Part: share | Auto: sample count

    public ColumnSizing() { }

    public static ColumnSizing Auto(int sampleCount = 0);
    public static ColumnSizing Pixels(int width);
    public static ColumnSizing Part(float share);
    public static ColumnSizing Fill();
}
```

## Data source

```csharp
/// What the table wants. Offset/Limit are advisory — the source may widen for prefetch.
/// Offset and Limit are non-negative by invariant; int rather than uint because prefetch widening
/// computes Offset - n, and unsigned underflow would wrap to ~4 billion instead of failing loudly.
public readonly struct TableQuery<T>
{
    public TableQuery(int offset, int limit, FilterClause<T>? filter,
                      IReadOnlyList<SortSpec<T>> sorts, long version);

    public int                        Offset  { get; }
    public int                        Limit   { get; }
    public FilterClause<T>?           Filter  { get; }   // null = unfiltered
    public IReadOnlyList<SortSpec<T>> Sorts   { get; }
    public long                       Version { get; }   // monotonic counter, not a timestamp
}

public readonly struct RowPage<T>
{
    public RowPage(int start, T[] rows, int? totalCount, bool isExhausted, long version);

    /// Failure result. Rows empty, TotalCount null, IsExhausted false, Error set.
    /// Start is the offset that was requested, so the table knows which block failed.
    private RowPage(int start, Exception error, long version);
    public static RowPage<T> Failure(int start, Exception error, long version);

    /// Authoritative index of Rows[0]. MAY DIFFER from the requested Offset — see 03-behaviors.md.
    public int        Start       { get; }
    public T[]        Rows        { get; }
    public int?       TotalCount  { get; }   // null = unknown; may be supplied on a later page
    public bool       IsExhausted { get; }   // no rows exist past Start + Rows.Length
    public long       Version     { get; }
    public Exception? Error       { get; }   // non-null = this fetch faulted
}

public interface ITableSource<T>
{
    int    LoadedCount { get; }
    int?   TotalCount  { get; }                      // null = unknown
    bool   IsExhausted { get; }

    bool    TryGetRow(int index, out T item);        // false = not resident
    object? GetKey(int index);                       // null for rows never loaded
    bool    TryGetIndexOf(object key, out int index); // false is always a valid answer

    /// The table states what it wants on screen. The SOURCE owns how that is satisfied: page size,
    /// block alignment, dedup of in-flight requests, prefetch widening, cache lookup, cancellation.
    /// Fire-and-forget; results arrive via the mailbox. A query whose Version differs from the last
    /// one seen cancels in-flight work and flushes the cache before fetching.
    /// Precedent: Qt QAbstractItemModel.fetchMore, UIKit prefetchRowsAt, Android Paging 3.
    void   EnsureRows(TableQuery<T> query);

    bool   TryDequeuePage(out RowPage<T> page);      // source-owned mailbox; table drains in a loop

    event  EventHandler? RowsAvailable;              // "drain me" only; may fire on any thread
    void   Refresh();                                // flush cache, cancel in flight, re-fetch
    void   CancelAll();                              // teardown
}

public class InMemoryRowSource<T> : ITableSource<T>
{
    public InMemoryRowSource(IList<T> items);

    public Func<T, object> KeySelector { get; set; }   // default: static x => x (reference equality)
    public Func<T, bool>?  Predicate   { get; set; }   // in-memory-only, ANDed with query Filter

    public int  LoadedCount { get; }
    public int? TotalCount  { get; }                   // always known
    public bool IsExhausted => true;

    public bool    TryGetRow(int index, out T item);   // always true for 0 <= index < LoadedCount
    public object? GetKey(int index);
    public bool    TryGetIndexOf(object key, out int index);
    public void    EnsureRows(TableQuery<T> query);    // applies filter+sort if Version changed; no I/O
    public bool    TryDequeuePage(out RowPage<T> page);  // always false — nothing is ever asynchronous
    public event   EventHandler? RowsAvailable;        // never raised
    public void    Refresh();
    public void    CancelAll();                        // no-op
}

public abstract class AsyncRowSource<T> : ITableSource<T>
{
    public int      PageSize        { get; set; } = 50;   // fixed; never auto-adjusted
    public int      PrefetchBlocks  { get; set; } = 1;
    public int      MaxCachedPages  { get; set; } = 8;    // LRU over row payloads, never over keys
    public int      MaxPendingPages { get; set; } = 32;   // mailbox bound; see 03-behaviors.md
    public TimeSpan FetchDebounce   { get; set; } = TimeSpan.Zero;   // opt-in

    /// Consumer implements only this. Return RowPage<T>.Failure(ex, query.Version) or let it throw —
    /// the base converts a faulted task into a Failure page.
    protected abstract Task<RowPage<T>> FetchAsync(TableQuery<T> query, CancellationToken ct);

    /// Key for a resident row. Named distinctly from GetKey(int) because for T = int the two would
    /// otherwise collide into identical signatures with different accessibility.
    protected abstract object GetKeyForItem(T item);

    public int  LoadedCount { get; }
    public int? TotalCount  { get; }
    public bool IsExhausted { get; }

    public bool    TryGetRow(int index, out T item);
    public object? GetKey(int index);                  // from the key cache; see 03-behaviors.md
    public bool    TryGetIndexOf(object key, out int index);   // false unless the row has been loaded
    public void    EnsureRows(TableQuery<T> query);    // range -> blocks -> dedup -> FetchAsync -> mailbox
    public bool    TryDequeuePage(out RowPage<T> page);
    public event   EventHandler? RowsAvailable;
    public void    Refresh();
    public void    CancelAll();
}
```

## Filter

Closed set of seven node types. Adding one must break every visitor at compile time.

```csharp
public enum CompareOp { Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual }
public enum TextOp    { Contains, StartsWith, EndsWith, Equals }

public abstract class FilterClause<T>
{
    public abstract void Accept(IFilterVisitor<T> visitor);

    /// Flattens when either side is already the same n-ary node: a & b & c is one AndClause of three.
    public static FilterClause<T> operator &(FilterClause<T> a, FilterClause<T> b);
    public static FilterClause<T> operator |(FilterClause<T> a, FilterClause<T> b);
    public static FilterClause<T> operator !(FilterClause<T> f);
}

public sealed class AndClause<T> : FilterClause<T>
{
    public AndClause(IReadOnlyList<FilterClause<T>> children);
    public IReadOnlyList<FilterClause<T>> Children { get; }
    public override void Accept(IFilterVisitor<T> visitor);
}

public sealed class OrClause<T> : FilterClause<T>
{
    public OrClause(IReadOnlyList<FilterClause<T>> children);
    public IReadOnlyList<FilterClause<T>> Children { get; }
    public override void Accept(IFilterVisitor<T> visitor);
}

public sealed class NotClause<T> : FilterClause<T>
{
    public NotClause(FilterClause<T> inner);
    public FilterClause<T> Inner { get; }
    public override void Accept(IFilterVisitor<T> visitor);
}

public sealed class CompareClause<T, TValue> : FilterClause<T>
{
    public CompareClause(TableColumn<T, TValue> column, CompareOp op, TValue value);
    public TableColumn<T, TValue> Column { get; }
    public CompareOp              Op     { get; }
    public TValue                 Value  { get; }
    public override void Accept(IFilterVisitor<T> visitor);
}

public sealed class TextClause<T> : FilterClause<T>
{
    public TextClause(TextColumn<T> column, TextOp op, string value, StringComparison comparison);
    public TextColumn<T>    Column     { get; }
    public TextOp           Op         { get; }
    public string           Value      { get; }
    public StringComparison Comparison { get; }   // concrete: a clause is self-describing
    public override void Accept(IFilterVisitor<T> visitor);
}

public sealed class InClause<T, TValue> : FilterClause<T>
{
    public InClause(TableColumn<T, TValue> column, IReadOnlyList<TValue> values);
    public TableColumn<T, TValue> Column { get; }
    public IReadOnlyList<TValue>  Values { get; }
    public override void Accept(IFilterVisitor<T> visitor);
}

public sealed class NullClause<T, TValue> : FilterClause<T>
{
    public NullClause(TableColumn<T, TValue> column, bool isNull);
    public TableColumn<T, TValue> Column { get; }
    public bool                   IsNull { get; }   // false = IsNotNull
    public override void Accept(IFilterVisitor<T> visitor);
}

/// Generic METHODS keep TValue typed end to end. No value is ever boxed into object.
public interface IFilterVisitor<T>
{
    void VisitAnd(IReadOnlyList<FilterClause<T>> children);
    void VisitOr (IReadOnlyList<FilterClause<T>> children);
    void VisitNot(FilterClause<T> inner);

    void VisitCompare<TValue>(TableColumn<T, TValue> column, CompareOp op, TValue value);
    void VisitText(TextColumn<T> column, TextOp op, string value, StringComparison comparison);
    void VisitIn<TValue>(TableColumn<T, TValue> column, IReadOnlyList<TValue> values);
    void VisitNull<TValue>(TableColumn<T, TValue> column, bool isNull);
}

/// Ships in Myra. No dependencies.
/// Visit methods return void, so the instance accumulates compiled predicates on an internal stack;
/// Compile runs one instance over the tree and pops the single remaining result.
public sealed class PredicateVisitor<T> : IFilterVisitor<T>
{
    public PredicateVisitor();

    public static Func<T, bool> Compile(FilterClause<T> clause);

    public void VisitAnd(IReadOnlyList<FilterClause<T>> children);
    public void VisitOr (IReadOnlyList<FilterClause<T>> children);
    public void VisitNot(FilterClause<T> inner);
    public void VisitCompare<TValue>(TableColumn<T, TValue> column, CompareOp op, TValue value);
    public void VisitText(TextColumn<T> column, TextOp op, string value, StringComparison comparison);
    public void VisitIn<TValue>(TableColumn<T, TValue> column, IReadOnlyList<TValue> values);
    public void VisitNull<TValue>(TableColumn<T, TValue> column, bool isNull);
}
```

A SQL-emitting visitor is **TazUO-side**: `SqliteFilterVisitor<T> : IFilterVisitor<T>`, producing a
parameterised `WHERE` fragment plus an argument array. See `00-overview.md` for why it is not here.

## Sort

```csharp
public readonly struct SortSpec<T>
{
    public SortSpec(TableColumn<T> column, bool descending);
    public TableColumn<T> Column     { get; }
    public bool           Descending { get; }
}
```

`InMemoryRowSource<T>` composes `Column.CreateComparer(Descending)` across the list; a column returning
null is skipped. Remote sources read `Column.RemoteKey`. Neither needs `Accessor`, which is why
`SortSpec<T>` holds the non-generic base.

## Selection

```csharp
// Named Table* because Myra.Graphics2D.UI already has a SelectionMode { Single, Multiple } and
// Virtualization is a nested namespace, so the bare names collide for any consumer importing both.
public enum TableSelectionMode       { None, Single, Multi }
public enum TableSelectionState      { None, Some, All }
public enum ContextMenuSelectionMode { UseSelection, CollapseToRow }

/// THE RULE. Complete, O(1), always valid — including over millions of non-resident rows.
/// Immutable snapshot; mutate through VirtualTable<T>.
public sealed class TableSelection
{
    public TableSelection(bool isInverted, IReadOnlyCollection<object> keys, int? count,
                          object? scope, object? scopeSort);

    public bool IsInverted { get; }                     // false: Keys included. true: Keys excluded
    public IReadOnlyCollection<object> Keys { get; }
    public int? Count { get; }                          // null when inverted and TotalCount unknown

    public object? Scope     { get; }                   // FilterClause<T> active when taken
    public object? ScopeSort { get; }                   // SortSpec<T>[] active when taken
}

/// ONE MATERIALIZED ROW. Enumerable only for rows we hold a key for.
public readonly struct SelectedRow<T>
{
    public SelectedRow(int index, object? key, bool isLoaded, T? item);

    public int     Index    { get; }
    public object? Key      { get; }   // null when the row has never been loaded
    public bool    IsLoaded { get; }
    public T?      Item     { get; }   // default when !IsLoaded
}
```

`Scope`/`ScopeSort` are typed `object?` because `TableSelection` is non-generic — cast to
`FilterClause<T>` / `SortSpec<T>[]`. Non-generic so a selection can cross boundaries that do not know `T`.

## Templates and events

```csharp
public class VirtualTableStyle : WidgetStyle
{
    public ScrollViewerStyle? ScrollStyle   { get; set; }   // feeds ScrollBars.ApplyStyle
    public LabelStyle?        HeaderStyle   { get; set; }
    public LabelStyle?        TextCellStyle { get; set; }
    public IBrush?            SelectionBackground      { get; set; }
    public IBrush?            SelectionHoverBackground { get; set; }
    public IBrush?            AlternateRowBackground   { get; set; }
    public IBrush?            RowHoverBackground       { get; set; }
    public IBrush?            HeaderBackground         { get; set; }
    public IBrush?            OverlayBackground        { get; set; }   // behind empty/loading/error
    public IBrush?            BusyBackground           { get; set; }   // scrim over stale rows
    public int                DefaultRowHeight         { get; set; }   // seeds UniformExtentMap
}

public static class TableTemplates
{
    public static Func<Widget> Text(string message);   // a styled, centred Label
}
```

`VirtualTableStyle` needs a home on `Stylesheet`, **decided: add a dedicated one**, matching
`ScrollViewer` in all three places — otherwise the `(Stylesheet, styleName)` ctor throws out of
`Widget.GetStyle`, which rejects a null styles dictionary (`Graphics2D/UI/Widget.cs:1426`) and a missing
style name alike. Build-order step 6 adds:

| Piece | Mirror of |
|---|---|
| `Dictionary<string, VirtualTableStyle> VirtualTableStyles { get; }` | `Styles/Stylesheet.cs:489` |
| a `CloneStylesTo` entry | `Styles/Stylesheet.cs:632` |
| a `<VirtualTableStyles>` block in both default skins | `Resources/default_ui_skin.xmms:110` and the `_2x` variant |

```csharp
public sealed class RowsChangedEventArgs : EventArgs
{
    public RowsChangedEventArgs(int start, int count);
    public int Start { get; }
    public int Count { get; }
}

public sealed class TableErrorEventArgs : EventArgs
{
    public TableErrorEventArgs(Exception error);
    public Exception Error { get; }
}
```

All row-level behavior is a **table-level event carrying an index or key**, never a per-row delegate — a
per-row closure would allocate on every rebind.

## Scrolling and virtualization

```csharp
public enum ScrollUnit { Pixel, Row }           // WPF's physical vs logical scrolling
public enum StickEdges { None, Start, End, Both }

public interface IRowExtentMap
{
    int Count  { get; }                 // rows currently mapped
    int Extent { get; }                 // total scrollable height, px
    int OffsetOf(int index);
    int IndexAt(int offset);

    /// The only mutator. Both impls grow or shrink to rowCount; PrefixSumExtentMap extends its prefix
    /// array lazily, pulling each height from the Func<int,int> it was constructed with.
    void SetRowCount(int rowCount);

    /// Smallest row height the map can produce. Used to over-provision the pool so a scroll into
    /// shorter rows never needs more slots than exist. Uniform: the row height.
    int MinRowHeight { get; }
}

/// offset = index * rowHeight. O(1) both directions, no storage.
public sealed class UniformExtentMap : IRowExtentMap
{
    public UniformExtentMap(int rowHeight);
    public int RowHeight { get; set; }   // re-sampling updates this; SetRowCount re-derives Extent

    public int  Count { get; }
    public int  Extent { get; }
    public int  MinRowHeight { get; }
    public int  OffsetOf(int index);
    public int  IndexAt(int offset);
    public void SetRowCount(int rowCount);
}

/// Prefix sums over per-row heights. O(1) amortised append, O(log n) IndexAt, O(n) storage
/// (~1.6 MB per 400k rows) — which is why UniformExtentMap exists as a separate impl.
public sealed class PrefixSumExtentMap : IRowExtentMap
{
    public PrefixSumExtentMap(Func<int, int> heightOfRow, int minRowHeight);

    public int  Count { get; }
    public int  Extent { get; }
    public int  MinRowHeight { get; }
    public int  OffsetOf(int index);
    public int  IndexAt(int offset);
    public void SetRowCount(int rowCount);
}

/// Index-and-pixel math only. Holds no data, no source reference, no request state.
public sealed class RowVirtualizer
{
    public IRowExtentMap? ExtentMap   { get; set; }
    public int            ScrollOffset { get; set; }

    /// Returns the window INCLUSIVE OF OVERSCAN. The caller does not add overscan again.
    public void ComputeWindow(int viewportHeight, int overscan, int bindableMax,
                              out int firstIndex, out int lastIndex);

    /// Pool slots needed for a viewport, using MinRowHeight so variable heights cannot overflow it.
    public int RequiredPoolSize(int viewportHeight, int overscan);

    public int QuantizeOffset(int rawOffset, ScrollUnit unit);

    /// Confines to [0, Extent - viewportHeight], and to 0 when the extent fits the viewport.
    /// Row-boundary snapping belongs to QuantizeOffset, not here.
    public int ClampOffset(int rawOffset, int viewportHeight);
}

/// Standalone. Does NOT seam into ScrollViewer and does not refactor it.
public sealed class ScrollBars
{
    public int Extent   { get; set; }
    public int Viewport { get; set; }
    public int Position { get; set; }

    public IImage? HorizontalBackground { get; set; }
    public IImage? HorizontalKnob       { get; set; }
    public IImage? VerticalBackground   { get; set; }
    public IImage? VerticalKnob         { get; set; }
    public int     ScrollMultiplier     { get; set; } = 10;

    public int  VerticalWidth    { get; }   // from the style images
    public int  HorizontalHeight { get; }
    public Rectangle VerticalFrame   { get; }
    public Rectangle VerticalThumb   { get; }
    public Rectangle HorizontalFrame { get; }
    public Rectangle HorizontalThumb { get; }

    public void Layout(Rectangle bounds);
    public bool HitTestThumb(Point localPoint, out Orientation orientation);
    public int  ThumbDeltaToScrollDelta(int thumbDelta, Orientation orientation);
    public void Render(RenderContext context);
    public void ApplyStyle(ScrollViewerStyle style);
}
```
