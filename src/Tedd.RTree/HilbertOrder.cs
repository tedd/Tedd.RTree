using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

// Fast 16-bit Hilbert transform, derived from the public-domain algorithm by
// rawrunprotected/hilbert_curves (also used by Flatbush and the Rust packed indexes).
internal static class HilbertOrder
{
    internal static unsafe void SortIndices(ReadOnlySpan<uint> keys, Span<int> order, Span<int> scratch)
    {
        int n = order.Length;
        if (n <= 1) return;

        long cacheBytes = L3Topology.Current.LastDomain.CacheSizeBytes;
        bool allowMultiL3 = cacheBytes > 0 ? (long)n * 80 > cacheBytes : n >= 262_144;
        int workers = AdaptiveShardExecutor.ChooseWorkerCount(n, minUnitsPerWorker: 4096, allowMultiL3: allowMultiL3, physicalCoresOnly: true, isBarrierHeavy: true);
        if (workers > 1)
        {
            fixed (uint* keysPtr = keys)
            fixed (int* orderPtr = order)
            {
                ParallelMsdSort(keysPtr, orderPtr, n, workers);
            }
            return;
        }

        if (n <= 24_576 && scratch.Length >= n)
        {
            SortIndicesSequential8Bit(keys, order, scratch);
            return;
        }

        SortIndicesSequential(keys, order);
    }

    // Cache-friendly 4-pass 8-bit LSD radix sort for medium N (<= 24,576) where keys fit in L2
    // and 256-bucket histograms (4 KiB stackalloc) avoid L1D associativity thrashing and ArrayPool rents.
    [SkipLocalsInit]
    private static void SortIndicesSequential8Bit(ReadOnlySpan<uint> keys, Span<int> order, Span<int> scratch)
    {
        int n = order.Length;
        Span<int> hist = stackalloc int[1024];
        hist.Clear();

        ref uint keysRef = ref MemoryMarshal.GetReference(keys);
        ref int h0 = ref MemoryMarshal.GetReference(hist);
        ref int h1 = ref Unsafe.Add(ref h0, 256);
        ref int h2 = ref Unsafe.Add(ref h0, 512);
        ref int h3 = ref Unsafe.Add(ref h0, 768);

        for (nuint i = 0; i < (nuint)n; i++)
        {
            uint k = Unsafe.Add(ref keysRef, i);
            Unsafe.Add(ref h0, (nuint)(k & 255u))++;
            Unsafe.Add(ref h1, (nuint)((k >> 8) & 255u))++;
            Unsafe.Add(ref h2, (nuint)((k >> 16) & 255u))++;
            Unsafe.Add(ref h3, (nuint)(k >> 24))++;
        }

        Span<int> src = order;
        Span<int> dst = scratch;
        int passes = 0;

        for (int pass = 0; pass < 4; pass++)
        {
            int shift = pass << 3;
            ref int offsets = ref Unsafe.Add(ref h0, pass << 8);

            int total = 0;
            bool skip = false;
            for (nuint bucket = 0; bucket < 256; bucket++)
            {
                ref int slot = ref Unsafe.Add(ref offsets, bucket);
                int count = slot;
                if (count == n)
                {
                    skip = true;
                    break;
                }
                slot = total;
                total += count;
            }
            if (skip) continue;

            ref int dstRef = ref MemoryMarshal.GetReference(dst);
            if (passes == 0)
            {
                // Pass 0 reads keys sequentially and emits i directly (no pre-fill of order[]).
                for (nuint i = 0; i < (nuint)n; i++)
                {
                    nuint bucket = (Unsafe.Add(ref keysRef, i) >> shift) & 255u;
                    ref int pos = ref Unsafe.Add(ref offsets, bucket);
                    Unsafe.Add(ref dstRef, (nuint)pos) = (int)i;
                    pos++;
                }
            }
            else
            {
                ref int srcRef = ref MemoryMarshal.GetReference(src);
                for (nuint i = 0; i < (nuint)n; i++)
                {
                    int index = Unsafe.Add(ref srcRef, i);
                    nuint bucket = (Unsafe.Add(ref keysRef, (nuint)index) >> shift) & 255u;
                    ref int pos = ref Unsafe.Add(ref offsets, bucket);
                    Unsafe.Add(ref dstRef, (nuint)pos) = index;
                    pos++;
                }
            }

            Span<int> swap = src;
            src = dst;
            dst = swap;
            passes++;
        }

        if (passes == 0)
        {
            ref int ordRef = ref MemoryMarshal.GetReference(order);
            for (nuint i = 0; i < (nuint)n; i++)
                Unsafe.Add(ref ordRef, i) = (int)i;
        }
        else if ((passes & 1) != 0)
        {
            src.CopyTo(order);
        }
    }

    // 3-pass (11+11+10 bit) LSD radix sort on packed ulong ((ulong)key << 32) | (uint)index.
    // Eliminates the random indirect gather keys[order[i]] on every pass after pass 0.
    [SkipLocalsInit]
    internal static void SortIndicesSequential(ReadOnlySpan<uint> keys, Span<int> order)
    {
        int n = order.Length;
        if (n <= 1) return;

        ulong[] rentedA = ArrayPool<ulong>.Shared.Rent(n);
        ulong[] rentedB = ArrayPool<ulong>.Shared.Rent(n);
        try
        {
            // 2048 + 2048 + 1024 = 5120 ints = 20 KiB -> fits in L1D cache.
            int[] rentedHist = ArrayPool<int>.Shared.Rent(5120);
            try
            {
                Span<int> hist = rentedHist.AsSpan(0, 5120);
                hist.Clear();

                ref uint keysRef = ref MemoryMarshal.GetReference(keys);
                ref int h0 = ref MemoryMarshal.GetReference(hist);
                ref int h1 = ref Unsafe.Add(ref h0, 2048);
                ref int h2 = ref Unsafe.Add(ref h0, 4096);

                for (nuint i = 0; i < (nuint)n; i++)
                {
                    uint k = Unsafe.Add(ref keysRef, i);
                    Unsafe.Add(ref h0, (nuint)(k & 2047u))++;
                    Unsafe.Add(ref h1, (nuint)((k >> 11) & 2047u))++;
                    Unsafe.Add(ref h2, (nuint)(k >> 22))++;
                }

                bool skip0 = PrefixSum(ref h0, 2048, n);
                bool skip1 = PrefixSum(ref h1, 2048, n);
                bool skip2 = PrefixSum(ref h2, 1024, n);

                if (skip0 && skip1 && skip2)
                {
                    ref int ordRef = ref MemoryMarshal.GetReference(order);
                    for (nuint i = 0; i < (nuint)n; i++)
                        Unsafe.Add(ref ordRef, i) = (int)i;
                    return;
                }

                ref ulong aRef = ref MemoryMarshal.GetArrayDataReference(rentedA);
                ref ulong bRef = ref MemoryMarshal.GetArrayDataReference(rentedB);
                ref int dstOrdRef = ref MemoryMarshal.GetReference(order);

                int remainingPasses = (skip0 ? 0 : 1) + (skip1 ? 0 : 1) + (skip2 ? 0 : 1);

                // Fast path: only 1 active pass -> scatter directly to order without touching ulong buffers.
                if (remainingPasses == 1)
                {
                    int shift = !skip0 ? 0 : !skip1 ? 11 : 22;
                    uint mask = !skip0 ? 2047u : !skip1 ? 2047u : 1023u;
                    ref int off = ref (!skip0 ? ref h0 : ref (!skip1 ? ref h1 : ref h2));
                    for (nuint i = 0; i < (nuint)n; i++)
                    {
                        nuint bucket = (Unsafe.Add(ref keysRef, i) >> shift) & mask;
                        ref int pos = ref Unsafe.Add(ref off, bucket);
                        Unsafe.Add(ref dstOrdRef, (nuint)pos) = (int)i;
                        pos++;
                    }
                    return;
                }

                // First active pass packs ((ulong)key << 32) | i into bufA sequentially.
                int firstPass = !skip0 ? 0 : 1;
                if (firstPass == 0)
                {
                    for (nuint i = 0; i < (nuint)n; i++)
                    {
                        uint k = Unsafe.Add(ref keysRef, i);
                        nuint bucket = k & 2047u;
                        ref int pos = ref Unsafe.Add(ref h0, bucket);
                        Unsafe.Add(ref aRef, (nuint)pos) = ((ulong)k << 32) | (uint)i;
                        pos++;
                    }
                }
                else
                {
                    for (nuint i = 0; i < (nuint)n; i++)
                    {
                        uint k = Unsafe.Add(ref keysRef, i);
                        nuint bucket = (k >> 11) & 2047u;
                        ref int pos = ref Unsafe.Add(ref h1, bucket);
                        Unsafe.Add(ref aRef, (nuint)pos) = ((ulong)k << 32) | (uint)i;
                        pos++;
                    }
                }

                ref ulong curSrc = ref aRef;
                ref ulong curDst = ref bRef;

                // Middle pass (only if pass 0 and pass 1 and pass 2 all active, or pass 0+1).
                if (firstPass == 0 && !skip1)
                {
                    if (skip2)
                    {
                        // Pass 1 is final -> write directly into order[].
                        for (nuint i = 0; i < (nuint)n; i++)
                        {
                            ulong pair = Unsafe.Add(ref curSrc, i);
                            nuint bucket = (nuint)((pair >> 43) & 2047u);
                            ref int pos = ref Unsafe.Add(ref h1, bucket);
                            Unsafe.Add(ref dstOrdRef, (nuint)pos) = (int)(uint)pair;
                            pos++;
                        }
                        return;
                    }
                    for (nuint i = 0; i < (nuint)n; i++)
                    {
                        ulong pair = Unsafe.Add(ref curSrc, i);
                        nuint bucket = (nuint)((pair >> 43) & 2047u);
                        ref int pos = ref Unsafe.Add(ref h1, bucket);
                        Unsafe.Add(ref curDst, (nuint)pos) = pair;
                        pos++;
                    }
                    curSrc = ref bRef;
                }

                // Final pass (pass 2: top 10 bits, shifted by 32+22 = 54) -> write directly into order[].
                for (nuint i = 0; i < (nuint)n; i++)
                {
                    ulong pair = Unsafe.Add(ref curSrc, i);
                    nuint bucket = (nuint)(pair >> 54);
                    ref int pos = ref Unsafe.Add(ref h2, bucket);
                    Unsafe.Add(ref dstOrdRef, (nuint)pos) = (int)(uint)pair;
                    pos++;
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(rentedHist);
            }
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(rentedA);
            ArrayPool<ulong>.Shared.Return(rentedB);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PrefixSum(ref int hist, int buckets, int n)
    {
        int total = 0;
        for (nuint b = 0; b < (nuint)buckets; b++)
        {
            ref int slot = ref Unsafe.Add(ref hist, b);
            int c = slot;
            if (c == n) return true;
            slot = total;
            total += c;
        }
        return false;
    }

    // Parallel MSD-256 + L1/L2-resident local sort across L3-aware shard workers.
    private sealed unsafe class ParallelSortJob : AdaptiveShardExecutor.IWaveJob
    {
        public uint* Keys;
        public int* Order;
        public ulong[] Packed = null!;
        public ulong[] Scratch = null!;
        public int[] WorkerHists = null!; // workers * 256 (aligned per worker)
        public int[] BucketStarts = null!; // 257 entries
        public int Count;
        public int Phase;
        public int NextBucket;

        public void Execute(int workerId, int workerCount)
        {
            int n = Count;
            if (Phase == 0)
            {
                // Phase 0: Parallel top-byte (bits 24..31) histogram per worker.
                int start = (int)((long)workerId * n / workerCount);
                int end = (int)((long)(workerId + 1) * n / workerCount);
                uint* kp = Keys;
                ref int h = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(WorkerHists), (nuint)(workerId << 8));
                for (int i = start; i < end; i++)
                {
                    Unsafe.Add(ref h, (nuint)(kp[i] >> 24))++;
                }
            }
            else if (Phase == 1)
            {
                // Phase 1: Parallel scatter into disjoint MSD-256 bucket sub-ranges as packed ulong (key|index).
                int start = (int)((long)workerId * n / workerCount);
                int end = (int)((long)(workerId + 1) * n / workerCount);
                uint* kp = Keys;
                ref int off = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(WorkerHists), (nuint)(workerId << 8));
                ref ulong dst = ref MemoryMarshal.GetArrayDataReference(Packed);
                for (int i = start; i < end; i++)
                {
                    uint k = kp[i];
                    nuint b = k >> 24;
                    ref int pos = ref Unsafe.Add(ref off, b);
                    Unsafe.Add(ref dst, (nuint)pos) = ((ulong)k << 32) | (uint)i;
                    pos++;
                }
            }
            else
            {
                // Phase 2: Dynamic work-stealing over the 256 L1/L2-resident MSD buckets.
                ref ulong packedRef = ref MemoryMarshal.GetArrayDataReference(Packed);
                ref ulong scratchRef = ref MemoryMarshal.GetArrayDataReference(Scratch);
                int* orderPtr = Order;
                int[] starts = BucketStarts;
                Span<int> localHist = stackalloc int[768]; // 3 * 256 = 3 KiB on stack

                while (true)
                {
                    int bStart = Interlocked.Add(ref NextBucket, 4) - 4;
                    if (bStart >= 256) break;
                    int bEnd = Math.Min(256, bStart + 4);
                    for (int b = bStart; b < bEnd; b++)
                    {
                        int lo = starts[b];
                        int hi = starts[b + 1];
                        int len = hi - lo;
                        if (len == 0) continue;
                        SortBucket24(ref Unsafe.Add(ref packedRef, (nuint)lo),
                            ref Unsafe.Add(ref scratchRef, (nuint)lo),
                            orderPtr + lo, len, localHist);
                    }
                }
            }
        }
    }

    private static unsafe void ParallelMsdSort(uint* keysPtr, int* orderPtr, int n, int workers)
    {
        ulong[] packed = ArrayPool<ulong>.Shared.Rent(n);
        ulong[] scratch = ArrayPool<ulong>.Shared.Rent(n);
        int[] workerHists = ArrayPool<int>.Shared.Rent(workers * 256);
        int[] bucketStarts = ArrayPool<int>.Shared.Rent(257);
        try
        {
            workerHists.AsSpan(0, workers * 256).Clear();
            var job = new ParallelSortJob
            {
                Keys = keysPtr,
                Order = orderPtr,
                Packed = packed,
                Scratch = scratch,
                WorkerHists = workerHists,
                BucketStarts = bucketStarts,
                Count = n,
                Phase = 0
            };

            // Wave 1: Parallel per-worker top-byte histograms.
            AdaptiveShardExecutor.Run(workers, job, confineAllToLastL3: workers <= AdaptiveShardExecutor.LastL3LogicalCount);

            // Compute global bucket boundaries and per-worker write cursors.
            int running = 0;
            int maxBucket = 0;
            for (int b = 0; b < 256; b++)
            {
                bucketStarts[b] = running;
                int bucketTotal = 0;
                for (int w = 0; w < workers; w++)
                {
                    int idx = (w << 8) + b;
                    int c = workerHists[idx];
                    workerHists[idx] = running + bucketTotal;
                    bucketTotal += c;
                }
                if (bucketTotal > maxBucket) maxBucket = bucketTotal;
                running += bucketTotal;
            }
            bucketStarts[256] = running;

            // Degenerate case (e.g. >75% of all keys share identical top byte): fall back to sequential 3-pass LSD
            // which skips the uniform top bits cleanly with zero worker imbalance.
            if (maxBucket > (n >> 1) + (n >> 2))
            {
                SortIndicesSequential(new ReadOnlySpan<uint>(keysPtr, n), new Span<int>(orderPtr, n));
                return;
            }

            // Wave 2: Parallel scatter into MSD-256 buckets.
            job.Phase = 1;
            AdaptiveShardExecutor.Run(workers, job, confineAllToLastL3: workers <= AdaptiveShardExecutor.LastL3LogicalCount);

            // Wave 3: Parallel L1-resident bucket sorting -> direct write to order[].
            job.Phase = 2;
            job.NextBucket = 0;
            AdaptiveShardExecutor.Run(workers, job, confineAllToLastL3: workers <= AdaptiveShardExecutor.LastL3LogicalCount);
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(packed);
            ArrayPool<ulong>.Shared.Return(scratch);
            ArrayPool<int>.Shared.Return(workerHists);
            ArrayPool<int>.Shared.Return(bucketStarts);
        }
    }

    [SkipLocalsInit]
    internal static unsafe void SortBucket24(ref ulong src, ref ulong tmp, int* dstOrder, int len, Span<int> histBuf)
    {
        if (len == 1)
        {
            dstOrder[0] = (int)(uint)src;
            return;
        }

        if (len <= 48)
        {
            // Insertion sort on packed ulong (key in high 32 bits, index in low 32 bits -> stable tie-break by index!).
            for (int i = 1; i < len; i++)
            {
                ulong v = Unsafe.Add(ref src, (nuint)i);
                int j = i - 1;
                while (j >= 0 && Unsafe.Add(ref src, (nuint)j) > v)
                {
                    Unsafe.Add(ref src, (nuint)(j + 1)) = Unsafe.Add(ref src, (nuint)j);
                    j--;
                }
                Unsafe.Add(ref src, (nuint)(j + 1)) = v;
            }
            for (int i = 0; i < len; i++)
                dstOrder[i] = (int)(uint)Unsafe.Add(ref src, (nuint)i);
            return;
        }

        // 3-pass 8-bit LSD over the remaining lower 24 bits (bits 32..55 of packed ulong).
        histBuf.Clear();
        ref int h0 = ref MemoryMarshal.GetReference(histBuf);
        ref int h1 = ref Unsafe.Add(ref h0, 256);
        ref int h2 = ref Unsafe.Add(ref h0, 512);

        for (nuint i = 0; i < (nuint)len; i++)
        {
            uint k = (uint)(Unsafe.Add(ref src, i) >> 32);
            Unsafe.Add(ref h0, (nuint)(k & 255u))++;
            Unsafe.Add(ref h1, (nuint)((k >> 8) & 255u))++;
            Unsafe.Add(ref h2, (nuint)((k >> 16) & 255u))++;
        }

        bool s0 = PrefixSum(ref h0, 256, len);
        bool s1 = PrefixSum(ref h1, 256, len);
        bool s2 = PrefixSum(ref h2, 256, len);

        ref ulong curSrc = ref src;
        ref ulong curDst = ref tmp;
        int active = (s0 ? 0 : 1) + (s1 ? 0 : 1) + (s2 ? 0 : 1);

        if (active == 0)
        {
            for (nuint i = 0; i < (nuint)len; i++)
                dstOrder[i] = (int)(uint)Unsafe.Add(ref curSrc, i);
            return;
        }

        if (!s0)
        {
            active--;
            if (active == 0)
            {
                for (nuint i = 0; i < (nuint)len; i++)
                {
                    ulong pair = Unsafe.Add(ref curSrc, i);
                    nuint b = (nuint)((pair >> 32) & 255u);
                    ref int pos = ref Unsafe.Add(ref h0, b);
                    dstOrder[pos++] = (int)(uint)pair;
                }
                return;
            }
            for (nuint i = 0; i < (nuint)len; i++)
            {
                ulong pair = Unsafe.Add(ref curSrc, i);
                nuint b = (nuint)((pair >> 32) & 255u);
                ref int pos = ref Unsafe.Add(ref h0, b);
                Unsafe.Add(ref curDst, (nuint)pos) = pair;
                pos++;
            }
            ref ulong sw = ref curSrc; curSrc = ref curDst; curDst = ref sw;
        }

        if (!s1)
        {
            active--;
            if (active == 0)
            {
                for (nuint i = 0; i < (nuint)len; i++)
                {
                    ulong pair = Unsafe.Add(ref curSrc, i);
                    nuint b = (nuint)((pair >> 40) & 255u);
                    ref int pos = ref Unsafe.Add(ref h1, b);
                    dstOrder[pos++] = (int)(uint)pair;
                }
                return;
            }
            for (nuint i = 0; i < (nuint)len; i++)
            {
                ulong pair = Unsafe.Add(ref curSrc, i);
                nuint b = (nuint)((pair >> 40) & 255u);
                ref int pos = ref Unsafe.Add(ref h1, b);
                Unsafe.Add(ref curDst, (nuint)pos) = pair;
                pos++;
            }
            ref ulong sw = ref curSrc; curSrc = ref curDst; curDst = ref sw;
        }

        if (!s2)
        {
            for (nuint i = 0; i < (nuint)len; i++)
            {
                ulong pair = Unsafe.Add(ref curSrc, i);
                nuint b = (nuint)((pair >> 48) & 255u);
                ref int pos = ref Unsafe.Add(ref h2, b);
                dstOrder[pos++] = (int)(uint)pair;
            }
        }
    }

    internal static uint Encode(uint x, uint y)
    {
        uint a = x ^ y, b = 0xFFFF ^ a, c = 0xFFFF ^ (x | y), d = x & (y ^ 0xFFFF);
        uint A = a | (b >> 1), B = (a >> 1) ^ a;
        uint C = ((c >> 1) ^ (b & (d >> 1))) ^ c;
        uint D = ((a & (c >> 1)) ^ (d >> 1)) ^ d;
        a = A; b = B; c = C; d = D;
        A = (a & (a >> 2)) ^ (b & (b >> 2));
        B = (a & (b >> 2)) ^ (b & ((a ^ b) >> 2));
        C ^= (a & (c >> 2)) ^ (b & (d >> 2));
        D ^= (b & (c >> 2)) ^ ((a ^ b) & (d >> 2));
        a = A; b = B; c = C; d = D;
        A = (a & (a >> 4)) ^ (b & (b >> 4));
        B = (a & (b >> 4)) ^ (b & ((a ^ b) >> 4));
        C ^= (a & (c >> 4)) ^ (b & (d >> 4));
        D ^= (b & (c >> 4)) ^ ((a ^ b) & (d >> 4));
        a = A; b = B; c = C; d = D;
        C ^= (a & (c >> 8)) ^ (b & (d >> 8));
        D ^= (b & (c >> 8)) ^ ((a ^ b) & (d >> 8));
        a = C ^ (C >> 1); b = D ^ (D >> 1);
        uint i0 = x ^ y, i1 = b | (0xFFFF ^ (i0 | a));
        i0 = Spread(i0); i1 = Spread(i1);
        return (i1 << 1) | i0;
    }

    private static uint Spread(uint x)
    {
        x = (x | (x << 8)) & 0x00FF00FF;
        x = (x | (x << 4)) & 0x0F0F0F0F;
        x = (x | (x << 2)) & 0x33333333;
        return (x | (x << 1)) & 0x55555555;
    }
}
