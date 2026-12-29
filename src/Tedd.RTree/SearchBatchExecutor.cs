using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

/// <summary>
/// Shared validation and dynamically adaptive, L3-topology-aware parallel execution for SearchBatch.
/// Preserves exact sequential pre-validation semantics, falls back safely to sequential execution
/// if duplicate result List&lt;T&gt; references are supplied or batch size is below the parallel threshold,
/// and uses 16-query cache-line-aligned work-stealing chunks to prevent false sharing on counts[].
/// </summary>
internal static class SearchBatchExecutor
{
    internal interface ISearchRunner<TBounds, T> where TBounds : struct
    {
        int SearchOne(in TBounds bounds, List<T> results);
    }

    private sealed unsafe class BatchJob<TRunner, TBounds, T> : AdaptiveShardExecutor.IWaveJob
        where TRunner : struct, ISearchRunner<TBounds, T>
        where TBounds : struct
    {
        public TRunner Runner;
        public byte* QueriesPtr;
        public TBounds[]? QueriesManaged;
        public List<T>[] Results = null!;
        public int* Counts;
        public int QueryCount;
        public int ChunkSize;
        public int NextIndex;
        public long TotalFound;

        public void Execute(int workerId, int workerCount)
        {
            TRunner runner = Runner;
            byte* queriesPtr = QueriesPtr;
            TBounds[]? queriesManaged = QueriesManaged;
            List<T>[] results = Results;
            int* counts = Counts;
            int total = QueryCount;
            int chunk = ChunkSize;
            long localFound = 0;

            if (!RuntimeHelpers.IsReferenceOrContainsReferences<TBounds>())
            {
                ref TBounds qBase = ref Unsafe.AsRef<TBounds>(queriesPtr);
                ref List<T> rBase = ref MemoryMarshal.GetArrayDataReference(results);
                while (true)
                {
                    int start = Interlocked.Add(ref NextIndex, chunk) - chunk;
                    if (start >= total) break;
                    int end = Math.Min(total, start + chunk);
                    for (nuint i = (nuint)start; i < (nuint)end; i++)
                    {
                        int found = runner.SearchOne(in Unsafe.Add(ref qBase, i), Unsafe.Add(ref rBase, i));
                        counts[i] = found;
                        localFound += found;
                    }
                }
            }
            else
            {
                TBounds[] queries = queriesManaged!;
                while (true)
                {
                    int start = Interlocked.Add(ref NextIndex, chunk) - chunk;
                    if (start >= total) break;
                    int end = Math.Min(total, start + chunk);
                    for (int i = start; i < end; i++)
                    {
                        int found = runner.SearchOne(in queries[i], results[i]);
                        counts[i] = found;
                        localFound += found;
                    }
                }
            }

            if (localFound != 0)
                Interlocked.Add(ref TotalFound, localFound);
        }
    }

    private static class CachedJob<TRunner, TBounds, T>
        where TRunner : struct, ISearchRunner<TBounds, T>
        where TBounds : struct
    {
        [ThreadStatic]
        internal static BatchJob<TRunner, TBounds, T>? Instance;
    }

    internal static unsafe long Execute<TRunner, TBounds, T>(
        TRunner runner,
        ReadOnlySpan<TBounds> queries,
        ReadOnlySpan<List<T>> results,
        Span<int> counts)
        where TRunner : struct, ISearchRunner<TBounds, T>
        where TBounds : struct
    {
        if (results.Length != queries.Length)
            throw new ArgumentException("Provide one result list per query.", nameof(results));
        if (counts.Length < queries.Length)
            throw new ArgumentException("Provide at least one count slot per query.", nameof(counts));

        int qLen = queries.Length;
        bool hasAdjacentDuplicate = false;
        List<T>? prevList = null;
        for (int i = 0; i < qLen; i++)
        {
            List<T> cur = results[i];
            if (cur is null)
                throw new ArgumentException("Result lists must not be null.", nameof(results));
            if (ReferenceEquals(cur, prevList))
                hasAdjacentDuplicate = true;
            prevList = cur;
        }

        if (qLen == 0)
            return 0;

        // Read-only SearchBatch scales across all L3 domains when large (>= 128 queries),
        // stays confined to the last L3 domain at moderate sizes (32..127), and runs inline below 32.
        int workers = AdaptiveShardExecutor.ChooseWorkerCount(
            qLen,
            minUnitsPerWorker: 16,
            allowMultiL3: qLen >= 128,
            physicalCoresOnly: true);

        if (workers <= 1 || hasAdjacentDuplicate || !HasDistinctResultLists(results))
        {
            long seqTotal = 0;
            for (int i = 0; i < qLen; i++)
            {
                int found = runner.SearchOne(in queries[i], results[i]);
                counts[i] = found;
                seqTotal += found;
            }
            return seqTotal;
        }

        TBounds[]? rentedQueries = null;
        List<T>[] rentedResults = ArrayPool<List<T>>.Shared.Rent(qLen);
        try
        {
            results.CopyTo(rentedResults);

            // Chunk size 16 aligns counts[] writes to 64-byte cache lines while work-stealing broad queries.
            int chunkSize = qLen >= workers * 32 ? 16 : Math.Max(4, qLen / (workers * 2));
            BatchJob<TRunner, TBounds, T> job = CachedJob<TRunner, TBounds, T>.Instance ??= new();

            if (!RuntimeHelpers.IsReferenceOrContainsReferences<TBounds>())
            {
                // Pin unmanaged query span directly: zero 32-48 KiB ArrayPool rent/copy/return overhead.
                fixed (byte* queriesPtr = &Unsafe.As<TBounds, byte>(ref MemoryMarshal.GetReference(queries)))
                fixed (int* countsPtr = counts)
                {
                    job.Runner = runner;
                    job.QueriesPtr = queriesPtr;
                    job.QueriesManaged = null;
                    job.Results = rentedResults;
                    job.Counts = countsPtr;
                    job.QueryCount = qLen;
                    job.ChunkSize = chunkSize;
                    job.NextIndex = 0;
                    job.TotalFound = 0;
                    try
                    {
                        bool confineLastL3 = workers <= AdaptiveShardExecutor.LastL3PhysicalCount;
                        AdaptiveShardExecutor.Run(workers, job, confineAllToLastL3: confineLastL3);
                        return job.TotalFound;
                    }
                    finally
                    {
                        job.Runner = default;
                        job.QueriesPtr = null;
                        job.Results = null!;
                        job.Counts = null;
                    }
                }
            }

            rentedQueries = ArrayPool<TBounds>.Shared.Rent(qLen);
            queries.CopyTo(rentedQueries);
            fixed (int* countsPtr = counts)
            {
                job.Runner = runner;
                job.QueriesPtr = null;
                job.QueriesManaged = rentedQueries;
                job.Results = rentedResults;
                job.Counts = countsPtr;
                job.QueryCount = qLen;
                job.ChunkSize = chunkSize;
                job.NextIndex = 0;
                job.TotalFound = 0;
                try
                {
                    bool confineLastL3 = workers <= AdaptiveShardExecutor.LastL3PhysicalCount;
                    AdaptiveShardExecutor.Run(workers, job, confineAllToLastL3: confineLastL3);
                    return job.TotalFound;
                }
                finally
                {
                    job.Runner = default;
                    job.QueriesManaged = null;
                    job.Results = null!;
                    job.Counts = null;
                }
            }
        }
        finally
        {
            if (rentedQueries is not null)
            {
                Array.Clear(rentedQueries, 0, qLen);
                ArrayPool<TBounds>.Shared.Return(rentedQueries);
            }
            Array.Clear(rentedResults, 0, qLen);
            ArrayPool<List<T>>.Shared.Return(rentedResults);
        }
    }

    // Open-addressed index table (int slots storing index + 1): half the cache footprint of object?[],
    // zero GC write barriers, zero return-time clear, and stackalloc for batches <= 128.
    private static bool HasDistinctResultLists<T>(ReadOnlySpan<List<T>> results)
    {
        int n = results.Length;
        int tableSize = (int)BitOperations.RoundUpToPowerOf2((uint)(n * 2));
        int mask = tableSize - 1;
        int[]? rented = null;
        Span<int> table = tableSize <= 256
            ? stackalloc int[tableSize]
            : (rented = ArrayPool<int>.Shared.Rent(tableSize)).AsSpan(0, tableSize);
        try
        {
            if (rented is not null)
                table.Clear();
            ref int tblRef = ref MemoryMarshal.GetReference(table);
            ref List<T> resRef = ref MemoryMarshal.GetReference(results);
            for (int i = 0; i < n; i++)
            {
                List<T> item = Unsafe.Add(ref resRef, (nuint)i);
                int slot = RuntimeHelpers.GetHashCode(item) & mask;
                while (true)
                {
                    ref int entry = ref Unsafe.Add(ref tblRef, (nuint)slot);
                    int existing = entry;
                    if (existing == 0)
                    {
                        entry = i + 1;
                        break;
                    }
                    if (ReferenceEquals(Unsafe.Add(ref resRef, (nuint)(existing - 1)), item))
                        return false;
                    slot = (slot + 1) & mask;
                }
            }
            return true;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<int>.Shared.Return(rented);
        }
    }
}
