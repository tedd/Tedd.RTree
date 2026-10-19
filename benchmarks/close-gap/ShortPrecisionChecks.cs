using System.Reflection;
using System.Runtime.Intrinsics.X86;
using Tedd.RTree;

double[] seeds=[short.MinValue,-1000,-1,0,1,1000,short.MaxValue];
foreach(int n in new[]{1,7,8,9,15,16,17,31,32,255,256,257,1000,2047,2048})
{
    var entries=Enumerable.Range(0,n).Select(i=>new SpatialEntry<int>(new(seeds[i%seeds.Length],0,seeds[i%seeds.Length],0),i)).ToArray();
    var tree=new PackedRTree<int>(entries);
    bool narrow=typeof(PackedRTree<int>).GetField("_shortBounds",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(tree) is not null;
    if(narrow!=(Avx2.IsSupported&&n<2048))throw new Exception("Short path not exercised.");
    foreach(double x in seeds)
    {
        foreach(double q in new[]{x,Math.BitIncrement(x),Math.BitDecrement(x),x+.25,x-.25})Check(tree,entries,new(q,0,q,0));
        Check(tree,entries,new(-double.MaxValue,0,x,0));Check(tree,entries,new(x,0,double.MaxValue,0));
    }
    foreach(double x in new[]{-double.Epsilon,double.Epsilon,-32768.25,32767.25})Check(tree,entries,new(x,0,x,0));
}
foreach(double x in new[]{.1,.5,Math.PI,double.Epsilon,-32769,32768,int.MinValue,int.MaxValue,double.MaxValue})
{
    var entries=Enumerable.Range(0,257).Select(i=>new SpatialEntry<int>(new(i==256?x:i,0,i==256?x:i,0),i)).ToArray();
    var tree=new PackedRTree<int>(entries);
    if(typeof(PackedRTree<int>).GetField("_shortBounds",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(tree) is not null)
        throw new Exception("Inexact/out-of-domain coordinate narrowed.");
    Check(tree,entries,new(x,0,x,0));
}
var objects=Enumerable.Range(0,257).Select(i=>new Payload(i)).ToArray();
var refs=objects.Select((p,i)=>new SpatialEntry<Payload>(new(i%17,i/17,i%17+1,i/17+1),p)).ToArray();
var referenceTree=new PackedRTree<Payload>(refs);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
Parallel.For(0,8,w=>
{
    for(int i=0;i<64;i++)
    {
        double x=(i+w)%17+.5;Rectangle query=new(Math.BitDecrement(x),0,Math.BitIncrement(x),16);
        var sentinel=new Payload(-1);List<Payload> actual=new(300){sentinel};
        var expected=refs.Where(e=>e.Bounds.Intersects(query)).Select(e=>e.Item).OrderBy(p=>p.Id);
        int found=referenceTree.Search(query,actual);
        if(found!=actual.Count-1||!ReferenceEquals(actual[0],sentinel)||!actual.Skip(1).OrderBy(p=>p.Id).SequenceEqual(expected))
            throw new Exception("Concurrent short reference/prefix traversal differs.");
    }
});
Console.WriteLine("Exact short domain, fractional/neighbor queries, extremes, tails, double fallback, prefixes, reference payload, GC and concurrent traversal pass.");
static void Check(PackedRTree<int> tree,SpatialEntry<int>[] entries,Rectangle query)
{
    List<int> actual=new(entries.Length+1){-1};int found=tree.Search(query,actual);
    var expected=entries.Where(e=>e.Bounds.Intersects(query)).Select(e=>e.Item).Order();
    if(found!=actual.Count-1||actual[0]!=-1||!actual.Skip(1).Order().SequenceEqual(expected))throw new Exception("Short geometry mismatch.");
}
sealed record Payload(int Id);
