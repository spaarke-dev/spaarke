using System.Collections;
using System.Text.Json.Nodes;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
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
/// to update a record tied by a dedupe key, because the load can write neither; a dropped row that has a record by its source id; and a pair
/// that a person has to confirm.</para>
/// <para><b>A dedupe key alone never decides access.</b> A person confirms the pair when a key ties the parent of a guarded lookup
/// (<see cref="GuardedLookups"/>) to a record, or moves the lookup to another row, when a dropped row has the value by which a guarded lookup
/// names its parent in another column than the source id, whatever else has it, and when a dropped row and the one that stands for it differ in
/// a column of <see cref="DedupeDecisions.AccessColumns"/> or in a guarded lookup. <see cref="ReasonsToConfirm"/> holds the rule for the
/// lookup of a loaded row, <see cref="IsSame"/> the one for the two rows of a pair.</para>
/// <para><b>A confirmed pair</b> (<see cref="MatchConfirmations"/>) is no longer to be confirmed. Only then is it left out of what holds the
/// batch back, for that reason and no other; it is listed as confirmed.</para>
/// <para>Two passes over a table with something to say, the first to find the pairs, and one before them over a table with a dropped row and a guarded lookup: what the dropped
/// rows and those that stand for them state in the guarded lookups is held until the pairs are compared. The reasons and lists hold rules,
/// columns, positions and record ids, never a value.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="DedupeDecisions"/>. Extension: it is asked before any check
/// reports and by classes that report nothing of it. Cost of doing nothing: nobody sees which rows are left out or take a record.</para>
/// </remarks>
internal sealed class DedupeCheck(
    KeyIndexes indexes, DedupeDecisions decisions, ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors,
    MatchConfirmations confirmations) : IValidationCheck
{
    /// <summary>The member with the number of confirmed pairs per table.</summary>
    internal const string ConfirmedByTable = "confirmedByTable";

    public string SectionName => RequiredChecks.Dedupe;

    /// <exception cref="StageRefusedException">Dataverse gave no whole answer, or the mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
        var decided = await decisions.OfAsync(context, ct).ConfigureAwait(false);
        var keys = new ParentKeys(context, descriptors);
        var differs = await DiffersAsync(context, index, decided, keys, ct).ConfigureAwait(false);
        HashSet<string> naming = decided.RowsByKey.Count + decided.Survivors.Count > 0 ? [.. keys.TablesOf(context.Tables)] : [];
        var told = new BitArray(index.Rows);
        foreach (var row in decided.Refused.Keys.Concat(decided.Survivors.Keys)
            .Concat(decided.Records.Where(record => record.Value.Tie is not RecordTie.SourceKey).Select(record => record.Key)))
        {
            told[row] = true;
        }

        // The pairs come from the same pass as the report; what a person confirmed is known only after it.
        var found = new Section(index, decided, differs, judged: null);
        if (decided.RowsByKey.Count + decided.Survivors.Count > 0)
        {
            await ReportAllAsync(found, _ => ValueTask.CompletedTask).ConfigureAwait(false);
        }

        var judged = await confirmations.JudgeAsync(context, index, decided, keys, found.Pairs, ct).ConfigureAwait(false);
        var section = new Section(index, decided, differs, judged);
        await ReportAllAsync(section, report).ConfigureAwait(false);
        return new ValidationCheckResult(section.ToJson(), section.Codes.Count > 0) { PairsFile = judged.File };

        async Task ReportAllAsync(Section into, Func<RowFinding, ValueTask> give)
        {
            foreach (var table in context.Tables)
            {
                if (naming.Contains(table) || Enumerable.Range(index.FirstOf(table), index.RowsOf(table)).Any(row => told[row]))
                {
                    await ReportAsync(context, table, into, keys, GuardedLookups(context, table), give, ct).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>The lookups of the table that give somebody access, say what the row is filed under, or name a record its owner or its being
    /// Secure is taken from; in any case.</summary>
    internal static HashSet<string> GuardedLookups(ValidationContext context, string table) => new(
        (context.ConferringColumns.GetValueOrDefault(table) ?? [])
            .Concat((RecordFilingLookups.ByTable.GetValueOrDefault(table) ?? []).Select(filing => filing.Column))
            .Concat((OwnershipLookups.ByTable.GetValueOrDefault(table) ?? []).Select(parent => parent.Column)),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Why a person has to confirm the parent that a guarded lookup gets; empty when nobody has to.</summary>
    /// <param name="isMoved">Whether a dropped row has the key that the lookup names.</param>
    /// <param name="record">The record that the row it then names has, or null.</param>
    private static IEnumerable<(string Kind, string Reason)> ReasonsToConfirm(bool isMoved, ExistingRecord? record)
    {
        if (isMoved)
        {
            yield return (Section.Moved, "only a dedupe key moves it to the row that stands for its parent.");
        }

        if (record is { IsByKey: true })
        {
            yield return (Section.Record, "only a dedupe key ties the record it names to its row.");
        }
    }

    /// <summary>What a row states in a guarded lookup: the parent it names, or else the value itself. Blank is neither.</summary>
    private readonly record struct Stated(NamedParent? Parent, string? Value);

    /// <summary>For each dropped row the columns in which it and the row that stands for it differ: those of
    /// <see cref="Survivor.DiffersIn"/>, then the guarded lookups. A row of a table without a guarded lookup has no entry.</summary>
    private async Task<Dictionary<int, IReadOnlyList<string>>> DiffersAsync(
        ValidationContext context, KeyIndex index, DedupeResult decided, ParentKeys keys, CancellationToken ct)
    {
        var differs = new Dictionary<int, IReadOnlyList<string>>();
        HashSet<int> compared = [.. decided.Survivors.Keys, .. decided.Survivors.Values.Select(survivor => survivor.Row)];
        foreach (var table in context.Tables)
        {
            var (first, end) = (index.FirstOf(table), index.FirstOf(table) + index.RowsOf(table));
            var guarded = GuardedLookups(context, table);
            if (guarded.Count == 0 || !compared.Any(row => row >= first && row < end))
            {
                continue;
            }

            var held = new Dictionary<int, Dictionary<string, Stated>>();
            var row = first;
            await foreach (var staged in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
            {
                if (compared.Contains(row))
                {
                    var named = keys.Of(table, staged.Values).ToDictionary(parent => parent.Lookup.Column, StringComparer.Ordinal);
                    held[row] = staged.Values.Keys.Where(guarded.Contains).ToDictionary(
                        column => column,
                        column => named.TryGetValue(column, out var parent)
                            ? new Stated(parent, null)
                            : new Stated(null, TransformValues.Trimmed(staged.Values[column])),
                        StringComparer.Ordinal);
                }

                row++;
            }

            foreach (var (dropped, survivor) in decided.Survivors.Where(drop => held.ContainsKey(drop.Key)))
            {
                var (one, other) = (held[dropped], held[survivor.Row]);
                var lookups = one.Keys.Union(other.Keys)
                    .Where(column => !IsSame(index, decided, one.GetValueOrDefault(column), other.GetValueOrDefault(column)))
                    .Order(StringComparer.Ordinal);
                differs[dropped] = [.. survivor.DiffersIn.Union(lookups, StringComparer.OrdinalIgnoreCase)];
            }
        }

        return differs;
    }

    /// <summary>Whether two rows state the same in a guarded lookup. The same column and key do, and so does the same value or blank on both
    /// sides. Otherwise both have to end on one row of the batch or one record, and not only because a dedupe key moves or ties one of them.</summary>
    private bool IsSame(KeyIndex index, DedupeResult decided, Stated one, Stated other)
    {
        if (one.Parent is { } a && other.Parent is { } b && a.Column == b.Column && a.Column.Comparer.Equals(a.Key, b.Key))
        {
            return true;
        }

        if (one.Parent is null && other.Parent is null)
        {
            return one.Value == other.Value;
        }

        if (EndOf(index, decided, one) is not { } left || EndOf(index, decided, other) is not { } right)
        {
            return false;
        }

        var row = Math.Max(left.Row, right.Row);
        var isOneParent = left.Row >= 0 && right.Row >= 0 ? left.Row == right.Row : left.Record != Guid.Empty && left.Record == right.Record;
        return isOneParent && !NeedsKey(index, decided, one, row) && !NeedsKey(index, decided, other, row);
    }

    /// <summary>The row of the batch (or -1) and the record (or the empty id) that the lookup ends on; null when it is not exactly one.</summary>
    private (int Row, Guid Record)? EndOf(KeyIndex index, DedupeResult decided, Stated stated)
    {
        if (stated.Parent is not { } parent)
        {
            return Guid.TryParse(stated.Value, out var id) ? (-1, id) : null; // a person who is a contact's id
        }

        var (row, count) = parent.Column.IsSourceId ? index.Find(parent.Column, parent.Key) : (-1, 0);
        var record = Guid.Empty;
        if (count > 1)
        {
            return null;
        }

        if (count == 1)
        {
            row = decided.StandingFor(row);
        }
        else if (records.Find(parent.Column, parent.Key) is { Count: 1 } found)
        {
            (row, record) = (found.Row, found.Record);
        }
        else
        {
            return null;
        }

        return (row, decided.Records.TryGetValue(row, out var held) ? held.Id : record);
    }

    /// <summary>Whether a dropped row has the named key, or the lookup reaches <paramref name="row"/> only through a record that a dedupe key
    /// ties to it.</summary>
    private static bool NeedsKey(KeyIndex index, DedupeResult decided, Stated stated, int row)
    {
        var isTied = decided.Records.TryGetValue(row, out var record) && record.IsByKey;
        if (stated.Parent is not { } parent)
        {
            return isTied;
        }

        return ParentRecords.DroppedWith(index, decided, parent).Any()
            || (isTied && (decided.Gone[row] || !index.RowsWith(parent.Column, parent.Key).Contains(row)));
    }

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
                section.TakeRefused(table, staged.Position, refused);
                counts.Reject(refused.Rule ?? LandingColumns.SourceId, refused.Code);
                await report(new RowFinding(
                    table, staged.Position, sourceId, RowFindingSeverity.Rejected, refused.Code, WordsOf(refused.Rule, refused.Code, refused.Record?.IsInactive)))
                    .ConfigureAwait(false);
            }
            else if (decided.Survivors.TryGetValue(row, out var survivor))
            {
                var standing = index.PositionOf(survivor.Row);
                await WarnAsync(survivor.Rule, StageCodes.DuplicateDropped,
                    $"Rule {survivor.Rule}: row {standing.RowNumber} of part {standing.Part} stands for this one.").ConfigureAwait(false);
                if (survivor.Record is { } left)
                {
                    section.TakeDropped(table, staged.Position, left);
                    await WarnAsync(LandingColumns.SourceId, StageCodes.DroppedRowHasRecord, WordsOf(null, StageCodes.DroppedRowHasRecord)).ConfigureAwait(false);
                    if (section.Take(table, staged.Position, left) is { } owned)
                    {
                        await WarnAsync(LandingColumns.SourceId, owned, WordsOf(null, owned)).ConfigureAwait(false);
                    }
                }

                foreach (var column in decided.Refused.ContainsKey(survivor.Row) ? [] : section.DiffersIn(row))
                {
                    if (section.TakePairs([row], Section.Differs))
                    {
                        continue;
                    }

                    section.TakeUnconfirmed(table, staged.Position, column, Section.Differs);
                    await WarnAsync(column, StageCodes.MatchUnconfirmed, $"{column}: this row and the one that stands for it differ.").ConfigureAwait(false);
                }
            }
            else
            {
                if (decided.Records.TryGetValue(row, out var record) && section.Take(table, staged.Position, record) is { } code)
                {
                    await WarnAsync(record.Rule ?? LandingColumns.SourceId, code, WordsOf(record.Rule, code)).ConfigureAwait(false);
                }

                foreach (var parent in decided.Gone[row] ? [] : keys.Of(table, staged.Values))
                {
                    var named = records.RowOf(index, decided, parent);
                    var dropped = ParentRecords.DroppedWith(index, decided, parent);
                    var isMoved = dropped.Any();
                    if (isMoved && ((named >= 0 && decided.Refused.ContainsKey(named))
                        || (named == row && dropped.Any(one => decided.StandingFor(one) == row))))
                    {
                        continue; // a parent whose child is rejected
                    }

                    var column = parent.Lookup.Column;
                    if (!guarded.Contains(column))
                    {
                        // counted when the lookup has one parent; it may be a record, which is no row of the batch
                        section.MovedOther += isMoved && (parent.Column.IsSourceId || records.Find(parent.Column, parent.Key)?.Count == 1) ? 1 : 0;
                        continue;
                    }

                    ExistingRecord? tied = decided.Records.TryGetValue(named, out var known) ? known : null;
                    foreach (var (kind, reason) in ReasonsToConfirm(isMoved, tied))
                    {
                        if (section.TakePairs(kind == Section.Moved ? dropped : [named], kind))
                        {
                            continue;
                        }

                        section.TakeUnconfirmed(table, staged.Position, column, kind);
                        await WarnAsync(column, StageCodes.MatchUnconfirmed, $"{column}: {reason}").ConfigureAwait(false);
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

    private static string WordsOf(string? rule, string code, bool? isInactive = null) => (rule is null ? $"{LandingColumns.SourceId}: " : $"Rule {rule}: ") + code switch
    {
        StageCodes.DuplicateRow => "other rows of the table have the same key.",
        StageCodes.DuplicateUndecided => "the dedupe rules do not lead to one answer.",
        StageCodes.RecordExists => $"a record with the same key exists; it is {StateOf(isInactive == true)}.",
        StageCodes.RecordInactive => "the record with the same key is inactive, and a person decides about the row.",
        StageCodes.DroppedRowHasRecord => "the row is dropped, and the record with its source id stays.",
        StageCodes.RecordNotUnique => "there is more than one record for the row, or more than one row for the record.",
        StageCodes.RecordSkipped => "the record exists, and the row is not loaded.",
        StageCodes.RecordMatched => "the record exists; the load cannot update a record that only a dedupe key finds.",
        _ => "another load wrote the record with this source id, and the load refuses the row.",
    };

    private static string StateOf(bool isInactive) => isInactive ? "inactive" : "active";

    /// <summary>The content of the section while it is made.</summary>
    /// <param name="judged">What is known about the pairs; null in the pass that finds them.</param>
    private sealed class Section(KeyIndex index, DedupeResult decided, Dictionary<int, IReadOnlyList<string>> differs, JudgedPairs? judged)
    {
        /// <summary>A key ties the row that a lookup names to a record.</summary>
        public const string Record = MatchPairs.KindRecord;

        /// <summary>A drop moves a lookup to another row.</summary>
        public const string Moved = MatchPairs.KindMoved;

        /// <summary>A dropped row and the one that stands for it differ in a column about access or a guarded lookup.</summary>
        public const string Differs = MatchPairs.KindDiffers;

        private readonly ReportList _matched = new();
        private readonly ReportList _anotherBatch = new();
        private readonly ReportList _droppedWithRecord = new();
        private readonly ReportList _unconfirmed = new();
        private readonly SortedDictionary<string, long> _kinds = new(StringComparer.Ordinal) { [Record] = 0, [Moved] = 0, [Differs] = 0 };
        private readonly ReportList _toConfirm = new();
        private readonly ReportList _confirmed = new();
        private readonly SortedDictionary<string, long> _confirmedByTable = new(StringComparer.Ordinal);
        private readonly Dictionary<int, HashSet<string>> _pairs = [];

        /// <summary>The pairs that were taken, each once.</summary>
        public IReadOnlyCollection<PairToConfirm> Pairs => [.. _pairs.Select(pair => new PairToConfirm(
            pair.Key, [.. MatchPairs.Kinds.Where(pair.Value.Contains)], decided.Survivors.ContainsKey(pair.Key) ? DiffersIn(pair.Key) : []))];

        public KeyIndex Index => index;

        public DedupeResult Decided => decided;

        /// <summary>The columns in which a dropped row and the one that stands for it differ.</summary>
        public IReadOnlyList<string> DiffersIn(int row) => differs.GetValueOrDefault(row) ?? decided.Survivors[row].DiffersIn;

        public JsonObject Tables { get; } = [];

        /// <summary>How many lookups that are not guarded a drop moves.</summary>
        public long MovedOther { get; set; }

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

        /// <summary>Lists the match of a refused row with an inactive record.</summary>
        public void TakeRefused(string table, StagedRowPosition position, Refusal refusal)
        {
            if (refusal.Record is { IsInactive: true } record)
            {
                _matched.Add(PairOf(table, position, record, "refused"));
            }
        }

        /// <summary>Lists a dropped row with the record that has its source id.</summary>
        public void TakeDropped(string table, StagedRowPosition position, ExistingRecord record)
        {
            Codes.Add(StageCodes.DroppedRowHasRecord);
            var entry = PairOf(table, position, record);
            entry["kind"] = RowDecision.NameOf(record.Tie);
            _droppedWithRecord.Add(entry);
        }

        /// <summary>Lists a column for which a person has to confirm a pair.</summary>
        public void TakeUnconfirmed(string table, StagedRowPosition position, string column, string kind)
        {
            Codes.Add(StageCodes.MatchUnconfirmed);
            _kinds[kind]++;
            _unconfirmed.Add(new JsonObject { ["table"] = table, ["part"] = position.Part, ["row"] = position.RowNumber, ["column"] = column, ["kind"] = kind });
        }

        /// <summary>Lists each pair once, as confirmed or to confirm: a dropped row with the one that stands for it, or a row with its
        /// record.</summary>
        /// <returns>Whether a person confirmed every one of them.</returns>
        public bool TakePairs(IEnumerable<int> rows, string kind)
        {
            var isConfirmed = true;
            foreach (var row in rows)
            {
                var isThis = judged?.Confirmed.Contains(row) == true;
                isConfirmed &= isThis;
                if (_pairs.TryGetValue(row, out var kinds))
                {
                    kinds.Add(kind);
                    continue;
                }

                _pairs[row] = [kind];
                var entry = EntryOf(row);
                if (!isThis && judged is not null && (judged.Bars.TryGetValue(row, out var held) ? NameOf(held) : "tooManyPairs") is { } bar)
                {
                    entry["cannotBeConfirmed"] = bar;
                }

                (isThis ? _confirmed : _toConfirm).Add(entry);
                if (isThis)
                {
                    _confirmedByTable[index.TableOf(row)] = _confirmedByTable.GetValueOrDefault(index.TableOf(row)) + 1;
                }
            }

            return isConfirmed;
        }

        private static string? NameOf(MatchPairBar bar) => bar switch
        {
            MatchPairBar.None => null,
            MatchPairBar.Secure => "secureOrNotDecided",
            MatchPairBar.MoreRestricted => "moreRestricted",
            MatchPairBar.AccessNotKnown => "accessNotKnown",
            _ => "valuesNotKnown",
        };

        private JsonObject EntryOf(int row)
        {
            var (table, position) = (index.TableOf(row), index.PositionOf(row));
            if (!decided.Survivors.TryGetValue(row, out var survivor))
            {
                return PairOf(table, position, decided.Records[row]);
            }

            var standing = index.PositionOf(survivor.Row);
            return new JsonObject
            {
                ["table"] = table,
                ["part"] = position.Part,
                ["row"] = position.RowNumber,
                ["standingPart"] = standing.Part,
                ["standingRow"] = standing.RowNumber,
                ["rule"] = survivor.Rule,
                ["action"] = "drop",
                ["differsIn"] = new JsonArray([.. DiffersIn(row).Select(column => (JsonNode)column)]),
            };
        }

        public JsonObject ToJson() => new()
        {
            ["codes"] = new JsonArray([.. Codes.Select(code => (JsonNode)code)]),
            ["tables"] = Tables,
            ["matched"] = _matched.ToJson(),
            ["anotherBatch"] = _anotherBatch.ToJson(),
            ["droppedWithRecord"] = _droppedWithRecord.ToJson(),
            ["unconfirmed"] = _unconfirmed.ToJson(),
            ["unconfirmedKinds"] = new JsonObject(_kinds.Select(kind => KeyValuePair.Create(kind.Key, (JsonNode?)kind.Value))),
            ["movedOther"] = MovedOther,
            ["toConfirm"] = _toConfirm.ToJson(),
            ["confirmed"] = _confirmed.ToJson(),
            [ConfirmedByTable] = new JsonObject(_confirmedByTable.Select(table => KeyValuePair.Create(table.Key, (JsonNode?)table.Value))),
            ["unsupported"] = new JsonArray([.. decided.Unsupported.Select(rule =>
                (JsonNode)new JsonObject { ["table"] = rule.Table, ["rule"] = rule.Rule, ["column"] = rule.Column })]),
            ["notes"] = new JsonObject
            {
                ["skipped"] = "A row that names a skipped row belongs to the record on that row's line of the decision list.",
                ["undo"] = "A record that was there before the batch is not deleted when the batch is undone, and its values are not put back.",
            },
        };

        private static JsonObject PairOf(string table, StagedRowPosition position, ExistingRecord record, string? action = null)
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
                pair["action"] = action ?? (record.Tie is RecordTie.Skip ? "skip" : "update");
                pair["state"] = StateOf(record.IsInactive);
            }

            return pair;
        }
    }
}
