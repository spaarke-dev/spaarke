using System.Collections;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// Rejects every row that names a rejected row of the batch as its parent, and every row whose parent is one only while a rejected row is
/// loaded (<see cref="FoundParents.Deciding"/>), and their children in turn, until nothing changes. The stage calls
/// it after its last check, so it does not matter which check rejected the parent: a check that rejects rows needs nothing else.
/// </summary>
/// <remarks>
/// <para>A row that names a dropped row is a child of the row that stands for it, and gets that row's source id
/// (<see cref="RowAction.Repoint"/>), also when it names the parent by another column that no other row or record has the value in. A row that
/// itself stands for the parent it names is rejected, also when it has the named value itself and so does a row that it stands for. A dropped
/// row falls with the row that stands for it.</para>
/// <para>A lookup that is <see cref="ParentLookup.Optional"/> rejects no row: where its parent is rejected, missing or more than one, the row
/// loads without the lookup (<see cref="RowAction.Without"/>).</para>
/// <para>A parent the batch rejects is not taken from Dataverse instead, also when a record with its key is there.</para>
/// <para><b>Passes and memory.</b> Nothing when no row is rejected or dropped and every named parent was found. Otherwise one pass over the tables that name parents, for eight bytes per
/// child and parent or deciding row, and one over the tables with a child to reject or a lookup to leave out. The rows in between are walked in memory, each once, so
/// neither the depth of a chain nor a cycle matters.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="ReferentialCheck"/>. Extension: a check cannot see what the
/// checks after it reject. Cost of doing nothing: the load creates rows whose parent it left out.</para>
/// </remarks>
public sealed class ParentCascade(
    KeyIndexes indexes, DedupeDecisions decisions, ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors, ILogger<ParentCascade> logger)
{
    /// <summary>The member of the section <see cref="RequiredChecks.Referential"/> that counts these rows.</summary>
    internal const string SectionMember = "rejectedParents";

    /// <summary>The member of that section that counts the lookups left out, by table and column.</summary>
    internal const string WithoutMember = "loadedWithout";

    /// <summary>What the reason of such a lookup ends with.</summary>
    private const string LoadedWithout = "The row is loaded without it.";

    /// <returns>Per table the lookups of its loaded rows that get another parent key or are left out.</returns>
    /// <exception cref="StageRefusedException">A check rejected a row that is not there, or the mapped rows are not those of the summary.</exception>
    internal async Task<IReadOnlyDictionary<string, List<RowDecision>>> RejectChildrenAsync(
        Guid runId, ValidationContext context, ValidationFindings findings, CancellationToken ct)
    {
        var decisionsOf = context.Tables.ToDictionary(table => table, _ => new List<RowDecision>(), StringComparer.Ordinal);
        var decided = await decisions.OfAsync(context, ct).ConfigureAwait(false);
        var tables = new JsonObject();
        if (decided.Survivors.Count > 0 || records.HasDefects || context.Tables.Any(table => findings.Rejected(table).Count > 0))
        {
            var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
            var keys = new ParentKeys(context, descriptors);
            var (children, optional, repoints, ownParents) = await ChildrenAsync(context, index, decided, keys, ct).ConfigureAwait(false);
            var rejected = Rejected(context, index, findings);
            ownParents.ForEach(row => rejected[row] = true);
            Spread(children, rejected);

            HashSet<string> affected = [.. children.Where(child => rejected[child.Parent]).Select(child => child.Row).Concat(ownParents)
                .Concat(optional.Where(child => child.Parent < 0 || rejected[child.Parent]).Select(child => child.Row)).Select(index.TableOf)];
            var without = new HashSet<(int Row, string Column)>();
            foreach (var table in context.Tables.Where(affected.Contains))
            {
                var content = await ReportAsync(context, index, decided, keys, table, rejected, findings, without, decisionsOf[table], ct).ConfigureAwait(false);
                if (children.Exists(child => rejected[child.Parent] && index.TableOf(child.Row) == table) || ownParents.Exists(row => index.TableOf(row) == table))
                {
                    tables[table] = content;
                }
            }

            foreach (var (row, sourceId, decision) in repoints.Where(repoint => !rejected[repoint.Row] && !without.Contains((repoint.Row, repoint.Decision.Column!))))
            {
                var table = index.TableOf(row);
                decisionsOf[table].Add(decision);
                await findings.AddAsync(
                    RequiredChecks.Referential,
                    new RowFinding(
                        table, decision.Position, sourceId, RowFindingSeverity.Warned, StageCodes.ParentRepointed,
                        $"{decision.Column}: the parent is a duplicate; the lookup names the row that stands for it."),
                    ct).ConfigureAwait(false);
            }

            await RejectDroppedAsync(index, decided, rejected, findings, ct).ConfigureAwait(false);
        }

        if (!findings.Sections.TryGetValue(RequiredChecks.Referential, out var section))
        {
            findings.Sections[RequiredChecks.Referential] = section = [];
        }

        section[SectionMember] = new JsonObject { ["tables"] = tables };
        section[WithoutMember] = new JsonObject
        {
            ["tables"] = new JsonObject(decisionsOf
                .Select(table => (table.Key, Columns: table.Value.Where(decision => decision.Action is RowAction.Without)
                    .GroupBy(decision => decision.Column!, StringComparer.Ordinal).OrderBy(column => column.Key, StringComparer.Ordinal).ToList()))
                .Where(table => table.Columns.Count > 0)
                .Select(table => KeyValuePair.Create(
                    table.Key,
                    (JsonNode?)new JsonObject(table.Columns.Select(column => KeyValuePair.Create(column.Key, (JsonNode?)new JsonObject
                    {
                        ["rows"] = column.LongCount(),
                        ["withoutIt"] = descriptors.Find(table.Key)!.ParentLookups.Single(lookup => lookup.Column == column.Key).WithoutIt,
                    })))))),
        };
        logger.LogInformation("Children of rejected parents rejected. BatchId={BatchId} RunId={RunId} Tables={Tables} Blocks={Blocks}",
            context.BatchId, runId, tables.Count, findings.Blocking.Contains(RequiredChecks.Referential));
        return decisionsOf;
    }

    /// <summary>Hands over each dropped row that nothing stands for any more.</summary>
    private static async Task RejectDroppedAsync(
        KeyIndex index, DedupeResult decided, BitArray rejected, ValidationFindings findings, CancellationToken ct)
    {
        foreach (var (row, survivor) in decided.Survivors.Where(dropped => rejected[dropped.Value.Row]))
        {
            await findings.AddAsync(
                RequiredChecks.Dedupe,
                new RowFinding(
                    index.TableOf(row), index.PositionOf(row), survivor.Dropped, RowFindingSeverity.Rejected, StageCodes.DuplicateRejected,
                    $"Rule {survivor.Rule}: the row that stands for this one is rejected."),
                ct).ConfigureAwait(false);
        }
    }

    /// <summary>Every row that depends on a row of the batch for a parent, sorted by the row depended on; the same of the optional lookups, with
    /// -1 for a parent that is missing or more than one; and each lookup of a loaded row that
    /// names a dropped one; and the rows that would become their own parent so.</summary>
    private async Task<(List<(int Parent, int Row)> Children, List<(int Parent, int Row)> Optional, List<(int Row, string? SourceId, RowDecision Decision)> Repoints, List<int> OwnParents)> ChildrenAsync(
        ValidationContext context, KeyIndex index, DedupeResult decided, ParentKeys keys, CancellationToken ct)
    {
        var children = new List<(int Parent, int Row)>();
        var optional = new List<(int Parent, int Row)>();
        var repoints = new List<(int, string?, RowDecision)>();
        var ownParents = new List<int>();
        foreach (var table in keys.TablesOf(context.Tables))
        {
            var row = index.FirstOf(table);
            await foreach (var staged in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
            {
                foreach (var parent in keys.Of(table, staged.Values))
                {
                    var dependents = parent.Lookup.Optional ? optional : children;
                    if (parent.Lookup.Optional && records.IsUnclear(index, parent))
                    {
                        optional.Add((-1, row));
                    }

                    if (records.RowOf(index, decided, parent) is >= 0 and var named)
                    {
                        dependents.Add((named, row));
                    }

                    if (!decided.Gone[row])
                    {
                        if (IsOwnParentByDrop(index, decided, parent, row))
                        {
                            ownParents.Add(row);
                        }
                        else if (records.DroppedOf(index, decided, parent) is >= 0 and var dropped)
                        {
                            repoints.Add((row, TransformValues.Text(staged.Values.GetValueOrDefault(LandingColumns.SourceId)), RowDecision.Repoint(
                                staged.Position, parent.Lookup.Column, TransformValues.Text(staged.Values[parent.Lookup.Column])!,
                                decided.Survivors[dropped].SourceId, parent.Column.IsSourceId ? null : LandingColumns.SourceId)));
                        }
                    }

                    foreach (var deciding in Deciding(parent))
                    {
                        dependents.Add((deciding, row));
                    }
                }

                row++;
            }
        }

        children.Sort();
        return (children, optional, repoints, ownParents);
    }

    /// <summary>Whether the lookup of the row with the number <paramref name="row"/> ends on that row and it stands for a dropped row that has
    /// the named key.</summary>
    private bool IsOwnParentByDrop(KeyIndex index, DedupeResult decided, NamedParent parent, int row) =>
        records.RowOf(index, decided, parent) == row && ParentRecords.DroppedWith(index, decided, parent).Any(one => decided.StandingFor(one) == row);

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

    /// <summary>Hands over each lookup of the table that names a rejected row, whose parent a rejected row decides, or that a drop makes end on
    /// its own row. The reason holds the parent's source id, and of a parent that is matched on another column no value. Each optional lookup of
    /// a loaded row that is left out gets a warning, and goes to <paramref name="without"/> and <paramref name="lines"/>.</summary>
    private async Task<JsonObject> ReportAsync(
        ValidationContext context, KeyIndex index, DedupeResult decided, ParentKeys keys, string table, BitArray rejected,
        ValidationFindings findings, HashSet<(int Row, string Column)> without, List<RowDecision> lines, CancellationToken ct)
    {
        var counts = new FindingCounts(index.RowsOf(table));
        var number = index.FirstOf(table) - 1;
        await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            counts.NextRow();
            number++;
            foreach (var parent in keys.Of(table, row.Values))
            {
                if (!decided.Gone[number] && IsOwnParentByDrop(index, decided, parent, number))
                {
                    await RejectAsync(StageCodes.ParentIsItself, "the parent is a duplicate, and this row stands for it.").ConfigureAwait(false);
                    continue;
                }

                var isNamed = records.RowOf(index, decided, parent) is >= 0 and var named && rejected[named];
                var isRejected = isNamed || Deciding(parent).Any(deciding => rejected[deciding]);
                var reason = !isNamed ? "a row that decides the parent is rejected."
                    : parent.Column.IsSourceId ? $"the parent {parent.Key} is rejected."
                    : "the parent is rejected.";
                if (parent.Lookup.Optional)
                {
                    if (!decided.Gone[number] && !rejected[number] && (isRejected || records.IsUnclear(index, parent)))
                    {
                        var (code, why) = isRejected ? (StageCodes.ParentRejected, reason) : records.WhyUnclear(parent);
                        without.Add((number, parent.Lookup.Column));
                        lines.Add(RowDecision.Without(row.Position, parent.Lookup.Column, TransformValues.Text(row.Values[parent.Lookup.Column])!));
                        await GiveAsync(RowFindingSeverity.Warned, code, $"{why} {LoadedWithout}").ConfigureAwait(false);
                    }
                }
                else if (isRejected)
                {
                    await RejectAsync(StageCodes.ParentRejected, reason).ConfigureAwait(false);
                }

                ValueTask RejectAsync(string code, string reason)
                {
                    counts.Reject(parent.Lookup.Column, code);
                    return GiveAsync(RowFindingSeverity.Rejected, code, reason);
                }

                ValueTask GiveAsync(RowFindingSeverity severity, string code, string reason) => findings.AddAsync(
                    RequiredChecks.Referential,
                    new RowFinding(
                        table, row.Position, TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId)), severity, code,
                        $"{parent.Lookup.Column}: {reason}"),
                    ct);
            }
        }

        return counts.ToJson();
    }
}
