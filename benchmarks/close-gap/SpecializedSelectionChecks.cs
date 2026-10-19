using System.Runtime.Intrinsics.X86;
using Tedd.RTree;

internal static class SpecializedSelectionChecks
{
    private static void Main()
    {
        foreach (int n in new[] { 0, 1, 16, 17, 1000, 2047, 2048, 2049 })
        foreach (int capacity in new[] { 4, 5, 16, 31, 128 })
        {
            var entries = Enumerable.Range(0, n).Select(i => new SpatialEntry<int>(new Rectangle(i, i, i + 1, i + 1), i)).ToArray();
            var workspace = new BulkLoadWorkspace();
            var index = PackedRTree.Create(entries, capacity, workspace);
            bool compact = n < 2048 && capacity == 16 && Avx2.IsSupported;
            if ((index is CompactPackedRTree<int>) != compact || (index is PackedRTree<int>) == compact)
                throw new Exception("Factory selected the wrong concrete backend.");
            if (index.Count != n) throw new Exception("Count differs.");
            var results = new List<int> { -100 };
            int count = index.Search(new Rectangle(-1, -1, n + 1, n + 1), results);
            if (count != n || results[0] != -100 || !results.Skip(1).Order().SequenceEqual(Enumerable.Range(0, n)))
                throw new Exception("Factory materialized results differ.");
            // The shared read interface supports batch queries on either concrete class.
            var output = new[] { new List<int>(), new List<int>() };
            int[] counts = new int[2];
            long found = index.SearchBatch(new[] { new Rectangle(-1, -1, n + 1, n + 1), new Rectangle(-3, -3, -2, -2) }, output, counts);
            if (found != n || counts[0] != n || counts[1] != 0) throw new Exception("Factory batch differs.");
        }
        bool failed = false;
        try { PackedRTree.Create<int>(null!); } catch (ArgumentNullException e) { failed = e.ParamName == "items"; }
        if (!failed) throw new Exception("Null contract differs.");
        foreach (int bad in new[] { -1, 0, 3, 129 })
        {
            failed = false;
            try { PackedRTree.Create(Array.Empty<SpatialEntry<int>>(), bad); }
            catch (ArgumentOutOfRangeException e) { failed = e.ParamName == "maxEntries"; }
            if (!failed) throw new Exception("Capacity contract differs.");
        }
        Console.WriteLine("Specialized factory selection, shared read/batch API, result prefix and argument contracts pass.");
    }
}
