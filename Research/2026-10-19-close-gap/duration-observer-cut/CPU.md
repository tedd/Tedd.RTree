# Captured slow-block CPU accounting

Only D24 final query blocks with directly captured CPU counters. Earlier quiet failures have no CPU clock evidence. OS accounting and observer boundary work limit precision; CPU time is not cycles, instruction attribution, or proof of the executing JIT code version.

| Source | Distribution | Process/block | Query group | Wall us | Thread us | Thread/wall | Process/wall | GC0/1/2 |
|---|---|---|---|---:|---:|---:|---:|---|
| original | clustered | 73424/2 | query0 | 1.863 | 1.907 | 1.024 | 1.024 | 0/0/0 |
| original | clustered | 73424/2 | query1 | 1.782 | 1.907 | 1.070 | 1.070 | 0/0/0 |
| original | clustered | 73424/2 | query2 | 50.291 | 53.406 | 1.062 | 1.062 | 0/0/0 |
| original | clustered | 73424/2 | query3 | 212.513 | 213.623 | 1.005 | 1.005 | 0/0/0 |
| original | uniform | 63044/0 | query0 | 3.147 | 3.338 | 1.061 | 1.061 | 0/0/0 |
| original | uniform | 63044/0 | query1 | 4.469 | 4.768 | 1.067 | 1.067 | 0/0/0 |
| original | uniform | 63044/0 | query2 | 69.542 | 76.294 | 1.097 | 1.097 | 0/0/0 |
| original | uniform | 63044/0 | query3 | 173.628 | 152.588 | 0.879 | 0.879 | 0/0/0 |
