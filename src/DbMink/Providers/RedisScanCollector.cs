namespace DbMink.Providers;

public static class RedisScanCollector
{
    public static async Task<(List<T> Items, string NextCursor, bool HasMore, long Batches)> CollectAsync<T>(
        string initialCursor, int pageSize, int maxBatches,
        Func<string, Task<(IReadOnlyList<T> Items, string NextCursor)>> fetchPage, CancellationToken ct)
    {
        if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (maxBatches < 1) throw new ArgumentOutOfRangeException(nameof(maxBatches));
        var items = new List<T>();
        string cursor = string.IsNullOrWhiteSpace(initialCursor) ? "0" : initialCursor;
        long batches = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var (batchItems, nextCursor) = await fetchPage(cursor).WaitAsync(ct);
            batches++;
            if (batchItems is not null) items.AddRange(batchItems);
            cursor = string.IsNullOrWhiteSpace(nextCursor) ? "0" : nextCursor;
            if (cursor == "0" || items.Count >= pageSize || batches >= maxBatches) break;
        }
        return (items, cursor, cursor != "0", batches);
    }
}
