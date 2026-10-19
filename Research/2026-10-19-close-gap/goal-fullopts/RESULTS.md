# goal-fullopts results

Fresh-build observations; median microseconds. Queries materialize and consume all IDs from 64 windows. Each observation is a calibrated process result, not an individual-query latency or an established independent statistical unit. No universal-input, hardware-causal or full-competitor claim.

| Entries | Distribution | Operation | Original | Candidate | Rust | Candidate/original | Time below Rust |
|---:|---|---|---:|---:|---:|---:|---:|
| 1,000 | uniform | build | 23.804 | 16.783 | 16.743 | 0.7051 | -0.24% |
| 1,000 | uniform | queries | 16.128 | 9.517 | 12.791 | 0.5901 | 25.60% |
| 1,000 | clustered | build | 23.191 | 16.259 | 20.474 | 0.7011 | 20.58% |
| 1,000 | clustered | queries | 7.156 | 6.474 | 10.552 | 0.9047 | 38.65% |
| 10,000 | uniform | build | 395.904 | 381.691 | 631.505 | 0.9641 | 39.56% |
| 10,000 | uniform | queries | 55.558 | 56.953 | 75.785 | 1.0251 | 24.85% |
| 10,000 | clustered | build | 456.354 | 471.651 | 557.015 | 1.0335 | 15.33% |
| 10,000 | clustered | queries | 21.218 | 22.355 | 67.346 | 1.0536 | 66.81% |
| 100,000 | uniform | build | 3337.362 | 3342.916 | 7738.006 | 1.0017 | 56.80% |
| 100,000 | uniform | queries | 379.753 | 403.792 | 1219.175 | 1.0633 | 66.88% |
| 100,000 | clustered | build | 3362.041 | 3365.713 | 6813.400 | 1.0011 | 50.60% |
| 100,000 | clustered | queries | 207.541 | 207.514 | 1303.035 | 0.9999 | 84.07% |

Original whole-operation guards: pass.
Rust >=10% whole-operation margins: False.

Subgroup observations are retained in disposition.json, including slower empty/sparse paths. Aggregate wins do not establish dominance for every query shape. Legacy consumption and disabled intrinsics are separate regimes; no old/new cell splicing. No production adoption follows from this file.
