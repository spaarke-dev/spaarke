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
public sealed record OwnerAnswersResponse(
    [property: JsonPropertyName("batchStatus")] string? BatchStatus,
    [property: JsonPropertyName("answers")] IReadOnlyList<OwnerAnswerItem>? Answers,
    [property: JsonPropertyName("conferringColumns"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, IReadOnlyList<string>>? ConferringColumns = null);

/// <summary>One answer.</summary>
/// <param name="Id">The question's id.</param>
/// <param name="State"><see cref="OwnerAnswersContract.OwnedState"/>, <see cref="OwnerAnswersContract.SecureState"/> or
/// <see cref="OwnerAnswersContract.RefusedState"/>.</param>
/// <param name="TeamId">The team, on an owned answer only.</param>
/// <param name="Code">Why, on a refused answer only.</param>
/// <param name="Parents">The ownership parents the row ends with; empty on a refusal.</param>
public sealed record OwnerAnswerItem(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("teamId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? TeamId,
    [property: JsonPropertyName("code"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code,
    [property: JsonPropertyName("parents")] IReadOnlyList<OwnerAnswerParent>? Parents);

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

    /// <summary><see cref="OwnerAnswerState.Secure"/>.</summary>
    public const string SecureState = "secure";

    /// <summary><see cref="OwnerAnswerState.Refused"/>.</summary>
    public const string RefusedState = "refused";

    /// <summary>The code of a refusal that says nothing about the row: something its question reads could not be read. Ask it again.</summary>
    public const string FaultCode = "onboarding.owner_answers.unavailable";

    /// <summary>
    /// The answer to every id of <paramref name="asked"/>, for <paramref name="use"/>. Undecided: no response, a batch status that does
    /// not allow the use, no answer or more than one for the id, a state this contract does not name, an owned answer without a team or
    /// with a code, a refusal without a code or with <see cref="FaultCode"/>, a Secure answer that names a team, and parents that are
    /// not all named.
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
            { State: OwnedState, TeamId: { } team, Code: null } when team != Guid.Empty => OwnerAnswer.Owned(team, parents),
            { State: SecureState, TeamId: null, Code: null } => OwnerAnswer.Secure(parents),
            { State: RefusedState, Code: FaultCode } => OwnerAnswer.Undecided,
            { State: RefusedState, TeamId: null, Code: { } code } when !string.IsNullOrWhiteSpace(code) => OwnerAnswer.Refused(code, parents),
            _ => OwnerAnswer.Undecided,
        };
    }
}
