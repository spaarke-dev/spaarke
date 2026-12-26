// =====================================================================================
//  THROWAWAY SPIKE HARNESS (spaarke-data-onboarding-r1 task 003). NOT product code.
//  Scenarios: env-facts, bulk, matrix, retry-probe, id-order, delete-all.
//  Every write targets the temporary table sprk_onboardingspike with synthetic rows only.
//  Not part of Spaarke.sln, src/ or tests/. Removed at project wrap-up (task 090).
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Onboarding.ThroughputSpike;

internal sealed record CellSpec(
    TransportKind Transport, Message Message, int Size, string Dop, KeyMode Keys, int Rows, string Tag,
    int InjectDupes = 0, bool ObserveChanges = false);

internal sealed class CellStats
{
    private readonly object _gate = new();
    public List<double> Latencies { get; } = new();
    public int Requests, FailedRequests, RowsOk, Created, Updated, RetryAfterCount, RetryAfterMissing, ThrottleTotal;
    public double RetryAfterTotalS, RetryAfterMaxS;
    public Dictionary<int, int> ThrottleByCode { get; } = new();
    public Dictionary<string, int> Failures { get; } = new();
    public List<(int Rows, double? Remaining)> Sequence { get; } = new();
    public int? LastDopHeader;

    public void AddRequest(RequestOutcome o, int rows, bool recordSequence)
    {
        lock (_gate)
        {
            Requests++;
            if (o.DopHintHeader is { } h) LastDopHeader = h;
            if (o.Ok)
            {
                RowsOk += o.RowsOk;
                if (o.Created >= 0) Created += o.Created;
                if (o.Updated >= 0) Updated += o.Updated;
                Latencies.Add(o.LatencyMs);
                if (recordSequence) Sequence.Add((rows, o.TimeRemainingHeader));
            }
            else
            {
                FailedRequests++;
                var key = $"{o.ErrorCode}:{o.ErrorText}";
                Failures[key] = Failures.GetValueOrDefault(key) + 1;
            }
        }
    }

    public void AddThrottle(Throttle t)
    {
        lock (_gate)
        {
            ThrottleTotal++;
            ThrottleByCode[t.Code] = ThrottleByCode.GetValueOrDefault(t.Code) + 1;
            RetryAfterCount++;
            if (t.RetryAfterMissing) RetryAfterMissing++;
            RetryAfterTotalS += t.RetryAfter.TotalSeconds;
            RetryAfterMaxS = Math.Max(RetryAfterMaxS, t.RetryAfter.TotalSeconds);
        }
    }
}

internal sealed record CellResult(bool Throttled, bool Aborted, int RowsOk);

/// <summary>Logs the server's DOP hint at start and every 15 minutes (and at the end) to results/dop-hint-*.csv.</summary>
internal sealed class HintMonitor : IAsyncDisposable
{
    private readonly SpikeContext _ctx;
    private readonly CsvOut _csv;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public HintMonitor(SpikeContext ctx, string scenario)
    {
        _ctx = ctx;
        _csv = new CsvOut(ctx, $"dop-hint-{scenario}", "utc", "elapsed_min", "sdk_recommended_dop", "webapi_x_ms_dop_hint", "event");
        Sample("start");
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
            try { while (await timer.WaitForNextTickAsync(_cts.Token)) Sample("15-minute"); }
            catch (OperationCanceledException) { /* normal stop */ }
        });
    }

    private void Sample(string ev)
    {
        var hint = _ctx.Service.RecommendedDegreesOfParallelism;
        var header = _ctx.GetWebApiDopHintAsync().GetAwaiter().GetResult();
        _csv.Row(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), _clock.Elapsed.TotalMinutes, hint, header, ev);
        Console.WriteLine($"[dop-hint] {ev}: RecommendedDegreesOfParallelism={hint}, x-ms-dop-hint header={header} after {_clock.Elapsed.TotalMinutes:0.0} min");
    }

    public async ValueTask DisposeAsync()
    {
        Sample("end");
        _cts.Cancel();
        await _loop;
        _csv.Dispose();
        _cts.Dispose();
    }
}

internal static class BulkScenarios
{
    private const int MaxThrottleRetriesPerBatch = 8;

    private static readonly string[] BulkHeader =
    {
        "utc", "transport", "message", "keys", "rows_per_request", "dop", "dop_hint_start", "dop_hint_end", "affinity_cookie",
        "rows_planned", "rows_ok", "requests", "requests_failed", "wall_s", "rows_per_s", "p50_ms", "p95_ms", "p99_ms",
        "throttle_2147015902_requests", "throttle_2147015903_exec_time", "throttle_2147015898_concurrency",
        "retry_after_count", "retry_after_total_s", "retry_after_max_s", "retry_after_header_missing", "wait_share_pct",
        "server_ms_per_row", "derivation", "created", "updated", "dupes_removed", "sdk_throttle_log_hits",
        "observe_sample", "observe_existed_before", "observe_version_changed", "tag", "failure_summary",
    };

    // ---------------------------------------------------------------- env-facts

    public static async Task EnvFactsAsync(SpikeContext ctx)
    {
        using var csv = new CsvOut(ctx, "env-facts", "fact", "value");
        void Fact(string name, object? value) { csv.Row(name, value); Console.WriteLine($"  {name} = {value}"); }

        Fact("sdk_version", ctx.Service.SdkVersionProperty);
        Fact("sdk_recommended_dop", ctx.Service.RecommendedDegreesOfParallelism);
        Fact("webapi_x_ms_dop_hint_first_call", await ctx.GetWebApiDopHintAsync());
        for (var i = 0; i < 5; i++) Fact($"webapi_x_ms_dop_hint_sample_{i + 1}", await ctx.GetWebApiDopHintAsync());
        Fact("affinity_cookie_enabled", ctx.AffinityCookie);
        Fact("client_logical_cores", Environment.ProcessorCount);
        ThreadPool.GetMinThreads(out var minWorker, out var minIo);
        Fact("client_threadpool_min_worker", minWorker);
        Fact("client_threadpool_min_io", minIo);
        Fact("row_budget_used", ctx.Budget.Used);

        using (var who = await ctx.SendWebApiAsync(HttpMethod.Get, "WhoAmI"))
        {
            Fact("webapi_whoami_status", (int)who.StatusCode);
            Fact("webapi_header_x_ms_dop_hint", WebApiTransport.Header(who, "x-ms-dop-hint"));
            Fact("webapi_header_time_remaining_present", WebApiTransport.Header(who, "x-ms-ratelimit-time-remaining-xrm-requests") is not null);
            Fact("webapi_header_time_remaining", WebApiTransport.Header(who, "x-ms-ratelimit-time-remaining-xrm-requests"));
            Fact("webapi_header_burst_remaining", WebApiTransport.Header(who, "x-ms-ratelimit-burst-remaining-xrm-requests"));
        }

        var version = await GetJsonAsync(ctx, "RetrieveVersion");
        Fact("org_version", version?.RootElement.TryGetProperty("Version", out var v) == true ? v.GetString() : null);

        var org = await GetJsonAsync(ctx, "organizations?$select=organizationid,isauditenabled");
        if (org?.RootElement.GetProperty("value").EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } o)
        {
            Fact("organization_id", o.GetProperty("organizationid").GetString());
            Fact("organization_audit_enabled", o.GetProperty("isauditenabled").GetBoolean());
        }

        var table = await GetJsonAsync(ctx, $"EntityDefinitions(LogicalName='{Names.Table}')?$select=OwnershipType,IsAuditEnabled");
        Fact("spike_table_exists", table is not null);
        if (table is not null)
        {
            Fact("spike_table_ownership", table.RootElement.GetProperty("OwnershipType").GetString());
            Fact("spike_table_audit_enabled", table.RootElement.GetProperty("IsAuditEnabled").GetProperty("Value").GetBoolean());
            var attrs = await GetJsonAsync(ctx, $"EntityDefinitions(LogicalName='{Names.Table}')/Attributes?$select=LogicalName");
            Fact("spike_table_column_count", attrs?.RootElement.GetProperty("value").GetArrayLength());
            var keys = await GetJsonAsync(ctx, $"EntityDefinitions(LogicalName='{Names.Table}')/Keys?$select=SchemaName,EntityKeyIndexStatus");
            if (keys is not null)
                foreach (var k in keys.RootElement.GetProperty("value").EnumerateArray())
                    Fact("key_" + k.GetProperty("SchemaName").GetString(), k.GetProperty("EntityKeyIndexStatus").GetString());
            Fact("spike_table_row_count", await CountRowsAsync(ctx));
        }
        Console.WriteLine($"Wrote {csv.Path}");
    }

    private static async Task<JsonDocument?> GetJsonAsync(SpikeContext ctx, string relative)
    {
        using var resp = await ctx.SendWebApiAsync(HttpMethod.Get, relative);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
    }

    public static async Task<int> CountRowsAsync(SpikeContext ctx)
    {
        var total = 0;
        var query = new QueryExpression(Names.Table) { ColumnSet = new ColumnSet(Names.IdAttribute), PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 } };
        while (true)
        {
            var page = await ctx.Service.RetrieveMultipleAsync(query);
            total += page.Entities.Count;
            if (!page.MoreRecords) return total;
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    // ---------------------------------------------------------------- parents

    /// <summary>Seeds PARENT-0000..0099 once, with a name-based id and the key columns, so both the alternate-key bind and the GUID bind resolve the same row.</summary>
    public static async Task EnsureParentsAsync(SpikeContext ctx)
    {
        var query = new QueryExpression(Names.Table) { ColumnSet = new ColumnSet(Names.SourceId), PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 } };
        query.Criteria.AddCondition(Names.SourceSystem, ConditionOperator.Equal, Names.Spike);
        query.Criteria.AddCondition(Names.SourceId, ConditionOperator.Like, Names.ParentPrefix + "%");
        var existing = (await ctx.Service.RetrieveMultipleAsync(query)).Entities.Select(e => e.GetAttributeValue<string>(Names.SourceId)).ToHashSet();
        var missing = Enumerable.Range(0, Names.ParentCount).Where(j => !existing.Contains(RowFactory.ParentSourceId(j)))
            .Select(j => RowFactory.Make("PARENT", j, sourceId: RowFactory.ParentSourceId(j), withParent: false)).ToList();
        if (missing.Count == 0) return;
        ctx.Budget.Reserve(missing.Count, "parent seed");
        var outcome = await new SdkTransport(ctx).SendAsync(Message.Create, missing, KeyMode.Guid, CancellationToken.None);
        if (!outcome.Ok) throw new InvalidOperationException($"Parent seed failed: {outcome.ErrorCode} {outcome.ErrorText}");
        Console.WriteLine($"Seeded {missing.Count} parent rows.");
    }

    // ---------------------------------------------------------------- bulk / matrix

    public static async Task<int> RunBulkAsync(SpikeContext ctx, Args args)
    {
        var spec = new CellSpec(
            Enum.Parse<TransportKind>(args.Get("transport", "sdk"), ignoreCase: true),
            Enum.Parse<Message>(args.Get("message", "create"), ignoreCase: true),
            args.GetInt("size", 500),
            args.Get("dop", "1"),
            Enum.Parse<KeyMode>(args.Get("keys", "alternate"), ignoreCase: true),
            args.GetInt("rows", 1000),
            args.Get("tag") ?? throw new ArgumentException("bulk needs --tag (unique per create run; reuse the same tag for an idempotent re-run)."),
            args.GetInt("inject-dupes", 0),
            args.Has("observe-changes"));
        await using var hint = new HintMonitor(ctx, "bulk");
        using var csv = new CsvOut(ctx, "bulk", BulkHeader);
        var result = await RunCellAsync(ctx, spec, csv, CancellationToken.None);
        Console.WriteLine($"Wrote {csv.Path}");
        return result.Aborted ? 3 : 0;
    }

    public static async Task<int> RunMatrixAsync(SpikeContext ctx, Args args)
    {
        var transports = args.Get("transport", "sdk").Equals("both", StringComparison.OrdinalIgnoreCase)
            ? new[] { TransportKind.Sdk, TransportKind.WebApi }
            : new[] { Enum.Parse<TransportKind>(args.Get("transport", "sdk"), ignoreCase: true) };
        var messages = args.Get("messages", "create,upsert").Split(',').Select(s => Enum.Parse<Message>(s, true)).ToArray();
        var sizes = args.Get("sizes", "100,500,1000").Split(',').Select(int.Parse).ToArray();
        var dops = args.Get("dops", "1,hint").Split(',');
        var keyModes = args.Get("key-modes", "alternate,guid").Split(',').Select(s => Enum.Parse<KeyMode>(s, true)).ToArray();
        var run = args.Get("run", "r1");
        var factor = args.GetInt("rows-factor", 2);
        var minRows = args.GetInt("min-rows", 1000);

        var cells = (from t in transports
                     from m in messages
                     from s in sizes
                     from d in dops
                     from k in keyModes
                     select new CellSpec(t, m, s, d, k, args.GetInt("rows", Math.Max(s * factor, minRows)),
                         $"{run}-{(t == TransportKind.Sdk ? "s" : "w")}{(m == Message.Create ? "c" : "u")}{s}d{d}{(k == KeyMode.Alternate ? "a" : "g")}")).ToList();
        var planned = cells.Sum(c => c.Rows);
        Console.WriteLine($"Matrix: {cells.Count} cells, {planned} rows planned, row budget {ctx.Budget.Used}/{ctx.Budget.Cap} used.");
        if (ctx.Budget.Used + planned > ctx.Budget.Cap) throw new InvalidOperationException("The planned matrix would exceed the row cap; narrow it with --sizes/--messages/--dops/--key-modes/--rows.");
        if (args.Has("plan-only")) { foreach (var c in cells) Console.WriteLine($"  {c.Tag}: {c.Rows} rows"); return 0; }

        await using var hint = new HintMonitor(ctx, "matrix");
        using var csv = new CsvOut(ctx, "matrix", BulkHeader);
        foreach (var cell in cells)
        {
            var result = await RunCellAsync(ctx, cell, csv, CancellationToken.None);
            if (result.Aborted) { Console.WriteLine("Matrix stopped: sustained throttling."); return 3; }
        }
        Console.WriteLine($"Wrote {csv.Path}");
        return 0;
    }

    public static async Task<CellResult> RunCellAsync(SpikeContext ctx, CellSpec spec, CsvOut csv, CancellationToken outer)
    {
        await EnsureParentsAsync(ctx);
        ctx.Budget.Reserve(spec.Rows, $"cell {spec.Tag}");

        ITransport transport = spec.Transport == TransportKind.Sdk ? new SdkTransport(ctx) : new WebApiTransport(ctx);
        var hintStart = await ctx.CurrentHintAsync();
        var dop = spec.Dop.Equals("hint", StringComparison.OrdinalIgnoreCase) ? Math.Max(1, hintStart) : int.Parse(spec.Dop, CultureInfo.InvariantCulture);

        var generated = Enumerable.Range(0, spec.Rows).Select(i => RowFactory.Make(spec.Tag, i)).ToList();
        if (spec.InjectDupes > 0) generated.AddRange(generated.Take(spec.InjectDupes));
        var (rows, removed) = RowFactory.Dedupe(generated);
        var batches = rows.Chunk(spec.Size).ToList();

        string[] sample = rows.Take(50).Select(r => r.SourceId).ToArray();
        Dictionary<string, long>? before = spec.ObserveChanges ? await ReadVersionsAsync(ctx, sample) : null;

        var stats = new CellStats();
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(outer);
        const int maxThrottles = 10;
        var aborted = false;
        var wall = Stopwatch.StartNew();
        try
        {
            await Parallel.ForEachAsync(batches, new ParallelOptions { MaxDegreeOfParallelism = dop, CancellationToken = abort.Token }, async (batch, ct) =>
            {
                for (var attempt = 0; attempt <= MaxThrottleRetriesPerBatch; attempt++)
                {
                    var outcome = await transport.SendAsync(spec.Message, batch, spec.Keys, ct);
                    if (outcome.Throttled is { } throttle)
                    {
                        stats.AddThrottle(throttle);
                        if (stats.ThrottleTotal >= maxThrottles) { aborted = true; abort.Cancel(); return; }
                        // Wait the server's Retry-After (never retry without waiting); a missing header waits 5 s.
                        var wait = throttle.RetryAfterMissing || throttle.RetryAfter <= TimeSpan.Zero ? TimeSpan.FromSeconds(5) : throttle.RetryAfter;
                        await Task.Delay(wait, ct);
                        continue;
                    }
                    stats.AddRequest(outcome, batch.Length, dop == 1);
                    return;
                }
                stats.AddRequest(new RequestOutcome { ErrorCode = "retries-exhausted", ErrorText = "throttled past the retry limit" }, batch.Length, false);
            });
        }
        catch (OperationCanceledException) when (aborted) { /* stopped on sustained throttling */ }
        wall.Stop();

        Dictionary<string, long>? after = spec.ObserveChanges && !aborted ? await ReadVersionsAsync(ctx, sample) : null;
        var wallS = wall.Elapsed.TotalSeconds;
        var (serverMs, derivation) = Derive(stats, spec.Transport, dop);
        var existedBefore = before?.Count;
        var changed = before is not null && after is not null ? before.Count(kv => after.TryGetValue(kv.Key, out var v) && v != kv.Value) : (int?)null;

        csv.Row(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), transport.Name, spec.Message.ToString().ToLowerInvariant(), spec.Keys.ToString().ToLowerInvariant(),
            spec.Size, dop, hintStart, await ctx.CurrentHintAsync(), ctx.AffinityCookie ? "on" : "off",
            spec.Rows, stats.RowsOk, stats.Requests, stats.FailedRequests, wallS, wallS > 0 ? stats.RowsOk / wallS : 0,
            Stat.Percentile(stats.Latencies, 50), Stat.Percentile(stats.Latencies, 95), Stat.Percentile(stats.Latencies, 99),
            stats.ThrottleByCode.GetValueOrDefault(ThrottleCodes.Requests), stats.ThrottleByCode.GetValueOrDefault(ThrottleCodes.ExecutionTime), stats.ThrottleByCode.GetValueOrDefault(ThrottleCodes.Concurrency),
            stats.RetryAfterCount, stats.RetryAfterTotalS, stats.RetryAfterMaxS, stats.RetryAfterMissing, wallS > 0 ? 100.0 * stats.RetryAfterTotalS / (wallS * dop) : 0,
            serverMs, derivation, stats.Created, stats.Updated, removed, ctx.SdkLog.ThrottleLogHits,
            before is null ? null : sample.Length, existedBefore, changed, spec.Tag,
            string.Join(" | ", stats.Failures.Select(kv => $"{kv.Value}x {kv.Key}")));

        Console.WriteLine($"[{spec.Tag}] {transport.Name} {spec.Message} size={spec.Size} dop={dop} keys={spec.Keys}: {stats.RowsOk}/{spec.Rows} rows in {wallS:0.0}s " +
                          $"({(wallS > 0 ? stats.RowsOk / wallS : 0):0.0} rows/s), p50={Stat.Percentile(stats.Latencies, 50):0} ms, throttles={stats.ThrottleTotal}, failed requests={stats.FailedRequests}");
        if (aborted) Console.WriteLine("ABORT: sustained throttling. Stop and report to the owner (escalation trigger 4).");
        return new CellResult(stats.ThrottleTotal > 0, aborted, stats.RowsOk);
    }

    /// <summary>Server ms per row. Header-delta from successive x-ms-ratelimit-time-remaining-xrm-requests samples (Web API, DOP 1), else single-request latency at DOP 1.</summary>
    private static (double? Ms, string Derivation) Derive(CellStats s, TransportKind transport, int dop)
    {
        if (dop != 1) return (null, "not derivable at dop>1: use the dop=1 row with the same message, size and keys");
        if (transport == TransportKind.WebApi)
        {
            var costs = new List<double>();
            for (var i = 1; i < s.Sequence.Count; i++)
            {
                var (rows, remaining) = s.Sequence[i];
                var prev = s.Sequence[i - 1].Remaining;
                if (remaining is { } cur && prev is { } p && p - cur > 0 && rows > 0) costs.Add((p - cur) * 1000.0 / rows);
            }
            if (costs.Count > 0)
                return (costs.Average(), $"header-delta: mean of {costs.Count} successive x-ms-ratelimit-time-remaining-xrm-requests differences (seconds) per row; window recovery and server switching can distort");
        }
        if (s.Latencies.Count == 0 || s.Requests == 0) return (null, "no successful request");
        var meanRows = (double)s.RowsOk / s.Latencies.Count;
        return (Stat.Percentile(s.Latencies, 50) / meanRows, "latency: single-request p50 at dop 1 divided by rows per request; includes the network round trip, so it overstates server time");
    }

    private static async Task<Dictionary<string, long>> ReadVersionsAsync(SpikeContext ctx, string[] sourceIds)
    {
        var query = new QueryExpression(Names.Table) { ColumnSet = new ColumnSet(Names.SourceId, "versionnumber") };
        query.Criteria.AddCondition(Names.SourceSystem, ConditionOperator.Equal, Names.Spike);
        query.Criteria.AddCondition(Names.SourceId, ConditionOperator.In, sourceIds.Cast<object>().ToArray());
        var rows = await ctx.Service.RetrieveMultipleAsync(query);
        return rows.Entities.ToDictionary(e => e.GetAttributeValue<string>(Names.SourceId), e => e.GetAttributeValue<long>("versionnumber"));
    }

    // ---------------------------------------------------------------- id-order

    /// <summary>Open question 5: are CreateMultipleResponse.Ids returned in target order? 100 named rows per channel.</summary>
    public static async Task IdOrderAsync(SpikeContext ctx, Args args)
    {
        var run = args.Get("run", DateTime.UtcNow.ToString("HHmmss", CultureInfo.InvariantCulture));
        const int count = 100;
        using var csv = new CsvOut(ctx, "id-order", "channel", "requested", "ids_returned", "in_order_matches", "mismatches", "in_order");
        foreach (var kind in new[] { TransportKind.Sdk, TransportKind.WebApi })
        {
            ctx.Budget.Reserve(count, $"id-order {kind}");
            ITransport transport = kind == TransportKind.Sdk ? new SdkTransport(ctx) : new WebApiTransport(ctx);
            var tag = $"ORD{run}{(kind == TransportKind.Sdk ? "S" : "W")}";
            // Plain create with no key columns: the order check must not depend on key handling.
            var rows = Enumerable.Range(1, count).Select(i => RowFactory.Make(tag, i, withParent: false) with { SourceSystem = "ORDER", SourceId = $"{tag}-{i:D4}", Name = $"{tag}-{i:D4}" }).ToList();
            var outcome = await transport.SendAsync(Message.Create, rows, KeyMode.Alternate, CancellationToken.None);
            if (!outcome.Ok || outcome.Ids is null) { csv.Row(transport.Name, count, 0, 0, 0, "request failed: " + outcome.ErrorText); continue; }

            var query = new QueryExpression(Names.Table) { ColumnSet = new ColumnSet("sprk_name"), PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 } };
            query.Criteria.AddCondition(Names.IdAttribute, ConditionOperator.In, outcome.Ids.Cast<object>().ToArray());
            var nameById = (await ctx.Service.RetrieveMultipleAsync(query)).Entities.ToDictionary(e => e.Id, e => e.GetAttributeValue<string>("sprk_name"));
            var matches = 0;
            for (var i = 0; i < outcome.Ids.Length; i++)
                if (nameById.TryGetValue(outcome.Ids[i], out var name) && name == rows[i].Name) matches++;
            csv.Row(transport.Name, count, outcome.Ids.Length, matches, outcome.Ids.Length - matches, matches == count);
            Console.WriteLine($"id-order {transport.Name}: {matches}/{count} ids match the target order");
        }
        Console.WriteLine($"Wrote {csv.Path}");
    }

    // ---------------------------------------------------------------- retry-probe

    /// <summary>
    /// Forces a service protection 429 on purpose, gently: a burst of cheap WhoAmI reads above the per-server concurrency limit
    /// (run with --affinity on so the burst lands on one web server). Each 429 is recorded, the server's Retry-After is waited,
    /// and only then is the request retried. Stops on its own after a handful of throttles.
    /// </summary>
    public static async Task<int> RetryProbeAsync(SpikeContext ctx, Args args)
    {
        var burst = args.GetInt("burst", 80);
        if (!ctx.AffinityCookie) Console.WriteLine("NOTE: affinity cookie is off, so the burst spreads over web servers and may not reach the per-server concurrency limit. Use --affinity on for this probe.");
        await using var hint = new HintMonitor(ctx, "retry-probe");
        using var csv = new CsvOut(ctx, "retry-probe", "stage", "requests_sent", "http_429", "error_code", "retry_after_s", "waited_s", "retried_ok", "note");

        var responses = await Task.WhenAll(Enumerable.Range(0, burst).Select(async attempt =>
        {
            try
            {
                using var r = await ctx.SendWebApiAsync(HttpMethod.Get, "WhoAmI");
                var body = r.IsSuccessStatusCode ? "" : await r.Content.ReadAsStringAsync();
                var code = r.IsSuccessStatusCode ? 0 : WebApiTransport.ErrorCodeFromBody(body, out _);
                return (Status: (int)r.StatusCode, Code: code, After: r.Headers.RetryAfter?.Delta);
            }
            catch (Exception) { return (Status: -1, Code: 0, After: (TimeSpan?)null); }
        }));
        var throttled = responses.Where(r => r.Status == 429).ToList();
        Console.WriteLine($"burst: {burst} concurrent WhoAmI, {throttled.Count} throttled");
        if (throttled.Count == 0)
        {
            csv.Row("burst", burst, 0, null, null, null, null, "no 429 observed in this environment at this burst size");
        }
        else
        {
            foreach (var group in throttled.GroupBy(t => (t.Code, After: t.After ?? TimeSpan.Zero)))
                csv.Row("burst", burst, group.Count(), group.Key.Code, group.Key.After.TotalSeconds, null, null, "throttled in burst");
            var longest = throttled.Max(t => t.After ?? TimeSpan.Zero);
            var wait = longest <= TimeSpan.Zero ? TimeSpan.FromSeconds(5) : longest;
            Console.WriteLine($"waiting the server's Retry-After ({wait.TotalSeconds:0.0} s) before retrying");
            await Task.Delay(wait);
            var ok = 0;
            foreach (var _ in throttled.Take(5))
            {
                using var r = await ctx.SendWebApiAsync(HttpMethod.Get, "WhoAmI");
                if (r.IsSuccessStatusCode) ok++;
            }
            csv.Row("retry-after-wait", Math.Min(5, throttled.Count), 0, null, wait.TotalSeconds, wait.TotalSeconds, ok, "retried only after waiting Retry-After");
        }

        if (args.Has("ramp"))
        {
            var tag = $"ramp{DateTime.UtcNow:HHmmss}";
            using var bulk = new CsvOut(ctx, "retry-probe-ramp", BulkHeader);
            foreach (var dop in new[] { "1", "2", "4", "8", "16" })
            {
                var cell = new CellSpec(TransportKind.Sdk, Message.Create, 500, dop, KeyMode.Alternate, 1000, $"{tag}d{dop}");
                var result = await RunCellAsync(ctx, cell, bulk, CancellationToken.None);
                if (result.Throttled || result.Aborted) { Console.WriteLine($"ramp stopped at dop {dop}: throttle observed."); break; }
            }
        }
        return 0;
    }

    // ---------------------------------------------------------------- delete-all

    /// <summary>M-ON-12 shape: time deleting every row of the spike table (children first, then parents). Methods: bulkdelete (async job) or executemultiple.</summary>
    public static async Task DeleteAllAsync(SpikeContext ctx, Args args)
    {
        var method = args.Get("method", "bulkdelete").ToLowerInvariant();
        using var csv = new CsvOut(ctx, "delete-all", "method", "phase", "rows_before", "seconds", "rows_per_s", "rows_after", "note");
        var total = await CountRowsAsync(ctx);
        Console.WriteLine($"delete-all ({method}): {total} rows to delete");
        foreach (var (phase, childrenOnly) in new[] { ("children", true), ("parents", false) })
        {
            var before = await CountRowsAsync(ctx);
            if (before == 0) { csv.Row(method, phase, 0, 0, 0, 0, "nothing to delete"); continue; }
            var query = new QueryExpression(Names.Table) { ColumnSet = new ColumnSet(false) };
            if (childrenOnly) query.Criteria.AddCondition(Names.Parent, ConditionOperator.NotNull);
            var sw = Stopwatch.StartNew();
            var note = method == "bulkdelete" ? await BulkDeleteJobAsync(ctx, query) : await ExecuteMultipleDeleteAsync(ctx, query, args.GetInt("dop", Math.Max(1, ctx.Service.RecommendedDegreesOfParallelism)));
            sw.Stop();
            var after = await CountRowsAsync(ctx);
            var deleted = before - after;
            csv.Row(method, phase, before, sw.Elapsed.TotalSeconds, sw.Elapsed.TotalSeconds > 0 ? deleted / sw.Elapsed.TotalSeconds : 0, after, note);
            Console.WriteLine($"  {phase}: {deleted} rows in {sw.Elapsed.TotalSeconds:0.0}s ({after} left). {note}");
        }
        Console.WriteLine($"Wrote {csv.Path}");
    }

    private static async Task<string> BulkDeleteJobAsync(SpikeContext ctx, QueryExpression query)
    {
        var request = new BulkDeleteRequest
        {
            JobName = $"throughput-spike-delete-{DateTime.UtcNow:HHmmss}",
            QuerySet = new[] { query },
            StartDateTime = DateTime.UtcNow,
            SendEmailNotification = false,
            ToRecipients = Array.Empty<Guid>(),
            CCRecipients = Array.Empty<Guid>(),
            RecurrencePattern = string.Empty,
        };
        var response = (BulkDeleteResponse)await ctx.Service.ExecuteAsync(request);
        for (var i = 0; i < 2000; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            // The job id is the bulk delete operation's id or its async operation id depending on the platform version: match either.
            var poll = new QueryExpression("bulkdeleteoperation") { ColumnSet = new ColumnSet("statecode", "statuscode", "successcount", "failurecount") };
            poll.Criteria.FilterOperator = LogicalOperator.Or;
            poll.Criteria.AddCondition("bulkdeleteoperationid", ConditionOperator.Equal, response.JobId);
            poll.Criteria.AddCondition("asyncoperationid", ConditionOperator.Equal, response.JobId);
            var job = (await ctx.Service.RetrieveMultipleAsync(poll)).Entities.FirstOrDefault();
            if (job is null) continue;
            var status = job.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
            if (status is 30 or 31 or 32) // Succeeded, Failed, Canceled
                return $"bulk delete job status {status}, success {job.GetAttributeValue<int>("successcount")}, failure {job.GetAttributeValue<int>("failurecount")}";
        }
        return "bulk delete job still running after 4000 s polling";
    }

    private static async Task<string> ExecuteMultipleDeleteAsync(SpikeContext ctx, QueryExpression query, int dop)
    {
        var ids = new List<Guid>();
        query.PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 };
        while (true)
        {
            var page = await ctx.Service.RetrieveMultipleAsync(query);
            ids.AddRange(page.Entities.Select(e => e.Id));
            if (!page.MoreRecords) break;
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
        var failures = 0;
        await Parallel.ForEachAsync(ids.Chunk(1000), new ParallelOptions { MaxDegreeOfParallelism = dop }, async (chunk, ct) =>
        {
            var multiple = new ExecuteMultipleRequest
            {
                Settings = new ExecuteMultipleSettings { ContinueOnError = true, ReturnResponses = false },
                Requests = new OrganizationRequestCollection(),
            };
            foreach (var id in chunk) multiple.Requests.Add(new Microsoft.Xrm.Sdk.Messages.DeleteRequest { Target = new EntityReference(Names.Table, id) });
            var response = (Microsoft.Xrm.Sdk.Messages.ExecuteMultipleResponse)await ctx.Service.ExecuteAsync(multiple, ct);
            if (response.IsFaulted) Interlocked.Increment(ref failures);
        });
        return $"executemultiple batches of 1000 at dop {dop}; batches with faults: {failures}";
    }
}
