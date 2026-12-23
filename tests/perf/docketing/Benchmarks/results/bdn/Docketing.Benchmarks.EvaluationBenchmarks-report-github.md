```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.405
  [Host]  : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
  Short12 : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

Job=Short12  IterationCount=12  LaunchCount=1  
WarmupCount=4  

```
| Method                                                                                                    | Mean         | Error       | StdDev      | Median       | P95          | Ops/s (1 thread) | Gen0     | Gen1   | Allocated  |
|---------------------------------------------------------------------------------------------------------- |-------------:|------------:|------------:|-------------:|-------------:|-----------------:|---------:|-------:|-----------:|
| &#39;Production path: one Action, ALL release rules in the context (asset of the busiest key)&#39;                |   312.588 μs |  14.5153 μs |  10.4955 μs |   310.748 μs |   329.768 μs |            3,199 |  29.2969 | 7.8125 |  479.85 KB |
| &#39;Index path: one Action, RulesFor(trigger, office, ip) (busiest key)&#39;                                     |     6.009 μs |   0.3080 μs |   0.2227 μs |     6.043 μs |     6.212 μs |          166,405 |   0.8240 |      - |   13.53 KB |
| &#39;Busiest key (real max): one Action (type cycles over the key&#39;s triggers) vs the key&#39;s candidate set&#39;     |    31.218 μs |   1.3205 μs |   1.0310 μs |    31.686 μs |    32.258 μs |           32,032 |   3.9063 | 0.1221 |   65.15 KB |
| &#39;Mean-size key (real): one Action (type cycles over the key&#39;s triggers) vs the key&#39;s candidate set&#39;       |     8.378 μs |   0.2394 μs |   0.1731 μs |     8.375 μs |     8.658 μs |          119,356 |   1.0376 |      - |   17.77 KB |
| &#39;573-candidate key (scaled): one Action (type cycles over the key&#39;s triggers) vs the key&#39;s candidate set&#39; |   143.634 μs |   8.4026 μs |   6.0756 μs |   140.967 μs |   154.632 μs |            6,962 |  12.2070 | 1.9531 |   206.4 KB |
| &#39;Busiest key (real max): asset = every trigger once, rules from the index&#39;                                |   894.430 μs |  58.0108 μs |  45.2910 μs |   907.785 μs |   944.363 μs |            1,118 | 105.4688 |      - | 1741.83 KB |
| &#39;Mean-size key (real): asset = every trigger once, rules from the index&#39;                                  |   150.327 μs |  11.3354 μs |   8.8499 μs |   150.251 μs |   162.127 μs |            6,652 |  15.6250 |      - |   268.9 KB |
| &#39;573-candidate key (scaled): asset = every trigger once, rules from the index&#39;                            | 3,011.652 μs | 651.8107 μs | 508.8909 μs | 3,122.158 μs | 3,569.586 μs |              332 | 250.0000 |      - | 4219.52 KB |
