using System.Reflection;
using Tedd.RTree;

foreach(int n in new[]{15,17,129,1000,2047})
foreach(int bad in new[]{0,1,n/2,n-1})
{
    var entries=Enumerable.Range(0,n).Select(i=>new SpatialEntry<int>(
        new(i==bad?i+.1:i,0,i+1,1),i)).ToArray();
    var tree=new PackedRTree<int>(entries);
    if(typeof(PackedRTree<int>).GetField("_singleBounds",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(tree) is not null)
        throw new Exception("Mixed precision retained single storage.");
    for(int q=0;q<37;q++)
    {
        double x=q==0?bad+.1:(q*19)%n+.5;
        Rectangle query=new(Math.BitDecrement(x),0,Math.BitIncrement(x),1);
        var expected=entries.Where(e=>e.Bounds.Intersects(query)).Select(e=>e.Item).Order();
        List<int> actual=new(n+1){-1};int found=tree.Search(query,actual);
        if(found!=actual.Count-1 || actual[0]!=-1 || !actual.Skip(1).Order().SequenceEqual(expected))
            throw new Exception($"Mixed-precision prefix/geometry mismatch: {n}/{bad}/{q}");
    }
}
Console.WriteLine("Early/late mixed-precision fallback, migrated prefix, parent and numeric-boundary checks pass.");
