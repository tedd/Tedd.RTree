using System.Threading;

namespace Tedd.RTree;

/// <summary>A thread-safe R-tree for replacing a complete batch of moving entries.</summary>
/// <remarks>
/// Searches use one complete published tree and do not wait for a replacement build.
/// The previous tree may remain alive while a search is using it. Concurrent replacements
/// are serialized; the last completed replacement becomes current.
/// </remarks>
public sealed class SnapshotRTree<T> : IReadOnlySpatialIndex<Rectangle, T>
{
    private readonly int _maxEntries;
    private readonly Lock _writer = new();
    private readonly BulkLoadWorkspace _workspace = new();
    private PackedRTree<T> _current;

    /// <param name="maxEntries">Maximum entries per node, from 4 to 128.</param>
    public SnapshotRTree(int maxEntries = 16)
    {
        _current = new PackedRTree<T>([], maxEntries);
        _maxEntries = maxEntries;
    }

    /// <summary>Number of entries in the current published tree.</summary>
    public int Count => Volatile.Read(ref _current).Count;

    /// <summary>
    /// Builds and publishes a complete replacement. The input must not be changed while this method runs.
    /// Searches already in progress continue on the previous version.
    /// </summary>
    public void ReplaceAll(IReadOnlyList<SpatialEntry<T>> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_writer)
        {
            PackedRTree<T> next = new(items, _maxEntries, _workspace);
            Volatile.Write(ref _current, next);
        }
    }

    /// <summary>Appends intersecting items from one published version to <paramref name="results"/>.</summary>
    /// <remarks>Each concurrent search must use a separate result list.</remarks>
    public int Search(Rectangle bounds, List<T> results)
        => Volatile.Read(ref _current).Search(bounds, results);

    /// <summary>Appends matches for each query to its result list and writes the appended counts.</summary>
    /// <returns>The total number of matches appended across all queries.</returns>
    /// <remarks>
    /// Results must have one non-null list per query; counts must have at least one slot per query.
    /// Existing list contents are preserved. Inputs and output storage must not be changed concurrently.
    /// All queries use one published version, including during concurrent replacements.
    /// </remarks>
    public long SearchBatch(ReadOnlySpan<Rectangle> queries, ReadOnlySpan<List<T>> results, Span<int> counts)
        => Volatile.Read(ref _current).SearchBatch(queries, results, counts);

    /// <summary>Returns intersecting items from one published version in a new list.</summary>
    public List<T> Search(Rectangle bounds)
        => Volatile.Read(ref _current).Search(bounds);

    /// <summary>Returns whether any entry in one published version intersects <paramref name="bounds"/>.</summary>
    public bool AnyIntersects(Rectangle bounds)
        => Volatile.Read(ref _current).AnyIntersects(bounds);

    /// <summary>Counts entries in one published version intersecting <paramref name="bounds"/>.</summary>
    public int CountIntersections(Rectangle bounds)
        => Volatile.Read(ref _current).CountIntersections(bounds);

    /// <summary>Visits intersecting items from one published version using a zero-allocation struct visitor.</summary>
    public int Search<TVisitor>(Rectangle bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
        => Volatile.Read(ref _current).Search(bounds, ref visitor);
}
