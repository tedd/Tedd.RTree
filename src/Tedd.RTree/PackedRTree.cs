using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>An immutable, packed two-dimensional spatial index with double coordinates.</summary>
/// <remarks>Construction copies entries into owned storage. Concurrent searches require separate result lists.
/// An optional workspace is exclusive scratch storage during construction and is not retained.</remarks>
/// <typeparam name="T">The indexed value type.</typeparam>
public sealed class PackedRTree<T> : IReadOnlySpatialIndex<Rectangle, T>
{
    // Fixed inline stack (24 frames >= max tree height 16 for 2^31 items at min capacity 4).
    // Avoids dynamic stackalloc probes, rbp frame setup, and GS security cookies.
    [InlineArray(24)]
    private struct PackedFrameStack { private ulong _0; }

    private struct GenericStackFrame
    {
        public int Level;
        public int NodeIndex;
        public ulong MaskLo;
        public ulong MaskHi;
    }

    [InlineArray(24)]
    private struct GenericFrameStack { private GenericStackFrame _0; }

    private readonly BoxBlock4[] _blocks;
    private readonly BranchBlock8[]? _branchBlocks;
    private readonly T[] _values;
    private readonly int[] _levelBlockStarts;
    private readonly int[] _spans;
    private readonly int _capacity;
    private readonly int _blocksPerNode;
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
        _blocksPerNode = (maxEntries + 3) >> 2;
        Count = items.Count;
        if (Count == 0)
        {
            _blocks = [];
            _branchBlocks = null;
            _values = [];
            _levelBlockStarts = [];
            _spans = [];
            return;
        }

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
            sourceArray = new SpatialEntry<T>[Count];
            for (int i = 0; i < sourceArray.Length; i++) sourceArray[i] = items[i];
            source = sourceArray;
        }

        workspace?.EnsureCapacity(Count);
        int[]? rentedOrder = null, rentedScratch = null;
        uint[]? rentedKeys = null;
        try
        {
            Span<int> levelBlockStarts = stackalloc int[32];
            Span<int> levelNodes = stackalloc int[32];
            Span<int> spans = stackalloc int[32];
            int levels = 0;
            int childCount = Count;
            int span = 1;
            while (true)
            {
                int nodes = (childCount - 1) / _capacity + 1;
                levelNodes[levels] = nodes;
                spans[levels] = span;
                levels++;
                if (nodes <= 1) break;
                childCount = nodes;
                span = checked(span * _capacity);
            }

            if (_blocksPerNode == 4 && levels > 1)
            {
                // Level 0 (leaves) uses exact double BoxBlock4s; levels >= 1 use 2x smaller
                // conservative float BranchBlock8s (2 blocks/node = 256 B = 4 cache lines).
                levelBlockStarts[0] = 0;
                int totalBranchBlocks = 0;
                for (int level = 1; level < levels; level++)
                {
                    levelBlockStarts[level] = totalBranchBlocks;
                    totalBranchBlocks = checked(totalBranchBlocks + checked(levelNodes[level] * 2));
                }
                _levelBlockStarts = levelBlockStarts[..levels].ToArray();
                _spans = spans[..levels].ToArray();
                _blocks = GC.AllocateUninitializedArray<BoxBlock4>(checked(levelNodes[0] * 4));
                _branchBlocks = GC.AllocateUninitializedArray<BranchBlock8>(totalBranchBlocks);
            }
            else
            {
                int totalBlocks = 0;
                for (int level = 0; level < levels; level++)
                {
                    levelBlockStarts[level] = totalBlocks;
                    totalBlocks = checked(totalBlocks + checked(levelNodes[level] * _blocksPerNode));
                }
                _levelBlockStarts = levelBlockStarts[..levels].ToArray();
                _spans = spans[..levels].ToArray();
                _blocks = GC.AllocateUninitializedArray<BoxBlock4>(totalBlocks);
                _branchBlocks = null;
            }
            _values = RuntimeHelpers.IsReferenceOrContainsReferences<T>()
                ? new T[Count]
                : GC.AllocateUninitializedArray<T>(Count);

            int[] orderArray = workspace is null
                ? (rentedOrder = ArrayPool<int>.Shared.Rent(Count))
                : workspace.Order;
            uint[] keysArray = workspace is null
                ? (rentedKeys = ArrayPool<uint>.Shared.Rent(Count))
                : workspace.HilbertKeysArray;

            long lastL3Bytes = L3Topology.Current.LastDomain.CacheSizeBytes;
            bool allowMultiL3 = lastL3Bytes > 0 ? (long)Count * 80 > lastL3Bytes : Count >= 262_144;
            int buildWorkers = sourceArray is not null
                ? AdaptiveShardExecutor.ChooseWorkerCount(Count, minUnitsPerWorker: 4096, allowMultiL3: allowMultiL3, physicalCoresOnly: true, isBarrierHeavy: true)
                : 1;

            if (buildWorkers > 1 && Count >= 8192)
            {
                _extent = RunFusedParallelBuild(sourceArray!, keysArray, orderArray, levelNodes[..levels], buildWorkers);
            }
            else
            {
                Span<int> order = orderArray.AsSpan(0, Count);
                Span<uint> keys = keysArray.AsSpan(0, Count);
                Rectangle extent = Rectangle.UnionAll(source);
                _extent = extent;
                double minX = extent.MinX * 0.5, minY = extent.MinY * 0.5;
                double width = extent.MaxX * 0.5 - minX, height = extent.MaxY * 0.5 - minY;
                double scaleX = width > 0 ? 65535 / width : 0, scaleY = height > 0 ? 65535 / height : 0;

                if (Count < 2048)
                {
                    PackedKeyEncoding.Fill(source, keys, order, minX, minY, width, height, scaleX, scaleY);
                    keys.Sort(order);
                }
                else
                {
                    PackedKeyEncoding.FillKeysOnly(source, keys, minX, minY, width, height, scaleX, scaleY);
                    Span<int> scratch = workspace is null
                        ? (rentedScratch = ArrayPool<int>.Shared.Rent(Count)).AsSpan(0, Count)
                        : workspace.HilbertScatter(Count);
                    HilbertOrder.SortIndices(keys, order, scratch);
                }

                PackLeafLevelRange(source, order, 0, levelNodes[0]);
                if (_branchBlocks is not null)
                {
                    PackBranchLevel1FloatRange(levelNodes[0], _levelBlockStarts[1], 0, levelNodes[1]);
                    for (int level = 2; level < levels; level++)
                    {
                        PackBranchLevelUpperFloatRange(
                            _levelBlockStarts[level - 1],
                            levelNodes[level - 1],
                            _levelBlockStarts[level],
                            0,
                            levelNodes[level]);
                    }
                }
                else
                {
                    for (int level = 1; level < levels; level++)
                    {
                        PackBranchLevelRange(
                            _levelBlockStarts[level - 1],
                            levelNodes[level - 1],
                            _levelBlockStarts[level],
                            0,
                            levelNodes[level]);
                    }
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

    // Single-wave fused parallel build: executes extent union, SIMD Hilbert key encoding + MSD-256
    // histogram, MSD scatter, L1-resident bucket sorting, AoSoA leaf packing, and branch level packing
    // inside ONE AdaptiveShardExecutor wave synchronized by lock-free spin barriers (zero OS wakeups).
    private sealed class FusedParallelBuildJob : AdaptiveShardExecutor.IWaveJob
    {
        public PackedRTree<T> Tree = null!;
        public SpatialEntry<T>[] Source = null!;
        public uint[] Keys = null!;
        public int[] Order = null!;
        public ulong[] Packed = null!;
        public int[] WorkerHists = null!;
        public int[] BucketStarts = null!;
        public Rectangle[] Partials = null!;
        public int[] LevelNodes = null!;
        public int Levels;
        public int Count;
        public int MaxBucketSize;
        public Rectangle Extent;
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

            // Phase 1: Parallel extent reduction.
            Partials[workerId * 4] = Rectangle.UnionAll(Source.AsSpan(start, len));
            Barrier.SignalAndWait(workerCount, ref localSense);

            if (workerId == 0)
            {
                Rectangle ext = Partials[0];
                for (int w = 1; w < workerCount; w++)
                    ext = Rectangle.Union(ext, Partials[w * 4]);
                Extent = ext;
                MinX = ext.MinX * 0.5;
                MinY = ext.MinY * 0.5;
                Width = ext.MaxX * 0.5 - MinX;
                Height = ext.MaxY * 0.5 - MinY;
                ScaleX = Width > 0 ? 65535 / Width : 0;
                ScaleY = Height > 0 ? 65535 / Height : 0;
            }
            Barrier.SignalAndWait(workerCount, ref localSense);

            // Phase 2 (Fused): Parallel AVX2 Hilbert key encoding + per-worker MSD-256 top-byte histogram.
            PackedKeyEncoding.FillKeysAndTopByteHist(
                Source.AsSpan(start, len),
                Keys.AsSpan(start, len),
                WorkerHists.AsSpan(workerId << 8, 256),
                MinX, MinY, Width, Height, ScaleX, ScaleY);
            Barrier.SignalAndWait(workerCount, ref localSense);

            if (workerId == 0)
            {
                int running = 0;
                int maxBucket = 0;
                int[] wh = WorkerHists;
                int[] bs = BucketStarts;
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
                // Phase 3: Parallel MSD-256 scatter into disjoint bucket ranges as packed ulong (key|index).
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

                // Phase 4: Dynamic work-stealing sort of all 256 L1-resident MSD buckets -> Order[].
                // Private per-worker bucket scratch (~few KiB) stays in L1D with zero cross-worker sharing.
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
                                int lo = bs[b];
                                int hi = bs[b + 1];
                                int bLen = hi - lo;
                                if (bLen == 0) continue;
                                HilbertOrder.SortBucket24(
                                    ref Unsafe.Add(ref packedRef, (nuint)lo),
                                    ref scratchRef,
                                    orderPtr + lo, bLen, localHist);
                            }
                        }
                    }
                }
                finally
                {
                    ArrayPool<ulong>.Shared.Return(localScratch);
                }
                Barrier.SignalAndWait(workerCount, ref localSense);
            }

            // Phase 5: Parallel AoSoA leaf level packing.
            int leafNodes = LevelNodes[0];
            int leafStart = (int)((long)workerId * leafNodes / workerCount);
            int leafEnd = (int)((long)(workerId + 1) * leafNodes / workerCount);
            Tree.PackLeafLevelRange(Source.AsSpan(0, n), Order.AsSpan(0, n), leafStart, leafEnd);
            Barrier.SignalAndWait(workerCount, ref localSense);

            // Phase 6: Bottom-up branch levels (parallel when upperNodes >= 64, else worker 0 finishes top levels).
            bool useFloatBranches = Tree._branchBlocks is not null;
            for (int level = 1; level < Levels; level++)
            {
                int upperNodes = LevelNodes[level];
                if (upperNodes >= 64)
                {
                    int uStart = (int)((long)workerId * upperNodes / workerCount);
                    int uEnd = (int)((long)(workerId + 1) * upperNodes / workerCount);
                    if (useFloatBranches)
                    {
                        if (level == 1)
                            Tree.PackBranchLevel1FloatRange(LevelNodes[0], Tree._levelBlockStarts[1], uStart, uEnd);
                        else
                            Tree.PackBranchLevelUpperFloatRange(
                                Tree._levelBlockStarts[level - 1], LevelNodes[level - 1],
                                Tree._levelBlockStarts[level], uStart, uEnd);
                    }
                    else
                    {
                        Tree.PackBranchLevelRange(
                            Tree._levelBlockStarts[level - 1], LevelNodes[level - 1],
                            Tree._levelBlockStarts[level], uStart, uEnd);
                    }
                    Barrier.SignalAndWait(workerCount, ref localSense);
                }
                else
                {
                    if (workerId == 0)
                    {
                        for (int rem = level; rem < Levels; rem++)
                        {
                            if (useFloatBranches)
                            {
                                if (rem == 1)
                                    Tree.PackBranchLevel1FloatRange(LevelNodes[0], Tree._levelBlockStarts[1], 0, LevelNodes[1]);
                                else
                                    Tree.PackBranchLevelUpperFloatRange(
                                        Tree._levelBlockStarts[rem - 1], LevelNodes[rem - 1],
                                        Tree._levelBlockStarts[rem], 0, LevelNodes[rem]);
                            }
                            else
                            {
                                Tree.PackBranchLevelRange(
                                    Tree._levelBlockStarts[rem - 1], LevelNodes[rem - 1],
                                    Tree._levelBlockStarts[rem], 0, LevelNodes[rem]);
                            }
                        }
                    }
                    break;
                }
            }
        }
    }

    private Rectangle RunFusedParallelBuild(
        SpatialEntry<T>[] source, uint[] keys, int[] order, ReadOnlySpan<int> levelNodesSpan, int workers)
    {
        ulong[] packed = ArrayPool<ulong>.Shared.Rent(Count);
        int[] workerHists = ArrayPool<int>.Shared.Rent(workers * 256);
        int[] bucketStarts = ArrayPool<int>.Shared.Rent(257);
        Rectangle[] partials = ArrayPool<Rectangle>.Shared.Rent(workers * 4);
        int[] levelNodes = ArrayPool<int>.Shared.Rent(levelNodesSpan.Length);
        try
        {
            workerHists.AsSpan(0, workers * 256).Clear();
            levelNodesSpan.CopyTo(levelNodes);
            var job = new FusedParallelBuildJob
            {
                Tree = this,
                Source = source,
                Keys = keys,
                Order = order,
                Packed = packed,
                WorkerHists = workerHists,
                BucketStarts = bucketStarts,
                Partials = partials,
                LevelNodes = levelNodes,
                Levels = levelNodesSpan.Length,
                Count = Count
            };
            job.Barrier.Init(workers);
            AdaptiveShardExecutor.Run(workers, job, confineAllToLastL3: workers <= AdaptiveShardExecutor.LastL3LogicalCount);
            return job.Extent;
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(packed);
            ArrayPool<int>.Shared.Return(workerHists);
            ArrayPool<int>.Shared.Return(bucketStarts);
            ArrayPool<Rectangle>.Shared.Return(partials);
            ArrayPool<int>.Shared.Return(levelNodes);
        }
    }

    private void PackLeafLevelRange(ReadOnlySpan<SpatialEntry<T>> source, ReadOnlySpan<int> order, int nodeStart, int nodeEnd)
    {
        int capacity = _capacity;
        int blocksPerNode = _blocksPerNode;
        int totalCount = Count;
        ref SpatialEntry<T> srcRef = ref MemoryMarshal.GetReference(source);
        ref int orderRef = ref MemoryMarshal.GetReference(order);
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);

        for (int node = nodeStart; node < nodeEnd; node++)
        {
            int itemStart = node * capacity;
            int nodeCount = Math.Min(capacity, totalCount - itemStart);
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
            {
                BoxBlock4.FillEmpty(ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + b)));
            }
        }
    }

    private void PackBranchLevel1FloatRange(int lowerNodeCount, int upperBlockStart, int nodeStart, int nodeEnd)
    {
        int capacity = _capacity;
        ref BoxBlock4 leafBlocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref BranchBlock8 dstRef = ref MemoryMarshal.GetArrayDataReference(_branchBlocks!);

        for (int node = nodeStart; node < nodeEnd; node++)
        {
            int childStart = node * capacity;
            int childCount = Math.Min(capacity, lowerNodeCount - childStart);
            int dstBase = upperBlockStart + (node << 1);

            ref BranchBlock8 blk0 = ref Unsafe.Add(ref dstRef, (nuint)dstBase);
            ref BranchBlock8 blk1 = ref Unsafe.Add(ref dstRef, (nuint)(dstBase + 1));
            if (childCount < 8) BranchBlock8.FillEmpty(ref blk0);
            if (childCount < 16) BranchBlock8.FillEmpty(ref blk1);

            int firstHalf = Math.Min(childCount, 8);
            ref float p0 = ref blk0.MinX0;
            for (int lane = 0; lane < firstHalf; lane++)
            {
                BoxBlock4.UnionBlocks(ref leafBlocksRef, (childStart + lane) << 2, 4,
                    out double minX, out double maxX, out double minY, out double maxY);
                Unsafe.Add(ref p0, (nuint)lane) = BranchBlock8.RoundDown(minX);
                Unsafe.Add(ref p0, (nuint)(lane + 8)) = BranchBlock8.RoundUp(maxX);
                Unsafe.Add(ref p0, (nuint)(lane + 16)) = BranchBlock8.RoundDown(minY);
                Unsafe.Add(ref p0, (nuint)(lane + 24)) = BranchBlock8.RoundUp(maxY);
            }

            if (childCount > 8)
            {
                int secondHalf = childCount - 8;
                ref float p1 = ref blk1.MinX0;
                for (int lane = 0; lane < secondHalf; lane++)
                {
                    BoxBlock4.UnionBlocks(ref leafBlocksRef, (childStart + 8 + lane) << 2, 4,
                        out double minX, out double maxX, out double minY, out double maxY);
                    Unsafe.Add(ref p1, (nuint)lane) = BranchBlock8.RoundDown(minX);
                    Unsafe.Add(ref p1, (nuint)(lane + 8)) = BranchBlock8.RoundUp(maxX);
                    Unsafe.Add(ref p1, (nuint)(lane + 16)) = BranchBlock8.RoundDown(minY);
                    Unsafe.Add(ref p1, (nuint)(lane + 24)) = BranchBlock8.RoundUp(maxY);
                }
            }
        }
    }

    private void PackBranchLevelUpperFloatRange(int lowerBlockStart, int lowerNodeCount, int upperBlockStart, int nodeStart, int nodeEnd)
    {
        int capacity = _capacity;
        ref BranchBlock8 branchRef = ref MemoryMarshal.GetArrayDataReference(_branchBlocks!);

        for (int node = nodeStart; node < nodeEnd; node++)
        {
            int childStart = node * capacity;
            int childCount = Math.Min(capacity, lowerNodeCount - childStart);
            int dstBase = upperBlockStart + (node << 1);

            ref BranchBlock8 blk0 = ref Unsafe.Add(ref branchRef, (nuint)dstBase);
            ref BranchBlock8 blk1 = ref Unsafe.Add(ref branchRef, (nuint)(dstBase + 1));
            if (childCount < 8) BranchBlock8.FillEmpty(ref blk0);
            if (childCount < 16) BranchBlock8.FillEmpty(ref blk1);

            int firstHalf = Math.Min(childCount, 8);
            ref float p0 = ref blk0.MinX0;
            for (int lane = 0; lane < firstHalf; lane++)
            {
                BranchBlock8.Union2Blocks(ref Unsafe.Add(ref branchRef, (nuint)(lowerBlockStart + ((childStart + lane) << 1))),
                    out float minX, out float maxX, out float minY, out float maxY);
                Unsafe.Add(ref p0, (nuint)lane) = minX;
                Unsafe.Add(ref p0, (nuint)(lane + 8)) = maxX;
                Unsafe.Add(ref p0, (nuint)(lane + 16)) = minY;
                Unsafe.Add(ref p0, (nuint)(lane + 24)) = maxY;
            }

            if (childCount > 8)
            {
                int secondHalf = childCount - 8;
                ref float p1 = ref blk1.MinX0;
                for (int lane = 0; lane < secondHalf; lane++)
                {
                    BranchBlock8.Union2Blocks(ref Unsafe.Add(ref branchRef, (nuint)(lowerBlockStart + ((childStart + 8 + lane) << 1))),
                        out float minX, out float maxX, out float minY, out float maxY);
                    Unsafe.Add(ref p1, (nuint)lane) = minX;
                    Unsafe.Add(ref p1, (nuint)(lane + 8)) = maxX;
                    Unsafe.Add(ref p1, (nuint)(lane + 16)) = minY;
                    Unsafe.Add(ref p1, (nuint)(lane + 24)) = maxY;
                }
            }
        }
    }

    private void PackBranchLevelRange(int lowerBlockStart, int lowerNodeCount, int upperBlockStart, int nodeStart, int nodeEnd)
    {
        int capacity = _capacity;
        int blocksPerNode = _blocksPerNode;
        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);

        for (int node = nodeStart; node < nodeEnd; node++)
        {
            int childStart = node * capacity;
            int childCount = Math.Min(capacity, lowerNodeCount - childStart);
            int dstBlockBase = upperBlockStart + node * blocksPerNode;
            int fullBlocks = childCount >> 2;

            for (int b = 0; b < fullBlocks; b++)
            {
                int cBase = childStart + (b << 2);
                BoxBlock4.UnionBlocks(ref blocksRef, lowerBlockStart + cBase * blocksPerNode, blocksPerNode, out double minX0, out double maxX0, out double minY0, out double maxY0);
                BoxBlock4.UnionBlocks(ref blocksRef, lowerBlockStart + (cBase + 1) * blocksPerNode, blocksPerNode, out double minX1, out double maxX1, out double minY1, out double maxY1);
                BoxBlock4.UnionBlocks(ref blocksRef, lowerBlockStart + (cBase + 2) * blocksPerNode, blocksPerNode, out double minX2, out double maxX2, out double minY2, out double maxY2);
                BoxBlock4.UnionBlocks(ref blocksRef, lowerBlockStart + (cBase + 3) * blocksPerNode, blocksPerNode, out double minX3, out double maxX3, out double minY3, out double maxY3);

                ref BoxBlock4 blk = ref Unsafe.Add(ref blocksRef, (nuint)(dstBlockBase + b));
                blk.MinX0 = minX0; blk.MinX1 = minX1; blk.MinX2 = minX2; blk.MinX3 = minX3;
                blk.MaxX0 = maxX0; blk.MaxX1 = maxX1; blk.MaxX2 = maxX2; blk.MaxX3 = maxX3;
                blk.MinY0 = minY0; blk.MinY1 = minY1; blk.MinY2 = minY2; blk.MinY3 = minY3;
                blk.MaxY0 = maxY0; blk.MaxY1 = maxY1; blk.MaxY2 = maxY2; blk.MaxY3 = maxY3;
            }

            int rem = childCount & 3;
            int nextBlock = fullBlocks;
            if (rem != 0)
            {
                ref BoxBlock4 blk = ref Unsafe.Add(ref blocksRef, (nuint)(dstBlockBase + nextBlock));
                BoxBlock4.FillEmpty(ref blk);
                ref double p = ref blk.MinX0;
                int cBase = childStart + (fullBlocks << 2);
                for (int lane = 0; lane < rem; lane++)
                {
                    BoxBlock4.UnionBlocks(ref blocksRef, lowerBlockStart + (cBase + lane) * blocksPerNode, blocksPerNode,
                        out double minX, out double maxX, out double minY, out double maxY);
                    Unsafe.Add(ref p, (nuint)lane) = minX;
                    Unsafe.Add(ref p, (nuint)(lane + 4)) = maxX;
                    Unsafe.Add(ref p, (nuint)(lane + 8)) = minY;
                    Unsafe.Add(ref p, (nuint)(lane + 12)) = maxY;
                }
                nextBlock++;
            }

            for (int b = nextBlock; b < blocksPerNode; b++)
            {
                BoxBlock4.FillEmpty(ref Unsafe.Add(ref blocksRef, (nuint)(dstBlockBase + b)));
            }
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
        return _blocksPerNode == 4
            ? SearchIterative16(in bounds, results)
            : SearchIterativeGeneric(in bounds, results);
    }

    // Compact iterative AVX2 kernel for capacity 13..16 (including default 16):
    // Branch levels (level > 0) test 16 conservative outward-rounded float envelopes in 2 BranchBlock8s
    // (256 B = 4 cache lines, 8 vcmpps + 2 vmovmskps); leaves (level == 0) test exact double BoxBlock4s.
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterative16(in Rectangle bounds, List<T> results)
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        int totalCount = Count;

        // Single-leaf fast path (levels == 1 => _branchBlocks is null).
        if (_branchBlocks is null)
        {
            uint leafMask = BoxBlock4.Test4Blocks(ref blocksRef, vqMinX, vqMaxX, vqMinY, vqMaxY);
            return leafMask == 0 ? 0 : LeafAppend.AppendMasked16(results, ref valsRef, leafMask, 16 <= (nuint)totalCount);
        }

        Vector256<float> vfqMinXDn = Vector256.Create(BranchBlock8.RoundDown(bounds.MinX));
        Vector256<float> vfqMaxXUp = Vector256.Create(BranchBlock8.RoundUp(bounds.MaxX));
        Vector256<float> vfqMinYDn = Vector256.Create(BranchBlock8.RoundDown(bounds.MinY));
        Vector256<float> vfqMaxYUp = Vector256.Create(BranchBlock8.RoundUp(bounds.MaxY));

        float qMinXUp = BranchBlock8.RoundUp(bounds.MinX);
        float qMaxXDn = BranchBlock8.RoundDown(bounds.MaxX);
        float qMinYUp = BranchBlock8.RoundUp(bounds.MinY);
        float qMaxYDn = BranchBlock8.RoundDown(bounds.MaxY);
        bool canContain = qMaxXDn > qMinXUp && qMaxYDn > qMinYUp;

        ref BranchBlock8 branchRef = ref MemoryMarshal.GetArrayDataReference(_branchBlocks);
        ref int levelStartsRef = ref MemoryMarshal.GetArrayDataReference(_levelBlockStarts);
        ref int spansRef = ref MemoryMarshal.GetArrayDataReference(_spans);
        int capacity = _capacity;

        Unsafe.SkipInit(out PackedFrameStack stackBuf);
        ref ulong stackRef = ref Unsafe.As<PackedFrameStack, ulong>(ref stackBuf);
        int sp = 0;

        int level = _levelBlockStarts.Length - 1;
        int nodeIdx = 0;
        int found = 0;

        while (true)
        {
            if (level == 0)
            {
                ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, (nuint)(nodeIdx << 2));
                uint mask = BoxBlock4.Test4Blocks(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);
                if (mask != 0)
                {
                    nuint itemBase = (nuint)(nodeIdx * capacity);
                    found += LeafAppend.AppendMasked16(results, ref Unsafe.Add(ref valsRef, itemBase), mask, itemBase + 16 <= (nuint)totalCount);
                }
            }
            else
            {
                nuint branchBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + (nodeIdx << 1));
                ref BranchBlock8 br0 = ref Unsafe.Add(ref branchRef, branchBase);
                uint mask = BranchBlock8.Test2Blocks(ref br0, vfqMinXDn, vfqMaxXUp, vfqMinYDn, vfqMaxYUp);
                if (mask != 0)
                {
                    if (canContain)
                    {
                        uint contained = mask & BranchBlock8.Test2BlocksContainedBy(ref br0, qMinXUp, qMaxXDn, qMinYUp, qMaxYDn);
                        if (contained != 0)
                        {
                            found += AddMaskedSubtrees(results, _values, nodeIdx * capacity, Unsafe.Add(ref spansRef, (nuint)level), totalCount, contained);
                            mask &= ~contained;
                        }
                    }

                    if (mask != 0)
                    {
                        Unsafe.Add(ref stackRef, (nuint)sp++) = ((ulong)(uint)level << 48) | ((ulong)mask << 32) | (uint)nodeIdx;
                    }
                }
            }

            if (sp == 0)
                return found;

            ref ulong top = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
            ulong packed = top;
            uint pMask = (uint)(packed >> 32) & 0xFFFFu;
            int pLevel = (int)(packed >> 48);
            int pNode = (int)(uint)packed;

            int nextBit = BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            if (pMask != 0)
                top = ((ulong)(uint)pLevel << 48) | ((ulong)pMask << 32) | (uint)pNode;
            else
                sp--;

            level = pLevel - 1;
            nodeIdx = pNode * capacity + nextBit;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int AddMaskedSubtrees(List<T> results, T[] values, int childBase, int childSpan, int totalCount, uint mask)
    {
        int found = 0;
        while (mask != 0)
        {
            int runStartBit = BitOperations.TrailingZeroCount(mask);
            uint shifted = mask >> runStartBit;
            int runLen = BitOperations.TrailingZeroCount(~shifted);
            mask ^= ((1u << runLen) - 1u) << runStartBit;

            int first = (childBase + runStartBit) * childSpan;
            int count = Math.Min(runLen * childSpan, totalCount - first);
            results.AddRange(values.AsSpan(first, count));
            found += count;
        }
        return found;
    }

    // General iterative AoSoA kernel for any capacity 4..128.
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchIterativeGeneric(in Rectangle bounds, List<T> results)
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int levelStartsRef = ref MemoryMarshal.GetArrayDataReference(_levelBlockStarts);
        ref int spansRef = ref MemoryMarshal.GetArrayDataReference(_spans);
        int capacity = _capacity;
        int blocksPerNode = _blocksPerNode;
        int totalCount = Count;

        Unsafe.SkipInit(out GenericFrameStack stackBuf);
        ref GenericStackFrame stackRef = ref Unsafe.As<GenericFrameStack, GenericStackFrame>(ref stackBuf);
        int sp = 0;

        int level = _levelBlockStarts.Length - 1;
        int nodeIdx = 0;
        int found = 0;

        while (true)
        {
            nuint blockBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + nodeIdx * blocksPerNode);
            ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, blockBase);
            BoxBlock4.TestGenericBlocks(ref b0, blocksPerNode, vqMinX, vqMaxX, vqMinY, vqMaxY, out ulong maskLo, out ulong maskHi);

            if ((maskLo | maskHi) != 0)
            {
                if (level == 0)
                {
                    nuint itemBase = (nuint)(nodeIdx * capacity);
                    while (maskLo != 0)
                    {
                        nuint bit = (nuint)BitOperations.TrailingZeroCount(maskLo);
                        maskLo &= maskLo - 1;
                        results.Add(Unsafe.Add(ref valsRef, itemBase + bit));
                        found++;
                    }
                    while (maskHi != 0)
                    {
                        nuint bit = (nuint)(64 + BitOperations.TrailingZeroCount(maskHi));
                        maskHi &= maskHi - 1;
                        results.Add(Unsafe.Add(ref valsRef, itemBase + bit));
                        found++;
                    }
                }
                else
                {
                    Unsafe.Add(ref stackRef, (nuint)sp++) = new GenericStackFrame
                    {
                        Level = level,
                        NodeIndex = nodeIdx,
                        MaskLo = maskLo,
                        MaskHi = maskHi
                    };
                }
            }

            bool descended = false;
            while (sp > 0)
            {
                ref GenericStackFrame frame = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
                int pLevel = frame.Level;
                int pNode = frame.NodeIndex;
                nuint pBlockBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)pLevel) + pNode * blocksPerNode);
                ref BoxBlock4 pb0 = ref Unsafe.Add(ref blocksRef, pBlockBase);
                if (AdvanceInternalFrame(ref pb0, ref frame.MaskLo, ref frame.MaskHi, pNode * capacity,
                    Unsafe.Add(ref spansRef, (nuint)pLevel), totalCount,
                    vqMinX.ToScalar(), vqMaxX.ToScalar(), vqMinY.ToScalar(), vqMaxY.ToScalar(),
                    results, ref found, out int nextNode))
                {
                    if ((frame.MaskLo | frame.MaskHi) == 0) sp--;
                    level = pLevel - 1;
                    nodeIdx = nextNode;
                    descended = true;
                    break;
                }
                sp--;
            }

            if (!descended) return found;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool AdvanceInternalFrame(
        ref BoxBlock4 b0, ref ulong maskLo, ref ulong maskHi,
        int childBase, int childSpan, int totalCount,
        double qMinX, double qMaxX, double qMinY, double qMaxY,
        List<T> results, ref int found, out int nextNode)
    {
        while (maskLo != 0)
        {
            int bit = BitOperations.TrailingZeroCount(maskLo);
            maskLo &= maskLo - 1;
            if (BoxBlock4.BoxContained(ref b0, (nuint)bit, qMinX, qMaxX, qMinY, qMaxY))
            {
                int first = (childBase + bit) * childSpan;
                int count = Math.Min(childSpan, totalCount - first);
                results.AddRange(_values.AsSpan(first, count));
                found += count;
            }
            else
            {
                nextNode = childBase + bit;
                return true;
            }
        }
        while (maskHi != 0)
        {
            int bit = 64 + BitOperations.TrailingZeroCount(maskHi);
            maskHi &= maskHi - 1;
            if (BoxBlock4.BoxContained(ref b0, (nuint)bit, qMinX, qMaxX, qMinY, qMaxY))
            {
                int first = (childBase + bit) * childSpan;
                int count = Math.Min(childSpan, totalCount - first);
                results.AddRange(_values.AsSpan(first, count));
                found += count;
            }
            else
            {
                nextNode = childBase + bit;
                return true;
            }
        }
        nextNode = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddSubtreeValues(List<T> results, T[] values, int first, int count) =>
        results.AddRange(values.AsSpan(first, count));

    /// <inheritdoc/>
    public List<T> Search(Rectangle bounds) { List<T> results = []; SearchCore(in bounds, results); return results; }

    private readonly struct PackedBatchRunner(PackedRTree<T> tree) : SearchBatchExecutor.ISearchRunner<Rectangle, T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int SearchOne(in Rectangle bounds, List<T> results) => tree.SearchCore(in bounds, results);
    }

    /// <inheritdoc/>
    public long SearchBatch(ReadOnlySpan<Rectangle> queries, ReadOnlySpan<List<T>> results, Span<int> counts) =>
        SearchBatchExecutor.Execute(new PackedBatchRunner(this), queries, results, counts);

    /// <summary>Returns whether any indexed entry intersects <paramref name="bounds"/> without allocating or reading values.</summary>
    public bool AnyIntersects(Rectangle bounds)
    {
        if (Count == 0 || !_extent.Intersects(bounds)) return false;
        if (bounds.Contains(_extent)) return true;
        return _blocksPerNode == 4
            ? AnyIntersects16(in bounds)
            : AnyIntersectsGeneric(in bounds);
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool AnyIntersects16(in Rectangle bounds)
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        if (_branchBlocks is null)
            return BoxBlock4.Test4Blocks(ref blocksRef, vqMinX, vqMaxX, vqMinY, vqMaxY) != 0;

        Vector256<float> vfqMinXDn = Vector256.Create(BranchBlock8.RoundDown(bounds.MinX));
        Vector256<float> vfqMaxXUp = Vector256.Create(BranchBlock8.RoundUp(bounds.MaxX));
        Vector256<float> vfqMinYDn = Vector256.Create(BranchBlock8.RoundDown(bounds.MinY));
        Vector256<float> vfqMaxYUp = Vector256.Create(BranchBlock8.RoundUp(bounds.MaxY));

        float qMinXUp = BranchBlock8.RoundUp(bounds.MinX);
        float qMaxXDn = BranchBlock8.RoundDown(bounds.MaxX);
        float qMinYUp = BranchBlock8.RoundUp(bounds.MinY);
        float qMaxYDn = BranchBlock8.RoundDown(bounds.MaxY);
        bool canContain = qMaxXDn > qMinXUp && qMaxYDn > qMinYUp;

        ref BranchBlock8 branchRef = ref MemoryMarshal.GetArrayDataReference(_branchBlocks);
        ref int levelStartsRef = ref MemoryMarshal.GetArrayDataReference(_levelBlockStarts);
        int capacity = _capacity;

        Unsafe.SkipInit(out PackedFrameStack stackBuf);
        ref ulong stackRef = ref Unsafe.As<PackedFrameStack, ulong>(ref stackBuf);
        int sp = 0;
        int level = _levelBlockStarts.Length - 1;
        int nodeIdx = 0;

        while (true)
        {
            if (level == 0)
            {
                if (BoxBlock4.Test4Blocks(ref Unsafe.Add(ref blocksRef, (nuint)(nodeIdx << 2)), vqMinX, vqMaxX, vqMinY, vqMaxY) != 0)
                    return true;
            }
            else
            {
                nuint branchBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + (nodeIdx << 1));
                ref BranchBlock8 br0 = ref Unsafe.Add(ref branchRef, branchBase);
                uint mask = BranchBlock8.Test2Blocks(ref br0, vfqMinXDn, vfqMaxXUp, vfqMinYDn, vfqMaxYUp);
                if (mask != 0)
                {
                    if (canContain && (mask & BranchBlock8.Test2BlocksContainedBy(ref br0, qMinXUp, qMaxXDn, qMinYUp, qMaxYDn)) != 0)
                        return true;
                    Unsafe.Add(ref stackRef, (nuint)sp++) = ((ulong)(uint)level << 48) | ((ulong)mask << 32) | (uint)nodeIdx;
                }
            }

            if (sp == 0) return false;
            ref ulong top = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
            ulong packed = top;
            uint pMask = (uint)(packed >> 32) & 0xFFFFu;
            int pLevel = (int)(packed >> 48);
            int pNode = (int)(uint)packed;
            int nextBit = BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            if (pMask != 0) top = ((ulong)(uint)pLevel << 48) | ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
            level = pLevel - 1;
            nodeIdx = pNode * capacity + nextBit;
        }
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool AnyIntersectsGeneric(in Rectangle bounds)
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref int levelStartsRef = ref MemoryMarshal.GetArrayDataReference(_levelBlockStarts);
        int capacity = _capacity;
        int blocksPerNode = _blocksPerNode;

        Unsafe.SkipInit(out GenericFrameStack stackBuf);
        ref GenericStackFrame stackRef = ref Unsafe.As<GenericFrameStack, GenericStackFrame>(ref stackBuf);
        int sp = 0;
        int level = _levelBlockStarts.Length - 1;
        int nodeIdx = 0;

        while (true)
        {
            nuint blockBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + nodeIdx * blocksPerNode);
            ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, blockBase);
            BoxBlock4.TestGenericBlocks(ref b0, blocksPerNode, vqMinX, vqMaxX, vqMinY, vqMaxY, out ulong maskLo, out ulong maskHi);
            if ((maskLo | maskHi) != 0)
            {
                if (level == 0) return true;
                Unsafe.Add(ref stackRef, (nuint)sp++) = new GenericStackFrame { Level = level, NodeIndex = nodeIdx, MaskLo = maskLo, MaskHi = maskHi };
            }

            if (sp == 0) return false;
            ref GenericStackFrame frame = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
            int nextBit;
            if (frame.MaskLo != 0) { nextBit = BitOperations.TrailingZeroCount(frame.MaskLo); frame.MaskLo &= frame.MaskLo - 1; }
            else { nextBit = 64 + BitOperations.TrailingZeroCount(frame.MaskHi); frame.MaskHi &= frame.MaskHi - 1; }
            int pLevel = frame.Level;
            int pNode = frame.NodeIndex;
            if ((frame.MaskLo | frame.MaskHi) == 0) sp--;
            level = pLevel - 1;
            nodeIdx = pNode * capacity + nextBit;
        }
    }

    /// <summary>Counts indexed entries intersecting <paramref name="bounds"/> without reading values or allocating a result list.</summary>
    public int CountIntersections(Rectangle bounds)
    {
        if (Count == 0 || !_extent.Intersects(bounds)) return 0;
        if (bounds.Contains(_extent)) return Count;
        return _blocksPerNode == 4
            ? CountIntersections16(in bounds)
            : CountIntersectionsGeneric(in bounds);
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int CountIntersections16(in Rectangle bounds)
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        if (_branchBlocks is null)
            return BitOperations.PopCount(BoxBlock4.Test4Blocks(ref blocksRef, vqMinX, vqMaxX, vqMinY, vqMaxY));

        Vector256<float> vfqMinXDn = Vector256.Create(BranchBlock8.RoundDown(bounds.MinX));
        Vector256<float> vfqMaxXUp = Vector256.Create(BranchBlock8.RoundUp(bounds.MaxX));
        Vector256<float> vfqMinYDn = Vector256.Create(BranchBlock8.RoundDown(bounds.MinY));
        Vector256<float> vfqMaxYUp = Vector256.Create(BranchBlock8.RoundUp(bounds.MaxY));

        float qMinXUp = BranchBlock8.RoundUp(bounds.MinX);
        float qMaxXDn = BranchBlock8.RoundDown(bounds.MaxX);
        float qMinYUp = BranchBlock8.RoundUp(bounds.MinY);
        float qMaxYDn = BranchBlock8.RoundDown(bounds.MaxY);
        bool canContain = qMaxXDn > qMinXUp && qMaxYDn > qMinYUp;

        ref BranchBlock8 branchRef = ref MemoryMarshal.GetArrayDataReference(_branchBlocks);
        ref int levelStartsRef = ref MemoryMarshal.GetArrayDataReference(_levelBlockStarts);
        ref int spansRef = ref MemoryMarshal.GetArrayDataReference(_spans);
        int capacity = _capacity;
        int totalCount = Count;

        Unsafe.SkipInit(out PackedFrameStack stackBuf);
        ref ulong stackRef = ref Unsafe.As<PackedFrameStack, ulong>(ref stackBuf);
        int sp = 0;
        int level = _levelBlockStarts.Length - 1;
        int nodeIdx = 0;
        int found = 0;

        while (true)
        {
            if (level == 0)
            {
                uint mask = BoxBlock4.Test4Blocks(ref Unsafe.Add(ref blocksRef, (nuint)(nodeIdx << 2)), vqMinX, vqMaxX, vqMinY, vqMaxY);
                found += BitOperations.PopCount(mask);
            }
            else
            {
                nuint branchBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + (nodeIdx << 1));
                ref BranchBlock8 br0 = ref Unsafe.Add(ref branchRef, branchBase);
                uint mask = BranchBlock8.Test2Blocks(ref br0, vfqMinXDn, vfqMaxXUp, vfqMinYDn, vfqMaxYUp);
                if (mask != 0)
                {
                    if (canContain)
                    {
                        uint contained = mask & BranchBlock8.Test2BlocksContainedBy(ref br0, qMinXUp, qMaxXDn, qMinYUp, qMaxYDn);
                        if (contained != 0)
                        {
                            found += CountMaskedSubtrees(nodeIdx * capacity, Unsafe.Add(ref spansRef, (nuint)level), totalCount, contained);
                            mask &= ~contained;
                        }
                    }
                    if (mask != 0)
                        Unsafe.Add(ref stackRef, (nuint)sp++) = ((ulong)(uint)level << 48) | ((ulong)mask << 32) | (uint)nodeIdx;
                }
            }

            if (sp == 0) return found;
            ref ulong top = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
            ulong packed = top;
            uint pMask = (uint)(packed >> 32) & 0xFFFFu;
            int pLevel = (int)(packed >> 48);
            int pNode = (int)(uint)packed;
            int nextBit = BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            if (pMask != 0) top = ((ulong)(uint)pLevel << 48) | ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
            level = pLevel - 1;
            nodeIdx = pNode * capacity + nextBit;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountMaskedSubtrees(int childBase, int childSpan, int totalCount, uint mask)
    {
        int found = 0;
        while (mask != 0)
        {
            int runStartBit = BitOperations.TrailingZeroCount(mask);
            uint shifted = mask >> runStartBit;
            int runLen = BitOperations.TrailingZeroCount(~shifted);
            mask ^= ((1u << runLen) - 1u) << runStartBit;
            int first = (childBase + runStartBit) * childSpan;
            found += Math.Min(runLen * childSpan, totalCount - first);
        }
        return found;
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int CountIntersectionsGeneric(in Rectangle bounds)
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref int levelStartsRef = ref MemoryMarshal.GetArrayDataReference(_levelBlockStarts);
        ref int spansRef = ref MemoryMarshal.GetArrayDataReference(_spans);
        int capacity = _capacity;
        int blocksPerNode = _blocksPerNode;
        int totalCount = Count;

        Unsafe.SkipInit(out GenericFrameStack stackBuf);
        ref GenericStackFrame stackRef = ref Unsafe.As<GenericFrameStack, GenericStackFrame>(ref stackBuf);
        int sp = 0;
        int level = _levelBlockStarts.Length - 1;
        int nodeIdx = 0;
        int found = 0;

        while (true)
        {
            nuint blockBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + nodeIdx * blocksPerNode);
            ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, blockBase);
            BoxBlock4.TestGenericBlocks(ref b0, blocksPerNode, vqMinX, vqMaxX, vqMinY, vqMaxY, out ulong maskLo, out ulong maskHi);
            if ((maskLo | maskHi) != 0)
            {
                if (level == 0) found += BitOperations.PopCount(maskLo) + BitOperations.PopCount(maskHi);
                else Unsafe.Add(ref stackRef, (nuint)sp++) = new GenericStackFrame { Level = level, NodeIndex = nodeIdx, MaskLo = maskLo, MaskHi = maskHi };
            }

            bool descended = false;
            while (sp > 0)
            {
                ref GenericStackFrame frame = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
                int pLevel = frame.Level;
                int pNode = frame.NodeIndex;
                nuint pBlockBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)pLevel) + pNode * blocksPerNode);
                ref BoxBlock4 pb0 = ref Unsafe.Add(ref blocksRef, pBlockBase);
                int childBase = pNode * capacity;
                int childSpan = Unsafe.Add(ref spansRef, (nuint)pLevel);
                while (frame.MaskLo != 0)
                {
                    int bit = BitOperations.TrailingZeroCount(frame.MaskLo);
                    frame.MaskLo &= frame.MaskLo - 1;
                    if (BoxBlock4.BoxContained(ref pb0, (nuint)bit, bounds.MinX, bounds.MaxX, bounds.MinY, bounds.MaxY))
                    {
                        int first = (childBase + bit) * childSpan;
                        found += Math.Min(childSpan, totalCount - first);
                    }
                    else { if ((frame.MaskLo | frame.MaskHi) == 0) sp--; level = pLevel - 1; nodeIdx = childBase + bit; descended = true; break; }
                }
                if (descended) break;
                while (frame.MaskHi != 0)
                {
                    int bit = 64 + BitOperations.TrailingZeroCount(frame.MaskHi);
                    frame.MaskHi &= frame.MaskHi - 1;
                    if (BoxBlock4.BoxContained(ref pb0, (nuint)bit, bounds.MinX, bounds.MaxX, bounds.MinY, bounds.MaxY))
                    {
                        int first = (childBase + bit) * childSpan;
                        found += Math.Min(childSpan, totalCount - first);
                    }
                    else { if ((frame.MaskLo | frame.MaskHi) == 0) sp--; level = pLevel - 1; nodeIdx = childBase + bit; descended = true; break; }
                }
                if (descended) break;
                sp--;
            }
            if (!descended) return found;
        }
    }

    /// <summary>Visits intersecting values with a zero-allocation struct visitor and returns the number of items visited.</summary>
    public int Search<TVisitor>(Rectangle bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        if (Count == 0 || !_extent.Intersects(bounds)) return 0;
        if (bounds.Contains(_extent))
        {
            T[] values = _values;
            for (int i = 0; i < values.Length; i++)
                if (!visitor.Visit(values[i])) return i + 1;
            return values.Length;
        }
        return _blocksPerNode == 4
            ? SearchVisitor16(in bounds, ref visitor)
            : SearchVisitorGeneric(in bounds, ref visitor);
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchVisitor16<TVisitor>(in Rectangle bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        int totalCount = Count;

        if (_branchBlocks is null)
        {
            uint lm = BoxBlock4.Test4Blocks(ref blocksRef, vqMinX, vqMaxX, vqMinY, vqMaxY);
            int c = 0;
            while (lm != 0)
            {
                nuint bit = (nuint)BitOperations.TrailingZeroCount(lm);
                lm &= lm - 1;
                c++;
                if (!visitor.Visit(Unsafe.Add(ref valsRef, bit))) return c;
            }
            return c;
        }

        Vector256<float> vfqMinXDn = Vector256.Create(BranchBlock8.RoundDown(bounds.MinX));
        Vector256<float> vfqMaxXUp = Vector256.Create(BranchBlock8.RoundUp(bounds.MaxX));
        Vector256<float> vfqMinYDn = Vector256.Create(BranchBlock8.RoundDown(bounds.MinY));
        Vector256<float> vfqMaxYUp = Vector256.Create(BranchBlock8.RoundUp(bounds.MaxY));

        float qMinXUp = BranchBlock8.RoundUp(bounds.MinX);
        float qMaxXDn = BranchBlock8.RoundDown(bounds.MaxX);
        float qMinYUp = BranchBlock8.RoundUp(bounds.MinY);
        float qMaxYDn = BranchBlock8.RoundDown(bounds.MaxY);
        bool canContain = qMaxXDn > qMinXUp && qMaxYDn > qMinYUp;

        ref BranchBlock8 branchRef = ref MemoryMarshal.GetArrayDataReference(_branchBlocks);
        ref int levelStartsRef = ref MemoryMarshal.GetArrayDataReference(_levelBlockStarts);
        ref int spansRef = ref MemoryMarshal.GetArrayDataReference(_spans);
        int capacity = _capacity;

        Unsafe.SkipInit(out PackedFrameStack stackBuf);
        ref ulong stackRef = ref Unsafe.As<PackedFrameStack, ulong>(ref stackBuf);
        int sp = 0;
        int level = _levelBlockStarts.Length - 1;
        int nodeIdx = 0;
        int visited = 0;

        while (true)
        {
            if (level == 0)
            {
                uint mask = BoxBlock4.Test4Blocks(ref Unsafe.Add(ref blocksRef, (nuint)(nodeIdx << 2)), vqMinX, vqMaxX, vqMinY, vqMaxY);
                if (mask != 0)
                {
                    nuint itemBase = (nuint)(nodeIdx * capacity);
                    do
                    {
                        nuint bit = (nuint)BitOperations.TrailingZeroCount(mask);
                        mask &= mask - 1;
                        visited++;
                        if (!visitor.Visit(Unsafe.Add(ref valsRef, itemBase + bit))) return visited;
                    } while (mask != 0);
                }
            }
            else
            {
                nuint branchBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + (nodeIdx << 1));
                ref BranchBlock8 br0 = ref Unsafe.Add(ref branchRef, branchBase);
                uint mask = BranchBlock8.Test2Blocks(ref br0, vfqMinXDn, vfqMaxXUp, vfqMinYDn, vfqMaxYUp);
                if (mask != 0)
                {
                    if (canContain)
                    {
                        uint contained = mask & BranchBlock8.Test2BlocksContainedBy(ref br0, qMinXUp, qMaxXDn, qMinYUp, qMaxYDn);
                        if (contained != 0)
                        {
                            uint cMask = contained;
                            int childBase = nodeIdx * capacity;
                            int childSpan = Unsafe.Add(ref spansRef, (nuint)level);
                            while (cMask != 0)
                            {
                                int runStartBit = BitOperations.TrailingZeroCount(cMask);
                                uint shifted = cMask >> runStartBit;
                                int runLen = BitOperations.TrailingZeroCount(~shifted);
                                cMask ^= ((1u << runLen) - 1u) << runStartBit;
                                int first = (childBase + runStartBit) * childSpan;
                                int len = Math.Min(runLen * childSpan, totalCount - first);
                                for (int i = 0; i < len; i++)
                                {
                                    visited++;
                                    if (!visitor.Visit(Unsafe.Add(ref valsRef, (nuint)(first + i)))) return visited;
                                }
                            }
                            mask &= ~contained;
                        }
                    }
                    if (mask != 0)
                        Unsafe.Add(ref stackRef, (nuint)sp++) = ((ulong)(uint)level << 48) | ((ulong)mask << 32) | (uint)nodeIdx;
                }
            }

            if (sp == 0) return visited;
            ref ulong top = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
            ulong packed = top;
            uint pMask = (uint)(packed >> 32) & 0xFFFFu;
            int pLevel = (int)(packed >> 48);
            int pNode = (int)(uint)packed;
            int nextBit = BitOperations.TrailingZeroCount(pMask);
            pMask &= pMask - 1;
            if (pMask != 0) top = ((ulong)(uint)pLevel << 48) | ((ulong)pMask << 32) | (uint)pNode;
            else sp--;
            level = pLevel - 1;
            nodeIdx = pNode * capacity + nextBit;
        }
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int SearchVisitorGeneric<TVisitor>(in Rectangle bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        Vector256<double> vqMinX = Vector256.Create(bounds.MinX);
        Vector256<double> vqMaxX = Vector256.Create(bounds.MaxX);
        Vector256<double> vqMinY = Vector256.Create(bounds.MinY);
        Vector256<double> vqMaxY = Vector256.Create(bounds.MaxY);

        ref BoxBlock4 blocksRef = ref MemoryMarshal.GetArrayDataReference(_blocks);
        ref T valsRef = ref MemoryMarshal.GetArrayDataReference(_values);
        ref int levelStartsRef = ref MemoryMarshal.GetArrayDataReference(_levelBlockStarts);
        int capacity = _capacity;
        int blocksPerNode = _blocksPerNode;

        Unsafe.SkipInit(out GenericFrameStack stackBuf);
        ref GenericStackFrame stackRef = ref Unsafe.As<GenericFrameStack, GenericStackFrame>(ref stackBuf);
        int sp = 0;
        int level = _levelBlockStarts.Length - 1;
        int nodeIdx = 0;
        int visited = 0;

        while (true)
        {
            nuint blockBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + nodeIdx * blocksPerNode);
            ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, blockBase);
            BoxBlock4.TestGenericBlocks(ref b0, blocksPerNode, vqMinX, vqMaxX, vqMinY, vqMaxY, out ulong maskLo, out ulong maskHi);
            if ((maskLo | maskHi) != 0)
            {
                if (level == 0)
                {
                    nuint itemBase = (nuint)(nodeIdx * capacity);
                    while (maskLo != 0)
                    {
                        nuint bit = (nuint)BitOperations.TrailingZeroCount(maskLo);
                        maskLo &= maskLo - 1;
                        visited++;
                        if (!visitor.Visit(Unsafe.Add(ref valsRef, itemBase + bit))) return visited;
                    }
                    while (maskHi != 0)
                    {
                        nuint bit = (nuint)(64 + BitOperations.TrailingZeroCount(maskHi));
                        maskHi &= maskHi - 1;
                        visited++;
                        if (!visitor.Visit(Unsafe.Add(ref valsRef, itemBase + bit))) return visited;
                    }
                }
                else
                {
                    Unsafe.Add(ref stackRef, (nuint)sp++) = new GenericStackFrame { Level = level, NodeIndex = nodeIdx, MaskLo = maskLo, MaskHi = maskHi };
                }
            }

            if (sp == 0) return visited;
            ref GenericStackFrame frame = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
            int nextBit;
            if (frame.MaskLo != 0) { nextBit = BitOperations.TrailingZeroCount(frame.MaskLo); frame.MaskLo &= frame.MaskLo - 1; }
            else { nextBit = 64 + BitOperations.TrailingZeroCount(frame.MaskHi); frame.MaskHi &= frame.MaskHi - 1; }
            int pLevel = frame.Level;
            int pNode = frame.NodeIndex;
            if ((frame.MaskLo | frame.MaskHi) == 0) sp--;
            level = pLevel - 1;
            nodeIdx = pNode * capacity + nextBit;
        }
    }
}
