# Generic 2D and 3D performance

Measured 29 December 2026: current source `a21d92d` against packed source `79a5dd2` (NuGet 1.0.12) in fresh matched processes. The implementation uses Hilbert ordering in 2D, three-axis Morton ordering in 3D, radix sorting, flat SIMD node arenas, and branch-level containment hoisting. Split/subtree metrics are reused; bounded integer products are exact, with BigInteger fallback for large extents. Individual updates retain remove/reinsert semantics with in-place fast paths and identical traversal fingerprints.

The 40 mutable configurations have current/1.0.12 update-time ratios of 0.066–1.309. Private bounds-union constructors are selectively inlined after generated-code inspection. These are complete 1,000-move batches, not individual latency percentiles. Construction, pre-update queries, post-update queries, allocation and every process range remain visible in the complete CSV and guardrail audit.

## Construction and queries

| API | Coordinates | Entries | Distribution | 1.0.12 build ms | Current build ms | 1.0.12 queries µs | Current queries µs |
|---|---|---:|---|---:|---:|---:|---:|
| 2D plain | double | 10,000 | clustered | 0.835 | 0.555 | 121.38 | 81.26 |
| 2D concurrent | double | 10,000 | uniform | 1.584 | 2.223 | 117.00 | 97.48 |
| 2D plain | double | 10,000 | uniform | 0.806 | 0.605 | 119.51 | 96.12 |
| 2D snapshot | double | 10,000 | uniform | 0.756 | 0.561 | 127.31 | 93.64 |
| 2D plain | double | 100,000 | clustered | 9.802 | 3.762 | 951.93 | 814.03 |
| 2D plain | double | 100,000 | uniform | 11.429 | 2.824 | 1047.73 | 677.17 |
| 2D plain | float | 10,000 | clustered | 0.691 | 0.357 | 116.27 | 80.09 |
| 2D concurrent | float | 10,000 | uniform | 1.973 | 1.539 | 121.02 | 90.35 |
| 2D plain | float | 10,000 | uniform | 0.731 | 0.331 | 160.37 | 84.35 |
| 2D snapshot | float | 10,000 | uniform | 0.645 | 0.324 | 114.15 | 86.15 |
| 2D plain | float | 100,000 | clustered | 9.098 | 3.600 | 953.23 | 559.66 |
| 2D plain | float | 100,000 | uniform | 9.797 | 2.977 | 1092.80 | 672.91 |
| 2D plain | int | 10,000 | clustered | 0.772 | 0.322 | 101.60 | 68.78 |
| 2D concurrent | int | 10,000 | uniform | 1.963 | 1.560 | 121.82 | 76.71 |
| 2D plain | int | 10,000 | uniform | 0.784 | 0.354 | 116.03 | 86.21 |
| 2D snapshot | int | 10,000 | uniform | 0.798 | 0.359 | 111.20 | 88.18 |
| 2D plain | int | 100,000 | clustered | 10.756 | 2.826 | 958.84 | 556.36 |
| 2D plain | int | 100,000 | uniform | 9.687 | 3.466 | 1019.12 | 666.48 |
| 2D plain | long | 10,000 | clustered | 0.781 | 0.671 | 105.59 | 75.07 |
| 2D concurrent | long | 10,000 | uniform | 1.589 | 2.190 | 122.23 | 98.82 |
| 2D plain | long | 10,000 | uniform | 0.821 | 0.896 | 93.27 | 115.63 |
| 2D snapshot | long | 10,000 | uniform | 0.883 | 0.963 | 113.78 | 102.03 |
| 2D plain | long | 100,000 | clustered | 11.512 | 6.681 | 955.41 | 513.03 |
| 2D plain | long | 100,000 | uniform | 11.789 | 5.870 | 1150.41 | 584.04 |
| 3D plain | double | 10,000 | clustered | 1.014 | 0.724 | 99.78 | 71.06 |
| 3D concurrent | double | 10,000 | uniform | 2.231 | 2.646 | 137.09 | 105.41 |
| 3D plain | double | 10,000 | uniform | 0.887 | 0.692 | 153.33 | 101.32 |
| 3D snapshot | double | 10,000 | uniform | 1.055 | 0.738 | 183.10 | 110.45 |
| 3D plain | double | 100,000 | clustered | 14.444 | 3.426 | 594.81 | 267.28 |
| 3D plain | double | 100,000 | uniform | 15.602 | 5.333 | 907.61 | 456.03 |
| 3D plain | float | 10,000 | clustered | 0.853 | 0.621 | 96.30 | 55.48 |
| 3D concurrent | float | 10,000 | uniform | 1.314 | 1.973 | 160.82 | 78.44 |
| 3D plain | float | 10,000 | uniform | 0.753 | 0.487 | 141.80 | 82.36 |
| 3D snapshot | float | 10,000 | uniform | 0.970 | 0.607 | 197.17 | 94.68 |
| 3D plain | float | 100,000 | clustered | 12.116 | 4.835 | 570.14 | 257.07 |
| 3D plain | float | 100,000 | uniform | 17.080 | 4.122 | 823.17 | 414.83 |
| 3D plain | int | 10,000 | clustered | 1.032 | 0.490 | 94.68 | 63.58 |
| 3D concurrent | int | 10,000 | uniform | 2.523 | 1.962 | 183.33 | 94.76 |
| 3D plain | int | 10,000 | uniform | 0.898 | 0.461 | 141.57 | 85.59 |
| 3D snapshot | int | 10,000 | uniform | 0.961 | 0.520 | 122.92 | 142.05 |
| 3D plain | int | 100,000 | clustered | 14.141 | 4.532 | 447.31 | 253.75 |
| 3D plain | int | 100,000 | uniform | 13.191 | 4.222 | 750.86 | 377.80 |
| 3D plain | long | 10,000 | clustered | 1.136 | 1.041 | 93.53 | 58.92 |
| 3D concurrent | long | 10,000 | uniform | 2.481 | 2.832 | 150.62 | 106.36 |
| 3D plain | long | 10,000 | uniform | 1.127 | 0.832 | 134.46 | 115.22 |
| 3D snapshot | long | 10,000 | uniform | 1.087 | 0.956 | 154.66 | 95.81 |
| 3D plain | long | 100,000 | clustered | 14.960 | 8.861 | 454.21 | 273.48 |
| 3D plain | long | 100,000 | uniform | 16.969 | 10.743 | 817.27 | 466.96 |

## Mutable update batches

| API | Coordinates | Entries | Distribution | 1.0.12 ms | Current ms | Current/1.0.12 | Post-update queries µs |
|---|---|---:|---|---:|---:|---:|---:|
| 2D plain | double | 10,000 | clustered | 9.301 | 6.545 | 0.704 | 158.44 |
| 2D concurrent | double | 10,000 | uniform | 9.297 | 7.489 | 0.805 | 161.65 |
| 2D plain | double | 10,000 | uniform | 11.296 | 6.993 | 0.619 | 143.19 |
| 2D plain | double | 100,000 | clustered | 15.107 | 14.588 | 0.966 | 1181.62 |
| 2D plain | double | 100,000 | uniform | 29.384 | 21.225 | 0.722 | 1134.28 |
| 2D plain | float | 10,000 | clustered | 8.933 | 7.318 | 0.819 | 123.20 |
| 2D concurrent | float | 10,000 | uniform | 10.592 | 8.110 | 0.766 | 154.73 |
| 2D plain | float | 10,000 | uniform | 9.997 | 8.375 | 0.838 | 143.10 |
| 2D plain | float | 100,000 | clustered | 13.462 | 17.622 | 1.309 | 1259.95 |
| 2D plain | float | 100,000 | uniform | 27.671 | 20.957 | 0.757 | 1215.93 |
| 2D plain | int | 10,000 | clustered | 30.519 | 3.676 | 0.120 | 122.83 |
| 2D concurrent | int | 10,000 | uniform | 41.434 | 4.581 | 0.111 | 143.29 |
| 2D plain | int | 10,000 | uniform | 42.167 | 5.904 | 0.140 | 154.33 |
| 2D plain | int | 100,000 | clustered | 53.975 | 10.861 | 0.201 | 1118.56 |
| 2D plain | int | 100,000 | uniform | 125.425 | 11.392 | 0.091 | 1151.23 |
| 2D plain | long | 10,000 | clustered | 42.207 | 9.893 | 0.234 | 144.14 |
| 2D concurrent | long | 10,000 | uniform | 44.931 | 12.423 | 0.276 | 166.19 |
| 2D plain | long | 10,000 | uniform | 42.344 | 13.561 | 0.320 | 176.74 |
| 2D plain | long | 100,000 | clustered | 59.299 | 18.855 | 0.318 | 1135.28 |
| 2D plain | long | 100,000 | uniform | 154.164 | 32.724 | 0.212 | 1020.15 |
| 3D plain | double | 10,000 | clustered | 12.983 | 11.783 | 0.908 | 160.33 |
| 3D concurrent | double | 10,000 | uniform | 10.201 | 7.525 | 0.738 | 153.17 |
| 3D plain | double | 10,000 | uniform | 10.820 | 7.746 | 0.716 | 130.95 |
| 3D plain | double | 100,000 | clustered | 19.529 | 18.786 | 0.962 | 474.08 |
| 3D plain | double | 100,000 | uniform | 27.133 | 14.761 | 0.544 | 735.90 |
| 3D plain | float | 10,000 | clustered | 13.822 | 11.622 | 0.841 | 110.87 |
| 3D concurrent | float | 10,000 | uniform | 11.567 | 7.328 | 0.633 | 125.12 |
| 3D plain | float | 10,000 | uniform | 11.269 | 8.060 | 0.715 | 112.52 |
| 3D plain | float | 100,000 | clustered | 34.894 | 16.199 | 0.464 | 458.78 |
| 3D plain | float | 100,000 | uniform | 27.119 | 13.624 | 0.502 | 609.51 |
| 3D plain | int | 10,000 | clustered | 60.442 | 7.628 | 0.126 | 114.19 |
| 3D concurrent | int | 10,000 | uniform | 49.711 | 5.946 | 0.120 | 131.35 |
| 3D plain | int | 10,000 | uniform | 51.227 | 5.821 | 0.114 | 109.00 |
| 3D plain | int | 100,000 | clustered | 67.558 | 9.799 | 0.145 | 463.27 |
| 3D plain | int | 100,000 | uniform | 104.523 | 6.931 | 0.066 | 599.15 |
| 3D plain | long | 10,000 | clustered | 53.142 | 17.736 | 0.334 | 115.79 |
| 3D concurrent | long | 10,000 | uniform | 54.807 | 11.260 | 0.205 | 148.68 |
| 3D plain | long | 10,000 | uniform | 45.175 | 11.759 | 0.260 | 134.72 |
| 3D plain | long | 100,000 | clustered | 72.730 | 25.505 | 0.351 | 474.12 |
| 3D plain | long | 100,000 | uniform | 116.753 | 20.996 | 0.180 | 694.11 |

## Guardrails and interpretation

The [guardrail audit](results/mutation-regressions/final/guardrails.csv) reports every current/1.0.12 median ratio and allocation counter, including failures of the prospective 5% elapsed threshold or exact allocation threshold. Read the [investigation report](../Research/2026-10-18-mutation-regressions/REPORT.md) for candidate disposition, contradictory observations, generated-code evidence and the acceptance decision. No flag is silently removed as noise.

All final construction and pre-update query medians remain within the 5% threshold. Two 2D int post-update query medians are 5.6% higher. A prospectively frozen [18-worker longer-window check](results/mutation-regressions/final-query-guard/summary.csv) gives candidate/control ratios of 1.046 and 1.010, with zero query allocation; its different preparation and composite windows cannot replace the original observations. A 0.3125-byte/build concurrent allocation-counter flag is also retained. Mutation and query allocations do not increase.

Earlier source epochs and every failed/inconclusive guardrail remain in the investigation record. The rejected leaf-contained replacement prototype changed later tree shape and regressed one post-update query aggregate by 18.9%. It is excluded. The integer exploration also observed one 12.4% post-query median discrepancy and a 4.5-byte/build allocation discrepancy; these remain retained separately from fresh confirmation.

## Method and limits

Ryzen 9 5950X, Windows 11, .NET SDK 10.0.405/runtime 10.0.16, Release x64 managed code. Node capacity 16, affinity mask 4, tiering disabled. Three shuffled fresh-process replications, seed 71933; one identical caller binary in every arm, normal fresh library builds and fixed source/executable hashes. All 288 final workers validate exact IDs; the 48 additional original-API and distant-move workers are retained in the supplementary record. The shared Global\Tedd.RTree.PerformanceHost mutex serializes cooperating builds/tests/profiles/measurements. External desktop load, thermal/frequency variation and runtime scheduling remain uncontrolled. Fresh PIDs do not prove statistical independence.

Fixture seed 73211; 10,000 or 100,000 integer-valued bounds represented exactly in int/long/float/double. Uniform or eight diagonal clusters; queries cover points, edge contacts, widths 20/200/1000 and full containment. Each operation calibrates to at least 100 ms, then measures one block. IDs are consumed; result lists are reused. Geometry/adapters are prepared outside timing; construction includes an identical small adapter. Current-thread allocation counters do not measure live memory/working set. Mutation timing measures the first 1,000 IDs displaced (+7,-9,+11) after 64 warm moves on a separate tree. It does not establish sustained churn performance.

Snapshot construction includes publication; concurrent operations include normal locking. All types preserve typed geometry and exact integer metrics. Extreme coordinates, threshold neighbors, duplicates, mixed mutation, root collapse and snapshot publication are verified separately from timing. No source change uses approximate geometry or hidden query caches.

Timing is an inspected external rig; DotNetLab provides bound CPU captures, stack analysis, hypotheses and generated-code investigation. The worker exposes no registered harness scenario; these are external normal-build measurements rather than a DotNetLab qualified confirmation result. No ReJIT/native promotion is claimed. Sampled frames include waiting threads and construction in the diagnostic loop, and do not represent per-update CPU time or call counts.

Evidence: [protocol](../Research/2026-10-18-mutation-regressions/PROTOCOL.md), [primary medians/ranges/allocation](results/mutation-regressions/final/summary.csv), [primary raw observations](results/mutation-regressions/final/samples.json), [adverse/original observations](results/mutation-regressions/adverse/summary.csv), and [prior generic packing study](../Research/2026-10-18-generic-packed/REPORT.md). The cross-language [original 2D comparison](MUTABLE-PACKED.md) uses its own retained fixture and competitor measurements.
