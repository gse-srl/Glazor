namespace Glazor.Grds.Mdls;

/// <summary>The rows a host's function gives, asked for in pages no longer than its source allows.</summary>
internal static class CappedPages
{
    /// <summary>Reads <paramref name="count"/> rows from <paramref name="offset"/> on, fewer at the end of the data.</summary>
    /// <param name="readPage">The host's function, given the rows to skip and those to give.</param>
    /// <param name="offset">The rows to skip.</param>
    /// <param name="count">The rows asked for; <see cref="int.MaxValue"/> for all.</param>
    /// <param name="maxPageSize">The most rows a call asks for.</param>
    /// <param name="functionName">The host's function, for the message.</param>
    /// <param name="afterPage">Called after each page, to throw when the read is no longer wanted.</param>
    /// <param name="ct">Cancels the read.</param>
    internal static async Task<List<T>> ReadAsync<T>(Func<int, int, ValueTask<IReadOnlyList<T>>> readPage, int offset, int count, int maxPageSize,
        string functionName, Action? afterPage, CancellationToken ct)
    {
        count = Math.Min(count, int.MaxValue - offset);   // a source may add the two
        List<T> rows = [];
        while (true)
        {
            int asked = Math.Min(count - rows.Count, maxPageSize);
            IReadOnlyList<T> page = await readPage(offset + rows.Count, asked)
                ?? throw new InvalidOperationException($"{functionName} gave null, not a list of rows");
            afterPage?.Invoke();
            if (page.Count > asked)   // one that ignores the count, or the offset with it, would never end
                throw new InvalidOperationException($"{functionName} gave {page.Count} rows, more than the {asked} asked for");
            rows.AddRange(page);
            if (page.Count < asked || rows.Count == count)
                return rows;
            ct.ThrowIfCancellationRequested();
        }
    }
}
