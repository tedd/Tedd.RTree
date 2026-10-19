# Exact-single results

Median microseconds. Queries materialize and consume all IDs from 64 windows. Same matched caller, ordinary tiering/PGO, frozen R15 control and exact retained static Rust. Exploratory, not a complete external ranking or independent confirmation.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | original | 24.131 | 14.915 | 16.767 | 11.590 |
| 1,000 | clustered | original | 23.409 | 7.852 | 20.420 | 10.451 |
| 10,000 | uniform | original | 372.302 | 57.726 | 634.797 | 77.915 |
| 10,000 | clustered | original | 426.897 | 23.041 | 569.167 | 64.905 |
| 100,000 | uniform | original | 3288.059 | 384.287 | 7746.738 | 1255.255 |
| 100,000 | clustered | original | 3345.269 | 203.207 | 6765.819 | 1279.970 |
| 1,000 | uniform | control | 15.082 | 12.152 | 16.767 | 11.590 |
| 1,000 | clustered | control | 16.271 | 7.947 | 20.420 | 10.451 |
| 10,000 | uniform | control | 368.615 | 56.646 | 634.797 | 77.915 |
| 10,000 | clustered | control | 433.340 | 24.959 | 569.167 | 64.905 |
| 100,000 | uniform | control | 3295.030 | 378.381 | 7746.738 | 1255.255 |
| 100,000 | clustered | control | 3408.830 | 207.090 | 6765.819 | 1279.970 |
| 1,000 | uniform | single | 17.211 | 11.173 | 16.767 | 11.590 |
| 1,000 | clustered | single | 18.300 | 7.493 | 20.420 | 10.451 |
| 10,000 | uniform | single | 372.616 | 56.285 | 634.797 | 77.915 |
| 10,000 | clustered | single | 451.311 | 21.962 | 569.167 | 64.905 |
| 100,000 | uniform | single | 3252.697 | 380.546 | 7746.738 | 1255.255 |
| 100,000 | clustered | single | 3309.214 | 206.197 | 6765.819 | 1279.970 |
| 1,000 | uniform | rust | 16.767 | 11.590 | 16.767 | 11.590 |
| 1,000 | clustered | rust | 20.420 | 10.451 | 20.420 | 10.451 |
| 10,000 | uniform | rust | 634.797 | 77.915 | 634.797 | 77.915 |
| 10,000 | clustered | rust | 569.167 | 64.905 | 569.167 | 64.905 |
| 100,000 | uniform | rust | 7746.738 | 1255.255 | 7746.738 | 1255.255 |
| 100,000 | clustered | rust | 6765.819 | 1279.970 | 6765.819 | 1279.970 |
