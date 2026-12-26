using System.Text.Json.Serialization;

namespace Spaarke.Dataverse.Invariants;

/// <summary>What the person-answers route is asked: who the entries of a users map are.</summary>
public sealed record PersonAnswersRequest
{
    /// <summary>The entries, 1 to <see cref="PersonAnswersContract.MaxEntries"/>, each with an id of its own.</summary>
    [JsonPropertyName("entries")]
    public required IReadOnlyList<PersonAnswersEntry> Entries { get; init; }
}

/// <summary>One entry: a user by <see cref="Upn"/>, or a contact by <see cref="SourceKey"/>, never both.</summary>
public sealed record PersonAnswersEntry
{
    /// <summary>The caller's id for the entry, repeated in its answer.</summary>
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }

    /// <summary>A user principal name.</summary>
    [JsonPropertyName("upn"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Upn { get; init; }

    /// <summary>A contact's stored source key. The source system is the batch's, read by the BFF.</summary>
    [JsonPropertyName("sourceKey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceKey { get; init; }

    /// <summary>The id only: what the entry names may be a person's name.</summary>
    public override string ToString() => $"{nameof(PersonAnswersEntry)} {{ {nameof(Id)} = {Id} }}";
}

/// <summary>What the person-answers route answers.</summary>
/// <param name="BatchStatus">The batch's status as read before the answers: <see cref="OwnerAnswersContract.StagedStatus"/> or
/// <see cref="OwnerAnswersContract.LoadingStatus"/>.</param>
/// <param name="Answers">One answer per entry, in the order asked.</param>
public sealed record PersonAnswersResponse(
    [property: JsonPropertyName("batchStatus")] string? BatchStatus,
    [property: JsonPropertyName("answers")] IReadOnlyList<PersonAnswerItem>? Answers);

/// <summary>One answer. It never holds a name or a user principal name.</summary>
/// <param name="Id">The entry's id.</param>
/// <param name="State"><see cref="PersonAnswersContract.ResolvedState"/>, <see cref="PersonAnswersContract.RefusedState"/> or
/// <see cref="PersonAnswersContract.UndecidedState"/>.</param>
/// <param name="ContactId">The person's contact, on a resolved answer only.</param>
/// <param name="UserId">The <c>systemuser</c>, on an answer about a user who may act: a resolved one, or one refused for his contact.</param>
/// <param name="Code">Why, on a refused answer only.</param>
public sealed record PersonAnswerItem(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("contactId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ContactId = null,
    [property: JsonPropertyName("userId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? UserId = null,
    [property: JsonPropertyName("code"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null);

/// <summary>How an entry was answered.</summary>
public enum PersonAnswerState
{
    /// <summary>Not told. The default: an answer nobody gave decides nothing.</summary>
    Undecided,

    /// <summary>The entry is one person, whose contact is <see cref="PersonAnswer.ContactId"/>.</summary>
    Resolved,

    /// <summary>The entry gives no contact, for the reason in <see cref="PersonAnswer.Code"/>.</summary>
    Refused,
}

/// <summary>One answer as <see cref="PersonAnswersContract.Read"/> reads it.</summary>
/// <param name="State">How it was answered.</param>
/// <param name="ContactId">The contact, when resolved.</param>
/// <param name="UserId">The <c>systemuser</c> of an entry by user principal name who may act, whether or not his contact can be used.</param>
/// <param name="Code">Why, when refused: a code of <see cref="PersonAnswersContract"/>.</param>
public sealed record PersonAnswer(PersonAnswerState State, Guid? ContactId = null, Guid? UserId = null, string? Code = null)
{
    /// <summary>Not told.</summary>
    public static PersonAnswer Undecided { get; } = new(PersonAnswerState.Undecided);
}

/// <summary>
/// The person-answers route's words, and the one reading of its response into <see cref="PersonAnswer"/> (data-onboarding task 035),
/// shared by the BFF, which answers, and the import job, which asks.
/// </summary>
/// <remarks>
/// <para><b>The use</b> is <see cref="OwnerAnswersContract"/>'s: read for <see cref="OwnerAnswerUse.Write"/>, only an answer given while the
/// batch loads counts.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="OwnerAnswersContract"/>. Extension: it answers for rows, and its
/// states name a team. Cost of doing nothing: the job would read the response by rules of its own and could name a wrong person.</para>
/// </remarks>
public static class PersonAnswersContract
{
    /// <summary>The most entries one call may ask about.</summary>
    public const int MaxEntries = 200;

    /// <summary>The longest user principal name that can be asked about.</summary>
    public const int MaxUpnLength = 256;

    /// <summary><see cref="PersonAnswerState.Resolved"/>.</summary>
    public const string ResolvedState = "resolved";

    /// <summary><see cref="PersonAnswerState.Refused"/>.</summary>
    public const string RefusedState = "refused";

    /// <summary><see cref="PersonAnswerState.Undecided"/>: something the entry needs could not be read. Ask it again.</summary>
    public const string UndecidedState = "undecided";

    /// <summary>By user principal name: no user, more than one, an application user, or one outside the customer's units. One code for all.</summary>
    public const string UserNotUsable = "user-not-usable";

    /// <summary>The user is disabled, and inside the customer's units.</summary>
    public const string UserDisabled = "user-disabled";

    /// <summary>The user is linked to no contact.</summary>
    public const string UserWithoutContact = "user-without-contact";

    /// <summary>Another user has the user's contact.</summary>
    public const string UserContactShared = "user-contact-shared";

    /// <summary>The user's contact is inactive.</summary>
    public const string UserContactInactive = "user-contact-inactive";

    /// <summary>The user's link and the object id binding name different contacts.</summary>
    public const string UserContactDiffers = "user-contact-differs";

    /// <summary>By source key: no contact has it yet. The batch may still create it.</summary>
    public const string ContactNotFound = "contact-not-found";

    /// <summary>The contact is that of an enabled user.</summary>
    public const string ContactLinked = "contact-linked";

    /// <summary>The contact is inactive.</summary>
    public const string ContactInactive = "contact-inactive";

    /// <summary>Whether <paramref name="upn"/> can be asked about: some text, without white space around it or a control character in it, no
    /// longer than <see cref="MaxUpnLength"/>.</summary>
    public static bool IsUpn(string? upn) =>
        !string.IsNullOrWhiteSpace(upn) && upn.Length <= MaxUpnLength && upn.Trim().Length == upn.Length && !upn.Any(char.IsControl);

    /// <summary>The member of <paramref name="entry"/> that is not valid, or null. The route refuses a whole call for it, so the job does not
    /// send it.</summary>
    public static string? InvalidMember(PersonAnswersEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry switch
        {
            { Id: var id } when id == Guid.Empty => "id",
            { Upn: null, SourceKey: null } => "upn",
            { Upn: not null, SourceKey: not null } => "sourceKey",
            { Upn: { } upn } => IsUpn(upn) ? null : "upn",
            _ => Bulk.SourceKey.ValidateSourceId(entry.SourceKey) is null ? null : "sourceKey",
        };
    }

    /// <summary>
    /// The answer to every entry of <paramref name="asked"/>, by its id, for <paramref name="use"/>. Undecided: no response, a batch status
    /// that does not allow the use, no answer or more than one for the id, and an answer that is not exactly one of these:
    /// <list type="bullet">
    /// <item>to a user principal name: resolved with a contact and a user; refused as not usable or disabled, without ids; refused for the
    /// contact, with the user;</item>
    /// <item>to a source key: resolved with a contact; refused with a code about a contact, without ids.</item>
    /// </list>
    /// </summary>
    public static IReadOnlyDictionary<Guid, PersonAnswer> Read(
        PersonAnswersResponse? response, IReadOnlyCollection<PersonAnswersEntry> asked, OwnerAnswerUse use)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var answers = (OwnerAnswersContract.IsUsable(response?.BatchStatus, use) ? response!.Answers ?? [] : [])
            .Where(answer => answer is not null).ToLookup(answer => answer.Id);
        return asked.ToDictionary(
            entry => entry.Id, entry => answers[entry.Id].Take(2).ToList() is [var only] ? Read(only, entry.Upn is not null) : PersonAnswer.Undecided);
    }

    private static PersonAnswer Read(PersonAnswerItem answer, bool byUpn) =>
        answer.ContactId != Guid.Empty && answer.UserId != Guid.Empty && IsPlain(answer, byUpn)
            ? new(answer.State == ResolvedState ? PersonAnswerState.Resolved : PersonAnswerState.Refused, answer.ContactId, answer.UserId, answer.Code)
            : PersonAnswer.Undecided;

    private static bool IsPlain(PersonAnswerItem answer, bool byUpn) => answer switch
    {
        { State: ResolvedState, ContactId: not null, Code: null } => answer.UserId.HasValue == byUpn,
        { State: RefusedState, ContactId: null, UserId: null } => byUpn
            ? answer.Code is UserNotUsable or UserDisabled
            : answer.Code is ContactNotFound or ContactLinked or ContactInactive,
        { State: RefusedState, ContactId: null } => byUpn
            && answer.Code is UserWithoutContact or UserContactShared or UserContactInactive or UserContactDiffers,
        _ => false,
    };
}
