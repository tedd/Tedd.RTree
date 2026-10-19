# Backend boundary screen

Median microseconds, 10,000 entries only; same original consumers and ordinary PGO. Diagnostic timings are excluded. No Rust/full-matrix or hardware-causal claim.

| Consumer | Distribution | Source | Build | Query batch |
|---|---|---|---:|---:|
| normalized | uniform | original | 380.604 | 59.698 |
| normalized | uniform | r21 | 359.342 | 56.224 |
| normalized | uniform | cut | 366.624 | 58.923 |
| normalized | clustered | original | 445.243 | 22.686 |
| normalized | clustered | r21 | 482.564 | 22.316 |
| normalized | clustered | cut | 447.382 | 21.030 |
| legacy | uniform | original | 376.359 | 234.791 |
| legacy | uniform | r21 | 368.307 | 97.702 |
| legacy | uniform | cut | 363.411 | 76.251 |
| legacy | clustered | original | 451.142 | 44.279 |
| legacy | clustered | r21 | 460.836 | 47.015 |
| legacy | clustered | cut | 441.952 | 212.150 |

Frozen screen passed: False. Full fixtures, separate regimes, complete competitors, review and integration remain required.
