using System;
using System.Collections.Generic;
using ClassicUO.Assets;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Game.UI.MyraWindows.Widgets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Myra;
using Myra.Graphics2D;
using Myra.Graphics2D.TextureAtlases;
using Myra.Graphics2D.Brushes;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Styles;
using Myra.Graphics2D.UI.Virtualization;

namespace ClassicUO.Game.UI.MyraWindows
{
    /// <summary>
    /// Manual test bed for <see cref="VirtualTable{T}"/>. Not a feature - it exists so the widget can be
    /// driven by hand against the cases the unit tests assert headlessly, and it should go once the
    /// journal gump replaces it.
    /// </summary>
    public class VirtualTableTestWindow : MyraControl
    {
        /// <summary>
        /// Fixed, and small enough to fit under the controls: a table taller than the space left runs
        /// under the window's frame, where it still scrolls and still counts those rows as on screen.
        /// </summary>
        /// <remarks>
        /// Not a fill row in a grid either. The table answers a height offer with its whole extent capped
        /// to it, and the window measures its content against a 2000px probe - so a container that sizes
        /// from that measurement hands the table far more than the window will ever show.
        /// </remarks>
        private const int TableHeight = 285;

        /// <summary>Fixed, so content churn cannot resize the window mid-test</summary>
        private const int WindowWidth = 1000;

        /// <summary>Fixed for the same reason, and because the table's own height answer is its extent</summary>
        private const int WindowHeight = 700;

        private static readonly SortMode[] SortModes =
            { SortMode.None, SortMode.LevelDesc, SortMode.LevelAsc, SortMode.NameAsc, SortMode.NameDesc };

        private static readonly FilterMode[] FilterModes =
            { FilterMode.None, FilterMode.LevelAtLeast500, FilterMode.NameHasSeven };

        private static readonly StickEdges[] StickModes = { StickEdges.None, StickEdges.Start, StickEdges.End };

        private static readonly TableSelectionMode[] SelectionModes =
            { TableSelectionMode.Multi, TableSelectionMode.Single, TableSelectionMode.None };

        private static readonly ContextMenuSelectionMode[] MenuModes =
            { ContextMenuSelectionMode.UseSelection, ContextMenuSelectionMode.CollapseToRow };

        /// <summary>Null is "let each column decide", which is what the table does out of the box.</summary>
        private static readonly HorizontalAlignment?[] AlignModes =
            { null, HorizontalAlignment.Left, HorizontalAlignment.Center, HorizontalAlignment.Right };

        /// <summary>
        /// Same list for a header, where null means something different: follow the cells. The Level
        /// column is the one worth trying it on, its cells being right-aligned.
        /// </summary>
        private static readonly HeaderCellMode[] HeaderCellModes =
            { HeaderCellMode.Default, HeaderCellMode.Glyph, HeaderCellMode.Own };

        private static readonly HorizontalAlignment?[] HeaderAlignModes =
            { HorizontalAlignment.Left, null, HorizontalAlignment.Center, HorizontalAlignment.Right };

        /// <summary>
        /// Room for "Flag" and a sort marker at the larger UI font sizes. At 50 it fit only the smaller
        /// ones, which read as a reservation bug rather than a column too narrow for its own title.
        /// </summary>
        private const int FlagColumnWidth = 80;

        /// <summary>Horizontal cell padding the skin ships with, which the Pad+ toggle departs from.</summary>
        private const int SkinPadding = 6;

        private readonly VirtualTable<TestRow> _table;
        private readonly MyraLabel _status;

        /// <summary>What the current scenario set up, and what to look at.</summary>
        private readonly MyraLabel _instruction;

        private readonly Myra.Graphics2D.UI.TextBox _search;
        private List<TestRow> _rows = new();
        private int _nextAppendId;
        private int _nextPrependId;
        private readonly List<Action> _stateButtons = new();

        // Held by reference: the selection column can be toggled in and out of slot 0, so an index is
        // not a stable way to name one of these.
        private readonly TableColumn<TestRow> _name;
        private readonly TableColumn<TestRow, int> _level;
        private readonly TableColumn<TestRow> _flag;
        private string _lastEvent = string.Empty;
        private CheckBoxSource _checkBoxes = CheckBoxSource.Skin;
        private HeaderCellMode _headerCells = HeaderCellMode.Default;
        private SortMode _sort = SortMode.None;
        private FilterMode _filter = FilterMode.None;

        public static void Show()
        {
            foreach (IGui gui in UIManager.Gumps)
            {
                if (gui is VirtualTableTestWindow existing)
                {
                    existing.BringOnTop();

                    return;
                }
            }

            UIManager.Add(new VirtualTableTestWindow());
        }

        public VirtualTableTestWindow() : base("Virtual Table Test Bed")
        {
            _table = new VirtualTable<TestRow>
            {
                Height = TableHeight,
                RowSizing = RowSizing.Auto(),
                RowSelection = { Mode = TableSelectionMode.Multi },
                // Widget form shows how a consumer supplies their own; a plain string would do as well,
                // and both take a localized value.
                EmptyContent = new TableContent(() => new MyraLabel("No rows.", MyraLabel.TextStyle.P) { Wrap = false }),
                LoadingContent = new TableContent(() => new MyraLabel("Loading...", MyraLabel.TextStyle.P) { Wrap = false }),
                ErrorContent = new TableContent(() => new MyraLabel("Fetch failed.", MyraLabel.TextStyle.P) { Wrap = false }),
                // BusyContent is left at the table's default so the shipped text is what gets exercised.
                BusyDelay = TimeSpan.Zero,

                // A scrim, so the stale rows underneath read as not current. Both brushes default to
                // null, which paints nothing.
                // Nothing paints these by default, so a drag would have no target to read.
                //
                // Scaled, not alpha'd: the renderer blends premultiplied, and Color(r, g, b, a) does not
                // premultiply - so a translucent bright colour arrives at nearly full intensity. Color * f
                // scales all four channels, which is what premultiplied wants.
                DropIndicator = new LineStyle(new SolidBrush(new Color(120, 190, 255) * 0.85f), 2),
                DraggedColumn = new SolidBrush(new Color(120, 190, 255) * 0.14f),
                BusyBackground = new SolidBrush(new Color(0, 0, 0, 80)),
                OverlayBackground = new SolidBrush(new Color(0, 0, 0, 90))
            };

            _table.RowStyle.FocusOutline =
                new BorderStyle(new SolidBrush(new Color(160, 210, 255) * 0.75f), new Thickness(1));

            // Keyed, which filtering requires - a column with no remote key is not filterable, and a
            // search over one silently finds nothing.
            _name = TableColumn.Text<TestRow>("Name", r => r.Name, ColumnSizing.Fill(), remoteKey: "name");
            _level = TableColumn.Number<TestRow, int>(
                "Level", r => r.Level, ColumnSizing.Auto(), remoteKey: "level");
            _flag = TableColumn.Bool<TestRow>(
                "Flag", r => r.Flagged, ColumnSizing.Pixels(FlagColumnWidth), remoteKey: "flag");

            _table.Columns.Add(_name);
            _table.Columns.Add(_level);
            _table.Columns.Add(_flag);

            // One line that clips rather than wrapping, so a longer status does not push the table down.
            _status = new MyraLabel(string.Empty, MyraLabel.TextStyle.P) { Wrap = false, ClipToBounds = true };

            // Wraps, unlike the status: an instruction cut off mid-sentence is no instruction.
            _instruction = new MyraLabel(string.Empty, MyraLabel.TextStyle.P)
            {
                TextColor = Color.Gold
            };

            _search = new Myra.Graphics2D.UI.TextBox { Width = 160 };
            _search.TextChanged += (_, _) =>
            {
                _table.FreeText.Value = _search.Text ?? string.Empty;
                UpdateStatus();
            };

            _table.ScrollPositionChanged += (_, _) => UpdateStatus();
            _table.SelectionChanged += (_, _) => UpdateStatus();
            _table.RowsLoaded += (_, _) => UpdateStatus();
            _table.SortChanged += (_, _) => UpdateStatus();

            // The row count a filter change produces is not an append, so whatever the last one said about
            // one has stopped being true.
            _table.EffectiveFilterChanged += (_, _) =>
            {
                _lastEvent = string.Empty;
                UpdateStatus();
            };

            // Pool size and row count are both last-layout state, so reading them before the first
            // arrange reports zero. Settles after one extra frame: an unchanged Label.Text does nothing.
            _table.ArrangeUpdated += (_, _) => UpdateStatus();
            _table.RowsAppended += (_, args) =>
            {
                _lastEvent = $"appended {args.Count} at {args.Start}";
                UpdateStatus();
            };

            var root = new VerticalStackPanel
            {
                Spacing = MyraStyle.STANDARD_SPACING,
                Padding = new Thickness(4)
            };

            root.Widgets.Add(BuildSourceRow());
            root.Widgets.Add(BuildQueryRow());
            root.Widgets.Add(BuildSelectionRow());
            root.Widgets.Add(BuildChromeRow());
            root.Widgets.Add(BuildScenarioRow());
            root.Widgets.Add(_status);
            root.Widgets.Add(_instruction);
            root.Widgets.Add(_table);

            // Right-click is the table's context menu gesture, so the window must not eat it.
            CanCloseWithRightClick = false;

            SetRootContent(root);

            // Pinned, not content-sized, in both axes. The window measures itself against its content on
            // every arrange, and the table answers a height offer with its whole extent capped to it - so
            // an unpinned height lets one stray re-measure blow the window out to the offer, taking the
            // viewport, the gutter and the column widths with it.
            _rootWindow.Width = WindowWidth;
            _rootWindow.Height = WindowHeight;

            CenterInViewPort();

            LoadInMemory(1000);
        }

        /// <summary>
        /// A row of controls that keeps each one its own size.
        /// </summary>
        /// <returns>The row.</returns>
        /// <remarks>
        /// <see cref="WrapPanel.UniformSizing"/> defaults to true, which sizes every button in a row to the
        /// widest of them - one long caption and the whole row inflates.
        /// </remarks>
        private static WrapPanel Row()
        {
            return new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                UniformSizing = false,
                HorizontalSpacing = MyraStyle.STANDARD_SPACING,
                VerticalSpacing = MyraStyle.STANDARD_SPACING
            };
        }

        private Widget BuildSourceRow()
        {
            WrapPanel row = Row();

            row.Widgets.Add(new MyraLabel("Source:", MyraLabel.TextStyle.P));
            row.Widgets.Add(new MyraButton("1k", () => LoadInMemory(1000)));
            row.Widgets.Add(new MyraButton("400k", () => LoadInMemory(400_000)));
            row.Widgets.Add(new MyraButton("Empty", () => LoadInMemory(0)));
            row.Widgets.Add(new MyraButton("Loading", LoadLoading));
            row.Widgets.Add(new MyraButton("Gaps", LoadSparse));
            row.Widgets.Add(new MyraButton("Wide", LoadWide));
            row.Widgets.Add(new MyraButton("Append 20", () => Grow(20, append: true)));
            row.Widgets.Add(new MyraButton("Prepend 5", () => Grow(5, append: false)));
            row.Widgets.Add(StateButton("Async rebuild", IsAsyncRebuild, () => SetAsyncRebuild(!IsAsyncRebuild())));
            row.Widgets.Add(new DangerButton("Reset", Reset));

            return row;
        }

        private Widget BuildQueryRow()
        {
            WrapPanel row = Row();

            row.Widgets.Add(new MyraLabel("Query:", MyraLabel.TextStyle.P));
            row.Widgets.Add(CycleButton("Sort", () => _sort, SortModes, ApplySort));
            row.Widgets.Add(CycleButton("Filter", () => _filter, FilterModes, ApplyFilter));
            row.Widgets.Add(CycleButton("Stick", () => _table.StickEdges, StickModes, SetStick));
            row.Widgets.Add(new MyraButton("Top", () => _table.SetScrollOffset(0)));
            row.Widgets.Add(new MyraButton("Bottom", () => _table.SetScrollOffset(int.MaxValue)));

            return row;
        }

        private Widget BuildSelectionRow()
        {
            WrapPanel row = Row();

            row.Widgets.Add(new MyraLabel("Selection:", MyraLabel.TextStyle.P));
            row.Widgets.Add(CycleButton("Mode", () => _table.RowSelection.Mode, SelectionModes, SetSelectionMode));
            row.Widgets.Add(new MyraButton("All", () => _table.SelectAll()));
            row.Widgets.Add(new MyraButton("None", () => _table.ClearSelection()));
            row.Widgets.Add(new MyraButton("Count", ReportSelectionCount));
            row.Widgets.Add(StateButton("Click deselects", () => _table.RowSelection.ClickDeselects,
                () => _table.RowSelection.ClickDeselects = !_table.RowSelection.ClickDeselects));
            row.Widgets.Add(StateButton("Esc clears", () => _table.RowSelection.ClearOnEscape,
                () => _table.RowSelection.ClearOnEscape = !_table.RowSelection.ClearOnEscape));
            row.Widgets.Add(StateButton("Check column", () => _table.RowSelection.ShowColumn,
                () => _table.RowSelection.ShowColumn = !_table.RowSelection.ShowColumn));
            row.Widgets.Add(CycleButton("Box", () => _checkBoxes,
                new[] { CheckBoxSource.Skin, CheckBoxSource.Art, CheckBoxSource.Widget }, SetCheckBoxes));
            row.Widgets.Add(StateButton("Keyboard", () => _table.KeyboardNavigation,
                () => _table.KeyboardNavigation = !_table.KeyboardNavigation));

            // Off unless asked for: with it on the table eats every letter while focused, which in the
            // client means no hotkeys and no chat until focus leaves.
            row.Widgets.Add(StateButton("Type-ahead", () => _table.TypeAheadAccessor != null,
                () => _table.TypeAheadAccessor = _table.TypeAheadAccessor == null ? row => row.Name : null));

            return row;
        }

        /// <summary>
        /// One-click setups for the things that can only be checked by eye. Each puts the table into a
        /// known state and writes down what to look at, so a check needs no hunting through the rows
        /// above it.
        /// </summary>
        private Widget BuildScenarioRow()
        {
            WrapPanel row = Row();

            row.Widgets.Add(new MyraLabel("Scenario:", MyraLabel.TextStyle.P));

            for (int i = 0; i < Scenarios.Length; i++)
            {
                int index = i;

                row.Widgets.Add(new MyraButton($"T{i + 1}", () => RunScenario(index))
                {
                    Tooltip = Scenarios[index].Title
                });
            }

            row.Widgets.Add(new MyraLabel("  Search:", MyraLabel.TextStyle.P));
            row.Widgets.Add(_search);

            return row;
        }

        /// <summary>A scenario: what it is called, what it sets up, and what the tester should see.</summary>
        /// <param name="Title">Short name, shown on the button's tooltip.</param>
        /// <param name="Expectation">What to look at, and what counts as right.</param>
        /// <param name="Apply">Puts the table into the state. Runs after a reset.</param>
        private sealed record Scenario(string Title, string Expectation, Action<VirtualTableTestWindow> Apply);

        private static readonly Scenario[] Scenarios =
        {
            new Scenario(
                "Header glyph follows the sort",
                "Check: every caption has a gold * after it. Click the Level header three times - the "
                + "arrow appears, flips, then goes - and no column changes width at any point.",
                window =>
                {
                    window.SetHeaderCells(HeaderCellMode.Glyph);
                    window.ApplySort(SortMode.LevelDesc);
                }),

            new Scenario(
                "Custom header cell sizes its own column",
                "Check: Flag's header reads << FLAG >> in orange and the column is about 84px wide. Press "
                + "Reset and it drops to 40px - that difference is the whole test.",
                window =>
                {
                    window._flag.Sizing = ColumnSizing.Auto();
                    window.SetHeaderCells(HeaderCellMode.Own);
                }),

            new Scenario(
                "Glyph survives an ellipsized caption",
                "Check: Name reads 'Na... *'. The gold * must still be there - a caption that ate it means "
                + "the room reserved beside it was given away.",
                window =>
                {
                    window._name.Sizing = ColumnSizing.Pixels(70);
                    window.SetHeaderCells(HeaderCellMode.Glyph);
                }),

            new Scenario(
                "Search narrows the rows",
                "Search box holds one term, 42. Check: row count drops to 29. Clear the box and it returns "
                + "to 1000.",
                window => window.Search("42")),

            new Scenario(
                "Every search term has to match",
                "Search box holds two terms, 42 and 7. Check: row count is 6 - fewer than T4's 29, since a "
                + "row now has to contain both.",
                window => window.Search("42 7")),

            new Scenario(
                "Search narrows what the other filters left",
                "Level >= 500 as a base filter, plus the search term 42. Check: row count is 10, and the "
                + "lowest Level on screen is at or above 500. Clearing the search leaves 500 rows.",
                window =>
                {
                    window._table.BaseFilter = window._level.GreaterOrEqual(500);
                    window.Search("42");
                }),

            new Scenario(
                "A search with nothing to search",
                "Name is the only text column and it has been opted out of filtering. Check: all 1000 rows "
                + "stay - a search with no column to look in filters nothing rather than emptying the "
                + "table.",
                window =>
                {
                    window._name.FilterSupport = null;
                    window.Search("42");
                }),

            new Scenario(
                "An operator from the column's own catalogue",
                "Filter built by asking Name for its 'contains' operator rather than writing the clause by "
                + "hand. Check: row count is 10 and the status line ends with [operator 'Contains'].",
                window =>
                {
                    FilterOperator<TestRow> contains = window._name.FilterSupport!.Find(FilterOperators.Contains)!;

                    window._table.Filter = contains.BuildFrom(new object?[] { "item 42" });
                    window._lastEvent = $"operator '{contains.Label}'";
                }),

            new Scenario(
                "Consumer-supplied check art",
                "Check: the selection boxes are a hollow square, filled when checked. Tick one row and the "
                + "header box shows a dash, not a tick.",
                window =>
                {
                    window._table.RowSelection.Mode = TableSelectionMode.Multi;
                    window._table.RowSelection.ShowColumn = true;
                    window.SetCheckBoxes(CheckBoxSource.Art);
                }),

            new Scenario(
                "Horizontal scrolling",
                "Name forced to 3000px, wider than any window. Check: a horizontal bar appears under the "
                + "rows. Drag it to the far right - the Level and Flag captions must stay directly over "
                + "their own cells, and the bar must stop rather than letting the header slide away.",
                window => window._name.Sizing = ColumnSizing.Pixels(3000)),

            new Scenario(
                "Error template from outside",
                "Check: 'Fetch failed.' replaces the rows and the status line reads state Error. Both "
                + "scroll bars are gone and the table's right edge is straight - no strip of empty gutter "
                + "beside the header. Reset brings the rows back.",
                window => window._table.ShowError(new InvalidOperationException("a filter the pane rejected"))),
        };

        /// <summary>Runs a scenario from a clean table, so nothing earlier can colour the result.</summary>
        /// <param name="index">Which one.</param>
        private void RunScenario(int index)
        {
            Scenario scenario = Scenarios[index];

            Reset();
            scenario.Apply(this);

            _instruction.Text = $"T{index + 1} - {scenario.Title}. {scenario.Expectation}";
            UpdateStatus();
        }

        /// <summary>Puts text in the search box, as typing it would.</summary>
        /// <param name="text">What to search for.</param>
        private void Search(string text)
        {
            _search.Text = text;
            _table.FreeText.Value = text;
        }

        private Widget BuildChromeRow()
        {
            WrapPanel row = Row();

            row.Widgets.Add(new MyraLabel("Chrome:", MyraLabel.TextStyle.P));
            row.Widgets.Add(StateButton("Header", () => _table.ShowHeader,
                () => _table.ShowHeader = !_table.ShowHeader));
            row.Widgets.Add(StateButton("Hdr sort", () => _table.SortOnHeaderClick,
                () => _table.SortOnHeaderClick = !_table.SortOnHeaderClick));
            row.Widgets.Add(StateButton("Resize", () => _table.ResizableColumns,
                () => _table.ResizableColumns = !_table.ResizableColumns));
            row.Widgets.Add(StateButton("Reorder", () => _table.ReorderableColumns,
                () => _table.ReorderableColumns = !_table.ReorderableColumns));
            row.Widgets.Add(StateButton("Lines", () => _table.RowStyle.Separator != null, ToggleGridLines));
            row.Widgets.Add(StateButton("Stripes", () => _table.RowStyle.AlternateBackground != null,
                () => _table.RowStyle.AlternateBackground =
                    _table.RowStyle.AlternateBackground == null
                        ? new SolidBrush(new Color(255, 255, 255) * 0.05f)
                        : null));
            row.Widgets.Add(StateButton("Mono level", () => _level.TextStyle != null, ToggleLevelFont));
            row.Widgets.Add(StateButton("Pad+", () => _table.ColumnStyle.Padding.Left > SkinPadding, TogglePadding));
            row.Widgets.Add(StateButton("Gaps", () => _table.HeaderStyle.Margin.Bottom > 0, ToggleGaps));
            row.Widgets.Add(StateButton("Menu", () => _table.ContextMenu.Factory != null, ToggleContextMenu));
            row.Widgets.Add(CycleButton("Menu on", () => _table.ContextMenu.SelectionMode, MenuModes,
                mode => { _table.ContextMenu.SelectionMode = mode; UpdateStatus(); }));
            row.Widgets.Add(CycleButton("Align", () => _table.ColumnStyle.HorizontalAlignment, AlignModes,
                SetAlignment));
            row.Widgets.Add(CycleButton("Lvl hdr", () => _level.HeaderAlignment, HeaderAlignModes,
                alignment => { _level.HeaderAlignment = alignment; UpdateStatus(); }));
            row.Widgets.Add(CycleButton("Header", () => _headerCells, HeaderCellModes, SetHeaderCells));

            return row;
        }

        /// <summary>Orderings the Sort button walks.</summary>
        private enum SortMode { None, LevelDesc, LevelAsc, NameAsc, NameDesc }

        /// <summary>Filters the Filter button walks.</summary>
        private enum FilterMode { None, LevelAtLeast500, NameHasSeven }

        private void ApplySort(SortMode mode)
        {
            _sort = mode;
            var level = _level;
            var name = (TextColumn<TestRow>)_name;

            SetSort(mode switch
            {
                SortMode.LevelDesc => level.Descending(),
                SortMode.LevelAsc => level.Ascending(),
                SortMode.NameAsc => name.Ascending(),
                SortMode.NameDesc => name.Descending(),
                _ => null
            });
        }

        private void ApplyFilter(FilterMode mode)
        {
            _filter = mode;

            _table.Filter = mode switch
            {
                FilterMode.LevelAtLeast500 => _level.GreaterOrEqual(500),
                FilterMode.NameHasSeven => ((TextColumn<TestRow>)_name).Contains("7"),
                _ => null
            };

            UpdateStatus();
        }

        /// <summary>Puts every knob back to its default and reloads the thousand-row source.</summary>
        private void Reset()
        {
            _table.ShowHeader = true;
            _table.SortOnHeaderClick = true;
            _table.ResizableColumns = true;
            _table.ReorderableColumns = true;
            _table.RowStyle.Separator = null;
            _table.ColumnStyle.Separator = null;
            _table.HeaderStyle.ColumnSeparator = null;
            _table.HeaderStyle.Separator = null;
            _table.ColumnStyle.Padding = new Thickness(SkinPadding, 0, SkinPadding, 0);
            _table.HeaderStyle.Padding = new Thickness(SkinPadding, 1, SkinPadding, 1);
            _table.HeaderStyle.Margin = default;
            _table.RowStyle.Margin = default;
            _table.RowStyle.AlternateBackground = null;
            _level.TextStyle = null;
            _table.KeyboardNavigation = true;
            _table.TypeAheadAccessor = null;
            _sort = SortMode.None;
            _filter = FilterMode.None;
            _table.ContextMenu.Factory = null;
            _table.ContextMenu.Offset = default;
            _table.RowSelection.ClickDeselects = false;
            _table.RowSelection.ClearOnEscape = true;
            _table.ContextMenu.SelectionMode = ContextMenuSelectionMode.UseSelection;
            _table.StickEdges = StickEdges.None;
            _table.RowSelection.Mode = TableSelectionMode.Multi;
            SetCheckBoxes(CheckBoxSource.Skin);
            _table.ScrollUnit = ScrollUnit.Pixel;

            foreach (TableColumn<TestRow> column in _table.Columns)
            {
                column.MinWidth = null;
                column.MaxWidth = null;
                column.HeaderAlignment = HorizontalAlignment.Left;
                column.HorizontalAlignment = null;
            }

            _table.ColumnStyle.HorizontalAlignment = null;
            _table.ColumnStyle.VerticalAlignment = null;

            // Order is state too, and reorder is one of the things under test here.
            _table.Columns.Clear();
            _table.Columns.Add(_name);
            _table.Columns.Add(_level);
            _table.Columns.Add(_flag);

            _table.RowSelection.ShowColumn = false;
            SetHeaderCells(HeaderCellMode.Default);
            _table.BaseFilter = null;
            _table.FreeText.Columns = null;
            _table.FreeText.Op = TextOp.Contains;
            _table.FreeText.Parser = null;
            _table.FreeText.ClauseBuilder = null;
            _table.FreeText.Value = string.Empty;
            _search.Text = string.Empty;
            _table.ClearError();
            _name.ResetFilterSupport();
            _instruction.Text = string.Empty;
            _name.Sizing = ColumnSizing.Fill();
            _level.Sizing = ColumnSizing.Auto();
            _flag.Sizing = ColumnSizing.Pixels(FlagColumnWidth);

            LoadInMemory(1000);
        }

        private void Toggle(Action change)
        {
            change();
            UpdateStatus();
        }

        private void SetStick(StickEdges edges)
        {
            _table.StickEdges = edges;
            UpdateStatus();
        }

        /// <summary>Adds rows at one end and tells the source, which is what drives sticking.</summary>
        private void Grow(int count, bool append)
        {
            if (_table.Source is not InMemoryRowSource<TestRow> source)
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                if (append)
                {
                    _rows.Add(new TestRow($"appended {_nextAppendId}", _rows.Count, false));
                    _nextAppendId++;
                }
                else
                {
                    _rows.Insert(0, new TestRow($"prepended {_nextPrependId}", -1 - _nextPrependId, false));
                    _nextPrependId++;
                }
            }

            source.Refresh();
            UpdateStatus();
        }

        /// <summary>
        /// Turns every rule on or off at once. Scaled rather than alpha'd, for the reason the drag brushes
        /// carry: the renderer blends premultiplied.
        /// </summary>
        private void ToggleGridLines()
        {
            bool on = _table.RowStyle.Separator == null;

            _table.RowStyle.Separator = on ? new LineStyle(new SolidBrush(new Color(255, 255, 255) * 0.10f)) : null;
            _table.ColumnStyle.Separator = on ? new LineStyle(new SolidBrush(new Color(255, 255, 255) * 0.16f)) : null;
            _table.HeaderStyle.ColumnSeparator = on ? new LineStyle(new SolidBrush(new Color(255, 255, 255) * 0.28f)) : null;
            _table.HeaderStyle.Separator = on ? new LineStyle(new SolidBrush(new Color(255, 255, 255) * 0.35f)) : null;

            UpdateStatus();
        }

        /// <summary>Cycles every column's header alignment, so the marker can be seen travelling with it.</summary>
        /// <summary>Gives one column a font of its own, which is what a per-column text style is for.</summary>
        private void ToggleLevelFont()
        {
            _level.TextStyle = _level.TextStyle == null
                ? new LabelStyle
                {
                    TextColor = Color.Gold,
                    Font = TrueTypeLoader.Instance.GetFont(EmbeddedFontNames.ROBOTO_MONO, MyraStyle.UiFontSize)
                }
                : null;

            UpdateStatus();
        }

        /// <summary>Pads cells and header cells well past the skin's own, so the inset is unmistakable.</summary>
        private void TogglePadding()
        {
            bool on = _table.ColumnStyle.Padding.Left == SkinPadding;

            _table.ColumnStyle.Padding = on ? new Thickness(12, 0, 12, 0) : new Thickness(SkinPadding, 0, SkinPadding, 0);
            _table.HeaderStyle.Padding = on ? new Thickness(12, 1, 12, 1) : new Thickness(SkinPadding, 1, SkinPadding, 1);

            UpdateStatus();
        }

        /// <summary>
        /// Opens a gap under the header and between the rows - margins, which sit outside the background
        /// where padding sits inside it.
        /// </summary>
        private void ToggleGaps()
        {
            bool on = _table.HeaderStyle.Margin.Bottom == 0;

            _table.HeaderStyle.Margin = on ? new Thickness(0, 0, 0, 6) : default;
            _table.RowStyle.Margin = on ? new Thickness(0, 1, 0, 1) : default;

            UpdateStatus();
        }

        /// <summary>
        /// Aligns every column's cells. Headers follow unless told otherwise, so this moves the sort
        /// marker with them.
        /// </summary>
        /// <param name="alignment">Alignment to apply, or null to let each column decide.</param>
        private void SetAlignment(HorizontalAlignment? alignment)
        {
            _table.ColumnStyle.HorizontalAlignment = alignment;
            UpdateStatus();
        }


        /// <summary>
        /// Builds the right-click menu. The rows are a snapshot taken when the menu opened, so the actions
        /// stay pinned to them however the pool rebinds underneath.
        /// </summary>
        /// <summary>
        /// Shows everything the click carried, so the clicked row can be told from the selection and the
        /// column under the pointer is visible.
        /// </summary>
        /// <param name="context">What the right-click landed on.</param>
        /// <returns>The menu.</returns>
        private Widget BuildContextMenu(TableContextMenuContext<TestRow> context)
        {
            var panel = new VerticalStackPanel
            {
                Spacing = MyraStyle.STANDARD_SPACING,
                Padding = new Thickness(4),
                Background = new SolidBrush(new Color(0, 0, 0, 220))
            };

            string target = context.Target.IsLoaded ? context.Target.Item.Name : "unloaded";
            string column = context.Column?.Header is { Length: > 0 } header ? header : "(none)";

            panel.Widgets.Add(new MyraLabel(
                $"{context.Rows.Count} selected, clicked row {context.Target.Index} in \"{column}\"",
                MyraLabel.TextStyle.P));

            panel.Widgets.Add(new MyraButton($"Report: {target}", () =>
            {
                _lastEvent = $"menu: {context.Rows.Count} row(s), clicked \"{target}\" in {column} "
                    + $"at {context.ClickPositionLocal.X},{context.ClickPositionLocal.Y}";

                UpdateStatus();
                _desktop.HideContextMenu();
            }));

            panel.Widgets.Add(new MyraButton("Close", () => _desktop.HideContextMenu()));

            return panel;
        }

        private void SetSort(SortSpec<TestRow>? spec)
        {
            _table.Sort.Clear();

            if (spec != null)
            {
                _table.Sort.Add(spec.Value);
            }

            UpdateStatus();
        }

        /// <summary>
        /// Flips the in-memory source between an inline rebuild and a pooled one, so the busy overlay can
        /// be seen on demand rather than only on a large enough table.
        /// </summary>
        private bool IsAsyncRebuild() =>
            _table.Source is InMemoryRowSource<TestRow> source && source.AsyncRebuildThreshold == 1;

        private void SetAsyncRebuild(bool async)
        {
            if (_table.Source is InMemoryRowSource<TestRow> source)
            {
                source.AsyncRebuildThreshold = async ? 1 : 0;
                _table.Refresh();
            }

            UpdateStatus();
        }

        /// <summary>
        /// Button whose caption carries the state it toggles, so the current mode is readable without
        /// pressing anything. Test-bed convenience, nothing the table needs.
        /// </summary>
        private MyraButton StateButton(string label, Func<bool> read, Action toggle)
        {
            MyraButton button = null;

            button = new MyraButton(Caption(label, read()), () =>
            {
                toggle();
                button.Text = Caption(label, read());
                UpdateStatus();
            });

            _stateButtons.Add(() => button.Text = Caption(label, read()));

            return button;
        }

        /// <summary>
        /// Button that walks a fixed list of modes, showing the one in force.
        /// </summary>
        /// <param name="label">What the setting is called.</param>
        /// <param name="read">Reads the mode in force.</param>
        /// <param name="modes">The modes, in the order the button walks them.</param>
        /// <param name="apply">Applies a mode.</param>
        /// <typeparam name="TMode">Mode type.</typeparam>
        /// <returns>The button.</returns>
        private MyraButton CycleButton<TMode>(string label, Func<TMode> read, TMode[] modes, Action<TMode> apply)
        {
            MyraButton button = null;

            button = new MyraButton($"{label}: {read()}", () =>
            {
                int next = Array.IndexOf(modes, read()) + 1;

                apply(modes[next >= modes.Length ? 0 : next]);
                UpdateStatus();
            });

            // Refreshed with the toggles, so a mode changed from elsewhere still reads off the button.
            _stateButtons.Add(() => button.Text = $"{label}: {read()}");

            return button;
        }

        /// <summary>Restores the context menu factory, which the Menu toggle turns on and off.</summary>
        private void ToggleContextMenu()
        {
            _table.ContextMenu.Factory = _table.ContextMenu.Factory == null ? BuildContextMenu : null;
            UpdateStatus();
        }

        /// <summary>
        /// Appends the toggle's state to its label, so the mode reads off the button. Digits rather than a
        /// mark and a blank: figures are tabular in every font here, so the caption's width cannot move
        /// when a toggle flips - and some of them flip on their own, which shifts every button beside them.
        /// </summary>
        private static string Caption(string label, bool on) => $"{label} [{(on ? '1' : '0')}]";

        private void RefreshStateButtons()
        {
            foreach (Action refresh in _stateButtons)
            {
                refresh();
            }
        }

        private void SetSelectionMode(TableSelectionMode mode)
        {
            _table.RowSelection.Mode = mode;
            _table.ClearSelection();
            UpdateStatus();
        }

        private void LoadInMemory(int count)
        {
            _rows = new List<TestRow>(count);
            for (int i = 0; i < count; i++)
            {
                _rows.Add(new TestRow($"Row {i:D6} - item {i % 97}", i, i % 5 == 0));
            }

            _nextAppendId = 0;
            _nextPrependId = 0;

            _table.Filter = null;
            _table.Sort.Clear();
            _table.Source = new InMemoryRowSource<TestRow>(_rows);
            UpdateStatus();
        }

        /// <summary>
        /// Rows whose text runs well past the viewport, for testing the horizontal scroll: the columns
        /// have to overflow before any of it is reachable.
        /// </summary>
        private void LoadWide()
        {
            const int count = 1000;

            _rows = new List<TestRow>(count);
            for (int i = 0; i < count; i++)
            {
                _rows.Add(new TestRow(
                    $"Row {i:D6} - the quick brown fox jumps over the lazy dog, again and again, item {i}",
                    i,
                    i % 5 == 0));
            }

            _nextAppendId = 0;
            _nextPrependId = 0;

            _table.Filter = null;
            _table.Sort.Clear();

            // Sized to the text rather than to the viewport, or a filling column would ellipsize it and
            // nothing would ever overflow. Reset puts it back.
            _name.Sizing = ColumnSizing.Auto();
            _table.Source = new InMemoryRowSource<TestRow>(_rows);
            UpdateStatus();
        }

        /// <summary>
        /// Swaps where the selection boxes come from. Both consumer routes go through the same factory:
        /// one hands back the shipped box carrying art of its own, the other a subclass that draws.
        /// </summary>
        /// <param name="source">Where the next set of boxes comes from.</param>
        private void SetCheckBoxes(CheckBoxSource source)
        {
            _checkBoxes = source;

            _table.RowSelection.CheckFactory = source switch
            {
                CheckBoxSource.Art => _ => new TableCheckBox<TestRow>
                {
                    UncheckedImage = CheckArt.Frame,
                    OverImage = CheckArt.FrameOver,
                    CheckedImage = CheckArt.Tick,
                    IndeterminateImage = CheckArt.Dash,

                    // The dash is art of its own, so it is not the faint checked mark that needs dimming.
                    IndeterminateOpacity = 1f
                },
                CheckBoxSource.Widget => _ => new FlaggedCheck(),
                _ => null
            };

            UpdateStatus();
        }

        /// <summary>Where the header cells come from.</summary>
        private enum HeaderCellMode
        {
            /// <summary>The table's own cell.</summary>
            Default,

            /// <summary>The table's caption with a glyph beside it, which is the filter affordance's shape.</summary>
            Glyph,

            /// <summary>A cell of the consumer's own, leaving the caption out entirely.</summary>
            Own
        }

        /// <summary>
        /// Swaps where the header cells come from. The two consumer routes are the ones worth telling
        /// apart by eye: keeping the caption leaves the header still writing to it - text, and the cap
        /// that ellipsizes a narrow column - while dropping it puts the cell on its own, including the
        /// width an Auto column is sized to.
        /// </summary>
        /// <param name="mode">Where the next set of cells comes from.</param>
        private void SetHeaderCells(HeaderCellMode mode)
        {
            _headerCells = mode;

            _table.HeaderCellFactory = mode switch
            {
                HeaderCellMode.Glyph => context =>
                {
                    var cell = new HorizontalStackPanel { VerticalAlignment = VerticalAlignment.Center };

                    cell.Widgets.Add(context.Caption);
                    cell.Widgets.Add(new MyraLabel(" *", MyraLabel.TextStyle.P)
                    {
                        Wrap = false,
                        TextColor = Color.Gold
                    });

                    if (context.SortMarker != null)
                    {
                        cell.Widgets.Add(context.SortMarker);
                    }

                    return cell;
                },
                HeaderCellMode.Own => context =>
                    new MyraLabel($"<< {context.Column.Header.ToUpperInvariant()} >>", MyraLabel.TextStyle.P)
                    {
                        Wrap = false,
                        TextColor = Color.Orange
                    },
                _ => null
            };

            UpdateStatus();
        }

        /// <summary>Nothing loaded and nothing exhausted, which is the Loading state.</summary>
        private void LoadLoading()
        {
            _table.Filter = null;
            _table.Sort.Clear();
            _table.Source = new StubSource(0, null, false, _ => null);
            UpdateStatus();
        }

        /// <summary>Known count, most rows absent - every third row has data, the rest are placeholders.</summary>
        private void LoadSparse()
        {
            _table.Filter = null;
            _table.Sort.Clear();
            _table.Source = new StubSource(500, 500, true,
                index => index % 3 == 0 ? new TestRow($"Loaded row {index}", index, false) : null);
            UpdateStatus();
        }

        /// <summary>
        /// Deliberately avoids <see cref="VirtualTable{T}.Selection"/>: that takes a snapshot, which copies
        /// the key set, and this runs on every scroll event. Use the Count button for the exact figure.
        /// </summary>
        private void UpdateStatus()
        {
            _status.Text =
                $"rows {_table.RowCount}   pool {_table.PoolSize}   offset {_table.ScrollOffset}   " +
                $"state {_table.State}   sel {_table.SelectionState}   " +
                $"header {(_table.ShowHeader ? "on" : "off")}   " +
                $"stick {_table.StickEdges}{(_table.IsSticking ? " (held)" : string.Empty)}   " +
                $"menu {(_table.ContextMenu.Factory == null ? "off" : _table.ContextMenu.SelectionMode.ToString())}   " +
                $"cursor {_table.FocusedRowIndex}" +
                $"{(_table.IsBusy ? "   busy" : string.Empty)}" +
                (_lastEvent.Length == 0 ? string.Empty : $"   [{_lastEvent}]");

            RefreshStateButtons();
        }

        private void ReportSelectionCount()
        {
            TableSelection selection = _table.Selection;

            _lastEvent =
                $"selected {selection.Count?.ToString() ?? "unknown"}" +
                (selection.IsInverted ? $", {selection.Keys.Count} excluded" : string.Empty);

            UpdateStatus();
        }

        /// <summary>Where the selection column's boxes come from.</summary>
        private enum CheckBoxSource
        {
            /// <summary>The shipped box, wearing the skin's check art.</summary>
            Skin,

            /// <summary>The shipped box, wearing art the consumer supplied.</summary>
            Art,

            /// <summary>A consumer's own widget, drawing itself.</summary>
            Widget
        }

        /// <summary>
        /// Check art built here rather than skinned, for the consumer route that supplies images: a
        /// hollow square, a filled one, and a dash for the header's partial state.
        /// </summary>
        /// <remarks>Built once - a texture per box would leave one per pooled cell behind.</remarks>
        private static class CheckArt
        {
            private const int SizePx = 13;

            private static TextureRegion _frame;
            private static TextureRegion _frameOver;
            private static TextureRegion _tick;
            private static TextureRegion _dash;

            public static IImage Frame => _frame ??= Build((x, y) =>
                IsEdge(x, y) ? new Color(170, 170, 170) : Color.Transparent);

            // Set as well as the frame: anything left unset is filled from the skin, and a skinned frame
            // under this art reads as the box changing shape on hover.
            public static IImage FrameOver => _frameOver ??= Build((x, y) =>
                IsEdge(x, y) ? new Color(240, 240, 240) : Color.Transparent);

            public static IImage Tick => _tick ??= Build((x, y) =>
                x >= 3 && y >= 3 && x <= SizePx - 4 && y <= SizePx - 4
                    ? new Color(120, 220, 140)
                    : Color.Transparent);

            public static IImage Dash => _dash ??= Build((x, y) =>
                y >= 5 && y <= 7 && x >= 3 && x <= SizePx - 4
                    ? new Color(240, 190, 90)
                    : Color.Transparent);

            private static bool IsEdge(int x, int y) =>
                x == 0 || y == 0 || x == SizePx - 1 || y == SizePx - 1;

            private static TextureRegion Build(Func<int, int, Color> shade)
            {
                var texture = new Texture2D(MyraEnvironment.GraphicsDevice, SizePx, SizePx);
                var pixels = new Color[SizePx * SizePx];

                for (int y = 0; y < SizePx; y++)
                {
                    for (int x = 0; x < SizePx; x++)
                    {
                        pixels[y * SizePx + x] = shade(x, y);
                    }
                }

                texture.SetData(pixels);

                return new TextureRegion(texture);
            }
        }

        private sealed class FlaggedCheck : TableCheckBox<TestRow>
        {
            private const int SizePx = 13;

            private static readonly SolidBrush Frame = new SolidBrush(new Color(255, 255, 255) * 0.35f);
            private static readonly SolidBrush Plain = new SolidBrush(new Color(140, 190, 255) * 0.9f);
            private static readonly SolidBrush Flagged = new SolidBrush(new Color(255, 170, 90) * 0.9f);

            private bool _flagged;

            public override void Bind(in TableCheckContext<TestRow> context)
            {
                _flagged = context.HasItem && context.Item.Flagged;
                base.Bind(context);
            }

            public override void InternalRender(RenderContext context)
            {
                Rectangle bounds = ActualBounds;
                if (bounds.Width <= 0 || bounds.Height <= 0)
                    return;

                Frame.Draw(context, bounds, Color.White * context.Opacity);

                if (State == CheckState.Unchecked)
                    return;

                var inner = new Rectangle(bounds.X + 3, bounds.Y + 3, bounds.Width - 6, bounds.Height - 6);
                SolidBrush fill = _flagged ? Flagged : Plain;
                float opacity = State == CheckState.Checked ? 1f : IndeterminateOpacity;

                fill.Draw(context, inner, Color.White * (context.Opacity * opacity));
            }

            protected override Point InternalMeasure(Point availableSize) => new Point(SizePx, SizePx);
        }

        private sealed class TestRow
        {
            public string Name { get; }

            public int Level { get; }

            public bool Flagged { get; }

            public TestRow(string name, int level, bool flagged)
            {
                Name = name;
                Level = level;
                Flagged = flagged;
            }
        }

        /// <summary>
        /// Source that answers from a callback instead of a list, so the bed can produce rows that are
        /// not resident and a count that is not known. No mailbox: nothing here is asynchronous.
        /// </summary>
        private sealed class StubSource : ITableSource<TestRow>
        {
            private readonly Func<int, TestRow> _rowAt;

            public int LoadedCount { get; }

            public int? TotalCount { get; }

            public bool IsExhausted { get; }

            public bool IsBusy => false;

            public event EventHandler RowsAvailable
            {
                add { }
                remove { }
            }

            public StubSource(int loadedCount, int? totalCount, bool isExhausted, Func<int, TestRow> rowAt)
            {
                LoadedCount = loadedCount;
                TotalCount = totalCount;
                IsExhausted = isExhausted;
                _rowAt = rowAt;
            }

            public bool TryGetRow(int index, out TestRow item)
            {
                item = _rowAt(index);

                return item != null;
            }

            public object GetKey(int index) => _rowAt(index);

            public bool TryGetIndexOf(object key, out int index)
            {
                index = 0;

                return false;
            }

            public void EnsureRows(TableQuery<TestRow> query)
            {
            }

            public bool TryDequeuePage(out RowPage<TestRow> page)
            {
                page = default;

                return false;
            }

            public void Refresh()
            {
            }

            public void CancelAll()
            {
            }
        }
    }
}
