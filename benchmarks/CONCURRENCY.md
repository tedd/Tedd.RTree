# Concurrency, multi-core & L3-adaptive scaling measurements

Measured 29 December 2026 on AMD Ryzen 9 5950X (16 physical / 32 logical cores, 2×32 MiB L3 CCDs), Windows 11, .NET 10.0.16 x64 Release, unpinned multi-core, Dynamic PGO enabled. Identical caller binary (`benchmarks/concurrency-scaling/Worker.cs`) swapped over `1.0.25` (`433228a`) and `Current` (`a1c7b5e`) across shuffled fresh processes. Every run verifies result counts/checksums against brute force before timing.

## Reproduce

```powershell
pwsh -NoProfile -File benchmarks/concurrency-scaling/locked.ps1 setup
pwsh -NoProfile -File benchmarks/concurrency-scaling/locked.ps1 build
pwsh -NoProfile -File benchmarks/concurrency-scaling/locked.ps1 measure
C:\Python314\python.exe benchmarks/concurrency-scaling/export-site.py
```

## Architecture

- **L3 cache domain discovery (`L3Topology`)**: Queries `GetLogicalProcessorInformationEx(RelationCache)` and `RelationProcessorCore` on Windows (intersected with process affinity) and `/sys/devices/system/cpu/cpu*/cache/index3/shared_cpu_list` on Linux.
- **Last-L3 confinement & 3-tier dynamic load adaptation (`AdaptiveShardExecutor`)**: Confines shard worker threads to the last L3 domain when `BitOperations.PopCount(mask) >= shardCount`, avoiding Core 0 DPCs and cross-CCD Infinity Fabric coherence bouncing. Automatically detects external host preemption across dispatch skew, end skew, and barrier waits, widening affinity and stepping worker count down under saturation with hysteresis recovery.
- **Sharded hybrid optimistic `ConcurrentRTree<T>` (`ScalableRwLock` + `BoxBlock4`)**: Hardware-adaptive spatial sharding (up to 16 shards), sharded location maps, an L1D-resident AoSoA AVX2 shard-bounds snapshot, and cache-line-isolated zero-write optimistic seqlock reads that eliminate cross-CCD cache-line invalidation on concurrent searches while removing reader-stripe scans on writes.
- **Parallel `BulkLoad` & work-stealing `SearchBatch` (`SearchBatchExecutor`)**: Multi-core fused 2D/3D Hilbert key quantization and radix sort for large bulk builds, plus zero-copy unmanaged query pinning and zero-allocation 16-query cache-line-aligned work-stealing `SearchBatch` with automatic sequential fallback for small batches or aliased output lists.

## Sustained concurrent readers and writers (2 s)

| Workload | 1.0.25 reads/s | Current reads/s | Read gain | 1.0.25 p99 | Current p99 | p99 gain | 1.0.25 writer ops/s | Current writer ops/s | Writer gain |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 4R+1W Point · Concurrent | 2,646,611 | **16,907,220** | **6.39×** | 50.8 µs | **4.20 µs** | **12.1×** | 54,991 | **274,969** | **5.00×** |
| 4R+1W Broad · Concurrent | 108,360 | **310,680** | **2.87×** | 175.6 µs | **63.8 µs** | **2.75×** | 42,354 | **277,122** | **6.54×** |
| 4R+1W Point · Snapshot | 20,662,460 | **35,842,531** | **1.73×** | 1.50 µs | **0.60 µs** | **2.50×** | 642,408 | **639,908** | **1.00×** |
| 4R+1W Broad · Snapshot | 961,424 | **2,430,747** | **2.53×** | 19.9 µs | **7.90 µs** | **2.52×** | 644,797 | **644,870** | **1.00×** |
| 12R+4W Point · Concurrent (100k) | 276 | **12,948,303** | **46,940×** | 798.47 ms | **9.95 µs** | **80,248×** | 224,150 | **1,031,079** | **4.60×** |
| 12R+4W Mixed · Concurrent (100k) | 156 | **3,375,334** | **21,651×** | 815.89 ms | **39.6 µs** | **20,603×** | 202,195 | **960,382** | **4.75×** |

## ConcurrentRTree read scaling (1 to 32 threads, 100,000 entries)

| Threads | 1.0.25 M queries/s | Current M queries/s | 1.0.25 batch (16,384 q) | Current batch (16,384 q) | Speedup |
|---:|---:|---:|---:|---:|---:|
| 1 | 1.87 | **4.69** | 8.748 ms | **3.491 ms** | **2.51×** |
| 4 | 4.86 | **16.26** | 3.372 ms | **1.008 ms** | **3.35×** |
| 8 | 6.14 | **32.41** | 2.667 ms | **505.4 µs** | **5.28×** |
| 16 | 4.27 | **65.13** | 3.840 ms | **251.6 µs** | **15.3×** |
| 32 | 4.16 | **105.43** | 3.935 ms | **155.4 µs** | **25.3×** |

## Multi-core parallel BulkLoad and SearchBatch (100,000 entries / 1,024 queries)

| Index | Operation | 1.0.25 | Current | Speedup | Allocation (1.0.25 → Current) |
|---|---|---:|---:|---:|---|
| RTree 2D double | BulkLoad / ReplaceAll (100k) | 5.528 ms | **0.836 ms** | **6.62×** | 4.81 MB → 3.92 MB |
| RTree 2D double | SearchBatch (1,024 queries) | 4.718 ms | **165.2 µs** | **28.6×** | 1 B → 0 B |
| PackedRTree 2D | BulkLoad / ReplaceAll (100k) | 2.532 ms | **0.738 ms** | **3.43×** | 3.64 MB → 3.54 MB |
| PackedRTree 2D | SearchBatch (1,024 queries) | 3.630 ms | **180.8 µs** | **20.1×** | 0 B → 0 B |
| SnapshotRTree 2D | BulkLoad / ReplaceAll (100k) | 2.589 ms | **0.803 ms** | **3.23×** | 3.64 MB → 3.54 MB |
| SnapshotRTree 2D | SearchBatch (1,024 queries) | 3.703 ms | **160.7 µs** | **23.0×** | 0 B → 0 B |
| RTree3D int | BulkLoad / ReplaceAll (100k) | 6.758 ms | **1.346 ms** | **5.02×** | 3.89 MB → 3.06 MB |
| RTree3D int | SearchBatch (1,024 queries) | 4.373 ms | **128.9 µs** | **33.9×** | 1 B → 0 B |
| RTree3D double | BulkLoad / ReplaceAll (100k) | 8.604 ms | **1.211 ms** | **7.11×** | 6.64 MB → 5.65 MB |
| RTree3D double | SearchBatch (1,024 queries) | 5.894 ms | **150.2 µs** | **39.2×** | 1 B → 0 B |

Raw process logs and per-round samples: [protocol](results/concurrency-scaling/protocol.json), [summary](results/concurrency-scaling/summary.json), [samples](results/concurrency-scaling/samples.json), [processes](results/concurrency-scaling/processes.json).
