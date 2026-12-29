using System.Diagnostics;
using System.Globalization;
using Tedd.RTree;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

string suite = args[0];
switch (suite)
{
    case "parallel":
        ParallelBench.Run(args[1]);
        break;
    case "scaling":
        ScalingBench.Run(int.Parse(args[1]));
        break;
    case "sustained":
        SustainedBench.Run(args[1]);
        break;
    default:
        throw new ArgumentException($"Unknown suite: {suite}");
}

internal static class Fixtures
{
    internal static (SpatialEntry<int>[] entries, Rectangle[] queries) Create2D(int n, int queryCount, int seed = 73211)
    {
        uint state = (uint)seed;
        int Next(int limit) { state = unchecked(state * 1664525 + 1013904223); return (int)((state >> 8) % (uint)limit); }

        var entries = new SpatialEntry<int>[n];
        for (int i = 0; i < n; i++)
        {
            int x = Next(1000), y = Next(1000);
            entries[i] = new SpatialEntry<int>(new Rectangle(x, y, x + Next(5) + 1, y + Next(5) + 1), i);
        }

        var queries = new Rectangle[queryCount];
        for (int i = 0; i < queryCount; i++)
        {
            int x = Next(1000), y = Next(1000);
            int width = (i & 3) switch { 0 => 0, 1 => 20, 2 => 80, _ => 200 };
            queries[i] = new Rectangle(x, y, x + width, y + width);
        }
        queries[0] = new Rectangle(entries[0].Bounds.MinX, entries[0].Bounds.MinY, entries[0].Bounds.MinX, entries[0].Bounds.MinY);
        return (entries, queries);
    }

    internal static (SpatialEntry<int>[] entries, Rectangle[] pointQueries) Create2DPoints(int n, int queryCount, int seed = 73211)
    {
        uint state = (uint)seed;
        int Next(int limit) { state = unchecked(state * 1664525 + 1013904223); return (int)((state >> 8) % (uint)limit); }

        var entries = new SpatialEntry<int>[n];
        for (int i = 0; i < n; i++)
        {
            int x = Next(1000), y = Next(1000);
            entries[i] = new SpatialEntry<int>(new Rectangle(x, y, x + Next(5) + 1, y + Next(5) + 1), i);
        }

        var queries = new Rectangle[queryCount];
        for (int i = 0; i < queryCount; i++)
        {
            int x = Next(1000), y = Next(1000);
            queries[i] = new Rectangle(x, y, x, y);
        }
        queries[0] = new Rectangle(entries[0].Bounds.MinX, entries[0].Bounds.MinY, entries[0].Bounds.MinX, entries[0].Bounds.MinY);
        return (entries, queries);
    }

    internal static (SpatialEntry3D<int, int>[] entries, Box<int>[] queries) Create3DInt(int n, int queryCount, int seed = 73211)
    {
        uint state = (uint)seed;
        int Next(int limit) { state = unchecked(state * 1664525 + 1013904223); return (int)((state >> 8) % (uint)limit); }

        var entries = new SpatialEntry3D<int, int>[n];
        for (int i = 0; i < n; i++)
        {
            int x = Next(1000), y = Next(1000), z = Next(1000);
            entries[i] = new SpatialEntry3D<int, int>(new Box<int>(x, y, z, x + Next(5) + 1, y + Next(5) + 1, z + Next(5) + 1), i);
        }

        var queries = new Box<int>[queryCount];
        for (int i = 0; i < queryCount; i++)
        {
            int x = Next(1000), y = Next(1000), z = Next(1000);
            int width = (i & 3) switch { 0 => 0, 1 => 20, 2 => 80, _ => 200 };
            queries[i] = new Box<int>(x, y, z, x + width, y + width, z + width);
        }
        var b0 = entries[0].Bounds;
        queries[0] = new Box<int>(b0.MinX, b0.MinY, b0.MinZ, b0.MinX, b0.MinY, b0.MinZ);
        return (entries, queries);
    }

    internal static (SpatialEntry3D<double, int>[] entries, Box<double>[] queries) Create3DDouble(int n, int queryCount, int seed = 73211)
    {
        var (intEntries, intQueries) = Create3DInt(n, queryCount, seed);
        var entries = new SpatialEntry3D<double, int>[n];
        for (int i = 0; i < n; i++)
        {
            var b = intEntries[i].Bounds;
            entries[i] = new SpatialEntry3D<double, int>(new Box<double>(b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ), i);
        }
        var queries = new Box<double>[queryCount];
        for (int i = 0; i < queryCount; i++)
        {
            var q = intQueries[i];
            queries[i] = new Box<double>(q.MinX, q.MinY, q.MinZ, q.MaxX, q.MaxY, q.MaxZ);
        }
        return (entries, queries);
    }
}

internal static class ParallelBench
{
    private const int N = 100_000;
    private const int QueryCount = 1_024;

    internal static void Run(string variant)
    {
        long sink = 0;
        object? keep = null;
        long expectedChecksum = 0;

        void Measure(string name, Func<long> action)
        {
            // Warmup for Dynamic PGO + thread-pool spinup.
            for (int w = 0; w < 6; w++) sink ^= action();
            int reps = 1;
            double RunBlock()
            {
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < reps; i++) sink ^= action();
                return sw.Elapsed.TotalMilliseconds;
            }
            while (RunBlock() < 120.0) reps = checked(reps * 2);
            long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
            double ms = RunBlock();
            long allocAfter = GC.GetTotalAllocatedBytes(precise: true);
            Console.WriteLine($"{variant},{name},{ms * 1000.0 / reps:R},{reps},{(double)(allocAfter - allocBefore) / reps:R}");
        }

        switch (variant)
        {
            case "rtree2d-double":
            {
                var (entries, queries) = Fixtures.Create2D(N, QueryCount);
                var lists = Enumerable.Range(0, QueryCount).Select(_ => new List<int>(64)).ToArray();
                var counts = new int[QueryCount];
                var tree = new RTree<int>(16);
                tree.BulkLoad(entries);
                expectedChecksum = Verify2D(entries, queries, tree, lists, counts);
                Measure("build", () => { var t = new RTree<int>(16); t.BulkLoad(entries); keep = t; return t.Count; });
                Measure("batch1024", () =>
                {
                    for (int i = 0; i < lists.Length; i++) lists[i].Clear();
                    return tree.SearchBatch(queries, lists, counts);
                });
                break;
            }
            case "packed2d-double":
            {
                var (entries, queries) = Fixtures.Create2D(N, QueryCount);
                var lists = Enumerable.Range(0, QueryCount).Select(_ => new List<int>(64)).ToArray();
                var counts = new int[QueryCount];
                var tree = new PackedRTree<int>(entries, 16);
                expectedChecksum = Verify2D(entries, queries, tree, lists, counts);
                Measure("build", () => { var t = new PackedRTree<int>(entries, 16); keep = t; return t.Count; });
                Measure("batch1024", () =>
                {
                    for (int i = 0; i < lists.Length; i++) lists[i].Clear();
                    return tree.SearchBatch(queries, lists, counts);
                });
                break;
            }
            case "snapshot2d-double":
            {
                var (entries, queries) = Fixtures.Create2D(N, QueryCount);
                var lists = Enumerable.Range(0, QueryCount).Select(_ => new List<int>(64)).ToArray();
                var counts = new int[QueryCount];
                var tree = new SnapshotRTree<int>(16);
                tree.ReplaceAll(entries);
                expectedChecksum = Verify2D(entries, queries, tree, lists, counts);
                Measure("build", () => { tree.ReplaceAll(entries); return tree.Count; });
                Measure("batch1024", () =>
                {
                    for (int i = 0; i < lists.Length; i++) lists[i].Clear();
                    return tree.SearchBatch(queries, lists, counts);
                });
                break;
            }
            case "rtree3d-int":
            {
                var (entries, queries) = Fixtures.Create3DInt(N, QueryCount);
                var lists = Enumerable.Range(0, QueryCount).Select(_ => new List<int>(64)).ToArray();
                var counts = new int[QueryCount];
                var tree = new RTree3D<int, int>(16);
                tree.BulkLoad(entries);
                expectedChecksum = Verify3DInt(entries, queries, tree, lists, counts);
                Measure("build", () => { var t = new RTree3D<int, int>(16); t.BulkLoad(entries); keep = t; return t.Count; });
                Measure("batch1024", () =>
                {
                    for (int i = 0; i < lists.Length; i++) lists[i].Clear();
                    return tree.SearchBatch(queries, lists, counts);
                });
                break;
            }
            case "rtree3d-double":
            {
                var (entries, queries) = Fixtures.Create3DDouble(N, QueryCount);
                var lists = Enumerable.Range(0, QueryCount).Select(_ => new List<int>(64)).ToArray();
                var counts = new int[QueryCount];
                var tree = new RTree3D<double, int>(16);
                tree.BulkLoad(entries);
                expectedChecksum = Verify3DDouble(entries, queries, tree, lists, counts);
                Measure("build", () => { var t = new RTree3D<double, int>(16); t.BulkLoad(entries); keep = t; return t.Count; });
                Measure("batch1024", () =>
                {
                    for (int i = 0; i < lists.Length; i++) lists[i].Clear();
                    return tree.SearchBatch(queries, lists, counts);
                });
                break;
            }
            default:
                throw new ArgumentException($"Unknown parallel variant: {variant}");
        }

        GC.KeepAlive(keep);
        Console.Error.WriteLine($"validated=1;expected={expectedChecksum};sink={sink}");
    }

    private static long Verify2D(SpatialEntry<int>[] entries, Rectangle[] queries, IReadOnlySpatialIndex<Rectangle, int> tree, List<int>[] lists, int[] counts)
    {
        for (int i = 0; i < lists.Length; i++) lists[i].Clear();
        long total = tree.SearchBatch(queries, lists, counts);
        long sum = 0;
        for (int q = 0; q < 16; q++)
        {
            var expected = Enumerable.Range(0, entries.Length).Where(i => entries[i].Bounds.Intersects(queries[q])).ToArray();
            if (counts[q] != expected.Length || !lists[q].Order().SequenceEqual(expected))
                throw new Exception($"2D SearchBatch mismatch at query {q}");
        }
        for (int q = 0; q < queries.Length; q++)
        {
            if (counts[q] != lists[q].Count) throw new Exception($"2D count mismatch at query {q}");
            sum += counts[q];
        }
        if (sum != total) throw new Exception("2D total mismatch");
        return total;
    }

    private static long Verify3DInt(SpatialEntry3D<int, int>[] entries, Box<int>[] queries, IReadOnlySpatialIndex<Box<int>, int> tree, List<int>[] lists, int[] counts)
    {
        for (int i = 0; i < lists.Length; i++) lists[i].Clear();
        long total = tree.SearchBatch(queries, lists, counts);
        long sum = 0;
        for (int q = 0; q < 16; q++)
        {
            var expected = Enumerable.Range(0, entries.Length).Where(i => entries[i].Bounds.Intersects(queries[q])).ToArray();
            if (counts[q] != expected.Length || !lists[q].Order().SequenceEqual(expected))
                throw new Exception($"3D int SearchBatch mismatch at query {q}");
        }
        for (int q = 0; q < queries.Length; q++)
        {
            if (counts[q] != lists[q].Count) throw new Exception($"3D int count mismatch at query {q}");
            sum += counts[q];
        }
        if (sum != total) throw new Exception("3D int total mismatch");
        return total;
    }

    private static long Verify3DDouble(SpatialEntry3D<double, int>[] entries, Box<double>[] queries, IReadOnlySpatialIndex<Box<double>, int> tree, List<int>[] lists, int[] counts)
    {
        for (int i = 0; i < lists.Length; i++) lists[i].Clear();
        long total = tree.SearchBatch(queries, lists, counts);
        long sum = 0;
        for (int q = 0; q < 16; q++)
        {
            var expected = Enumerable.Range(0, entries.Length).Where(i => entries[i].Bounds.Intersects(queries[q])).ToArray();
            if (counts[q] != expected.Length || !lists[q].Order().SequenceEqual(expected))
                throw new Exception($"3D double SearchBatch mismatch at query {q}");
        }
        for (int q = 0; q < queries.Length; q++)
        {
            if (counts[q] != lists[q].Count) throw new Exception($"3D double count mismatch at query {q}");
            sum += counts[q];
        }
        if (sum != total) throw new Exception("3D double total mismatch");
        return total;
    }
}

internal static class ScalingBench
{
    private const int N = 100_000;
    private const int QueriesPerBatch = 16_384;

    internal static void Run(int threads)
    {
        var (entries, queries) = Fixtures.Create2DPoints(N, 1024);
        using var tree = new ConcurrentRTree<int>(16);
        tree.BulkLoad(entries);

        // Verify first 16 queries against brute force.
        var verifyList = new List<int>(32);
        long expectedSum = 0;
        for (int q = 0; q < 16; q++)
        {
            verifyList.Clear();
            tree.Search(queries[q], verifyList);
            var expected = Enumerable.Range(0, N).Where(i => entries[i].Bounds.Intersects(queries[q])).ToArray();
            if (!verifyList.Order().SequenceEqual(expected))
                throw new Exception($"Scaling verify mismatch at query {q}");
            expectedSum += expected.Length;
        }

        int perThread = QueriesPerBatch / threads;
        int totalQueries = perThread * threads;

        using var barrierStart = new Barrier(threads + 1);
        using var barrierEnd = new Barrier(threads + 1);
        int done = 0;
        int currentReps = 1;
        long[] workerSinks = new long[threads];
        Exception? error = null;

        var workers = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            int tid = t;
            workers[t] = new Thread(() =>
            {
                try
                {
                    var localList = new List<int>(32);
                    int offset = tid * 31;
                    while (true)
                    {
                        barrierStart.SignalAndWait();
                        if (Volatile.Read(ref done) != 0) break;
                        int reps = Volatile.Read(ref currentReps);
                        long sum = 0;
                        for (int r = 0; r < reps; r++)
                        {
                            for (int i = 0; i < perThread; i++)
                            {
                                localList.Clear();
                                sum += tree.Search(queries[(offset + i) & 1023], localList);
                            }
                        }
                        workerSinks[tid] = sum;
                        barrierEnd.SignalAndWait();
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref error, ex, null);
                }
            }) { IsBackground = true };
            workers[t].Start();
        }

        double RunBatch(int reps)
        {
            Volatile.Write(ref currentReps, reps);
            barrierStart.SignalAndWait();
            long t0 = Stopwatch.GetTimestamp();
            barrierEnd.SignalAndWait();
            long t1 = Stopwatch.GetTimestamp();
            if (error is not null) throw error;
            return (t1 - t0) * 1000.0 / Stopwatch.Frequency;
        }

        // Warmup.
        for (int w = 0; w < 4; w++) RunBatch(1);

        int reps = 1;
        while (RunBatch(reps) < 120.0) reps = checked(reps * 2);
        double elapsedMs = RunBatch(reps);

        Volatile.Write(ref done, 1);
        barrierStart.SignalAndWait();
        foreach (var w in workers) w.Join();

        double batchUs = elapsedMs * 1000.0 / reps;
        double mQueriesPerSec = totalQueries / batchUs;
        Console.WriteLine($"{threads},{batchUs:R},{mQueriesPerSec:R},{reps},{totalQueries}");
        Console.Error.WriteLine($"validated=1;expected={expectedSum};sink={workerSinks.Sum()}");
    }
}

internal static class SustainedBench
{
    private const int DurationMs = 2_000;

    internal static void Run(string scenario)
    {
        switch (scenario)
        {
            case "4r1w-10k-point-immediate":
                RunClassic4R1W("Point", "ImmediateWriter", scenario);
                break;
            case "4r1w-10k-broad-immediate":
                RunClassic4R1W("Broad", "ImmediateWriter", scenario);
                break;
            case "4r1w-10k-point-snapshot":
                RunClassic4R1W("Point", "SnapshotWriter", scenario);
                break;
            case "4r1w-10k-broad-snapshot":
                RunClassic4R1W("Broad", "SnapshotWriter", scenario);
                break;
            case "12r4w-100k-point-concurrent":
                RunContended12R4W(mixed: false, scenario);
                break;
            case "12r4w-100k-mixed-concurrent":
                RunContended12R4W(mixed: true, scenario);
                break;
            default:
                throw new ArgumentException($"Unknown sustained scenario: {scenario}");
        }
    }

    private static void RunClassic4R1W(string width, string mode, string scenario)
    {
        const int Size = 10_000;
        const int Readers = 4;
        Random random = new(73211);
        var first = new SpatialEntry<int>[Size];
        var second = new SpatialEntry<int>[Size];
        for (int i = 0; i < Size; i++)
        {
            double x = random.NextDouble() * 1000;
            double y = random.NextDouble() * 1000;
            Rectangle a = new(x, y, x + 1 + random.NextDouble() * 4, y + 1 + random.NextDouble() * 4);
            Rectangle b = new(a.MinX + 50, a.MinY + 50, a.MaxX + 50, a.MaxY + 50);
            first[i] = new SpatialEntry<int>(a, i);
            second[i] = new SpatialEntry<int>(b, i);
        }
        var queries = new Rectangle[64];
        double queryWidth = width == "Point" ? 0 : 1000;
        for (int i = 0; i < queries.Length; i++)
        {
            double x = random.NextDouble() * 1000;
            double y = random.NextDouble() * 1000;
            queries[i] = new Rectangle(x, y, x + queryWidth, y + queryWidth);
        }

        SnapshotRTree<int>? snapshot = null;
        ConcurrentRTree<int>? immediate = null;
        Func<Rectangle, List<int>, int> search;
        if (mode == "SnapshotWriter")
        {
            snapshot = new SnapshotRTree<int>();
            snapshot.ReplaceAll(first);
            search = snapshot.Search;
        }
        else
        {
            immediate = new ConcurrentRTree<int>();
            immediate.BulkLoad(first);
            search = immediate.Search;
        }

        try
        {
            using var start = new ManualResetEventSlim(false);
            using var ready = new CountdownEvent(Readers + 1);
            long deadline = 0;
            long[] counts = new long[Readers];
            var samples = Enumerable.Range(0, Readers).Select(_ => new List<double>(4096)).ToArray();
            Exception? failure = null;

            var readers = Enumerable.Range(0, Readers).Select(worker => new Thread(() =>
            {
                try
                {
                    var results = new List<int>(256);
                    for (int i = 0; i < 64; i++)
                    {
                        results.Clear();
                        search(queries[i], results);
                    }
                    ready.Signal();
                    start.Wait();
                    long count = 0;
                    while (true)
                    {
                        if ((count & 255) == 0 && Stopwatch.GetTimestamp() >= deadline) break;
                        Rectangle query = queries[(int)((count * 17 + worker) & 63)];
                        results.Clear();
                        if ((count & 63) == 0)
                        {
                            long before = Stopwatch.GetTimestamp();
                            int found = search(query, results);
                            samples[worker].Add((Stopwatch.GetTimestamp() - before) * 1_000_000.0 / Stopwatch.Frequency);
                            if (found != results.Count) throw new InvalidOperationException("Search count differs from list length.");
                        }
                        else
                        {
                            search(query, results);
                        }
                        count++;
                    }
                    counts[worker] = count;
                }
                catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
            }) { IsBackground = true }).ToArray();

            long writerFrames = 0;
            long writerTicks = 0;
            var writer = new Thread(() =>
            {
                try
                {
                    ready.Signal();
                    start.Wait();
                    while (Stopwatch.GetTimestamp() < deadline)
                    {
                        SpatialEntry<int>[] entries = (writerFrames & 1) == 0 ? second : first;
                        long before = Stopwatch.GetTimestamp();
                        if (snapshot is not null)
                        {
                            snapshot.ReplaceAll(entries);
                        }
                        else
                        {
                            for (int i = 0; i < entries.Length; i++)
                                if (!immediate!.Move(i, entries[i].Bounds))
                                    throw new InvalidOperationException("Move failed.");
                        }
                        writerTicks += Stopwatch.GetTimestamp() - before;
                        writerFrames++;
                        Thread.Sleep(10);
                    }
                }
                catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
            }) { IsBackground = true };

            foreach (var r in readers) r.Start();
            writer.Start();
            ready.Wait();
            long began = Stopwatch.GetTimestamp();
            deadline = began + DurationMs * Stopwatch.Frequency / 1_000;
            start.Set();
            foreach (var r in readers) r.Join();
            long ended = Stopwatch.GetTimestamp();
            writer.Join();
            if (failure is not null) throw failure;

            double elapsed = (ended - began) / (double)Stopwatch.Frequency;
            double[] sorted = samples.SelectMany(x => x).Order().ToArray();
            static double Pct(double[] values, double f) => values[(int)Math.Floor((values.Length - 1) * f)];
            double readsPerSec = counts.Sum() / elapsed;
            double writerOpsPerSec = (writerFrames * (double)Size) / elapsed;
            Console.WriteLine(FormattableString.Invariant($"{scenario},{readsPerSec:F1},{Pct(sorted, 0.50):F3},{Pct(sorted, 0.95):F3},{Pct(sorted, 0.99):F3},{sorted[^1]:F3},{writerFrames},{writerOpsPerSec:F1}"));
            Console.Error.WriteLine($"validated=1;samples={sorted.Length};reads={counts.Sum()}");
        }
        finally
        {
            immediate?.Dispose();
        }
    }

    private static void RunContended12R4W(bool mixed, string scenario)
    {
        const int Size = 100_000;
        const int Readers = 12;
        const int Writers = 4;
        Random random = new(73211);
        var first = new SpatialEntry<int>[Size];
        var second = new SpatialEntry<int>[Size];
        for (int i = 0; i < Size; i++)
        {
            double x = random.NextDouble() * 1000;
            double y = random.NextDouble() * 1000;
            Rectangle a = new(x, y, x + 1 + random.NextDouble() * 4, y + 1 + random.NextDouble() * 4);
            Rectangle b = new(a.MinX + 5, a.MinY + 5, a.MaxX + 5, a.MaxY + 5);
            first[i] = new SpatialEntry<int>(a, i);
            second[i] = new SpatialEntry<int>(b, i);
        }
        var queries = new Rectangle[128];
        for (int i = 0; i < queries.Length; i++)
        {
            double x = random.NextDouble() * 1000;
            double y = random.NextDouble() * 1000;
            double w = mixed ? ((i & 3) switch { 0 => 0, 1 => 10, 2 => 30, _ => 80 }) : 0;
            queries[i] = new Rectangle(x, y, x + w, y + w);
        }

        using var tree = new ConcurrentRTree<int>();
        tree.BulkLoad(first);

        using var start = new ManualResetEventSlim(false);
        using var ready = new CountdownEvent(Readers + Writers);
        long deadline = 0;
        long[] readCounts = new long[Readers];
        long[] writeCounts = new long[Writers];
        var samples = Enumerable.Range(0, Readers).Select(_ => new List<double>(4096)).ToArray();
        Exception? failure = null;

        var readers = Enumerable.Range(0, Readers).Select(worker => new Thread(() =>
        {
            try
            {
                var results = new List<int>(256);
                for (int i = 0; i < 64; i++) { results.Clear(); tree.Search(queries[i], results); }
                ready.Signal();
                start.Wait();
                long count = 0;
                while (true)
                {
                    if ((count & 7) == 0 && Stopwatch.GetTimestamp() >= deadline) break;
                    Rectangle query = queries[(int)((count * 17 + worker) & 127)];
                    results.Clear();
                    if (count < 256 || (count & 31) == 0)
                    {
                        long before = Stopwatch.GetTimestamp();
                        int found = tree.Search(query, results);
                        samples[worker].Add((Stopwatch.GetTimestamp() - before) * 1_000_000.0 / Stopwatch.Frequency);
                        if (found != results.Count) throw new InvalidOperationException("Search count mismatch.");
                    }
                    else
                    {
                        tree.Search(query, results);
                    }
                    count++;
                }
                readCounts[worker] = count;
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
        }) { IsBackground = true }).ToArray();

        int slice = Size / Writers;
        var writers = Enumerable.Range(0, Writers).Select(worker => new Thread(() =>
        {
            try
            {
                int from = worker * slice;
                int to = from + slice;
                ready.Signal();
                start.Wait();
                long moves = 0;
                int phase = 0;
                while (Stopwatch.GetTimestamp() < deadline)
                {
                    var target = (phase & 1) == 0 ? second : first;
                    for (int i = from; i < to; i++)
                    {
                        if ((i & 255) == 0 && Stopwatch.GetTimestamp() >= deadline) break;
                        if (!tree.Move(i, target[i].Bounds))
                            throw new InvalidOperationException("Move failed.");
                        moves++;
                    }
                    phase++;
                }
                writeCounts[worker] = moves;
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
        }) { IsBackground = true }).ToArray();

        foreach (var r in readers) r.Start();
        foreach (var w in writers) w.Start();
        ready.Wait();
        long began = Stopwatch.GetTimestamp();
        deadline = began + DurationMs * Stopwatch.Frequency / 1_000;
        start.Set();
        foreach (var r in readers) r.Join();
        long ended = Stopwatch.GetTimestamp();
        foreach (var w in writers) w.Join();
        if (failure is not null) throw failure;

        double elapsed = (ended - began) / (double)Stopwatch.Frequency;
        double[] sorted = samples.SelectMany(x => x).Order().ToArray();
        static double Pct(double[] values, double f) => values[(int)Math.Floor((values.Length - 1) * f)];
        double readsPerSec = readCounts.Sum() / elapsed;
        double writerMovesPerSec = writeCounts.Sum() / elapsed;
        Console.WriteLine(FormattableString.Invariant($"{scenario},{readsPerSec:F1},{Pct(sorted, 0.50):F3},{Pct(sorted, 0.95):F3},{Pct(sorted, 0.99):F3},{sorted[^1]:F3},0,{writerMovesPerSec:F1}"));
        Console.Error.WriteLine($"validated=1;samples={sorted.Length};reads={readCounts.Sum()};writes={writeCounts.Sum()}");
    }
}
