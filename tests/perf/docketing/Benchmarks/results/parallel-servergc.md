# M1 multi-core throughput (server GC)

Machine: CPU AMD Ryzen 9 9950X 16-Core Processor; logical processors 32; RAM 61.7 GB available to the process; Microsoft Windows 10.0.26300 (X64); .NET 10.0.16; GC server, concurrent off; latency mode Batch; build Release

Method: N dedicated threads, each looping the operation over the 88 variants (own counter, shared immutable release and index) for 4s after a 1.5s warm-up; ops/s is total calls / wall time. 'Scaling' is total ops/s over the 1-thread figure; 'Efficiency' is scaling / threads. Logical processors include hyper-threads.

| Operation | Threads | Total ops/s | Ops/s per thread | Scaling vs 1 thread | Efficiency |
|---|---|---|---|---|---|
| Busiest key (real max), one Action vs candidate set | 1 | 17,974 | 17,974 | 1.00x | 100% |
| Busiest key (real max), one Action vs candidate set | 2 | 48,444 | 24,222 | 2.70x | 135% |
| Busiest key (real max), one Action vs candidate set | 4 | 92,634 | 23,159 | 5.15x | 129% |
| Busiest key (real max), one Action vs candidate set | 8 | 151,381 | 18,923 | 8.42x | 105% |
| Busiest key (real max), one Action vs candidate set | 16 | 220,411 | 13,776 | 12.26x | 77% |
| Busiest key (real max), one Action vs candidate set | 32 | 290,891 | 9,090 | 16.18x | 51% |
| Busiest key (real max), asset = every trigger once | 1 | 898 | 898 | 1.00x | 100% |
| Busiest key (real max), asset = every trigger once | 2 | 1,727 | 864 | 1.92x | 96% |
| Busiest key (real max), asset = every trigger once | 4 | 3,292 | 823 | 3.67x | 92% |
| Busiest key (real max), asset = every trigger once | 8 | 5,468 | 683 | 6.09x | 76% |
| Busiest key (real max), asset = every trigger once | 16 | 8,141 | 509 | 9.07x | 57% |
| Busiest key (real max), asset = every trigger once | 32 | 12,942 | 404 | 14.42x | 45% |
| 573-candidate key (scaled), one Action vs candidate set | 1 | 5,752 | 5,752 | 1.00x | 100% |
| 573-candidate key (scaled), one Action vs candidate set | 2 | 11,415 | 5,707 | 1.98x | 99% |
| 573-candidate key (scaled), one Action vs candidate set | 4 | 20,309 | 5,077 | 3.53x | 88% |
| 573-candidate key (scaled), one Action vs candidate set | 8 | 38,097 | 4,762 | 6.62x | 83% |
| 573-candidate key (scaled), one Action vs candidate set | 16 | 56,390 | 3,524 | 9.80x | 61% |
| 573-candidate key (scaled), one Action vs candidate set | 32 | 77,917 | 2,435 | 13.55x | 42% |
| 573-candidate key (scaled), asset = every trigger once | 1 | 266 | 266 | 1.00x | 100% |
| 573-candidate key (scaled), asset = every trigger once | 2 | 589 | 294 | 2.21x | 111% |
| 573-candidate key (scaled), asset = every trigger once | 4 | 1,361 | 340 | 5.11x | 128% |
| 573-candidate key (scaled), asset = every trigger once | 8 | 2,516 | 315 | 9.45x | 118% |
| 573-candidate key (scaled), asset = every trigger once | 16 | 4,231 | 264 | 15.89x | 99% |
| 573-candidate key (scaled), asset = every trigger once | 32 | 5,586 | 175 | 20.97x | 66% |
