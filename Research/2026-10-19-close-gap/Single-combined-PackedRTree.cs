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
    private readonly float[]? _singleBounds;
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
        if (Count >= 2048 || maxEntries != 16 || !Avx.IsSupported)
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
        Rectangle extent = source[0].Bounds;
        bool single = IsExactlySingle(extent);
        for (int i = 1; i < source.Length; i++) extent = Rectangle.Union(extent, source[i].Bounds);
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
        if (single) _singleBounds = new float[total * 64];
        else _bounds = new double[total * 64];
        _values = new T[Count];
        // At most 137 nodes for <=2047 entries. One bounded construction scratch area.
        Span<Rectangle> extents = stackalloc Rectangle[total];
        for (int node = 0; node < leaves; node++)
        {
            int first = node * 16, count = Math.Min(16, Count - first);
            Rectangle aggregate = source[order[first]].Bounds;
            for (int lane = 0; lane < count; lane++)
            {
                var entry = source[order[first + lane]];
                _values[first + lane] = entry.Item;
                if (_singleBounds is { } singles)
                {
                    if (!TryStoreSingle(singles, node, lane, entry.Bounds))
                    {
                        // Every previously stored float endpoint was proved exact.
                        // Initialized padding and unfilled slots migrate as zero.
                        var migrated = new double[singles.Length];
                        for (int p = 0; p < migrated.Length; p++) migrated[p] = singles[p];
                        _bounds = migrated;
                        _singleBounds = null;
                        Store(node, lane, entry.Bounds);
                    }
                }
                else Store(node, lane, entry.Bounds);
                if (lane != 0) aggregate = Rectangle.Union(aggregate, entry.Bounds);
            }
            _nodes[node] = new(first, first, count, (byte)count, true);
            extents[node] = aggregate;
        }
        int lowerStart = 0, lowerCount = leaves, upperStart = leaves;
        while (lowerCount > 1)
        {
            int upperCount = (lowerCount + 15) / 16;
            for (int parent = 0; parent < upperCount; parent++)
            {
                int first = lowerStart + parent * 16, count = Math.Min(16, lowerStart + lowerCount - first);
                int node = upperStart + parent;
                Rectangle aggregate = extents[first];
                for (int lane = 0; lane < count; lane++)
                {
                    Store(node, lane, extents[first + lane]);
                    if (lane != 0) aggregate = Rectangle.Union(aggregate, extents[first + lane]);
                }
                int valueStart = _nodes[first].FirstValue;
                Node last = _nodes[first + count - 1];
                _nodes[node] = new(first, valueStart, last.FirstValue + last.ValueCount - valueStart, (byte)count, false);
                extents[node] = aggregate;
            }
            lowerStart = upperStart; lowerCount = upperCount; upperStart += upperCount;
        }
        _root = total - 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Store(int node, int lane, in Rectangle b)
    {
        int p = node * 64 + lane;
        if (_singleBounds is { } singles)
        {
            singles[p] = (float)b.MinX; singles[p + 16] = (float)b.MinY;
            singles[p + 32] = (float)b.MaxX; singles[p + 48] = (float)b.MaxY;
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
        if (Count == 0 || !_extent.Intersects(bounds)) return 0;
        if (bounds.Contains(_extent)) { results.AddRange(_values.AsSpan()); return Count; }
        return SearchCore(bounds, results);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int SearchCore(Rectangle query, List<T> results)
    {
        Span<ulong> matches = stackalloc ulong[_nodes.Length];
        int found;
        int length = _singleBounds is not null
            ? FindSingleMatches(query, matches, out found)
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
    private static bool TryStoreSingle(float[] target, int node, int lane, Rectangle box)
    {
        var original = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref box));
        var narrow = Avx.ConvertToVector128Single(original);
        if (Avx.MoveMask(Avx.CompareEqual(original, Avx.ConvertToVector256Double(narrow))) != 15) return false;
        int p = node * 64 + lane;
        target[p] = narrow.GetElement(0); target[p + 16] = narrow.GetElement(1);
        target[p + 32] = narrow.GetElement(2); target[p + 48] = narrow.GetElement(3);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsExactlySingle(Rectangle box)
    {
        var original = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref box));
        var restored = Avx.ConvertToVector256Double(Avx.ConvertToVector128Single(original));
        return Avx.MoveMask(Avx.CompareEqual(original, restored)) == 15;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FloorSingle(double value)
    {
        float rounded = (float)value;
        if ((double)rounded > value)
        {
            int bits = BitConverter.SingleToInt32Bits(rounded);
            if ((bits & int.MaxValue) == 0) return -float.Epsilon;
            rounded = BitConverter.Int32BitsToSingle(bits < 0 ? bits + 1 : bits - 1);
        }
        return rounded;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float CeilingSingle(double value)
    {
        float rounded = (float)value;
        if ((double)rounded < value)
        {
            int bits = BitConverter.SingleToInt32Bits(rounded);
            if ((bits & int.MaxValue) == 0) return float.Epsilon;
            rounded = BitConverter.Int32BitsToSingle(bits < 0 ? bits - 1 : bits + 1);
        }
        return rounded;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int FindSingleMatches(Rectangle query, Span<ulong> matches, out int found)
    {
        Span<int> stack = stackalloc int[64];
        int top = 0, length = 0;
        found = 0;
        stack[top++] = _root;
        ref float data = ref MemoryMarshal.GetArrayDataReference(_singleBounds!);
        ref Node nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        // Stored endpoints are exact floats. Inward-rounded query thresholds
        // preserve each inclusive double predicate, even for thin query ranges.
        float minX = CeilingSingle(query.MinX), minY = CeilingSingle(query.MinY);
        float maxX = FloorSingle(query.MaxX), maxY = FloorSingle(query.MaxY);
        var qMinX = Vector256.Create(minX); var qMinY = Vector256.Create(minY);
        var qMaxX = Vector256.Create(maxX); var qMaxY = Vector256.Create(maxY);
        while (top != 0)
        {
            int nodeIndex = stack[--top];
            Node node = Unsafe.Add(ref nodes, nodeIndex);
            int baseIndex = nodeIndex * 64;
            uint mask = 0;
            for (int lane = 0; lane < node.ChildCount; lane += 8)
            {
                var match = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane)), qMaxX);
                match &= Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 16)), qMaxY);
                match &= Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 32)), qMinX);
                match &= Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 48)), qMinY);
                mask |= (uint)Avx.MoveMask(match) << lane;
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
                if (qMinX.GetElement(0) <= Unsafe.Add(ref data, p) && qMinY.GetElement(0) <= Unsafe.Add(ref data, p + 16) &&
                    qMaxX.GetElement(0) >= Unsafe.Add(ref data, p + 32) && qMaxY.GetElement(0) >= Unsafe.Add(ref data, p + 48))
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
