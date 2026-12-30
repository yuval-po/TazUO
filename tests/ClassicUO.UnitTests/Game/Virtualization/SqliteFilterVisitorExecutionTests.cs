using System;
using System.Collections.Generic;
using ClassicUO.Game.UI.MyraWindows.Widgets.Virtualization;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Myra.Graphics2D.UI.Virtualization;
using Xunit;

namespace ClassicUO.UnitTests.Game.Virtualization
{
    /// <summary>
    /// Runs translated filters against a real database. Asserting the SQL text proves only that the
    /// translator is self-consistent - it cannot catch an operator that does not mean what it reads like,
    /// which is how a case-sensitive search came to be silently case-insensitive.
    /// </summary>
    public class SqliteFilterVisitorExecutionTests : IDisposable
    {
        private readonly SqliteConnection _connection;

        private sealed class Row
        {
            public string Name { get; set; }

            public int Level { get; set; }

            public int? Score { get; set; }
        }

        public SqliteFilterVisitorExecutionTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            Execute("CREATE TABLE rows (name TEXT, level INTEGER, score INTEGER)");
            Insert("Boat", 1, 10);
            Insert("boat", 2, null);
            Insert("BOAT", 3, 30);
            Insert("100% sure", 4, 40);
            Insert("under_score", 5, null);
            Insert("star*name", 6, 60);
        }

        public void Dispose() => _connection.Dispose();

        private void Execute(string sql)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        private void Insert(string name, int level, int? score)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "INSERT INTO rows VALUES (@n, @l, @s)";
            command.Parameters.AddWithValue("@n", name);
            command.Parameters.AddWithValue("@l", level);
            command.Parameters.AddWithValue("@s", (object)score ?? DBNull.Value);
            command.ExecuteNonQuery();
        }

        /// <summary>Names the filter selects, in table order.</summary>
        private List<string> Matching(FilterClause<Row> clause)
        {
            SqlFilter filter = SqliteFilterVisitor<Row>.Translate(clause);

            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = $"SELECT name FROM rows WHERE {filter.Sql} ORDER BY level";

            for (int i = 0; i < filter.Parameters.Count; i++)
            {
                command.Parameters.AddWithValue(SqlFilter.ParameterName(i), filter.Parameters[i] ?? DBNull.Value);
            }

            List<string> names = new();
            using SqliteDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }

            return names;
        }

        private static TextColumn<Row> Name() => TableColumn.Text<Row>("Name", r => r.Name, remoteKey: "name");

        private static NumberColumn<Row, int> Level() =>
            TableColumn.Number<Row, int>("Level", r => r.Level, remoteKey: "level");

        private static NumberColumn<Row, int?> Score() =>
            TableColumn.Number<Row, int?>("Score", r => r.Score, remoteKey: "score");

        [Fact]
        public void CaseSensitiveContainsMatchesOnlyTheExactCasing()
        {
            Matching(Name().Contains("boat", StringComparison.Ordinal))
                .Should().Equal("boat");
        }

        [Fact]
        public void CaseInsensitiveContainsMatchesEveryCasing()
        {
            Matching(Name().Contains("boat", StringComparison.OrdinalIgnoreCase))
                .Should().Equal("Boat", "boat", "BOAT");
        }

        [Fact]
        public void CaseSensitiveStartsWithAndEndsWithAnchorCorrectly()
        {
            Matching(Name().StartsWith("Bo", StringComparison.Ordinal)).Should().Equal("Boat");
            Matching(Name().EndsWith("AT", StringComparison.Ordinal)).Should().Equal("BOAT");
        }

        [Fact]
        public void CaseSensitiveEqualityMatchesOneRow()
        {
            Matching(Name().Equal("boat", StringComparison.Ordinal)).Should().Equal("boat");
            Matching(Name().Equal("boat", StringComparison.OrdinalIgnoreCase))
                .Should().Equal("Boat", "boat", "BOAT");
        }

        [Theory]
        [InlineData("100%", "100% sure")]
        [InlineData("_score", "under_score")]
        public void WildcardsInTheSearchTextAreLiteralWhenInsensitive(string needle, string expected)
        {
            Matching(Name().Contains(needle, StringComparison.OrdinalIgnoreCase))
                .Should().Equal(expected);
        }

        [Theory]
        [InlineData("star*", "star*name")]
        [InlineData("100%", "100% sure")]
        public void WildcardsInTheSearchTextAreLiteralWhenSensitive(string needle, string expected)
        {
            Matching(Name().Contains(needle, StringComparison.Ordinal))
                .Should().Equal(expected);
        }

        [Fact]
        public void NotEqualKeepsRowsWhoseColumnIsNull()
        {
            // SQL's bare <> drops them; the in-memory visitor keeps them, and a clause has to mean the
            // same thing in both places.
            Matching(Score().NotEqual(30))
                .Should().Equal("Boat", "boat", "100% sure", "under_score", "star*name");
        }

        [Fact]
        public void NegationKeepsRowsWhoseColumnIsNull()
        {
            Matching(!Score().Equal(30))
                .Should().Equal("Boat", "boat", "100% sure", "under_score", "star*name");
        }

        [Fact]
        public void NullTestsSelectTheRightRows()
        {
            Matching(Score().IsNull()).Should().Equal("boat", "under_score");
            Matching(Score().IsNotNull()).Should().Equal("Boat", "BOAT", "100% sure", "star*name");
        }

        [Fact]
        public void RangesAndMembershipSelectTheRightRows()
        {
            Matching(Level().Between(2, 4)).Should().Equal("boat", "BOAT", "100% sure");
            Matching(Level().In(1, 6)).Should().Equal("Boat", "star*name");
            Matching(Level().In()).Should().BeEmpty();
        }

        [Fact]
        public void ACompoundFilterSelectsTheRightRows()
        {
            Matching((Level().GreaterOrEqual(3) & Name().Contains("boat")) | Score().Equal(10))
                .Should().Equal("Boat", "BOAT");
        }

        [Fact]
        public void AnEmptyConjunctionSelectsEverythingAndAnEmptyDisjunctionNothing()
        {
            Matching(new AndClause<Row>(Array.Empty<FilterClause<Row>>())).Should().HaveCount(6);
            Matching(new OrClause<Row>(Array.Empty<FilterClause<Row>>())).Should().BeEmpty();
        }

        [Fact]
        public void AQuotedColumnNameSurvives()
        {
            Execute("CREATE TABLE odd (\"we\"\"ird\" TEXT)");
            Execute("INSERT INTO odd VALUES ('x')");

            TextColumn<Row> column = TableColumn.Text<Row>("Odd", r => r.Name, remoteKey: "we\"ird");
            SqlFilter filter = SqliteFilterVisitor<Row>.Translate(column.Equal("x"));

            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM odd WHERE {filter.Sql}";
            command.Parameters.AddWithValue(SqlFilter.ParameterName(0), filter.Parameters[0]);

            command.ExecuteScalar().Should().Be(1L);
        }
    }
}
