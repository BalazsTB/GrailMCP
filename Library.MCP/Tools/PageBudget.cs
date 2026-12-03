namespace Library.MCP.Tools;

internal static class PageBudget
{
    internal const int MaxBytes = 8192;

    internal static bool Fits(object page) => LibraryTools.ByteSize(page) <= MaxBytes;

    // Find the largest end offset that fits, counting both content and serialized metadata.
    // Callers check the final page separately when omitting "next" makes its envelope smaller.
    internal static int FindEnd(int start, int upperBound, Func<int, object> page)
    {
        var low = start;
        var high = upperBound;
        while (low < high)
        {
            var mid = low + (high - low + 1) / 2;
            if (Fits(page(mid))) low = mid;
            else high = mid - 1;
        }
        return low;
    }
}
