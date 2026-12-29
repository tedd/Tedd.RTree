using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>A mutable two-dimensional R-tree with incremental updates and packed bulk loading.</summary>
/// <remarks>Concurrent searches are safe while the tree is unchanged, provided each search owns its result list. Mutation during a search is not safe.</remarks>
public sealed class RTree2D<TCoordinate, T> : IMutableSpatialIndex<Rectangle2D<TCoordinate>, T>
    where TCoordinate : struct, INumber<TCoordinate>
{
    private struct Entry(Rectangle2D<TCoordinate> bounds, int childId, T value)
    {
        internal Rectangle2D<TCoordinate> Bounds = bounds;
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
    private readonly int _stride;        // SIMD-aligned per-plane slot count (16 for default capacity 16)
    private readonly int _nodeCoordSpan; // 4 * _stride contiguous coordinates per node in _coords[]

    // Flat node-local SoA layout (MEM-08/MEM-09/MEM-18):
    // Node id owns _coords[id*_nodeCoordSpan ..] laid out as 4 contiguous planes of length _stride:
    //   [0*_stride: MinX] [1*_stride: MaxX] [2*_stride: MinY] [3*_stride: MaxY]
    // _nodePayloads[id] >= 0: leaf slot base in _values[]; < 0: ~payload is branch slot base in _children[].
    private int[] _nodePayloads;
    private int[] _nodeCounts;
    private Rectangle2D<TCoordinate>[] _nodeBounds;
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
    public RTree2D(int maxEntries = 16)
    {
        if (maxEntries is < 4 or > 128)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));

        _capacity = maxEntries;
        _minimum = maxEntries / 2;
        _stride = ComputeStride(maxEntries);
        _nodeCoordSpan = _stride * 4;

        _nodePayloads = new int[4];
        _nodeCounts = new int[4];
        _nodeBounds = new Rectangle2D<TCoordinate>[4];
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

    internal Rectangle2D<TCoordinate> RootBounds => _nodeBounds[_root];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSlot(ref TCoordinate c0, nuint stride, nuint slot, in Rectangle2D<TCoordinate> r)
    {
        Unsafe.Add(ref c0, slot) = r.MinX;
        Unsafe.Add(ref c0, stride + slot) = r.MaxX;
        Unsafe.Add(ref c0, (stride * 2) + slot) = r.MinY;
        Unsafe.Add(ref c0, (stride * 3) + slot) = r.MaxY;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopySlot(ref TCoordinate c0, nuint stride, nuint dstSlot, nuint srcSlot)
    {
        Unsafe.Add(ref c0, dstSlot) = Unsafe.Add(ref c0, srcSlot);
        Unsafe.Add(ref c0, stride + dstSlot) = Unsafe.Add(ref c0, stride + srcSlot);
        Unsafe.Add(ref c0, (stride * 2) + dstSlot) = Unsafe.Add(ref c0, (stride * 2) + srcSlot);
        Unsafe.Add(ref c0, (stride * 3) + dstSlot) = Unsafe.Add(ref c0, (stride * 3) + srcSlot);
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
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Rectangle2D<TCoordinate> ReadSlot(ref TCoordinate c0, nuint stride, nuint slot) =>
        Rectangle2D<TCoordinate>.CreateUnchecked(
            Unsafe.Add(ref c0, slot),
            Unsafe.Add(ref c0, (stride * 2) + slot),
            Unsafe.Add(ref c0, stride + slot),
            Unsafe.Add(ref c0, (stride * 3) + slot));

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

    /// <summary>Inserts an item. Duplicate items and rectangles are permitted.</summary>
    public void Insert(Rectangle2D<TCoordinate> bounds, T item)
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
    public bool Remove(Rectangle2D<TCoordinate> bounds, T item)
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
    public bool Update(Rectangle2D<TCoordinate> oldBounds, T item, Rectangle2D<TCoordinate> newBounds)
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
    private int TryUpdateInPlace(int nodeId, in Rectangle2D<TCoordinate> oldBounds, T item, in Rectangle2D<TCoordinate> newBounds)
    {
        int payload = _nodePayloads[nodeId];
        int count = _nodeCounts[nodeId];
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_coords), (nuint)(nodeId * _nodeCoordSpan));

        if (payload >= 0)
        {
            ref T vals = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
            for (nuint i = 0; i < (nuint)count; i++)
            {
                if (ReadSlot(ref c0, stride, i) != oldBounds ||
                    !EqualityComparer<T>.Default.Equals(Unsafe.Add(ref vals, i), item)) continue;
                if (oldBounds == newBounds) return 1;
                Rectangle2D<TCoordinate> nodeBounds = _nodeBounds[nodeId];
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
        for (nuint i = 0; i < (nuint)count; i++)
        {
            Rectangle2D<TCoordinate> childBox = ReadSlot(ref c0, stride, i);
            if (!childBox.Contains(oldBounds)) continue;
            int childId = Unsafe.Add(ref children, i);
            int status = TryUpdateInPlace(childId, in oldBounds, item, in newBounds);
            if (status < 0) continue;
            if (status > 0)
            {
                Rectangle2D<TCoordinate> newChildBounds = _nodeBounds[childId];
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
    private static bool TouchesBoundary(in Rectangle2D<TCoordinate> inner, in Rectangle2D<TCoordinate> outer) =>
        inner.MinX == outer.MinX || inner.MinY == outer.MinY ||
        inner.MaxX == outer.MaxX || inner.MaxY == outer.MaxY;

    /// <summary>Builds a packed tree from a batch. The tree must be empty; later individual updates are allowed.</summary>
    /// <remarks>Uses Hilbert ordering and bottom-up packing. Input order is not modified.</remarks>
    public void BulkLoad(IReadOnlyList<SpatialEntry2D<TCoordinate, T>> items)
        => BulkLoadCore(items, null);

    /// <summary>Builds a packed tree using caller-owned reusable scratch arrays.</summary>
    /// <remarks>The tree must be empty. Do not use the workspace concurrently with another bulk load.</remarks>
    public void BulkLoad(IReadOnlyList<SpatialEntry2D<TCoordinate, T>> items, BulkLoadWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        BulkLoadCore(items, workspace);
    }

    private void BulkLoadCore(IReadOnlyList<SpatialEntry2D<TCoordinate, T>> items, BulkLoadWorkspace? workspace)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (Count != 0)
            throw new InvalidOperationException("Bulk loading requires an empty tree.");
        int itemCount = items.Count;
        if (itemCount == 0)
            return;

        SpatialEntry2D<TCoordinate, T>[]? sourceArray = items as SpatialEntry2D<TCoordinate, T>[];
        ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> source;
        if (sourceArray is not null)
        {
            source = sourceArray;
        }
        else if (items is List<SpatialEntry2D<TCoordinate, T>> list)
        {
            source = CollectionsMarshal.AsSpan(list);
        }
        else
        {
            sourceArray = new SpatialEntry2D<TCoordinate, T>[itemCount];
            for (int i = 0; i < sourceArray.Length; i++) sourceArray[i] = items[i];
            source = sourceArray;
        }

        BulkLoadPacked(source, sourceArray, workspace);
    }

    private void BulkLoadPacked(ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> source, SpatialEntry2D<TCoordinate, T>[]? sourceArray, BulkLoadWorkspace? workspace)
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
                ? new Rectangle2D<TCoordinate>[totalNodes]
                : GC.AllocateUninitializedArray<Rectangle2D<TCoordinate>>(totalNodes);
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
                Rectangle2D<TCoordinate> extent = SpatialKeyEncoding.UnionAll2D(source);
                SpatialKeyEncoding.FillKeys2D(source, keys, in extent);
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
        public RTree2D<TCoordinate, T> Tree = null!;
        public SpatialEntry2D<TCoordinate, T>[] Source = null!;
        public uint[] Keys = null!;
        public int[] Order = null!;
        public ulong[] Packed = null!;
        public int[] WorkerHists = null!;
        public int[] BucketStarts = null!;
        public Rectangle2D<TCoordinate>[] Partials = null!;
        public int[] LevelStarts = null!;
        public int[] LevelCounts = null!;
        public int Levels;
        public int Count;
        public int MaxBucketSize;
        public Rectangle2D<TCoordinate> Extent;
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

            Partials[workerId * 4] = SpatialKeyEncoding.UnionAll2D(Source.AsSpan(start, len));
            Barrier.SignalAndWait(workerCount, ref localSense);

            if (workerId == 0)
            {
                Rectangle2D<TCoordinate> ext = Partials[0];
                for (int w = 1; w < workerCount; w++)
                    ext = Rectangle2D<TCoordinate>.Union(ext, Partials[w * 4]);
                Extent = ext;
            }
            Barrier.SignalAndWait(workerCount, ref localSense);

            SpatialKeyEncoding.FillKeysAndTopByteHist2D(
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
        SpatialEntry2D<TCoordinate, T>[] source, uint[] keys, int[] order,
        ReadOnlySpan<int> levelStartsSpan, ReadOnlySpan<int> levelCountsSpan, int itemCount, int workers)
    {
        ulong[] packed = ArrayPool<ulong>.Shared.Rent(itemCount);
        int[] workerHists = ArrayPool<int>.Shared.Rent(workers * 256);
        int[] bucketStarts = ArrayPool<int>.Shared.Rent(257);
        Rectangle2D<TCoordinate>[] partials = ArrayPool<Rectangle2D<TCoordinate>>.Shared.Rent(workers * 4);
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
            ArrayPool<Rectangle2D<TCoordinate>>.Shared.Return(partials);
            ArrayPool<int>.Shared.Return(lStarts);
            ArrayPool<int>.Shared.Return(lCounts);
        }
    }

    private void PackLeafRange(ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> source, ReadOnlySpan<int> order, int itemCount, int nodeStart, int nodeEnd)
    {
        int capacity = _capacity;
        nuint stride = (nuint)_stride;
        nuint span = (nuint)_nodeCoordSpan;
        ref SpatialEntry2D<TCoordinate, T> srcRef = ref MemoryMarshal.GetReference(source);
        ref int orderRef = ref MemoryMarshal.GetReference(order);
        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref Rectangle2D<TCoordinate> boundsRef = ref MemoryMarshal.GetArrayDataReference(_nodeBounds);
        ref TCoordinate coordsRef = ref MemoryMarshal.GetArrayDataReference(_coords);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);

        for (int node = nodeStart; node < nodeEnd; node++)
        {
            int itemStart = node * capacity;
            int nodeCount = Math.Min(capacity, itemCount - itemStart);
            ref TCoordinate c0 = ref Unsafe.Add(ref coordsRef, (nuint)node * span);
            ref readonly SpatialEntry2D<TCoordinate, T> first = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, (nuint)itemStart));
            Rectangle2D<TCoordinate> bounds = first.Bounds;
            WriteSlot(ref c0, stride, 0, in bounds);
            Unsafe.Add(ref valsRef, (nuint)itemStart) = first.Item;

            for (int j = 1; j < nodeCount; j++)
            {
                ref readonly SpatialEntry2D<TCoordinate, T> e = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, (nuint)(itemStart + j)));
                Rectangle2D<TCoordinate> b = e.Bounds;
                WriteSlot(ref c0, stride, (nuint)j, in b);
                Unsafe.Add(ref valsRef, (nuint)(itemStart + j)) = e.Item;
                bounds = Rectangle2D<TCoordinate>.Union(bounds, b);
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
        ref Rectangle2D<TCoordinate> boundsRef = ref MemoryMarshal.GetArrayDataReference(_nodeBounds);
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
            Rectangle2D<TCoordinate> bounds = Unsafe.Add(ref boundsRef, (nuint)firstChildId);
            WriteSlot(ref c0, stride, 0, in bounds);
            Unsafe.Add(ref childrenRef, (nuint)branchBase) = firstChildId;

            for (int j = 1; j < childCount; j++)
            {
                int cid = firstChildId + j;
                Rectangle2D<TCoordinate> cb = Unsafe.Add(ref boundsRef, (nuint)cid);
                WriteSlot(ref c0, stride, (nuint)j, in cb);
                Unsafe.Add(ref childrenRef, (nuint)(branchBase + j)) = cid;
                bounds = Rectangle2D<TCoordinate>.Union(bounds, cb);
            }

            nuint nuNode = (nuint)nodeId;
            Unsafe.Add(ref countsRef, nuNode) = childCount;
            Unsafe.Add(ref payloadsRef, nuNode) = ~branchBase;
            Unsafe.Add(ref boundsRef, nuNode) = bounds;
        }
    }

    /// <summary>Appends intersecting items to <paramref name="results"/> and returns the number appended.</summary>
    public int Search(Rectangle2D<TCoordinate> bounds, List<T> results)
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
    internal bool TrySearchOptimistic16(in Rectangle2D<TCoordinate> bounds, List<T> results, out int foundCount)
    {
        if (_capacity > 16 || _stride != 16)
        {
            foundCount = 0;
            return false;
        }

        int root = Volatile.Read(ref _root);
        int[] payloads = Volatile.Read(ref _nodePayloads);
        int[] counts = Volatile.Read(ref _nodeCounts);
        Rectangle2D<TCoordinate>[] nodeBounds = Volatile.Read(ref _nodeBounds);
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

        Rectangle2D<TCoordinate> rb = nodeBounds[root];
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
        nuint coordNodes = (nuint)coords.Length >> 6; // stride=16 => 64 coords/node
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
                : TestNodeIntersects16(ref Unsafe.Add(ref coordsRef, nodeId << 6), count, in bounds);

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
    private static uint TestNodeIntersects16(ref TCoordinate c0, int count, in Rectangle2D<TCoordinate> bounds)
    {
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int))
            return TestNodeIntersects16Int(ref Unsafe.As<TCoordinate, int>(ref c0), count, in Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref Unsafe.AsRef(in bounds)));
        if (Avx.IsSupported && typeof(TCoordinate) == typeof(float))
            return TestNodeIntersects16Float(ref Unsafe.As<TCoordinate, float>(ref c0), count, in Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref Unsafe.AsRef(in bounds)));
        if (Avx.IsSupported && typeof(TCoordinate) == typeof(double))
            return TestNodeIntersects16Double(ref Unsafe.As<TCoordinate, double>(ref c0), count, in Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref Unsafe.AsRef(in bounds)));
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(long))
            return TestNodeIntersects16Long(ref Unsafe.As<TCoordinate, long>(ref c0), count, in Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref Unsafe.AsRef(in bounds)));
        uint sm = 0;
        for (nuint i = 0; i < (nuint)count; i++)
            if (ReadSlot(ref c0, 16, i).Intersects(in bounds)) sm |= 1u << (int)i;
        return sm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16Int(ref int c0, int count, in Rectangle2D<int> q)
    {
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var fail0 = Avx2.Or(
            Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 0), vqMaxX), Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 16))),
            Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 32), vqMaxY), Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 48))));
        uint hit = (~(uint)Avx.MoveMask(fail0.AsSingle())) & 0xFFu;
        if (count > 8)
        {
            var fail1 = Avx2.Or(
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 8), vqMaxX), Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 24))),
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 40), vqMaxY), Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 56))));
            hit |= ((~(uint)Avx.MoveMask(fail1.AsSingle())) & 0xFFu) << 8;
        }
        return hit & ((1u << count) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16Float(ref float c0, int count, in Rectangle2D<float> q)
    {
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        var hit0 = Avx.And(
            Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 0)), Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 16))),
            Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 32)), Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 48))));
        uint hit = (uint)Avx.MoveMask(hit0);
        if (count > 8)
        {
            var hit1 = Avx.And(
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 8)), Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 24))),
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 40)), Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 56))));
            hit |= (uint)Avx.MoveMask(hit1) << 8;
        }
        return hit & ((1u << count) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16Double(ref double c0, int count, in Rectangle2D<double> q)
    {
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        uint hit = 0;
        for (nuint off = 0; off < (nuint)count; off += 4)
        {
            var h = Avx.And(
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, off)), Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 16 + off))),
                Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 32 + off)), Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 48 + off))));
            hit |= (uint)Avx.MoveMask(h) << (int)off;
        }
        return hit & ((1u << count) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestNodeIntersects16Long(ref long c0, int count, in Rectangle2D<long> q)
    {
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        uint hit = 0;
        for (nuint off = 0; off < (nuint)count; off += 4)
        {
            var fail = Avx2.Or(
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, off), vqMaxX), Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 16 + off))),
                Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 32 + off), vqMaxY), Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 48 + off))));
            hit |= ((~(uint)Avx.MoveMask(fail.AsDouble())) & 0xFu) << (int)off;
        }
        return hit & ((1u << count) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SearchCore(in Rectangle2D<TCoordinate> bounds, List<T> results)
    {
        int root = _root;
        if (_nodeCounts[root] == 0)
            return 0;
        Rectangle2D<TCoordinate> rootBounds = _nodeBounds[root];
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

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterative16Int(int root, in Rectangle2D<TCoordinate> bounds, List<T> results)
    {
        Rectangle2D<int> q = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref Unsafe.AsRef(in bounds));
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        bool canContain = q.MaxX > q.MinX && q.MaxY > q.MinY;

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
            ref int c0 = ref Unsafe.Add(ref coordsRef, nodeId << 6); // 4 * 16 = 64 ints

            var sepX0 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 0), vqMaxX),
                                Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 16)));
            var sepY0 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 32), vqMaxY),
                                Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 48)));
            uint hit = (~(uint)Avx.MoveMask(Avx2.Or(sepX0, sepY0).AsSingle())) & 0xFFu;

            if (count > 8)
            {
                var sepX1 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 8), vqMaxX),
                                    Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 24)));
                var sepY1 = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 40), vqMaxY),
                                    Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 56)));
                hit |= ((~(uint)Avx.MoveMask(Avx2.Or(sepX1, sepY1).AsSingle())) & 0xFFu) << 8;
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
                        uint contained = (~(uint)Avx.MoveMask(Avx2.Or(ncX0, ncY0).AsSingle())) & 0xFFu;
                        if (count > 8)
                        {
                            var ncX1 = Avx2.Or(Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 8)),
                                               Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 24), vqMaxX));
                            var ncY1 = Avx2.Or(Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 40)),
                                               Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 56), vqMaxY));
                            contained |= ((~(uint)Avx.MoveMask(Avx2.Or(ncX1, ncY1).AsSingle())) & 0xFFu) << 8;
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
    private int SearchIterative16Float(int root, in Rectangle2D<TCoordinate> bounds, List<T> results)
    {
        Rectangle2D<float> q = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref Unsafe.AsRef(in bounds));
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        bool canContain = q.MaxX > q.MinX && q.MaxY > q.MinY;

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
            ref float c0 = ref Unsafe.Add(ref coordsRef, nodeId << 6);

            var hitX0 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 0)),
                                Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 16)));
            var hitY0 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 32)),
                                Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 48)));
            uint hit = (uint)Avx.MoveMask(Avx.And(hitX0, hitY0));

            if (count > 8)
            {
                var hitX1 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 8)),
                                    Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 24)));
                var hitY1 = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 40)),
                                    Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 56)));
                hit |= (uint)Avx.MoveMask(Avx.And(hitX1, hitY1)) << 8;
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
                        uint contained = (uint)Avx.MoveMask(Avx.And(cX0, cY0));
                        if (count > 8)
                        {
                            var cX1 = Avx.And(Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 8)),
                                              Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, 24)));
                            var cY1 = Avx.And(Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 40)),
                                              Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 56)));
                            contained |= (uint)Avx.MoveMask(Avx.And(cX1, cY1)) << 8;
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
    private int SearchIterative16Double(int root, in Rectangle2D<TCoordinate> bounds, List<T> results)
    {
        Rectangle2D<double> q = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref Unsafe.AsRef(in bounds));
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        bool canContain = q.MaxX > q.MinX && q.MaxY > q.MinY;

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
            ref double c0 = ref Unsafe.Add(ref coordsRef, nodeId << 6);
            uint hit = 0;
            for (nuint off = 0; off < (nuint)count; off += 4)
            {
                var hitX = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref c0, off)),
                                   Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref c0, 16 + off)));
                var hitY = Avx.And(Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref c0, 32 + off)),
                                   Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref c0, 48 + off)));
                hit |= (uint)Avx.MoveMask(Avx.And(hitX, hitY)) << (int)off;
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
                            contained |= (uint)Avx.MoveMask(Avx.And(cX, cY)) << (int)off;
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
    private int SearchIterative16Long(int root, in Rectangle2D<TCoordinate> bounds, List<T> results)
    {
        Rectangle2D<long> q = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref Unsafe.AsRef(in bounds));
        var vqMinX = Vector256.Create(q.MinX); var vqMaxX = Vector256.Create(q.MaxX);
        var vqMinY = Vector256.Create(q.MinY); var vqMaxY = Vector256.Create(q.MaxY);
        bool canContain = q.MaxX > q.MinX && q.MaxY > q.MinY;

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
            ref long c0 = ref Unsafe.Add(ref coordsRef, nodeId << 6);
            uint hit = 0;
            for (nuint off = 0; off < (nuint)count; off += 4)
            {
                var sepX = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, off), vqMaxX),
                                   Avx2.CompareGreaterThan(vqMinX, Vector256.LoadUnsafe(ref c0, 16 + off)));
                var sepY = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref c0, 32 + off), vqMaxY),
                                   Avx2.CompareGreaterThan(vqMinY, Vector256.LoadUnsafe(ref c0, 48 + off)));
                uint laneHit = (~(uint)Avx.MoveMask(Avx2.Or(sepX, sepY).AsDouble())) & 0xFu;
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
                            uint laneCont = (~(uint)Avx.MoveMask(Avx2.Or(ncX, ncY).AsDouble())) & 0xFu;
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
    private int SearchIterativeGeneric(int root, in Rectangle2D<TCoordinate> bounds, List<T> results)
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
            ulong maskLo = 0, maskHi = 0;
            for (int i = 0; i < count; i++)
            {
                if (ReadSlot(ref c0, stride, (nuint)i).Intersects(in bounds))
                {
                    if (i < 64) maskLo |= 1UL << i;
                    else maskHi |= 1UL << (i - 64);
                }
            }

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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchDeepFallback(int nodeId, in Rectangle2D<TCoordinate> bounds, List<T> results)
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
                Rectangle2D<TCoordinate> r = ReadSlot(ref c0, stride, (nuint)i);
                if (r.Intersects(bounds))
                {
                    int cid = _children[childBase + i];
                    found += bounds.Contains(r) ? CollectValues(cid, results) : SearchDeepFallback(cid, in bounds, results);
                }
            }
        }
        return found;
    }

    private readonly struct RTree2DBatchRunner(RTree2D<TCoordinate, T> tree) : SearchBatchExecutor.ISearchRunner<Rectangle2D<TCoordinate>, T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int SearchOne(in Rectangle2D<TCoordinate> bounds, List<T> results) => tree.SearchCore(in bounds, results);
    }

    /// <summary>Appends matches for each query to its result list and writes the appended counts.</summary>
    /// <returns>The total number of matches appended across all queries.</returns>
    public long SearchBatch(ReadOnlySpan<Rectangle2D<TCoordinate>> queries, ReadOnlySpan<List<T>> results, Span<int> counts) =>
        SearchBatchExecutor.Execute(new RTree2DBatchRunner(this), queries, results, counts);

    /// <summary>Returns a new list containing items whose bounds intersect <paramref name="bounds"/>.</summary>
    public List<T> Search(Rectangle2D<TCoordinate> bounds)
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
        _nodeBounds = new Rectangle2D<TCoordinate>[4];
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

    private bool RemoveNode(int nodeId, in Rectangle2D<TCoordinate> bounds, T item, List<Entry> reinserts)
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
                Rectangle2D<int> ob = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref Unsafe.AsRef(in bounds));
                ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
                ref T vals = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
                var vMinX = Vector256.Create(ob.MinX); var vMaxX = Vector256.Create(ob.MaxX);
                var vMinY = Vector256.Create(ob.MinY); var vMaxY = Vector256.Create(ob.MaxY);
                for (int off = 0; off < count; off += 8)
                {
                    nuint u = (nuint)off;
                    var eqX = Avx2.And(Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, u), vMinX),
                                       Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, stride + u), vMaxX));
                    var eqY = Avx2.And(Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 2) + u), vMinY),
                                       Avx2.CompareEqual(Vector256.LoadUnsafe(ref ic0, (stride * 3) + u), vMaxY));
                    uint m = (uint)Avx.MoveMask(Avx2.And(eqX, eqY).AsSingle());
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
            Rectangle2D<int> ob = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref Unsafe.AsRef(in bounds));
            ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref _coords[coordBase]);
            var vMinX = Vector256.Create(ob.MinX); var vMaxX = Vector256.Create(ob.MaxX);
            var vMinY = Vector256.Create(ob.MinY); var vMaxY = Vector256.Create(ob.MaxY);
            for (int off = 0; off < count; off += 8)
            {
                nuint u = (nuint)off;
                var failX = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, u), vMinX),
                                    Avx2.CompareGreaterThan(vMaxX, Vector256.LoadUnsafe(ref ic0, stride + u)));
                var failY = Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, (stride * 2) + u), vMinY),
                                    Avx2.CompareGreaterThan(vMaxY, Vector256.LoadUnsafe(ref ic0, (stride * 3) + u)));
                uint m = (~(uint)Avx.MoveMask(Avx2.Or(failX, failY).AsSingle())) & 0xFFu;
                int rem = count - off;
                if (rem < 8) m &= (1u << rem) - 1u;
                while (m != 0)
                {
                    int slot = off + BitOperations.TrailingZeroCount(m);
                    m &= m - 1;
                    int childId = _children[childBase + slot];
                    Rectangle2D<TCoordinate> oldChildBounds = ReadSlot(ref _coords[coordBase], stride, (nuint)slot);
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
                        Rectangle2D<TCoordinate> newChildBounds = _nodeBounds[childId];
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
            Rectangle2D<TCoordinate> oldChildBounds = ReadSlot(ref _coords[coordBase], stride, (nuint)i);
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
                Rectangle2D<TCoordinate> newChildBounds = _nodeBounds[childId];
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
            for (nuint off = 8; off < last; off += 8)
            {
                vMinX = Avx2.Min(vMinX, Vector256.LoadUnsafe(ref ic0, off));
                vMaxX = Avx2.Max(vMaxX, Vector256.LoadUnsafe(ref ic0, stride + off));
                vMinY = Avx2.Min(vMinY, Vector256.LoadUnsafe(ref ic0, (stride * 2) + off));
                vMaxY = Avx2.Max(vMaxY, Vector256.LoadUnsafe(ref ic0, (stride * 3) + off));
            }
            if (last > 0)
            {
                vMinX = Avx2.Min(vMinX, Vector256.LoadUnsafe(ref ic0, last));
                vMaxX = Avx2.Max(vMaxX, Vector256.LoadUnsafe(ref ic0, stride + last));
                vMinY = Avx2.Min(vMinY, Vector256.LoadUnsafe(ref ic0, (stride * 2) + last));
                vMaxY = Avx2.Max(vMaxY, Vector256.LoadUnsafe(ref ic0, (stride * 3) + last));
            }
            Rectangle2D<int> r = Rectangle2D<int>.CreateUnchecked(
                HorizontalMinInt(vMinX), HorizontalMinInt(vMinY),
                HorizontalMaxInt(vMaxX), HorizontalMaxInt(vMaxY));
            _nodeBounds[nodeId] = Unsafe.As<Rectangle2D<int>, Rectangle2D<TCoordinate>>(ref r);
            return;
        }

        TCoordinate minX = Unsafe.Add(ref c0, 0);
        TCoordinate maxX = Unsafe.Add(ref c0, stride);
        TCoordinate minY = Unsafe.Add(ref c0, stride * 2);
        TCoordinate maxY = Unsafe.Add(ref c0, stride * 3);
        for (nuint i = 1; i < (nuint)count; i++)
        {
            minX = TCoordinate.Min(minX, Unsafe.Add(ref c0, i));
            maxX = TCoordinate.Max(maxX, Unsafe.Add(ref c0, stride + i));
            minY = TCoordinate.Min(minY, Unsafe.Add(ref c0, (stride * 2) + i));
            maxY = TCoordinate.Max(maxY, Unsafe.Add(ref c0, (stride * 3) + i));
        }
        _nodeBounds[nodeId] = Rectangle2D<TCoordinate>.CreateUnchecked(minX, minY, maxX, maxY);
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

        Rectangle2D<TCoordinate> updatedChildBounds = _nodeBounds[childId];
        WriteSlot(ref _coords[nodeId * _nodeCoordSpan], (nuint)_stride, (nuint)selected, in updatedChildBounds);
        _nodeBounds[nodeId] = Rectangle2D<TCoordinate>.Union(_nodeBounds[nodeId], updatedChildBounds);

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

    private int ChooseSubtree(int nodeId, in Rectangle2D<TCoordinate> bounds)
    {
        int count = _nodeCounts[nodeId];
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref _coords[nodeId * _nodeCoordSpan];

        if (typeof(TCoordinate) == typeof(int))
        {
            Rectangle2D<int> q = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref Unsafe.AsRef(in bounds));
            ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
            int qMinX = q.MinX, qMaxX = q.MaxX, qMinY = q.MinY, qMaxY = q.MaxY;
            int best = 0;
            ulong bestEnl = ulong.MaxValue, bestArea = ulong.MaxValue;
            // In 2D int, (2^32 - 1) * (2^32 - 1) <= ulong.MaxValue ALWAYS -> 100% exact without range guard!
            for (nuint i = 0; i < (nuint)count; i++)
            {
                int x0 = Unsafe.Add(ref ic0, i), x1 = Unsafe.Add(ref ic0, stride + i);
                int y0 = Unsafe.Add(ref ic0, (stride * 2) + i), y1 = Unsafe.Add(ref ic0, (stride * 3) + i);
                ulong area = (ulong)((long)x1 - x0) * (ulong)((long)y1 - y0);
                ulong ux = (ulong)((long)(x1 > qMaxX ? x1 : qMaxX) - (x0 < qMinX ? x0 : qMinX));
                ulong uy = (ulong)((long)(y1 > qMaxY ? y1 : qMaxY) - (y0 < qMinY ? y0 : qMinY));
                ulong enl = ux * uy - area;
                if (enl < bestEnl || (enl == bestEnl && area < bestArea)) { best = (int)i; bestEnl = enl; bestArea = area; }
            }
            return best;
        }
        if (typeof(TCoordinate) == typeof(double))
        {
            Rectangle2D<double> q = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref Unsafe.AsRef(in bounds));
            ref double dc0 = ref Unsafe.As<TCoordinate, double>(ref c0);
            int best = 0;
            double bestEnl = double.PositiveInfinity, bestArea = double.PositiveInfinity;
            for (nuint i = 0; i < (nuint)count; i++)
            {
                double x0 = Unsafe.Add(ref dc0, i), x1 = Unsafe.Add(ref dc0, stride + i);
                double y0 = Unsafe.Add(ref dc0, (stride * 2) + i), y1 = Unsafe.Add(ref dc0, (stride * 3) + i);
                double area = (x1 - x0) * (y1 - y0);
                if (!double.IsFinite(area)) area = double.MaxValue;
                double uArea = ((x1 > q.MaxX ? x1 : q.MaxX) - (x0 < q.MinX ? x0 : q.MinX)) *
                               ((y1 > q.MaxY ? y1 : q.MaxY) - (y0 < q.MinY ? y0 : q.MinY));
                if (!double.IsFinite(uArea)) uArea = double.MaxValue;
                double enl = uArea > area ? uArea - area : 0.0;
                if (enl < bestEnl || (enl == bestEnl && area < bestArea)) { best = (int)i; bestEnl = enl; bestArea = area; }
            }
            return best;
        }
        if (typeof(TCoordinate) == typeof(float))
        {
            Rectangle2D<float> q = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref Unsafe.AsRef(in bounds));
            ref float fc0 = ref Unsafe.As<TCoordinate, float>(ref c0);
            double qMinX = q.MinX, qMaxX = q.MaxX, qMinY = q.MinY, qMaxY = q.MaxY;
            int best = 0;
            double bestEnl = double.PositiveInfinity, bestArea = double.PositiveInfinity;
            for (nuint i = 0; i < (nuint)count; i++)
            {
                double x0 = Unsafe.Add(ref fc0, i), x1 = Unsafe.Add(ref fc0, stride + i);
                double y0 = Unsafe.Add(ref fc0, (stride * 2) + i), y1 = Unsafe.Add(ref fc0, (stride * 3) + i);
                double area = (x1 - x0) * (y1 - y0);
                if (!double.IsFinite(area)) area = double.MaxValue;
                double uArea = ((x1 > qMaxX ? x1 : qMaxX) - (x0 < qMinX ? x0 : qMinX)) *
                               ((y1 > qMaxY ? y1 : qMaxY) - (y0 < qMinY ? y0 : qMinY));
                if (!double.IsFinite(uArea)) uArea = double.MaxValue;
                double enl = uArea > area ? uArea - area : 0.0;
                if (enl < bestEnl || (enl == bestEnl && area < bestArea)) { best = (int)i; bestEnl = enl; bestArea = area; }
            }
            return best;
        }
        if (typeof(TCoordinate) == typeof(long))
        {
            Rectangle2D<long> q = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref Unsafe.AsRef(in bounds));
            Rectangle2D<long> nb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref _nodeBounds[nodeId]);
            ulong udx = unchecked((ulong)(Math.Max(nb.MaxX, q.MaxX) - Math.Min(nb.MinX, q.MinX)));
            ulong udy = unchecked((ulong)(Math.Max(nb.MaxY, q.MaxY) - Math.Min(nb.MinY, q.MinY)));
            if ((udx | udy) <= 0xFFFFFFFFUL)
            {
                ref long lc0 = ref Unsafe.As<TCoordinate, long>(ref c0);
                long qMinX = q.MinX, qMaxX = q.MaxX, qMinY = q.MinY, qMaxY = q.MaxY;
                int best = 0;
                ulong bestEnl = ulong.MaxValue, bestArea = ulong.MaxValue;
                for (nuint i = 0; i < (nuint)count; i++)
                {
                    long x0 = Unsafe.Add(ref lc0, i), x1 = Unsafe.Add(ref lc0, stride + i);
                    long y0 = Unsafe.Add(ref lc0, (stride * 2) + i), y1 = Unsafe.Add(ref lc0, (stride * 3) + i);
                    ulong area = unchecked((ulong)(x1 - x0)) * unchecked((ulong)(y1 - y0));
                    ulong ux = unchecked((ulong)((x1 > qMaxX ? x1 : qMaxX) - (x0 < qMinX ? x0 : qMinX)));
                    ulong uy = unchecked((ulong)((y1 > qMaxY ? y1 : qMaxY) - (y0 < qMinY ? y0 : qMinY)));
                    ulong enl = ux * uy - area;
                    if (enl < bestEnl || (enl == bestEnl && area < bestArea)) { best = (int)i; bestEnl = enl; bestArea = area; }
                }
                return best;
            }
        }

        return ChooseSubtreeSlow(nodeId, in bounds);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int ChooseSubtreeSlow(int nodeId, in Rectangle2D<TCoordinate> bounds)
    {
        int count = _nodeCounts[nodeId];
        nuint stride = (nuint)_stride;
        ref TCoordinate c0 = ref _coords[nodeId * _nodeCoordSpan];
        int best = 0;
        SpatialMeasure<TCoordinate> bestEnlargement = SpatialMeasure<TCoordinate>.PositiveInfinity;
        SpatialMeasure<TCoordinate> bestArea = SpatialMeasure<TCoordinate>.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            Rectangle2D<TCoordinate> current = ReadSlot(ref c0, stride, (nuint)i);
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
                Rectangle2D<int> nb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref _nodeBounds[nodeId]);
                Rectangle2D<int> eb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref Unsafe.AsRef(in extra.Bounds));
                ulong udx = (ulong)((long)Math.Max(nb.MaxX, eb.MaxX) - Math.Min(nb.MinX, eb.MinX));
                ulong udy = (ulong)((long)Math.Max(nb.MaxY, eb.MaxY) - Math.Min(nb.MinY, eb.MinY));
                if ((udx | udy) <= 0x3FFFFFFFUL)
                    return SplitInt32Fast17(nodeId, in extra);
            }
            else if (typeof(TCoordinate) == typeof(double))
            {
                Rectangle2D<double> nb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref _nodeBounds[nodeId]);
                Rectangle2D<double> eb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref Unsafe.AsRef(in extra.Bounds));
                double udx = Math.Max(nb.MaxX, eb.MaxX) - Math.Min(nb.MinX, eb.MinX);
                double udy = Math.Max(nb.MaxY, eb.MaxY) - Math.Min(nb.MinY, eb.MinY);
                if (double.IsFinite(udx * udy))
                    return SplitDoubleFast17(nodeId, in extra);
            }
            else if (typeof(TCoordinate) == typeof(float))
            {
                Rectangle2D<float> nb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref _nodeBounds[nodeId]);
                Rectangle2D<float> eb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref Unsafe.AsRef(in extra.Bounds));
                double udx = (double)Math.Max(nb.MaxX, eb.MaxX) - Math.Min(nb.MinX, eb.MinX);
                double udy = (double)Math.Max(nb.MaxY, eb.MaxY) - Math.Min(nb.MinY, eb.MinY);
                if (double.IsFinite(udx * udy))
                    return SplitFloatFast17(nodeId, in extra);
            }
            else if (typeof(TCoordinate) == typeof(long))
            {
                Rectangle2D<long> nb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref _nodeBounds[nodeId]);
                Rectangle2D<long> eb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref Unsafe.AsRef(in extra.Bounds));
                ulong udx = unchecked((ulong)(Math.Max(nb.MaxX, eb.MaxX) - Math.Min(nb.MinX, eb.MinX)));
                ulong udy = unchecked((ulong)(Math.Max(nb.MaxY, eb.MaxY) - Math.Min(nb.MinY, eb.MinY)));
                if ((udx | udy) <= 0x3FFFFFFFUL)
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
        Span<long> areas = stackalloc long[17];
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
            int x0 = Unsafe.Add(ref srcC0, u), x1 = Unsafe.Add(ref srcC0, stride + u);
            int y0 = Unsafe.Add(ref srcC0, (stride * 2) + u), y1 = Unsafe.Add(ref srcC0, (stride * 3) + u);
            minX[i] = x0; maxX[i] = x1; minY[i] = y0; maxY[i] = y1;
            areas[i] = (long)(uint)(x1 - x0) * (uint)(y1 - y0);
            if (isLeaf) vals[i] = _values[payload + i];
            else childIds[i] = _children[~payload + i];
        }

        Rectangle2D<int> eb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref Unsafe.AsRef(in extra.Bounds));
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX;
        minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY;
        areas[oldCount] = (long)(uint)(eb.MaxX - eb.MinX) * (uint)(eb.MaxY - eb.MinY);
        if (isLeaf) vals[oldCount] = extra.Value;
        else childIds[oldCount] = extra.ChildId;

        int seedA = 0, seedB = 1;
        long worstWaste = long.MinValue;
        for (int i = 0; i < length - 1; i++)
        {
            int ix0 = minX[i], ix1 = maxX[i], iy0 = minY[i], iy1 = maxY[i];
            long ai = areas[i];
            for (int j = i + 1; j < length; j++)
            {
                long ux = (uint)((ix1 > maxX[j] ? ix1 : maxX[j]) - (ix0 < minX[j] ? ix0 : minX[j]));
                long uy = (uint)((iy1 > maxY[j] ? iy1 : maxY[j]) - (iy0 < minY[j] ? iy0 : minY[j]));
                long waste = ux * uy - ai - areas[j];
                if (waste > worstWaste) { worstWaste = waste; seedA = i; seedB = j; }
            }
        }

        int otherId = AllocateNode(isLeaf);
        int otherPayload = _nodePayloads[otherId];
        int countA = 1, countB = 1;
        ref int cA = ref Unsafe.As<TCoordinate, int>(ref _coords[nodeId * _nodeCoordSpan]);
        ref int cB = ref Unsafe.As<TCoordinate, int>(ref _coords[otherId * _nodeCoordSpan]);

        int aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA];
        long aArea = areas[seedA];
        WriteSlotInt(ref cA, stride, 0, aMinX, aMaxX, aMinY, aMaxY);
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];

        int bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB];
        long bArea = areas[seedB];
        WriteSlotInt(ref cB, stride, 0, bMinX, bMaxX, bMinY, bMaxY);
        if (isLeaf) _values[otherPayload] = vals[seedB]; else _children[~otherPayload] = childIds[seedB];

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
                    int x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    WriteSlotInt(ref cA, stride, (nuint)countA, x0, x1, y0, y1);
                    if (isLeaf) _values[payload + countA] = vals[i]; else _children[~payload + countA] = childIds[i];
                    if (x0 < aMinX) aMinX = x0; if (x1 > aMaxX) aMaxX = x1;
                    if (y0 < aMinY) aMinY = y0; if (y1 > aMaxY) aMaxY = y1;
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
                    int x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    WriteSlotInt(ref cB, stride, (nuint)countB, x0, x1, y0, y1);
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1;
                    if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1;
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
                int x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                long a = (long)(uint)((aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) *
                         (uint)((aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0)) - aArea;
                long b = (long)(uint)((bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) *
                         (uint)((bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0)) - bArea;
                long diff = a >= b ? a - b : b - a;
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aArea < bArea || (aArea == bArea && countA <= countB)));
            int sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected];
            if (toA)
            {
                WriteSlotInt(ref cA, stride, (nuint)countA, sx0, sx1, sy0, sy1);
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1;
                if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1;
                aArea = (long)(uint)(aMaxX - aMinX) * (uint)(aMaxY - aMinY);
                countA++;
            }
            else
            {
                WriteSlotInt(ref cB, stride, (nuint)countB, sx0, sx1, sy0, sy1);
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1;
                if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1;
                bArea = (long)(uint)(bMaxX - bMinX) * (uint)(bMaxY - bMinY);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        Rectangle2D<int> finalA = Rectangle2D<int>.CreateUnchecked(aMinX, aMinY, aMaxX, aMaxY);
        Rectangle2D<int> finalB = Rectangle2D<int>.CreateUnchecked(bMinX, bMinY, bMaxX, bMaxY);
        _nodeBounds[nodeId] = Unsafe.As<Rectangle2D<int>, Rectangle2D<TCoordinate>>(ref finalA);
        _nodeBounds[otherId] = Unsafe.As<Rectangle2D<int>, Rectangle2D<TCoordinate>>(ref finalB);

        if (isLeaf && RuntimeHelpers.IsReferenceOrContainsReferences<T>() && countA < oldCount)
            Array.Clear(_values, payload + countA, oldCount - countA);

        return otherId;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSlotInt(ref int c0, nuint stride, nuint slot, int x0, int x1, int y0, int y1)
    {
        Unsafe.Add(ref c0, slot) = x0;
        Unsafe.Add(ref c0, stride + slot) = x1;
        Unsafe.Add(ref c0, (stride * 2) + slot) = y0;
        Unsafe.Add(ref c0, (stride * 3) + slot) = y1;
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SplitDoubleFast17(int nodeId, in Entry extra)
    {
        int payload = _nodePayloads[nodeId];
        bool isLeaf = payload >= 0;
        int oldCount = _nodeCounts[nodeId];
        int length = oldCount + 1;

        Span<double> minX = stackalloc double[17];
        Span<double> maxX = stackalloc double[17];
        Span<double> minY = stackalloc double[17];
        Span<double> maxY = stackalloc double[17];
        Span<double> areas = stackalloc double[17];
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
            minX[i] = x0; maxX[i] = x1; minY[i] = y0; maxY[i] = y1;
            areas[i] = (x1 - x0) * (y1 - y0);
            if (isLeaf) vals[i] = _values[payload + i]; else childIds[i] = _children[~payload + i];
        }

        Rectangle2D<double> eb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref Unsafe.AsRef(in extra.Bounds));
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX; minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY;
        areas[oldCount] = (eb.MaxX - eb.MinX) * (eb.MaxY - eb.MinY);
        if (isLeaf) vals[oldCount] = extra.Value; else childIds[oldCount] = extra.ChildId;

        int seedA = 0, seedB = 1;
        double worstWaste = double.NegativeInfinity;
        for (int i = 0; i < length - 1; i++)
        {
            double ix0 = minX[i], ix1 = maxX[i], iy0 = minY[i], iy1 = maxY[i], ai = areas[i];
            for (int j = i + 1; j < length; j++)
            {
                double ux = (ix1 > maxX[j] ? ix1 : maxX[j]) - (ix0 < minX[j] ? ix0 : minX[j]);
                double uy = (iy1 > maxY[j] ? iy1 : maxY[j]) - (iy0 < minY[j] ? iy0 : minY[j]);
                double waste = ux * uy - ai - areas[j];
                if (waste > worstWaste) { worstWaste = waste; seedA = i; seedB = j; }
            }
        }

        int otherId = AllocateNode(isLeaf);
        int otherPayload = _nodePayloads[otherId];
        int countA = 1, countB = 1;
        ref double cA = ref Unsafe.As<TCoordinate, double>(ref _coords[nodeId * _nodeCoordSpan]);
        ref double cB = ref Unsafe.As<TCoordinate, double>(ref _coords[otherId * _nodeCoordSpan]);

        double aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA], aArea = areas[seedA];
        Unsafe.Add(ref cA, 0) = aMinX; Unsafe.Add(ref cA, stride) = aMaxX; Unsafe.Add(ref cA, stride * 2) = aMinY; Unsafe.Add(ref cA, stride * 3) = aMaxY;
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];

        double bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB], bArea = areas[seedB];
        Unsafe.Add(ref cB, 0) = bMinX; Unsafe.Add(ref cB, stride) = bMaxX; Unsafe.Add(ref cB, stride * 2) = bMinY; Unsafe.Add(ref cB, stride * 3) = bMaxY;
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
                    double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    nuint s = (nuint)countA;
                    Unsafe.Add(ref cA, s) = x0; Unsafe.Add(ref cA, stride + s) = x1; Unsafe.Add(ref cA, (stride * 2) + s) = y0; Unsafe.Add(ref cA, (stride * 3) + s) = y1;
                    if (isLeaf) _values[payload + countA] = vals[i]; else _children[~payload + countA] = childIds[i];
                    if (x0 < aMinX) aMinX = x0; if (x1 > aMaxX) aMaxX = x1; if (y0 < aMinY) aMinY = y0; if (y1 > aMaxY) aMaxY = y1;
                    countA++;
                }
                break;
            }
            if (countB + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    nuint s = (nuint)countB;
                    Unsafe.Add(ref cB, s) = x0; Unsafe.Add(ref cB, stride + s) = x1; Unsafe.Add(ref cB, (stride * 2) + s) = y0; Unsafe.Add(ref cB, (stride * 3) + s) = y1;
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1; if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1;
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
                double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                double a = ((aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) * ((aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0)) - aArea;
                if (a < 0) a = 0;
                double b = ((bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) * ((bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0)) - bArea;
                if (b < 0) b = 0;
                double diff = Math.Abs(a - b);
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aArea < bArea || (aArea == bArea && countA <= countB)));
            double sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected];
            if (toA)
            {
                nuint s = (nuint)countA;
                Unsafe.Add(ref cA, s) = sx0; Unsafe.Add(ref cA, stride + s) = sx1; Unsafe.Add(ref cA, (stride * 2) + s) = sy0; Unsafe.Add(ref cA, (stride * 3) + s) = sy1;
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1; if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1;
                aArea = (aMaxX - aMinX) * (aMaxY - aMinY);
                countA++;
            }
            else
            {
                nuint s = (nuint)countB;
                Unsafe.Add(ref cB, s) = sx0; Unsafe.Add(ref cB, stride + s) = sx1; Unsafe.Add(ref cB, (stride * 2) + s) = sy0; Unsafe.Add(ref cB, (stride * 3) + s) = sy1;
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1; if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1;
                bArea = (bMaxX - bMinX) * (bMaxY - bMinY);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        Rectangle2D<double> finalA = Rectangle2D<double>.CreateUnchecked(aMinX, aMinY, aMaxX, aMaxY);
        Rectangle2D<double> finalB = Rectangle2D<double>.CreateUnchecked(bMinX, bMinY, bMaxX, bMaxY);
        _nodeBounds[nodeId] = Unsafe.As<Rectangle2D<double>, Rectangle2D<TCoordinate>>(ref finalA);
        _nodeBounds[otherId] = Unsafe.As<Rectangle2D<double>, Rectangle2D<TCoordinate>>(ref finalB);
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

        Span<float> minX = stackalloc float[17];
        Span<float> maxX = stackalloc float[17];
        Span<float> minY = stackalloc float[17];
        Span<float> maxY = stackalloc float[17];
        Span<double> areas = stackalloc double[17];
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
            minX[i] = x0; maxX[i] = x1; minY[i] = y0; maxY[i] = y1;
            areas[i] = ((double)x1 - x0) * ((double)y1 - y0);
            if (isLeaf) vals[i] = _values[payload + i]; else childIds[i] = _children[~payload + i];
        }

        Rectangle2D<float> eb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref Unsafe.AsRef(in extra.Bounds));
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX; minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY;
        areas[oldCount] = ((double)eb.MaxX - eb.MinX) * ((double)eb.MaxY - eb.MinY);
        if (isLeaf) vals[oldCount] = extra.Value; else childIds[oldCount] = extra.ChildId;

        int seedA = 0, seedB = 1;
        double worstWaste = double.NegativeInfinity;
        for (int i = 0; i < length - 1; i++)
        {
            float ix0 = minX[i], ix1 = maxX[i], iy0 = minY[i], iy1 = maxY[i];
            double ai = areas[i];
            for (int j = i + 1; j < length; j++)
            {
                double ux = (double)(ix1 > maxX[j] ? ix1 : maxX[j]) - (ix0 < minX[j] ? ix0 : minX[j]);
                double uy = (double)(iy1 > maxY[j] ? iy1 : maxY[j]) - (iy0 < minY[j] ? iy0 : minY[j]);
                double waste = ux * uy - ai - areas[j];
                if (waste > worstWaste) { worstWaste = waste; seedA = i; seedB = j; }
            }
        }

        int otherId = AllocateNode(isLeaf);
        int otherPayload = _nodePayloads[otherId];
        int countA = 1, countB = 1;
        ref float cA = ref Unsafe.As<TCoordinate, float>(ref _coords[nodeId * _nodeCoordSpan]);
        ref float cB = ref Unsafe.As<TCoordinate, float>(ref _coords[otherId * _nodeCoordSpan]);

        float aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA];
        double aArea = areas[seedA];
        Unsafe.Add(ref cA, 0) = aMinX; Unsafe.Add(ref cA, stride) = aMaxX; Unsafe.Add(ref cA, stride * 2) = aMinY; Unsafe.Add(ref cA, stride * 3) = aMaxY;
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];

        float bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB];
        double bArea = areas[seedB];
        Unsafe.Add(ref cB, 0) = bMinX; Unsafe.Add(ref cB, stride) = bMaxX; Unsafe.Add(ref cB, stride * 2) = bMinY; Unsafe.Add(ref cB, stride * 3) = bMaxY;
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
                    float x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    nuint s = (nuint)countA;
                    Unsafe.Add(ref cA, s) = x0; Unsafe.Add(ref cA, stride + s) = x1; Unsafe.Add(ref cA, (stride * 2) + s) = y0; Unsafe.Add(ref cA, (stride * 3) + s) = y1;
                    if (isLeaf) _values[payload + countA] = vals[i]; else _children[~payload + countA] = childIds[i];
                    if (x0 < aMinX) aMinX = x0; if (x1 > aMaxX) aMaxX = x1; if (y0 < aMinY) aMinY = y0; if (y1 > aMaxY) aMaxY = y1;
                    countA++;
                }
                break;
            }
            if (countB + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    float x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    nuint s = (nuint)countB;
                    Unsafe.Add(ref cB, s) = x0; Unsafe.Add(ref cB, stride + s) = x1; Unsafe.Add(ref cB, (stride * 2) + s) = y0; Unsafe.Add(ref cB, (stride * 3) + s) = y1;
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1; if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1;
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
                float x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                double a = ((double)(aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) * ((double)(aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0)) - aArea;
                if (a < 0) a = 0;
                double b = ((double)(bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) * ((double)(bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0)) - bArea;
                if (b < 0) b = 0;
                double diff = Math.Abs(a - b);
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aArea < bArea || (aArea == bArea && countA <= countB)));
            float sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected];
            if (toA)
            {
                nuint s = (nuint)countA;
                Unsafe.Add(ref cA, s) = sx0; Unsafe.Add(ref cA, stride + s) = sx1; Unsafe.Add(ref cA, (stride * 2) + s) = sy0; Unsafe.Add(ref cA, (stride * 3) + s) = sy1;
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1; if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1;
                aArea = ((double)aMaxX - aMinX) * ((double)aMaxY - aMinY);
                countA++;
            }
            else
            {
                nuint s = (nuint)countB;
                Unsafe.Add(ref cB, s) = sx0; Unsafe.Add(ref cB, stride + s) = sx1; Unsafe.Add(ref cB, (stride * 2) + s) = sy0; Unsafe.Add(ref cB, (stride * 3) + s) = sy1;
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1; if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1;
                bArea = ((double)bMaxX - bMinX) * ((double)bMaxY - bMinY);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        Rectangle2D<float> finalA = Rectangle2D<float>.CreateUnchecked(aMinX, aMinY, aMaxX, aMaxY);
        Rectangle2D<float> finalB = Rectangle2D<float>.CreateUnchecked(bMinX, bMinY, bMaxX, bMaxY);
        _nodeBounds[nodeId] = Unsafe.As<Rectangle2D<float>, Rectangle2D<TCoordinate>>(ref finalA);
        _nodeBounds[otherId] = Unsafe.As<Rectangle2D<float>, Rectangle2D<TCoordinate>>(ref finalB);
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

        Span<long> minX = stackalloc long[17];
        Span<long> maxX = stackalloc long[17];
        Span<long> minY = stackalloc long[17];
        Span<long> maxY = stackalloc long[17];
        Span<long> areas = stackalloc long[17];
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
            minX[i] = x0; maxX[i] = x1; minY[i] = y0; maxY[i] = y1;
            areas[i] = (x1 - x0) * (y1 - y0);
            if (isLeaf) vals[i] = _values[payload + i]; else childIds[i] = _children[~payload + i];
        }

        Rectangle2D<long> eb = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref Unsafe.AsRef(in extra.Bounds));
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX; minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY;
        areas[oldCount] = (eb.MaxX - eb.MinX) * (eb.MaxY - eb.MinY);
        if (isLeaf) vals[oldCount] = extra.Value; else childIds[oldCount] = extra.ChildId;

        int seedA = 0, seedB = 1;
        long worstWaste = long.MinValue;
        for (int i = 0; i < length - 1; i++)
        {
            long ix0 = minX[i], ix1 = maxX[i], iy0 = minY[i], iy1 = maxY[i], ai = areas[i];
            for (int j = i + 1; j < length; j++)
            {
                long ux = (ix1 > maxX[j] ? ix1 : maxX[j]) - (ix0 < minX[j] ? ix0 : minX[j]);
                long uy = (iy1 > maxY[j] ? iy1 : maxY[j]) - (iy0 < minY[j] ? iy0 : minY[j]);
                long waste = ux * uy - ai - areas[j];
                if (waste > worstWaste) { worstWaste = waste; seedA = i; seedB = j; }
            }
        }

        int otherId = AllocateNode(isLeaf);
        int otherPayload = _nodePayloads[otherId];
        int countA = 1, countB = 1;
        ref long cA = ref Unsafe.As<TCoordinate, long>(ref _coords[nodeId * _nodeCoordSpan]);
        ref long cB = ref Unsafe.As<TCoordinate, long>(ref _coords[otherId * _nodeCoordSpan]);

        long aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA], aArea = areas[seedA];
        Unsafe.Add(ref cA, 0) = aMinX; Unsafe.Add(ref cA, stride) = aMaxX; Unsafe.Add(ref cA, stride * 2) = aMinY; Unsafe.Add(ref cA, stride * 3) = aMaxY;
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];

        long bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB], bArea = areas[seedB];
        Unsafe.Add(ref cB, 0) = bMinX; Unsafe.Add(ref cB, stride) = bMaxX; Unsafe.Add(ref cB, stride * 2) = bMinY; Unsafe.Add(ref cB, stride * 3) = bMaxY;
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
                    long x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    nuint s = (nuint)countA;
                    Unsafe.Add(ref cA, s) = x0; Unsafe.Add(ref cA, stride + s) = x1; Unsafe.Add(ref cA, (stride * 2) + s) = y0; Unsafe.Add(ref cA, (stride * 3) + s) = y1;
                    if (isLeaf) _values[payload + countA] = vals[i]; else _children[~payload + countA] = childIds[i];
                    if (x0 < aMinX) aMinX = x0; if (x1 > aMaxX) aMaxX = x1; if (y0 < aMinY) aMinY = y0; if (y1 > aMaxY) aMaxY = y1;
                    countA++;
                }
                break;
            }
            if (countB + remaining == _minimum)
            {
                while (unassigned != 0)
                {
                    int i = BitOperations.TrailingZeroCount(unassigned); unassigned &= unassigned - 1;
                    long x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    nuint s = (nuint)countB;
                    Unsafe.Add(ref cB, s) = x0; Unsafe.Add(ref cB, stride + s) = x1; Unsafe.Add(ref cB, (stride * 2) + s) = y0; Unsafe.Add(ref cB, (stride * 3) + s) = y1;
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1; if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1;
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
                long x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                long a = ((aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) * ((aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0)) - aArea;
                long b = ((bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) * ((bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0)) - bArea;
                long diff = a >= b ? a - b : b - a;
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aArea < bArea || (aArea == bArea && countA <= countB)));
            long sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected];
            if (toA)
            {
                nuint s = (nuint)countA;
                Unsafe.Add(ref cA, s) = sx0; Unsafe.Add(ref cA, stride + s) = sx1; Unsafe.Add(ref cA, (stride * 2) + s) = sy0; Unsafe.Add(ref cA, (stride * 3) + s) = sy1;
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1; if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1;
                aArea = (aMaxX - aMinX) * (aMaxY - aMinY);
                countA++;
            }
            else
            {
                nuint s = (nuint)countB;
                Unsafe.Add(ref cB, s) = sx0; Unsafe.Add(ref cB, stride + s) = sx1; Unsafe.Add(ref cB, (stride * 2) + s) = sy0; Unsafe.Add(ref cB, (stride * 3) + s) = sy1;
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1; if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1;
                bArea = (bMaxX - bMinX) * (bMaxY - bMinY);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        Rectangle2D<long> finalA = Rectangle2D<long>.CreateUnchecked(aMinX, aMinY, aMaxX, aMaxY);
        Rectangle2D<long> finalB = Rectangle2D<long>.CreateUnchecked(bMinX, bMinY, bMaxX, bMaxY);
        _nodeBounds[nodeId] = Unsafe.As<Rectangle2D<long>, Rectangle2D<TCoordinate>>(ref finalA);
        _nodeBounds[otherId] = Unsafe.As<Rectangle2D<long>, Rectangle2D<TCoordinate>>(ref finalB);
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
            Rectangle2D<TCoordinate> r = ReadSlot(ref srcC0, stride, (nuint)i);
            entries[i] = isLeaf
                ? new Entry(r, -1, _values[payload + i])
                : new Entry(r, _children[~payload + i], default!);
            entryAreas[i] = r.Area;
        }
        entries[oldCount] = extra;
        entryAreas[oldCount] = extra.Bounds.Area;

        int seedA = 0, seedB = 1;
        SpatialMeasure<TCoordinate> worstWaste = SpatialMeasure<TCoordinate>.NegativeInfinity;
        for (int i = 0; i < length - 1; i++)
        {
            for (int j = i + 1; j < length; j++)
            {
                SpatialMeasure<TCoordinate> waste = Rectangle2D<TCoordinate>.Union(entries[i].Bounds, entries[j].Bounds).Area -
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
            Rectangle2D<TCoordinate> boundsA = _nodeBounds[nodeId], boundsB = _nodeBounds[otherId];
            SpatialMeasure<TCoordinate> areaA = boundsA.Area, areaB = boundsB.Area;
            SpatialMeasure<TCoordinate> enlargementA = SpatialMeasure<TCoordinate>.Zero, enlargementB = SpatialMeasure<TCoordinate>.Zero;
            ulong mask = unassignedLo;
            while (mask != 0)
            {
                int i = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                ref readonly Rectangle2D<TCoordinate> eb = ref entries[i].Bounds;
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
                    ref readonly Rectangle2D<TCoordinate> eb = ref entries[i].Bounds;
                    SpatialMeasure<TCoordinate> a = Enlargement(in boundsA, in eb, areaA);
                    SpatialMeasure<TCoordinate> b = Enlargement(in boundsB, in eb, areaB);
                    SpatialMeasure<TCoordinate> diff = SpatialMeasure<TCoordinate>.Abs(a - b);
                    if (diff > greatestDifference) { greatestDifference = diff; selected = i; enlargementA = a; enlargementB = b; }
                }
                if (unassigned128)
                {
                    ref readonly Rectangle2D<TCoordinate> eb = ref entries[128].Bounds;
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
    private static SpatialMeasure<TCoordinate> Enlargement(in Rectangle2D<TCoordinate> current, in Rectangle2D<TCoordinate> added, SpatialMeasure<TCoordinate> before)
    {
        SpatialMeasure<TCoordinate> after = Rectangle2D<TCoordinate>.Union(current, added).Area;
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
        _nodeBounds[nodeId] = index == 0 ? entry.Bounds : Rectangle2D<TCoordinate>.Union(_nodeBounds[nodeId], entry.Bounds);
    }

    /// <summary>Returns whether any indexed entry intersects <paramref name="bounds"/> without allocating or reading values.</summary>
    public bool AnyIntersects(Rectangle2D<TCoordinate> bounds)
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return false;
        Rectangle2D<TCoordinate> rootBounds = _nodeBounds[root];
        if (!rootBounds.Intersects(bounds)) return false;
        if (bounds.Contains(rootBounds)) return true;
        return AnyIntersectsNode(root, in bounds);
    }

    private bool AnyIntersectsNode(int nodeId, in Rectangle2D<TCoordinate> bounds)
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
    public int CountIntersections(Rectangle2D<TCoordinate> bounds)
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return 0;
        Rectangle2D<TCoordinate> rootBounds = _nodeBounds[root];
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

    private int CountIntersectionsNode(int nodeId, in Rectangle2D<TCoordinate> bounds)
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
            Rectangle2D<TCoordinate> slotBounds = ReadSlot(ref c0, stride, i);
            if (!slotBounds.Intersects(in bounds)) continue;
            int childId = _children[cb + (int)i];
            total += bounds.Contains(slotBounds) ? CountSubtree(childId) : CountIntersectionsNode(childId, in bounds);
        }
        return total;
    }

    /// <summary>Visits intersecting values with a zero-allocation struct visitor and returns the number of items visited.</summary>
    public int Search<TVisitor>(Rectangle2D<TCoordinate> bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int visited = 0;
        SearchVisitorCore(in bounds, ref visitor, ref visited);
        return visited;
    }

    internal bool SearchVisitorCore<TVisitor>(in Rectangle2D<TCoordinate> bounds, ref TVisitor visitor, ref int visited)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return true;
        Rectangle2D<TCoordinate> rootBounds = _nodeBounds[root];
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

    private bool SearchVisitorNode<TVisitor>(int nodeId, in Rectangle2D<TCoordinate> bounds, ref TVisitor visitor, ref int visited)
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
