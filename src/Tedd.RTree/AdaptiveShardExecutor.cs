using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

/// <summary>
/// Dynamically adaptive, L3-cache-topology-aware shard worker pool for zero-allocation parallel execution.
/// Discovers L3 cache domains via <see cref="L3Topology"/>, confines shard worker threads to the last L3
/// domain when it has enough logical threads (BitOperations.PopCount(mask) >= shardCount) to avoid Core 0
/// DPCs and cross-CCD Infinity Fabric coherence bouncing, and dynamically adapts across three load regimes:
///   - Tier 0 (Quiet): last-L3 confinement (or multi-L3 physical spread for large read-only/bandwidth work).
///   - Tier 1 (Moderate host contention): widens thread affinity off the contended L3 domain and halves workers.
///   - Tier 2 (Severe host saturation/preemption): collapses barrier-heavy waves to inline (1 worker) with
///     periodic hysteresis probes so barrier preemption convoys never regress throughput under 100% load.
/// </summary>
internal static class AdaptiveShardExecutor
{
    internal interface IWaveJob
    {
        void Execute(int workerId, int workerCount);
    }

    // 128-byte padded per-worker mailbox prevents false sharing across cache lines & spatial prefetch pairs.
    [StructLayout(LayoutKind.Explicit, Size = 128)]
    private struct WorkerSlot
    {
        [FieldOffset(0)] public int Generation;
        [FieldOffset(4)] public int ActiveWorkers;
        [FieldOffset(8)] public int Parked;
        [FieldOffset(12)] public int TargetGroup;
        [FieldOffset(16)] public ulong TargetMask;
        [FieldOffset(24)] public long DispatchTimestamp;
        [FieldOffset(32)] public long StartLatencyTicks;
        [FieldOffset(40)] public long EndTimestamp;
        [FieldOffset(64)] public IWaveJob? Job;
        [FieldOffset(72)] public ManualResetEventSlim? WakeEvent;
    }

    private sealed class WorkerPool
    {
        private readonly Thread?[] _threads;
        private readonly WorkerSlot[] _slots;
        private readonly ManualResetEventSlim _doneEvent = new(false, spinCount: 20);
        private readonly object _dispatchLock = new();
        private readonly int _maxWorkers;
        private readonly int _totalPhysicalCores;
        private readonly int _lastL3LogicalCount;
        private readonly int _lastL3PhysicalCount;
        private int _activeDispatches;
        private int _callerWaiting;
        private int _generation;
        private int _remaining;
        private uint _startedMask;
        private Exception? _firstError;

        // 3-tier dynamic load adaptation & hysteresis state.
        // 0..1: quiet (L3-confined), 2..3: moderate contention (widened & halved), 4: severe saturation (inline backoff for barriers).
        private int _contentionLevel;
        private int _quietStreak;
        private int _probeCounter;
        private bool _widenedForContention;
        private long _widenedUntilTicks;

        internal int MaxWorkers => _maxWorkers;
        internal int LastL3LogicalCount => _lastL3LogicalCount;
        internal int LastL3PhysicalCount => _lastL3PhysicalCount;

        internal WorkerPool()
        {
            L3Topology topo = L3Topology.Current;
            _lastL3LogicalCount = topo.LastDomain.LogicalCount;
            _lastL3PhysicalCount = topo.LastDomain.PhysicalCount;
            _totalPhysicalCores = topo.TotalPhysicalCores;
            _maxWorkers = Math.Clamp(topo.TotalLogicalProcessors, 1, 32);
            _threads = new Thread?[_maxWorkers];
            _slots = new WorkerSlot[_maxWorkers];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void EnsureWorkersStarted(int startIndex, int count)
        {
            for (int w = startIndex; w < count; w++)
            {
                if (_threads[w] is not null) continue;
                _slots[w].WakeEvent = new ManualResetEventSlim(false, spinCount: 10);
                var t = new Thread(StartWorker)
                {
                    IsBackground = true,
                    Name = $"Tedd.RTree.Shard-{w}"
                };
                _threads[w] = t;
                _startedMask |= 1u << w;
                t.Start(w);
            }
        }

        private void StartWorker(object? state) => WorkerLoop((int)state!);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int ChooseWorkerCount(int workUnits, int minUnitsPerWorker, bool allowMultiL3, bool physicalCoresOnly = true, bool isBarrierHeavy = false)
        {
            if (_maxWorkers <= 1 || workUnits < minUnitsPerWorker * 2)
                return 1;

            if (Volatile.Read(ref _activeDispatches) > 0)
                return 1;

            int level = Volatile.Read(ref _contentionLevel);
            if (isBarrierHeavy && level >= 4)
            {
                // Under severe host saturation, run barrier-heavy builds inline to avoid preemption convoys,
                // probing with 2 widened workers every 4th call so we ramp back up automatically when load clears.
                if ((Interlocked.Increment(ref _probeCounter) & 3) != 0)
                    return 1;
                return 2;
            }

            int desired = workUnits / minUnitsPerWorker;
            int cap = allowMultiL3
                ? (physicalCoresOnly ? _totalPhysicalCores : _maxWorkers)
                : Math.Max(1, physicalCoresOnly ? _lastL3PhysicalCount : _lastL3LogicalCount);

            if (level >= 4)
                cap = Math.Max(2, cap / 4);
            else if (level >= 2 && cap > 2)
                cap = Math.Max(2, cap / 2);

            if (desired > cap) desired = cap;
            return desired < 2 ? 1 : desired;
        }

        internal void RunWave(int workerCount, IWaveJob job, bool confineAllToLastL3)
        {
            if (workerCount <= 1 || _maxWorkers <= 1)
            {
                job.Execute(0, 1);
                return;
            }

            if (!Monitor.TryEnter(_dispatchLock))
            {
                job.Execute(0, 1);
                return;
            }

            Interlocked.Increment(ref _activeDispatches);
            try
            {
                int count = Math.Min(workerCount, _maxWorkers);
                L3Topology topo = L3Topology.Current;
                bool widened = Volatile.Read(ref _widenedForContention);
                ushort lastGroup = 0;
                ulong lastMask = 0;
                bool useLastL3 = !widened &&
                                 (confineAllToLastL3 || count <= _lastL3PhysicalCount) &&
                                 topo.TryGetLastL3Confinement(count, out lastGroup, out lastMask);

                // When strict last-L3 confinement is requested on a multi-CCD machine and capacity fits,
                // run ALL 0..count-1 shards on dedicated last-L3-confined shard threads (avoiding Core 0).
                bool offloadShard0 = confineAllToLastL3 && useLastL3 && topo.HasMultipleL3Domains;
                int bgStart = offloadShard0 ? 0 : 1;
                int bgWorkers = count - bgStart;

                uint neededMask = (count == 32 ? uint.MaxValue : ((1u << count) - 1u)) & (bgStart == 0 ? uint.MaxValue : ~1u);
                if ((_startedMask & neededMask) != neededMask)
                    EnsureWorkersStarted(bgStart, count);

                int nextGen = _generation + 1;
                _generation = nextGen;
                _firstError = null;
                _doneEvent.Reset();
                Volatile.Write(ref _callerWaiting, 0);
                Volatile.Write(ref _remaining, bgWorkers);
                long stallsBefore = Volatile.Read(ref s_barrierStallCount);
                long dispatchTs = Stopwatch.GetTimestamp();

                for (int w = bgStart; w < count; w++)
                {
                    ref WorkerSlot slot = ref _slots[w];
                    if (widened)
                    {
                        slot.TargetGroup = 0;
                        slot.TargetMask = 0;
                    }
                    else if (useLastL3)
                    {
                        slot.TargetGroup = lastGroup;
                        slot.TargetMask = lastMask;
                    }
                    else if (topo.TryGetWorkerDomain(w, count, preferLastL3Only: confineAllToLastL3, out ushort grp, out ulong m))
                    {
                        slot.TargetGroup = grp;
                        slot.TargetMask = m;
                    }

                    slot.Job = job;
                    slot.ActiveWorkers = count;
                    slot.DispatchTimestamp = dispatchTs;
                    Volatile.Write(ref slot.Generation, nextGen);
                }

                // Dekker barrier: ensure all Generation stores are visible before checking per-worker Parked flags.
                Thread.MemoryBarrier();
                for (int w = bgStart; w < count; w++)
                {
                    if (Volatile.Read(ref _slots[w].Parked) != 0)
                        _slots[w].WakeEvent!.Set();
                }

                long minEnd = long.MaxValue;
                long maxEnd = 0;
                if (!offloadShard0)
                {
                    try
                    {
                        job.Execute(0, count);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref _firstError, ex, null);
                    }
                    long end0 = Stopwatch.GetTimestamp();
                    minEnd = end0;
                    maxEnd = end0;
                }

                if (Volatile.Read(ref _remaining) != 0)
                {
                    var spin = new SpinWait();
                    while (Volatile.Read(ref _remaining) != 0)
                    {
                        if (!spin.NextSpinWillYield)
                        {
                            spin.SpinOnce();
                        }
                        else
                        {
                            Volatile.Write(ref _callerWaiting, 1);
                            Thread.MemoryBarrier();
                            if (Volatile.Read(ref _remaining) == 0)
                            {
                                Volatile.Write(ref _callerWaiting, 0);
                                break;
                            }
                            _doneEvent.Wait();
                            Volatile.Write(ref _callerWaiting, 0);
                            break;
                        }
                    }
                }

                long maxLatencyTicks = 0;
                for (int w = bgStart; w < count; w++)
                {
                    _slots[w].Job = null;
                    long lat = _slots[w].StartLatencyTicks;
                    if (lat > maxLatencyTicks) maxLatencyTicks = lat;
                    long endTs = _slots[w].EndTimestamp;
                    if (endTs < minEnd) minEnd = endTs;
                    if (endTs > maxEnd) maxEnd = endTs;
                }

                long endSkewTicks = maxEnd > minEnd ? maxEnd - minEnd : 0;
                long barrierStalls = Volatile.Read(ref s_barrierStallCount) - stallsBefore;
                UpdateContentionHysteresis(maxLatencyTicks, endSkewTicks, barrierStalls);

                if (_firstError is not null)
                    throw new AggregateException(_firstError);
            }
            finally
            {
                Interlocked.Decrement(ref _activeDispatches);
                Monitor.Exit(_dispatchLock);
            }
        }

        private void UpdateContentionHysteresis(long maxStartLatencyTicks, long endSkewTicks, long barrierStalls)
        {
            // Ignore first 2 waves of pool lifetime so cold Tier-0 JIT compilation never poisons steady-state parallelism.
            if (_generation <= 2) return;

            // Detect genuine OS preemption (>8-20 ms, above normal GC/JIT jitter) at dispatch, completion skew,
            // or barrier waits. Step 0->2 widens off the contended L3 domain first; only if widened waves ALSO
            // stall (>20 ms) escalate 2->4 to inline backoff.
            long severeThreshold = Stopwatch.Frequency / 50;    // 20.0 ms
            long moderateThreshold = Stopwatch.Frequency / 125; // 8.0 ms
            long quietThreshold = Stopwatch.Frequency / 500;    // 2.0 ms

            long now = Stopwatch.GetTimestamp();
            long worstSkew = maxStartLatencyTicks > endSkewTicks ? maxStartLatencyTicks : endSkewTicks;
            int level = _contentionLevel;
            if (worstSkew > severeThreshold || barrierStalls >= 2)
            {
                // Always try widened multi-worker (level 2) before collapsing to inline (level 4).
                level = level < 2 ? 2 : Math.Min(4, level + 2);
                _widenedForContention = true;
                _widenedUntilTicks = now + (Stopwatch.Frequency / 4); // 250 ms hold prevents affinity thrashing
                _quietStreak = 0;
            }
            else if (worstSkew > moderateThreshold || barrierStalls > 0)
            {
                if (level < 4) level++;
                if (level >= 2)
                {
                    _widenedForContention = true;
                    _widenedUntilTicks = now + (Stopwatch.Frequency / 4);
                }
                _quietStreak = 0;
            }
            else if (worstSkew < quietThreshold && barrierStalls == 0 && level > 0)
            {
                if (now >= _widenedUntilTicks && ++_quietStreak >= 2)
                {
                    level--;
                    _quietStreak = 0;
                    if (level == 0) _widenedForContention = false;
                }
            }
            else if (level == 0)
            {
                _quietStreak = 0;
            }
            Volatile.Write(ref _contentionLevel, level);
        }

        private void WorkerLoop(int workerId)
        {
            int seenGen = 0;
            ushort appliedGroup = ushort.MaxValue;
            ulong appliedMask = ulong.MaxValue;
            L3Topology topo = L3Topology.Current;
            ManualResetEventSlim wakeEvent = _slots[workerId].WakeEvent!;

            while (true)
            {
                int curGen = Volatile.Read(ref _slots[workerId].Generation);
                if (curGen == seenGen)
                {
                    int spins = 0;
                    while ((curGen = Volatile.Read(ref _slots[workerId].Generation)) == seenGen)
                    {
                        if (spins < 64)
                        {
                            Thread.SpinWait(8);
                            spins++;
                        }
                        else if (spins < 72)
                        {
                            Thread.Yield();
                            spins++;
                        }
                        else
                        {
                            wakeEvent.Reset();
                            Volatile.Write(ref _slots[workerId].Parked, 1);
                            Thread.MemoryBarrier();
                            curGen = Volatile.Read(ref _slots[workerId].Generation);
                            if (curGen != seenGen)
                            {
                                Volatile.Write(ref _slots[workerId].Parked, 0);
                                break;
                            }
                            wakeEvent.Wait();
                            Volatile.Write(ref _slots[workerId].Parked, 0);
                            spins = 0;
                        }
                    }
                }

                seenGen = curGen;
                ref WorkerSlot slot = ref _slots[workerId];
                slot.StartLatencyTicks = Stopwatch.GetTimestamp() - slot.DispatchTimestamp;

                ushort targetGroup = (ushort)slot.TargetGroup;
                ulong targetMask = slot.TargetMask;
                if (targetMask != appliedMask || targetGroup != appliedGroup)
                {
                    if (targetMask != 0)
                        L3Topology.TryApplyCurrentThreadAffinity(targetGroup, targetMask);
                    else if (appliedMask != 0 && appliedMask != ulong.MaxValue)
                        topo.TryResetCurrentThreadAffinity();
                    appliedGroup = targetGroup;
                    appliedMask = targetMask;
                }

                IWaveJob? job = slot.Job;
                int activeWorkers = slot.ActiveWorkers;
                if (job is not null)
                {
                    try
                    {
                        job.Execute(workerId, activeWorkers);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref _firstError, ex, null);
                    }
                }

                slot.EndTimestamp = Stopwatch.GetTimestamp();
                if (Interlocked.Decrement(ref _remaining) == 0)
                {
                    if (Volatile.Read(ref _callerWaiting) != 0)
                        _doneEvent.Set();
                }
            }
        }
    }

    private static WorkerPool? s_pool;
    private static long s_barrierStallCount;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordBarrierStall() => Interlocked.Increment(ref s_barrierStallCount);

    private static WorkerPool Pool
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Volatile.Read(ref s_pool) ?? InitializePool();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WorkerPool InitializePool()
    {
        var created = new WorkerPool();
        return Interlocked.CompareExchange(ref s_pool, created, null) ?? created;
    }

    internal static int MaxWorkers => L3Topology.Current.TotalLogicalProcessors;
    internal static int LastL3LogicalCount => L3Topology.Current.LastDomain.LogicalCount;
    internal static int LastL3PhysicalCount => L3Topology.Current.LastDomain.PhysicalCount;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ChooseWorkerCount(int workUnits, int minUnitsPerWorker, bool allowMultiL3 = true, bool physicalCoresOnly = true, bool isBarrierHeavy = false)
    {
        if (workUnits < minUnitsPerWorker * 2 || L3Topology.Current.TotalLogicalProcessors <= 1)
            return 1;
        return Pool.ChooseWorkerCount(workUnits, minUnitsPerWorker, allowMultiL3, physicalCoresOnly, isBarrierHeavy);
    }

    internal static void Run(int workerCount, IWaveJob job, bool confineAllToLastL3 = false)
    {
        if (workerCount <= 1)
        {
            job.Execute(0, 1);
            return;
        }
        Pool.RunWave(workerCount, job, confineAllToLastL3);
    }

    /// <summary>
    /// Preemption-safe sense-reversing barrier: spins briefly for sub-microsecond quiet sync,
    /// then yields and parks cleanly on a monitor when a participant is preempted by external load.
    /// </summary>
    internal sealed class WaveBarrier
    {
        private readonly object _waitLock = new();
        private int _remaining;
        private int _sense;
        private int _waiters;

        internal void Init(int participants)
        {
            _remaining = participants;
            _sense = 0;
            _waiters = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SignalAndWait(int participants, ref int localSense)
        {
            int nextSense = localSense ^ 1;
            localSense = nextSense;
            if (Interlocked.Decrement(ref _remaining) == 0)
            {
                Volatile.Write(ref _remaining, participants);
                Volatile.Write(ref _sense, nextSense);
                Thread.MemoryBarrier();
                if (Volatile.Read(ref _waiters) > 0)
                {
                    lock (_waitLock)
                    {
                        Monitor.PulseAll(_waitLock);
                    }
                }
            }
            else
            {
                WaitSlow(nextSense);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void WaitSlow(int nextSense)
        {
            int spins = 0;
            while (Volatile.Read(ref _sense) != nextSense)
            {
                if (spins < 160)
                {
                    Thread.SpinWait(8);
                    spins++;
                }
                else if (spins < 176)
                {
                    Thread.Yield();
                    spins++;
                }
                else
                {
                    long waitStart = Stopwatch.GetTimestamp();
                    lock (_waitLock)
                    {
                        Interlocked.Increment(ref _waiters);
                        try
                        {
                            while (Volatile.Read(ref _sense) != nextSense)
                                Monitor.Wait(_waitLock);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _waiters);
                        }
                    }
                    if (Stopwatch.GetTimestamp() - waitStart > Stopwatch.Frequency / 100)
                        RecordBarrierStall();
                    return;
                }
            }
        }
    }
}
