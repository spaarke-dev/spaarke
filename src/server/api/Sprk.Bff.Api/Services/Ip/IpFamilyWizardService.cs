using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Api.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.RecordCreation;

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
    private readonly ILogger<IpFamilyWizardService> _logger;

    public IpFamilyWizardService(
        IDataverseUserClient user, IGenericEntityService app, IFieldMappingDataverseService mappings, IIpEngineTasksPreview engine,
        IpWizardRunTokenProtector runTokens, ILogger<IpFamilyWizardService> logger)
    {
        _user = user;
        _app = app;
        _mappings = mappings;
        _engine = engine;
        _runTokens = runTokens;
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
        if (ShapeProblem(request) is { } problem)
            return IpLookupEndpoints.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.WizardRequestInvalid, problem, traceId);

        var clock = Stopwatch.StartNew();
        IpWizardActionMap.TryGet(request.Action, out var action);
        var basisId = request.BasisRightId!.Value;

        // ── The basis right, as the caller ───────────────────────────────────────────────────────────────────────────────
        string[] basisColumns = [Lookup(IpFamilyInvariant.FamilyColumn), Lookup(IpIdentity.FilingTypeColumn), Lookup(IpIdentity.OfficeColumn),
            IpIdentity.IpTypeColumn];
        var basisRead = await IpLookupEndpoints.ReadAsync(_user,
            $"{RightEntitySet}?$select={RightIdColumn},{string.Join(",", basisColumns)}&$filter={RightIdColumn} eq {basisId:D}",
            RightEntitySet, RightTable, RightIdColumn, basisColumns, traceId, ct).ConfigureAwait(false);
        if (basisRead.Failure is not null)
            return basisRead.Failure;
        if (basisRead.Rows!.Count != 1)
            return IpKeyFieldChange.NotFound(traceId);
        var basisRow = basisRead.Rows[0];
        var familyId = IpFilingTypeReader.LookupOf(basisRow, IpFamilyInvariant.FamilyColumn);
        var basisFilingTypeId = IpFilingTypeReader.LookupOf(basisRow, IpIdentity.FilingTypeColumn);
        var basisIpType = IpFilingTypeReader.NumberOf(basisRow, IpIdentity.IpTypeColumn);
        if (familyId is null || basisFilingTypeId is null || basisIpType is null)
        {
            return IpLookupEndpoints.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.WizardRequestInvalid,
                "The basis right has no family, filing type or IP type, so no member can be derived from it.", traceId);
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
                return failure;
        }

        var filingTypes = filingTypesTask.Result.Value!;
        if (filingTypes.FirstOrDefault(f => f.Id == basisFilingTypeId) is not { } basisFilingType)
        {
            return IpLookupEndpoints.Unreadable("The basis right's filing type could not be read, so its members could not be decided.", traceId, PreviewFailedTitle);
        }

        var basis = new WizardBasis(basisId, familyId.Value, basisFilingType, IpFilingTypeReader.LookupOf(basisRow, IpIdentity.OfficeColumn),
            basisIpType.Value);
        var linkTypes = linkTypesTask.Result.Value!;
        if (action.PriorityToBasis && !linkTypes.Any(t => string.Equals(t.Code, PriorityLinkType, StringComparison.OrdinalIgnoreCase)))
        {
            return IpLookupEndpoints.Unreadable("The priority link type could not be read, so the members' priority claims could not be decided.", traceId, PreviewFailedTitle);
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
                return target.Failure;
            if (target.Value is { } id)
                readable.Add(id);
        }

        // ── The run id (task 037b b2a, uac-r2 run token): minted by the server, or kept from the request's valid run token for this same
        // family, basis right, action AND inputs hash (a later preview of the unchanged run; uac-r2 b2a review F1). A run id the client
        // names is never read. The hash does not depend on the run id (the filing type and member key do not; the run key is not in
        // it), so it is taken from a composition under a fresh id first, and the run is re-composed under the kept id only on a match. ──
        var fresh = Guid.NewGuid();
        var inputs = new WizardInputs(
            action, basis, fresh.ToString("D"), request, filingTypes.Where(f => f.IsActive && !f.IsHidden).ToList(), officesTask.Result.Value!,
            familyRights, basisLinksTask.Result.Value!.Where(l => l.ToRightId is null || readable.Contains(l.ToRightId.Value)).ToList(), linkTypes,
            inventorsTask.Result.Value!.Select(ToInventor).ToList(), ownersTask.Result.Value!.Select(ToOwner).ToList());
        var members = Compose(inputs);
        var inputsHash = IpWizardRunInputs.HashOf(familyId.Value, basisId, action.Code, request, members);

        var earlier = _runTokens.TryRead(request.RunToken);
        var runGuid = earlier is not null && earlier.FamilyId == familyId.Value && earlier.BasisRightId == basisId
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
            familyId.Value, basisId, action.Code, inputsHash.Value));

        _logger.LogInformation(
            "[IP-WIZARD] preview run {RunRef} basis {BasisRightId} action {Action}: {Members} members ({Ready} ready, {Confirm} to confirm, " +
            "{Planned} cannot evaluate yet, {Refused} cannot create, {Created} already created) in {ElapsedMs} ms (traceId={TraceId})",
            IpWizardRunTokenProtector.RunReference(runGuid), basisId, action.Code, finished.Count, Count(IpWizardMemberStatus.Ready), Count(IpWizardMemberStatus.NeedsConfirmation),
            Count(IpWizardMemberStatus.CannotEvaluateYet), Count(IpWizardMemberStatus.CannotCreate), Count(IpWizardMemberStatus.AlreadyCreated),
            clock.ElapsedMilliseconds, traceId);

        return Results.Ok(new IpFamilyWizardPreview(runId, basisId, familyId.Value, action.Code, request.MatterId, finished, warnings, runToken, runTokenExpiresOn));

        int Count(string status) => finished.Count(m => m.Status == status);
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
                result.Add(preview with { Status = IpWizardMemberStatus.AlreadyCreated, ExistingRightId = created.Id });
                creatable.Add((index, parent, office.Id, filingType.Id));
                continue;
            }

            // ── Links: the basis's priority (a Paris filing) or the basis's own claimed priority claims (every other action) ──
            var links = new List<IpWizardLinkPreview>();
            if (action.PriorityToBasis)
            {
                links.Add(new IpWizardLinkPreview(priority!.Id, priority.Code, basis.Id, null, null, null, true, null));
            }
            else
            {
                foreach (var link in inputs.BasisLinks.OrderBy(l => l.Id))
                {
                    if (link is not { Claimed: true, LinkTypeId: { } typeId } || !linkTypes.TryGetValue(typeId, out var type)
                        || !string.Equals(type.Code, PriorityLinkType, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    links.Add(new IpWizardLinkPreview(type.Id, type.Code, link.ToRightId, link.OutsideOfficeId, link.OutsideNumber,
                        link.OutsideDate, true, link.Id));
                }
            }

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

    /// <summary>The family's rights the caller can read: parent, office, filing type, lifecycle and wizard run columns.</summary>
    private async Task<Read<IReadOnlyList<ExistingRight>>> ReadFamilyRightsAsync(Guid familyId, string traceId, CancellationToken ct)
    {
        string[] columns = [Lookup(IpClassification.ParentColumn), Lookup(IpIdentity.OfficeColumn), Lookup(IpIdentity.FilingTypeColumn),
            IpStatus.LifecycleColumn, FilingBatchColumn, MemberKeyColumn];
        var read = await IpLookupEndpoints.ReadAsync(_user,
            $"{RightEntitySet}?$select={RightIdColumn},{string.Join(",", columns)}&$filter={Lookup(IpFamilyInvariant.FamilyColumn)} eq {familyId:D}",
            RightEntitySet, RightTable, RightIdColumn, columns, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new(null, read.Failure);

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
            return (profile?.Rules ?? [])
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
