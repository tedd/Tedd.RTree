# Duration / observation factorial

Descriptive diagnostic medians in microseconds per complete 64-query batch. Both 10,000-entry fixtures and exact original/R21 libraries. Three processes per cell do not establish independence, statistical significance or universal stability. All earlier failures remain.

| Arm | Distribution | Source | Median | Minimum | Maximum | Slow observations |
|---|---|---|---:|---:|---:|---:|
| quiet100 | uniform | original | 77.858 | 77.598 | 78.594 | 0/3 |
| quiet100 | uniform | r21 | 78.917 | 78.667 | 80.532 | 0/3 |
| quiet100 | clustered | original | 47.671 | 42.555 | 56.089 | 0/3 |
| quiet100 | clustered | r21 | 48.854 | 47.412 | 61.286 | 0/3 |
| quiet300 | uniform | original | 77.990 | 77.762 | 86.363 | 0/3 |
| quiet300 | uniform | r21 | 79.712 | 76.246 | 79.783 | 0/3 |
| quiet300 | clustered | original | 45.050 | 42.739 | 55.525 | 0/3 |
| quiet300 | clustered | r21 | 41.930 | 41.376 | 54.650 | 0/3 |
| observed100 | uniform | original | 79.492 | 75.222 | 250.786 | 1/3 |
| observed100 | uniform | r21 | 75.498 | 74.491 | 83.537 | 0/3 |
| observed100 | clustered | original | 58.694 | 43.855 | 266.449 | 1/3 |
| observed100 | clustered | r21 | 45.930 | 42.808 | 50.878 | 0/3 |
| observed300 | uniform | original | 78.869 | 77.730 | 79.265 | 0/3 |
| observed300 | uniform | r21 | 74.510 | 74.326 | 79.912 | 0/3 |
| observed300 | clustered | original | 43.497 | 42.650 | 46.971 | 0/3 |
| observed300 | clustered | r21 | 42.107 | 40.563 | 42.898 | 0/3 |

| Distribution | Source | 300/100 quiet | 300/100 observed | Observer/quiet 100 | Observer/quiet 300 | Interaction |
|---|---|---:|---:|---:|---:|---:|
| uniform | original | 1.0017 | 0.9922 | 1.0210 | 1.0113 | 0.9905 |
| uniform | r21 | 1.0101 | 0.9869 | 0.9567 | 0.9347 | 0.9771 |
| clustered | original | 0.9450 | 0.7411 | 1.2312 | 0.9655 | 0.7842 |
| clustered | r21 | 0.8583 | 0.9168 | 0.9402 | 1.0042 | 1.0682 |

No adoption gate or library speedup follows from this factorial. Duration/observer hypotheses require consistent contrasts across the other factor; interactions and absent failure reproduction restrict attribution. Frozen slow thresholds: uniform >150 us, clustered >100 us. No observations excluded.
