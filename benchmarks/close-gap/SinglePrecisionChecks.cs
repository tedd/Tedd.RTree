using System.Reflection;
using System.Runtime.Intrinsics.X86;
using Tedd.RTree;

var seeds = new float[] { 0, -0.0f, float.Epsilon, -float.Epsilon,
    BitConverter.Int32BitsToSingle(0x00800000), -BitConverter.Int32BitsToSingle(0x00800000),
    MathF.BitDecrement(1), 1, MathF.BitIncrement(1), -1,
    16777216, 16777218, -16777216, float.MaxValue, -float.MaxValue };
foreach (int n in new[] { 1, 7, 8, 9, 15, 16, 17, 23, 255, 256, 257, 1000, 2047, 2048 })
{
    var entries = Enumerable.Range(0,n).Select(i => new SpatialEntry<int>(new(seeds[i%seeds.Length],0,seeds[i%seeds.Length],0),i)).ToArray();
    var tree = new PackedRTree<int>(entries);
    bool single = typeof(PackedRTree<int>).GetField("_singleBounds", BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(tree) is not null;
    if (single != (Avx.IsSupported && n < 2048)) throw new Exception($"Single path not exercised: {n}");
    foreach (float f in seeds)
    {
        double x = f;
        foreach (double q in new[] { x, Math.BitDecrement(x), Math.BitIncrement(x) })
            Check(tree,entries,new(q,0,q,0));
        Check(tree,entries,new(Math.BitDecrement(x),0,Math.BitIncrement(x),0));
        Check(tree,entries,new(-double.MaxValue,0,x,0));
        Check(tree,entries,new(x,0,double.MaxValue,0));
    }
    Check(tree,entries,new(1e200,0,1e200,0));
    Check(tree,entries,new(-1e200,0,-1e200,0));
}
foreach (double x in new[] { .1, Math.PI, double.Epsilon, double.MaxValue })
{
    var entries = Enumerable.Range(0,257).Select(i => new SpatialEntry<int>(new(i==256?x:i,0,i==256?x:i,0),i)).ToArray();
    var tree=new PackedRTree<int>(entries);
    if (typeof(PackedRTree<int>).GetField("_singleBounds",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(tree) is not null)
        throw new Exception("Inexact coordinates selected compact storage.");
    Check(tree,entries,new(x,0,x,0));
}
var payloads=Enumerable.Range(0,257).Select(i=>new Payload(i)).ToArray();
var refs=payloads.Select((p,i)=>new SpatialEntry<Payload>(new(i%17,i/17,i%17+.5,i/17+.5),p)).ToArray();
var referenceTree=new PackedRTree<Payload>(refs);
GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
foreach (double x in new[] { 0, .5, Math.BitIncrement(.5), Math.BitDecrement(.5), 8.5, 16.5 })
{
    Rectangle query=new(x,0,x,16);
    var sentinel=new Payload(-1);List<Payload> result=new(300){sentinel};
    var expected=refs.Where(e=>e.Bounds.Intersects(query)).Select(e=>e.Item).OrderBy(p=>p.Id).ToArray();
    int found=referenceTree.Search(query,result);
    if(found!=expected.Length || !ReferenceEquals(result[0],sentinel) ||
       !result.Skip(1).OrderBy(p=>p.Id).SequenceEqual(expected))throw new Exception("Reference payload/prefix mismatch.");
}
Parallel.For(0,8,worker=>
{
    for(int i=0;i<64;i++)
    {
        double x=(i+worker)%17+.5;
        if((i&1)==0)x=Math.BitIncrement(x);
        Rectangle query=new(x,0,x,16);
        var sentinel=new Payload(-1);List<Payload> result=new(300){sentinel};
        var expected=refs.Where(e=>e.Bounds.Intersects(query)).Select(e=>e.Item).OrderBy(p=>p.Id);
        int found=referenceTree.Search(query,result);
        if(found!=result.Count-1 || !ReferenceEquals(result[0],sentinel) || !result.Skip(1).OrderBy(p=>p.Id).SequenceEqual(expected))
            throw new Exception("Concurrent compact traversal differs.");
    }
});
Console.WriteLine("Exact-single dispatch, neighboring doubles/floats, signed zero, subnormal/overflow thresholds, tails, reference payload and GC checks pass.");

static void Check(PackedRTree<int> tree,SpatialEntry<int>[] entries,Rectangle query)
{
    List<int> actual=new(entries.Length+3){-3,-2,-1};
    var expected=entries.Where(e=>e.Bounds.Intersects(query)).Select(e=>e.Item).Order().ToArray();
    int found=tree.Search(query,actual);
    if(found!=expected.Length || !actual.Take(3).SequenceEqual(new[]{-3,-2,-1}) || !actual.Skip(3).Order().SequenceEqual(expected))
        throw new Exception($"Precision mismatch: {entries.Length}/{query}");
}
sealed record Payload(int Id);
