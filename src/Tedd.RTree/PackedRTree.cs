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
    // 128-byte AoSoA block (4 boxes = 2 cache lines): MinX/MaxX on line 0, MinY/MaxY on line 1.
    // Unused tail lanes are filled with (+Inf, -Inf, +Inf, -Inf), which never intersects any finite
    // query and acts as the exact identity element for Min/Max bounding-box union.
    [StructLayout(LayoutKind.Sequential)]
    private struct BoxBlock4
    {
        public double MinX0, MinX1, MinX2, MinX3;
        public double MaxX0, MaxX1, MaxX2, MaxX3;
        public double MinY0, MinY1, MinY2, MinY3;
        public double MaxY0, MaxY1, MaxY2, MaxY3;
    }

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
            int totalBlocks = 0;
            int childCount = Count;
            int span = 1;
            while (true)
            {
                int nodes = (childCount - 1) / _capacity + 1;
                levelBlockStarts[levels] = totalBlocks;
                levelNodes[levels] = nodes;
                spans[levels] = span;
                totalBlocks = checked(totalBlocks + checked(nodes * _blocksPerNode));
                levels++;
                if (nodes <= 1) break;
                childCount = nodes;
                span = checked(span * _capacity);
            }

            _levelBlockStarts = levelBlockStarts[..levels].ToArray();
            _spans = spans[..levels].ToArray();
            _blocks = GC.AllocateUninitializedArray<BoxBlock4>(totalBlocks);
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
            for (int level = 1; level < Levels; level++)
            {
                int upperNodes = LevelNodes[level];
                if (upperNodes >= 64)
                {
                    int uStart = (int)((long)workerId * upperNodes / workerCount);
                    int uEnd = (int)((long)(workerId + 1) * upperNodes / workerCount);
                    Tree.PackBranchLevelRange(
                        Tree._levelBlockStarts[level - 1], LevelNodes[level - 1],
                        Tree._levelBlockStarts[level], uStart, uEnd);
                    Barrier.SignalAndWait(workerCount, ref localSense);
                }
                else
                {
                    if (workerId == 0)
                    {
                        for (int rem = level; rem < Levels; rem++)
                        {
                            Tree.PackBranchLevelRange(
                                Tree._levelBlockStarts[rem - 1], LevelNodes[rem - 1],
                                Tree._levelBlockStarts[rem], 0, LevelNodes[rem]);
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
                StoreTransposedBlock4(ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + b)),
                    in r0, in r1, in r2, in r3);
            }

            int rem = nodeCount & 3;
            int nextBlock = fullBlocks;
            if (rem != 0)
            {
                ref BoxBlock4 blk = ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + nextBlock));
                FillEmptyBlock(ref blk);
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
                FillEmptyBlock(ref Unsafe.Add(ref blocksRef, (nuint)(blockBase + b)));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreTransposedBlock4(
        ref BoxBlock4 blk, in Rectangle r0, in Rectangle r1, in Rectangle r2, in Rectangle r3)
    {
        if (Avx.IsSupported)
        {
            // Rectangle layout is [MinX, MinY, MaxX, MaxY] -> 4x4 AVX transpose into [MinX0..3, MaxX0..3, MinY0..3, MaxY0..3]
            var v0 = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in r0)));
            var v1 = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in r1)));
            var v2 = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in r2)));
            var v3 = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in r3)));
            var x01 = Avx.UnpackLow(v0, v1);  // [MinX0, MinX1, MaxX0, MaxX1]
            var x23 = Avx.UnpackLow(v2, v3);  // [MinX2, MinX3, MaxX2, MaxX3]
            var y01 = Avx.UnpackHigh(v0, v1); // [MinY0, MinY1, MaxY0, MaxY1]
            var y23 = Avx.UnpackHigh(v2, v3); // [MinY2, MinY3, MaxY2, MaxY3]
            ref double p = ref blk.MinX0;
            Avx.Permute2x128(x01, x23, 0x20).StoreUnsafe(ref p, 0);
            Avx.Permute2x128(x01, x23, 0x31).StoreUnsafe(ref p, 4);
            Avx.Permute2x128(y01, y23, 0x20).StoreUnsafe(ref p, 8);
            Avx.Permute2x128(y01, y23, 0x31).StoreUnsafe(ref p, 12);
            return;
        }

        blk.MinX0 = r0.MinX; blk.MinX1 = r1.MinX; blk.MinX2 = r2.MinX; blk.MinX3 = r3.MinX;
        blk.MaxX0 = r0.MaxX; blk.MaxX1 = r1.MaxX; blk.MaxX2 = r2.MaxX; blk.MaxX3 = r3.MaxX;
        blk.MinY0 = r0.MinY; blk.MinY1 = r1.MinY; blk.MinY2 = r2.MinY; blk.MinY3 = r3.MinY;
        blk.MaxY0 = r0.MaxY; blk.MaxY1 = r1.MaxY; blk.MaxY2 = r2.MaxY; blk.MaxY3 = r3.MaxY;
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
                UnionNodeBlocks(ref blocksRef, lowerBlockStart + cBase * blocksPerNode, blocksPerNode, out double minX0, out double maxX0, out double minY0, out double maxY0);
                UnionNodeBlocks(ref blocksRef, lowerBlockStart + (cBase + 1) * blocksPerNode, blocksPerNode, out double minX1, out double maxX1, out double minY1, out double maxY1);
                UnionNodeBlocks(ref blocksRef, lowerBlockStart + (cBase + 2) * blocksPerNode, blocksPerNode, out double minX2, out double maxX2, out double minY2, out double maxY2);
                UnionNodeBlocks(ref blocksRef, lowerBlockStart + (cBase + 3) * blocksPerNode, blocksPerNode, out double minX3, out double maxX3, out double minY3, out double maxY3);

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
                FillEmptyBlock(ref blk);
                ref double p = ref blk.MinX0;
                int cBase = childStart + (fullBlocks << 2);
                for (int lane = 0; lane < rem; lane++)
                {
                    UnionNodeBlocks(ref blocksRef, lowerBlockStart + (cBase + lane) * blocksPerNode, blocksPerNode,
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
                FillEmptyBlock(ref Unsafe.Add(ref blocksRef, (nuint)(dstBlockBase + b)));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FillEmptyBlock(ref BoxBlock4 blk)
    {
        if (Avx.IsSupported)
        {
            var posInf = Vector256.Create(double.PositiveInfinity);
            var negInf = Vector256.Create(double.NegativeInfinity);
            ref double p = ref blk.MinX0;
            posInf.StoreUnsafe(ref p, 0);
            negInf.StoreUnsafe(ref p, 4);
            posInf.StoreUnsafe(ref p, 8);
            negInf.StoreUnsafe(ref p, 12);
        }
        else
        {
            blk.MinX0 = blk.MinX1 = blk.MinX2 = blk.MinX3 = double.PositiveInfinity;
            blk.MaxX0 = blk.MaxX1 = blk.MaxX2 = blk.MaxX3 = double.NegativeInfinity;
            blk.MinY0 = blk.MinY1 = blk.MinY2 = blk.MinY3 = double.PositiveInfinity;
            blk.MaxY0 = blk.MaxY1 = blk.MaxY2 = blk.MaxY3 = double.NegativeInfinity;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UnionNodeBlocks(
        ref BoxBlock4 blocksRef, int startBlock, int blockCount,
        out double minX, out double maxX, out double minY, out double maxY)
    {
        if (Avx.IsSupported)
        {
            ref double p0 = ref Unsafe.Add(ref blocksRef, (nuint)startBlock).MinX0;
            Vector256<double> vMinX = Vector256.LoadUnsafe(ref p0, 0);
            Vector256<double> vMaxX = Vector256.LoadUnsafe(ref p0, 4);
            Vector256<double> vMinY = Vector256.LoadUnsafe(ref p0, 8);
            Vector256<double> vMaxY = Vector256.LoadUnsafe(ref p0, 12);

            for (int b = 1; b < blockCount; b++)
            {
                ref double pb = ref Unsafe.Add(ref blocksRef, (nuint)(startBlock + b)).MinX0;
                vMinX = Avx.Min(vMinX, Vector256.LoadUnsafe(ref pb, 0));
                vMaxX = Avx.Max(vMaxX, Vector256.LoadUnsafe(ref pb, 4));
                vMinY = Avx.Min(vMinY, Vector256.LoadUnsafe(ref pb, 8));
                vMaxY = Avx.Max(vMaxY, Vector256.LoadUnsafe(ref pb, 12));
            }

            Vector128<double> loMinX = Sse2.Min(vMinX.GetLower(), vMinX.GetUpper());
            minX = Sse2.MinScalar(loMinX, Sse2.UnpackHigh(loMinX, loMinX)).ToScalar();
            Vector128<double> loMaxX = Sse2.Max(vMaxX.GetLower(), vMaxX.GetUpper());
            maxX = Sse2.MaxScalar(loMaxX, Sse2.UnpackHigh(loMaxX, loMaxX)).ToScalar();
            Vector128<double> loMinY = Sse2.Min(vMinY.GetLower(), vMinY.GetUpper());
            minY = Sse2.MinScalar(loMinY, Sse2.UnpackHigh(loMinY, loMinY)).ToScalar();
            Vector128<double> loMaxY = Sse2.Max(vMaxY.GetLower(), vMaxY.GetUpper());
            maxY = Sse2.MaxScalar(loMaxY, Sse2.UnpackHigh(loMaxY, loMaxY)).ToScalar();
            return;
        }

        double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity;
        double y0 = double.PositiveInfinity, y1 = double.NegativeInfinity;
        for (int b = 0; b < blockCount; b++)
        {
            ref double pb = ref Unsafe.Add(ref blocksRef, (nuint)(startBlock + b)).MinX0;
            for (int lane = 0; lane < 4; lane++)
            {
                double lx0 = Unsafe.Add(ref pb, (nuint)lane);
                double lx1 = Unsafe.Add(ref pb, (nuint)(lane + 4));
                double ly0 = Unsafe.Add(ref pb, (nuint)(lane + 8));
                double ly1 = Unsafe.Add(ref pb, (nuint)(lane + 12));
                if (lx0 < x0) x0 = lx0;
                if (lx1 > x1) x1 = lx1;
                if (ly0 < y0) y0 = ly0;
                if (ly1 > y1) y1 = ly1;
            }
        }
        minX = x0; maxX = x1; minY = y0; maxY = y1;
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

    // Compact iterative AVX2 kernel for capacity 13..16 (including default 16: 4 AoSoA blocks/node).
    // Uses a single InlineArray(24) ulong stack, single unified pop loop, 4 YMM query registers only
    // (scalar reads reuse .ToScalar()), and zero non-inlined calls in the common leaf hit path.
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
            nuint blockBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)level) + (nodeIdx << 2));
            ref BoxBlock4 b0 = ref Unsafe.Add(ref blocksRef, blockBase);
            uint mask = Test4Blocks(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);

            if (mask != 0)
            {
                if (level == 0)
                {
                    nuint itemBase = (nuint)(nodeIdx * capacity);
                    do
                    {
                        nuint bit = (nuint)BitOperations.TrailingZeroCount(mask);
                        mask &= mask - 1;
                        results.Add(Unsafe.Add(ref valsRef, itemBase + bit));
                        found++;
                    } while (mask != 0);
                }
                else
                {
                    // Push frame (level:4 | mask:16 | nodeIdx:32) and process immediately in the unified loop below.
                    Unsafe.Add(ref stackRef, (nuint)sp++) = ((ulong)(uint)level << 48) | ((ulong)mask << 32) | (uint)nodeIdx;
                }
            }

            // Unified sibling-descent loop: consumes one bit at a time from top stack frame.
            while (sp > 0)
            {
                ref ulong top = ref Unsafe.Add(ref stackRef, (nuint)(sp - 1));
                ulong packed = top;
                uint pMask = (uint)(packed >> 32) & 0xFFFFu;
                int pLevel = (int)(packed >> 48);
                int pNode = (int)(uint)packed;

                nuint pBlockBase = (nuint)(Unsafe.Add(ref levelStartsRef, (nuint)pLevel) + (pNode << 2));
                ref BoxBlock4 pb0 = ref Unsafe.Add(ref blocksRef, pBlockBase);
                int childBase = pNode * capacity;

                while (pMask != 0)
                {
                    int bit = BitOperations.TrailingZeroCount(pMask);
                    pMask &= pMask - 1;

                    if (BoxContained(ref pb0, (nuint)bit, vqMinX.ToScalar(), vqMaxX.ToScalar(), vqMinY.ToScalar(), vqMaxY.ToScalar()))
                    {
                        int childSpan = Unsafe.Add(ref spansRef, (nuint)pLevel);
                        int first = (childBase + bit) * childSpan;
                        int count = Math.Min(childSpan, totalCount - first);
                        AddSubtreeValues(results, _values, first, count);
                        found += count;
                    }
                    else
                    {
                        if (pMask != 0)
                            top = ((ulong)(uint)pLevel << 48) | ((ulong)pMask << 32) | (uint)pNode;
                        else
                            sp--;

                        level = pLevel - 1;
                        nodeIdx = childBase + bit;
                        goto VisitNode;
                    }
                }

                sp--;
            }

            return found;

        VisitNode:;
        }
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
            TestGenericBlocks(ref b0, blocksPerNode, vqMinX, vqMaxX, vqMinY, vqMaxY, out ulong maskLo, out ulong maskHi);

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
            if (BoxContained(ref b0, (nuint)bit, qMinX, qMaxX, qMinY, qMaxY))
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
            if (BoxContained(ref b0, (nuint)bit, qMinX, qMaxX, qMinY, qMaxY))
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestBlock4Avx(
        ref BoxBlock4 block,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY)
    {
        // Placing the query register first folds all four 32-byte memory loads into vcmppd.
        ref double p = ref block.MinX0;
        Vector256<double> hitX = Avx.And(
            Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref p, 0)),
            Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref p, 4)));
        Vector256<double> hitY = Avx.And(
            Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref p, 8)),
            Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref p, 12)));
        return (uint)Avx.MoveMask(Avx.And(hitX, hitY));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint TestBlock4Scalar(ref BoxBlock4 block, double qMinX, double qMaxX, double qMinY, double qMaxY)
    {
        ref double p = ref block.MinX0;
        uint m = 0;
        for (nuint lane = 0; lane < 4; lane++)
        {
            if (Unsafe.Add(ref p, lane) <= qMaxX &&
                Unsafe.Add(ref p, lane + 4) >= qMinX &&
                Unsafe.Add(ref p, lane + 8) <= qMaxY &&
                Unsafe.Add(ref p, lane + 12) >= qMinY)
            {
                m |= 1u << (int)lane;
            }
        }
        return m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Test4Blocks(
        ref BoxBlock4 b0,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY)
    {
        if (Avx.IsSupported)
        {
            uint mask = TestBlock4Avx(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);
            mask |= TestBlock4Avx(ref Unsafe.Add(ref b0, 1), vqMinX, vqMaxX, vqMinY, vqMaxY) << 4;
            mask |= TestBlock4Avx(ref Unsafe.Add(ref b0, 2), vqMinX, vqMaxX, vqMinY, vqMaxY) << 8;
            mask |= TestBlock4Avx(ref Unsafe.Add(ref b0, 3), vqMinX, vqMaxX, vqMinY, vqMaxY) << 12;
            return mask;
        }
        double qMinX = vqMinX.ToScalar(), qMaxX = vqMaxX.ToScalar(), qMinY = vqMinY.ToScalar(), qMaxY = vqMaxY.ToScalar();
        uint sm = TestBlock4Scalar(ref b0, qMinX, qMaxX, qMinY, qMaxY);
        sm |= TestBlock4Scalar(ref Unsafe.Add(ref b0, 1), qMinX, qMaxX, qMinY, qMaxY) << 4;
        sm |= TestBlock4Scalar(ref Unsafe.Add(ref b0, 2), qMinX, qMaxX, qMinY, qMaxY) << 8;
        sm |= TestBlock4Scalar(ref Unsafe.Add(ref b0, 3), qMinX, qMaxX, qMinY, qMaxY) << 12;
        return sm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TestGenericBlocks(
        ref BoxBlock4 b0, int blockCount,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY,
        out ulong maskLo, out ulong maskHi)
    {
        ulong lo = 0, hi = 0;
        int loBlocks = Math.Min(blockCount, 16);
        if (Avx.IsSupported)
        {
            for (int b = 0; b < loBlocks; b++)
                lo |= (ulong)TestBlock4Avx(ref Unsafe.Add(ref b0, (nuint)b), vqMinX, vqMaxX, vqMinY, vqMaxY) << (b << 2);
            for (int b = 16; b < blockCount; b++)
                hi |= (ulong)TestBlock4Avx(ref Unsafe.Add(ref b0, (nuint)b), vqMinX, vqMaxX, vqMinY, vqMaxY) << ((b - 16) << 2);
        }
        else
        {
            double qMinX = vqMinX.ToScalar(), qMaxX = vqMaxX.ToScalar(), qMinY = vqMinY.ToScalar(), qMaxY = vqMaxY.ToScalar();
            for (int b = 0; b < loBlocks; b++)
                lo |= (ulong)TestBlock4Scalar(ref Unsafe.Add(ref b0, (nuint)b), qMinX, qMaxX, qMinY, qMaxY) << (b << 2);
            for (int b = 16; b < blockCount; b++)
                hi |= (ulong)TestBlock4Scalar(ref Unsafe.Add(ref b0, (nuint)b), qMinX, qMaxX, qMinY, qMaxY) << ((b - 16) << 2);
        }
        maskLo = lo;
        maskHi = hi;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddSubtreeValues(List<T> results, T[] values, int first, int count) =>
        results.AddRange(values.AsSpan(first, count));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool BoxContained(ref BoxBlock4 b0, nuint bit, double qMinX, double qMaxX, double qMinY, double qMaxY)
    {
        ref double p = ref Unsafe.Add(ref b0, bit >> 2).MinX0;
        nuint lane = bit & 3;
        return qMinX <= Unsafe.Add(ref p, lane) &&
               qMaxX >= Unsafe.Add(ref p, lane + 4) &&
               qMinY <= Unsafe.Add(ref p, lane + 8) &&
               qMaxY >= Unsafe.Add(ref p, lane + 12);
    }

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
}
