namespace Grail.MCP.Indexing.CSharp;

/// <summary>
/// BM25 term contribution with length normalization within each evidence field.
/// </summary>
public static class SearchScorer
{
    /// <summary>
    /// Weights rare terms more highly and bounds the benefit of repeated mentions.
    /// </summary>
    public static double Score(int documents, int matches, int frequency, int length, double averageLength)
    {
        const double saturation = 1.2;
        const double normalization = .75;
        var rarity = Math.Log(1 + (documents - matches + .5) / (matches + .5));
        var normalizedLength = 1 - normalization + normalization * length / averageLength;
        return rarity * frequency * (saturation + 1) / (frequency + saturation * normalizedLength);
    }
}
