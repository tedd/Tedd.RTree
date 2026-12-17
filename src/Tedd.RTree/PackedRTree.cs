using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Tedd.RTree;

/// <summary>An immutable, packed two-dimensional spatial index with double coordinates.</summary>
/// <remarks>Construction copies entries into owned storage. Concurrent searches require separate result lists.
/// An optional workspace is exclusive scratch storage during construction and is not retained.</remarks>
/// <typeparam name="T">The indexed value type.</typeparam>
public sealed class PackedRTree<T> : IReadOnlySpatialIndex<Rectangle, T>
{
    private readonly Rectangle[] _boxes;
    private readonly T[] _values;
    private readonly int[] _starts, _spans;
    private readonly int _capacity;
    private readonly Rectangle _extent;
    /// <summary>Gets the number of indexed entries, including duplicates.</summary>
    public int Count { get; }

    /// <summary>Builds an immutable index from the supplied entries.</summary>
    /// <param name="items">Entries to copy; duplicates are retained.</param>
    /// <param name="maxEntries">Maximum entries per node, from 4 through 128.</param>
    /// <param name="workspace">Optional exclusive scratch space, reusable after construction.</param>
    public PackedRTree(IReadOnlyList<SpatialEntry<T>> items, int maxEntries = 16,
        BulkLoadWorkspace? workspace = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (maxEntries is < 4 or > 128) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _capacity = maxEntries;
        Count = items.Count;
        if (Count == 0) { _boxes = []; _values = []; _starts = []; _spans = []; return; }
        ReadOnlySpan<SpatialEntry<T>> source;
        if (items is SpatialEntry<T>[] array)
        {
            source = array;
        }
        else if (items is List<SpatialEntry<T>> list)
        {
            source = CollectionsMarshal.AsSpan(list);
        }
        else
        {
            SpatialEntry<T>[] copy = new SpatialEntry<T>[Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = items[i];
            source = copy;
        }
        workspace?.EnsureCapacity(Count);
        int[]? rentedOrder = null, rentedScratch = null;
        uint[]? rentedKeys = null;
        try
        {
            Span<int> order = workspace is null
                ? (rentedOrder = ArrayPool<int>.Shared.Rent(Count)).AsSpan(0, Count)
                : workspace.Order.AsSpan(0, Count);
            Span<uint> keys = workspace is null
                ? (rentedKeys = ArrayPool<uint>.Shared.Rent(Count)).AsSpan(0, Count)
                : workspace.HilbertKeys(Count);
            Rectangle extent = Rectangle.UnionAll(source);
            _extent = extent;
            double minX = extent.MinX * 0.5, minY = extent.MinY * 0.5;
            double width = extent.MaxX * 0.5 - minX, height = extent.MaxY * 0.5 - minY;
            double scaleX = width > 0 ? 65535 / width : 0, scaleY = height > 0 ? 65535 / height : 0;
            PackedKeyEncoding.Fill(source, keys, order, minX, minY, width, height, scaleX, scaleY);
            if (Count < 2048) keys.Sort(order);
            else
            {
                Span<int> scratch = workspace is null
                    ? (rentedScratch = ArrayPool<int>.Shared.Rent(Count)).AsSpan(0, Count)
                    : workspace.HilbertScatter(Count);
                HilbertOrder.SortIndices(keys, order, scratch);
            }
            Span<int> starts = stackalloc int[32], spans = stackalloc int[32];
            int levels = 1, total = Count, children = Count, span = 1;
            starts[0] = 0; spans[0] = 1;
            while (children > _capacity)
            {
                starts[levels] = total;
                span = checked(span * _capacity);
                spans[levels++] = span;
                children = (children - 1) / _capacity + 1;
                total = checked(total + children);
            }
            _starts = starts[..levels].ToArray();
            _spans = spans[..levels].ToArray();
            _boxes = GC.AllocateUninitializedArray<Rectangle>(total);
            _values = RuntimeHelpers.IsReferenceOrContainsReferences<T>()
                ? new T[Count]
                : GC.AllocateUninitializedArray<T>(Count);
            for (int i = 0; i < Count; i++)
            {
                SpatialEntry<T> entry = source[order[i]];
                _boxes[i] = entry.Bounds;
                _values[i] = entry.Item;
            }
            for (int level = 1; level < levels; level++)
            {
                int lowerStart = _starts[level - 1], lowerEnd = _starts[level];
                for (int first = lowerStart, destination = _starts[level]; first < lowerEnd; first += _capacity, destination++)
                {
                    int count = Math.Min(_capacity, lowerEnd - first);
                    _boxes[destination] = Rectangle.UnionAll(_boxes.AsSpan(first, count));
                }
            }
        }
        finally
        {
            if (rentedOrder is not null) ArrayPool<int>.Shared.Return(rentedOrder);
            if (rentedKeys is not null) ArrayPool<uint>.Shared.Return(rentedKeys);
            if (rentedScratch is not null) ArrayPool<int>.Shared.Return(rentedScratch);
        }
    }

    /// <inheritdoc/>
    public int Search(Rectangle bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return SearchCore(in bounds, results);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SearchCore(in Rectangle bounds, List<T> results)
    {
        if (Count == 0 || !_extent.Intersects(bounds)) return 0;
        if (bounds.Contains(_extent)) { results.AddRange(_values.AsSpan()); return Count; }
        int level = _starts.Length - 1;
        return SearchLevel(level, _starts[level], _boxes.Length, in bounds, results);
    }

    // Keep recursive traversal from expanding into its callers while allowing Dynamic PGO.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchLevel(int level, int start, int end, in Rectangle bounds, List<T> results)
    {
        int len = end - start;
        ReadOnlySpan<Rectangle> boxes = _boxes.AsSpan(start, len);
        int found = 0;
        if (level == 0)
        {
            ReadOnlySpan<T> values = _values.AsSpan(start, len);
            ref Rectangle boxRef = ref MemoryMarshal.GetReference(boxes);
            ref T valRef = ref MemoryMarshal.GetReference(values);
            double qMinX = bounds.MinX, qMinY = bounds.MinY, qMaxX = bounds.MaxX, qMaxY = bounds.MaxY;
            for (nuint j = 0; j < (nuint)len; j++)
            {
                ref readonly Rectangle box = ref Unsafe.Add(ref boxRef, j);
                if (box.MinX <= qMaxX && box.MaxX >= qMinX && box.MinY <= qMaxY && box.MaxY >= qMinY)
                {
                    results.Add(Unsafe.Add(ref valRef, j));
                    found++;
                }
            }
        }
        else
        {
            int lowerStart = _starts[level - 1], lowerEnd = _starts[level];
            int span = _spans[level];
            int capacity = _capacity;
            int totalCount = Count;
            ref Rectangle boxRef = ref MemoryMarshal.GetReference(boxes);
            double qMinX = bounds.MinX, qMinY = bounds.MinY, qMaxX = bounds.MaxX, qMaxY = bounds.MaxY;
            for (nuint j = 0; j < (nuint)len; j++)
            {
                ref readonly Rectangle box = ref Unsafe.Add(ref boxRef, j);
                if (box.MinX > qMaxX || box.MaxX < qMinX || box.MinY > qMaxY || box.MaxY < qMinY) continue;
                int local = start + (int)j - lowerEnd;
                if (qMinX <= box.MinX && qMinY <= box.MinY && qMaxX >= box.MaxX && qMaxY >= box.MaxY)
                {
                    int first = local * span;
                    int count = Math.Min(span, totalCount - first);
                    results.AddRange(_values.AsSpan(first, count));
                    found += count;
                }
                else
                {
                    int first = lowerStart + local * capacity;
                    found += SearchLevel(level - 1, first, first + Math.Min(capacity, lowerEnd - first), in bounds, results);
                }
            }
        }
        return found;
    }

    /// <inheritdoc/>
    public List<T> Search(Rectangle bounds) { List<T> results = []; SearchCore(in bounds, results); return results; }

    /// <inheritdoc/>
    public long SearchBatch(ReadOnlySpan<Rectangle> queries, ReadOnlySpan<List<T>> results, Span<int> counts)
    {
        if (results.Length != queries.Length) throw new ArgumentException("Provide one result list per query.", nameof(results));
        if (counts.Length < queries.Length) throw new ArgumentException("Provide at least one count slot per query.", nameof(counts));
        for (int i = 0; i < results.Length; i++)
            if (results[i] is null) throw new ArgumentException("Result lists must not be null.", nameof(results));
        long found = 0;
        for (int i = 0; i < queries.Length; i++) { int c = SearchCore(in queries[i], results[i]); counts[i] = c; found += c; }
        return found;
    }
}
