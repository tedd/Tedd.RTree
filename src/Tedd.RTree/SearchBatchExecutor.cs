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
        public TBounds[] Queries = null!;
        public List<T>[] Results = null!;
        public int* Counts;
        public int QueryCount;
        public int ChunkSize;
        public int NextIndex;
        public long TotalFound;

        public void Execute(int workerId, int workerCount)
        {
            TRunner runner = Runner;
            TBounds[] queries = Queries;
            List<T>[] results = Results;
            int* counts = Counts;
            int total = QueryCount;
            int chunk = ChunkSize;
            long localFound = 0;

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
        for (int i = 0; i < qLen; i++)
        {
            if (results[i] is null)
                throw new ArgumentException("Result lists must not be null.", nameof(results));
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

        if (workers <= 1 || !HasDistinctResultLists(results))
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

        TBounds[] rentedQueries = ArrayPool<TBounds>.Shared.Rent(qLen);
        List<T>[] rentedResults = ArrayPool<List<T>>.Shared.Rent(qLen);
        try
        {
            queries.CopyTo(rentedQueries);
            results.CopyTo(rentedResults);

            // Chunk size 16 aligns counts[] writes to 64-byte cache lines while work-stealing broad queries.
            int chunkSize = qLen >= workers * 32 ? 16 : Math.Max(4, qLen / (workers * 2));
            fixed (int* countsPtr = counts)
            {
                BatchJob<TRunner, TBounds, T> job = CachedJob<TRunner, TBounds, T>.Instance ??= new();
                job.Runner = runner;
                job.Queries = rentedQueries;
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
                    job.Queries = null!;
                    job.Results = null!;
                    job.Counts = null;
                }
            }
        }
        finally
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<TBounds>())
                Array.Clear(rentedQueries, 0, qLen);
            Array.Clear(rentedResults, 0, qLen);
            ArrayPool<TBounds>.Shared.Return(rentedQueries);
            ArrayPool<List<T>>.Shared.Return(rentedResults);
        }
    }

    private static bool HasDistinctResultLists<T>(ReadOnlySpan<List<T>> results)
    {
        int n = results.Length;
        int tableSize = (int)BitOperations.RoundUpToPowerOf2((uint)(n * 2));
        int mask = tableSize - 1;
        object?[] table = ArrayPool<object?>.Shared.Rent(tableSize);
        try
        {
            table.AsSpan(0, tableSize).Clear();
            ref object? tblRef = ref MemoryMarshal.GetArrayDataReference(table);
            for (int i = 0; i < n; i++)
            {
                object item = results[i];
                int slot = RuntimeHelpers.GetHashCode(item) & mask;
                while (true)
                {
                    ref object? existing = ref Unsafe.Add(ref tblRef, (nuint)slot);
                    if (existing is null)
                    {
                        existing = item;
                        break;
                    }
                    if (ReferenceEquals(existing, item))
                        return false;
                    slot = (slot + 1) & mask;
                }
            }
            return true;
        }
        finally
        {
            table.AsSpan(0, tableSize).Clear();
            ArrayPool<object?>.Shared.Return(table);
        }
    }
}
