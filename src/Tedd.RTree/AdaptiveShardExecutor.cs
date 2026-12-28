using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

/// <summary>
/// Dynamically adaptive, L3-cache-topology-aware shard worker pool for zero-allocation parallel execution.
/// Discovers L3 cache domains via <see cref="L3Topology"/>, confines shard worker threads to the last L3
/// domain when it has enough logical threads (BitOperations.PopCount(mask) >= shardCount) to avoid Core 0
/// DPCs and cross-CCD Infinity Fabric coherence bouncing, and dynamically scales across L3 domains or backs
/// off under external contention and concurrent caller load.
/// </summary>
internal static class AdaptiveShardExecutor
{
    internal interface IWaveJob
    {
        void Execute(int workerId, int workerCount);
    }

    // 128-byte padded worker slot prevents false sharing across cache lines & spatial prefetch pairs.
    [StructLayout(LayoutKind.Explicit, Size = 128)]
    private struct WorkerSlot
    {
        [FieldOffset(0)] public int Generation;
        [FieldOffset(4)] public int ActiveWorkers;
        [FieldOffset(8)] public int TargetGroup;
        [FieldOffset(16)] public ulong TargetMask;
        [FieldOffset(24)] public long DispatchTimestamp;
        [FieldOffset(32)] public long StartLatencyTicks;
        [FieldOffset(64)] public IWaveJob? Job;
    }

    private sealed class WorkerPool
    {
        private readonly Thread?[] _threads;
        private readonly WorkerSlot[] _slots;
        private readonly object _parkLock = new();
        private readonly object _doneLock = new();
        private readonly object _dispatchLock = new();
        private readonly int _maxWorkers;
        private readonly int _lastL3LogicalCount;
        private readonly int _lastL3PhysicalCount;
        private int _startedThreads;
        private int _activeDispatches;
        private int _parkedCount;
        private int _generation;
        private int _remaining;
        private Exception? _firstError;

        // Hysteresis state for dynamic load / contention adaptation.
        private int _externalContentionScore;
        private bool _widenedForContention;

        internal int MaxWorkers => _maxWorkers;
        internal int LastL3LogicalCount => _lastL3LogicalCount;
        internal int LastL3PhysicalCount => _lastL3PhysicalCount;

        internal WorkerPool()
        {
            L3Topology topo = L3Topology.Current;
            _lastL3LogicalCount = topo.LastDomain.LogicalCount;
            _lastL3PhysicalCount = topo.LastDomain.PhysicalCount;
            _maxWorkers = Math.Clamp(topo.TotalLogicalProcessors, 1, 32);
            _threads = new Thread?[_maxWorkers];
            _slots = new WorkerSlot[_maxWorkers];
        }

        private void EnsureWorkersStarted(int startIndex, int count)
        {
            // Called under _dispatchLock; lazily starts dedicated shard threads only when needed.
            for (int w = startIndex; w < count; w++)
            {
                if (_threads[w] is not null) continue;
                int workerId = w;
                var t = new Thread(() => WorkerLoop(workerId))
                {
                    IsBackground = true,
                    Name = $"Tedd.RTree.Shard-{workerId}"
                };
                _threads[w] = t;
                Volatile.Write(ref _startedThreads, Math.Max(_startedThreads, w + 1));
                t.Start();
            }
        }

        /// <summary>
        /// Chooses optimal worker count dynamically based on item count, grain size, L3 topology,
        /// concurrent external callers, and observed host scheduling contention.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int ChooseWorkerCount(int workUnits, int minUnitsPerWorker, bool allowMultiL3)
        {
            if (_maxWorkers <= 1 || workUnits < minUnitsPerWorker * 2)
                return 1;

            // Avoid nested oversubscription if another parallel wave is already running in this pool.
            if (Volatile.Read(ref _activeDispatches) > 0)
                return 1;

            int desired = workUnits / minUnitsPerWorker;
            int cap = allowMultiL3
                ? _maxWorkers
                : Math.Max(1, _lastL3LogicalCount);

            if (Volatile.Read(ref _externalContentionScore) >= 4 && cap > 4)
                cap = Math.Max(4, cap / 2);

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
                                 topo.TryGetLastL3Confinement(count, out lastGroup, out lastMask);

                // When strict last-L3 confinement is requested on a multi-CCD machine and capacity fits,
                // run ALL 0..count-1 shards on confined background shard threads (avoiding Core 0 caller).
                bool offloadShard0 = confineAllToLastL3 && useLastL3 && topo.HasMultipleL3Domains;
                int bgStart = offloadShard0 ? 0 : 1;
                int bgWorkers = count - bgStart;

                EnsureWorkersStarted(bgStart, count);

                int nextGen = _generation + 1;
                _generation = nextGen;
                _firstError = null;
                Volatile.Write(ref _remaining, bgWorkers);
                long dispatchTs = Stopwatch.GetTimestamp();

                for (int w = bgStart; w < count; w++)
                {
                    ref WorkerSlot slot = ref _slots[w];
                    if (widened)
                    {
                        slot.TargetGroup = 0;
                        slot.TargetMask = 0; // Reset to full process affinity under contention.
                    }
                    else if (useLastL3)
                    {
                        slot.TargetGroup = lastGroup;
                        slot.TargetMask = lastMask;
                    }
                    else if (topo.TryGetWorkerDomain(w, count, out ushort grp, out ulong m))
                    {
                        slot.TargetGroup = grp;
                        slot.TargetMask = m;
                    }

                    slot.Job = job;
                    slot.ActiveWorkers = count;
                    slot.DispatchTimestamp = dispatchTs;
                    Volatile.Write(ref slot.Generation, nextGen);
                }

                // Full memory barrier guarantees Generation stores are visible before reading _parkedCount (Dekker).
                Thread.MemoryBarrier();
                if (Volatile.Read(ref _parkedCount) > 0)
                {
                    lock (_parkLock)
                    {
                        Monitor.PulseAll(_parkLock);
                    }
                }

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
                }

                var spin = new SpinWait();
                while (Volatile.Read(ref _remaining) != 0)
                {
                    if (spin.Count < 80)
                        spin.SpinOnce();
                    else
                    {
                        lock (_doneLock)
                        {
                            while (Volatile.Read(ref _remaining) != 0)
                                Monitor.Wait(_doneLock, 1);
                        }
                    }
                }

                long maxLatencyTicks = 0;
                for (int w = bgStart; w < count; w++)
                {
                    _slots[w].Job = null;
                    long lat = _slots[w].StartLatencyTicks;
                    if (lat > maxLatencyTicks) maxLatencyTicks = lat;
                }

                UpdateContentionHysteresis(maxLatencyTicks, confineAllToLastL3);

                if (_firstError is not null)
                    throw new AggregateException(_firstError);
            }
            finally
            {
                Interlocked.Decrement(ref _activeDispatches);
                Monitor.Exit(_dispatchLock);
            }
        }

        private void UpdateContentionHysteresis(long maxStartLatencyTicks, bool preferConfinement)
        {
            long highLatencyThreshold = Stopwatch.Frequency / 500;  // ~2.0 ms
            long lowLatencyThreshold = Stopwatch.Frequency / 5000;  // ~0.2 ms

            int score = _externalContentionScore;
            if (maxStartLatencyTicks > highLatencyThreshold)
            {
                if (score < 8) score++;
                if (score >= 4 && !_widenedForContention && !preferConfinement)
                    _widenedForContention = true;
            }
            else if (maxStartLatencyTicks < lowLatencyThreshold && score > 0)
            {
                score--;
                if (score == 0 && _widenedForContention)
                    _widenedForContention = false;
            }
            _externalContentionScore = score;
        }

        private void WorkerLoop(int workerId)
        {
            int seenGen = 0;
            ushort appliedGroup = ushort.MaxValue;
            ulong appliedMask = ulong.MaxValue;
            L3Topology topo = L3Topology.Current;

            while (true)
            {
                int curGen = Volatile.Read(ref _slots[workerId].Generation);
                if (curGen == seenGen)
                {
                    var spin = new SpinWait();
                    while ((curGen = Volatile.Read(ref _slots[workerId].Generation)) == seenGen)
                    {
                        if (spin.Count < 100)
                        {
                            spin.SpinOnce();
                        }
                        else
                        {
                            lock (_parkLock)
                            {
                                Interlocked.Increment(ref _parkedCount);
                                try
                                {
                                    while ((curGen = Volatile.Read(ref _slots[workerId].Generation)) == seenGen)
                                        Monitor.Wait(_parkLock);
                                }
                                finally
                                {
                                    Interlocked.Decrement(ref _parkedCount);
                                }
                            }
                            break;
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

                if (Interlocked.Decrement(ref _remaining) == 0)
                {
                    lock (_doneLock)
                    {
                        Monitor.Pulse(_doneLock);
                    }
                }
            }
        }
    }

    private static WorkerPool? s_pool;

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
    internal static int ChooseWorkerCount(int workUnits, int minUnitsPerWorker, bool allowMultiL3 = true)
    {
        if (workUnits < minUnitsPerWorker * 2 || L3Topology.Current.TotalLogicalProcessors <= 1)
            return 1;
        return Pool.ChooseWorkerCount(workUnits, minUnitsPerWorker, allowMultiL3);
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
}
