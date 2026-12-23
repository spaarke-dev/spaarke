// =====================================================================================
//  Docketing perf harness. m8: elastic versus standard table for the reminder delivery log and the import staging table.
//  Creates two throwaway tables with New-PerfDkTables.ps1 (default solution only: sprk_perfdk_elastic, sprk_perfdk_standard), writes the same
//  rows to each at the chosen (best M3) path, size and parallelism, writes a small TTL set to the elastic table (and optionally watches it
//  expire), measures removal (bulk delete; for the elastic table also DeleteMultiple), then drops both tables with Remove-PerfDkTables.ps1 and
//  verifies the drop (metadata 404). The drop runs in a finally block, so a failed measurement still removes the tables.
//  Target (volume model section 7): >= 150 rows/s writes, and removal after promote.
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Docketing.PerfHarness;

internal static class M8
{
    private static readonly string[] CsvHeader =
    {
        "phase", "table", "table_type", "ownership", "audit_enabled", "partition", "path", "size", "dop", "rows_planned", "rows_ok", "rows_failed", "seconds", "rows_per_s",
        "throttles", "retry_after_total_s", "rows_before", "rows_after", "meets_150", "ttl_seconds", "note",
    };

    public sealed record Settings(int Rows, string Path, int Size, int Dop, string Partition, int TtlRows, int TtlSeconds, int TtlObserveMinutes)
    {
        public int TotalRows => 2 * Rows + TtlRows;

        public static Settings From(Args a) => new(a.GetInt("rows", 20000), a.Get("path", "createmultiple"), a.GetInt("size", 1000), a.GetInt("dop", 8),
            a.Get("partition", "none"), a.GetInt("ttl-rows", 1000), a.GetInt("ttl-seconds", 900), a.GetInt("ttl-observe-minutes", 0));
    }

    public static async Task<int> RunAsync(Args args)
    {
        var envUrl = HarnessContext.RequireEnv(args);
        var run = Tag.Validate(args.Require("run"));
        var st = Settings.From(args);
        WritePaths.Parse(st.Path);
        if (st.Partition is not ("none" or "day")) throw new ArgumentException("--partition is none or day.");
        Console.WriteLine($"env: {envUrl}");
        Console.WriteLine($"m8 plan: run={run}: create 2 throwaway tables ({M8Tables.Elastic}, {M8Tables.Standard}) in the default solution; write {st.Rows:N0} rows to each ({st.Path}, size {st.Size}, dop {st.Dop}, partition {st.Partition});");
        Console.WriteLine($"  write {st.TtlRows:N0} TTL rows ({st.TtlSeconds}s) to the elastic table (observe expiry {st.TtlObserveMinutes} min); remove all rows (bulk delete, and DeleteMultiple on elastic); drop both tables.");
        Console.WriteLine($"  TOTAL ROWS WRITTEN: {st.TotalRows:N0} ({st.Rows:N0} elastic + {st.Rows:N0} standard + {st.TtlRows:N0} elastic TTL rows). All carry the name prefix '{Tag.Prefix(run)}'.");
        if (args.Has("plan-only")) return 0;
        if (!ConfirmGate.Check(args, st.TotalRows, "m8")) return 2;

        using var ctx = HarnessContext.Connect(args);
        await ctx.LoadFactsAsync();
        foreach (var t in new[] { M8Tables.Elastic, M8Tables.Standard })
            if (await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{t}')?$select=LogicalName") is not null)
            { Console.Error.WriteLine($"REFUSED: table {t} already exists. Run Remove-PerfDkTables.ps1 first."); return 2; }

        using var csv = new CsvOut(ctx, "m8", CsvHeader);
        var exit = 0;
        try
        {
            if (await Ps1.RunAsync("New-PerfDkTables.ps1", ctx.EnvUrl) != 0) { Console.Error.WriteLine("Table creation failed."); exit = 2; goto Done; }
            foreach (var table in new[] { M8Tables.Elastic, M8Tables.Standard })
            {
                var facts = await FactsAsync(ctx, table);
                Console.WriteLine($"{table}: type {facts.TableType}, ownership {facts.Ownership}, audit {facts.Audit}, overriddencreatedon {(facts.HasOverride ? "present" : "ABSENT")}, ttlinseconds {(facts.HasTtl ? "present" : "absent")}");
                var partition = table == M8Tables.Elastic ? st.Partition : "none";
                var asOf = DateTime.UtcNow.Date;
                var spec = new WriteSpec($"m8-{table}", table, WritePaths.Parse(st.Path), st.Dop, args.GetInt("max-throttles", 10), args.GetInt("max-failures", 3));
                var result = await Writer.RunAsync(ctx, spec, Rows.Batches(st.Rows, st.Size, i => M8Tables.Row(run, table, partition, i, asOf, null, facts.HasOverride)), (st.Rows + st.Size - 1) / st.Size);
                var s = result.Stats;
                var countAfterWrite = await PagedReader.CountAsync(ctx, TagFilter.ForTable(table, run));
                csv.Row("write", table, facts.TableType, facts.Ownership, facts.Audit, partition, st.Path, st.Size, st.Dop, st.Rows, s.RowsOk, s.RowsFailed, result.WallS, result.RowsPerS,
                    s.ThrottleTotal, s.RetryAfterTotalS, null, countAfterWrite, result.RowsPerS >= 150, null, s.FailureSummary);
                Console.WriteLine($"  write: {s.RowsOk:N0}/{st.Rows:N0} rows in {result.WallS:0.0}s ({result.RowsPerS:0.0} rows/s; target >= 150), rows now {countAfterWrite:N0}, throttles {s.ThrottleTotal}");
                if (result.ExitCode != 0) { exit = result.ExitCode; goto Done; }

                if (table == M8Tables.Elastic && st.TtlRows > 0 && facts.HasTtl)
                {
                    var ttlSpec = new WriteSpec("m8-ttl", table, WritePaths.Parse(st.Path), st.Dop, 10, 3);
                    var ttl = await Writer.RunAsync(ctx, ttlSpec, Rows.Batches(st.TtlRows, st.Size, i => M8Tables.Row(run, table, partition, st.Rows + i, asOf, st.TtlSeconds, facts.HasOverride)), (st.TtlRows + st.Size - 1) / st.Size);
                    var note = $"ttlinseconds={st.TtlSeconds}; rows expire in the background";
                    var expiredAfter = await ObserveTtlAsync(ctx, run, table, st.Rows, st.TtlObserveMinutes);
                    csv.Row("ttl", table, facts.TableType, facts.Ownership, facts.Audit, partition, st.Path, st.Size, st.Dop, st.TtlRows, ttl.Stats.RowsOk, ttl.Stats.RowsFailed, ttl.WallS, ttl.RowsPerS,
                        ttl.Stats.ThrottleTotal, ttl.Stats.RetryAfterTotalS, null, null, null, st.TtlSeconds, expiredAfter is { } sec ? $"{note}; all TTL rows gone after {sec:0}s" : $"{note}; expiry not observed (observe minutes {st.TtlObserveMinutes})");
                    Console.WriteLine($"  ttl: {ttl.Stats.RowsOk:N0} rows with ttlinseconds={st.TtlSeconds}; {(expiredAfter is { } e ? $"expired after {e:0}s" : "expiry not observed")}");
                }
                else if (table == M8Tables.Elastic)
                    csv.Row("ttl", table, facts.TableType, facts.Ownership, facts.Audit, partition, null, null, null, 0, 0, 0, null, null, null, null, null, null, null, null, facts.HasTtl ? "ttl rows not requested" : "ttlinseconds column ABSENT");

                await MeasureRemovalAsync(ctx, csv, table, facts, partition, run, st);
            }
Done:
            ;
        }
        finally
        {
            var dropCode = await Ps1.RunAsync("Remove-PerfDkTables.ps1", ctx.EnvUrl);
            foreach (var t in new[] { M8Tables.Elastic, M8Tables.Standard })
            {
                var gone = await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{t}')?$select=LogicalName") is null;
                Console.WriteLine($"  drop {t}: {(gone ? "verified gone (metadata 404)" : "STILL PRESENT")}");
                csv.Row("drop", t, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, gone ? "metadata 404 verified" : "STILL PRESENT: run Remove-PerfDkTables.ps1 and report");
                if (!gone) exit = exit == 0 ? 6 : exit;
            }
            if (dropCode != 0 && exit == 0) exit = 6;
        }
        Console.WriteLine($"Wrote {csv.Path}");
        return exit;
    }

    private sealed record TableFacts(string TableType, string Ownership, bool Audit, bool HasOverride, bool HasTtl);

    private static async Task<TableFacts> FactsAsync(HarnessContext ctx, string table)
    {
        using var def = await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{table}')?$select=TableType,OwnershipType,IsAuditEnabled")
                        ?? throw new InvalidOperationException($"{table} not found after creation.");
        var root = def.RootElement;
        var audit = root.TryGetProperty("IsAuditEnabled", out var a) && a.TryGetProperty("Value", out var v) && v.GetBoolean();
        var over = await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{table}')/Attributes(LogicalName='overriddencreatedon')?$select=LogicalName,IsValidForCreate");
        var ttl = await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{table}')/Attributes(LogicalName='ttlinseconds')?$select=LogicalName");
        return new TableFacts(root.GetProperty("TableType").GetString() ?? "", root.GetProperty("OwnershipType").GetString() ?? "", audit,
            over is not null && over.RootElement.GetProperty("IsValidForCreate").GetBoolean(), ttl is not null);
    }

    private static async Task<double?> ObserveTtlAsync(HarnessContext ctx, string run, string table, int ttlStartIndex, int minutes)
    {
        if (minutes <= 0) return null;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromMinutes(minutes))
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
            var q = TagFilter.ForTable(table, run);
            q.Criteria.AddCondition("ttlinseconds", ConditionOperator.NotNull);
            var left = await PagedReader.CountAsync(ctx, q);
            Console.WriteLine($"  ttl: {left:N0} TTL rows still present after {sw.Elapsed.TotalSeconds:0}s");
            if (left == 0) return sw.Elapsed.TotalSeconds;
        }
        return null;
    }

    private static async Task MeasureRemovalAsync(HarnessContext ctx, CsvOut csv, string table, TableFacts facts, string partition, string run, Settings st)
    {
        var before = await PagedReader.CountAsync(ctx, TagFilter.ForTable(table, run));
        // 1. Bulk delete (the way the cleanup command removes rows). May be refused on an elastic table: that outcome is itself the finding.
        var sw = Stopwatch.StartNew();
        string note;
        try { note = await BulkDeleter.RunAsync(ctx, TagFilter.ForTable(table, run), $"perf-dk-m8-{table}-{DateTime.UtcNow:HHmmss}", 2, 1500); }
        catch (Exception ex) when (ex is not OperationCanceledException) { note = "bulk delete refused: " + SdkTransport.Short(ex.Message); }
        sw.Stop();
        var after = await PagedReader.CountAsync(ctx, TagFilter.ForTable(table, run));
        var removed = before - after;
        csv.Row("remove-bulkdelete", table, facts.TableType, facts.Ownership, facts.Audit, partition, "bulkdelete", null, null, before, removed, null, sw.Elapsed.TotalSeconds,
            sw.Elapsed.TotalSeconds > 0 ? removed / sw.Elapsed.TotalSeconds : 0, null, null, before, after, null, null, note);
        Console.WriteLine($"  remove (bulk delete): {before:N0} -> {after:N0} in {sw.Elapsed.TotalSeconds:0.0}s. {note}");

        // 2. DeleteMultiple on what is left (elastic tables; the message the platform documents for them).
        if (after > 0 && facts.TableType == "Elastic")
        {
            sw.Restart();
            var failures = 0;
            var ids = new List<(Guid Id, string? Partition)>();
            var q = TagFilter.ForTable(table, run);
            q.ColumnSet = new ColumnSet(M8Tables.Pk(table), "partitionid");
            q.PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 };
            while (true)
            {
                var page = await ctx.Service.RetrieveMultipleAsync(q);
                ids.AddRange(page.Entities.Select(e => (e.Id, (string?)e.GetAttributeValue<string>("partitionid"))));
                if (!page.MoreRecords) break;
                q.PageInfo.PageNumber++;
                q.PageInfo.PagingCookie = page.PagingCookie;
            }
            await Parallel.ForEachAsync(ids.Chunk(st.Size), new ParallelOptions { MaxDegreeOfParallelism = st.Dop }, async (chunk, ct) =>
            {
                var refs = new EntityReferenceCollection();
                foreach (var (id, p) in chunk)
                    refs.Add(p is null
                        ? new EntityReference(table, id)
                        : new EntityReference(table, new KeyAttributeCollection { { M8Tables.Pk(table), id }, { "partitionid", p } }));
                for (var attempt = 0; attempt < 8; attempt++)
                {
                    try { await ctx.Service.ExecuteAsync(new DeleteMultipleRequest { Targets = refs }, ct); return; }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        var o = SdkTransport.Classify(ex, 0);
                        if (o.Throttled is not { } t) { Interlocked.Increment(ref failures); Console.WriteLine($"  DeleteMultiple failed: {o.ErrorCode} {o.ErrorText}"); return; }
                        await Task.Delay(Backoff.Wait(t, attempt), ct);
                    }
                }
            });
            sw.Stop();
            var left = await PagedReader.CountAsync(ctx, TagFilter.ForTable(table, run));
            csv.Row("remove-deletemultiple", table, facts.TableType, facts.Ownership, facts.Audit, partition, "deletemultiple", st.Size, st.Dop, ids.Count, ids.Count - left, failures, sw.Elapsed.TotalSeconds,
                sw.Elapsed.TotalSeconds > 0 ? (ids.Count - left) / sw.Elapsed.TotalSeconds : 0, null, null, ids.Count, left, null, null, $"failed batches {failures}");
            Console.WriteLine($"  remove (DeleteMultiple): {ids.Count:N0} -> {left:N0} in {sw.Elapsed.TotalSeconds:0.0}s, failed batches {failures}");
        }
    }
}

internal static class Ps1
{
    /// <summary>Runs one of the harness scripts with pwsh (Windows PowerShell as a fallback) and echoes its output.</summary>
    public static async Task<int> RunAsync(string script, string envUrl, bool dryRun = false)
    {
        var path = Find(script);
        var shell = FindShell();
        var psi = new ProcessStartInfo(shell) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-File", path, "-EnvironmentUrl", envUrl }) psi.ArgumentList.Add(a);
        if (dryRun) psi.ArgumentList.Add("-DryRun");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {shell}.");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        Console.WriteLine(await outTask);
        var err = await errTask;
        if (err.Length > 0) Console.Error.WriteLine(err);
        return p.ExitCode;
    }

    private static string Find(string script)
    {
        var inOut = Path.Combine(AppContext.BaseDirectory, script);
        if (File.Exists(inOut)) return inOut;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Docketing.PerfHarness.csproj"))) return Path.Combine(dir.FullName, script);
        throw new FileNotFoundException($"Script {script} not found.");
    }

    private static string FindShell()
    {
        foreach (var name in new[] { "pwsh", "powershell" })
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
                if (File.Exists(Path.Combine(dir, name + (OperatingSystem.IsWindows() ? ".exe" : "")))) return name;
        return "pwsh";
    }
}
