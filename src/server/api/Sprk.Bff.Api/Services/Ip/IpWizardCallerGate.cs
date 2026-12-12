using Microsoft.Xrm.Sdk;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>What the family wizard's commit or completion writes on behalf of the caller, for <see cref="IpWizardCallerGate"/>.</summary>
/// <param name="FamilyId">The basis right's family.</param>
/// <param name="BasisRightId">The basis right.</param>
/// <param name="MatterId">The matter set on every member, if any.</param>
/// <param name="ApproverUserIds">Every member's approved-by user, from the server's re-composition of the request (which the inputs hash binds
/// to the run row); never from the run row's own list, for the commit and the completion alike (uac-r2 b2a review K2).</param>
/// <param name="ApproverContactIds">Every member's approved-by contact, from the same re-composition. Refused in R1 (uac-r2 b2a ruling K5).</param>
internal sealed record IpWizardGateSubject(
    Guid FamilyId, Guid BasisRightId, Guid? MatterId, IReadOnlyCollection<Guid> ApproverUserIds, IReadOnlyCollection<Guid> ApproverContactIds);

/// <summary>The gate's answer. <see cref="ReasonCode"/> is for the server log and tests only: the response is always the one refusal.</summary>
internal sealed record IpWizardGateResult(bool Passed, string ReasonCode)
{
    internal static IpWizardGateResult Pass { get; } = new(true, "passed");

    internal static IpWizardGateResult Refuse(string reasonCode) => new(false, reasonCode);
}

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, commit route filter, approver check and run-binding item 2): THE caller gate
/// of the family wizard's commit and completion. It runs fresh, for whoever calls, before any run token is unprotected or any run is bound
/// (<see cref="IpWizardRunBinding"/>); an earlier caller's pass never carries over.
/// </summary>
/// <remarks>
/// <para><b>The checks, in order; the first failure refuses.</b></para>
/// <list type="number">
/// <item>Write on the family, as the caller (<see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync"/>: an absent and a
/// denied record take the same time).</item>
/// <item>Read and AppendTo on the basis right, as the caller.</item>
/// <item>Create on each IP table the commit writes (<see cref="CreatePrivileges"/>), as the caller (G5: check as the user, write as the app).</item>
/// <item>AppendTo on the matter, when one is named.</item>
/// <item>The caller is an enabled person who is not flagged external (<see cref="InternalShareEndpoints.ClassifyEligibility"/>, asked with
/// the Restricted rule on: IP rights are never externally visible).</item>
/// <item>The caller is not walled off the family (<see cref="SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync(string, Guid, Guid, SecureWallRecordScope, CancellationToken)"/>,
/// <see cref="SecureWallRecordScope.AsFlagged"/>: the secure veto; Walled or Unverifiable refuses).</item>
/// <item>Every approver user, re-checked now: an enabled person, not external, not an application user (the same eligibility rule), and
/// <see cref="NotificationRecipientAccess.CheckAsync"/> on the family answers Allowed (Read as that approver through the evaluator, and the
/// No Access wall on the family's governing roots). An approver id that is not a systemuser (a team, or an id with no row) is refused with
/// the same code as an ineligible user, as is any contact approver (uac-r2 b2a ruling K5: R1 has user approvers only; fail closed).</item>
/// </list>
/// <para><b>One refusal.</b> Every failure, and every fault, is <see cref="Refusal"/>: the record filter's own 403 for a family the caller
/// cannot reach, byte for byte, so the gate is not an existence oracle. The real reason is logged as a code with ids only.</para>
/// <para><b>Not checked here.</b> The Restricted veto does not read an IP right's own value
/// (notes/defer-issues.md); rights are never externally visible, which the caller-eligibility check above enforces for the caller.</para>
/// <para><b>Seams.</b> <see cref="CallerWallAsync"/> is virtual for tests of the composition, as <see cref="NotificationRecipientAccess.WallAsync"/>.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordRouteAccessAuthorizationFilter</c> (one record, one
/// operation), <see cref="CallerRecordAccessProbe"/>, <see cref="SecureShareNoAccessGuard"/>, <see cref="NotificationRecipientAccess"/> and
/// <see cref="InternalShareEndpoints.ClassifyEligibility"/>; all are called unchanged, no new access mechanism. (2) Extension: the route
/// filter answers for one record per route; the commit needs seven questions as one decision that both the commit and the completion ask
/// identically. (3) Cost of doing nothing: the commit and completion would each compose the checks, and uac-r2's binding conditions (one
/// gate, fresh for every caller, before any bind) would rest on two copies staying equal.</para>
/// </remarks>
internal class IpWizardCallerGate
{
    internal const string FamilyEntitySet = "sprk_ipfamilies";
    internal const string RightEntitySet = "sprk_iprights";
    internal const string MatterEntitySet = "sprk_matters";
    internal const string FamilyTable = IpFamilyInvariant.FamilyTable;

    /// <summary>The reason code of an approver who is not an eligible user (a disabled, external or application user, a team, a contact).</summary>
    internal const string ApproverNotEligible = "approver_not_eligible";

    /// <summary>The Create privileges the caller must hold: the member rights (commit) and their links (the run's job writes them for the caller).</summary>
    internal static readonly IReadOnlyList<string> CreatePrivileges = ["prvCreatesprk_ipright", "prvCreatesprk_iprightlink"];

    private static readonly string[] SystemUserColumns = ["isdisabled", "accessmode", "applicationid", "sprk_isexternal"];

    private readonly CallerRecordAccessProbe _probe;
    private readonly SecureShareNoAccessGuard _noAccess;
    private readonly NotificationRecipientAccess _recipients;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<IpWizardCallerGate> _logger;

    public IpWizardCallerGate(
        CallerRecordAccessProbe probe,
        SecureShareNoAccessGuard noAccess,
        NotificationRecipientAccess recipients,
        IGenericEntityService entities,
        ILogger<IpWizardCallerGate> logger)
    {
        _probe = probe;
        _noAccess = noAccess;
        _recipients = recipients;
        _entities = entities;
        _logger = logger;
    }

    /// <summary>
    /// The ONE refusal of the commit and completion: identical in code, status and text to the record filter's 403 for a basis family the
    /// caller cannot reach (<see cref="RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode"/>).
    /// </summary>
    internal static IResult Refusal(string traceId) =>
        ProblemDetailsHelper.Forbidden(
            RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode, RecordRouteAccessAuthorizationFilter.InsufficientRightsDetail, traceId);

    /// <summary>Runs every check for the caller of <paramref name="callerToken"/>. Never throws, except the caller's own cancellation.</summary>
    internal async Task<IpWizardGateResult> CheckAsync(string? callerToken, IpWizardGateSubject subject, CancellationToken ct) =>
        (await CheckCallerAsync(callerToken, subject, ct).ConfigureAwait(false)).Result;

    /// <summary>
    /// <see cref="CheckAsync"/>, with the caller's systemuser id the gate resolved under the caller's token (check 5) when it passed; <c>null</c>
    /// on a refusal. Task 037b (b2b): the run's starter comes only from here, never from a request. The result itself is unchanged (no
    /// caller on <see cref="IpWizardGateResult"/>), so a pass is still <see cref="IpWizardGateResult.Pass"/>.
    /// </summary>
    internal Task<(IpWizardGateResult Result, Guid? CallerId)> CheckCallerAsync(string? callerToken, IpWizardGateSubject subject, CancellationToken ct) =>
        CheckAsync(callerToken, subject, familyScope: false, ct);

    /// <summary>
    /// Task 037b (engine path): the gate's checks that need no basis right, approver or matter (Write on the family, Create privileges, an
    /// eligible caller, the wall on the family), for the engine path's binding BEFORE it asks the engine (the engine's answer names the basis
    /// right and the proposal, so the full gate cannot run first). It is never a pass on its own: the binding then runs
    /// <see cref="CheckCallerAsync"/>, the full gate, fresh, on the subject composed from the engine's proposal, before anything is bound.
    /// </summary>
    internal Task<(IpWizardGateResult Result, Guid? CallerId)> CheckFamilyScopeAsync(string? callerToken, Guid familyId, CancellationToken ct) =>
        CheckAsync(callerToken, new IpWizardGateSubject(familyId, Guid.Empty, null, [], []), familyScope: true, ct);

    private async Task<(IpWizardGateResult Result, Guid? CallerId)> CheckAsync(
        string? callerToken, IpWizardGateSubject subject, bool familyScope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(subject);
        IpWizardGateResult result;
        var resolved = new System.Runtime.CompilerServices.StrongBox<Guid>(Guid.Empty);
        try
        {
            result = await DecideAsync(callerToken, subject, familyScope, resolved, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[IP-WIZARD] caller gate faulted | FamilyId: {FamilyId} | BasisRightId: {BasisRightId}",
                subject.FamilyId, subject.BasisRightId);
            return (IpWizardGateResult.Refuse("fault:" + ex.GetType().Name), null);
        }

        if (!result.Passed)
        {
            _logger.LogWarning("[IP-WIZARD] caller gate refused | FamilyId: {FamilyId} | BasisRightId: {BasisRightId} | Reason: {Reason}",
                subject.FamilyId, subject.BasisRightId, result.ReasonCode);
            return (result, null);
        }

        return (result, resolved.Value == Guid.Empty ? null : resolved.Value);
    }

    private async Task<IpWizardGateResult> DecideAsync(
        string? callerToken, IpWizardGateSubject subject, bool familyScope, System.Runtime.CompilerServices.StrongBox<Guid> resolved,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(callerToken) || subject.FamilyId == Guid.Empty || (!familyScope && subject.BasisRightId == Guid.Empty))
            return IpWizardGateResult.Refuse("subject_or_caller_missing");

        // 1-2. Write on the family; Read and AppendTo on the basis right.
        var family = await _probe.GetCallerRightsForAuthorizationGateAsync(callerToken, FamilyEntitySet, subject.FamilyId, ct).ConfigureAwait(false);
        if (!family.HasFlag(AccessRights.Write))
            return IpWizardGateResult.Refuse("family_write");
        if (!familyScope)
        {
            var basis = await _probe.GetCallerRightsForAuthorizationGateAsync(callerToken, RightEntitySet, subject.BasisRightId, ct).ConfigureAwait(false);
            if (!basis.HasFlag(AccessRights.Read) || !basis.HasFlag(AccessRights.AppendTo))
                return IpWizardGateResult.Refuse("basis_read_appendto");
        }

        // 3. Create on every IP table written.
        foreach (var privilege in CreatePrivileges)
        {
            if (!await _probe.CallerHoldsPrivilegeAsync(callerToken, privilege, ct).ConfigureAwait(false))
                return IpWizardGateResult.Refuse("create_privilege");
        }

        // 4. AppendTo on the matter.
        if (subject.MatterId is { } matter)
        {
            var rights = await _probe.GetCallerRightsForAuthorizationGateAsync(callerToken, MatterEntitySet, matter, ct).ConfigureAwait(false);
            if (!rights.HasFlag(AccessRights.AppendTo))
                return IpWizardGateResult.Refuse("matter_appendto");
        }

        // 5. The caller is an enabled, internal person.
        if (await _probe.GetCallerSystemUserIdAsync(callerToken, ct).ConfigureAwait(false) is not { } caller || caller == Guid.Empty)
            return IpWizardGateResult.Refuse("caller_unresolved");
        resolved.Value = caller;
        if (await EligibilityAsync(caller, ct).ConfigureAwait(false) != InternalShareEndpoints.ShareEligibility.Eligible)
            return IpWizardGateResult.Refuse("caller_not_eligible");

        // 6. The secure / walled veto for the caller on the family.
        var wall = await CallerWallAsync(caller, subject.FamilyId, ct).ConfigureAwait(false);
        if (wall.RefusesShare)
            return IpWizardGateResult.Refuse(wall.Outcome == SecureShareWallOutcome.Walled ? "caller_walled" : "caller_wall_unverifiable");

        // 7. Every approver, now. A contact approver is refused in R1 (uac-r2 b2a ruling K5), with the code of an ineligible user.
        if (subject.ApproverContactIds.Count > 0)
            return IpWizardGateResult.Refuse(ApproverNotEligible);
        foreach (var approver in subject.ApproverUserIds.Distinct())
        {
            if (approver == Guid.Empty || await ApproverEligibilityAsync(approver, ct).ConfigureAwait(false) != InternalShareEndpoints.ShareEligibility.Eligible)
                return IpWizardGateResult.Refuse(ApproverNotEligible);
            if (await _recipients.CheckAsync(approver, FamilyTable, subject.FamilyId, ct).ConfigureAwait(false) != NotificationRecipientDecision.Allowed)
                return IpWizardGateResult.Refuse("approver_cannot_read");
        }

        return IpWizardGateResult.Pass;
    }

    /// <summary>
    /// <see cref="EligibilityAsync"/> for an approver: an id that is not a systemuser (a team: Dataverse answers its systemuser read with a
    /// fault) is ineligible, so it gets the same refusal code as a disabled user (uac-r2 b2a ruling K5). Cancellation still propagates.
    /// </summary>
    private async Task<InternalShareEndpoints.ShareEligibility> ApproverEligibilityAsync(Guid approver, CancellationToken ct)
    {
        try
        {
            return await EligibilityAsync(approver, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[IP-WIZARD] approver is not a readable systemuser | ApproverId: {ApproverId}", approver);
            return InternalShareEndpoints.ShareEligibility.Disabled;
        }
    }

    /// <summary>The share-eligibility rule for one systemuser, read as the application; the Restricted rule on (an external flag refuses).</summary>
    private async Task<InternalShareEndpoints.ShareEligibility> EligibilityAsync(Guid systemUserId, CancellationToken ct)
    {
        var row = await _entities.RetrieveAsync("systemuser", systemUserId, SystemUserColumns, ct).ConfigureAwait(false);
        if (row is null || row.Id != systemUserId)
            return InternalShareEndpoints.ShareEligibility.Disabled;
        return InternalShareEndpoints.ClassifyEligibility(
            row.GetAttributeValue<bool?>("isdisabled"),
            row.GetAttributeValue<OptionSetValue>("accessmode")?.Value,
            row.GetAttributeValue<Guid?>("applicationid") is { } app && app != Guid.Empty ? app : null,
            row.GetAttributeValue<bool?>("sprk_isexternal"),
            rootIsRestricted: true);
    }

    /// <summary>THE write-time No Access decision for the caller on the family and every secure record it is filed under.</summary>
    internal virtual Task<SecureShareWallDecision> CallerWallAsync(Guid callerId, Guid familyId, CancellationToken ct) =>
        _noAccess.CheckRecordAndSecureParentsAsync(FamilyTable, familyId, callerId, SecureWallRecordScope.AsFlagged, ct);
}
