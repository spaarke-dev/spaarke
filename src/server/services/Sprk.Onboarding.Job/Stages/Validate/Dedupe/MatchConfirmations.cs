using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Validate.Checks;

namespace Sprk.Onboarding.Job.Stages.Validate.Dedupe;

/// <summary>A pair that a person has to confirm.</summary>
/// <param name="Row">The dropped row, or the row that takes a record.</param>
/// <param name="Kinds">Why, each once in the order of <see cref="MatchPairs.Kinds"/>.</param>
/// <param name="DiffersIn">The columns in which the two rows differ; empty for a pair with a record.</param>
internal sealed record PairToConfirm(int Row, IReadOnlyList<string> Kinds, IReadOnlyList<string> DiffersIn);

/// <summary>What is known about the pairs of a run.</summary>
/// <param name="Confirmed">The rows of the pairs that a person confirmed as they are now.</param>
/// <param name="Bars">For each pair why nobody can confirm it, or <see cref="MatchPairBar.None"/>.</param>
/// <param name="File">The bytes of the pairs file.</param>
internal sealed record JudgedPairs(IReadOnlySet<int> Confirmed, IReadOnlyDictionary<int, MatchPairBar> Bars, BinaryData File);

/// <summary>
/// Makes the pairs of a run with their facts and values, asks the BFF which of them a person confirmed, and gives the file the BFF shows them
/// from.
/// </summary>
/// <remarks>
/// <para><b>What counts as confirmed</b> is the answer to a question that holds the hash of both sides as they are now, about a pair that
/// <see cref="MatchPairs.BarOf"/> lets anybody confirm. A pair with a bar is not asked about, and an answer that is not known is no
/// confirmation.</para>
/// <para><b>The file</b> holds the pairs that are not confirmed first, up to <see cref="MatchPairs.MaxPairs"/> and
/// <see cref="MatchPairs.MaxFileBytes"/>. It is made also without a pair, so that an older file of the batch is never the last one.</para>
/// <para><b>Logs</b> carry counts, never a value.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="DedupeCheck"/>. Extension: it says which pairs there are, and
/// holds no value. Cost of doing nothing: a confirmation would change nothing, and nobody could see what to confirm.</para>
/// </remarks>
internal sealed class MatchConfirmations(
    MatchSides sides, IGenericEntityService dataverse, PersonAnswersClient people, IOptions<ValidationOptions> options, ILogger<MatchConfirmations> logger)
{
    /// <exception cref="StageRefusedException">A read gave no whole answer.</exception>
    public async Task<JudgedPairs> JudgeAsync(
        ValidationContext context, KeyIndex index, DedupeResult decided, ParentKeys keys, IReadOnlyCollection<PairToConfirm> pairs, CancellationToken ct)
    {
        var file = new MatchPairsFile
        {
            BatchId = context.BatchId,
            MapRunId = context.MapRunId,
            MappingVersion = context.Mapping.MappingVersion,
            MappingHash = context.Mapping.MappingHash,
            Pairs = [],
        };
        if (pairs.Count == 0)
        {
            return new JudgedPairs(new HashSet<int>(), new Dictionary<int, MatchPairBar>(), BinaryData.FromBytes(JsonSerializer.SerializeToUtf8Bytes(file)));
        }

        var columnsOf = pairs.ToDictionary(pair => pair.Row, pair => ColumnsOf(context, index.TableOf(pair.Row), RuleOf(decided, pair.Row), pair.DiffersIn));
        var wanted = new Dictionary<int, HashSet<string>>();
        foreach (var pair in pairs)
        {
            foreach (var row in decided.Survivors.TryGetValue(pair.Row, out var survivor) ? [pair.Row, survivor.Row] : new[] { pair.Row })
            {
                if (!wanted.TryGetValue(row, out var columns))
                {
                    wanted[row] = columns = new HashSet<string>(StringComparer.Ordinal);
                }

                columns.UnionWith(columnsOf[pair.Row]);
            }
        }

        var read = await sides.RowsAsync(context, index, decided, keys, wanted, ct).ConfigureAwait(false);
        var made = new List<(int Row, MatchPair Pair, MatchPairBar Bar, MatchQuestion? Question)>();
        foreach (var table in pairs.OrderBy(pair => pair.Row).GroupBy(pair => index.TableOf(pair.Row), StringComparer.Ordinal))
        {
            var metadata = await dataverse.GetColumnMetadataAsync(table.Key, ct).ConfigureAwait(false);
            var tied = table.Where(pair => !decided.Survivors.ContainsKey(pair.Row)).ToList();
            var held = tied.Count == 0 ? new Dictionary<Guid, ReadRecord>() : await sides.RecordsAsync(
                context, table.Key, [.. tied.Select(pair => decided.Records[pair.Row].Id)],
                [.. tied.SelectMany(pair => columnsOf[pair.Row]).Distinct(StringComparer.Ordinal)], ct).ConfigureAwait(false);
            foreach (var pair in table)
            {
                var standing = decided.Survivors.TryGetValue(pair.Row, out var survivor) ? read[survivor.Row] : null;
                Guid? recordId = standing is null ? decided.Records[pair.Row].Id : null;
                var record = recordId is { } id ? held.GetValueOrDefault(id) : null;
                var side = read[pair.Row];
                var match = new MatchPair
                {
                    Kinds = pair.Kinds,
                    Table = table.Key,
                    Rule = RuleOf(decided, pair.Row),
                    Row = side.Side,
                    StandingRow = standing?.Side,
                    RecordId = recordId,
                    Columns = [.. columnsOf[pair.Row].Select(column => new MatchColumn
                    {
                        Column = column,
                        Type = metadata.GetValueOrDefault(column)?.AttributeType ?? string.Empty,
                        DateTimeBehavior = metadata.GetValueOrDefault(column) is { AttributeType: "DateTime" } date ? date.DateTimeBehavior : null,
                        Row = side.Side.IsWithheld ? null : side.Values[column],
                        Standing = standing is null || standing.Side.IsWithheld ? null : standing.Values[column],
                    })],
                };
                var isWhole = MatchPairs.InvalidMember(match) is null && (recordId is null || record?.Values is not null);
                var bar = isWhole ? MatchPairs.BarOf(match, record is null ? null : new MatchRecordAccess(record.AccessRank)) : MatchPairBar.NotJudged;
                made.Add((pair.Row, match, bar, bar is MatchPairBar.None ? MatchQuestion.Of(file, match, record?.Values) : null));
            }
        }

        var confirmed = await ConfirmedAsync(context, made, ct).ConfigureAwait(false);
        var bytes = FileOf(file, made.Where(pair => MatchPairs.InvalidMember(pair.Pair) is null)
            .OrderBy(pair => confirmed.Contains(pair.Row)).ThenBy(pair => pair.Bar is not MatchPairBar.None).ThenBy(pair => pair.Row).Select(pair => pair.Pair), out var listed);
        logger.LogInformation("Pairs judged. BatchId={BatchId} MapRunId={MapRunId} Pairs={Pairs} Barred={Barred} Confirmed={Confirmed} Listed={Listed}",
            context.BatchId, context.MapRunId, made.Count, made.Count(pair => pair.Bar is not MatchPairBar.None), confirmed.Count, listed);
        return new JudgedPairs(confirmed, made.ToDictionary(pair => pair.Row, pair => pair.Bar), bytes);
    }

    private static string RuleOf(DedupeResult decided, int row) =>
        decided.Survivors.TryGetValue(row, out var survivor) ? survivor.Rule : decided.Records[row].Rule!;

    /// <summary>The columns of the rule in every entity of the table that has one of that name, and those in which two rows differ.</summary>
    private static IReadOnlyList<string> ColumnsOf(ValidationContext context, string table, string rule, IReadOnlyList<string> differsIn) =>
        [.. context.Definition.Entities.Where(entity => entity.Table == table)
            .SelectMany(entity => context.Definition.QualityRules.GetValueOrDefault(entity.Name)?.Dedupe ?? [])
            .Where(key => key.Name == rule).SelectMany(key => key.Columns)
            .Concat(differsIn).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>The rows of the pairs that were confirmed. No more are asked about than the calls allow; the others are not confirmed.</summary>
    private async Task<HashSet<int>> ConfirmedAsync(
        ValidationContext context, List<(int Row, MatchPair Pair, MatchPairBar Bar, MatchQuestion? Question)> made, CancellationToken ct)
    {
        var most = Math.Min((long)options.Value.MaxAnswerCalls * PersonAnswersContract.MaxEntries, int.MaxValue);
        var asked = made.Where(pair => pair.Question is not null).Take((int)most).ToDictionary(pair => PersonQuestion.Match(pair.Question!), pair => pair.Row);
        if (asked.Count == 0)
        {
            return [];
        }

        var answers = await people.AskAsync(context.BatchId, asked.Keys, OwnerAnswerUse.Preview, ct).ConfigureAwait(false);
        return [.. asked.Where(question => answers.GetValueOrDefault(question.Key)?.IsMatchConfirmed == true).Select(question => question.Value)];
    }

    /// <summary>The file with as many of <paramref name="pairs"/>, from the first on, as it takes.</summary>
    private static BinaryData FileOf(MatchPairsFile file, IEnumerable<MatchPair> pairs, out int listed)
    {
        long bytes = JsonSerializer.SerializeToUtf8Bytes(file).Length;
        var taken = new List<MatchPair>();
        foreach (var pair in pairs.Take(MatchPairs.MaxPairs))
        {
            bytes += JsonSerializer.SerializeToUtf8Bytes(pair).Length + 1;
            if (bytes > MatchPairs.MaxFileBytes)
            {
                break;
            }

            taken.Add(pair);
        }

        listed = taken.Count;
        return BinaryData.FromBytes(JsonSerializer.SerializeToUtf8Bytes(file with { Pairs = taken }));
    }
}
