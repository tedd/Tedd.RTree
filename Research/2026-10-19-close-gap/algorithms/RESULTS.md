# Algorithms results

Median microseconds. Queries materialize and consume all IDs from 64 windows. Native control is the exact retained static Rust worker. These descriptive results are not independent confirmation or a complete external-library ranking.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | original | 22.176 | 13.202 | 16.768 | 11.620 |
| 1,000 | clustered | original | 21.304 | 6.127 | 20.722 | 11.381 |
| 10,000 | uniform | original | 418.799 | 52.678 | 634.174 | 75.660 |
| 10,000 | clustered | original | 428.929 | 19.805 | 562.718 | 64.695 |
| 100,000 | uniform | original | 3138.931 | 360.190 | 7640.731 | 1228.435 |
| 100,000 | clustered | original | 3096.664 | 195.748 | 6771.837 | 1271.141 |
| 1,000 | uniform | bucket10 | 14.456 | 13.237 | 16.768 | 11.620 |
| 1,000 | clustered | bucket10 | 15.941 | 6.497 | 20.722 | 11.381 |
| 10,000 | uniform | bucket10 | 393.939 | 51.582 | 634.174 | 75.660 |
| 10,000 | clustered | bucket10 | 396.786 | 19.609 | 562.718 | 64.695 |
| 100,000 | uniform | bucket10 | 3135.250 | 362.819 | 7640.731 | 1228.435 |
| 100,000 | clustered | bucket10 | 3090.753 | 198.096 | 6771.837 | 1271.141 |
| 1,000 | uniform | bucket12 | 15.637 | 13.208 | 16.768 | 11.620 |
| 1,000 | clustered | bucket12 | 17.527 | 6.396 | 20.722 | 11.381 |
| 10,000 | uniform | bucket12 | 389.307 | 51.322 | 634.174 | 75.660 |
| 10,000 | clustered | bucket12 | 424.285 | 19.855 | 562.718 | 64.695 |
| 100,000 | uniform | bucket12 | 3298.600 | 358.324 | 7640.731 | 1228.435 |
| 100,000 | clustered | bucket12 | 3050.047 | 195.166 | 6771.837 | 1271.141 |
| 1,000 | uniform | fused-avx2 | 21.586 | 17.958 | 16.768 | 11.620 |
| 1,000 | clustered | fused-avx2 | 21.672 | 15.059 | 20.722 | 11.381 |
| 10,000 | uniform | fused-avx2 | 356.083 | 89.407 | 634.174 | 75.660 |
| 10,000 | clustered | fused-avx2 | 440.023 | 37.160 | 562.718 | 64.695 |
| 100,000 | uniform | fused-avx2 | 3099.122 | 520.394 | 7640.731 | 1228.435 |
| 100,000 | clustered | fused-avx2 | 3076.675 | 221.634 | 6771.837 | 1271.141 |
| 1,000 | uniform | fused-value | 25.226 | 13.116 | 16.768 | 11.620 |
| 1,000 | clustered | fused-value | 21.232 | 6.257 | 20.722 | 11.381 |
| 10,000 | uniform | fused-value | 357.559 | 48.801 | 634.174 | 75.660 |
| 10,000 | clustered | fused-value | 415.305 | 19.481 | 562.718 | 64.695 |
| 100,000 | uniform | fused-value | 3053.275 | 360.486 | 7640.731 | 1228.435 |
| 100,000 | clustered | fused-value | 3173.037 | 194.103 | 6771.837 | 1271.141 |
| 1,000 | uniform | fused2 | 22.109 | 13.860 | 16.768 | 11.620 |
| 1,000 | clustered | fused2 | 20.984 | 6.482 | 20.722 | 11.381 |
| 10,000 | uniform | fused2 | 372.341 | 56.703 | 634.174 | 75.660 |
| 10,000 | clustered | fused2 | 454.118 | 20.743 | 562.718 | 64.695 |
| 100,000 | uniform | fused2 | 3174.447 | 378.618 | 7640.731 | 1228.435 |
| 100,000 | clustered | fused2 | 3115.194 | 200.339 | 6771.837 | 1271.141 |
| 1,000 | uniform | rust | 16.768 | 11.620 | 16.768 | 11.620 |
| 1,000 | clustered | rust | 20.722 | 11.381 | 20.722 | 11.381 |
| 10,000 | uniform | rust | 634.174 | 75.660 | 634.174 | 75.660 |
| 10,000 | clustered | rust | 562.718 | 64.695 | 562.718 | 64.695 |
| 100,000 | uniform | rust | 7640.731 | 1228.435 | 7640.731 | 1228.435 |
| 100,000 | clustered | rust | 6771.837 | 1271.141 | 6771.837 | 1271.141 |
