# Blocked results

Median microseconds. Queries materialize and consume all IDs from 64 windows. Native control is the exact retained static Rust worker. These descriptive results are not independent confirmation or a complete external-library ranking.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | original | 22.338 | 13.202 | 16.779 | 11.568 |
| 1,000 | clustered | original | 21.328 | 6.142 | 20.292 | 10.452 |
| 10,000 | uniform | original | 387.103 | 51.467 | 631.091 | 78.392 |
| 10,000 | clustered | original | 464.414 | 19.874 | 564.152 | 65.417 |
| 100,000 | uniform | original | 3076.794 | 358.227 | 7723.525 | 1219.961 |
| 100,000 | clustered | original | 3208.619 | 195.394 | 6787.775 | 1300.709 |
| 1,000 | uniform | blocked | 15.993 | 19.238 | 16.779 | 11.568 |
| 1,000 | clustered | blocked | 17.165 | 18.105 | 20.292 | 10.452 |
| 10,000 | uniform | blocked | 370.451 | 50.871 | 631.091 | 78.392 |
| 10,000 | clustered | blocked | 433.634 | 19.898 | 564.152 | 65.417 |
| 100,000 | uniform | blocked | 3227.441 | 358.590 | 7723.525 | 1219.961 |
| 100,000 | clustered | blocked | 3212.061 | 195.245 | 6787.775 | 1300.709 |
| 1,000 | uniform | blocked10 | 14.513 | 18.751 | 16.779 | 11.568 |
| 1,000 | clustered | blocked10 | 15.911 | 17.915 | 20.292 | 10.452 |
| 10,000 | uniform | blocked10 | 366.000 | 50.738 | 631.091 | 78.392 |
| 10,000 | clustered | blocked10 | 494.731 | 20.153 | 564.152 | 65.417 |
| 100,000 | uniform | blocked10 | 3165.778 | 360.592 | 7723.525 | 1219.961 |
| 100,000 | clustered | blocked10 | 3011.180 | 196.031 | 6787.775 | 1300.709 |
| 1,000 | uniform | rust | 16.779 | 11.568 | 16.779 | 11.568 |
| 1,000 | clustered | rust | 20.292 | 10.452 | 20.292 | 10.452 |
| 10,000 | uniform | rust | 631.091 | 78.392 | 631.091 | 78.392 |
| 10,000 | clustered | rust | 564.152 | 65.417 | 564.152 | 65.417 |
| 100,000 | uniform | rust | 7723.525 | 1219.961 | 7723.525 | 1219.961 |
| 100,000 | clustered | rust | 6787.775 | 1300.709 | 6787.775 | 1300.709 |
