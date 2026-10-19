# Scalar consumer / CPU clock cut

Diagnostic regime only. Median microseconds per complete 64-query batch; two 10,000-entry fixtures. All libraries are unchanged. Block CPU snapshots are outside the repeated loop, have OS accounting granularity and include boundary work. Process CPU includes all target threads. No hardware cycles, independence, tail quantile or production-adoption claim.

| Policy | Distribution | Source | Median | Minimum | Maximum | Median thread/wall | Slow observations |
|---|---|---|---:|---:|---:|---:|---:|
| list | uniform | original | 83.042 | 79.116 | 84.285 | 1.003 | 0/3 |
| list | uniform | r21 | 86.611 | 74.856 | 109.350 | 0.993 | 0/3 |
| list | clustered | original | 42.494 | 39.845 | 43.371 | 1.000 | 0/3 |
| list | clustered | r21 | 41.609 | 41.507 | 43.232 | 1.001 | 0/3 |
| span | uniform | original | 73.397 | 72.644 | 86.557 | 0.990 | 0/3 |
| span | uniform | r21 | 75.399 | 73.028 | 75.579 | 0.990 | 0/3 |
| span | clustered | original | 38.782 | 36.984 | 41.833 | 1.002 | 0/3 |
| span | clustered | r21 | 42.971 | 38.163 | 43.055 | 1.007 | 0/3 |
| optimized | uniform | original | 84.556 | 73.990 | 84.851 | 0.997 | 0/3 |
| optimized | uniform | r21 | 80.254 | 77.076 | 83.889 | 0.985 | 0/3 |
| optimized | clustered | original | 41.846 | 41.386 | 44.103 | 0.996 | 0/3 |
| optimized | clustered | r21 | 42.983 | 41.879 | 50.887 | 1.002 | 0/3 |

Slow-class thresholds fixed before observations from earlier fast/slow ranges: uniform >150 us; clustered >100 us. They classify observations without exclusions or statistical guarantees. Per-process/per-group accounting and all calibration blocks are retained. This caller/runtime cut never replaces old guard failures.
