# High-priority runtime and scalar-consumer confirmation

Median microseconds per construction or complete materialized/consumed 64-query batch; three workers per cell. All144 workers completed exact-result checks at High priority/affinity4. Descriptive results; no exclusions, retries or statistical/universal claims.

## fullopts

| Entries | Distribution | Operation | Original | Specialized | Rust | Specialized/original | Specialized/Rust |
|---:|---|---|---:|---:|---:|---:|---:|
| 1,000 | uniform | build | 24.339 | 15.736 | 16.756 | 0.6465 | 0.9391 |
| 1,000 | uniform | queries | 15.148 | 9.179 | 11.708 | 0.6059 | 0.7840 |
| 1,000 | clustered | build | 24.224 | 17.527 | 20.650 | 0.7235 | 0.8487 |
| 1,000 | clustered | queries | 7.065 | 6.482 | 10.448 | 0.9175 | 0.6204 |
| 10,000 | uniform | build | 363.827 | 393.913 | 632.667 | 1.0827 | 0.6226 |
| 10,000 | uniform | queries | 55.698 | 67.512 | 75.374 | 1.2121 | 0.8957 |
| 10,000 | clustered | build | 503.970 | 463.813 | 559.383 | 0.9203 | 0.8292 |
| 10,000 | clustered | queries | 22.471 | 22.138 | 65.196 | 0.9852 | 0.3396 |
| 100,000 | uniform | build | 3300.909 | 3691.088 | 7819.956 | 1.1182 | 0.4720 |
| 100,000 | uniform | queries | 385.415 | 382.985 | 1236.738 | 0.9937 | 0.3097 |
| 100,000 | clustered | build | 4066.576 | 3434.288 | 6774.037 | 0.8445 | 0.5070 |
| 100,000 | clustered | queries | 206.590 | 205.966 | 1286.696 | 0.9970 | 0.1601 |

Original guard failures: 2. Rust wins: 12/12; >=10% margins: 11/12 (not applicable for fallback). Regime passed: False.

## legacy

| Entries | Distribution | Operation | Original | Specialized | Rust | Specialized/original | Specialized/Rust |
|---:|---|---|---:|---:|---:|---:|---:|
| 1,000 | uniform | build | 24.072 | 14.378 | 16.873 | 0.5973 | 0.8521 |
| 1,000 | uniform | queries | 19.330 | 12.231 | 11.655 | 0.6327 | 1.0494 |
| 1,000 | clustered | build | 24.585 | 15.497 | 20.450 | 0.6304 | 0.7578 |
| 1,000 | clustered | queries | 11.122 | 10.571 | 10.506 | 0.9505 | 1.0062 |
| 10,000 | uniform | build | 386.630 | 413.653 | 637.713 | 1.0699 | 0.6487 |
| 10,000 | uniform | queries | 87.188 | 238.913 | 76.403 | 2.7402 | 3.1270 |
| 10,000 | clustered | build | 506.994 | 443.913 | 568.021 | 0.8756 | 0.7815 |
| 10,000 | clustered | queries | 60.062 | 57.057 | 65.924 | 0.9500 | 0.8655 |
| 100,000 | uniform | build | 3249.418 | 3390.967 | 7748.156 | 1.0436 | 0.4376 |
| 100,000 | uniform | queries | 664.280 | 690.618 | 1220.534 | 1.0396 | 0.5658 |
| 100,000 | clustered | build | 3370.889 | 3310.709 | 6777.681 | 0.9821 | 0.4885 |
| 100,000 | clustered | queries | 567.126 | 532.340 | 1283.506 | 0.9387 | 0.4148 |

Original guard failures: 1. Rust wins: 9/12; >=10% margins: 9/12 (not applicable for fallback). Regime passed: False.

## fallback

| Entries | Distribution | Operation | Original | Specialized | Rust | Specialized/original | Specialized/Rust |
|---:|---|---|---:|---:|---:|---:|---:|
| 1,000 | uniform | build | 46.068 | 45.518 | — | 0.9881 | — |
| 1,000 | uniform | queries | 16.944 | 16.444 | — | 0.9705 | — |
| 1,000 | clustered | build | 45.273 | 44.903 | — | 0.9918 | — |
| 1,000 | clustered | queries | 8.494 | 10.255 | — | 1.2074 | — |
| 10,000 | uniform | build | 631.735 | 644.328 | — | 1.0199 | — |
| 10,000 | uniform | queries | 65.269 | 73.026 | — | 1.1188 | — |
| 10,000 | clustered | build | 655.217 | 628.285 | — | 0.9589 | — |
| 10,000 | clustered | queries | 33.452 | 32.816 | — | 0.9810 | — |
| 100,000 | uniform | build | 5998.774 | 5923.825 | — | 0.9875 | — |
| 100,000 | uniform | queries | 525.003 | 534.893 | — | 1.0188 | — |
| 100,000 | clustered | build | 5889.550 | 5752.730 | — | 0.9768 | — |
| 100,000 | clustered | queries | 344.010 | 342.772 | — | 0.9964 | — |

Original guard failures: 2. Rust wins: None/12; >=10% margins: None/12 (not applicable for fallback). Regime passed: False.

## Host activity

930 samples, observer 0.141% of one logical CPU. Minimum worker coverage 99.998%; maximum interval 1.011s. Observer quality passes: True.

SMT sibling3 >10% busy in 514/930 samples; max 77.6%. 123/144 workers overlap. Minimum available memory 70.41GiB; <10% available in 0 samples.

Approximately aligned whole-process lifetimes include startup/validation/warmup/calibration; not query-only or causal evidence. One-Hz sampling misses shorter events. Phase inventories omit processes exiting before final inventory. No cache/bandwidth/frequency/PMU data. No exclusions or observer-cost subtraction.

Unchanged original type/source does not establish timing equivalence across assemblies/processes. These failed guards remain failures; neither R26 nor a subsequent configuration replaces them. High priority is not physical-core isolation. No production implementation adoption or all-competitor claim.
