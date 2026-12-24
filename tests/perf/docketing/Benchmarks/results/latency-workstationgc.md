# M1 per-call latency, one thread

Machine: CPU AMD Ryzen 9 9950X 16-Core Processor; logical processors 32; RAM 61.7 GB available to the process; Microsoft Windows 10.0.26300 (X64); .NET 10.0.16; GC workstation, concurrent off; latency mode Batch; build Release

Method: each call is timed with Stopwatch.GetTimestamp. 3s warm-up (tiered JIT settles), then 8s of timed calls (at most 2,000,000) cycling through 88 input variants; GC pauses are included. Percentiles are over individual calls. 'Asset' rows are one asset evaluation, so their ops/s is assets per second per core.

| Operation | Calls | Ops/s | p50 | p95 | p99 | p99.9 | max |
|---|---|---|---|---|---|---|---|
| All release rules, one Action (busiest key) | 28,653 | 3,582 | 277.4 us | 434.7 us | 731.5 us | 1.29 ms | 6.28 ms |
| All release rules, one Action, scaled release of 5,000 rules | 2,702 | 338 | 2.52 ms | 5.34 ms | 7.24 ms | 11.14 ms | 12.58 ms |
| All release rules, one Action, scaled release of 17,213 rules (71,720 index entries) | 288 | 36 | 23.61 ms | 58.80 ms | 119.25 ms | 134.40 ms | 134.40 ms |
| Index path, one Action (busiest key) | 691,574 | 86,447 | 3.0 us | 33.1 us | 203.6 us | 525.7 us | 4.19 ms |
| Index path, one Action, scaled release of 5,000 rules | 198,815 | 24,849 | 6.0 us | 99.4 us | 606.6 us | 3.01 ms | 13.46 ms |
| Index path, one Action, scaled release of 17,213 rules | 55,741 | 6,966 | 13.2 us | 274.4 us | 2.80 ms | 14.51 ms | 43.53 ms |
| Busiest key (real max), one Action vs candidate set | 331,951 | 41,494 | 18.5 us | 42.5 us | 89.7 us | 201.4 us | 1.07 ms |
| Mean-size key (real), one Action vs candidate set | 1,192,423 | 149,053 | 4.9 us | 14.3 us | 31.0 us | 121.8 us | 672.6 us |
| 573-candidate key (scaled), one Action vs candidate set | 73,080 | 9,135 | 100.5 us | 198.6 us | 322.1 us | 502.2 us | 1.11 ms |
| Busiest key (real max), asset = every trigger once | 3,839 | 480 | 1.73 ms | 4.52 ms | 6.31 ms | 13.42 ms | 27.74 ms |
| Mean-size key (real), asset = every trigger once | 14,378 | 1,797 | 545.1 us | 921.8 us | 1.28 ms | 1.80 ms | 2.65 ms |
| 573-candidate key (scaled), asset = every trigger once | 2,202 | 275 | 3.15 ms | 8.73 ms | 11.02 ms | 13.16 ms | 13.46 ms |
| Index path, asset = every trigger once, scaled release of 17,213 rules (busiest key) | 272 | 34 | 27.52 ms | 47.05 ms | 57.95 ms | 61.45 ms | 61.45 ms |
