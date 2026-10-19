internal readonly record struct PipelineObservation(string Phase, string Operation, double Microseconds,
    int Repetitions, long Allocated, long StartUtcTicks, long EndUtcTicks, double TargetMicroseconds);

internal static class PipelineNativeThread
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId")]
    internal static extern uint Current();
}
