# goal-legacy results

Fresh-build observations; median microseconds. Queries materialize and consume all IDs from 64 windows. Each observation is a calibrated process result, not an individual-query latency or an established independent statistical unit. No universal-input, hardware-causal or full-competitor claim.

| Entries | Distribution | Operation | Original | Candidate | Rust | Candidate/original | Time below Rust |
|---:|---|---|---:|---:|---:|---:|---:|
| 1,000 | uniform | build | 23.825 | 14.208 | 16.741 | 0.5963 | 15.13% |
| 1,000 | uniform | queries | 17.674 | 12.747 | 11.622 | 0.7212 | -9.68% |
| 1,000 | clustered | build | 22.992 | 15.258 | 20.387 | 0.6636 | 25.16% |
| 1,000 | clustered | queries | 11.035 | 10.381 | 10.397 | 0.9407 | 0.16% |
| 10,000 | uniform | build | 376.532 | 369.937 | 633.015 | 0.9825 | 41.56% |
| 10,000 | uniform | queries | 89.564 | 215.535 | 77.524 | 2.4065 | -178.02% |
| 10,000 | clustered | build | 467.359 | 448.917 | 565.116 | 0.9605 | 20.56% |
| 10,000 | clustered | queries | 42.931 | 48.011 | 65.141 | 1.1183 | 26.30% |
| 100,000 | uniform | build | 3268.691 | 3214.275 | 7746.612 | 0.9834 | 58.51% |
| 100,000 | uniform | queries | 671.310 | 682.967 | 1221.270 | 1.0174 | 44.08% |
| 100,000 | clustered | build | 3350.420 | 3422.246 | 7049.263 | 1.0214 | 51.45% |
| 100,000 | clustered | queries | 526.181 | 537.990 | 1283.044 | 1.0224 | 58.07% |

Original whole-operation guards: FAIL.
Rust >=10% whole-operation margins: False.

Subgroup observations are retained in disposition.json, including slower empty/sparse paths. Aggregate wins do not establish dominance for every query shape. Legacy consumption and disabled intrinsics are separate regimes; no old/new cell splicing. No production adoption follows from this file.
