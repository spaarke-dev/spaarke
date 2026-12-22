# M1 per-call latency, one thread

Machine: CPU AMD Ryzen 9 9950X 16-Core Processor; logical processors 32; RAM 61.7 GB available to the process; Microsoft Windows 10.0.26300 (X64); .NET 10.0.16; GC workstation, concurrent off; latency mode Batch; build Release

Method: each call is timed with Stopwatch.GetTimestamp. 3s warm-up (tiered JIT settles), then 8s of timed calls (at most 2,000,000) cycling through 88 input variants; GC pauses are included. Percentiles are over individual calls. 'Asset' rows are one asset evaluation, so their ops/s is assets per second per core.

| Operation | Calls | Ops/s | p50 | p95 | p99 | p99.9 | max |
|---|---|---|---|---|---|---|---|
| Production path, all release rules, one Action (busiest key) | 22,257 | 2,782 | 328.5 us | 558.0 us | 877.2 us | 1.31 ms | 2.08 ms |
| Production path, all release rules, one Action, scaled release of 5,000 rules | 1,388 | 173 | 5.74 ms | 7.69 ms | 8.53 ms | 9.30 ms | 9.48 ms |
| Production path, all release rules, one Action, scaled release of 17,213 rules (71,720 index entries) | 203 | 25 | 33.84 ms | 88.89 ms | 143.97 ms | 172.56 ms | 172.56 ms |
| Index path, one Action (busiest key) | 1,066,208 | 133,276 | 3.6 us | 28.3 us | 47.0 us | 161.3 us | 3.20 ms |
| Busiest key (real max), one Action vs candidate set | 209,212 | 26,151 | 32.0 us | 66.3 us | 150.6 us | 278.3 us | 1.43 ms |
| Mean-size key (real), one Action vs candidate set | 780,353 | 97,544 | 7.9 us | 24.0 us | 42.8 us | 184.0 us | 942.8 us |
| 573-candidate key (scaled), one Action vs candidate set | 48,175 | 6,022 | 147.5 us | 270.0 us | 439.9 us | 686.4 us | 2.34 ms |
| Busiest key (real max), asset = every trigger once | 7,035 | 879 | 820.3 us | 3.76 ms | 4.38 ms | 5.50 ms | 7.24 ms |
| Mean-size key (real), asset = every trigger once | 49,965 | 6,246 | 148.8 us | 219.1 us | 321.8 us | 411.8 us | 1.21 ms |
| 573-candidate key (scaled), asset = every trigger once | 2,279 | 285 | 2.71 ms | 11.51 ms | 12.48 ms | 15.07 ms | 25.45 ms |
| Index path, asset = every trigger once, scaled release of 17,213 rules (busiest key) | 716 | 89 | 8.28 ms | 37.70 ms | 41.87 ms | 54.39 ms | 54.39 ms |
