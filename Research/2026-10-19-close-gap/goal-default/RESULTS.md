# goal-default results

Fresh-build observations; median microseconds. Queries materialize and consume all IDs from 64 windows. Each observation is a calibrated process result, not an individual-query latency or an established independent statistical unit. No universal-input, hardware-causal or full-competitor claim.

| Entries | Distribution | Operation | Original | Candidate | Rust | Candidate/original | Time below Rust |
|---:|---|---|---:|---:|---:|---:|---:|
| 1,000 | uniform | build | 24.004 | 14.720 | 16.898 | 0.6132 | 12.89% |
| 1,000 | uniform | queries | 15.429 | 10.294 | 11.584 | 0.6672 | 11.13% |
| 1,000 | clustered | build | 23.711 | 15.771 | 20.345 | 0.6651 | 22.48% |
| 1,000 | clustered | queries | 7.944 | 7.456 | 10.428 | 0.9386 | 28.50% |
| 10,000 | uniform | build | 369.609 | 366.769 | 632.684 | 0.9923 | 42.03% |
| 10,000 | uniform | queries | 56.482 | 56.853 | 77.279 | 1.0066 | 26.43% |
| 10,000 | clustered | build | 438.795 | 449.454 | 560.796 | 1.0243 | 19.85% |
| 10,000 | clustered | queries | 22.660 | 22.372 | 66.039 | 0.9873 | 66.12% |
| 100,000 | uniform | build | 3300.017 | 3455.800 | 7686.469 | 1.0472 | 55.04% |
| 100,000 | uniform | queries | 381.335 | 387.670 | 1228.493 | 1.0166 | 68.44% |
| 100,000 | clustered | build | 3362.508 | 3403.858 | 6774.144 | 1.0123 | 49.75% |
| 100,000 | clustered | queries | 208.620 | 210.813 | 1276.400 | 1.0105 | 83.48% |

Original whole-operation guards: pass.
Rust >=10% whole-operation margins: True.

Subgroup observations are retained in disposition.json, including slower empty/sparse paths. Aggregate wins do not establish dominance for every query shape. Legacy consumption and disabled intrinsics are separate regimes; no old/new cell splicing. No production adoption follows from this file.
