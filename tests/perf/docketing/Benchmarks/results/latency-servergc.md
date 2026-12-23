# M1 per-call latency, one thread

Machine: CPU AMD Ryzen 9 9950X 16-Core Processor; logical processors 32; RAM 61.7 GB available to the process; Microsoft Windows 10.0.26300 (X64); .NET 10.0.16; GC server, concurrent off; latency mode Batch; build Release

Method: each call is timed with Stopwatch.GetTimestamp. 3s warm-up (tiered JIT settles), then 8s of timed calls (at most 2,000,000) cycling through 88 input variants; GC pauses are included. Percentiles are over individual calls. 'Asset' rows are one asset evaluation, so their ops/s is assets per second per core.

| Operation | Calls | Ops/s | p50 | p95 | p99 | p99.9 | max |
|---|---|---|---|---|---|---|---|
| Production path, all release rules, one Action (busiest key) | 20,172 | 2,521 | 344.0 us | 602.8 us | 1.08 ms | 2.56 ms | 55.46 ms |
| Production path, all release rules, one Action, scaled release of 5,000 rules | 1,241 | 155 | 6.36 ms | 8.55 ms | 10.59 ms | 14.93 ms | 61.85 ms |
| Production path, all release rules, one Action, scaled release of 17,213 rules (71,720 index entries) | 233 | 29 | 33.10 ms | 44.18 ms | 71.12 ms | 90.58 ms | 90.58 ms |
| Index path, one Action (busiest key) | 931,193 | 116,399 | 3.7 us | 29.7 us | 50.2 us | 177.6 us | 112.62 ms |
| Busiest key (real max), one Action vs candidate set | 188,386 | 23,548 | 32.2 us | 73.5 us | 169.3 us | 433.1 us | 63.00 ms |
| Mean-size key (real), one Action vs candidate set | 708,200 | 88,525 | 7.7 us | 23.9 us | 46.1 us | 270.4 us | 65.99 ms |
| 573-candidate key (scaled), one Action vs candidate set | 43,095 | 5,387 | 150.6 us | 306.9 us | 530.4 us | 1.16 ms | 72.85 ms |
| Busiest key (real max), asset = every trigger once | 6,397 | 799 | 874.4 us | 3.71 ms | 4.43 ms | 14.54 ms | 59.13 ms |
| Mean-size key (real), asset = every trigger once | 45,002 | 5,625 | 152.7 us | 289.6 us | 467.3 us | 927.4 us | 61.72 ms |
| 573-candidate key (scaled), asset = every trigger once | 2,004 | 250 | 2.72 ms | 12.47 ms | 16.59 ms | 21.89 ms | 31.54 ms |
| Index path, asset = every trigger once, scaled release of 17,213 rules (busiest key) | 678 | 85 | 8.78 ms | 39.57 ms | 44.50 ms | 51.94 ms | 51.94 ms |
