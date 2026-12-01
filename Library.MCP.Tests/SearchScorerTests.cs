using Library.MCP.Indexing;

namespace Library.MCP.Tests;

public class SearchScorerTests
{
    [Fact]
    public void GetTerms_SplitsWordsAndPascalCaseParts()
    {
        Assert.Equal(["batchitems", "batch", "items", "for", "db"], SearchScorer.GetTerms("BatchItems for a DB"));
    }

    [Fact]
    public void GetTerms_SplitsAcronymsAndNumbers()
    {
        Assert.Equal(["xmlhttp2request", "xml", "http", "request"], SearchScorer.GetTerms("XMLHttp2Request"));
    }

    [Fact]
    public void Score_AddsNameSignatureDocumentationAndExactNameWeights()
    {
        var batch = TestSymbols.Type("Sample.Batch") with
        {
            Signature = "public static IEnumerable<T> Batch<T>(this IEnumerable<T> source)",
            SearchText = "splits a collection into batches",
        };

        Assert.Equal(19, SearchScorer.Score(batch, SearchScorer.GetTerms("batch"), "batch"));
    }

    [Fact]
    public void Score_MatchesDocumentationOnly()
    {
        var batch = TestSymbols.Type("Sample.Batch") with { SearchText = "useful for bulk database operations" };

        Assert.Equal(2, SearchScorer.Score(batch, SearchScorer.GetTerms("bulk database"), "bulk database"));
    }

    [Fact]
    public void Score_HalvesObsoleteSymbols()
    {
        var batch = TestSymbols.Type("Sample.Batch") with { Signature = "x", ObsoleteMessage = "" };

        Assert.Equal(7.5, SearchScorer.Score(batch, SearchScorer.GetTerms("batch"), "batch"));
    }

    [Fact]
    public void Score_ReturnsZeroWithoutMatches()
    {
        Assert.Equal(0, SearchScorer.Score(TestSymbols.Type("Sample.Batch"), SearchScorer.GetTerms("printer"), "printer"));
    }
}
