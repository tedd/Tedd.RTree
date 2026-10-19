using System.Text.Json;
using Microsoft.Diagnostics.Tracing.Etlx;

// Offline reader for owned EventPipe files. No native symbol downloads or probes.
string input = Path.GetFullPath(args[0]);
string output = Path.GetFullPath(args[1]);
string root = Path.GetFullPath(@"D:\Workspaces\AI\rtree-close-gap-20261019") + Path.DirectorySeparatorChar;
if (!input.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
    !output.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Task workspace required.");
int expectedPid = int.Parse(args[2]);
string etlx = TraceLog.CreateFromEventPipeDataFile(input, input + ".all.etlx", new TraceLogOptions { KeepAllEvents = true });
using var trace = new TraceLog(etlx);
var samples = new List<object>();
var methods = new List<object>();
var counts = new Dictionary<string, int>();
int matchingEvents = 0;
foreach (var e in trace.Events)
{
    if (e.ProcessID != expectedPid) continue;
    matchingEvents++;
    string key = e.ProviderName + "/" + e.EventName;
    counts[key] = counts.GetValueOrDefault(key) + 1;
    if (e.ProviderName == "Microsoft-DotNETCore-SampleProfiler")
    {
        var frames = new List<object>();
        for (var s = e.CallStack(); s is not null; s = s.Caller)
            frames.Add(new { name = s.CodeAddress.FullMethodName, address = $"0x{s.CodeAddress.Address:x}" });
        samples.Add(new { utc_ticks = e.TimeStamp.ToUniversalTime().Ticks, relative_ms = e.TimeStampRelativeMSec,
            pid = e.ProcessID, tid = e.ThreadID, event_name = e.EventName, frames });
    }
    if (e.EventName.Contains("Method/Load", StringComparison.Ordinal) || e.EventName.Contains("Method/DC", StringComparison.Ordinal))
    {
        var payload = e.PayloadNames.Select((n, i) => (n, v: e.PayloadValue(i)?.ToString())).ToDictionary(x => x.n, x => x.v);
        if (payload.Values.Any(v => v is not null && (v.Contains("Prepare") || v.Contains("Search") || v.Contains("Measure") || v.Contains("Run|"))))
            methods.Add(new { utc_ticks = e.TimeStamp.ToUniversalTime().Ticks, event_name = e.EventName, payload });
    }
}
if (matchingEvents == 0) throw new InvalidDataException("Expected PID absent from trace.");
File.WriteAllText(output, JsonSerializer.Serialize(new { expected_pid = expectedPid, events_lost = trace.EventsLost,
    matching_events = matchingEvents, event_counts = counts, samples, methods }));
Console.WriteLine(JsonSerializer.Serialize(new { expected_pid = expectedPid, events_lost = trace.EventsLost,
    matching_events = matchingEvents, samples = samples.Count, methods = methods.Count }));
