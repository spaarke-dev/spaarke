using System.Collections;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate.Checks;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// Rejects every row that names a rejected row of the batch as its parent, and every row whose parent is one only while a rejected row is
/// loaded (<see cref="FoundParents.Deciding"/>), and their children in turn, until nothing changes. The stage calls
/// it after its last check, so it does not matter which check rejected the parent: a check that rejects rows needs nothing else.
/// </summary>
/// <remarks>
/// <para>A parent the batch rejects is not taken from Dataverse instead, also when a record with its key is there.</para>
/// <para><b>Passes and memory.</b> Nothing when no row is rejected. Otherwise one pass over the tables that name parents, for eight bytes per
/// child and parent or deciding row, and one over the tables with a child to reject. The rows in between are walked in memory, each once, so
/// neither the depth of a chain nor a cycle matters.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="ReferentialCheck"/>. Extension: a check cannot see what the
/// checks after it reject. Cost of doing nothing: the load creates rows whose parent it left out.</para>
/// </remarks>
public sealed class ParentCascade(
    KeyIndexes indexes, ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors, ILogger<ParentCascade> logger)
{
    /// <summary>The member of the section <see cref="RequiredChecks.Referential"/> that counts these rows.</summary>
    internal const string SectionMember = "rejectedParents";

    /// <exception cref="StageRefusedException">A check rejected a row that is not there, or the mapped rows are not those of the summary.</exception>
    internal async Task RejectChildrenAsync(Guid runId, ValidationContext context, ValidationFindings findings, CancellationToken ct)
    {
        var tables = new JsonObject();
        if (context.Tables.Any(table => findings.Rejected(table).Count > 0))
        {
            var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
            var keys = new ParentKeys(context, descriptors);
            var children = await ChildrenAsync(context, index, keys, ct).ConfigureAwait(false);
            var rejected = Rejected(context, index, findings);
            Spread(children, rejected);

            HashSet<string> affected = [.. children.Where(child => rejected[child.Parent]).Select(child => index.TableOf(child.Row))];
            foreach (var table in context.Tables.Where(affected.Contains))
            {
                tables[table] = await ReportAsync(context, index, keys, table, rejected, findings, ct).ConfigureAwait(false);
            }
        }

        if (!findings.Sections.TryGetValue(RequiredChecks.Referential, out var section))
        {
            findings.Sections[RequiredChecks.Referential] = section = [];
        }

        section[SectionMember] = new JsonObject { ["tables"] = tables };
        logger.LogInformation("Children of rejected parents rejected. BatchId={BatchId} RunId={RunId} Tables={Tables} Blocks={Blocks}",
            context.BatchId, runId, tables.Count, findings.Blocking.Contains(RequiredChecks.Referential));
    }

    /// <summary>Every row that depends on a row of the batch for a parent, sorted by the row depended on.</summary>
    private async Task<List<(int Parent, int Row)>> ChildrenAsync(ValidationContext context, KeyIndex index, ParentKeys keys, CancellationToken ct)
    {
        var children = new List<(int Parent, int Row)>();
        foreach (var table in keys.TablesOf(context.Tables))
        {
            var row = index.FirstOf(table);
            await foreach (var staged in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
            {
                foreach (var parent in keys.Of(table, staged.Values))
                {
                    if (RowOf(index, parent) is >= 0 and var named)
                    {
                        children.Add((named, row));
                    }

                    foreach (var deciding in Deciding(parent))
                    {
                        children.Add((deciding, row));
                    }
                }

                row++;
            }
        }

        children.Sort();
        return children;
    }

    /// <summary>The row of the batch that is the parent, or -1.</summary>
    private int RowOf(KeyIndex index, NamedParent parent) =>
        parent.Column.IsSourceId ? index.Find(parent.Column, parent.Key).Row : records.Find(parent.Column, parent.Key)?.Row ?? -1;

    /// <summary>The rows of the batch that take the parent's key away from another record.</summary>
    private int[] Deciding(NamedParent parent) =>
        parent.Column.IsSourceId ? [] : records.Find(parent.Column, parent.Key)?.Deciding ?? [];

    private static BitArray Rejected(ValidationContext context, KeyIndex index, ValidationFindings findings)
    {
        var rejected = new BitArray(index.Rows);
        foreach (var (table, position) in context.Tables.SelectMany(table => findings.Rejected(table).Select(position => (table, position))))
        {
            rejected[index.RowAt(table, position) is >= 0 and var row ? row : throw new StageRefusedException(StageCodes.DecisionsInvalid)] = true;
        }

        return rejected;
    }

    /// <summary>Marks the children of every marked row, each once.</summary>
    private static void Spread(List<(int Parent, int Row)> children, BitArray rejected)
    {
        var open = new Stack<int>(Enumerable.Range(0, rejected.Count).Where(row => rejected[row]));
        while (open.TryPop(out var parent))
        {
            for (var at = ~children.BinarySearch((parent, -1)); at < children.Count && children[at].Parent == parent; at++)
            {
                if (!rejected[children[at].Row])
                {
                    rejected[children[at].Row] = true;
                    open.Push(children[at].Row);
                }
            }
        }
    }

    /// <summary>Hands over each lookup of the table that names a rejected row, or whose parent a rejected row decides. The reason holds the
    /// parent's source id, and of a parent that is matched on another column no value.</summary>
    private async Task<JsonObject> ReportAsync(
        ValidationContext context, KeyIndex index, ParentKeys keys, string table, BitArray rejected, ValidationFindings findings, CancellationToken ct)
    {
        var counts = new FindingCounts(index.RowsOf(table));
        await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            counts.NextRow();
            foreach (var parent in keys.Of(table, row.Values))
            {
                var isNamed = RowOf(index, parent) is >= 0 and var named && rejected[named];
                if (!isNamed && !Deciding(parent).Any(deciding => rejected[deciding]))
                {
                    continue;
                }

                var column = parent.Lookup.Column;
                counts.Reject(column, StageCodes.ParentRejected);
                await findings.AddAsync(
                    RequiredChecks.Referential,
                    new RowFinding(
                        table, row.Position, TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId)), RowFindingSeverity.Rejected,
                        StageCodes.ParentRejected,
                        !isNamed ? $"{column}: a row that decides the parent is rejected."
                        : parent.Column.IsSourceId ? $"{column}: the parent {parent.Key} is rejected."
                        : $"{column}: the parent is rejected."),
                    ct).ConfigureAwait(false);
            }
        }

        return counts.ToJson();
    }
}
