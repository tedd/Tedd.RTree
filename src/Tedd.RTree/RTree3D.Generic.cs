using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Numerics;

namespace Tedd.RTree;

/// <summary>A mutable three-dimensional R-tree with incremental updates and packed bulk loading.</summary>
/// <remarks>Concurrent searches are safe while the tree is unchanged, provided each search owns its result list. Mutation during a search is not safe.</remarks>
public sealed class RTree3D<TCoordinate, T> : IMutableSpatialIndex<Box<TCoordinate>, T>
    where TCoordinate : struct, INumber<TCoordinate>
{
    private sealed class Node(bool leaf, int capacity)
    {
        // Leaves never carry child references; branches never carry user values.
        internal readonly Box<TCoordinate>[] Boxes = new Box<TCoordinate>[capacity + 1];
        internal readonly T[]? Values = leaf ? new T[capacity + 1] : null;
        internal readonly Node?[]? Children = leaf ? null : new Node?[capacity + 1];
        internal readonly bool Leaf = leaf;
        internal int Count;
        internal Box<TCoordinate> Bounds;
    }

    private struct Entry(Box<TCoordinate> bounds, Node? child, T value)
    {
        internal Box<TCoordinate> Bounds = bounds;
        internal Node? Child = child;
        internal T Value = value;
    }

    // At most capacity + 1 entries; exact integer metrics contain managed BigInteger storage.
    // A bounded inline array keeps this split-local cache off the managed heap.
    [InlineArray(129)]
    private struct SplitAreaBuffer { private SpatialMeasure<TCoordinate> _element0; }

    private readonly int _capacity;
    private readonly int _minimum;
    private Node _root;
    private List<Entry>? _reinsertScratch;

    /// <param name="maxEntries">Maximum entries per node, from 4 to 128.</param>
    public RTree3D(int maxEntries = 16)
    {
        if (maxEntries is < 4 or > 128)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));

        _capacity = maxEntries;
        _minimum = maxEntries / 2;
        _root = new Node(true, maxEntries);
    }

    /// <summary>Number of indexed items.</summary>
    public int Count { get; private set; }

    /// <summary>Inserts an item. Duplicate items and rectangles are permitted.</summary>
    public void Insert(Box<TCoordinate> bounds, T item)
    {
        InsertEntry(new Entry(bounds, null, item));
        Count++;
    }

    private void InsertEntry(Entry entry)
    {
        Insert(_root, entry, out Node? sibling);
        if (sibling is not null)
        {
            Node oldRoot = _root;
            Node newRoot = new(false, _capacity);
            Add(newRoot, new Entry(oldRoot.Bounds, oldRoot, default!));
            Add(newRoot, new Entry(sibling.Bounds, sibling, default!));
            _root = newRoot;
        }
    }

    /// <summary>Removes one entry matching both its bounds and value.</summary>
    /// <returns>Whether a matching entry was found.</returns>
    public bool Remove(Box<TCoordinate> bounds, T item)
    {
        if (Count == 0 || !_root.Bounds.Contains(bounds)) return false;
        List<Entry> reinserts = _reinsertScratch ??= [];
        try
        {
            if (!Remove(_root, bounds, item, reinserts)) return false;
            Count--;
            while (!_root.Leaf && _root.Count == 1)
                _root = _root.Children![0]!;
            if (_root.Count == 0)
                _root = new Node(true, _capacity);
            foreach (Entry entry in reinserts)
                InsertEntry(entry);
            if (Count == 0) _reinsertScratch = null;
            return true;
        }
        finally { reinserts.Clear(); }
    }

    /// <summary>Moves one matching entry to new bounds.</summary>
    /// <returns>Whether a matching entry was found and moved.</returns>
    public bool Update(Box<TCoordinate> oldBounds, T item, Box<TCoordinate> newBounds)
    {
        if (!Remove(oldBounds, item)) return false;
        Insert(newBounds, item);
        return true;
    }

    /// <summary>Builds a packed tree from a batch. The tree must be empty; later individual updates are allowed.</summary>
    /// <remarks>Uses three-axis Morton ordering and bottom-up packing. Input order is not modified.</remarks>
    public void BulkLoad(IReadOnlyList<SpatialEntry3D<TCoordinate, T>> items)
        => BulkLoadCore(items, null);

    /// <summary>Builds a packed tree using caller-owned reusable scratch arrays.</summary>
    /// <remarks>The tree must be empty. Do not use the workspace concurrently with another bulk load.</remarks>
    public void BulkLoad(IReadOnlyList<SpatialEntry3D<TCoordinate, T>> items, BulkLoadWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        BulkLoadCore(items, workspace);
    }

    private void BulkLoadCore(IReadOnlyList<SpatialEntry3D<TCoordinate, T>> items, BulkLoadWorkspace? workspace)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (Count != 0)
            throw new InvalidOperationException("Bulk loading requires an empty tree.");
        int itemCount = items.Count;
        if (itemCount == 0)
            return;

        if (items is SpatialEntry3D<TCoordinate, T>[] array)
        {
            BulkLoadPacked(array, workspace);
        }
        else if (items is List<SpatialEntry3D<TCoordinate, T>> list)
        {
            BulkLoadPacked(CollectionsMarshal.AsSpan(list), workspace);
        }
        else
        {
            // Retain IReadOnlyList's indexed contract, including custom lists without enumeration.
            SpatialEntry3D<TCoordinate, T>[] copy = new SpatialEntry3D<TCoordinate, T>[itemCount];
            for (int i = 0; i < copy.Length; i++) copy[i] = items[i];
            BulkLoadPacked(copy, workspace);
        }
    }

    private void BulkLoadPacked(ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items, BulkLoadWorkspace? workspace)
    {
        int itemCount = items.Length;
        workspace?.EnsureCapacity(itemCount);
        int[]? rentedOrder = null, rentedScatter = null;
        uint[]? rentedKeys = null;
        try
        {
            Span<int> order = workspace is null
                ? (rentedOrder = ArrayPool<int>.Shared.Rent(itemCount)).AsSpan(0, itemCount)
                : workspace.Order.AsSpan(0, itemCount);
            Span<uint> keys = workspace is null
                ? (rentedKeys = ArrayPool<uint>.Shared.Rent(itemCount)).AsSpan(0, itemCount)
                : workspace.HilbertKeys(itemCount);
            Box<TCoordinate> extent = items[0].Bounds;
            for (int i = 1; i < itemCount; i++) extent = Box<TCoordinate>.Union(extent, items[i].Bounds);
            var axisX = new SpatialKeyAxis<TCoordinate>(extent.MinX, extent.MaxX, 1023);
            var axisY = new SpatialKeyAxis<TCoordinate>(extent.MinY, extent.MaxY, 1023);
            var axisZ = new SpatialKeyAxis<TCoordinate>(extent.MinZ, extent.MaxZ, 1023);
            for (int i = 0; i < itemCount; i++)
            {
                Box<TCoordinate> b = items[i].Bounds;
                keys[i] = SpatialOrder3D.Morton(axisX.Center(b.MinX, b.MaxX), axisY.Center(b.MinY, b.MaxY), axisZ.Center(b.MinZ, b.MaxZ));
                order[i] = i;
            }
            // Primitive keys avoid virtual comparisons through an indirect coordinate lookup.
            if (itemCount < 2048)
                keys.Sort(order);
            else
            {
                Span<int> scatter = workspace is null
                    ? (rentedScatter = ArrayPool<int>.Shared.Rent(itemCount)).AsSpan(0, itemCount)
                    : workspace.HilbertScatter(itemCount);
                HilbertOrder.SortIndices(keys, order, scatter);
            }
            Node[] level = new Node[(itemCount - 1) / _capacity + 1];
            for (int n = 0, start = 0; n < level.Length; n++, start += _capacity)
            {
                Node node = new(true, _capacity);
                int count = Math.Min(_capacity, itemCount - start);
                Box<TCoordinate>[] boxes = node.Boxes;
                T[] values = node.Values!;
                SpatialEntry3D<TCoordinate, T> first = items[order[start]];
                Box<TCoordinate> bounds = first.Bounds;
                boxes[0] = bounds;
                values[0] = first.Item;
                for (int j = 1; j < count; j++)
                {
                    SpatialEntry3D<TCoordinate, T> item = items[order[start + j]];
                    boxes[j] = item.Bounds;
                    values[j] = item.Item;
                    bounds = Box<TCoordinate>.Union(bounds, item.Bounds);
                }
                node.Count = count;
                node.Bounds = bounds;
                level[n] = node;
            }
            while (level.Length > 1)
            {
                Node[] parents = new Node[(level.Length - 1) / _capacity + 1];
                for (int n = 0, start = 0; n < parents.Length; n++, start += _capacity)
                {
                    Node parent = new(false, _capacity);
                    int count = Math.Min(_capacity, level.Length - start);
                    Box<TCoordinate>[] boxes = parent.Boxes;
                    Node?[] children = parent.Children!;
                    Node firstChild = level[start];
                    Box<TCoordinate> bounds = firstChild.Bounds;
                    boxes[0] = bounds;
                    children[0] = firstChild;
                    for (int j = 1; j < count; j++)
                    {
                        Node child = level[start + j];
                        boxes[j] = child.Bounds;
                        children[j] = child;
                        bounds = Box<TCoordinate>.Union(bounds, child.Bounds);
                    }
                    parent.Count = count;
                    parent.Bounds = bounds;
                    parents[n] = parent;
                }
                level = parents;
            }
            _root = level[0];
            Count = itemCount;
        }
        finally
        {
            if (rentedOrder is not null) ArrayPool<int>.Shared.Return(rentedOrder);
            if (rentedKeys is not null) ArrayPool<uint>.Shared.Return(rentedKeys);
            if (rentedScatter is not null) ArrayPool<int>.Shared.Return(rentedScatter);
        }
    }

    /// <summary>Appends intersecting items to <paramref name="results"/> and returns the number appended.</summary>
    public int Search(Box<TCoordinate> bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return SearchCore(in bounds, results);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SearchCore(in Box<TCoordinate> bounds, List<T> results)
    {
        Node root = _root;
        if (root.Count == 0 || !root.Bounds.Intersects(bounds))
            return 0;
        if (bounds.Contains(root.Bounds))
            return CollectValues(root, results);
        return Search(root, in bounds, results);
    }

    /// <summary>Appends matches for each query to its result list and writes the appended counts.</summary>
    /// <returns>The total number of matches appended across all queries.</returns>
    /// <remarks>
    /// Results must have one non-null list per query; counts must have at least one slot per query.
    /// Existing list contents are preserved. Inputs and output storage must not be changed concurrently.
    /// The tree must not be mutated while the batch runs.
    /// </remarks>
    public long SearchBatch(ReadOnlySpan<Box<TCoordinate>> queries, ReadOnlySpan<List<T>> results, Span<int> counts)
    {
        if (results.Length != queries.Length)
            throw new ArgumentException("Provide one result list per query.", nameof(results));
        if (counts.Length < queries.Length)
            throw new ArgumentException("Provide at least one count slot per query.", nameof(counts));
        // Validate the entire batch before appending, including lists belonging to empty queries.
        for (int i = 0; i < results.Length; i++)
            if (results[i] is null)
                throw new ArgumentException("Result lists must not be null.", nameof(results));
        long total = 0;
        for (int i = 0; i < queries.Length; i++)
        {
            int found = SearchCore(in queries[i], results[i]);
            counts[i] = found;
            total += found;
        }
        return total;
    }

    /// <summary>Returns a new list containing items whose bounds intersect <paramref name="bounds"/>.</summary>
    public List<T> Search(Box<TCoordinate> bounds)
    {
        List<T> results = [];
        SearchCore(in bounds, results);
        return results;
    }

    /// <summary>Removes all indexed items.</summary>
    public void Clear()
    {
        _root = new Node(true, _capacity);
        Count = 0;
        _reinsertScratch = null;
    }

    private static int CollectValues(Node node, List<T> results)
    {
        if (node.Leaf)
        {
            results.AddRange(node.Values!.AsSpan(0, node.Count));
            return node.Count;
        }
        int found = 0;
        for (int i = 0; i < node.Count; i++) found += CollectValues(node.Children![i]!, results);
        return found;
    }

    private static int Search(Node node, in Box<TCoordinate> bounds, List<T> results)
    {
        int count = node.Count;
        ReadOnlySpan<Box<TCoordinate>> entries = node.Boxes.AsSpan(0, count);
        ref Box<TCoordinate> boxRef = ref MemoryMarshal.GetReference(entries);
        TCoordinate qMinX = bounds.MinX, qMinY = bounds.MinY, qMinZ = bounds.MinZ;
        TCoordinate qMaxX = bounds.MaxX, qMaxY = bounds.MaxY, qMaxZ = bounds.MaxZ;
        int found = 0;
        if (node.Leaf)
        {
            ReadOnlySpan<T> values = node.Values!.AsSpan(0, count);
            ref T valRef = ref MemoryMarshal.GetReference(values);
            for (nuint i = 0; i < (nuint)count; i++)
            {
                ref readonly Box<TCoordinate> entry = ref Unsafe.Add(ref boxRef, i);
                if (entry.MinX <= qMaxX && entry.MaxX >= qMinX &&
                    entry.MinY <= qMaxY && entry.MaxY >= qMinY &&
                    entry.MinZ <= qMaxZ && entry.MaxZ >= qMinZ)
                {
                    results.Add(Unsafe.Add(ref valRef, i));
                    found++;
                }
            }
        }
        else
        {
            ReadOnlySpan<Node?> children = node.Children!.AsSpan(0, count);
            ref Node? childRef = ref MemoryMarshal.GetReference(children);
            for (nuint i = 0; i < (nuint)count; i++)
            {
                ref readonly Box<TCoordinate> entry = ref Unsafe.Add(ref boxRef, i);
                if (entry.MinX <= qMaxX && entry.MaxX >= qMinX &&
                    entry.MinY <= qMaxY && entry.MaxY >= qMinY &&
                    entry.MinZ <= qMaxZ && entry.MaxZ >= qMinZ)
                {
                    Node child = Unsafe.Add(ref childRef, i)!;
                    found += (qMinX <= entry.MinX && qMinY <= entry.MinY && qMinZ <= entry.MinZ &&
                              qMaxX >= entry.MaxX && qMaxY >= entry.MaxY && qMaxZ >= entry.MaxZ)
                        ? CollectValues(child, results)
                        : Search(child, in bounds, results);
                }
            }
        }
        return found;
    }

    private bool Remove(Node node, in Box<TCoordinate> bounds, T item, List<Entry> reinserts)
    {
        if (node.Leaf)
        {
            for (int i = 0; i < node.Count; i++)
            {
                Entry entry = ReadEntry(node, i);
                if (entry.Bounds != bounds || !EqualityComparer<T>.Default.Equals(entry.Value, item)) continue;
                RemoveAt(node, i);
                RecomputeBounds(node);
                return true;
            }
            return false;
        }

        for (int i = 0; i < node.Count; i++)
        {
            if (!node.Boxes[i].Contains(bounds)) continue;
            Node child = node.Children![i]!;
            if (!Remove(child, bounds, item, reinserts)) continue;
            if (child.Count < _minimum)
            {
                CollectLeafEntries(child, reinserts);
                RemoveAt(node, i);
            }
            else
                node.Boxes[i] = child.Bounds;
            RecomputeBounds(node);
            return true;
        }
        return false;
    }

    private static void RemoveAt(Node node, int index)
    {
        int last = --node.Count;
        if (index != last)
        {
            node.Boxes[index] = node.Boxes[last];
            if (node.Leaf) node.Values![index] = node.Values[last];
            else node.Children![index] = node.Children[last];
        }
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TCoordinate>())
            node.Boxes[last] = default;
        if (node.Leaf)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                node.Values![last] = default!;
        }
        else node.Children![last] = null;
    }

    private static void RecomputeBounds(Node node)
    {
        if (node.Count == 0)
        {
            node.Bounds = default;
            return;
        }
        Box<TCoordinate> bounds = node.Boxes[0];
        for (int i = 1; i < node.Count; i++)
            bounds = Box<TCoordinate>.Union(bounds, node.Boxes[i]);
        node.Bounds = bounds;
    }

    private static void CollectLeafEntries(Node node, List<Entry> entries)
    {
        if (node.Leaf)
        {
            for (int i = 0; i < node.Count; i++) entries.Add(ReadEntry(node, i));
        }
        else
        {
            for (int i = 0; i < node.Count; i++) CollectLeafEntries(node.Children![i]!, entries);
        }
    }

    private void Insert(Node node, Entry entry, out Node? sibling)
    {
        if (node.Leaf)
        {
            Add(node, entry);
        }
        else
        {
            int selected = ChooseSubtree(node, entry.Bounds);
            Node child = node.Children![selected]!;
            Insert(child, entry, out Node? childSibling);
            node.Boxes[selected] = child.Bounds;
            node.Bounds = Box<TCoordinate>.Union(node.Bounds, child.Bounds);
            if (childSibling is not null)
                Add(node, new Entry(childSibling.Bounds, childSibling, default!));
        }

        sibling = node.Count > _capacity ? Split(node) : null;
    }

    private static int ChooseSubtree(Node node, in Box<TCoordinate> bounds)
    {
        int best = 0;
        SpatialMeasure<TCoordinate> bestEnlargement = SpatialMeasure<TCoordinate>.PositiveInfinity;
        SpatialMeasure<TCoordinate> bestArea = SpatialMeasure<TCoordinate>.PositiveInfinity;
        for (int i = 0; i < node.Count; i++)
        {
            Box<TCoordinate> current = node.Boxes[i];
            SpatialMeasure<TCoordinate> area = current.Area;
            SpatialMeasure<TCoordinate> enlargement = Enlargement(current, bounds, area);
            if (enlargement < bestEnlargement ||
                (enlargement == bestEnlargement && area < bestArea))
            {
                best = i;
                bestEnlargement = enlargement;
                bestArea = area;
            }
        }
        return best;
    }

    private Node Split(Node node)
    {
        int length = node.Count;
        Entry[] entries = new Entry[length];
        SplitAreaBuffer entryAreas = default;
        for (int i = 0; i < length; i++)
        {
            entries[i] = ReadEntry(node, i);
            entryAreas[i] = entries[i].Bounds.Area;
        }
        int seedA = 0, seedB = 1;
        SpatialMeasure<TCoordinate> worstWaste = SpatialMeasure<TCoordinate>.NegativeInfinity;
        for (int i = 0; i < length - 1; i++)
        {
            for (int j = i + 1; j < length; j++)
            {
                SpatialMeasure<TCoordinate> waste = Box<TCoordinate>.Union(entries[i].Bounds, entries[j].Bounds).Area -
                    entryAreas[i] - entryAreas[j];
                if (waste > worstWaste)
                {
                    worstWaste = waste;
                    seedA = i;
                    seedB = j;
                }
            }
        }

        Node other = new(node.Leaf, _capacity);
        ulong unassignedLo = length < 64 ? (1UL << length) - 1UL : ulong.MaxValue;
        ulong unassignedHi = length > 64 ? (length < 128 ? (1UL << (length - 64)) - 1UL : ulong.MaxValue) : 0UL;
        bool unassigned128 = length == 129;
        Entry first = entries[seedA], second = entries[seedB];
        node.Count = 0;
        Add(node, first);
        Add(other, second);
        ClearBit(seedA, ref unassignedLo, ref unassignedHi, ref unassigned128);
        ClearBit(seedB, ref unassignedLo, ref unassignedHi, ref unassigned128);
        int remaining = length - 2;

        while (remaining > 0)
        {
            if (node.Count + remaining == _minimum || other.Count + remaining == _minimum)
            {
                Node target = node.Count + remaining == _minimum ? node : other;
                ulong m = unassignedLo;
                while (m != 0)
                {
                    int i = BitOperations.TrailingZeroCount(m);
                    m &= m - 1;
                    Add(target, entries[i]);
                }
                m = unassignedHi;
                while (m != 0)
                {
                    int i = 64 + BitOperations.TrailingZeroCount(m);
                    m &= m - 1;
                    Add(target, entries[i]);
                }
                if (unassigned128) Add(target, entries[128]);
                break;
            }

            int selected = -1;
            SpatialMeasure<TCoordinate> greatestDifference = SpatialMeasure<TCoordinate>.NegativeInfinity;
            Box<TCoordinate> boundsA = node.Bounds, boundsB = other.Bounds;
            SpatialMeasure<TCoordinate> areaA = boundsA.Area, areaB = boundsB.Area;
            SpatialMeasure<TCoordinate> enlargementA = SpatialMeasure<TCoordinate>.Zero, enlargementB = SpatialMeasure<TCoordinate>.Zero;
            ulong mask = unassignedLo;
            while (mask != 0)
            {
                int i = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                ref readonly Box<TCoordinate> entryBounds = ref entries[i].Bounds;
                SpatialMeasure<TCoordinate> a = Enlargement(boundsA, entryBounds, areaA);
                SpatialMeasure<TCoordinate> b = Enlargement(boundsB, entryBounds, areaB);
                SpatialMeasure<TCoordinate> difference = SpatialMeasure<TCoordinate>.Abs(a - b);
                if (difference > greatestDifference)
                {
                    greatestDifference = difference;
                    selected = i;
                    enlargementA = a;
                    enlargementB = b;
                }
            }
            if (length > 64)
            {
                mask = unassignedHi;
                while (mask != 0)
                {
                    int i = 64 + BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;
                    ref readonly Box<TCoordinate> entryBounds = ref entries[i].Bounds;
                    SpatialMeasure<TCoordinate> a = Enlargement(boundsA, entryBounds, areaA);
                    SpatialMeasure<TCoordinate> b = Enlargement(boundsB, entryBounds, areaB);
                    SpatialMeasure<TCoordinate> difference = SpatialMeasure<TCoordinate>.Abs(a - b);
                    if (difference > greatestDifference)
                    {
                        greatestDifference = difference;
                        selected = i;
                        enlargementA = a;
                        enlargementB = b;
                    }
                }
                if (unassigned128)
                {
                    ref readonly Box<TCoordinate> entryBounds = ref entries[128].Bounds;
                    SpatialMeasure<TCoordinate> a = Enlargement(boundsA, entryBounds, areaA);
                    SpatialMeasure<TCoordinate> b = Enlargement(boundsB, entryBounds, areaB);
                    SpatialMeasure<TCoordinate> difference = SpatialMeasure<TCoordinate>.Abs(a - b);
                    if (difference > greatestDifference)
                    {
                        greatestDifference = difference;
                        selected = 128;
                        enlargementA = a;
                        enlargementB = b;
                    }
                }
            }

            Node destination = enlargementA < enlargementB ? node :
                enlargementB < enlargementA ? other :
                areaA < areaB ? node :
                areaB < areaA ? other :
                node.Count <= other.Count ? node : other;
            Add(destination, entries[selected]);
            ClearBit(selected, ref unassignedLo, ref unassignedHi, ref unassigned128);
            remaining--;
        }
        // The vacated slots otherwise retain managed references after a split.
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TCoordinate>())
            Array.Clear(node.Boxes, node.Count, length - node.Count);
        if (node.Leaf)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                Array.Clear(node.Values!, node.Count, length - node.Count);
        }
        else Array.Clear(node.Children!, node.Count, length - node.Count);
        return other;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ClearBit(int index, ref ulong lo, ref ulong hi, ref bool bit128)
    {
        if (index < 64) lo &= ~(1UL << index);
        else if (index < 128) hi &= ~(1UL << (index - 64));
        else bit128 = false;
    }

    private static SpatialMeasure<TCoordinate> Enlargement(in Box<TCoordinate> current, in Box<TCoordinate> added, SpatialMeasure<TCoordinate> before)
    {
        SpatialMeasure<TCoordinate> after = Box<TCoordinate>.Union(current, added).Area;
        return after > before ? after - before : SpatialMeasure<TCoordinate>.Zero;
    }

    private static void Add(Node node, Entry entry)
    {
        int index = node.Count++;
        node.Boxes[index] = entry.Bounds;
        if (node.Leaf) node.Values![index] = entry.Value;
        else node.Children![index] = entry.Child;
        node.Bounds = node.Count == 1 ? entry.Bounds : Box<TCoordinate>.Union(node.Bounds, entry.Bounds);
    }

    private static Entry ReadEntry(Node node, int index) =>
        new(node.Boxes[index], node.Leaf ? null : node.Children![index], node.Leaf ? node.Values![index] : default!);

}
