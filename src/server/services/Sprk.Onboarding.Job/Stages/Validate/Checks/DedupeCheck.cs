using System.Collections;
using System.Text.Json.Nodes;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>dedupe</c>: what <see cref="DedupeDecisions"/> decided about each row. A row that a person has to judge is rejected; a
/// dropped, skipped or matched row has a warning.
/// </summary>
/// <remarks>
/// <para><b>What holds the batch back:</b> a dedupe rule that could not be applied; a row whose record another load wrote, and a row that is
/// to update a record tied by a dedupe key, because the load can write neither; and a row that names a record tied by a dedupe key, skipped
/// or updated, in a lookup that gives somebody access or that files the row, because nobody can confirm the pair yet.</para>
/// <para>One pass over a table with something to say. The reasons and lists hold rules, columns, positions and record ids, never a value.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="DedupeDecisions"/>. Extension: it is asked before any check
/// reports and by classes that report nothing of it. Cost of doing nothing: nobody sees which rows are left out or take a record.</para>
/// </remarks>
internal sealed class DedupeCheck(
    KeyIndexes indexes, DedupeDecisions decisions, ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors) : IValidationCheck
{
    public string SectionName => RequiredChecks.Dedupe;

    /// <exception cref="StageRefusedException">Dataverse gave no whole answer, or the mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
        var decided = await decisions.OfAsync(context, ct).ConfigureAwait(false);
        var section = new Section(index, decided);
        var keys = new ParentKeys(context, descriptors);
        var hasKeyTies = decided.RowsByKey.Count > 0;
        var told = new BitArray(index.Rows);
        foreach (var row in decided.Refused.Keys.Concat(decided.Survivors.Keys)
            .Concat(decided.Records.Where(record => record.Value.Tie is not RecordTie.SourceKey).Select(record => record.Key)))
        {
            told[row] = true;
        }

        foreach (var table in context.Tables)
        {
            var guarded = hasKeyTies ? GuardedLookups(context, table) : [];
            if (guarded.Count > 0 || Enumerable.Range(index.FirstOf(table), index.RowsOf(table)).Any(row => told[row]))
            {
                await ReportAsync(context, table, section, keys, guarded, report, ct).ConfigureAwait(false);
            }
        }

        return new ValidationCheckResult(section.ToJson(), section.Codes.Count > 0);
    }

    /// <summary>The lookups of the table that give somebody access or say what the row is filed under.</summary>
    private static HashSet<string> GuardedLookups(ValidationContext context, string table) =>
    [
        .. context.ConferringColumns.GetValueOrDefault(table) ?? [],
        .. (RecordFilingLookups.ByTable.GetValueOrDefault(table) ?? []).Select(filing => filing.Column),
    ];

    private async Task ReportAsync(
        ValidationContext context, string table, Section section, ParentKeys keys, HashSet<string> guarded, Func<RowFinding, ValueTask> report,
        CancellationToken ct)
    {
        var (index, decided) = (section.Index, section.Decided);
        var counts = new FindingCounts(index.RowsOf(table));
        var row = index.FirstOf(table);
        await foreach (var staged in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            counts.NextRow();
            var sourceId = TransformValues.Text(staged.Values.GetValueOrDefault(LandingColumns.SourceId));
            if (decided.Refused.TryGetValue(row, out var refused))
            {
                counts.Reject(refused.Rule ?? LandingColumns.SourceId, refused.Code);
                await report(new RowFinding(table, staged.Position, sourceId, RowFindingSeverity.Rejected, refused.Code, WordsOf(refused.Rule, refused.Code)))
                    .ConfigureAwait(false);
            }
            else if (decided.Survivors.TryGetValue(row, out var survivor))
            {
                var standing = index.PositionOf(survivor.Row);
                await WarnAsync(survivor.Rule, StageCodes.DuplicateDropped,
                    $"Rule {survivor.Rule}: row {standing.RowNumber} of part {standing.Part} stands for this one.").ConfigureAwait(false);
            }
            else
            {
                if (decided.Records.TryGetValue(row, out var record) && section.Take(table, staged.Position, record) is { } code)
                {
                    await WarnAsync(record.Rule ?? LandingColumns.SourceId, code, WordsOf(record.Rule, code)).ConfigureAwait(false);
                }

                foreach (var parent in decided.Gone[row] ? [] : keys.Of(table, staged.Values).Where(parent => guarded.Contains(parent.Lookup.Column)))
                {
                    if (section.TakeUnconfirmed(table, staged.Position, parent.Lookup.Column, records.RowOf(index, decided, parent)))
                    {
                        await WarnAsync(parent.Lookup.Column, StageCodes.MatchUnconfirmed,
                            $"{parent.Lookup.Column}: only a dedupe key ties the record it names to its row.").ConfigureAwait(false);
                    }
                }
            }

            row++;

            ValueTask WarnAsync(string field, string code, string reason)
            {
                counts.Warn(field, code);
                return report(new RowFinding(table, staged.Position, sourceId, RowFindingSeverity.Warned, code, reason));
            }
        }

        section.Tables[table] = counts.ToJson();
    }

    private static string WordsOf(string? rule, string code) => (rule is null ? $"{LandingColumns.SourceId}: " : $"Rule {rule}: ") + code switch
    {
        StageCodes.DuplicateRow => "other rows of the table have the same key.",
        StageCodes.DuplicateUndecided => "the dedupe rules do not lead to one answer.",
        StageCodes.RecordExists => "a record with the same key exists.",
        StageCodes.RecordNotUnique => "there is more than one record for the row, or more than one row for the record.",
        StageCodes.RecordSkipped => "the record exists, and the row is not loaded.",
        StageCodes.RecordMatched => "the record exists; the load cannot update a record that only a dedupe key finds.",
        _ => "another load wrote the record with this source id, and the load refuses the row.",
    };

    /// <summary>The content of the section while it is made.</summary>
    private sealed class Section(KeyIndex index, DedupeResult decided)
    {
        private readonly ReportList _matched = new();
        private readonly ReportList _anotherBatch = new();
        private readonly ReportList _unconfirmed = new();
        private readonly ReportList _toConfirm = new();
        private readonly HashSet<int> _named = [];

        public KeyIndex Index => index;

        public DedupeResult Decided => decided;

        public JsonObject Tables { get; } = [];

        /// <summary>The codes that hold the batch back.</summary>
        public SortedSet<string> Codes { get; } =
            new(decided.Unsupported.Select(_ => StageCodes.DedupeColumnUnsupported), StringComparer.Ordinal);

        /// <summary>Lists a row with a record.</summary>
        /// <returns>The code of the row's finding, or null when it has none.</returns>
        public string? Take(string table, StagedRowPosition position, ExistingRecord record)
        {
            switch (record.Tie)
            {
                case RecordTie.AnotherBatch:
                    _anotherBatch.Add(PairOf(table, position, record));
                    Codes.Add(BulkWriteCodes.RowOwnedByOtherBatch);
                    return BulkWriteCodes.RowOwnedByOtherBatch;
                case RecordTie.Update:
                    _matched.Add(PairOf(table, position, record));
                    Codes.Add(StageCodes.RecordMatched);
                    return StageCodes.RecordMatched;
                case RecordTie.Skip:
                    _matched.Add(PairOf(table, position, record));
                    return StageCodes.RecordSkipped;
                default:
                    return null;
            }
        }

        /// <summary>Lists a lookup when the parent is a row that only a dedupe key ties to its record.</summary>
        /// <returns>Whether it is.</returns>
        public bool TakeUnconfirmed(string table, StagedRowPosition position, string column, int parent)
        {
            if (parent < 0 || !decided.Records.TryGetValue(parent, out var record) || !record.IsByKey)
            {
                return false;
            }

            Codes.Add(StageCodes.MatchUnconfirmed);
            _unconfirmed.Add(new JsonObject { ["table"] = table, ["part"] = position.Part, ["row"] = position.RowNumber, ["column"] = column });
            if (_named.Add(parent))
            {
                _toConfirm.Add(PairOf(index.TableOf(parent), index.PositionOf(parent), record));
            }

            return true;
        }

        public JsonObject ToJson() => new()
        {
            ["codes"] = new JsonArray([.. Codes.Select(code => (JsonNode)code)]),
            ["tables"] = Tables,
            ["matched"] = _matched.ToJson(),
            ["anotherBatch"] = _anotherBatch.ToJson(),
            ["unconfirmed"] = _unconfirmed.ToJson(),
            ["toConfirm"] = _toConfirm.ToJson(),
            ["unsupported"] = new JsonArray([.. decided.Unsupported.Select(rule =>
                (JsonNode)new JsonObject { ["table"] = rule.Table, ["rule"] = rule.Rule, ["column"] = rule.Column })]),
            ["notes"] = new JsonObject
            {
                ["skipped"] = "A row that names a skipped row belongs to the record on that row's line of the decision list.",
                ["undo"] = "A record that was there before the batch is not deleted when the batch is undone, and its values are not put back.",
            },
        };

        private static JsonObject PairOf(string table, StagedRowPosition position, ExistingRecord record)
        {
            var pair = new JsonObject
            {
                ["table"] = table,
                ["part"] = position.Part,
                ["row"] = position.RowNumber,
                ["recordId"] = record.Id.ToString("D"),
            };
            if (record.IsByKey)
            {
                pair["rule"] = record.Rule;
                pair["action"] = record.Tie is RecordTie.Skip ? "skip" : "update";
            }

            return pair;
        }
    }
}
