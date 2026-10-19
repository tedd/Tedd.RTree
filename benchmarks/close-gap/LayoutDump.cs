using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Tedd.RTree;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var lines = File.ReadAllLines(args[0]);
int n = int.Parse(lines[0]);
var entries = lines.Skip(1).Take(n).Select((line, id) =>
{
    var d = line.Split(' ').Select(double.Parse).ToArray();
    return new SpatialEntry<int>(new(d[0], d[1], d[2], d[3]), id);
}).ToArray();
var tree = new PackedRTree<int>(entries);
object Read(string name) => typeof(PackedRTree<int>).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tree)!;
var boxes = (Rectangle[])Read("_boxes");
var output = new
{
    boxes = boxes.Select(b => new[] { b.MinX, b.MinY, b.MaxX, b.MaxY }),
    values = (int[])Read("_values"),
    starts = (int[])Read("_starts"),
    spans = (int[])Read("_spans"),
    capacity = (int)Read("_capacity"),
    count = tree.Count
};
File.WriteAllText(args[1], JsonSerializer.Serialize(output));
Console.WriteLine($"Dumped owned index layout; entries={tree.Count}");
