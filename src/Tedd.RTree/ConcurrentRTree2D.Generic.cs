using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

/// <summary>A thread-safe mutable 2D R-tree with immediately visible individual moves.</summary>
/// <remarks>
/// Values serve as stable, unique keys. Their equality and hash codes must not change while indexed.
/// Uses hardware-adaptive spatial sharding, sharded location maps, and cache-line-striped distributed
/// reader-writer locks so concurrent searches and independent mutations scale linearly.
/// </remarks>
public sealed class ConcurrentRTree2D<TCoordinate, T> : IDisposable, IReadOnlySpatialIndex<Rectangle2D<TCoordinate>, T>
    where TCoordinate : struct, INumber<TCoordinate>
    where T : notnull
{
    private sealed class BoundsBox(Rectangle2D<TCoordinate> value)
    {
        public readonly Rectangle2D<TCoordinate> Value = value;
    }

    private struct ItemLocation(int shard, Rectangle2D<TCoordinate> bounds)
    {
        public int Shard = shard;
        public Rectangle2D<TCoordinate> Bounds = bounds;
    }

    private sealed class LocationStripe
    {
        public readonly Lock Gate = new();
        public Dictionary<T, ItemLocation> Map = [];
    }

    private sealed class Shard(int maxEntries, int lockStripes)
    {
        public readonly ScalableRwLock RwLock = new(lockStripes);
        public RTree2D<TCoordinate, T> Tree = new(maxEntries);
        public BoundsBox? OuterBounds;
        public int ItemCount;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ExpandOuterBounds(in Rectangle2D<TCoordinate> bounds)
        {
            BoundsBox? current = Volatile.Read(ref OuterBounds);
            if (current is null)
            {
                Volatile.Write(ref OuterBounds, new BoundsBox(bounds));
            }
            else if (!current.Value.Contains(bounds))
            {
                Volatile.Write(ref OuterBounds, new BoundsBox(Rectangle2D<TCoordinate>.Union(current.Value, bounds)));
            }
        }
    }

    private readonly int _maxEntries;
    private readonly int _maxShards;
    private readonly int _lockStripesPerShard;
    private readonly Shard?[] _shards;
    private readonly LocationStripe[] _locStripes;
    private readonly int _locMask;
    private readonly Lock _expandGate = new();
    private int _activeShards;
    private int _count;

    /// <param name="maxEntries">Maximum entries per node, from 4 to 128.</param>
    public ConcurrentRTree2D(int maxEntries = 16)
    {
        if (maxEntries is < 4 or > 128)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));

        _maxEntries = maxEntries;
        L3Topology topo = L3Topology.Current;
        _maxShards = topo.TotalPhysicalCores <= 1
            ? 1
            : Math.Clamp((int)BitOperations.RoundUpToPowerOf2((uint)topo.TotalPhysicalCores), 2, 16);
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
        SpatialEntry2D<TCoordinate, T>[][] shardInputs,
        int maxEntries) : AdaptiveShardExecutor.IWaveJob
    {
        public readonly Rectangle2D<TCoordinate>[] ShardBounds = new Rectangle2D<TCoordinate>[shards.Length];

        public void Execute(int workerId, int workerCount)
        {
            int total = shards.Length;
            for (int s = workerId; s < total; s += workerCount)
            {
                SpatialEntry2D<TCoordinate, T>[] slice = shardInputs[s];
                RTree2D<TCoordinate, T> next = new(maxEntries);
                if (slice.Length > 0)
                {
                    next.BulkLoad(slice);
                    Rectangle2D<TCoordinate> ext = slice[0].Bounds;
                    for (int i = 1; i < slice.Length; i++)
                        ext = Rectangle2D<TCoordinate>.Union(ext, slice[i].Bounds);
                    ShardBounds[s] = ext;
                }
                shards[s].Tree = next;
                shards[s].ItemCount = slice.Length;
            }
        }
    }

    /// <summary>Loads an initial batch. The index must be empty and values must be unique.</summary>
    /// <remarks>The caller must not change the input batch while this method runs.</remarks>
    public void BulkLoad(IReadOnlyList<SpatialEntry2D<TCoordinate, T>> items)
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

                Rectangle2D<TCoordinate> extent = items[0].Bounds;
                for (int i = 0; i < itemCount; i++)
                {
                    SpatialEntry2D<TCoordinate, T> entry = items[i];
                    ArgumentNullException.ThrowIfNull(entry.Item);
                    int hash = EqualityComparer<T>.Default.GetHashCode(entry.Item);
                    int ls = (hash ^ (hash >>> 16)) & _locMask;
                    if (!locCopies[ls].TryAdd(entry.Item, new ItemLocation(0, entry.Bounds)))
                        throw new ArgumentException("Bulk loading requires unique values.", nameof(items));
                    extent = Rectangle2D<TCoordinate>.Union(extent, entry.Bounds);
                }

                RTree2D<TCoordinate, T> next = new(_maxEntries);
                next.BulkLoad(items);
                _shards[0]!.Tree = next;
                _shards[0]!.ItemCount = itemCount;
                Volatile.Write(ref _shards[0]!.OuterBounds, new BoundsBox(extent));
                for (int i = 0; i < _locStripes.Length; i++) _locStripes[i].Map = locCopies[i];
                Volatile.Write(ref _count, itemCount);
                return;
            }

            SpatialEntry2D<TCoordinate, T>[] source = items as SpatialEntry2D<TCoordinate, T>[] ?? CopyToArray(items);
            int[] rentedOrder = ArrayPool<int>.Shared.Rent(itemCount);
            uint[] rentedKeys = ArrayPool<uint>.Shared.Rent(itemCount);
            int[] rentedScratch = ArrayPool<int>.Shared.Rent(itemCount);
            try
            {
                Span<int> order = rentedOrder.AsSpan(0, itemCount);
                Span<uint> keys = rentedKeys.AsSpan(0, itemCount);
                Rectangle2D<TCoordinate> extent = source[0].Bounds;
                for (int i = 1; i < itemCount; i++) extent = Rectangle2D<TCoordinate>.Union(extent, source[i].Bounds);
                var axisX = new SpatialKeyAxis<TCoordinate>(extent.MinX, extent.MaxX, 65535);
                var axisY = new SpatialKeyAxis<TCoordinate>(extent.MinY, extent.MaxY, 65535);
                for (int i = 0; i < itemCount; i++)
                {
                    Rectangle2D<TCoordinate> b = source[i].Bounds;
                    keys[i] = HilbertOrder.Encode(axisX.Center(b.MinX, b.MaxX), axisY.Center(b.MinY, b.MaxY));
                    order[i] = i;
                }
                if (itemCount < 2048) keys.Sort(order);
                else HilbertOrder.SortIndices(keys, order, rentedScratch.AsSpan(0, itemCount));

                var locCopies = new Dictionary<T, ItemLocation>[_locStripes.Length];
                int perLocEst = Math.Max(16, (itemCount / locCopies.Length) + 8);
                for (int i = 0; i < locCopies.Length; i++) locCopies[i] = new Dictionary<T, ItemLocation>(perLocEst);

                var shardInputs = new SpatialEntry2D<TCoordinate, T>[targetShards][];
                var activeShardsArr = new Shard[targetShards];
                for (int s = 0; s < targetShards; s++)
                {
                    activeShardsArr[s] = _shards[s]!;
                    int start = (int)((long)s * itemCount / targetShards);
                    int end = (int)((long)(s + 1) * itemCount / targetShards);
                    int len = end - start;
                    var slice = new SpatialEntry2D<TCoordinate, T>[len];
                    for (int j = 0; j < len; j++)
                    {
                        SpatialEntry2D<TCoordinate, T> entry = source[order[start + j]];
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

                for (int s = 0; s < targetShards; s++)
                {
                    Volatile.Write(ref activeShardsArr[s].OuterBounds,
                        shardInputs[s].Length > 0 ? new BoundsBox(job.ShardBounds[s]) : null);
                }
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

    private static SpatialEntry2D<TCoordinate, T>[] CopyToArray(IReadOnlyList<SpatialEntry2D<TCoordinate, T>> items)
    {
        var arr = new SpatialEntry2D<TCoordinate, T>[items.Count];
        for (int i = 0; i < arr.Length; i++) arr[i] = items[i];
        return arr;
    }

    private int ChooseShardForInsert(in Rectangle2D<TCoordinate> bounds)
    {
        int active = Volatile.Read(ref _activeShards);
        if (active == 1) return 0;

        int best = 0;
        SpatialMeasure<TCoordinate> bestEnlargement = SpatialMeasure<TCoordinate>.PositiveInfinity;
        SpatialMeasure<TCoordinate> bestArea = SpatialMeasure<TCoordinate>.PositiveInfinity;
        for (int i = 0; i < active; i++)
        {
            BoundsBox? bb = Volatile.Read(ref _shards[i]!.OuterBounds);
            if (bb is null) return i;
            Rectangle2D<TCoordinate> cur = bb.Value;
            SpatialMeasure<TCoordinate> area = cur.Area;
            SpatialMeasure<TCoordinate> unionArea = Rectangle2D<TCoordinate>.Union(cur, bounds).Area;
            SpatialMeasure<TCoordinate> enlargement = unionArea > area ? unionArea - area : SpatialMeasure<TCoordinate>.Zero;
            if (enlargement < bestEnlargement || (enlargement == bestEnlargement && area < bestArea))
            {
                best = i;
                bestEnlargement = enlargement;
                bestArea = area;
            }
        }
        return best;
    }

    /// <summary>Adds a value at the given bounds.</summary>
    /// <returns>False if the value is already indexed.</returns>
    public bool Add(Rectangle2D<TCoordinate> bounds, T item)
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
                shard.ExpandOuterBounds(in bounds);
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
    public bool Move(T item, Rectangle2D<TCoordinate> newBounds)
    {
        ArgumentNullException.ThrowIfNull(item);
        LocationStripe locStripe = GetLocationStripe(item);
        lock (locStripe.Gate)
        {
            ref ItemLocation slot = ref CollectionsMarshal.GetValueRefOrNullRef(locStripe.Map, item);
            if (Unsafe.IsNullRef(ref slot)) return false;

            Rectangle2D<TCoordinate> oldBounds = slot.Bounds;
            if (oldBounds == newBounds) return true;

            Shard shard = _shards[slot.Shard]!;
            shard.RwLock.EnterWrite();
            try
            {
                shard.ExpandOuterBounds(in newBounds);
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

            Shard shard = _shards[loc.Shard]!;
            shard.RwLock.EnterWrite();
            try
            {
                if (!shard.Tree.Remove(loc.Bounds, item))
                    throw new InvalidOperationException("The location map and tree disagree.");
                if (--shard.ItemCount == 0)
                    Volatile.Write(ref shard.OuterBounds, null);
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
    public int Search(Rectangle2D<TCoordinate> bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        int active = Volatile.Read(ref _activeShards);
        if (active == 1)
        {
            Shard s0 = _shards[0]!;
            BoundsBox? bb = Volatile.Read(ref s0.OuterBounds);
            if (bb is null || !bb.Value.Intersects(in bounds)) return 0;
            int token = s0.RwLock.EnterRead();
            try { return s0.Tree.Search(bounds, results); }
            finally { s0.RwLock.ExitRead(token); }
        }

        int found = 0;
        for (int i = 0; i < active; i++)
        {
            Shard shard = _shards[i]!;
            BoundsBox? bb = Volatile.Read(ref shard.OuterBounds);
            if (bb is null || !bb.Value.Intersects(in bounds)) continue;
            int token = shard.RwLock.EnterRead();
            try { found += shard.Tree.Search(bounds, results); }
            finally { shard.RwLock.ExitRead(token); }
        }
        return found;
    }

    private readonly struct UnlockedShardBatchRunner(Shard?[] shards, int active) : SearchBatchExecutor.ISearchRunner<Rectangle2D<TCoordinate>, T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int SearchOne(in Rectangle2D<TCoordinate> bounds, List<T> results)
        {
            int found = 0;
            for (int i = 0; i < active; i++)
            {
                Shard shard = shards[i]!;
                BoundsBox? bb = Volatile.Read(ref shard.OuterBounds);
                if (bb is null || !bb.Value.Intersects(in bounds)) continue;
                found += shard.Tree.Search(bounds, results);
            }
            return found;
        }
    }

    /// <summary>Appends matches for each query to its result list and writes the appended counts.</summary>
    /// <returns>The total number of matches appended across all queries.</returns>
    public long SearchBatch(ReadOnlySpan<Rectangle2D<TCoordinate>> queries, ReadOnlySpan<List<T>> results, Span<int> counts)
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
            return SearchBatchExecutor.Execute(new UnlockedShardBatchRunner(_shards, active), queries, results, counts);
        }
        finally
        {
            for (int i = active - 1; i >= 0; i--)
                _shards[i]!.RwLock.ExitRead(tokens[i]);
        }
    }

    /// <summary>Returns intersecting values in a new list.</summary>
    public List<T> Search(Rectangle2D<TCoordinate> bounds)
    {
        List<T> results = [];
        Search(bounds, results);
        return results;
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
                Volatile.Write(ref shard.OuterBounds, null);
            }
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
