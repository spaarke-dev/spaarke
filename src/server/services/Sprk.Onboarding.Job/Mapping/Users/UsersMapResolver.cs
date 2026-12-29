using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>What a source user is for the rows of one run.</summary>
/// <param name="Value">What <c>user_ref</c> gives: a contact's id (<see cref="Guid"/>), or a contact's stored source key (text), which is
/// a parent key. Null with a <paramref name="Code"/>.</param>
/// <param name="Code">Why a row that names the user fails, or null.</param>
/// <param name="Creator">The user who may be the acting user of a record this source user created, or null.</param>
/// <param name="NoCreator">Why there is none, or null.</param>
/// <param name="ExternalAccessRemoved">Whether an administrator removed the external access of the contact that <paramref name="Value"/> names,
/// for the report; it refuses nothing. False for a contact that is not there yet. Null: not known, or there is no value.</param>
public sealed record UserOutcome(object? Value, string? Code, Guid? Creator, string? NoCreator, bool? ExternalAccessRemoved = null);

/// <summary>The acting user a record's creator gives: the user's id, or the reason there is none.</summary>
public sealed record CreatorAnswer(Guid? UserId, string? Reason);

/// <summary>
/// What each source user of a definition is in Spaarke, asked of the BFF for the whole map before a row is mapped (spec FR-10). The
/// rules about users and contacts are the BFF's (<see cref="PersonAnswersContract"/>); the job reads neither table for them.
/// </summary>
/// <remarks>Logs hold counts and codes only (NFR-07).</remarks>
public sealed class UsersMapResolver(PersonAnswersClient people, IStagingStore staging, ILogger<UsersMapResolver> logger)
{
    private Dictionary<string, UserOutcome>? _outcomes;

    /// <summary>Asks who the map's users are. A second call asks again and replaces every outcome.</summary>
    /// <param name="definition">The definition the batch pins; its source system is the batch's.</param>
    /// <param name="batchId">The batch.</param>
    /// <param name="runId">The stage run that asks: entries that were not told stand in staging under it.</param>
    /// <param name="use">What the outcomes are for: <see cref="OwnerAnswerUse.Write"/> takes only answers given while the batch loads.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The outcome of each source user of the map, by name without regard to case.</returns>
    /// <exception cref="StageRefusedException">The BFF could not tell every entry (<see cref="UserCodes.Undecided"/>). No outcome is kept, and
    /// the entries stand with their cause in staging, for the report: the cause says whether something is to be repaired before the stage
    /// runs again.</exception>
    public async Task<IReadOnlyDictionary<string, UserOutcome>> PrepareAsync(
        MappingDefinition definition, Guid batchId, Guid runId, OwnerAnswerUse use, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(definition);

        _outcomes = null;
        var outcomes = new Dictionary<string, UserOutcome>(StringComparer.OrdinalIgnoreCase);
        if (definition.Users is not { Map.Count: > 0 } users)
        {
            return _outcomes = outcomes;
        }

        var placeholder = users.Departed.PlaceholderUpn?.Trim();
        var questions = users.Map.Values.Select(QuestionOf).OfType<PersonQuestion>().ToList();
        if (placeholder is not null && users.Map.Values.Any(user => user.Kind == MappedUserKind.Departed))
        {
            questions.Add(PersonQuestion.User(placeholder));
        }

        var answers = await people.AskAsync(batchId, questions, use, ct).ConfigureAwait(false);
        var undecided = answers.Values.Where(answer => answer.State == PersonAnswerState.Undecided).Select(CauseOf).ToList();
        if (undecided.Count > 0)
        {
            var entries = users.Map.Select(user => (User: user.Key, Question: QuestionOf(user.Value)))
                .Append((User: UserCodes.PlaceholderEntry, Question: placeholder is null ? null : PersonQuestion.User(placeholder)))
                .Where(entry => entry.Question is { } question && answers.GetValueOrDefault(question) is { State: PersonAnswerState.Undecided })
                .Select(entry => (entry.User, CauseOf(answers[entry.Question!.Value])));
            await UserMapCounts.WriteUndecidedAsync(staging, batchId, runId, entries, ct).ConfigureAwait(false);
            logger.LogWarning("Users not resolved: {Undecided} of {Asked} undecided ({Code}): {Causes}. {Next}",
                undecided.Count, answers.Count, UserCodes.Undecided, CountsOf(undecided),
                undecided.TrueForAll(UserCodes.IsPassing)
                    ? "Run the stage again. If it comes back, the server's log names the read and its fault."
                    : undecided.TrueForAll(cause => UserCodes.IsPassing(cause) || cause == UserCodes.CauseUnknown)
                    ? "The server gave no usable answer: when a call failed, its log line above says why. Correct that before the stage runs again."
                    : "The report's section unresolvedUsers names what to repair before the stage runs again.");
            throw new StageRefusedException(UserCodes.Undecided);
        }

        foreach (var (name, user) in users.Map)
        {
            var answer = QuestionOf(user) is { } question ? answers[question] : null;
            outcomes[name] = user.Kind switch
            {
                MappedUserKind.SystemUser => Account(answer!, isPlaceholder: IsPlaceholder(user.Key!.Trim())),
                MappedUserKind.Contact => Contact(user.Key!, answer!, UserCodes.CreatorContact),
                _ => Departed(user.Key, answer),
            };
        }

        logger.LogInformation("Users resolved: {UserCount} source user(s); not usable: {Codes}.",
            outcomes.Count, CountsOf(outcomes.Values.Select(outcome => outcome.Code).OfType<string>()));
        return _outcomes = outcomes;

        static string CauseOf(PersonAnswer answer) => answer.Cause ?? UserCodes.CauseUnknown;

        static string CountsOf(IEnumerable<string> codes) => string.Join(", ", codes.GroupBy(code => code, StringComparer.Ordinal)
            .OrderBy(code => code.Key, StringComparer.Ordinal).Select(code => $"{code.Key}={code.Count()}"));

        bool IsPlaceholder(string upn) => string.Equals(upn, placeholder, StringComparison.OrdinalIgnoreCase);

        // A person who left: the departed policy says which contact stands for them, and the person is no acting user.
        UserOutcome Departed(string? key, PersonAnswer? answer)
        {
            if (placeholder is null)
            {
                return Contact(key!, answer!, UserCodes.CreatorDeparted); // the loader asks for the key under this policy
            }

            // The placeholder stands for the person, but not for one who still has an enabled user.
            if (answer?.Code == PersonAnswersContract.ContactLinked)
            {
                return new(null, answer.Code, null, UserCodes.CreatorDeparted);
            }

            var account = answers[PersonQuestion.User(placeholder)];
            return new(account.ContactId, account.Code, null, UserCodes.CreatorDeparted, account.ExternalAccessRemoved);
        }

        // A user by user principal name. The contact matters for a person field only, not for the question who created a record. An owner
        // is never guessed from the placeholder.
        static UserOutcome Account(PersonAnswer answer, bool isPlaceholder) => new(
            answer.ContactId, answer.Code, isPlaceholder ? null : answer.UserId,
            isPlaceholder ? UserCodes.CreatorPlaceholder : answer.UserId is null ? answer.Code : null, answer.ExternalAccessRemoved);

        // The row gets the key, a parent key: the batch may still create the contact, so one that is not there yet is no error of the map.
        static UserOutcome Contact(string key, PersonAnswer answer, string noCreator) => answer.Code switch
        {
            null => new(key, null, null, noCreator, answer.ExternalAccessRemoved),
            PersonAnswersContract.ContactNotFound => new(key, null, null, noCreator, ExternalAccessRemoved: false),
            var code => new(null, code, null, noCreator),
        };
    }

    /// <summary>The acting user for a record whose creator column holds <paramref name="sourceValue"/>.</summary>
    /// <exception cref="InvalidOperationException"><see cref="PrepareAsync"/> has not told the users.</exception>
    public CreatorAnswer CreatorOf(object? sourceValue)
    {
        var outcomes = Prepared();
        if (TransformValues.Trimmed(sourceValue) is not { } user)
        {
            return new(null, UserCodes.CreatorBlank);
        }

        return outcomes.TryGetValue(user, out var outcome) ? new(outcome.Creator, outcome.NoCreator) : new(null, UserCodes.Unmapped);
    }

    /// <summary>The outcome of the source user <paramref name="name"/>, or null when the map has no entry for it.</summary>
    /// <exception cref="InvalidOperationException"><see cref="PrepareAsync"/> has not told the users.</exception>
    internal UserOutcome? Find(string name) => Prepared().GetValueOrDefault(name);

    private Dictionary<string, UserOutcome> Prepared() =>
        _outcomes ?? throw new InvalidOperationException("The users map is used before its users were asked for.");

    /// <summary>What is asked about the contact whose id <c>user_ref</c> gives for an entry: under a placeholder the placeholder stands for
    /// a person who left.</summary>
    internal static PersonQuestion? ValueQuestionOf(UsersMap users, MappedUser user) =>
        user.Kind == MappedUserKind.Departed && users.Departed.PlaceholderUpn?.Trim() is { } placeholder
            ? PersonQuestion.User(placeholder)
            : QuestionOf(user);

    /// <summary>What is asked for an entry, or null for a departed person without a key.</summary>
    internal static PersonQuestion? QuestionOf(MappedUser user) => user switch
    {
        { Kind: MappedUserKind.SystemUser } => PersonQuestion.User(user.Key!.Trim()),
        { Key: { } key } => PersonQuestion.Contact(key),
        _ => null,
    };
}
