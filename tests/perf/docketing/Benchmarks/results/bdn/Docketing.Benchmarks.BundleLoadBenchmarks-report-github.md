```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.405
  [Host]   : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
  Monitor5 : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

Job=Monitor5  IterationCount=5  LaunchCount=1  
RunStrategy=Monitoring  WarmupCount=1  

```
| Method                                                            | Dataset      | Mean       | Error      | StdDev    | Median     | P95        | Gen0       | Gen1      | Gen2      | Allocated |
|------------------------------------------------------------------ |------------- |-----------:|-----------:|----------:|-----------:|-----------:|-----------:|----------:|----------:|----------:|
| **&#39;ReleaseBundleReader.Read (parse + compile + hash all artifacts)&#39;** | **Entries71720** | **1,242.2 ms** |   **388.9 ms** | **101.00 ms** | **1,230.5 ms** | **1,375.9 ms** | **13000.0000** | **3000.0000** | **1000.0000** | **868.93 MB** |
| **&#39;ReleaseBundleReader.Read (parse + compile + hash all artifacts)&#39;** | **Real**         |   **380.7 ms** |   **200.9 ms** |  **52.17 ms** |   **376.4 ms** |   **448.1 ms** |  **3000.0000** | **1000.0000** |         **-** |  **94.16 MB** |
| **&#39;ReleaseBundleReader.Read (parse + compile + hash all artifacts)&#39;** | **Rules5000**    |   **645.8 ms** | **1,140.1 ms** | **296.08 ms** |   **526.4 ms** | **1,021.6 ms** |  **5000.0000** | **1000.0000** |         **-** | **254.81 MB** |
