using System.Collections.Frozen;
using System.Text.Json.Serialization;

namespace Spaarke.Dataverse.Invariants;

/// <summary>What the owner-answers route is asked: who owns each row a load is about to write (<see cref="OwnerQuestion"/>). Ids, tables
/// and column names only.</summary>
public sealed record OwnerAnswersRequest
{
    /// <summary>The questions, 1 to <see cref="OwnerAnswersContract.MaxQuestions"/>, each with an id of its own.</summary>
    [JsonPropertyName("questions")]
    public required IReadOnlyList<OwnerAnswersQuestion> Questions { get; init; }
}

/// <summary>One question, as <see cref="OwnerQuestion"/> states it.</summary>
public sealed record OwnerAnswersQuestion
{
    /// <summary>The caller's id for the question, repeated in its answer.</summary>
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }

    /// <summary>The row's table: a key of <see cref="OwnershipLookups.ByTable"/>.</summary>
    [JsonPropertyName("table")]
    public required string Table { get; init; }

    /// <summary>The ownership parents the row names; empty when it names none.</summary>
    [JsonPropertyName("parents")]
    public required IReadOnlyList<OwnerAnswersQuestionParent> Parents { get; init; }

    /// <summary><see cref="OwnerQuestion.PairTypeId"/>.</summary>
    [JsonPropertyName("pairTypeId")]
    public Guid? PairTypeId { get; init; }

    /// <summary><see cref="OwnerQuestion.PairRecordId"/>.</summary>
    [JsonPropertyName("pairRecordId")]
    public Guid? PairRecordId { get; init; }

    /// <summary><see cref="OwnerQuestion.ActingUserId"/>.</summary>
    [JsonPropertyName("actingUserId")]
    public Guid? ActingUserId { get; init; }
}

/// <summary>One lookup of the row. The table it names is <see cref="OwnershipLookups"/>', never the caller's.</summary>
public sealed record OwnerAnswersQuestionParent
{
    /// <summary>The lookup column.</summary>
    [JsonPropertyName("column")]
    public required string Column { get; init; }

    /// <summary>The record it names.</summary>
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }
}

/// <summary>What the owner-answers route answers.</summary>
/// <param name="BatchStatus">The batch's status as read before the answers: <see cref="OwnerAnswersContract.StagedStatus"/> or
/// <see cref="OwnerAnswersContract.LoadingStatus"/>.</param>
/// <param name="Answers">One answer per question, in the order asked.</param>
/// <param name="ConferringColumns">Per table asked about, the columns that give somebody access, by name: the canonical list
/// (<see cref="RecordColumnSets.AccessConferringColumns"/>) and the one this environment is set up with, together. An empty list is an
/// answer. Left out when it could not be read. Read it with <see cref="OwnerAnswersContract.ReadConferringColumns"/>.</param>
/// <param name="FallbackTeam">The team chosen for the batch, while it is Staged and the team may own its rows. Left out while the batch is
/// Loading, when none is chosen, when the team may not own rows, and when that could not be told; the answers say which rows a team owns either
/// way. Read it with <see cref="OwnerAnswersContract.ReadFallbackTeam"/>.</param>
public sealed record OwnerAnswersResponse(
    [property: JsonPropertyName("batchStatus")] string? BatchStatus,
    [property: JsonPropertyName("answers")] IReadOnlyList<OwnerAnswerItem>? Answers,
    [property: JsonPropertyName("conferringColumns"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, IReadOnlyList<string>>? ConferringColumns = null,
    [property: JsonPropertyName("fallbackTeam"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    OwnerAnswersFallbackTeam? FallbackTeam = null);

/// <summary>The team that owns the rows of a batch which nothing else gives an owner, for the person who approves the batch.</summary>
/// <param name="Id">The team.</param>
/// <param name="Name">Its name.</param>
/// <param name="EnabledPeople">How many enabled people are in it. Left out: not known, which is not zero.</param>
/// <remarks><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="OwnerAnswerItem"/>, which holds a team's id. Extension: it
/// is about one row, and the team is the batch's. Cost of doing nothing: an approver could not see who gets the rows, or that nobody
/// would.</remarks>
public sealed record OwnerAnswersFallbackTeam(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("enabledPeople"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EnabledPeople)
{
    /// <summary>The id only: no log names a team.</summary>
    public override string ToString() => $"{nameof(OwnerAnswersFallbackTeam)} {{ {nameof(Id)} = {Id} }}";
}

/// <summary>One answer.</summary>
/// <param name="Id">The question's id.</param>
/// <param name="State"><see cref="OwnerAnswersContract.OwnedState"/>, <see cref="OwnerAnswersContract.OwnedByFallbackState"/>,
/// <see cref="OwnerAnswersContract.SecureState"/> or <see cref="OwnerAnswersContract.RefusedState"/>.</param>
/// <param name="TeamId">The team, on an owned answer and one given by the fallback team only.</param>
/// <param name="Code">Why, on a refused answer only.</param>
/// <param name="Parents">The ownership parents the row ends with; empty on a refusal and on an answer given by the fallback team.</param>
/// <param name="Reason">Why the fallback team owns the row, on such an answer only:
/// <see cref="OwnerAnswersContract.NoOwnerSourceReason"/> or <see cref="OwnerAnswersContract.ActingUserRefusedReason"/>.</param>
public sealed record OwnerAnswerItem(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("teamId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? TeamId,
    [property: JsonPropertyName("code"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code,
    [property: JsonPropertyName("parents")] IReadOnlyList<OwnerAnswerParent>? Parents,
    [property: JsonPropertyName("reason"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);

/// <summary>One ownership parent the row ends with.</summary>
/// <param name="Table">Its table.</param>
/// <param name="Id">Its id.</param>
public sealed record OwnerAnswerParent(
    [property: JsonPropertyName("table")] string? Table, [property: JsonPropertyName("id")] Guid Id);

/// <summary>What an answer is read for.</summary>
public enum OwnerAnswerUse
{
    /// <summary>To write rows from. The default: only an answer given while the batch loads counts.</summary>
    Write,

    /// <summary>To count and list rows before the approval. Nothing is written from it.</summary>
    Preview,
}

/// <summary>
/// The owner-answers route's words, and the one reading of its response into <see cref="OwnerAnswer"/> (data-onboarding task 015 slice
/// 4e-2), shared by the BFF, which answers, and the import job, which asks.
/// </summary>
/// <remarks>
/// <para><b>The loader rule.</b> The route also answers while a batch is Staged, so its rows can be counted before the approval. An
/// answer that was not given while the batch loads is never written from: read for <see cref="OwnerAnswerUse.Write"/>, it is
/// <see cref="OwnerAnswer.Undecided"/>. So is anything the response does not say plainly, and a refusal with
/// <see cref="FaultCode"/>: the row is asked about again, not corrected.</para>
/// <para><b>The fallback team's answer has a state of its own</b> (<see cref="OwnedByFallbackState"/>). A reader that does not know a state
/// reads it as undecided, so a job that knows nothing of the fallback team writes nothing from it. That is why it is no member
/// beside <see cref="OwnedState"/>.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="OwnerAnswer"/>. Extension: it is a fact and has no wire
/// form. Cost of doing nothing: the job would read the response by rules of its own and could write from a preview.</para>
/// </remarks>
public static class OwnerAnswersContract
{
    /// <summary>The most questions one call may ask.</summary>
    public const int MaxQuestions = 200;

    /// <summary>The batch was Staged when it was read.</summary>
    public const string StagedStatus = "staged";

    /// <summary>The batch was Loading when it was read.</summary>
    public const string LoadingStatus = "loading";

    /// <summary><see cref="OwnerAnswerState.Owned"/>.</summary>
    public const string OwnedState = "owned";

    /// <summary><see cref="OwnerAnswerState.Owned"/>, by the batch's fallback team (<see cref="OwnerAnswer.FallbackReason"/>).</summary>
    public const string OwnedByFallbackState = "owned_by_fallback";

    /// <summary><see cref="OwnerFallbackReason.NoOwnerSource"/>.</summary>
    public const string NoOwnerSourceReason = "no_owner_source";

    /// <summary><see cref="OwnerFallbackReason.ActingUserRefused"/>.</summary>
    public const string ActingUserRefusedReason = "acting_user_refused";

    /// <summary><see cref="OwnerAnswerState.Secure"/>.</summary>
    public const string SecureState = "secure";

    /// <summary><see cref="OwnerAnswerState.Refused"/>.</summary>
    public const string RefusedState = "refused";

    /// <summary>The code of a refusal that says nothing about the row: something its question reads could not be read. Ask it again.</summary>
    public const string FaultCode = "onboarding.owner_answers.unavailable";

    /// <summary>The code of a refusal because the acting user, who alone would decide the owner, may not act.</summary>
    public const string ActingUserRefusedCode = "onboarding.owner_answers.acting_user_refused";

    /// <summary>
    /// The answer to every id of <paramref name="asked"/>, for <paramref name="use"/>. Undecided: no response, a batch status that does
    /// not allow the use, no answer or more than one for the id, a state this contract does not name, an owned answer without a team or
    /// with a code, a refusal without a code or with <see cref="FaultCode"/>, a Secure answer that names a team, parents that are
    /// not all named, an answer by the fallback team with a parent or without a reason this contract names, and a reason on any other
    /// answer.
    /// </summary>
    public static IReadOnlyDictionary<Guid, OwnerAnswer> Read(
        OwnerAnswersResponse? response, IEnumerable<Guid> asked, OwnerAnswerUse use)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var answers = (IsUsable(response?.BatchStatus, use) ? response!.Answers ?? [] : []).Where(a => a is not null).ToLookup(a => a.Id);
        return asked.Distinct().ToDictionary(
            id => id, id => answers[id].Take(2).ToList() is [var only] ? Read(only) : OwnerAnswer.Undecided);
    }

    /// <summary>
    /// The access-conferring columns of <paramref name="table"/>, for <paramref name="use"/>: what a <see cref="MappingPlan"/> is given.
    /// Empty is an answer. Null is "not known": no response, a batch status that does not allow the use, no list, a list that does not
    /// name the table or names it twice, and a list with a column that has no name.
    /// </summary>
    public static IReadOnlySet<string>? ReadConferringColumns(OwnerAnswersResponse? response, string table, OwnerAnswerUse use)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var named = (IsUsable(response?.BatchStatus, use) ? response!.ConferringColumns : null)?
            .Where(t => string.Equals(t.Key, table, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return named is [{ Value: { } columns }] && !columns.Any(string.IsNullOrWhiteSpace)
            ? columns.Select(c => c.Trim()).ToFrozenSet(StringComparer.OrdinalIgnoreCase)
            : null;
    }

    /// <summary>
    /// The batch's fallback team, for <paramref name="use"/>. Null: no response, a batch status that does not allow the use, no team, or
    /// one without an id or a name, or with a count below zero. A team whose <see cref="OwnerAnswersFallbackTeam.EnabledPeople"/> is null
    /// is an answer: how many people are in it is not known.
    /// </summary>
    public static OwnerAnswersFallbackTeam? ReadFallbackTeam(OwnerAnswersResponse? response, OwnerAnswerUse use) =>
        IsUsable(response?.BatchStatus, use)
        && response!.FallbackTeam is { EnabledPeople: null or >= 0 } team
        && team.Id != Guid.Empty
        && !string.IsNullOrWhiteSpace(team.Name)
            ? team
            : null;

    /// <summary>Whether answers given under <paramref name="batchStatus"/> count for <paramref name="use"/>. <see cref="PersonAnswersContract"/>
    /// asks it too.</summary>
    internal static bool IsUsable(string? batchStatus, OwnerAnswerUse use) =>
        batchStatus == LoadingStatus || (use == OwnerAnswerUse.Preview && batchStatus == StagedStatus);

    private static OwnerAnswer Read(OwnerAnswerItem answer)
    {
        if (answer.Parents is null || answer.Parents.Any(p => p is null || string.IsNullOrWhiteSpace(p.Table) || p.Id == Guid.Empty))
        {
            return OwnerAnswer.Undecided;
        }

        var parents = answer.Parents.Select(p => (p.Table!, p.Id));
        return answer switch
        {
            { State: OwnedState, TeamId: { } team, Code: null, Reason: null } when team != Guid.Empty => OwnerAnswer.Owned(team, parents),
            { State: OwnedByFallbackState, TeamId: { } team, Code: null, Parents.Count: 0 }
                when team != Guid.Empty && FallbackReasonOf(answer.Reason) is { } reason => OwnerAnswer.OwnedByFallback(team, reason),
            { State: SecureState, TeamId: null, Code: null, Reason: null } => OwnerAnswer.Secure(parents),
            { State: RefusedState, Code: FaultCode } => OwnerAnswer.Undecided,
            { State: RefusedState, TeamId: null, Code: { } code, Reason: null } when !string.IsNullOrWhiteSpace(code) => OwnerAnswer.Refused(code, parents),
            _ => OwnerAnswer.Undecided,
        };
    }

    private static OwnerFallbackReason? FallbackReasonOf(string? reason) => reason switch
    {
        NoOwnerSourceReason => OwnerFallbackReason.NoOwnerSource,
        ActingUserRefusedReason => OwnerFallbackReason.ActingUserRefused,
        _ => null,
    };
}
