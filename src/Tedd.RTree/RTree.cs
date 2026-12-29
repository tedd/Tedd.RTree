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
    private bool _isPackedContiguous;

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
        _isPackedContiguous = false;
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
    public bool Remove(Rectangle bounds, T item)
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
    /// Unbounded, bounds-guarded, cycle-capped optimistic search appending directly into
    /// <paramref name="results"/> for seqlock readers (zero intermediate buffer copy, zero 32-hit cap).
    /// Returns false if a concurrent resize/mutation is detected, stack overflows, or capacity != 16.
    /// Caller MUST validate the seqlock sequence number and roll back <paramref name="results"/> on failure.
    /// </summary>
    [SkipLocalsInit]
    internal bool TrySearchOptimistic16(in Rectangle bounds, List<T> results, out int foundCount)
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
        const int maxSteps = 48;

        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(payloads);
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(blocks);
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
            if (++steps > maxSteps || nodeId >= payloadLen || nodeId >= blockNodeLen)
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
                    found += LeafAppend.AppendMasked16(results, ref Unsafe.Add(ref valsRef, valBase), mask, hasFull16Src: true);
                }
                else
                {
                    if (sp >= 32)
                    {
                        foundCount = 0;
                        return false;
                    }
                    Unsafe.Add(ref stackRef, sp++) = ((ulong)mask << 32) | (uint)nodeId;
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
            if (childBase + 16 > childrenLen)
            {
                foundCount = 0;
                return false;
            }

            nuint nextBit = (nuint)BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            nodeId = (nuint)(uint)Unsafe.Add(ref childrenRef, childBase + nextBit);

            if (pMask != 0)
                top = ((ulong)pMask << 32) | (uint)pNode;
            else
                sp--;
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
    // Reads only hot _nodePayloads (4 B/node) + _blocks; uses nuint node indexing to eliminate movsxd,
    // AVX2 branch-level containment hoisting (one coalesced CollectMaskedChildren per branch instead of
    // per-child calls), and zero-spill bulk leaf appending via CollectionsMarshal.SetCount.
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterative16(int root, double qMinX, double qMinY, double qMaxX, double qMaxY, List<T> results)
    {
        Vector256<double> vqMinX = Vector256.Create(qMinX);
        Vector256<double> vqMaxX = Vector256.Create(qMaxX);
        Vector256<double> vqMinY = Vector256.Create(qMinY);
        Vector256<double> vqMaxY = Vector256.Create(qMaxY);
        bool canContain = qMaxX > qMinX && qMaxY > qMinY;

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
                    found += LeafAppend.AppendMasked16(results, ref Unsafe.Add(ref valsRef, valBase), mask, hasFull16Src: true);
                }
                else
                {
                    if (canContain)
                    {
                        uint contained = mask & BoxBlock4.Test4BlocksContainedBy(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);
                        if (contained != 0)
                        {
                            found += CollectMaskedChildren(~payload, contained, results);
                            mask &= ~contained;
                        }
                    }

                    if (mask != 0)
                    {
                        if (sp < 32)
                        {
                            Unsafe.Add(ref stackRef, sp++) = ((ulong)mask << 32) | (uint)nodeId;
                        }
                        else
                        {
                            Rectangle fb = Rectangle.CreateUnchecked(vqMinX.ToScalar(), vqMinY.ToScalar(), vqMaxX.ToScalar(), vqMaxY.ToScalar());
                            nuint childBase = (nuint)(uint)(~payload);
                            do
                            {
                                nuint bit = (nuint)BitOperations.TrailingZeroCount(mask);
                                mask &= mask - 1;
                                found += SearchDeepFallback(Unsafe.Add(ref childrenRef, childBase + bit), in fb, results);
                            } while (mask != 0);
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
            nuint pChildBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));
            nodeId = (nuint)(uint)Unsafe.Add(ref childrenRef, pChildBase + nextBit);

            if (pMask != 0)
                top = ((ulong)pMask << 32) | (uint)pNode;
            else
                sp--;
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

    private bool RemoveNode(int nodeId, in Rectangle bounds, T item, List<Entry> reinserts)
    {
        if (Avx.IsSupported)
        {
            return RemoveNodeAvx(
                nodeId, in bounds, item, reinserts,
                Vector256.Create(bounds.MinX), Vector256.Create(bounds.MaxX),
                Vector256.Create(bounds.MinY), Vector256.Create(bounds.MaxY));
        }
        return RemoveNodeScalar(nodeId, in bounds, item, reinserts);
    }

    private bool RemoveNodeAvx(
        int nodeId, in Rectangle bounds, T item, List<Entry> reinserts,
        Vector256<double> vMinX, Vector256<double> vMaxX, Vector256<double> vMinY, Vector256<double> vMaxY)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        int blockBase = nodeId * _blocksPerNode;
        int blocks = (count + 3) >> 2;
        ref BoxBlock4 b0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_blocks), (nuint)blockBase);

        if (payload >= 0)
        {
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
                    RemoveAt(nodeId, slot);
                    if (_nodeCounts[nodeId] == 0) _nodeBounds[nodeId] = default;
                    else if (TouchesBoundary(in bounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                    return true;
                }
            }
            return false;
        }

        int childBase = ~payload;
        ref int children = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_children), (nuint)childBase);
        for (int b = 0; b < blocks; b++)
        {
            uint cMask = BoxBlock4.TestContainsBlock4Avx(ref Unsafe.Add(ref b0, (nuint)b), vMinX, vMaxX, vMinY, vMaxY);
            while (cMask != 0)
            {
                int lane = BitOperations.TrailingZeroCount(cMask);
                cMask &= cMask - 1;
                int slot = (b << 2) + lane;
                int childId = Unsafe.Add(ref children, (nuint)slot);
                Rectangle oldChildBounds = BoxBlock4.ReadLane(ref b0, (nuint)slot);
                if (!RemoveNodeAvx(childId, in bounds, item, reinserts, vMinX, vMaxX, vMinY, vMaxY)) continue;
                if (_nodeCounts[childId] < _minimum)
                {
                    CollectLeafEntriesAndFree(childId, reinserts);
                    RemoveAt(nodeId, slot);
                    if (_nodeCounts[nodeId] == 0) _nodeBounds[nodeId] = default;
                    else if (TouchesBoundary(in oldChildBounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                }
                else
                {
                    Rectangle newChildBounds = _nodeBounds[childId];
                    if (oldChildBounds != newChildBounds)
                    {
                        BoxBlock4.SetLane(ref b0, (nuint)slot, in newChildBounds);
                        if (TouchesBoundary(in oldChildBounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                    }
                }
                return true;
            }
        }
        return false;
    }

    private bool RemoveNodeScalar(int nodeId, in Rectangle bounds, T item, List<Entry> reinserts)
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
                if (_nodeCounts[nodeId] == 0) _nodeBounds[nodeId] = default;
                else if (TouchesBoundary(in bounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
                return true;
            }
            return false;
        }

        int childBase = ~payload;
        for (int i = 0; i < count; i++)
        {
            Rectangle oldChildBounds = BoxBlock4.ReadLane(ref _blocks[blockBase], (nuint)i);
            if (!oldChildBounds.Contains(bounds)) continue;
            int childId = _children[childBase + i];
            if (!RemoveNodeScalar(childId, in bounds, item, reinserts)) continue;
            if (_nodeCounts[childId] < _minimum)
            {
                CollectLeafEntriesAndFree(childId, reinserts);
                RemoveAt(nodeId, i);
                if (_nodeCounts[nodeId] == 0) _nodeBounds[nodeId] = default;
                else if (TouchesBoundary(in oldChildBounds, in _nodeBounds[nodeId])) RecomputeBounds(nodeId);
            }
            else
            {
                Rectangle newChildBounds = _nodeBounds[childId];
                if (oldChildBounds != newChildBounds)
                {
                    BoxBlock4.SetLane(ref _blocks[blockBase], (nuint)i, in newChildBounds);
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

    [SkipLocalsInit]
    private int ChooseSubtree(int nodeId, in Rectangle bounds)
    {
        int count = _nodeCounts[nodeId];
        ref BoxBlock4 b0 = ref _blocks[nodeId * _blocksPerNode];

        if (Avx.IsSupported && count > 0)
        {
            Rectangle nb = _nodeBounds[nodeId];
            double uDx = Math.Max(nb.MaxX, bounds.MaxX) - Math.Min(nb.MinX, bounds.MinX);
            double uDy = Math.Max(nb.MaxY, bounds.MaxY) - Math.Min(nb.MinY, bounds.MinY);
            if (double.IsFinite(uDx * uDy))
            {
                var vqMinX = Vector256.Create(bounds.MinX);
                var vqMaxX = Vector256.Create(bounds.MaxX);
                var vqMinY = Vector256.Create(bounds.MinY);
                var vqMaxY = Vector256.Create(bounds.MaxY);
                var vZero = Vector256<double>.Zero;

                int best = 0;
                double bestEnl = double.MaxValue;
                double bestArea = double.MaxValue;
                var vBestEnl = Vector256.Create(double.MaxValue);
                int blocks = (count + 3) >> 2;
                Span<double> eBuf = stackalloc double[4];
                Span<double> aBuf = stackalloc double[4];
                ref double eRef = ref MemoryMarshal.GetReference(eBuf);
                ref double aRef = ref MemoryMarshal.GetReference(aBuf);

                for (int b = 0; b < blocks; b++)
                {
                    ref double p = ref Unsafe.Add(ref b0, (nuint)b).MinX0;
                    var vMinX = Vector256.LoadUnsafe(ref p, 0);
                    var vMaxX = Vector256.LoadUnsafe(ref p, 4);
                    var vMinY = Vector256.LoadUnsafe(ref p, 8);
                    var vMaxY = Vector256.LoadUnsafe(ref p, 12);

                    var vArea = Avx.Multiply(Avx.Subtract(vMaxX, vMinX), Avx.Subtract(vMaxY, vMinY));
                    var vUArea = Avx.Multiply(
                        Avx.Subtract(Avx.Max(vMaxX, vqMaxX), Avx.Min(vMinX, vqMinX)),
                        Avx.Subtract(Avx.Max(vMaxY, vqMaxY), Avx.Min(vMinY, vqMinY)));
                    var vEnl = Avx.Max(Avx.Subtract(vUArea, vArea), vZero);

                    uint cand = (uint)Avx.MoveMask(Avx.CompareLessThanOrEqual(vEnl, vBestEnl));
                    int rem = count - (b << 2);
                    if (rem < 4) cand &= (1u << rem) - 1u;
                    if (cand != 0)
                    {
                        vEnl.StoreUnsafe(ref eRef);
                        vArea.StoreUnsafe(ref aRef);
                        do
                        {
                            int lane = BitOperations.TrailingZeroCount(cand);
                            cand &= cand - 1;
                            double enl = Unsafe.Add(ref eRef, (nuint)lane);
                            double area = Unsafe.Add(ref aRef, (nuint)lane);
                            if (enl < bestEnl || (enl == bestEnl && area < bestArea))
                            {
                                best = (b << 2) + lane;
                                bestEnl = enl;
                                bestArea = area;
                                vBestEnl = Vector256.Create(bestEnl);
                            }
                        } while (cand != 0);
                    }
                }
                return best;
            }
        }

        int sBest = 0;
        double sBestEnlargement = double.MaxValue;
        double sBestArea = double.MaxValue;
        for (int i = 0; i < count; i++)
        {
            Rectangle current = BoxBlock4.ReadLane(ref b0, (nuint)i);
            double area = current.Area;
            double enlargement = Enlargement(in current, in bounds, area);
            if (enlargement < sBestEnlargement ||
                (enlargement == sBestEnlargement && area < sBestArea))
            {
                sBest = i;
                sBestEnlargement = enlargement;
                sBestArea = area;
            }
        }
        return sBest;
    }

    private int Split(int nodeId, in Entry extra)
    {
        if (_nodeCounts[nodeId] <= 16)
        {
            Rectangle nb = _nodeBounds[nodeId];
            double uDx = Math.Max(nb.MaxX, extra.Bounds.MaxX) - Math.Min(nb.MinX, extra.Bounds.MinX);
            double uDy = Math.Max(nb.MaxY, extra.Bounds.MaxY) - Math.Min(nb.MinY, extra.Bounds.MinY);
            if (double.IsFinite(uDx * uDy))
                return SplitFast17(nodeId, in extra);
        }
        return SplitSlow(nodeId, in extra);
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SplitFast17(int nodeId, in Entry extra)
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

        ref BoxBlock4 srcB0 = ref _blocks[nodeId * _blocksPerNode];
        for (int i = 0; i < oldCount; i++)
        {
            ref double p = ref Unsafe.Add(ref srcB0, (nuint)(i >> 2)).MinX0;
            nuint lane = (nuint)(i & 3);
            double x0 = Unsafe.Add(ref p, lane);
            double x1 = Unsafe.Add(ref p, lane + 4);
            double y0 = Unsafe.Add(ref p, lane + 8);
            double y1 = Unsafe.Add(ref p, lane + 12);
            minX[i] = x0; maxX[i] = x1; minY[i] = y0; maxY[i] = y1;
            areas[i] = (x1 - x0) * (y1 - y0);
            if (isLeaf) vals[i] = _values[payload + i];
            else childIds[i] = _children[~payload + i];
        }

        Rectangle eb = extra.Bounds;
        minX[oldCount] = eb.MinX; maxX[oldCount] = eb.MaxX;
        minY[oldCount] = eb.MinY; maxY[oldCount] = eb.MaxY;
        areas[oldCount] = (eb.MaxX - eb.MinX) * (eb.MaxY - eb.MinY);
        if (isLeaf) vals[oldCount] = extra.Value;
        else childIds[oldCount] = extra.ChildId;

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
        ref BoxBlock4 bA = ref _blocks[nodeId * _blocksPerNode];
        ref BoxBlock4 bB = ref _blocks[otherId * _blocksPerNode];

        double aMinX = minX[seedA], aMaxX = maxX[seedA], aMinY = minY[seedA], aMaxY = maxY[seedA], aArea = areas[seedA];
        BoxBlock4.SetLane(ref bA, 0, Rectangle.CreateUnchecked(aMinX, aMinY, aMaxX, aMaxY));
        if (isLeaf) _values[payload] = vals[seedA]; else _children[~payload] = childIds[seedA];
        int countA = 1;

        double bMinX = minX[seedB], bMaxX = maxX[seedB], bMinY = minY[seedB], bMaxY = maxY[seedB], bArea = areas[seedB];
        BoxBlock4.SetLane(ref bB, 0, Rectangle.CreateUnchecked(bMinX, bMinY, bMaxX, bMaxY));
        if (isLeaf) _values[otherPayload] = vals[seedB]; else _children[~otherPayload] = childIds[seedB];
        int countB = 1;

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
                    double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    BoxBlock4.SetLane(ref bA, (nuint)countA, Rectangle.CreateUnchecked(x0, y0, x1, y1));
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
                    double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                    BoxBlock4.SetLane(ref bB, (nuint)countB, Rectangle.CreateUnchecked(x0, y0, x1, y1));
                    if (isLeaf) _values[otherPayload + countB] = vals[i]; else _children[~otherPayload + countB] = childIds[i];
                    if (x0 < bMinX) bMinX = x0; if (x1 > bMaxX) bMaxX = x1;
                    if (y0 < bMinY) bMinY = y0; if (y1 > bMaxY) bMaxY = y1;
                    countB++;
                }
                break;
            }

            int selected = -1;
            double greatestDiff = double.NegativeInfinity;
            double enlA = 0, enlB = 0;
            uint mask = unassigned;
            while (mask != 0)
            {
                int i = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                double x0 = minX[i], x1 = maxX[i], y0 = minY[i], y1 = maxY[i];
                double ua = ((aMaxX > x1 ? aMaxX : x1) - (aMinX < x0 ? aMinX : x0)) *
                            ((aMaxY > y1 ? aMaxY : y1) - (aMinY < y0 ? aMinY : y0));
                double ub = ((bMaxX > x1 ? bMaxX : x1) - (bMinX < x0 ? bMinX : x0)) *
                            ((bMaxY > y1 ? bMaxY : y1) - (bMinY < y0 ? bMinY : y0));
                double a = ua > aArea ? ua - aArea : 0;
                double b = ub > bArea ? ub - bArea : 0;
                double diff = Math.Abs(a - b);
                if (diff > greatestDiff) { greatestDiff = diff; selected = i; enlA = a; enlB = b; }
            }

            bool toA = enlA < enlB || (enlA == enlB && (aArea < bArea || (aArea == bArea && countA <= countB)));
            double sx0 = minX[selected], sx1 = maxX[selected], sy0 = minY[selected], sy1 = maxY[selected];
            if (toA)
            {
                BoxBlock4.SetLane(ref bA, (nuint)countA, Rectangle.CreateUnchecked(sx0, sy0, sx1, sy1));
                if (isLeaf) _values[payload + countA] = vals[selected]; else _children[~payload + countA] = childIds[selected];
                if (sx0 < aMinX) aMinX = sx0; if (sx1 > aMaxX) aMaxX = sx1;
                if (sy0 < aMinY) aMinY = sy0; if (sy1 > aMaxY) aMaxY = sy1;
                aArea = (aMaxX - aMinX) * (aMaxY - aMinY);
                countA++;
            }
            else
            {
                BoxBlock4.SetLane(ref bB, (nuint)countB, Rectangle.CreateUnchecked(sx0, sy0, sx1, sy1));
                if (isLeaf) _values[otherPayload + countB] = vals[selected]; else _children[~otherPayload + countB] = childIds[selected];
                if (sx0 < bMinX) bMinX = sx0; if (sx1 > bMaxX) bMaxX = sx1;
                if (sy0 < bMinY) bMinY = sy0; if (sy1 > bMaxY) bMaxY = sy1;
                bArea = (bMaxX - bMinX) * (bMaxY - bMinY);
                countB++;
            }
            unassigned &= ~(1u << selected);
            remaining--;
        }

        // Clear vacated lanes in nodeId (otherId was pre-filled empty by AllocateNode).
        for (int i = countA; i < oldCount; i++)
            BoxBlock4.ClearLane(ref bA, (nuint)i);

        _nodeCounts[nodeId] = countA;
        _nodeCounts[otherId] = countB;
        _nodeBounds[nodeId] = Rectangle.CreateUnchecked(aMinX, aMinY, aMaxX, aMaxY);
        _nodeBounds[otherId] = Rectangle.CreateUnchecked(bMinX, bMinY, bMaxX, bMaxY);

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

    /// <summary>Returns whether any indexed entry intersects <paramref name="bounds"/> without allocating or reading values.</summary>
    public bool AnyIntersects(Rectangle bounds)
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return false;
        Rectangle rootBounds = _nodeBounds[root];
        if (!rootBounds.Intersects(bounds)) return false;
        if (bounds.Contains(rootBounds)) return true;
        return AnyIntersectsNode(root, in bounds);
    }

    private bool AnyIntersectsNode(int nodeId, in Rectangle bounds)
    {
        int payload = _nodePayloads[nodeId];
        ref BoxBlock4 b0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_blocks), (nuint)(nodeId * _blocksPerNode));
        if (_blocksPerNode == 4)
        {
            var vqMinX = Vector256.Create(bounds.MinX); var vqMaxX = Vector256.Create(bounds.MaxX);
            var vqMinY = Vector256.Create(bounds.MinY); var vqMaxY = Vector256.Create(bounds.MaxY);
            uint mask = BoxBlock4.Test4Blocks(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);
            if (mask == 0) return false;
            if (payload >= 0) return true;
            if (bounds.MaxX > bounds.MinX && bounds.MaxY > bounds.MinY &&
                (mask & BoxBlock4.Test4BlocksContainedBy(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY)) != 0)
                return true;
            int childBase = ~payload;
            ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
            do
            {
                int bit = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                if (AnyIntersectsNode(Unsafe.Add(ref childrenRef, (nuint)(childBase + bit)), in bounds))
                    return true;
            } while (mask != 0);
            return false;
        }

        BoxBlock4.TestGenericBlocks(ref b0, _blocksPerNode,
            Vector256.Create(bounds.MinX), Vector256.Create(bounds.MaxX),
            Vector256.Create(bounds.MinY), Vector256.Create(bounds.MaxY), out ulong lo, out ulong hi);
        if ((lo | hi) == 0) return false;
        if (payload >= 0) return true;
        int cb = ~payload;
        while (lo != 0)
        {
            int bit = BitOperations.TrailingZeroCount(lo);
            lo &= lo - 1;
            if (AnyIntersectsNode(_children[cb + bit], in bounds)) return true;
        }
        while (hi != 0)
        {
            int bit = 64 + BitOperations.TrailingZeroCount(hi);
            hi &= hi - 1;
            if (AnyIntersectsNode(_children[cb + bit], in bounds)) return true;
        }
        return false;
    }

    /// <summary>Counts indexed entries intersecting <paramref name="bounds"/> without reading values or allocating a result list.</summary>
    public int CountIntersections(Rectangle bounds)
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return 0;
        Rectangle rootBounds = _nodeBounds[root];
        if (!rootBounds.Intersects(bounds)) return 0;
        if (bounds.Contains(rootBounds)) return Count;
        return _blocksPerNode == 4
            ? CountIntersections16(root, bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY)
            : CountIntersectionsNode(root, in bounds);
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int CountIntersections16(int root, double qMinX, double qMinY, double qMaxX, double qMaxY)
    {
        Vector256<double> vqMinX = Vector256.Create(qMinX);
        Vector256<double> vqMaxX = Vector256.Create(qMaxX);
        Vector256<double> vqMinY = Vector256.Create(qMinY);
        Vector256<double> vqMaxY = Vector256.Create(qMaxY);
        bool canContain = qMaxX > qMinX && qMaxY > qMinY;

        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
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
                    found += BitOperations.PopCount(mask);
                }
                else
                {
                    if (canContain)
                    {
                        uint contained = mask & BoxBlock4.Test4BlocksContainedBy(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);
                        if (contained != 0)
                        {
                            found += CountMaskedChildren(~payload, contained);
                            mask &= ~contained;
                        }
                    }
                    if (mask != 0)
                    {
                        if (sp < 32) Unsafe.Add(ref stackRef, sp++) = ((ulong)mask << 32) | (uint)nodeId;
                        else
                        {
                            Rectangle fb = Rectangle.CreateUnchecked(qMinX, qMinY, qMaxX, qMaxY);
                            nuint cb = (nuint)(uint)(~payload);
                            do
                            {
                                nuint bit = (nuint)BitOperations.TrailingZeroCount(mask);
                                mask &= mask - 1;
                                found += CountIntersectionsNode(Unsafe.Add(ref childrenRef, cb + bit), in fb);
                            } while (mask != 0);
                        }
                    }
                }
            }

            if (sp == 0) return found;
            ref ulong top = ref Unsafe.Add(ref stackRef, sp - 1);
            ulong packed = top;
            uint pMask = (uint)(packed >> 32);
            nuint pNode = (uint)packed;
            nuint nextBit = (nuint)BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            nuint pChildBase = (nuint)(uint)(~Unsafe.Add(ref payloadsRef, pNode));
            nodeId = (nuint)(uint)Unsafe.Add(ref childrenRef, pChildBase + nextBit);
            if (pMask != 0) top = ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
        }
    }

    private int CountMaskedChildren(int childBase, uint mask)
    {
        ref int payloadsRef = ref MemoryMarshal.GetArrayDataReference(_nodePayloads);
        ref int countsRef = ref MemoryMarshal.GetArrayDataReference(_nodeCounts);
        ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
        if (_isPackedContiguous)
        {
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
                found += rp + Unsafe.Add(ref countsRef, (nuint)right) - lp;
            }
            return found;
        }
        int total = 0;
        do
        {
            int bit = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            total += CountSubtree(Unsafe.Add(ref childrenRef, (nuint)(childBase + bit)));
        } while (mask != 0);
        return total;
    }

    private int CountSubtree(int nodeId)
    {
        int count = _nodeCounts[nodeId];
        int payload = _nodePayloads[nodeId];
        if (payload >= 0) return count;
        int total = 0;
        int cb = ~payload;
        for (int i = 0; i < count; i++) total += CountSubtree(_children[cb + i]);
        return total;
    }

    private int CountIntersectionsNode(int nodeId, in Rectangle bounds)
    {
        int payload = _nodePayloads[nodeId];
        ref BoxBlock4 b0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_blocks), (nuint)(nodeId * _blocksPerNode));
        BoxBlock4.TestGenericBlocks(ref b0, _blocksPerNode,
            Vector256.Create(bounds.MinX), Vector256.Create(bounds.MaxX),
            Vector256.Create(bounds.MinY), Vector256.Create(bounds.MaxY), out ulong lo, out ulong hi);
        if ((lo | hi) == 0) return 0;
        if (payload >= 0) return BitOperations.PopCount(lo) + BitOperations.PopCount(hi);
        int found = 0;
        int cb = ~payload;
        while (lo != 0)
        {
            int bit = BitOperations.TrailingZeroCount(lo);
            lo &= lo - 1;
            int childId = _children[cb + bit];
            found += BoxBlock4.BoxContained(ref b0, (nuint)bit, bounds.MinX, bounds.MaxX, bounds.MinY, bounds.MaxY)
                ? CountSubtree(childId)
                : CountIntersectionsNode(childId, in bounds);
        }
        while (hi != 0)
        {
            int bit = 64 + BitOperations.TrailingZeroCount(hi);
            hi &= hi - 1;
            int childId = _children[cb + bit];
            found += BoxBlock4.BoxContained(ref b0, (nuint)bit, bounds.MinX, bounds.MaxX, bounds.MinY, bounds.MaxY)
                ? CountSubtree(childId)
                : CountIntersectionsNode(childId, in bounds);
        }
        return found;
    }

    /// <summary>Visits intersecting values with a zero-allocation struct visitor and returns the number of items visited.</summary>
    public int Search<TVisitor>(Rectangle bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int visited = 0;
        SearchVisitorCore(in bounds, ref visitor, ref visited);
        return visited;
    }

    internal bool SearchVisitorCore<TVisitor>(in Rectangle bounds, ref TVisitor visitor, ref int visited)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int root = _root;
        if (_nodeCounts[root] == 0) return true;
        Rectangle rootBounds = _nodeBounds[root];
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

    private bool SearchVisitorNode<TVisitor>(int nodeId, in Rectangle bounds, ref TVisitor visitor, ref int visited)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        int payload = _nodePayloads[nodeId];
        ref BoxBlock4 b0 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_blocks), (nuint)(nodeId * _blocksPerNode));
        if (_blocksPerNode == 4)
        {
            uint mask = BoxBlock4.Test4Blocks(ref b0,
                Vector256.Create(bounds.MinX), Vector256.Create(bounds.MaxX),
                Vector256.Create(bounds.MinY), Vector256.Create(bounds.MaxY));
            if (mask == 0) return true;
            if (payload >= 0)
            {
                ref T valsRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
                do
                {
                    nuint bit = (nuint)BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;
                    visited++;
                    if (!visitor.Visit(Unsafe.Add(ref valsRef, bit))) return false;
                } while (mask != 0);
                return true;
            }
            int childBase = ~payload;
            ref int childrenRef = ref MemoryMarshal.GetArrayDataReference(_children);
            do
            {
                int bit = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                if (!SearchVisitorNode(Unsafe.Add(ref childrenRef, (nuint)(childBase + bit)), in bounds, ref visitor, ref visited))
                    return false;
            } while (mask != 0);
            return true;
        }

        BoxBlock4.TestGenericBlocks(ref b0, _blocksPerNode,
            Vector256.Create(bounds.MinX), Vector256.Create(bounds.MaxX),
            Vector256.Create(bounds.MinY), Vector256.Create(bounds.MaxY), out ulong lo, out ulong hi);
        if ((lo | hi) == 0) return true;
        if (payload >= 0)
        {
            ref T valsRef = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_values), (nuint)payload);
            while (lo != 0)
            {
                nuint bit = (nuint)BitOperations.TrailingZeroCount(lo);
                lo &= lo - 1;
                visited++;
                if (!visitor.Visit(Unsafe.Add(ref valsRef, bit))) return false;
            }
            while (hi != 0)
            {
                nuint bit = (nuint)(64 + BitOperations.TrailingZeroCount(hi));
                hi &= hi - 1;
                visited++;
                if (!visitor.Visit(Unsafe.Add(ref valsRef, bit))) return false;
            }
            return true;
        }
        int cb = ~payload;
        while (lo != 0)
        {
            int bit = BitOperations.TrailingZeroCount(lo);
            lo &= lo - 1;
            if (!SearchVisitorNode(_children[cb + bit], in bounds, ref visitor, ref visited)) return false;
        }
        while (hi != 0)
        {
            int bit = 64 + BitOperations.TrailingZeroCount(hi);
            hi &= hi - 1;
            if (!SearchVisitorNode(_children[cb + bit], in bounds, ref visitor, ref visited)) return false;
        }
        return true;
    }
}
