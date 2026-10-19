# goal-fallback results

Fresh-build observations; median microseconds. Queries materialize and consume all IDs from 64 windows. Each observation is a calibrated process result, not an individual-query latency or an established independent statistical unit. No universal-input, hardware-causal or full-competitor claim.

| Entries | Distribution | Operation | Original | Candidate | Rust | Candidate/original | Time below Rust |
|---:|---|---|---:|---:|---:|---:|---:|
| 1,000 | uniform | build | 45.595 | 45.157 | — | 0.9904 | — |
| 1,000 | uniform | queries | 17.499 | 16.204 | — | 0.9260 | — |
| 1,000 | clustered | build | 43.977 | 46.137 | — | 1.0491 | — |
| 1,000 | clustered | queries | 8.331 | 8.835 | — | 1.0604 | — |
| 10,000 | uniform | build | 624.873 | 635.768 | — | 1.0174 | — |
| 10,000 | uniform | queries | 63.944 | 67.473 | — | 1.0552 | — |
| 10,000 | clustered | build | 695.193 | 658.289 | — | 0.9469 | — |
| 10,000 | clustered | queries | 37.287 | 30.616 | — | 0.8211 | — |
| 100,000 | uniform | build | 5673.194 | 5473.071 | — | 0.9647 | — |
| 100,000 | uniform | queries | 523.223 | 508.940 | — | 0.9727 | — |
| 100,000 | clustered | build | 5874.625 | 5802.942 | — | 0.9878 | — |
| 100,000 | clustered | queries | 422.131 | 331.251 | — | 0.7847 | — |

Original whole-operation guards: pass.
Rust >=10% whole-operation margins: None.

Subgroup observations are retained in disposition.json, including slower empty/sparse paths. Aggregate wins do not establish dominance for every query shape. Legacy consumption and disabled intrinsics are separate regimes; no old/new cell splicing. No production adoption follows from this file.
