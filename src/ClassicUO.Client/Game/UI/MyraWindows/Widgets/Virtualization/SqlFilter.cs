#nullable enable

using System;
using System.Collections.Generic;

namespace ClassicUO.Game.UI.MyraWindows.Widgets.Virtualization
{
    /// <summary>
    /// A translated filter: a boolean SQL fragment and the values its placeholders stand for.
    /// </summary>
    /// <remarks>
    /// The fragment is already parenthesised, so it drops straight after a <c>WHERE</c> or beside another
    /// condition with <c>AND</c>. Values are never interpolated into it.
    /// </remarks>
    public readonly struct SqlFilter
    {
        /// <summary>The fragment, with <c>@p0</c>-style placeholders.</summary>
        public string Sql { get; }

        /// <summary>Values for the placeholders, in order: <c>@p0</c> is <c>Parameters[0]</c>.</summary>
        public IReadOnlyList<object?> Parameters { get; }

        /// <summary>Creates a translated filter.</summary>
        /// <param name="sql">The fragment.</param>
        /// <param name="parameters">Values for its placeholders.</param>
        /// <exception cref="ArgumentNullException">Either argument is null.</exception>
        public SqlFilter(string sql, IReadOnlyList<object?> parameters)
        {
            Sql = sql ?? throw new ArgumentNullException(nameof(sql));
            Parameters = parameters ?? throw new ArgumentNullException(nameof(parameters));
        }

        /// <summary>Name of the placeholder at a position, for binding.</summary>
        /// <param name="index">Placeholder position.</param>
        /// <returns>The name, including its prefix.</returns>
        public static string ParameterName(int index) => "@p" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
