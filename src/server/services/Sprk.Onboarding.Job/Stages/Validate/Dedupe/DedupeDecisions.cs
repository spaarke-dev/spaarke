using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Rows;

namespace Sprk.Onboarding.Job.Stages.Validate.Dedupe;

/// <summary>
/// Decides for every row of a map run whether it is a new record, takes one that exists, or gives way to another row. Decided once: the
/// parents, the check and the decision lists use the same <see cref="DedupeResult"/>.
/// </summary>
/// <remarks>
/// <para><b>Rows of the source.</b> Rows of one table whose mapping entities have a rule over the same columns are compared, in the order of
/// their positions. A row that rules lead to more than one survivor, or round in a circle, is refused, and so are rows whose rules say
/// different things. Whether another check rejects a row does not change who survives.</para>
/// <para><b>Records.</b> Every row is looked for by its source key, in chunks and in any state, as the writer does. A row without such a
/// record is then looked for by its dedupe keys. A dedupe key is folded further than Dataverse compares text, so the records that have a value
/// in the key's columns are read page by page and folded here; only those whose key a row has are held. One active record for one row follows
/// the rule; anything else is refused.</para>
/// <para><b>Records of dropped rows.</b> What a dedupe key finds for a dropped row counts for the row that stands for it: that row is refused
/// unless all of them have one record or none, and when it does not have that record itself. A record with the source id of a dropped row stays
/// with <see cref="Survivor.Record"/>, and no other row outside the group can take it.</para>
/// <para><b>Passes and memory.</b> One pass over every table, and one more over a table with a repeated or a stored key. Held are 16 bytes per
/// row and rule, one entry per row that has a record, and the rows of a repeated key. A row without a source id of its own takes no part:
/// another check rejects it.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="KeyIndex"/>. Extension: it is built before anything is asked of
/// Dataverse and knows no rule. Cost of doing nothing: duplicates are loaded, and rows are approved that the writer refuses.</para>
/// </remarks>
public sealed class DedupeDecisions(
    IGenericEntityService dataverse, KeyIndexes indexes, MappedRowReader rows, IOptions<ValidationOptions> options, ILogger<DedupeDecisions> logger)
{
    /// <summary>The column types whose values compare alike in a staged row and in a record.</summary>
    private static readonly HashSet<string> ComparedTypes =
        ["String", "Memo", "Integer", "BigInt", "Decimal", "Double", "Money", "Picklist", "State", "Status", "Boolean"];

    /// <summary>The columns whose values two rows of one key must share, or a person confirms the pair.</summary>
    internal static readonly IReadOnlyList<string> AccessColumns = [RecordColumnSets.AccessPermissionColumn, RecordColumnSets.SecureFlagColumn];

    private (Guid MapRunId, DedupeResult Result)? _last;

    /// <exception cref="StageRefusedException">Dataverse gave no whole answer, or the mapped rows are not those of the summary.</exception>
    internal async Task<DedupeResult> OfAsync(ValidationContext context, CancellationToken ct)
    {
        if (_last?.MapRunId != context.MapRunId)
        {
            var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
            var result = new DedupeResult(index.Rows);
            foreach (var table in context.Tables)
            {
                await DecideAsync(context, index, table, result, ct).ConfigureAwait(false);
            }

            _last = (context.MapRunId, result);
        }

        return _last.Value.Result;
    }

    private async Task DecideAsync(ValidationContext context, KeyIndex index, string table, DedupeResult result, CancellationToken ct)
    {
        var sets = await RulesOfAsync(context, table, result, ct).ConfigureAwait(false);
        await FindBySourceKeyAsync(context, index, table, sets, result, ct).ConfigureAwait(false);
        foreach (var set in sets.Where(set => set.Seen.Count > 0))
        {
            await FindByKeyAsync(context, table, set, ct).ConfigureAwait(false);
        }

        var grouped = await GroupAsync(context, index, table, sets, ct).ConfigureAwait(false);
        HashSet<int> several = [.. grouped.Keys.Where(result.Refused.ContainsKey)]; // so far only two records with one source id refuse a row
        TieRecords(sets, DropDuplicates(sets, grouped, result), several, result);
    }

    /// <summary>The rules of the table, those over the same columns together.</summary>
    private async Task<List<RuleSet>> RulesOfAsync(ValidationContext context, string table, DedupeResult result, CancellationToken ct)
    {
        List<(string Entity, DedupeKey Rule)> rules = [.. context.Definition.Entities.Where(entity => entity.Table == table)
            .SelectMany(entity => (context.Definition.QualityRules.GetValueOrDefault(entity.Name)?.Dedupe ?? []).Select(rule => (entity.Name, rule)))];
        if (rules.Count == 0)
        {
            return [];
        }

        var columns = await dataverse.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
        var sets = new SortedDictionary<string, RuleSet>(StringComparer.Ordinal);
        foreach (var (entity, rule) in rules)
        {
            // A secured column reads as empty for an identity that may not see it, so no record could be ruled out by it.
            List<string> unsupported = [.. rule.Columns.Where(column =>
                columns.GetValueOrDefault(column) is not { IsSecured: false, AttributeType: { } type } known
                || !(ComparedTypes.Contains(type) || (type == "DateTime" && RowBinder.TakesDates(known.DateTimeBehavior))))];
            result.Unsupported.AddRange(unsupported.Select(column => (table, rule.Name, column)));
            if (unsupported.Count > 0)
            {
                continue;
            }

            string[] compared = [.. rule.Columns.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            var name = string.Join('+', compared);
            if (!sets.TryGetValue(name, out var set))
            {
                sets[name] = set = new RuleSet(
                    new KeyColumn(table, name), [.. compared.Select(column => new DedupeKeyPart(column, columns[column].DateTimeBehavior))]);
            }

            if (!set.Rules.TryGetValue(entity, out var ofEntity))
            {
                set.Rules[entity] = ofEntity = [];
            }

            ofEntity.Add(rule);
        }

        return [.. sets.Values];
    }

    /// <summary>Reads the table's rows once: notes the hash of each dedupe key, and asks for the records with the rows' source keys.</summary>
    private async Task FindBySourceKeyAsync(
        ValidationContext context, KeyIndex index, string table, List<RuleSet> sets, DedupeResult result, CancellationToken ct)
    {
        var chunks = 0;
        await Parallel.ForEachAsync(
            KeyedRowsAsync(context, index, table, ct).Select(NoteKeys).Chunk(options.Value.DataverseChunkSize),
            new ParallelOptions { MaxDegreeOfParallelism = options.Value.DataverseParallelism, CancellationToken = ct },
            async (chunk, token) =>
            {
                var asked = chunk.ToDictionary(row => row.SourceId, row => (row.Row, Found: new List<ExistingRecord>()), SourceKey.Comparer);
                var query = new QueryExpression(table)
                {
                    ColumnSet = new ColumnSet(LandingColumns.SourceId, LandingColumns.SourceSystem, LandingColumns.ImportBatch, "versionnumber"),
                };
                query.Criteria.AddCondition(LandingColumns.SourceSystem, ConditionOperator.Equal, context.Definition.Source.System);
                query.Criteria.AddCondition(LandingColumns.SourceId, ConditionOperator.In, [.. asked.Keys]);
                await ReadAsync(context, query, record =>
                {
                    if (record.GetAttributeValue<string>(LandingColumns.SourceId) is { } id && asked.TryGetValue(id, out var row))
                    {
                        row.Found.Add(RecordOf(
                            record, LandedRecord.IsOfBatch(record, context.BatchId, context.Definition.Source.System, id) ? RecordTie.SourceKey : RecordTie.AnotherBatch));
                    }
                }, token).ConfigureAwait(false);

                lock (result)
                {
                    chunks++;
                    foreach (var (row, found) in asked.Values.Where(row => row.Found.Count > 0))
                    {
                        if (found.Count == 1)
                        {
                            result.Records[row] = found[0];
                        }
                        else
                        {
                            result.Refused[row] = new Refusal(StageCodes.RecordNotUnique, null);
                        }
                    }
                }
            }).ConfigureAwait(false);
        logger.LogInformation("Records looked for. BatchId={BatchId} MapRunId={MapRunId} Table={Table} Chunks={Chunks}",
            context.BatchId, context.MapRunId, table, chunks);

        (int Row, string SourceId) NoteKeys((int Row, string SourceId, MappedRow Staged) row)
        {
            foreach (var set in sets)
            {
                if (set.KeyOf(row.Staged) is { } key && indexes.HashOf(set.Column, key) is var hash && !set.Seen.Add(hash))
                {
                    set.Repeated.Add(hash);
                }
            }

            return (row.Row, row.SourceId);
        }
    }

    /// <summary>Holds the records whose key a row of the table may have.</summary>
    private async Task FindByKeyAsync(ValidationContext context, string table, RuleSet set, CancellationToken ct)
    {
        var query = new QueryExpression(table)
        {
            ColumnSet = new ColumnSet([.. set.Columns.Select(part => part.Column).Append(EventStateColumns.StateCode).Append("versionnumber").Distinct(StringComparer.Ordinal)]),
        };
        foreach (var column in set.Columns)
        {
            query.Criteria.AddCondition(column.Column, ConditionOperator.NotNull);
        }

        var read = 0;
        await ReadAsync(context, query, record =>
        {
            read++;
            if (DedupeKeyBuilder.KeyOf(set.Columns, record.GetAttributeValue<object>) is { } key
                && indexes.HashOf(set.Column, key) is var hash && set.Seen.Contains(hash))
            {
                set.Repeated.Add(hash);
                set.GroupOf(key).Records.Add(RecordOf(record, RecordTie.Skip) with { IsInactive = IsInactive(record) });
            }
        }, ct).ConfigureAwait(false);
        logger.LogInformation("Records compared. BatchId={BatchId} MapRunId={MapRunId} Table={Table} Records={Records}",
            context.BatchId, context.MapRunId, table, read);
    }

    /// <summary>Puts the rows with a repeated or stored key together, by the key itself.</summary>
    /// <returns>These rows, each with its source id and its values of <see cref="AccessColumns"/>, or null when it has none of them.</returns>
    private async Task<Dictionary<int, (string SourceId, string?[]? Access)>> GroupAsync(
        ValidationContext context, KeyIndex index, string table, List<RuleSet> sets, CancellationToken ct)
    {
        var grouped = new Dictionary<int, (string, string?[]?)>();
        if (sets.TrueForAll(set => set.Repeated.Count == 0))
        {
            return grouped;
        }

        await foreach (var (row, sourceId, staged) in KeyedRowsAsync(context, index, table, ct).ConfigureAwait(false))
        {
            foreach (var set in sets)
            {
                if (set.KeyOf(staged) is { } key && set.Repeated.Contains(indexes.HashOf(set.Column, key)))
                {
                    set.GroupOf(key).Rows.Add((row, set.RulesOf(staged)!));
                    grouped[row] = (sourceId, AccessOf(staged));
                }
            }
        }

        return grouped;
    }

    private static string?[]? AccessOf(MappedRow row)
    {
        string?[] values = [.. AccessColumns.Select(column => TransformValues.Trimmed(row.Values.GetValueOrDefault(column)))];
        return Array.TrueForAll(values, value => value is null) ? null : values;
    }

    /// <summary>The rows of the table that have a source id of their own, each with its number.</summary>
    private async IAsyncEnumerable<(int Row, string SourceId, MappedRow Staged)> KeyedRowsAsync(
        ValidationContext context, KeyIndex index, string table, [EnumeratorCancellation] CancellationToken ct)
    {
        var column = KeyColumn.SourceIdOf(table);
        var row = index.FirstOf(table);
        await foreach (var staged in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
        {
            if (column.KeyOf(staged.Values.GetValueOrDefault(column.Column)) is { } id
                && (!index.TablesWithDefects.Contains(table) || index.Find(column, id).Count == 1))
            {
                yield return (row, id, staged);
            }

            row++;
        }
    }

    /// <returns>Every row that gives way to one other, also when it is refused itself: the row that stands for it, and the rule.</returns>
    private static Dictionary<int, (int Standing, string Rule)> DropDuplicates(
        List<RuleSet> sets, Dictionary<int, (string SourceId, string?[]? Access)> grouped, DedupeResult result)
    {
        var drops = new List<(int Dropped, int Survivor)>();
        var ruleOf = new Dictionary<int, string>();
        foreach (var group in sets.SelectMany(set => set.Groups.Values).Where(group => group.Rows.Count > 1))
        {
            var actions = group.Rows.SelectMany(row => row.Rules).Select(rule => rule.WithinSource).ToHashSet();
            if (actions.Count > 1 || actions.Contains(SourceDuplicate.Flag))
            {
                foreach (var (row, rules) in group.Rows)
                {
                    result.Refused.TryAdd(row, new Refusal(actions.Count > 1 ? StageCodes.DuplicateUndecided : StageCodes.DuplicateRow, rules[0].Name));
                }

                continue;
            }

            var survivor = group.Rows[actions.Contains(SourceDuplicate.KeepFirst) ? 0 : ^1].Row; // the rows stand in the order of their positions
            foreach (var (row, rules) in group.Rows.Where(row => row.Row != survivor))
            {
                drops.Add((row, survivor));
                ruleOf.TryAdd(row, rules[0].Name);
            }
        }

        var dropped = new Dictionary<int, (int, string)>();
        foreach (var (row, survivor) in SurvivorsOf(drops))
        {
            if (survivor is not { } standing)
            {
                result.Refused.TryAdd(row, new Refusal(StageCodes.DuplicateUndecided, ruleOf[row]));
                continue;
            }

            dropped[row] = (standing, ruleOf[row]);
            if (!result.Refused.ContainsKey(row))
            {
                var (one, other) = (grouped[row], grouped[standing]);
                result.Survivors[row] = new Survivor(
                    standing, other.SourceId, one.SourceId, ruleOf[row], result.Records.Remove(row, out var record) ? record : null,
                    [.. AccessColumns.Where((_, at) => one.Access?[at] != other.Access?[at])]);
                result.Gone[row] = true;
            }
        }

        return dropped;
    }

    /// <summary>For every dropped row the one row that is left of all it gives way to, or null when there is not exactly one.</summary>
    internal static Dictionary<int, int?> SurvivorsOf(List<(int Dropped, int Survivor)> drops)
    {
        var givingWay = drops.ToLookup(drop => drop.Survivor, drop => drop.Dropped);
        HashSet<int> dropped = [.. drops.Select(drop => drop.Dropped)];
        var survivors = new Dictionary<int, int?>();
        foreach (var standing in drops.Select(drop => drop.Survivor).Where(row => !dropped.Contains(row)).Distinct().Order())
        {
            Spread(standing, standing);
        }

        foreach (var circling in dropped.Where(row => !survivors.ContainsKey(row)).ToList())
        {
            survivors[circling] = null;
            Spread(circling, null);
        }

        return survivors;

        void Spread(int from, int? survivor)
        {
            var open = new Stack<int>([from]);
            while (open.TryPop(out var row))
            {
                foreach (var next in givingWay[row])
                {
                    var isKnown = survivors.TryGetValue(next, out var known);
                    if (!isKnown || (known is not null && known != survivor))
                    {
                        survivors[next] = isKnown ? null : survivor; // a second survivor leaves none, for the rows behind it too
                        open.Push(next);
                    }
                }
            }
        }
    }

    /// <summary>Ties a row to the record with its dedupe key, unless it has one by its source key. What the keys of a dropped row find counts for
    /// the row that stands for it.</summary>
    /// <param name="sets">The rules with their rows and records.</param>
    /// <param name="dropped">What <see cref="DropDuplicates"/> gave.</param>
    /// <param name="several">The rows with more than one record by their source key.</param>
    /// <param name="result">Takes the decisions.</param>
    private static void TieRecords(
        List<RuleSet> sets, Dictionary<int, (int Standing, string Rule)> dropped, HashSet<int> several, DedupeResult result)
    {
        var ties = new SortedDictionary<int, Ties>();
        foreach (var group in sets.SelectMany(set => set.Groups.Values).Where(group => group.Records.Count > 0))
        {
            foreach (var (row, rules) in group.Rows)
            {
                if (dropped.TryGetValue(row, out var drop))
                {
                    TiesOf(drop.Standing).Add(group.Records, rules, isItself: false);
                }
                else if (!result.Records.ContainsKey(row))
                {
                    TiesOf(row).Add(group.Records, rules, isItself: true);
                }
            }
        }

        foreach (var (_, drop) in dropped.Where(drop => several.Contains(drop.Key)))
        {
            var found = TiesOf(drop.Standing);
            (found.HasSeveral, found.Rule) = (true, found.Rule ?? drop.Rule);
        }

        if (ties.Count == 0)
        {
            return;
        }

        foreach (var (row, found) in ties)
        {
            if (result.Records.TryGetValue(row, out var own))
            {
                found.Records.TryAdd(own.Id, own);
                found.HasOwn = true;
            }
        }

        // A record that is another row's by its source key is not free, whether or not that row has the dedupe key too.
        var rowsOf = ties.SelectMany(tie => tie.Value.Records.Keys.Select(record => (Record: record, Row: tie.Key))).ToLookup(tie => tie.Record, tie => tie.Row);
        var holders = new Dictionary<Guid, int>();
        foreach (var (row, record) in result.Records.Select(held => (held.Key, held.Value.Id))
            .Concat(result.Survivors.Where(drop => drop.Value.Record is not null).Select(drop => (drop.Key, drop.Value.Record!.Value.Id)))
            .Where(held => rowsOf.Contains(held.Item2)))
        {
            holders[record] = dropped.TryGetValue(row, out var drop) ? drop.Standing : row;
        }

        foreach (var (row, found) in ties)
        {
            if (found is { HasOwn: true, HasSeveral: false, Records.Count: 1 })
            {
                continue;
            }

            var refusal = found.HasSeveral || found.HasOwn || found.Records.Count > 1
                || found.Records.Keys.Any(record => rowsOf[record].Skip(1).Any() || holders.GetValueOrDefault(record, row) != row) ? StageCodes.RecordNotUnique
                : !found.IsItself || found.Actions.Count > 1 ? StageCodes.DuplicateUndecided
                : found.Actions.Contains(ExistingDuplicate.Flag) ? StageCodes.RecordExists
                : found.Records.Values.Single().IsInactive ? StageCodes.RecordInactive
                : null;
            if (refusal is not null)
            {
                result.Refused.TryAdd(row, new Refusal(
                    refusal, found.Rule, refusal is StageCodes.RecordExists or StageCodes.RecordInactive ? found.Records.Values.Single() with { Rule = found.Rule } : null));
            }
            else if (!result.Refused.ContainsKey(row))
            {
                var isSkipped = found.Actions.Contains(ExistingDuplicate.Skip);
                var record = found.Records.Values.Single() with { Tie = isSkipped ? RecordTie.Skip : RecordTie.Update, Rule = found.Rule };
                result.Records[row] = record;
                result.RowsByKey[record.Id] = row;
                result.Gone[row] = isSkipped;
            }
        }

        Ties TiesOf(int row)
        {
            if (!ties.TryGetValue(row, out var found))
            {
                ties[row] = found = new Ties();
            }

            return found;
        }
    }

    /// <exception cref="InvalidDataException">The record came without its state.</exception>
    private static bool IsInactive(Entity record) =>
        (record.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode) ?? throw new InvalidDataException("A record came without its state.")).Value
            != EventStatusCode.StateActive;

    private static ExistingRecord RecordOf(Entity record, RecordTie tie) =>
        record.Id != Guid.Empty && LandedRecord.RowVersionOf(record) is { } version
            ? new ExistingRecord(record.Id, version, tie, null)
            : throw new InvalidDataException("A record came without its id or its row version.");

    /// <summary>Hands over every record the query finds.</summary>
    /// <exception cref="StageRefusedException">The answer is missing or not whole.</exception>
    private async Task ReadAsync(ValidationContext context, QueryExpression query, Action<Entity> each, CancellationToken ct)
    {
        try
        {
            await foreach (var record in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
            {
                each(record);
            }
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError("Records not read. BatchId={BatchId} MapRunId={MapRunId} Table={Table} ExceptionType={ExceptionType}",
                context.BatchId, context.MapRunId, query.EntityName, ex.GetType().Name);
            throw new StageRefusedException(StageCodes.RecordsUndecided);
        }
    }

    /// <summary>The rules of a table over the same columns, and what was found with them.</summary>
    private sealed class RuleSet(KeyColumn column, DedupeKeyPart[] columns)
    {
        /// <summary>The columns as one, for the hash of a key.</summary>
        public KeyColumn Column => column;

        public DedupeKeyPart[] Columns => columns;

        /// <summary>The rules by mapping entity.</summary>
        public Dictionary<string, List<DedupeKey>> Rules { get; } = new(StringComparer.Ordinal);

        public HashSet<KeyHash> Seen { get; } = [];

        /// <summary>The hashes that a second row or a record has.</summary>
        public HashSet<KeyHash> Repeated { get; } = [];

        /// <summary>The rows and records by the key itself.</summary>
        public Dictionary<string, Group> Groups { get; } = new(StringComparer.Ordinal);

        public List<DedupeKey>? RulesOf(MappedRow row) => Rules.GetValueOrDefault((string)row.Values[MappedRowMembers.Entity]!);

        /// <summary>The key of the row, or null when no rule compares it or a part is blank.</summary>
        public string? KeyOf(MappedRow row) =>
            RulesOf(row) is null ? null : DedupeKeyBuilder.KeyOf(columns, name => row.Values.GetValueOrDefault(name));

        public Group GroupOf(string key)
        {
            if (!Groups.TryGetValue(key, out var group))
            {
                Groups[key] = group = new Group();
            }

            return group;
        }
    }

    /// <summary>What ties a row and the rows it stands for to records of Dataverse.</summary>
    private sealed class Ties
    {
        public Dictionary<Guid, ExistingRecord> Records { get; } = [];

        /// <summary>What the rules say that found them.</summary>
        public HashSet<ExistingDuplicate> Actions { get; } = [];

        /// <summary>The first rule that found one, the row's own before those of a dropped row.</summary>
        public string? Rule { get; set; }

        /// <summary>Whether the row's own dedupe key found one.</summary>
        public bool IsItself { get; private set; }

        /// <summary>Whether the row has a record by its source key.</summary>
        public bool HasOwn { get; set; }

        /// <summary>Whether a dropped row has more than one record by its source key.</summary>
        public bool HasSeveral { get; set; }

        public void Add(List<ExistingRecord> records, List<DedupeKey> rules, bool isItself)
        {
            records.ForEach(record => Records.TryAdd(record.Id, record));
            Actions.UnionWith(rules.Select(rule => rule.AgainstDataverse));
            Rule = isItself && !IsItself ? rules[0].Name : Rule ?? rules[0].Name;
            IsItself |= isItself;
        }
    }

    private sealed class Group
    {
        public List<(int Row, List<DedupeKey> Rules)> Rows { get; } = [];

        public List<ExistingRecord> Records { get; } = [];
    }
}
