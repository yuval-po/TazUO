#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Myra.Graphics2D.UI.Virtualization;

namespace ClassicUO.Game.UI.MyraWindows.Widgets.Virtualization
{
    /// <summary>
    /// Translates a <see cref="FilterClause{T}"/> into a parameterised SQLite <c>WHERE</c> fragment.
    /// <para>
    /// Lives here rather than in the table's own assembly: a UI toolkit emitting SQL is a scope smell, and
    /// dialect handling - identifier quoting, <c>LIKE</c> escaping, collation names, placeholder prefixes -
    /// has no natural end.
    /// </para>
    /// <para>
    /// <b>Null handling follows the in-memory visitor, not SQL.</b> A clause must mean the same thing
    /// wherever it runs, and SQL's three-valued logic disagrees: <c>col &lt;&gt; 'x'</c> drops rows where
    /// <c>col</c> is NULL, while <c>!Equals</c> keeps them. Every negation is wrapped in
    /// <c>COALESCE(..., 1)</c> so an unknown stays true, matching what the table shows for the same filter
    /// over resident rows.
    /// </para>
    /// </summary>
    /// <typeparam name="T">Row type the clause tests.</typeparam>
    public sealed class SqliteFilterVisitor<T> : IFilterVisitor<T>
    {
        private const char LikeEscape = '\\';

        private readonly StringBuilder _sql = new();
        private readonly List<object?> _parameters = new();


        /// <summary>Translates a clause tree.</summary>
        /// <param name="clause">Tree to translate.</param>
        /// <returns>The fragment and its values.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="clause"/> is null.</exception>
        /// <exception cref="NotSupportedException">A column has no <see cref="TableColumn{T}.RemoteKey"/>,
        /// or a text clause asks for a comparison SQLite cannot express.</exception>
        public static SqlFilter Translate(FilterClause<T> clause)
        {
            if (clause == null)
            {
                throw new ArgumentNullException(nameof(clause));
            }

            SqliteFilterVisitor<T> visitor = new();
            clause.Accept(visitor);

            return new SqlFilter(visitor._sql.ToString(), visitor._parameters);
        }

        /// <inheritdoc />
        public void VisitAnd(IReadOnlyList<FilterClause<T>> children) => VisitNary(children, " AND ", "1");

        /// <inheritdoc />
        public void VisitOr(IReadOnlyList<FilterClause<T>> children) => VisitNary(children, " OR ", "0");

        /// <inheritdoc />
        public void VisitNot(FilterClause<T> inner)
        {
            if (inner == null)
            {
                throw new ArgumentNullException(nameof(inner));
            }

            // COALESCE, not a bare NOT: NOT(NULL) is NULL, which SQL treats as not-matching, where the
            // in-memory visitor would have kept the row.
            _sql.Append("COALESCE(NOT (");
            inner.Accept(this);
            _sql.Append("), 1)");
        }

        /// <inheritdoc />
        public void VisitCompare<TValue>(TableColumn<T, TValue> column, CompareOp op, TValue value)
        {
            string identifier = Identifier(column);

            string collation = Collation(column);

            if (op == CompareOp.NotEqual)
            {
                _sql.Append("COALESCE(")
                    .Append(identifier)
                    .Append(collation)
                    .Append(" <> ")
                    .Append(Bind(value))
                    .Append(", 1)");

                return;
            }

            _sql.Append(identifier).Append(collation).Append(Operator(op)).Append(Bind(value));
        }

        /// <inheritdoc />
        public void VisitText(TextColumn<T> column, TextOp op, string value, StringComparison comparison)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            string identifier = Identifier(column);
            bool caseSensitive = CaseSensitive(comparison);

            if (op == TextOp.Equals)
            {
                // Equality does honour COLLATE, unlike the matching operators below.
                _sql.Append(identifier)
                    .Append(caseSensitive ? " COLLATE BINARY" : " COLLATE NOCASE")
                    .Append(" = ")
                    .Append(Bind(value));

                return;
            }

            if (caseSensitive)
            {
                // GLOB, not LIKE COLLATE BINARY: SQLite's LIKE ignores collation entirely and always folds
                // ASCII case, so a collated LIKE silently matches case-insensitively. GLOB is the
                // case-sensitive matcher, with its own wildcards and no ESCAPE clause.
                _sql.Append(identifier).Append(" GLOB ").Append(Bind(Pattern(op, EscapeGlob(value), '*')));

                return;
            }

            _sql.Append(identifier)
                .Append(" LIKE ")
                .Append(Bind(Pattern(op, EscapeLike(value), '%')))
                .Append(" ESCAPE '")
                .Append(LikeEscape)
                .Append('\'');
        }

        /// <inheritdoc />
        public void VisitIn<TValue>(TableColumn<T, TValue> column, CompareOp op, IReadOnlyList<TValue> values)
        {
            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }

            if (values.Count == 0)
            {
                _sql.Append('0');

                return;
            }

            string identifier = Identifier(column);
            string collation = Collation(column);

            // Equality is the one SQLite has a set operator for; every other test becomes the disjunction
            // it means, which is what the clause carrying its operator exists to let each dialect decide.
            if (op != CompareOp.Equal)
            {
                _sql.Append('(');

                for (int i = 0; i < values.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(" OR ");
                    }

                    VisitCompare(column, op, values[i]);
                }

                _sql.Append(')');

                return;
            }

            _sql.Append(identifier).Append(collation).Append(" IN (");

            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(Bind(values[i]));
            }

            _sql.Append(')');
        }

        /// <inheritdoc />
        public void VisitTextIn(
            TextColumn<T> column,
            TextOp op,
            IReadOnlyList<string> values,
            StringComparison comparison
        )
        {
            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }

            if (values.Count == 0)
            {
                _sql.Append('0');

                return;
            }

            // SQLite has no LIKE ANY, so a text set is the disjunction. A dialect that has one emits it
            // here instead, which is the point of keeping the set a clause rather than flattening it.
            _sql.Append('(');

            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(" OR ");
                }

                VisitText(column, op, values[i], comparison);
            }

            _sql.Append(')');
        }

        /// <inheritdoc />
        /// <remarks>
        /// The disjunction the search means, since plain SQL has no full-text operator. A database with FTS
        /// behind it emits one <c>MATCH</c> here instead, which is why the search stays one clause.
        /// </remarks>
        public void VisitFreeText(FreeTextClause<T> clause)
        {
            if (clause == null)
            {
                throw new ArgumentNullException(nameof(clause));
            }

            _sql.Append('(');

            for (int term = 0; term < clause.Terms.Count; term++)
            {
                if (term > 0)
                {
                    _sql.Append(" AND ");
                }

                _sql.Append('(');

                for (int column = 0; column < clause.Columns.Count; column++)
                {
                    if (column > 0)
                    {
                        _sql.Append(" OR ");
                    }

                    TextColumn<T> target = clause.Columns[column];

                    VisitText(target, clause.Op, clause.Terms[term], target.Comparison);
                }

                _sql.Append(')');
            }

            _sql.Append(')');
        }

        /// <inheritdoc />
        /// <exception cref="NotSupportedException">Always - a delegate cannot be expressed as SQL.</exception>
        public void VisitPredicate(PredicateClause<T> clause) =>
            throw new NotSupportedException(
                $"'{clause?.Description ?? "a custom test"}' is an in-memory test and has no SQL to run as.");

        /// <inheritdoc />
        public void VisitNull<TValue>(TableColumn<T, TValue> column, bool isNull) =>
            _sql.Append(Identifier(column)).Append(isNull ? " IS NULL" : " IS NOT NULL");

        private void VisitNary(IReadOnlyList<FilterClause<T>> children, string separator, string whenEmpty)
        {
            if (children == null)
            {
                throw new ArgumentNullException(nameof(children));
            }

            if (children.Count == 0)
            {
                _sql.Append(whenEmpty);

                return;
            }

            _sql.Append('(');

            for (int i = 0; i < children.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(separator);
                }

                children[i].Accept(this);
            }

            _sql.Append(')');
        }

        /// <summary>
        /// Quoted column name for a column that has one.
        /// </summary>
        /// <param name="column">Column to name.</param>
        /// <returns>The quoted identifier.</returns>
        /// <exception cref="NotSupportedException">The column is in-memory only.</exception>
        private static string Identifier(TableColumn<T> column)
        {
            if (column == null)
            {
                throw new ArgumentNullException(nameof(column));
            }

            if (string.IsNullOrEmpty(column.RemoteKey))
            {
                // Dropping the clause instead would quietly return the wrong rows.
                throw new NotSupportedException(
                    $"Column \"{column.Header}\" has no RemoteKey, so it cannot be filtered by the server.");
            }

            return "\"" + column.RemoteKey!.Replace("\"", "\"\"") + "\"";
        }

        private static string Operator(CompareOp op) => op switch
        {
            CompareOp.Equal => " = ",
            CompareOp.Less => " < ",
            CompareOp.LessOrEqual => " <= ",
            CompareOp.Greater => " > ",
            CompareOp.GreaterOrEqual => " >= ",
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown compare operator.")
        };

        /// <summary>Wraps an already-escaped needle in the wildcards for its operator.</summary>
        private static string Pattern(TextOp op, string needle, char wildcard) => op switch
        {
            TextOp.Contains => wildcard + needle + wildcard,
            TextOp.StartsWith => needle + wildcard,
            TextOp.EndsWith => wildcard + needle,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown text operator.")
        };

        /// <summary>
        /// Whether a comparison asks for case sensitivity.
        /// </summary>
        /// <param name="comparison">Comparison the clause asked for.</param>
        /// <returns>True for <see cref="StringComparison.Ordinal"/>.</returns>
        /// <exception cref="NotSupportedException">The comparison is culture-aware. SQLite offers byte-wise
        /// comparison and ASCII case folding and nothing else; there is no honest mapping, and guessing one
        /// would make the same clause mean different things in different places.</exception>
        /// <summary>
        /// The <c>COLLATE</c> a column's comparisons carry, empty for anything that is not text.
        /// </summary>
        /// <typeparam name="TValue">Column's value type.</typeparam>
        /// <param name="column">Column being compared.</param>
        /// <returns>The clause, with its leading space, or an empty string.</returns>
        /// <remarks>
        /// A text column states its own <see cref="TextColumn{T}.Comparison"/> and every test on it has to
        /// agree. Anything else has no collation to speak of, and SQLite rejects one on a numeric
        /// comparison.
        /// </remarks>
        private static string Collation<TValue>(TableColumn<T, TValue> column) =>
            column is TextColumn<T> text
                ? CaseSensitive(text.Comparison) ? " COLLATE BINARY" : " COLLATE NOCASE"
                : string.Empty;

        private static bool CaseSensitive(StringComparison comparison) => comparison switch
        {
            StringComparison.Ordinal => true,
            StringComparison.OrdinalIgnoreCase => false,
            _ => throw new NotSupportedException(
                $"SQLite has no collation matching {comparison}. Use Ordinal or OrdinalIgnoreCase.")
        };

        /// <summary>
        /// Escapes the wildcards GLOB recognises. GLOB has no escape clause, so a literal is spelled as a
        /// one-character class instead.
        /// </summary>
        private static string EscapeGlob(string value)
        {
            StringBuilder escaped = new(value.Length);

            foreach (char character in value)
            {
                if (character is '*' or '?' or '[')
                {
                    escaped.Append('[').Append(character).Append(']');

                    continue;
                }

                escaped.Append(character);
            }

            return escaped.ToString();
        }

        /// <summary>Escapes the wildcards <c>LIKE</c> recognises, and the escape character itself.</summary>
        private static string EscapeLike(string value)
        {
            StringBuilder escaped = new(value.Length);

            foreach (char character in value)
            {
                if (character is '%' or '_' or LikeEscape)
                {
                    escaped.Append(LikeEscape);
                }

                escaped.Append(character);
            }

            return escaped.ToString();
        }

        /// <summary>Records a value and returns the placeholder standing for it.</summary>
        private string Bind(object? value)
        {
            _parameters.Add(Normalize(value));

            return SqlFilter.ParameterName(_parameters.Count - 1);
        }

        /// <summary>
        /// Converts a value to something the SQLite provider binds directly. Enums and booleans have no
        /// storage class of their own.
        /// </summary>
        private static object? Normalize(object? value) => value switch
        {
            null => null,
            bool flag => flag ? 1L : 0L,
            Enum enumeration => Convert.ToInt64(enumeration, CultureInfo.InvariantCulture),
            _ => value
        };
    }
}
