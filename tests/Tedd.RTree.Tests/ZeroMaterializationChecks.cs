using Tedd.RTree;

internal static class ZeroMaterializationChecks
{
    private struct SumVisitor : ISpatialVisitor<int>
    {
        public long Sum;
        public int Count;
        public int Limit;

        public bool Visit(int item)
        {
            Sum += item;
            Count++;
            return Limit <= 0 || Count < Limit;
        }
    }

    internal static void Run()
    {
        VerifyPackedExtremeDoubles();
        foreach (int capacity in new[] { 4, 16, 32 })
        {
            VerifyPackedAndRTree2D(capacity);
            VerifyGeneric2D(capacity);
            VerifyGeneric3D(capacity);
        }
        VerifySnapshotsAndConcurrent();
    }

    private static void Check(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void VerifyPackedExtremeDoubles()
    {
        // Tests extreme doubles beyond float.MaxValue, subnormals, and ulp-tight boundaries
        // to verify BranchBlock8 outward rounding never drops a hit or falsely claims containment.
        var items = new List<SpatialEntry<int>>();
        int id = 0;
        double[] coords =
        [
            -1e300, -1e38, -1.0 - 1e-12, -1.0, -1e-300, -double.Epsilon,
            0.0, double.Epsilon, 1e-300, 1.0 - 1e-12, 1.0, 1.0 + 1e-12, 1e38, 1e300
        ];
        foreach (double x in coords)
            foreach (double y in coords)
                items.Add(new SpatialEntry<int>(new Rectangle(x, y, x, y), id++));

        var packed = new PackedRTree<int>(items, maxEntries: 16);
        Rectangle[] queries =
        [
            new(-1e300, -1e300, -1e300, -1e300),
            new(1e300, 1e300, 1e300, 1e300),
            new(-1e300, -1e300, 1e300, 1e300),
            new(1.0 - 1e-12, 1.0 - 1e-12, 1.0 + 1e-12, 1.0 + 1e-12),
            new(1.0, 1.0, 1.0, 1.0),
            new(-double.Epsilon, -double.Epsilon, double.Epsilon, double.Epsilon),
            new(1e-300, 1e-300, 1e-300, 1e-300),
            new(5.0, 5.0, 6.0, 6.0),
            new(1.0 + 2e-12, 1.0 + 2e-12, 2.0, 2.0)
        ];

        var results = new List<int>();
        foreach (Rectangle q in queries)
        {
            var expected = items.Where(e => e.Bounds.Intersects(q)).Select(e => e.Item).Order().ToArray();
            results.Clear();
            int got = packed.Search(q, results);
            Check(got == expected.Length && results.Order().SequenceEqual(expected), $"Extreme double Search mismatch for {q}");
            Check(packed.AnyIntersects(q) == (expected.Length > 0), $"Extreme double AnyIntersects mismatch for {q}");
            Check(packed.CountIntersections(q) == expected.Length, $"Extreme double CountIntersections mismatch for {q}");
            var vis = new SumVisitor();
            int visCount = packed.Search(q, ref vis);
            Check(visCount == expected.Length && vis.Count == expected.Length && vis.Sum == expected.Sum(x => (long)x),
                $"Extreme double Visitor mismatch for {q}");
        }
    }

    private static void VerifyPackedAndRTree2D(int capacity)
    {
        var rng = new Random(4242 + capacity);
        var entries = new SpatialEntry<int>[1500];
        for (int i = 0; i < entries.Length; i++)
        {
            double x = rng.NextDouble() * 1000;
            double y = rng.NextDouble() * 1000;
            entries[i] = new SpatialEntry<int>(new Rectangle(x, y, x + rng.NextDouble() * 15, y + rng.NextDouble() * 15), i);
        }

        var packed = new PackedRTree<int>(entries, capacity);
        var rtree = new RTree<int>(capacity);
        rtree.BulkLoad(entries);

        // Also test single-leaf and empty trees.
        var emptyPacked = new PackedRTree<int>([], capacity);
        var singlePacked = new PackedRTree<int>(entries[..Math.Min(5, capacity)], capacity);
        Check(!emptyPacked.AnyIntersects(new Rectangle(0, 0, 1000, 1000)), "Empty AnyIntersects");
        Check(emptyPacked.CountIntersections(new Rectangle(0, 0, 1000, 1000)) == 0, "Empty Count");
        Check(singlePacked.CountIntersections(new Rectangle(0, 0, 1020, 1020)) == Math.Min(5, capacity), "Single leaf Count");

        Rectangle[] queries =
        [
            new(-50, -50, -10, -10),
            new(0, 0, 1020, 1020),
            new(200, 200, 210, 210),
            new(100, 100, 450, 450),
            new(400, 400, 401, 401),
            new(700, 100, 950, 850)
        ];

        foreach (Rectangle q in queries)
        {
            int[] exp = entries.Where(e => e.Bounds.Intersects(q)).Select(e => e.Item).ToArray();
            long expSum = exp.Sum(x => (long)x);

            Check(packed.AnyIntersects(q) == (exp.Length > 0), $"Packed AnyIntersects cap={capacity}");
            Check(packed.CountIntersections(q) == exp.Length, $"Packed Count cap={capacity}");
            var pv = new SumVisitor();
            Check(packed.Search(q, ref pv) == exp.Length && pv.Sum == expSum, $"Packed Visitor cap={capacity}");
            if (exp.Length >= 5)
            {
                var early = new SumVisitor { Limit = 5 };
                Check(packed.Search(q, ref early) == 5 && early.Count == 5, $"Packed EarlyExit cap={capacity}");
            }

            Check(rtree.AnyIntersects(q) == (exp.Length > 0), $"RTree AnyIntersects cap={capacity}");
            Check(rtree.CountIntersections(q) == exp.Length, $"RTree Count cap={capacity}");
            var rv = new SumVisitor();
            Check(rtree.Search(q, ref rv) == exp.Length && rv.Sum == expSum, $"RTree Visitor cap={capacity}");
            if (exp.Length >= 5)
            {
                var early = new SumVisitor { Limit = 5 };
                Check(rtree.Search(q, ref early) == 5 && early.Count == 5, $"RTree EarlyExit cap={capacity}");
            }
        }

        // Mutate RTree so _isPackedContiguous becomes false and re-verify CountIntersections/Visitor.
        rtree.Insert(new Rectangle(500, 500, 505, 505), 99999);
        Rectangle qMut = new(0, 0, 1020, 1020);
        Check(rtree.CountIntersections(qMut) == entries.Length + 1, $"RTree non-contig Count cap={capacity}");
        var mv = new SumVisitor();
        Check(rtree.Search(qMut, ref mv) == entries.Length + 1, $"RTree non-contig Visitor cap={capacity}");
    }

    private static void VerifyGeneric2D(int capacity)
    {
        var rng = new Random(5353 + capacity);
        var entries = new SpatialEntry2D<long, int>[1000];
        for (int i = 0; i < entries.Length; i++)
        {
            long x = rng.Next(0, 1000);
            long y = rng.Next(0, 1000);
            entries[i] = new SpatialEntry2D<long, int>(new Rectangle2D<long>(x, y, x + rng.Next(1, 15), y + rng.Next(1, 15)), i);
        }
        var tree = new RTree2D<long, int>(capacity);
        tree.BulkLoad(entries);

        Rectangle2D<long>[] queries =
        [
            new(-20, -20, -5, -5),
            new(0, 0, 1050, 1050),
            new(250, 250, 450, 450),
            new(600, 600, 610, 610)
        ];
        foreach (var q in queries)
        {
            int[] exp = entries.Where(e => e.Bounds.Intersects(in q)).Select(e => e.Item).ToArray();
            Check(tree.AnyIntersects(q) == (exp.Length > 0), $"RTree2D AnyIntersects cap={capacity}");
            Check(tree.CountIntersections(q) == exp.Length, $"RTree2D Count cap={capacity}");
            var vis = new SumVisitor();
            Check(tree.Search(q, ref vis) == exp.Length && vis.Sum == exp.Sum(x => (long)x), $"RTree2D Visitor cap={capacity}");
            if (exp.Length >= 3)
            {
                var early = new SumVisitor { Limit = 3 };
                Check(tree.Search(q, ref early) == 3 && early.Count == 3, $"RTree2D EarlyExit cap={capacity}");
            }
        }
    }

    private static void VerifyGeneric3D(int capacity)
    {
        var rng = new Random(6464 + capacity);
        var entries = new SpatialEntry3D<double, int>[1000];
        for (int i = 0; i < entries.Length; i++)
        {
            double x = rng.NextDouble() * 1000;
            double y = rng.NextDouble() * 1000;
            double z = rng.NextDouble() * 1000;
            entries[i] = new SpatialEntry3D<double, int>(
                new Box<double>(x, y, z, x + rng.NextDouble() * 25, y + rng.NextDouble() * 25, z + rng.NextDouble() * 25), i);
        }
        var tree = new RTree3D<double, int>(capacity);
        tree.BulkLoad(entries);

        Box<double>[] queries =
        [
            new(-20, -20, -20, -5, -5, -5),
            new(0, 0, 0, 1050, 1050, 1050),
            new(200, 200, 200, 500, 500, 500),
            new(700, 700, 700, 725, 725, 725)
        ];
        foreach (var q in queries)
        {
            int[] exp = entries.Where(e => e.Bounds.Intersects(in q)).Select(e => e.Item).ToArray();
            Check(tree.AnyIntersects(q) == (exp.Length > 0), $"RTree3D AnyIntersects cap={capacity}");
            Check(tree.CountIntersections(q) == exp.Length, $"RTree3D Count cap={capacity}");
            var vis = new SumVisitor();
            Check(tree.Search(q, ref vis) == exp.Length && vis.Sum == exp.Sum(x => (long)x), $"RTree3D Visitor cap={capacity}");
            if (exp.Length >= 3)
            {
                var early = new SumVisitor { Limit = 3 };
                Check(tree.Search(q, ref early) == 3 && early.Count == 3, $"RTree3D EarlyExit cap={capacity}");
            }
        }
    }

    private static void VerifySnapshotsAndConcurrent()
    {
        var rng = new Random(7575);
        var e2 = new SpatialEntry<int>[600];
        var eg2 = new SpatialEntry2D<int, int>[600];
        var eg3 = new SpatialEntry3D<int, int>[600];
        for (int i = 0; i < 600; i++)
        {
            int x = rng.Next(0, 500), y = rng.Next(0, 500), z = rng.Next(0, 500);
            e2[i] = new SpatialEntry<int>(new Rectangle(x, y, x + 10, y + 10), i);
            eg2[i] = new SpatialEntry2D<int, int>(new Rectangle2D<int>(x, y, x + 10, y + 10), i);
            eg3[i] = new SpatialEntry3D<int, int>(new Box<int>(x, y, z, x + 20, y + 20, z + 20), i);
        }

        var snap = new SnapshotRTree<int>(); snap.ReplaceAll(e2);
        var conc = new ConcurrentRTree<int>(); conc.BulkLoad(e2);
        var q2 = new Rectangle(100, 100, 300, 300);
        int exp2 = e2.Count(x => x.Bounds.Intersects(q2));
        Check(snap.AnyIntersects(q2) && snap.CountIntersections(q2) == exp2, "SnapshotRTree Count/Any");
        Check(conc.AnyIntersects(q2) && conc.CountIntersections(q2) == exp2, "ConcurrentRTree Count/Any");
        var v1 = new SumVisitor { Limit = 4 };
        Check(conc.Search(q2, ref v1) == 4 && v1.Count == 4, "ConcurrentRTree Visitor early exit");

        var snap2 = new SnapshotRTree2D<int, int>(); snap2.ReplaceAll(eg2);
        var conc2 = new ConcurrentRTree2D<int, int>(); conc2.BulkLoad(eg2);
        var qg2 = new Rectangle2D<int>(100, 100, 300, 300);
        int expg2 = eg2.Count(x => x.Bounds.Intersects(in qg2));
        Check(snap2.AnyIntersects(qg2) && snap2.CountIntersections(qg2) == expg2, "SnapshotRTree2D Count/Any");
        Check(conc2.AnyIntersects(qg2) && conc2.CountIntersections(qg2) == expg2, "ConcurrentRTree2D Count/Any");
        var v2 = new SumVisitor { Limit = 4 };
        Check(conc2.Search(qg2, ref v2) == 4 && v2.Count == 4, "ConcurrentRTree2D Visitor early exit");

        var snap3 = new SnapshotRTree3D<int, int>(); snap3.ReplaceAll(eg3);
        var conc3 = new ConcurrentRTree3D<int, int>(); conc3.BulkLoad(eg3);
        var qg3 = new Box<int>(100, 100, 100, 350, 350, 350);
        int expg3 = eg3.Count(x => x.Bounds.Intersects(in qg3));
        Check(snap3.AnyIntersects(qg3) && snap3.CountIntersections(qg3) == expg3, "SnapshotRTree3D Count/Any");
        Check(conc3.AnyIntersects(qg3) && conc3.CountIntersections(qg3) == expg3, "ConcurrentRTree3D Count/Any");
        var v3 = new SumVisitor { Limit = 4 };
        Check(conc3.Search(qg3, ref v3) == 4 && v3.Count == 4, "ConcurrentRTree3D Visitor early exit");
    }
}
