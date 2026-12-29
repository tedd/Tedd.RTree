using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>A mutable three-dimensional R-tree with incremental updates and packed bulk loading.</summary>
/// <remarks>Concurrent searches are safe while the tree is unchanged, provided each search owns its result list. Mutation during a search is not safe.</remarks>
public sealed class RTree3D<TCoordinate, T> : IMutableSpatialIndex<Box<TCoordinate>, T>
    where TCoordinate : struct, INumber<TCoordinate>
{
    private struct Entry(Box<TCoordinate> bounds, int childId, T value)
    {
        internal Box<TCoordinate> Bounds = bounds;
        internal int ChildId = childId;
        internal T Value = value;
    }

    [InlineArray(129)]
    private struct SplitEntryBuffer { private Entry _element0; }

    [InlineArray(129)]
    private struct SplitAreaBuffer { private SpatialMeasure<TCoordinate> _element0; }

    [InlineArray(17)]
    private struct SplitValBuffer17 { private T _element0; }

    [InlineArray(32)]
    private struct SearchStack16 { private ulong _0; }

    private struct GenericStackFrame
    {
        public int NodeId;
        public ulong MaskLo;
        public ulong MaskHi;
    }

    [InlineArray(32)]
    private struct GenericSearchStack { private GenericStackFrame _0; }

    private readonly int _capacity;
    private readonly int _minimum;
    private readonly int _stride;       // SIMD-aligned per-plane slot count (16 for default capacity 16)
    private readonly int _nodeCoordSpan; // 6 * _stride contiguous coordinates per node in _coords[]

    // Flat node-local SoA layout (MEM-08/MEM-09/MEM-18):
    // Node id owns _coords[id*_nodeCoordSpan ..] laid out as 6 contiguous planes of length _stride:
    //   [0*_stride: MinX] [1*_stride: MaxX] [2*_stride: MinY] [3*_stride: MaxY] [4*_stride: MinZ] [5*_stride: MaxZ]
    // _nodePayloads[id] >= 0: leaf slot base in _values[]; < 0: ~payload is branch slot base in _children[].
    private int[] _nodePayloads;
    private int[] _nodeCounts;
    private Box<TCoordinate>[] _nodeBounds;
    private TCoordinate[] _coords;
    private T[] _values;
    private int[] _children;
    private int _nodeCount;
    private int _leafPayloadUsed;
    private int _branchPayloadUsed;
    private int _root;
    private bool _isPackedContiguous;

    private Stack<int>? _freeNodes;
    private Stack<int>? _freeLeafPayloads;
    private Stack<int>? _freeBranchPayloads;
    private List<Entry>? _reinsertScratch;

    /// <param name="maxEntries">Maximum entries per node, from 4 to 128.</param>
    public RTree3D(int maxEntries = 16)
    {
        if (maxEntries is < 4 or > 128)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));

        _capacity = maxEntries;
        _minimum = maxEntries / 2;
        _stride = ComputeStride(maxEntries);
        _nodeCoordSpan = _stride * 6;

        _nodePayloads = new int[4];
        _nodeCounts = new int[4];
        _nodeBounds = new Box<TCoordinate>[4];
        _coords = new TCoordinate[4 * _nodeCoordSpan];
        _values = new T[4 * _capacity];
        _children = [];
        InitEmptyRoot();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeStride(int capacity)
    {
        if (typeof(TCoordinate) == typeof(int) || typeof(TCoordinate) == typeof(float))
            return (capacity + 7) & ~7;
        if (typeof(TCoordinate) == typeof(double) || typeof(TCoordinate) == typeof(long))
            return (capacity + 3) & ~3;
        return capacity;
    }

    private void InitEmptyRoot()
    {
        _nodeCount = 1;
        _leafPayloadUsed = _capacity;
        _branchPayloadUsed = 0;
        _root = 0;
        _isPackedContiguous = false;
        _nodePayloads[0] = 0;
        _nodeCounts[0] = 0;
        _nodeBounds[0] = default;
        _freeNodes?.Clear();
        _freeLeafPayloads?.Clear();
        _freeBranchPayloads?.Clear();
    }

    /// <summary>Number of indexed items.</summary>
    public int Count { get; private set; }

    internal Box<TCoordinate> RootBounds => _nodeBounds[_root];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSlot(ref TCoordinate c0, nuint stride, nuint slot, in Box<TCoordinate> b)
    {
        Unsafe.Add(ref c0, slot) = b.MinX;
        Unsafe.Add(ref c0, stride + slot) = b.MaxX;
        Unsafe.Add(ref c0, (stride * 2) + slot) = b.MinY;
        Unsafe.Add(ref c0, (stride * 3) + slot) = b.MaxY;
        Unsafe.Add(ref c0, (stride * 4) + slot) = b.MinZ;
        Unsafe.Add(ref c0, (stride * 5) + slot) = b.MaxZ;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopySlot(ref TCoordinate c0, nuint stride, nuint dstSlot, nuint srcSlot)
    {
        Unsafe.Add(ref c0, dstSlot) = Unsafe.Add(ref c0, srcSlot);
        Unsafe.Add(ref c0, stride + dstSlot) = Unsafe.Add(ref c0, stride + srcSlot);
        Unsafe.Add(ref c0, (stride * 2) + dstSlot) = Unsafe.Add(ref c0, (stride * 2) + srcSlot);
        Unsafe.Add(ref c0, (stride * 3) + dstSlot) = Unsafe.Add(ref c0, (stride * 3) + srcSlot);
        Unsafe.Add(ref c0, (stride * 4) + dstSlot) = Unsafe.Add(ref c0, (stride * 4) + srcSlot);
        Unsafe.Add(ref c0, (stride * 5) + dstSlot) = Unsafe.Add(ref c0, (stride * 5) + srcSlot);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ClearSlotRef(ref TCoordinate c0, nuint stride, nuint slot)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TCoordinate>())
        {
            Unsafe.Add(ref c0, slot) = default;
            Unsafe.Add(ref c0, stride + slot) = default;
            Unsafe.Add(ref c0, (stride * 2) + slot) = default;
            Unsafe.Add(ref c0, (stride * 3) + slot) = default;
            Unsafe.Add(ref c0, (stride * 4) + slot) = default;
            Unsafe.Add(ref c0, (stride * 5) + slot) = default;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Box<TCoordinate> ReadSlot(ref TCoordinate c0, nuint stride, nuint slot) =>
        Box<TCoordinate>.CreateUnchecked(
            Unsafe.Add(ref c0, slot),
            Unsafe.Add(ref c0, (stride * 2) + slot),
            Unsafe.Add(ref c0, (stride * 4) + slot),
            Unsafe.Add(ref c0, stride + slot),
            Unsafe.Add(ref c0, (stride * 3) + slot),
            Unsafe.Add(ref c0, (stride * 5) + slot));

    private int AllocateNode(bool leaf)
    {
        int id;
        if (_freeNodes is { Count: > 0 })
        {
            id = _freeNodes.Pop();
        }
        else
        {
            id = _nodeCount++;
            if (id >= _nodePayloads.Length)
            {
                int newCap = Math.Max(4, _nodePayloads.Length * 2);
                Array.Resize(ref _nodePayloads, newCap);
                Array.Resize(ref _nodeCounts, newCap);
                Array.Resize(ref _nodeBounds, newCap);
                Array.Resize(ref _coords, newCap * _nodeCoordSpan);
            }
        }

        int payload;
        if (leaf)
        {
            if (_freeLeafPayloads is { Count: > 0 })
            {
                payload = _freeLeafPayloads.Pop();
            }
            else
            {
                payload = _leafPayloadUsed;
                _leafPayloadUsed += _capacity;
                if (_leafPayloadUsed > _values.Length)
                    Array.Resize(ref _values, Math.Max(_leafPayloadUsed, _values.Length * 2));
            }
        }
        else
        {
            int branchBase;
            if (_freeBranchPayloads is { Count: > 0 })
            {
                branchBase = _freeBranchPayloads.Pop();
            }
            else
            {
                branchBase = _branchPayloadUsed;
                _branchPayloadUsed += _capacity;
                if (_branchPayloadUsed > _children.Length)
                    Array.Resize(ref _children, Math.Max(_branchPayloadUsed, Math.Max(_capacity * 4, _children.Length * 2)));
            }
            payload = ~branchBase;
        }

        _nodePayloads[id] = payload;
        _nodeCounts[id] = 0;
        _nodeBounds[id] = default;
        return id;
    }

    private void FreeNode(int id)
    {
        int payload = _nodePayloads[id];
        int count = _nodeCounts[id];
        _nodeCounts[id] = 0;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TCoordinate>() && count > 0)
        {
            ref TCoordinate c0 = ref _coords[id * _nodeCoordSpan];
            nuint stride = (nuint)_stride;
            for (nuint i = 0; i < (nuint)count; i++)
                ClearSlotRef(ref c0, stride, i);
            _nodeBounds[id] = default;
        }
        if (payload >= 0)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() && count > 0)
                Array.Clear(_values, payload, count);
            (_freeLeafPayloads ??= new Stack<int>(8)).Push(payload);
        }
        else
        {
            (_freeBranchPayloads ??= new Stack<int>(8)).Push(~payload);
        }
        (_freeNodes ??= new Stack<int>(8)).Push(id);
    }

    /// <summary>Inserts an item. Duplicate items and boxes are permitted.</summary>
    public void Insert(Box<TCoordinate> bounds, T item)
    {
        InsertEntry(new Entry(bounds, -1, item));
        Count++;
    }

    private void InsertEntry(in Entry entry)
    {
        _isPackedContiguous = false;
        Insert(_root, in entry, out int sibling);
        if (sibling >= 0)
        {
            int oldRoot = _root;
            int newRoot = AllocateNode(leaf: false);
            AddEntry(newRoot, new Entry(_nodeBounds[oldRoot], oldRoot, default!));
            AddEntry(newRoot, new Entry(_nodeBounds[sibling], sibling, default!));
            _root = newRoot;
        }
    }

    /// <summary>Removes one entry matching both its bounds and value.</summary>
    /// <returns>Whether a matching entry was found.</returns>
    public bool Remove(Box<TCoordinate> bounds, T item)
    {
        if (Count == 0 || !_nodeBounds[_root].Contains(bounds)) return false;
        List<Entry> reinserts = _reinsertScratch ??= [];
        try
        {
            if (!RemoveNode(_root, in bounds, item, reinserts)) return false;
            _isPackedContiguous = false;
            Count--;
            while (_nodePayloads[_root] < 0 && _nodeCounts[_root] == 1)
            {
                int oldRoot = _root;
                int child = _children[~_nodePayloads[oldRoot]];
                FreeNode(oldRoot);
                _root = child;
            }
            if (_nodeCounts[_root] == 0)
            {
                int oldRoot = _root;
                if (_nodePayloads[oldRoot] < 0)
                {
                    FreeNode(oldRoot);
                    _root = AllocateNode(leaf: true);
                }
            }
            for (int i = 0; i < reinserts.Count; i++)
                InsertEntry(reinserts[i]);
            if (Count == 0) _reinsertScratch = null;
            return true;
        }
        finally { reinserts.Clear(); }
    }

    /// <summary>Moves one matching entry to new bounds.</summary>
    /// <returns>Whether a matching entry was found and moved.</returns>
    public bool Update(Box<TCoordinate> oldBounds, T item, Box<TCoordinate> newBounds)
    {
        if (Count == 0 || !_nodeBounds[_root].Contains(oldBounds)) return false;
        int status = TryUpdateInPlace(_root, in oldBounds, item, in newBounds);
        if (status > 0) return true;
        if (status < 0) return false;
        if (!Remove(oldBounds, item)) return false;
        Insert(newBounds, item);
        return true;
    }

    // Returns 1 if updated in place, 0 if found but outside leaf bounds (fallback to remove+insert), -1 if not found.
    private int TryUpdateInPlace(int nodeId, in Box<TCoordinate> oldBounds, T item, in Box<TCoordinate> newBounds)
    {
        int payload = _nodePayloads[nodeId];
        int count = _nodeCounts[nodeId];
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_coords), (nuint)(nodeId * _nodeCoordSpan));

        if (payload >= 0)
        {
            ref T vals = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
            if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int) && count > 0)
            {
                Box<int> ob = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in oldBounds));
                ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
                var vMinX = Vector256.Create(ob.MinX); var vMaxX = Vector256.Create(ob.MaxX);
                var vMinY = Vector256.Create(ob.MinY); var vMaxY = Vector256.Create(ob.MaxY);
                var vMinZ = Vector256.Create(ob.MinZ); var vMaxZ = Vector256.Create(ob.MaxZ);
                for (int off = 0; off < count; off += 8)
                {
                    nuint u = (nuint)off;
                    var eqX = Avx2.And(Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, u), vMinX),
                                       Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, stride + u), vMaxX));
                    var eqY = Avx2.And(Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 2) + u), vMinY),
                                       Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 3) + u), vMaxY));
                    var eqZ = Avx2.And(Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 4) + u), vMinZ),
                                       Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 5) + u), vMaxZ));
                    uint m = (uint)Avx.MoveMask(Avx2.And(Avx2.And(eqX, eqY), eqZ).AsSingle());
                    int rem = count - off;
                    if (rem < 8) m &= (1u << rem) - 1u;
                    while (m != 0)
                    {
                        int slot = off + BitOperations.TrailingZeroCount(m);
                        m &= m - 1;
                        if (!EqualityComparer<T>.Default.Equals(Unsafe.Add(ref vals, (nuint)slot), item)) continue;
                        if (oldBounds == newBounds) return 1;
                        Box<TCoordinate> nodeBounds = _nodeBounds[nodeId];
                        if (!nodeBounds.Contains(newBounds)) return 0;
                        WriteSlot(ref c0, stride, (nuint)slot, in newBounds);
                        if (TouchesBoundary(in oldBounds, in nodeBounds))
                            RecomputeBounds(nodeId);
                        return 1;
                    }
                }
                return -1;
            }

            for (nuint i = 0; i < (nuint)count; i++)
            {
                if (ReadSlot(ref c0, stride, i) != oldBounds ||
                    !EqualityComparer<T>.Default.Equals(Unsafe.Add(ref vals, i), item)) continue;
                if (oldBounds == newBounds) return 1;
                Box<TCoordinate> nodeBounds = _nodeBounds[nodeId];
                if (!nodeBounds.Contains(newBounds)) return 0;
                WriteSlot(ref c0, stride, i, in newBounds);
                if (TouchesBoundary(in oldBounds, in nodeBounds))
                    RecomputeBounds(nodeId);
                return 1;
            }
            return -1;
        }

        int childBase = ~payload;
        ref int children = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_children), (nuint)childBase);
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int) && count > 0)
        {
            Box<int> ob = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in oldBounds));
            ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
            var vMinX = Vector256.Create(ob.MinX); var vMaxX = Vector256.Create(ob.MaxX);
            var vMinY = Vector256.Create(ob.MinY); var vMaxY = Vector256.Create(ob.MaxY);
            var vMinZ = Vector256.Create(ob.MinZ); var vMaxZ = Vector256.Create(ob.MaxZ);
            for (int off = 0; off < count; off += 8)
            {
                nuint u = (nuint)off;
                // Contains <=> !(box.MinX > ob.MinX) && !(ob.MaxX > box.MaxX) && ...
                var failX = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, u), vMinX),
                                    Avx2.CompareGreaterThan(vMaxX, Vector256.LoadUnsafe(ref ic0, stride + u)));
                var failY = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, (stride * 2) + u), vMinY),
                                    Avx2.CompareGreaterThan(vMaxY, Vector256.LoadUnsafe(ref ic0, (stride * 3) + u)));
                var failZ = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, (stride * 4) + u), vMinZ),
                                    Avx2.CompareGreaterThan(vMaxZ, Vector256.LoadUnsafe(ref ic0, (stride * 5) + u)));
                uint m = (~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(failX, failY), failZ).AsSingle())) & 0xFFu;
                int rem = count - off;
                if (rem < 8) m &= (1u << rem) - 1u;
                while (m != 0)
                {
                    int slot = off + BitOperations.TrailingZeroCount(m);
                    m &= m - 1;
                    int childId = Unsafe.Add(ref children, (nuint)slot);
                    int status = TryUpdateInPlace(childId, in oldBounds, item, in newBounds);
                    if (status < 0) continue;
                    if (status > 0)
                    {
                        Box<TCoordinate> oldChildBounds = ReadSlot(ref c0, stride, (nuint)slot);
                        Box<TCoordinate> newChildBounds = _nodeBounds[childId];
                        if (oldChildBounds != newChildBounds)
                        {
                            WriteSlot(ref c0, stride, (nuint)slot, in newChildBounds);
                            if (TouchesBoundary(in oldChildBounds, in _nodeBounds[nodeId]))
                                RecomputeBounds(nodeId);
                        }
                    }
                    return status;
                }
            }
            return -1;
        }

        for (nuint i = 0; i < (nuint)count; i++)
        {
            Box<TCoordinate> childBox = ReadSlot(ref c0, stride, i);
            if (!childBox.Contains(oldBounds)) continue;
            int childId = Unsafe.Add(ref children, i);
            int status = TryUpdateInPlace(childId, in oldBounds, item, in newBounds);
            if (status < 0) continue;
            if (status > 0)
            {
                Box<TCoordinate> newChildBounds = _nodeBounds[childId];
                if (childBox != newChildBounds)
                {
                    WriteSlot(ref c0, stride, i, in newChildBounds);
                    if (TouchesBoundary(in childBox, in _nodeBounds[nodeId]))
                        RecomputeBounds(nodeId);
                }
            }
            return status;
        }
        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TouchesBoundary(in Box<TCoordinate> inner, in Box<TCoordinate> outer) =>
        inner.MinX == outer.MinX || inner.MinY == outer.MinY || inner.MinZ == outer.MinZ ||
        inner.MaxX == outer.MaxX || inner.MaxY == outer.MaxY || inner.MaxZ == outer.MaxZ;

    /// <summary>Builds a packed tree from a batch. The tree must be empty; later individual updates are allowed.</summary>
    /// <remarks>Uses three-axis Hilbert ordering and bottom-up packing. Input order is not modified.</remarks>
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

        SpatialEntry3D<TCoordinate, T>[]? sourceArray = items as SpatialEntry3D<TCoordinate, T>[];
        ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> source;
        if (sourceArray is not null)
        {
            source = sourceArray;
        }
        else if (items is List<SpatialEntry3D<TCoordinate, T>> list)
        {
            source = CollectionsMarshal.AsSpan(list);
        }
        else
        {
            sourceArray = new SpatialEntry3D<TCoordinate, T>[itemCount];
            for (int i = 0; i < sourceArray.Length; i++) sourceArray[i] = items[i];
            source = sourceArray;
        }

        BulkLoadPacked(source, sourceArray, workspace);
    }

    private void BulkLoadPacked(ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> source, SpatialEntry3D<TCoordinate, T>[]? sourceArray, BulkLoadWorkspace? workspace)
    {
        int itemCount = source.Length;
        workspace?.EnsureCapacity(itemCount);
        int[]? rentedOrder = null, rentedScatter = null;
        uint[]? rentedKeys = null;
        try
        {
            Span<int> levelNodeStarts = stackalloc int[32];
            Span<int> levelNodeCounts = stackalloc int[32];
            int levels = 0, totalNodes = 0, childCount = itemCount;
            while (true)
            {
                int nodes = (childCount - 1) / _capacity + 1;
                levelNodeStarts[levels] = totalNodes;
                levelNodeCounts[levels] = nodes;
                totalNodes = checked(totalNodes + nodes);
                levels++;
                if (nodes <= 1) break;
                childCount = nodes;
            }

            int leafNodes = levelNodeCounts[0];
            int branchNodes = totalNodes - leafNodes;

            _nodePayloads = GC.AllocateUninitializedArray<int>(totalNodes);
            _nodeCounts = GC.AllocateUninitializedArray<int>(totalNodes);
            _nodeBounds = RuntimeHelpers.IsReferenceOrContainsReferences<TCoordinate>()
                ? new Box<TCoordinate>[totalNodes]
                : GC.AllocateUninitializedArray<Box<TCoordinate>>(totalNodes);
            _coords = RuntimeHelpers.IsReferenceOrContainsReferences<TCoordinate>()
                ? new TCoordinate[checked(totalNodes * _nodeCoordSpan)]
                : GC.AllocateUninitializedArray<TCoordinate>(checked(totalNodes * _nodeCoordSpan));
            _values = RuntimeHelpers.IsReferenceOrContainsReferences<T>()
                ? new T[checked(leafNodes * _capacity)]
                : GC.AllocateUninitializedArray<T>(checked(leafNodes * _capacity));
            _children = branchNodes > 0
                ? GC.AllocateUninitializedArray<int>(checked(branchNodes * _capacity))
                : [];
            _nodeCount = totalNodes;
            _leafPayloadUsed = leafNodes * _capacity;
            _branchPayloadUsed = branchNodes * _capacity;
            _root = totalNodes - 1;
            _freeNodes?.Clear();
            _freeLeafPayloads?.Clear();
            _freeBranchPayloads?.Clear();

            int[] orderArray = workspace is null
                ? (rentedOrder = ArrayPool<int>.Shared.Rent(itemCount))
                : workspace.Order;
            uint[] keysArray = workspace is null
                ? (rentedKeys = ArrayPool<uint>.Shared.Rent(itemCount))
                : workspace.HilbertKeysArray;

            long lastL3Bytes = L3Topology.Current.LastDomain.CacheSizeBytes;
            bool allowMultiL3 = lastL3Bytes > 0 ? (long)itemCount * 80 > lastL3Bytes : itemCount >= 262_144;
            int buildWorkers = sourceArray is not null
                ? AdaptiveShardExecutor.ChooseWorkerCount(itemCount, minUnitsPerWorker: 4096, allowMultiL3: allowMultiL3, physicalCoresOnly: true, isBarrierHeavy: true)
                : 1;

            if (buildWorkers > 1 && itemCount >= 8192)
            {
                RunFusedParallelBuild(sourceArray!, keysArray, orderArray,
                    levelNodeStarts[..levels], levelNodeCounts[..levels], itemCount, buildWorkers);
            }
            else
            {
                Span<int> order = orderArray.AsSpan(0, itemCount);
                Span<uint> keys = keysArray.AsSpan(0, itemCount);
                Box<TCoordinate> extent = SpatialKeyEncoding.UnionAll3D(source);
                SpatialKeyEncoding.FillKeys3D(source, keys, in extent);
                if (itemCount < 2048)
                {
                    for (int i = 0; i < itemCount; i++) order[i] = i;
                    keys.Sort(order);
                }
                else
                {
                    Span<int> scatter = workspace is null
                        ? (rentedScatter = ArrayPool<int>.Shared.Rent(itemCount)).AsSpan(0, itemCount)
                        : workspace.HilbertScatter(itemCount);
                    HilbertOrder.SortIndices(keys, order, scatter);
                }

                PackLeafRange(source, order, itemCount, 0, leafNodes);
                int branchSlotCursor = 0;
                for (int level = 1; level < levels; level++)
                {
                    int upperCount = levelNodeCounts[level];
                    PackBranchRange(
                        levelNodeStarts[level - 1], levelNodeCounts[level - 1],
                        levelNodeStarts[level], branchSlotCursor, 0, upperCount);
                    branchSlotCursor += upperCount;
                }
            }

            _isPackedContiguous = true;
            Count = itemCount;
        }
        finally
        {
            if (rentedOrder is not null) ArrayPool<int>.Shared.Return(rentedOrder);
            if (rentedKeys is not null) ArrayPool<uint>.Shared.Return(rentedKeys);
            if (rentedScatter is not null) ArrayPool<int>.Shared.Return(rentedScatter);
        }
    }

    private sealed class FusedParallelBulkJob : AdaptiveShardExecutor.IWaveJob
    {
        public RTree3D<TCoordinate, T> Tree = null!;
        public SpatialEntry3D<TCoordinate, T>[] Source = null!;
        public uint[] Keys = null!;
        public int[] Order = null!;
        public ulong[] Packed = null!;
        public int[] WorkerHists = null!;
        public int[] BucketStarts = null!;
        public Box<TCoordinate>[] Partials = null!;
        public int[] LevelStarts = null!;
        public int[] LevelCounts = null!;
        public int Levels;
        public int Count;
        public int MaxBucketSize;
        public Box<TCoordinate> Extent;
        public bool DegenerateFallback;
        public int NextBucket;
        public readonly AdaptiveShardExecutor.WaveBarrier Barrier = new();

        public unsafe void Execute(int workerId, int workerCount)
        {
            int n = Count;
            int localSense = 0;
            int start = (int)((long)workerId * n / workerCount);
            int end = (int)((long)(workerId + 1) * n / workerCount);
            int len = end - start;

            Partials[workerId * 4] = SpatialKeyEncoding.UnionAll3D(Source.AsSpan(start, len));
            Barrier.SignalAndWait(workerCount, ref localSense);

            if (workerId == 0)
            {
                Box<TCoordinate> ext = Partials[0];
                for (int w = 1; w < workerCount; w++)
                    ext = Box<TCoordinate>.Union(ext, Partials[w * 4]);
                Extent = ext;
            }
            Barrier.SignalAndWait(workerCount, ref localSense);

            SpatialKeyEncoding.FillKeysAndTopByteHist3D(
                Source.AsSpan(start, len),
                Keys.AsSpan(start, len),
                WorkerHists.AsSpan(workerId << 8, 256),
                in Extent);
            Barrier.SignalAndWait(workerCount, ref localSense);

            if (workerId == 0)
            {
                int running = 0, maxBucket = 0;
                int[] wh = WorkerHists, bs = BucketStarts;
                for (int b = 0; b < 256; b++)
                {
                    bs[b] = running;
                    int bucketTotal = 0;
                    for (int w = 0; w < workerCount; w++)
                    {
                        int idx = (w << 8) + b;
                        int c = wh[idx];
                        wh[idx] = running + bucketTotal;
                        bucketTotal += c;
                    }
                    if (bucketTotal > maxBucket) maxBucket = bucketTotal;
                    running += bucketTotal;
                }
                bs[256] = running;
                MaxBucketSize = maxBucket;
                DegenerateFallback = maxBucket > (n >> 1) + (n >> 2);
                NextBucket = 0;
            }
            Barrier.SignalAndWait(workerCount, ref localSense);

            if (DegenerateFallback)
            {
                if (workerId == 0)
                    HilbertOrder.SortIndicesSequential(Keys.AsSpan(0, n), Order.AsSpan(0, n));
                Barrier.SignalAndWait(workerCount, ref localSense);
            }
            else
            {
                ref uint keysRef = ref MemoryMarshal.GetArrayDataReference(Keys);
                ref int offRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(WorkerHists), (nuint)(workerId << 8));
                ref ulong dstRef = ref MemoryMarshal.GetArrayDataReference(Packed);
                for (nuint i = (nuint)start; i < (nuint)end; i++)
                {
                    uint k = Unsafe.Add(ref keysRef, i);
                    nuint b = k >> 24;
                    ref int pos = ref Unsafe.Add(ref offRef, b);
                    Unsafe.Add(ref dstRef, (nuint)pos) = ((ulong)k << 32) | (uint)i;
                    pos++;
                }
                Barrier.SignalAndWait(workerCount, ref localSense);

                ref ulong packedRef = ref MemoryMarshal.GetArrayDataReference(Packed);
                ulong[] localScratch = ArrayPool<ulong>.Shared.Rent(Math.Max(64, MaxBucketSize));
                try
                {
                    ref ulong scratchRef = ref MemoryMarshal.GetArrayDataReference(localScratch);
                    int[] bs = BucketStarts;
                    Span<int> localHist = stackalloc int[768];
                    fixed (int* orderPtr = Order)
                    {
                        while (true)
                        {
                            int bStart = Interlocked.Add(ref NextBucket, 4) - 4;
                            if (bStart >= 256) break;
                            int bEnd = Math.Min(256, bStart + 4);
                            for (int b = bStart; b < bEnd; b++)
                            {
                                int lo = bs[b], hi = bs[b + 1], bLen = hi - lo;
                                if (bLen == 0) continue;
                                HilbertOrder.SortBucket24(
                                    ref Unsafe.Add(ref packedRef, (nuint)lo),
                                    ref scratchRef, orderPtr + lo, bLen, localHist);
                            }
                        }
                    }
                }
                finally { ArrayPool<ulong>.Shared.Return(localScratch); }
                Barrier.SignalAndWait(workerCount, ref localSense);
            }

            int leafNodes = LevelCounts[0];
            int leafStart = (int)((long)workerId * leafNodes / workerCount);
            int leafEnd = (int)((long)(workerId + 1) * leafNodes / workerCount);
            Tree.PackLeafRange(Source.AsSpan(0, n), Order.AsSpan(0, n), n, leafStart, leafEnd);
            Barrier.SignalAndWait(workerCount, ref localSense);

            int branchSlotCursor = 0;
            for (int level = 1; level < Levels; level++)
            {
                int upperNodes = LevelCounts[level];
                if (upperNodes >= 64)
                {
                    int uStart = (int)((long)workerId * upperNodes / workerCount);
                    int uEnd = (int)((long)(workerId + 1) * upperNodes / workerCount);
                    Tree.PackBranchRange(
                        LevelStarts[level - 1], LevelCounts[level - 1],
                        LevelStarts[level], branchSlotCursor, uStart, uEnd);
                    Barrier.SignalAndWait(workerCount, ref localSense);
                    branchSlotCursor += upperNodes;
                }
                else
                {
                    if (workerId == 0)
                    {
                        for (int rem = level; rem < Levels; rem++)
                        {
                            int remCount = LevelCounts[rem];
                            Tree.PackBranchRange(
                                LevelStarts[rem - 1], LevelCounts[rem - 1],
                                LevelStarts[rem], branchSlotCursor, 0, remCount);
                            branchSlotCursor += remCount;
                        }
                    }
                    break;
                }
            }
        }
    }

    private void RunFusedParallelBuild(
        SpatialEntry3D<TCoordinate, T>[] source, uint[] keys, int[] order,
        ReadOnlySpan<int> levelStartsSpan, ReadOnlySpan<int> levelCountsSpan, int itemCount, int workers)
    {
        ulong[] packed = ArrayPool<ulong>.Shared.Rent(itemCount);
        int[] workerHists = ArrayPool<int>.Shared.Rent(workers * 256);
        int[] bucketStarts = ArrayPool<int>.Shared.Rent(257);
        Box<TCoordinate>[] partials = ArrayPool<Box<TCoordinate>>.Shared.Rent(workers * 4);
        int[] lStarts = ArrayPool<int>.Shared.Rent(levelStartsSpan.Length);
        int[] lCounts = ArrayPool<int>.Shared.Rent(levelCountsSpan.Length);
        try
        {
            workerHists.AsSpan(0, workers * 256).Clear();
            levelStartsSpan.CopyTo(lStarts);
            levelCountsSpan.CopyTo(lCounts);
            var job = new FusedParallelBulkJob
            {
                Tree = this,
                Source = source,
                Keys = keys,
                Order = order,
                Packed = packed,
                WorkerHists = workerHists,
                BucketStarts = bucketStarts,
                Partials = partials,
                LevelStarts = lStarts,
                LevelCounts = lCounts,
                Levels = levelStartsSpan.Length,
                Count = itemCount
            };
            job.Barrier.Init(workers);
            AdaptiveShardExecutor.Run(workers, job, confineAllToLastL3: workers <= AdaptiveShardExecutor.LastL3LogicalCount);
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(packed);
            ArrayPool<int>.Shared.Return(workerHists);
            ArrayPool<int>.Shared.Return(bucketStarts);
            if (RuntimeHelpers.IsReferenceOrContainsReferences<TCoordinate>())
                Array.Clear(partials, 0, workers * 4);
            ArrayPool<Box<TCoordinate>>.Shared.Return(partials);
            ArrayPool<int>.Shared.Return(lStarts);
            ArrayPool<int>.Shared.Return(lCounts);
        }
    }

    private void PackLeafRange(ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> source, ReadOnlySpan<int> order, int itemCount, int nodeStart, int nodeEnd)
    {
        int capacity = _capacity;
        nuint stride = (nuint)_stride;
        nuint span = (nuint)_nodeCoordSpan;
        ref SpatialEntry3D<TCoordinate, T> srcRef = ref MemoryMarshal.GetReference(source);
        ref int orderRef = ref MemoryMarshal.GetReference(order);
        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref Box<TCoordinate> boundsRef = ref MemoryMarshal.GetArrayDataReference(_nodeBounds);
        ref TCoordinate coordsRef = ref MemoryMarshal.GetArrayDataReference(_coords);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);

        for (int node = nodeStart; node < nodeEnd; node++)
        {
            int itemStart = node * capacity;
            int nodeCount = Math.Min(capacity, itemCount - itemStart);
            ref TCoordinate c0 = ref Unsafe.Add(ref coordsRef, (nuint)node * span);
            ref readonly SpatialEntry3D<TCoordinate, T> first = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, (nuint)itemStart));
            Box<TCoordinate> bounds = first.Bounds;
            WriteSlot(ref c0, stride, 0, in bounds);
            Unsafe.Add(ref valsRef, (nuint)itemStart) = first.Item;

            for (int j = 1; j < nodeCount; j++)
            {
                ref readonly SpatialEntry3D<TCoordinate, T> e = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, (nuint)(itemStart + j)));
                Box<TCoordinate> b = e.Bounds;
                WriteSlot(ref c0, stride, (nuint)j, in b);
                Unsafe.Add(ref valsRef, (nuint)(itemStart + j)) = e.Item;
                bounds = Box<TCoordinate>.Union(bounds, b);
            }

            nuint nuNode = (nuint)node;
            Unsafe.Add(ref countsRef, nuNode) = nodeCount;
            Unsafe.Add(ref payloadsRef, nuNode) = itemStart;
            Unsafe.Add(ref boundsRef, nuNode) = bounds;
        }
    }

    private void PackBranchRange(
        int lowerNodeStart, int lowerNodeCount,
        int upperNodeStart, int branchSlotStart,
        int relStart, int relEnd)
    {
        int capacity = _capacity;
        nuint stride = (nuint)_stride;
        nuint span = (nuint)_nodeCoordSpan;
        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref Box<TCoordinate> boundsRef = ref MemoryMarshal.GetArrayDataReference(_nodeBounds);
        ref TCoordinate coordsRef = ref MemoryMarshal.GetArrayDataReference(_coords);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);

        for (int rel = relStart; rel < relEnd; rel++)
        {
            int nodeId = upperNodeStart + rel;
            int childRelStart = rel * capacity;
            int childCount = Math.Min(capacity, lowerNodeCount - childRelStart);
            int firstChildId = lowerNodeStart + childRelStart;
            int branchBase = (branchSlotStart + rel) * capacity;

            ref TCoordinate c0 = ref Unsafe.Add(ref coordsRef, (nuint)nodeId * span);
            Box<TCoordinate> bounds = Unsafe.Add(ref boundsRef, (nuint)firstChildId);
            WriteSlot(ref c0, stride, 0, in bounds);
            Unsafe.Add(ref childrenRef, (nuint)branchBase) = firstChildId;

            for (int j = 1; j < childCount; j++)
            {
                int cid = firstChildId + j;
                Box<TCoordinate> cb = Unsafe.Add(ref boundsRef, (nuint)cid);
                WriteSlot(ref c0, stride, (nuint)j, in cb);
                Unsafe.Add(ref childrenRef, (nuint)(branchBase + j)) = cid;
                bounds = Box<TCoordinate>.Union(bounds, cb);
            }

            nuint nuNode = (nuint)nodeId;
            Unsafe.Add(ref countsRef, nuNode) = childCount;
            Unsafe.Add(ref payloadsRef, nuNode) = ~branchBase;
            Unsafe.Add(ref boundsRef, nuNode) = bounds;
        }
    }

    /// <summary>Appends intersecting items to <paramref name="results"/> and returns the number appended.</summary>
    public int Search(Box<TCoordinate> bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return SearchCore(in bounds, results);
    }

    /// <summary>
    /// Unbounded, bounds-guarded, cycle-capped optimistic search appending directly into
    /// <paramref name="results"/> for seqlock readers.
    /// Caller MUST validate the seqlock sequence number and roll back <paramref name="results"/> on failure.
    /// </summary>
    [SkipLocalsInit]
    internal bool TrySearchOptimistic16(in Box<TCoordinate> bounds, List<T> results, out int foundCount)
    {
        if (_capacity > 16 || _stride != 16)
        {
            foundCount = 0;
            return false;
        }

        int root = Volatile.Read(ref _root);
        int[] payloads = Volatile.Read(ref _nodePayloads);
        int[] counts = Volatile.Read(ref _nodeCounts);
        Box<TCoordinate>[] nodeBounds = Volatile.Read(ref _nodeBounds);
        TCoordinate[] coords = Volatile.Read(ref _coords);
        T[] values = Volatile.Read(ref _values);
        int[] children = Volatile.Read(ref _children);

        if ((uint)root >= (uint)counts.Length || (uint)root >= (uint)nodeBounds.Length)
        {
            foundCount = 0;
            return false;
        }

        int rootCount = counts[root];
        if (rootCount == 0)
        {
            foundCount = 0;
            return true;
        }

        Box<TCoordinate> rb = nodeBounds[root];
        if (!rb.Intersects(bounds))
        {
            foundCount = 0;
            return true;
        }
        if (bounds.Contains(rb))
        {
            foundCount = 0;
            return false;
        }

        nuint payloadLen = (nuint)payloads.Length;
        nuint countLen = (nuint)counts.Length;
        nuint coordNodes = (nuint)coords.Length / 96u; // stride=16 => 96 coords/node
        nuint valuesLen = (nuint)values.Length;
        nuint childrenLen = (nuint)children.Length;
        int capacity = _capacity;
        const int maxSteps = 48;

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(payloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(counts);
        ref TCoordinate coordsRef = ref MemoryMarshal.GetArrayDataReference(coords);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(children);

        Unsafe.SkipInit(out SearchStack16 stackBuf);
        ref ulong stackRef = ref Unsafe.As<SearchStack16, ulong>(ref stackBuf);
        nuint sp = 0;
        nuint nodeId = (nuint)(uint)root;
        int found = 0;
        int steps = 0;

        while (true)
        {
            if (++steps > maxSteps || nodeId >= payloadLen || nodeId >= countLen || nodeId >= coordNodes)
            {
                foundCount = 0;
                return false;
            }

            int count = Unsafe.Add(ref countsRef, nodeId);
            if ((uint)count > (uint)capacity)
            {
                foundCount = 0;
                return false;
            }

            uint hit = count == 0
                ? 0u
                : TestNodeIntersects16(ref Unsafe.Add(ref coordsRef, nodeId * 96), count, in bounds);

            if (hit != 0)
            {
                int payload = Unsafe.Add(ref payloadsRef, nodeId);
                if (payload >= 0)
                {
                    nuint valBase = (nuint)(uint)payload;
                    if (valBase + (nuint)count > valuesLen)
                    {
                        foundCount = 0;
                        return false;
                    }
                    found += LeafAppend.AppendMasked16(results, ref Unsafe.Add(ref valsRef, valBase), hit, hasFull16Src: valBase + 16 <= valuesLen);
                }
                else
                {
                    if (sp >= 32)
                    {
                        foundCount = 0;
                        return false;
                    }
                    Unsafe.Add(ref stackRef, sp++) = ((ulong)hit << 32) | (uint)nodeId;
                }
            }

            if (sp == 0)
            {
                foundCount = found;
                return true;
            }

            ref ulong top = ref Unsafe.Add(ref stackRef, sp - 1);
            ulong packed = top;
            uint pMask = (uint)(packed >> 32);
            nuint pNode = (uint)packed;

            if (pNode >= payloadLen)
            {
                foundCount = 0;
                return false;
            }
            int pPayload = Unsafe.Add(ref payloadsRef, pNode);
            if (pPayload >= 0)
            {
                foundCount = 0;
                return false;
            }
            nuint childBase = (nuint)(uint)(~pPayload);
            nuint nextBit = (nuint)BitOperations.TrailingZeroCount(pMask);
            if (childBase + nextBit >= childrenLen)
            {
                foundCount = 0;
                return false;
            }
            pMask &= pMask - 1;
            nodeId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + nextBit);

            if (pMask != 0) top = ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16(ref TCoordinate c0, int count, in Box<TCoordinate> bounds)
    {
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int))
            return TestNodeIntersects16Int(ref Unsafe.As<TCoordinate, int>(ref c0), count, in Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in bounds)));
        if (Avx.IsSupported && typeof(TCoordinate) == typeof(float))
            return TestNodeIntersects16Float(ref Unsafe.As<TCoordinate, float>(ref c0), count, in Unsafe.As<Box<TCoordinate>, Box<float>>(ref Unsafe.AsRef(in bounds)));
        if (Avx.IsSupported && typeof(TCoordinate) == typeof(double))
            return TestNodeIntersects16Double(ref Unsafe.As<TCoordinate, double>(ref c0), count, in Unsafe.As<Box<TCoordinate>, Box<double>>(ref Unsafe.AsRef(in bounds)));
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(long))
            return TestNodeIntersects16Long(ref Unsafe.As<TCoordinate, long>(ref c0), count, in Unsafe.As<Box<TCoordinate>, Box<long>>(ref Unsafe.AsRef(in bounds)));
        uint sm = 0;
        for (nuint i = 0; i < (nuint)count; i++)
            if (ReadSlot(ref c0, 16, i).Intersects(in bounds)) sm |= 1u << (int)i;
        return sm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16Int(ref int c0, int count, in Box<int> q)
    {
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var vqMinZ = Vector256.Create(q.MinZ); var vqMaxZ = Vector256.Create(q.MaxZ);
        var fail0 = Avx2.Or(Avx2.Or(
            Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 0), vqMaxX), Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 16))),
            Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 32), vqMaxY), Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 48)))),
            Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 64), vqMaxZ), Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 80))));
        uint hit = (~(uint)Avx.MoveMask(fail0.AsSingle())) & 0xFFu;
        if (count > 8)
        {
            var fail1 = Avx2.Or(Avx2.Or(
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 8), vqMaxX), Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 24))),
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 40), vqMaxY), Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 56)))),
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 72), vqMaxZ), Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 88))));
            hit |= ((~(uint)Avx.MoveMask(fail1.AsSingle())) & 0xFFu) << 8;
        }
        return hit & ((1u << count) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16Float(ref float c0, int count, in Box<float> q)
    {
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var vqMinZ = Vector256.Create(q.MinZ); var vqMaxZ = Vector256.Create(q.MaxZ);
        var hit0 = Avx.And(Avx.And(
            Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 0)), Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 16))),
            Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 32)), Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 48)))),
            Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 64)), Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 80))));
        uint hit = (uint)Avx.MoveMask(hit0);
        if (count > 8)
        {
            var hit1 = Avx.And(Avx.And(
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 8)), Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 24))),
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 40)), Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 56)))),
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 72)), Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 88))));
            hit |= (uint)Avx.MoveMask(hit1) << 8;
        }
        return hit & ((1u << count) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16Double(ref double c0, int count, in Box<double> q)
    {
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var vqMinZ = Vector256.Create(q.MinZ); var vqMaxZ = Vector256.Create(q.MaxZ);
        uint hit = 0;
        for (nuint off = 0; off < (nuint)count; off += 4)
        {
            var h = Avx.And(Avx.And(
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, off)), Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 16 + off))),
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 32 + off)), Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 48 + off)))),
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 64 + off)), Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 80 + off))));
            hit |= (uint)Avx.MoveMask(h) << (int)off;
        }
        return hit & ((1u << count) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16Long(ref long c0, int count, in Box<long> q)
    {
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var vqMinZ = Vector256.Create(q.MinZ); var vqMaxZ = Vector256.Create(q.MaxZ);
        uint hit = 0;
        for (nuint off = 0; off < (nuint)count; off += 4)
        {
            var fail = Avx2.Or(Avx2.Or(
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, off), vqMaxX), Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 16 + off))),
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 32 + off), vqMaxY), Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 48 + off)))),
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 64 + off), vqMaxZ), Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 80 + off))));
            hit |= ((~(uint)Avx.MoveMask(fail.AsDouble())) & 0xFu) << (int)off;
        }
        return hit & ((1u << count) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SearchCore(in Box<TCoordinate> bounds, List<T> results)
    {
        int root = _root;
        if (_nodeCounts[root] == 0)
            return 0;
        Box<TCoordinate> rootBounds = _nodeBounds[root];
        if (!rootBounds.Intersects(bounds))
            return 0;
        if (bounds.Contains(rootBounds))
            return CollectValues(root, results);
        if (_capacity <= 16)
        {
            if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int) && _stride == 16)
                return SearchIterative16Int(root, in bounds, results);
            if (Avx.IsSupported && typeof(TCoordinate) == typeof(float) && _stride == 16)
                return SearchIterative16Float(root, in bounds, results);
            if (Avx.IsSupported && typeof(TCoordinate) == typeof(double) && _stride == 16)
                return SearchIterative16Double(root, in bounds, results);
            if (Avx2.IsSupported && typeof(TCoordinate) == typeof(long) && _stride == 16)
                return SearchIterative16Long(root, in bounds, results);
        }
        return SearchIterativeGeneric(root, in bounds, results);
    }

    // 8-wide AVX2 iterative 3D int kernel (stride=16: 2 vectors per plane = 12 vpcmpgtd for all 16 3D boxes).
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterative16Int(int root, in Box<TCoordinate> bounds, List<T> results)
    {
        Box<int> q = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in bounds));
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var vqMinZ = Vector256.Create(q.MinZ); var vqMaxZ = Vector256.Create(q.MaxZ);
        bool canContain = q.MaxX > q.MinX && q.MaxY > q.MinY && q.MaxZ > q.MinZ;

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref int coordsRef = ref Unsafe.As<TCoordinate, int>(ref MemoryMarshal.GetArrayDataReference(_coords));
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);

        Unsafe.SkipInit(out SearchStack16 stackBuf);
        ref ulong stackRef = ref Unsafe.As<SearchStack16, ulong>(ref stackBuf);
        nuint sp = 0;
        nuint nodeId = (nuint)(uint)root;
        int found = 0;

        while (true)
        {
            int count = Unsafe.Add(ref countsRef, nodeId);
            ref int c0 = ref Unsafe.Add(ref coordsRef, nodeId * 96);

            // Lanes 0..7
            var sepX0 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 0), vqMaxX),
                                Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 16)));
            var sepY0 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 32), vqMaxY),
                                Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 48)));
            var sepZ0 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 64), vqMaxZ),
                                Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 80)));
            uint hit = (~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(sepX0, sepY0), sepZ0).AsSingle())) & 0xFFu;

            if (count > 8)
            {
                var sepX1 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 8), vqMaxX),
                                    Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 24)));
                var sepY1 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 40), vqMaxY),
                                    Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 56)));
                var sepZ1 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 72), vqMaxZ),
                                    Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 88)));
                uint hit1 = (~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(sepX1, sepY1), sepZ1).AsSingle())) & 0xFFu;
                hit |= hit1 << 8;
            }
            hit &= (1u << count) - 1u;

            if (hit != 0)
            {
                int payload = Unsafe.Add(ref payloadsRef, nodeId);
                if (payload >= 0)
                {
                    nuint valBase = (nuint)(uint)payload;
                    found += LeafAppend.AppendMasked16(results, ref Unsafe.Add(ref valsRef, valBase), hit, hasFull16Src: true);
                }
                else
                {
                    if (canContain)
                    {
                        var ncX0 = Avx2.Or(Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 0)),
                                           Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 16), vqMaxX));
                        var ncY0 = Avx2.Or(Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 32)),
                                           Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 48), vqMaxY));
                        var ncZ0 = Avx2.Or(Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 64)),
                                           Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 80), vqMaxZ));
                        uint contained = (~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(ncX0, ncY0), ncZ0).AsSingle())) & 0xFFu;
                        if (count > 8)
                        {
                            var ncX1 = Avx2.Or(Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 8)),
                                               Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 24), vqMaxX));
                            var ncY1 = Avx2.Or(Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 40)),
                                               Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 56), vqMaxY));
                            var ncZ1 = Avx2.Or(Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 72)),
                                               Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 88), vqMaxZ));
                            contained |= ((~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(ncX1, ncY1), ncZ1).AsSingle())) & 0xFFu) << 8;
                        }
                        contained &= hit;
                        if (contained != 0)
                        {
                            found += CollectMaskedChildren(~payload, contained, results);
                            hit &= ~contained;
                        }
                    }

                    if (hit != 0)
                    {
                        if (sp < 32)
                            Unsafe.Add(ref stackRef, sp++) = ((ulong)hit << 32) | (uint)nodeId;
                        else
                        {
                            nuint cb = (nuint)(uint)(~payload);
                            do
                            {
                                nuint bit = (nuint)BitOperations.TrailingZeroCount(hit);
                                hit &= hit - 1;
                                found += SearchDeepFallback(Unsafe.Add(ref childrenRef, cb + bit), in bounds, results);
                            } while (hit != 0);
                        }
                    }
                }
            }

            if (sp == 0)
                return found;

            ref ulong top = ref Unsafe.Add(ref stackRef, sp - 1);
            ulong packed = top;
            uint pMask = (uint)(packed >> 32);
            nuint pNode = (uint)packed;

            nuint nextBit = (nuint)BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            nuint childBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));
            nodeId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + nextBit);

            if (pMask != 0) top = ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
        }
    }

    // 8-wide AVX iterative 3D float kernel (stride=16).
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterative16Float(int root, in Box<TCoordinate> bounds, List<T> results)
    {
        Box<float> q = Unsafe.As<Box<TCoordinate>, Box<float>>(ref Unsafe.AsRef(in bounds));
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var vqMinZ = Vector256.Create(q.MinZ); var vqMaxZ = Vector256.Create(q.MaxZ);
        bool canContain = q.MaxX > q.MinX && q.MaxY > q.MinY && q.MaxZ > q.MinZ;

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref float coordsRef = ref Unsafe.As<TCoordinate, float>(ref MemoryMarshal.GetArrayDataReference(_coords));
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);

        Unsafe.SkipInit(out SearchStack16 stackBuf);
        ref ulong stackRef = ref Unsafe.As<SearchStack16, ulong>(ref stackBuf);
        nuint sp = 0;
        nuint nodeId = (nuint)(uint)root;
        int found = 0;

        while (true)
        {
            int count = Unsafe.Add(ref countsRef, nodeId);
            ref float c0 = ref Unsafe.Add(ref coordsRef, nodeId * 96);

            var hitX0 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 0)),
                                Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 16)));
            var hitY0 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 32)),
                                Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 48)));
            var hitZ0 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 64)),
                                Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 80)));
            uint hit = (uint)Avx.MoveMask(Avx.And(Avx.And(hitX0, hitY0), hitZ0));

            if (count > 8)
            {
                var hitX1 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 8)),
                                    Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 24)));
                var hitY1 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 40)),
                                    Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 56)));
                var hitZ1 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 72)),
                                    Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 88)));
                hit |= (uint)Avx.MoveMask(Avx.And(Avx.And(hitX1, hitY1), hitZ1)) << 8;
            }
            hit &= (1u << count) - 1u;

            if (hit != 0)
            {
                int payload = Unsafe.Add(ref payloadsRef, nodeId);
                if (payload >= 0)
                {
                    nuint valBase = (nuint)(uint)payload;
                    found += LeafAppend.AppendMasked16(results, ref Unsafe.Add(ref valsRef, valBase), hit, hasFull16Src: true);
                }
                else
                {
                    if (canContain)
                    {
                        var cX0 = Avx.And(Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 0)),
                                          Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 16)));
                        var cY0 = Avx.And(Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 32)),
                                          Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 48)));
                        var cZ0 = Avx.And(Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 64)),
                                          Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 80)));
                        uint contained = (uint)Avx.MoveMask(Avx.And(Avx.And(cX0, cY0), cZ0));
                        if (count > 8)
                        {
                            var cX1 = Avx.And(Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 8)),
                                              Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 24)));
                            var cY1 = Avx.And(Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 40)),
                                              Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 56)));
                            var cZ1 = Avx.And(Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 72)),
                                              Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 88)));
                            contained |= (uint)Avx.MoveMask(Avx.And(Avx.And(cX1, cY1), cZ1)) << 8;
                        }
                        contained &= hit;
                        if (contained != 0)
                        {
                            found += CollectMaskedChildren(~payload, contained, results);
                            hit &= ~contained;
                        }
                    }

                    if (hit != 0)
                    {
                        if (sp < 32)
                            Unsafe.Add(ref stackRef, sp++) = ((ulong)hit << 32) | (uint)nodeId;
                        else
                        {
                            nuint cb = (nuint)(uint)(~payload);
                            do
                            {
                                nuint bit = (nuint)BitOperations.TrailingZeroCount(hit);
                                hit &= hit - 1;
                                found += SearchDeepFallback(Unsafe.Add(ref childrenRef, cb + bit), in bounds, results);
                            } while (hit != 0);
                        }
                    }
                }
            }

            if (sp == 0)
                return found;

            ref ulong top = ref Unsafe.Add(ref stackRef, sp - 1);
            ulong packed = top;
            uint pMask = (uint)(packed >> 32);
            nuint pNode = (uint)packed;

            nuint nextBit = (nuint)BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            nuint childBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));
            nodeId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + nextBit);

            if (pMask != 0) top = ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
        }
    }

    // 4-wide AVX iterative 3D double kernel (stride=16).
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterative16Double(int root, in Box<TCoordinate> bounds, List<T> results)
    {
        Box<double> q = Unsafe.As<Box<TCoordinate>, Box<double>>(ref Unsafe.AsRef(in bounds));
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var vqMinZ = Vector256.Create(q.MinZ); var vqMaxZ = Vector256.Create(q.MaxZ);
        bool canContain = q.MaxX > q.MinX && q.MaxY > q.MinY && q.MaxZ > q.MinZ;

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref double coordsRef = ref Unsafe.As<TCoordinate, double>(ref MemoryMarshal.GetArrayDataReference(_coords));
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);

        Unsafe.SkipInit(out SearchStack16 stackBuf);
        ref ulong stackRef = ref Unsafe.As<SearchStack16, ulong>(ref stackBuf);
        nuint sp = 0;
        nuint nodeId = (nuint)(uint)root;
        int found = 0;

        while (true)
        {
            int count = Unsafe.Add(ref countsRef, nodeId);
            ref double c0 = ref Unsafe.Add(ref coordsRef, nodeId * 96);
            uint hit = 0;
            for (nuint off = 0; off < (nuint)count; off += 4)
            {
                var hitX = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, off)),
                                   Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 16 + off)));
                var hitY = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 32 + off)),
                                   Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 48 + off)));
                var hitZ = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 64 + off)),
                                   Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 80 + off)));
                hit |= (uint)Avx.MoveMask(Avx.And(Avx.And(hitX, hitY), hitZ)) << (int)off;
            }
            hit &= (1u << count) - 1u;

            if (hit != 0)
            {
                int payload = Unsafe.Add(ref payloadsRef, nodeId);
                if (payload >= 0)
                {
                    nuint valBase = (nuint)(uint)payload;
                    found += LeafAppend.AppendMasked16(results, ref Unsafe.Add(ref valsRef, valBase), hit, hasFull16Src: true);
                }
                else
                {
                    if (canContain)
                    {
                        uint contained = 0;
                        for (nuint off = 0; off < (nuint)count; off += 4)
                        {
                            var cX = Avx.And(Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, off)),
                                             Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 16 + off)));
                            var cY = Avx.And(Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 32 + off)),
                                             Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 48 + off)));
                            var cZ = Avx.And(Avx.CompareLessThanOrEqual(vqMinZ, Vector256.LoadUnsafe(ref c0, 64 + off)),
                                             Avx.CompareGreaterThanOrEqual(vqMaxZ, Vector256.LoadUnsafe(ref c0, 80 + off)));
                            contained |= (uint)Avx.MoveMask(Avx.And(Avx.And(cX, cY), cZ)) << (int)off;
                        }
                        contained &= hit;
                        if (contained != 0)
                        {
                            found += CollectMaskedChildren(~payload, contained, results);
                            hit &= ~contained;
                        }
                    }

                    if (hit != 0)
                    {
                        if (sp < 32)
                            Unsafe.Add(ref stackRef, sp++) = ((ulong)hit << 32) | (uint)nodeId;
                        else
                        {
                            nuint cb = (nuint)(uint)(~payload);
                            do
                            {
                                nuint bit = (nuint)BitOperations.TrailingZeroCount(hit);
                                hit &= hit - 1;
                                found += SearchDeepFallback(Unsafe.Add(ref childrenRef, cb + bit), in bounds, results);
                            } while (hit != 0);
                        }
                    }
                }
            }

            if (sp == 0)
                return found;

            ref ulong top = ref Unsafe.Add(ref stackRef, sp - 1);
            ulong packed = top;
            uint pMask = (uint)(packed >> 32);
            nuint pNode = (uint)packed;

            nuint nextBit = (nuint)BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            nuint childBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));
            nodeId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + nextBit);

            if (pMask != 0) top = ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
        }
    }

    // 4-wide AVX2 iterative 3D long kernel (stride=16, 100% exact across [long.MinValue, long.MaxValue]).
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterative16Long(int root, in Box<TCoordinate> bounds, List<T> results)
    {
        Box<long> q = Unsafe.As<Box<TCoordinate>, Box<long>>(ref Unsafe.AsRef(in bounds));
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var vqMinZ = Vector256.Create(q.MinZ); var vqMaxZ = Vector256.Create(q.MaxZ);
        bool canContain = q.MaxX > q.MinX && q.MaxY > q.MinY && q.MaxZ > q.MinZ;

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref long coordsRef = ref Unsafe.As<TCoordinate, long>(ref MemoryMarshal.GetArrayDataReference(_coords));
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);

        Unsafe.SkipInit(out SearchStack16 stackBuf);
        ref ulong stackRef = ref Unsafe.As<SearchStack16, ulong>(ref stackBuf);
        nuint sp = 0;
        nuint nodeId = (nuint)(uint)root;
        int found = 0;

        while (true)
        {
            int count = Unsafe.Add(ref countsRef, nodeId);
            ref long c0 = ref Unsafe.Add(ref coordsRef, nodeId * 96);
            uint hit = 0;
            for (nuint off = 0; off < (nuint)count; off += 4)
            {
                var sepX = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, off), vqMaxX),
                                   Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 16 + off)));
                var sepY = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 32 + off), vqMaxY),
                                   Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 48 + off)));
                var sepZ = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 64 + off), vqMaxZ),
                                   Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 80 + off)));
                uint laneHit = (~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(sepX, sepY), sepZ).AsDouble())) & 0xFu;
                hit |= laneHit << (int)off;
            }
            hit &= (1u << count) - 1u;

            if (hit != 0)
            {
                int payload = Unsafe.Add(ref payloadsRef, nodeId);
                if (payload >= 0)
                {
                    nuint valBase = (nuint)(uint)payload;
                    found += LeafAppend.AppendMasked16(results, ref Unsafe.Add(ref valsRef, valBase), hit, hasFull16Src: true);
                }
                else
                {
                    if (canContain)
                    {
                        uint contained = 0;
                        for (nuint off = 0; off < (nuint)count; off += 4)
                        {
                            var ncX = Avx2.Or(Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, off)),
                                              Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 16 + off), vqMaxX));
                            var ncY = Avx2.Or(Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 32 + off)),
                                              Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 48 + off), vqMaxY));
                            var ncZ = Avx2.Or(Avx2.CompareGreaterThan(vqMinZ, Vector256.LoadUnsafe(ref c0, 64 + off)),
                                              Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 80 + off), vqMaxZ));
                            uint laneCont = (~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(ncX, ncY), ncZ).AsDouble())) & 0xFu;
                            contained |= laneCont << (int)off;
                        }
                        contained &= hit;
                        if (contained != 0)
                        {
                            found += CollectMaskedChildren(~payload, contained, results);
                            hit &= ~contained;
                        }
                    }

                    if (hit != 0)
                    {
                        if (sp < 32)
                            Unsafe.Add(ref stackRef, sp++) = ((ulong)hit << 32) | (uint)nodeId;
                        else
                        {
                            nuint cb = (nuint)(uint)(~payload);
                            do
                            {
                                nuint bit = (nuint)BitOperations.TrailingZeroCount(hit);
                                hit &= hit - 1;
                                found += SearchDeepFallback(Unsafe.Add(ref childrenRef, cb + bit), in bounds, results);
                            } while (hit != 0);
                        }
                    }
                }
            }

            if (sp == 0)
                return found;

            ref ulong top = ref Unsafe.Add(ref stackRef, sp - 1);
            ulong packed = top;
            uint pMask = (uint)(packed >> 32);
            nuint pNode = (uint)packed;

            nuint nextBit = (nuint)BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            nuint childBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));
            nodeId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + nextBit);

            if (pMask != 0) top = ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
        }
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterativeGeneric(int root, in Box<TCoordinate> bounds, List<T> results)
    {
        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref TCoordinate coordsRef = ref MemoryMarshal.GetArrayDataReference(_coords);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
        nuint stride = (nuint)_stride;
        nuint span = (nuint)_nodeCoordSpan;

        Unsafe.SkipInit(out GenericSearchStack stackBuf);
        ref GenericStackFrame stackRef = ref Unsafe.As<GenericSearchStack, GenericStackFrame>(ref stackBuf);
        nuint sp = 0;
        nuint nodeId = (nuint)(uint)root;
        int found = 0;

        while (true)
        {
            int count = Unsafe.Add(ref countsRef, nodeId);
            ref TCoordinate c0 = ref Unsafe.Add(ref coordsRef, nodeId * span);
            TestGeneric3D(ref c0, stride, count, in bounds, out ulong maskLo, out ulong maskHi);

            if ((maskLo | maskHi) != 0)
            {
                int payload = Unsafe.Add(ref payloadsRef, nodeId);
                if (payload >= 0)
                {
                    nuint valBase = (nuint)(uint)payload;
                    while (maskLo != 0)
                    {
                        nuint bit = (nuint)BitOperations.TrailingZeroCount(maskLo);
                        maskLo &= maskLo - 1;
                        results.Add(Unsafe.Add(ref valsRef, valBase + bit));
                        found++;
                    }
                    while (maskHi != 0)
                    {
                        nuint bit = (nuint)(64 + BitOperations.TrailingZeroCount(maskHi));
                        maskHi &= maskHi - 1;
                        results.Add(Unsafe.Add(ref valsRef, valBase + bit));
                        found++;
                    }
                }
                else if (sp < 32)
                {
                    Unsafe.Add(ref stackRef, sp++) = new GenericStackFrame { NodeId = (int)nodeId, MaskLo = maskLo, MaskHi = maskHi };
                }
                else
                {
                    found += SearchDeepFallback((int)nodeId, in bounds, results);
                }
            }

            while (sp > 0)
            {
                ref GenericStackFrame frame = ref Unsafe.Add(ref stackRef, sp - 1);
                nuint pNode = (nuint)(uint)frame.NodeId;
                ref TCoordinate pc0 = ref Unsafe.Add(ref coordsRef, pNode * span);
                nuint childBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));

                while (frame.MaskLo != 0)
                {
                    nuint bit = (nuint)BitOperations.TrailingZeroCount(frame.MaskLo);
                    frame.MaskLo &= frame.MaskLo - 1;
                    nuint childId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + bit);
                    if (bounds.Contains(ReadSlot(ref pc0, stride, bit)))
                        found += CollectValues((int)childId, results);
                    else
                    {
                        if ((frame.MaskLo | frame.MaskHi) == 0) sp--;
                        nodeId = childId;
                        goto VisitNode;
                    }
                }
                while (frame.MaskHi != 0)
                {
                    nuint bit = (nuint)(64 + BitOperations.TrailingZeroCount(frame.MaskHi));
                    frame.MaskHi &= frame.MaskHi - 1;
                    nuint childId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + bit);
                    if (bounds.Contains(ReadSlot(ref pc0, stride, bit)))
                        found += CollectValues((int)childId, results);
                    else
                    {
                        if (frame.MaskHi == 0) sp--;
                        nodeId = childId;
                        goto VisitNode;
                    }
                }
                sp--;
            }

            return found;
        VisitNode:;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TestGeneric3D(ref TCoordinate c0, nuint stride, int count, in Box<TCoordinate> q, out ulong maskLo, out ulong maskHi)
    {
        ulong lo = 0, hi = 0;
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int))
        {
            Box<int> qi = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in q));
            ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
            var vMinX = Vector256.Create(qi.MinX); var vMaxX = Vector256.Create(qi.MaxX);
            var vMinY = Vector256.Create(qi.MinY); var vMaxY = Vector256.Create(qi.MaxY);
            var vMinZ = Vector256.Create(qi.MinZ); var vMaxZ = Vector256.Create(qi.MaxZ);
            for (int off = 0; off < count; off += 8)
            {
                nuint u = (nuint)off;
                var sepX = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, u), vMaxX),
                                   Avx2.CompareGreaterThan(vMinX, Vector256.LoadUnsafe(ref ic0, stride + u)));
                var sepY = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, (stride * 2) + u), vMaxY),
                                   Avx2.CompareGreaterThan(vMinY, Vector256.LoadUnsafe(ref ic0, (stride * 3) + u)));
                var sepZ = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, (stride * 4) + u), vMaxZ),
                                   Avx2.CompareGreaterThan(vMinZ, Vector256.LoadUnsafe(ref ic0, (stride * 5) + u)));
                ulong h = (~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(sepX, sepY), sepZ).AsSingle())) & 0xFFu;
                if (off < 64) lo |= h << off;
                else hi |= h << (off - 64);
            }
            lo &= count >= 64 ? ulong.MaxValue : (1UL << count) - 1UL;
            hi &= count <= 64 ? 0UL : (count >= 128 ? ulong.MaxValue : (1UL << (count - 64)) - 1UL);
            maskLo = lo; maskHi = hi;
            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (ReadSlot(ref c0, stride, (nuint)i).Intersects(in q))
            {
                if (i < 64) lo |= 1UL << i;
                else hi |= 1UL << (i - 64);
            }
        }
        maskLo = lo;
        maskHi = hi;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchDeepFallback(int nodeId, in Box<TCoordinate> bounds, List<T> results)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref _coords[nodeId * _nodeCoordSpan];
        int found = 0;
        if (payload >= 0)
        {
            for (int i = 0; i < count; i++)
            {
                if (ReadSlot(ref c0, stride, (nuint)i).Intersects(bounds))
                {
                    results.Add(_values[payload + i]);
                    found++;
                }
            }
        }
        else
        {
            int childBase = ~payload;
            for (int i = 0; i < count; i++)
            {
                Box<TCoordinate> b = ReadSlot(ref c0, stride, (nuint)i);
                if (b.Intersects(bounds))
                {
                    int cid = _children[childBase + i];
                    found += bounds.Contains(b) ? CollectValues(cid, results) : SearchDeepFallback(cid, in bounds, results);
                }
            }
        }
        return found;
    }

    private readonly struct RTree3DBatchRunner(RTree3D<TCoordinate, T> tree) : SearchBatchExecutor.ISearchRunner<Box<TCoordinate>, T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int SearchOne(in Box<TCoordinate> bounds, List<T> results) => tree.SearchCore(in bounds, results);
    }

    /// <summary>Appends matches for each query to its result list and writes the appended counts.</summary>
    /// <returns>The total number of matches appended across all queries.</returns>
    public long SearchBatch(ReadOnlySpan<Box<TCoordinate>> queries, ReadOnlySpan<List<T>> results, Span<int> counts) =>
        SearchBatchExecutor.Execute(new RTree3DBatchRunner(this), queries, results, counts);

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
        _nodePayloads = new int[4];
        _nodeCounts = new int[4];
        _nodeBounds = new Box<TCoordinate>[4];
        _coords = new TCoordinate[4 * _nodeCoordSpan];
        _values = new T[4 * _capacity];
        _children = [];
        InitEmptyRoot();
        Count = 0;
        _reinsertScratch = null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int CollectMaskedChildren(int childBase, uint mask, List<T> results)
    {
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
        if (_isPackedContiguous)
        {
            ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
            ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
            int found = 0;
            while (mask != 0)
            {
                int runStartBit = BitOperations.TrailingZeroCount(mask);
                uint shifted = mask >> runStartBit;
                int runLen = BitOperations.TrailingZeroCount(~shifted);
                mask ^= ((1u << runLen) - 1u) << runStartBit;

                int left = Unsafe.Add(ref childrenRef, (nuint)(childBase + runStartBit));
                int lp;
                while ((lp = Unsafe.Add(ref payloadsRef, (nuint)left)) < 0)
                    left = Unsafe.Add(ref childrenRef, (nuint)(~lp));

                int right = Unsafe.Add(ref childrenRef, (nuint)(childBase + runStartBit + runLen - 1));
                int rp;
                while ((rp = Unsafe.Add(ref payloadsRef, (nuint)right)) < 0)
                    right = Unsafe.Add(ref childrenRef, (nuint)(~rp + Unsafe.Add(ref countsRef, (nuint)right) - 1));

                int valLen = rp + Unsafe.Add(ref countsRef, (nuint)right) - lp;
                results.AddRange(_values.AsSpan(lp, valLen));
                found += valLen;
            }
            return found;
        }

        int total = 0;
        do
        {
            int bit = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            total += CollectValues(Unsafe.Add(ref childrenRef, (nuint)(childBase + bit)), results);
        } while (mask != 0);
        return total;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int CollectValues(int nodeId, List<T> results)
    {
        if (_isPackedContiguous)
        {
            ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
            ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
            ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
            int left = nodeId, lp;
            while ((lp = Unsafe.Add(ref payloadsRef, (nuint)left)) < 0)
                left = Unsafe.Add(ref childrenRef, (nuint)(~lp));
            int right = nodeId, rp;
            while ((rp = Unsafe.Add(ref payloadsRef, (nuint)right)) < 0)
                right = Unsafe.Add(ref childrenRef, (nuint)(~rp + Unsafe.Add(ref countsRef, (nuint)right) - 1));
            int valLen = rp + Unsafe.Add(ref countsRef, (nuint)right) - lp;
            results.AddRange(_values.AsSpan(lp, valLen));
            return valLen;
        }
        return CollectValuesNonContiguous(nodeId, results);
    }

    private int CollectValuesNonContiguous(int nodeId, List<T> results)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        if (payload >= 0)
        {
            results.AddRange(_values.AsSpan(payload, count));
            return count;
        }
        int found = 0;
        int childBase = ~payload;
        for (int i = 0; i < count; i++)
            found += CollectValuesNonContiguous(_children[childBase + i], results);
        return found;
    }

    private bool RemoveNode(int nodeId, in Box<TCoordinate> bounds, T item, List<Entry> reinserts)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        nuint stride = (nuint)_stride;
        int coordBase = nodeId * _nodeCoordSpan;

        if (payload >= 0)
        {
            ref TCoordinate c0 = ref _coords[coordBase];
            if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int) && count > 0)
            {
                Box<int> ob = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in bounds));
                ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
                ref T vals = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
                var vMinX = Vector256.Create(ob.MinX); var vMaxX = Vector256.Create(ob.MaxX);
                var vMinY = Vector256.Create(ob.MinY); var vMaxY = Vector256.Create(ob.MaxY);
                var vMinZ = Vector256.Create(ob.MinZ); var vMaxZ = Vector256.Create(ob.MaxZ);
                for (int off = 0; off < count; off += 8)
                {
                    nuint u = (nuint)off;
                    var eqX = Avx2.And(Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, u), vMinX),
                                       Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, stride + u), vMaxX));
                    var eqY = Avx2.And(Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 2) + u), vMinY),
                                       Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 3) + u), vMaxY));
                    var eqZ = Avx2.And(Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 4) + u), vMinZ),
                                       Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 5) + u), vMaxZ));
                    uint m = (uint)Avx.MoveMask(Avx2.And(Avx2.And(eqX, eqY), eqZ).AsSingle());
                    int rem = count - off;
                    if (rem < 8) m &= (1u << rem) - 1u;
                    while (m != 0)
                    {
                        int slot = off + BitOperations.TrailingZeroCount(m);
                        m &= m - 1;
                        if (!EqualityComparer<T>.Default.Equals(Unsafe.Add(ref vals, (nuint)slot), item)) continue;
                        RemoveAt(nodeId, slot);
                        if (_nodeCounts[nodeId] == 0) _nodeBounds[nodeId] = default;
                        else if (TouchesBoundary(in bounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                        return true;
                    }
                }
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                if (ReadSlot(ref c0, stride, (nuint)i) != bounds ||
                    !EqualityComparer<T>.Default.Equals(_values[payload + i], item)) continue;
                RemoveAt(nodeId, i);
                if (_nodeCounts[nodeId] == 0) _nodeBounds[nodeId] = default;
                else if (TouchesBoundary(in bounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                return true;
            }
            return false;
        }

        int childBase = ~payload;
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int) && count > 0)
        {
            Box<int> ob = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in bounds));
            ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref _coords[coordBase]);
            var vMinX = Vector256.Create(ob.MinX); var vMaxX = Vector256.Create(ob.MaxX);
            var vMinY = Vector256.Create(ob.MinY); var vMaxY = Vector256.Create(ob.MaxY);
            var vMinZ = Vector256.Create(ob.MinZ); var vMaxZ = Vector256.Create(ob.MaxZ);
            for (int off = 0; off < count; off += 8)
            {
                nuint u = (nuint)off;
                var failX = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, u), vMinX),
                                    Avx2.CompareGreaterThan(vMaxX, Vector256.LoadUnsafe(ref ic0, stride + u)));
                var failY = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, (stride * 2) + u), vMinY),
                                    Avx2.CompareGreaterThan(vMaxY, Vector256.LoadUnsafe(ref ic0, (stride * 3) + u)));
                var failZ = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, (stride * 4) + u), vMinZ),
                                    Avx2.CompareGreaterThan(vMaxZ, Vector256.LoadUnsafe(ref ic0, (stride * 5) + u)));
                uint m = (~(uint)Avx.MoveMask(Avx2.Or(Avx2.Or(failX, failY), failZ).AsSingle())) & 0xFFu;
                int rem = count - off;
                if (rem < 8) m &= (1u << rem) - 1u;
                while (m != 0)
                {
                    int slot = off + BitOperations.TrailingZeroCount(m);
                    m &= m - 1;
                    int childId = _children[childBase + slot];
                    Box<TCoordinate> oldChildBounds = ReadSlot(ref _coords[coordBase], stride, (nuint)slot);
                    if (!RemoveNode(childId, in bounds, item, reinserts)) continue;
                    if (_nodeCounts[childId] < _minimum)
                    {
                        CollectLeafEntriesAndFree(childId, reinserts);
                        RemoveAt(nodeId, slot);
                        if (_nodeCounts[nodeId] == 0) _nodeBounds[nodeId] = default;
                        else if (TouchesBoundary(in oldChildBounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                    }
                    else
                    {
                        Box<TCoordinate> newChildBounds = _nodeBounds[childId];
                        if (oldChildBounds != newChildBounds)
                        {
                            WriteSlot(ref _coords[coordBase], stride, (nuint)slot, in newChildBounds);
                            if (TouchesBoundary(in oldChildBounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                        }
                    }
                    return true;
                }
            }
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            Box<TCoordinate> oldChildBounds = ReadSlot(ref _coords[coordBase], stride, (nuint)i);
            if (!oldChildBounds.Contains(bounds)) continue;
            int childId = _children[childBase + i];
            if (!RemoveNode(childId, in bounds, item, reinserts)) continue;
            if (_nodeCounts[childId] < _minimum)
            {
                CollectLeafEntriesAndFree(childId, reinserts);
                RemoveAt(nodeId, i);
                if (_nodeCounts[nodeId] == 0) _nodeBounds[nodeId] = default;
                else if (TouchesBoundary(in oldChildBounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
            }
            else
            {
                Box<TCoordinate> newChildBounds = _nodeBounds[childId];
                if (oldChildBounds != newChildBounds)
                {
                    WriteSlot(ref _coords[coordBase], stride, (nuint)i, in newChildBounds);
                    if (TouchesBoundary(in oldChildBounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                }
            }
            return true;
        }
        return false;
    }

    private void RemoveAt(int nodeId, int index)
    {
        int last = --_nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref _coords[nodeId * _nodeCoordSpan];

        if (index != last)
        {
            CopySlot(ref c0, stride, (nuint)index, (nuint)last);
            if (payload >= 0) _values[payload + index] = _values[payload + last];
            else _children[~payload + index] = _children[~payload + last];
        }
        ClearSlotRef(ref c0, stride, (nuint)last);
        if (payload >= 0 && RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            _values[payload + last] = default!;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HorizontalMinInt(Vector256<int> v)
    {
        Vector128<int> lo = Sse41.Min(v.GetLower(), v.GetUpper());
        lo = Sse41.Min(lo, Sse2.Shuffle(lo, 0xEE));
        lo = Sse41.Min(lo, Sse2.Shuffle(lo, 0x55));
        return lo.ToScalar();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HorizontalMaxInt(Vector256<int> v)
    {
        Vector128<int> lo = Sse41.Max(v.GetLower(), v.GetUpper());
        lo = Sse41.Max(lo, Sse2.Shuffle(lo, 0xEE));
        lo = Sse41.Max(lo, Sse2.Shuffle(lo, 0x55));
        return lo.ToScalar();
    }

    private void RecomputeBounds(int nodeId)
    {
        int count = _nodeCounts[nodeId];
        if (count == 0)
        {
            _nodeBounds[nodeId] = default;
            return;
        }
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref _coords[nodeId * _nodeCoordSpan];
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int) && count >= 8)
        {
            ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
            nuint last = (nuint)(count - 8);
            var vMinX = Vector256.LoadUnsafe(ref ic0, 0);
            var vMaxX = Vector256.LoadUnsafe(ref ic0, stride);
            var vMinY = Vector256.LoadUnsafe(ref ic0, stride * 2);
            var vMaxY = Vector256.LoadUnsafe(ref ic0, stride * 3);
            var vMinZ = Vector256.LoadUnsafe(ref ic0, stride * 4);
            var vMaxZ = Vector256.LoadUnsafe(ref ic0, stride * 5);
            for (nuint off = 8; off < last; off += 8)
            {
                vMinX = Avx2.Min(vMinX, Vector256.LoadUnsafe(ref ic0, off));
                vMaxX = Avx2.Max(vMaxX, Vector256.LoadUnsafe(ref ic0, stride + off));
                vMinY = Avx2.Min(vMinY, Vector256.LoadUnsafe(ref ic0, (stride * 2) + off));
                vMaxY = Avx2.Max(vMaxY, Vector256.LoadUnsafe(ref ic0, (stride * 3) + off));
                vMinZ = Avx2.Min(vMinZ, Vector256.LoadUnsafe(ref ic0, (stride * 4) + off));
                vMaxZ = Avx2.Max(vMaxZ, Vector256.LoadUnsafe(ref ic0, (stride * 5) + off));
            }
            if (last > 0)
            {
                // Idempotent overlapped final vector (SIMD-04): zero scalar remainder.
                vMinX = Avx2.Min(vMinX, Vector256.LoadUnsafe(ref ic0, last));
                vMaxX = Avx2.Max(vMaxX, Vector256.LoadUnsafe(ref ic0, stride + last));
                vMinY = Avx2.Min(vMinY, Vector256.LoadUnsafe(ref ic0, (stride * 2) + last));
                vMaxY = Avx2.Max(vMaxY, Vector256.LoadUnsafe(ref ic0, (stride * 3) + last));
                vMinZ = Avx2.Min(vMinZ, Vector256.LoadUnsafe(ref ic0, (stride * 4) + last));
                vMaxZ = Avx2.Max(vMaxZ, Vector256.LoadUnsafe(ref ic0, (stride * 5) + last));
            }
            Box<int> b = Box<int>.CreateUnchecked(
                HorizontalMinInt(vMinX), HorizontalMinInt(vMinY), HorizontalMinInt(vMinZ),
                HorizontalMaxInt(vMaxX), HorizontalMaxInt(vMaxY), HorizontalMaxInt(vMaxZ));
            _nodeBounds[nodeId] = Unsafe.As<Box<int>, Box<TCoordinate>>(ref b);
            return;
        }

        TCoordinate minX = Unsafe.Add(ref c0, 0);
        TCoordinate maxX = Unsafe.Add(ref c0, stride);
        TCoordinate minY = Unsafe.Add(ref c0, stride * 2);
        TCoordinate maxY = Unsafe.Add(ref c0, stride * 3);
        TCoordinate minZ = Unsafe.Add(ref c0, stride * 4);
        TCoordinate maxZ = Unsafe.Add(ref c0, stride * 5);
        for (nuint i = 1; i < (nuint)count; i++)
        {
            minX = TCoordinate.Min(minX, Unsafe.Add(ref c0, i));
            maxX = TCoordinate.Max(maxX, Unsafe.Add(ref c0, stride + i));
            minY = TCoordinate.Min(minY, Unsafe.Add(ref c0, (stride * 2) + i));
            maxY = TCoordinate.Max(maxY, Unsafe.Add(ref c0, (stride * 3) + i));
            minZ = TCoordinate.Min(minZ, Unsafe.Add(ref c0, (stride * 4) + i));
            maxZ = TCoordinate.Max(maxZ, Unsafe.Add(ref c0, (stride * 5) + i));
        }
        _nodeBounds[nodeId] = Box<TCoordinate>.CreateUnchecked(minX, minY, minZ, maxX, maxY, maxZ);
    }

    private void CollectLeafEntriesAndFree(int nodeId, List<Entry> entries)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        if (payload >= 0)
        {
            nuint stride = (nuint)_stride;
            ref TCoordinate c0 = ref _coords[nodeId * _nodeCoordSpan];
            for (int i = 0; i < count; i++)
                entries.Add(new Entry(ReadSlot(ref c0, stride, (nuint)i), -1, _values[payload + i]));
        }
        else
        {
            int childBase = ~payload;
            for (int i = 0; i < count; i++)
                CollectLeafEntriesAndFree(_children[childBase + i], entries);
        }
        FreeNode(nodeId);
    }

    private void Insert(int nodeId, in Entry entry, out int siblingId)
    {
        if (_nodePayloads[nodeId] >= 0)
        {
            if (_nodeCounts[nodeId] < _capacity)
            {
                AddEntry(nodeId, in entry);
                siblingId = -1;
            }
            else
            {
                siblingId = Split(nodeId, in entry);
            }
            return;
        }

        int selected = ChooseSubtree(nodeId, in entry.Bounds);
        int childBase = ~_nodePayloads[nodeId];
        int childId = _children[childBase + selected];
        Insert(childId, in entry, out int childSibling);

        Box<TCoordinate> updatedChildBounds = _nodeBounds[childId];
        WriteSlot(ref _coords[nodeId * _nodeCoordSpan], (nuint)_stride, (nuint)selected, in updatedChildBounds);
        _nodeBounds[nodeId] = Box<TCoordinate>.Union(_nodeBounds[nodeId], updatedChildBounds);

        if (childSibling >= 0)
        {
            var siblingEntry = new Entry(_nodeBounds[childSibling], childSibling, default!);
            if (_nodeCounts[nodeId] < _capacity)
            {
                AddEntry(nodeId, in siblingEntry);
                siblingId = -1;
            }
            else
            {
                siblingId = Split(nodeId, in siblingEntry);
            }
        }
        else
        {
            siblingId = -1;
        }
    }

    private int ChooseSubtree(int nodeId, in Box<TCoordinate> bounds)
    {
        int count = _nodeCounts[nodeId];
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref _coords[nodeId * _nodeCoordSpan];

        if (typeof(TCoordinate) == typeof(int))
        {
            Box<int> q = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in bounds));
            Box<int> nb = Unsafe.As<Box<TCoordinate>, Box<int>>(ref _nodeBounds[nodeId]);
            ulong udx = (ulong)((long)Math.Max(nb.MaxX, q.MaxX) - Math.Min(nb.MinX, q.MinX));
            ulong udy = (ulong)((long)Math.Max(nb.MaxY, q.MaxY) - Math.Min(nb.MinY, q.MinY));
            ulong udz = (ulong)((long)Math.Max(nb.MaxZ, q.MaxZ) - Math.Min(nb.MinZ, q.MinZ));
            // Every box and union inside this node has extents <= (udx, udy, udz); (2^21-1)^3 < 2^63 -> exact ulong volume.
            if ((udx | udy | udz) <= 0x1FFFFFUL)
            {
                ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
                int qMinX = q.MinX, qMaxX = q.MaxX, qMinY = q.MinY, qMaxY = q.MaxY, qMinZ = q.MinZ, qMaxZ = q.MaxZ;
                int best = 0;
                ulong bestEnl = ulong.MaxValue, bestVol = ulong.MaxValue;
                for (nuint i = 0; i < (nuint)count; i++)
                {
                    int x0 = Unsafe.Add(ref ic0, i);
                    int x1 = Unsafe.Add(ref ic0, stride + i);
                    int y0 = Unsafe.Add(ref ic0, (stride * 2) + i);
                    int y1 = Unsafe.Add(ref ic0, (stride * 3) + i);
                    int z0 = Unsafe.Add(ref ic0, (stride * 4) + i);
                    int z1 = Unsafe.Add(ref ic0, (stride * 5) + i);

                    ulong vol = (ulong)(uint)(x1 - x0) * (ulong)(uint)(y1 - y0) * (ulong)(uint)(z1 - z0);
                    int ux0 = x0 < qMinX ? x0 : qMinX;
                    int ux1 = x1 > qMaxX ? x1 : qMaxX;
                    int uy0 = y0 < qMinY ? y0 : qMinY;
                    int uy1 = y1 > qMaxY ? y1 : qMaxY;
                    int uz0 = z0 < qMinZ ? z0 : qMinZ;
                    int uz1 = z1 > qMaxZ ? z1 : qMaxZ;
                    ulong enl = (ulong)(uint)(ux1 - ux0) * (ulong)(uint)(uy1 - uy0) * (ulong)(uint)(uz1 - uz0) - vol;
                    if (enl < bestEnl || (enl == bestEnl && vol < bestVol))
                    {
                        best = (int)i;
                        bestEnl = enl;
                        bestVol = vol;
                    }
                }
                return best;
            }
        }
        else if (typeof(TCoordinate) == typeof(double))
        {
            Box<double> q = Unsafe.As<Box<TCoordinate>, Box<double>>(ref Unsafe.AsRef(in bounds));
            ref double dc0 = ref Unsafe.As<TCoordinate, double>(ref c0);
            int best = 0;
            double bestEnl = double.PositiveInfinity, bestVol = double.PositiveInfinity;
            for (nuint i = 0; i < (nuint)count; i++)
            {
                double x0 = Unsafe.Add(ref dc0, i), x1 = Unsafe.Add(ref dc0, stride + i);
                double y0 = Unsafe.Add(ref dc0, (stride * 2) + i), y1 = Unsafe.Add(ref dc0, (stride * 3) + i);
                double z0 = Unsafe.Add(ref dc0, (stride * 4) + i), z1 = Unsafe.Add(ref dc0, (stride * 5) + i);
                double vol = (x1 - x0) * (y1 - y0) * (z1 - z0);
                if (!double.IsFinite(vol)) vol = double.MaxValue;
                double uVol = ((x1 > q.MaxX ? x1 : q.MaxX) - (x0 < q.MinX ? x0 : q.MinX)) *
                              ((y1 > q.MaxY ? y1 : q.MaxY) - (y0 < q.MinY ? y0 : q.MinY)) *
                              ((z1 > q.MaxZ ? z1 : q.MaxZ) - (z0 < q.MinZ ? z0 : q.MinZ));
                if (!double.IsFinite(uVol)) uVol = double.MaxValue;
                double enl = uVol > vol ? uVol - vol : 0.0;
                if (enl < bestEnl || (enl == bestEnl && vol < bestVol)) { best = (int)i; bestEnl = enl; bestVol = vol; }
            }
            return best;
        }
        else if (typeof(TCoordinate) == typeof(float))
        {
            Box<float> q = Unsafe.As<Box<TCoordinate>, Box<float>>(ref Unsafe.AsRef(in bounds));
            ref float fc0 = ref Unsafe.As<TCoordinate, float>(ref c0);
            double qMinX = q.MinX, qMaxX = q.MaxX, qMinY = q.MinY, qMaxY = q.MaxY, qMinZ = q.MinZ, qMaxZ = q.MaxZ;
            int best = 0;
            double bestEnl = double.PositiveInfinity, bestVol = double.PositiveInfinity;
            for (nuint i = 0; i < (nuint)count; i++)
            {
                double x0 = Unsafe.Add(ref fc0, i), x1 = Unsafe.Add(ref fc0, stride + i);
                double y0 = Unsafe.Add(ref fc0, (stride * 2) + i), y1 = Unsafe.Add(ref fc0, (stride * 3) + i);
                double z0 = Unsafe.Add(ref fc0, (stride * 4) + i), z1 = Unsafe.Add(ref fc0, (stride * 5) + i);
                double vol = (x1 - x0) * (y1 - y0) * (z1 - z0);
                if (!double.IsFinite(vol)) vol = double.MaxValue;
                double uVol = ((x1 > qMaxX ? x1 : qMaxX) - (x0 < qMinX ? x0 : qMinX)) *
                              ((y1 > qMaxY ? y1 : qMaxY) - (y0 < qMinY ? y0 : qMinY)) *
                              ((z1 > qMaxZ ? z1 : qMaxZ) - (z0 < qMinZ ? z0 : qMinZ));
                if (!double.IsFinite(uVol)) uVol = double.MaxValue;
                double enl = uVol > vol ? uVol - vol : 0.0;
                if (enl < bestEnl || (enl == bestEnl && vol < bestVol)) { best = (int)i; bestEnl = enl; bestVol = vol; }
            }
            return best;
        }
        else if (typeof(TCoordinate) == typeof(long))
        {
            Box<long> q = Unsafe.As<Box<TCoordinate>, Box<long>>(ref Unsafe.AsRef(in bounds));
            Box<long> nb = Unsafe.As<Box<TCoordinate>, Box<long>>(ref _nodeBounds[nodeId]);
            ulong udx = unchecked((ulong)(Math.Max(nb.MaxX, q.MaxX) - Math.Min(nb.MinX, q.MinX)));
            ulong udy = unchecked((ulong)(Math.Max(nb.MaxY, q.MaxY) - Math.Min(nb.MinY, q.MinY)));
            ulong udz = unchecked((ulong)(Math.Max(nb.MaxZ, q.MaxZ) - Math.Min(nb.MinZ, q.MinZ)));
            if ((udx | udy | udz) <= 0x1FFFFFUL)
            {
                ref long lc0 = ref Unsafe.As<TCoordinate, long>(ref c0);
                long qMinX = q.MinX, qMaxX = q.MaxX, qMinY = q.MinY, qMaxY = q.MaxY, qMinZ = q.MinZ, qMaxZ = q.MaxZ;
                int best = 0;
                ulong bestEnl = ulong.MaxValue, bestVol = ulong.MaxValue;
                for (nuint i = 0; i < (nuint)count; i++)
                {
                    long x0 = Unsafe.Add(ref lc0, i), x1 = Unsafe.Add(ref lc0, stride + i);
                    long y0 = Unsafe.Add(ref lc0, (stride * 2) + i), y1 = Unsafe.Add(ref lc0, (stride * 3) + i);
                    long z0 = Unsafe.Add(ref lc0, (stride * 4) + i), z1 = Unsafe.Add(ref lc0, (stride * 5) + i);
                    ulong vol = unchecked((ulong)(x1 - x0)) * unchecked((ulong)(y1 - y0)) * unchecked((ulong)(z1 - z0));
                    ulong ux = unchecked((ulong)((x1 > qMaxX ? x1 : qMaxX) - (x0 < qMinX ? x0 : qMinX)));
                    ulong uy = unchecked((ulong)((y1 > qMaxY ? y1 : qMaxY) - (y0 < qMinY ? y0 : qMinY)));
                    ulong uz = unchecked((ulong)((z1 > qMaxZ ? z1 : qMaxZ) - (z0 < qMinZ ? z0 : qMinZ)));
                    ulong enl = ux * uy * uz - vol;
                    if (enl < bestEnl || (enl == bestEnl && vol < bestVol)) { best = (int)i; bestEnl = enl; bestVol = vol; }
                }
                return best;
            }
        }

        return ChooseSubtreeSlow(nodeId, in bounds);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int ChooseSubtreeSlow(int nodeId, in Box<TCoordinate> bounds)
    {
        int count = _nodeCounts[nodeId];
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref _coords[nodeId * _nodeCoordSpan];
        int best = 0;
        SpatialMeasure<TCoordinate> bestEnlargement = SpatialMeasure<TCoordinate>.PositiveInfinity;
        SpatialMeasure<TCoordinate> bestArea = SpatialMeasure<TCoordinate>.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            Box<TCoordinate> current = ReadSlot(ref c0, stride, (nuint)i);
            SpatialMeasure<TCoordinate> area = current.Area;
            SpatialMeasure<TCoordinate> enlargement = Enlargement(in current, in bounds, area);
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

    private int Split(int nodeId, in Entry extra)
    {
        if (_nodeCounts[nodeId] <= 16)
        {
            if (typeof(TCoordinate) == typeof(int))
            {
                Box<int> nb = Unsafe.As<Box<TCoordinate>, Box<int>>(ref _nodeBounds[nodeId]);
                Box<int> eb = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in extra.Bounds));
                ulong udx = (ulong)((long)Math.Max(nb.MaxX, eb.MaxX) - Math.Min(nb.MinX, eb.MinX));
                ulong udy = (ulong)((long)Math.Max(nb.MaxY, eb.MaxY) - Math.Min(nb.MinY, eb.MinY));
                ulong udz = (ulong)((long)Math.Max(nb.MaxZ, eb.MaxZ) - Math.Min(nb.MinZ, eb.MinZ));
                if ((udx | udy | udz) <= 0xFFFFFUL)
                    return SplitInt32Fast17(nodeId, in extra);
            }
            else if (typeof(TCoordinate) == typeof(double))
            {
                Box<double> nb = Unsafe.As<Box<TCoordinate>, Box<double>>(ref _nodeBounds[nodeId]);
                Box<double> eb = Unsafe.As<Box<TCoordinate>, Box<double>>(ref Unsafe.AsRef(in extra.Bounds));
                double udx = Math.Max(nb.MaxX, eb.MaxX) - Math.Min(nb.MinX, eb.MinX);
                double udy = Math.Max(nb.MaxY, eb.MaxY) - Math.Min(nb.MinY, eb.MinY);
                double udz = Math.Max(nb.MaxZ, eb.MaxZ) - Math.Min(nb.MinZ, eb.MinZ);
                if (double.IsFinite(udx * udy * udz))
                    return SplitDoubleFast17(nodeId, in extra);
            }
            else if (typeof(TCoordinate) == typeof(float))
            {
                Box<float> nb = Unsafe.As<Box<TCoordinate>, Box<float>>(ref _nodeBounds[nodeId]);
                Box<float> eb = Unsafe.As<Box<TCoordinate>, Box<float>>(ref Unsafe.AsRef(in extra.Bounds));
                double udx = (double)Math.Max(nb.MaxX, eb.MaxX) - Math.Min(nb.MinX, eb.MinX);
                double udy = (double)Math.Max(nb.MaxY, eb.MaxY) - Math.Min(nb.MinY, eb.MinY);
                double udz = (double)Math.Max(nb.MaxZ, eb.MaxZ) - Math.Min(nb.MinZ, eb.MinZ);
                if (double.IsFinite(udx * udy * udz))
                    return SplitFloatFast17(nodeId, in extra);
            }
            else if (typeof(TCoordinate) == typeof(long))
            {
                Box<long> nb = Unsafe.As<Box<TCoordinate>, Box<long>>(ref _nodeBounds[nodeId]);
                Box<long> eb = Unsafe.As<Box<TCoordinate>, Box<long>>(ref Unsafe.AsRef(in extra.Bounds));
                ulong udx = unchecked((ulong)(Math.Max(nb.MaxX, eb.MaxX) - Math.Min(nb.MinX, eb.MinX)));
                ulong udy = unchecked((ulong)(Math.Max(nb.MaxY, eb.MaxY) - Math.Min(nb.MinY, eb.MinY)));
                ulong udz = unchecked((ulong)(Math.Max(nb.MaxZ, eb.MaxZ) - Math.Min(nb.MinZ, eb.MinZ)));
                if ((udx | udy | udz) <= 0xFFFFFUL)
                    return SplitLongFast17(nodeId, in extra);
            }
        }
        return SplitSlow(nodeId, in extra);
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SplitInt32Fast17(int nodeId, in Entry extra)
    {
        int payload = _nodePayloads[nodeId];
        bool isLeaf = payload >= 0;
        int oldCount = _nodeCounts[nodeId];
        int length = oldCount + 1;

        Span<int> minX = stackalloc int[17];
        Span<int> maxX = stackalloc int[17];
        Span<int> minY = stackalloc int[17];
        Span<int> maxY = stackalloc int[17];
        Span<int> minZ = stackalloc int[17];
        Span<int> maxZ = stackalloc int[17];
        Span<long> vols = stackalloc long[17];
        Span<int> childIds = stackalloc int[17];
        SplitValBuffer17 valBuf;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) valBuf = default;
        else Unsafe.SkipInit(out valBuf);
        Span<T> vals = valBuf;

        nuint stride = (nuint)_stride;
        ref int srcC0 = ref Unsafe.As<TCoordinate, int>(ref _coords[nodeId * _nodeCoordSpan]);
        for (int i = 0; i < oldCount; i++)
        {
            nuint u = (nuint)i;
            int x0 = Unsafe.Add(ref srcC0, u);
            int x1 = Unsafe.Add(ref srcC0, stride + u);
            int y0 = Unsafe.Add(ref srcC0, (stride * 2) + u);
            int y1 = Unsafe.Add(ref srcC0, (stride * 3) + u);
            int z0 = Unsafe.Add(ref srcC0, (stride * 4) + u);
            int z1 = Unsafe.Add(ref srcC0, (stride * 5) + u);
            minX[i] = x0; maxX[i] = x1;
            minY[i] = y0; maxY[i] = y1;
            minZ[i] = z0; maxZ[i] = z1;
            vols[i] = (long)(uint)(x1 - x0) * (uint)(y1 - y0) * (uint)(z1 - z0);
            if (isLeaf) vals[i] = _values[payload + i];
            else childIds[i] = _children[~payload + i];
        }

        Box<int> eb = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in extra.Bounds));
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX;
        minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY;
        minZ[oldCount] = eb.MinZ; maxZ[oldCount] = eb.MaxZ;
        vols[oldCount] = (long)(uint)(eb.MaxX - eb.MinX) * (uint)(eb.MaxY - eb.MinY) * (uint)(eb.MaxZ - eb.MinZ);
        if (isLeaf) vals[oldCount] = extra.Value;
        else childIds[oldCount] = extra.ChildId;

        int seedA = 0, seedB = 1;
        long worstWaste = long.MinValue;
        for (int i = 0; i < length - 1; i++)
        {
            int ix0 = minX[i], ix1 = maxX[i], iy0 = minY[i], iy1 = maxY[i], iz0 = minZ[i], iz1 = maxZ[i];
            long vi = vols[i];
            for (int j = i + 1; j < length; j++)
            {
                long ux = (uint)((ix1 > maxX[j] ? ix1 : maxX[j]) - (ix0 < minX[j] ? ix0 : minX[j]));
                long uy = (uint)((iy1 > maxY[j] ? iy1 : maxY[j]) - (iy0 < minY[j] ? iy0 : minY[j]));
                long uz = (uint)((iz1 > maxZ[j] ? iz1 : maxZ[j]) - (iz0 < minZ[j] ? iz0 : minZ[j]));
                long waste = ux * uy * uz - vi - vols[j];
                if (waste > worstWaste)
                {
                    worstWaste = waste;
                    seedA = i;
                    seedB = j;
                }
            }
        }

        int otherId = AllocateNode(isLeaf);
        int otherPayload = _nodePayloads[otherId];
        int countA = 0, countB = 0;

        ref int cA = ref Unsafe.As<TCoordinate, int>(ref _coords[nodeId * _nodeCoordSpan]);
        ref int cB = ref Unsafe.As<TCoordinate, int>(ref _coords[otherId * _nodeCoordSpan]);

        int aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA], aMinZ = minZ[seedA], aMaxZ = maxZ[seedA];
        long aVol = vols[seedA];
        WriteSlotInt(ref cA, stride, 0, aMinX, aMaxX, aMinY, aMaxY, aMinZ, aMaxZ);
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];
        countA = 1;

        int bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB], bMinZ = minZ[seedB], bMaxZ = maxZ[seedB];
        long bVol = vols[seedB];
        WriteSlotInt(ref cB, stride, 0, bMinX, bMaxX, bMinY, bMaxY, bMinZ, bMaxZ);
        if (isLeaf) _values[otherPayload] = vals[seedB]; else _children[~otherPayload] = childIds[seedB];
        countB = 1;

        uint unassigned = ((1u << length) - 1u) & ~(1u << seedA) & ~(1u << seedB);
        int remaining = length - 2;

        while (remaining > 0)
        {
            if (countA + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned);
                    unassigned &= unassigned - 1;
                    int x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                    WriteSlotInt(ref cA, stride, (nuint)countA, x0, x1, y0, y1, z0, z1);
                    if (isLeaf) _values[payload + countA] = vals[i]; else _children[~payload + countA] = childIds[i];
                    if (x0 < aMinX) aMinX = x0; if (x1 > aMaxX) aMaxX = x1;
                    if (y0 < aMinY) aMinY = y0; if (y1 > aMaxY) aMaxY = y1;
                    if (z0 < aMinZ) aMinZ = z0; if (z1 > aMaxZ) aMaxZ = z1;
                    countA++;
                }
                break;
            }
            if (countB + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned);
                    unassigned &= unassigned - 1;
                    int x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                    WriteSlotInt(ref cB, stride, (nuint)countB, x0, x1, y0, y1, z0, z1);
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1;
                    if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1;
                    if (z0 < bMinZ) bMinZ = z0; if (z1 > bMaxZ) bMaxZ = z1;
                    countB++;
                }
                break;
            }

            int selected = -1;
            long greatestDiff = long.MinValue;
            long enlA = 0, enlB = 0;
            uint mask = unassigned;
            while (mask != 0)
            {
                int i = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                int x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                long a = (long)(uint)((aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) *
                         (uint)((aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0)) *
                         (uint)((aMaxZ > z1 ? aMaxZ : z1) - (aMinZ < z0 ? aMinZ : z0)) - aVol;
                long b = (long)(uint)((bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) *
                         (uint)((bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0)) *
                         (uint)((bMaxZ > z1 ? bMaxZ : z1) - (bMinZ < z0 ? bMinZ : z0)) - bVol;
                long diff = a >= b ? a - b : b - a;
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aVol < bVol || (aVol == bVol && countA <= countB)));
            int sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected], sz0 = minZ[selected], sz1 = maxZ[selected];
            if (toA)
            {
                WriteSlotInt(ref cA, stride, (nuint)countA, sx0, sx1, sy0, sy1, sz0, sz1);
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1;
                if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1;
                if (sz0 < aMinZ) aMinZ = sz0; if (sz1 > aMaxZ) aMaxZ = sz1;
                aVol = (long)(uint)(aMaxX - aMinX) * (uint)(aMaxY - aMinY) * (uint)(aMaxZ - aMinZ);
                countA++;
            }
            else
            {
                WriteSlotInt(ref cB, stride, (nuint)countB, sx0, sx1, sy0, sy1, sz0, sz1);
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1;
                if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1;
                if (sz0 < bMinZ) bMinZ = sz0; if (sz1 > bMaxZ) bMaxZ = sz1;
                bVol = (long)(uint)(bMaxX - bMinX) * (uint)(bMaxY - bMinY) * (uint)(bMaxZ - bMinZ);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        Box<int> finalA = Box<int>.CreateUnchecked(aMinX, aMinY, aMinZ, aMaxX, aMaxY, aMaxZ);
        Box<int> finalB = Box<int>.CreateUnchecked(bMinX, bMinY, bMinZ, bMaxX, bMaxY, bMaxZ);
        _nodeBounds[nodeId] = Unsafe.As<Box<int>, Box<TCoordinate>>(ref finalA);
        _nodeBounds[otherId] = Unsafe.As<Box<int>, Box<TCoordinate>>(ref finalB);

        if (isLeaf && RuntimeHelpers.IsReferenceOrContainsReferences<T>() && countA < oldCount)
            Array.Clear(_values, payload + countA, oldCount - countA);

        return otherId;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSlotInt(ref int c0, nuint stride, nuint slot, int x0, int x1, int y0, int y1, int z0, int z1)
    {
        Unsafe.Add(ref c0, slot) = x0;
        Unsafe.Add(ref c0, stride + slot) = x1;
        Unsafe.Add(ref c0, (stride * 2) + slot) = y0;
        Unsafe.Add(ref c0, (stride * 3) + slot) = y1;
        Unsafe.Add(ref c0, (stride * 4) + slot) = z0;
        Unsafe.Add(ref c0, (stride * 5) + slot) = z1;
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SplitDoubleFast17(int nodeId, in Entry extra)
    {
        int payload = _nodePayloads[nodeId];
        bool isLeaf = payload >= 0;
        int oldCount = _nodeCounts[nodeId];
        int length = oldCount + 1;

        Span<double> minX = stackalloc double[17]; Span<double> maxX = stackalloc double[17];
        Span<double> minY = stackalloc double[17]; Span<double> maxY = stackalloc double[17];
        Span<double> minZ = stackalloc double[17]; Span<double> maxZ = stackalloc double[17];
        Span<double> vols = stackalloc double[17];
        Span<int> childIds = stackalloc int[17];
        SplitValBuffer17 valBuf;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) valBuf = default;
        else Unsafe.SkipInit(out valBuf);
        Span<T> vals = valBuf;

        nuint stride = (nuint)_stride;
        ref double srcC0 = ref Unsafe.As<TCoordinate, double>(ref _coords[nodeId * _nodeCoordSpan]);
        for (int i = 0; i < oldCount; i++)
        {
            nuint u = (nuint)i;
            double x0 = Unsafe.Add(ref srcC0, u), x1 = Unsafe.Add(ref srcC0, stride + u);
            double y0 = Unsafe.Add(ref srcC0, (stride * 2) + u), y1 = Unsafe.Add(ref srcC0, (stride * 3) + u);
            double z0 = Unsafe.Add(ref srcC0, (stride * 4) + u), z1 = Unsafe.Add(ref srcC0, (stride * 5) + u);
            minX[i] = x0; maxX[i] = x1; minY[i] = y0; maxY[i] = y1; minZ[i] = z0; maxZ[i] = z1;
            vols[i] = (x1 - x0) * (y1 - y0) * (z1 - z0);
            if (isLeaf) vals[i] = _values[payload + i]; else childIds[i] = _children[~payload + i];
        }

        Box<double> eb = Unsafe.As<Box<TCoordinate>, Box<double>>(ref Unsafe.AsRef(in extra.Bounds));
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX; minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY; minZ[oldCount] = eb.MinZ; maxZ[oldCount] = eb.MaxZ;
        vols[oldCount] = (eb.MaxX - eb.MinX) * (eb.MaxY - eb.MinY) * (eb.MaxZ - eb.MinZ);
        if (isLeaf) vals[oldCount] = extra.Value; else childIds[oldCount] = extra.ChildId;

        int seedA = 0, seedB = 1;
        double worstWaste = double.NegativeInfinity;
        for (int i = 0; i < length - 1; i++)
        {
            double ix0 = minX[i], ix1 = maxX[i], iy0 = minY[i], iy1 = maxY[i], iz0 = minZ[i], iz1 = maxZ[i], vi = vols[i];
            for (int j = i + 1; j < length; j++)
            {
                double ux = (ix1 > maxX[j] ? ix1 : maxX[j]) - (ix0 < minX[j] ? ix0 : minX[j]);
                double uy = (iy1 > maxY[j] ? iy1 : maxY[j]) - (iy0 < minY[j] ? iy0 : minY[j]);
                double uz = (iz1 > maxZ[j] ? iz1 : maxZ[j]) - (iz0 < minZ[j] ? iz0 : minZ[j]);
                double waste = ux * uy * uz - vi - vols[j];
                if (waste > worstWaste) { worstWaste = waste; seedA = i; seedB = j; }
            }
        }

        int otherId = AllocateNode(isLeaf);
        int otherPayload = _nodePayloads[otherId];
        int countA = 1, countB = 1;
        ref double cA = ref Unsafe.As<TCoordinate, double>(ref _coords[nodeId * _nodeCoordSpan]);
        ref double cB = ref Unsafe.As<TCoordinate, double>(ref _coords[otherId * _nodeCoordSpan]);

        double aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA], aMinZ = minZ[seedA], aMaxZ = maxZ[seedA], aVol = vols[seedA];
        Unsafe.Add(ref cA, 0) = aMinX; Unsafe.Add(ref cA, stride) = aMaxX; Unsafe.Add(ref cA, stride * 2) = aMinY; Unsafe.Add(ref cA, stride * 3) = aMaxY; Unsafe.Add(ref cA, stride * 4) = aMinZ; Unsafe.Add(ref cA, stride * 5) = aMaxZ;
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];

        double bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB], bMinZ = minZ[seedB], bMaxZ = maxZ[seedB], bVol = vols[seedB];
        Unsafe.Add(ref cB, 0) = bMinX; Unsafe.Add(ref cB, stride) = bMaxX; Unsafe.Add(ref cB, stride * 2) = bMinY; Unsafe.Add(ref cB, stride * 3) = bMaxY; Unsafe.Add(ref cB, stride * 4) = bMinZ; Unsafe.Add(ref cB, stride * 5) = bMaxZ;
        if (isLeaf) _values[otherPayload] = vals[seedB]; else _children[~otherPayload] = childIds[seedB];

        uint unassigned = ((1u << length) - 1u) & ~(1u << seedA) & ~(1u << seedB);
        int remaining = length - 2;

        while (remaining > 0)
        {
            if (countA + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                    nuint s = (nuint)countA;
                    Unsafe.Add(ref cA, s) = x0; Unsafe.Add(ref cA, stride + s) = x1; Unsafe.Add(ref cA, (stride * 2) + s) = y0; Unsafe.Add(ref cA, (stride * 3) + s) = y1; Unsafe.Add(ref cA, (stride * 4) + s) = z0; Unsafe.Add(ref cA, (stride * 5) + s) = z1;
                    if (isLeaf) _values[payload + countA] = vals[i]; else _children[~payload + countA] = childIds[i];
                    if (x0 < aMinX) aMinX = x0; if (x1 > aMaxX) aMaxX = x1; if (y0 < aMinY) aMinY = y0; if (y1 > aMaxY) aMaxY = y1; if (z0 < aMinZ) aMinZ = z0; if (z1 > aMaxZ) aMaxZ = z1;
                    countA++;
                }
                break;
            }
            if (countB + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                    nuint s = (nuint)countB;
                    Unsafe.Add(ref cB, s) = x0; Unsafe.Add(ref cB, stride + s) = x1; Unsafe.Add(ref cB, (stride * 2) + s) = y0; Unsafe.Add(ref cB, (stride * 3) + s) = y1; Unsafe.Add(ref cB, (stride * 4) + s) = z0; Unsafe.Add(ref cB, (stride * 5) + s) = z1;
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1; if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1; if (z0 < bMinZ) bMinZ = z0; if (z1 > bMaxZ) bMaxZ = z1;
                    countB++;
                }
                break;
            }

            int selected = -1;
            double greatestDiff = double.NegativeInfinity, enlA = 0, enlB = 0;
            uint mask = unassigned;
            while (mask != 0)
            {
                int i = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                double a = ((aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) * ((aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0)) * ((aMaxZ > z1 ? aMaxZ : z1) - (aMinZ < z0 ? aMinZ : z0)) - aVol;
                if (a < 0) a = 0;
                double b = ((bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) * ((bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0)) * ((bMaxZ > z1 ? bMaxZ : z1) - (bMinZ < z0 ? bMinZ : z0)) - bVol;
                if (b < 0) b = 0;
                double diff = Math.Abs(a - b);
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aVol < bVol || (aVol == bVol && countA <= countB)));
            double sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected], sz0 = minZ[selected], sz1 = maxZ[selected];
            if (toA)
            {
                nuint s = (nuint)countA;
                Unsafe.Add(ref cA, s) = sx0; Unsafe.Add(ref cA, stride + s) = sx1; Unsafe.Add(ref cA, (stride * 2) + s) = sy0; Unsafe.Add(ref cA, (stride * 3) + s) = sy1; Unsafe.Add(ref cA, (stride * 4) + s) = sz0; Unsafe.Add(ref cA, (stride * 5) + s) = sz1;
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1; if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1; if (sz0 < aMinZ) aMinZ = sz0; if (sz1 > aMaxZ) aMaxZ = sz1;
                aVol = (aMaxX - aMinX) * (aMaxY - aMinY) * (aMaxZ - aMinZ);
                countA++;
            }
            else
            {
                nuint s = (nuint)countB;
                Unsafe.Add(ref cB, s) = sx0; Unsafe.Add(ref cB, stride + s) = sx1; Unsafe.Add(ref cB, (stride * 2) + s) = sy0; Unsafe.Add(ref cB, (stride * 3) + s) = sy1; Unsafe.Add(ref cB, (stride * 4) + s) = sz0; Unsafe.Add(ref cB, (stride * 5) + s) = sz1;
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1; if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1; if (sz0 < bMinZ) bMinZ = sz0; if (sz1 > bMaxZ) bMaxZ = sz1;
                bVol = (bMaxX - bMinX) * (bMaxY - bMinY) * (bMaxZ - bMinZ);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        Box<double> finalA = Box<double>.CreateUnchecked(aMinX, aMinY, aMinZ, aMaxX, aMaxY, aMaxZ);
        Box<double> finalB = Box<double>.CreateUnchecked(bMinX, bMinY, bMinZ, bMaxX, bMaxY, bMaxZ);
        _nodeBounds[nodeId] = Unsafe.As<Box<double>, Box<TCoordinate>>(ref finalA);
        _nodeBounds[otherId] = Unsafe.As<Box<double>, Box<TCoordinate>>(ref finalB);
        if (isLeaf && RuntimeHelpers.IsReferenceOrContainsReferences<T>() && countA < oldCount)
            Array.Clear(_values, payload + countA, oldCount - countA);
        return otherId;
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SplitFloatFast17(int nodeId, in Entry extra)
    {
        int payload = _nodePayloads[nodeId];
        bool isLeaf = payload >= 0;
        int oldCount = _nodeCounts[nodeId];
        int length = oldCount + 1;

        Span<float> minX = stackalloc float[17]; Span<float> maxX = stackalloc float[17];
        Span<float> minY = stackalloc float[17]; Span<float> maxY = stackalloc float[17];
        Span<float> minZ = stackalloc float[17]; Span<float> maxZ = stackalloc float[17];
        Span<double> vols = stackalloc double[17];
        Span<int> childIds = stackalloc int[17];
        SplitValBuffer17 valBuf;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) valBuf = default;
        else Unsafe.SkipInit(out valBuf);
        Span<T> vals = valBuf;

        nuint stride = (nuint)_stride;
        ref float srcC0 = ref Unsafe.As<TCoordinate, float>(ref _coords[nodeId * _nodeCoordSpan]);
        for (int i = 0; i < oldCount; i++)
        {
            nuint u = (nuint)i;
            float x0 = Unsafe.Add(ref srcC0, u), x1 = Unsafe.Add(ref srcC0, stride + u);
            float y0 = Unsafe.Add(ref srcC0, (stride * 2) + u), y1 = Unsafe.Add(ref srcC0, (stride * 3) + u);
            float z0 = Unsafe.Add(ref srcC0, (stride * 4) + u), z1 = Unsafe.Add(ref srcC0, (stride * 5) + u);
            minX[i] = x0; maxX[i] = x1; minY[i] = y0; maxY[i] = y1; minZ[i] = z0; maxZ[i] = z1;
            vols[i] = ((double)x1 - x0) * ((double)y1 - y0) * ((double)z1 - z0);
            if (isLeaf) vals[i] = _values[payload + i]; else childIds[i] = _children[~payload + i];
        }

        Box<float> eb = Unsafe.As<Box<TCoordinate>, Box<float>>(ref Unsafe.AsRef(in extra.Bounds));
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX; minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY; minZ[oldCount] = eb.MinZ; maxZ[oldCount] = eb.MaxZ;
        vols[oldCount] = ((double)eb.MaxX - eb.MinX) * ((double)eb.MaxY - eb.MinY) * ((double)eb.MaxZ - eb.MinZ);
        if (isLeaf) vals[oldCount] = extra.Value; else childIds[oldCount] = extra.ChildId;

        int seedA = 0, seedB = 1;
        double worstWaste = double.NegativeInfinity;
        for (int i = 0; i < length - 1; i++)
        {
            float ix0 = minX[i], ix1 = maxX[i], iy0 = minY[i], iy1 = maxY[i], iz0 = minZ[i], iz1 = maxZ[i];
            double vi = vols[i];
            for (int j = i + 1; j < length; j++)
            {
                double ux = (double)(ix1 > maxX[j] ? ix1 : maxX[j]) - (ix0 < minX[j] ? ix0 : minX[j]);
                double uy = (double)(iy1 > maxY[j] ? iy1 : maxY[j]) - (iy0 < minY[j] ? iy0 : minY[j]);
                double uz = (double)(iz1 > maxZ[j] ? iz1 : maxZ[j]) - (iz0 < minZ[j] ? iz0 : minZ[j]);
                double waste = ux * uy * uz - vi - vols[j];
                if (waste > worstWaste) { worstWaste = waste; seedA = i; seedB = j; }
            }
        }

        int otherId = AllocateNode(isLeaf);
        int otherPayload = _nodePayloads[otherId];
        int countA = 1, countB = 1;
        ref float cA = ref Unsafe.As<TCoordinate, float>(ref _coords[nodeId * _nodeCoordSpan]);
        ref float cB = ref Unsafe.As<TCoordinate, float>(ref _coords[otherId * _nodeCoordSpan]);

        float aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA], aMinZ = minZ[seedA], aMaxZ = maxZ[seedA];
        double aVol = vols[seedA];
        Unsafe.Add(ref cA, 0) = aMinX; Unsafe.Add(ref cA, stride) = aMaxX; Unsafe.Add(ref cA, stride * 2) = aMinY; Unsafe.Add(ref cA, stride * 3) = aMaxY; Unsafe.Add(ref cA, stride * 4) = aMinZ; Unsafe.Add(ref cA, stride * 5) = aMaxZ;
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];

        float bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB], bMinZ = minZ[seedB], bMaxZ = maxZ[seedB];
        double bVol = vols[seedB];
        Unsafe.Add(ref cB, 0) = bMinX; Unsafe.Add(ref cB, stride) = bMaxX; Unsafe.Add(ref cB, stride * 2) = bMinY; Unsafe.Add(ref cB, stride * 3) = bMaxY; Unsafe.Add(ref cB, stride * 4) = bMinZ; Unsafe.Add(ref cB, stride * 5) = bMaxZ;
        if (isLeaf) _values[otherPayload] = vals[seedB]; else _children[~otherPayload] = childIds[seedB];

        uint unassigned = ((1u << length) - 1u) & ~(1u << seedA) & ~(1u << seedB);
        int remaining = length - 2;

        while (remaining > 0)
        {
            if (countA + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    float x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                    nuint s = (nuint)countA;
                    Unsafe.Add(ref cA, s) = x0; Unsafe.Add(ref cA, stride + s) = x1; Unsafe.Add(ref cA, (stride * 2) + s) = y0; Unsafe.Add(ref cA, (stride * 3) + s) = y1; Unsafe.Add(ref cA, (stride * 4) + s) = z0; Unsafe.Add(ref cA, (stride * 5) + s) = z1;
                    if (isLeaf) _values[payload + countA] = vals[i]; else _children[~payload + countA] = childIds[i];
                    if (x0 < aMinX) aMinX = x0; if (x1 > aMaxX) aMaxX = x1; if (y0 < aMinY) aMinY = y0; if (y1 > aMaxY) aMaxY = y1; if (z0 < aMinZ) aMinZ = z0; if (z1 > aMaxZ) aMaxZ = z1;
                    countA++;
                }
                break;
            }
            if (countB + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    float x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                    nuint s = (nuint)countB;
                    Unsafe.Add(ref cB, s) = x0; Unsafe.Add(ref cB, stride + s) = x1; Unsafe.Add(ref cB, (stride * 2) + s) = y0; Unsafe.Add(ref cB, (stride * 3) + s) = y1; Unsafe.Add(ref cB, (stride * 4) + s) = z0; Unsafe.Add(ref cB, (stride * 5) + s) = z1;
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1; if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1; if (z0 < bMinZ) bMinZ = z0; if (z1 > bMaxZ) bMaxZ = z1;
                    countB++;
                }
                break;
            }

            int selected = -1;
            double greatestDiff = double.NegativeInfinity, enlA = 0, enlB = 0;
            uint mask = unassigned;
            while (mask != 0)
            {
                int i = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                float x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                double a = ((double)(aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) * ((double)(aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0)) * ((double)(aMaxZ > z1 ? aMaxZ : z1) - (aMinZ < z0 ? aMinZ : z0)) - aVol;
                if (a < 0) a = 0;
                double b = ((double)(bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) * ((double)(bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0)) * ((double)(bMaxZ > z1 ? bMaxZ : z1) - (bMinZ < z0 ? bMinZ : z0)) - bVol;
                if (b < 0) b = 0;
                double diff = Math.Abs(a - b);
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aVol < bVol || (aVol == bVol && countA <= countB)));
            float sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected], sz0 = minZ[selected], sz1 = maxZ[selected];
            if (toA)
            {
                nuint s = (nuint)countA;
                Unsafe.Add(ref cA, s) = sx0; Unsafe.Add(ref cA, stride + s) = sx1; Unsafe.Add(ref cA, (stride * 2) + s) = sy0; Unsafe.Add(ref cA, (stride * 3) + s) = sy1; Unsafe.Add(ref cA, (stride * 4) + s) = sz0; Unsafe.Add(ref cA, (stride * 5) + s) = sz1;
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1; if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1; if (sz0 < aMinZ) aMinZ = sz0; if (sz1 > aMaxZ) aMaxZ = sz1;
                aVol = ((double)aMaxX - aMinX) * ((double)aMaxY - aMinY) * ((double)aMaxZ - aMinZ);
                countA++;
            }
            else
            {
                nuint s = (nuint)countB;
                Unsafe.Add(ref cB, s) = sx0; Unsafe.Add(ref cB, stride + s) = sx1; Unsafe.Add(ref cB, (stride * 2) + s) = sy0; Unsafe.Add(ref cB, (stride * 3) + s) = sy1; Unsafe.Add(ref cB, (stride * 4) + s) = sz0; Unsafe.Add(ref cB, (stride * 5) + s) = sz1;
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1; if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1; if (sz0 < bMinZ) bMinZ = sz0; if (sz1 > bMaxZ) bMaxZ = sz1;
                bVol = ((double)bMaxX - bMinX) * ((double)bMaxY - bMinY) * ((double)bMaxZ - bMinZ);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        Box<float> finalA = Box<float>.CreateUnchecked(aMinX, aMinY, aMinZ, aMaxX, aMaxY, aMaxZ);
        Box<float> finalB = Box<float>.CreateUnchecked(bMinX, bMinY, bMinZ, bMaxX, bMaxY, bMaxZ);
        _nodeBounds[nodeId] = Unsafe.As<Box<float>, Box<TCoordinate>>(ref finalA);
        _nodeBounds[otherId] = Unsafe.As<Box<float>, Box<TCoordinate>>(ref finalB);
        if (isLeaf && RuntimeHelpers.IsReferenceOrContainsReferences<T>() && countA < oldCount)
            Array.Clear(_values, payload + countA, oldCount - countA);
        return otherId;
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SplitLongFast17(int nodeId, in Entry extra)
    {
        int payload = _nodePayloads[nodeId];
        bool isLeaf = payload >= 0;
        int oldCount = _nodeCounts[nodeId];
        int length = oldCount + 1;

        Span<long> minX = stackalloc long[17]; Span<long> maxX = stackalloc long[17];
        Span<long> minY = stackalloc long[17]; Span<long> maxY = stackalloc long[17];
        Span<long> minZ = stackalloc long[17]; Span<long> maxZ = stackalloc long[17];
        Span<long> vols = stackalloc long[17];
        Span<int> childIds = stackalloc int[17];
        SplitValBuffer17 valBuf;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) valBuf = default;
        else Unsafe.SkipInit(out valBuf);
        Span<T> vals = valBuf;

        nuint stride = (nuint)_stride;
        ref long srcC0 = ref Unsafe.As<TCoordinate, long>(ref _coords[nodeId * _nodeCoordSpan]);
        for (int i = 0; i < oldCount; i++)
        {
            nuint u = (nuint)i;
            long x0 = Unsafe.Add(ref srcC0, u), x1 = Unsafe.Add(ref srcC0, stride + u);
            long y0 = Unsafe.Add(ref srcC0, (stride * 2) + u), y1 = Unsafe.Add(ref srcC0, (stride * 3) + u);
            long z0 = Unsafe.Add(ref srcC0, (stride * 4) + u), z1 = Unsafe.Add(ref srcC0, (stride * 5) + u);
            minX[i] = x0; maxX[i] = x1; minY[i] = y0; maxY[i] = y1; minZ[i] = z0; maxZ[i] = z1;
            vols[i] = (x1 - x0) * (y1 - y0) * (z1 - z0);
            if (isLeaf) vals[i] = _values[payload + i]; else childIds[i] = _children[~payload + i];
        }

        Box<long> eb = Unsafe.As<Box<TCoordinate>, Box<long>>(ref Unsafe.AsRef(in extra.Bounds));
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX; minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY; minZ[oldCount] = eb.MinZ; maxZ[oldCount] = eb.MaxZ;
        vols[oldCount] = (eb.MaxX - eb.MinX) * (eb.MaxY - eb.MinY) * (eb.MaxZ - eb.MinZ);
        if (isLeaf) vals[oldCount] = extra.Value; else childIds[oldCount] = extra.ChildId;

        int seedA = 0, seedB = 1;
        long worstWaste = long.MinValue;
        for (int i = 0; i < length - 1; i++)
        {
            long ix0 = minX[i], ix1 = maxX[i], iy0 = minY[i], iy1 = maxY[i], iz0 = minZ[i], iz1 = maxZ[i], vi = vols[i];
            for (int j = i + 1; j < length; j++)
            {
                long ux = (ix1 > maxX[j] ? ix1 : maxX[j]) - (ix0 < minX[j] ? ix0 : minX[j]);
                long uy = (iy1 > maxY[j] ? iy1 : maxY[j]) - (iy0 < minY[j] ? iy0 : minY[j]);
                long uz = (iz1 > maxZ[j] ? iz1 : maxZ[j]) - (iz0 < minZ[j] ? iz0 : minZ[j]);
                long waste = ux * uy * uz - vi - vols[j];
                if (waste > worstWaste) { worstWaste = waste; seedA = i; seedB = j; }
            }
        }

        int otherId = AllocateNode(isLeaf);
        int otherPayload = _nodePayloads[otherId];
        int countA = 1, countB = 1;
        ref long cA = ref Unsafe.As<TCoordinate, long>(ref _coords[nodeId * _nodeCoordSpan]);
        ref long cB = ref Unsafe.As<TCoordinate, long>(ref _coords[otherId * _nodeCoordSpan]);

        long aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA], aMinZ = minZ[seedA], aMaxZ = maxZ[seedA], aVol = vols[seedA];
        Unsafe.Add(ref cA, 0) = aMinX; Unsafe.Add(ref cA, stride) = aMaxX; Unsafe.Add(ref cA, stride * 2) = aMinY; Unsafe.Add(ref cA, stride * 3) = aMaxY; Unsafe.Add(ref cA, stride * 4) = aMinZ; Unsafe.Add(ref cA, stride * 5) = aMaxZ;
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];

        long bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB], bMinZ = minZ[seedB], bMaxZ = maxZ[seedB], bVol = vols[seedB];
        Unsafe.Add(ref cB, 0) = bMinX; Unsafe.Add(ref cB, stride) = bMaxX; Unsafe.Add(ref cB, stride * 2) = bMinY; Unsafe.Add(ref cB, stride * 3) = bMaxY; Unsafe.Add(ref cB, stride * 4) = bMinZ; Unsafe.Add(ref cB, stride * 5) = bMaxZ;
        if (isLeaf) _values[otherPayload] = vals[seedB]; else _children[~otherPayload] = childIds[seedB];

        uint unassigned = ((1u << length) - 1u) & ~(1u << seedA) & ~(1u << seedB);
        int remaining = length - 2;

        while (remaining > 0)
        {
            if (countA + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    long x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                    nuint s = (nuint)countA;
                    Unsafe.Add(ref cA, s) = x0; Unsafe.Add(ref cA, stride + s) = x1; Unsafe.Add(ref cA, (stride * 2) + s) = y0; Unsafe.Add(ref cA, (stride * 3) + s) = y1; Unsafe.Add(ref cA, (stride * 4) + s) = z0; Unsafe.Add(ref cA, (stride * 5) + s) = z1;
                    if (isLeaf) _values[payload + countA] = vals[i]; else _children[~payload + countA] = childIds[i];
                    if (x0 < aMinX) aMinX = x0; if (x1 > aMaxX) aMaxX = x1; if (y0 < aMinY) aMinY = y0; if (y1 > aMaxY) aMaxY = y1; if (z0 < aMinZ) aMinZ = z0; if (z1 > aMaxZ) aMaxZ = z1;
                    countA++;
                }
                break;
            }
            if (countB + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    long x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                    nuint s = (nuint)countB;
                    Unsafe.Add(ref cB, s) = x0; Unsafe.Add(ref cB, stride + s) = x1; Unsafe.Add(ref cB, (stride * 2) + s) = y0; Unsafe.Add(ref cB, (stride * 3) + s) = y1; Unsafe.Add(ref cB, (stride * 4) + s) = z0; Unsafe.Add(ref cB, (stride * 5) + s) = z1;
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1; if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1; if (z0 < bMinZ) bMinZ = z0; if (z1 > bMaxZ) bMaxZ = z1;
                    countB++;
                }
                break;
            }

            int selected = -1;
            long greatestDiff = long.MinValue, enlA = 0, enlB = 0;
            uint mask = unassigned;
            while (mask != 0)
            {
                int i = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                long x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i], z0 = minZ[i], z1 = maxZ[i];
                long a = ((aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) * ((aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0)) * ((aMaxZ > z1 ? aMaxZ : z1) - (aMinZ < z0 ? aMinZ : z0)) - aVol;
                long b = ((bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) * ((bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0)) * ((bMaxZ > z1 ? bMaxZ : z1) - (bMinZ < z0 ? bMinZ : z0)) - bVol;
                long diff = a >= b ? a - b : b - a;
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aVol < bVol || (aVol == bVol && countA <= countB)));
            long sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected], sz0 = minZ[selected], sz1 = maxZ[selected];
            if (toA)
            {
                nuint s = (nuint)countA;
                Unsafe.Add(ref cA, s) = sx0; Unsafe.Add(ref cA, stride + s) = sx1; Unsafe.Add(ref cA, (stride * 2) + s) = sy0; Unsafe.Add(ref cA, (stride * 3) + s) = sy1; Unsafe.Add(ref cA, (stride * 4) + s) = sz0; Unsafe.Add(ref cA, (stride * 5) + s) = sz1;
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1; if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1; if (sz0 < aMinZ) aMinZ = sz0; if (sz1 > aMaxZ) aMaxZ = sz1;
                aVol = (aMaxX - aMinX) * (aMaxY - aMinY) * (aMaxZ - aMinZ);
                countA++;
            }
            else
            {
                nuint s = (nuint)countB;
                Unsafe.Add(ref cB, s) = sx0; Unsafe.Add(ref cB, stride + s) = sx1; Unsafe.Add(ref cB, (stride * 2) + s) = sy0; Unsafe.Add(ref cB, (stride * 3) + s) = sy1; Unsafe.Add(ref cB, (stride * 4) + s) = sz0; Unsafe.Add(ref cB, (stride * 5) + s) = sz1;
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1; if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1; if (sz0 < bMinZ) bMinZ = sz0; if (sz1 > bMaxZ) bMaxZ = sz1;
                bVol = (bMaxX - bMinX) * (bMaxY - bMinY) * (bMaxZ - bMinZ);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        Box<long> finalA = Box<long>.CreateUnchecked(aMinX, aMinY, aMinZ, aMaxX, aMaxY, aMaxZ);
        Box<long> finalB = Box<long>.CreateUnchecked(bMinX, bMinY, bMinZ, bMaxX, bMaxY, bMaxZ);
        _nodeBounds[nodeId] = Unsafe.As<Box<long>, Box<TCoordinate>>(ref finalA);
        _nodeBounds[otherId] = Unsafe.As<Box<long>, Box<TCoordinate>>(ref finalB);
        if (isLeaf && RuntimeHelpers.IsReferenceOrContainsReferences<T>() && countA < oldCount)
            Array.Clear(_values, payload + countA, oldCount - countA);
        return otherId;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SplitSlow(int nodeId, in Entry extra)
    {
        int payload = _nodePayloads[nodeId];
        bool isLeaf = payload >= 0;
        int oldCount = _nodeCounts[nodeId];
        int length = oldCount + 1;
        SplitEntryBuffer entriesBuffer = default;
        Span<Entry> entries = entriesBuffer;
        SplitAreaBuffer entryAreas = default;

        nuint stride = (nuint)_stride;
        ref TCoordinate srcC0 = ref _coords[nodeId * _nodeCoordSpan];
        for (int i = 0; i < oldCount; i++)
        {
            Box<TCoordinate> b = ReadSlot(ref srcC0, stride, (nuint)i);
            entries[i] = isLeaf
                ? new Entry(b, -1, _values[payload + i])
                : new Entry(b, _children[~payload + i], default!);
            entryAreas[i] = b.Area;
        }
        entries[oldCount] = extra;
        entryAreas[oldCount] = extra.Bounds.Area;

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

        int otherId = AllocateNode(isLeaf);
        _nodeCounts[nodeId] = 0;

        ulong unassignedLo = length < 64 ? (1UL << length) - 1UL : ulong.MaxValue;
        ulong unassignedHi = length > 64 ? (length < 128 ? (1UL << (length - 64)) - 1UL : ulong.MaxValue) : 0UL;
        bool unassigned128 = length == 129;

        AddEntry(nodeId, in entries[seedA]);
        AddEntry(otherId, in entries[seedB]);
        ClearBit(seedA, ref unassignedLo, ref unassignedHi, ref unassigned128);
        ClearBit(seedB, ref unassignedLo, ref unassignedHi, ref unassigned128);
        int remaining = length - 2;

        while (remaining > 0)
        {
            int countA = _nodeCounts[nodeId];
            int countB = _nodeCounts[otherId];
            if (countA + remaining == _minimum || countB + remaining == _minimum)
            {
                int target = countA + remaining == _minimum ? nodeId : otherId;
                ulong m = unassignedLo;
                while (m != 0)
                {
                    int i = BitOperations.TrailingZeroCount(m);
                    m &= m - 1;
                    AddEntry(target, in entries[i]);
                }
                m = unassignedHi;
                while (m != 0)
                {
                    int i = 64 + BitOperations.TrailingZeroCount(m);
                    m &= m - 1;
                    AddEntry(target, in entries[i]);
                }
                if (unassigned128) AddEntry(target, in entries[128]);
                break;
            }

            int selected = -1;
            SpatialMeasure<TCoordinate> greatestDifference = SpatialMeasure<TCoordinate>.NegativeInfinity;
            Box<TCoordinate> boundsA = _nodeBounds[nodeId], boundsB = _nodeBounds[otherId];
            SpatialMeasure<TCoordinate> areaA = boundsA.Area, areaB = boundsB.Area;
            SpatialMeasure<TCoordinate> enlargementA = SpatialMeasure<TCoordinate>.Zero, enlargementB = SpatialMeasure<TCoordinate>.Zero;
            ulong mask = unassignedLo;
            while (mask != 0)
            {
                int i = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                ref readonly Box<TCoordinate> eb = ref entries[i].Bounds;
                SpatialMeasure<TCoordinate> a = Enlargement(in boundsA, in eb, areaA);
                SpatialMeasure<TCoordinate> b = Enlargement(in boundsB, in eb, areaB);
                SpatialMeasure<TCoordinate> diff = SpatialMeasure<TCoordinate>.Abs(a - b);
                if (diff > greatestDifference) { greatestDifference = diff; selected = i; enlargementA = a; enlargementB = b; }
            }
            if (length > 64)
            {
                mask = unassignedHi;
                while (mask != 0)
                {
                    int i = 64 + BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;
                    ref readonly Box<TCoordinate> eb = ref entries[i].Bounds;
                    SpatialMeasure<TCoordinate> a = Enlargement(in boundsA, in eb, areaA);
                    SpatialMeasure<TCoordinate> b = Enlargement(in boundsB, in eb, areaB);
                    SpatialMeasure<TCoordinate> diff = SpatialMeasure<TCoordinate>.Abs(a - b);
                    if (diff > greatestDifference) { greatestDifference = diff; selected = i; enlargementA = a; enlargementB = b; }
                }
                if (unassigned128)
                {
                    ref readonly Box<TCoordinate> eb = ref entries[128].Bounds;
                    SpatialMeasure<TCoordinate> a = Enlargement(in boundsA, in eb, areaA);
                    SpatialMeasure<TCoordinate> b = Enlargement(in boundsB, in eb, areaB);
                    SpatialMeasure<TCoordinate> diff = SpatialMeasure<TCoordinate>.Abs(a - b);
                    if (diff > greatestDifference) { greatestDifference = diff; selected = 128; enlargementA = a; enlargementB = b; }
                }
            }

            int destination = enlargementA < enlargementB ? nodeId :
                enlargementB < enlargementA ? otherId :
                areaA < areaB ? nodeId :
                areaB < areaA ? otherId :
                countA <= countB ? nodeId : otherId;
            AddEntry(destination, in entries[selected]);
            ClearBit(selected, ref unassignedLo, ref unassignedHi, ref unassigned128);
            remaining--;
        }

        int newCountA = _nodeCounts[nodeId];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TCoordinate>() && newCountA < oldCount)
        {
            ref TCoordinate cA = ref _coords[nodeId * _nodeCoordSpan];
            for (int i = newCountA; i < oldCount; i++) ClearSlotRef(ref cA, stride, (nuint)i);
        }
        if (isLeaf && RuntimeHelpers.IsReferenceOrContainsReferences<T>() && newCountA < oldCount)
            Array.Clear(_values, payload + newCountA, oldCount - newCountA);

        return otherId;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ClearBit(int index, ref ulong lo, ref ulong hi, ref bool bit128)
    {
        if (index < 64) lo &= ~(1UL << index);
        else if (index < 128) hi &= ~(1UL << (index - 64));
        else bit128 = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static SpatialMeasure<TCoordinate> Enlargement(in Box<TCoordinate> current, in Box<TCoordinate> added, SpatialMeasure<TCoordinate> before)
    {
        SpatialMeasure<TCoordinate> after = Box<TCoordinate>.Union(current, added).Area;
        return after > before ? after - before : SpatialMeasure<TCoordinate>.Zero;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddEntry(int nodeId, in Entry entry)
    {
        int index = _nodeCounts[nodeId]++;
        WriteSlot(ref _coords[nodeId * _nodeCoordSpan], (nuint)_stride, (nuint)index, in entry.Bounds);
        int payload = _nodePayloads[nodeId];
        if (payload >= 0) _values[payload + index] = entry.Value;
        else _children[~payload + index] = entry.ChildId;
        _nodeBounds[nodeId] = index == 0 ? entry.Bounds : Box<TCoordinate>.Union(_nodeBounds[nodeId], entry.Bounds);
    }

    /// <summary>Returns whether any indexed entry intersects <paramref name="bounds"/> without allocating or reading values.</summary>
    public bool AnyIntersects(Box<TCoordinate> bounds)
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return false;
        Box<TCoordinate> rootBounds = _nodeBounds[root];
        if (!rootBounds.Intersects(bounds)) return false;
        if (bounds.Contains(rootBounds)) return true;
        return AnyIntersectsNode(root, in bounds);
    }

    private bool AnyIntersectsNode(int nodeId, in Box<TCoordinate> bounds)
    {
        int count = _nodeCounts[nodeId];
        if (count == 0) return false;
        int payload = _nodePayloads[nodeId];
        ref TCoordinate c0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_coords), (nuint)(nodeId * _nodeCoordSpan));

        if (_capacity <= 16 && _stride == 16)
        {
            uint hit = TestNodeIntersects16(ref c0, count, in bounds);
            if (hit == 0) return false;
            if (payload >= 0) return true;
            int childBase = ~payload;
            ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
            do
            {
                int bit = BitOperations.TrailingZeroCount(hit);
                hit &= hit - 1;
                if (AnyIntersectsNode(Unsafe.Add(ref childrenRef, (nuint)(childBase + bit)), in bounds))
                    return true;
            } while (hit != 0);
            return false;
        }

        nuint stride = (nuint)_stride;
        if (payload >= 0)
        {
            for (nuint i = 0; i < (nuint)count; i++)
                if (ReadSlot(ref c0, stride, i).Intersects(in bounds)) return true;
            return false;
        }
        int cb = ~payload;
        for (nuint i = 0; i < (nuint)count; i++)
            if (ReadSlot(ref c0, stride, i).Intersects(in bounds) && AnyIntersectsNode(_children[cb + (int)i], in bounds))
                return true;
        return false;
    }

    /// <summary>Counts indexed entries intersecting <paramref name="bounds"/> without reading values or allocating a result list.</summary>
    public int CountIntersections(Box<TCoordinate> bounds)
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return 0;
        Box<TCoordinate> rootBounds = _nodeBounds[root];
        if (!rootBounds.Intersects(bounds)) return 0;
        if (bounds.Contains(rootBounds)) return Count;
        return CountIntersectionsNode(root, in bounds);
    }

    private int CountSubtree(int nodeId)
    {
        if (_isPackedContiguous)
        {
            ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
            ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
            ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
            int left = nodeId, lp;
            while ((lp = Unsafe.Add(ref payloadsRef, (nuint)left)) < 0)
                left = Unsafe.Add(ref childrenRef, (nuint)(~lp));
            int right = nodeId, rp;
            while ((rp = Unsafe.Add(ref payloadsRef, (nuint)right)) < 0)
                right = Unsafe.Add(ref childrenRef, (nuint)(~rp + Unsafe.Add(ref countsRef, (nuint)right) - 1));
            return rp + Unsafe.Add(ref countsRef, (nuint)right) - lp;
        }
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        if (payload >= 0) return count;
        int total = 0;
        int cb = ~payload;
        for (int i = 0; i < count; i++) total += CountSubtree(_children[cb + i]);
        return total;
    }

    private int CountIntersectionsNode(int nodeId, in Box<TCoordinate> bounds)
    {
        int count = _nodeCounts[nodeId];
        if (count == 0) return 0;
        int payload = _nodePayloads[nodeId];
        ref TCoordinate c0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_coords), (nuint)(nodeId * _nodeCoordSpan));

        if (_capacity <= 16 && _stride == 16)
        {
            uint hit = TestNodeIntersects16(ref c0, count, in bounds);
            if (hit == 0) return 0;
            if (payload >= 0) return BitOperations.PopCount(hit);
            int childBase = ~payload;
            ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
            int found = 0;
            do
            {
                int bit = BitOperations.TrailingZeroCount(hit);
                hit &= hit - 1;
                int childId = Unsafe.Add(ref childrenRef, (nuint)(childBase + bit));
                found += bounds.Contains(ReadSlot(ref c0, 16, (nuint)bit))
                    ? CountSubtree(childId)
                    : CountIntersectionsNode(childId, in bounds);
            } while (hit != 0);
            return found;
        }

        nuint stride = (nuint)_stride;
        int total = 0;
        if (payload >= 0)
        {
            for (nuint i = 0; i < (nuint)count; i++)
                if (ReadSlot(ref c0, stride, i).Intersects(in bounds)) total++;
            return total;
        }
        int cb = ~payload;
        for (nuint i = 0; i < (nuint)count; i++)
        {
            Box<TCoordinate> slotBounds = ReadSlot(ref c0, stride, i);
            if (!slotBounds.Intersects(in bounds)) continue;
            int childId = _children[cb + (int)i];
            total += bounds.Contains(slotBounds) ? CountSubtree(childId) : CountIntersectionsNode(childId, in bounds);
        }
        return total;
    }

    /// <summary>Visits intersecting values with a zero-allocation struct visitor and returns the number of items visited.</summary>
    public int Search<TVisitor>(Box<TCoordinate> bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int visited = 0;
        SearchVisitorCore(in bounds, ref visitor, ref visited);
        return visited;
    }

    internal bool SearchVisitorCore<TVisitor>(in Box<TCoordinate> bounds, ref TVisitor visitor, ref int visited)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return true;
        Box<TCoordinate> rootBounds = _nodeBounds[root];
        if (!rootBounds.Intersects(bounds)) return true;
        if (bounds.Contains(rootBounds))
            return VisitSubtree(root, ref visitor, ref visited);
        return SearchVisitorNode(root, in bounds, ref visitor, ref visited);
    }

    private bool VisitSubtree<TVisitor>(int nodeId, ref TVisitor visitor, ref int visited)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        if (payload >= 0)
        {
            ref T valsRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
            for (nuint i = 0; i < (nuint)count; i++)
            {
                visited++;
                if (!visitor.Visit(Unsafe.Add(ref valsRef, i))) return false;
            }
            return true;
        }
        int cb = ~payload;
        for (int i = 0; i < count; i++)
            if (!VisitSubtree(_children[cb + i], ref visitor, ref visited)) return false;
        return true;
    }

    private bool SearchVisitorNode<TVisitor>(int nodeId, in Box<TCoordinate> bounds, ref TVisitor visitor, ref int visited)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int count = _nodeCounts[nodeId];
        if (count == 0) return true;
        int payload = _nodePayloads[nodeId];
        ref TCoordinate c0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_coords), (nuint)(nodeId * _nodeCoordSpan));

        if (_capacity <= 16 && _stride == 16)
        {
            uint hit = TestNodeIntersects16(ref c0, count, in bounds);
            if (hit == 0) return true;
            if (payload >= 0)
            {
                ref T valsRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
                do
                {
                    nuint bit = (nuint)BitOperations.TrailingZeroCount(hit);
                    hit &= hit - 1;
                    visited++;
                    if (!visitor.Visit(Unsafe.Add(ref valsRef, bit))) return false;
                } while (hit != 0);
                return true;
            }
            int childBase = ~payload;
            ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
            do
            {
                int bit = BitOperations.TrailingZeroCount(hit);
                hit &= hit - 1;
                if (!SearchVisitorNode(Unsafe.Add(ref childrenRef, (nuint)(childBase + bit)), in bounds, ref visitor, ref visited))
                    return false;
            } while (hit != 0);
            return true;
        }

        nuint stride = (nuint)_stride;
        if (payload >= 0)
        {
            ref T valsRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
            for (nuint i = 0; i < (nuint)count; i++)
            {
                if (!ReadSlot(ref c0, stride, i).Intersects(in bounds)) continue;
                visited++;
                if (!visitor.Visit(Unsafe.Add(ref valsRef, i))) return false;
            }
            return true;
        }
        int cb = ~payload;
        for (nuint i = 0; i < (nuint)count; i++)
        {
            if (!ReadSlot(ref c0, stride, i).Intersects(in bounds)) continue;
            if (!SearchVisitorNode(_children[cb + (int)i], in bounds, ref visitor, ref visited)) return false;
        }
        return true;
    }
}
