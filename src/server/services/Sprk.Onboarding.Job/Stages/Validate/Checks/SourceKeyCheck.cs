using System.Text.Json.Nodes;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>sourceKeys</c>: every row has a source id the load takes, and no two rows of a table share one, whichever entities of the
/// mapping made them. In a table whose record number has no key in Dataverse, no two rows share a number; a row that is dropped as a duplicate
/// does not count there. All rows that share are rejected.
/// </summary>
/// <remarks>
/// <para>A table's rows are read again only when <see cref="KeyIndex"/> knows of a defect in it.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="KeyIndex"/>. Extension: it holds keys and makes no findings.
/// Cost of doing nothing: of two rows with one source id the last would win.</para>
/// </remarks>
internal sealed class SourceKeyCheck(KeyIndexes indexes, DedupeDecisions decisions, MappedRowReader rows) : IValidationCheck
{
    public string SectionName => RequiredChecks.SourceKeys;

    /// <exception cref="StageRefusedException">Dataverse gave no whole answer, or the mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
        var decided = await decisions.OfAsync(context, ct).ConfigureAwait(false);
        var tables = new JsonObject();
        foreach (var table in context.Tables.Where(index.TablesWithDefects.Contains))
        {
            tables[table] = await ReportAsync(context, index, decided, table, report, ct).ConfigureAwait(false);
        }

        return new ValidationCheckResult(new JsonObject { ["rows"] = index.Rows, ["tables"] = tables }, Blocks: false);
    }

    private async Task<JsonObject> ReportAsync(
        ValidationContext context, KeyIndex index, DedupeResult decided, string table, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var id = KeyColumn.SourceIdOf(table);
        var number = KeyColumn.NumberOf(table);
        var counts = new FindingCounts(index.RowsOf(table));
        var position = index.FirstOf(table) - 1;
        await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            counts.NextRow();
            position++;
            var sourceId = TransformValues.Text(row.Values.GetValueOrDefault(id.Column));
            if (SourceKey.ValidateSourceId(sourceId) is { } code)
            {
                await RejectAsync(id.Column, code, "the row has no source id that the load takes.").ConfigureAwait(false);
            }
            else if (index.Find(id, sourceId!).Count > 1)
            {
                await RejectAsync(id.Column, BulkWriteCodes.DuplicateKey, "another row for this table has the same source id.").ConfigureAwait(false);
            }

            if (number is not null && !decided.Survivors.ContainsKey(position) && IsShared(number, row))
            {
                await RejectAsync(number.Column, RecordNumberCheck.NumberDuplicateInBatchCode, "another row for this table has the same number.").ConfigureAwait(false);
            }

            ValueTask RejectAsync(string column, string reasonCode, string reason)
            {
                counts.Reject(column, reasonCode);
                return report(new RowFinding(table, row.Position, sourceId, RowFindingSeverity.Rejected, reasonCode, $"{column}: {reason}"));
            }
        }

        return counts.ToJson();

        bool IsShared(KeyColumn column, MappedRow row) =>
            column.KeyOf(row.Values.GetValueOrDefault(column.Column)) is { } key && index.RowsWith(column, key).Where(other => !decided.Survivors.ContainsKey(other)).Skip(1).Any();
    }
}
