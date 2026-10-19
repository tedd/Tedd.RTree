# High-priority normalized comparison

Fresh matched descriptive medians; microseconds per construction or complete 64-query batch. Three workers per cell. All 72 workers completed with exact-result checks; High priority (0x80), affinity 4, ordinary tiering/PGO. No observations excluded. Batch means do not establish individual latency, independence or significance.

| Entries | Distribution | Operation | Original | R21 | Specialized | Rust | Specialized / Rust | Primary |
|---:|---|---|---:|---:|---:|---:|---:|---|
| 1,000 | uniform | build | 24.339 | 14.849 | 14.685 | 16.772 | 0.8756 | pass |
| 1,000 | uniform | queries | 15.699 | 10.400 | 10.163 | 11.594 | 0.8765 | pass |
| 1,000 | clustered | build | 24.719 | 15.290 | 16.038 | 20.357 | 0.7878 | pass |
| 1,000 | clustered | queries | 8.074 | 7.405 | 7.512 | 10.449 | 0.7189 | pass |
| 10,000 | uniform | build | 378.158 | 369.705 | 353.457 | 629.745 | 0.5613 | pass |
| 10,000 | uniform | queries | 55.343 | 56.225 | 58.475 | 76.488 | 0.7645 | pass |
| 10,000 | clustered | build | 470.774 | 467.051 | 448.337 | 560.327 | 0.8001 | pass |
| 10,000 | clustered | queries | 24.436 | 22.770 | 22.406 | 65.513 | 0.3420 | pass |
| 100,000 | uniform | build | 3233.786 | 3321.527 | 3304.224 | 7775.519 | 0.4250 | pass |
| 100,000 | uniform | queries | 380.739 | 380.765 | 378.787 | 1221.167 | 0.3102 | pass |
| 100,000 | clustered | build | 3369.390 | 3404.965 | 3444.673 | 6771.344 | 0.5087 | pass |
| 100,000 | clustered | queries | 210.121 | 201.901 | 207.540 | 1275.319 | 0.1627 | pass |

Primary (at least 10% lower time than static Rust): 12/12. Original guards (at most 10% slower): True. Small R21 guards (at most 5% slower): True.

Host observer: 575 samples; 0.859375 CPU seconds over 576.030 wall seconds (0.149% of one logical CPU). Observer <=1% gate: True. Maximum interval 1.032s; minimum worker lifetime coverage 99.998%.

SMT sibling logical CPU 3 exceeded 10% busy in 372/575 samples; maximum 93.8%; 63/72 workers overlapped at least one such interval. Minimum available physical memory 70.45 GiB; <10% available in 0 samples. Available RAM does not measure bandwidth contention.

| Surviving process | PID | Phase CPU (% of one logical CPU) |
|---|---:|---:|
| System | 4 | 14.485 |
| VBCSCompiler.exe | 23628 | 11.640 |
| firefox.exe | 68100 | 10.235 |
| msedgewebview2.exe | 91748 | 9.319 |
| firefox.exe | 109256 | 8.638 |
| firefox.exe | 57212 | 7.671 |
| msedgewebview2.exe | 42504 | 7.025 |
| devenv.exe | 99660 | 6.328 |
| explorer.exe | 16704 | 6.090 |
| msedgewebview2.exe | 95404 | 6.090 |
| MsMpEng.exe | 7228 | 4.934 |
| msedgewebview2.exe | 83940 | 4.504 |

Intervals approximately align OS CPU counters to whole-process UTC lifetimes, including startup/validation/warmup/calibration. Not query-only exposure or causal attribution. One-Hz samples miss shorter events. Phase inventories omit processes that exit before the final inventory. No cache, bandwidth, effective-frequency or PMU evidence. No exclusions or observer-cost subtraction.

Priority was requested at process creation using HIGH_PRIORITY_CLASS and queried on the retained OS handle around communicate(). The first query can occur after a short worker exits; these are not continuous priority samples. High priority does not isolate SMT resources, caches, memory bandwidth or CPU frequency.

This High-priority normalized-consumer epoch does not confirm FullOpts, scalar legacy, fallback performance, all competitors or all inputs. Earlier failed guards remain retained.
The additive factory preserves original source bytes; implementation remains a research prototype.
