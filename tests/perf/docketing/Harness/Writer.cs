// =====================================================================================
//  Docketing perf harness. The bulk write runner shared by load-assets, m3 and m8: four write paths over the SDK, the throttle loop
//  (Retry-After waited, never retried without waiting; sustained throttling stops the run, exit code 3) and the per-run statistics.
//  Adapted from the throughput spike (BulkScenarios.RunCellAsync).
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;

namespace Spaarke.Docketing.PerfHarness;

internal enum WritePath { Single, ExecuteMultiple, CreateMultiple, UpsertMultiple }

internal static class WritePaths
{
    public static WritePath Parse(string s) => s.ToLowerInvariant() switch
    {
        "single" => WritePath.Single,
        "executemultiple" => WritePath.ExecuteMultiple,
        "createmultiple" => WritePath.CreateMultiple,
        "upsertmultiple" => WritePath.UpsertMultiple,
        _ => throw new ArgumentException($"Unknown write path '{s}'."),
    };
}

internal sealed record WriteSpec(string Label, string Table, WritePath Path, int Dop, int MaxThrottles, int MaxFailures, bool Progress = true);

internal sealed class CellStats
{
    public const string RetriesExhaustedCode = "retries-exhausted";
    private readonly object _gate = new();
    public List<double> Latencies { get; } = new();
    public int Requests, FailedRequests, RowsOk, RowsFailed, RetryAfterCount, RetryAfterMissing, ThrottleTotal, RetriesExhausted;
    public double RetryAfterTotalS, RetryAfterMaxS;
    public Dictionary<int, int> ThrottleByCode { get; } = new();
    public Dictionary<string, int> Failures { get; } = new();

    public void AddRequest(RequestOutcome o)
    {
        lock (_gate)
        {
            Requests++;
            RowsOk += o.RowsOk;
            RowsFailed += o.RowsFailed;
            if (o.Ok) Latencies.Add(o.LatencyMs);
            if (!o.Ok || o.RowsFailed > 0)
            {
                FailedRequests++;
                if (o.ErrorCode == RetriesExhaustedCode) RetriesExhausted++;
                var key = $"{o.ErrorCode}:{o.ErrorText}";
                Failures[key] = Failures.GetValueOrDefault(key) + 1;
            }
        }
    }

    public void AddThrottle(Throttle t, int partialRowsOk, int partialRowsFailed)
    {
        lock (_gate)
        {
            ThrottleTotal++;
            RowsOk += partialRowsOk;
            RowsFailed += partialRowsFailed;
            ThrottleByCode[t.Code] = ThrottleByCode.GetValueOrDefault(t.Code) + 1;
            RetryAfterCount++;
            if (t.RetryAfterMissing) RetryAfterMissing++;
            RetryAfterTotalS += t.RetryAfterMissing ? 0 : t.RetryAfter.TotalSeconds;
            RetryAfterMaxS = Math.Max(RetryAfterMaxS, t.RetryAfterMissing ? 0 : t.RetryAfter.TotalSeconds);
        }
    }

    public int Throttles { get { lock (_gate) return ThrottleTotal; } }
    public int FailedRequestCount { get { lock (_gate) return FailedRequests; } }
    public int RowsOkNow { get { lock (_gate) return RowsOk; } }
    public string FailureSummary { get { lock (_gate) return string.Join(" | ", Failures.Select(kv => $"{kv.Value}x {kv.Key}")); } }
}

internal sealed record WriteResult(CellStats Stats, double WallS, bool AbortedThrottling, bool AbortedFailures, int EffectiveDop, int DopHintStart, int DopHintEnd)
{
    public double RowsPerS => WallS > 0 ? Stats.RowsOk / WallS : 0;
    public int ExitCode => AbortedThrottling || Stats.RetriesExhausted > 0 ? 3 : AbortedFailures ? 2 : 0;
}

internal static class Writer
{
    private const int MaxThrottleRetriesPerBatch = 8;

    public static async Task<WriteResult> RunAsync(HarnessContext ctx, WriteSpec spec, IEnumerable<Entity[]> batches, int batchCount, CancellationToken outer = default)
    {
        var stats = new CellStats();
        var hintStart = ctx.SdkHint;
        var dop = Math.Max(1, spec.Dop);
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var abortedThrottling = false;
        var abortedFailures = false;
        var wall = Stopwatch.StartNew();
        var lastPrint = Stopwatch.StartNew();
        try
        {
            await Parallel.ForEachAsync(batches, new ParallelOptions { MaxDegreeOfParallelism = dop, CancellationToken = abort.Token }, async (batch, ct) =>
            {
                var current = batch;
                for (var attempt = 0; attempt <= MaxThrottleRetriesPerBatch; attempt++)
                {
                    var outcome = await SendAsync(ctx, spec, current, ct);
                    if (outcome.Throttled is { } throttle)
                    {
                        stats.AddThrottle(throttle, outcome.RowsOk, outcome.RowsFailed);
                        if (stats.Throttles >= spec.MaxThrottles) { abortedThrottling = true; abort.Cancel(); return; }
                        current = outcome.Remaining ?? current;
                        await Task.Delay(Backoff.Wait(throttle, attempt), ct); // never retry without waiting
                        continue;
                    }
                    stats.AddRequest(outcome);
                    if (stats.FailedRequestCount >= spec.MaxFailures) { abortedFailures = true; abort.Cancel(); }
                    if (spec.Progress && lastPrint.Elapsed > TimeSpan.FromSeconds(10))
                    {
                        lock (lastPrint)
                        {
                            if (lastPrint.Elapsed > TimeSpan.FromSeconds(10))
                            {
                                lastPrint.Restart();
                                Console.WriteLine($"  [{spec.Label}] {stats.RowsOkNow:N0} rows so far, {wall.Elapsed.TotalSeconds:0}s, throttles={stats.Throttles}, failed requests={stats.FailedRequestCount}");
                            }
                        }
                    }
                    return;
                }
                // Every retry was throttled: that is sustained throttling, so the run stops and reports it, whatever --max-throttles says.
                stats.AddRequest(new RequestOutcome { ErrorCode = CellStats.RetriesExhaustedCode, ErrorText = "throttled past the retry limit", RowsFailed = current.Length });
                abortedThrottling = true;
                abort.Cancel();
            });
        }
        catch (OperationCanceledException) when (abortedThrottling || abortedFailures) { /* stopped on purpose */ }
        wall.Stop();
        if (abortedThrottling) Console.WriteLine($"ABORT [{spec.Label}]: sustained throttling ({stats.Throttles} throttles). Stop and report to the owner.");
        if (abortedFailures) Console.WriteLine($"ABORT [{spec.Label}]: {stats.FailedRequestCount} failed requests. First failures: {stats.FailureSummary}");
        return new WriteResult(stats, wall.Elapsed.TotalSeconds, abortedThrottling, abortedFailures, Math.Min(dop, Math.Max(1, batchCount)), hintStart, ctx.SdkHint);
    }

    /// <summary>One request over the chosen path. A throttle is reported, never retried here.</summary>
    internal static async Task<RequestOutcome> SendAsync(HarnessContext ctx, WriteSpec spec, Entity[] batch, CancellationToken ct)
    {
        ctx.Audit.Write($"{spec.Path} into {spec.Table}");
        var sw = Stopwatch.StartNew();
        try
        {
            switch (spec.Path)
            {
                case WritePath.Single:
                    {
                        var created = 0;
                        foreach (var e in batch) { await ctx.Service.CreateAsync(e, ct); created++; }
                        return new RequestOutcome { Ok = true, RowsOk = created, LatencyMs = sw.Elapsed.TotalMilliseconds };
                    }
                case WritePath.CreateMultiple:
                    {
                        var response = (CreateMultipleResponse)await ctx.Service.ExecuteAsync(new CreateMultipleRequest { Targets = Targets(spec.Table, batch) }, ct);
                        return new RequestOutcome { Ok = true, RowsOk = response.Ids.Length, LatencyMs = sw.Elapsed.TotalMilliseconds };
                    }
                case WritePath.UpsertMultiple:
                    {
                        var response = (UpsertMultipleResponse)await ctx.Service.ExecuteAsync(new UpsertMultipleRequest { Targets = Targets(spec.Table, batch) }, ct);
                        return new RequestOutcome { Ok = true, RowsOk = response.Results.Length, LatencyMs = sw.Elapsed.TotalMilliseconds };
                    }
                case WritePath.ExecuteMultiple:
                    return await ExecuteMultipleAsync(ctx, batch, sw, ct);
                default: throw new InvalidOperationException();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A single-path request may already have created some rows of its (one-row) batch list: for Single, count what was created is not
            // knowable here, so a failure is a failed request with every row of it counted failed.
            var o = SdkTransport.Classify(ex, sw.Elapsed.TotalMilliseconds);
            return o.Throttled is null ? o with { RowsFailed = batch.Length } : o;
        }
    }

    private static EntityCollection Targets(string table, Entity[] batch) => new(batch.ToList()) { EntityName = table };

    private static async Task<RequestOutcome> ExecuteMultipleAsync(HarnessContext ctx, Entity[] batch, Stopwatch sw, CancellationToken ct)
    {
        var request = new ExecuteMultipleRequest
        {
            Settings = new ExecuteMultipleSettings { ContinueOnError = true, ReturnResponses = false }, // only faulted items come back
            Requests = new OrganizationRequestCollection(),
        };
        foreach (var e in batch) request.Requests.Add(new CreateRequest { Target = e });
        var response = (ExecuteMultipleResponse)await ctx.Service.ExecuteAsync(request, ct);
        var latency = sw.Elapsed.TotalMilliseconds;
        if (!response.IsFaulted) return new RequestOutcome { Ok = true, RowsOk = batch.Length, LatencyMs = latency };

        var faults = response.Responses.Where(r => r.Fault is not null).ToList();
        var throttled = faults.Where(r => ThrottleCodes.IsThrottle(r.Fault.ErrorCode)).ToList();
        if (throttled.Count > 0)
        {
            // Retry only the throttled items; items that failed otherwise are counted failed, the rest succeeded.
            var first = throttled[0].Fault;
            var missing = !(first.ErrorDetails.TryGetValue("Retry-After", out var raw) && raw is TimeSpan);
            var after = missing ? TimeSpan.Zero : (TimeSpan)first.ErrorDetails["Retry-After"];
            var retryIdx = throttled.Select(r => r.RequestIndex).ToHashSet();
            var remaining = batch.Where((_, idx) => retryIdx.Contains(idx)).ToArray();
            var hardFaults = faults.Count - throttled.Count;
            return new RequestOutcome
            {
                LatencyMs = latency,
                RowsOk = batch.Length - faults.Count,
                RowsFailed = hardFaults,
                ErrorCode = first.ErrorCode.ToString(CultureInfo.InvariantCulture),
                ErrorText = hardFaults > 0 ? "item faults besides throttles" : null,
                Remaining = remaining,
                Throttled = new Throttle(first.ErrorCode, after, missing),
            };
        }
        var firstFault = faults[0].Fault;
        return new RequestOutcome
        {
            Ok = true,
            RowsOk = batch.Length - faults.Count,
            RowsFailed = faults.Count,
            LatencyMs = latency,
            ErrorCode = firstFault.ErrorCode.ToString(CultureInfo.InvariantCulture),
            ErrorText = SdkTransport.Short(firstFault.Message),
        };
    }
}
