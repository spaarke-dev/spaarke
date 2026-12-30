using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>What a key names: how many parents, and the row of the batch when it is one that the batch holds, or -1. With one parent,
/// <paramref name="Deciding"/> holds the rows that take this value away from a record: a child stands only while they are loaded. When only
/// dropped rows have the key, <paramref name="Dropped"/> is the first of them, and the parent is the row that stands for them.
/// <paramref name="Record"/> is the one parent's record when it is no row of the batch.</summary>
internal readonly record struct FoundParents(int Count, int Row, int[]? Deciding = null, int? Dropped = null, Guid Record = default);

/// <summary>
/// The parents that Dataverse has. A source id is looked for as <see cref="BulkRecordWriter"/> looks for a row's record: by source system and
/// source id, in any state, and two records with one key are no answer. A column that a relationship matches on is looked for in Dataverse
/// also when the batch has the value, because a second record would make the parent ambiguous. A record that the batch has a row for keeps
/// its value only when that row states none there, as a write leaves a column whose value is blank; it then counts as that row. A row that
/// states a value is counted by that value alone, and when the value is another one, its number is kept with the answer. The values of a row that is
/// dropped or skipped are not written: they do not count, and its record keeps its own. A value that nothing but dropped rows have names the
/// row that stands for them.
/// </summary>
/// <remarks>
/// <para>Each key is asked once in a run, in chunks per table and column. The keys asked are held; those of parents in the batch are not
/// asked by source id. A question that fails, or whose answer is not whole, ends the run.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: the keyed read of <see cref="BulkRecordWriter"/>, private to a write.
/// Extension: it reads the records of the rows it is to write, not their parents. Cost of doing nothing: a child of an existing record
/// cannot be told from an orphan.</para>
/// </remarks>
public sealed class ParentRecords(IGenericEntityService dataverse, IOptions<ValidationOptions> options, ILogger<ParentRecords> logger)
{
    private readonly Dictionary<KeyColumn, Dictionary<string, FoundParents?>> _answers = [];
    private readonly Dictionary<KeyColumn, List<string>> _wanted = [];

    /// <summary>Whether some key asked so far names no parent, or more than one.</summary>
    internal bool HasDefects { get; private set; }

    /// <summary>What <paramref name="key"/> names, or null when it was not asked.</summary>
    internal FoundParents? Find(KeyColumn column, string key) => _answers.GetValueOrDefault(column)?.GetValueOrDefault(key);

    /// <summary>Whether the batch has a row with the source id that names the parent. Several such rows are all rejected as they are.</summary>
    internal static bool IsInBatch(KeyIndex index, NamedParent parent) => parent.Column.IsSourceId && index.Find(parent.Column, parent.Key).Count > 0;

    /// <summary>Whether <paramref name="parent"/>, whose key was asked unless the batch has it, is missing or more than one.</summary>
    internal bool IsUnclear(KeyIndex index, NamedParent parent) => !IsInBatch(index, parent) && Find(parent.Column, parent.Key)!.Value.Count != 1;

    /// <summary>The code and the reason of a parent for which <see cref="IsUnclear"/> holds.</summary>
    internal (string Code, string Reason) WhyUnclear(NamedParent parent) => Find(parent.Column, parent.Key)!.Value.Count == 0
        ? (StageCodes.ParentMissing, $"neither the batch nor Dataverse has this {parent.Lookup.TargetTable}.")
        : (StageCodes.ParentNotUnique, $"more than one {parent.Lookup.TargetTable} has this key.");

    /// <summary>The row of the batch that is the parent, or -1. By source id it is the row that stands for the named one.</summary>
    internal int RowOf(KeyIndex index, DedupeResult found, NamedParent parent) =>
        !parent.Column.IsSourceId ? Find(parent.Column, parent.Key)?.Row ?? -1
        : index.Find(parent.Column, parent.Key).Row is >= 0 and var row ? found.StandingFor(row)
        : -1;

    /// <summary>The record or the row of the batch that a lookup gets, or neither when it has not exactly one parent.</summary>
    internal ParentTarget TargetOf(KeyIndex index, DedupeResult decided, NamedParent parent)
    {
        if (parent.Column.IsSourceId && index.Find(parent.Column, parent.Key).Count > 1)
        {
            return default;
        }

        if (RowOf(index, decided, parent) is >= 0 and var row)
        {
            return decided.Records.TryGetValue(row, out var record) ? new ParentTarget(record.Id, null) : new ParentTarget(null, new BatchParentId(row));
        }

        return Find(parent.Column, parent.Key) is { Count: 1 } found && found.Record != Guid.Empty ? new ParentTarget(found.Record, null) : default;
    }

    /// <summary>The dropped row that <paramref name="parent"/> names, or -1: the lookup then moves to the row that stands for it.</summary>
    internal int DroppedOf(KeyIndex index, DedupeResult found, NamedParent parent)
    {
        var row = parent.Column.IsSourceId ? index.Find(parent.Column, parent.Key).Row : Find(parent.Column, parent.Key)?.Dropped ?? -1;
        return found.Survivors.ContainsKey(row) ? row : -1;
    }

    /// <summary>The dropped rows that have the key that <paramref name="parent"/> names, whatever else has it.</summary>
    internal static IEnumerable<int> DroppedWith(KeyIndex index, DedupeResult found, NamedParent parent) =>
        index.RowsWith(parent.Column, parent.Key).Where(found.Survivors.ContainsKey);

    /// <summary>Notes a key for the next <see cref="AskAsync"/>, unless it was noted before.</summary>
    internal void Want(KeyColumn column, string key)
    {
        if (!_answers.TryGetValue(column, out var answers))
        {
            _answers[column] = answers = new Dictionary<string, FoundParents?>(column.Comparer);
            _wanted[column] = [];
        }

        if (!answers.TryAdd(key, null))
        {
            return;
        }

        if (column.KeyOf(key) is null) // the writer gives no record such a key
        {
            answers[key] = new FoundParents(0, -1);
            HasDefects = true;
            return;
        }

        _wanted[column].Add(key);
    }

    /// <summary>Asks for every key that was noted.</summary>
    /// <exception cref="StageRefusedException">An answer is missing or not whole.</exception>
    internal async Task AskAsync(ValidationContext context, KeyIndex index, DedupeResult found, CancellationToken ct)
    {
        List<(KeyColumn Column, string[] Keys)> chunks =
            [.. _wanted.SelectMany(wanted => wanted.Value.Chunk(options.Value.DataverseChunkSize).Select(keys => (wanted.Key, keys)))];
        foreach (var wanted in _wanted.Values)
        {
            wanted.Clear();
        }

        await Parallel.ForEachAsync(
            chunks,
            new ParallelOptions { MaxDegreeOfParallelism = options.Value.DataverseParallelism, CancellationToken = ct },
            async (chunk, token) =>
            {
                var answers = await FindAsync(context, index, found, chunk.Column, chunk.Keys, token).ConfigureAwait(false);
                lock (_answers)
                {
                    foreach (var (key, parents) in answers)
                    {
                        _answers[chunk.Column][key] = parents;
                        HasDefects |= parents.Count != 1;
                    }
                }
            }).ConfigureAwait(false);
        if (chunks.Count > 0)
        {
            logger.LogInformation("Parents looked for. BatchId={BatchId} MapRunId={MapRunId} Keys={Keys} Chunks={Chunks}",
                context.BatchId, context.MapRunId, chunks.Sum(chunk => chunk.Keys.Length), chunks.Count);
        }
    }

    private async Task<List<(string Key, FoundParents Parents)>> FindAsync(
        ValidationContext context, KeyIndex index, DedupeResult decided, KeyColumn column, string[] keys, CancellationToken ct)
    {
        var system = context.Definition.Source.System;
        try
        {
            var parents = keys.ToDictionary(key => key, _ => new HashSet<(int Row, Guid Record)>(), column.Comparer);
            var stating = new Dictionary<string, HashSet<int>>(column.Comparer);
            await foreach (var record in WholeAnswer.ReadAsync(dataverse, QueryOf(column, system, keys), ct).ConfigureAwait(false))
            {
                var key = TransformValues.Trimmed(record.GetAttributeValue<object>(column.Column)) ?? throw new InvalidDataException("A record came without its key.");
                if (!parents.TryGetValue(key, out var found))
                {
                    continue;
                }

                var row = RowOf(record);
                if (row < 0)
                {
                    found.Add((-1, record.Id));
                }
                else if (decided.Gone[row] || !index.States(column, row)) // a row that states a value is counted by the index, or gives the record another
                {
                    found.Add((row, Guid.Empty));
                }
                else
                {
                    if (!stating.TryGetValue(key, out var rows))
                    {
                        stating[key] = rows = [];
                    }

                    rows.Add(row);
                }
            }

            return [.. parents.Select(parent => (parent.Key, Together(
                decided, index.Find(column, parent.Key, decided.Gone), index.RowsWith(column, parent.Key), parent.Value, stating.GetValueOrDefault(parent.Key))))];
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError("Parents not read. BatchId={BatchId} MapRunId={MapRunId} Table={Table} ExceptionType={ExceptionType}",
                context.BatchId, context.MapRunId, column.Table, ex.GetType().Name);
            throw new StageRefusedException(StageCodes.ParentsUndecided);
        }

        // The row of the batch that a record is loaded from, or -1.
        int RowOf(Entity record) =>
            column.IsSourceId ? -1
            : decided.RowsByKey.TryGetValue(record.Id, out var tied) ? tied
            : record.GetAttributeValue<string>(LandingColumns.SourceSystem) == system
            && record.GetAttributeValue<string>(LandingColumns.SourceId) is { } id
                ? index.Find(KeyColumn.SourceIdOf(column.Table), id).Row
                : -1;
    }

    /// <summary>The parents of the batch and those of Dataverse, each once.</summary>
    private static FoundParents Together(
        DedupeResult decided, (int Row, int Count) batch, IReadOnlyList<int> having, HashSet<(int Row, Guid Record)> records, HashSet<int>? stating)
    {
        int? dropped = null;
        if (batch.Count > 0)
        {
            records.Add((batch.Row, Guid.Empty));
        }
        else if (records.Count == 0 && having.Count > 0 && having.All(decided.Survivors.ContainsKey))
        {
            records.UnionWith(having.Select(row => (decided.StandingFor(row), Guid.Empty)));
            dropped = having[0];
        }

        var count = records.Count + Math.Max(0, batch.Count - 1);
        if (count != 1)
        {
            return new FoundParents(count, -1); // it is no parent
        }

        // The row of the batch that has this key is the parent itself; every other row that stated a value takes this one away.
        var (parent, record) = records.Single();
        stating?.Remove(parent);
        return new FoundParents(count, decided.StandingFor(parent), stating is { Count: > 0 } ? [.. stating.Order()] : null, dropped, record);
    }

    private static QueryExpression QueryOf(KeyColumn column, string system, string[] keys)
    {
        var query = new QueryExpression(column.Table)
        {
            ColumnSet = column.IsSourceId ? new ColumnSet(column.Column) : new ColumnSet(column.Column, LandingColumns.SourceSystem, LandingColumns.SourceId),
        };
        if (column.IsSourceId)
        {
            query.Criteria.AddCondition(LandingColumns.SourceSystem, ConditionOperator.Equal, system);
        }

        query.Criteria.AddCondition(column.Column, ConditionOperator.In, [.. keys]);

        return query;
    }
}
