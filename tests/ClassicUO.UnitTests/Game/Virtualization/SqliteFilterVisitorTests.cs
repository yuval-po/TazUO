using System;
using System.Collections.Generic;
using ClassicUO.Game.UI.MyraWindows.Widgets.Virtualization;
using FluentAssertions;
using Myra.Graphics2D.UI.Virtualization;
using Xunit;

namespace ClassicUO.UnitTests.Game.Virtualization
{
    /// <summary>
    /// Translation of the filter AST into SQLite. The load-bearing property is that a clause means the
    /// same thing here as it does over resident rows, which SQL's three-valued logic does not give for
    /// free.
    /// </summary>
    public class SqliteFilterVisitorTests
    {
        private sealed class Entry
        {
            public string Name { get; set; }

            public int Level { get; set; }

            public int? Score { get; set; }
        }

        private static TextColumn<Entry> Name(string remoteKey = "name") =>
            TableColumn.Text<Entry>("Name", e => e.Name, remoteKey: remoteKey);

        private static NumberColumn<Entry, int> Level() =>
            TableColumn.Number<Entry, int>("Level", e => e.Level, remoteKey: "level");

        private static NumberColumn<Entry, int?> Score() =>
            TableColumn.Number<Entry, int?>("Score", e => e.Score, remoteKey: "score");

        private static SqlFilter Translate(FilterClause<Entry> clause) =>
            SqliteFilterVisitor<Entry>.Translate(clause);

        #region Comparisons

        [Fact]
        public void EqualBindsItsValue()
        {
            SqlFilter filter = Translate(Level().Equal(3));

            filter.Sql.Should().Be("\"level\" = @p0");
            filter.Parameters.Should().Equal(3);
        }

        [Theory]
        [InlineData("<")]
        [InlineData("<=")]
        [InlineData(">")]
        [InlineData(">=")]
        public void EveryOrderingOperatorIsEmitted(string expected)
        {
            FilterClause<Entry> clause = expected switch
            {
                "<" => Level().Less(3),
                "<=" => Level().LessOrEqual(3),
                ">" => Level().Greater(3),
                _ => Level().GreaterOrEqual(3)
            };

            Translate(clause).Sql.Should().Be($"\"level\" {expected} @p0");
        }

        [Fact]
        public void NotEqualKeepsRowsWhoseValueIsNull()
        {
            // Bare "col <> ?" drops them, where the in-memory visitor keeps them.
            SqlFilter filter = Translate(Score().NotEqual(3));

            filter.Sql.Should().Be("COALESCE(\"score\" <> @p0, 1)");
        }

        [Fact]
        public void BetweenBecomesTwoBoundsAndTwoParameters()
        {
            SqlFilter filter = Translate(Level().Between(2, 7));

            filter.Sql.Should().Be("(\"level\" >= @p0 AND \"level\" <= @p1)");
            filter.Parameters.Should().Equal(2, 7);
        }

        #endregion

        #region Text

        [Fact]
        public void ContainsWrapsThePatternInWildcards()
        {
            SqlFilter filter = Translate(Name().Contains("boat"));

            filter.Sql.Should().Be("\"name\" LIKE @p0 ESCAPE '\\'");
            filter.Parameters.Should().Equal("%boat%");
        }

        [Fact]
        public void StartsWithAndEndsWithAnchorTheirSide()
        {
            Translate(Name().StartsWith("bo")).Parameters.Should().Equal("bo%");
            Translate(Name().EndsWith("at")).Parameters.Should().Equal("%at");
        }

        [Fact]
        public void MatchingPicksTheOperatorThatHonoursTheComparison()
        {
            // LIKE ignores COLLATE outright and always folds ASCII case, so a case-sensitive match has to
            // be GLOB. Asserting the SQL alone would never have caught that - see the execution tests.
            Translate(Name().Contains("x", StringComparison.Ordinal)).Sql
                .Should().Be("\"name\" GLOB @p0");

            Translate(Name().Contains("x", StringComparison.OrdinalIgnoreCase)).Sql
                .Should().Be("\"name\" LIKE @p0 ESCAPE '\\'");
        }

        [Theory]
        [InlineData("a*b", "*a[*]b*")]
        [InlineData("a?b", "*a[?]b*")]
        [InlineData("a[b", "*a[[]b*")]
        public void GlobWildcardsAreSpelledAsCharacterClasses(string search, string expected)
        {
            // GLOB has no ESCAPE clause, so a literal wildcard is written as a one-character class.
            Translate(Name().Contains(search, StringComparison.Ordinal)).Parameters
                .Should().Equal(expected);
        }

        [Fact]
        public void ACultureAwareComparisonIsRefusedRatherThanApproximated()
        {
            // Guessing a collation would make the same clause mean different things in different places.
            Action translate = () => Translate(Name().Contains("x", StringComparison.CurrentCulture));

            translate.Should().Throw<NotSupportedException>().WithMessage("*Ordinal*");
        }

        [Theory]
        [InlineData("100%", "%100\\%%")]
        [InlineData("a_b", "%a\\_b%")]
        [InlineData("back\\slash", "%back\\\\slash%")]
        public void WildcardsInTheSearchTextAreEscaped(string search, string expected)
        {
            Translate(Name().Contains(search)).Parameters.Should().Equal(expected);
        }

        [Fact]
        public void TextEqualityComparesRatherThanMatching()
        {
            SqlFilter filter = Translate(Name().Equal("boat"));

            filter.Sql.Should().Be("\"name\" COLLATE NOCASE = @p0");
            filter.Parameters.Should().Equal("boat");
        }

        #endregion

        #region Structure

        [Fact]
        public void ConjunctionAndDisjunctionAreParenthesised()
        {
            Translate(Level().Equal(1) & Level().Equal(2)).Sql
                .Should().Be("(\"level\" = @p0 AND \"level\" = @p1)");

            Translate(Level().Equal(1) | Level().Equal(2)).Sql
                .Should().Be("(\"level\" = @p0 OR \"level\" = @p1)");
        }

        [Fact]
        public void AnEmptyConjunctionIsTrueAndAnEmptyDisjunctionIsFalse()
        {
            Translate(new AndClause<Entry>(Array.Empty<FilterClause<Entry>>())).Sql.Should().Be("1");
            Translate(new OrClause<Entry>(Array.Empty<FilterClause<Entry>>())).Sql.Should().Be("0");
        }

        [Fact]
        public void NegationKeepsRowsWhoseValueIsUnknown()
        {
            // NOT(NULL) is NULL, which SQL treats as not-matching; the in-memory visitor keeps the row.
            Translate(!Score().Equal(3)).Sql.Should().Be("COALESCE(NOT (\"score\" = @p0), 1)");
        }

        [Fact]
        public void MembershipListsEveryValue()
        {
            SqlFilter filter = Translate(Level().In(1, 2, 3));

            filter.Sql.Should().Be("\"level\" IN (@p0, @p1, @p2)");
            filter.Parameters.Should().Equal(1, 2, 3);
        }

        [Fact]
        public void AnEmptyMembershipMatchesNothing()
        {
            Translate(Level().In()).Sql.Should().Be("0");
        }

        [Fact]
        public void NullTestsMapDirectly()
        {
            Translate(Score().IsNull()).Sql.Should().Be("\"score\" IS NULL");
            Translate(Score().IsNotNull()).Sql.Should().Be("\"score\" IS NOT NULL");
        }

        [Fact]
        public void ParametersAreNumberedInTheOrderTheyAppear()
        {
            SqlFilter filter = Translate(
                (Level().GreaterOrEqual(3) & Name().Contains("boat")) | Score().Equal(9));

            filter.Sql.Should().Be(
                "((\"level\" >= @p0 AND \"name\" LIKE @p1 ESCAPE '\\') OR \"score\" = @p2)");
            filter.Parameters.Should().Equal(3, "%boat%", 9);
        }

        #endregion

        #region Refusals

        [Fact]
        public void AColumnWithNoRemoteKeyCannotBeTranslated()
        {
            // Silently dropping the clause would return rows the user filtered out.
            Action translate = () => Translate(Name(remoteKey: null).Contains("x"));

            translate.Should().Throw<NotSupportedException>().WithMessage("*RemoteKey*");
        }

        [Fact]
        public void AQuoteInAColumnNameIsEscapedRatherThanClosingTheIdentifier()
        {
            TextColumn<Entry> column = TableColumn.Text<Entry>("Odd", e => e.Name, remoteKey: "we\"ird");

            Translate(column.Equal("x")).Sql.Should().StartWith("\"we\"\"ird\"");
        }

        [Fact]
        public void TranslatingNothingIsRejected()
        {
            Action translate = () => SqliteFilterVisitor<Entry>.Translate(null);

            translate.Should().Throw<ArgumentNullException>();
        }

        #endregion

        #region Value normalisation

        private enum Rank
        {
            Low = 1,
            High = 7
        }

        [Fact]
        public void EnumsAndBooleansBecomeIntegers()
        {
            NumberColumn<Entry, Rank> rank = TableColumn.Number<Entry, Rank>(
                "Rank", _ => Rank.Low, remoteKey: "rank");
            BoolColumn<Entry> flagged = TableColumn.Bool<Entry>("Flag", _ => true, remoteKey: "flag");

            Translate(rank.Equal(Rank.High)).Parameters.Should().Equal(7L);
            Translate(flagged.IsTrue()).Parameters.Should().Equal(1L);
        }

        [Fact]
        public void ANullValueBindsAsNull()
        {
            Translate(Score().Equal(null)).Parameters.Should().Equal(new object[] { null });
        }

        #endregion
    }
}
