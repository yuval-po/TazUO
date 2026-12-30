# Filter pane

Design, not yet implemented. Written from a long design discussion; standalone enough to pick up cold.

The **pane itself is not a Myra component**. What Myra gains is the machinery a consumer needs to build
one: column metadata, term supply, and filter serialisation. TazUO writes the pane against it.

Blocked only partly: the header filter glyph needs the header-cell factory (`08`). Nothing else does.

## Ownership

```
pane --(FilterClause)--> consumer --> table.Filter
table.FilterChanged --> consumer --> pane
```

MUI's shape (`filterModel` + `onFilterModelChange`), not AG Grid's (the grid owns the model and the pane
is part of the grid). The consumer routes both ways and owns storage.

Echo is stopped by a **re-entry guard on each side** - a flag held while applying, incoming changes
ignored during it. Clauses are classes, so structural equality is not free; reference equality breaks as
soon as anything round-trips through JSON. Deep equality would mean `Equals` on seven clause types, free
only if they ever become records.

Consequences:

- The table holds **no per-column filter state** and never scatters a tree onto columns.
- "What is this column filtering on" is answered by walking the tree, not by holding state.
- The pane holds its own editor state. It is the only thing that needs to.

## Table API

```csharp
public FilterClause<T>? BaseFilter { get; set; }     // the consumer's own; the pane never sees it
public FilterClause<T>? Filter { get; set; }         // what the pane produced, routed in
public FilterClause<T>? EffectiveFilter { get; }     // BaseFilter AND Filter - what the source sees

public event EventHandler BaseFilterChanged;
public event EventHandler FilterChanged;
public event EventHandler EffectiveFilterChanged;
```

Three properties, three events. A consumer routing the pane takes `FilterChanged`; one that only wants
"the rows are about to change" takes `EffectiveFilterChanged`, which fires for either input. One event for
all three would tell the pane about a `BaseFilter` it cannot see.

AG Grid also splits by lifecycle - `filterModified` while the user is still editing, `filterChanged` once
applied. Deferred: if commit mode lands, that is the axis to add (`FilterChanging` or similar), and it is
additive.

`Filter` and `FilterChanged` exist today; `BaseFilter` and `EffectiveFilter` are the addition.

**`BaseFilter` has nothing to do with the pane.** It is a first-pass filter the consumer sets, and it
applies whenever it is set - with a pane, without one, and with no user filter at all. A searchable view
over a predefined subset is the motivating case: the subset is `BaseFilter`, whatever the user does is
`Filter`, and the source only ever sees the two ANDed. The pane is never shown `BaseFilter` and cannot
clear it.

## Column API

```csharp
// TableColumn<T>
public FilterSupport<T>? FilterSupport { get; set; }   // null = not filterable; no separate kill switch

public sealed class FilterSupport<T>
{
    public IReadOnlyList<FilterOperator<T>> Operators { get; init; }   // order is display order
    public FilterOperator<T>? Default { get; init; }                   // what a pane opens on
    public Func<CancellationToken, ValueTask<IReadOnlyList<object?>>>? Terms { get; init; }
}

public sealed class FilterOperator<T>
{
    public string Name { get; init; }      // "contains", "between" - stable, serialised
    public string Label { get; init; }     // consumer localises
    public IReadOnlyList<FilterValueKind> Values { get; init; }   // Text | Number | Date | Bool, one per input
    public Func<IReadOnlyList<object?>, FilterClause<T>> Build { get; init; }
}
```

`Build` closes over the column, so a pane hands it values and gets a clause without naming `CompareClause`
or `TextClause`. That delegate is the whole "machinery, not UI" line.

**Almost nobody writes a `FilterOperator`.** Three tiers:

```csharp
// 1. Nothing - the column type vends its own. The common case.
var col = TableColumn.Text<Row>("Name", r => r.Name);   // contains/startsWith/endsWith/equals/isEmpty

// 2. Pick, reorder, relabel from the catalogue.
col.FilterSupport = TextFilters.For(col)
    .Only(TextFilterOp.Contains, TextFilterOp.Equals)
    .Label(TextFilterOp.Contains, "Has text");

// 3. Construct one, only for something genuinely new.
FilterOperator<Row>.Custom("startsWithVowel", "Starts with a vowel", values: [],
    build: _ => col.Matches(v => v.Length > 0 && "aeiouAEIOU".Contains(v[0])));
```

Text match options need no home on `FilterSupport`: `TextColumn.Comparison` already carries them, so a
number column has nowhere to put a `StringComparison` to begin with.

Operators are identified by name, not by an enum per column type - the name is what a stored filter carries
anyway, and `FilterOperators` collects the built-in ones. Shaping returns copies:

```csharp
col.FilterSupport = TextFilters.For(col)
    .Only(FilterOperators.Contains, FilterOperators.Equal)
    .WithLabel(FilterOperators.Contains, "Has text");
```

Built, not yet reviewed: the surface and the ergonomics still want judging against a pane that uses them.

An identity picks the operator and a string only ever labels it - a factory taking a display name alone
cannot say *which* operator it is. Labels fall back to the machine name; Myra has no localisation, and
TazUO goes through `TazLang`.

Defaults by column type: text as above, number the six comparisons plus between and isNull, bool
is-true/is-false. A column over a complex type gets `null` until a consumer supplies one - reflection
cannot guess whether `Tag` means its Id or its Name, and neither product tries. MUI declares
`filterOperators` per column type; AG Grid names a filter per column.

**There is no arity field.** An operator's `Values` list is its arity - `isNull` is `[]`, `contains` is
`[Text]`, `between` is `[Number, Number]` - which also types each input separately, so a date range
declares two date editors rather than a count and one kind. The grids do carry a count (AG Grid's
`numberOfInputs: 0|1|2`, MUI's boolean `requiresFilterValue`) because their operators are strings rather
than objects and have nowhere else to put it.

## Terms

```
terms = column.FilterSupport.Terms      // fixed vocabulary - enum, or fed in ahead of any data
     ?? source.GetTerms(columnKey)      // sync for in-memory, async for remote
     ?? null                            // no list: the operator's Values kinds decide the editors
```

Fixed first: enums and consumer-supplied lists are the common case and need no data access. Helpers
`FilterTerms.Of<TEnum>()` / `Of(list)` wrap a constant list in the accessor so nobody writes async for
three values; `ValueTask` keeps the known case allocation-free. An invalidate covers vocabularies that
change later.

An in-memory source can implement `GetTerms` generically (one pass, cached, invalidated on refresh). An
on-demand source cannot - same physics as the aggregates limitation. AG Grid's set filter solves it the
same way: a consumer callback, refetched when the list opens.

## Free text

A separate input, not a clause the pane edits. Both products keep it separate - AG Grid's `quickFilterText`
sits outside the filter model entirely, MUI's `quickFilterValues` is a distinct field from `items`.

```csharp
public sealed class FreeTextFilter<T>
{
    public IReadOnlyList<TableColumn<T>>? Columns { get; init; }   // null = every column with a text operator
    public TextOp Operator { get; init; } = TextOp.Contains;
    public Func<string, IReadOnlyList<string>>? Parser { get; init; }   // default: split on whitespace
    public Func<FreeTextContext<T>, FilterClause<T>?>? ClauseBuilder { get; init; }
    public string Value { get; set; }                              // the only member that moves per keystroke
}

public readonly record struct FreeTextContext<T>(
    IReadOnlyList<TableColumn<T>> Columns,
    IReadOnlyList<string> Terms);
```

Config and value are separate members: a value reassigned per keystroke must not churn the config with it.
Columns are opt-out, not opt-in - an explicit list silently misses columns added later, so the default is
every column whose operators include `Operator`.

Semantics follow MUI: terms AND, columns OR, one term matching any participating column. AG Grid instead
matches against a concatenation of the whole row, which lets a term span a column boundary - `"sal 20"`
hitting the join between Name and Level.

**The builder returns a clause, never a bool.** Both products return booleans because they filter in
memory; ours has to reach a source. Nothing here ever sees a row.

The default builder emits one node rather than a fan-out:

```csharp
public sealed class FreeTextClause<T> : FilterClause<T>
{
    public IReadOnlyList<TableColumn<T>> Columns { get; }
    public IReadOnlyList<string> Terms { get; }
    public TextOp Op { get; }
}

void VisitFreeText(IReadOnlyList<TableColumn<T>> columns, IReadOnlyList<string> terms, TextOp op);
```

One node because the intent is worth keeping: a plain visitor lowers it to the AND-of-ORs it would have
built anyway, while a source with native full text (SQLite FTS5, Elasticsearch `query_string`) emits one
predicate instead of recognising a fan-out. It is also the shape that multiplies query nodes if flattened.

Composition is `BaseFilter AND Filter AND FreeText`, with no merging pass - `PredicateVisitor` compiles the
tree once per filter change, so the per-row cost is the compiled delegate chain either way. AG Grid's
`cacheQuickFilter` (opt-in, advised past ~10k rows) caches a per-row concatenation; that is the only
optimisation worth having here, and only in memory.

## Table state

`TableState` goes public alongside `State` and a `StateChanged` carrying both states, and public
`LastError` retires - the exception travels on `FetchFailed`, the state says what is on screen. Plus
`ShowError(Exception)` / `ClearError()` so a consumer can drive the error template from outside; AG Grid
ships the same thing imperatively (`showLoadingOverlay`, `showNoRowsOverlay`, `hideOverlay`), while MUI
removed its `error` prop and has been asked to bring it back.

Methods rather than a settable `State`: a settable one lets a consumer claim `Loading` while rows are on
screen, which the next pass contradicts.

`Rows` keeps its name. The enum says which template is showing, and `BusyContent` draws *over* the rows
independently - so a fetch can be in flight while the state is `Rows`, which is what a name like `Idle`
would deny.

The split that decides which channel an error takes: **did it reach the source.** A clause the source
rejected arrives as a failed page and shows the template. A filter that failed before dispatch - an unknown
column on load, a clause the pane built wrong - is returned to the consumer and shows nothing.

## Serialisation

Discriminated by clause type, so each node carries only its own fields:

```json
{ "type": "and", "clauses": [
    { "type": "text",    "field": "name",   "op": "contains", "value": "sal",
      "comparison": "OrdinalIgnoreCase" },
    { "type": "compare", "field": "level",  "op": "gte", "value": 20 },
    { "type": "in",      "field": "status", "values": ["Active", "Pending"] },
    { "type": "not", "clause": { "type": "null", "field": "closed" } } ] }
```

The document gets a header (id, name, version) so stored views can live in a database.

**One `JsonConverter<FilterClause<T>>`, no DTO layer.** The converter holds the column list and writes the
discriminator itself. The declarative route is blocked by open generics: `[JsonDerivedType]` needs closed
types and `CompareClause<T, TValue>` has one per `TValue` a consumer uses. The column reference is simply
not written - the key stands in for it.

Loading goes **through the column**: find it by key, hand it the operator name and raw values, let it
parse into its own `TValue`. No reflection.

```csharp
public readonly record struct FilterIssue(string Field, FilterIssueKind Kind, string Detail);

public sealed class FilterLoadResult<T>
{
    public FilterClause<T>? Clause { get; }
    public IReadOnlyList<FilterIssue> Issues { get; }
    public bool Ok => Issues.Count == 0;
}

FilterLoadResult<T> result = FilterClause.FromJson(json, columns, new FilterLoadOptions {
    UnknownField = UnknownFieldPolicy.Skip   // or Fail
});
```

**Returned, never thrown - under either policy.** `Skip` gives a clause and the issues it dropped; `Fail`
gives a null clause and the issues that stopped it. A stored view naming a column that no longer exists is
bad data, not a programming error, and `Issues` is populated either way so nothing is ever silent.

Nor is arity serialised: `values` is a list, the operator implies how many it wants, and a `between`
arriving with one fails in `Build`. Query DSLs agree - Mongo, JsonLogic.

Why discriminated rather than `{field, operator, values, modifiers}`: a flat node forces every field onto
every node, which is where "case-insensitive on an int column" comes from. Kendo is flat and has exactly
that (`ignoreCase` on every descriptor); AG Grid avoids it by moving `caseSensitive` out of the model into
column filter params. Discriminating puts `comparison` on text clauses only, which is where our DSL has it
already.

## Reading a filter

```csharp
IReadOnlyList<FilterClause<T>> clauses = filter.ClausesFor(column);   // over the existing IFilterVisitor
```

Enough for a header glyph, a tooltip, or "clear this column" (rebuild without those leaves). Exact while
the tree is an AND of per-column groups; a leaf nested under a cross-column OR has no independent answer,
since removing it changes what the other column's filter means. That is precisely why both products keep
their *pane* model flat while their engines are not - and why the pane should only ever produce the flat
shape.

## Selection

Key-based selection survives filtering for free, and AG Grid retains it across filter changes by design,
keeping `selectAll` separate from `selectAllFiltered`. So:

- Plain selections survive a filter change.
- `RowSelection.ClearOnFilter` exists, defaults **false**.
- An **inverted** selection carries the filter it was made under:
  `(filter at select-all) AND NOT (excluded keys)`. Stored as a clause, it is inspectable, serialisable,
  and sendable to a backend - which is the only way "delete everything except these three" can work over a
  source whose keys are not all local.

## Apply timing

Live by default; the source-side debounce already exists. A commit mode (`FilterApplyMode.OnCommit` +
`CommitFilter()`) for sources where every keystroke is expensive. AG Grid requires an explicit
`onFilterChanged()` after programmatic changes; we do not, because routing is the consumer's anyway.

## Recovering the value type

`FilterSupport` hangs off `TableColumn<T>`, which does not know `TValue`, and
`new CompareClause<T, TValue>(...)` needs it. Not a serialisation problem: a `valueKind` in the document
would say which type it is, and there would still be no way to *write* that type in code without a branch
per type or reflection.

Already solved in the reading direction - `IFilterVisitor.VisitCompare<TValue>` recovers it by double
dispatch, which is why the converter writing a value needs nothing new. Mirror it for columns:

```csharp
public interface IColumnVisitor<T> { void Visit<TValue>(TableColumn<T, TValue> column); }

// TableColumn<T>
public abstract void Accept(IColumnVisitor<T> visitor);
// TableColumn<T, TValue>
public override void Accept(IColumnVisitor<T> visitor) => visitor.Visit(this);
```

**Consumers never write one.** Both use sites are internal, each wrapping its visitor in a plain method:

```csharp
internal static class ColumnClauseFactory
{
    public static FilterClause<T> Compare<T>(TableColumn<T> column, CompareOp op, JsonElement raw)
    {
        var loader = new CompareLoader<T> { Op = op, Raw = raw };
        column.Accept(loader);

        return loader.Result!;
    }

    private sealed class CompareLoader<T> : IColumnVisitor<T>
    {
        public CompareOp Op;
        public JsonElement Raw;
        public FilterClause<T>? Result;

        public void Visit<TValue>(TableColumn<T, TValue> column) =>
            Result = new CompareClause<T, TValue>(column, Op, Raw.Deserialize<TValue>()!);
    }
}
```

So `JsonElement` never reaches `TableColumn`'s public surface, and the pane's editor factory gets the same
treatment. `IColumnVisitor<T>` is public only because `Accept` is - the same standing as `IFilterVisitor<T>`,
which only an adapter author implements.

Unverified by hand; wants building before the ergonomics can be judged.

## Staging

**P1** - column metadata, term supply, serialisation, `BaseFilter`/`EffectiveFilter`, `ClausesFor`. No UI
in Myra. TazUO writes the pane in the bed, which is how the gaps get found.

Done: `BaseFilter`/`EffectiveFilter` and the three events, `ClausesFor`, the state surface, the set clauses
carrying an operator, `AllowsNull`, the operator catalogue, the predicate escape hatch, and free text
(deviations 110-116).

Left: serialisation, and the pane. Serialisation lives **TazUO-side**, not in Myra - Myra carries no package
references at all and serialises through `System.Xml`, so a JSON converter there would both add a dependency
and break the house style. TazUO already has the JSON infrastructure and the `JsonSerializerContext` rule.
It is also last: everything else wants checking first.

The column visitor is **not needed**. Loading a saved filter is
`column.FilterSupport.Find(name).BuildFrom(values)`, and `FilterSupport` sits on the non-generic
`TableColumn<T>` while `ConvertValue` does the typed conversion inside the operator's own closure. A pane's
editors read `FilterOperator.Values`. Nothing is left that has to recover `TValue` from outside.

**P2** - whatever the bed proves necessary: the header filter glyph (needs `08`), distinct-value supply
over an async source, commit mode.

**Out unless asked** - a Myra-side pane widget; cross-column OR from the pane (an expression builder is a
different component, which is why AG Grid ships Advanced Filter separately); filtering fields with no
column (that is `BaseFilter`).

## Settled

- **Keys are mandatory for a filterable column.** No `RemoteKey`, no filtering on it. Nothing else can
  name a column across transport or persistence, and a column object reference is neither.
- **`In` carries an operator**, so `{"type":"in","field":"name","op":"contains","values":[…]}` is one node
  and each adapter lowers the intent it was given - `IN` for equality, `OR` of `LIKE` for contains,
  `LIKE ANY` where it exists, `terms` on a document store. Flattening to `Or` would make every adapter
  recover the intent by pattern-matching the tree. Default op is `Equal`, comparing as the column does.
- **Terms are not cached here.** The source decides what it caches, if anything; a set filter refetches
  when its list opens, which is AG Grid's answer too.
- **`ClausesFor(TableColumn<T> column, bool includeFreeText = false)`** takes the column, not the key: the
  caller is that column's own header, and a key-only overload would exclude local-only columns.
- **Operators shipped**: equals, not-equals, the four orderings, contains, starts-with, ends-with, is-null,
  is-not-null, in, between. `IsNull` is offered only where `TableColumn<T>.AllowsNull`, since it means
  nothing on an `int`.
- **Relative dates are out** ("today", "last 7 days"). They serialise to the date they resolved to, so a
  stored view silently stops meaning what it said. Both grids ship them and both have the problem.
- **Regex and raw `LIKE` are out** as named operators. `PredicateClause` is the escape hatch: it carries a
  delegate, runs in memory, and a source that cannot run one throws rather than quietly keeping every row.
  Pushing a regex *to* a source would need a clause type of the consumer's own, which `IFilterVisitor`
  cannot dispatch to.
- **Ordering a text column uses the column's own `Comparison`**, as its other tests do. It went through
  `Comparer<string>.Default`, the machine's current culture, so one column matched one way and ordered
  another.

## Open

- A key matching no column on load: `Skip` by default, with every dropped entry reported. AG Grid drops
  the entry and writes a console warning only, which a wrapper then had to re-report structurally

## Sources

AG Grid [filter API](https://www.ag-grid.com/javascript-data-grid/filter-api/),
[filter conditions](https://www.ag-grid.com/javascript-data-grid/filter-conditions/),
[text filter](https://www.ag-grid.com/javascript-data-grid/filter-text/),
[set filter list](https://www.ag-grid.com/javascript-data-grid/filter-set-filter-list/),
[SSRM filtering](https://www.ag-grid.com/javascript-data-grid/server-side-model-filtering/),
[multi-row selection](https://www.ag-grid.com/angular-data-grid/row-selection-multi-row/) ·
[MUI DataGrid filtering](https://mui.com/x/react-data-grid/filtering/) ·
[Kendo FilterDescriptor](https://www.telerik.com/kendo-angular-ui/components/data-query/api/filterdescriptor)
