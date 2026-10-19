# Identical-binary placement controls

Microseconds per construction or materialized/consumed64-query batch. A/B are parent-side labels only; exact same executable, arguments, dependencies, input and runtime configuration within each placement/regime. Three processes per label. No retry/exclusion/core replacement or source treatment.

| Logical CPU | Runtime | Distribution | Operation | A median | B median | B/A | Within [.95,1.05] |
|---:|---|---|---|---:|---:|---:|---|
| 2 | default | uniform | build | 13.825 | 14.307 | 1.0348 | True |
| 2 | default | uniform | queries | 10.049 | 10.589 | 1.0537 | False |
| 2 | default | clustered | build | 14.889 | 14.947 | 1.0039 | True |
| 2 | default | clustered | queries | 7.461 | 7.263 | 0.9735 | True |
| 2 | fullopts | uniform | build | 14.476 | 14.564 | 1.0061 | True |
| 2 | fullopts | uniform | queries | 9.002 | 8.962 | 0.9955 | True |
| 2 | fullopts | clustered | build | 15.485 | 15.618 | 1.0086 | True |
| 2 | fullopts | clustered | queries | 6.710 | 6.511 | 0.9704 | True |
| 2 | native | uniform | build | 16.786 | 16.884 | 1.0058 | True |
| 2 | native | uniform | queries | 11.635 | 11.564 | 0.9939 | True |
| 2 | native | clustered | build | 20.379 | 20.329 | 0.9975 | True |
| 2 | native | clustered | queries | 10.446 | 10.446 | 0.9999 | True |
| 16 | default | uniform | build | 13.415 | 14.221 | 1.0601 | False |
| 16 | default | uniform | queries | 10.355 | 9.515 | 0.9189 | False |
| 16 | default | clustered | build | 14.625 | 14.708 | 1.0057 | True |
| 16 | default | clustered | queries | 7.262 | 7.423 | 1.0222 | True |
| 16 | fullopts | uniform | build | 13.481 | 13.664 | 1.0136 | True |
| 16 | fullopts | uniform | queries | 8.820 | 8.836 | 1.0018 | True |
| 16 | fullopts | clustered | build | 15.609 | 15.139 | 0.9699 | True |
| 16 | fullopts | clustered | queries | 6.355 | 6.388 | 1.0052 | True |
| 16 | native | uniform | build | 16.720 | 16.755 | 1.0021 | True |
| 16 | native | uniform | queries | 11.618 | 11.676 | 1.0050 | True |
| 16 | native | clustered | build | 22.891 | 20.325 | 0.8879 | False |
| 16 | native | clustered | queries | 10.426 | 10.453 | 1.0026 | True |

Logical2: 11/12 controls pass. Qualified in this bounded scope: False. Largest absolute alias difference 5.37%. Regime precision passes: {'default': False, 'fullopts': True, 'native': True}.

Logical16: 9/12 controls pass. Qualified in this bounded scope: False. Largest absolute alias difference 11.21%. Regime precision passes: {'default': False, 'fullopts': True, 'native': False}.

Observer: 489 samples; 0.147% of one logical CPU, <=1% quality pass True. Minimum lifetime coverage 99.998%; maximum interval 1.007s. Minimum available RAM 68.02GiB, <10% available in 0 samples.

Actual logical2/sibling3: 28/36 workers overlap >10% sibling busy. Across the entire phase, that sibling is >10% busy in180/489 samples, max90.6%.
Actual logical16/sibling17: 28/36 workers overlap >10% sibling busy. Across the entire phase, that sibling is >10% busy in119/489 samples, max78.5%.

Approximately aligned whole-process lifetimes include startup/validation/warmup/calibration; not query-only or causal evidence. One-Hz sampling misses shorter events. Phase inventories omit processes exiting before final inventory. No cache/bandwidth/frequency/PMU data. No exclusions or observer-cost subtraction.

Only1000-entry uniform/clustered fixtures and exact retained normalized baseline/native binaries in this epoch. Not confidence intervals, independence, universal precision, observed Tier1 or complete competitor confirmation.
Passing descriptive controls are not statistical precision bounds or proof of Tier1. No complete competitor matrix/source promotion follows, and all earlier rejected outcomes remain.
