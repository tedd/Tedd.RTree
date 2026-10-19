# Local-vectors results

Median microseconds. Queries materialize and consume all IDs from 64 windows. Native control is the exact retained static Rust worker. These descriptive results are not independent confirmation or a complete external-library ranking.

| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |
|---:|---|---|---:|---:|---:|---:|
| 1,000 | uniform | original | 22.042 | 13.202 | 17.211 | 11.574 |
| 1,000 | clustered | original | 21.402 | 6.136 | 20.405 | 10.458 |
| 10,000 | uniform | original | 406.779 | 51.291 | 631.211 | 76.115 |
| 10,000 | clustered | original | 455.165 | 19.760 | 562.628 | 64.539 |
| 100,000 | uniform | original | 3058.441 | 358.848 | 7831.750 | 1221.307 |
| 100,000 | clustered | original | 3146.750 | 197.128 | 6800.050 | 1277.033 |
| 1,000 | uniform | blocked-local | 14.738 | 10.649 | 17.211 | 11.574 |
| 1,000 | clustered | blocked-local | 16.315 | 6.207 | 20.405 | 10.458 |
| 10,000 | uniform | blocked-local | 364.116 | 51.247 | 631.211 | 76.115 |
| 10,000 | clustered | blocked-local | 374.061 | 19.917 | 562.628 | 64.539 |
| 100,000 | uniform | blocked-local | 3014.950 | 363.099 | 7831.750 | 1221.307 |
| 100,000 | clustered | blocked-local | 3032.198 | 194.925 | 6800.050 | 1277.033 |
| 1,000 | uniform | blocked10 | 14.462 | 18.886 | 17.211 | 11.574 |
| 1,000 | clustered | blocked10 | 15.968 | 17.653 | 20.405 | 10.458 |
| 10,000 | uniform | blocked10 | 371.925 | 50.850 | 631.211 | 76.115 |
| 10,000 | clustered | blocked10 | 434.323 | 19.634 | 562.628 | 64.539 |
| 100,000 | uniform | blocked10 | 2981.822 | 359.262 | 7831.750 | 1221.307 |
| 100,000 | clustered | blocked10 | 3058.714 | 196.444 | 6800.050 | 1277.033 |
| 1,000 | uniform | rust | 17.211 | 11.574 | 17.211 | 11.574 |
| 1,000 | clustered | rust | 20.405 | 10.458 | 20.405 | 10.458 |
| 10,000 | uniform | rust | 631.211 | 76.115 | 631.211 | 76.115 |
| 10,000 | clustered | rust | 562.628 | 64.539 | 562.628 | 64.539 |
| 100,000 | uniform | rust | 7831.750 | 1221.307 | 7831.750 | 1221.307 |
| 100,000 | clustered | rust | 6800.050 | 1277.033 | 6800.050 | 1277.033 |
