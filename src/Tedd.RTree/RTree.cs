using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>A mutable two-dimensional R-tree with incremental updates and packed bulk loading.</summary>
/// <remarks>Concurrent searches are safe while the tree is unchanged, provided each search owns its result list. Mutation during a search is not safe.</remarks>
public sealed class RTree<T> : IMutableSpatialIndex<Rectangle, T>
{
    private struct Entry(Rectangle bounds, int childId, T value)
    {
        internal Rectangle Bounds = bounds;
        internal int ChildId = childId;
        internal T Value = value;
    }

    [InlineArray(129)]
    private struct SplitEntryBuffer { private Entry _element0; }

    [InlineArray(32)]
    internal struct OptimisticBuffer { private T _0; }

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
    private readonly int _blocksPerNode;

    // Hot/cold split (MEM-08): SearchIterative16 reads ONLY _nodePayloads (4 B/node = 16 nodes/cache line)
    // and _blocks (AoSoA BoxBlock4); _nodeBounds and _nodeCounts are untouched during inner search traversal.
    // _nodePayloads[id] >= 0: leaf slot base in _values[]; < 0: ~payload is branch slot base in _children[].
    private int[] _nodePayloads;
    private int[] _nodeCounts;
    private Rectangle[] _nodeBounds;
    private BoxBlock4[] _blocks;
    private T[] _values;
    private int[] _children;
    private int _nodeCount;
    private int _leafPayloadUsed;
    private int _branchPayloadUsed;
    private int _root;

    private Stack<int>? _freeNodes;
    private Stack<int>? _freeLeafPayloads;
    private Stack<int>? _freeBranchPayloads;
    private List<Entry>? _reinsertScratch;

    /// <param name="maxEntries">Maximum entries per node, from 4 to 128.</param>
    public RTree(int maxEntries = 16)
    {
        if (maxEntries is < 4 or > 128)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));

        _capacity = maxEntries;
        _minimum = maxEntries / 2;
        _blocksPerNode = (maxEntries + 3) >> 2;

        _nodePayloads = new int[4];
        _nodeCounts = new int[4];
        _nodeBounds = new Rectangle[4];
        _blocks = new BoxBlock4[4 * _blocksPerNode];
        _values = new T[4 * _capacity];
        _children = [];
        InitEmptyRoot();
    }

    private void InitEmptyRoot()
    {
        _nodeCount = 1;
        _leafPayloadUsed = _capacity;
        _branchPayloadUsed = 0;
        _root = 0;
        _nodePayloads[0] = 0;
        _nodeCounts[0] = 0;
        _nodeBounds[0] = default;
        for (int b = 0; b < _blocksPerNode; b++)
            BoxBlock4.FillEmpty(ref _blocks[b]);
        _freeNodes?.Clear();
        _freeLeafPayloads?.Clear();
        _freeBranchPayloads?.Clear();
    }

    /// <summary>Number of indexed items.</summary>
    public int Count { get; private set; }

    internal Rectangle RootBounds => _nodeBounds[_root];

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
                Array.Resize(ref _blocks, newCap * _blocksPerNode);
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
        int blockBase = id * _blocksPerNode;
        for (int b = 0; b < _blocksPerNode; b++)
            BoxBlock4.FillEmpty(ref _blocks[blockBase + b]);
        return id;
    }

    private void FreeNode(int id)
    {
        int payload = _nodePayloads[id];
        int count = _nodeCounts[id];
        _nodeCounts[id] = 0;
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
    public void Insert(Rectangle bounds, T item)
    {
        InsertEntry(new Entry(bounds, -1, item));
        Count++;
    }

    private void InsertEntry(in Entry entry)
    {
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
    public bool Remove(Rectangle bounds, T item)
    {
        if (Count == 0 || !_nodeBounds[_root].Contains(bounds)) return false;
        List<Entry> reinserts = _reinsertScratch ??= [];
        try
        {
            if (!RemoveNode(_root, in bounds, item, reinserts)) return false;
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
    public bool Update(Rectangle oldBounds, T item, Rectangle newBounds)
    {
        if (Count == 0 || !_nodeBounds[_root].Contains(oldBounds)) return false;
        int status = Avx.IsSupported
            ? TryUpdateInPlaceAvx(_root, in oldBounds, item, in newBounds,
                Vector256.Create(oldBounds.MinX), Vector256.Create(oldBounds.MaxX),
                Vector256.Create(oldBounds.MinY), Vector256.Create(oldBounds.MaxY))
            : TryUpdateInPlaceScalar(_root, in oldBounds, item, in newBounds);
        if (status > 0) return true;
        if (status < 0) return false;
        if (!Remove(oldBounds, item)) return false;
        Insert(newBounds, item);
        return true;
    }

    // Returns 1 if updated in place, 0 if found but outside leaf bounds (fallback to remove+insert), -1 if not found.
    private int TryUpdateInPlaceAvx(
        int nodeId, in Rectangle oldBounds, T item, in Rectangle newBounds,
        Vector256<double> vMinX, Vector256<double> vMaxX, Vector256<double> vMinY, Vector256<double> vMaxY)
    {
        int payload = _nodePayloads[nodeId];
        int count = _nodeCounts[nodeId];
        int blockBase = nodeId * _blocksPerNode;
        ref BoxBlock4 b0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_blocks), (nuint)blockBase);

        if (payload >= 0)
        {
            int blocks = (count + 3) >> 2;
            ref T vals = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
            for (int b = 0; b < blocks; b++)
            {
                uint eqMask = BoxBlock4.TestEqualsBlock4Avx(ref Unsafe.Add(ref b0, (nuint)b), vMinX, vMaxX, vMinY, vMaxY);
                while (eqMask != 0)
                {
                    int lane = BitOperations.TrailingZeroCount(eqMask);
                    eqMask &= eqMask - 1;
                    int slot = (b << 2) + lane;
                    if (!EqualityComparer<T>.Default.Equals(Unsafe.Add(ref vals, (nuint)slot), item)) continue;
                    if (oldBounds == newBounds) return 1;
                    Rectangle nodeBounds = _nodeBounds[nodeId];
                    if (!nodeBounds.Contains(newBounds)) return 0;
                    BoxBlock4.SetLane(ref b0, (nuint)slot, in newBounds);
                    if (TouchesBoundary(oldBounds, nodeBounds))
                        _nodeBounds[nodeId] = BoxBlock4.UnionBlocksRect(ref b0, 0, blocks);
                    return 1;
                }
            }
            return -1;
        }

        int childBlocks = (count + 3) >> 2;
        int childBase = ~payload;
        ref int children = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_children), (nuint)childBase);
        for (int b = 0; b < childBlocks; b++)
        {
            uint cMask = BoxBlock4.TestContainsBlock4Avx(ref Unsafe.Add(ref b0, (nuint)b), vMinX, vMaxX, vMinY, vMaxY);
            while (cMask != 0)
            {
                int lane = BitOperations.TrailingZeroCount(cMask);
                cMask &= cMask - 1;
                int slot = (b << 2) + lane;
                int childId = Unsafe.Add(ref children, (nuint)slot);
                int status = TryUpdateInPlaceAvx(childId, in oldBounds, item, in newBounds, vMinX, vMaxX, vMinY, vMaxY);
                if (status < 0) continue;
                if (status > 0)
                {
                    Rectangle oldChildBounds = BoxBlock4.ReadLane(ref b0, (nuint)slot);
                    Rectangle newChildBounds = _nodeBounds[childId];
                    if (oldChildBounds != newChildBounds)
                    {
                        BoxBlock4.SetLane(ref b0, (nuint)slot, in newChildBounds);
                        if (TouchesBoundary(oldChildBounds, _nodeBounds[nodeId]))
                            _nodeBounds[nodeId] = BoxBlock4.UnionBlocksRect(ref b0, 0, childBlocks);
                    }
                }
                return status;
            }
        }
        return -1;
    }

    private int TryUpdateInPlaceScalar(int nodeId, in Rectangle oldBounds, T item, in Rectangle newBounds)
    {
        int payload = _nodePayloads[nodeId];
        int count = _nodeCounts[nodeId];
        int blockBase = nodeId * _blocksPerNode;
        ref BoxBlock4 b0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_blocks), (nuint)blockBase);

        if (payload >= 0)
        {
            ref T vals = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
            for (int i = 0; i < count; i++)
            {
                if (BoxBlock4.ReadLane(ref b0, (nuint)i) != oldBounds ||
                    !EqualityComparer<T>.Default.Equals(Unsafe.Add(ref vals, (nuint)i), item)) continue;
                if (oldBounds == newBounds) return 1;
                Rectangle nodeBounds = _nodeBounds[nodeId];
                if (!nodeBounds.Contains(newBounds)) return 0;
                BoxBlock4.SetLane(ref b0, (nuint)i, in newBounds);
                if (TouchesBoundary(oldBounds, nodeBounds))
                    _nodeBounds[nodeId] = BoxBlock4.UnionBlocksRect(ref b0, 0, (count + 3) >> 2);
                return 1;
            }
            return -1;
        }

        int childBase = ~payload;
        ref int children = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_children), (nuint)childBase);
        for (int i = 0; i < count; i++)
        {
            Rectangle childBox = BoxBlock4.ReadLane(ref b0, (nuint)i);
            if (!childBox.Contains(oldBounds)) continue;
            int childId = Unsafe.Add(ref children, (nuint)i);
            int status = TryUpdateInPlaceScalar(childId, in oldBounds, item, in newBounds);
            if (status < 0) continue;
            if (status > 0)
            {
                Rectangle newChildBounds = _nodeBounds[childId];
                if (childBox != newChildBounds)
                {
                    BoxBlock4.SetLane(ref b0, (nuint)i, in newChildBounds);
                    if (TouchesBoundary(childBox, _nodeBounds[nodeId]))
                        _nodeBounds[nodeId] = BoxBlock4.UnionBlocksRect(ref b0, 0, (count + 3) >> 2);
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

        SpatialEntry<T>[]? sourceArray = items as SpatialEntry<T>[];
        ReadOnlySpan<SpatialEntry<T>> source;
        if (sourceArray is not null)
        {
            source = sourceArray;
        }
        else if (items is List<SpatialEntry<T>> list)
        {
            source = CollectionsMarshal.AsSpan(list);
        }
        else
        {
            sourceArray = new SpatialEntry<T>[itemCount];
            for (int i = 0; i < sourceArray.Length; i++) sourceArray[i] = items[i];
            source = sourceArray;
        }

        BulkLoadPacked(source, sourceArray, workspace);
    }

    private void BulkLoadPacked(ReadOnlySpan<SpatialEntry<T>> source, SpatialEntry<T>[]? sourceArray, BulkLoadWorkspace? workspace)
    {
        int itemCount = source.Length;
        workspace?.EnsureCapacity(itemCount);
        int[]? rentedOrder = null, rentedScatter = null;
        uint[]? rentedKeys = null;
        try
        {
            Span<int> levelNodeStarts = stackalloc int[32];
            Span<int> levelNodeCounts = stackalloc int[32];
            int levels = 0;
            int totalNodes = 0;
            int childCount = itemCount;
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
            _nodeBounds = GC.AllocateUninitializedArray<Rectangle>(totalNodes);
            _blocks = GC.AllocateUninitializedArray<BoxBlock4>(checked(totalNodes * _blocksPerNode));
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
                Rectangle extent = Rectangle.UnionAll(source);
                double minX = extent.MinX * 0.5, minY = extent.MinY * 0.5;
                double width = extent.MaxX * 0.5 - minX, height = extent.MaxY * 0.5 - minY;
                double scaleX = width > 0 ? 65535 / width : 0, scaleY = height > 0 ? 65535 / height : 0;

                if (itemCount < 2048)
                {
                    PackedKeyEncoding.Fill(source, keys, order, minX, minY, width, height, scaleX, scaleY);
                    keys.Sort(order);
                }
                else
                {
                    PackedKeyEncoding.FillKeysOnly(source, keys, minX, minY, width, height, scaleX, scaleY);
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
        public RTree<T> Tree = null!;
        public SpatialEntry<T>[] Source = null!;
        public uint[] Keys = null!;
        public int[] Order = null!;
        public ulong[] Packed = null!;
        public int[] WorkerHists = null!;
        public int[] BucketStarts = null!;
        public Rectangle[] Partials = null!;
        public int[] LevelStarts = null!;
        public int[] LevelCounts = null!;
        public int Levels;
        public int Count;
        public int MaxBucketSize;
        public double MinX, MinY, Width, Height, ScaleX, ScaleY;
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

            Partials[workerId * 4] = Rectangle.UnionAll(Source.AsSpan(start, len));
            Barrier.SignalAndWait(workerCount, ref localSense);

            if (workerId == 0)
            {
                Rectangle ext = Partials[0];
                for (int w = 1; w < workerCount; w++)
                    ext = Rectangle.Union(ext, Partials[w * 4]);
                MinX = ext.MinX * 0.5;
                MinY = ext.MinY * 0.5;
                Width = ext.MaxX * 0.5 - MinX;
                Height = ext.MaxY * 0.5 - MinY;
                ScaleX = Width > 0 ? 65535 / Width : 0;
                ScaleY = Height > 0 ? 65535 / Height : 0;
            }
            Barrier.SignalAndWait(workerCount, ref localSense);

            PackedKeyEncoding.FillKeysAndTopByteHist(
                Source.AsSpan(start, len),
                Keys.AsSpan(start, len),
                WorkerHists.AsSpan(workerId << 8, 256),
                MinX, MinY, Width, Height, ScaleX, ScaleY);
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
        SpatialEntry<T>[] source, uint[] keys, int[] order,
        ReadOnlySpan<int> levelStartsSpan, ReadOnlySpan<int> levelCountsSpan, int itemCount, int workers)
    {
        ulong[] packed = ArrayPool<ulong>.Shared.Rent(itemCount);
        int[] workerHists = ArrayPool<int>.Shared.Rent(workers * 256);
        int[] bucketStarts = ArrayPool<int>.Shared.Rent(257);
        Rectangle[] partials = ArrayPool<Rectangle>.Shared.Rent(workers * 4);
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
            ArrayPool<Rectangle>.Shared.Return(partials);
            ArrayPool<int>.Shared.Return(lStarts);
            ArrayPool<int>.Shared.Return(lCounts);
        }
    }

    private void PackLeafRange(ReadOnlySpan<SpatialEntry<T>> source, ReadOnlySpan<int> order, int itemCount, int nodeStart, int nodeEnd)
    {
        int capacity = _capacity;
        int blocksPerNode = _blocksPerNode;
        ref SpatialEntry<T> srcRef = ref MemoryMarshal.GetReference(source);
        ref int orderRef = ref MemoryMarshal.GetReference(order);
        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref Rectangle boundsRef = ref MemoryMarshal.GetArrayDataReference(_nodeBounds);
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);

        for (int node = nodeStart; node < nodeEnd; node++)
        {
            int itemStart = node * capacity;
            int nodeCount = Math.Min(capacity, itemCount - itemStart);
            int blockBase = node * blocksPerNode;
            int fullBlocks = nodeCount >> 2;

            for (int b = 0; b < fullBlocks; b++)
            {
                nuint baseIdx = (nuint)(itemStart + (b << 2));
                ref readonly SpatialEntry<T> e0 = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, baseIdx));
                ref readonly SpatialEntry<T> e1 = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, baseIdx + 1));
                ref readonly SpatialEntry<T> e2 = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, baseIdx + 2));
                ref readonly SpatialEntry<T> e3 = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, baseIdx + 3));

                Unsafe.Add(ref valsRef, baseIdx) = e0.Item;
                Unsafe.Add(ref valsRef, baseIdx + 1) = e1.Item;
                Unsafe.Add(ref valsRef, baseIdx + 2) = e2.Item;
                Unsafe.Add(ref valsRef, baseIdx + 3) = e3.Item;

                Rectangle r0 = e0.Bounds, r1 = e1.Bounds, r2 = e2.Bounds, r3 = e3.Bounds;
                BoxBlock4.StoreTransposed(ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + b)),
                    in r0, in r1, in r2, in r3);
            }

            int rem = nodeCount & 3;
            int nextBlock = fullBlocks;
            if (rem != 0)
            {
                ref BoxBlock4 blk = ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + nextBlock));
                BoxBlock4.FillEmpty(ref blk);
                ref double p = ref blk.MinX0;
                nuint baseIdx = (nuint)(itemStart + (fullBlocks << 2));
                for (int lane = 0; lane < rem; lane++)
                {
                    ref readonly SpatialEntry<T> e = ref Unsafe.Add(ref srcRef, (nuint)Unsafe.Add(ref orderRef, baseIdx + (nuint)lane));
                    Unsafe.Add(ref valsRef, baseIdx + (nuint)lane) = e.Item;
                    Unsafe.Add(ref p, (nuint)lane) = e.Bounds.MinX;
                    Unsafe.Add(ref p, (nuint)(lane + 4)) = e.Bounds.MaxX;
                    Unsafe.Add(ref p, (nuint)(lane + 8)) = e.Bounds.MinY;
                    Unsafe.Add(ref p, (nuint)(lane + 12)) = e.Bounds.MaxY;
                }
                nextBlock++;
            }

            for (int b = nextBlock; b < blocksPerNode; b++)
                BoxBlock4.FillEmpty(ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + b)));

            nuint nuNode = (nuint)node;
            Unsafe.Add(ref countsRef, nuNode) = nodeCount;
            Unsafe.Add(ref payloadsRef, nuNode) = itemStart;
            Unsafe.Add(ref boundsRef, nuNode) = BoxBlock4.UnionBlocksRect(ref blocksRef, blockBase, nextBlock);
        }
    }

    private void PackBranchRange(
        int lowerNodeStart, int lowerNodeCount,
        int upperNodeStart, int branchSlotStart,
        int relStart, int relEnd)
    {
        int capacity = _capacity;
        int blocksPerNode = _blocksPerNode;
        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref Rectangle boundsRef = ref MemoryMarshal.GetArrayDataReference(_nodeBounds);
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);

        for (int rel = relStart; rel < relEnd; rel++)
        {
            int nodeId = upperNodeStart + rel;
            int childRelStart = rel * capacity;
            int childCount = Math.Min(capacity, lowerNodeCount - childRelStart);
            int firstChildId = lowerNodeStart + childRelStart;
            int branchBase = (branchSlotStart + rel) * capacity;
            int blockBase = nodeId * blocksPerNode;
            int fullBlocks = childCount >> 2;

            for (int b = 0; b < fullBlocks; b++)
            {
                int c0 = firstChildId + (b << 2);
                nuint cb = (nuint)(branchBase + (b << 2));
                Unsafe.Add(ref childrenRef, cb) = c0;
                Unsafe.Add(ref childrenRef, cb + 1) = c0 + 1;
                Unsafe.Add(ref childrenRef, cb + 2) = c0 + 2;
                Unsafe.Add(ref childrenRef, cb + 3) = c0 + 3;

                Rectangle r0 = Unsafe.Add(ref boundsRef, (nuint)c0);
                Rectangle r1 = Unsafe.Add(ref boundsRef, (nuint)(c0 + 1));
                Rectangle r2 = Unsafe.Add(ref boundsRef, (nuint)(c0 + 2));
                Rectangle r3 = Unsafe.Add(ref boundsRef, (nuint)(c0 + 3));
                BoxBlock4.StoreTransposed(ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + b)),
                    in r0, in r1, in r2, in r3);
            }

            int rem = childCount & 3;
            int nextBlock = fullBlocks;
            if (rem != 0)
            {
                ref BoxBlock4 blk = ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + nextBlock));
                BoxBlock4.FillEmpty(ref blk);
                ref double p = ref blk.MinX0;
                int cBase = firstChildId + (fullBlocks << 2);
                nuint cb = (nuint)(branchBase + (fullBlocks << 2));
                for (int lane = 0; lane < rem; lane++)
                {
                    int cid = cBase + lane;
                    Unsafe.Add(ref childrenRef, cb + (nuint)lane) = cid;
                    Rectangle r = Unsafe.Add(ref boundsRef, (nuint)cid);
                    Unsafe.Add(ref p, (nuint)lane) = r.MinX;
                    Unsafe.Add(ref p, (nuint)(lane + 4)) = r.MaxX;
                    Unsafe.Add(ref p, (nuint)(lane + 8)) = r.MinY;
                    Unsafe.Add(ref p, (nuint)(lane + 12)) = r.MaxY;
                }
                nextBlock++;
            }

            for (int b = nextBlock; b < blocksPerNode; b++)
                BoxBlock4.FillEmpty(ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + b)));

            nuint nuNode = (nuint)nodeId;
            Unsafe.Add(ref countsRef, nuNode) = childCount;
            Unsafe.Add(ref payloadsRef, nuNode) = ~branchBase;
            Unsafe.Add(ref boundsRef, nuNode) = BoxBlock4.UnionBlocksRect(ref blocksRef, blockBase, nextBlock);
        }
    }

    /// <summary>Appends intersecting items to <paramref name="results"/> and returns the number appended.</summary>
    public int Search(Rectangle bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return SearchCore(in bounds, results);
    }

    /// <summary>
    /// Bounds-guarded, cycle-capped optimistic search into a stack-local buffer for seqlock readers.
    /// Returns false if a concurrent resize/mutation is detected, the query matches &gt;32 items,
    /// triggers subtree containment, visits &gt;64 nodes, or uses capacity &gt; 16.
    /// Caller MUST validate the seqlock sequence number before publishing <paramref name="buffer"/>[0..foundCount].
    /// </summary>
    [SkipLocalsInit]
    internal bool TrySearchOptimistic16(in Rectangle bounds, ref OptimisticBuffer buffer, out int foundCount)
    {
        if (_capacity != 16)
        {
            foundCount = 0;
            return false;
        }

        int root = Volatile.Read(ref _root);
        int[] payloads = Volatile.Read(ref _nodePayloads);
        int[] counts = Volatile.Read(ref _nodeCounts);
        Rectangle[] nodeBounds = Volatile.Read(ref _nodeBounds);
        BoxBlock4[] blocks = Volatile.Read(ref _blocks);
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

        Rectangle rb = nodeBounds[root];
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
        nuint blockNodeLen = (nuint)blocks.Length >> 2;
        nuint valuesLen = (nuint)values.Length;
        nuint childrenLen = (nuint)children.Length;

        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(payloads);
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(children);
        ref T bufRef = ref Unsafe.As<OptimisticBuffer, T>(ref buffer);

        Unsafe.SkipInit(out SearchStack16 stackBuf);
        ref ulong stackRef = ref Unsafe.As<SearchStack16, ulong>(ref stackBuf);
        nuint sp = 0;

        nuint nodeId = (nuint)(uint)root;
        int found = 0;
        int steps = 0;

        while (true)
        {
            if (++steps > 64 || nodeId >= payloadLen || nodeId >= blockNodeLen)
            {
                foundCount = 0;
                return false;
            }

            ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, nodeId << 2);
            uint mask = BoxBlock4.Test4Blocks(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);

            if (mask != 0)
            {
                int payload = Unsafe.Add(ref payloadsRef, nodeId);
                if (payload >= 0)
                {
                    nuint valBase = (nuint)(uint)payload;
                    if (valBase + 16 > valuesLen)
                    {
                        foundCount = 0;
                        return false;
                    }
                    do
                    {
                        if (found >= 32)
                        {
                            foundCount = 0;
                            return false;
                        }
                        nuint bit = (nuint)BitOperations.TrailingZeroCount(mask);
                        mask &= mask - 1;
                        Unsafe.Add(ref bufRef, (nuint)found++) = Unsafe.Add(ref valsRef, valBase + bit);
                    } while (mask != 0);
                }
                else
                {
                    if (sp >= 24)
                    {
                        foundCount = 0;
                        return false;
                    }
                    Unsafe.Add(ref stackRef, sp++) = ((ulong)mask << 32) | (uint)nodeId;
                }
            }

            while (sp > 0)
            {
                ref ulong top = ref Unsafe.Add(ref stackRef, sp - 1);
                ulong packed = top;
                uint pMask = (uint)(packed >> 32);
                nuint pNode = (uint)packed;

                if (pNode >= payloadLen || pNode >= blockNodeLen)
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
                if (childBase + 16 > childrenLen)
                {
                    foundCount = 0;
                    return false;
                }

                ref BoxBlock4 pb0 = ref Unsafe.Add(ref blocksRef, pNode << 2);

                while (pMask != 0)
                {
                    nuint bit = (nuint)BitOperations.TrailingZeroCount(pMask);
                    pMask &= pMask - 1;

                    if (BoxBlock4.BoxContained(ref pb0, bit, vqMinX.ToScalar(), vqMaxX.ToScalar(), vqMinY.ToScalar(), vqMaxY.ToScalar()))
                    {
                        foundCount = 0;
                        return false;
                    }

                    nuint childId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + bit);
                    if (pMask != 0)
                        top = ((ulong)pMask << 32) | (uint)pNode;
                    else
                        sp--;

                    nodeId = childId;
                    goto VisitNode;
                }

                sp--;
            }

            foundCount = found;
            return true;

        VisitNode:;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SearchCore(in Rectangle bounds, List<T> results)
    {
        int root = _root;
        if (_nodeCounts[root] == 0)
            return 0;
        Rectangle rootBounds = _nodeBounds[root];
        if (!rootBounds.Intersects(bounds))
            return 0;
        if (bounds.Contains(rootBounds))
            return CollectValues(root, results);
        return _blocksPerNode == 4
            ? SearchIterative16(root, bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY, results)
            : SearchIterativeGeneric(root, in bounds, results);
    }

    // Compact iterative AVX2 search for capacity 13..16 (4 BoxBlock4s/node = nodeId << 2).
    // Reads only hot _nodePayloads (4 B/node) + _blocks; uses nuint node indexing to eliminate movsxd
    // and avoids holding a Rectangle byref live across the loop to keep YMM/GPR pressure minimal.
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterative16(int root, double qMinX, double qMinY, double qMaxX, double qMaxY, List<T> results)
    {
        Vector256<double> vqMinX = Vector256.Create(qMinX);
        Vector256<double> vqMaxX = Vector256.Create(qMaxX);
        Vector256<double> vqMinY = Vector256.Create(qMinY);
        Vector256<double> vqMaxY = Vector256.Create(qMaxY);

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);

        Unsafe.SkipInit(out SearchStack16 stackBuf);
        ref ulong stackRef = ref Unsafe.As<SearchStack16, ulong>(ref stackBuf);
        nuint sp = 0;

        nuint nodeId = (nuint)(uint)root;
        int found = 0;

        while (true)
        {
            ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, nodeId << 2);
            uint mask = BoxBlock4.Test4Blocks(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);

            if (mask != 0)
            {
                int payload = Unsafe.Add(ref payloadsRef, nodeId);
                if (payload >= 0)
                {
                    nuint valBase = (nuint)(uint)payload;
                    do
                    {
                        nuint bit = (nuint)BitOperations.TrailingZeroCount(mask);
                        mask &= mask - 1;
                        results.Add(Unsafe.Add(ref valsRef, valBase + bit));
                        found++;
                    } while (mask != 0);
                }
                else if (sp < 32)
                {
                    Unsafe.Add(ref stackRef, sp++) = ((ulong)mask << 32) | (uint)nodeId;
                }
                else
                {
                    Rectangle fb = Rectangle.CreateUnchecked(vqMinX.ToScalar(), vqMinY.ToScalar(), vqMaxX.ToScalar(), vqMaxY.ToScalar());
                    found += SearchDeepFallback((int)nodeId, in fb, results);
                }
            }

            while (sp > 0)
            {
                ref ulong top = ref Unsafe.Add(ref stackRef, sp - 1);
                ulong packed = top;
                uint pMask = (uint)(packed >> 32);
                nuint pNode = (uint)packed;

                ref BoxBlock4 pb0 = ref Unsafe.Add(ref blocksRef, pNode << 2);
                nuint childBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));

                while (pMask != 0)
                {
                    nuint bit = (nuint)BitOperations.TrailingZeroCount(pMask);
                    pMask &= pMask - 1;
                    nuint childId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + bit);

                    if (BoxBlock4.BoxContained(ref pb0, bit, vqMinX.ToScalar(), vqMaxX.ToScalar(), vqMinY.ToScalar(), vqMaxY.ToScalar()))
                    {
                        found += CollectValues((int)childId, results);
                    }
                    else
                    {
                        if (pMask != 0)
                            top = ((ulong)pMask << 32) | (uint)pNode;
                        else
                            sp--;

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

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterativeGeneric(int root, in Rectangle bounds, List<T> results)
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
        nuint blocksPerNode = (nuint)(uint)_blocksPerNode;

        Unsafe.SkipInit(out GenericSearchStack stackBuf);
        ref GenericStackFrame stackRef = ref Unsafe.As<GenericSearchStack, GenericStackFrame>(ref stackBuf);
        nuint sp = 0;

        nuint nodeId = (nuint)(uint)root;
        int found = 0;

        while (true)
        {
            ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, nodeId * blocksPerNode);
            BoxBlock4.TestGenericBlocks(ref b0, (int)blocksPerNode, vqMinX, vqMaxX, vqMinY, vqMaxY, out ulong maskLo, out ulong maskHi);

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
                ref BoxBlock4 pb0 = ref Unsafe.Add(ref blocksRef, pNode * blocksPerNode);
                nuint childBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));

                while (frame.MaskLo != 0)
                {
                    nuint bit = (nuint)BitOperations.TrailingZeroCount(frame.MaskLo);
                    frame.MaskLo &= frame.MaskLo - 1;
                    nuint childId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + bit);
                    if (BoxBlock4.BoxContained(ref pb0, bit, vqMinX.ToScalar(), vqMaxX.ToScalar(), vqMinY.ToScalar(), vqMaxY.ToScalar()))
                    {
                        found += CollectValues((int)childId, results);
                    }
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
                    if (BoxBlock4.BoxContained(ref pb0, bit, vqMinX.ToScalar(), vqMaxX.ToScalar(), vqMinY.ToScalar(), vqMaxY.ToScalar()))
                    {
                        found += CollectValues((int)childId, results);
                    }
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
    private int SearchDeepFallback(int nodeId, in Rectangle bounds, List<T> results)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        ref BoxBlock4 b0 = ref _blocks[nodeId * _blocksPerNode];
        int found = 0;
        if (payload >= 0)
        {
            for (int i = 0; i < count; i++)
            {
                if (BoxBlock4.ReadLane(ref b0, (nuint)i).Intersects(bounds))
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
                Rectangle r = BoxBlock4.ReadLane(ref b0, (nuint)i);
                if (r.Intersects(bounds))
                {
                    int cid = _children[childBase + i];
                    found += bounds.Contains(r) ? CollectValues(cid, results) : SearchDeepFallback(cid, in bounds, results);
                }
            }
        }
        return found;
    }

    private readonly struct RTreeBatchRunner(RTree<T> tree) : SearchBatchExecutor.ISearchRunner<Rectangle, T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int SearchOne(in Rectangle bounds, List<T> results) => tree.SearchCore(in bounds, results);
    }

    /// <summary>Appends matches for each query to its result list and writes the appended counts.</summary>
    /// <returns>The total number of matches appended across all queries.</returns>
    /// <remarks>
    /// Results must have one non-null list per query; counts must have at least one slot per query.
    /// Existing list contents are preserved. Inputs and output storage must not be changed concurrently.
    /// The tree must not be mutated while the batch runs.
    /// </remarks>
    public long SearchBatch(ReadOnlySpan<Rectangle> queries, ReadOnlySpan<List<T>> results, Span<int> counts) =>
        SearchBatchExecutor.Execute(new RTreeBatchRunner(this), queries, results, counts);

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
        _nodePayloads = new int[4];
        _nodeCounts = new int[4];
        _nodeBounds = new Rectangle[4];
        _blocks = new BoxBlock4[4 * _blocksPerNode];
        _values = new T[4 * _capacity];
        _children = [];
        InitEmptyRoot();
        Count = 0;
        _reinsertScratch = null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int CollectValues(int nodeId, List<T> results)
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
            found += CollectValues(_children[childBase + i], results);
        return found;
    }

    private bool RemoveNode(int nodeId, in Rectangle bounds, T item, List<Entry> reinserts)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        int blockBase = nodeId * _blocksPerNode;

        if (payload >= 0)
        {
            ref BoxBlock4 b0 = ref _blocks[blockBase];
            for (int i = 0; i < count; i++)
            {
                if (BoxBlock4.ReadLane(ref b0, (nuint)i) != bounds ||
                    !EqualityComparer<T>.Default.Equals(_values[payload + i], item)) continue;
                RemoveAt(nodeId, i);
                RecomputeBounds(nodeId);
                return true;
            }
            return false;
        }

        int childBase = ~payload;
        for (int i = 0; i < count; i++)
        {
            if (!BoxBlock4.ReadLane(ref _blocks[blockBase], (nuint)i).Contains(bounds)) continue;
            int childId = _children[childBase + i];
            if (!RemoveNode(childId, in bounds, item, reinserts)) continue;
            if (_nodeCounts[childId] < _minimum)
            {
                CollectLeafEntriesAndFree(childId, reinserts);
                RemoveAt(nodeId, i);
            }
            else
            {
                BoxBlock4.SetLane(ref _blocks[blockBase], (nuint)i, in _nodeBounds[childId]);
            }
            RecomputeBounds(nodeId);
            return true;
        }
        return false;
    }

    private void RemoveAt(int nodeId, int index)
    {
        int last = --_nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        ref BoxBlock4 b0 = ref _blocks[nodeId * _blocksPerNode];

        if (index != last)
        {
            BoxBlock4.CopyLane(ref b0, (nuint)index, ref b0, (nuint)last);
            if (payload >= 0) _values[payload + index] = _values[payload + last];
            else _children[~payload + index] = _children[~payload + last];
        }
        BoxBlock4.ClearLane(ref b0, (nuint)last);
        if (payload >= 0 && RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            _values[payload + last] = default!;
    }

    private void RecomputeBounds(int nodeId)
    {
        int count = _nodeCounts[nodeId];
        if (count == 0)
        {
            _nodeBounds[nodeId] = default;
            return;
        }
        _nodeBounds[nodeId] = BoxBlock4.UnionBlocksRect(ref _blocks[nodeId * _blocksPerNode], 0, (count + 3) >> 2);
    }

    private void CollectLeafEntriesAndFree(int nodeId, List<Entry> entries)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        if (payload >= 0)
        {
            ref BoxBlock4 b0 = ref _blocks[nodeId * _blocksPerNode];
            for (int i = 0; i < count; i++)
                entries.Add(new Entry(BoxBlock4.ReadLane(ref b0, (nuint)i), -1, _values[payload + i]));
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

        Rectangle updatedChildBounds = _nodeBounds[childId];
        BoxBlock4.SetLane(ref _blocks[nodeId * _blocksPerNode], (nuint)selected, in updatedChildBounds);
        _nodeBounds[nodeId] = Rectangle.Union(_nodeBounds[nodeId], updatedChildBounds);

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

    private int ChooseSubtree(int nodeId, in Rectangle bounds)
    {
        int count = _nodeCounts[nodeId];
        ref BoxBlock4 b0 = ref _blocks[nodeId * _blocksPerNode];
        int best = 0;
        double bestEnlargement = double.MaxValue;
        double bestArea = double.MaxValue;
        for (int i = 0; i < count; i++)
        {
            Rectangle current = BoxBlock4.ReadLane(ref b0, (nuint)i);
            double area = current.Area;
            double enlargement = Enlargement(in current, in bounds, area);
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
        int payload = _nodePayloads[nodeId];
        bool isLeaf = payload >= 0;
        int oldCount = _nodeCounts[nodeId];
        int length = oldCount + 1;
        SplitEntryBuffer entriesBuffer = default;
        Span<Entry> entries = entriesBuffer;
        Span<double> entryAreas = stackalloc double[length];

        ref BoxBlock4 srcB0 = ref _blocks[nodeId * _blocksPerNode];
        for (int i = 0; i < oldCount; i++)
        {
            Rectangle r = BoxBlock4.ReadLane(ref srcB0, (nuint)i);
            Entry e = isLeaf
                ? new Entry(r, -1, _values[payload + i])
                : new Entry(r, _children[~payload + i], default!);
            entries[i] = e;
            entryAreas[i] = r.Area;
        }
        entries[oldCount] = extra;
        entryAreas[oldCount] = extra.Bounds.Area;

        int seedA = 0, seedB = 1;
        double worstWaste = double.NegativeInfinity;
        for (int i = 0; i < length - 1; i++)
        {
            ref readonly Rectangle bi = ref entries[i].Bounds;
            double areaI = entryAreas[i];
            for (int j = i + 1; j < length; j++)
            {
                double waste = Rectangle.Union(bi, entries[j].Bounds).Area - areaI - entryAreas[j];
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
        int blockBaseA = nodeId * _blocksPerNode;
        for (int b = 0; b < _blocksPerNode; b++)
            BoxBlock4.FillEmpty(ref _blocks[blockBaseA + b]);

        Span<bool> assigned = stackalloc bool[length];
        AddEntry(nodeId, in entries[seedA]);
        AddEntry(otherId, in entries[seedB]);
        assigned[seedA] = assigned[seedB] = true;
        int remaining = length - 2;

        while (remaining > 0)
        {
            int countA = _nodeCounts[nodeId];
            int countB = _nodeCounts[otherId];
            if (countA + remaining == _minimum || countB + remaining == _minimum)
            {
                int target = countA + remaining == _minimum ? nodeId : otherId;
                for (int i = 0; i < length; i++)
                    if (!assigned[i]) AddEntry(target, in entries[i]);
                break;
            }

            int selected = -1;
            double greatestDifference = double.NegativeInfinity;
            Rectangle boundsA = _nodeBounds[nodeId], boundsB = _nodeBounds[otherId];
            double areaA = boundsA.Area, areaB = boundsB.Area;
            double enlargementA = 0, enlargementB = 0;
            for (int i = 0; i < length; i++)
            {
                if (assigned[i]) continue;
                ref readonly Rectangle entryBounds = ref entries[i].Bounds;
                double a = Enlargement(in boundsA, in entryBounds, areaA);
                double b = Enlargement(in boundsB, in entryBounds, areaB);
                double difference = Math.Abs(a - b);
                if (difference > greatestDifference)
                {
                    greatestDifference = difference;
                    selected = i;
                    enlargementA = a;
                    enlargementB = b;
                }
            }

            int destination = enlargementA < enlargementB ? nodeId :
                enlargementB < enlargementA ? otherId :
                areaA < areaB ? nodeId :
                areaB < areaA ? otherId :
                countA <= countB ? nodeId : otherId;
            AddEntry(destination, in entries[selected]);
            assigned[selected] = true;
            remaining--;
        }

        if (isLeaf && RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            int newCountA = _nodeCounts[nodeId];
            if (newCountA < oldCount)
                Array.Clear(_values, payload + newCountA, oldCount - newCountA);
        }

        return otherId;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Enlargement(in Rectangle current, in Rectangle added, double before)
    {
        double after = Rectangle.Union(current, added).Area;
        return after > before ? after - before : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddEntry(int nodeId, in Entry entry)
    {
        int index = _nodeCounts[nodeId]++;
        BoxBlock4.SetLane(ref _blocks[nodeId * _blocksPerNode], (nuint)index, in entry.Bounds);
        int payload = _nodePayloads[nodeId];
        if (payload >= 0) _values[payload + index] = entry.Value;
        else _children[~payload + index] = entry.ChildId;
        _nodeBounds[nodeId] = index == 0 ? entry.Bounds : Rectangle.Union(_nodeBounds[nodeId], entry.Bounds);
    }
}
