# Tedd.RTree

A .NET 10 spatial index library with mutable 2D and 3D R-trees and an immutable packed 2D index. It indexes axis-aligned rectangles or boxes and returns items whose bounds intersect a query. Boundary contact counts as intersection.

In the [published C# spatial comparison](benchmarks/CSHARP-CHARTS.md) (29 December 2026, .NET 10.0.16, Ryzen 9 5950X, single-CPU affinity), Tedd.RTree had the fastest measured median for both bulk construction and 64 intersection queries across all six tested 2D `double` fixtures (1,000 to 100,000 entries, uniform and clustered): for 100,000 uniform 2D rectangles, single-core bulk loading takes **2.864 ms** (34.91 M entries/s, **2.38×** faster than Rust `geo-index`, **57×** faster than RBush) and 64 queries take **668.10 µs** (**1.82×** faster than Rust `static_aabb2d_index`, **47×** faster than RBush). In the [interleaved 2D/3D comparison](benchmarks/GENERIC-PACKED.md) against version 1.0.12 on 100,000 uniform 3D `double` boxes (single-core), bulk loading takes **5.333 ms** (2.93× faster), 64 queries take **456.03 µs** (1.99× faster), and 1,000 updates take **14.761 ms** (1.84× faster); 2D/3D `int` update batches are **11.0×–15.1× faster**. On full multi-core hardware ([concurrency & L3 scaling](benchmarks/CONCURRENCY.md)), L3-cache-domain-aware parallel `BulkLoad` builds 100,000 2D rectangles in **0.825 ms** (5.02× vs 1.0.25) and 100,000 3D `double` boxes in **0.972 ms** (9.89×), parallel `SearchBatch` runs 1,024 queries **13.2×–25.7× faster** with 0 B allocation, and sharded optimistic `ConcurrentRTree` scales linearly to **98.0 M queries/s** at 32 threads (**26.3×**) and **13.12 M reads/s** under sustained 12R+4W contention. These results describe those specific workloads, not every query size or API variant. The trees use flat AoSoA/SoA AVX2 SIMD node arenas, branch-level containment hoisting, L3-topology-aware dynamic load adaptation, vectorized Hilbert/Morton ordering, radix sort, least-enlargement insertion with quadratic node splits, and in-place local-move updates. Caller-owned result lists and reusable bulk-load workspaces reduce repeated allocation.

[Documentation, examples, and benchmark comparison](https://tedd.no/Tedd.RTree/).

Install from [NuGet](https://www.nuget.org/packages/Tedd.RTree) in a .NET 10 project:

```powershell
dotnet add package Tedd.RTree
```

```csharp
using Tedd.RTree;

var tree = new RTree<string>(maxEntries: 16);
tree.Insert(new Rectangle(0, 0, 10, 10), "A");

var results = new List<string>();
int added = tree.Search(new Rectangle(5, 5, 20, 20), results);

var packed = new RTree<string>();
packed.BulkLoad(new[]
{
    new SpatialEntry<string>(new Rectangle(0, 0, 10, 10), "A"),
    new SpatialEntry<string>(new Rectangle(20, 20, 30, 30), "B")
});
```

`Search` appends to the supplied list and returns the number appended. `Search(bounds)` creates and returns a list. Result order is unspecified. Entries may have duplicate bounds or values. Coordinates must be finite and ordered. `Clear` discards the index. `BulkLoad` uses Hilbert ordering and bottom-up packing on an empty tree; later individual inserts, removals, and moves are supported. `Remove(bounds, item)` removes one matching entry; `Update(oldBounds, item, newBounds)` moves one matching entry. Concurrent searches on an unchanged tree are safe when each search uses its own result list. Mutation during a search is not safe.

## Immutable indexes

Use `PackedRTree<T>` for a batch of 2D `Rectangle` bounds that remains unchanged. Its constructor copies entries into owned storage. Input arrays and an optional `BulkLoadWorkspace` can be reused after construction. Concurrent searches require separate result lists.

```csharp
SpatialEntry<string>[] entries =
[
    new(new Rectangle(0, 0, 10, 10), "A"),
    new(new Rectangle(20, 20, 30, 30), "B")
];
IReadOnlySpatialIndex<Rectangle, string> index = new PackedRTree<string>(entries);
List<string> matches = index.Search(new Rectangle(5, 5, 25, 25));
```

`IReadOnlySpatialIndex<TBounds, T>` shares `Count`, `Search`, and `SearchBatch` across the packed, mutable, snapshot, and concurrent indexes. `IMutableSpatialIndex<TBounds, T>` adds `Insert`, `Remove`, `Update`, and `Clear` on the plain mutable trees. A read-only interface does not make a mutable implementation immutable or synchronize access. Use `RTree<T>` for individual changes; use the coordinate-generic trees for other coordinate types or 3D bounds.

## Batch searches

`SearchBatch` accepts query bounds, one caller-owned result list per query, and a count buffer with at least one slot per query. It appends matches to each list, writes the number appended for each query, and returns the total as a `long`. Existing list contents and unused count slots are preserved. Empty batches return zero. Invalid buffer lengths or null result lists are rejected before output is changed.

```csharp
Rectangle[] queries = [new(0, 0, 10, 10), new(20, 20, 30, 30)];
List<string>[] matches = [new(), new()];
int[] counts = new int[queries.Length];
long total = packed.SearchBatch(queries, matches, counts);
```

The same method is available on the coordinate-generic 2D and 3D trees and their concurrent and snapshot variants. Large batches with distinct result lists parallelize automatically across L3-topology-aware worker pools with 0 B steady-state allocation, falling back to sequential execution for small batches or aliased output lists. A snapshot batch uses one published tree for every query, even during replacement. Clear the result lists before reusing them when only the latest matches are needed. Concurrent batches must own separate output storage, and query inputs must remain unchanged while a batch runs. `BulkLoad` handles initial batch construction; `ReplaceAll` handles complete batch replacement on snapshot indexes.

## Coordinate types and 3D bounds

The original `Rectangle`, `RTree<T>`, `SnapshotRTree<T>`, and `ConcurrentRTree<T>` APIs remain available for two-dimensional `double` coordinates. The coordinate-generic 2D APIs use `Rectangle2D<TCoordinate>`, `RTree2D<TCoordinate, T>`, `SnapshotRTree2D<TCoordinate, T>`, and `ConcurrentRTree2D<TCoordinate, T>`. The corresponding 3D APIs use `Box<TCoordinate>`, `RTree3D<TCoordinate, T>`, `SnapshotRTree3D<TCoordinate, T>`, and `ConcurrentRTree3D<TCoordinate, T>`. Bulk loading accepts `SpatialEntry2D<TCoordinate, T>` in 2D and `SpatialEntry3D<TCoordinate, T>` in 3D. Both dimensions accept a `BulkLoadWorkspace` for reusable sorting scratch.

```csharp
var voxels = new RTree3D<int, int>();
voxels.Insert(new Box<int>(10, 20, 30, 10, 20, 30), item: 42);
List<int> atVoxel = voxels.Search(new Box<int>(10, 20, 30, 10, 20, 30));

var largeWorld = new RTree3D<long, string>();
largeWorld.Insert(new Box<long>(9_007_199_254_740_993, 0, 0,
                               9_007_199_254_740_993, 0, 0), "origin");
```

Bounds include their edges and faces. Represent a single voxel position with equal minimum and maximum coordinates, as above. Unit boxes specified as `[x, x + 1]` touch their neighbors and therefore intersect under this API. `int` and `long` bounds and search comparisons retain exact integer precision; insertion and split metrics use an allocation-free `Int128` fast path with `BigInteger` fallback for overflow-safe area and volume calculations. Bulk loading subtracts integer origins in `Int128`, then quantizes centers into spatial keys for grouping. Quantization does not alter stored bounds or match results. `float` and `double` use floating-point selection metrics. Measure the intended build-to-query ratio before selecting a coordinate type for speed alone.

For repeated bulk builds from a `SpatialEntry<int>[] entries` batch, a caller can reuse sorting scratch without changing result semantics:

```csharp
var workspace = new BulkLoadWorkspace(capacity: entries.Length);
var tree = new RTree<int>();
tree.BulkLoad(entries, workspace);
```

All coordinate types and both dimensions share three primitive workspace arrays, retaining approximately 12 bytes per reserved entry, excluding array headers. Do not use one workspace concurrently for multiple builds. It reduces repeated allocation. A caller-owned result list can likewise be reused across searches with `Search(bounds, results)`.

## Concurrent access

For regular updates to most entries, publish a complete batch of current positions. Each search uses one complete version while the next tree is built:

```csharp
var index = new SnapshotRTree<int>();
index.ReplaceAll(new[]
{
    new SpatialEntry<int>(new Rectangle(0, 0, 10, 10), 42)
});
List<int> matches = index.Search(new Rectangle(5, 5, 6, 6));
```

When each move must be visible immediately, use stable, unique values as keys:

```csharp
using var index = new ConcurrentRTree<int>();
index.Add(new Rectangle(0, 0, 10, 10), 42);
index.Move(42, new Rectangle(20, 20, 30, 30));
```

`ConcurrentRTree<T>` uses hardware-adaptive spatial sharding, an L1D-resident AoSoA AVX2 shard-bounds snapshot, and cache-line-isolated zero-write optimistic seqlock reads (`ScalableRwLock`) so concurrent searches scale across cores and CCDs without atomic cache-line bouncing while keeping individual moves immediately visible. The two APIs have distinct visibility contracts. Every concurrent search needs its own result list. See [concurrency & L3 scaling measurements](https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/CONCURRENCY.md).

## Build and validation

```powershell
dotnet build Tedd.RTree.sln -c Release
dotnet run --project tests/Tedd.RTree.Tests/Tedd.RTree.Tests.csproj -c Release
```

The differential test compares searches with a linear scan across several node capacities, randomized insertion sequences, duplicate rectangles, edge contacts, and clearing/reuse.

## Benchmarks

Measured 29 December 2026 on Ryzen 9 5950X (16P/32L, 2×32 MiB L3), Windows 11, .NET 10.0.16 (Release x64, node capacity 16, fresh interleaved processes, every returned ID validated against brute force):

### Single-core comparisons (1-CPU affinity, apples-to-apples with single-threaded baselines)

| Workload (100,000 uniform entries) | Operation | Tedd.RTree (Current) | Reference | Speedup |
|---|---|---:|---:|---:|
| 2D `double` (`RTree<int>`) | Bulk load | **2.864 ms** | 163.409 ms (RBush 4.0.0) / 6.817 ms (geo-index Rust) | 57.1× / 2.38× |
| 2D `double` (`RTree<int>`) | 64 queries | **668.10 µs** | 31,415.56 µs (RBush 4.0.0) / 1,216.34 µs (static_aabb2d Rust) | 47.0× / 1.82× |
| 3D `double` (`RTree3D<double, int>`) | Bulk load | **5.333 ms** | 15.602 ms (v1.0.12) | 2.93× |
| 3D `double` (`RTree3D<double, int>`) | 64 queries | **456.03 µs** | 907.61 µs (v1.0.12) | 1.99× |
| 3D `double` (`RTree3D<double, int>`) | 1,000 updates | **14.761 ms** | 27.133 ms (v1.0.12) | 1.84× |
| 3D `int` (`RTree3D<int, int>`) | 1,000 updates | **6.931 ms** | 104.523 ms (v1.0.12) | 15.08× |
| 2D `int` (`RTree2D<int, int>`) | 1,000 updates | **11.392 ms** | 125.425 ms (v1.0.12) | 11.01× |

### Multi-core L3-aware & concurrency scaling (unpinned, vs v1.0.25)

| Workload | Operation | v1.0.25 | Current | Speedup |
|---|---|---:|---:|---:|
| `RTree<int>` (2D `double`, 100k) | Parallel `BulkLoad` | 4.137 ms | **0.825 ms** | 5.02× |
| `RTree<int>` (2D `double`, 100k) | Parallel `SearchBatch` (1,024 q) | 4.209 ms | **211.8 µs** (0 B) | 19.9× |
| `RTree3D<double, int>` (100k) | Parallel `BulkLoad` | 9.614 ms | **0.972 ms** | 9.89× |
| `RTree3D<double, int>` (100k) | Parallel `SearchBatch` (1,024 q) | 5.961 ms | **232.1 µs** (0 B) | 25.7× |
| `ConcurrentRTree<int>` (100k) | 32-thread concurrent reads | 3.73 M/s | **97.97 M/s** | 26.3× |
| `ConcurrentRTree<int>` (10k, 4R+1W) | Sustained point reads + moves | 2.40M/s (p99 54.6 µs) | **19.18M/s** (p99 **3.45 µs**) | 8.01× / 15.8× p99 |
| `ConcurrentRTree<int>` (100k, 12R+4W) | Sustained point reads + moves | 248/s (p99 771 ms) | **13.12M/s** (p99 **10.1 µs**) | 52,922× / 76,676× p99 |

The [C# 2D chart comparison](https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/CSHARP-CHARTS.md) and [generic 2D/3D API comparison](https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/GENERIC-PACKED.md) report construction, search, allocation, and mutation measurements for `int`, `long`, `float`, and `double`, including snapshot and concurrent APIs. The [cross-language comparison](https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/MUTABLE-PACKED.md) covers the original 2D `double` API and Rust competitors.

```powershell
dotnet run --project benchmarks/Tedd.RTree.Benchmarks/Tedd.RTree.Benchmarks.csproj -c Release -- --validate-packages
dotnet run --project benchmarks/Tedd.RTree.Benchmarks/Tedd.RTree.Benchmarks.csproj -c Release -- --filter '*PackageComparisonBenchmarks*'
```

The package comparison measures construction and 64 intersection queries with [RBush 4.0.0](https://www.nuget.org/packages/RBush/4.0.0), [NetTopologySuite STRtree 2.6.0](https://www.nuget.org/packages/NetTopologySuite/2.6.0), [RTree 1.1.0](https://www.nuget.org/packages/RTree/1.1.0), and [Enyim.Collections.RTree 1.0.5](https://www.nuget.org/packages/Enyim.Collections.RTree/1.0.5). Fixed-seed fixtures contain 1,000 or 10,000 rectangles, in uniform or clustered placements. Integer-valued geometry remains exact across the packages' integer, float, and double APIs. Query widths are 0, 20, 200, and 1,000 units. Each package uses its allocating result API. Setup verifies every result ID against a brute-force scan; CI also validates empty indexes, duplicate bounds, edge contacts, negative coordinates, and insertion order. Geometry and adapter preparation are outside timing. Builds include native bulk loading or incremental insertion and STRtree's explicit `Build`.

The [package comparison record](https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/PACKAGE-COMPARISON.md) includes timings, allocation, package limitations, and a reproducible result-set failure in SharpTrees 1.0.6. Enyim and SharpTrees target .NET Framework and produce compatibility warnings; the runtime checks establish only the tested behavior on .NET 10. Enyim's published binary has optimizations disabled and is measured as distributed. `SpatialBenchmarks` provides separate incremental, bulk, and reused-list measurements for Tedd.RTree, RBush, and STRtree.

STRtree is a packed, query-focused index that stops accepting inserts after build. Its construction and query results should be interpreted together for read-heavy use; it is not interchangeable with a mutable tree.

Local measurements, optimization decisions, and raw exports are in [the performance record](https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/PERFORMANCE.md).

Follow-up tests of caller-owned scratch, query caching, SIMD scans, and bitmap compaction are in [the hypothesis record](https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/HYPOTHESES.md).
