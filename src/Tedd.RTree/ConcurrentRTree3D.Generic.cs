using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>A thread-safe mutable 3D R-tree with immediately visible individual moves.</summary>
/// <remarks>
/// Values serve as stable, unique keys. Their equality and hash codes must not change while indexed.
/// Uses hardware-adaptive spatial sharding, sharded location maps, an immutable L1D-resident flat SoA
/// AVX2 shard-bounds snapshot, and cache-line-striped distributed reader-writer locks so concurrent
/// searches and independent mutations scale linearly.
/// </remarks>
public sealed class ConcurrentRTree3D<TCoordinate, T> : IDisposable, IReadOnlySpatialIndex<Box<TCoordinate>, T>
    where TCoordinate : struct, INumber<TCoordinate>
    where T : notnull
{
    // Immutable L1D-resident flat SoA snapshot of up to 16 shard outer bounds:
    // MinX[0..15], MaxX[0..15], MinY[0..15], MaxY[0..15], MinZ[0..15], MaxZ[0..15] (384 B for int/float, 768 B for double/long).
    private sealed class ShardBoundsSnapshot
    {
        public readonly TCoordinate[] Coords;
        public readonly uint ActiveMask;

        public ShardBoundsSnapshot(TCoordinate[] coords, uint activeMask)
        {
            Coords = coords;
            ActiveMask = activeMask;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Box<TCoordinate> ReadBounds(int slot)
        {
            ref TCoordinate c0 = ref MemoryMarshal.GetArrayDataReference(Coords);
            nuint s = (nuint)slot;
            return Box<TCoordinate>.CreateUnchecked(
                Unsafe.Add(ref c0, s),
                Unsafe.Add(ref c0, 32 + s),
                Unsafe.Add(ref c0, 64 + s),
                Unsafe.Add(ref c0, 16 + s),
                Unsafe.Add(ref c0, 48 + s),
                Unsafe.Add(ref c0, 80 + s));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void WriteBounds(TCoordinate[] coords, int slot, in Box<TCoordinate> b)
        {
            ref TCoordinate c0 = ref MemoryMarshal.GetArrayDataReference(coords);
            nuint s = (nuint)slot;
            Unsafe.Add(ref c0, s) = b.MinX;
            Unsafe.Add(ref c0, 16 + s) = b.MaxX;
            Unsafe.Add(ref c0, 32 + s) = b.MinY;
            Unsafe.Add(ref c0, 48 + s) = b.MaxY;
            Unsafe.Add(ref c0, 64 + s) = b.MinZ;
            Unsafe.Add(ref c0, 80 + s) = b.MaxZ;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint TestShards(in Box<TCoordinate> query, int activeCount)
        {
            uint activeMask = ActiveMask;
            if (activeMask == 0) return 0;

            ref TCoordinate c0 = ref MemoryMarshal.GetArrayDataReference(Coords);
            if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int))
            {
                Box<int> q = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in query));
                ref int ic0 = ref Unsafe.As<TCoordinate, int>(ref c0);
                var qMinX = Vector256.Create(q.MinX); var qMaxX = Vector256.Create(q.MaxX);
                var qMinY = Vector256.Create(q.MinY); var qMaxY = Vector256.Create(q.MaxY);
                var qMinZ = Vector256.Create(q.MinZ); var qMaxZ = Vector256.Create(q.MaxZ);
                var fail0 = Avx2.Or(Avx2.Or(
                    Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, 0), qMaxX), Avx2.CompareGreaterThan(qMinX, Vector256.LoadUnsafe(ref ic0, 16))),
                    Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, 32), qMaxY), Avx2.CompareGreaterThan(qMinY, Vector256.LoadUnsafe(ref ic0, 48)))),
                    Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, 64), qMaxZ), Avx2.CompareGreaterThan(qMinZ, Vector256.LoadUnsafe(ref ic0, 80))));
                uint m = (~(uint)Avx.MoveMask(fail0.AsSingle())) & 0xFFu;
                if (activeCount > 8)
                {
                    var fail1 = Avx2.Or(Avx2.Or(
                        Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, 8), qMaxX), Avx2.CompareGreaterThan(qMinX, Vector256.LoadUnsafe(ref ic0, 24))),
                        Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, 40), qMaxY), Avx2.CompareGreaterThan(qMinY, Vector256.LoadUnsafe(ref ic0, 56)))),
                        Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref ic0, 72), qMaxZ), Avx2.CompareGreaterThan(qMinZ, Vector256.LoadUnsafe(ref ic0, 88))));
                    m |= ((~(uint)Avx.MoveMask(fail1.AsSingle())) & 0xFFu) << 8;
                }
                return m & activeMask;
            }
            if (Avx.IsSupported && typeof(TCoordinate) == typeof(float))
            {
                Box<float> q = Unsafe.As<Box<TCoordinate>, Box<float>>(ref Unsafe.AsRef(in query));
                ref float fc0 = ref Unsafe.As<TCoordinate, float>(ref c0);
                var qMinX = Vector256.Create(q.MinX); var qMaxX = Vector256.Create(q.MaxX);
                var qMinY = Vector256.Create(q.MinY); var qMaxY = Vector256.Create(q.MaxY);
                var qMinZ = Vector256.Create(q.MinZ); var qMaxZ = Vector256.Create(q.MaxZ);
                var ok0 = Avx.And(Avx.And(
                    Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref fc0, 0), qMaxX), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref fc0, 16), qMinX)),
                    Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref fc0, 32), qMaxY), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref fc0, 48), qMinY))),
                    Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref fc0, 64), qMaxZ), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref fc0, 80), qMinZ)));
                uint m = (uint)Avx.MoveMask(ok0);
                if (activeCount > 8)
                {
                    var ok1 = Avx.And(Avx.And(
                        Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref fc0, 8), qMaxX), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref fc0, 24), qMinX)),
                        Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref fc0, 40), qMaxY), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref fc0, 56), qMinY))),
                        Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref fc0, 72), qMaxZ), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref fc0, 88), qMinZ)));
                    m |= (uint)Avx.MoveMask(ok1) << 8;
                }
                return m & activeMask;
            }
            if (Avx.IsSupported && typeof(TCoordinate) == typeof(double))
            {
                Box<double> q = Unsafe.As<Box<TCoordinate>, Box<double>>(ref Unsafe.AsRef(in query));
                ref double dc0 = ref Unsafe.As<TCoordinate, double>(ref c0);
                var qMinX = Vector256.Create(q.MinX); var qMaxX = Vector256.Create(q.MaxX);
                var qMinY = Vector256.Create(q.MinY); var qMaxY = Vector256.Create(q.MaxY);
                var qMinZ = Vector256.Create(q.MinZ); var qMaxZ = Vector256.Create(q.MaxZ);
                uint m = 0;
                for (nuint off = 0; off < (nuint)activeCount; off += 4)
                {
                    var ok = Avx.And(Avx.And(
                        Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref dc0, off), qMaxX), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref dc0, 16 + off), qMinX)),
                        Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref dc0, 32 + off), qMaxY), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref dc0, 48 + off), qMinY))),
                        Avx.And(Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref dc0, 64 + off), qMaxZ), Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref dc0, 80 + off), qMinZ)));
                    m |= (uint)Avx.MoveMask(ok) << (int)off;
                }
                return m & activeMask;
            }
            if (Avx2.IsSupported && typeof(TCoordinate) == typeof(long))
            {
                Box<long> q = Unsafe.As<Box<TCoordinate>, Box<long>>(ref Unsafe.AsRef(in query));
                ref long lc0 = ref Unsafe.As<TCoordinate, long>(ref c0);
                var qMinX = Vector256.Create(q.MinX); var qMaxX = Vector256.Create(q.MaxX);
                var qMinY = Vector256.Create(q.MinY); var qMaxY = Vector256.Create(q.MaxY);
                var qMinZ = Vector256.Create(q.MinZ); var qMaxZ = Vector256.Create(q.MaxZ);
                uint m = 0;
                for (nuint off = 0; off < (nuint)activeCount; off += 4)
                {
                    var fail = Avx2.Or(Avx2.Or(
                        Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref lc0, off), qMaxX), Avx2.CompareGreaterThan(qMinX, Vector256.LoadUnsafe(ref lc0, 16 + off))),
                        Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref lc0, 32 + off), qMaxY), Avx2.CompareGreaterThan(qMinY, Vector256.LoadUnsafe(ref lc0, 48 + off)))),
                        Avx2.Or(Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref lc0, 64 + off), qMaxZ), Avx2.CompareGreaterThan(qMinZ, Vector256.LoadUnsafe(ref lc0, 80 + off))));
                    m |= ((~(uint)Avx.MoveMask(fail.AsDouble())) & 0xFu) << (int)off;
                }
                return m & activeMask;
            }

            uint sm = 0;
            uint rem = activeMask;
            while (rem != 0)
            {
                int s = BitOperations.TrailingZeroCount(rem);
                rem &= rem - 1;
                if (ReadBounds(s).Intersects(in query))
                    sm |= 1u << s;
            }
            return sm;
        }
    }

    private struct ItemLocation(int shard, Box<TCoordinate> bounds)
    {
        public int Shard = shard;
        public Box<TCoordinate> Bounds = bounds;
    }

    private sealed class LocationStripe
    {
        public readonly Lock Gate = new();
        public Dictionary<T, ItemLocation> Map = [];
    }

    private sealed class Shard(int maxEntries, int lockStripes)
    {
        public readonly ScalableRwLock RwLock = new(lockStripes);
        public RTree3D<TCoordinate, T> Tree = new(maxEntries);
        public Box<TCoordinate> OuterBounds;
        public bool HasBounds;
        public int ItemCount;
    }

    private readonly int _maxEntries;
    private readonly int _maxShards;
    private readonly int _lockStripesPerShard;
    private readonly Shard?[] _shards;
    private readonly LocationStripe[] _locStripes;
    private readonly int _locMask;
    private readonly Lock _expandGate = new();
    private readonly Lock _boundsPublishLock = new();
    private ShardBoundsSnapshot? _shardBoundsSnapshot;
    private int _activeShards;
    private int _count;

    /// <param name="maxEntries">Maximum entries per node, from 4 to 128.</param>
    public ConcurrentRTree3D(int maxEntries = 16)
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ExpandAndPublishShardBounds(Shard shard, int shardIdx, in Box<TCoordinate> bounds)
    {
        Box<TCoordinate> nextOuter = shard.HasBounds ? Box<TCoordinate>.Union(shard.OuterBounds, bounds) : bounds;
        shard.OuterBounds = nextOuter;
        shard.HasBounds = true;

        lock (_boundsPublishLock)
        {
            ShardBoundsSnapshot? cur = _shardBoundsSnapshot;
            var nextCoords = new TCoordinate[96];
            uint nextMask = 1u << shardIdx;
            if (cur is not null)
            {
                Array.Copy(cur.Coords, nextCoords, 96);
                nextMask |= cur.ActiveMask;
            }
            ShardBoundsSnapshot.WriteBounds(nextCoords, shardIdx, in nextOuter);
            Volatile.Write(ref _shardBoundsSnapshot, new ShardBoundsSnapshot(nextCoords, nextMask));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ClearShardBounds(Shard shard, int shardIdx)
    {
        shard.HasBounds = false;
        shard.OuterBounds = default;

        lock (_boundsPublishLock)
        {
            ShardBoundsSnapshot? cur = _shardBoundsSnapshot;
            if (cur is null) return;
            uint nextMask = cur.ActiveMask & ~(1u << shardIdx);
            if (nextMask == 0)
            {
                Volatile.Write(ref _shardBoundsSnapshot, null);
                return;
            }
            var nextCoords = new TCoordinate[96];
            Array.Copy(cur.Coords, nextCoords, 96);
            Volatile.Write(ref _shardBoundsSnapshot, new ShardBoundsSnapshot(nextCoords, nextMask));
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
        SpatialEntry3D<TCoordinate, T>[][] shardInputs,
        int maxEntries) : AdaptiveShardExecutor.IWaveJob
    {
        public readonly Box<TCoordinate>[] ShardBounds = new Box<TCoordinate>[shards.Length];

        public void Execute(int workerId, int workerCount)
        {
            int total = shards.Length;
            for (int s = workerId; s < total; s += workerCount)
            {
                SpatialEntry3D<TCoordinate, T>[] slice = shardInputs[s];
                RTree3D<TCoordinate, T> next = new(maxEntries);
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
    public void BulkLoad(IReadOnlyList<SpatialEntry3D<TCoordinate, T>> items)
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

                Box<TCoordinate> extent = items[0].Bounds;
                for (int i = 0; i < itemCount; i++)
                {
                    SpatialEntry3D<TCoordinate, T> entry = items[i];
                    ArgumentNullException.ThrowIfNull(entry.Item);
                    int hash = EqualityComparer<T>.Default.GetHashCode(entry.Item);
                    int ls = (hash ^ (hash >>> 16)) & _locMask;
                    if (!locCopies[ls].TryAdd(entry.Item, new ItemLocation(0, entry.Bounds)))
                        throw new ArgumentException("Bulk loading requires unique values.", nameof(items));
                    extent = Box<TCoordinate>.Union(extent, entry.Bounds);
                }

                RTree3D<TCoordinate, T> next = new(_maxEntries);
                next.BulkLoad(items);
                _shards[0]!.Tree = next;
                _shards[0]!.ItemCount = itemCount;
                _shards[0]!.OuterBounds = extent;
                _shards[0]!.HasBounds = true;

                var coords0 = new TCoordinate[96];
                ShardBoundsSnapshot.WriteBounds(coords0, 0, in extent);
                Volatile.Write(ref _shardBoundsSnapshot, new ShardBoundsSnapshot(coords0, 1u));

                for (int i = 0; i < _locStripes.Length; i++) _locStripes[i].Map = locCopies[i];
                Volatile.Write(ref _count, itemCount);
                return;
            }

            SpatialEntry3D<TCoordinate, T>[] source = items as SpatialEntry3D<TCoordinate, T>[] ?? CopyToArray(items);
            int[] rentedOrder = ArrayPool<int>.Shared.Rent(itemCount);
            uint[] rentedKeys = ArrayPool<uint>.Shared.Rent(itemCount);
            int[] rentedScratch = ArrayPool<int>.Shared.Rent(itemCount);
            try
            {
                Span<int> order = rentedOrder.AsSpan(0, itemCount);
                Span<uint> keys = rentedKeys.AsSpan(0, itemCount);
                Box<TCoordinate> extent = SpatialKeyEncoding.UnionAll3D<TCoordinate, T>(source);
                SpatialKeyEncoding.FillKeys3D<TCoordinate, T>(source, keys, in extent);
                if (itemCount < 2048)
                {
                    for (int i = 0; i < itemCount; i++) order[i] = i;
                    keys.Sort(order);
                }
                else HilbertOrder.SortIndices(keys, order, rentedScratch.AsSpan(0, itemCount));

                var locCopies = new Dictionary<T, ItemLocation>[_locStripes.Length];
                int perLocEst = Math.Max(16, (itemCount / locCopies.Length) + 8);
                for (int i = 0; i < locCopies.Length; i++) locCopies[i] = new Dictionary<T, ItemLocation>(perLocEst);

                var shardInputs = new SpatialEntry3D<TCoordinate, T>[targetShards][];
                var activeShardsArr = new Shard[targetShards];
                for (int s = 0; s < targetShards; s++)
                {
                    activeShardsArr[s] = _shards[s]!;
                    int start = (int)((long)s * itemCount / targetShards);
                    int end = (int)((long)(s + 1) * itemCount / targetShards);
                    int len = end - start;
                    var slice = new SpatialEntry3D<TCoordinate, T>[len];
                    for (int j = 0; j < len; j++)
                    {
                        SpatialEntry3D<TCoordinate, T> entry = source[order[start + j]];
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

                var snapCoords = new TCoordinate[96];
                uint snapMask = 0;
                for (int s = 0; s < targetShards; s++)
                {
                    if (shardInputs[s].Length > 0)
                    {
                        activeShardsArr[s].OuterBounds = job.ShardBounds[s];
                        activeShardsArr[s].HasBounds = true;
                        ShardBoundsSnapshot.WriteBounds(snapCoords, s, in job.ShardBounds[s]);
                        snapMask |= 1u << s;
                    }
                    else
                    {
                        activeShardsArr[s].OuterBounds = default;
                        activeShardsArr[s].HasBounds = false;
                    }
                }
                Volatile.Write(ref _shardBoundsSnapshot, snapMask != 0 ? new ShardBoundsSnapshot(snapCoords, snapMask) : null);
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

    private static SpatialEntry3D<TCoordinate, T>[] CopyToArray(IReadOnlyList<SpatialEntry3D<TCoordinate, T>> items)
    {
        var arr = new SpatialEntry3D<TCoordinate, T>[items.Count];
        for (int i = 0; i < arr.Length; i++) arr[i] = items[i];
        return arr;
    }

    private int ChooseShardForInsert(in Box<TCoordinate> bounds)
    {
        int active = Volatile.Read(ref _activeShards);
        if (active == 1) return 0;

        ShardBoundsSnapshot? snap = Volatile.Read(ref _shardBoundsSnapshot);
        uint activeMask = snap?.ActiveMask ?? 0u;
        uint empty = ((1u << active) - 1u) & ~activeMask;
        if (empty != 0)
            return BitOperations.TrailingZeroCount(empty);

        int best = 0;
        SpatialMeasure<TCoordinate> bestEnlargement = SpatialMeasure<TCoordinate>.PositiveInfinity;
        SpatialMeasure<TCoordinate> bestArea = SpatialMeasure<TCoordinate>.PositiveInfinity;
        for (int i = 0; i < active; i++)
        {
            Box<TCoordinate> cur = snap!.ReadBounds(i);
            SpatialMeasure<TCoordinate> area = cur.Area;
            SpatialMeasure<TCoordinate> unionArea = Box<TCoordinate>.Union(cur, bounds).Area;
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
    public bool Add(Box<TCoordinate> bounds, T item)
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
                if (!shard.HasBounds || !shard.OuterBounds.Contains(bounds))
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
    public bool Move(T item, Box<TCoordinate> newBounds)
    {
        ArgumentNullException.ThrowIfNull(item);
        LocationStripe locStripe = GetLocationStripe(item);
        lock (locStripe.Gate)
        {
            ref ItemLocation slot = ref CollectionsMarshal.GetValueRefOrNullRef(locStripe.Map, item);
            if (Unsafe.IsNullRef(ref slot)) return false;

            Box<TCoordinate> oldBounds = slot.Bounds;
            if (oldBounds == newBounds) return true;

            int shardIdx = slot.Shard;
            Shard shard = _shards[shardIdx]!;
            shard.RwLock.EnterWrite();
            try
            {
                if (!shard.HasBounds || !shard.OuterBounds.Contains(newBounds))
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
    public int Search(Box<TCoordinate> bounds, List<T> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        ShardBoundsSnapshot? snap = Volatile.Read(ref _shardBoundsSnapshot);
        if (snap is null) return 0;

        int active = Volatile.Read(ref _activeShards);
        if (active == 1)
        {
            if ((snap.ActiveMask & 1u) == 0 || !snap.ReadBounds(0).Intersects(in bounds)) return 0;
            return SearchShard(_shards[0]!, in bounds, results);
        }

        uint mask = snap.TestShards(in bounds, active);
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
    private static int SearchShard(Shard shard, in Box<TCoordinate> bounds, List<T> results)
    {
        if (shard.RwLock.TryBeginOptimisticRead(out long seq))
        {
            int mark = results.Count;
            RTree3D<TCoordinate, T> tree = Volatile.Read(ref shard.Tree);
            if (tree.TrySearchOptimistic16(in bounds, results, out int optCount) &&
                shard.RwLock.ValidateOptimisticRead(seq))
                return optCount;
            RollbackResults(results, mark);
        }
        return SearchShardRetryOrSlow(shard, in bounds, results);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SearchShardRetryOrSlow(Shard shard, in Box<TCoordinate> bounds, List<T> results)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            for (int s = 0; s < 16; s++)
            {
                if (shard.RwLock.TryBeginOptimisticRead(out long seq))
                {
                    int mark = results.Count;
                    RTree3D<TCoordinate, T> tree = Volatile.Read(ref shard.Tree);
                    if (tree.TrySearchOptimistic16(in bounds, results, out int optCount))
                    {
                        if (shard.RwLock.ValidateOptimisticRead(seq))
                            return optCount;
                        RollbackResults(results, mark);
                        break;
                    }
                    RollbackResults(results, mark);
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
    private static int SearchShardSlow(Shard shard, in Box<TCoordinate> bounds, List<T> results)
    {
        int token = shard.RwLock.EnterRead();
        try { return shard.Tree.Search(bounds, results); }
        finally { shard.RwLock.ExitRead(token); }
    }

    private readonly struct UnlockedShardBatchRunner(Shard?[] shards, ShardBoundsSnapshot? snap, int active) : SearchBatchExecutor.ISearchRunner<Box<TCoordinate>, T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int SearchOne(in Box<TCoordinate> bounds, List<T> results)
        {
            if (snap is null) return 0;
            uint mask = snap.TestShards(in bounds, active);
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
    public long SearchBatch(ReadOnlySpan<Box<TCoordinate>> queries, ReadOnlySpan<List<T>> results, Span<int> counts)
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
            ShardBoundsSnapshot? snap = Volatile.Read(ref _shardBoundsSnapshot);
            return SearchBatchExecutor.Execute(new UnlockedShardBatchRunner(_shards, snap, active), queries, results, counts);
        }
        finally
        {
            for (int i = active - 1; i >= 0; i--)
                _shards[i]!.RwLock.ExitRead(tokens[i]);
        }
    }

    /// <summary>Returns intersecting values in a new list.</summary>
    public List<T> Search(Box<TCoordinate> bounds)
    {
        List<T> results = [];
        Search(bounds, results);
        return results;
    }

    /// <summary>Returns whether any indexed entry intersects <paramref name="bounds"/> without allocating a result list.</summary>
    public bool AnyIntersects(Box<TCoordinate> bounds)
    {
        ShardBoundsSnapshot? snap = Volatile.Read(ref _shardBoundsSnapshot);
        if (snap is null) return false;
        uint mask = snap.TestShards(in bounds, Volatile.Read(ref _activeShards));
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
    public int CountIntersections(Box<TCoordinate> bounds)
    {
        ShardBoundsSnapshot? snap = Volatile.Read(ref _shardBoundsSnapshot);
        if (snap is null) return 0;
        uint mask = snap.TestShards(in bounds, Volatile.Read(ref _activeShards));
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
    public int Search<TVisitor>(Box<TCoordinate> bounds, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor<T>
    {
        ShardBoundsSnapshot? snap = Volatile.Read(ref _shardBoundsSnapshot);
        if (snap is null) return 0;
        uint mask = snap.TestShards(in bounds, Volatile.Read(ref _activeShards));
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
            Volatile.Write(ref _shardBoundsSnapshot, null);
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
