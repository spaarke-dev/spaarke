// =====================================================================================
//  Docketing perf harness, task 017. Offline self-check of the m4, m5, m7 and dry-eval logic. Called from SelfTest.Run (selftest). No
//  environment, no login. Needs the repository content (the real bundle and the golden fact fixtures) and finds it above the executable.
//  Every guard has a must-fire control and a must-not-fire control.
// =====================================================================================

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;

namespace Spaarke.Docketing.PerfHarness;

internal static class DocketSelfTest
{
    private sealed class FakeIo : IChunkIo
    {
        private readonly DocketPlan _plan;
        private readonly string _run, _build;
        public List<string> Store { get; } = new();
        public int BatchSize { get; init; } = 7;
        public int ExistQueries { get; private set; }

        public FakeIo(DocketPlan plan, string run, string build) { _plan = plan; _run = run; _build = build; }

        public Task<ReadResult> ReadRightsAsync(ChunkPlan chunk, CancellationToken ct) => Task.FromResult(new ReadResult(_plan.OfflineRights(chunk), 1, 0, 0));

        public Task<ExistResult> ExistingNamesAsync(ChunkPlan chunk, CancellationToken ct)
        {
            ExistQueries++;
            var (low, high) = DocketRows.NameRange(_run, _build, chunk);
            return Task.FromResult(new ExistResult(Store.Where(n => string.CompareOrdinal(n, low) >= 0 && string.CompareOrdinal(n, high) < 0).ToHashSet(StringComparer.Ordinal), 0));
        }

        public Task<WriteOutcome> WriteAsync(ChunkPlan chunk, IReadOnlyList<TaskSpec> rows, Action<int, int> beforeRequest, CancellationToken ct)
        {
            var n = (rows.Count + BatchSize - 1) / BatchSize;
            for (var b = 0; b < n; b++)
            {
                beforeRequest(b, n);
                foreach (var t in rows.Skip(b * BatchSize).Take(BatchSize)) Store.Add(DocketRows.NameOf(_run, _build, t));
            }
            return Task.FromResult(new WriteOutcome(rows.Count, 0, n, 0, 0, 0, null));
        }
    }

    private static string? FindHarnessDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Docketing.PerfHarness.csproj"))) return d.FullName;
        return null;
    }

    /// <summary>Code lines of a source file with comments removed (// to the end of the line, and doc comments), for the write-token scan.</summary>
    internal static string CodeOnly(string source) =>
        string.Join('\n', source.Split('\n').Select(l => { var i = l.IndexOf("//", StringComparison.Ordinal); return i >= 0 ? l[..i] : l; }));

    internal static readonly string[] WriteTokens =
    {
        "Writer.", "BulkDeleter", ".CreateAsync(", ".UpdateAsync(", ".DeleteAsync(", ".ExecuteAsync(", "SendWebApiAsync(", "HttpMethod.Post", "HttpMethod.Patch", "HttpMethod.Put", "HttpMethod.Delete",
        "CreateMultiple", "UpsertMultiple", "ExecuteMultiple", "WritePath", "DeleteMultiple", "ctx.Service.Create", "ctx.Service.Update",
    };

    public static void Run(Action<bool, string> check)
    {
        bool Throws(Action a) { try { a(); return false; } catch (Exception) { return true; } }

        // ---- shift of a period, the change of the NEW release ----
        check(BundleChange.ShiftPeriod("P3M") == "P3M1D" && BundleChange.ShiftPeriod("P2W3D") == "P2W4D" && BundleChange.ShiftPeriod("P1Y2M") == "P1Y2M1D" && BundleChange.ShiftPeriod("P30D") == "P31D", "shift: plain date periods gain one day");
        check(BundleChange.ShiftPeriod("PT5H") is null && BundleChange.ShiftPeriod("P") is null && BundleChange.ShiftPeriod("3M") is null, "shift: time periods and non-periods are left alone (must-not-fire)");
        var sample = JsonNode.Parse("""{"formula":[{"op":"anchor","fact":"a"},{"op":"plus","period":"P3M"},{"op":"plus","param":"X"},{"op":"roll","mode":"none"}],"nested":{"x":[{"op":"plus","period":"P6M"}]}}""")!;
        check(BundleChange.ShiftPlus(sample) == 2 && sample["formula"]![1]!["period"]!.GetValue<string>() == "P3M1D" && sample["nested"]!["x"]![0]!["period"]!.GetValue<string>() == "P6M1D" && sample["formula"]![2]!["param"]!.GetValue<string>() == "X", "shift: every plus-period step at any depth moves, parameter steps do not");
        check(BundleChange.IsUsPatent(JsonNode.Parse("""{"scope":{"offices":["US","EP"],"ipTypes":["PATENT"]}}""")!.AsObject()) && !BundleChange.IsUsPatent(JsonNode.Parse("""{"scope":{"offices":["EP"],"ipTypes":["PATENT"]}}""")!.AsObject())
              && !BundleChange.IsUsPatent(JsonNode.Parse("""{"scope":{"offices":["US"],"ipTypes":["TRADEMARK"]}}""")!.AsObject()) && !BundleChange.IsUsPatent(JsonNode.Parse("""{"scope":{"offices":["ANY"],"ipTypes":["PATENT"]}}""")!.AsObject()), "us patent rule: office US and IP type PATENT only (ANY and other offices or types do not count)");

        // ---- names and rows ----
        check(DocketRows.NameOf("r1", "b1", 42, 3) == "PERF-DK-r1-Bb1-0000042-003" && Tag.IsTagged(DocketRows.NameOf("r1", "b1", 42, 3), "r1") && !Tag.IsTagged(DocketRows.NameOf("r1", "b1", 42, 3), "r10"), "m4 names: PERF-DK-{run}-B{build}-{right:D7}-{intent:D3}, tagged by the run prefix");
        check(Throws(() => DocketRows.NameOf("r1", "b-1", 1, 1)) && Throws(() => DocketRows.NameOf("r1", "", 1, 1)), "m4 names: an invalid build tag is refused");
        var spec = new TaskSpec(42, 3, new LocalDate(2027, 3, 4), new LocalDate(2026, 12, 1), false);
        var row = DocketRows.TaskRow("r1", "b1", spec);
        var row2 = DocketRows.TaskRow("r1", "b1", spec);
        check(row.Id == row2.Id && row.Id != DocketRows.TaskRow("r1", "b1", spec with { IntentIdx = 4 }).Id && row.Id != DocketRows.TaskRow("r1", "b2", spec).Id && row.Id != DocketRows.TaskRow("r2", "b1", spec).Id, "m4 row ids are deterministic and differ by right, intent, build and run");
        check(row.GetAttributeValue<string>(Names.EventName) == DocketRows.NameOf("r1", "b1", spec) && row.GetAttributeValue<DateTime>(Names.OverriddenCreatedOn) == new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), "m4 rows carry their name and overriddencreatedon = 2026-12-01T00:00:00Z");
        check(!Names.ForbiddenEventColumns.Any(c => row.Contains(c)) && !row.Attributes.Values.Any(v => v is EntityReference) && !row.Attributes.Keys.Any(k => k.StartsWith("sprk_regarding", StringComparison.Ordinal)), "m4 rows: no sprk_source, no engine stamp, no sprk_intentkey, no lookup, no sprk_regarding*, no owner (must-not-fire)");
        var dirty = DocketRows.TaskRow("r1", "b1", spec);
        dirty["sprk_intentkey"] = "x";
        check(Names.ForbiddenEventColumns.Any(c => dirty.Contains(c)), "m4 row guard fires on a row with sprk_intentkey (must-fire)");
        check(row.GetAttributeValue<OptionSetValue>("sprk_eventstatus").Value == Rows.StatusOpen && row.GetAttributeValue<DateTime>("sprk_duedate") == new DateTime(2027, 3, 4, 0, 0, 0, DateTimeKind.Utc), "m4 rows are open Tasks with the planned due date");

        // ---- ledger ----
        var lines = new[]
        {
            LedgerLines.Line(new LedgerEntry { Type = "header", Run = "r1", Build = "b1", Chunks = 4 }),
            LedgerLines.Line(new LedgerEntry { Type = "begin", Chunk = 0, Attempt = 1 }), LedgerLines.Line(new LedgerEntry { Type = "done", Chunk = 0 }),
            LedgerLines.Line(new LedgerEntry { Type = "begin", Chunk = 1, Attempt = 1 }), LedgerLines.Line(new LedgerEntry { Type = "done", Chunk = 1 }),
            LedgerLines.Line(new LedgerEntry { Type = "begin", Chunk = 2, Attempt = 1 }),
            "{\"t\":\"done\",\"chunk\":",
        };
        var ls = LedgerState.Parse(lines);
        check(ls.Exists && ls.Done.SetEquals(new[] { 0, 1 }) && ls.InFlight.SequenceEqual(new[] { 2 }) && !ls.Redone.Any() && ls.UnreadableLines == 1 && !ls.Complete, "ledger: done chunks, the in-flight chunk, and a half-written last line ignored");
        var ls2 = LedgerState.Parse(lines.Take(6).Append(LedgerLines.Line(new LedgerEntry { Type = "begin", Chunk = 2, Attempt = 2 })).Append(LedgerLines.Line(new LedgerEntry { Type = "done", Chunk = 2 })));
        check(ls2.Done.SetEquals(new[] { 0, 1, 2 }) && ls2.Redone.SequenceEqual(new[] { 2 }) && !ls2.InFlight.Any(), "ledger: a chunk begun twice and done is re-done once and no longer in flight");
        check(!LedgerState.Parse(Array.Empty<string>()).Exists, "ledger: an empty ledger does not exist");

        // ---- resume dedupe rules ----
        var planned = new[] { "a", "b", "c", "d" };
        check(ResumeLogic.Missing(planned, new HashSet<string> { "a", "c" }).SetEquals(new[] { "b", "d" }) && ResumeLogic.Missing(planned, new HashSet<string>(planned)).Count == 0 && ResumeLogic.Missing(planned, new HashSet<string>()).Count == 4, "resume: only the planned names that are not already present are written");
        check(ResumeLogic.Duplicates(new[] { "a", "b", "a", "c", "a" }).SequenceEqual(new[] { ("a", 3) }) && ResumeLogic.Duplicates(planned).Count == 0, "verify: duplicates are the names found more than once (must-fire and must-not-fire)");
        check(M4Runner.KillChunk(0.5, 10) == 5 && M4Runner.KillChunk(0.5, 1) == 0 && M4Runner.KillChunk(null, 10) is null && M4Runner.KillRequest(36) == 18 && M4Runner.KillRequest(1) == 0, "kill: lands in the chunk at 50 percent, at half of its requests (the first when there is one)");

        // ---- content-dependent checks ----
        string root;
        try { root = DocketContent.Root(new Args(new[] { "selftest" })); }
        catch (Exception ex) { check(false, "repository content found for the docket checks: " + ex.Message); return; }
        var bytes = File.ReadAllBytes(DocketContent.BundlePath(root));
        var release = ReleaseSet.Load(DocketContent.ReleaseFolder, bytes);
        var mapper = new RightMapper(DocketContent.FactsFolder(root), 100);
        var asOf = new LocalDate(2026, 12, 22);
        var evaluator = new DocketEvaluator { Release = release, Mapper = mapper, AsOf = asOf };

        // plan sizes: the model Task count per right
        LoadPlan P(string profile, string scenario, int? limit = null) => new("t1", Profile.Get(profile), Scenario.Get(scenario), limit, Groups.Rights, new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc));
        var sb = DocketPlan.Create(P("small", "base"), 2000, "base");
        var ss = DocketPlan.Create(P("small", "stress"), 2000, "stress");
        check(sb.EligibleCount == 10327 && sb.Chunks.Count == 6 && sb.ModelTotal() == 24052 && ss.ModelTotal() == 48103, "m4 plan: Small Base 10,327 Active and In-force rights, 6 chunks of 2,000; model rows 24,052 (Base) and 48,103 (Stress)");
        check(DocketPlan.Create(P("mid", "base"), 5000, "base").ModelTotal() == 221250 && DocketPlan.Create(P("mid", "stress"), 5000, "stress").ModelTotal() == 442500, "m4 plan: Mid model rows 221,250 (Base) and 442,500 (Stress)");
        check(sb.Chunks.Sum(c => c.Rights) == sb.EligibleCount && sb.Chunks.Zip(sb.Chunks.Skip(1)).All(p => p.First.Hi <= p.Second.Lo) && sb.Chunks.All(c => sb.Eligible.Count(r => r >= c.Lo && r < c.Hi) == c.Rights), "m4 plan: chunks cover every eligible right once, in order, with no overlap");
        var inForce = Enumerable.Range(0, 20000).Select(r => sb.Load.RightKind(r).State == "INFORCE" ? sb.ModelTaskCount(r) : -1).Where(x => x >= 0).ToList();
        check(inForce.All(x => x is 1 or 2) && Math.Abs(inForce.Sum() - Math.Round(inForce.Count * 1.5)) <= 1, "m4 plan: In-force rights get 1 or 2 Tasks, 1.5 on average");

        // fact mapping
        var rightRow = RightRow.From(Rows.Right(sb.Load, 9783));
        var (doc, office, filing, grant) = mapper.BuildDocument(rightRow, asOf);
        check(!doc.ContainsKey("_fixture") && (string?)doc["rightId"] == rightRow.Id.ToString() && (string?)doc["ipType"] == "PATENT" && (string?)doc["contractVersion"] == "1.3.0" && office == "US" && (string?)doc["parent"] is null && doc["parentChain"]!.AsArray().Count == 0, "fact mapping: a contract 1.3.0 document with the right id, type and office, no _fixture, no parent");
        var snap = mapper.Map(rightRow, asOf);
        check(snap.Facts.TryGet("asset.filingType.code", out var ftc) && ftc.Text == "US-PAT-UTIL" && snap.Facts.TryGet("asset.dates.filing", out var fd) && fd.Date == filing && snap.Facts.TryGet("asset.parent", out var par) && par.Kind == FactKind.Null, "fact mapping: IpFactDocument reads the mapped document (filing type, filing date, null parent)");
        check(mapper.BuildDocument(rightRow, asOf).Document.ToJsonString() == doc.ToJsonString(), "fact mapping: the same row gives the same document");
        var none = new RightMapper(DocketContent.FactsFolder(root), 0);
        var half = new RightMapper(DocketContent.FactsFolder(root), 50);
        var offices = Enumerable.Range(0, 400).Select(r => half.OfficeFor(RightRow.From(Rows.Right(sb.Load, r)))).ToList();
        check(Enumerable.Range(0, 100).All(r => none.OfficeFor(RightRow.From(Rows.Right(sb.Load, r))) != "US") && offices.Count(o => o == "US") is > 150 and < 250 && offices.Any(o => o == "EP"), "fact mapping: --us-share sets the share of US rights (0 gives none, 50 about half)");

        // m4 evaluation over synthetic rights: proves the mapping reaches rules
        var limited = DocketPlan.Create(P("small", "base", 12000), 500, null);
        var counters = new EvalCounters();
        var rows = limited.Chunks.Take(3).Select(c => limited.BuildRows(c, limited.OfflineRights(c), evaluator, counters)).ToList();
        check(counters.Errors == 0 && counters.Evaluations > 0 && counters.TaskIntents > 0 && rows.Sum(r => r.Tasks.Count) == counters.TaskIntents && rows.SelectMany(r => r.Tasks).All(t => !t.Padded), "m4 evaluate: synthetic rights evaluate with no errors, produce open Tasks, and evaluated mode writes exactly those");
        var names = rows.SelectMany(r => r.Tasks).Select(t => DocketRows.NameOf("t1", "b1", t)).ToList();
        check(names.Distinct(StringComparer.Ordinal).Count() == names.Count && names.SequenceEqual(limited.Chunks.Take(3).SelectMany(c => limited.BuildRows(c, limited.OfflineRights(c), evaluator, new EvalCounters()).Tasks).Select(t => DocketRows.NameOf("t1", "b1", t))), "m4 names: distinct, and identical on a second build of the same rights");
        var allPath = new DocketEvaluator { Release = release, Mapper = mapper, AsOf = asOf, EvalPath = DocketContent.EvalPathAll };
        var c1 = new EvalCounters(); var c2 = new EvalCounters();
        var probe = limited.OfflineRights(limited.Chunks[0]).Where(r => r.Index % 40 == 0).ToList();
        foreach (var r in probe) { evaluator.Evaluate(r, c1); allPath.Evaluate(r, c2); }
        check(c1.TaskIntents == c2.TaskIntents && c1.RulesPassed < c2.RulesPassed, "m4 evaluate: the index path and the all-rules path plan the same Tasks; the index passes far fewer rules");

        // resume on a fake ledger: kill in the middle of a chunk, resume, count
        var small = DocketPlan.Create(P("small", "base", 400), 50, "base"); // 400 rights, 8 chunks, 5 Tasks each: 250 rows a chunk
        var expectedNames = new HashSet<string>(small.Chunks.SelectMany(c => small.BuildRows(c, small.OfflineRights(c), evaluator, new EvalCounters()).Tasks).Select(t => DocketRows.NameOf("t1", "bk", t)), StringComparer.Ordinal);
        check(small.Chunks.Count == 8 && expectedNames.Count == 2000, "resume test setup: 8 chunks and 2,000 planned rows");
        var io = new FakeIo(small, "t1", "bk");
        var ledger = new MemoryLedger();
        long budget = expectedNames.Count;
        M4Options Opts(bool resume, double? kill, string org = "org-a") => new("t1", "bk", 1, kill, resume, budget, "tasks-per-right-base", "small", "base", 400, "2026-12-22", org);
        var killed = false;
        try { M4Runner.RunAsync(small, evaluator, new EvalCounters(), io, ledger, Opts(false, 0.5), budget, m => throw new SimulatedKill(m)).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is SimulatedKill || ex.InnerException is SimulatedKill) { killed = true; }
        var afterKill = LedgerState.Parse(ledger.ReadAll());
        var inflight = afterKill.InFlight.ToList();
        var killChunk = small.Chunks[4];
        var (lo, hi) = DocketRows.NameRange("t1", "bk", killChunk);
        var partial = io.Store.Count(n => string.CompareOrdinal(n, lo) >= 0 && string.CompareOrdinal(n, hi) < 0);
        check(killed && afterKill.Done.SetEquals(new[] { 0, 1, 2, 3 }) && inflight.SequenceEqual(new[] { 4 }) && partial == 126 && io.Store.Count == 4 * 250 + 126, "resume test: the kill lands in chunk 4 of 8 after 4 done chunks, with 126 of its 250 rows written and no done line");
        check(Throws(() => M4Runner.RunAsync(small, evaluator, new EvalCounters(), io, ledger, Opts(false, null), budget, _ => { }).GetAwaiter().GetResult()), "resume test: a run without --resume refuses an existing ledger");
        check(Throws(() => M4Runner.RunAsync(small, evaluator, new EvalCounters(), io, new MemoryLedger(), Opts(true, null), budget, _ => { }).GetAwaiter().GetResult()), "resume test: --resume with no ledger is refused");
        try
        {
            M4Runner.RunAsync(small, evaluator, new EvalCounters(), io, ledger, Opts(true, null, "org-b"), budget, _ => { }).GetAwaiter().GetResult();
            check(false, "resume test: a ledger written against another organization is refused");
        }
        catch (InvalidOperationException ex) { check(ex.Message.Contains("organization", StringComparison.Ordinal), "resume test: a ledger written against another organization is refused"); }
        check(Throws(() => M4Runner.RunAsync(small, evaluator, new EvalCounters(), io, ledger, Opts(true, null) with { Build = "other" }, budget, _ => { }).GetAwaiter().GetResult()), "resume test: a header that does not match the arguments is refused");

        var spare = new FakeIo(small, "t1", "bk");
        spare.Store.AddRange(io.Store);
        var spareLedger = new MemoryLedger();
        spareLedger.Lines.AddRange(ledger.Lines);
        var tooSmall = M4Runner.RunAsync(small, evaluator, new EvalCounters(), spare, spareLedger, Opts(true, null) with { RowBudget = 10 }, budget, _ => { }).GetAwaiter().GetResult();
        check(tooSmall.ExitCode == 2 && spare.Store.Count == io.Store.Count, "resume test: a write that would pass the confirmed row count stops before writing (must-fire)");

        var resumed = M4Runner.RunAsync(small, evaluator, new EvalCounters(), io, ledger, Opts(true, null), budget, _ => { }).GetAwaiter().GetResult();
        var final = LedgerState.Parse(ledger.ReadAll());
        var inFlightResult = resumed.Chunks.Single(c => c.Chunk == 4);
        check(resumed.ExitCode == 0 && resumed.Chunks.Count == 4 && inFlightResult.Resumed && inFlightResult.Existing == 126 && inFlightResult.Written == 124 && resumed.RowsSubmitted == 124 + 3 * 250 && io.ExistQueries == 1, "resume test: the resume runs the 4 chunks left, queries existing rows for the in-flight chunk only, and writes only its 124 missing rows");
        var report = VerifyReport.Compute(expectedNames, io.Store, final);
        check(report.Ok && report.DuplicateNames == 0 && report.Missing == 0 && report.ExtraRows == 0 && report.FoundRows == 2000 && report.ChunksDone == 8 && report.ChunksRedone == 1 && report.InFlightNow == 0 && report.LedgerComplete, "verify: after the resume 2,000 rows, 0 duplicates, 0 missing, 0 extra, exactly 1 chunk re-done, ledger complete");
        var naive = io.Store.Concat(io.Store.Where(n => string.CompareOrdinal(n, lo) >= 0 && string.CompareOrdinal(n, hi) < 0)).ToList();
        var naiveReport = VerifyReport.Compute(expectedNames, naive, final);
        check(!naiveReport.Ok && naiveReport.DuplicateNames == 250, "verify: a resume that rewrote the whole in-flight chunk is caught as 250 duplicates (must-fire)");
        var lost = io.Store.Skip(10).ToList();
        check(VerifyReport.Compute(expectedNames, lost, final) is { Ok: false, Missing: 10 }, "verify: rows lost are reported as missing (must-fire)");

        // m7: diff, merge, zero writes
        var t1 = new TaskItem("T", "R1", 1, "due", "X", new LocalDate(2027, 1, 1), asOf);
        var t2 = new TaskItem("T", "R2", 1, "due", "X", new LocalDate(2027, 2, 1), asOf);
        var acc = new Dictionary<(string, int, int, string), int>();
        var same = Differ.DiffRight(new[] { t1, t2 }, new[] { t1, t2 }, acc);
        check(same == (0, 0, 0, 2) && acc.Count == 0, "m7 diff: identical plans are all unchanged (must-not-fire)");
        var d = Differ.DiffRight(new[] { t1, t2 }, new[] { t1 with { RuleVersion = 2, Due = new LocalDate(2027, 1, 2) }, new TaskItem("T", "R3", 1, "due", "X", asOf, asOf) }, acc);
        check(d == (1, 1, 1, 0) && acc[("R1", 1, 2, "changed")] == 1 && acc[("R2", 1, 0, "closed")] == 1 && acc[("R3", 0, 1, "created")] == 1, "m7 diff: created, changed and closed counted by rule and version");
        var dup = Differ.DiffRight(new[] { t1, t1 }, new[] { t1 }, new Dictionary<(string, int, int, string), int>());
        check(dup == (0, 0, 1, 1), "m7 diff: two equal-keyed Tasks are told apart by occurrence");

        var shiftBytes = BundleChange.Apply(bytes, ChangeMode.Shift);
        var disableBytes = BundleChange.Apply(bytes, ChangeMode.Disable);
        var shifted = ReleaseSet.Load("shift", shiftBytes.Bytes);
        var disabled = ReleaseSet.Load("disable", disableBytes.Bytes);
        var usPat = release.Content.Rules.Count(r => r.Document.Scope.Offices.Contains("US") && r.Document.Scope.IpTypes.Contains(ContentIpType.Patent));
        check(shiftBytes.Rules == usPat && disableBytes.Rules == usPat && shifted.Content.Rules.Count == release.Content.Rules.Count && disabled.Content.Rules.Count == release.Content.Rules.Count - usPat && shiftBytes.Steps > 0, $"m7 change: all {usPat} US patent rule versions are shifted (version + 1) or dropped; the rest of the bundle is untouched");
        check(shifted.Content.Rules.Sum(r => (long)r.Document.Version) == release.Content.Rules.Sum(r => (long)r.Document.Version) + usPat, "m7 change: exactly the US patent rules gain one version; every other rule keeps its version");

        var usRights = limited.OfflineRights(limited.Chunks[0]);
        var newShift = new DocketEvaluator { Release = shifted, TriggerSource = release, Mapper = mapper, AsOf = asOf };
        var newDisable = new DocketEvaluator { Release = disabled, TriggerSource = release, Mapper = mapper, AsOf = asOf };
        var engine = new M7Engine { Old = evaluator, New = new() { [ChangeMode.Shift] = newShift, [ChangeMode.Disable] = newDisable }, NewCounters = new() { [ChangeMode.Shift] = new EvalCounters(), [ChangeMode.Disable] = new EvalCounters() } };
        var chunk0 = new ChunkPlan(0, limited.Chunks[0].Lo, limited.Chunks[0].Hi, limited.Chunks[0].Rights);
        var partials = engine.ProcessChunk(chunk0, usRights.Take(200));
        var ps = partials[ChangeMode.Shift]; var pd = partials[ChangeMode.Disable];
        check(ps.Rights == 200 && ps.Closed == 0 && ps.Created == 0 && pd.Created == 0 && pd.Changed == 0 && pd.Closed > 0 && ps.TasksOld == pd.TasksOld && pd.TasksNew == pd.TasksOld - pd.Closed, "m7 diff over the real bundle: disable closes Tasks only, shift changes or keeps them, old counts agree");
        var dir = Path.Combine(Path.GetTempPath(), "m7-selftest-" + Guid.NewGuid().ToString("N"));
        M7Merge.PrepareDir(dir);
        M7Merge.PrepareDir(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, PartialDiff.FileName("shift", 0)), JsonSerializer.Serialize(ps));
            File.WriteAllText(Path.Combine(dir, PartialDiff.FileName("shift", 1)), JsonSerializer.Serialize(ps));
            File.WriteAllText(Path.Combine(dir, PartialDiff.FileName("disable", 0)), JsonSerializer.Serialize(pd));
            var merged = M7Merge.Run(dir, "shift");
            check(merged.Partials == 2 && merged.Rights == 400 && merged.Changed == 2 * ps.Changed && merged.TasksOld == 2 * ps.TasksOld && merged.ByRuleVersion.Sum(r => (long)r.Count) == 2 * ps.Rows.Sum(r => (long)r.Count) && M7Merge.Run(dir, "disable").Partials == 1, "m7 merge: the final step adds the partial files of one change and no other");
            check(Throws(() => M7Merge.PrepareDir(dir)), "m7 merge: a folder that already holds partials is refused, an empty one is accepted");
        }
        finally { Directory.Delete(dir, true); }

        // zero writes
        var audit = new WriteAudit { Forbid = true };
        var refused = Throws(() => audit.Write("create"));
        check(refused && audit.WriteRequests == 1, "m7 zero-write: with writes forbidden the first write request throws and is still counted (must-fire)");
        var quiet = new WriteAudit { Forbid = true };
        quiet.Read(); quiet.Read();
        check(quiet.WriteRequests == 0 && quiet.ReadRequests == 2, "m7 zero-write: reads are counted and are not writes (must-not-fire)");
        var harnessDir = FindHarnessDir();
        if (harnessDir is null) check(false, "harness source folder found for the write-token scan");
        else
        {
            var m7Code = CodeOnly(File.ReadAllText(Path.Combine(harnessDir, "M7.cs")));
            var found7 = WriteTokens.Where(t => m7Code.Contains(t, StringComparison.Ordinal)).ToList();
            check(found7.Count == 0, "m7 zero-write: M7.cs has no create, update, delete, bulk or non-GET request in its code" + (found7.Count > 0 ? " (found: " + string.Join(", ", found7) + ")" : ""));
            var m4Code = CodeOnly(File.ReadAllText(Path.Combine(harnessDir, "M4.cs")));
            check(WriteTokens.Any(t => m4Code.Contains(t, StringComparison.Ordinal)), "m7 zero-write: the same scan finds the write calls in M4.cs (must-fire)");
            var sup = CodeOnly(File.ReadAllText(Path.Combine(harnessDir, "Support.cs")));
            var writerCode = CodeOnly(File.ReadAllText(Path.Combine(harnessDir, "Writer.cs")));
            var cleanupCode = CodeOnly(File.ReadAllText(Path.Combine(harnessDir, "Cleanup.cs")));
            check(sup.Contains("method != HttpMethod.Get) Audit.Write(", StringComparison.Ordinal) && writerCode.Contains("ctx.Audit.Write(", StringComparison.Ordinal) && cleanupCode.Contains("ctx.Audit.Write(\"bulk delete job\")", StringComparison.Ordinal), "m7 zero-write: every harness write funnel (non-GET Web API, bulk Writer, bulk delete) reports to the audit");
            var m7Main = CodeOnly(File.ReadAllText(Path.Combine(harnessDir, "M7.cs")));
            check(m7Main.Contains("ctx.Audit.Forbid = true", StringComparison.Ordinal) && m7Main.Contains("ctx.Audit.WriteRequests != 0", StringComparison.Ordinal), "m7 zero-write: the command forbids writes before its first request and asserts the count at the end");
        }

        // m5
        check(M5.Iterations(60, 2.5) == 150 && M5.Iterations(1, 0.5) == 1, "m5: iterations = ceil(duration x rate)");
        check(M5.P95ChangePercent(100, 110) is { } up && Math.Abs(up - 10) < 1e-9 && M5.P95ChangePercent(null, 5) is null && M5.P95ChangePercent(0, 5) is null, "m5: p95 change against the baseline in percent");
    }
}
