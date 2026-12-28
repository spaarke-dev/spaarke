// =====================================================================================
//  Docketing perf harness. cleanup: deletes every row carrying the run tag, children before parents (events, then rights, then
//  families), by tag only, with counts before and after per table. It first counts UNTAGGED rows that reference a tagged row (any
//  lookup) and refuses to delete when that count is above zero. It cannot delete anything without the tag: every delete query is
//  built by TagFilter and asserted tagged before it is sent.
//  The bulk-delete job and its polling are copied from the throughput spike (delete-all).
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Docketing.PerfHarness;

internal sealed record OrphanFinding(string ReferencingEntity, string ReferencingAttribute, string ReferencedTable, int Count, bool More, string? Error);

internal static class OrphanCheck
{
    public static readonly string[] TaggedTables = { Names.Event, Names.Right, Names.Family };

    private static string PkOf(string table) => table switch { Names.Event => Names.EventId, Names.Right => Names.RightId, Names.Family => Names.FamilyId, _ => throw new ArgumentException(table) };

    /// <summary>
    /// The tables a user can link to a tagged row: custom tables, notes, activities (activitypointer covers every type: email, appointment, task) and connections.
    /// Every other relationship is skipped, and cleanup prints each skipped one.
    /// </summary>
    public static bool IsChecked(string referencingEntity) =>
        referencingEntity.StartsWith("sprk_", StringComparison.Ordinal) || referencingEntity is "annotation" or "activitypointer" or "connection";

    /// <summary>
    /// FetchXML for "rows of <paramref name="refEntity"/> whose <paramref name="refAttr"/> points at a tagged row of <paramref name="referenced"/>,
    /// and that are not themselves tagged". The self filter applies only when the referencing table is one of the three tagged tables.
    /// </summary>
    public static string BuildFetch(string refEntity, string refPk, string refAttr, string referenced, string run)
    {
        var prefix = Tag.Prefix(run) + "%";
        var self = TaggedTables.Contains(refEntity)
            ? $"<filter type=\"and\">{Fx.Cond(TagFilter.NameColumn(refEntity), "not-like", prefix)}</filter>"
            : "";
        return $"<fetch count=\"5000\"><entity name=\"{Fx.Esc(refEntity)}\"><attribute name=\"{Fx.Esc(refPk)}\"/>{self}" +
               $"<link-entity name=\"{Fx.Esc(referenced)}\" from=\"{PkOf(referenced)}\" to=\"{Fx.Esc(refAttr)}\" link-type=\"inner\" alias=\"p\">" +
               $"<filter type=\"and\">{Fx.Cond(TagFilter.NameColumn(referenced), "like", prefix)}</filter></link-entity></entity></fetch>";
    }

    public static async Task<(List<OrphanFinding> Findings, List<string> Skipped)> RunAsync(HarnessContext ctx, CancellationToken ct = default)
    {
        var findings = new List<OrphanFinding>();
        var skipped = new List<string>();
        foreach (var referenced in TaggedTables)
        {
            using var rels = await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{referenced}')/OneToManyRelationships?$select=ReferencingEntity,ReferencingAttribute", ct)
                             ?? throw new InvalidOperationException($"Table {referenced} not found.");
            foreach (var rel in rels.RootElement.GetProperty("value").EnumerateArray())
            {
                var refEntity = rel.GetProperty("ReferencingEntity").GetString()!;
                var refAttr = rel.GetProperty("ReferencingAttribute").GetString()!;
                if (!IsChecked(refEntity)) { skipped.Add($"{refEntity}.{refAttr}"); continue; }
                try
                {
                    using var def = await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{refEntity}')?$select=PrimaryIdAttribute", ct);
                    var pk = def!.RootElement.GetProperty("PrimaryIdAttribute").GetString()!;
                    var result = await ctx.Service.RetrieveMultipleAsync(new FetchExpression(BuildFetch(refEntity, pk, refAttr, referenced, ctx.Run)), ct);
                    findings.Add(new OrphanFinding(refEntity, refAttr, referenced, result.Entities.Count, result.MoreRecords, null));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Fail closed: a relationship that cannot be checked counts as a finding.
                    findings.Add(new OrphanFinding(refEntity, refAttr, referenced, 0, false, SdkTransport.Short(ex.Message)));
                }
            }
        }
        return (findings, skipped);
    }

    /// <summary>The total the refusal rule tests: rows found, plus one for every relationship that could not be checked.</summary>
    public static int Total(IEnumerable<OrphanFinding> findings) => findings.Sum(f => f.Count + (f.Error is null ? 0 : 1));
}

internal static class BulkDeleter
{
    /// <summary>Submits a bulk-delete job for a tag-asserted query and polls it to a final status. Returns a note with the job's counts.</summary>
    public static async Task<string> RunAsync(HarnessContext ctx, QueryExpression query, string jobName, int pollSeconds = 2, int maxPolls = 3000)
    {
        ctx.Audit.Write("bulk delete job");
        var response = (BulkDeleteResponse)await ctx.Service.ExecuteAsync(new BulkDeleteRequest
        {
            JobName = jobName,
            QuerySet = new[] { query },
            StartDateTime = DateTime.UtcNow,
            SendEmailNotification = false,
            ToRecipients = Array.Empty<Guid>(),
            CCRecipients = Array.Empty<Guid>(),
            RecurrencePattern = string.Empty,
        });
        for (var i = 0; i < maxPolls; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(pollSeconds));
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
        return $"bulk delete job still running after {maxPolls * pollSeconds} s polling";
    }
}

internal static class Cleanup
{
    /// <summary>Delete order: children before parents.</summary>
    public static readonly string[] Order = { Names.Event, Names.Right, Names.Family };

    public static async Task<int> RunAsync(HarnessContext ctx, Args args)
    {
        var planOnly = args.Has("plan-only");
        await ctx.LoadFactsAsync();
        Console.WriteLine($"cleanup: run tag '{ctx.Run}' on {ctx.EnvUrl} ({ctx.EnvLabel}); {(planOnly ? "PLAN ONLY (read-only)" : "will DELETE tagged rows")}");
        Console.WriteLine($"  tag filter: {TagFilter.NameColumn(Names.Event)} / {Names.RightName} like '{Tag.Prefix(ctx.Run)}%'; rights and families also {Names.SourceSystem} = '{Tag.SourceSystem(ctx.Run)}'");

        var before = new Dictionary<string, int>();
        foreach (var table in Order)
        {
            before[table] = await PagedReader.CountAsync(ctx, TagFilter.ForTable(table, ctx.Run));
            Console.WriteLine($"  before: {table,-14} {before[table],10:N0} tagged rows");
        }

        var (findings, skipped) = await OrphanCheck.RunAsync(ctx);
        foreach (var f in findings.Where(f => f.Count > 0 || f.Error is not null))
            Console.WriteLine($"  ORPHAN: {f.ReferencingEntity}.{f.ReferencingAttribute} -> {f.ReferencedTable}: {f.Count}{(f.More ? "+" : "")} untagged rows {(f.Error is null ? "" : "(UNCHECKED: " + f.Error + ")")}");
        var orphans = OrphanCheck.Total(findings);
        Console.WriteLine($"  untagged rows that reference a tagged row (sprk_ tables, notes, activities, connections): {orphans} ({findings.Count} relationships checked, {skipped.Count} not checked)");
        if (skipped.Count > 0) Console.WriteLine($"  not checked: {string.Join(", ", skipped.Distinct().Order(StringComparer.Ordinal))}");

        using var csv = new CsvOut(ctx, planOnly ? "cleanup-plan" : "cleanup", "table", "phase", "rows_before", "rows_after", "seconds", "orphan_untagged_referencing", "note");
        foreach (var t in Order) csv.Row(t, "before", before[t], null, null, orphans, planOnly ? "plan-only" : "");

        if (orphans > 0)
        {
            Console.WriteLine("REFUSED: untagged rows reference tagged rows. Nothing was deleted. Remove or re-point those rows (they are not synthetic), then re-run.");
            return 4;
        }
        if (planOnly)
        {
            foreach (var t in Order) Console.WriteLine($"  WOULD delete {before[t],10:N0} {t} rows (bulk delete, tag-filtered)");
            Console.WriteLine($"Wrote {csv.Path}");
            return 0;
        }

        if (!ConfirmGate.Check(args, before.Values.Sum(v => (long)v), "cleanup", "delete")) return 2;

        foreach (var table in Order)
        {
            if (before[table] == 0) { csv.Row(table, "delete", 0, 0, 0, orphans, "nothing to delete"); continue; }
            var query = TagFilter.ForTable(table, ctx.Run);
            TagFilter.AssertTagged(query, table, ctx.Run); // belt and braces: the filter is asserted again at the call
            var sw = Stopwatch.StartNew();
            var note = await BulkDeleter.RunAsync(ctx, query, $"perf-dk-cleanup-{ctx.Run}-{table}-{DateTime.UtcNow:HHmmss}");
            sw.Stop();
            var after = await PagedReader.CountAsync(ctx, TagFilter.ForTable(table, ctx.Run));
            Console.WriteLine($"  {table}: {before[table]:N0} -> {after:N0} in {sw.Elapsed.TotalSeconds:0.0}s. {note}");
            csv.Row(table, "delete", before[table], after, sw.Elapsed.TotalSeconds, orphans, note);
            if (after > 0) { Console.WriteLine($"  {table} still holds {after} tagged rows; stopping before deleting its parents."); return 5; }
        }
        Console.WriteLine($"cleanup complete. Wrote {csv.Path}");
        return 0;
    }
}
