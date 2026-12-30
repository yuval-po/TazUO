#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Virtualization;
using MyraLabelWidget = Myra.Graphics2D.UI.Label;
using UoTextBox = ClassicUO.Game.UI.Controls.TextBox;

namespace ClassicUO.Game.UI.MyraWindows.Widgets.Virtualization
{
    /// <summary>
    /// A text column whose cells take their colour from the row's UO hue, so journal-style content keeps
    /// the colouring the server sent it with.
    /// </summary>
    /// <remarks>
    /// Hue resolution goes through the client's hue tables, so a cell is only as cheap as that lookup -
    /// hence the per-column cache rather than a lookup per bind.
    /// </remarks>
    /// <typeparam name="T">Row type.</typeparam>
    public sealed class HueTextColumn<T> : TableColumn<T, string>
    {
        #region Private members

        private readonly Func<T, ushort> _hueAccessor;
        private readonly Dictionary<ushort, Color> _colors = new();

        #endregion

        #region Ctor

        /// <summary>Creates a hue-coloured text column.</summary>
        /// <param name="header">Header caption.</param>
        /// <param name="accessor">Reads the cell's text.</param>
        /// <param name="hueAccessor">Reads the row's hue.</param>
        /// <param name="sizing">How the column is sized.</param>
        /// <param name="remoteKey">Column name a remote source filters on, or null for none.</param>
        /// <exception cref="ArgumentNullException">Any argument is null.</exception>
        public HueTextColumn(
            string header,
            Func<T, string> accessor,
            Func<T, ushort> hueAccessor,
            ColumnSizing? sizing = null,
            string? remoteKey = null
        )
            : base(header, accessor, sizing, remoteKey)
        {
            _hueAccessor = hueAccessor ?? throw new ArgumentNullException(nameof(hueAccessor));
        }

        #endregion

        #region Public methods

        /// <inheritdoc />
        public override Widget CreateCell() =>
            new MyraLabelWidget { Wrap = false, ClipToBounds = true };

        /// <inheritdoc />
        public override void Bind(Widget cell, T item)
        {
            var label = (MyraLabelWidget)cell;

            label.Text = Accessor(item) ?? string.Empty;
            label.TextColor = ColorFor(_hueAccessor(item));
        }

        /// <inheritdoc />
        public override void BindPlaceholder(Widget cell) => ((MyraLabelWidget)cell).Text = string.Empty;

        /// <inheritdoc />
        public override IComparer<T>? CreateComparer(bool descending) =>
            Comparer<T>.Create((left, right) =>
            {
                var order = string.Compare(Accessor(left), Accessor(right), StringComparison.CurrentCultureIgnoreCase);

                return descending ? -order : order;
            });

        #endregion

        #region Private methods

        private Color ColorFor(ushort hue)
        {
            if (_colors.TryGetValue(hue, out Color cached))
            {
                return cached;
            }

            Color resolved = hue == 0 ? Color.White : UoTextBox.ConvertHueToColor(hue);
            _colors[hue] = resolved;

            return resolved;
        }

        #endregion
    }
}
