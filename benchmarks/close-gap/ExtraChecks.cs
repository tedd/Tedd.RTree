using Tedd.RTree;

internal static class ExtraChecks
{
    internal static void Run()
    {
        foreach (int n in new[] { 0, 1, 7, 8, 15, 16, 17, 255, 256, 257, 1023, 1024, 1025, 2047, 2048, 2049, 4097 })
        foreach (int capacity in new[] { 4, 5, 16, 31, 128 })
        {
            Random random = new(931091 + n + capacity);
            var entries = Enumerable.Range(0, n).Select(i =>
            {
                double x = random.Next(1000), y = random.Next(1000);
                if (i % 13 == 0) return new SpatialEntry<int>(new(0, -0.0, 0, 0), i);
                return new SpatialEntry<int>(new(x, y, x + random.Next(20), y + random.Next(20)), i);
            }).ToArray();
            var tree = new PackedRTree<int>(entries, capacity);
            for (int q = 0; q < 33; q++)
            {
                double x = random.Next(-10, 1010), y = random.Next(-10, 1010);
                double width = (q % 4) switch { 0 => 0, 1 => 20, 2 => 200, _ => 2000 };
                Rectangle query = q == 0 ? new(-0.0, 0, 0, 0) : new(x, y, x + width, y + width);
                var actual = tree.Search(query).Order();
                var expected = entries.Where(e => e.Bounds.Intersects(query)).Select(e => e.Item).Order();
                if (!actual.SequenceEqual(expected)) throw new Exception($"Held-out mismatch: {n}/{capacity}/{q}");
            }
        }
        Console.WriteLine("Close-gap held-out sizes, scalar tails, duplicate geometry and threshold checks pass.");
    }
}
