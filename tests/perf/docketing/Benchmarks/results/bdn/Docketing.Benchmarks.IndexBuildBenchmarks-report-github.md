```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.405
  [Host]  : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
  Short12 : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

Job=Short12  IterationCount=12  LaunchCount=1  
WarmupCount=4  

```
| Method                                        | Dataset      | Mean      | Error     | StdDev    | Median    | P95       | Ops/s (1 thread) | Gen0     | Gen1    | Gen2    | Allocated |
|---------------------------------------------- |------------- |----------:|----------:|----------:|----------:|----------:|-----------------:|---------:|--------:|--------:|----------:|
| **&#39;CompiledRuleIndex.Build over parsed content&#39;** | **Entries71720** | **19.991 ms** | **1.2789 ms** | **0.9985 ms** | **19.974 ms** | **21.389 ms** |               **50** | **125.0000** | **62.5000** |       **-** |   **5.22 MB** |
| **&#39;CompiledRuleIndex.Build over parsed content&#39;** | **Real**         |  **1.502 ms** | **0.0729 ms** | **0.0569 ms** |  **1.484 ms** |  **1.583 ms** |              **666** |  **60.5469** | **58.5938** | **58.5938** |   **1.34 MB** |
| **&#39;CompiledRuleIndex.Build over parsed content&#39;** | **Rules5000**    |  **5.889 ms** | **0.7845 ms** | **0.6125 ms** |  **5.719 ms** |  **6.603 ms** |              **170** |  **39.0625** | **23.4375** | **23.4375** |   **2.02 MB** |
