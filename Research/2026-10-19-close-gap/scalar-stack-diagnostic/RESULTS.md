# Sampled-thread and generated-code diagnostic

Final64-query batch sums and observed consumer code versions. Method address ranges/tiers come from captured runtime method events; PCs come from sampled stacks. Managed thread samples are not on-CPU samples, call counts, CPU-seconds or individual latency. UTC boundaries are approximate; each100ms final group has few samples. No exclusions, cost subtraction or quiet-regime substitution.

| Label | Source | Batch us | Slow >150us | Final consumer tier samples | Observed median cadence ms |
|---|---|---:|---|---|---:|
| 000 | specialized | 268.684 | True | {'QuickJitted': 19} | 31.752 |
| 001 | specialized | 84.605 | False | {'OptimizedTier1': 21} | 31.439 |
| 002 | original | 92.266 | False | {'OptimizedTier1': 19} | 31.600 |
| 003 | specialized | 80.935 | False | {'OptimizedTier1': 17} | 31.357 |
| 004 | original | 84.389 | False | {'OptimizedTier1': 15} | 31.985 |
| 005 | original | 75.860 | False | {'OptimizedTier1': 19} | 31.741 |

All 6 captures completed. No reported event loss: True. Exact outputs and OS High/affinity4 checks pass. The collector ran on logical31. Requested10ms cadence does not establish actual10ms sampling; observed intervals are retained. Full calibration clocks, all samples, method metadata and disassembly remain available.

A sampled version association does not alone establish the promotion-delay cause or quantify its complete overhead. The specialized and original large implementations use the same search source. Retain all earlier performance failures. No adoption follows from this diagnostic.
