# Sampled-thread and generated-code diagnostic

Final64-query batch sums and observed consumer code versions. Method address ranges/tiers come from captured runtime method events; PCs come from sampled stacks. Managed thread samples are not on-CPU samples, call counts, CPU-seconds or individual latency. UTC boundaries are approximate; each100ms final group has few samples. No exclusions, cost subtraction or quiet-regime substitution.

| Label | Source | Batch us | Slow >150us | Final consumer tier samples | Observed median cadence ms |
|---|---|---:|---|---|---:|
| delay-000 | original | 81.698 | False | {} | 31.363 |
| delay-001 | specialized | 84.684 | False | {'OptimizedTier1': 19} | 31.507 |
| delay-002 | original | 104.071 | False | {} | 31.222 |
| delay-003 | specialized | 82.613 | False | {} | 31.647 |
| delay-004 | original | 95.345 | False | {'OptimizedTier1': 16} | 31.317 |
| delay-005 | specialized | 111.914 | False | {'OptimizedTier1': 19} | 31.584 |
| delay-006 | specialized | 98.918 | False | {} | 31.706 |
| delay-007 | specialized | 83.949 | False | {} | 31.613 |
| delay-008 | original | 78.942 | False | {'OptimizedTier1': 17} | 31.548 |
| delay-009 | specialized | 80.151 | False | {'OptimizedTier1': 18} | 31.563 |
| delay-010 | original | 81.358 | False | {'OptimizedTier1': 19} | 31.924 |
| delay-011 | original | 78.326 | False | {} | 31.759 |

All 12 captures completed. No reported event loss: True. Exact outputs and OS High/affinity4 checks pass. The collector ran on logical31. Requested10ms cadence does not establish actual10ms sampling; observed intervals are retained. Full calibration clocks, all samples, method metadata and disassembly remain available.

A sampled version association does not alone establish the promotion-delay cause or quantify its complete overhead. The specialized and original large implementations use the same search source. Retain all earlier performance failures. No adoption follows from this diagnostic.

Frozen delay contrast: inconclusive. Default slow reproduction: False. Every treated worker has direct optimized consumer samples: False. No slow observation occurs in either arm. Some treated stacks have no separate consumer frame, which is unavailable evidence for the predefined gate; do not count it as an optimized sample or relax the gate.
