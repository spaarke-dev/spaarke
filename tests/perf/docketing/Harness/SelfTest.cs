// =====================================================================================
//  Docketing perf harness. Offline self-check of the harness's own logic (no environment, no login). Run: dotnet run -c Release -- selftest
//  Not a product test (ADR-038: measurement harness). Every guard here has a must-fire control (a violation is detected) and a
//  must-not-fire control (the sanctioned shape passes).
// =====================================================================================

using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Docketing.PerfHarness;

internal static class SelfTest
{
    public static int Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string name) { Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {name}"); if (!ok) failures.Add(name); }
        bool Throws(Action a) { try { a(); return false; } catch (Exception) { return true; } }
        LoadPlan P(string profile, string scenario, int? limit = null, Groups g = Groups.All) => new("t1", Profile.Get(profile), Scenario.Get(scenario), limit, g, new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc));

        // ---- plan sizes against the volume model (sections 4.1, 4.2) ----
        var sb = P("small", "base");
        Check(sb.RightCount == 15001 && sb.FamilyCount == 7501, "small: 15,001 assets, 7,501 families");
        Check(sb.OpenTaskCount == 24052 && sb.ActionCount == 150010 && sb.ClosedTaskCount == 300020 && sb.OldDocketCount == 24052, "small base: 24,052 open Tasks, 150,010 Actions, 300,020 closed Tasks, 24,052 old-docket rows");
        Check(Math.Abs(sb.EventCount - 498133) <= 1, "small base: events at go-live 498,133 (+-1 rounding)");
        var ss = P("small", "stress");
        Check(ss.OpenTaskCount == 48103 && ss.ActionCount == 315021 && ss.ClosedTaskCount == 735049 && ss.OldDocketCount == 72154, "small stress: 48,103 / 315,021 / 735,049 / 72,154");
        var mb = P("mid", "base");
        Check(mb.RightCount == 138000 && mb.OpenTaskCount == 221250 && mb.ActionCount == 1380000 && mb.ClosedTaskCount == 2760000 && mb.OldDocketCount == 221250, "mid base: 138,000 assets, 221,250 open Tasks, 1.38 M Actions, 2.76 M closed Tasks");
        var ms = P("mid", "stress");
        Check(ms.OpenTaskCount == 442500 && ms.OldDocketCount == 663750 && ms.ActionCount == 2898000 && ms.ClosedTaskCount == 6762000, "mid stress: 442,500 open Tasks, 663,750 old-docket rows");
        var def = P("small", "base", null, Groups.Default);
        Check(def.OldDocketCount == 0 && def.TotalRows == def.FamilyCount + def.RightCount + def.ActionCount + def.ClosedTaskCount + def.OpenTaskCount, "default groups leave the old-docket rows out");
        var lim = P("small", "base", 100);
        Check(lim.RightCount == 100 && lim.ActionCount == 100 && lim.OpenTaskCount == 100 && lim.FamilyCount == 50, "--limit caps every group");
        Check(P("small", "base", null, Groups.OpenTasks).TotalRows == 24052, "a single group writes only that group");

        // ---- run tag and filters ----
        Check(new[] { "r1", "a1b2", "devrun2026" }.All(t => !Throws(() => Tag.Validate(t))), "valid run tags are accepted");
        Check(new[] { "", "x", "V1", "a-b", "a b", "a_b", "r1%", "waytoolongtagvalue12" }.All(t => Throws(() => Tag.Validate(t))), "invalid run tags are refused (empty, 1 char, '-', space, '_', wildcard, 17+ chars)");
        Check(Tag.Prefix("r1") == "PERF-DK-r1-" && !Tag.IsTagged("PERF-DK-r10-X", "r1") && Tag.IsTagged("PERF-DK-r1-X", "r1"), "prefix ends in '-' so 'r1' never matches 'r10'");
        foreach (var table in OrphanCheck.TaggedTables)
        {
            var q = TagFilter.ForTable(table, "r1");
            Check(!Throws(() => TagFilter.AssertTagged(q, table, "r1")), $"{table}: the tag filter passes its own assertion (must-not-fire)");
            Check(Throws(() => TagFilter.AssertTagged(new QueryExpression(table), table, "r1")), $"{table}: an untagged query is refused (must-fire)");
            Check(Throws(() => TagFilter.AssertTagged(q, table, "r2")), $"{table}: a query tagged for another run is refused (must-fire)");
        }
        var looseRights = new QueryExpression(Names.Right);
        looseRights.Criteria.AddCondition(Names.RightName, ConditionOperator.Like, "PERF-DK-r1-%");
        Check(Throws(() => TagFilter.AssertTagged(looseRights, Names.Right, "r1")), "a rights query without the source-system condition is refused (must-fire)");
        var orQuery = TagFilter.ForTable(Names.Event, "r1");
        orQuery.Criteria.FilterOperator = LogicalOperator.Or;
        Check(Throws(() => TagFilter.AssertTagged(orQuery, Names.Event, "r1")), "an OR-ed filter is refused (must-fire)");
        Check(Cleanup.Order.SequenceEqual(new[] { Names.Event, Names.Right, Names.Family }), "cleanup deletes events, then rights, then families");

        // ---- orphan check ----
        var fetch = OrphanCheck.BuildFetch("sprk_event", "sprk_eventid", "sprk_regardingevent", Names.Event, "r1");
        Check(fetch.Contains("PERF-DK-r1-%") && fetch.Contains("not-like") && fetch.Contains("link-type=\"inner\""), "orphan fetch for a self reference links to tagged parents and excludes tagged referencing rows");
        var fetchOther = OrphanCheck.BuildFetch("sprk_document", "sprk_documentid", "sprk_relatedevent", Names.Event, "r1");
        Check(fetchOther.Contains("PERF-DK-r1-%") && !fetchOther.Contains("not-like"), "orphan fetch for another table has no self filter (must-not-fire)");
        Check(OrphanCheck.IsChecked("sprk_document") && OrphanCheck.IsChecked("annotation") && OrphanCheck.IsChecked("activitypointer") && OrphanCheck.IsChecked("connection") && !OrphanCheck.IsChecked("queueitem"), "custom tables, notes, activities and connections are checked; other platform tables are not");
        Check(OrphanCheck.Total(new[] { new OrphanFinding("a", "b", "c", 0, false, null) }) == 0
              && OrphanCheck.Total(new[] { new OrphanFinding("a", "b", "c", 3, false, null) }) == 3
              && OrphanCheck.Total(new[] { new OrphanFinding("a", "b", "c", 0, false, "boom") }) == 1, "an unchecked relationship counts as a finding (fail closed)");

        // ---- row shape: builders ----
        var sample = new List<(string Table, Entity E)>();
        foreach (var f in new[] { 0, 1, 3750 }) sample.Add((Names.Family, Rows.Family(sb, f)));
        foreach (var r in new[] { 0, 1087, 5000, 9783, 10000, 14000, 15000 }) sample.Add((Names.Right, Rows.Right(sb, r)));
        foreach (var k in new[] { 'A', 'T', 'C', 'D' }) foreach (var i in new[] { 0, 1, 777, 24000 }) sample.Add((Names.Event, Rows.Event(sb, k, i)));
        sample.Add((Names.Event, Rows.M3Task("t1", "cr500d4", 3, sb.AsOf)));
        Check(sample.All(s => s.E.GetAttributeValue<DateTime>(Names.OverriddenCreatedOn) == new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)), "every built entity (family, right, event, M3 row) carries overriddencreatedon = 2026-12-01T00:00:00Z");
        var m8 = M8Tables.Row("t1", M8Tables.Elastic, "day", 5, sb.AsOf, 900);
        Check(m8.GetAttributeValue<DateTime>(Names.OverriddenCreatedOn) == Names.OverriddenCreatedOnValue && m8.Contains("partitionid") && m8.GetAttributeValue<int>("ttlinseconds") == 900, "M8 rows carry the override, the partition and the TTL when asked");
        Check(!M8Tables.Row("t1", M8Tables.Standard, "none", 5, sb.AsOf, null, false).Contains(Names.OverriddenCreatedOn), "the override can be left off where the column does not exist");
        var events = sample.Where(s => s.Table == Names.Event).Select(s => s.E).ToList();
        Check(events.All(e => !Names.ForbiddenEventColumns.Any(c => e.Contains(c))), "no event sets sprk_source, an engine stamp, an owner or a team");
        Check(events.All(e => !e.Attributes.Values.Any(v => v is EntityReference)), "no event carries any lookup (no sprk_regarding*, no engine right, no source action)");
        Check(events.All(e => !e.Attributes.Keys.Any(k => k.StartsWith("sprk_regarding", StringComparison.Ordinal))), "no sprk_regarding* column on any event");
        Check(sample.All(s => !s.E.Contains("ownerid") && !s.E.Contains("owningteam")), "no row sets an owner: the signed-in user owns everything");
        Check(sample.Where(s => s.Table != Names.Event).All(s => Tag.IsTagged(s.E.GetAttributeValue<string>(s.Table == Names.Family ? "sprk_name" : "sprk_name"), "t1") && s.E.GetAttributeValue<string>(Names.SourceSystem) == "PERFDK-t1"), "every family and right is tagged by name and source system");
        Check(events.All(e => Tag.IsTagged(e.GetAttributeValue<string>(Names.EventName), "t1")), "every event is tagged by name");
        var famIds = Enumerable.Range(0, sb.FamilyCount).Select(f => sb.FamilyIdOf(f)).ToHashSet();
        Check(sample.Where(s => s.Table == Names.Right).All(s => s.E.GetAttributeValue<EntityReference>("sprk_familyid") is { LogicalName: Names.Family } r && famIds.Contains(r.Id)), "a right points only at a tagged family of this plan");
        Check(sample.Where(s => s.Table == Names.Right).All(s => s.E.Attributes.Values.OfType<EntityReference>().Count() == 1), "a right has no other lookup");
        Check(events.Select(e => e.Id).Distinct().Count() == events.Count, "event ids are distinct");
        Check(Rows.Event(sb, 'T', 5).Id == Rows.Event(sb, 'T', 5).Id && Rows.Event(sb, 'T', 5).Id != Rows.Event(sb, 'C', 5).Id, "event ids are deterministic and kind-specific");
        Check(Rows.Event(sb, 'A', 12).GetAttributeValue<string>(Names.EventName) == "PERF-DK-t1-A-00000012-R0000012" && Rows.Event(sb, 'T', 5).GetAttributeValue<string>(Names.EventName) == "PERF-DK-t1-T-00000005-A00000005", "the link to the asset and Action lives in the row name");
        Check(Rows.Event(sb, 'T', 3).GetAttributeValue<OptionSetValue>("sprk_eventstatus").Value == 1 && Rows.Event(sb, 'D', 3).GetAttributeValue<OptionSetValue>("sprk_eventstatus").Value != 1, "open Tasks are Open; old-docket rows are not (a status sweep sees only open Tasks)");
        var due = Enumerable.Range(0, 5000).Select(i => Rows.Event(sb, 'T', i).GetAttributeValue<DateTime>("sprk_duedate")).ToList();
        Check(due.Any(d => d < sb.AsOf) && due.Any(d => d > sb.AsOf.AddDays(365)) && due.Count(d => d < sb.AsOf) < due.Count / 10, "due dates are a mix of a few past due and many future");
        Check(Rows.Right(sb, 0).GetAttributeValue<OptionSetValue>("sprk_iptype").Value == 659490003 && Rows.Right(sb, 9783).GetAttributeValue<OptionSetValue>("sprk_iptype").Value == 659490000 && Rows.Right(sb, 14700).GetAttributeValue<OptionSetValue>("sprk_iptype").Value == 659490002, "rights run trademarks, patents, designs in the profile's order");
        Check(Enumerable.Range(0, sb.RightCount).Count(r => sb.RightKind(r).State == "ACTIVE") == sb.Profile.Active, "right states add up to the profile's Active count");

        // ---- M2 partitions and range filters ----
        foreach (var (n, parts) in new[] { (15001, 7), (150010, 16), (5, 16), (0, 4), (1, 1) })
        {
            var ranges = M2.Partitions(n, parts);
            var ok = ranges.First().Lo == 0 && ranges.Last().Hi == n && ranges.Zip(ranges.Skip(1)).All(p => p.First.Hi == p.Second.Lo) && ranges.All(r => r.Hi >= r.Lo);
            Check(ok, $"partitions of {n} rows into {parts} cover every index once");
        }
        var inRange = Enumerable.Range(0, 400).All(j =>
        {
            var name = sb.EventName('A', j);
            var rng = M2.Partitions(400, 6).Single(r => j >= r.Lo && j < r.Hi);
            return string.CompareOrdinal(name, sb.EventRangeBound('A', rng.Lo)) >= 0 && string.CompareOrdinal(name, sb.EventRangeBound('A', rng.Hi)) < 0;
        });
        Check(inRange, "each Action name falls inside its own partition's name range (and no other)");
        Check(M2.RangeFilter(sb, "rights", 0, 10).Contains("PERFDK-t1") && M2.RangeFilter(sb, "actions", 0, 10).Contains("PERF-DK-t1-A-00000000"), "range filters carry the tag");

        // ---- M3 matrix budget ----
        var cells = M3Plan.Build(new[] { "single", "executemultiple", "createmultiple" }, new[] { 100, 500, 1000 }, new[] { 1, 2, 4, 8, 16, 32 }, 1000, 4000, out var skipped);
        var total = cells.Sum(c => c.Rows);
        Check(total <= 60000 && cells.Count > 30, $"the default M3 matrix is {cells.Count} cells and {total:N0} rows (budget 60,000)");
        Check(cells.Where(c => c.Path == "single").All(c => c.Size == 1) && cells.Count(c => c.Path == "single") == 6, "the single path ignores batch size (6 cells, one per parallelism)");
        Check(cells.All(c => c.Batches >= c.Dop), "no cell has fewer requests than workers");
        Check(skipped.Count > 0 && skipped.All(s => s.Contains("cap")), "cells needing more rows than the cap are skipped and listed");
        Check(Throws(() => M3Plan.Build(new[] { "bogus" }, new[] { 100 }, new[] { 1 }, 100, 1000, out _)), "an unknown path is refused");
        Check(cells.Select(c => c.Id).Distinct().Count() == cells.Count, "cell ids are unique (they feed row names and ids)");

        // ---- confirm gate ----
        var origErr = Console.Error;
        Console.SetError(TextWriter.Null);
        Check(Throws(() => new Args(new[] { "cleanup", "--plan-ony" })) && Throws(() => new Args(new[] { "cleanup", "--dry-run" })) && new Args(new[] { "cleanup", "--plan-only" }).Has("plan-only"),
            "an unknown option is refused, so a mistyped --plan-only cannot run live");
        Check(CsvLine.Parse("a,\"DEV, not \"\"x\"\"\",,b").SequenceEqual(new[] { "a", "DEV, not \"x\"", "", "b" }), "csv: a quoted cell with commas and quotes stays one cell");
        var baseline = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(baseline, new[] { "env_label,row_type,op,p95_ms", "\"DEV, not representative\",call,update,", "\"DEV, not representative\",summary,update,176.9" });
            Check(M5.ReadBaseline(baseline) is { Count: 1 } b && b["update:p95"] == 176.9, "m5: the baseline p95 is read from a file whose label holds a comma");
        }
        finally { File.Delete(baseline); }
        var exhausted = new CellStats();
        exhausted.AddRequest(new RequestOutcome { ErrorCode = CellStats.RetriesExhaustedCode, ErrorText = "t", RowsFailed = 100 });
        Check(new WriteResult(exhausted, 1, false, false, 1, 0, 0).ExitCode == 3 && new WriteResult(new CellStats(), 1, false, false, 1, 0, 0).ExitCode == 0, "a batch throttled on every retry makes the write exit 3");
        Check(!ReadOutcome.InBudget(1, throttleAborted: 1) && ReadOutcome.InBudget(1, 0) && !ReadOutcome.InBudget(301, 0), "m6: a sweep cut short by throttling is never within budget");
        Check(ReadOutcome.ExitCode(1, 0) == 3 && ReadOutcome.ExitCode(0, 1) == 2 && ReadOutcome.ExitCode(0, 0) == 0, "m2 and m6: a throttled read exits 3 and a row-count mismatch exits 2");
        Check(!ConfirmGate.Check(new Args(new[] { "load-assets" }), 100, "t"), "a write without --confirm-rows is refused");
        Check(!ConfirmGate.Check(new Args(new[] { "load-assets", "--confirm-rows", "99" }), 100, "t"), "a write with the wrong --confirm-rows is refused");
        Console.SetError(origErr);
        Check(ConfirmGate.Check(new Args(new[] { "load-assets", "--confirm-rows", "100" }), 100, "t"), "a write with the exact --confirm-rows goes ahead");

        // ---- environment label ----
        Check(HarnessContext.ResolveLabel("https://spaarkedev1.crm.dynamics.com", null) == "DEV, not representative / provisional", "the DEV host gets the DEV label");
        Check(Throws(() => HarnessContext.ResolveLabel("https://perf1.crm.dynamics.com", null)) && HarnessContext.ResolveLabel("https://perf1.crm.dynamics.com", "perf env X") == "perf env X", "any other host needs an explicit --env-label");
        Check(Throws(() => HarnessContext.RequireEnv(new Args(new[] { "m3" }))) && Throws(() => HarnessContext.RequireEnv(new Args(new[] { "m3", "--env", "http://x" }))), "--env is required and must be https (no default environment)");

        // ---- CSV ----
        Check(CsvOut.FormatLine(new object?[] { "a,b", "say \"hi\"", 1.23456, null, true, 7 }) == "\"a,b\",\"say \"\"hi\"\"\",1.235,,true,7", "CSV quoting, rounding, nulls and booleans");
        Check(CsvOut.MetaHeader.SequenceEqual(new[] { "env_url", "utc", "run", "org_version", "env_label", "harness" }), "every results row starts with env URL, UTC time, run tag, version and label (no organization id)");

        // ---- FetchXML ----
        var page = Fx.Page("sprk_event", 5000, 2, "<cookie page=\"1\"><a last=\"1\"/></cookie>", new[] { "a", "b" }, "sprk_eventid", Fx.Cond("a", "eq", "x&y"));
        Check(page.Contains("count=\"5000\"") && page.Contains("page=\"2\"") && page.Contains("paging-cookie=\"&lt;cookie") && page.Contains("x&amp;y"), "FetchXML pages carry the 5,000 count, the page, an escaped paging cookie and escaped values");

        // ---- throttle handling ----
        Check(Backoff.Wait(new Throttle(ThrottleCodes.Requests, TimeSpan.FromSeconds(7), false), 3) == TimeSpan.FromSeconds(7), "a present Retry-After is waited exactly");
        var missing = new Throttle(ThrottleCodes.Requests, TimeSpan.Zero, true);
        Check(new[] { 0, 1, 2, 3, 4, 9 }.Select(a => Backoff.Wait(missing, a).TotalSeconds).SequenceEqual(new[] { 5.0, 10, 20, 40, 60, 60 }), "a missing Retry-After backs off 5, 10, 20, 40, 60 s and never waits zero");
        var fault = new OrganizationServiceFault { ErrorCode = ThrottleCodes.ExecutionTime, Message = "throttled" };
        fault.ErrorDetails["Retry-After"] = TimeSpan.FromSeconds(7);
        var classified = SdkTransport.Classify(new FaultException<OrganizationServiceFault>(fault), 12);
        Check(classified.Throttled is { Code: ThrottleCodes.ExecutionTime } t && t.RetryAfter == TimeSpan.FromSeconds(7) && !t.RetryAfterMissing, "an SDK throttle fault yields its code and Retry-After");
        var plain = SdkTransport.Classify(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969, Message = "dup" }), 12);
        Check(plain.Throttled is null && plain.ErrorCode == "-2147220969", "a non-throttle fault is not treated as a throttle (must-not-fire)");
        var wrapped = new InvalidOperationException("outer", new Exception("Error 0x80072322 Number of requests exceeded the limit") { Data = { ["Retry-After"] = "4" } });
        Check(SdkTransport.Classify(wrapped, 3).Throttled is { Code: ThrottleCodes.Requests } w && w.RetryAfter == TimeSpan.FromSeconds(4), "a wrapped throttle is recognised from its text and Retry-After in Data");
        Check(SdkTransport.Classify(new Exception("boom"), 1).Throttled is null, "an unrelated exception is not a throttle");
        var stats = new CellStats();
        stats.AddThrottle(new Throttle(ThrottleCodes.Concurrency, TimeSpan.FromSeconds(3), false), 40, 2);
        stats.AddThrottle(new Throttle(ThrottleCodes.Requests, TimeSpan.Zero, true), 0, 0);
        Check(stats.ThrottleTotal == 2 && stats.RetryAfterTotalS == 3 && stats.RetryAfterMissing == 1 && stats.RowsOk == 40 && stats.RowsFailed == 2 && stats.ThrottleByCode[ThrottleCodes.Concurrency] == 1, "throttle counting: 429 count, Retry-After total, missing headers, partial rows");

        // ---- stats and ids ----
        Check(Stat.Percentile(Enumerable.Range(1, 100).Select(x => (double)x).ToArray(), 95) == 95 && Stat.Percentile(new[] { 5.0 }, 99) == 5 && double.IsNaN(Stat.Percentile(Array.Empty<double>(), 50)), "nearest-rank percentiles");
        var dns = new Guid("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        Check(GuidV5.Compute(dns, "www.example.com") == new Guid("2ed6657d-e927-568b-95e1-2665a8aea6a2"), "name-based GUID matches the published version 5 vector");
        Check(GuidV5.For("a1", "k") != GuidV5.For("a2", "k"), "ids differ between runs");

        // ---- task 017 prototype: m4 (chunks, names, resume dedupe), m5, m7 (diff, merge, zero writes), the fact mapping ----
        DocketSelfTest.Run((ok, name) => Check(ok, name));

        Console.WriteLine(failures.Count == 0 ? "selftest: all checks passed" : $"selftest: {failures.Count} FAILED");
        return failures.Count == 0 ? 0 : 1;
    }
}
