using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Tedd.RTree;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var lines = File.ReadAllLines(args[0]);
int count = int.Parse(lines[0]);
var entries = lines.Skip(1).Take(count).Select((line, id) =>
{
    var v = line.Split(' ').Select(double.Parse).ToArray();
    return new SpatialEntry<int>(new(v[0], v[1], v[2], v[3]), id);
}).ToArray();
var fallback = typeof(PackedRTree<int>).Assembly.GetType("Tedd.RTree.FallbackPackedRTree`1", true)!.MakeGenericType(typeof(int));
var constructor = fallback.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single();
Func<object> direct = Expression.Lambda<Func<object>>(Expression.Convert(Expression.New(constructor,
    Expression.Constant(entries, typeof(IReadOnlyList<SpatialEntry<int>>)), Expression.Constant(16),
    Expression.Constant(null, typeof(BulkLoadWorkspace))), typeof(object))).Compile();
Func<object> facade = () => new PackedRTree<int>(entries);
var query = new Rectangle(-1e100, -1e100, 1e100, 1e100);
foreach (var factory in new[] { direct, facade })
{
    var index = (IReadOnlySpatialIndex<Rectangle,int>)factory();
    if (index.Count != count || !index.Search(query).Order().SequenceEqual(Enumerable.Range(0,count)))
        throw new Exception("Construction oracle failed.");
}
bool reset = args[1] == "reset";
int repetitions = 1;
object? sink = null;
double Run(Func<object> factory)
{
    var sw = Stopwatch.StartNew();
    for (int i=0;i<repetitions;i++) sink = factory();
    return sw.Elapsed.TotalMilliseconds;
}
foreach (var factory in new[] { direct, facade })
    while (Run(factory) < 100) repetitions = checked(repetitions * 2);
var random = new Random(191086 + int.Parse(args[2]));
for (int block=0;block<12;block++)
{
    bool reverse = random.Next(2) != 0;
    foreach (var mode in reverse ? new[] { "facade", "direct" } : new[] { "direct", "facade" })
    {
        if (reset) { sink = null; GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        double ms = Run(mode == "direct" ? direct : facade);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine(JsonSerializer.Serialize(new { block, mode, reset, repetitions,
            us = ms*1000/repetitions, allocated = (double)bytes/repetitions,
            gen0 = GC.CollectionCount(0)-g0, gen1 = GC.CollectionCount(1)-g1, gen2 = GC.CollectionCount(2)-g2 }));
    }
}
GC.KeepAlive(sink);
Console.Error.WriteLine("validated=construction-pair");
