namespace SampleLibrary;

public static class Batching
{
    /// <summary>
    /// Splits a collection into batches of a fixed size.
    /// Useful for bulk database operations.
    /// </summary>
    /// <param name="source">The collection to split.</param>
    /// <param name="size">The maximum number of items in a batch.</param>
    public static IEnumerable<IReadOnlyList<T>> Batch<T>(this IEnumerable<T> source, int size)
    {
        var batch = new List<T>(size);
        foreach (var item in source)
        {
            batch.Add(item);
            if (batch.Count == size)
            {
                yield return batch;
                batch = new List<T>(size);
            }
        }

        if (batch.Count > 0)
            yield return batch;
    }
}
