using System.Text.Json;
using Tedd.RTree;

internal static class ScratchAllocationChecks
{
    private static object? Last;

    private static void Main()
    {
        var rows = new List<object>();
        foreach (int n in new[] { 0,1,16,17,1000,2047,2048 })
        foreach (bool reuse in new[] { false,true })
        {
            var entries = Enumerable.Range(0,n).Select(i => new SpatialEntry<int>(new Rectangle(i,i,i+1,i+1),i)).ToArray();
            var workspace = reuse ? new BulkLoadWorkspace(n) : null;
            for (int i=0;i<128;i++) Last = new CompactPackedRTree<int>(entries,16,workspace);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i=0;i<128;i++) Last = new CompactPackedRTree<int>(entries,16,workspace);
            long bytes = GC.GetAllocatedBytesForCurrentThread()-before;
            var index = (CompactPackedRTree<int>)Last!;
            if (index.Count != n || !index.Search(new Rectangle(-1,-1,n+1,n+1)).Order().SequenceEqual(Enumerable.Range(0,n)))
                throw new Exception("Allocation probe result differs.");
            rows.Add(new { count=n,workspace=reuse,bytes_per_build=bytes/128.0 });
        }
        Console.WriteLine(JsonSerializer.Serialize(rows));
        GC.KeepAlive(Last);
    }
}
