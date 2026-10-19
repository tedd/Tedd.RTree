# Tiered results

Median microseconds. Queries materialize and consume all IDs from 64 windows. Native control is the exact retained static Rust worker. These descriptive results are not independent confirmation or a complete external-library ranking.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | original | 23.785 | 16.446 | 16.839 | 11.581 |
| 1,000 | clustered | original | 23.678 | 7.743 | 20.337 | 10.441 |
| 10,000 | uniform | original | 371.572 | 57.442 | 639.948 | 75.912 |
| 10,000 | clustered | original | 428.069 | 22.149 | 554.462 | 64.483 |
| 100,000 | uniform | original | 3197.582 | 385.997 | 7704.888 | 1218.691 |
| 100,000 | clustered | original | 3340.783 | 210.606 | 6794.762 | 1282.438 |
| 1,000 | uniform | proposal | 15.410 | 12.538 | 16.839 | 11.581 |
| 1,000 | clustered | proposal | 16.386 | 7.974 | 20.337 | 10.441 |
| 10,000 | uniform | proposal | 358.926 | 55.710 | 639.948 | 75.912 |
| 10,000 | clustered | proposal | 428.615 | 22.010 | 554.462 | 64.483 |
| 100,000 | uniform | proposal | 3288.116 | 379.186 | 7704.888 | 1218.691 |
| 100,000 | clustered | proposal | 3439.544 | 200.620 | 6794.762 | 1282.438 |
| 1,000 | uniform | rust | 16.839 | 11.581 | 16.839 | 11.581 |
| 1,000 | clustered | rust | 20.337 | 10.441 | 20.337 | 10.441 |
| 10,000 | uniform | rust | 639.948 | 75.912 | 639.948 | 75.912 |
| 10,000 | clustered | rust | 554.462 | 64.483 | 554.462 | 64.483 |
| 100,000 | uniform | rust | 7704.888 | 1218.691 | 7704.888 | 1218.691 |
| 100,000 | clustered | rust | 6794.762 | 1282.438 | 6794.762 | 1282.438 |
