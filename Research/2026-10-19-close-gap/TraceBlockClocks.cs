using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

// Diagnostic observer, outside each timed loop. CPU counters include observer
// boundary work and have OS accounting granularity; they are not hardware cycles.
internal static class BlockClocks
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(nint thread, out long created, out long exited,
        out long kernel, out long user);

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    private static readonly Process Process = Process.GetCurrentProcess();
    private static readonly List<object> Records = [];

    internal readonly record struct Stamp(long ProcessTicks, long ThreadTicks, int Gen0, int Gen1, int Gen2, long WallTicks, long UtcTicks);
    internal readonly record struct Observation(int Repetitions, double WallMs, double ThreadMs,
        double ProcessMs, int Gen0, int Gen1, int Gen2, long StartUtcTicks, long EndUtcTicks);

    private static long ThreadTicks()
    {
        if (!GetThreadTimes(-2, out _, out _, out long kernel, out long user))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return checked(kernel + user);
    }

    internal static Stamp Start()
    {
        long process = Process.TotalProcessorTime.Ticks;
        long thread = ThreadTicks();
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        return new(process, thread, g0, g1, g2, Stopwatch.GetTimestamp(), DateTime.UtcNow.Ticks);
    }

    internal static Observation Stop(Stamp start, int repetitions)
    {
        long utc = DateTime.UtcNow.Ticks;
        long wall = Stopwatch.GetTimestamp();
        long thread = ThreadTicks();
        long process = Process.TotalProcessorTime.Ticks;
        return new(repetitions, (wall - start.WallTicks) * 1000.0 / Stopwatch.Frequency,
            (thread - start.ThreadTicks) / 10000.0, (process - start.ProcessTicks) / 10000.0,
            GC.CollectionCount(0) - start.Gen0, GC.CollectionCount(1) - start.Gen1,
            GC.CollectionCount(2) - start.Gen2, start.UtcTicks, utc);
    }

    internal static void Buffer(string operation, List<Observation> observations) =>
        Records.Add(new { operation, observations });

    internal static void Dump(Type indexes)
    {
        string[] controls = ["DOTNET_TieredCompilation", "DOTNET_TieredPGO", "DOTNET_EnableHWIntrinsic",
            "COMPlus_TieredCompilation", "COMPlus_TieredPGO", "COMPlus_EnableHWIntrinsic",
            "DOTNET_TC_QuickJit", "DOTNET_TC_QuickJitForLoops", "COMPlus_TC_QuickJit", "COMPlus_TC_QuickJitForLoops",
            "DOTNET_JitMinOpts", "COMPlus_JitMinOpts", "DOTNET_JitStress", "COMPlus_JitStress",
            "CORECLR_ENABLE_PROFILING", "COR_ENABLE_PROFILING"];
        var identity = new
        {
            pid = Process.Id, main_os_tid = GetCurrentThreadId(), process_start_utc = Process.StartTime.ToUniversalTime(),
            affinity = (long)Process.ProcessorAffinity,
            framework = RuntimeInformation.FrameworkDescription,
            server_gc = System.Runtime.GCSettings.IsServerGC,
            latency_mode = System.Runtime.GCSettings.LatencyMode.ToString(),
            avx2 = System.Runtime.Intrinsics.X86.Avx2.IsSupported,
            controls = controls.ToDictionary(x => x, Environment.GetEnvironmentVariable),
            consumers = indexes.GetNestedTypes(BindingFlags.NonPublic)
                .SelectMany(t => t.GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                .Where(m => m.Name == "<Prepare>b__2")
                .Select(m => new { type = m.DeclaringType!.FullName, method = m.Name,
                    implementation = m.MethodImplementationFlags.ToString(), flags = (int)m.MethodImplementationFlags }).ToArray()
        };
        Console.Error.WriteLine("clock-identity:" + JsonSerializer.Serialize(identity));
        Console.Error.WriteLine("clock-blocks:" + JsonSerializer.Serialize(Records));
    }
}
