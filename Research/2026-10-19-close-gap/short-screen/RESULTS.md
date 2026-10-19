# Exact-short screen

Median microseconds; only the declared 1,000-entry fixtures. Exact double query semantics, same matched caller and ordinary tiering/PGO. No full-matrix/adoption inference.

| Mode | Distribution | Build | Queries | Rust build | Rust queries |
|---|---|---:|---:|---:|---:|
| original | uniform | 24.299 | 15.177 | 16.787 | 11.585 |
| original | clustered | 22.775 | 7.630 | 20.466 | 10.427 |
| control | uniform | 15.161 | 12.014 | 16.787 | 11.585 |
| control | clustered | 16.454 | 7.902 | 20.466 | 10.427 |
| short | uniform | 26.882 | 10.318 | 16.787 | 11.585 |
| short | clustered | 27.457 | 7.182 | 20.466 | 10.427 |
| rust | uniform | 16.787 | 11.585 | 16.787 | 11.585 |
| rust | clustered | 20.466 | 10.427 | 20.466 | 10.427 |
