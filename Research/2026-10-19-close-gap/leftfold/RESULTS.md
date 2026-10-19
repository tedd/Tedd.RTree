# Leftfold results

Median microseconds. Queries materialize and consume all IDs from 64 windows. Native control is the exact retained static Rust worker. These descriptive results are not independent confirmation or a complete external-library ranking.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | original | 22.294 | 13.184 | 16.751 | 11.661 |
| 1,000 | clustered | original | 21.695 | 6.126 | 21.649 | 10.444 |
| 10,000 | uniform | original | 356.863 | 51.409 | 640.987 | 75.655 |
| 10,000 | clustered | original | 485.382 | 19.804 | 565.685 | 64.938 |
| 100,000 | uniform | original | 3229.647 | 361.428 | 7723.075 | 1264.946 |
| 100,000 | clustered | original | 3296.356 | 195.796 | 6883.106 | 1355.721 |
| 1,000 | uniform | blocked-left | 15.141 | 10.619 | 16.751 | 11.661 |
| 1,000 | clustered | blocked-left | 16.350 | 6.098 | 21.649 | 10.444 |
| 10,000 | uniform | blocked-left | 367.208 | 50.666 | 640.987 | 75.655 |
| 10,000 | clustered | blocked-left | 428.956 | 19.953 | 565.685 | 64.938 |
| 100,000 | uniform | blocked-left | 3651.450 | 363.024 | 7723.075 | 1264.946 |
| 100,000 | clustered | blocked-left | 3094.509 | 195.836 | 6883.106 | 1355.721 |
| 1,000 | uniform | blocked-local | 14.736 | 10.746 | 16.751 | 11.661 |
| 1,000 | clustered | blocked-local | 15.816 | 6.139 | 21.649 | 10.444 |
| 10,000 | uniform | blocked-local | 395.761 | 50.634 | 640.987 | 75.655 |
| 10,000 | clustered | blocked-local | 416.374 | 19.788 | 565.685 | 64.938 |
| 100,000 | uniform | blocked-local | 3517.812 | 357.921 | 7723.075 | 1264.946 |
| 100,000 | clustered | blocked-local | 4378.053 | 195.895 | 6883.106 | 1355.721 |
| 1,000 | uniform | rust | 16.751 | 11.661 | 16.751 | 11.661 |
| 1,000 | clustered | rust | 21.649 | 10.444 | 21.649 | 10.444 |
| 10,000 | uniform | rust | 640.987 | 75.655 | 640.987 | 75.655 |
| 10,000 | clustered | rust | 565.685 | 64.938 | 565.685 | 64.938 |
| 100,000 | uniform | rust | 7723.075 | 1264.946 | 7723.075 | 1264.946 |
| 100,000 | clustered | rust | 6883.106 | 1355.721 | 6883.106 | 1355.721 |
