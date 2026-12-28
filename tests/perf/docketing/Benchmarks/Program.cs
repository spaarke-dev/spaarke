using BenchmarkDotNet.Running;
using Docketing.Benchmarks;

// M1 (spaarke-rules-engine-r1 task 017). Custom modes first, anything else goes to BenchmarkDotNet:
//   profile | retained | latency | parallel     measurements BenchmarkDotNet does not give (see Modes.cs)
//   --filter * ...                              BenchmarkDotNet (EvaluationBenchmarks, IndexBuildBenchmarks, BundleLoadBenchmarks)
if (args.Length > 0)
{
    // The measurement box is shared with other sessions: run the custom modes at high priority (BenchmarkDotNet does the same for its own runs).
    try
    {
        System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.High;
    }
    catch (Exception)
    {
    }

    switch (args[0])
    {
        case "profile":
            Modes.Profile();
            return;
        case "retained":
            Modes.Retained();
            return;
        case "latency":
            Modes.Latency();
            return;
        case "parallel":
            Modes.Parallel();
            return;
    }
}

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
