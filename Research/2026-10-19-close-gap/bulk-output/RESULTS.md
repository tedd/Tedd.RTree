# Bulk-output results

This phase is load-confounded by an overlapping repository search. Numerical results cannot establish a clean pass; no observations were excluded or replaced.

Median microseconds. Queries materialize and consume all IDs from 64 windows. Native control is the exact retained static Rust worker. These descriptive results are not independent confirmation or a complete external-library ranking.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | original | 21.649 | 13.145 | 16.745 | 11.574 |
| 1,000 | clustered | original | 21.828 | 6.148 | 20.386 | 10.445 |
| 10,000 | uniform | original | 376.703 | 51.521 | 636.497 | 75.705 |
| 10,000 | clustered | original | 424.733 | 19.974 | 560.086 | 65.164 |
| 100,000 | uniform | original | 3222.031 | 358.856 | 7711.712 | 1214.178 |
| 100,000 | clustered | original | 3123.812 | 195.081 | 6711.544 | 1267.585 |
| 1,000 | uniform | blocked-output | 14.631 | 10.198 | 16.745 | 11.574 |
| 1,000 | clustered | blocked-output | 15.838 | 6.273 | 20.386 | 10.445 |
| 10,000 | uniform | blocked-output | 380.666 | 50.493 | 636.497 | 75.705 |
| 10,000 | clustered | blocked-output | 438.558 | 19.872 | 560.086 | 65.164 |
| 100,000 | uniform | blocked-output | 2993.877 | 358.018 | 7711.712 | 1214.178 |
| 100,000 | clustered | blocked-output | 3142.717 | 195.253 | 6711.544 | 1267.585 |
| 1,000 | uniform | blocked-phased | 14.942 | 11.038 | 16.745 | 11.574 |
| 1,000 | clustered | blocked-phased | 15.976 | 6.932 | 20.386 | 10.445 |
| 10,000 | uniform | blocked-phased | 362.251 | 50.512 | 636.497 | 75.705 |
| 10,000 | clustered | blocked-phased | 457.417 | 20.002 | 560.086 | 65.164 |
| 100,000 | uniform | blocked-phased | 3373.675 | 365.526 | 7711.712 | 1214.178 |
| 100,000 | clustered | blocked-phased | 3294.387 | 201.035 | 6711.544 | 1267.585 |
| 1,000 | uniform | rust | 16.745 | 11.574 | 16.745 | 11.574 |
| 1,000 | clustered | rust | 20.386 | 10.445 | 20.386 | 10.445 |
| 10,000 | uniform | rust | 636.497 | 75.705 | 636.497 | 75.705 |
| 10,000 | clustered | rust | 560.086 | 65.164 | 560.086 | 65.164 |
| 100,000 | uniform | rust | 7711.712 | 1214.178 | 7711.712 | 1214.178 |
| 100,000 | clustered | rust | 6711.544 | 1267.585 | 6711.544 | 1267.585 |
