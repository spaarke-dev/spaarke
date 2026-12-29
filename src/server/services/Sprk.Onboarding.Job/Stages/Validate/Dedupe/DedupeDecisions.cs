using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;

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
/// in the key's columns are read page by page and folded here; only those whose key a row has are held. One record for one row follows the
/// rule; anything else is refused.</para>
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

        var sourceIds = await GroupAsync(context, index, table, sets, ct).ConfigureAwait(false);
        DropDuplicates(sets, sourceIds, result);
        TieRecords(sets, result);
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
                || !(ComparedTypes.Contains(type) || (type == "DateTime" && known.DateTimeBehavior is not null)))];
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
                            result.Refused[row] = (StageCodes.RecordNotUnique, null);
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
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet([.. set.Columns.Select(part => part.Column), "versionnumber"]) };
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
                set.GroupOf(key).Records.Add(RecordOf(record, RecordTie.Skip));
            }
        }, ct).ConfigureAwait(false);
        logger.LogInformation("Records compared. BatchId={BatchId} MapRunId={MapRunId} Table={Table} Records={Records}",
            context.BatchId, context.MapRunId, table, read);
    }

    /// <summary>Puts the rows with a repeated or stored key together, by the key itself.</summary>
    /// <returns>The source ids of these rows.</returns>
    private async Task<Dictionary<int, string>> GroupAsync(
        ValidationContext context, KeyIndex index, string table, List<RuleSet> sets, CancellationToken ct)
    {
        var sourceIds = new Dictionary<int, string>();
        if (sets.TrueForAll(set => set.Repeated.Count == 0))
        {
            return sourceIds;
        }

        await foreach (var (row, sourceId, staged) in KeyedRowsAsync(context, index, table, ct).ConfigureAwait(false))
        {
            foreach (var set in sets)
            {
                if (set.KeyOf(staged) is { } key && set.Repeated.Contains(indexes.HashOf(set.Column, key)))
                {
                    set.GroupOf(key).Rows.Add((row, set.RulesOf(staged)!));
                    sourceIds[row] = sourceId;
                }
            }
        }

        return sourceIds;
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

    private static void DropDuplicates(List<RuleSet> sets, Dictionary<int, string> sourceIds, DedupeResult result)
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
                    result.Refused.TryAdd(row, (actions.Count > 1 ? StageCodes.DuplicateUndecided : StageCodes.DuplicateRow, rules[0].Name));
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

        foreach (var (row, survivor) in SurvivorsOf(drops))
        {
            if (survivor is not { } standing)
            {
                result.Refused.TryAdd(row, (StageCodes.DuplicateUndecided, ruleOf[row]));
            }
            else if (!result.Refused.ContainsKey(row))
            {
                result.Survivors[row] = new Survivor(standing, sourceIds[standing], sourceIds[row], ruleOf[row]);
                result.Records.Remove(row);
                result.Gone[row] = true;
            }
        }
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

    /// <summary>Ties a row to the record with its dedupe key, unless it has one by its source key.</summary>
    private static void TieRecords(List<RuleSet> sets, DedupeResult result)
    {
        var byRow = new SortedDictionary<int, (Dictionary<Guid, ExistingRecord> Records, List<DedupeKey> Rules)>();
        var byRecord = new Dictionary<Guid, HashSet<int>>();
        foreach (var group in sets.SelectMany(set => set.Groups.Values).Where(group => group.Records.Count > 0))
        {
            foreach (var (row, rules) in group.Rows.Where(row => !result.Survivors.ContainsKey(row.Row) && !result.Records.ContainsKey(row.Row)))
            {
                if (!byRow.TryGetValue(row, out var found))
                {
                    byRow[row] = found = ([], []);
                }

                found.Rules.AddRange(rules);
                foreach (var record in group.Records)
                {
                    found.Records[record.Id] = record;
                    if (!byRecord.TryGetValue(record.Id, out var rowsOf))
                    {
                        byRecord[record.Id] = rowsOf = [];
                    }

                    rowsOf.Add(row);
                }
            }
        }

        if (byRow.Count == 0)
        {
            return;
        }

        // A record that is another row's by its source key is not free, whether or not that row has the dedupe key too.
        HashSet<Guid> taken = [.. result.Records.Values.Select(record => record.Id).Where(byRecord.ContainsKey)];
        foreach (var (row, (records, rules)) in byRow)
        {
            var actions = rules.Select(rule => rule.AgainstDataverse).ToHashSet();
            var refusal = records.Count > 1 || records.Keys.Any(record => byRecord[record].Count > 1 || taken.Contains(record)) ? StageCodes.RecordNotUnique
                : actions.Count > 1 ? StageCodes.DuplicateUndecided
                : actions.Contains(ExistingDuplicate.Flag) ? StageCodes.RecordExists
                : null;
            if (refusal is not null)
            {
                result.Refused.TryAdd(row, (refusal, rules[0].Name));
            }
            else if (!result.Refused.ContainsKey(row))
            {
                var isSkipped = actions.Contains(ExistingDuplicate.Skip);
                var record = records.Values.Single() with { Tie = isSkipped ? RecordTie.Skip : RecordTie.Update, Rule = rules[0].Name };
                result.Records[row] = record;
                result.RowsByKey[record.Id] = row;
                result.Gone[row] = isSkipped;
            }
        }
    }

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

    private sealed class Group
    {
        public List<(int Row, List<DedupeKey> Rules)> Rows { get; } = [];

        public List<ExistingRecord> Records { get; } = [];
    }
}
