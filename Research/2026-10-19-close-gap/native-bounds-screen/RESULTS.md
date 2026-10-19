# Native finite-bound screen

Median microseconds; only the declared 1,000-entry fixtures. Same caller, exact geometry and ordinary tiering/PGO. No complete-matrix or hardware-counter inference.

| Mode | Distribution | Build | Queries | Rust build | Rust queries |
|---|---|---:|---:|---:|---:|
| control | uniform | 15.685 | 12.376 | 16.759 | 11.592 |
| control | clustered | 16.631 | 7.938 | 20.373 | 10.444 |
| shortreg | uniform | 17.909 | 10.015 | 16.759 | 11.592 |
| shortreg | clustered | 19.259 | 7.390 | 20.373 | 10.444 |
| native | uniform | 14.857 | 9.889 | 16.759 | 11.592 |
| native | clustered | 15.492 | 7.595 | 20.373 | 10.444 |
| rust | uniform | 16.759 | 11.592 | 16.759 | 11.592 |
| rust | clustered | 20.373 | 10.444 | 20.373 | 10.444 |
