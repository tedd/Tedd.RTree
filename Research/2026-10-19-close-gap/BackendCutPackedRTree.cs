using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>Research candidate with blocked coordinate storage for small immutable indexes.</summary>
/// <typeparam name="T">Indexed payload type.</typeparam>
public sealed class PackedRTree<T> : IReadOnlySpatialIndex<Rectangle, T>
{
    private readonly FallbackPackedRTree<T>? _fallback;
    private readonly double[] _bounds = [];
    private readonly short[]? _shortBounds;
    private readonly Node[] _nodes = [];
    private readonly T[] _values = [];
    private readonly Rectangle _extent;
    private readonly int _root;

    private readonly struct Node(int first, int firstValue, int valueCount, byte childCount, bool leaf)
    {
        internal readonly int First = first;
        internal readonly int FirstValue = firstValue;
        internal readonly int ValueCount = valueCount;
        internal readonly byte ChildCount = childCount;
        internal readonly bool Leaf = leaf;
    }

    /// <inheritdoc/>
    public int Count { get; }

    /// <summary>Copies entries into owned immutable storage.</summary>
    public PackedRTree(IReadOnlyList<SpatialEntry<T>> items, int maxEntries = 16, BulkLoadWorkspace? workspace = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (maxEntries is < 4 or > 128) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        Count = items.Count;
        if (Count >= 2048 || maxEntries != 16 || !Avx2.IsSupported)
        {
            _fallback = new FallbackPackedRTree<T>(items, maxEntries, workspace);
            return;
        }
        if (Count == 0) return;
        SpatialEntry<T>[]? copy = null;
        if (items is not SpatialEntry<T>[])
        {
            copy = new SpatialEntry<T>[Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = items[i];
        }
        ReadOnlySpan<SpatialEntry<T>> source = copy ?? (SpatialEntry<T>[])items;
        workspace?.EnsureCapacity(Count);
        Span<int> order = workspace is null ? new int[Count] : workspace.Order.AsSpan(0, Count);
        Rectangle firstBox = source[0].Bounds;
        var extentVector = FoldBounds(firstBox);
        bool single = IsExactlyInt32(firstBox);
        for (int i = 1; i < source.Length; i++)
        {
            Rectangle box = source[i].Bounds;
            extentVector = Avx.Min(extentVector, FoldBounds(box));
            if (single) single = IsExactlyInt32(box);
        }
        Rectangle extent = UnfoldBounds(extentVector);
        single &= extent.MinX >= short.MinValue && extent.MinY >= short.MinValue &&
            extent.MaxX <= short.MaxValue && extent.MaxY <= short.MaxValue;
        _extent = extent;
        if (Count > 16)
        {
            Span<uint> keys = workspace is null ? new uint[Count] : workspace.HilbertKeys(Count);
            double minX = extent.MinX * 0.5, minY = extent.MinY * 0.5;
            double width = extent.MaxX * 0.5 - minX, height = extent.MaxY * 0.5 - minY;
            PackedKeyEncoding.Fill(source, keys, order, minX, minY, width, height,
                width > 0 ? 65535 / width : 0, height > 0 ? 65535 / height : 0);
            SmallBucketOrder.Sort(keys, order);
        }
        else for (int i = 0; i < Count; i++) order[i] = i;

        int leaves = (Count + 15) / 16, total = leaves, levelCount = leaves;
        while (levelCount > 1) { levelCount = (levelCount + 15) / 16; total += levelCount; }
        _nodes = new Node[total];
        if (single) _shortBounds = new short[total * 64];
        else _bounds = new double[total * 64];
        _values = new T[Count];
        // At most 137 nodes for <=2047 entries. One bounded construction scratch area.
        Span<Rectangle> extents = stackalloc Rectangle[total];
        for (int node = 0; node < leaves; node++)
        {
            int first = node * 16, count = Math.Min(16, Count - first);
            var aggregate = FoldBounds(source[order[first]].Bounds);
            for (int lane = 0; lane < count; lane++)
            {
                var entry = source[order[first + lane]];
                _values[first + lane] = entry.Item;
                Store(node, lane, entry.Bounds);
                if (lane != 0) aggregate = Avx.Min(aggregate, FoldBounds(entry.Bounds));
            }
            _nodes[node] = new(first, first, count, (byte)count, true);
            extents[node] = UnfoldBounds(aggregate);
        }
        int lowerStart = 0, lowerCount = leaves, upperStart = leaves;
        while (lowerCount > 1)
        {
            int upperCount = (lowerCount + 15) / 16;
            for (int parent = 0; parent < upperCount; parent++)
            {
                int first = lowerStart + parent * 16, count = Math.Min(16, lowerStart + lowerCount - first);
                int node = upperStart + parent;
                var aggregate = FoldBounds(extents[first]);
                for (int lane = 0; lane < count; lane++)
                {
                    Store(node, lane, extents[first + lane]);
                    if (lane != 0) aggregate = Avx.Min(aggregate, FoldBounds(extents[first + lane]));
                }
                int valueStart = _nodes[first].FirstValue;
                Node last = _nodes[first + count - 1];
                _nodes[node] = new(first, valueStart, last.FirstValue + last.ValueCount - valueStart, (byte)count, false);
                extents[node] = UnfoldBounds(aggregate);
            }
            lowerStart = upperStart; lowerCount = upperCount; upperStart += upperCount;
        }
        _root = total - 1;
    }

    // Every input is a validated finite rectangle. These private unions need
    // numerical extrema; the sign selected for equal zeros is unobservable.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> FoldBounds(Rectangle box) =>
        Avx.Xor(Vector256.Create(box.MinX, box.MinY, box.MaxX, box.MaxY),
            Vector256.Create(0L, 0L, long.MinValue, long.MinValue).AsDouble());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Rectangle UnfoldBounds(Vector256<double> folded)
    {
        var box = Avx.Xor(folded, Vector256.Create(0L, 0L, long.MinValue, long.MinValue).AsDouble());
        return new Rectangle(box.GetElement(0), box.GetElement(1), box.GetElement(2), box.GetElement(3));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Store(int node, int lane, in Rectangle b)
    {
        int p = node * 64 + lane;
        if (_shortBounds is { } singles)
        {
            Rectangle box = b;
            var integers = Avx.ConvertToVector128Int32WithTruncation(Vector256.Create(box.MinX, box.MinY, box.MaxX, box.MaxY));
            var narrow = Sse2.PackSignedSaturate(integers, integers);
            singles[p] = narrow.GetElement(0); singles[p + 16] = narrow.GetElement(1);
            singles[p + 32] = narrow.GetElement(2); singles[p + 48] = narrow.GetElement(3);
        }
        else
        {
            _bounds[p] = b.MinX; _bounds[p + 16] = b.MinY;
            _bounds[p + 32] = b.MaxX; _bounds[p + 48] = b.MaxY;
        }
    }

    /// <inheritdoc/>
    public int Search(Rectangle bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (_fallback is not null) return _fallback.Search(bounds, results);
        return SearchSmall(bounds, results);
    }

    // Keep small-backend code outside callers using the original backend.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int SearchSmall(Rectangle bounds, List<T> results)
    {
        if (Count == 0 || !_extent.Intersects(bounds)) return 0;
        if (bounds.Contains(_extent)) { results.AddRange(_values.AsSpan()); return Count; }
        return SearchCore(bounds, results);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int SearchCore(Rectangle query, List<T> results)
    {
        Span<ulong> matches = stackalloc ulong[_nodes.Length];
        int found;
        int length = _shortBounds is not null
            ? FindShortMatches(query, matches, out found)
            : FindMatches(query, matches, out found);
        if (found == 0) return 0;
        int previous = results.Count;
        CollectionsMarshal.SetCount(results, checked(previous + found));
        // No list mutation/callback occurs while this span is live. All newly
        // exposed slots are initialized by the disjoint descriptors below.
        Span<T> output = CollectionsMarshal.AsSpan(results).Slice(previous, found);
        int written = 0;
        ref Node nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        ref T values = ref MemoryMarshal.GetArrayDataReference(_values);
        for (int i = 0; i < length; i++)
        {
            ulong descriptor = matches[i];
            int nodeIndex = (int)(uint)descriptor;
            if (nodeIndex < 0)
            {
                Node subtree = Unsafe.Add(ref nodes, ~nodeIndex);
                _values.AsSpan(subtree.FirstValue, subtree.ValueCount).CopyTo(output.Slice(written, subtree.ValueCount));
                written += subtree.ValueCount;
            }
            else
            {
                Node leaf = Unsafe.Add(ref nodes, nodeIndex);
                uint mask = (uint)(descriptor >> 32);
                while (mask != 0)
                {
                    int lane = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                    output[written++] = Unsafe.Add(ref values, leaf.First + lane);
                }
            }
        }
        return found;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int FindMatches(Rectangle query, Span<ulong> matches, out int found)
    {
        Span<int> stack = stackalloc int[64];
        int top = 0, length = 0;
        found = 0;
        stack[top++] = _root;
        ref double data = ref MemoryMarshal.GetArrayDataReference(_bounds);
        ref Node nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        var qMinX = Vector256.Create(query.MinX); var qMinY = Vector256.Create(query.MinY);
        var qMaxX = Vector256.Create(query.MaxX); var qMaxY = Vector256.Create(query.MaxY);
        while (top != 0)
        {
            int nodeIndex = stack[--top];
            Node node = Unsafe.Add(ref nodes, nodeIndex);
            int baseIndex = nodeIndex * 64;
            uint mask = 0;
            for (int lane = 0; lane < node.ChildCount; lane += 4)
            {
                var a = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane)), qMaxX);
                var b = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 16)), qMaxY);
                var c = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 32)), qMinX);
                var d = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 48)), qMinY);
                mask |= (uint)Avx.MoveMask((a & b) & (c & d)) << lane;
            }
            mask &= (1u << node.ChildCount) - 1;
            if (node.Leaf)
            {
                if (mask != 0) { matches[length++] = ((ulong)mask << 32) | (uint)nodeIndex; found += BitOperations.PopCount(mask); }
                continue;
            }
            while (mask != 0)
            {
                int lane = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                int p = baseIndex + lane, child = node.First + lane;
                if (query.MinX <= Unsafe.Add(ref data, p) && query.MinY <= Unsafe.Add(ref data, p + 16) &&
                    query.MaxX >= Unsafe.Add(ref data, p + 32) && query.MaxY >= Unsafe.Add(ref data, p + 48))
                {
                    matches[length++] = (uint)~child;
                    found += Unsafe.Add(ref nodes, child).ValueCount;
                }
                else stack[top++] = child;
            }
        }
        return length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsExactlyInt32(Rectangle box)
    {
        var original = Vector256.Create(box.MinX, box.MinY, box.MaxX, box.MaxY);
        var restored = Avx.ConvertToVector256Double(Avx.ConvertToVector128Int32WithTruncation(original));
        return Avx.MoveMask(Avx.CompareEqual(original, restored)) == 15;
    }

    // Called only after the exact double extent intersects the query.
    // Thus query minima cannot exceed short.MaxValue, or maxima be below short.MinValue.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short CeilingShort(double value) =>
        value <= short.MinValue ? short.MinValue : (short)(int)Math.Ceiling(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short FloorShort(double value) =>
        value >= short.MaxValue ? short.MaxValue : (short)(int)Math.Floor(value);

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int FindShortMatches(Rectangle query, Span<ulong> matches, out int found)
    {
        Span<int> stack = stackalloc int[64];
        int top = 0, length = 0;
        found = 0;
        stack[top++] = _root;
        ref short data = ref MemoryMarshal.GetArrayDataReference(_shortBounds!);
        ref Node nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        // Stored endpoints are exact integers. Inward-rounded query thresholds
        // preserve each inclusive double predicate, even for thin query ranges.
        short minX = CeilingShort(query.MinX), minY = CeilingShort(query.MinY);
        short maxX = FloorShort(query.MaxX), maxY = FloorShort(query.MaxY);
        var qMinX = Vector256.Create(minX); var qMinY = Vector256.Create(minY);
        var qMaxX = Vector256.Create(maxX); var qMaxY = Vector256.Create(maxY);
        while (top != 0)
        {
            int nodeIndex = stack[--top];
            Node node = Unsafe.Add(ref nodes, nodeIndex);
            int baseIndex = nodeIndex * 64;
            var misses = Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref data, (nuint)baseIndex), qMaxX);
            misses |= Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + 16)), qMaxY);
            misses |= Avx2.CompareGreaterThan(qMinX, Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + 32)));
            misses |= Avx2.CompareGreaterThan(qMinY, Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + 48)));
            // Comparison words are only 0 or -1; signed saturation preserves
            // each sign and packs the sixteen lane flags in their original order.
            var packed = Sse2.PackSignedSaturate(misses.GetLower(), misses.GetUpper());
            uint mask = ~(uint)Sse2.MoveMask(packed) & ((1u << node.ChildCount) - 1);
            if (node.Leaf)
            {
                if (mask != 0) { matches[length++] = ((ulong)mask << 32) | (uint)nodeIndex; found += BitOperations.PopCount(mask); }
                continue;
            }
            while (mask != 0)
            {
                int lane = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                int p = baseIndex + lane, child = node.First + lane;
                if (minX <= Unsafe.Add(ref data, p) && minY <= Unsafe.Add(ref data, p + 16) &&
                    maxX >= Unsafe.Add(ref data, p + 32) && maxY >= Unsafe.Add(ref data, p + 48))
                {
                    matches[length++] = (uint)~child;
                    found += Unsafe.Add(ref nodes, child).ValueCount;
                }
                else stack[top++] = child;
            }
        }
        return length;
    }

    /// <inheritdoc/>
    public List<T> Search(Rectangle bounds) { List<T> result = []; Search(bounds, result); return result; }

    /// <inheritdoc/>
    public long SearchBatch(ReadOnlySpan<Rectangle> queries, ReadOnlySpan<List<T>> results, Span<int> counts)
    {
        if (results.Length != queries.Length) throw new ArgumentException("Provide one result list per query.", nameof(results));
        if (counts.Length < queries.Length) throw new ArgumentException("Provide at least one count slot per query.", nameof(counts));
        for (int i = 0; i < results.Length; i++) if (results[i] is null) throw new ArgumentException("Result lists must not be null.", nameof(results));
        long found = 0;
        for (int i = 0; i < queries.Length; i++) { counts[i] = Search(queries[i], results[i]); found += counts[i]; }
        return found;
    }
}
