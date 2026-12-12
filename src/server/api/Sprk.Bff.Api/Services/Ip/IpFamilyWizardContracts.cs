namespace Sprk.Bff.Api.Services.Ip;

// spaarke-ip-module-r1 task 036 (FR-19, FR-20, FR-28; design §8): the family wizard's request and preview contract. The preview is
// shaped so task 037 commits exactly what was previewed: every member carries the run key it is written under, the filing type,
// parent, links, party rows (by their family source row) and copied fields the commit writes, and the duplicate-check answer.

/// <summary>
/// The family wizard's request, the same body for the preview and the commit (task 037).
/// </summary>
/// <param name="BasisRightId">The right the members are created from (the PCT, the first filing, the EP patent, the parent).</param>
/// <param name="Action">The action: <c>paris-filing</c>, <c>pct-national-phase</c> (national and regional phase), <c>ep-validation</c>,
/// <c>unitary-effect</c>, <c>divisional</c>, <c>continuation</c> (<see cref="IpWizardActionMap.Actions"/>).</param>
/// <param name="Members">One entry per member, in the order the user listed them.</param>
/// <param name="RunId">The browser wizard: not read (task 037b b2a, uac-r2 run token): a run id the client names is never authoritative and
/// is not echoed. The run is carried by <paramref name="RunToken"/>. Kept so an older client's body still binds; its shape is still checked.
/// The engine path (with <paramref name="IntentId"/>): the rules-engine run (required), which only the engine's own answer turns into a
/// wizard run id; it is never the run id the commit writes under.</param>
/// <param name="MatterId">An existing matter chosen in the wizard (FR-28), set on every member at commit; optional.</param>
/// <param name="RunToken">The run token the last preview issued (<see cref="IpFamilyWizardPreview.RunToken"/>). None on the first preview.
/// A later preview of the same family, basis right and action keeps its run id; the commit and its retries send the last preview's
/// token (task 037b).</param>
/// <param name="FamilyId">The engine path only (task 037b, uac-r2 stricter form item 3): the family the engine run's intent regards.</param>
/// <param name="IntentId">The engine path only: the engine run's Confirm-gated intent. Its presence selects the engine path, whose body is
/// <paramref name="RunId"/>, <paramref name="FamilyId"/>, <paramref name="IntentId"/> and optional <paramref name="Approvals"/>, nothing
/// else: members, basis right, action, run token or matter on the engine path are a 400 before any check.</param>
/// <param name="Approvals">The engine path only (stricter form item 4): per proposed member key, the user who approved filing it. Each
/// approver is checked by the commit's caller gate exactly as on the wizard path.</param>
public sealed record IpFamilyWizardRequest(
    Guid? BasisRightId, string? Action, IReadOnlyList<IpFamilyWizardMemberRequest>? Members, string? RunId = null, Guid? MatterId = null,
    string? RunToken = null, Guid? FamilyId = null, Guid? IntentId = null, IReadOnlyList<IpFamilyWizardEngineApproval>? Approvals = null)
{
    /// <summary>Whether the body names the engine path (any engine-only field present); its shape is then the engine path's.</summary>
    internal bool IsEnginePath => IntentId is not null || FamilyId is not null || Approvals is not null;

    // uac-r2 pass 2 (K3): a printed request (any log or exception message that formats it) never carries the run token.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("BasisRightId = ").Append(BasisRightId)
            .Append(", Action = ").Append(Action)
            .Append(", Members = ").Append(Members?.Count)
            .Append(", RunId = ").Append(RunId)
            .Append(", MatterId = ").Append(MatterId)
            .Append(", RunToken = ").Append(RunToken is null ? "null" : IpWizardBindRequest.Redacted)
            .Append(", FamilyId = ").Append(FamilyId)
            .Append(", IntentId = ").Append(IntentId)
            .Append(", Approvals = ").Append(Approvals?.Count);
        return true;
    }
}

/// <summary>Task 037b (engine path): one approval the client gives for a member the engine proposed.</summary>
/// <param name="MemberKey">The proposed member's key (as the engine's proposal names it).</param>
/// <param name="ApprovedByUserId">The approving user (a systemuser); checked by the caller gate.</param>
/// <param name="ApprovedOn">Approved on.</param>
public sealed record IpFamilyWizardEngineApproval(string? MemberKey, Guid? ApprovedByUserId, DateOnly? ApprovedOn = null);

/// <summary>One member the user asks for.</summary>
/// <param name="Office">The office's ST.3 code (e.g. <c>US</c>).</param>
/// <param name="Facts">The member's facts by name (<c>entitySize</c>, <c>markForm</c>, <c>kindOfMark</c>, <c>register</c>); a filing
/// type's required facts are checked against the ones given.</param>
/// <param name="ConfirmPossibleDuplicate">The user confirms a member the duplicate check warns about (design §8).</param>
/// <param name="ApprovedByUserId">Approved to file by (a user); at most one of this and <paramref name="ApprovedByContactId"/>.</param>
/// <param name="ApprovedByContactId">Approved to file by (a contact).</param>
/// <param name="ApprovedOn">Approved on.</param>
/// <param name="TargetFilingDate">The target filing date.</param>
public sealed record IpFamilyWizardMemberRequest(
    string? Office,
    IReadOnlyDictionary<string, string?>? Facts = null,
    bool ConfirmPossibleDuplicate = false,
    Guid? ApprovedByUserId = null,
    Guid? ApprovedByContactId = null,
    DateOnly? ApprovedOn = null,
    DateOnly? TargetFilingDate = null);

/// <summary>A member's preview status (<see cref="IpFamilyWizardMemberPreview.Status"/>).</summary>
public static class IpWizardMemberStatus
{
    /// <summary>The member can be created (a warned duplicate the request confirmed included).</summary>
    public const string Ready = "ready";

    /// <summary>The duplicate check warns (<c>ip_member_possible_duplicate</c>); the member is created only when the user confirms it.</summary>
    public const string NeedsConfirmation = "needs-confirmation";

    /// <summary>A required fact or link is missing, so the member cannot be evaluated yet; it can be created Planned.</summary>
    public const string CannotEvaluateYet = "cannot-evaluate-yet";

    /// <summary>The member cannot be created (its <c>errorCode</c> says why).</summary>
    public const string CannotCreate = "cannot-create";

    /// <summary>A right of this run with this member key already exists (a retry): the commit creates nothing for it.</summary>
    public const string AlreadyCreated = "already-created";
}

/// <summary>The family wizard's preview: nothing was written.</summary>
/// <param name="RunId">The run id the server minted for this run (or kept from the request's valid run token).</param>
/// <param name="BasisRightId">The basis right.</param>
/// <param name="FamilyId">The basis right's family, which every member joins.</param>
/// <param name="Action">The action (its code).</param>
/// <param name="MatterId">The matter from the request, echoed (FR-28).</param>
/// <param name="Members">One entry per requested member, in request order.</param>
/// <param name="Warnings">Preview-level warnings (e.g. the copied fields of a purpose could not be read).</param>
/// <param name="RunToken">The protected run token (task 037b b2a; about one hour): the commit binds the run only with it. Opaque; it is a
/// binding handle, never authorization (the commit checks the caller again first).</param>
/// <param name="RunTokenExpiresOn">When <paramref name="RunToken"/> stops binding (UTC; uac-r2 b2a review K6): a later preview of the run renews it.</param>
public sealed record IpFamilyWizardPreview(
    string RunId,
    Guid BasisRightId,
    Guid FamilyId,
    string Action,
    Guid? MatterId,
    IReadOnlyList<IpFamilyWizardMemberPreview> Members,
    IReadOnlyList<IpWizardNotice> Warnings,
    string RunToken,
    DateTimeOffset RunTokenExpiresOn)
{
    // uac-r2 pass 2 (K3): a printed preview never carries the run token.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("RunId = ").Append(RunId)
            .Append(", BasisRightId = ").Append(BasisRightId)
            .Append(", FamilyId = ").Append(FamilyId)
            .Append(", Action = ").Append(Action)
            .Append(", MatterId = ").Append(MatterId)
            .Append(", Members = ").Append(Members.Count)
            .Append(", Warnings = ").Append(Warnings.Count)
            .Append(", RunToken = ").Append(IpWizardBindRequest.Redacted)
            .Append(", RunTokenExpiresOn = ").Append(RunTokenExpiresOn);
        return true;
    }
}

/// <summary>One member of the preview.</summary>
/// <param name="Index">Its position in the request (0-based).</param>
/// <param name="Office">The office code as requested (upper case).</param>
/// <param name="OfficeId">The office row, when the code is known.</param>
/// <param name="Status">One of <see cref="IpWizardMemberStatus"/>.</param>
/// <param name="ErrorCode">Why it cannot be created or evaluated yet (an <c>ip_</c> code), else <c>null</c>.</param>
/// <param name="Detail">The reason in words (no titles, names or numbers), else <c>null</c>.</param>
/// <param name="FilingTypeId">The filing type the action gives at the office (set automatically, never chosen by the user).</param>
/// <param name="FilingTypeCode">Its code.</param>
/// <param name="ParentRightId">The member's procedural parent (the basis right), or <c>null</c> for a Paris filing.</param>
/// <param name="Purpose">The Field Mapping purpose key the commit copies fields with.</param>
/// <param name="MemberKey">The wizard member key: parent + purpose + office [+ ordinal] (stored in <c>sprk_wizardmemberkey</c>).</param>
/// <param name="RunKey">Run id + member key: the member's identity across retries.</param>
/// <param name="Ordinal">The ordinal in the member key when the run holds an earlier member at the same office with the same filing type.</param>
/// <param name="ConfirmationRequired">The duplicate check warns about this member.</param>
/// <param name="Confirmed">The request confirms the warning.</param>
/// <param name="CanCreatePlanned">The member can be created Planned (it cannot be evaluated yet).</param>
/// <param name="Duplicate">The duplicate-check finding, when there is one.</param>
/// <param name="ExistingRightId">For <see cref="IpWizardMemberStatus.AlreadyCreated"/>: the right this run already created.</param>
/// <param name="Links">The links the commit creates from the member.</param>
/// <param name="Inventors">The inventor links copied from the family (inherited).</param>
/// <param name="Owners">The ownership rows copied from the family (inherited).</param>
/// <param name="CopiedFields">The fields the purpose's mapping profile copies from the basis right (each inherited until edited).</param>
/// <param name="Facts">The member's facts, as requested.</param>
/// <param name="ApprovedByUserId">Approved to file by (a user), as requested.</param>
/// <param name="ApprovedByContactId">Approved to file by (a contact), as requested.</param>
/// <param name="ApprovedOn">Approved on, as requested.</param>
/// <param name="TargetFilingDate">Target filing date, as requested.</param>
/// <param name="Tasks">The tasks the rules engine would create for the member (empty with no engine).</param>
public sealed record IpFamilyWizardMemberPreview(
    int Index,
    string Office,
    Guid? OfficeId,
    string Status,
    string? ErrorCode,
    string? Detail,
    Guid? FilingTypeId,
    string? FilingTypeCode,
    Guid? ParentRightId,
    string? Purpose,
    string? MemberKey,
    string? RunKey,
    int? Ordinal,
    bool ConfirmationRequired,
    bool Confirmed,
    bool CanCreatePlanned,
    IpWizardDuplicate? Duplicate,
    Guid? ExistingRightId,
    IReadOnlyList<IpWizardLinkPreview> Links,
    IReadOnlyList<IpWizardInventorPreview> Inventors,
    IReadOnlyList<IpWizardOwnerPreview> Owners,
    IReadOnlyList<IpWizardCopiedField> CopiedFields,
    IReadOnlyDictionary<string, string> Facts,
    Guid? ApprovedByUserId,
    Guid? ApprovedByContactId,
    DateOnly? ApprovedOn,
    DateOnly? TargetFilingDate,
    IReadOnlyList<IpWizardTaskPreview> Tasks);

/// <summary>A duplicate-check finding (design §8 v0.4.2).</summary>
/// <param name="Code"><c>ip_member_duplicate_open</c> (refused) or <c>ip_member_possible_duplicate</c> (warned).</param>
/// <param name="Refused">Whether the member is refused for it.</param>
/// <param name="RunMemberIndex">The earlier member of this run it duplicates, when it is one.</param>
/// <param name="ExistingRightId">The open right it duplicates, when it is one (only a right the caller can read).</param>
public sealed record IpWizardDuplicate(string Code, bool Refused, int? RunMemberIndex, Guid? ExistingRightId);

/// <summary>A link the commit creates from the member.</summary>
/// <param name="LinkTypeId">The link type row.</param>
/// <param name="LinkTypeCode">Its code (e.g. <c>PRIORITY</c>).</param>
/// <param name="ToRightId">The right it points at (a right the caller can read), or <c>null</c> for an outside filing.</param>
/// <param name="OutsideOfficeId">An outside filing's office.</param>
/// <param name="OutsideNumber">An outside filing's number as printed.</param>
/// <param name="OutsideDate">An outside filing's date (as stored, yyyy-MM-dd).</param>
/// <param name="Claimed">The priority is claimed.</param>
/// <param name="SourceLinkId">The basis right's link it is carried from; <c>null</c> for the priority claim on the basis itself.</param>
public sealed record IpWizardLinkPreview(
    Guid LinkTypeId, string LinkTypeCode, Guid? ToRightId, Guid? OutsideOfficeId, string? OutsideNumber, string? OutsideDate, bool Claimed,
    Guid? SourceLinkId);

/// <summary>An inventor link the commit copies from the family onto the member (inherited). Identifiers and order only: no personal data.</summary>
public sealed record IpWizardInventorPreview(Guid SourceRowId, Guid? InventorId, int? Order, decimal? Share);

/// <summary>An ownership row the commit copies from the family onto the member (inherited).</summary>
public sealed record IpWizardOwnerPreview(
    Guid SourceRowId, Guid? OrganizationId, Guid? ContactId, long? Role, decimal? Share, string? FromDate, string? ToDate);

/// <summary>A field the purpose's mapping profile copies from the basis right to the member (FR-20; inherited until a user edits it, task 035).</summary>
public sealed record IpWizardCopiedField(string SourceColumn, string TargetColumn);

/// <summary>A task the rules engine would create for the member.</summary>
public sealed record IpWizardTaskPreview(string Code, string Name, DateOnly? DueDate);

/// <summary>A preview-level warning: a stable code and words.</summary>
public sealed record IpWizardNotice(string Code, string Detail);

// ── Task 037b (slice b2b): the synchronous commit ───────────────────────────────────────────────────────────────────────

/// <summary>
/// Who commits (task 037b b2b), from the server's own request context, never from a request body: the endpoint builds it from the
/// authenticated request. The engine path (Decide lane, "stricter form") is a later slice: <see cref="IpFamilyWizardService.CommitAsync"/>
/// refuses a caller that names an engine run until then.
/// </summary>
/// <param name="BearerToken">The caller's bearer token: the caller gate and every create check ask Dataverse as the caller.</param>
/// <param name="ObjectId">The caller's Entra object id, when known.</param>
/// <param name="EngineRunId">A rules engine run id (the engine path; not served by b2b).</param>
/// <param name="EngineIntentId">The engine run's Confirm-gated intent (the engine path; not served by b2b).</param>
/// <remarks>Printed with the token redacted.</remarks>
internal sealed record IpWizardCommitCaller(string? BearerToken, Guid? ObjectId, Guid? EngineRunId = null, Guid? EngineIntentId = null)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("BearerToken = ").Append(BearerToken is null ? "null" : IpWizardBindRequest.Redacted)
            .Append(", ObjectId = ").Append(ObjectId)
            .Append(", EngineRunId = ").Append(EngineRunId)
            .Append(", EngineIntentId = ").Append(EngineIntentId);
        return true;
    }
}

/// <summary>A committed member's status (<see cref="IpFamilyWizardCommitMember.Status"/>).</summary>
public static class IpWizardCommitMemberStatus
{
    /// <summary>Created by this call (Planned stage); the run's job links it.</summary>
    public const string Created = "created";

    /// <summary>This run created it earlier, or a concurrent request of this run did: nothing was written for it by this call.</summary>
    public const string AlreadyCreated = "already-created";

    /// <summary>Not written; <c>errorCode</c> says why.</summary>
    public const string Refused = "refused";

    /// <summary>Created by this call, and it cannot be evaluated yet (a required fact or link is missing; <c>errorCode</c> names it).</summary>
    public const string Planned = "planned";
}

/// <summary>What the run's background job does next (<see cref="IpFamilyWizardCommitResult.JobState"/>).</summary>
public static class IpWizardJobState
{
    /// <summary>Every creatable member exists; the links, the Decision Record and the creating Actions are being completed (the wizard shows
    /// "being completed"). Task 037b b3 picks the run up from its row.</summary>
    public const string LinksPending = "links-pending";

    /// <summary>A member create failed: the run is Failed and a retry of the same commit (same run token) re-drives it.</summary>
    public const string Failed = "failed";

    /// <summary>The run is complete: nothing more happens.</summary>
    public const string Completed = "completed";
}

/// <summary>The commit's answer (task 037b b2b). Ids, codes and statuses only: never the run row's inputs, members, requester or reason.</summary>
/// <param name="RunId">The bound run id.</param>
/// <param name="FamilyId">The family every member joined.</param>
/// <param name="JobState">One of <see cref="IpWizardJobState"/>.</param>
/// <param name="Members">One entry per requested member, in request order.</param>
public sealed record IpFamilyWizardCommitResult(string RunId, Guid FamilyId, string JobState, IReadOnlyList<IpFamilyWizardCommitMember> Members)
{
    /// <summary>The whole-request refusal (never serialized): the caller gate's one 403, a 400, or a read's own failure. Nothing was written.</summary>
    internal IResult? Failure { get; init; }

    /// <summary>Whether this call created at least one member (the route's 201 rather than 200).</summary>
    internal bool CreatedAny => Members.Any(m => m.Status is IpWizardCommitMemberStatus.Created or IpWizardCommitMemberStatus.Planned);

    internal static IpFamilyWizardCommitResult RefusedWith(IResult failure) => new(string.Empty, Guid.Empty, string.Empty, []) { Failure = failure };
}

/// <summary>One committed member.</summary>
/// <param name="Index">Its position in the request (0-based).</param>
/// <param name="RunKey">Run id + member key, when the member has one.</param>
/// <param name="Status">One of <see cref="IpWizardCommitMemberStatus"/>.</param>
/// <param name="RightId">The right, for created, planned and already-created (an already-created right only when the caller can read it).</param>
/// <param name="ErrorCode">For refused and planned: a code of the wizard's storable list (task 037b b2b notes), else <c>null</c>.</param>
public sealed record IpFamilyWizardCommitMember(int Index, string? RunKey, string Status, Guid? RightId, string? ErrorCode);
