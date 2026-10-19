# Exact Hilbert prefix screen

Fresh matched median microseconds per construction or complete materialized/consumed64-query batch. Three processes per cell; descriptive, not independent/significant or individual-query latency evidence. All60 workers completed exact outputs at High priority/affinity4. No excluded or repeated observations.

| Runtime | Distribution | Workspace | Operation | Baseline | Prefix | Prefix/baseline | Guard <=1.05 |
|---|---|---|---|---:|---:|---:|---|
| default | uniform | False | build | 20.107 | 16.327 | 0.8120 | True |
| default | uniform | False | queries | 13.073 | 11.443 | 0.8754 | True |
| default | uniform | True | build | 16.916 | 15.843 | 0.9366 | True |
| default | uniform | True | queries | 11.158 | 11.128 | 0.9973 | True |
| default | clustered | False | build | 16.933 | 16.622 | 0.9816 | True |
| default | clustered | False | queries | 7.945 | 8.262 | 1.0399 | True |
| default | clustered | True | build | 15.861 | 15.904 | 1.0027 | True |
| default | clustered | True | queries | 8.634 | 8.726 | 1.0107 | True |
| fullopts | uniform | False | build | 15.667 | 15.661 | 0.9997 | True |
| fullopts | uniform | False | queries | 9.577 | 9.302 | 0.9713 | True |
| fullopts | uniform | True | build | 16.602 | 16.255 | 0.9791 | True |
| fullopts | uniform | True | queries | 9.971 | 9.658 | 0.9687 | True |
| fullopts | clustered | False | build | 15.767 | 17.500 | 1.1099 | False |
| fullopts | clustered | False | queries | 6.648 | 7.443 | 1.1196 | False |
| fullopts | clustered | True | build | 16.919 | 16.739 | 0.9893 | True |
| fullopts | clustered | True | queries | 6.738 | 7.255 | 1.0767 | False |

Primary FullOpts uniform construction ratio 0.9997 (<=.95): False. Every guard passes: False. Source disposition: rejected.

| Runtime | Distribution | Operation | Prefix | Static Rust | Prefix/Rust | >=10% lower time |
|---|---|---|---:|---:|---:|---|
| default | uniform | build | 16.327 | 17.104 | 0.9546 | False |
| default | uniform | queries | 11.443 | 11.700 | 0.9780 | False |
| default | clustered | build | 16.622 | 20.760 | 0.8007 | True |
| default | clustered | queries | 8.262 | 10.543 | 0.7836 | True |
| fullopts | uniform | build | 15.661 | 16.791 | 0.9327 | False |
| fullopts | uniform | queries | 9.302 | 11.589 | 0.8027 | True |
| fullopts | clustered | build | 17.500 | 20.402 | 0.8578 | True |
| fullopts | clustered | queries | 7.443 | 10.475 | 0.7106 | True |

Separate Rust component: 5/8. This component cannot substitute for a failed primary or guard. Earlier failures remain; no adoption or all-competitor claim.

Host sampler: 423 samples, 0.162% of one logical CPU; quality passes True. Sibling logical3 >10% busy in 283/423 samples, max 100.0%; 56/60 workers overlap. Minimum worker coverage 99.998%; max interval 1.484s. Available memory minimum 66.10GiB; <10% available in 0 samples.

Approximately aligned whole-process lifetimes include startup/validation/warmup/calibration; not query-only or causal evidence. One-Hz sampling misses shorter events. Phase inventories omit processes exiting before final inventory. No cache/bandwidth/frequency/PMU data. No exclusions or observer-cost subtraction.

Exact allocation checks establish unchanged bytes at all tested counts/workspace policies. Numeric and stable-order differential checks pass. Runtime tiers during this quiet screen are not observed and are not inferred from old captures.
