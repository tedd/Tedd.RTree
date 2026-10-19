# Two-phase results

Median microseconds. Queries materialize and consume all IDs from 64 windows. Native control is the exact retained static Rust worker. These descriptive results are not independent confirmation or a complete external-library ranking.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | original | 21.577 | 13.169 | 16.756 | 11.582 |
| 1,000 | clustered | original | 21.257 | 6.126 | 20.423 | 10.430 |
| 10,000 | uniform | original | 350.438 | 51.389 | 632.015 | 76.282 |
| 10,000 | clustered | original | 445.021 | 19.781 | 561.983 | 65.504 |
| 100,000 | uniform | original | 3052.806 | 358.359 | 7723.237 | 1223.921 |
| 100,000 | clustered | original | 3076.428 | 196.165 | 6821.081 | 1286.024 |
| 1,000 | uniform | blocked-local | 14.650 | 10.557 | 16.756 | 11.582 |
| 1,000 | clustered | blocked-local | 16.092 | 6.135 | 20.423 | 10.430 |
| 10,000 | uniform | blocked-local | 346.818 | 50.635 | 632.015 | 76.282 |
| 10,000 | clustered | blocked-local | 427.245 | 19.959 | 561.983 | 65.504 |
| 100,000 | uniform | blocked-local | 3059.133 | 359.737 | 7723.237 | 1223.921 |
| 100,000 | clustered | blocked-local | 3096.428 | 195.165 | 6821.081 | 1286.024 |
| 1,000 | uniform | blocked-phased | 14.390 | 11.070 | 16.756 | 11.582 |
| 1,000 | clustered | blocked-phased | 15.901 | 6.928 | 20.423 | 10.430 |
| 10,000 | uniform | blocked-phased | 361.966 | 50.694 | 632.015 | 76.282 |
| 10,000 | clustered | blocked-phased | 422.694 | 20.149 | 561.983 | 65.504 |
| 100,000 | uniform | blocked-phased | 3013.825 | 360.124 | 7723.237 | 1223.921 |
| 100,000 | clustered | blocked-phased | 3009.933 | 195.630 | 6821.081 | 1286.024 |
| 1,000 | uniform | rust | 16.756 | 11.582 | 16.756 | 11.582 |
| 1,000 | clustered | rust | 20.423 | 10.430 | 20.423 | 10.430 |
| 10,000 | uniform | rust | 632.015 | 76.282 | 632.015 | 76.282 |
| 10,000 | clustered | rust | 561.983 | 65.504 | 561.983 | 65.504 |
| 100,000 | uniform | rust | 7723.237 | 1223.921 | 7723.237 | 1223.921 |
| 100,000 | clustered | rust | 6821.081 | 1286.024 | 6821.081 | 1286.024 |
