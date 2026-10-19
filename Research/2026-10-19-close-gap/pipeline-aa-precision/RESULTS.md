# Matched primed-callback placement controls

Microseconds per construction or materialized/consumed64-query batch. A/B are parent-side labels only; exact same executable, arguments, dependencies, input and runtime configuration within each placement/regime. Three processes per label. New matched callback-primer protocol; all priming data excluded from ranking. No retry/exclusion/core replacement or source treatment.

| Logical CPU | Runtime | Distribution | Operation | A median | B median | B/A | Within [.95,1.05] |
|---:|---|---|---|---:|---:|---:|---|
| 2 | default | uniform | build | 13.461 | 14.110 | 1.0483 | True |
| 2 | default | uniform | queries | 9.513 | 8.721 | 0.9167 | False |
| 2 | default | clustered | build | 15.462 | 15.318 | 0.9907 | True |
| 2 | default | clustered | queries | 5.790 | 5.605 | 0.9680 | True |
| 2 | fullopts | uniform | build | 14.676 | 13.832 | 0.9425 | False |
| 2 | fullopts | uniform | queries | 9.058 | 8.995 | 0.9930 | True |
| 2 | fullopts | clustered | build | 14.945 | 16.546 | 1.1071 | False |
| 2 | fullopts | clustered | queries | 6.208 | 6.996 | 1.1269 | False |
| 2 | native | uniform | build | 17.779 | 17.543 | 0.9867 | True |
| 2 | native | uniform | queries | 13.145 | 12.913 | 0.9823 | True |
| 2 | native | clustered | build | 20.813 | 21.489 | 1.0325 | True |
| 2 | native | clustered | queries | 11.417 | 11.250 | 0.9853 | True |
| 16 | default | uniform | build | 13.557 | 13.617 | 1.0044 | True |
| 16 | default | uniform | queries | 8.158 | 8.387 | 1.0280 | True |
| 16 | default | clustered | build | 14.863 | 14.646 | 0.9854 | True |
| 16 | default | clustered | queries | 5.999 | 6.010 | 1.0018 | True |
| 16 | fullopts | uniform | build | 13.569 | 13.752 | 1.0135 | True |
| 16 | fullopts | uniform | queries | 8.928 | 9.095 | 1.0187 | True |
| 16 | fullopts | clustered | build | 14.752 | 15.248 | 1.0336 | True |
| 16 | fullopts | clustered | queries | 6.159 | 6.442 | 1.0460 | True |
| 16 | native | uniform | build | 17.256 | 16.964 | 0.9831 | True |
| 16 | native | uniform | queries | 12.560 | 13.016 | 1.0363 | True |
| 16 | native | clustered | build | 21.562 | 21.816 | 1.0118 | True |
| 16 | native | clustered | queries | 10.997 | 12.623 | 1.1478 | False |

Logical2: 8/12 controls pass. Qualified in this bounded scope: False. Largest absolute alias difference 12.69%. Regime precision passes: {'default': False, 'fullopts': False, 'native': True}.

Logical16: 11/12 controls pass. Qualified in this bounded scope: False. Largest absolute alias difference 14.78%. Regime precision passes: {'default': True, 'fullopts': True, 'native': False}.

Observer: 1456 samples; 0.141% of one logical CPU, <=1% quality pass True. Minimum lifetime coverage 99.999%; maximum interval 1.121s. Minimum available RAM 68.47GiB, <10% available in 0 samples.

Actual logical2/sibling3: 36/36 workers overlap >10% sibling busy. Across the entire phase, that sibling is >10% busy in664/1456 samples, max100.0%.
Actual logical16/sibling17: 36/36 workers overlap >10% sibling busy. Across the entire phase, that sibling is >10% busy in451/1456 samples, max81.7%.

Approximately aligned whole-process lifetimes include startup/validation/warmup/calibration; not query-only or causal evidence. One-Hz sampling misses shorter events. Phase inventories omit processes exiting before final inventory. No cache/bandwidth/frequency/PMU data. No exclusions or observer-cost subtraction.

Only1000-entry uniform/clustered fixtures and exact new normalized/native workers in this epoch. No confidence/independence/Tier1/universal precision claim or all-competitor/source adoption.
Passing descriptive controls are not statistical precision bounds or proof of Tier1. No complete competitor matrix/source promotion follows, and all earlier rejected outcomes remain.
