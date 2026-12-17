using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Search;

namespace Grail.MCP.Tests;

/// <summary>
/// Checks query normalization and the ranking invariants used by the field index.
/// </summary>
public class SearchScorerTests
{
    /// <summary>
    /// Search words include whole identifiers, acronyms, digits and snake-case components.
    /// </summary>
    [Fact]
    public void QueryTerms()
    {
        Assert.Equal(["batchitems", "batch", "items", "db"], QueryAnalyzer.Words("BatchItems for a DB"));
        Assert.Equal(["xmlhttp2request", "xml", "http", "request"], QueryAnalyzer.Words("XMLHttp2Request"));
        Assert.Equal(["get", "source"], QueryAnalyzer.Words("get_source"));
    }

    /// <summary>
    /// Rare matches outrank ubiquitous terms and repetitions saturate.
    /// </summary>
    [Fact]
    public void Bm25BalancesRarityFrequencyAndLength()
    {
        var rare = SearchScorer.Score(100, 2, 1, 10, 10);
        Assert.True(rare > SearchScorer.Score(100, 80, 1, 10, 10));
        Assert.True(rare > SearchScorer.Score(100, 2, 1, 20, 10));
        Assert.InRange(SearchScorer.Score(100, 2, 100, 10, 10), rare, 2.2 * rare);
    }

    /// <summary>
    /// Small misspellings can recover full names without fuzzy matching short identifiers.
    /// </summary>
    [Theory]
    [InlineData("validate", "validtae", true)]
    [InlineData("validate", "validte", true)]
    [InlineData("validate", "valldate", true)]
    [InlineData("db", "dp", false)]
    [InlineData("validate", "vacation", false)]
    public void TypoBound(string left, string right, bool expected) =>
        Assert.Equal(expected, QueryAnalyzer.Near(left, right));

    /// <summary>
    /// A strong name and a documentation-only match both remain discoverable.
    /// </summary>
    [Fact]
    public void ExactNameOutranksSummary()
    {
        var exact = TestSymbols.Type("Lib.Batch");
        var other = TestSymbols.Type("Lib.Work") with { Summary = "Batch database operations" };
        var index = new LibraryIndex([other, exact]);
        Assert.Equal(exact, index.Search("Batch", null, 10).Results.First());
        Assert.Equal(other, Assert.Single(index.Search("database operations", null, 10).Results));
    }
}
