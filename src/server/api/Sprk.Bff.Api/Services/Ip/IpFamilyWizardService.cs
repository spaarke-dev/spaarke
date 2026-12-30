using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Api.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 036 (FR-19, FR-20, FR-28, NFR-02; design §8): the family wizard's preview. Given a basis right, an action
/// and the offices with their facts, it answers each member's filing type and parent (set automatically), links, inventor and
/// ownership rows (inherited from the family), copied fields (by purpose key), run key, duplicate-check result and the tasks the rules
/// engine would create, and which members cannot be created or cannot be evaluated yet. It writes nothing. The commit is task 037.
/// </summary>
/// <remarks>
/// <para><b>One set of rules (ADR-002).</b> The filing type, parent, required links and required facts are decided by the write path's
/// classification core (<see cref="IpClassification"/>, through <see cref="IpWizardActionMap.Choose"/> and <see cref="EvaluateMember"/>);
/// link applicability by <see cref="IpLinks.Applicable"/>; the party rows by task 035's planner (<see cref="IpFieldOwnership.PlanParties"/>);
/// the profile choice by task 034's <see cref="CreateTimeFieldMapping.SelectProfile"/>. The duplicate check (design §8 v0.4.2) is
/// <see cref="Compose"/>'s, the one task 037 re-runs inside the commit.</para>
/// <para><b>As the caller (ADR-008; uac-r2 conditions §1, §3c).</b> Every record is read through the caller's own client, so Dataverse
/// applies their row access: a right, link, inventor link or ownership row the caller cannot read is not in any answer, is not
/// counted, and nothing names it (a carried priority claim to a right they cannot read is left out). The route's filter has already
/// confirmed the caller can read the basis right's family. The app-only reads are configuration and reference data: the mapping profile
/// (the same read the create pipeline makes, so the preview lists what the commit copies), and the filing types and offices (task 037b,
/// uac-r2 b2a review K7): they decide each member's filing type and member key, which the run's inputs hash holds, so every caller's
/// hash of the same request is the same whatever reference-table Read their role grants.</para>
/// <para><b>Fail closed.</b> A read that fails keeps the caller's status or is 503; a list longer than one page, or a reference row the
/// rules cannot parse, is 500 <see cref="IpErrorCodes.CheckFailed"/>, never a shorter preview presented as complete. The engine's tasks
/// and the copied fields are advisory: when they cannot be read the preview says so in <see cref="IpFamilyWizardPreview.Warnings"/>.</para>
/// <para><b>Logs (ADR-015).</b> Ids, counts, outcome codes and the elapsed time only; never a title, name or number.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>DecisionCommitService</c> (preview-then-commit for one decision;
/// task 037 extends it for the commit), <c>IpLookupEndpoints</c> (one list per picker), <c>FieldMappingPushFamily.PreviewAsync</c>
/// (a push to existing records). Extension: none of them previews N new rights; the preview composes the existing rules rather than
/// copying them. Cost of doing nothing: users create child applications one by one with no preview of invalid members (FR-19).
/// Registered scoped in <c>IpModule</c> (a concrete, ADR-010) so task 037's commit can take its own dependencies here.</para>
/// </remarks>
internal sealed class IpFamilyWizardService
{
    /// <summary>The most members one run may ask for (the 100-designation Hague fixture, task 053, fits).</summary>
    internal const int MaxMembers = 200;

    /// <summary>The warning code when the rules engine's tasks preview could not be read (the preview stands without it).</summary>
    internal const string EngineTasksUnavailableCode = "rules_engine.tasks_preview_unavailable";

    private const string RightTable = "sprk_ipright";
    private const string RightEntitySet = "sprk_iprights";
    private const string RightIdColumn = "sprk_iprightid";
    private const string LinkEntitySet = "sprk_iprightlinks";
    private const string LinkIdColumn = "sprk_iprightlinkid";
    private const string LinkTypeEntitySet = "sprk_iplinktype_refs";
    private const string LinkTypeIdColumn = "sprk_iplinktype_refid";
    private const string InventorLinkEntitySet = "sprk_ipinventorlinks";
    private const string InventorLinkIdColumn = "sprk_ipinventorlinkid";
    private const string OwnershipEntitySet = "sprk_ipownerships";
    private const string OwnershipIdColumn = "sprk_ipownershipid";
    private const string OwnershipRoleColumn = "sprk_ownershiprole";
    private const string FilingBatchColumn = "sprk_filingbatchid";
    private const string MemberKeyColumn = "sprk_wizardmemberkey";
    private const string ClaimedColumn = "sprk_claimed";

    /// <summary>The ProblemDetails title of a preview that could not be decided (500).</summary>
    private const string PreviewFailedTitle = "Preview failed";

    /// <summary>The link type the members of a Paris filing claim the basis right's priority with, and the one carried from the basis.</summary>
    internal const string PriorityLinkType = "PRIORITY";

    private static readonly Regex OfficeCode = new("^[A-Za-z0-9]{1,10}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IDataverseUserClient _user;
    private readonly IGenericEntityService _app;
    private readonly IFieldMappingDataverseService _mappings;
    private readonly IIpEngineTasksPreview _engine;
    private readonly IpWizardRunTokenProtector _runTokens;
    private readonly IpWizardRunBinding _binding;
    private readonly IpWizardRunWriter _runs;
    private readonly IpWizardMemberWriter _members;
    private readonly Sprk.Bff.Api.Services.Jobs.JobSubmissionService _jobs;
    private readonly Sprk.Bff.Api.Services.Signals.DecisionRecordWriter _records;
    private readonly Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer _shares;
    private readonly ILogger<IpFamilyWizardService> _logger;

    public IpFamilyWizardService(
        IDataverseUserClient user, IGenericEntityService app, IFieldMappingDataverseService mappings, IIpEngineTasksPreview engine,
        IpWizardRunTokenProtector runTokens, IpWizardRunBinding binding, IpWizardRunWriter runs, IpWizardMemberWriter members,
        Sprk.Bff.Api.Services.Jobs.JobSubmissionService jobs, Sprk.Bff.Api.Services.Signals.DecisionRecordWriter records,
        Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer shares, ILogger<IpFamilyWizardService> logger)
    {
        _user = user;
        _app = app;
        _mappings = mappings;
        _engine = engine;
        _runTokens = runTokens;
        _binding = binding;
        _runs = runs;
        _members = members;
        _jobs = jobs;
        _records = records;
        _shares = shares;
        _logger = logger;
    }

    // =====================================================================================
    // Request shape (no I/O)
    // =====================================================================================

    /// <summary>
    /// Why <paramref name="request"/> is malformed, or <c>null</c>: a basis right, a known action, 1 to <see cref="MaxMembers"/> members
    /// each naming an office code, known fact names, at most one approver per member, and a run id that is a GUID when given (the run id
    /// itself is no longer read, task 037b b2a; its shape is kept so an older body still gets the same 400).
    /// </summary>
    internal static string? ShapeProblem(IpFamilyWizardRequest? request)
    {
        if (request is null)
            return "A request body is required.";
        if (request.IsEnginePath)
            return EngineShapeProblem(request);
        if (request.BasisRightId is not { } basis || basis == Guid.Empty)
            return "basisRightId is required: the id of the right the members are created from.";
        if (!IpWizardActionMap.TryGet(request.Action, out _))
            return $"action must be one of: {string.Join(", ", IpWizardActionMap.Actions.Keys.Order(StringComparer.Ordinal))}.";
        if (request.Members is not { Count: > 0 } members)
            return "members is required: at least one office.";
        if (members.Count > MaxMembers)
            return $"A run takes at most {MaxMembers} members.";
        if (request.RunId is { } runId && (!Guid.TryParse(runId, out var parsedRun) || parsedRun == Guid.Empty))
            return "runId must be the run id a preview issued (a GUID).";

        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (member is null || string.IsNullOrWhiteSpace(member.Office) || !OfficeCode.IsMatch(member.Office.Trim()))
                return $"members[{i}].office is required: an office code.";
            if (member.ApprovedByUserId is not null && member.ApprovedByContactId is not null)
                return $"members[{i}] names two approvers: approved by a user or by a contact, not both.";
            var factNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in member.Facts ?? new Dictionary<string, string?>())
            {
                if (!factNames.Add(name))
                    return $"members[{i}].facts names one fact twice (fact names ignore case).";
                if (!IpClassification.FactColumns.ContainsKey(name))
                    return $"members[{i}].facts names an unknown fact; the facts are {string.Join(", ", IpClassification.FactColumns.Keys.Order(StringComparer.Ordinal))}.";
                if (value is { Length: > 100 })
                    return $"members[{i}].facts.{name} is too long.";
            }
        }

        return null;
    }

    /// <summary>The longest member key an engine-path approval may name (a key is parent | purpose | office [| ordinal]).</summary>
    internal const int MaxMemberKeyLength = 200;

    /// <summary>
    /// Task 037b (engine path; uac-r2 2026-12-11, stricter form item 3): the engine path's shape. The body is runId (the engine run), familyId
    /// and intentId, plus optional approvals; anything the server composes itself (members, basis right, action), a run token or a matter is
    /// a 400 here, before the family check and the gate, and the 400 says nothing about the run, the family or the intent.
    /// </summary>
    private static string? EngineShapeProblem(IpFamilyWizardRequest request)
    {
        if (request.Members is not null)
            return "members are not accepted on the engine path: the server composes them from the engine's proposal.";
        if (request.BasisRightId is not null || request.Action is not null || request.RunToken is not null || request.MatterId is not null)
            return "The engine path takes only runId, familyId, intentId and approvals.";
        if (request.RunId is not { } runText || !Guid.TryParse(runText, out var run) || run == Guid.Empty)
            return "runId is required on the engine path: the rules-engine run (a GUID).";
        if (request.FamilyId is not { } family || family == Guid.Empty)
            return "familyId is required on the engine path.";
        if (request.IntentId is not { } intent || intent == Guid.Empty)
            return "intentId is required on the engine path.";
        if (request.Approvals is not { } approvals)
            return null;
        if (approvals.Count > MaxMembers)
            return $"A run takes at most {MaxMembers} approvals.";
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < approvals.Count; i++)
        {
            var approval = approvals[i];
            if (approval is null || string.IsNullOrWhiteSpace(approval.MemberKey) || approval.MemberKey.Length > MaxMemberKeyLength)
                return $"approvals[{i}].memberKey is required: the proposed member's key.";
            if (approval.ApprovedByUserId is not { } user || user == Guid.Empty)
                return $"approvals[{i}].approvedByUserId is required.";
            if (!keys.Add(approval.MemberKey))
                return $"approvals[{i}] names a member twice.";
        }

        return null;
    }

    /// <summary>The preview's shape: <see cref="ShapeProblem"/>, and the engine path is never previewed (it commits the engine's proposal).</summary>
    internal static string? PreviewShapeProblem(IpFamilyWizardRequest? request) =>
        request is { IsEnginePath: true }
            ? "The preview takes a basis right and members; an engine run's proposal is committed directly."
            : ShapeProblem(request);

    // =====================================================================================
    // The preview
    // =====================================================================================

    /// <summary>
    /// The preview of <paramref name="request"/> (its shape already checked by <see cref="ShapeProblem"/> and the caller's read of the
    /// basis right's family by the route's filter): 200 with <see cref="IpFamilyWizardPreview"/>, or ProblemDetails. Writes nothing.
    /// </summary>
    internal async Task<IResult> PreviewAsync(IpFamilyWizardRequest request, string traceId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (PreviewShapeProblem(request) is { } problem)
            return IpLookupEndpoints.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.WizardRequestInvalid, problem, traceId);

        var clock = Stopwatch.StartNew();
        var composition = await ReadAndComposeAsync(request, traceId, ct).ConfigureAwait(false);
        if (composition.Failure is not null)
            return composition.Failure;
        var (action, basisId, familyId, inputs, members, inputsHash) =
            (composition.Action!, composition.Basis!.Id, composition.Basis.FamilyId, composition.Inputs!, composition.Members!, composition.Canonical!.Hash);
        var fresh = Guid.Parse(inputs.RunId);

        // ── The run id (task 037b b2a, uac-r2 run token): minted by the server, or kept from the request's valid run token for this same
        // family, basis right, action AND inputs hash (a later preview of the unchanged run; uac-r2 b2a review F1). A run id the client
        // names is never read. The hash does not depend on the run id (the filing type and member key do not; the run key is not in
        // it), so it is taken from a composition under a fresh id first, and the run is re-composed under the kept id only on a match. ──
        var earlier = _runTokens.TryRead(request.RunToken);
        var runGuid = earlier is not null && earlier.FamilyId == familyId && earlier.BasisRightId == basisId
                      && string.Equals(earlier.Action, action.Code, StringComparison.Ordinal)
                      && string.Equals(earlier.InputsHash, inputsHash.Value, StringComparison.Ordinal)
            ? earlier.RunId
            : fresh;
        var runId = runGuid.ToString("D");
        if (runGuid != fresh)
            members = Compose(inputs with { RunId = runId });

        // ── The copied fields per purpose, and the engine's tasks (both advisory) ────────────────────────────────────────────
        var warnings = new List<IpWizardNotice>();
        var purposes = members.Where(m => m.Purpose is not null).Select(m => m.Purpose!).Distinct(StringComparer.Ordinal).ToList();
        var fieldsTask = Task.WhenAll(purposes.Select(p => ReadCopiedFieldsAsync(p, ct)));
        var tasksTask = ReadEngineTasksAsync(basisId, members, ct);
        await Task.WhenAll(fieldsTask, tasksTask).ConfigureAwait(false);

        var fieldsByPurpose = new Dictionary<string, IReadOnlyList<IpWizardCopiedField>>(StringComparer.Ordinal);
        foreach (var (purpose, fields) in purposes.Zip(fieldsTask.Result))
        {
            if (fields is null)
            {
                warnings.Add(new IpWizardNotice(RecordCreationWarning.MappingUnavailableCode,
                    $"The fields copied for {purpose} could not be read; the preview lists none for those members."));
            }

            fieldsByPurpose[purpose] = fields ?? [];
        }

        var tasks = tasksTask.Result;
        if (tasks is null)
        {
            warnings.Add(new IpWizardNotice(EngineTasksUnavailableCode,
                "The rules engine's tasks could not be read; the preview shows none."));
        }

        var finished = members.Select(m => m with
        {
            CopiedFields = m.Purpose is { } p && fieldsByPurpose.TryGetValue(p, out var f) ? f : [],
            Tasks = m.MemberKey is { } key && tasks is not null && tasks.TryGetValue(key, out var t)
                ? t.Select(x => new IpWizardTaskPreview(x.Code, x.Name, x.DueDate)).ToList()
                : [],
        }).ToList();

        // The run token: issued only here, after the route's read check on the family and the basis read as the caller succeeded. Its
        // inputs hash is THE one the commit re-derives (IpWizardRunInputs): request-derived values the server re-composed, nothing the
        // caller's view decides (uac-r2 b1 review K2).
        var (runToken, runTokenExpiresOn) = _runTokens.Issue(new IpWizardRunTokenPayload(IpWizardRunTokenProtector.PayloadVersion, runGuid,
            familyId, basisId, action.Code, inputsHash.Value));

        _logger.LogInformation(
            "[IP-WIZARD] preview run {RunRef} basis {BasisRightId} action {Action}: {Members} members ({Ready} ready, {Confirm} to confirm, " +
            "{Planned} cannot evaluate yet, {Refused} cannot create, {Created} already created) in {ElapsedMs} ms (traceId={TraceId})",
            IpWizardRunTokenProtector.RunReference(runGuid), basisId, action.Code, finished.Count, Count(IpWizardMemberStatus.Ready), Count(IpWizardMemberStatus.NeedsConfirmation),
            Count(IpWizardMemberStatus.CannotEvaluateYet), Count(IpWizardMemberStatus.CannotCreate), Count(IpWizardMemberStatus.AlreadyCreated),
            clock.ElapsedMilliseconds, traceId);

        return Results.Ok(new IpFamilyWizardPreview(runId, basisId, familyId, action.Code, request.MatterId, finished, warnings, runToken, runTokenExpiresOn));

        int Count(string status) => finished.Count(m => m.Status == status);
    }

    /// <summary>
    /// What <see cref="ReadAndComposeAsync"/> answers: the failure, or the basis, the inputs (under a fresh run id), the members composed under it
    /// and the inputs hash (which does not depend on the run id).
    /// </summary>
    private sealed record Composition(
        IResult? Failure, IpWizardActionMap.WizardAction? Action = null, WizardBasis? Basis = null, WizardInputs? Inputs = null,
        IReadOnlyList<IpFamilyWizardMemberPreview>? Members = null, IpWizardRunInputs.InputsHash.Canonical? Canonical = null);

    /// <summary>
    /// THE server-side composition of a request, shared by the preview and the commit (task 037b b2b: the commit re-composes, never trusting
    /// preview output): every read (as the caller, reference data as the application), then <see cref="Compose"/> under a fresh run id, and the
    /// inputs hash of that one composition.
    /// </summary>
    private async Task<Composition> ReadAndComposeAsync(IpFamilyWizardRequest request, string traceId, CancellationToken ct)
    {
        IpWizardActionMap.TryGet(request.Action, out var action);
        var basisId = request.BasisRightId!.Value;

        // ── The basis right, as the caller ───────────────────────────────────────────────────────────────────────────────
        string[] basisColumns = [Lookup(IpFamilyInvariant.FamilyColumn), Lookup(IpIdentity.FilingTypeColumn), Lookup(IpIdentity.OfficeColumn),
            IpIdentity.IpTypeColumn];
        var basisRead = await IpLookupEndpoints.ReadAsync(_user,
            $"{RightEntitySet}?$select={RightIdColumn},{string.Join(",", basisColumns)}&$filter={RightIdColumn} eq {basisId:D}",
            RightEntitySet, RightTable, RightIdColumn, basisColumns, traceId, ct).ConfigureAwait(false);
        if (basisRead.Failure is not null)
            return new(basisRead.Failure);
        if (basisRead.Rows!.Count != 1)
            return new(IpKeyFieldChange.NotFound(traceId));
        var basisRow = basisRead.Rows[0];
        var familyId = IpFilingTypeReader.LookupOf(basisRow, IpFamilyInvariant.FamilyColumn);
        var basisFilingTypeId = IpFilingTypeReader.LookupOf(basisRow, IpIdentity.FilingTypeColumn);
        var basisIpType = IpFilingTypeReader.NumberOf(basisRow, IpIdentity.IpTypeColumn);
        if (familyId is null || basisFilingTypeId is null || basisIpType is null)
        {
            return new(IpLookupEndpoints.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.WizardRequestInvalid,
                "The basis right has no family, filing type or IP type, so no member can be derived from it.", traceId));
        }

        // ── Everything else the preview needs, read together (NFR-02) ─────────────────────────────────────────────────────
        var filingTypesTask = ReadFilingTypesAsync(basisIpType.Value, traceId, ct);
        var officesTask = ReadOfficesAsync(traceId, ct);
        var familyRightsTask = ReadFamilyRightsAsync(familyId.Value, traceId, ct);
        var basisLinksTask = action!.PriorityToBasis
            ? Task.FromResult(new Read<IReadOnlyList<BasisLink>>([], null))
            : ReadBasisLinksAsync(basisId, traceId, ct);
        var linkTypesTask = ReadLinkTypesAsync(traceId, ct);
        var inventorsTask = ReadFamilyRowsAsync(InventorLinkEntitySet, IpPartyRules.InventorLinkTable, InventorLinkIdColumn,
            [Lookup(IpPartyRules.InventorColumn), IpPartyRules.OrderColumn, IpPartyRules.ShareColumn], familyId.Value, traceId, ct);
        var ownersTask = ReadFamilyRowsAsync(OwnershipEntitySet, IpPartyRules.OwnershipTable, OwnershipIdColumn,
            [Lookup(IpPartyRules.OrganizationColumn), Lookup(IpPartyRules.ContactColumn), OwnershipRoleColumn, IpPartyRules.ShareColumn,
                IpPartyRules.FromDateColumn, IpPartyRules.ToDateColumn], familyId.Value, traceId, ct);
        await Task.WhenAll(filingTypesTask, officesTask, familyRightsTask, basisLinksTask, linkTypesTask, inventorsTask, ownersTask)
            .ConfigureAwait(false);

        foreach (var failure in new[]
                 {
                     filingTypesTask.Result.Failure, officesTask.Result.Failure, familyRightsTask.Result.Failure, basisLinksTask.Result.Failure,
                     linkTypesTask.Result.Failure, inventorsTask.Result.Failure, ownersTask.Result.Failure,
                 })
        {
            if (failure is not null)
                return new(failure);
        }

        var filingTypes = filingTypesTask.Result.Value!;
        if (filingTypes.FirstOrDefault(f => f.Id == basisFilingTypeId) is not { } basisFilingType)
        {
            return new(IpLookupEndpoints.Unreadable("The basis right's filing type could not be read, so its members could not be decided.", traceId, PreviewFailedTitle));
        }

        var basis = new WizardBasis(basisId, familyId.Value, basisFilingType, IpFilingTypeReader.LookupOf(basisRow, IpIdentity.OfficeColumn),
            basisIpType.Value);
        var linkTypes = linkTypesTask.Result.Value!;
        if (action.PriorityToBasis && !linkTypes.Any(t => string.Equals(t.Code, PriorityLinkType, StringComparison.OrdinalIgnoreCase)))
        {
            return new(IpLookupEndpoints.Unreadable("The priority link type could not be read, so the members' priority claims could not be decided.", traceId, PreviewFailedTitle));
        }

        // ── A carried priority claim to a right outside the family is kept only when the caller can read that right ─────────
        var familyRights = familyRightsTask.Result.Value!;
        var readable = familyRights.Select(r => r.Id).Append(basisId).ToHashSet();
        // Only the links a member carries (claimed PRIORITY claims): a link the preview never uses costs no read and cannot fail it.
        var priorityTypeIds = linkTypes.Where(t => string.Equals(t.Code, PriorityLinkType, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Id).ToHashSet();
        var outsideTargets = basisLinksTask.Result.Value!
            .Where(l => l is { Claimed: true, LinkTypeId: { } typeId } && priorityTypeIds.Contains(typeId))
            .Where(l => l.ToRightId is { } to && !readable.Contains(to))
            .Select(l => l.ToRightId!.Value)
            .Distinct()
            .ToList();
        var targetReads = await Task.WhenAll(outsideTargets.Select(id => CallerCanReadRightAsync(id, traceId, ct))).ConfigureAwait(false);
        foreach (var target in targetReads)
        {
            if (target.Failure is not null)
                return new(target.Failure);
            if (target.Value is { } id)
                readable.Add(id);
        }

        var fresh = Guid.NewGuid();
        var inputs = new WizardInputs(
            action, basis, fresh.ToString("D"), request, filingTypes.Where(f => f.IsActive && !f.IsHidden).ToList(), officesTask.Result.Value!,
            familyRights, basisLinksTask.Result.Value!.Where(l => l.ToRightId is null || readable.Contains(l.ToRightId.Value)).ToList(), linkTypes,
            inventorsTask.Result.Value!.Select(ToInventor).ToList(), ownersTask.Result.Value!.Select(ToOwner).ToList());
        var members = Compose(inputs);
        return new(null, action, basis, inputs, members, IpWizardRunInputs.InputsHash.Canonical.Of(familyId.Value, basisId, action.Code, request, members,
            CarriedClaimsOf(inputs)));
    }

    // =====================================================================================
    // The commit, synchronous part (task 037b slice b2b)
    // =====================================================================================

    /// <summary>How many member creates run at once (owner 2026-12-11, decision 3: bounded parallel creates through RecordCreationService).</summary>
    internal const int MaxParallelCreates = 4;

    /// <summary>The run's status reason when a member create faulted: the run is Failed and a retry of the same commit re-drives it.</summary>
    internal const string MemberCreateFailedReason = "member_create_failed";

    /// <summary>
    /// The server-log reason of a completion (task 037b b2c) refused because the application's confirm read of this run's rights failed or did not
    /// confirm a member (uac-r2 b2c pass 1, F1-1), or because the completer's own reads show a right under a member's run key that is not the
    /// member (b2b F4(a); pass 1 rulings, round 2). The caller gets the one generic refusal; no progress is written and the run's status is unchanged.
    /// </summary>
    internal const string CompletionConfirmFailedReason = "completion_confirm_failed";

    /// <summary>
    /// The family wizard's commit, synchronous part (task 037b b2b): creates the run's member rights and records them on the run row. The links,
    /// the Decision Record, the creating Actions and the rules trigger are the run's background job (b3/b4), which picks the run up from its row.
    /// </summary>
    /// <remarks>
    /// <para><b>Order (task 037 constraints).</b> (1) The family from the server's read of the basis right, as the caller. (2) The ONE server-side
    /// re-composition (<see cref="ReadAndComposeAsync"/>): the client's preview is never trusted. (3)-(4) <see cref="IpWizardRunBinding.BindAsync"/>:
    /// the caller gate, fresh, then the run token or the engine intent, over that composition's family, approvers and sealed inputs hash.
    /// (5) All or nothing before any write: an unknown office and an open duplicate the caller cannot read (walled) are one refusal, with the
    /// reason in the server log only. (6) The run row through <see cref="IpWizardRunWriter.StartAsync"/> (the run taken only from the writer's own
    /// read; K3); an existing run started by another person is completed only (b2c): Started or Completing gets its missing members,
    /// Completed writes nothing, anything else is the generic refusal; members of the run the caller cannot read are settled from the
    /// application's rows and answered with no id. (7) The member rights through
    /// <see cref="IpWizardMemberWriter"/>, bounded parallel, idempotent per run key, created Planned, no party copies. (8) Each member's progress on
    /// the run row; the server sets the status.</para>
    /// <para><b>Answers.</b> A whole-request refusal is <see cref="IpFamilyWizardCommitResult.Failure"/>: the gate's one 403 for the gate, an
    /// unknown or not-bindable run, an owner refusal or another starter; the shape's 400; a read's own failure. Per member, codes only from the
    /// stable list (<see cref="MemberErrorCodeOf"/>). Rights are reported only from rows read as the caller (K2).</para>
    /// </remarks>
    internal async Task<IpFamilyWizardCommitResult> CommitAsync(
        IpFamilyWizardRequest request, IpWizardCommitCaller caller, string traceId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);
        if (ShapeProblem(request) is { } shape)
        {
            return IpFamilyWizardCommitResult.RefusedWith(
                IpLookupEndpoints.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.WizardRequestInvalid, shape, traceId));
        }

        var clock = Stopwatch.StartNew();
        var enginePath = request.IsEnginePath;
        Composition composition;
        IpWizardBindResult bind;
        if (enginePath)
        {
            // Task 037b engine path ("stricter form", uac-r2 2026-12-11): the binding runs the family-scope gate, asks the engine, and only then
            // calls back for the members composed from the engine's stored proposal (ComposeEngineProposalAsync), runs the full gate fresh on
            // that composition's subject and binds under the engine's derived wizard run id. Every refusal is the one generic refusal.
            Composition? engineComposition = null;
            bind = await _binding.BindAsync(
                new IpWizardBindRequest(caller.BearerToken, new IpWizardGateSubject(request.FamilyId!.Value, Guid.Empty, null, [], []), string.Empty,
                    null, null, Guid.Parse(request.RunId!), request.IntentId)
                {
                    EngineCompose = async (known, token) =>
                    {
                        engineComposition = await ComposeEngineProposalAsync(request, known, traceId, token).ConfigureAwait(false);
                        return engineComposition is { Failure: null, Basis: { } b, Action: { } a, Canonical: { } c, Members: { } m }
                            ? new IpWizardEngineComposed(SubjectOf(b, null, m), a.Code, c.Hash)
                            : null;
                    },
                }, ct).ConfigureAwait(false);
            if (engineComposition is not { Failure: null } composedFromProposal || !bind.Bindable || bind.Run is null
                || !ReferenceEquals(bind.Run.InputsHash, composedFromProposal.Canonical!.Hash))
            {
                _logger.LogWarning("[IP-WIZARD] commit refused (engine path) | FamilyId: {FamilyId} | Reason: {Reason} | traceId: {TraceId}",
                    request.FamilyId, bind.Bindable ? "composition_not_bound" : bind.ReasonCode, traceId);
                return IpFamilyWizardCommitResult.RefusedWith(IpWizardCallerGate.Refusal(traceId));
            }

            composition = composedFromProposal;
        }
        else
        {
            // (1)-(2) The family and the one re-composition, under a fresh id (the inputs hash does not depend on the run id).
            composition = await ReadAndComposeAsync(request, traceId, ct).ConfigureAwait(false);
            if (composition.Failure is not null)
                return IpFamilyWizardCommitResult.RefusedWith(composition.Failure);

            // (3)-(4) The caller gate, fresh, then the run-id rule; approvers from the re-composition (b2a review K2), never a run row.
            bind = await _binding.BindAsync(new IpWizardBindRequest(caller.BearerToken,
                SubjectOf(composition.Basis!, request.MatterId, composition.Members!), composition.Action!.Code, composition.Canonical!.Hash,
                request.RunToken, null, null), ct).ConfigureAwait(false);
        }

        var action = composition.Action!;
        var basis = composition.Basis!;
        var inputs = composition.Inputs!;
        var canonical = composition.Canonical!;
        if (!bind.Bindable || bind.Run is not { } bound)
            return Refuse(basis, "not_bindable");
        var callerId = bound.CallerId;

        var runId = bound.RunId.ToString("D");
        var members = Compose(inputs with { RunId = runId });

        // (5) All or nothing, before any write. On the engine path an invalid office and a walled duplicate are the one generic refusal.
        if (members.FirstOrDefault(m => m.OfficeId is null) is { } unknown)
            return enginePath ? Refuse(basis, "office_unknown") : InvalidOffice(basis, unknown.Index, "office_unknown");
        var walled = await WalledDuplicateAsync(basis.FamilyId, bound.RunId, inputs, members, traceId, ct).ConfigureAwait(false);
        if (walled.Failure is not null)
            return enginePath ? Refuse(basis, "walled_check_failed") : IpFamilyWizardCommitResult.RefusedWith(walled.Failure);
        if (walled.Value is { } walledIndex)
            return enginePath ? Refuse(basis, "walled_duplicate") : InvalidOffice(basis, walledIndex, "walled_duplicate");
        var stage = await ReadPlannedStageAsync(basis.IpType, traceId, ct).ConfigureAwait(false);
        if (stage.Failure is not null)
            return IpFamilyWizardCommitResult.RefusedWith(stage.Failure);
        var serverNames = await ServerNamedPurposesAsync(members, ct).ConfigureAwait(false);

        // (6) The run row: the audit anchor, written before any member right (uac-r2 037b condition 1).
        IpWizardRunStartResult start;
        try
        {
            // K4: the bound run and the ONE factory's canonical inputs (the row's hash is the bind's); no raw id, action or JSON.
            start = await _runs.StartAsync(bound, canonical, members.Count, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[IP-WIZARD] commit: the run row could not be started | Run: {RunRef} | traceId: {TraceId}",
                IpWizardRunTokenProtector.RunReference(bound.RunId), traceId);
            return IpFamilyWizardCommitResult.RefusedWith(IpLookupEndpoints.Problem(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.CheckFailed,
                "The run could not be started. Nothing was written; try again in a few minutes.", traceId));
        }

        if (start.Run is not { } run || start.Outcome is not (IpWizardRunStartOutcome.Created or IpWizardRunStartOutcome.Existing))
            return Refuse(basis, "run_" + start.Outcome.ToString().ToLowerInvariant());

        // Task 037b b2c (uac-r2 run token item 5; run-binding items 2-4): a run another person started is COMPLETION ONLY. This caller passed
        // the full caller gate fresh, as themselves, before the token was read (BindAsync); the inputs are the run's own (the hash re-derived
        // from this call's re-composition is the token's and the row's: IpWizardRunWriter.Matches), and the members are this call's
        // re-composition, never the client's. Only a run that is still open is completed: Started or Completing (stalled), or Completed
        // (nothing written). A Failed run, and any other status, is the one generic refusal: its starter re-drives it, never a completer.
        // The starter stays the run's requester (the decider); the completer is the writer's to stamp, and only at Completed (b3).
        var completion = start.Outcome == IpWizardRunStartOutcome.Existing && run.RequestedBy != callerId;
        if (completion && run.Status is not (IpWizardRunStatus.Started or IpWizardRunStatus.Completing or IpWizardRunStatus.Completed))
            return Refuse(basis, "run_not_completable");

        var creates = new IpWizardMemberCreateResult?[members.Count];
        var settled = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var mismatched = members.Where(m => m.Status == IpWizardMemberStatus.CannotCreate && m.Detail == RunKeyMismatchDetail).Select(m => m.Index).ToHashSet();

        // b2c (uac-r2 b1 review K2): on a completion, members this run already created that the COMPLETER cannot read. The re-composition is
        // read as the completer, so such a member looks still to be created; an application read of this run's rights in this family settles
        // it, with the run-key match hardened as for the caller's rows (F4). It is not created again, and the completer is told only "already
        // created", with no id; the application's rows decide the run's progress only and are never returned. The run key's alternate key,
        // not this read, keeps a member single: a member this read does not find is created and the key settles a race (no check-then-create).
        // The starter's own commit and retries are unchanged (b2b: a run-key refusal the starter cannot read is a fault, F2).
        // uac-r2 b2c pass 1: (F2-1) every member with a member key is settled, whatever the completer's own reads made of it (a member hidden
        // from the completer may compose as Ready, a warned or refused duplicate, or cannot-evaluate-yet), except a member the completer
        // already reads as created and the run-key mismatch the composition refused: a completion never drops a member of the run from the
        // row's list or its count. (F1-1) A confirm read that fails, or any member it does not confirm, refuses the WHOLE completion with the
        // one generic refusal, before the Completed answer and before any create: nothing is written and the run's status is unchanged.
        var hidden = new Dictionary<string, Guid>(StringComparer.Ordinal);
        // uac-r2 b2c pass 1 rulings, round 2 (point 2: a completer never fails the starter's run): when the completer's OWN reads show a
        // right under a member's run key that is not the member (b2b F4(a), the composition's run-key mismatch), the completion is the same
        // one generic refusal as a failed confirm read, before the Completed answer and before any create: nothing is written, no progress,
        // and the run's status is unchanged. The starter's own commit keeps the b2b path (member refused, run Failed, re-driven by them).
        if (completion && mismatched.Count > 0)
            return Refuse(basis, CompletionConfirmFailedReason);
        if (completion && !await SettleUnreadableAsync(members.Where(m => m.MemberKey is not null && m.Status != IpWizardMemberStatus.AlreadyCreated
                                                                          && !mismatched.Contains(m.Index)).ToList()).ConfigureAwait(false))
        {
            return Refuse(basis, CompletionConfirmFailedReason);
        }

        // A completed run is final: write nothing; report only what the caller reads (the re-composition, read as the caller), never the row.
        if (run.Status == IpWizardRunStatus.Completed)
        {
            _logger.LogInformation("[IP-WIZARD] commit of a completed run: nothing written | Run: {RunRef} | traceId: {TraceId}",
                IpWizardRunTokenProtector.RunReference(bound.RunId), traceId);
            return new IpFamilyWizardCommitResult(runId, basis.FamilyId, IpWizardJobState.Completed, members.Select(m => MemberOf(m, forTheRow: false)).ToList());
        }

        // (7) The member rights, bounded parallel; members this run already created are not touched.
        var toCreate = members.Where(m => m.Status is IpWizardMemberStatus.Ready or IpWizardMemberStatus.CannotEvaluateYet
                                          && !mismatched.Contains(m.Index) && (m.MemberKey is not { } key || !hidden.ContainsKey(key))).ToList();
        await Parallel.ForEachAsync(toCreate, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelCreates, CancellationToken = ct },
            async (member, token) => creates[member.Index] = await _members.CreateAsync(bound, SpecOf(member), caller, traceId, token).ConfigureAwait(false))
            .ConfigureAwait(false);

        // A member another request created first (the run key's alternate key refuses the second) is this run's: re-read as the caller.
        // uac-r2 b2b pass 1 (F4, F2): run-key matching hardened. A right is this member's only when it is of this family (the read's filter)
        // AND has the member's parent, office and filing type; any other right under the key refuses the member (check failed) and leaves
        // the run Failed. A failed re-read is logged, and a member the run key refused with no matching right settled is a fault.
        if (creates.Any(c => c is { Outcome: not IpWizardMemberCreateOutcome.Created }))
        {
            var reread = await RunRightsAsCallerAsync(runId, basis.FamilyId, traceId, ct).ConfigureAwait(false);
            foreach (var m in members.Where(m => m.MemberKey is not null && creates[m.Index] is { Outcome: not IpWizardMemberCreateOutcome.Created }))
            {
                if (reread?.TryGetValue(m.MemberKey!, out var right) != true)
                    continue;
                if (right!.ParentId == m.ParentRightId && right.OfficeId == m.OfficeId && right.FilingTypeId == m.FilingTypeId)
                    settled[m.MemberKey!] = right.Id;
                else
                    mismatched.Add(m.Index);
            }

            // b2c: on a completion, a member the run key refused that the completer's re-read does not show was created by a concurrent request
            // of this run as a right the completer cannot read: settled as above, from the application's rows, never returned. uac-r2 b2c
            // pass 1 (F1-1): when the application's read fails, or does not confirm every such member, the completion is the one generic
            // refusal; no progress is written, so the run's status stays as it is (never Failed on the completer's account). The rights this
            // call created stand (each idempotent per run key) and the next commit of the run settles them.
            if (completion)
            {
                var unsettled = members.Where(m => m.MemberKey is { } k && !settled.ContainsKey(k) && !mismatched.Contains(m.Index)
                                                   && creates[m.Index] is { Outcome: IpWizardMemberCreateOutcome.AlreadyExists }).ToList();
                if (!await SettleUnreadableAsync(unsettled).ConfigureAwait(false) || unsettled.Any(m => !hidden.ContainsKey(m.MemberKey!)))
                    return Refuse(basis, CompletionConfirmFailedReason);
            }
        }

        foreach (var index in mismatched)
        {
            _logger.LogWarning("[IP-WIZARD] commit: a member's run key is held by a right that is not the member | Run: {RunRef} | Member: {Index} | Code: {Code} | traceId: {TraceId}",
                IpWizardRunTokenProtector.RunReference(bound.RunId), index, IpErrorCodes.CheckFailed, traceId);
        }

        // The caller's answer (rights the caller reads only) and the row's member list (every right of the run, for the b3 job) differ only
        // in the right id of a member the caller cannot read.
        var report = members.Select(m => MemberOf(m, forTheRow: false)).ToList();
        var rowReport = members.Select(m => MemberOf(m, forTheRow: true)).ToList();
        var faulted = mismatched.Count > 0 || members.Any(m =>
            creates[m.Index] is { Outcome: IpWizardMemberCreateOutcome.Faulted or IpWizardMemberCreateOutcome.AlreadyExists }
            && !settled.ContainsKey(m.MemberKey!) && !hidden.ContainsKey(m.MemberKey!));

        // uac-r2 b2c pass 1 rulings, round 2 (point 2): a completion never writes Failed on the starter's run. What is left that would fault it
        // after the creates, a run-key mismatch in the completer's own re-read (F4(a)) or a member create that faulted (a transient answer), is
        // the one generic refusal with no progress written: the run's status is unchanged and the completer may retry. The rights this call
        // created stand (each idempotent per run key) and the next commit of the run, by its starter or a completer, settles them (K1).
        if (completion && faulted)
            return Refuse(basis, mismatched.Count > 0 ? CompletionConfirmFailedReason : MemberCreateFailedReason);

        // (8) The progress, set by the server (K3).
        var status = faulted ? IpWizardRunStatus.Failed : IpWizardRunStatus.Completing;
        var jobState = faulted ? IpWizardJobState.Failed : IpWizardJobState.LinksPending;
        var membersJson = MembersJsonOf(members, rowReport);
        // F2: progress is written whenever it differs from the row, the member list included, even when nothing was created this time.
        if (toCreate.Count > 0 || run.Status != status || !string.Equals(run.MembersJson, membersJson, StringComparison.Ordinal))
        {
            var progress = new IpWizardRunProgress(
                status, rowReport.Count(r => r.RightId is not null), membersJson, LinksPending: true, run.Attempts + 1,
                faulted ? MemberCreateFailedReason : null,
                // uac-r2 b2c pass 1 (F4-1, ruling c): a completion's progress names its completer, the server-resolved caller; the writer keeps
                // the first one on the row as the pending completer and stamps it only when the run reaches Completed (the b3 job). The
                // starter's own progress names none.
                CompletedBy: completion ? callerId : null);
            IpWizardRunRow? failedWritten = null;
            try
            {
                var written = await _runs.UpdateProgressAsync(run, progress, ct).ConfigureAwait(false);
                if (status == IpWizardRunStatus.Failed)
                    failedWritten = written;
            }
            catch (System.Data.DBConcurrencyException)
            {
                // K-b2b-1: another submit of this run recorded its progress first (the row version moved). The members stand (each exactly
                // once, per run key); the writer re-reads the run, moves a Failed or Started run to Completing when THIS call settled every
                // member (K2: a faulted submit that won the race never leaves the run Failed while every member exists), and the answer is
                // the run's real state, not this call's lost write.
                try
                {
                    jobState = JobStateOf(await _runs.SettleAfterConflictAsync(bound.RunId, progress, ct).ConfigureAwait(false));
                }
                catch (Exception reread) when (reread is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogWarning(reread, "[IP-WIZARD] commit: the run's state could not be re-read | Run: {RunRef} | traceId: {TraceId}",
                        IpWizardRunTokenProtector.RunReference(bound.RunId), traceId);
                    jobState = IpWizardJobState.Failed;
                }

                _logger.LogInformation("[IP-WIZARD] commit: another submit recorded the run's progress first | Run: {RunRef} | JobState: {JobState} | traceId: {TraceId}",
                    IpWizardRunTokenProtector.RunReference(bound.RunId), jobState, traceId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The members stand (each idempotent per run key); the row keeps its earlier status, and a retry re-drives the run.
                _logger.LogWarning(ex, "[IP-WIZARD] commit: the run's progress could not be recorded | Run: {RunRef} | traceId: {TraceId}",
                    IpWizardRunTokenProtector.RunReference(bound.RunId), traceId);
                jobState = IpWizardJobState.Failed;
            }

            // uac-r2 b3b pass-1 pre-review ruling 2 (2026-12-15): this commit wrote the run Failed, so the Failed run's Decision Record follows,
            // best effort, as the job writes its own. The row is the one the run writer answered (uac-r2 b3b pass 1, F3): built by the writer
            // from its own read of the row with the columns it wrote, so its requester (the decider) is the stored one, never this caller's
            // claim, and nothing here builds or edits it. A Failed progress names no completer. The record is written after Failed is
            // committed, so not under this request's token (pass 1, F2): nothing here changes the commit's outcome or answer.
            if (failedWritten is not null)
                await RecordFailedAsync(bound.RunId, failedWritten).ConfigureAwait(false);
        }

        if (jobState == IpWizardJobState.LinksPending)
            await RunCompletionJobSeam(bound.RunId, traceId, ct).ConfigureAwait(false);

        _logger.LogInformation(
            "[IP-WIZARD] commit run {RunRef} family {FamilyId}: {Members} members ({Created} created, {Planned} planned, {Already} already created, " +
            "{Refused} refused), job {JobState}, in {ElapsedMs} ms (traceId={TraceId})",
            IpWizardRunTokenProtector.RunReference(bound.RunId), basis.FamilyId, report.Count, Count(IpWizardCommitMemberStatus.Created),
            Count(IpWizardCommitMemberStatus.Planned), Count(IpWizardCommitMemberStatus.AlreadyCreated), Count(IpWizardCommitMemberStatus.Refused),
            jobState, clock.ElapsedMilliseconds, traceId);
        return new IpFamilyWizardCommitResult(runId, basis.FamilyId, jobState, report);

        int Count(string s) => report.Count(r => r.Status == s);

        // One member's answer. A member of this run the caller cannot read is "already created" with its right id on the run row only
        // (forTheRow), never in the caller's answer (uac-r2 run-binding item 4: no ids or numbers of rows the caller cannot read).
        IpFamilyWizardCommitMember MemberOf(IpFamilyWizardMemberPreview m, bool forTheRow)
        {
            if (mismatched.Contains(m.Index))
                return new(m.Index, m.RunKey, IpWizardCommitMemberStatus.Refused, null, IpErrorCodes.CheckFailed);
            if (m.MemberKey is { } key && hidden.TryGetValue(key, out var unreadable))
                return new(m.Index, m.RunKey, IpWizardCommitMemberStatus.AlreadyCreated, forTheRow ? unreadable : null, null);
            return Report(m, creates[m.Index], settled);
        }

        // b2c: settles each candidate against this run's rights as the application reads them: the member's own right (parent, office and
        // filing type) is recorded as unreadable by the caller. uac-r2 b2c pass 1 (F1-1): returns false, settling nothing, when the read
        // fails or any right under a candidate's run key is not that member (F4's match); the completion is then refused as a whole, never
        // carried on member by member. Called on a completion only. Ids and counts only in logs.
        async Task<bool> SettleUnreadableAsync(IReadOnlyList<IpFamilyWizardMemberPreview> candidates)
        {
            if (candidates.Count == 0)
                return true;
            var asApplication = await RunRightsAsApplicationAsync(runId, basis.FamilyId, traceId, ct).ConfigureAwait(false);
            if (asApplication is null)
                return false;
            var found = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var m in candidates)
            {
                if (m.MemberKey is not { } key || !asApplication.TryGetValue(key, out var right))
                    continue;
                if (right.ParentId != m.ParentRightId || right.OfficeId != m.OfficeId || right.FilingTypeId != m.FilingTypeId)
                {
                    _logger.LogWarning("[IP-WIZARD] commit: a member's run key is held by a right that is not the member | Run: {RunRef} | Member: {Index} | traceId: {TraceId}",
                        IpWizardRunTokenProtector.RunReference(bound.RunId), m.Index, traceId);
                    return false;
                }

                found[key] = right.Id;
            }

            foreach (var (key, id) in found)
                hidden[key] = id;
            if (found.Count > 0)
            {
                _logger.LogInformation("[IP-WIZARD] commit: members of this run the caller cannot read are already created | Run: {RunRef} | Count: {Count} | traceId: {TraceId}",
                    IpWizardRunTokenProtector.RunReference(bound.RunId), found.Count, traceId);
            }

            return true;
        }

        IpWizardMemberSpec SpecOf(IpFamilyWizardMemberPreview m) => new(
            m.MemberKey!, m.OfficeId!.Value, basis.IpType, m.FilingTypeId!.Value, m.ParentRightId,
            stage.Value, m.Purpose!, request.MatterId, m.ApprovedByUserId, m.ApprovedOn, m.TargetFilingDate, m.Facts,
            serverNames.Contains(m.Purpose!) ? IpWizardMemberWriter.NameOf(m.FilingTypeCode!, m.Office, m.Ordinal) : null);

        IpFamilyWizardCommitResult Refuse(WizardBasis b, string reason)
        {
            _logger.LogWarning("[IP-WIZARD] commit refused | FamilyId: {FamilyId} | BasisRightId: {BasisRightId} | Reason: {Reason} | traceId: {TraceId}",
                b.FamilyId, b.Id, reason, traceId);
            return IpFamilyWizardCommitResult.RefusedWith(IpWizardCallerGate.Refusal(traceId));
        }

        IpFamilyWizardCommitResult InvalidOffice(WizardBasis b, int index, string reason)
        {
            _logger.LogWarning("[IP-WIZARD] commit refused before any write | FamilyId: {FamilyId} | Member: {Index} | Reason: {Reason} | traceId: {TraceId}",
                b.FamilyId, index, reason, traceId);
            return IpFamilyWizardCommitResult.RefusedWith(InvalidOfficeRefusal(index, traceId));
        }
    }

    /// <summary>The caller gate's subject of a composition: its family and basis right, the matter, and the approvers the composition carries
    /// (b2a review K2: never a run row).</summary>
    private static IpWizardGateSubject SubjectOf(WizardBasis basis, Guid? matterId, IReadOnlyList<IpFamilyWizardMemberPreview> composed) =>
        new(basis.FamilyId, basis.Id, matterId,
            composed.Where(m => m.ApprovedByUserId is not null).Select(m => m.ApprovedByUserId!.Value).Distinct().ToList(),
            composed.Where(m => m.ApprovedByContactId is not null).Select(m => m.ApprovedByContactId!.Value).Distinct().ToList());

    /// <summary>The refusal codes of a member whose office is not valid for the filing type the server chose (or that no filing type fits).</summary>
    private static readonly IReadOnlySet<string> OfficeNotValidForFilingType = new HashSet<string>(StringComparer.Ordinal)
    {
        IpRefusalCodes.FilingTypeInvalidAtOffice, IpRefusalCodes.FilingTypeGenericShadowed, IpRefusalCodes.IpTypeMismatch,
        IpRefusalCodes.MemberFilingTypeAmbiguous, IpErrorCodes.RecordNotFound,
    };

    /// <summary>
    /// Task 037b engine path ("stricter form", uac-r2 2026-12-11, item 5): the members of an engine intent's proposal, composed EXACTLY as the
    /// preview composes a request (<see cref="ReadAndComposeAsync"/>: the basis right as the caller, reference data as the application), from a
    /// request the server builds: the proposal's basis right, the engine's wizard action, the proposal's offices in order, and the client's
    /// approvals by member key (stricter form item 4). Any failure is a composition with a <see cref="Composition.Failure"/> (the binding then
    /// refuses): a read, a basis right outside the family, an office not valid for its filing type, a filing type or member key other than the
    /// proposal's, an approval for a key the proposal does not name. Called only from the binding, after the engine answered Known.
    /// </summary>
    private async Task<Composition> ComposeEngineProposalAsync(
        IpFamilyWizardRequest request, EngineRunConfirmationResult.Known known, string traceId, CancellationToken ct)
    {
        var refused = new Composition(IpWizardCallerGate.Refusal(traceId));
        var proposal = known.Proposal;
        if (proposal.Members.IsDefaultOrEmpty || proposal.Members.Length > MaxMembers)
            return Logged(refused, "proposal_size");

        var approvals = (request.Approvals ?? []).ToDictionary(a => a.MemberKey!, StringComparer.Ordinal);
        var proposedKeys = proposal.Members.Select(m => m.MemberKey).ToHashSet(StringComparer.Ordinal);
        if (approvals.Keys.Any(k => !proposedKeys.Contains(k)))
            return Logged(refused, "approval_for_unproposed_member");

        var synthetic = new IpFamilyWizardRequest(proposal.BasisRightId, known.WizardAction, proposal.Members
            .Select(m => new IpFamilyWizardMemberRequest(m.OfficeCode,
                ApprovedByUserId: approvals.TryGetValue(m.MemberKey, out var a) ? a.ApprovedByUserId : null,
                ApprovedOn: approvals.TryGetValue(m.MemberKey, out var on) ? on.ApprovedOn : null))
            .ToList());
        if (ShapeProblem(synthetic) is not null)
            return Logged(refused, "proposal_shape");

        var composition = await ReadAndComposeAsync(synthetic, traceId, ct).ConfigureAwait(false);
        if (composition.Failure is not null)
            return Logged(refused, "proposal_read_failed");
        if (composition.Basis!.FamilyId != known.FamilyId)
            return Logged(refused, "basis_outside_family");

        var members = composition.Members!;
        for (var i = 0; i < members.Count; i++)
        {
            var (member, proposed) = (members[i], proposal.Members[i]);
            if (member.OfficeId is null || (member.ErrorCode is { } code && OfficeNotValidForFilingType.Contains(code))
                || !string.Equals(member.FilingTypeCode, proposed.FilingTypeCode, StringComparison.Ordinal)
                || !string.Equals(member.MemberKey, proposed.MemberKey, StringComparison.Ordinal))
            {
                return Logged(refused, "proposal_member_not_composable");
            }
        }

        return composition;

        Composition Logged(Composition answer, string reason)
        {
            _logger.LogWarning("[IP-WIZARD] engine proposal not composed | FamilyId: {FamilyId} | Reason: {Reason} | traceId: {TraceId}",
                known.FamilyId, reason, traceId);
            return answer;
        }
    }

    /// <summary>
    /// THE refusal of a member office the commit cannot create at: an unknown office and an open duplicate the caller cannot read (walled) give
    /// this same code, status and text (uac-r2 2026-12-11, walled duplicate), and nothing is written. Indistinguishable in body; inferable
    /// against the preview by family writers (uac-r2 b2b pass 1 K1, accepted known limit).
    /// </summary>
    internal static IResult InvalidOfficeRefusal(int index, string traceId) =>
        IpLookupEndpoints.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.WizardRequestInvalid,
            $"members[{index}].office is not an office a member of this run can be created at. Nothing was written.", traceId);

    /// <summary>
    /// The stable code a committed member may carry (task 037b b2b): a code on the wizard record's storable list
    /// (<c>DecisionRecordWriter.IpFamilyWizardStorableRefusalCodes</c>, uac-r2 037a) as it is; any other refusal, and a fault, as
    /// <see cref="IpErrorCodes.CheckFailed"/>. No walled-, hidden- or access-specific code reaches a caller.
    /// </summary>
    internal static string MemberErrorCodeOf(string? code) =>
        code is not null && Sprk.Bff.Api.Services.Signals.DecisionRecordWriter.IpFamilyWizardStorableRefusalCodes.Contains(code)
            ? code
            : IpErrorCodes.CheckFailed;

    /// <summary>
    /// The job state a run's stored status answers (task 037b K-b2b-1): Completing = links pending, Completed = completed; Failed, Started
    /// (no progress recorded yet) and a run with no readable row = failed, which a retry of the same commit re-drives.
    /// </summary>
    internal static string JobStateOf(IpWizardRunStatus status) => status switch
    {
        IpWizardRunStatus.Completing => IpWizardJobState.LinksPending,
        IpWizardRunStatus.Completed => IpWizardJobState.Completed,
        _ => IpWizardJobState.Failed,
    };

    /// <summary>The detail of a member whose run key is held by a right that is not the member (F4): refused, check failed, run Failed.</summary>
    internal const string RunKeyMismatchDetail = "this member could not be checked; nothing was created for it";

    /// <summary>One member's answer, from the server's re-composition and this call's create (or none).</summary>
    private static IpFamilyWizardCommitMember Report(
        IpFamilyWizardMemberPreview m, IpWizardMemberCreateResult? create, IReadOnlyDictionary<string, Guid>? settled)
    {
        if (m.Status == IpWizardMemberStatus.AlreadyCreated)
            return new(m.Index, m.RunKey, IpWizardCommitMemberStatus.AlreadyCreated, m.ExistingRightId, null);
        if (m.Status == IpWizardMemberStatus.NeedsConfirmation)
            return new(m.Index, m.RunKey, IpWizardCommitMemberStatus.Refused, null, IpErrorCodes.MemberPossibleDuplicate);
        if (m.Status == IpWizardMemberStatus.CannotCreate)
            return new(m.Index, m.RunKey, IpWizardCommitMemberStatus.Refused, null, MemberErrorCodeOf(m.ErrorCode));
        if (create is { Outcome: IpWizardMemberCreateOutcome.Created, RightId: { } id })
        {
            return m.Status == IpWizardMemberStatus.CannotEvaluateYet
                ? new(m.Index, m.RunKey, IpWizardCommitMemberStatus.Planned, id, MemberErrorCodeOf(m.ErrorCode))
                : new(m.Index, m.RunKey, IpWizardCommitMemberStatus.Created, id, null);
        }

        if (m.MemberKey is { } key && settled is not null && settled.TryGetValue(key, out var existing))
            return new(m.Index, m.RunKey, IpWizardCommitMemberStatus.AlreadyCreated, existing, null);
        // uac-r2 b2b pass 1 (F2): the run key refused this create but no matching right of this run was settled (re-read failed, or not
        // readable as the caller): a fault, not "already created"; the run stays Failed and a retry re-drives it. (b2c: on a completion, a
        // right of this run the completer cannot read is settled from the application's rows before this, in CommitAsync.)
        return new(m.Index, m.RunKey, IpWizardCommitMemberStatus.Refused, null,
            create is { Outcome: IpWizardMemberCreateOutcome.Refused } ? MemberErrorCodeOf(create.RefusalCode) : IpErrorCodes.CheckFailed);
    }

    /// <summary>The run row's member list (a JSON array): per member its index, member key, right, status, code and whether its links are pending.</summary>
    internal static string MembersJsonOf(IReadOnlyList<IpFamilyWizardMemberPreview> members, IReadOnlyList<IpFamilyWizardCommitMember> report) =>
        System.Text.Json.JsonSerializer.Serialize(report.Select(r => new
        {
            index = r.Index,
            memberKey = members[r.Index].MemberKey,
            rightId = r.RightId,
            status = r.Status,
            code = r.ErrorCode,
            linksPending = r.RightId is not null,
        }));

    /// <summary>
    /// Task 037b b3b (uac-r2 b3b pass-1 pre-review ruling 2, 2026-12-15): the Decision Record of a run this commit wrote Failed (a member create
    /// faulted), through <see cref="IpWizardDecisionRecorder.RecordAsync"/> (the writer's one caller; this is one of its two pinned callers),
    /// keyed on (run, Failed) with no completer; the share follows Written and AlreadyRecorded. Best effort: a refusal or a fault is logged as
    /// <see cref="IpWizardRunCompletionJobHandler.FailedRecordNotWrittenCode"/> with the run reference only and never reaches the caller; the
    /// starter's re-drive and the stalled-run sweep (DEF-26 #4278 item 2) go on through the same writer. uac-r2 b3b pass 1 (F2): the Failed
    /// status is committed before this runs, so the record is written under <see cref="CancellationToken.None"/> (as the share is), never the
    /// request's token: a caller who closes the wizard neither loses the record silently nor turns the commit's answer into a throw.
    /// </summary>
    private async Task RecordFailedAsync(Guid runId, IpWizardRunRow failed)
    {
        try
        {
            if (await IpWizardDecisionRecorder.RecordAsync(runId, failed, _records, _shares, _logger, CancellationToken.None).ConfigureAwait(false) is null)
                return;
        }
        catch (Exception)
        {
            // Falls through to the one log line below: the code and the run reference only. Every fault, a timeout's cancellation included.
        }

        _logger.LogWarning("[IP-WIZARD] commit: the Failed run's Decision Record was not written | Run: {RunRef} | Code: {Code}",
            IpWizardRunTokenProtector.RunReference(runId), IpWizardRunCompletionJobHandler.FailedRecordNotWrittenCode);
    }

    /// <summary>
    /// Task 037b b3a: submits the run's ADR-004 completion job (<see cref="IpWizardRunCompletionJobHandler"/>: the priority links, each member's
    /// links marked complete, the run Completed or Failed). The message carries the run key only; the job re-reads everything from the run row.
    /// Called whenever a commit leaves the run Completing (links pending), so a retried commit re-submits it (the job is idempotent per run
    /// key). A submit that fails is logged and the answer stays "links pending": the next commit of the run submits again (a run nobody
    /// commits again waits for the stalled-run sweep, DEF-26 item 2).
    /// </summary>
    private async Task RunCompletionJobSeam(Guid runId, string traceId, CancellationToken ct)
    {
        try
        {
            await _jobs.SubmitJobAsync(IpWizardRunCompletionJobHandler.CreateJob(runId, traceId), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-WIZARD] commit: the run's completion job could not be submitted ({ExceptionType}) | Run: {RunRef} | traceId: {TraceId}",
                ex.GetType().Name, IpWizardRunTokenProtector.RunReference(runId), traceId);
        }
    }

    /// <summary>
    /// The first member with an open right of the family at its parent, office and filing type that the CALLER cannot read (a walled duplicate),
    /// read as the application (uac-r2 2026-12-11): its index, or <c>null</c>. A right of this run is not a duplicate of its own member. One
    /// page or fail closed.
    /// </summary>
    private async Task<Read<int?>> WalledDuplicateAsync(
        Guid familyId, Guid runId, WizardInputs inputs, IReadOnlyList<IpFamilyWizardMemberPreview> members, string traceId, CancellationToken ct)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition(IpFamilyInvariant.FamilyColumn, ConditionOperator.Equal, familyId);
        var read = await ReadReferenceAsync(RightTable,
            [RightIdColumn, IpClassification.ParentColumn, IpIdentity.OfficeColumn, IpIdentity.FilingTypeColumn, IpStatus.LifecycleColumn, FilingBatchColumn],
            filter, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new(null, read.Failure);

        var readable = inputs.FamilyRights.Select(r => r.Id).ToHashSet();
        var run = runId.ToString("D");
        var hidden = read.Value!
            .Where(r => !readable.Contains(r.Id) && r.Id != inputs.Basis.Id)
            .Where(r => IpFilingTypeReader.NumberOf(r, IpStatus.LifecycleColumn) != IpStatus.ClosedLifecycle)
            .Where(r => !string.Equals(IpFilingTypeReader.TextOf(r, FilingBatchColumn), run, StringComparison.OrdinalIgnoreCase))
            .Select(r => (Parent: IpFilingTypeReader.LookupOf(r, IpClassification.ParentColumn), Office: IpFilingTypeReader.LookupOf(r, IpIdentity.OfficeColumn),
                FilingType: IpFilingTypeReader.LookupOf(r, IpIdentity.FilingTypeColumn)))
            .ToHashSet();
        var walled = members
            .Where(m => m.Status is not (IpWizardMemberStatus.CannotCreate or IpWizardMemberStatus.AlreadyCreated))
            .FirstOrDefault(m => hidden.Contains((m.ParentRightId, m.OfficeId, m.FilingTypeId)));
        return new(walled?.Index, null);
    }

    /// <summary>
    /// The purposes whose members get the server's <c>sprk_name</c> (<see cref="IpWizardMemberWriter.NameOf"/>): every purpose whose mapping
    /// profile does not copy into <c>sprk_name</c>, or whose profile could not be read. Mapping is fill-only, so a server name would stop a
    /// profile from filling it; a missing profile never leaves a member unnamed.
    /// </summary>
    private async Task<IReadOnlySet<string>> ServerNamedPurposesAsync(IReadOnlyList<IpFamilyWizardMemberPreview> members, CancellationToken ct)
    {
        var purposes = members.Where(m => m.Purpose is not null).Select(m => m.Purpose!).Distinct(StringComparer.Ordinal).ToList();
        var fields = await Task.WhenAll(purposes.Select(p => ReadCopiedFieldsAsync(p, ct))).ConfigureAwait(false);
        return purposes.Zip(fields)
            .Where(x => x.Second is null || !x.Second.Any(f => string.Equals(f.TargetColumn, IpWizardMemberWriter.NameColumn, StringComparison.Ordinal)))
            .Select(x => x.First)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The Planned stage of <paramref name="ipType"/> (reference data, as the application): the lowest-ordered active one.</summary>
    private async Task<Read<Guid>> ReadPlannedStageAsync(long ipType, string traceId, CancellationToken ct)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition("statecode", ConditionOperator.Equal, 0);
        filter.AddCondition(IpStatus.LifecycleColumn, ConditionOperator.Equal, (int)IpFilingTypeReader.PlannedLifecycle);
        var read = await ReadReferenceAsync(IpFilingTypeReader.StageTable, ["sprk_ipstage_refid", "sprk_iptype", IpStatus.LifecycleColumn, "sprk_order"],
            filter, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new(Guid.Empty, read.Failure);

        var stage = read.Value!
            .Where(r => IpFilingTypeReader.NumberOf(r, IpStatus.LifecycleColumn) == IpFilingTypeReader.PlannedLifecycle)
            .Where(r => IpFilingTypeReader.NumberOf(r, "sprk_iptype") is not { } type || type == ipType)
            .OrderBy(r => IpFilingTypeReader.NumberOf(r, "sprk_iptype") is null ? 1 : 0)
            .ThenBy(r => IpFilingTypeReader.NumberOf(r, "sprk_order") ?? long.MaxValue)
            .ThenBy(r => r.Id)
            .FirstOrDefault();
        return stage is null
            ? new(Guid.Empty, IpLookupEndpoints.Unreadable("No Planned stage could be read for the IP type, so no member could be created.", traceId, PreviewFailedTitle))
            : new(stage.Id, null);
    }

    /// <summary>This run's rights the caller can read, by member key; empty when the read fails (the members stay as their creates answered).</summary>
    private async Task<IReadOnlyDictionary<string, ExistingRight>?> RunRightsAsCallerAsync(string runId, Guid familyId, string traceId, CancellationToken ct)
    {
        // uac-r2 b2b pass 1 (F4): only rights of THIS family, with the columns the member match compares (parent, office, filing type).
        string[] columns = [Lookup(IpClassification.ParentColumn), Lookup(IpIdentity.OfficeColumn), Lookup(IpIdentity.FilingTypeColumn), MemberKeyColumn];
        var read = await IpLookupEndpoints.ReadAsync(_user,
            $"{RightEntitySet}?$select={RightIdColumn},{string.Join(",", columns)}&$filter={FilingBatchColumn} eq '{runId}' and {Lookup(IpFamilyInvariant.FamilyColumn)} eq {familyId:D}",
            RightEntitySet, RightTable, RightIdColumn, columns, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
        {
            // F2: never silent. The members the run key refused stay unsettled, so the run is Failed and a retry re-drives it.
            _logger.LogWarning("[IP-WIZARD] commit: the run's rights could not be re-read as the caller | FamilyId: {FamilyId} | traceId: {TraceId}",
                familyId, traceId);
            return null;
        }

        return read.Rows!
            .Where(r => IpFilingTypeReader.TextOf(r, MemberKeyColumn) is not null)
            .GroupBy(r => IpFilingTypeReader.TextOf(r, MemberKeyColumn)!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First() is var r ? new ExistingRight(r.Id, IpFilingTypeReader.LookupOf(r, IpClassification.ParentColumn),
                IpFilingTypeReader.LookupOf(r, IpIdentity.OfficeColumn), IpFilingTypeReader.LookupOf(r, IpIdentity.FilingTypeColumn), null, runId, g.Key)
                : null!, StringComparer.Ordinal);
    }

    /// <summary>
    /// Task 037b b2c: this run's rights in family <paramref name="familyId"/> as the APPLICATION reads them (rows the caller may not read), by
    /// member key, with the columns the member match compares; <c>null</c> when the read fails. Used only to settle members this run already
    /// created; never returned to a caller (uac-r2 b1 review K2: answers are rebuilt from rows read as the caller). One page or fail closed.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, ExistingRight>?> RunRightsAsApplicationAsync(string runId, Guid familyId, string traceId, CancellationToken ct)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition(IpFamilyInvariant.FamilyColumn, ConditionOperator.Equal, familyId);
        filter.AddCondition(FilingBatchColumn, ConditionOperator.Equal, runId);
        var read = await ReadReferenceAsync(RightTable,
            [RightIdColumn, IpClassification.ParentColumn, IpIdentity.OfficeColumn, IpIdentity.FilingTypeColumn, MemberKeyColumn],
            filter, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
        {
            _logger.LogWarning("[IP-WIZARD] commit: the run's rights could not be read as the application | FamilyId: {FamilyId} | traceId: {TraceId}",
                familyId, traceId);
            return null;
        }

        return read.Value!
            .Where(r => IpFilingTypeReader.TextOf(r, MemberKeyColumn) is not null)
            .GroupBy(r => IpFilingTypeReader.TextOf(r, MemberKeyColumn)!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First() is var r ? new ExistingRight(r.Id, IpFilingTypeReader.LookupOf(r, IpClassification.ParentColumn),
                IpFilingTypeReader.LookupOf(r, IpIdentity.OfficeColumn), IpFilingTypeReader.LookupOf(r, IpIdentity.FilingTypeColumn), null, runId, g.Key)
                : null!, StringComparer.Ordinal);
    }

    // =====================================================================================
    // The pure composition
    // =====================================================================================

    /// <summary>The basis right as the preview reads it.</summary>
    internal sealed record WizardBasis(Guid Id, Guid FamilyId, IpFilingType FilingType, Guid? OfficeId, long IpType);

    /// <summary>A right of the family the caller can read, for the duplicate check and the retry match.</summary>
    internal sealed record ExistingRight(
        Guid Id, Guid? ParentId, Guid? OfficeId, Guid? FilingTypeId, long? Lifecycle, string? FilingBatch, string? MemberKey);

    /// <summary>One of the basis right's links the caller can read (its target readable, or an outside filing).</summary>
    internal sealed record BasisLink(
        Guid Id, Guid? ToRightId, Guid? LinkTypeId, Guid? OutsideOfficeId, string? OutsideNumber, string? OutsideDate, bool Claimed);

    /// <summary>A link type: its code and the right IP types it applies to.</summary>
    internal sealed record LinkTypeRow(Guid Id, string Code, IReadOnlyList<long> Applicable);

    /// <summary>A family inventor link (identifiers, order and share only).</summary>
    internal sealed record FamilyInventor(Guid Id, Guid? InventorId, int? Order, decimal? Share);

    /// <summary>A family ownership row.</summary>
    internal sealed record FamilyOwner(
        Guid Id, Guid? OrganizationId, Guid? ContactId, long? Role, decimal? Share, string? FromDate, string? ToDate);

    /// <summary>Everything <see cref="Compose"/> decides on, once read.</summary>
    internal sealed record WizardInputs(
        IpWizardActionMap.WizardAction Action,
        WizardBasis Basis,
        string RunId,
        IpFamilyWizardRequest Request,
        IReadOnlyList<IpFilingType> LiveFilingTypes,
        IReadOnlyList<IpOffice> Offices,
        IReadOnlyList<ExistingRight> FamilyRights,
        IReadOnlyList<BasisLink> BasisLinks,
        IReadOnlyList<LinkTypeRow> LinkTypes,
        IReadOnlyList<FamilyInventor> Inventors,
        IReadOnlyList<FamilyOwner> Owners);

    /// <summary>
    /// The members of the preview, in request order (copied fields and tasks are added after). Pure: the same inputs give the same
    /// answer. The duplicate check (design §8 v0.4.2) runs within the run (earlier members that can still be created) and against the
    /// family's open rights (lifecycle not Closed) with the same parent, office and filing type: refused on the one-per-office routes,
    /// warned on the others.
    /// </summary>
    internal static IReadOnlyList<IpFamilyWizardMemberPreview> Compose(WizardInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var action = inputs.Action;
        var basis = inputs.Basis;
        var officesByCode = inputs.Offices
            .Where(o => o.Code.Length > 0)
            .GroupBy(o => o.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var linkTypes = inputs.LinkTypes.ToDictionary(t => t.Id);
        var priority = inputs.LinkTypes.FirstOrDefault(t => string.Equals(t.Code, PriorityLinkType, StringComparison.OrdinalIgnoreCase));
        var inventors = InheritedInventors(inputs.Inventors);
        var owners = InheritedOwners(inputs.Owners);
        var choices = new Dictionary<string, IpWizardActionMap.Choice>(StringComparer.OrdinalIgnoreCase);
        var ordinals = new Dictionary<(string Office, Guid FilingType), int>();
        var creatable = new List<(int Index, Guid? Parent, Guid? Office, Guid FilingType)>();
        var result = new List<IpFamilyWizardMemberPreview>();

        var requested = inputs.Request.Members!;
        for (var index = 0; index < requested.Count; index++)
        {
            var member = requested[index];
            var code = member.Office!.Trim().ToUpperInvariant();
            var facts = (member.Facts ?? new Dictionary<string, string?>())
                .Where(f => !string.IsNullOrWhiteSpace(f.Value))
                .ToDictionary(f => f.Key, f => f.Value!.Trim(), StringComparer.OrdinalIgnoreCase);
            var preview = new IpFamilyWizardMemberPreview(
                index, code, null, IpWizardMemberStatus.CannotCreate, null, null, null, null, null, null, null, null, null, false,
                false, false, null, null, [], [], [], [], facts, member.ApprovedByUserId, member.ApprovedByContactId,
                member.ApprovedOn, member.TargetFilingDate, []);

            if (!officesByCode.TryGetValue(code, out var office))
            {
                result.Add(preview with { ErrorCode = IpErrorCodes.RecordNotFound, Detail = $"office {code} is not a known office" });
                continue;
            }

            preview = preview with { OfficeId = office.Id };
            if (!choices.TryGetValue(code, out var choice))
            {
                choice = IpWizardActionMap.Choose(action, basis.FilingType, basis.OfficeId, basis.IpType, office, inputs.LiveFilingTypes);
                choices[code] = choice;
            }

            if (choice.FilingType is not { } filingType)
            {
                result.Add(preview with { ErrorCode = choice.Finding!.Code, Detail = choice.Finding.Detail });
                continue;
            }

            // ── Filing type, parent, purpose and the run key (run id + parent + purpose + office [+ ordinal]) ─────────────────
            var parent = action.ParentIsBasis && filingType.ParentRule != IpParentRule.None ? basis.Id : (Guid?)null;
            var purpose = IpWizardActionMap.PurposeOf(action, filingType);
            var ordinal = ordinals.TryGetValue((code, filingType.Id), out var seen) ? seen + 1 : 1;
            ordinals[(code, filingType.Id)] = ordinal;
            var memberKey = $"{(parent is { } p ? p.ToString("N") : "-")}|{purpose}|{code}" +
                            (ordinal > 1 ? "|" + ordinal.ToString(CultureInfo.InvariantCulture) : string.Empty);
            preview = preview with
            {
                FilingTypeId = filingType.Id,
                FilingTypeCode = filingType.Code,
                ParentRightId = parent,
                Purpose = purpose,
                MemberKey = memberKey,
                RunKey = $"{inputs.RunId}|{memberKey}",
                Ordinal = ordinal > 1 ? ordinal : null,
            };

            // ── A retry: this run already created the member ───────────────────────────────────────────────────────────────
            if (inputs.FamilyRights.FirstOrDefault(r => r.FilingBatch == inputs.RunId && r.MemberKey == memberKey) is { } created)
            {
                // uac-r2 b2b pass 1 (F4): run-key matching hardened. The family's right under this member's run key is adopted only when
                // it IS this member (parent, office and filing type); otherwise the member is refused (check failed), nothing adopted.
                if (created.ParentId != parent || created.OfficeId != office.Id || created.FilingTypeId != filingType.Id)
                {
                    result.Add(preview with { Status = IpWizardMemberStatus.CannotCreate, ErrorCode = IpErrorCodes.CheckFailed, Detail = RunKeyMismatchDetail });
                    continue;
                }

                result.Add(preview with { Status = IpWizardMemberStatus.AlreadyCreated, ExistingRightId = created.Id });
                creatable.Add((index, parent, office.Id, filingType.Id));
                continue;
            }

            // ── Links: the basis's priority (a Paris filing) or the basis's own claimed priority claims (every other action) ──
            var links = new List<IpWizardLinkPreview>();
            if (action.PriorityToBasis)
                links.Add(new IpWizardLinkPreview(priority!.Id, priority.Code, basis.Id, null, null, null, true, null));
            else
                links.AddRange(CarriedClaimsOf(inputs));

            preview = preview with { Links = links, Inventors = inventors, Owners = owners };
            var linkRefusal = links
                .Select(l => IpLinks.Applicable(l.LinkTypeCode, basis.IpType, linkTypes[l.LinkTypeId].Applicable))
                .FirstOrDefault(f => f is not null);
            if (linkRefusal is not null)
            {
                result.Add(preview with { ErrorCode = linkRefusal.Code, Detail = linkRefusal.Detail });
                continue;
            }

            // ── The member's own classification: required links and facts decide "cannot evaluate yet" ─────────────────────
            var finding = EvaluateMember(filingType, office, basis, parent, links.Select(l => l.LinkTypeCode).ToList(), facts.Keys.ToList(),
                inputs.LiveFilingTypes);
            var status = IpWizardMemberStatus.Ready;
            if (finding is not null)
            {
                if (finding is { Kind: IpFindingKind.Refused, Code: IpRefusalCodes.RequiredFactMissing or IpRefusalCodes.RequiredLinkMissing })
                {
                    status = IpWizardMemberStatus.CannotEvaluateYet;
                    preview = preview with { ErrorCode = finding.Code, Detail = finding.Detail, CanCreatePlanned = true };
                }
                else
                {
                    result.Add(preview with { ErrorCode = finding.Code, Detail = finding.Detail });
                    continue;
                }
            }

            // ── Duplicate check: within the run, then against the family's open rights ─────────────────────────────────────
            IpWizardDuplicate? duplicate = null;
            var refused = IpWizardActionMap.DuplicateRefused(filingType);
            var code2 = refused ? IpRefusalCodes.MemberDuplicateOpen : IpRefusalCodes.MemberPossibleDuplicate;
            var earlier = creatable.FirstOrDefault(c => c.Parent == parent && c.Office == office.Id && c.FilingType == filingType.Id);
            if (earlier != default)
            {
                duplicate = new IpWizardDuplicate(code2, refused, earlier.Index, null);
            }
            else if (inputs.FamilyRights.FirstOrDefault(r => r.ParentId == parent && r.OfficeId == office.Id && r.FilingTypeId == filingType.Id
                                                              && r.Lifecycle != IpStatus.ClosedLifecycle) is { } open)
            {
                duplicate = new IpWizardDuplicate(code2, refused, null, open.Id);
            }

            if (duplicate is { Refused: true })
            {
                result.Add(preview with
                {
                    Status = IpWizardMemberStatus.CannotCreate,
                    ErrorCode = IpRefusalCodes.MemberDuplicateOpen,
                    Detail = $"a {filingType.Code} from this parent at office {code} already exists or is earlier in this run; one is allowed",
                    CanCreatePlanned = false,
                    Duplicate = duplicate,
                });
                continue;
            }

            if (duplicate is not null)
            {
                preview = preview with { Duplicate = duplicate, ConfirmationRequired = true, Confirmed = member.ConfirmPossibleDuplicate };
                if (status == IpWizardMemberStatus.Ready && !member.ConfirmPossibleDuplicate)
                    status = IpWizardMemberStatus.NeedsConfirmation;
            }

            result.Add(preview with { Status = status });
            creatable.Add((index, parent, office.Id, filingType.Id));
        }

        return result;
    }

    /// <summary>
    /// The priority claims every member of a run carries from its basis right (every action but a Paris filing): the basis right's claimed
    /// PRIORITY claims, in link id order, as <paramref name="inputs"/> hold them (read as the committer; a claim to a right the committer
    /// cannot read was left out before). None for a Paris filing, whose members claim the basis right itself. <see cref="Compose"/> gives
    /// each member these; the run's canonical inputs record them (task 037b b3a, uac-r2 ruling 2), and the run job writes only them.
    /// </summary>
    internal static IReadOnlyList<IpWizardLinkPreview> CarriedClaimsOf(WizardInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Action.PriorityToBasis)
            return [];
        var linkTypes = inputs.LinkTypes.ToDictionary(t => t.Id);
        var claims = new List<IpWizardLinkPreview>();
        foreach (var link in inputs.BasisLinks.OrderBy(l => l.Id))
        {
            if (link is not { Claimed: true, LinkTypeId: { } typeId } || !linkTypes.TryGetValue(typeId, out var type)
                || !string.Equals(type.Code, PriorityLinkType, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            claims.Add(new IpWizardLinkPreview(type.Id, type.Code, link.ToRightId, link.OutsideOfficeId, link.OutsideNumber, link.OutsideDate, true, link.Id));
        }

        return claims;
    }

    /// <summary>
    /// The write path's classification of the member as it will be created (not Planned): office and IP type, generic shadowing,
    /// the parent rule with the basis as parent, and the filing type's required links and facts.
    /// </summary>
    internal static IpFinding? EvaluateMember(
        IpFilingType filingType, IpOffice office, WizardBasis basis, Guid? parent, IReadOnlyCollection<string> linkCodes,
        IReadOnlyCollection<string> presentFacts, IReadOnlyList<IpFilingType> live) =>
        IpClassification.Evaluate(new IpClassificationInput(
            filingType, office, basis.IpType, parent is not null, parent is not null ? new IpParentInput(basis.FilingType.Code, basis.OfficeId) : null,
            IsPlanned: false, linkCodes, presentFacts, live));

    /// <summary>The family's inventor links a new member copies (task 035's planner: a right with no rows of its own takes every family row).</summary>
    private static IReadOnlyList<IpWizardInventorPreview> InheritedInventors(IReadOnlyList<FamilyInventor> family)
    {
        var rows = family.Where(r => r.InventorId is not null).ToDictionary(r => r.Id);
        var plan = IpFieldOwnership.PlanParties(
            rows.Values.Select(r => new IpFieldOwnership.PartyRow(r.Id, IpFieldOwnership.InventorKey(r.InventorId!.Value), true,
                new Dictionary<string, string?>())),
            [], IpFieldOwnership.InventorLinkValueColumns);
        return plan.Adds
            .Select(a => rows[a.Id])
            .OrderBy(r => r.Order ?? int.MaxValue)
            .ThenBy(r => r.Id)
            .Select(r => new IpWizardInventorPreview(r.Id, r.InventorId, r.Order, r.Share))
            .ToList();
    }

    /// <summary>The family's ownership rows a new member copies (task 035's planner).</summary>
    private static IReadOnlyList<IpWizardOwnerPreview> InheritedOwners(IReadOnlyList<FamilyOwner> family)
    {
        var rows = family.Where(r => r.OrganizationId is not null || r.ContactId is not null).ToDictionary(r => r.Id);
        var plan = IpFieldOwnership.PlanParties(
            rows.Values.Select(r => new IpFieldOwnership.PartyRow(r.Id, IpFieldOwnership.OwnershipKey(r.Role, r.OrganizationId, r.ContactId), true,
                new Dictionary<string, string?>())),
            [], IpFieldOwnership.OwnershipValueColumns);
        return plan.Adds
            .Select(a => rows[a.Id])
            .OrderBy(r => r.Role ?? long.MaxValue)
            .ThenBy(r => r.FromDate, StringComparer.Ordinal)
            .ThenBy(r => r.Id)
            .Select(r => new IpWizardOwnerPreview(r.Id, r.OrganizationId, r.ContactId, r.Role, r.Share, r.FromDate, r.ToDate))
            .ToList();
    }

    // =====================================================================================
    // Reads (as the caller unless named otherwise)
    // =====================================================================================

    /// <summary>A read's value, or the ProblemDetails it failed with.</summary>
    internal sealed record Read<T>(T? Value, IResult? Failure);

    private static string Lookup(string column) => IpFilingTypeReader.LookupSelect(column);

    private static FamilyInventor ToInventor(Entity row) => new(
        row.Id, IpFilingTypeReader.LookupOf(row, IpPartyRules.InventorColumn),
        IpFilingTypeReader.NumberOf(row, IpPartyRules.OrderColumn) is { } order and >= int.MinValue and <= int.MaxValue ? (int)order : null,
        DecimalOf(row, IpPartyRules.ShareColumn));

    private static FamilyOwner ToOwner(Entity row) => new(
        row.Id, IpFilingTypeReader.LookupOf(row, IpPartyRules.OrganizationColumn), IpFilingTypeReader.LookupOf(row, IpPartyRules.ContactColumn),
        IpFilingTypeReader.NumberOf(row, OwnershipRoleColumn), DecimalOf(row, IpPartyRules.ShareColumn),
        IpFilingTypeReader.TextOf(row, IpPartyRules.FromDateColumn), IpFilingTypeReader.TextOf(row, IpPartyRules.ToDateColumn));

    private static decimal? DecimalOf(Entity row, string column) =>
        decimal.TryParse(IpFilingTypeReader.TextOf(row, column), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>
    /// Every filing type of the IP type (active or not: the basis's own may be retired), read as the application (reference data; uac-r2
    /// b2a review K7); a live row the rules cannot parse is 500.
    /// </summary>
    private async Task<Read<IReadOnlyList<IpFilingType>>> ReadFilingTypesAsync(long ipType, string traceId, CancellationToken ct)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition("sprk_iptype", ConditionOperator.Equal, (int)ipType);
        var read = await ReadReferenceAsync(IpIdentity.FilingTypeTable, IpFilingTypeReader.FilingTypeColumns, filter, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new(null, read.Failure);

        var parsed = new List<IpFilingType>();
        foreach (var row in read.Value!)
        {
            if (IpFilingTypeReader.ParseFilingType(row) is { } filingType)
            {
                parsed.Add(filingType);
                continue;
            }

            if (IpFilingTypeReader.ParseLiveFilingTypes([row]) is null)
                return new(null, IpLookupEndpoints.Unreadable("A filing type could not be read, so the members could not be decided.", traceId, PreviewFailedTitle));
        }

        return new(parsed, null);
    }

    /// <summary>The active offices that carry a code, read as the application (reference data; uac-r2 b2a review K7).</summary>
    private async Task<Read<IReadOnlyList<IpOffice>>> ReadOfficesAsync(string traceId, CancellationToken ct)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition("statecode", ConditionOperator.Equal, 0);
        filter.AddCondition("sprk_st3code", ConditionOperator.NotNull);
        var read = await ReadReferenceAsync(IpFilingTypeReader.OfficeTable, IpFilingTypeReader.OfficeColumns, filter, traceId, ct).ConfigureAwait(false);
        return read.Failure is not null ? new(null, read.Failure) : new(read.Value!.Select(IpFilingTypeReader.ParseOffice).ToList(), null);
    }

    /// <summary>
    /// One reference-data list read as the application, in one page: a failed read is 503, an answer that continues on another page or does
    /// not come back is 500 <see cref="IpErrorCodes.CheckFailed"/> (never a shorter list presented as whole). The rows keep the SDK's typed
    /// values, which <see cref="IpFilingTypeReader"/>'s parsers read as they read the caller reader's text form.
    /// </summary>
    private async Task<Read<IReadOnlyList<Entity>>> ReadReferenceAsync(
        string table, string[] columns, FilterExpression filter, string traceId, CancellationToken ct)
    {
        var query = new QueryExpression(table)
        {
            ColumnSet = new ColumnSet(columns),
            Criteria = filter,
            PageInfo = new PagingInfo { Count = ReferencePageSize, PageNumber = 1 },
        };
        EntityCollection? answer;
        try
        {
            answer = await _app.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[IP-WIZARD] reference read failed | Table: {Table} | traceId: {TraceId}", table, traceId);
            return new(null, IpLookupEndpoints.Problem(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.CheckFailed,
                "Dataverse could not be reached. Try again in a few minutes.", traceId));
        }

        if (answer is null || answer.MoreRecords)
            return new(null, IpLookupEndpoints.Unreadable($"A read of {table} could not be completed in one page, so the list could not be decided.", traceId, PreviewFailedTitle));
        return new(answer.Entities.ToList(), null);
    }

    /// <summary>The page size of a reference-data read (one page is the whole list or the read fails closed).</summary>
    private const int ReferencePageSize = 5000;

    /// <summary>
    /// The family's rights the caller can read: parent, office, filing type, lifecycle and wizard run columns. The duplicate check decides on the parent and the
    /// filing type, so for each right the caller opened both must be what the application reads; one that is not, or that the application does not find, is a check
    /// that could not be completed (500 <see cref="IpErrorCodes.CheckFailed"/>), and nothing is composed. The other rights of the family are neither used nor said.
    /// </summary>
    private async Task<Read<IReadOnlyList<ExistingRight>>> ReadFamilyRightsAsync(Guid familyId, string traceId, CancellationToken ct)
    {
        string[] columns = [Lookup(IpClassification.ParentColumn), Lookup(IpIdentity.OfficeColumn), Lookup(IpIdentity.FilingTypeColumn),
            IpStatus.LifecycleColumn, FilingBatchColumn, MemberKeyColumn];
        var read = await IpLookupEndpoints.ReadAsync(_user,
            $"{RightEntitySet}?$select={RightIdColumn},{string.Join(",", columns)}&$filter={Lookup(IpFamilyInvariant.FamilyColumn)} eq {familyId:D}",
            RightEntitySet, RightTable, RightIdColumn, columns, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new(null, read.Failure);

        if (read.Rows!.Count > 0)
        {
            var ofTheFamily = new FilterExpression(LogicalOperator.And);
            ofTheFamily.AddCondition(IpFamilyInvariant.FamilyColumn, ConditionOperator.Equal, familyId);
            var stored = await ReadReferenceAsync(RightTable, [IpClassification.ParentColumn, IpIdentity.FilingTypeColumn], ofTheFamily, traceId, ct).ConfigureAwait(false);
            if (stored.Failure is not null)
                return new(null, stored.Failure);
            var storedById = stored.Value!.ToDictionary(r => r.Id);
            var different = ((string[])[IpClassification.ParentColumn, IpIdentity.FilingTypeColumn])
                .Where(c => read.Rows!.Any(r => !storedById.TryGetValue(r.Id, out var asApplication)
                                                || IpFilingTypeReader.LookupOf(r, c) != IpFilingTypeReader.LookupOf(asApplication, c))).ToList();
            if (different.Count > 0)
            {
                _logger.LogError("[IP-WIZARD] the caller's read of the family's rights is not the application's | FamilyId: {FamilyId} | Columns: {Columns} | traceId: {TraceId}",
                    familyId, string.Join(",", different), traceId);
                return new(null, IpLookupEndpoints.Unreadable("The rights of the family could not be checked, so the members could not be decided.", traceId, PreviewFailedTitle));
            }
        }

        return new(read.Rows!.Select(r => new ExistingRight(
            r.Id, IpFilingTypeReader.LookupOf(r, IpClassification.ParentColumn), IpFilingTypeReader.LookupOf(r, IpIdentity.OfficeColumn),
            IpFilingTypeReader.LookupOf(r, IpIdentity.FilingTypeColumn), IpFilingTypeReader.NumberOf(r, IpStatus.LifecycleColumn),
            IpFilingTypeReader.TextOf(r, FilingBatchColumn), IpFilingTypeReader.TextOf(r, MemberKeyColumn))).ToList(), null);
    }

    /// <summary>The basis right's links the caller can read.</summary>
    private async Task<Read<IReadOnlyList<BasisLink>>> ReadBasisLinksAsync(Guid basisId, string traceId, CancellationToken ct)
    {
        string[] columns = [Lookup(IpLinks.ToRightColumn), Lookup(IpLinks.LinkTypeColumn), Lookup(IpLinks.OutsideOfficeColumn),
            IpLinks.OutsideNumberColumn, IpLinks.OutsideDateColumn, ClaimedColumn];
        var read = await IpLookupEndpoints.ReadAsync(_user,
            $"{LinkEntitySet}?$select={LinkIdColumn},{string.Join(",", columns)}&$filter={Lookup(IpLinks.FromRightColumn)} eq {basisId:D}",
            LinkEntitySet, IpLinks.LinkTable, LinkIdColumn, columns, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new(null, read.Failure);

        return new(read.Rows!.Select(r => new BasisLink(
            r.Id, IpFilingTypeReader.LookupOf(r, IpLinks.ToRightColumn), IpFilingTypeReader.LookupOf(r, IpLinks.LinkTypeColumn),
            IpFilingTypeReader.LookupOf(r, IpLinks.OutsideOfficeColumn), IpFilingTypeReader.TextOf(r, IpLinks.OutsideNumberColumn),
            IpFilingTypeReader.TextOf(r, IpLinks.OutsideDateColumn), IpFilingTypeReader.FlagOf(r, ClaimedColumn))).ToList(), null);
    }

    /// <summary>The active link types (reference data); a code list that cannot be parsed is 500.</summary>
    private async Task<Read<IReadOnlyList<LinkTypeRow>>> ReadLinkTypesAsync(string traceId, CancellationToken ct)
    {
        string[] columns = [IpLinks.LinkTypeCodeColumn, IpLinks.ApplicableTypesColumn];
        var read = await IpLookupEndpoints.ReadAsync(_user,
            $"{LinkTypeEntitySet}?$select={LinkTypeIdColumn},{string.Join(",", columns)}&$filter=statecode eq 0",
            LinkTypeEntitySet, IpLinks.LinkTypeTable, LinkTypeIdColumn, columns, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new(null, read.Failure);

        var rows = new List<LinkTypeRow>();
        foreach (var row in read.Rows!)
        {
            var applicable = new List<long>();
            foreach (var part in IpFilingTypeReader.CodeList(IpFilingTypeReader.TextOf(row, IpLinks.ApplicableTypesColumn)))
            {
                if (!long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var type))
                    return new(null, IpLookupEndpoints.Unreadable("A link type could not be read, so the members' links could not be decided.", traceId, PreviewFailedTitle));
                applicable.Add(type);
            }

            rows.Add(new LinkTypeRow(row.Id, IpFilingTypeReader.TextOf(row, IpLinks.LinkTypeCodeColumn)?.Trim() ?? string.Empty, applicable));
        }

        return new(rows, null);
    }

    /// <summary>The family's own party rows of one table (the rows on the family, not on a right) the caller can read.</summary>
    private async Task<Read<IReadOnlyList<Entity>>> ReadFamilyRowsAsync(
        string entitySet, string table, string idColumn, string[] columns, Guid familyId, string traceId, CancellationToken ct)
    {
        var read = await IpLookupEndpoints.ReadAsync(_user,
            $"{entitySet}?$select={idColumn},{string.Join(",", columns)}" +
            $"&$filter={Lookup(IpPartyRules.FamilyColumn)} eq {familyId:D} and {Lookup(IpPartyRules.RightColumn)} eq null and statecode eq 0",
            entitySet, table, idColumn, columns, traceId, ct).ConfigureAwait(false);
        return read.Failure is not null ? new(null, read.Failure) : new(read.Rows!, null);
    }

    /// <summary>The right <paramref name="id"/> when the caller can read it; <c>null</c> when not (a right they cannot read is left out).</summary>
    private async Task<Read<Guid?>> CallerCanReadRightAsync(Guid id, string traceId, CancellationToken ct)
    {
        var read = await IpLookupEndpoints.ReadAsync(_user,
            $"{RightEntitySet}?$select={RightIdColumn}&$filter={RightIdColumn} eq {id:D}",
            RightEntitySet, RightTable, RightIdColumn, [], traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
        {
            // A caller's 403 or 404 on one target is "cannot read it": leave the claim out, never fail or reveal it.
            return read.Failure is IStatusCodeHttpResult { StatusCode: StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound }
                ? new(null, null)
                : new(null, read.Failure);
        }

        return new(read.Rows!.Count == 1 ? id : null, null);
    }

    /// <summary>
    /// The fields the purpose's profile (right to right) copies, app-only as the create pipeline reads it; <c>null</c> when the profile
    /// could not be read (the preview says so), empty when there is none.
    /// </summary>
    private async Task<IReadOnlyList<IpWizardCopiedField>?> ReadCopiedFieldsAsync(string purpose, CancellationToken ct)
    {
        try
        {
            var candidates = await _mappings
                .GetFieldMappingProfilesForPurposeWithRulesAsync(RightTable, RightTable, purpose, activeRulesOnly: true, ct)
                .ConfigureAwait(false);
            var profile = CreateTimeFieldMapping.SelectProfile(candidates, purpose);
            return AccessModelSourceColumns.SplitNeverCopied(RightTable, profile?.Rules ?? []).Applied
                .Where(r => !string.IsNullOrWhiteSpace(r.SourceField) && !string.IsNullOrWhiteSpace(r.TargetField))
                .Select(r => new IpWizardCopiedField(r.SourceField.Trim(), r.TargetField.Trim()))
                .Distinct()
                .OrderBy(f => f.TargetColumn, StringComparer.Ordinal)
                .ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[IP-WIZARD] the mapping profile for purpose {Purpose} could not be read", purpose);
            return null;
        }
    }

    /// <summary>The engine's tasks per member key (members that can be created only); <c>null</c> when the engine could not answer.</summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<IpEngineTaskPreview>>?> ReadEngineTasksAsync(
        Guid basisId, IReadOnlyList<IpFamilyWizardMemberPreview> members, CancellationToken ct)
    {
        var asked = members
            .Where(m => m.Status is not (IpWizardMemberStatus.CannotCreate or IpWizardMemberStatus.AlreadyCreated) && m.MemberKey is not null)
            .Select(m => new IpEngineMemberQuery(m.MemberKey!, m.Office, m.FilingTypeCode!, m.Purpose!))
            .ToList();
        if (asked.Count == 0)
            return new Dictionary<string, IReadOnlyList<IpEngineTaskPreview>>(StringComparer.Ordinal);

        try
        {
            var answer = await _engine.PreviewTasksAsync(basisId, asked, ct).ConfigureAwait(false);
            var keys = asked.Select(a => a.MemberKey).ToHashSet(StringComparer.Ordinal);
            // Only the members the engine was asked about: it cannot add a member to the preview.
            return answer.Where(a => keys.Contains(a.Key)).ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[IP-WIZARD] the rules engine's tasks preview failed for basis {BasisRightId}", basisId);
            return null;
        }
    }
}
