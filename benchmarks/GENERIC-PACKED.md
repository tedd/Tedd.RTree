# Generic 2D and 3D performance

Measured 29 December 2026: current source `a1c7b5e` against packed source `79a5dd2` (NuGet 1.0.12) in fresh matched processes. The implementation uses vectorized Hilbert ordering in 2D and 3D, radix sorting, flat SIMD node arenas, AVX2 leaf stream compaction, and branch-level containment hoisting. Split/subtree metrics are reused; bounded integer products are exact, with BigInteger fallback for large extents. Individual updates retain remove/reinsert semantics with in-place fast paths and identical traversal fingerprints.

The 40 mutable configurations have current/1.0.12 update-time ratios of 0.083–0.827. Private bounds-union constructors are selectively inlined after generated-code inspection. These are complete 1,000-move batches, not individual latency percentiles. Construction, pre-update queries, post-update queries, allocation and every process range remain visible in the complete CSV and guardrail audit.

## Construction and queries

| API | Coordinates | Entries | Distribution | 1.0.12 build ms | Current build ms | 1.0.12 queries µs | Current queries µs |
|---|---|---:|---|---:|---:|---:|---:|
| 2D plain | double | 10,000 | clustered | 0.812 | 0.457 | 120.38 | 73.07 |
| 2D concurrent | double | 10,000 | uniform | 1.569 | 2.202 | 123.61 | 116.81 |
| 2D plain | double | 10,000 | uniform | 0.777 | 0.441 | 114.28 | 92.58 |
| 2D snapshot | double | 10,000 | uniform | 0.801 | 0.568 | 137.07 | 87.10 |
| 2D plain | double | 100,000 | clustered | 9.979 | 3.463 | 1072.34 | 591.41 |
| 2D plain | double | 100,000 | uniform | 12.622 | 3.083 | 1145.42 | 671.46 |
| 2D plain | float | 10,000 | clustered | 0.652 | 0.333 | 107.27 | 67.14 |
| 2D concurrent | float | 10,000 | uniform | 1.745 | 1.520 | 141.91 | 100.73 |
| 2D plain | float | 10,000 | uniform | 0.714 | 0.316 | 107.20 | 74.14 |
| 2D snapshot | float | 10,000 | uniform | 0.696 | 0.335 | 120.08 | 84.80 |
| 2D plain | float | 100,000 | clustered | 8.022 | 3.466 | 1024.46 | 618.50 |
| 2D plain | float | 100,000 | uniform | 11.158 | 2.935 | 1137.69 | 647.42 |
| 2D plain | int | 10,000 | clustered | 0.751 | 0.308 | 105.97 | 63.25 |
| 2D concurrent | int | 10,000 | uniform | 1.923 | 1.565 | 130.72 | 84.43 |
| 2D plain | int | 10,000 | uniform | 0.735 | 0.312 | 109.65 | 81.35 |
| 2D snapshot | int | 10,000 | uniform | 0.784 | 0.319 | 115.17 | 78.36 |
| 2D plain | int | 100,000 | clustered | 10.561 | 2.354 | 900.82 | 571.66 |
| 2D plain | int | 100,000 | uniform | 10.894 | 3.384 | 1029.46 | 622.23 |
| 2D plain | long | 10,000 | clustered | 0.885 | 0.616 | 90.78 | 73.76 |
| 2D concurrent | long | 10,000 | uniform | 1.565 | 2.208 | 112.55 | 121.39 |
| 2D plain | long | 10,000 | uniform | 0.887 | 0.499 | 130.50 | 93.04 |
| 2D snapshot | long | 10,000 | uniform | 0.835 | 0.566 | 117.77 | 94.43 |
| 2D plain | long | 100,000 | clustered | 11.810 | 3.822 | 876.73 | 572.29 |
| 2D plain | long | 100,000 | uniform | 10.032 | 4.088 | 1050.19 | 659.88 |
| 3D plain | double | 10,000 | clustered | 1.000 | 0.621 | 96.94 | 62.21 |
| 3D concurrent | double | 10,000 | uniform | 2.210 | 2.454 | 160.26 | 119.46 |
| 3D plain | double | 10,000 | uniform | 0.974 | 0.776 | 171.75 | 79.36 |
| 3D snapshot | double | 10,000 | uniform | 1.001 | 0.752 | 150.98 | 84.12 |
| 3D plain | double | 100,000 | clustered | 10.156 | 6.691 | 498.41 | 277.35 |
| 3D plain | double | 100,000 | uniform | 13.132 | 4.479 | 790.06 | 388.06 |
| 3D plain | float | 10,000 | clustered | 0.837 | 0.610 | 98.97 | 62.83 |
| 3D concurrent | float | 10,000 | uniform | 1.996 | 1.939 | 159.35 | 92.81 |
| 3D plain | float | 10,000 | uniform | 0.850 | 0.617 | 119.85 | 67.71 |
| 3D snapshot | float | 10,000 | uniform | 0.691 | 0.607 | 109.79 | 67.75 |
| 3D plain | float | 100,000 | clustered | 11.824 | 4.375 | 447.82 | 247.33 |
| 3D plain | float | 100,000 | uniform | 12.450 | 4.409 | 861.54 | 314.42 |
| 3D plain | int | 10,000 | clustered | 0.952 | 0.520 | 91.67 | 60.33 |
| 3D concurrent | int | 10,000 | uniform | 1.904 | 1.946 | 136.62 | 77.36 |
| 3D plain | int | 10,000 | uniform | 1.138 | 0.602 | 123.72 | 72.85 |
| 3D snapshot | int | 10,000 | uniform | 0.993 | 0.533 | 144.23 | 71.70 |
| 3D plain | int | 100,000 | clustered | 12.482 | 4.326 | 460.19 | 257.32 |
| 3D plain | int | 100,000 | uniform | 13.608 | 4.126 | 692.83 | 329.40 |
| 3D plain | long | 10,000 | clustered | 1.100 | 0.656 | 92.77 | 60.77 |
| 3D concurrent | long | 10,000 | uniform | 2.211 | 2.641 | 148.68 | 119.44 |
| 3D plain | long | 10,000 | uniform | 1.162 | 0.774 | 158.86 | 88.02 |
| 3D snapshot | long | 10,000 | uniform | 1.076 | 0.706 | 142.76 | 90.23 |
| 3D plain | long | 100,000 | clustered | 10.847 | 5.957 | 488.46 | 250.21 |
| 3D plain | long | 100,000 | uniform | 14.931 | 7.249 | 719.67 | 374.93 |

## Mutable update batches

| API | Coordinates | Entries | Distribution | 1.0.12 ms | Current ms | Current/1.0.12 | Post-update queries µs |
|---|---|---:|---|---:|---:|---:|---:|
| 2D plain | double | 10,000 | clustered | 9.284 | 4.397 | 0.474 | 136.97 |
| 2D concurrent | double | 10,000 | uniform | 9.143 | 5.822 | 0.637 | 218.54 |
| 2D plain | double | 10,000 | uniform | 9.087 | 5.466 | 0.602 | 149.01 |
| 2D plain | double | 100,000 | clustered | 14.832 | 10.164 | 0.685 | 1162.65 |
| 2D plain | double | 100,000 | uniform | 29.255 | 12.252 | 0.419 | 1151.20 |
| 2D plain | float | 10,000 | clustered | 9.023 | 4.480 | 0.497 | 136.22 |
| 2D concurrent | float | 10,000 | uniform | 9.906 | 4.938 | 0.499 | 168.01 |
| 2D plain | float | 10,000 | uniform | 10.764 | 5.576 | 0.518 | 107.61 |
| 2D plain | float | 100,000 | clustered | 14.581 | 9.585 | 0.657 | 1045.35 |
| 2D plain | float | 100,000 | uniform | 28.350 | 12.473 | 0.440 | 1161.45 |
| 2D plain | int | 10,000 | clustered | 36.521 | 3.634 | 0.100 | 140.77 |
| 2D concurrent | int | 10,000 | uniform | 42.187 | 5.034 | 0.119 | 167.61 |
| 2D plain | int | 10,000 | uniform | 41.010 | 5.344 | 0.130 | 142.24 |
| 2D plain | int | 100,000 | clustered | 54.724 | 8.784 | 0.161 | 896.01 |
| 2D plain | int | 100,000 | uniform | 129.772 | 11.208 | 0.086 | 1195.99 |
| 2D plain | long | 10,000 | clustered | 44.160 | 3.727 | 0.084 | 125.60 |
| 2D concurrent | long | 10,000 | uniform | 46.739 | 5.453 | 0.117 | 190.57 |
| 2D plain | long | 10,000 | uniform | 42.520 | 5.166 | 0.122 | 147.27 |
| 2D plain | long | 100,000 | clustered | 62.157 | 9.589 | 0.154 | 1209.33 |
| 2D plain | long | 100,000 | uniform | 144.223 | 11.964 | 0.083 | 1166.18 |
| 3D plain | double | 10,000 | clustered | 14.027 | 7.995 | 0.570 | 90.85 |
| 3D concurrent | double | 10,000 | uniform | 12.073 | 6.247 | 0.517 | 164.27 |
| 3D plain | double | 10,000 | uniform | 10.675 | 5.833 | 0.546 | 128.94 |
| 3D plain | double | 100,000 | clustered | 19.186 | 15.867 | 0.827 | 520.45 |
| 3D plain | double | 100,000 | uniform | 26.224 | 13.057 | 0.498 | 553.21 |
| 3D plain | float | 10,000 | clustered | 13.751 | 7.916 | 0.576 | 123.08 |
| 3D concurrent | float | 10,000 | uniform | 11.361 | 6.234 | 0.549 | 140.35 |
| 3D plain | float | 10,000 | uniform | 11.367 | 6.111 | 0.538 | 102.09 |
| 3D plain | float | 100,000 | clustered | 19.358 | 11.912 | 0.615 | 469.24 |
| 3D plain | float | 100,000 | uniform | 26.353 | 12.388 | 0.470 | 495.52 |
| 3D plain | int | 10,000 | clustered | 55.422 | 7.058 | 0.127 | 106.61 |
| 3D concurrent | int | 10,000 | uniform | 48.742 | 5.696 | 0.117 | 129.49 |
| 3D plain | int | 10,000 | uniform | 47.821 | 5.805 | 0.121 | 97.26 |
| 3D plain | int | 100,000 | clustered | 67.957 | 10.190 | 0.150 | 480.47 |
| 3D plain | int | 100,000 | uniform | 119.920 | 11.724 | 0.098 | 505.58 |
| 3D plain | long | 10,000 | clustered | 55.844 | 7.570 | 0.136 | 89.70 |
| 3D concurrent | long | 10,000 | uniform | 50.260 | 6.443 | 0.128 | 168.95 |
| 3D plain | long | 10,000 | uniform | 50.361 | 6.182 | 0.123 | 119.20 |
| 3D plain | long | 100,000 | clustered | 56.840 | 12.540 | 0.221 | 490.12 |
| 3D plain | long | 100,000 | uniform | 106.088 | 13.277 | 0.125 | 491.42 |

## Guardrails and interpretation

The [guardrail audit](results/mutation-regressions/final/guardrails.csv) reports every current/1.0.12 median ratio and allocation counter, including failures of the prospective 5% elapsed threshold or exact allocation threshold. Read the [investigation report](../Research/2026-10-18-mutation-regressions/REPORT.md) for candidate disposition, contradictory observations, generated-code evidence and the acceptance decision. No flag is silently removed as noise.

All final construction and pre-update query medians remain within the 5% threshold. Two 2D int post-update query medians are 5.6% higher. A prospectively frozen [18-worker longer-window check](results/mutation-regressions/final-query-guard/summary.csv) gives candidate/control ratios of 1.046 and 1.010, with zero query allocation; its different preparation and composite windows cannot replace the original observations. A 0.3125-byte/build concurrent allocation-counter flag is also retained. Mutation and query allocations do not increase.

Earlier source epochs and every failed/inconclusive guardrail remain in the investigation record. The rejected leaf-contained replacement prototype changed later tree shape and regressed one post-update query aggregate by 18.9%. It is excluded. The integer exploration also observed one 12.4% post-query median discrepancy and a 4.5-byte/build allocation discrepancy; these remain retained separately from fresh confirmation.

## Method and limits

Ryzen 9 5950X, Windows 11, .NET SDK 10.0.405/runtime 10.0.16, Release x64 managed code. Node capacity 16, affinity mask 4, tiering disabled. Three shuffled fresh-process replications, seed 71933; one identical caller binary in every arm, normal fresh library builds and fixed source/executable hashes. All 288 final workers validate exact IDs; the 48 additional original-API and distant-move workers are retained in the supplementary record. The shared Global\Tedd.DotNetLab.Measurement.v1 mutex serializes cooperating builds/tests/profiles/measurements. External desktop load, thermal/frequency variation and runtime scheduling remain uncontrolled. Fresh PIDs do not prove statistical independence.

Fixture seed 73211; 10,000 or 100,000 integer-valued bounds represented exactly in int/long/float/double. Uniform or eight diagonal clusters; queries cover points, edge contacts, widths 20/200/1000 and full containment. Each operation calibrates to at least 100 ms, then measures one block. IDs are consumed; result lists are reused. Geometry/adapters are prepared outside timing; construction includes an identical small adapter. Current-thread allocation counters do not measure live memory/working set. Mutation timing measures the first 1,000 IDs displaced (+7,-9,+11) after 64 warm moves on a separate tree. It does not establish sustained churn performance.

Snapshot construction includes publication; concurrent operations include normal locking. All types preserve typed geometry and exact integer metrics. Extreme coordinates, threshold neighbors, duplicates, mixed mutation, root collapse and snapshot publication are verified separately from timing. No source change uses approximate geometry or hidden query caches.

Timing is an inspected external rig; DotNetLab provides bound CPU captures, stack analysis, hypotheses and generated-code investigation. The worker exposes no registered harness scenario; these are external normal-build measurements rather than a DotNetLab qualified confirmation result. No ReJIT/native promotion is claimed. Sampled frames include waiting threads and construction in the diagnostic loop, and do not represent per-update CPU time or call counts.

Evidence: [protocol](../Research/2026-10-18-mutation-regressions/PROTOCOL.md), [primary medians/ranges/allocation](results/mutation-regressions/final/summary.csv), [primary raw observations](results/mutation-regressions/final/samples.json), [adverse/original observations](results/mutation-regressions/adverse/summary.csv), and [prior generic packing study](../Research/2026-10-18-generic-packed/REPORT.md). The cross-language [original 2D comparison](MUTABLE-PACKED.md) uses its own retained fixture and competitor measurements.
