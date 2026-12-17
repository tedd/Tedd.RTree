using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

/// <summary>A mutable two-dimensional R-tree with incremental updates and packed bulk loading.</summary>
/// <remarks>Concurrent searches are safe while the tree is unchanged, provided each search owns its result list. Mutation during a search is not safe.</remarks>
public sealed class RTree<T> : IMutableSpatialIndex<Rectangle, T>
{
    private sealed class Node(bool leaf, int capacity)
    {
        // Leaves never carry child references; branches never carry user values.
        internal readonly Rectangle[] Boxes = new Rectangle[capacity + 1];
        internal readonly T[]? Values = leaf ? new T[capacity + 1] : null;
        internal readonly Node?[]? Children = leaf ? null : new Node?[capacity + 1];
        internal readonly bool Leaf = leaf;
        internal int Count;
        internal Rectangle Bounds;
    }

    private struct Entry(Rectangle bounds, Node? child, T value)
    {
        internal Rectangle Bounds = bounds;
        internal Node? Child = child;
        internal T Value = value;
    }

    [InlineArray(129)]
    private struct SplitEntryBuffer { private Entry _element0; }

    private readonly int _capacity;
    private readonly int _minimum;
    private Node _root;
    private List<Entry>? _reinsertScratch;

    /// <param name="maxEntries">Maximum entries per node, from 4 to 128.</param>
    public RTree(int maxEntries = 16)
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
    public void Insert(Rectangle bounds, T item)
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
    public bool Remove(Rectangle bounds, T item)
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
    public bool Update(Rectangle oldBounds, T item, Rectangle newBounds)
    {
        if (Count == 0 || !_root.Bounds.Contains(oldBounds)) return false;
        int status = TryUpdateInPlace(_root, oldBounds, item, newBounds);
        if (status > 0) return true;
        if (status < 0) return false;
        if (!Remove(oldBounds, item)) return false;
        Insert(newBounds, item);
        return true;
    }

    // Returns 1 if updated in place, 0 if found but outside leaf bounds (fallback to remove+insert), -1 if not found.
    private static int TryUpdateInPlace(Node node, in Rectangle oldBounds, T item, in Rectangle newBounds)
    {
        if (node.Leaf)
        {
            Rectangle[] boxes = node.Boxes;
            T[] values = node.Values!;
            int count = node.Count;
            for (int i = 0; i < count; i++)
            {
                if (boxes[i] != oldBounds || !EqualityComparer<T>.Default.Equals(values[i], item)) continue;
                if (oldBounds == newBounds) return 1;
                Rectangle nodeBounds = node.Bounds;
                if (!nodeBounds.Contains(newBounds)) return 0;
                boxes[i] = newBounds;
                if (TouchesBoundary(oldBounds, nodeBounds))
                    RecomputeBounds(node);
                return 1;
            }
            return -1;
        }

        Rectangle[] childBoxes = node.Boxes;
        Node?[] children = node.Children!;
        int childCount = node.Count;
        for (int i = 0; i < childCount; i++)
        {
            if (!childBoxes[i].Contains(oldBounds)) continue;
            Node child = children[i]!;
            int status = TryUpdateInPlace(child, oldBounds, item, newBounds);
            if (status < 0) continue;
            if (status > 0)
            {
                Rectangle oldChildBounds = childBoxes[i];
                Rectangle newChildBounds = child.Bounds;
                if (oldChildBounds != newChildBounds)
                {
                    childBoxes[i] = newChildBounds;
                    if (TouchesBoundary(oldChildBounds, node.Bounds))
                        RecomputeBounds(node);
                }
            }
            return status;
        }
        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TouchesBoundary(in Rectangle inner, in Rectangle outer) =>
        inner.MinX == outer.MinX || inner.MinY == outer.MinY ||
        inner.MaxX == outer.MaxX || inner.MaxY == outer.MaxY;

    /// <summary>Builds a packed tree from a batch. The tree must be empty; later individual updates are allowed.</summary>
    /// <remarks>Uses Hilbert ordering and bottom-up packing. Input order is not modified.</remarks>
    public void BulkLoad(IReadOnlyList<SpatialEntry<T>> items)
        => BulkLoadCore(items, null);

    /// <summary>Builds a packed tree using caller-owned reusable scratch arrays.</summary>
    /// <remarks>The tree must be empty. Do not use the workspace concurrently with another bulk load.</remarks>
    public void BulkLoad(IReadOnlyList<SpatialEntry<T>> items, BulkLoadWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        BulkLoadCore(items, workspace);
    }

    private void BulkLoadCore(IReadOnlyList<SpatialEntry<T>> items, BulkLoadWorkspace? workspace)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (Count != 0)
            throw new InvalidOperationException("Bulk loading requires an empty tree.");
        int itemCount = items.Count;
        if (itemCount == 0)
            return;

        if (items is SpatialEntry<T>[] array)
        {
            BulkLoadPacked(array, workspace);
        }
        else if (items is List<SpatialEntry<T>> list)
        {
            BulkLoadPacked(CollectionsMarshal.AsSpan(list), workspace);
        }
        else
        {
            // Retain IReadOnlyList's indexed contract, including custom lists without enumeration.
            SpatialEntry<T>[] copy = new SpatialEntry<T>[itemCount];
            for (int i = 0; i < copy.Length; i++) copy[i] = items[i];
            BulkLoadPacked(copy, workspace);
        }
    }

    private void BulkLoadPacked(ReadOnlySpan<SpatialEntry<T>> items, BulkLoadWorkspace? workspace)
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
            Rectangle extent = Rectangle.UnionAll(items);
            // Halving before subtraction keeps the normalization finite even for [-MaxValue, MaxValue].
            double minX = extent.MinX * 0.5, minY = extent.MinY * 0.5;
            double width = extent.MaxX * 0.5 - minX, height = extent.MaxY * 0.5 - minY;
            double scaleX = width > 0 ? 65535 / width : 0, scaleY = height > 0 ? 65535 / height : 0;
            PackedKeyEncoding.Fill(items, keys, order, minX, minY, width, height, scaleX, scaleY);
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
                Rectangle[] boxes = node.Boxes;
                T[] values = node.Values!;
                SpatialEntry<T> first = items[order[start]];
                Rectangle bounds = first.Bounds;
                boxes[0] = bounds;
                values[0] = first.Item;
                for (int j = 1; j < count; j++)
                {
                    SpatialEntry<T> item = items[order[start + j]];
                    boxes[j] = item.Bounds;
                    values[j] = item.Item;
                    bounds = Rectangle.Union(bounds, item.Bounds);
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
                    Rectangle[] boxes = parent.Boxes;
                    Node?[] children = parent.Children!;
                    Node firstChild = level[start];
                    Rectangle bounds = firstChild.Bounds;
                    boxes[0] = bounds;
                    children[0] = firstChild;
                    for (int j = 1; j < count; j++)
                    {
                        Node child = level[start + j];
                        boxes[j] = child.Bounds;
                        children[j] = child;
                        bounds = Rectangle.Union(bounds, child.Bounds);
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
    public int Search(Rectangle bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return SearchCore(in bounds, results);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SearchCore(in Rectangle bounds, List<T> results)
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
    public long SearchBatch(ReadOnlySpan<Rectangle> queries, ReadOnlySpan<List<T>> results, Span<int> counts)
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
    public List<T> Search(Rectangle bounds)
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

    private static int Search(Node node, in Rectangle bounds, List<T> results)
    {
        int count = node.Count;
        ReadOnlySpan<Rectangle> entries = node.Boxes.AsSpan(0, count);
        ref Rectangle boxRef = ref MemoryMarshal.GetReference(entries);
        double qMinX = bounds.MinX, qMinY = bounds.MinY, qMaxX = bounds.MaxX, qMaxY = bounds.MaxY;
        int found = 0;
        if (node.Leaf)
        {
            ReadOnlySpan<T> values = node.Values!.AsSpan(0, count);
            ref T valRef = ref MemoryMarshal.GetReference(values);
            for (nuint i = 0; i < (nuint)count; i++)
            {
                ref readonly Rectangle entry = ref Unsafe.Add(ref boxRef, i);
                if (entry.MinX <= qMaxX && entry.MaxX >= qMinX && entry.MinY <= qMaxY && entry.MaxY >= qMinY)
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
                ref readonly Rectangle entry = ref Unsafe.Add(ref boxRef, i);
                if (entry.MinX <= qMaxX && entry.MaxX >= qMinX && entry.MinY <= qMaxY && entry.MaxY >= qMinY)
                {
                    Node child = Unsafe.Add(ref childRef, i)!;
                    found += (qMinX <= entry.MinX && qMinY <= entry.MinY && qMaxX >= entry.MaxX && qMaxY >= entry.MaxY)
                        ? CollectValues(child, results)
                        : Search(child, in bounds, results);
                }
            }
        }
        return found;
    }

    private bool Remove(Node node, in Rectangle bounds, T item, List<Entry> reinserts)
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
        Rectangle bounds = node.Boxes[0];
        for (int i = 1; i < node.Count; i++)
            bounds = Rectangle.Union(bounds, node.Boxes[i]);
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
            node.Bounds = Rectangle.Union(node.Bounds, child.Bounds);
            if (childSibling is not null)
                Add(node, new Entry(childSibling.Bounds, childSibling, default!));
        }

        sibling = node.Count > _capacity ? Split(node) : null;
    }

    private static int ChooseSubtree(Node node, in Rectangle bounds)
    {
        int best = 0;
        double bestEnlargement = double.MaxValue;
        double bestArea = double.MaxValue;
        for (int i = 0; i < node.Count; i++)
        {
            Rectangle current = node.Boxes[i];
            double area = current.Area;
            double enlargement = Enlargement(current, bounds, area);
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
        SplitEntryBuffer entriesBuffer = default;
        Span<Entry> entries = entriesBuffer;
        Span<double> entryAreas = stackalloc double[length];
        for (int i = 0; i < length; i++)
        {
            Entry e = ReadEntry(node, i);
            entries[i] = e;
            entryAreas[i] = e.Bounds.Area;
        }
        int seedA = 0, seedB = 1;
        double worstWaste = double.NegativeInfinity;
        for (int i = 0; i < length - 1; i++)
        {
            ref readonly Rectangle bi = ref entries[i].Bounds;
            double areaI = entryAreas[i];
            for (int j = i + 1; j < length; j++)
            {
                double waste = Rectangle.Union(bi, entries[j].Bounds).Area -
                    areaI - entryAreas[j];
                if (waste > worstWaste)
                {
                    worstWaste = waste;
                    seedA = i;
                    seedB = j;
                }
            }
        }

        Node other = new(node.Leaf, _capacity);
        Span<bool> assigned = stackalloc bool[length];
        Entry first = entries[seedA], second = entries[seedB];
        node.Count = 0;
        Add(node, first);
        Add(other, second);
        assigned[seedA] = assigned[seedB] = true;
        int remaining = length - 2;

        while (remaining > 0)
        {
            if (node.Count + remaining == _minimum || other.Count + remaining == _minimum)
            {
                Node target = node.Count + remaining == _minimum ? node : other;
                for (int i = 0; i < length; i++)
                    if (!assigned[i]) Add(target, entries[i]);
                break;
            }

            int selected = -1;
            double greatestDifference = double.NegativeInfinity;
            Rectangle boundsA = node.Bounds, boundsB = other.Bounds;
            double areaA = boundsA.Area, areaB = boundsB.Area;
            double enlargementA = 0, enlargementB = 0;
            for (int i = 0; i < length; i++)
            {
                if (assigned[i]) continue;
                ref readonly Rectangle entryBounds = ref entries[i].Bounds;
                double a = Enlargement(boundsA, entryBounds, areaA);
                double b = Enlargement(boundsB, entryBounds, areaB);
                double difference = Math.Abs(a - b);
                if (difference > greatestDifference)
                {
                    greatestDifference = difference;
                    selected = i;
                    enlargementA = a;
                    enlargementB = b;
                }
            }

            Node destination = enlargementA < enlargementB ? node :
                enlargementB < enlargementA ? other :
                areaA < areaB ? node :
                areaB < areaA ? other :
                node.Count <= other.Count ? node : other;
            Add(destination, entries[selected]);
            assigned[selected] = true;
            remaining--;
        }
        // The vacated slots otherwise retain managed references after a split.
        if (node.Leaf)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                Array.Clear(node.Values!, node.Count, length - node.Count);
        }
        else Array.Clear(node.Children!, node.Count, length - node.Count);
        return other;
    }

    private static double Enlargement(in Rectangle current, in Rectangle added, double before)
    {
        double after = Rectangle.Union(current, added).Area;
        return after > before ? after - before : 0;
    }

    private static void Add(Node node, Entry entry)
    {
        int index = node.Count++;
        node.Boxes[index] = entry.Bounds;
        if (node.Leaf) node.Values![index] = entry.Value;
        else node.Children![index] = entry.Child;
        node.Bounds = node.Count == 1 ? entry.Bounds : Rectangle.Union(node.Bounds, entry.Bounds);
    }

    private static Entry ReadEntry(Node node, int index) =>
        new(node.Boxes[index], node.Leaf ? null : node.Children![index], node.Leaf ? node.Values![index] : default!);

}
