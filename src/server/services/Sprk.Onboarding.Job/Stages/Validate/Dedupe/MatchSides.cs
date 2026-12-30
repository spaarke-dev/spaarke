using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Validate.Checks;

namespace Sprk.Onboarding.Job.Stages.Validate.Dedupe;

/// <summary>A source row of a pair, with its values in the asked columns in the form of <see cref="MatchValue"/>, whether or not they are to be
/// withheld.</summary>
internal sealed record ReadSide(MatchSide Side, IReadOnlyDictionary<string, string?> Values);

/// <summary>The record of a pair.</summary>
/// <param name="AccessRank">The rank of its level; null: not known.</param>
/// <param name="Values">Its values in the asked columns; null when one of them is not known.</param>
internal sealed record ReadRecord(int? AccessRank, IReadOnlyDictionary<string, string?>? Values);

/// <summary>
/// Reads the two sides of the pairs a person may confirm: their values, whether a row is Secure or stands under a Secure record or row, and the
/// level it gets.
/// </summary>
/// <remarks>
/// <para><b>Exact or not known.</b> A fact is told only when every record and row above the side is known. A row that does not bind, a filing
/// lookup without exactly one parent, a parent that this batch updates, a circle, and an owner answer that is neither "owned" nor "Secure"
/// each make it not known, and a pair with such a side cannot be confirmed.</para>
/// <para><b>The level</b> of a filed row is what the records above it give (<see cref="InheritedAccessPermissionCheck"/>). It is told for rows
/// under rows of the batch and under the tables of <see cref="RecordColumnSets.R1SecureRootTables"/>, whose own column holds it. Another record
/// takes its level from above, and what is above it is not read here.</para>
/// <para><b>Passes.</b> One over each table with a side, and one more for each step up to the parents in the batch.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="InvariantCheck"/>. Extension: it judges the rows that are loaded,
/// and a side is a row that is dropped or takes a record. Cost of doing nothing: nobody knows whether the row left out was the stricter
/// one.</para>
/// </remarks>
internal sealed class MatchSides(
    ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors, IGenericEntityService dataverse,
    SdkColumnReadPermissionSource permissions, OwnerAnswers owners, IOptions<ValidationOptions> options, ILogger<MatchSides> logger)
{
    private const string Level = RecordColumnSets.AccessPermissionColumn;

    /// <summary>The rows of <paramref name="wanted"/>, each with its values in the columns named there.</summary>
    /// <exception cref="StageRefusedException">A read gave no whole answer, or there are more owner questions than calls allowed.</exception>
    public async Task<IReadOnlyDictionary<int, ReadSide>> RowsAsync(
        ValidationContext context, KeyIndex index, DedupeResult decided, ParentKeys keys, IReadOnlyDictionary<int, HashSet<string>> wanted,
        CancellationToken ct)
    {
        var nodes = new Dictionary<int, Node>();
        var sides = new Dictionary<int, (string? Name, Dictionary<string, string?> Values)>();
        var sourceIds = new Dictionary<int, string?>();
        var named = new List<(int Row, string Column, int Parent)>(); // a parent shown by its source id, which its own row holds
        HashSet<int> open = [.. wanted.Keys];
        HashSet<int> judged = [.. wanted.Keys];
        while (open.Count > 0)
        {
            var above = new HashSet<int>();
            foreach (var table in context.Tables)
            {
                var (first, end) = (index.FirstOf(table), index.FirstOf(table) + index.RowsOf(table));
                if (!open.Any(row => row >= first && row < end))
                {
                    continue;
                }

                var columns = await dataverse.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
                var row = first;
                await foreach (var staged in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
                {
                    var number = row++;
                    if (!open.Contains(number))
                    {
                        continue;
                    }

                    sourceIds[number] = TransformValues.Text(staged.Values.GetValueOrDefault(LandingColumns.SourceId));
                    if (!judged.Contains(number))
                    {
                        continue;
                    }

                    var parents = keys.Of(table, staged.Values).ToList();
                    var bound = RowBinder.Bind(
                        staged.Values, columns, descriptors.Find(table)!.ParentLookups.ToDictionary(lookup => lookup.Column, StringComparer.Ordinal),
                        parents.ToDictionary(parent => parent.Lookup.Column, parent => records.TargetOf(index, decided, parent), StringComparer.Ordinal));
                    var node = nodes[number] = NodeOf(index, decided, table, staged.Values, parents, bound);
                    above.UnionWith(node.Above);
                    if (wanted.TryGetValue(number, out var asked))
                    {
                        sides[number] = (NameOf(table, staged.Values), asked.ToDictionary(
                            column => column, column => ValueOf(column, staged.Values, parents, bound, columns), StringComparer.Ordinal));
                        named.AddRange(parents.Where(parent => !parent.Column.IsSourceId && asked.Contains(parent.Lookup.Column))
                            .Select(parent => (number, parent.Lookup.Column, records.RowOf(index, decided, parent))).Where(parent => parent.Item3 >= 0));
                    }
                }
            }

            judged = [.. above.Except(nodes.Keys)];
            open = [.. judged.Concat(named.Select(parent => parent.Parent).Where(parent => !sourceIds.ContainsKey(parent)))];
        }

        foreach (var (row, column, parent) in named)
        {
            sides[row].Values[column] = sourceIds[parent];
        }

        var answers = await owners.AskAsync(
            context, RequiredChecks.Dedupe, [.. nodes.Values.Select(node => node.Named).OfType<OwnerQuestion>()], ct).ConfigureAwait(false);
        var levels = new Dictionary<(string Table, Guid Id), int?>();
        foreach (var table in nodes.Values.SelectMany(node => node.LevelRecords).Distinct().GroupBy(record => record.Table, StringComparer.Ordinal))
        {
            foreach (var (id, record) in await RecordsAsync(context, table.Key, [.. table.Select(record => record.Id)], [], ct).ConfigureAwait(false))
            {
                levels[(table.Key, id)] = record.AccessRank;
            }
        }

        var facts = new Facts(nodes, answers, levels);
        return sides.ToDictionary(side => side.Key, side =>
        {
            var isSecure = facts.IsSecure(side.Key);
            return new ReadSide(
                new MatchSide
                {
                    SourceId = sourceIds[side.Key]!,
                    Name = isSecure is false ? side.Value.Name : null,
                    IsSecure = isSecure,
                    AccessRank = facts.RankOf(side.Key),
                },
                side.Value.Values);
        });
    }

    /// <summary>The records <paramref name="ids"/> with their level and their values in <paramref name="columns"/>. One that is not found is left
    /// out.</summary>
    /// <exception cref="StageRefusedException">The read gave no whole answer.</exception>
    public async Task<IReadOnlyDictionary<Guid, ReadRecord>> RecordsAsync(
        ValidationContext context, string table, IReadOnlyCollection<Guid> ids, IReadOnlyCollection<string> columns, CancellationToken ct)
    {
        try
        {
            var metadata = await dataverse.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
            var level = metadata.GetValueOrDefault(Level);
            var found = new List<Entity>();
            foreach (var chunk in ids.Distinct().Chunk(options.Value.DataverseChunkSize))
            {
                var query = new QueryExpression(table)
                {
                    ColumnSet = new ColumnSet([.. columns.Concat(level is null ? [] : [Level]).Distinct(StringComparer.Ordinal)]),
                };
                query.Criteria.AddCondition(descriptors.Find(table)!.PrimaryKey, ConditionOperator.In, [.. chunk.Cast<object>()]);
                await foreach (var record in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
                {
                    found.Add(record);
                }
            }

            // A secured column that the identity may not read comes back as an empty one does.
            var isBlankKnown = level is null or { IsSecured: false }
                || found.TrueForAll(record => record.GetAttributeValue<object>(Level) is not null)
                || (await ColumnReadProof.ProvenAsync(permissions, table, [Level], orAdministrator: false, ct).ConfigureAwait(false)).Contains(Level);
            return found.ToDictionary(record => record.Id, record => new ReadRecord(
                level is null ? AccessPermissionLevels.RankOf(null) : record.GetAttributeValue<object>(Level) switch
                {
                    null => isBlankKnown ? AccessPermissionLevels.RankOf(null) : null,
                    OptionSetValue stated => KnownRank(stated.Value),
                    _ => null,
                },
                ValuesOf(record)));

            IReadOnlyDictionary<string, string?>? ValuesOf(Entity record)
            {
                var values = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var column in columns)
                {
                    var value = record.GetAttributeValue<object>(column);
                    if (metadata.GetValueOrDefault(column) is not { AttributeType: { } type } known || (value is null && known.IsSecured is not false))
                    {
                        return null;
                    }

                    try
                    {
                        values[column] = MatchValue.Of(value, type, known.DateTimeBehavior);
                    }
                    catch (FormatException)
                    {
                        return null;
                    }
                }

                return values;
            }
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError("Records of pairs not read. BatchId={BatchId} MapRunId={MapRunId} Table={Table} ExceptionType={ExceptionType}",
                context.BatchId, context.MapRunId, table, ex.GetType().Name);
            throw new StageRefusedException(StageCodes.RecordsUndecided);
        }
    }

    private static int? KnownRank(int level) => AccessPermissionLevels.RankOf(level) is >= 0 and var rank ? rank : null;

    private string? NameOf(string table, IReadOnlyDictionary<string, object?> row)
    {
        var name = string.Join(' ', descriptors.Find(table)!.NameColumns.Select(column => TransformValues.Trimmed(row.GetValueOrDefault(column))).OfType<string>());
        return name.Length == 0 ? null : name;
    }

    /// <summary>The value of one column. A lookup is the parent's source id or its record's id, never another value that names the parent: that
    /// may be its name. Null for a parent that is a row of the batch and is named by another column; its source id is put there afterwards.</summary>
    private static string? ValueOf(
        string column, IReadOnlyDictionary<string, object?> row, List<NamedParent> parents, BoundRow bound, IReadOnlyDictionary<string, ColumnMetadata> columns)
    {
        if (TransformValues.Trimmed(row.GetValueOrDefault(column)) is not { } text)
        {
            return null;
        }

        if (parents.Find(parent => parent.Lookup.Column == column) is { Lookup: not null } named)
        {
            return named.Column.IsSourceId ? named.Key : (bound.Columns.GetValueOrDefault(column) as EntityReference)?.Id.ToString("D");
        }

        try
        {
            return columns.GetValueOrDefault(column) is { AttributeType: { } type } known && bound.Columns.TryGetValue(column, out var value)
                ? MatchValue.Of(value, type, known.DateTimeBehavior) : text;
        }
        catch (FormatException)
        {
            return text; // the schema check says that the column does not take it
        }
    }

    private Node NodeOf(
        KeyIndex index, DedupeResult decided, string table, IReadOnlyDictionary<string, object?> row, List<NamedParent> parents, BoundRow bound)
    {
        List<string> secureBy = [.. (OwnershipLookups.ByTable.GetValueOrDefault(table) ?? []).Select(lookup => lookup.Column)];
        List<string> levelBy = [.. (RecordFilingLookups.ByTable.GetValueOrDefault(table) ?? []).Select(lookup => lookup.Column)];
        var named = bound.BatchParents.Concat(bound.Deferred)
            .Concat(bound.Columns.Where(column => column.Value is EntityReference)
                .Select(column => (column.Key, Reference: (EntityReference)column.Value))
                .Select(parent => new BoundParent(parent.Key, parent.Reference.LogicalName, new ParentTarget(parent.Reference.Id, null))))
            .ToDictionary(parent => parent.Column, StringComparer.Ordinal);

        // A parent that this batch updates holds something else after the load than its record or its row says now.
        bool IsUpdated(NamedParent parent) => (secureBy.Contains(parent.Lookup.Column) || levelBy.Contains(parent.Lookup.Column))
            && records.RowOf(index, decided, parent) is >= 0 and var held && decided.Records.TryGetValue(held, out var record) && record.Tie is not RecordTie.Skip;

        var isKnown = bound.Refusals.Count == 0 && !parents.Exists(IsUpdated)
            && secureBy.Union(levelBy, StringComparer.Ordinal).All(column => TransformValues.Trimmed(row.GetValueOrDefault(column)) is null || named.ContainsKey(column));
        if (!isKnown)
        {
            return Node.NotKnown;
        }

        List<BoundParent> levelParents = [.. levelBy.Where(named.ContainsKey).Select(column => named[column])];
        return new Node(
            IsKnown: true,
            IsOwnSecure: bound.Columns.TryGetValue(RecordColumnSets.SecureFlagColumn, out var flag) && flag is not false,
            Named: InvariantCheck.RecordsNamed(table, bound),
            SecureRows: [.. secureBy.Where(named.ContainsKey).Select(column => named[column].Parent.Row?.Row).OfType<int>()],
            StatesLevel: bound.Columns.ContainsKey(Level),
            OwnRank: bound.Columns.GetValueOrDefault(Level) switch
            {
                null => AccessPermissionLevels.RankOf(null),
                OptionSetValue stated => KnownRank(stated.Value),
                _ => null,
            },
            LevelRows: [.. levelParents.Select(parent => parent.Parent.Row?.Row).OfType<int>()],
            LevelRecords: [.. levelParents.Where(parent => parent.Parent.Record is not null && RecordColumnSets.R1SecureRootTables.Contains(parent.Table))
                .Select(parent => (parent.Table, parent.Parent.Record!.Value))],
            IsLevelKnown: !bound.Columns.ContainsKey(RecordColumnSets.RegardingPairIdColumn) && !bound.Columns.ContainsKey(RecordColumnSets.RegardingPairTypeColumn)
                && levelParents.TrueForAll(parent => parent.Parent.Record is null || RecordColumnSets.R1SecureRootTables.Contains(parent.Table)));
    }

    /// <summary>What one row says of itself and names above itself.</summary>
    private sealed record Node(
        bool IsKnown, bool IsOwnSecure, OwnerQuestion? Named, IReadOnlyList<int> SecureRows, bool StatesLevel, int? OwnRank, IReadOnlyList<int> LevelRows,
        IReadOnlyList<(string Table, Guid Id)> LevelRecords, bool IsLevelKnown)
    {
        public static Node NotKnown { get; } = new(false, false, null, [], false, null, [], [], false);

        public IEnumerable<int> Above => SecureRows.Concat(LevelRows);
    }

    /// <summary>The facts of the rows, followed upwards. A row met again on the way up stands on a circle and is not known.</summary>
    private sealed class Facts(
        Dictionary<int, Node> nodes, IReadOnlyDictionary<OwnerQuestion, OwnerAnswer> answers, Dictionary<(string Table, Guid Id), int?> levels)
    {
        private readonly Dictionary<int, bool?> _secure = [];
        private readonly Dictionary<int, int?> _ranks = [];

        public bool? IsSecure(int row)
        {
            if (_secure.TryGetValue(row, out var known))
            {
                return known;
            }

            _secure[row] = null;
            return _secure[row] = Judge(nodes[row]);

            bool? Judge(Node node)
            {
                if (!node.IsKnown)
                {
                    return null;
                }

                List<bool?> found = [node.IsOwnSecure, node.Named is null ? false : answers[node.Named].State switch
                {
                    OwnerAnswerState.Secure => true,
                    OwnerAnswerState.Owned => false,
                    _ => null,
                }, .. node.SecureRows.Select(IsSecure)];
                return found.Contains(true) ? true : found.Contains(null) ? null : false;
            }
        }

        public int? RankOf(int row)
        {
            if (_ranks.TryGetValue(row, out var known))
            {
                return known;
            }

            _ranks[row] = null;
            return _ranks[row] = Judge(nodes[row]);

            int? Judge(Node node)
            {
                if (!node.IsKnown || !node.IsLevelKnown || node.OwnRank is null)
                {
                    return null;
                }

                List<int?> given = [.. node.LevelRows.Select(RankOf), .. node.LevelRecords.Select(record => levels.GetValueOrDefault(record))];
                if (given.Count == 0)
                {
                    return node.OwnRank;
                }

                return given.Contains(null) || (node.StatesLevel && node.OwnRank != given.Max()) ? null : given.Max();
            }
        }
    }
}
