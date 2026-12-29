using System.Numerics;
using System.Reflection;
using Tedd.RTree;

internal static class TopologyAndConcurrencyChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    internal static void Run()
    {
        CheckL3Topology();
        CheckAdaptiveShardExecutor();
        CheckLargeParallelSearchBatchAndDuplicateListFallback();
        CheckHighConcurrency2DStress();
        CheckHighConcurrencyGenericStress();
        CheckExtremeInt3DAnd2DSplitBoundaries();
        CheckReferenceTypeMutations();
    }

    private static void CheckL3Topology()
    {
        Assembly asm = typeof(RTree<int>).Assembly;
        Type topoType = asm.GetType("Tedd.RTree.L3Topology")!;
        object topo = topoType.GetField("Current", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

        int totalLogical = (int)topoType.GetProperty("TotalLogicalProcessors", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(topo)!;
        int totalPhysical = (int)topoType.GetProperty("TotalPhysicalCores", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(topo)!;
        bool hasMultiple = (bool)topoType.GetProperty("HasMultipleL3Domains", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(topo)!;
        bool pinSupported = (bool)topoType.GetProperty("IsPinningSupported", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(topo)!;
        Array domains = (Array)topoType.GetProperty("Domains", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(topo)!;

        Check(totalLogical >= 1 && totalPhysical >= 1 && totalLogical >= totalPhysical, "Invalid logical/physical core counts.");
        Check(domains.Length >= 1, "Expected at least one L3 domain.");
        Check(hasMultiple == (domains.Length > 1), "HasMultipleL3Domains mismatch.");

        object lastDomain = domains.GetValue(domains.Length - 1)!;
        Type domType = lastDomain.GetType();
        ulong lastLogicalMask = (ulong)domType.GetField("LogicalMask", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(lastDomain)!;
        bool lastContainsCore0 = (bool)domType.GetField("ContainsCoreZero", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(lastDomain)!;
        int lastLogicalCount = BitOperations.PopCount(lastLogicalMask);
        Check(lastLogicalCount >= 1, "Last L3 domain mask must be non-empty.");
        if (hasMultiple)
            Check(!lastContainsCore0 && (lastLogicalMask & 1UL) == 0, "Multi-L3 last domain must avoid Core 0.");

        MethodInfo tryConfine = topoType.GetMethod("TryGetLastL3Confinement", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object?[] args0 = [0, (ushort)0, 0UL];
        Check(!(bool)tryConfine.Invoke(topo, args0)!, "Zero shards must not confine.");

        object?[] argsFit = [lastLogicalCount, (ushort)0, 0UL];
        bool fitOk = (bool)tryConfine.Invoke(topo, argsFit)!;
        Check(fitOk == pinSupported, "Last L3 confinement mismatch when shardCount == PopCount(lastMask).");
        if (fitOk)
        {
            ulong chosenMask = (ulong)argsFit[2]!;
            Check(BitOperations.PopCount(chosenMask) >= lastLogicalCount, "Confined mask has fewer logical threads than shardCount.");
        }

        object?[] argsOverflow = [lastLogicalCount + 1, (ushort)0, 0UL];
        Check(!(bool)tryConfine.Invoke(topo, argsOverflow)!, "shardCount > PopCount(lastMask) must not confine to last L3 alone.");

        MethodInfo tryDomain = topoType.GetMethod("TryGetWorkerDomain", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int spillWorkers = Math.Min(32, totalLogical);
        for (int w = 0; w < spillWorkers; w++)
        {
            object?[] wArgs = [w, spillWorkers, false, (ushort)0, 0UL];
            bool ok = (bool)tryDomain.Invoke(topo, wArgs)!;
            if (pinSupported)
                Check(ok && (ulong)wArgs[4]! != 0, $"Worker {w}/{spillWorkers} should receive a valid L3 domain mask.");
        }
    }

    private static void CheckAdaptiveShardExecutor()
    {
        // Exercise parallel PackedRTree, RTree, and RTree3D builds across both L3-confined and spillover sizes.
        Random rng = new(424242);
        const int n = 12_000;
        SpatialEntry<int>[] items2D = new SpatialEntry<int>[n];
        SpatialEntry3D<int, int>[] items3D = new SpatialEntry3D<int, int>[n];
        for (int i = 0; i < n; i++)
        {
            double x = rng.NextDouble() * 1000, y = rng.NextDouble() * 1000;
            items2D[i] = new(new Rectangle(x, y, x + 2, y + 2), i);
            int ix = rng.Next(-500, 500), iy = rng.Next(-500, 500), iz = rng.Next(-500, 500);
            items3D[i] = new(new Box<int>(ix, iy, iz, ix + 3, iy + 3, iz + 3), i);
        }

        PackedRTree<int> packed = new(items2D);
        RTree<int> rtree = new();
        rtree.BulkLoad(items2D);
        RTree3D<int, int> rtree3D = new();
        rtree3D.BulkLoad(items3D);
        Check(packed.Count == n && rtree.Count == n && rtree3D.Count == n, "Parallel bulk load count mismatch.");

        for (int q = 0; q < 20; q++)
        {
            double x = rng.NextDouble() * 1000, y = rng.NextDouble() * 1000;
            Rectangle query = new(x, y, x + 80, y + 80);
            int[] exp = items2D.Where(e => e.Bounds.Intersects(query)).Select(e => e.Item).Order().ToArray();
            Check(packed.Search(query).Order().SequenceEqual(exp), $"Parallel PackedRTree mismatch q={q}.");
            Check(rtree.Search(query).Order().SequenceEqual(exp), $"Parallel RTree mismatch q={q}.");
        }
        for (int q = 0; q < 20; q++)
        {
            int x = rng.Next(-500, 500), y = rng.Next(-500, 500), z = rng.Next(-500, 500);
            Box<int> query = new(x, y, z, x + 120, y + 120, z + 120);
            int[] exp = items3D.Where(e => e.Bounds.Intersects(query)).Select(e => e.Item).Order().ToArray();
            Check(rtree3D.Search(query).Order().SequenceEqual(exp), $"Parallel RTree3D mismatch q={q}.");
        }
    }

    private static void CheckLargeParallelSearchBatchAndDuplicateListFallback()
    {
        Random rng = new(998877);
        const int n = 4_000;
        const int qCount = 256; // Above parallel multi-L3 threshold (>= 128)
        SpatialEntry<int>[] items = new SpatialEntry<int>[n];
        for (int i = 0; i < n; i++)
        {
            double x = rng.NextDouble() * 500, y = rng.NextDouble() * 500;
            items[i] = new(new Rectangle(x, y, x + 5, y + 5), i);
        }
        Rectangle[] queries = new Rectangle[qCount];
        for (int i = 0; i < qCount; i++)
        {
            double x = rng.NextDouble() * 500, y = rng.NextDouble() * 500;
            double w = (i & 3) == 0 ? 0 : 40;
            queries[i] = new(x, y, x + w, y + w);
        }

        PackedRTree<int> packed = new(items);
        RTree<int> rtree = new();
        rtree.BulkLoad(items);
        using ConcurrentRTree<int> concurrent = new();
        concurrent.BulkLoad(items);
        SnapshotRTree<int> snapshot = new();
        snapshot.ReplaceAll(items);

        int[] expectedCounts = new int[qCount];
        int[][] expectedResults = new int[qCount][];
        long expectedTotal = 0;
        for (int i = 0; i < qCount; i++)
        {
            expectedResults[i] = items.Where(e => e.Bounds.Intersects(queries[i])).Select(e => e.Item).Order().ToArray();
            expectedCounts[i] = expectedResults[i].Length;
            expectedTotal += expectedCounts[i];
        }

        void VerifyDistinct(string name, Func<Rectangle[], List<int>[], int[], long> runBatch)
        {
            List<int>[] outputs = Enumerable.Range(0, qCount).Select(_ => new List<int>()).ToArray();
            int[] counts = new int[qCount];
            long total = runBatch(queries, outputs, counts);
            Check(total == expectedTotal, $"{name}: parallel batch total mismatch.");
            for (int i = 0; i < qCount; i++)
            {
                Check(counts[i] == expectedCounts[i], $"{name}: count mismatch at {i}.");
                Check(outputs[i].Order().SequenceEqual(expectedResults[i]), $"{name}: items mismatch at {i}.");
            }
        }

        void VerifyAliased(string name, Func<Rectangle[], List<int>[], int[], long> runBatch)
        {
            // Share one List<int> between indices 0 and 128 to force HasDistinctResultLists() sequential fallback.
            List<int>[] outputs = Enumerable.Range(0, qCount).Select(_ => new List<int>()).ToArray();
            outputs[128] = outputs[0];
            int[] counts = new int[qCount];
            long total = runBatch(queries, outputs, counts);
            Check(total == expectedTotal, $"{name}: aliased batch total mismatch.");
            Check(counts[0] == expectedCounts[0] && counts[128] == expectedCounts[128], $"{name}: aliased counts mismatch.");
            int[] combinedExpected = expectedResults[0].Concat(expectedResults[128]).Order().ToArray();
            Check(outputs[0].Order().SequenceEqual(combinedExpected), $"{name}: aliased shared list lost or corrupted entries.");
        }

        VerifyDistinct("PackedRTree", (q, r, c) => packed.SearchBatch(q, r, c));
        VerifyDistinct("RTree", (q, r, c) => rtree.SearchBatch(q, r, c));
        VerifyDistinct("ConcurrentRTree", (q, r, c) => concurrent.SearchBatch(q, r, c));
        VerifyDistinct("SnapshotRTree", (q, r, c) => snapshot.SearchBatch(q, r, c));

        VerifyAliased("PackedRTree", (q, r, c) => packed.SearchBatch(q, r, c));
        VerifyAliased("RTree", (q, r, c) => rtree.SearchBatch(q, r, c));
        VerifyAliased("ConcurrentRTree", (q, r, c) => concurrent.SearchBatch(q, r, c));
        VerifyAliased("SnapshotRTree", (q, r, c) => snapshot.SearchBatch(q, r, c));
    }

    private static void CheckHighConcurrency2DStress()
    {
        const int n = 8_000;
        Random rng = new(13579);
        SpatialEntry<int>[] initial = new SpatialEntry<int>[n];
        Rectangle[] movedBounds = new Rectangle[n];
        for (int i = 0; i < n; i++)
        {
            double x = rng.NextDouble() * 1000, y = rng.NextDouble() * 1000;
            Rectangle r = new(x, y, x + 2, y + 2);
            double delta = (i & 3) == 0 ? 75.0 : 0.25;
            initial[i] = new(r, i);
            movedBounds[i] = new(r.MinX + delta, r.MinY + delta, r.MaxX + delta, r.MaxY + delta);
        }

        using ConcurrentRTree<int> tree = new(16);
        tree.BulkLoad(initial);

        Rectangle[] queries = Enumerable.Range(0, 128).Select(i =>
        {
            double x = (i * 37) % 1000, y = (i * 53) % 1000;
            double w = (i & 3) switch { 0 => 0, 1 => 15, 2 => 80, _ => 250 };
            return new Rectangle(x, y, x + w, y + w);
        }).ToArray();

        using ManualResetEventSlim start = new(false);
        Exception? error = null;
        int stop = 0;

        // 4 writers toggling disjoint item ranges + add/remove churn of extra IDs
        int stride = n / 4;
        Task[] writers = Enumerable.Range(0, 4).Select(w => Task.Run(() =>
        {
            try
            {
                start.Wait();
                int lo = w * stride, hi = lo + stride;
                for (int round = 0; round < 2; round++)
                {
                    bool toMoved = (round & 1) == 0;
                    for (int i = lo; i < hi; i++)
                    {
                        if (!tree.Move(i, toMoved ? movedBounds[i] : initial[i].Bounds))
                            throw new Exception($"Move failed for item {i} in round {round}.");
                    }
                    int tempId = n + w * 1000 + round;
                    Rectangle tb = new(w * 100, round * 100, w * 100 + 5, round * 100 + 5);
                    if (!tree.Add(tb, tempId)) throw new Exception("Temp Add failed.");
                    if (!tree.Remove(tempId)) throw new Exception("Temp Remove failed.");
                }
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref error, ex, null); }
        })).ToArray();

        // 16 concurrent readers hammering optimistic + fallback + full-world linearizability checks
        Task[] readers = Enumerable.Range(0, 16).Select(r => Task.Run(() =>
        {
            try
            {
                List<int> found = new(256);
                Rectangle fullWorld = new(-100, -100, 1200, 1200);
                start.Wait();
                int iter = 0;
                while (Volatile.Read(ref stop) == 0)
                {
                    found.Clear();
                    Rectangle q = (iter & 31) == 0 ? fullWorld : queries[(iter + r * 7) & 127];
                    int c = tree.Search(q, found);
                    if (c != found.Count)
                        throw new Exception($"Reader {r}: Search returned {c} != list.Count {found.Count}.");
                    if ((iter & 31) == 0)
                    {
                        // Every permanent item 0..n-1 is always present inside fullWorld with zero duplicates.
                        int distinct = found.Distinct().Count();
                        if (distinct != found.Count)
                            throw new Exception($"Reader {r}: duplicate entries observed ({found.Count} vs {distinct}).");
                        if (found.Count < n)
                            throw new Exception($"Reader {r}: lost permanent entry during concurrent Move ({found.Count} < {n}).");
                    }
                    iter++;
                }
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref error, ex, null); }
        })).ToArray();

        start.Set();
        Task.WaitAll(writers);
        Volatile.Write(ref stop, 1);
        Task.WaitAll(readers);
        if (error is not null) throw error;

        Check(tree.Count == n, $"Final count mismatch: {tree.Count} != {n}.");
        for (int i = 0; i < 32; i++)
        {
            int[] exp = initial.Where(e => e.Bounds.Intersects(queries[i])).Select(e => e.Item).Order().ToArray();
            int[] act = tree.Search(queries[i]).Order().ToArray();
            Check(act.SequenceEqual(exp), $"Post-stress differential mismatch at query {i}.");
        }
    }

    private static void CheckHighConcurrencyGenericStress()
    {
        const int n = 4_000;
        Random rng = new(24680);
        SpatialEntry3D<int, int>[] initial3D = new SpatialEntry3D<int, int>[n];
        Box<int>[] moved3D = new Box<int>[n];
        SpatialEntry2D<int, int>[] initial2D = new SpatialEntry2D<int, int>[n];
        Rectangle2D<int>[] moved2D = new Rectangle2D<int>[n];

        for (int i = 0; i < n; i++)
        {
            int x = rng.Next(-400, 400), y = rng.Next(-400, 400), z = rng.Next(-400, 400);
            int d = (i & 3) == 0 ? 60 : 1;
            initial3D[i] = new(new Box<int>(x, y, z, x + 3, y + 3, z + 3), i);
            moved3D[i] = new(x + d, y + d, z + d, x + d + 3, y + d + 3, z + d + 3);
            initial2D[i] = new(new Rectangle2D<int>(x, y, x + 3, y + 3), i);
            moved2D[i] = new(x + d, y + d, x + d + 3, y + d + 3);
        }

        using ConcurrentRTree3D<int, int> tree3D = new(16);
        using ConcurrentRTree2D<int, int> tree2D = new(16);
        tree3D.BulkLoad(initial3D);
        tree2D.BulkLoad(initial2D);

        using ManualResetEventSlim start = new(false);
        Exception? error = null;
        int stop = 0;
        int stride = n / 4;

        Task[] writers = Enumerable.Range(0, 4).Select(w => Task.Run(() =>
        {
            try
            {
                start.Wait();
                int lo = w * stride, hi = lo + stride;
                for (int round = 0; round < 2; round++)
                {
                    bool toMoved = (round & 1) == 0;
                    for (int i = lo; i < hi; i++)
                    {
                        if (!tree3D.Move(i, toMoved ? moved3D[i] : initial3D[i].Bounds))
                            throw new Exception($"3D Move failed for {i}.");
                        if (!tree2D.Move(i, toMoved ? moved2D[i] : initial2D[i].Bounds))
                            throw new Exception($"2D Move failed for {i}.");
                    }
                }
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref error, ex, null); }
        })).ToArray();

        Task[] readers = Enumerable.Range(0, 12).Select(r => Task.Run(() =>
        {
            try
            {
                List<int> found = new(256);
                Box<int> all3D = new(-600, -600, -600, 600, 600, 600);
                Rectangle2D<int> all2D = new(-600, -600, 600, 600);
                start.Wait();
                int iter = 0;
                while (Volatile.Read(ref stop) == 0)
                {
                    found.Clear();
                    if ((iter & 15) == 0)
                    {
                        int c3 = tree3D.Search(all3D, found);
                        if (c3 != n || found.Count != n) throw new Exception($"3D full count {c3} != {n}.");
                        found.Clear();
                        int c2 = tree2D.Search(all2D, found);
                        if (c2 != n || found.Count != n) throw new Exception($"2D full count {c2} != {n}.");
                    }
                    else
                    {
                        int x = ((iter * 29 + r * 43) % 800) - 400;
                        int c3 = tree3D.Search(new Box<int>(x, x, x, x + 80, x + 80, x + 80), found);
                        if (c3 != found.Count) throw new Exception("3D search count mismatch.");
                    }
                    iter++;
                }
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref error, ex, null); }
        })).ToArray();

        start.Set();
        Task.WaitAll(writers);
        Volatile.Write(ref stop, 1);
        Task.WaitAll(readers);
        if (error is not null) throw error;

        Check(tree3D.Count == n && tree2D.Count == n, "Generic concurrent final count mismatch.");
        Box<int> probe3D = new(-100, -100, -100, 100, 100, 100);
        int[] exp3D = initial3D.Where(e => e.Bounds.Intersects(probe3D)).Select(e => e.Item).Order().ToArray();
        Check(tree3D.Search(probe3D).Order().SequenceEqual(exp3D), "3D post-stress differential mismatch.");
    }

    private static void CheckExtremeInt3DAnd2DSplitBoundaries()
    {
        // Exercises both fast 64-bit SplitInt32Fast17 and exact UInt128 SplitSlow overflow fallback.
        RTree3D<int, int> tree3D = new(16);
        RTree2D<int, int> tree2D = new(16);
        List<(Box<int> Box, int Id)> ref3D = [];
        List<(Rectangle2D<int> Rect, int Id)> ref2D = [];

        int[] extremeCoords = [int.MinValue, -2_097_152, -1_048_576, -500, 0, 500, 1_048_575, 2_097_151, int.MaxValue - 10];
        int id = 0;
        foreach (int c in extremeCoords)
        {
            for (int k = 0; k < 4; k++)
            {
                int x1 = c == int.MaxValue - 10 ? int.MaxValue : c + k;
                var b = new Box<int>(c, c, c, x1, x1, x1);
                var r = new Rectangle2D<int>(c, c, x1, x1);
                tree3D.Insert(b, id);
                tree2D.Insert(r, id);
                ref3D.Add((b, id));
                ref2D.Add((r, id));
                id++;
            }
        }
        // Also insert full-range spanning boxes that force SplitSlow fallback.
        var span3D = new Box<int>(int.MinValue, int.MinValue, int.MinValue, int.MaxValue, int.MaxValue, int.MaxValue);
        var span2D = new Rectangle2D<int>(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue);
        tree3D.Insert(span3D, id); ref3D.Add((span3D, id));
        tree2D.Insert(span2D, id); ref2D.Add((span2D, id));
        id++;

        for (int i = 0; i < ref3D.Count; i++)
        {
            Box<int> q3 = ref3D[i].Box;
            int[] exp3 = ref3D.Where(e => e.Box.Intersects(q3)).Select(e => e.Id).Order().ToArray();
            Check(tree3D.Search(q3).Order().SequenceEqual(exp3), $"Extreme 3D int mismatch at {i}.");

            Rectangle2D<int> q2 = ref2D[i].Rect;
            int[] exp2 = ref2D.Where(e => e.Rect.Intersects(q2)).Select(e => e.Id).Order().ToArray();
            Check(tree2D.Search(q2).Order().SequenceEqual(exp2), $"Extreme 2D int mismatch at {i}.");
        }

        // Update & remove across extreme boundary items
        for (int i = 0; i < ref3D.Count; i += 2)
        {
            Check(tree3D.Remove(ref3D[i].Box, ref3D[i].Id), $"Extreme 3D int remove failed at {i}.");
            Check(tree2D.Remove(ref2D[i].Rect, ref2D[i].Id), $"Extreme 2D int remove failed at {i}.");
        }
        Check(tree3D.Count == ref3D.Count - (ref3D.Count + 1) / 2, "Extreme 3D remaining count mismatch.");
        Check(tree2D.Count == ref2D.Count - (ref2D.Count + 1) / 2, "Extreme 2D remaining count mismatch.");
    }

    private static void CheckReferenceTypeMutations()
    {
        // Ensures SplitFast17 / RemoveAt / OptimisticBuffer handle reference-type T cleanly.
        RTree<string> rtree = new(16);
        using ConcurrentRTree<string> ctree = new(16);
        SpatialEntry<string>[] entries = Enumerable.Range(0, 600)
            .Select(i => new SpatialEntry<string>(new Rectangle(i, i, i + 2, i + 2), $"item-{i}"))
            .ToArray();
        rtree.BulkLoad(entries);
        ctree.BulkLoad(entries);
        for (int i = 0; i < 200; i++)
        {
            Rectangle next = new(i + 500, i + 500, i + 502, i + 502);
            Check(rtree.Update(entries[i].Bounds, entries[i].Item, next), $"Ref RTree update {i}.");
            Check(ctree.Move(entries[i].Item, next), $"Ref ConcurrentRTree move {i}.");
            Check(rtree.Search(next).Contains(entries[i].Item), $"Ref RTree search {i}.");
            Check(ctree.Search(next).Contains(entries[i].Item), $"Ref ConcurrentRTree search {i}.");
        }
        for (int i = 0; i < 200; i++)
        {
            Rectangle cur = new(i + 500, i + 500, i + 502, i + 502);
            Check(rtree.Remove(cur, entries[i].Item), $"Ref RTree remove {i}.");
            Check(ctree.Remove(entries[i].Item), $"Ref ConcurrentRTree remove {i}.");
        }
        Check(rtree.Count == 400 && ctree.Count == 400, "Reference-type final count mismatch.");
    }
}
