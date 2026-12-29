using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>owners</c>: per table who the loaded rows would belong to, as the owner-answers route answers now. A row whose owner the
/// route refuses, or whose ownership columns cannot be read, is rejected; an answer that was not given blocks. Dropped and skipped rows are
/// not asked about and not counted.
/// </summary>
/// <remarks>
/// <para><b>Who is asked.</b> A row whose parents all have a record in Dataverse, or that names none. A row under a row of the batch is
/// counted by the outcome of the top row it hangs from; its own owner is decided at the load. So is that of a message in a thread.</para>
/// <para>Two passes over a table, after one over all of them for the questions. Held are the distinct questions, their answers, 4 bytes per
/// row of the batch, and 8 bytes for each batch parent of a row that has more than one.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="OwnerStep"/>, which asks about rows that name nothing.
/// Extension: it reads no row. Cost of doing nothing: an approval rests on owners nobody has seen.</para>
/// </remarks>
internal sealed class OwnerPreviewCheck(
    KeyIndexes indexes, DedupeDecisions decisions, ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors,
    OwnerAnswersClient owners, IOptions<ValidationOptions> options, ILogger<OwnerPreviewCheck> logger) : IValidationCheck
{
    /// <summary>The creator code of a row whose entity maps no creator column.</summary>
    internal const string CreatorNotMapped = "creator-not-mapped";

    // What the one number per row holds: the number of its batch parent, or one of these. FirstAnswer and below name a question.
    private const int ParentUnknown = -1;
    private const int ExistingRecord = -2;
    private const int InThread = -3;
    private const int Unreadable = -4;
    private const int SeveralParents = -5;
    private const int Circle = -6;
    private const int ManyParents = -7;
    private const int FirstAnswer = -8;

    public string SectionName => RequiredChecks.Owners;

    /// <exception cref="StageRefusedException">There are more questions than calls allowed, a response differs from the first one of the
    /// run, or the mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
        var decided = await decisions.OfAsync(context, ct).ConfigureAwait(false);
        var keys = new ParentKeys(context, descriptors);
        var links = new int[index.Rows];
        var parents = new List<(int Row, int Parent)>(); // in row order
        var questions = new Dictionary<OwnerQuestion, int>();
        foreach (var table in context.Tables.Where(OwnershipLookups.ByTable.ContainsKey))
        {
            var number = index.FirstOf(table);
            await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
            {
                var at = number++;
                if (decided.Gone[at])
                {
                    continue;
                }

                var reading = Read(index, decided, keys, table, at, row.Values);
                if (reading.Question is { } question)
                {
                    if (!questions.TryGetValue(question, out var asked))
                    {
                        questions[question] = asked = questions.Count;
                    }

                    links[at] = FirstAnswer - asked;
                }
                else if (reading.BatchParents is { } above)
                {
                    links[at] = above.Count == 1 ? above.Min : ManyParents;
                    if (above.Count > 1)
                    {
                        parents.AddRange(above.Select(parent => (at, parent)));
                    }
                }
                else
                {
                    links[at] = reading.Outcome;
                }
            }
        }

        var answers = await AskAsync(context, questions, ct).ConfigureAwait(false);
        var tables = new JsonObject();
        long undecided = 0;
        foreach (var table in context.Tables)
        {
            if (!OwnershipLookups.ByTable.ContainsKey(table))
            {
                tables[table] = new JsonObject { ["state"] = "not asked" };
                continue;
            }

            var counts = new FindingCounts(index.RowsOf(table));
            var own = new Tally();
            var under = new Tally();
            long several = 0, circle = 0;
            var noActingUser = new SortedDictionary<string, long>(StringComparer.Ordinal);
            var number = index.FirstOf(table);
            await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
            {
                var at = number++;
                counts.NextRow();
                if (decided.Gone[at])
                {
                    continue;
                }

                var isUnder = IsChild(links[at]);
                if (isUnder)
                {
                    Resolve(links, parents, at);
                    isUnder = IsChild(links[at]);
                }

                var outcome = isUnder ? links[links[at]] : links[at];
                if (outcome is SeveralParents or Circle)
                {
                    several += outcome == SeveralParents ? 1 : 0;
                    circle += outcome == Circle ? 1 : 0;
                    continue;
                }

                var answer = outcome <= FirstAnswer ? answers[FirstAnswer - outcome] : default;
                (isUnder ? under : own).Add(outcome, answer);
                undecided += outcome <= FirstAnswer && answer.State == OwnerAnswerState.Undecided ? 1 : 0;
                if (isUnder || outcome == ExistingRecord)
                {
                    continue;
                }

                var reading = Read(index, decided, keys, table, at, row.Values);
                if (reading.NoActingUser is { } why)
                {
                    noActingUser[why] = noActingUser.GetValueOrDefault(why) + 1;
                }

                if (reading.Column is { } column)
                {
                    counts.Reject(column, StageCodes.OwnerUndecided);
                    await GiveAsync(StageCodes.OwnerUndecided, $"{column}: the owner cannot be told from this value.").ConfigureAwait(false);
                }
                else if (outcome <= FirstAnswer && answer.State == OwnerAnswerState.Refused)
                {
                    counts.Reject("owner", StageCodes.OwnerRefused); // of the row, not of a column of the files
                    await GiveAsync(StageCodes.OwnerRefused, $"Spaarke gives this row no owner ({answer.RefusalCode}).").ConfigureAwait(false);
                }

                ValueTask GiveAsync(string code, string reason) => report(new RowFinding(
                    table, row.Position, TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId)),
                    RowFindingSeverity.Rejected, code, reason));
            }

            var content = counts.ToJson();
            own.AddTo(content);
            var underParent = new JsonObject();
            under.AddTo(underParent);
            content["underBatchParent"] = underParent;
            content["severalParents"] = several;
            content["circle"] = circle;
            content["noActingUser"] = Members(noActingUser);
            tables[table] = content;
        }

        var codes = undecided > 0 ? new JsonArray((JsonNode)StageCodes.OwnerUndecided) : [];
        return new ValidationCheckResult(
            new JsonObject { ["countsRejectedRows"] = true, ["codes"] = codes, ["undecided"] = undecided, ["tables"] = tables }, Blocks: undecided > 0);
    }

    /// <summary>What one loaded row is: a question, a row under rows of the batch, or an outcome that asks nothing.</summary>
    private Reading Read(
        KeyIndex index, DedupeResult decided, ParentKeys keys, string table, int number, IReadOnlyDictionary<string, object?> row)
    {
        // An update never writes the owner.
        if (decided.Records.TryGetValue(number, out var held) && held.IsByKey)
        {
            return new(ExistingRecord);
        }

        var recorded = new List<OwnerQuestionParent>();
        var batch = new SortedSet<int>();
        var isUnknown = false;
        var named = keys.Of(table, row).ToList();
        foreach (var (column, target) in OwnershipLookups.ByTable[table])
        {
            if (TransformValues.Trimmed(row.GetValueOrDefault(column)) is null)
            {
                continue;
            }

            var found = named.FindIndex(parent => parent.Lookup.Column == column && parent.Lookup.TargetTable == target);
            if (found < 0)
            {
                return new(Unreadable, Column: column);
            }

            var parent = named[found];
            var parentRow = records.RowOf(index, decided, parent);
            if (parent.Column.IsSourceId && index.Find(parent.Column, parent.Key).Count > 1)
            {
                isUnknown = true;
            }
            else if (parentRow >= 0)
            {
                if (decided.Records.TryGetValue(parentRow, out var record))
                {
                    recorded.Add(new(column, target, record.Id));
                }
                else
                {
                    batch.Add(parentRow);
                }
            }
            else if (records.Find(parent.Column, parent.Key) is { Count: 1 } existing && existing.Record != Guid.Empty)
            {
                recorded.Add(new(column, target, existing.Record));
            }
            else
            {
                isUnknown = true;
            }
        }

        (Guid Type, Guid Record)? pair = null;
        if (RecordColumnSets.R1RegardingPairTables.Contains(table))
        {
            var pairType = TransformValues.Trimmed(row.GetValueOrDefault(RecordColumnSets.RegardingPairTypeColumn));
            var pairRecord = TransformValues.Trimmed(row.GetValueOrDefault(RecordColumnSets.RegardingPairIdColumn));
            if (pairType is not null || pairRecord is not null) // half a pair is not read as none
            {
                if (!Guid.TryParse(pairType, out var type) || !Guid.TryParse(pairRecord, out var id) || type == Guid.Empty || id == Guid.Empty)
                {
                    return new(Unreadable, Column: RecordColumnSets.RegardingPairTypeColumn);
                }

                pair = (type, id);
            }
        }

        if (RecordFilingLookups.ByTable.TryGetValue(table, out var filing)
            && filing.Any(lookup => lookup.Target == RecordFilingLookups.ThreadTable
                && TransformValues.Trimmed(row.GetValueOrDefault(lookup.Column)) is not null))
        {
            return new(InThread);
        }

        if (isUnknown)
        {
            return new(ParentUnknown);
        }

        if (batch.Count > 0)
        {
            return recorded.Count > 0 || pair is not null ? new(SeveralParents) : new(0, BatchParents: batch);
        }

        // As the load asks: the acting user only when no parent decides, and never for a person's row.
        var needsCreator = !descriptors.Find(table)!.HoldsPeople && recorded.All(parent => OwnershipLookups.IsSecureOnly(table, parent.Column));
        Guid? actingUser = needsCreator && Guid.TryParse(row.GetValueOrDefault(MappedRowMembers.CreatorId) as string, out var user) && user != Guid.Empty
            ? user
            : null;
        return new(
            0,
            Question: new OwnerQuestion(table, recorded, pair?.Type, pair?.Record, actingUser),
            NoActingUser: needsCreator && actingUser is null
                ? row.GetValueOrDefault(MappedRowMembers.CreatorCode) as string ?? CreatorNotMapped
                : null);
    }

    /// <summary>The answer to each question, at the number the question has.</summary>
    private async Task<OwnerAnswer[]> AskAsync(ValidationContext context, Dictionary<OwnerQuestion, int> questions, CancellationToken ct)
    {
        var calls = (questions.Count + OwnerAnswersContract.MaxQuestions - 1) / OwnerAnswersContract.MaxQuestions;
        if (calls > options.Value.MaxAnswerCalls)
        {
            logger.LogError("Too many questions. BatchId={BatchId} Section={Section} Questions={Questions} Calls={Calls} Limit={Limit}",
                context.BatchId, SectionName, questions.Count, calls, options.Value.MaxAnswerCalls);
            throw new StageRefusedException(StageCodes.TooManyQuestions);
        }

        var answers = new OwnerAnswer[questions.Count];
        foreach (var chunk in questions.Keys.Chunk(OwnerAnswersContract.MaxQuestions)) // one call each, so each response is compared
        {
            var result = await owners.AskWithBatchAsync(context.BatchId, chunk, OwnerAnswerUse.Preview, ct).ConfigureAwait(false);
            HoldToFirst(context.FirstOwnerAnswers, result);
            foreach (var question in chunk)
            {
                answers[questions[question]] = result.Answers[question];
            }
        }

        return answers;
    }

    /// <summary>A call without a response is compared with nothing: its questions are undecided, and that blocks.</summary>
    private static void HoldToFirst(OwnerAnswersResult? first, OwnerAnswersResult now)
    {
        if (first?.BatchStatus is null || now.BatchStatus is null)
        {
            return;
        }

        var isSame = now.BatchStatus == first.BatchStatus
            && now.FallbackTeam?.Id == first.FallbackTeam?.Id
            && now.FallbackTeam?.EnabledPeople == first.FallbackTeam?.EnabledPeople
            && now.ConferringColumns.All(table => first.ConferringColumns.GetValueOrDefault(table.Key) is { } before
                ? table.Value?.SetEquals(before) == true
                : table.Value is null);
        if (!isSame)
        {
            throw new StageRefusedException(ImportBatchStore.ChangedCode);
        }
    }

    private static bool IsChild(int link) => link is >= 0 or ManyParents;

    private static IEnumerable<int> ParentsOf(int[] links, List<(int Row, int Parent)> parents, int row)
    {
        if (links[row] >= 0)
        {
            yield return links[row];
            yield break;
        }

        for (var at = ~parents.BinarySearch((row, int.MinValue)); at < parents.Count && parents[at].Row == row; at++)
        {
            yield return parents[at].Parent;
        }
    }

    /// <summary>
    /// Replaces the link of <paramref name="start"/>, and of each row above it, by the number of the one top row it hangs from, or by
    /// <see cref="SeveralParents"/> or <see cref="Circle"/>. No recursion: a chain can be as long as a table.
    /// </summary>
    private static void Resolve(int[] links, List<(int Row, int Parent)> parents, int start)
    {
        var open = new HashSet<int>();
        var stack = new Stack<int>([start]);
        while (stack.TryPeek(out var row))
        {
            if (!IsChild(links[row]))
            {
                stack.Pop();
                continue;
            }

            if (open.Add(row))
            {
                foreach (var parent in ParentsOf(links, parents, row).Where(parent => IsChild(links[parent]) && !open.Contains(parent)))
                {
                    stack.Push(parent);
                }

                continue;
            }

            var tops = new HashSet<int>();
            var isCircle = false;
            foreach (var parent in ParentsOf(links, parents, row))
            {
                if (IsChild(links[parent]) && open.Contains(parent))
                {
                    isCircle = true; // a parent that is still open is below this row too
                    continue;
                }

                var top = IsChild(links[parent]) ? links[parent] : parent;
                isCircle |= links[top] == Circle;
                tops.Add(top);
            }

            links[row] = isCircle ? Circle : tops.Count > 1 ? SeveralParents : tops.Single();
            open.Remove(row);
            stack.Pop();
        }
    }

    private static JsonObject Members(SortedDictionary<string, long> counts) =>
        new(counts.Select(count => KeyValuePair.Create(count.Key, (JsonNode?)count.Value)));

    private readonly record struct Reading(
        int Outcome, OwnerQuestion? Question = null, SortedSet<int>? BatchParents = null, string? Column = null, string? NoActingUser = null);

    /// <summary>The rows of one table by what became of their owner.</summary>
    private sealed class Tally
    {
        private readonly SortedDictionary<string, long> _teams = new(StringComparer.Ordinal);
        private readonly SortedDictionary<string, long> _fallback = new(StringComparer.Ordinal);
        private readonly SortedDictionary<string, long> _refused = new(StringComparer.Ordinal);
        private long _secure, _undecided, _existingRecord, _parentUnknown, _decidedAtLoad, _unreadable;

        public void Add(int outcome, OwnerAnswer answer)
        {
            switch (outcome)
            {
                case ParentUnknown: _parentUnknown++; break;
                case ExistingRecord: _existingRecord++; break;
                case InThread: _decidedAtLoad++; break;
                case Unreadable: _unreadable++; break;
                default:
                    switch (answer.State)
                    {
                        case OwnerAnswerState.Owned when answer.FallbackReason is { } reason:
                            Count(_fallback, reason == OwnerFallbackReason.NoOwnerSource
                                ? OwnerAnswersContract.NoOwnerSourceReason
                                : OwnerAnswersContract.ActingUserRefusedReason);
                            break;
                        case OwnerAnswerState.Owned: Count(_teams, answer.TeamId.ToString("D")); break;
                        case OwnerAnswerState.Secure: _secure++; break;
                        case OwnerAnswerState.Refused: Count(_refused, answer.RefusalCode); break;
                        default: _undecided++; break;
                    }

                    break;
            }

            static void Count(SortedDictionary<string, long> counts, string key) => counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        public void AddTo(JsonObject content)
        {
            content["teams"] = Members(_teams);
            content["fallback"] = Members(_fallback);
            content["refused"] = Members(_refused);
            content["secure"] = _secure;
            content["undecided"] = _undecided;
            content["existingRecord"] = _existingRecord;
            content["parentUnknown"] = _parentUnknown;
            content["decidedAtLoad"] = _decidedAtLoad;
            content["unreadable"] = _unreadable;
        }
    }
}
