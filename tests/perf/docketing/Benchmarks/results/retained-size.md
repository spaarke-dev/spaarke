# M1 retained size of the compiled index

Machine: CPU AMD Ryzen 9 9950X 16-Core Processor; logical processors 32; RAM 61.7 GB available to the process; Microsoft Windows 10.0.26300 (X64); .NET 10.0.16; GC workstation, concurrent off; latency mode Batch; build Release

Method: bundle bytes are loaded first and kept; the baseline is GC.GetTotalMemory(forceFullCollection) with the bytes live. Content = ReleaseBundleReader.Read result (every compiled rule, calendars, catalog, parameters, signal maps) kept alive; Index = CompiledRuleIndex.Build on top, kept alive. Reported figure is the heap growth after a forced full collection. 'Scaled' datasets clone real rules under new keys.

| Dataset | Rules | Index entries | Bundle bytes | Content heap (MB) | Index heap on top of content (MB) | Content + index (MB) | Per rule (KB) | vs 200 MB ceiling |
|---|---|---|---|---|---|---|---|---|
| Real | 1,491 | 6,427 | 3,179,365 | 9.8 | 0.72 | 10.6 | 7.2 | within |
| Rules5000 (scaled) | 5,000 | 19,817 | 8,792,076 | 20.5 | 0.74 | 21.2 | 4.4 | within |
| Entries71720 (scaled) | 17,213 | 71,729 | 28,504,059 | 56.5 | 1.04 | 57.6 | 3.4 | within |
