# M1 multi-core throughput (workstation GC)

Machine: CPU AMD Ryzen 9 9950X 16-Core Processor; logical processors 32; RAM 61.7 GB available to the process; Microsoft Windows 10.0.26300 (X64); .NET 10.0.16; GC workstation, concurrent off; latency mode Batch; build Release

Method: N dedicated threads, each looping the operation over the 88 variants (own counter, shared immutable release and index) for 4s after a 1.5s warm-up; ops/s is total calls / wall time. 'Scaling' is total ops/s over the 1-thread figure; 'Efficiency' is scaling / threads. Logical processors include hyper-threads.

| Operation | Threads | Total ops/s | Ops/s per thread | Scaling vs 1 thread | Efficiency |
|---|---|---|---|---|---|
| Busiest key (real max), one Action vs candidate set | 1 | 21,886 | 21,886 | 1.00x | 100% |
| Busiest key (real max), one Action vs candidate set | 2 | 50,100 | 25,050 | 2.29x | 114% |
| Busiest key (real max), one Action vs candidate set | 4 | 85,063 | 21,266 | 3.89x | 97% |
| Busiest key (real max), one Action vs candidate set | 8 | 126,189 | 15,774 | 5.77x | 72% |
| Busiest key (real max), one Action vs candidate set | 16 | 121,672 | 7,605 | 5.56x | 35% |
| Busiest key (real max), one Action vs candidate set | 32 | 97,779 | 3,056 | 4.47x | 14% |
| Busiest key (real max), asset = every trigger once | 1 | 968 | 968 | 1.00x | 100% |
| Busiest key (real max), asset = every trigger once | 2 | 1,780 | 890 | 1.84x | 92% |
| Busiest key (real max), asset = every trigger once | 4 | 3,245 | 811 | 3.35x | 84% |
| Busiest key (real max), asset = every trigger once | 8 | 4,951 | 619 | 5.11x | 64% |
| Busiest key (real max), asset = every trigger once | 16 | 5,729 | 358 | 5.92x | 37% |
| Busiest key (real max), asset = every trigger once | 32 | 4,452 | 139 | 4.60x | 14% |
| 573-candidate key (scaled), one Action vs candidate set | 1 | 6,231 | 6,231 | 1.00x | 100% |
| 573-candidate key (scaled), one Action vs candidate set | 2 | 10,787 | 5,394 | 1.73x | 87% |
| 573-candidate key (scaled), one Action vs candidate set | 4 | 17,613 | 4,403 | 2.83x | 71% |
| 573-candidate key (scaled), one Action vs candidate set | 8 | 24,484 | 3,061 | 3.93x | 49% |
| 573-candidate key (scaled), one Action vs candidate set | 16 | 26,693 | 1,668 | 4.28x | 27% |
| 573-candidate key (scaled), one Action vs candidate set | 32 | 17,732 | 554 | 2.85x | 9% |
| 573-candidate key (scaled), asset = every trigger once | 1 | 317 | 317 | 1.00x | 100% |
| 573-candidate key (scaled), asset = every trigger once | 2 | 666 | 333 | 2.10x | 105% |
| 573-candidate key (scaled), asset = every trigger once | 4 | 1,136 | 284 | 3.59x | 90% |
| 573-candidate key (scaled), asset = every trigger once | 8 | 1,877 | 235 | 5.92x | 74% |
| 573-candidate key (scaled), asset = every trigger once | 16 | 2,099 | 131 | 6.62x | 41% |
| 573-candidate key (scaled), asset = every trigger once | 32 | 1,527 | 48 | 4.82x | 15% |
