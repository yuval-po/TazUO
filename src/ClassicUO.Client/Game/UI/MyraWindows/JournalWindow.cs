#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Game.UI.Controls.ResizableComponents;
using ClassicUO.Game.UI.MyraWindows.Widgets;
using ClassicUO.Game.UI.MyraWindows.Widgets.Virtualization;
using Microsoft.Xna.Framework;
using Myra.Graphics2D;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Virtualization;
using MyraLabelWidget = Myra.Graphics2D.UI.Label;

namespace ClassicUO.Game.UI.MyraWindows
{
    /// <summary>
    /// The journal on a virtualized table: widget count is bounded by the viewport rather than by the
    /// history cap, and the view follows new messages unless the user has scrolled away from the bottom.
    /// </summary>
    /// <remarks>
    /// Mirrors <see cref="JournalManager.Entries"/> into its own list rather than reading the deque
    /// directly: the deque is not thread safe and <see cref="JournalManager.Add"/> does not promise to run
    /// on the UI thread, so a layout pass enumerating it could read a torn state. The mirror is refilled
    /// in <see cref="Update"/>, on the UI thread, and the rebuild only ever walks the mirror.
    /// <para>
    /// The deque also recycles entry objects at the history cap, so a reference names a slot rather than a
    /// message. Selection keys are therefore <see cref="JournalEntry.Sequence"/>, never the reference.
    /// </para>
    /// </remarks>
    public class JournalWindow : MyraControl
    {
        #region Private members

        private const int DefaultWidth = 760;
        private const int DefaultHeight = 420;
        private const int TimeColumnWidth = 72;
        private const int NameColumnWidth = 130;
        private const int RowHeight = 18;
        private const int FilterBoxWidth = 220;

        private readonly VirtualTable<JournalEntry> _table;
        private readonly InMemoryRowSource<JournalEntry> _source;
        private readonly MyraInputBox _search;
        private readonly MyraLabel _status;

        /// <summary>UI-thread mirror of the journal deque; see the class remarks.</summary>
        private readonly List<JournalEntry> _rows = new(Constants.MAX_JOURNAL_HISTORY_COUNT);

        /// <summary>Set off-thread when a message lands, cleared by <see cref="Update"/>.</summary>
        private volatile bool _entriesChanged = true;

        /// <summary>Text types the user has switched on. Empty shows nothing, which is a valid state.</summary>
        private readonly HashSet<TextType> _shown = new()
        {
            TextType.CLIENT,
            TextType.SYSTEM,
            TextType.OBJECT,
            TextType.GUILD_ALLY
        };

        #endregion

        #region Ctor

        public JournalWindow() : base(TazLang.Get("journalwindow_title"))
        {
            _rootWindow.Width = DefaultWidth;
            _rootWindow.Height = DefaultHeight;
            _rootWindow.Props.Resize.ScrollerMode = ScrollViewerMode.None;

            _source = new InMemoryRowSource<JournalEntry>(_rows)
            {
                // Entry objects are recycled, so the reference names a slot rather than a message.
                KeySelector = static entry => entry.Sequence
            };

            _table = new VirtualTable<JournalEntry>
            {
                Source = _source,
                RowSizing = RowSizing.Pixels(RowHeight),
                RowSelection = { Mode = TableSelectionMode.Multi },

                // The journal is read bottom-up: new messages pull the view down, but only while the user
                // is already there. Scrolling up to read holds position.
                StickEdges = StickEdges.End,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            _table.Columns.Add(new TimeColumn(TazLang.Get("journalwindow_col_time")));
            _table.Columns.Add(TableColumn.Text<JournalEntry>(
                TazLang.Get("journalwindow_col_name"),
                static entry => entry.Name ?? string.Empty,
                ColumnSizing.Pixels(NameColumnWidth)
            ));
            _table.Columns.Add(new HueTextColumn<JournalEntry>(
                TazLang.Get("journalwindow_col_text"),
                static entry => entry.Text ?? string.Empty,
                static entry => entry.Hue,
                ColumnSizing.Fill()
            ));

            _search = new MyraInputBox
            {
                HintText = TazLang.Get("journalwindow_search_hint"),
                Width = FilterBoxWidth
            };
            _search.TextChangedByUser += (_, _) => ApplyTerms();

            _status = new MyraLabel(string.Empty, MyraLabel.TextStyle.P) { Wrap = false, ClipToBounds = true };

            var root = new VerticalStackPanel
            {
                Spacing = MyraStyle.STANDARD_SPACING,
                Padding = new Thickness(4)
            };

            root.Widgets.Add(BuildToolbar());
            root.Widgets.Add(_table);
            root.Widgets.Add(_status);

            // Right-click is the table's context-menu gesture, so the window must not eat it.
            CanCloseWithRightClick = false;

            _table.RowsLoaded += (_, _) => UpdateStatus();
            EventSink.JournalEntryAdded += OnEntryAdded;

            SetRootContent(root);
            CenterInViewPort();
            ApplyTerms();
        }

        #endregion

        #region Public methods

        /// <summary>Brings the journal up, reusing the open one if there is one.</summary>
        public static void Show()
        {
            foreach (IGui gui in UIManager.Gumps)
            {
                if (gui is JournalWindow existing)
                {
                    existing.BringOnTop();

                    return;
                }
            }

            UIManager.Add(new JournalWindow());
        }

        /// <summary>
        /// Brings the mirror up to date, which is the only point the journal deque is read.
        /// </summary>
        public override void Update()
        {
            if (_entriesChanged)
            {
                _entriesChanged = false;
                _rows.Clear();
                _rows.AddRange(JournalManager.Entries);
                _source.Refresh();
                UpdateStatus();
            }

            base.Update();
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            EventSink.JournalEntryAdded -= OnEntryAdded;
            base.Dispose();
        }

        #endregion

        #region Private methods

        private Widget BuildToolbar()
        {
            var row = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalSpacing = MyraStyle.STANDARD_SPACING,
                VerticalSpacing = MyraStyle.STANDARD_SPACING
            };

            row.Widgets.Add(_search);

            foreach (TextType type in new[] { TextType.CLIENT, TextType.SYSTEM, TextType.OBJECT, TextType.GUILD_ALLY })
            {
                TextType captured = type;
                var toggle = new MyraCheckButton(
                    TazLang.Get("journalwindow_type_" + captured.ToString().ToLowerInvariant()),
                    _shown.Contains(captured)
                );

                toggle.PressedChanged += (_, _) =>
                {
                    if (toggle.IsPressed)
                    {
                        _shown.Add(captured);
                    }
                    else
                    {
                        _shown.Remove(captured);
                    }

                    ApplyTerms();
                };

                row.Widgets.Add(toggle);
            }

            row.Widgets.Add(new MyraButton(TazLang.Get("journalwindow_copy"), CopySelection));
            row.Widgets.Add(new MyraButton(TazLang.Get("journalwindow_to_latest"), ScrollToLatest));

            return row;
        }

        /// <summary>
        /// Pushes the search text and the type toggles at the source.
        /// </summary>
        /// <remarks>
        /// The type test is a predicate rather than a filter clause: a clause needs a column to hang off
        /// and nothing displays <see cref="JournalEntry.TextType"/>. Both terms are copied into locals
        /// first, so the closure reads nothing the UI can mutate underneath a rebuild.
        /// </remarks>
        private void ApplyTerms()
        {
            string needle = _search.Text ?? string.Empty;
            TextType[] shown = new TextType[_shown.Count];
            _shown.CopyTo(shown);

            _source.Predicate = entry => Array.IndexOf(shown, entry.TextType) >= 0
                && (needle.Length == 0
                    || (entry.Text?.Contains(needle, StringComparison.CurrentCultureIgnoreCase) ?? false)
                    || (entry.Name?.Contains(needle, StringComparison.CurrentCultureIgnoreCase) ?? false));

            UpdateStatus();
        }

        /// <summary>
        /// Notes that the journal has moved on. May run off the UI thread, so it touches nothing but the
        /// flag <see cref="Update"/> reads.
        /// </summary>
        private void OnEntryAdded(object? sender, JournalEntry entry) => _entriesChanged = true;

        private void ScrollToLatest()
        {
            int last = _table.RowCount - 1;

            if (last >= 0)
            {
                _table.ScrollToIndex(last);
            }
        }

        private void UpdateStatus() =>
            _status.Text = string.Format(
                TazLang.Get("journalwindow_status"),
                _table.RowCount,
                JournalManager.Entries.Count
            );

        /// <summary>
        /// Puts the selected lines on the clipboard, oldest first.
        /// </summary>
        /// <remarks>
        /// Reads <see cref="VirtualTable{T}.SelectedRows"/>, which is partial under an inverted selection -
        /// "select all" then copy yields the loaded rows, which for a journal capped at its history is all
        /// of them.
        /// </remarks>
        private void CopySelection()
        {
            var rows = new List<SelectedRow<JournalEntry>>(_table.SelectedRows);
            rows.Sort(static (left, right) => left.Index.CompareTo(right.Index));

            var text = new StringBuilder();

            foreach (SelectedRow<JournalEntry> row in rows)
            {
                if (!row.IsLoaded || row.Item == null)
                {
                    continue;
                }

                text.Append(row.Item.Time.ToString("HH:mm:ss")).Append("  ");

                if (!string.IsNullOrEmpty(row.Item.Name))
                {
                    text.Append(row.Item.Name).Append(": ");
                }

                text.AppendLine(row.Item.Text);
            }

            if (text.Length > 0)
            {
                SDL3.SDL.SDL_SetClipboardText(text.ToString());
            }
        }

        #endregion

        /// <summary>The arrival time, which is a format of one field rather than a field of its own.</summary>
        private sealed class TimeColumn : TableColumn<JournalEntry, DateTime>
        {
            public TimeColumn(string header)
                : base(header, static entry => entry.Time, ColumnSizing.Pixels(TimeColumnWidth), null)
            {
            }

            public override Widget CreateCell() =>
                new MyraLabelWidget { Wrap = false, ClipToBounds = true };

            public override void Bind(Widget cell, JournalEntry item) =>
                ((MyraLabelWidget)cell).Text = item.Time.ToString("HH:mm:ss");

            public override void BindPlaceholder(Widget cell) => ((MyraLabelWidget)cell).Text = string.Empty;

            public override IComparer<JournalEntry>? CreateComparer(bool descending) =>
                Comparer<JournalEntry>.Create((left, right) =>
                {
                    int order = left.Sequence.CompareTo(right.Sequence);

                    return descending ? -order : order;
                });
        }
    }
}
