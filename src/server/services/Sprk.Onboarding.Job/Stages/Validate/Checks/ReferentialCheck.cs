using System.Text.Json.Nodes;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>referential</c>: every parent a row names is one row of the batch or one record of Dataverse. A row that names none, or a
/// key that several have, is rejected. A row whose filing is ambiguous, because it fills two lookups of the second pass that both file it, is
/// listed with a warning.
/// </summary>
/// <remarks>
/// <para>Where the parent's table stands in the load order does not matter: a lookup to a table that loads later is filled in the second pass,
/// and the table descriptors allow no other. <see cref="ParentCascade"/> rejects the children of rejected parents.</para>
/// <para>One pass over the tables that name parents, and one more over a table with a finding.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="KeyIndex"/> and <see cref="ParentRecords"/>, which it asks.
/// Extension: neither knows a child. Cost of doing nothing: an orphan is found out while the load writes.</para>
/// </remarks>
internal sealed class ReferentialCheck(
    KeyIndexes indexes, DedupeDecisions decisions, ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors) : IValidationCheck
{
    public string SectionName => RequiredChecks.Referential;

    /// <exception cref="StageRefusedException">Dataverse gave no whole answer, or the mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
        var decided = await decisions.OfAsync(context, ct).ConfigureAwait(false);
        var keys = new ParentKeys(context, descriptors);
        var tables = new JsonObject();
        foreach (var table in keys.TablesOf(context.Tables))
        {
            var isAsked = false;
            var hasTwoFilings = false;
            var filings = SecondPassFilings(table);
            await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
            {
                foreach (var parent in keys.Of(table, row.Values).Where(parent => !IsInBatch(index, parent)))
                {
                    records.Want(parent.Column, parent.Key);
                    isAsked = true;
                }

                hasTwoFilings |= filings.Count > 1 && FiledBy(filings, row).Count > 1;
            }

            await records.AskAsync(context, index, decided, ct).ConfigureAwait(false);
            tables[table] = await ReportAsync(
                context, index, keys, table, filings, hasFindings: hasTwoFilings || (isAsked && records.HasDefects), report, ct).ConfigureAwait(false);
        }

        return new ValidationCheckResult(new JsonObject { ["tables"] = tables }, Blocks: false);
    }

    /// <summary>Whether the batch has a row with the source id that names the parent. Several such rows are all rejected as they are.</summary>
    private static bool IsInBatch(KeyIndex index, NamedParent parent) => parent.Column.IsSourceId && index.Find(parent.Column, parent.Key).Count > 0;

    /// <summary>The lookups of the table that are filled in the second pass and say what the row is filed under.</summary>
    private List<string> SecondPassFilings(string table)
    {
        var filings = RecordFilingLookups.ByTable.GetValueOrDefault(table) ?? [];
        return [.. descriptors.Find(table)!.ParentLookups
            .Where(lookup => lookup.Deferred && filings.Any(filing => filing.Column == lookup.Column))
            .Select(lookup => lookup.Column).Order(StringComparer.Ordinal)];
    }

    private static List<string> FiledBy(List<string> filings, MappedRow row) =>
        filings.FindAll(column => TransformValues.Trimmed(row.Values.GetValueOrDefault(column)) is not null);

    private async Task<JsonObject> ReportAsync(
        ValidationContext context, KeyIndex index, ParentKeys keys, string table, List<string> filings, bool hasFindings,
        Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var counts = new FindingCounts(index.RowsOf(table));
        if (!hasFindings)
        {
            return counts.ToJson();
        }

        await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            counts.NextRow();
            foreach (var parent in keys.Of(table, row.Values).Where(parent => !IsInBatch(index, parent)))
            {
                var column = parent.Lookup.Column;
                switch (records.Find(parent.Column, parent.Key)!.Value.Count)
                {
                    case 0:
                        counts.Reject(column, StageCodes.ParentMissing);
                        await GiveAsync(row, RowFindingSeverity.Rejected, StageCodes.ParentMissing,
                            $"{column}: neither the batch nor Dataverse has this {parent.Lookup.TargetTable}.").ConfigureAwait(false);
                        break;
                    case > 1:
                        counts.Reject(column, StageCodes.ParentNotUnique);
                        await GiveAsync(row, RowFindingSeverity.Rejected, StageCodes.ParentNotUnique,
                            $"{column}: more than one {parent.Lookup.TargetTable} has this key.").ConfigureAwait(false);
                        break;
                }
            }

            if (filings.Count > 1 && FiledBy(filings, row) is { Count: > 1 } filed)
            {
                var columns = string.Join(", ", filed);
                counts.Warn(columns, StageCodes.FilingAmbiguous);
                await GiveAsync(row, RowFindingSeverity.Warned, StageCodes.FilingAmbiguous, $"{columns}: the row fills each of them, and its filing is ambiguous.").ConfigureAwait(false);
            }
        }

        return counts.ToJson();

        ValueTask GiveAsync(MappedRow row, RowFindingSeverity severity, string code, string reason) => report(new RowFinding(
            table, row.Position, TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId)), severity, code, reason));
    }
}
