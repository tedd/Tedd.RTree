using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

/// <summary>A thread-safe mutable R-tree with immediately visible individual moves.</summary>
/// <remarks>
/// Values serve as stable, unique keys. Their equality and hash codes must not change while indexed.
/// Uses hardware-adaptive spatial sharding, sharded location maps, an immutable L1D-resident AoSoA
/// AVX2 shard-bounds snapshot, and cache-line-striped distributed reader-writer locks so concurrent
/// searches and independent mutations scale linearly without cross-CCD cache-line bouncing.
/// </remarks>
public sealed class ConcurrentRTree<T> : IDisposable, IReadOnlySpatialIndex<Rectangle, T> where T : notnull
{
    private struct ItemLocation(int shard, Rectangle bounds)
    {
        public int Shard = shard;
        public Rectangle Bounds = bounds;
    }

    private sealed class LocationStripe
    {
        public readonly Lock Gate = new();
        public Dictionary<T, ItemLocation> Map = [];
    }

    private sealed class Shard(int maxEntries, int lockStripes)
    {
        public readonly ScalableRwLock RwLock = new(lockStripes);
        public RTree<T> Tree = new(maxEntries);
        public Rectangle OuterBounds;
        public bool HasBounds;
        public int ItemCount;
    }

    private readonly int _maxEntries;
    private readonly int _maxShards;
    private readonly int _shardBlockCount;
    private readonly int _lockStripesPerShard;
    private readonly Shard?[] _shards;
    private readonly LocationStripe[] _locStripes;
    private readonly int _locMask;
    private readonly Lock _expandGate = new();
    private readonly Lock _boundsPublishLock = new();
    private BoxBlock4[]? _shardBoundsBlocks;
    private int _activeShards;
    private int _count;

    /// <param name="maxEntries">Maximum entries per node, from 4 to 128.</param>
    public ConcurrentRTree(int maxEntries = 16)
    {
        if (maxEntries is < 4 or > 128)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));

        _maxEntries = maxEntries;
        L3Topology topo = L3Topology.Current;
        // Dynamically size spatial shard count to hardware parallelism (1 on single-core, up to 16 on multi-core).
        _maxShards = topo.TotalPhysicalCores <= 1
            ? 1
            : Math.Clamp((int)BitOperations.RoundUpToPowerOf2((uint)topo.TotalPhysicalCores), 2, 16);
        _shardBlockCount = (_maxShards + 3) >> 2;
        _lockStripesPerShard = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(topo.TotalLogicalProcessors, 4, 32));

        _shards = new Shard?[_maxShards];
        _shards[0] = new Shard(maxEntries, _lockStripesPerShard);
        _activeShards = 1;

        int locCount = Math.Clamp(_maxShards * 2, 4, 32);
        _locStripes = new LocationStripe[locCount];
        for (int i = 0; i < locCount; i++)
            _locStripes[i] = new LocationStripe();
        _locMask = locCount - 1;
    }

    /// <summary>Number of indexed entries.</summary>
    public int Count => Volatile.Read(ref _count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private LocationStripe GetLocationStripe(T item)
    {
        int hash = EqualityComparer<T>.Default.GetHashCode(item);
        return _locStripes[(hash ^ (hash >>> 16)) & _locMask];
    }

    private void EnsureAllShardsInitialized()
    {
        if (Volatile.Read(ref _activeShards) == _maxShards) return;
        lock (_expandGate)
        {
            if (_activeShards == _maxShards) return;
            for (int i = 1; i < _maxShards; i++)
                _shards[i] ??= new Shard(_maxEntries, _lockStripesPerShard);
            Volatile.Write(ref _activeShards, _maxShards);
        }
    }

    private BoxBlock4[] AllocateEmptyShardBlocks()
    {
        var next = new BoxBlock4[_shardBlockCount];
        for (int b = 0; b < next.Length; b++)
            BoxBlock4.FillEmpty(ref next[b]);
        return next;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ExpandAndPublishShardBounds(Shard shard, int shardIdx, in Rectangle bounds)
    {
        Rectangle nextOuter = shard.HasBounds ? Rectangle.Union(shard.OuterBounds, bounds) : bounds;
        shard.OuterBounds = nextOuter;
        shard.HasBounds = true;

        lock (_boundsPublishLock)
        {
            BoxBlock4[]? cur = _shardBoundsBlocks;
            BoxBlock4[] next = new BoxBlock4[_shardBlockCount];
            if (cur is not null)
                Array.Copy(cur, next, _shardBlockCount);
            else
            {
                for (int b = 0; b < _shardBlockCount; b++)
                    BoxBlock4.FillEmpty(ref next[b]);
            }
            BoxBlock4.SetLane(ref MemoryMarshal.GetArrayDataReference(next), (nuint)shardIdx, in nextOuter);
            Volatile.Write(ref _shardBoundsBlocks, next);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ClearShardBounds(Shard shard, int shardIdx)
    {
        shard.HasBounds = false;
        shard.OuterBounds = default;

        lock (_boundsPublishLock)
        {
            BoxBlock4[]? cur = _shardBoundsBlocks;
            if (cur is null) return;
            BoxBlock4[] next = new BoxBlock4[_shardBlockCount];
            Array.Copy(cur, next, _shardBlockCount);
            BoxBlock4.ClearLane(ref MemoryMarshal.GetArrayDataReference(next), (nuint)shardIdx);
            Volatile.Write(ref _shardBoundsBlocks, next);
        }
    }

    private void EnterAllLocationLocks()
    {
        for (int i = 0; i < _locStripes.Length; i++)
            _locStripes[i].Gate.Enter();
    }

    private void ExitAllLocationLocks()
    {
        for (int i = _locStripes.Length - 1; i >= 0; i--)
            _locStripes[i].Gate.Exit();
    }

    private int EnterAllShardWriteLocks()
    {
        int active = Volatile.Read(ref _activeShards);
        for (int i = 0; i < active; i++)
            _shards[i]!.RwLock.EnterWrite();
        return active;
    }

    private void ExitAllShardWriteLocks(int count)
    {
        for (int i = count - 1; i >= 0; i--)
            _shards[i]!.RwLock.ExitWrite();
    }

    private sealed class ParallelShardBuildJob(
        Shard[] shards,
        SpatialEntry<T>[][] shardInputs,
        int maxEntries) : AdaptiveShardExecutor.IWaveJob
    {
        public readonly Rectangle[] ShardBounds = new Rectangle[shards.Length];

        public void Execute(int workerId, int workerCount)
        {
            int total = shards.Length;
            for (int s = workerId; s < total; s += workerCount)
            {
                SpatialEntry<T>[] slice = shardInputs[s];
                RTree<T> next = new(maxEntries);
                if (slice.Length > 0)
                {
                    next.BulkLoad(slice);
                    ShardBounds[s] = next.RootBounds;
                }
                shards[s].Tree = next;
                shards[s].ItemCount = slice.Length;
            }
        }
    }

    /// <summary>Loads an initial batch. The index must be empty and values must be unique.</summary>
    /// <remarks>The caller must not change the input batch while this method runs.</remarks>
    public void BulkLoad(IReadOnlyList<SpatialEntry<T>> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int itemCount = items.Count;
        bool useShards = itemCount >= 256 && _maxShards > 1;
        if (useShards)
            EnsureAllShardsInitialized();

        EnterAllLocationLocks();
        int lockedShards = EnterAllShardWriteLocks();
        try
        {
            if (_count != 0)
                throw new InvalidOperationException("Bulk loading requires an empty index.");
            if (itemCount == 0)
                return;

            int targetShards = useShards ? lockedShards : 1;
            if (targetShards == 1)
            {
                var locCopies = new Dictionary<T, ItemLocation>[_locStripes.Length];
                for (int i = 0; i < locCopies.Length; i++) locCopies[i] = new Dictionary<T, ItemLocation>(Math.Max(4, itemCount / locCopies.Length));

                Rectangle extent = items[0].Bounds;
                for (int i = 0; i < itemCount; i++)
                {
                    SpatialEntry<T> entry = items[i];
                    ArgumentNullException.ThrowIfNull(entry.Item);
                    int hash = EqualityComparer<T>.Default.GetHashCode(entry.Item);
                    int ls = (hash ^ (hash >>> 16)) & _locMask;
                    if (!locCopies[ls].TryAdd(entry.Item, new ItemLocation(0, entry.Bounds)))
                        throw new ArgumentException("Bulk loading requires unique values.", nameof(items));
                    extent = Rectangle.Union(extent, entry.Bounds);
                }

                RTree<T> next = new(_maxEntries);
                next.BulkLoad(items);
                _shards[0]!.Tree = next;
                _shards[0]!.ItemCount = itemCount;
                _shards[0]!.OuterBounds = extent;
                _shards[0]!.HasBounds = true;

                BoxBlock4[] table = AllocateEmptyShardBlocks();
                BoxBlock4.SetLane(ref MemoryMarshal.GetArrayDataReference(table), 0, in extent);
                Volatile.Write(ref _shardBoundsBlocks, table);

                for (int i = 0; i < _locStripes.Length; i++) _locStripes[i].Map = locCopies[i];
                Volatile.Write(ref _count, itemCount);
                return;
            }

            SpatialEntry<T>[] source = items as SpatialEntry<T>[] ?? CopyToArray(items);
            int[] rentedOrder = ArrayPool<int>.Shared.Rent(itemCount);
            uint[] rentedKeys = ArrayPool<uint>.Shared.Rent(itemCount);
            int[] rentedScratch = ArrayPool<int>.Shared.Rent(itemCount);
            try
            {
                Span<int> order = rentedOrder.AsSpan(0, itemCount);
                Span<uint> keys = rentedKeys.AsSpan(0, itemCount);
                Rectangle extent = Rectangle.UnionAll(source);
                double minX = extent.MinX * 0.5, minY = extent.MinY * 0.5;
                double width = extent.MaxX * 0.5 - minX, height = extent.MaxY * 0.5 - minY;
                double scaleX = width > 0 ? 65535 / width : 0, scaleY = height > 0 ? 65535 / height : 0;

                if (itemCount < 2048)
                {
                    PackedKeyEncoding.Fill(source, keys, order, minX, minY, width, height, scaleX, scaleY);
                    keys.Sort(order);
                }
                else
                {
                    PackedKeyEncoding.FillKeysOnly(source, keys, minX, minY, width, height, scaleX, scaleY);
                    HilbertOrder.SortIndices(keys, order, rentedScratch.AsSpan(0, itemCount));
                }

                var locCopies = new Dictionary<T, ItemLocation>[_locStripes.Length];
                int perLocEst = Math.Max(16, (itemCount / locCopies.Length) + 8);
                for (int i = 0; i < locCopies.Length; i++) locCopies[i] = new Dictionary<T, ItemLocation>(perLocEst);

                var shardInputs = new SpatialEntry<T>[targetShards][];
                var activeShardsArr = new Shard[targetShards];
                for (int s = 0; s < targetShards; s++)
                {
                    activeShardsArr[s] = _shards[s]!;
                    int start = (int)((long)s * itemCount / targetShards);
                    int end = (int)((long)(s + 1) * itemCount / targetShards);
                    int len = end - start;
                    var slice = new SpatialEntry<T>[len];
                    for (int j = 0; j < len; j++)
                    {
                        SpatialEntry<T> entry = source[order[start + j]];
                        ArgumentNullException.ThrowIfNull(entry.Item);
                        int hash = EqualityComparer<T>.Default.GetHashCode(entry.Item);
                        int ls = (hash ^ (hash >>> 16)) & _locMask;
                        if (!locCopies[ls].TryAdd(entry.Item, new ItemLocation(s, entry.Bounds)))
                            throw new ArgumentException("Bulk loading requires unique values.", nameof(items));
                        slice[j] = entry;
                    }
                    shardInputs[s] = slice;
                }

                int buildWorkers = Math.Min(targetShards, AdaptiveShardExecutor.LastL3PhysicalCount);
                var job = new ParallelShardBuildJob(activeShardsArr, shardInputs, _maxEntries);
                AdaptiveShardExecutor.Run(buildWorkers, job, confineAllToLastL3: buildWorkers <= AdaptiveShardExecutor.LastL3LogicalCount);

                BoxBlock4[] table = AllocateEmptyShardBlocks();
                ref BoxBlock4 t0 = ref MemoryMarshal.GetArrayDataReference(table);
                for (int s = 0; s < targetShards; s++)
                {
                    if (shardInputs[s].Length > 0)
                    {
                        activeShardsArr[s].OuterBounds = job.ShardBounds[s];
                        activeShardsArr[s].HasBounds = true;
                        BoxBlock4.SetLane(ref t0, (nuint)s, in job.ShardBounds[s]);
                    }
                    else
                    {
                        activeShardsArr[s].HasBounds = false;
                        activeShardsArr[s].OuterBounds = default;
                    }
                }
                Volatile.Write(ref _shardBoundsBlocks, table);

                for (int i = 0; i < _locStripes.Length; i++) _locStripes[i].Map = locCopies[i];
                Volatile.Write(ref _count, itemCount);
            }
            finally
            {
                ArrayPool<int>.Shared.Return(rentedOrder);
                ArrayPool<uint>.Shared.Return(rentedKeys);
                ArrayPool<int>.Shared.Return(rentedScratch);
            }
        }
        finally
        {
            ExitAllShardWriteLocks(lockedShards);
            ExitAllLocationLocks();
        }
    }

    private static SpatialEntry<T>[] CopyToArray(IReadOnlyList<SpatialEntry<T>> items)
    {
        var arr = new SpatialEntry<T>[items.Count];
        for (int i = 0; i < arr.Length; i++) arr[i] = items[i];
        return arr;
    }

    private int ChooseShardForInsert(in Rectangle bounds)
    {
        int active = Volatile.Read(ref _activeShards);
        if (active == 1) return 0;

        BoxBlock4[]? blocks = Volatile.Read(ref _shardBoundsBlocks);
        if (blocks is null) return 0;

        ref BoxBlock4 b0 = ref MemoryMarshal.GetArrayDataReference(blocks);
        int best = 0;
        double bestEnlargement = double.MaxValue;
        double bestArea = double.MaxValue;
        for (nuint i = 0; i < (nuint)active; i++)
        {
            ref double p = ref Unsafe.Add(ref b0, i >> 2).MinX0;
            nuint lane = i & 3;
            double minX = Unsafe.Add(ref p, lane);
            if (double.IsPositiveInfinity(minX)) return (int)i;
            double maxX = Unsafe.Add(ref p, lane + 4);
            double minY = Unsafe.Add(ref p, lane + 8);
            double maxY = Unsafe.Add(ref p, lane + 12);

            double area = (maxX - minX) * (maxY - minY);
            if (!double.IsFinite(area)) area = double.MaxValue;
            double uMinX = minX < bounds.MinX ? minX : bounds.MinX;
            double uMaxX = maxX > bounds.MaxX ? maxX : bounds.MaxX;
            double uMinY = minY < bounds.MinY ? minY : bounds.MinY;
            double uMaxY = maxY > bounds.MaxY ? maxY : bounds.MaxY;
            double unionArea = (uMaxX - uMinX) * (uMaxY - uMinY);
            if (!double.IsFinite(unionArea)) unionArea = double.MaxValue;
            double enlargement = unionArea > area ? unionArea - area : 0;
            if (enlargement < bestEnlargement || (enlargement == bestEnlargement && area < bestArea))
            {
                best = (int)i;
                bestEnlargement = enlargement;
                bestArea = area;
            }
        }
        return best;
    }

    /// <summary>Adds a value at the given bounds.</summary>
    /// <returns>False if the value is already indexed.</returns>
    public bool Add(Rectangle bounds, T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_maxShards > 1 && Volatile.Read(ref _activeShards) == 1 && Volatile.Read(ref _count) >= 256)
            EnsureAllShardsInitialized();

        LocationStripe locStripe = GetLocationStripe(item);
        lock (locStripe.Gate)
        {
            ref ItemLocation slot = ref CollectionsMarshal.GetValueRefOrAddDefault(locStripe.Map, item, out bool exists);
            if (exists) return false;

            int shardIdx = ChooseShardForInsert(in bounds);
            Shard shard = _shards[shardIdx]!;
            slot = new ItemLocation(shardIdx, bounds);

            shard.RwLock.EnterWrite();
            try
            {
                if (!shard.HasBounds || !shard.OuterBounds.Contains(in bounds))
                    ExpandAndPublishShardBounds(shard, shardIdx, in bounds);
                shard.Tree.Insert(bounds, item);
                shard.ItemCount++;
            }
            catch
            {
                locStripe.Map.Remove(item);
                throw;
            }
            finally
            {
                shard.RwLock.ExitWrite();
            }

            Interlocked.Increment(ref _count);
            return true;
        }
    }

    /// <summary>Moves one indexed value. Successful moves are visible to subsequent searches.</summary>
    /// <returns>False if the value is not indexed.</returns>
    public bool Move(T item, Rectangle newBounds)
    {
        ArgumentNullException.ThrowIfNull(item);
        LocationStripe locStripe = GetLocationStripe(item);
        lock (locStripe.Gate)
        {
            ref ItemLocation slot = ref CollectionsMarshal.GetValueRefOrNullRef(locStripe.Map, item);
            if (Unsafe.IsNullRef(ref slot)) return false;

            Rectangle oldBounds = slot.Bounds;
            if (oldBounds == newBounds) return true;

            int shardIdx = slot.Shard;
            Shard shard = _shards[shardIdx]!;
            shard.RwLock.EnterWrite();
            try
            {
                // Expand and publish outer bounds BEFORE mutating tree so concurrent searches never prune a moved item.
                if (!shard.HasBounds || !shard.OuterBounds.Contains(in newBounds))
                    ExpandAndPublishShardBounds(shard, shardIdx, in newBounds);
                if (!shard.Tree.Update(oldBounds, item, newBounds))
                    throw new InvalidOperationException("The location map and tree disagree.");
                slot.Bounds = newBounds;
            }
            finally
            {
                shard.RwLock.ExitWrite();
            }
            return true;
        }
    }

    /// <summary>Removes an indexed value.</summary>
    /// <returns>False if the value is not indexed.</returns>
    public bool Remove(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        LocationStripe locStripe = GetLocationStripe(item);
        lock (locStripe.Gate)
        {
            if (!locStripe.Map.Remove(item, out ItemLocation loc)) return false;

            int shardIdx = loc.Shard;
            Shard shard = _shards[shardIdx]!;
            shard.RwLock.EnterWrite();
            try
            {
                if (!shard.Tree.Remove(loc.Bounds, item))
                    throw new InvalidOperationException("The location map and tree disagree.");
                if (--shard.ItemCount == 0)
                    ClearShardBounds(shard, shardIdx);
            }
            finally
            {
                shard.RwLock.ExitWrite();
            }

            Interlocked.Decrement(ref _count);
            return true;
        }
    }

    /// <summary>Appends intersecting values to <paramref name="results"/> and returns the number appended.</summary>
    /// <remarks>Each concurrent search must use a separate result list.</remarks>
    public int Search(Rectangle bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        BoxBlock4[]? blocks = Volatile.Read(ref _shardBoundsBlocks);
        if (blocks is null) return 0;

        int active = Volatile.Read(ref _activeShards);
        if (active == 1)
        {
            ref BoxBlock4 b0 = ref MemoryMarshal.GetArrayDataReference(blocks);
            if (bounds.MinX > b0.MaxX0 || bounds.MaxX < b0.MinX0 ||
                bounds.MinY > b0.MaxY0 || bounds.MaxY < b0.MinY0)
                return 0;
            return SearchShard(_shards[0]!, in bounds, results);
        }

        // Single L1D-resident AVX2 check tests all <=16 shard outer bounds with zero pointer chases.
        uint mask = BoxBlock4.TestBlocksUpTo16(ref MemoryMarshal.GetArrayDataReference(blocks), blocks.Length, in bounds);
        if (mask == 0) return 0;

        int found = 0;
        Shard?[] shards = _shards;
        do
        {
            int s = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            found += SearchShard(shards[s]!, in bounds, results);
        } while (mask != 0);
        return found;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RollbackResults(List<T> results, int mark)
    {
        int cur = results.Count;
        if (cur > mark)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                CollectionsMarshal.AsSpan(results).Slice(mark).Clear();
            CollectionsMarshal.SetCount(results, mark);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SearchShard(Shard shard, in Rectangle bounds, List<T> results)
    {
        // Zero-write unbounded direct-to-List<T> optimistic seqlock fast path:
        // zero LOCK XADD, zero cache-line dirtying, zero intermediate buffer copy.
        if (shard.RwLock.TryBeginOptimisticRead(out long seq))
        {
            int mark = results.Count;
            RTree<T> tree = Volatile.Read(ref shard.Tree);
            if (tree.TrySearchOptimistic16(in bounds, results, out int optCount) &&
                shard.RwLock.ValidateOptimisticRead(seq))
                return optCount;
            RollbackResults(results, mark);
        }
        return SearchShardRetryOrSlow(shard, in bounds, results);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SearchShardRetryOrSlow(Shard shard, in Rectangle bounds, List<T> results)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            for (int s = 0; s < 16; s++)
            {
                if (shard.RwLock.TryBeginOptimisticRead(out long seq))
                {
                    int mark = results.Count;
                    RTree<T> tree = Volatile.Read(ref shard.Tree);
                    if (tree.TrySearchOptimistic16(in bounds, results, out int optCount))
                    {
                        if (shard.RwLock.ValidateOptimisticRead(seq))
                            return optCount;
                        RollbackResults(results, mark);
                        break; // Raced with a write: retry once
                    }
                    RollbackResults(results, mark);
                    // Returned false while seq unchanged (e.g. capacity != 16 or deep tree): go straight to slow path.
                    if (shard.RwLock.ValidateOptimisticRead(seq))
                        return SearchShardSlow(shard, in bounds, results);
                    break;
                }
                Thread.SpinWait(8);
            }
        }
        return SearchShardSlow(shard, in bounds, results);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SearchShardSlow(Shard shard, in Rectangle bounds, List<T> results)
    {
        int token = shard.RwLock.EnterRead();
        try { return shard.Tree.Search(bounds, results); }
        finally { shard.RwLock.ExitRead(token); }
    }

    private readonly struct UnlockedShardBatchRunner(Shard?[] shards, BoxBlock4[]? blocks) : SearchBatchExecutor.ISearchRunner<Rectangle, T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int SearchOne(in Rectangle bounds, List<T> results)
        {
            if (blocks is null) return 0;
            uint mask = BoxBlock4.TestBlocksUpTo16(ref MemoryMarshal.GetArrayDataReference(blocks), blocks.Length, in bounds);
            if (mask == 0) return 0;
            int found = 0;
            do
            {
                int s = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                found += shards[s]!.Tree.Search(bounds, results);
            } while (mask != 0);
            return found;
        }
    }

    /// <summary>Appends matches for each query to its result list and writes the appended counts.</summary>
    /// <returns>The total number of matches appended across all queries.</returns>
    /// <remarks>
    /// Results must have one non-null list per query; counts must have at least one slot per query.
    /// Existing list contents are preserved. Inputs and output storage must not be changed concurrently.
    /// The whole batch holds read locks across all active shards so writers wait until the batch completes.
    /// </remarks>
    public long SearchBatch(ReadOnlySpan<Rectangle> queries, ReadOnlySpan<List<T>> results, Span<int> counts)
    {
        if (results.Length != queries.Length)
            throw new ArgumentException("Provide one result list per query.", nameof(results));
        if (counts.Length < queries.Length)
            throw new ArgumentException("Provide at least one count slot per query.", nameof(counts));
        for (int i = 0; i < results.Length; i++)
            if (results[i] is null)
                throw new ArgumentException("Result lists must not be null.", nameof(results));
        if (queries.Length == 0) return 0;

        int active = Volatile.Read(ref _activeShards);
        Span<int> tokens = stackalloc int[active];
        for (int i = 0; i < active; i++)
            tokens[i] = _shards[i]!.RwLock.EnterRead();
        try
        {
            BoxBlock4[]? blocks = Volatile.Read(ref _shardBoundsBlocks);
            return SearchBatchExecutor.Execute(new UnlockedShardBatchRunner(_shards, blocks), queries, results, counts);
        }
        finally
        {
            for (int i = active - 1; i >= 0; i--)
                _shards[i]!.RwLock.ExitRead(tokens[i]);
        }
    }

    /// <summary>Returns intersecting values in a new list.</summary>
    public List<T> Search(Rectangle bounds)
    {
        List<T> results = [];
        Search(bounds, results);
        return results;
    }

    /// <summary>Returns whether any indexed entry intersects <paramref name="bounds"/> without allocating a result list.</summary>
    public bool AnyIntersects(Rectangle bounds)
    {
        BoxBlock4[]? blocks = Volatile.Read(ref _shardBoundsBlocks);
        if (blocks is null) return false;
        uint mask = BoxBlock4.TestBlocksUpTo16(ref MemoryMarshal.GetArrayDataReference(blocks), blocks.Length, in bounds);
        if (mask == 0) return false;
        Shard?[] shards = _shards;
        do
        {
            int s = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            Shard shard = shards[s]!;
            int token = shard.RwLock.EnterRead();
            try { if (shard.Tree.AnyIntersects(bounds)) return true; }
            finally { shard.RwLock.ExitRead(token); }
        } while (mask != 0);
        return false;
    }

    /// <summary>Counts indexed entries intersecting <paramref name="bounds"/> without allocating a result list.</summary>
    public int CountIntersections(Rectangle bounds)
    {
        BoxBlock4[]? blocks = Volatile.Read(ref _shardBoundsBlocks);
        if (blocks is null) return 0;
        uint mask = BoxBlock4.TestBlocksUpTo16(ref MemoryMarshal.GetArrayDataReference(blocks), blocks.Length, in bounds);
        if (mask == 0) return 0;
        int total = 0;
        Shard?[] shards = _shards;
        do
        {
            int s = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            Shard shard = shards[s]!;
            int token = shard.RwLock.EnterRead();
            try { total += shard.Tree.CountIntersections(bounds); }
            finally { shard.RwLock.ExitRead(token); }
        } while (mask != 0);
        return total;
    }

    /// <summary>Visits intersecting values with a zero-allocation struct visitor and returns the number of items visited.</summary>
    public int Search<TVisitor>(Rectangle bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        BoxBlock4[]? blocks = Volatile.Read(ref _shardBoundsBlocks);
        if (blocks is null) return 0;
        uint mask = BoxBlock4.TestBlocksUpTo16(ref MemoryMarshal.GetArrayDataReference(blocks), blocks.Length, in bounds);
        if (mask == 0) return 0;
        int visited = 0;
        Shard?[] shards = _shards;
        do
        {
            int s = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            Shard shard = shards[s]!;
            int token = shard.RwLock.EnterRead();
            try { if (!shard.Tree.SearchVisitorCore(in bounds, ref visitor, ref visited)) return visited; }
            finally { shard.RwLock.ExitRead(token); }
        } while (mask != 0);
        return visited;
    }

    /// <summary>Removes all indexed values.</summary>
    public void Clear()
    {
        EnterAllLocationLocks();
        int lockedShards = EnterAllShardWriteLocks();
        try
        {
            for (int i = 0; i < lockedShards; i++)
            {
                Shard shard = _shards[i]!;
                shard.Tree.Clear();
                shard.ItemCount = 0;
                shard.HasBounds = false;
                shard.OuterBounds = default;
            }
            Volatile.Write(ref _shardBoundsBlocks, null);
            for (int i = 0; i < _locStripes.Length; i++)
                _locStripes[i].Map.Clear();
            Volatile.Write(ref _count, 0);
        }
        finally
        {
            ExitAllShardWriteLocks(lockedShards);
            ExitAllLocationLocks();
        }
    }

    /// <summary>Releases synchronization resources after callers have stopped using this index.</summary>
    public void Dispose() { }
}
