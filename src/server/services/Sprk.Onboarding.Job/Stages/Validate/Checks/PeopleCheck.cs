using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>people</c>: who the loaded rows name in the columns that give somebody access, as the person-answers route answers now.
/// Per column it counts the rows that name a user's contact, another contact or a record of another table, and what became of each contact.
/// A linked or an inactive contact rejects its row. Dropped and skipped rows are not asked about and not counted.
/// </summary>
/// <remarks>
/// <para><b>What blocks:</b> an answer that was not given, also about a contact that only a dedupe key ties to a record, whether or not a
/// person confirmed the match; a users-map entry that now gives another person than the map stage staged; a
/// <c>matchOn</c> rule on such a column; a value there that no descriptor makes a lookup. The columns are those the owner-answers route
/// names; a table without them reads "not known", and the section of that route blocks.</para>
/// <para>Two passes over a table, after one over all of them for the questions. Held are the distinct questions and their answers.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="UnresolvedUsersCheck"/>, about the users map. Extension: it
/// reads no row. Cost of doing nothing: an approval does not say who the load gives access to.</para>
/// </remarks>
internal sealed class PeopleCheck(
    KeyIndexes indexes, DedupeDecisions decisions, ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors,
    PersonAnswersClient people, IOptions<ValidationOptions> options, ILogger<PeopleCheck> logger) : IValidationCheck
{
    /// <summary>The cause of a contact that only a dedupe key ties to a record: nothing answers yet for that record.</summary>
    internal const string CauseTiedByKey = "tied-by-key";

    public string SectionName => RequiredChecks.People;

    /// <exception cref="StageRefusedException">There are more questions than calls allowed, or the mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
        var decided = await decisions.OfAsync(context, ct).ConfigureAwait(false);
        var keys = new ParentKeys(context, descriptors);
        var users = new Users(context.Definition.Users);
        var tables = new JsonObject();
        var judged = context.Tables.Where(table => OwnershipLookups.ByTable.ContainsKey(table) && context.ConferringColumns.ContainsKey(table))
            .ToDictionary(table => table, table => ColumnsOf(context, table), StringComparer.Ordinal);

        var questions = new HashSet<PersonQuestion>();
        var most = options.Value.MaxAnswerCalls * PersonAnswersContract.MaxEntries;
        foreach (var (table, columns) in judged.Where(table => table.Value.Count > 0))
        {
            var number = index.FirstOf(table);
            await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
            {
                if (decided.Gone[number++])
                {
                    continue;
                }

                foreach (var (column, isMatched) in columns)
                {
                    if (Read(index, decided, keys, users, table, column, isMatched, row.Values) is { } named)
                    {
                        questions.UnionWith(new[] { named.Question, named.EntryQuestion }.OfType<PersonQuestion>());
                    }
                }

                if (questions.Count > most)
                {
                    throw TooMany(context, most);
                }
            }
        }

        var answers = await AskAsync(context, questions, ct).ConfigureAwait(false);
        var codes = new SortedSet<string>(StringComparer.Ordinal);
        var causes = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in context.Tables)
        {
            if (!OwnershipLookups.ByTable.ContainsKey(table))
            {
                tables[table] = new JsonObject { ["state"] = "not asked" };
                continue;
            }

            if (!judged.TryGetValue(table, out var columns))
            {
                tables[table] = "not known";
                continue;
            }

            var counts = new FindingCounts(index.RowsOf(table));
            var tallies = columns.Where(column => column.IsMatched).ToDictionary(column => column.Column, _ => new Tally(), StringComparer.Ordinal);
            if (tallies.Count > 0)
            {
                codes.Add(StageCodes.AccessColumnMatched);
            }

            var number = index.FirstOf(table);
            if (columns.Count > 0)
            {
                await foreach (var row in rows.ReadAsync(context.BatchId, context.Mapping, table, ct).ConfigureAwait(false))
                {
                    counts.NextRow();
                    if (decided.Gone[number++])
                    {
                        continue;
                    }

                    foreach (var (column, isMatched) in columns)
                    {
                        if (Read(index, decided, keys, users, table, column, isMatched, row.Values) is not { } named)
                        {
                            continue;
                        }

                        if (!tallies.TryGetValue(column, out var tally))
                        {
                            tallies[column] = tally = new Tally();
                        }

                        var refused = Judge(named, answers, decided, tally, codes, causes);
                        if (named.Kind == NamedKind.Unreadable)
                        {
                            await RejectAsync(column, StageCodes.AccessColumnUnreadable, $"{column}: this value names no record of a lookup.")
                                .ConfigureAwait(false);
                        }
                        else if (refused is { } code)
                        {
                            var hint = code == PersonAnswersContract.ContactLinked ? " Name the user in the users map." : string.Empty;
                            await RejectAsync(column, StageCodes.PersonRefused, $"{column}: {UserCodes.Reason(code)} ({code}){hint}")
                                .ConfigureAwait(false);
                        }
                    }

                    ValueTask RejectAsync(string column, string code, string reason)
                    {
                        counts.Reject(column, code);
                        return report(new RowFinding(table, row.Position, TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId)),
                            RowFindingSeverity.Rejected, code, reason));
                    }
                }
            }

            var content = counts.ToJson();
            content["columns"] = new JsonObject(tallies.OrderBy(tally => tally.Key, StringComparer.Ordinal)
                .Select(tally => KeyValuePair.Create(tally.Key, (JsonNode?)tally.Value.ToJson())));
            tables[table] = content;
        }

        return new ValidationCheckResult(
            new JsonObject
            {
                ["countsRejectedRows"] = true,
                ["codes"] = new JsonArray([.. codes.Select(code => (JsonNode)code)]),
                ["causes"] = Members(causes),
                ["tables"] = tables,
            },
            Blocks: codes.Count > 0);
    }

    /// <summary>The access-giving columns of a table in ordinal order, each with whether the mapping fills it by <c>matchOn</c>.</summary>
    private static List<(string Column, bool IsMatched)> ColumnsOf(ValidationContext context, string table)
    {
        var definition = context.Definition;
        var matched = definition.Relationships
            .Where(relationship => relationship.MatchOn is not null
                && definition.Entities.Any(entity => entity.Name == relationship.Entity && entity.Table == table))
            .Select(relationship => relationship.Lookup)
            .ToHashSet(StringComparer.Ordinal);
        return [.. context.ConferringColumns[table].Select(column => column.ToLowerInvariant()).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).Select(column => (column, matched.Contains(column)))];
    }

    /// <summary>Whom the column of one loaded row names, or null when it is empty there.</summary>
    private NamedPerson? Read(
        KeyIndex index, DedupeResult decided, ParentKeys keys, Users users, string table, string column, bool isMatched,
        IReadOnlyDictionary<string, object?> row)
    {
        if (TransformValues.Trimmed(row.GetValueOrDefault(column)) is not { } value)
        {
            return null;
        }

        if (isMatched)
        {
            return new(NamedKind.Matched);
        }

        var lookup = descriptors.Find(table)!.ParentLookups.FirstOrDefault(lookup => lookup.Column == column);
        if (lookup is null)
        {
            return new(NamedKind.Unreadable);
        }

        if (descriptors.Find(lookup.TargetTable) is not { HoldsPeople: true })
        {
            return new(NamedKind.OtherTable);
        }

        // Only an id that the users map gave is a user; a key that user_ref gave names a contact as any parent key does.
        if (row.GetValueOrDefault(MappedRowMembers.UserKind(column)) as string == MappedRowMembers.ContactKind)
        {
            // The id of a contact, which the users map gave: ask what gave it.
            return users.Entry(TransformValues.Trimmed(row.GetValueOrDefault(MappedRowMembers.User(column)))) is { } entry
                && users.ValueQuestion(entry) is { } asked && Guid.TryParse(value, out var staged)
                ? new(NamedKind.Contact, IsUser: true, asked, users.DepartedQuestion(entry), staged)
                : new(NamedKind.Changed, IsUser: true);
        }

        var parent = keys.Of(table, row).First(parent => parent.Lookup.Column == column);
        var (named, count) = index.Find(parent.Column, parent.Key);
        var key = count == 1 && decided.Survivors.TryGetValue(named, out var survivor) ? survivor.SourceId : parent.Key;
        if (count > 1 || SourceKey.ValidateSourceId(key) is not null)
        {
            return new(NamedKind.Unknown);
        }

        return new(NamedKind.Contact, Question: PersonQuestion.Contact(key),
            BatchRow: count == 1 ? decided.StandingFor(named) : -1,
            HasNoRecord: records.Find(parent.Column, parent.Key) is { Count: not 1 });
    }

    /// <summary>Counts one named person, and gives the route's code when it refuses the row.</summary>
    private static string? Judge(
        NamedPerson named, IReadOnlyDictionary<PersonQuestion, PersonAnswer> answers, DedupeResult decided, Tally tally,
        SortedSet<string> codes, SortedDictionary<string, long> causes)
    {
        tally.Rows++;
        switch (named.Kind)
        {
            case NamedKind.Matched:
                tally.Matched++;
                return null;
            case NamedKind.Unreadable:
                tally.Unreadable++;
                codes.Add(StageCodes.AccessColumnUnreadable);
                return null;
            case NamedKind.OtherTable:
                tally.OtherTables++;
                return null;
        }

        tally.Users += named.IsUser ? 1 : 0;
        tally.OtherContacts += named.IsUser ? 0 : 1;
        if (named.Kind == NamedKind.Unknown)
        {
            tally.ParentUnknown++;
            return null;
        }

        if (named.Kind == NamedKind.Changed)
        {
            Changed();
            return null;
        }

        var answer = answers[named.Question!.Value];
        var entry = named.EntryQuestion is { } departed ? answers[departed] : null;
        if (answer.State == PersonAnswerState.Undecided || entry?.State == PersonAnswerState.Undecided)
        {
            Undecided((answer.State == PersonAnswerState.Undecided ? answer : entry!).Cause ?? UserCodes.CauseUnknown);
        }
        else if (entry?.Code == PersonAnswersContract.ContactLinked)
        {
            Changed(); // the map stage would refuse the row now
        }
        else if (answer.State == PersonAnswerState.Resolved)
        {
            if (named.Staged is { } staged && answer.ContactId != staged)
            {
                Changed();
            }
            else
            {
                tally.ExternalAccessRemoved += answer.ExternalAccessRemoved == true ? 1 : 0;
                tally.ExternalAccessNotKnown += answer.ExternalAccessRemoved is null ? 1 : 0;
            }
        }
        else if (answer.Code != PersonAnswersContract.ContactNotFound || named.Staged is not null)
        {
            tally.Refused[answer.Code!] = tally.Refused.GetValueOrDefault(answer.Code!) + 1;
            return answer.Code;
        }
        else if (named.BatchRow >= 0)
        {
            var isTiedByKey = decided.Records.TryGetValue(named.BatchRow, out var record) && record.IsByKey;
            if (isTiedByKey)
            {
                tally.TiedByKey++;
                Undecided(CauseTiedByKey); // the question names a contact by its source key, which this record does not have
            }
            else
            {
                tally.CreatedByBatch++;
            }
        }
        else if (named.HasNoRecord)
        {
            tally.ParentUnknown++; // referential rejects the row
        }
        else
        {
            Undecided(PersonAnswersContract.CauseRecordIncomplete);
        }

        return null;

        void Changed()
        {
            tally.Changed++;
            codes.Add(StageCodes.PersonChanged);
        }

        void Undecided(string cause)
        {
            tally.Undecided++;
            causes[cause] = causes.GetValueOrDefault(cause) + 1;
            codes.Add(StageCodes.PersonUndecided);
        }
    }

    private async Task<IReadOnlyDictionary<PersonQuestion, PersonAnswer>> AskAsync(
        ValidationContext context, HashSet<PersonQuestion> questions, CancellationToken ct) =>
        questions.Count == 0
            ? new Dictionary<PersonQuestion, PersonAnswer>()
            : await people.AskAsync(context.BatchId, questions, OwnerAnswerUse.Preview, ct).ConfigureAwait(false);

    /// <summary>Said as soon as there are more than <paramref name="most"/> distinct questions: no call is made.</summary>
    private StageRefusedException TooMany(ValidationContext context, int most)
    {
        logger.LogError("Too many questions. BatchId={BatchId} Section={Section} Questions={Questions} Calls={Calls} Limit={Limit}",
            context.BatchId, SectionName, $"more than {most}", $"more than {options.Value.MaxAnswerCalls}", options.Value.MaxAnswerCalls);
        return new StageRefusedException(StageCodes.TooManyQuestions);
    }

    private static JsonObject Members(SortedDictionary<string, long> counts) =>
        new(counts.Select(count => KeyValuePair.Create(count.Key, (JsonNode?)count.Value)));

    private enum NamedKind
    {
        Matched,
        Unreadable,
        OtherTable,
        Unknown,
        Changed,
        Contact,
    }

    /// <param name="Kind">What the value is.</param>
    /// <param name="IsUser">Whether it is the contact of a user of the users map: its id is staged.</param>
    /// <param name="Question">What names the contact.</param>
    /// <param name="EntryQuestion">What the map stage asked besides, about the entry of a person who left.</param>
    /// <param name="Staged">The contact's id that the map stage staged, or null when it staged a key.</param>
    /// <param name="BatchRow">The row of the batch that is the contact, or -1.</param>
    /// <param name="HasNoRecord">Whether <c>referential</c> found no one record for the key.</param>
    private readonly record struct NamedPerson(
        NamedKind Kind, bool IsUser = false, PersonQuestion? Question = null, PersonQuestion? EntryQuestion = null, Guid? Staged = null,
        int BatchRow = -1, bool HasNoRecord = false);

    /// <summary>The users map, by name without regard to case, as the map stage reads it.</summary>
    private sealed class Users(UsersMap? map)
    {
        private readonly Dictionary<string, MappedUser> _entries = new(map?.Map ?? new Dictionary<string, MappedUser>(), StringComparer.OrdinalIgnoreCase);

        public MappedUser? Entry(string? name) => name is null ? null : _entries.GetValueOrDefault(name);

        /// <summary>What is asked for the contact id that the entry gives.</summary>
        public PersonQuestion? ValueQuestion(MappedUser entry) => UsersMapResolver.ValueQuestionOf(map!, entry);

        /// <summary>The entry's own question, when the contact id it gives is the placeholder's.</summary>
        public PersonQuestion? DepartedQuestion(MappedUser entry) =>
            ValueQuestion(entry) is { } value && UsersMapResolver.QuestionOf(entry) is { } own && own != value ? own : null;
    }

    /// <summary>The rows of one column by whom they name and what became of him.</summary>
    private sealed class Tally
    {
        public long Rows, Users, OtherContacts, OtherTables, CreatedByBatch, TiedByKey, ExternalAccessRemoved, ExternalAccessNotKnown;
        public long ParentUnknown, Changed, Undecided, Matched, Unreadable;

        public SortedDictionary<string, long> Refused { get; } = new(StringComparer.Ordinal);

        public JsonObject ToJson() => new()
        {
            ["rows"] = Rows,
            ["users"] = Users,
            ["otherContacts"] = OtherContacts,
            ["otherTables"] = OtherTables,
            ["createdByBatch"] = CreatedByBatch,
            ["tiedByKey"] = TiedByKey,
            ["externalAccessRemoved"] = ExternalAccessRemoved,
            ["externalAccessNotKnown"] = ExternalAccessNotKnown,
            ["parentUnknown"] = ParentUnknown,
            ["refused"] = Members(Refused),
            ["changed"] = Changed,
            ["undecided"] = Undecided,
            ["matched"] = Matched,
            ["unreadable"] = Unreadable,
        };
    }
}
