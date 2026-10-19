using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Tedd.RTree;

CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
foreach(string path in args)
{
    var lines=File.ReadAllLines(path);int n=int.Parse(lines[0]);
    var entries=lines.Skip(1).Take(n).Select((line,id)=>
    {
        var p=line.Split(' ').Select(double.Parse).ToArray();
        return new SpatialEntry<int>(new(p[0],p[1],p[2],p[3]),id);
    }).ToArray();
    var tree=new PackedRTree<int>(entries);
    object? Field(string name)=>typeof(PackedRTree<int>).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(tree);
    var singles=(float[]?)Field("_singleBounds");var doubles=(double[])Field("_bounds")!;
    Console.WriteLine(JsonSerializer.Serialize(new { fixture=Path.GetFileName(path),count=n,
        single=singles is not null,fallback=Field("_fallback") is not null,
        local_bound_bytes=(singles?.Length??0)*4L+doubles.Length*8L }));
}
