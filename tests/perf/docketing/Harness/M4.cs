// =====================================================================================
//  Docketing perf harness, task 017. m4: a PROTOTYPE chunked docket build over the tagged Active and In-force synthetic rights, with a forced
//  kill and a resume. m4-verify: counts the written rows per name and reports duplicates, missing rows and chunks re-done.
//  Prototype, DEV, provisional: the real docket build (task 415) does not exist yet. What this measures is the SHAPE the build would have.
//
//  Shape (ADR-052 / ADR-004 candidate: BFF chunked IJobHandler fan-out, qualifying only if every chunk is an independent job):
//    - Each chunk is independent. It reads its rights page (paged FetchXML on the tagged rights in its sprk_sourceid range), builds each right's fact
//      document from the synthetic row (RightMapper, see DocketCore.cs for the mapping and its gaps), evaluates the right's next-cycle and outstanding
//      triggers with Evaluator.Evaluate using the INDEX path (CompiledRuleIndex.RulesForAction, issue #4435), and writes the open Tasks as sprk_event rows
//      with CreateMultiple (--size rows per request, --dop requests in flight).
//    - Progress is one checkpoint per chunk in a LOCAL ledger file, results/m4-ledger-{buildTag}.jsonl. The ledger stands in for the staging and run
//      rows the real build would keep in Dataverse (design 8.4 step 7). It is not a Dataverse write and is not part of any timed write phase.
//    - No orchestrator, no fan-in, no durable timer: a chunk needs only the ledger line of its own id. (m7 is the command that has a fan-in.)
//    - Row names are deterministic: PERF-DK-{run}-B{buildTag}-{rightIdx:D7}-{intentIdx:D3}; ids are name-based GUIDs. --resume skips the chunks the ledger
//      shows done; the chunk that was in flight (begin line, no done line) first queries its existing rows by name range and writes only the missing ones.
//    - --kill-at 0.5 exits the process hard (Environment.Exit, no cleanup, no ledger line) when the chunk at 50 percent of the chunk count has sent
//      half of its write requests (the first request when the chunk has only one).
//  Rows follow the same binding rules as load-assets (Plan.cs): tagged by name, no sprk_source, no engine stamp, no sprk_intentkey, no lookup,
//  no sprk_regarding*, no owner, overriddencreatedon 2026-12-01. Cleanup covers them: it deletes events by the PERF-DK-{run}- name prefix.
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Rules.Bundles;

namespace Spaarke.Docketing.PerfHarness;

// ---------------------------------------------------------------------------------------------------------------- ledger

/// <summary>One ledger line. Fields not used by a line type are null and not written.</summary>
internal sealed class LedgerEntry
{
    [JsonPropertyName("t")] public string Type { get; set; } = "";
    [JsonPropertyName("utc")] public string? Utc { get; set; }
    [JsonPropertyName("run")] public string? Run { get; set; }
    [JsonPropertyName("build")] public string? Build { get; set; }
    /// <summary>A fingerprint (not the id: the repository is public) of the organization the rows went to. A resume against another one would skip chunks it never received.</summary>
    [JsonPropertyName("org")] public string? Org { get; set; }
    [JsonPropertyName("chunkSize")] public int? ChunkSize { get; set; }
    [JsonPropertyName("chunks")] public int? Chunks { get; set; }
    [JsonPropertyName("mode")] public string? Mode { get; set; }
    [JsonPropertyName("profile")] public string? Profile { get; set; }
    [JsonPropertyName("scenario")] public string? Scenario { get; set; }
    [JsonPropertyName("limit")] public int? Limit { get; set; }
    [JsonPropertyName("asof")] public string? AsOf { get; set; }
    [JsonPropertyName("plannedRows")] public long? PlannedRows { get; set; }
    [JsonPropertyName("chunk")] public int? Chunk { get; set; }
    [JsonPropertyName("lo")] public int? Lo { get; set; }
    [JsonPropertyName("hi")] public int? Hi { get; set; }
    [JsonPropertyName("attempt")] public int? Attempt { get; set; }
    [JsonPropertyName("rights")] public int? Rights { get; set; }
    [JsonPropertyName("evaluated")] public int? Evaluated { get; set; }
    [JsonPropertyName("rowsPlanned")] public int? RowsPlanned { get; set; }
    [JsonPropertyName("existing")] public int? Existing { get; set; }
    [JsonPropertyName("written")] public int? Written { get; set; }
    [JsonPropertyName("readS")] public double? ReadS { get; set; }
    [JsonPropertyName("evalS")] public double? EvalS { get; set; }
    [JsonPropertyName("writeS")] public double? WriteS { get; set; }
    [JsonPropertyName("existS")] public double? ExistS { get; set; }
    [JsonPropertyName("throttles")] public int? Throttles { get; set; }
}

internal interface ILedgerSink
{
    IReadOnlyList<string> ReadAll();
    void Append(string line);
}

internal sealed class FileLedger : ILedgerSink
{
    private readonly string _path;
    private readonly object _gate = new();
    public FileLedger(string path) => _path = path;
    public string Path => _path;
    public IReadOnlyList<string> ReadAll() => File.Exists(_path) ? File.ReadAllLines(_path) : Array.Empty<string>();

    public void Append(string line)
    {
        lock (_gate) File.AppendAllText(_path, line + "\n"); // open, append, close: nothing buffered survives a hard exit that was not already on disk
    }
}

internal sealed class MemoryLedger : ILedgerSink
{
    public List<string> Lines { get; } = new();
    public IReadOnlyList<string> ReadAll() => Lines.ToList();
    public void Append(string line) { lock (Lines) Lines.Add(line); }
}

internal sealed class LedgerState
{
    public bool Exists { get; init; }
    public LedgerEntry? Header { get; init; }
    public HashSet<int> Done { get; } = new();
    /// <summary>Begin lines per chunk: the number of attempts started.</summary>
    public Dictionary<int, int> Attempts { get; } = new();
    public bool Complete { get; set; }
    public int UnreadableLines { get; set; }

    /// <summary>A chunk that began and did not finish: the one the kill (or a crash) caught.</summary>
    public IEnumerable<int> InFlight => Attempts.Where(a => a.Value > 0 && !Done.Contains(a.Key)).Select(a => a.Key).Order();

    /// <summary>Chunks started more than once: the chunks re-done.</summary>
    public IEnumerable<int> Redone => Attempts.Where(a => a.Value > 1).Select(a => a.Key).Order();

    public static LedgerState Parse(IEnumerable<string> lines)
    {
        var list = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        var entries = new List<LedgerEntry>();
        var unreadable = 0;
        foreach (var line in list)
        {
            try { entries.Add(JsonSerializer.Deserialize<LedgerEntry>(line) ?? throw new JsonException()); }
            catch (JsonException) { unreadable++; } // a line cut short by a hard exit is ignored, never trusted
        }
        var result = new LedgerState { Exists = list.Count > 0, Header = entries.FirstOrDefault(e => e.Type == "header"), UnreadableLines = unreadable };
        foreach (var e in entries)
        {
            switch (e.Type)
            {
                case "begin" when e.Chunk is { } c:
                    result.Attempts[c] = result.Attempts.GetValueOrDefault(c) + 1;
                    break;
                case "done" when e.Chunk is { } c:
                    result.Done.Add(c);
                    break;
                case "complete":
                    result.Complete = true;
                    break;
            }
        }
        return result;
    }
}

internal static class LedgerLines
{
    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string Line(LedgerEntry e)
    {
        e.Utc ??= DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        return JsonSerializer.Serialize(e, Options);
    }

    public static string Path(string resultsDir, string build) => System.IO.Path.Combine(resultsDir, $"m4-ledger-{Tag.Validate(build)}.jsonl");
}

// ---------------------------------------------------------------------------------------------------------------- runner

internal sealed record ReadResult(List<RightRow> Rights, int Pages, int Throttles, double RetryAfterS);
internal sealed record ExistResult(HashSet<string> Names, int Throttles);
internal sealed record WriteOutcome(int RowsOk, int RowsFailed, int Requests, int Throttles, double RetryAfterS, int ExitCode, string? FailureSummary);

/// <summary>What a chunk needs from the outside world. The live implementation talks to Dataverse; the selftest's is in memory.</summary>
internal interface IChunkIo
{
    Task<ReadResult> ReadRightsAsync(ChunkPlan chunk, CancellationToken ct);

    /// <summary>The names of the build's rows that already exist in the chunk's name range.</summary>
    Task<ExistResult> ExistingNamesAsync(ChunkPlan chunk, CancellationToken ct);

    /// <summary>Writes the rows in requests of the configured size. <paramref name="beforeRequest"/> is called with (index, count) just before each request is sent.</summary>
    Task<WriteOutcome> WriteAsync(ChunkPlan chunk, IReadOnlyList<TaskSpec> rows, Action<int, int> beforeRequest, CancellationToken ct);
}

/// <summary>The simulated hard exit of the selftest. The live run calls Environment.Exit instead.</summary>
internal sealed class SimulatedKill : Exception
{
    public SimulatedKill(string message) : base(message) { }
}

internal sealed record M4Options(string Run, string Build, int ChunkDop, double? KillAt, bool Resume, long RowBudget, string Mode, string Profile, string Scenario, int? Limit, string AsOf, string OrgId);

internal sealed record ChunkResult(
    int Chunk, int Attempt, bool Resumed, int RightsExpected, int RightsRead, int Evaluated, int Padded, int Planned, int Existing, int Written,
    double ReadS, double EvalS, double WriteS, double ExistS, int Throttles, double RetryAfterS);

internal sealed class M4Outcome
{
    public List<ChunkResult> Chunks { get; } = new();
    public long RowsSubmitted;
    public int ExitCode { get; set; }
    public string? Failure { get; set; }
}

internal static class M4Runner
{
    public static string OrgFingerprint(string orgId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(orgId.ToLowerInvariant())))[..16];

    public static LedgerEntry HeaderOf(DocketPlan plan, M4Options o, long plannedRows) => new()
    {
        Type = "header",
        Run = o.Run,
        Build = o.Build,
        Org = OrgFingerprint(o.OrgId),
        ChunkSize = plan.ChunkSize,
        Chunks = plan.Chunks.Count,
        Mode = o.Mode,
        Profile = o.Profile,
        Scenario = o.Scenario,
        Limit = o.Limit,
        AsOf = o.AsOf,
        PlannedRows = plannedRows,
    };

    /// <summary>The first chunk id that is NOT run before the kill: chunks 0 to k-1 complete, the kill lands in chunk k. Null when there is no kill.</summary>
    public static int? KillChunk(double? killAt, int chunks) =>
        killAt is { } f ? Math.Min(chunks - 1, (int)Math.Floor(f * chunks)) : null;

    /// <summary>The request index at which the kill lands inside its chunk: half of the requests, or the first when there is only one.</summary>
    public static int KillRequest(int requests) => requests > 1 ? requests / 2 : 0;

    public static async Task<M4Outcome> RunAsync(
        DocketPlan plan, DocketEvaluator evaluator, EvalCounters counters, IChunkIo io, ILedgerSink ledger, M4Options o, long plannedRows, Action<string> kill, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(o.OrgId)) throw new InvalidOperationException("The organization id is unknown: the ledger must name the organization the rows go to.");
        var state = LedgerState.Parse(ledger.ReadAll());
        if (state.Exists && !o.Resume) throw new InvalidOperationException("The ledger already has lines. Pass --resume to continue that build, or use another --build tag (or delete the ledger file) to start a new one.");
        if (!state.Exists && o.Resume) throw new InvalidOperationException("--resume was given but the ledger is empty or missing: nothing to resume.");
        if (state.Exists)
        {
            var h = state.Header ?? throw new InvalidOperationException("The ledger has no header line.");
            if (h.Run != o.Run || h.Build != o.Build || h.Org != OrgFingerprint(o.OrgId) || h.ChunkSize != plan.ChunkSize || h.Chunks != plan.Chunks.Count || h.Mode != o.Mode || h.Profile != o.Profile || h.Scenario != o.Scenario || h.Limit != o.Limit || h.AsOf != o.AsOf)
                throw new InvalidOperationException("The ledger header does not match this command's arguments (run, build, organization, chunk size, mode, profile, scenario, limit, as-of): a resume must use the same plan.");
        }
        else ledger.Append(LedgerLines.Line(HeaderOf(plan, o, plannedRows)));

        var outcome = new M4Outcome();
        var killChunk = o.Resume ? null : KillChunk(o.KillAt, plan.Chunks.Count);
        var todo = plan.Chunks.Where(c => !state.Done.Contains(c.Id)).ToList();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        long submitted = 0;

        async ValueTask Process(ChunkPlan chunk, CancellationToken token)
        {
            var attempt = state.Attempts.GetValueOrDefault(chunk.Id) + 1;
            var resumed = attempt > 1;
            ledger.Append(LedgerLines.Line(new LedgerEntry { Type = "begin", Chunk = chunk.Id, Lo = chunk.Lo, Hi = chunk.Hi, Attempt = attempt }));

            var sw = Stopwatch.StartNew();
            var read = await io.ReadRightsAsync(chunk, token);
            var readS = sw.Elapsed.TotalSeconds;
            sw.Restart();
            var built = plan.BuildRows(chunk, read.Rights, evaluator, counters);
            var evalS = sw.Elapsed.TotalSeconds;
            if (built.RightsSeen != chunk.Rights)
            {
                Fail(outcome, stop, 2, $"chunk {chunk.Id}: read {built.RightsSeen:N0} tagged Active/In-force rights in its range, expected {chunk.Rights:N0}. The rights are not loaded as this plan assumes (load-assets with the same --profile, --scenario, --limit and --asof). Nothing was written for this chunk.");
                return;
            }

            // A chunk that began before (a begin line, no done line) may have written some of its rows: write only the missing ones.
            var toWrite = built.Tasks;
            var existing = 0;
            var existS = 0.0;
            var throttles = read.Throttles;
            var retryS = read.RetryAfterS;
            if (resumed)
            {
                sw.Restart();
                var found = await io.ExistingNamesAsync(chunk, token);
                existS = sw.Elapsed.TotalSeconds;
                throttles += found.Throttles;
                var planned = built.Tasks.Select(t => DocketRows.NameOf(o.Run, o.Build, t)).ToList();
                var missing = ResumeLogic.Missing(planned, found.Names);
                existing = planned.Count - missing.Count;
                toWrite = built.Tasks.Where((t, i) => missing.Contains(planned[i])).ToList();
            }

            if (Interlocked.Add(ref submitted, toWrite.Count) > o.RowBudget)
            {
                Fail(outcome, stop, 2, $"chunk {chunk.Id}: writing {toWrite.Count:N0} more rows would pass the confirmed row count ({o.RowBudget:N0}). Stopped before writing.");
                return;
            }

            sw.Restart();
            var write = toWrite.Count == 0
                ? new WriteOutcome(0, 0, 0, 0, 0, 0, null)
                : await io.WriteAsync(chunk, toWrite, (i, n) =>
                {
                    if (killChunk == chunk.Id && !resumed && i == KillRequest(n))
                        kill($"KILL: --kill-at {o.KillAt}: chunk {chunk.Id} of {plan.Chunks.Count} is sending request {i + 1} of {n}; exiting now with no cleanup and no ledger line for this chunk.");
                }, token);
            var writeS = sw.Elapsed.TotalSeconds;
            throttles += write.Throttles;
            retryS += write.RetryAfterS;
            if (write.ExitCode != 0 || write.RowsOk != toWrite.Count)
            {
                Fail(outcome, stop, write.ExitCode != 0 ? write.ExitCode : 2, $"chunk {chunk.Id}: wrote {write.RowsOk:N0} of {toWrite.Count:N0} rows ({write.RowsFailed:N0} failed). {write.FailureSummary}");
                return;
            }

            var result = new ChunkResult(chunk.Id, attempt, resumed, chunk.Rights, built.RightsSeen, built.Evaluated, built.Padded, built.Tasks.Count, existing, write.RowsOk, readS, evalS, writeS, existS, throttles, retryS);
            lock (outcome) outcome.Chunks.Add(result);
            ledger.Append(LedgerLines.Line(new LedgerEntry
            {
                Type = "done",
                Chunk = chunk.Id,
                Attempt = attempt,
                Rights = built.RightsSeen,
                Evaluated = built.Evaluated,
                RowsPlanned = built.Tasks.Count,
                Existing = existing,
                Written = write.RowsOk,
                ReadS = readS,
                EvalS = evalS,
                WriteS = writeS,
                ExistS = existS,
                Throttles = throttles,
            }));
        }

        try
        {
            await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.ChunkDop), CancellationToken = stop.Token }, Process);
        }
        catch (OperationCanceledException) when (outcome.ExitCode != 0) { /* stopped on purpose */ }
        outcome.RowsSubmitted = Interlocked.Read(ref submitted);
        if (outcome.ExitCode == 0 && LedgerState.Parse(ledger.ReadAll()).Done.Count == plan.Chunks.Count) ledger.Append(LedgerLines.Line(new LedgerEntry { Type = "complete" }));
        outcome.Chunks.Sort((a, b) => a.Chunk.CompareTo(b.Chunk));
        return outcome;
    }

    private static void Fail(M4Outcome outcome, CancellationTokenSource stop, int code, string message)
    {
        lock (outcome) { if (outcome.ExitCode == 0) { outcome.ExitCode = code; outcome.Failure = message; } }
        Console.WriteLine("ABORT: " + message);
        stop.Cancel();
    }
}

/// <summary>The pure dedupe rules of a resume and of the verification.</summary>
internal static class ResumeLogic
{
    /// <summary>The planned names not yet present. Planned names are distinct, so each missing name is written once.</summary>
    public static HashSet<string> Missing(IReadOnlyList<string> planned, IReadOnlySet<string> existing) =>
        planned.Where(n => !existing.Contains(n)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Names found more than once.</summary>
    public static List<(string Name, int Count)> Duplicates(IEnumerable<string> found) =>
        found.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => (g.Key, g.Count())).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
}

// ---------------------------------------------------------------------------------------------------------------- live I/O

internal sealed class DataverseChunkIo : IChunkIo
{
    private readonly HarnessContext _ctx;
    private readonly DocketPlan _plan;
    private readonly string _build;
    private readonly int _size, _dop, _maxThrottles, _maxFailures;

    public DataverseChunkIo(HarnessContext ctx, DocketPlan plan, string build, int size, int dop, int maxThrottles, int maxFailures)
    {
        _ctx = ctx; _plan = plan; _build = build; _size = size; _dop = dop; _maxThrottles = maxThrottles; _maxFailures = maxFailures;
    }

    public async Task<ReadResult> ReadRightsAsync(ChunkPlan chunk, CancellationToken ct)
    {
        var filter = _plan.RightFilter(chunk);
        var rights = new List<RightRow>(chunk.Rights);
        var chain = await PagedReader.ReadChainAsync(_ctx, (page, cookie) => Fx.Page(Names.Right, 5000, page, cookie, RightRow.Columns, Names.RightId, filter),
            page => rights.AddRange(page.Entities.Select(RightRow.From)), 10, ct);
        if (chain.ThrottleAborted != 0) throw new InvalidOperationException($"Reading chunk {chunk.Id} stopped on sustained throttling.");
        return new ReadResult(rights, chain.Pages, chain.Throttles, chain.RetryAfterTotalS);
    }

    public async Task<ExistResult> ExistingNamesAsync(ChunkPlan chunk, CancellationToken ct)
    {
        var (low, high) = DocketRows.NameRange(_ctx.Run, _build, chunk);
        var filter = Fx.Cond(Names.EventName, "ge", low) + Fx.Cond(Names.EventName, "lt", high);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var chain = await PagedReader.ReadChainAsync(_ctx, (page, cookie) => Fx.Page(Names.Event, 5000, page, cookie, new[] { Names.EventName }, Names.EventId, filter),
            page => { foreach (var e in page.Entities) names.Add(e.GetAttributeValue<string>(Names.EventName)); }, 10, ct);
        if (chain.ThrottleAborted != 0) throw new InvalidOperationException($"Reading existing rows of chunk {chunk.Id} stopped on sustained throttling.");
        return new ExistResult(names, chain.Throttles);
    }

    public async Task<WriteOutcome> WriteAsync(ChunkPlan chunk, IReadOnlyList<TaskSpec> rows, Action<int, int> beforeRequest, CancellationToken ct)
    {
        var batchCount = (rows.Count + _size - 1) / _size;
        IEnumerable<Entity[]> Batches()
        {
            for (var b = 0; b < batchCount; b++)
            {
                beforeRequest(b, batchCount);
                var slice = rows.Skip(b * _size).Take(_size).Select(t => DocketRows.TaskRow(_ctx.Run, _build, t)).ToArray();
                yield return slice;
            }
        }
        var spec = new WriteSpec($"m4-c{chunk.Id}", Names.Event, WritePath.CreateMultiple, _dop, _maxThrottles, _maxFailures, Progress: false);
        var result = await Writer.RunAsync(_ctx, spec, Batches(), batchCount, ct);
        var s = result.Stats;
        return new WriteOutcome(s.RowsOk, s.RowsFailed, s.Requests, s.ThrottleTotal, s.RetryAfterTotalS, result.ExitCode, s.FailureSummary);
    }
}

// ---------------------------------------------------------------------------------------------------------------- commands

internal static class DocketArgs
{
    /// <summary>The release, mapper and evaluator every m4, m7 and dry-eval command builds from the same arguments.</summary>
    public static (DocketEvaluator Evaluator, ReleaseSet Release, string Root) Build(Args args, LocalDate asOf, string? evalPathOverride = null)
    {
        var root = DocketContent.Root(args);
        var bytes = File.ReadAllBytes(args.Get("bundle") ?? DocketContent.BundlePath(root));
        var release = ReleaseSet.Load(DocketContent.ReleaseFolder, bytes);
        var mapper = new RightMapper(DocketContent.FactsFolder(root), args.GetInt("us-share", 100));
        var path = evalPathOverride ?? args.Get("eval-path", DocketContent.EvalPathIndex);
        if (path is not (DocketContent.EvalPathIndex or DocketContent.EvalPathAll)) throw new ArgumentException("--eval-path is index or all.");
        var evaluator = new DocketEvaluator
        {
            Release = release,
            Mapper = mapper,
            AsOf = asOf,
            EvalPath = path,
            OutstandingActive = args.GetInt("outstanding-active", 3),
            OutstandingInForce = args.GetInt("outstanding-inforce", 1),
        };
        return (evaluator, release, root);
    }

    public static string AsOfText(LoadPlan p) => p.AsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>The offline build plan: every chunk's rows, computed from the rights the in-memory builder makes (the rows load-assets writes).</summary>
internal sealed record OfflinePlan(List<ChunkRows> Chunks, EvalCounters Counters, double WallS)
{
    public long Rows => Chunks.Sum(c => (long)c.Tasks.Count);
    public long Evaluated => Chunks.Sum(c => (long)c.Evaluated);
    public long Padded => Chunks.Sum(c => (long)c.Padded);

    public static OfflinePlan Compute(DocketPlan plan, DocketEvaluator evaluator, bool evaluate, int threads)
    {
        var counters = new EvalCounters();
        var sw = Stopwatch.StartNew();
        var results = new ChunkRows[plan.Chunks.Count];
        if (!evaluate && plan.TasksPerRight is not null)
        {
            // The formula alone gives the rows: no evaluation, no fact mapping.
            Parallel.For(0, plan.Chunks.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, i =>
            {
                var c = plan.Chunks[i];
                var specs = new List<TaskSpec>();
                foreach (var r in plan.Eligible.Where(r => r >= c.Lo && r < c.Hi))
                {
                    var n = plan.ModelTaskCount(r);
                    for (var k = 0; k < n; k++) specs.Add(new TaskSpec(r, k, plan.AsOf, plan.AsOf, true));
                }
                results[i] = new ChunkRows(c, specs, c.Rights, 0, specs.Count, 0);
            });
        }
        else
        {
            Parallel.For(0, plan.Chunks.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) },
                i => results[i] = plan.BuildRows(plan.Chunks[i], plan.OfflineRights(plan.Chunks[i]), evaluator, counters));
        }
        return new OfflinePlan(results.ToList(), counters, sw.Elapsed.TotalSeconds);
    }
}

internal static class M4
{
    private static readonly string[] CsvHeader =
    {
        "row_type", "build", "chunk", "attempt", "resumed", "rights_expected", "rights_read", "evaluated_intents", "padded_rows", "rows_planned", "rows_existing", "rows_written",
        "read_s", "evaluate_s", "write_s", "exist_query_s", "http429", "retry_after_s", "rows_per_s", "eval_path", "mode", "note",
    };

    public const string Label = "prototype, DEV, provisional";

    public static (DocketPlan Plan, LoadPlan Load, string Build) PlanFrom(Args args)
    {
        var run = Tag.Validate(args.Require("run"));
        var build = Tag.Validate(args.Require("build"));
        var load = PlanArgs.Parse(args, run);
        return (DocketPlan.Create(load, args.GetInt("chunk-size", 5000), args.Get("tasks-per-right")), load, build);
    }

    public static void PrintPlan(Args args, DocketPlan plan, LoadPlan load, string build, OfflinePlan offline, bool showEval, long plannedRows, string evalPath)
    {
        var inForce = plan.InForceCount;
        Console.WriteLine($"m4 plan ({Label}): run={load.Run} build={build} profile={load.Profile.Name} scenario={load.Scenario.Name} limit={(load.Limit?.ToString(CultureInfo.InvariantCulture) ?? "none")} as-of={DocketArgs.AsOfText(load)}");
        Console.WriteLine($"  rights read: {plan.EligibleCount:N0} Active and In-force (Active {plan.EligibleCount - inForce:N0}, In-force {inForce:N0}; Closed rights are not read), tagged '{Tag.SourceSystem(load.Run)}'");
        Console.WriteLine($"  chunks: {plan.Chunks.Count:N0} of up to {plan.ChunkSize:N0} rights each (independent; ledger results/m4-ledger-{build}.jsonl stands in for the staging and run rows)");
        Console.WriteLine($"  evaluation: Evaluator.Evaluate, {(evalPath == DocketContent.EvalPathIndex ? "INDEX path (CompiledRuleIndex.RulesForAction, issue #4435)" : "ALL-RULES path (the whole release per call, as the BFF did before #4435 was fixed)")}; real release {DocketContent.ReleaseFolder}");
        if (plan.TasksPerRight is { } s)
        {
            Console.WriteLine($"  rows written: the volume model's open Tasks per right, tasks-per-right {s.Name}: Active {s.OpenPerActive} per right, In-force {s.OpenPerInForce.ToString("0.0", CultureInfo.InvariantCulture)} per right");
            Console.WriteLine($"    model total (volume-model 4.2 open Tasks for this profile): {load.OpenTaskCountFull:N0}; this plan writes {plannedRows:N0} (difference {plannedRows - load.OpenTaskCountFull:+#,0;-#,0;0} from per-right rounding or --limit)");
        }
        else Console.WriteLine("  rows written: the evaluated open Tasks only (CreateTask intents of kind Task with a due date); pass --tasks-per-right base|stress to write the volume model's count per right");
        if (showEval)
        {
            Console.WriteLine($"  offline evaluation of the same rights (no DEV): {offline.Counters.Rights:N0} rights, {offline.Counters.Evaluations:N0} Evaluate calls, {offline.Evaluated:N0} evaluated open Tasks, {offline.Padded:N0} padded rows, {offline.Counters.Errors:N0} errors, {offline.WallS:0.0}s wall");
            Console.WriteLine($"    map {offline.Counters.MapSeconds:0.00}s and Evaluator.Evaluate {offline.Counters.EvaluateSeconds:0.00}s (summed over threads)");
        }
        var size = args.GetInt("size", 500);
        var requests = offline.Chunks.Sum(c => (c.Tasks.Count + size - 1) / size);
        Console.WriteLine($"  PLANNED ROWS (sprk_event, CreateMultiple, {size} per request, DOP {args.GetInt("dop", 8)}, chunk DOP {args.GetInt("chunk-dop", 1)}): {plannedRows:N0} in about {requests:N0} requests");
        Console.WriteLine($"  row names: {DocketRows.BuildPrefix(load.Run, build)}{{rightIdx:D7}}-{{intentIdx:D3}}; every row overriddencreatedon 2026-12-01, no sprk_source, no engine stamp, no sprk_intentkey, no lookup; cleanup --run {load.Run} removes them");
    }

    public static async Task<int> RunAsync(Args args)
    {
        var envUrl = HarnessContext.RequireEnv(args);
        var (plan, load, build) = PlanFrom(args);
        var (evaluator, _, _) = DocketArgs.Build(args, plan.AsOf);
        var mode = plan.TasksPerRight is null ? "evaluated" : "tasks-per-right-" + plan.TasksPerRight.Name;
        Console.WriteLine($"env: {envUrl}");

        // The planned row count: the formula (tasks-per-right) or an offline evaluation of the rights as load-assets builds them (evaluated mode).
        var skipEval = args.Has("no-eval-plan") && plan.TasksPerRight is not null;
        var offline = OfflinePlan.Compute(plan, evaluator, !skipEval, Environment.ProcessorCount);
        var planned = offline.Rows;
        PrintPlan(args, plan, load, build, offline, !skipEval, planned, evaluator.EvalPath);
        if (args.Has("plan-only")) return 0;
        if (!ConfirmGate.Check(args, planned, "m4")) return 2;

        var resultsDir = DocketContent.ResultsDir(args);
        var ledger = new FileLedger(LedgerLines.Path(resultsDir, build));
        var killAt = args.Get("kill-at") is { } k ? double.Parse(k, CultureInfo.InvariantCulture) : (double?)null;
        if (killAt is <= 0 or >= 1) throw new ArgumentException("--kill-at is a fraction between 0 and 1 (for example 0.5).");

        using var ctx = HarnessContext.Connect(args);
        await ctx.LoadFactsAsync();
        var size = args.GetInt("size", 500);
        var dop = args.GetInt("dop", 8);
        var chunkDop = args.GetInt("chunk-dop", 1);
        Console.WriteLine($"Connected. org {ctx.OrgId} version {ctx.OrgVersion}; label '{ctx.EnvLabel}'; {Label}; CreateMultiple size {size}, DOP {dop}, chunk DOP {chunkDop}; sdk-recommended-dop {ctx.SdkHint}.");
        Console.WriteLine("  identity: the harness runs as an interactive operator account through the Dataverse SDK, not as the BFF application user.");

        var io = new DataverseChunkIo(ctx, plan, build, size, dop, args.GetInt("max-throttles", 50), args.GetInt("max-failures", 3));
        var options = new M4Options(ctx.Run, build, chunkDop, killAt, args.Has("resume"), planned, mode, load.Profile.Name, load.Scenario.Name, load.Limit, DocketArgs.AsOfText(load), ctx.OrgId);
        var counters = new EvalCounters();
        var wall = Stopwatch.StartNew();
        M4Outcome outcome;
        using (var csv = new CsvOut(ctx, args.Has("resume") ? "m4-resume" : "m4", CsvHeader))
        {
            outcome = await M4Runner.RunAsync(plan, evaluator, counters, io, ledger, options, planned, msg =>
            {
                Console.WriteLine(msg);
                Environment.Exit(99); // hard exit: no finally blocks, no disposal, no ledger line
            });
            wall.Stop();
            foreach (var c in outcome.Chunks)
                csv.Row("chunk", build, c.Chunk, c.Attempt, c.Resumed, c.RightsExpected, c.RightsRead, c.Evaluated, c.Padded, c.Planned, c.Existing, c.Written, c.ReadS, c.EvalS, c.WriteS, c.ExistS,
                    c.Throttles, c.RetryAfterS, c.WriteS > 0 ? c.Written / c.WriteS : 0, evaluator.EvalPath, mode, "");
            Summarize(outcome, counters, wall.Elapsed.TotalSeconds, planned, evaluator, build, mode, csv, args.Has("resume"));
            Console.WriteLine($"Wrote {csv.Path}; ledger {ledger.Path}");
        }
        return outcome.ExitCode;
    }

    private static void Summarize(M4Outcome o, EvalCounters counters, double wallS, long planned, DocketEvaluator ev, string build, string mode, CsvOut csv, bool resume)
    {
        var read = o.Chunks.Sum(c => c.ReadS);
        var eval = o.Chunks.Sum(c => c.EvalS);
        var write = o.Chunks.Sum(c => c.WriteS);
        var exist = o.Chunks.Sum(c => c.ExistS);
        var written = o.Chunks.Sum(c => (long)c.Written);
        var existing = o.Chunks.Sum(c => (long)c.Existing);
        var evaluated = o.Chunks.Sum(c => (long)c.Evaluated);
        var padded = o.Chunks.Sum(c => (long)c.Padded);
        var throttles = o.Chunks.Sum(c => c.Throttles);
        var retry = o.Chunks.Sum(c => c.RetryAfterS);
        var resumed = o.Chunks.Where(c => c.Resumed).ToList();
        var overhead = resumed.Sum(c => c.ReadS + c.EvalS + c.ExistS);
        Console.WriteLine();
        Console.WriteLine($"m4 result ({Label}), build {build}, mode {mode}{(resume ? ", RESUME run" : "")}:");
        Console.WriteLine($"  chunks completed this run: {o.Chunks.Count:N0}; total wall {wallS:0.0}s (phase sums: read {read:0.0}s, evaluate {eval:0.0}s, write {write:0.0}s{(exist > 0 ? $", existing-row query {exist:0.0}s" : "")})");
        Console.WriteLine($"  evaluation: path {ev.EvalPath}; Evaluator.Evaluate {counters.EvaluateSeconds:0.00}s over {counters.Evaluations:N0} calls; fact mapping {counters.MapSeconds:0.00}s; errors {counters.Errors:N0}");
        Console.WriteLine($"  rows: evaluated intents (open Tasks) {evaluated:N0}; rows written {written:N0} of {planned:N0} planned (padded to the model {padded:N0}; already present {existing:N0}); {(write > 0 ? written / write : 0):0.0} rows/s in the write phase, {(wallS > 0 ? written / wallS : 0):0.0} rows/s end to end");
        Console.WriteLine($"  429s: {throttles:N0} (Retry-After total {retry:0.0}s)");
        if (resume) Console.WriteLine($"  resume overhead: {resumed.Count} chunk(s) re-done; {overhead:0.0}s of re-read, re-evaluate and existing-row query ({exist:0.0}s of it the query); {existing:N0} rows already present were not written again");
        csv.Row("summary", build, null, null, resume, null, null, evaluated, padded, planned, existing, written, read, eval, write, exist, throttles, retry, wallS > 0 ? written / wallS : 0, ev.EvalPath, mode,
            $"wall_s={wallS:0.###}; evaluate_calls={counters.Evaluations}; evaluator_s={counters.EvaluateSeconds:0.###}; map_s={counters.MapSeconds:0.###}; resume_overhead_s={overhead:0.###}; {Label}");
        if (o.Failure is not null) Console.WriteLine($"  STOPPED: {o.Failure}");
    }
}

internal static class M4Verify
{
    public static async Task<int> RunAsync(Args args)
    {
        var envUrl = HarnessContext.RequireEnv(args);
        var (plan, load, build) = M4.PlanFrom(args);
        var (evaluator, _, _) = DocketArgs.Build(args, plan.AsOf);
        Console.WriteLine($"m4-verify ({M4.Label}): READ-ONLY; env {envUrl}; run {load.Run} build {build}");

        var offline = OfflinePlan.Compute(plan, evaluator, plan.TasksPerRight is null, Environment.ProcessorCount);
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in offline.Chunks) foreach (var t in c.Tasks) expected.Add(DocketRows.NameOf(load.Run, build, t));
        Console.WriteLine($"  plan: {expected.Count:N0} rows expected over {plan.Chunks.Count:N0} chunks");

        using var ctx = HarnessContext.Connect(args);
        ctx.Audit.Forbid = true;
        await ctx.LoadFactsAsync();
        var prefix = DocketRows.BuildPrefix(load.Run, build);
        var found = new List<string>();
        var chain = await PagedReader.ReadChainAsync(ctx,
            (page, cookie) => Fx.Page(Names.Event, 5000, page, cookie, new[] { Names.EventName }, Names.EventId, Fx.Cond(Names.EventName, "like", prefix + "%")),
            page => { lock (found) foreach (var e in page.Entities) found.Add(e.GetAttributeValue<string>(Names.EventName)); }, 10);
        var report = VerifyReport.Compute(expected, found, LedgerState.Parse(new FileLedger(LedgerLines.Path(DocketContent.ResultsDir(args), build)).ReadAll()));
        report.Print(Console.Out, chain.Rows);
        return report.Ok ? 0 : 2;
    }
}

/// <summary>The m4-verify numbers, from the expected names, the names found and the ledger. Pure, so the selftest runs it on a fake ledger.</summary>
internal sealed record VerifyReport(int Expected, int FoundRows, int FoundDistinct, int DuplicateNames, int ExtraRows, int Missing, int ChunksTotal, int ChunksDone, int ChunksRedone, int InFlightNow, bool LedgerComplete,
    List<(string Name, int Count)> DuplicateSample, List<string> MissingSample)
{
    public bool Ok => DuplicateNames == 0 && Missing == 0 && ExtraRows == 0;

    public static VerifyReport Compute(IReadOnlySet<string> expected, IReadOnlyList<string> found, LedgerState ledger)
    {
        var dups = ResumeLogic.Duplicates(found);
        var distinct = found.ToHashSet(StringComparer.Ordinal);
        var missing = expected.Where(n => !distinct.Contains(n)).Order(StringComparer.Ordinal).ToList();
        var extra = distinct.Count(n => !expected.Contains(n));
        return new VerifyReport(expected.Count, found.Count, distinct.Count, dups.Count, extra, missing.Count, ledger.Header?.Chunks ?? 0, ledger.Done.Count, ledger.Redone.Count(), ledger.InFlight.Count(), ledger.Complete,
            dups.Take(5).ToList(), missing.Take(5).ToList());
    }

    public void Print(TextWriter w, int? rowsRead = null)
    {
        w.WriteLine($"  found: {FoundRows:N0} rows ({FoundDistinct:N0} distinct names){(rowsRead is { } r && r != FoundRows ? $" [paged reader saw {r:N0}]" : "")}");
        w.WriteLine($"  duplicates (names found more than once): {DuplicateNames:N0}   (must be 0){(DuplicateSample.Count > 0 ? "  e.g. " + string.Join(", ", DuplicateSample.Select(d => $"{d.Name} x{d.Count}")) : "")}");
        w.WriteLine($"  missing vs the plan: {Missing:N0}   (must be 0){(MissingSample.Count > 0 ? "  e.g. " + string.Join(", ", MissingSample) : "")}");
        w.WriteLine($"  extra rows not in the plan: {ExtraRows:N0}   (must be 0)");
        w.WriteLine($"  ledger: {ChunksDone:N0} of {ChunksTotal:N0} chunks done; chunks re-done (started more than once): {ChunksRedone:N0}; still in flight: {InFlightNow:N0}; complete line: {(LedgerComplete ? "yes" : "no")}");
        w.WriteLine(Ok ? "  VERIFY PASSED: no duplicates, nothing missing, nothing extra." : "  VERIFY FAILED.");
    }
}
