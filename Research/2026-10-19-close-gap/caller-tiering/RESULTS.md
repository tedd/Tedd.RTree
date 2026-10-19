# Caller-tiering results

Median microseconds. Every managed mode uses the exact same R15 library. Only benchmark scaffolding optimization flags vary; the library retains ordinary tiering/PGO. No index-algorithm speedup attribution.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | unchanged | 15.983 | 11.966 | 16.784 | 11.620 |
| 1,000 | clustered | unchanged | 17.468 | 7.894 | 20.497 | 10.459 |
| 10,000 | uniform | unchanged | 396.540 | 63.702 | 640.989 | 76.299 |
| 10,000 | clustered | unchanged | 435.705 | 21.608 | 576.513 | 67.145 |
| 100,000 | uniform | unchanged | 3433.632 | 378.850 | 7714.312 | 1225.545 |
| 100,000 | clustered | unchanged | 3277.959 | 210.903 | 6788.387 | 1283.526 |
| 1,000 | uniform | group | 15.319 | 12.311 | 16.784 | 11.620 |
| 1,000 | clustered | group | 16.837 | 7.223 | 20.497 | 10.459 |
| 10,000 | uniform | group | 377.154 | 92.254 | 640.989 | 76.299 |
| 10,000 | clustered | group | 430.769 | 21.410 | 576.513 | 67.145 |
| 100,000 | uniform | group | 3379.450 | 379.843 | 7714.312 | 1225.545 |
| 100,000 | clustered | group | 3397.154 | 206.838 | 6788.387 | 1283.526 |
| 1,000 | uniform | prepared | 15.534 | 12.229 | 16.784 | 11.620 |
| 1,000 | clustered | prepared | 17.125 | 8.100 | 20.497 | 10.459 |
| 10,000 | uniform | prepared | 368.433 | 55.162 | 640.989 | 76.299 |
| 10,000 | clustered | prepared | 457.266 | 21.755 | 576.513 | 67.145 |
| 100,000 | uniform | prepared | 3346.152 | 404.141 | 7714.312 | 1225.545 |
| 100,000 | clustered | prepared | 3522.371 | 204.233 | 6788.387 | 1283.526 |
| 1,000 | uniform | both | 16.274 | 10.682 | 16.784 | 11.620 |
| 1,000 | clustered | both | 16.390 | 6.757 | 20.497 | 10.459 |
| 10,000 | uniform | both | 366.013 | 55.953 | 640.989 | 76.299 |
| 10,000 | clustered | both | 431.149 | 21.423 | 576.513 | 67.145 |
| 100,000 | uniform | both | 3253.733 | 385.606 | 7714.312 | 1225.545 |
| 100,000 | clustered | both | 4057.959 | 231.258 | 6788.387 | 1283.526 |
| 1,000 | uniform | rust | 16.784 | 11.620 | 16.784 | 11.620 |
| 1,000 | clustered | rust | 20.497 | 10.459 | 20.497 | 10.459 |
| 10,000 | uniform | rust | 640.989 | 76.299 | 640.989 | 76.299 |
| 10,000 | clustered | rust | 576.513 | 67.145 | 576.513 | 67.145 |
| 100,000 | uniform | rust | 7714.312 | 1225.545 | 7714.312 | 1225.545 |
| 100,000 | clustered | rust | 6788.387 | 1283.526 | 6788.387 | 1283.526 |
