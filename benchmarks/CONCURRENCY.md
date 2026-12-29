# Concurrency, multi-core & L3-adaptive scaling measurements

Measured 29 December 2026 on AMD Ryzen 9 5950X (16 physical / 32 logical cores, 2×32 MiB L3 CCDs), Windows 11, .NET 10.0.16 x64 Release, unpinned multi-core, Dynamic PGO enabled. Identical caller binary (`benchmarks/concurrency-scaling/Worker.cs`) swapped over `1.0.25` (`433228a`) and `Current` (`a21d92d`) across shuffled fresh processes. Every run verifies result counts/checksums against brute force before timing.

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
- **Parallel `BulkLoad` & work-stealing `SearchBatch` (`SearchBatchExecutor`)**: Multi-core fused Hilbert/Morton key quantization and radix sort for large bulk builds, plus zero-allocation 16-query cache-line-aligned work-stealing `SearchBatch` with automatic sequential fallback for small batches or aliased output lists.

## Sustained concurrent readers and writers (2 s)

| Workload | 1.0.25 reads/s | Current reads/s | Read gain | 1.0.25 p99 | Current p99 | p99 gain | 1.0.25 writer ops/s | Current writer ops/s | Writer gain |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 4R+1W Point · Concurrent | 2,395,576 | **19,178,972** | **8.01×** | 54.6 µs | **3.45 µs** | **15.8×** | 54,978 | **262,466** | **4.77×** |
| 4R+1W Broad · Concurrent | 111,378 | **459,628** | **4.13×** | 180.8 µs | **50.9 µs** | **3.55×** | 44,750 | **234,759** | **5.25×** |
| 4R+1W Point · Snapshot | 21,648,908 | **35,444,848** | **1.64×** | 1.55 µs | **0.70 µs** | **2.21×** | 639,932 | **639,927** | **1.00×** |
| 4R+1W Broad · Snapshot | 892,510 | **1,803,506** | **2.02×** | 22.5 µs | **9.25 µs** | **2.43×** | 621,174 | **642,380** | **1.03×** |
| 12R+4W Point · Concurrent (100k) | 248 | **13,119,486** | **52,922×** | 770.59 ms | **10.1 µs** | **76,676×** | 234,528 | **985,165** | **4.20×** |
| 12R+4W Mixed · Concurrent (100k) | 174 | **3,634,231** | **20,910×** | 948.95 ms | **29.9 µs** | **31,737×** | 229,552 | **934,240** | **4.07×** |

## ConcurrentRTree read scaling (1 to 32 threads, 100,000 entries)

| Threads | 1.0.25 M queries/s | Current M queries/s | 1.0.25 batch (16,384 q) | Current batch (16,384 q) | Speedup |
|---:|---:|---:|---:|---:|---:|
| 1 | 1.68 | **4.26** | 9.766 ms | **3.843 ms** | **2.54×** |
| 4 | 1.22 | **16.55** | 13.41 ms | **990.2 µs** | **13.5×** |
| 8 | 1.46 | **32.16** | 11.21 ms | **509.4 µs** | **22.0×** |
| 16 | 4.97 | **64.53** | 3.297 ms | **253.9 µs** | **13.0×** |
| 32 | 3.73 | **97.97** | 4.390 ms | **167.2 µs** | **26.3×** |

## Multi-core parallel BulkLoad and SearchBatch (100,000 entries / 1,024 queries)

| Index | Operation | 1.0.25 | Current | Speedup | Allocation (1.0.25 → Current) |
|---|---|---:|---:|---:|---|
| RTree 2D double | BulkLoad / ReplaceAll (100k) | 4.137 ms | **0.825 ms** | **5.02×** | 4.81 MB → 3.92 MB |
| RTree 2D double | SearchBatch (1,024 queries) | 4.209 ms | **211.8 µs** | **19.9×** | 1 B → 0 B |
| PackedRTree 2D | BulkLoad / ReplaceAll (100k) | 2.675 ms | **0.816 ms** | **3.28×** | 3.64 MB → 3.64 MB |
| PackedRTree 2D | SearchBatch (1,024 queries) | 3.273 ms | **248.9 µs** | **13.2×** | 0 B → 0 B |
| SnapshotRTree 2D | BulkLoad / ReplaceAll (100k) | 2.604 ms | **0.763 ms** | **3.41×** | 3.64 MB → 3.64 MB |
| SnapshotRTree 2D | SearchBatch (1,024 queries) | 3.729 ms | **218.0 µs** | **17.1×** | 1 B → 0 B |
| RTree3D int | BulkLoad / ReplaceAll (100k) | 6.184 ms | **1.070 ms** | **5.78×** | 3.89 MB → 3.06 MB |
| RTree3D int | SearchBatch (1,024 queries) | 4.928 ms | **202.4 µs** | **24.3×** | 1 B → 0 B |
| RTree3D double | BulkLoad / ReplaceAll (100k) | 9.614 ms | **0.972 ms** | **9.89×** | 6.64 MB → 5.65 MB |
| RTree3D double | SearchBatch (1,024 queries) | 5.961 ms | **232.1 µs** | **25.7×** | 1 B → 0 B |

Raw process logs and per-round samples: [protocol](results/concurrency-scaling/protocol.json), [summary](results/concurrency-scaling/summary.json), [samples](results/concurrency-scaling/samples.json), [processes](results/concurrency-scaling/processes.json).
