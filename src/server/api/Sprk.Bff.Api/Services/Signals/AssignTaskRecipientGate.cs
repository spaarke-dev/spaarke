using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Signals;

// =====================================================================================================================
// Task 168 fix round (owner D-199 Q1/Q2): WHO may be sent the Assign Task email. One gate, asked by the in-request send AND by the
// system-mailbox job at send time, so the fallback can never reach anyone the gate refused.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: GrantAccessNotifier.NotifyContactGrantAsync (master; the internal "who does this contact represent" rule over
//     IContactIdentityStore + AssignedAccessStore + the binder's oid decision, InternalShareEndpoints.ClassifyEligibility, the
//     SecureShareNoAccessGuard record-and-secure-parents check, and the external IsOnboardedWithEmail test);
//     IAccessibleRecordSetService.ComposeForCiamContactAsync (the portal's own grant term + vetoes for a contact);
//     CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync (Dataverse's answer for a named systemuser);
//     ExternalDataService.CheckLiveParentsAsync (fix round 2: the portal events list's per-row rule, tasks 039/187, for one event)
//     over CiamContactPrincipalStrategy.ComposeAsync (the principal the portal builds for the contact), or, for a WorkforceHome
//     contact (fix round 3), WorkforcePrincipalStrategy.ComposeAsync (the principal its home sign-in builds) after the portal's
//     own stored-link read (IContactIdentityStore.FindHomeLinkedSystemUsersAsync + ContactBindingDecision.DecideHomeLink).
//   Extension: every one of those is called unchanged (IsOnboardedWithEmail only became internal; fix round 2 lifted the CIAM
//     principal composition out of CiamContactPrincipalStrategy.ResolveAsync into an internal static, same behaviour; fix round 3
//     did the same for WorkforcePrincipalStrategy.ResolveAsync). The grant notifier cannot be
//     extended for this: it answers "who to tell about a grant on a root" and sends its own messages; this answers "may this one
//     assignee be emailed about a task under this record", which adds the task Read check and the external grant check.
//     uac-r2 task 193's ContactUserRepresentation (the one extracted contact -> user rule) decides who the contact represents
//     (K-1 closed at 193's master merge: the mirrored lines are gone).
//   Cost of doing nothing: D-199's gate does not exist, so the email names a record to a person who cannot see it, and the
//     system-mailbox fallback would send to anyone the step bound.
// =====================================================================================================================

/// <summary>Who <see cref="AssignTaskRecipientGate"/> let through.</summary>
public enum AssignTaskRecipientKind
{
    /// <summary>Exactly one eligible internal user represents the contact, is not walled off the record and can read the task.</summary>
    Internal,

    /// <summary>An onboarded external contact (no internal user represents it) with an active grant carrying Read on the record.</summary>
    External,

    /// <summary>Nobody: no email, no bell (see <see cref="AssignTaskRefusal"/>).</summary>
    Refused,
}

/// <summary>Why the gate refused. Each is a commit warning the assigner sees (<see cref="AssignTaskRecipient.Warning"/>).</summary>
public enum AssignTaskRefusal
{
    /// <summary>Not refused.</summary>
    None,

    /// <summary>The assignee cannot see the record: inactive, walled, no Read on the task, no grant, not onboarded, or the caller.</summary>
    NoAccess,

    /// <summary>The contact represents more than one eligible user, so who it is cannot be told.</summary>
    SeveralUsers,

    /// <summary>A check could not be made (a read fault, an unreadable flag or wall, no answer from Dataverse): fail closed.</summary>
    Unverified,

    /// <summary>
    /// Task 207 (#3063, DI-171): the one eligible user's account is in Administrative access mode and Dataverse's own answer lacks Read
    /// on the task, so the account cannot use the app at all. A reason refinement of <see cref="NoAccess"/>, chosen only at the
    /// "cannot read the task" refusal; never an early refusal on access mode.
    /// </summary>
    AdministrativeAccount,
}

/// <summary>The gate's verdict for one assignee.</summary>
/// <param name="Kind">Internal, External or Refused.</param>
/// <param name="Refusal">Why it was refused (<see cref="AssignTaskRefusal.None"/> otherwise).</param>
/// <param name="UserId">The internal user (Internal only): the bell's owner.</param>
public sealed record AssignTaskRecipient(AssignTaskRecipientKind Kind, AssignTaskRefusal Refusal, Guid? UserId)
{
    /// <summary>Commit warning: no email, the assignee cannot see the record.</summary>
    internal const string NoAccessWarning = "assignee_email_not_sent_no_access";

    /// <summary>Commit warning: no email, the assignee's contact is linked to more than one user.</summary>
    internal const string SeveralUsersWarning = "assignee_email_not_sent_several_users";

    /// <summary>Commit warning: no email, whether the assignee may see the record could not be checked.</summary>
    internal const string UnverifiedWarning = "assignee_email_not_sent_unverified";

    /// <summary>Commit warning: no email, the assignee's user account is set up for administration only and cannot use the app.</summary>
    internal const string AdministrativeAccountWarning = "assignee_email_not_sent_admin_account";

    internal static AssignTaskRecipient ForInternal(Guid userId) => new(AssignTaskRecipientKind.Internal, AssignTaskRefusal.None, userId);

    internal static AssignTaskRecipient ForExternal() => new(AssignTaskRecipientKind.External, AssignTaskRefusal.None, null);

    internal static AssignTaskRecipient Refused(AssignTaskRefusal why) => new(AssignTaskRecipientKind.Refused, why, null);

    /// <summary>The commit warning of a refusal; null when the gate let the assignee through.</summary>
    internal string? Warning => Refusal switch
    {
        AssignTaskRefusal.NoAccess => NoAccessWarning,
        AssignTaskRefusal.SeveralUsers => SeveralUsersWarning,
        AssignTaskRefusal.Unverified => UnverifiedWarning,
        AssignTaskRefusal.AdministrativeAccount => AdministrativeAccountWarning,
        _ => null,
    };
}

/// <summary>
/// D-199 Q1: the Assign Task email goes to the assignee only when they can see the record the task is filed under.
/// <list type="bullet">
/// <item><b>Internal</b> (the <see cref="GrantAccessNotifier"/> gate): exactly one eligible user represents the contact
/// (<see cref="ContactUserRepresentation"/>, the oid only where the binder resolves it to this contact alone;
/// <see cref="InternalShareEndpoints.ClassifyEligibility"/>, with the record's Restricted state read for a user flagged external);
/// the No Access check on the record and its secure parents (<see cref="SecureWallRecordScope.AsFlagged"/>) is NotSecure or
/// NotWalled; and Dataverse answers Read for that user on the task.</item>
/// <item><b>External</b> (the <c>EmailExternalContactGrantAsync</c> gate): no internal user represents the contact; it is active,
/// onboarded with an email (<see cref="GrantAccessNotifier.IsOnboardedWithEmail"/>), not the assigner, the principal the portal
/// composes for it gives it Read on the record, and the portal's events list would show it THIS task: the list's per-row rule
/// (<see cref="ExternalDataService.CheckLiveParentsAsync"/>, tasks 039/187) withholds a task also filed to a secure record the
/// contact cannot read. The principal is composed ONCE per decision, by the contact's sign-in plane (fix round 3): a
/// WorkforceHome contact as its home sign-in resolves it (<see cref="WorkforcePrincipalStrategy.ComposeAsync"/>: grants,
/// standing-grant membership and organization expansion) when no licensed user carries its home pair, and as THAT user's
/// principal when one enabled user does (the portal resolves the sign-in as the user, whose rights include this contact's
/// grants since #3154: <see cref="ComposeLinkedUserPrincipalAsync"/>); every other contact as a CIAM sign-in
/// (<see cref="CiamContactPrincipalStrategy.ComposeAsync"/>: grants only). Both run Secure suppression, No Access and
/// Restricted.</item>
/// <item><b>Nobody else</b>, and nobody when a check cannot be made (ADR-003).</item>
/// </list>
/// Never throws (except the caller's cancellation): a fault is <see cref="AssignTaskRefusal.Unverified"/>. App-only reads; ids only in
/// the logs.
/// </summary>
/// <remarks>The Dataverse-facing steps (<see cref="WallAsync"/>, <see cref="TaskRightsAsync"/>, <see cref="RestrictedAsync"/>,
/// <see cref="ComposePortalPrincipalAsync"/>, <see cref="ContactRights"/>, <see cref="PortalListsTaskAsync"/>) are virtual: the test seams, so the decision itself is
/// what the notifier tests run; each seam's own logic is tested directly over its real dependency.</remarks>
public class AssignTaskRecipientGate
{
    /// <summary>The task table's entity set, as <c>RetrievePrincipalAccess</c> names it.</summary>
    internal const string TaskEntitySet = "sprk_events";

    /// <summary>systemuser <c>accessmode</c> Administrative (the same value as <c>FlaggedUserPlacementJob.AdministrativeAccessMode</c>).</summary>
    private const int AdministrativeAccessMode = 1;

    private readonly IContactIdentityStore _identities;
    private readonly AssignedAccessStore _links;
    private readonly ExternalParticipationService _participations;
    private readonly SecureShareNoAccessGuard _noAccessGuard;
    private readonly CallerRecordAccessProbe _probe;
    private readonly IAccessibleRecordSetService _accessibleSet;
    private readonly ExternalDataService _portalData;
    private readonly ILogger<AssignTaskRecipientGate> _logger;
    private readonly Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService? _userIdentity;

    /// <param name="userIdentity">#3154 review round 1: derives a home-linked user's own contact, as the portal's home
    /// sign-in does (<c>WorkforcePrincipalResolver</c>), to compose that user's principal. Without it a home-linked assignee
    /// is Unverified (fail closed).</param>
    public AssignTaskRecipientGate(
        IContactIdentityStore identities,
        AssignedAccessStore links,
        ExternalParticipationService participations,
        SecureShareNoAccessGuard noAccessGuard,
        CallerRecordAccessProbe probe,
        IAccessibleRecordSetService accessibleSet,
        ExternalDataService portalData,
        ILogger<AssignTaskRecipientGate> logger,
        Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService userIdentity)
        : this(identities, links, participations, noAccessGuard, probe, accessibleSet, portalData, logger)
    {
        _userIdentity = userIdentity;
    }

    public AssignTaskRecipientGate(
        IContactIdentityStore identities,
        AssignedAccessStore links,
        ExternalParticipationService participations,
        SecureShareNoAccessGuard noAccessGuard,
        CallerRecordAccessProbe probe,
        IAccessibleRecordSetService accessibleSet,
        ExternalDataService portalData,
        ILogger<AssignTaskRecipientGate> logger)
    {
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _links = links ?? throw new ArgumentNullException(nameof(links));
        _participations = participations;
        _noAccessGuard = noAccessGuard;
        _probe = probe;
        _accessibleSet = accessibleSet;
        _portalData = portalData;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// May <paramref name="contactId"/> be emailed about task <paramref name="taskId"/> filed under <paramref name="core"/>?
    /// <paramref name="assignerOid"/> is the assigner's Entra oid (an external contact signed in as the assigner is never emailed).
    /// </summary>
    public virtual async Task<AssignTaskRecipient> DecideAsync(
        Guid contactId, DecisionCoreRecord? core, Guid? taskId, Guid? assignerOid, CancellationToken ct)
    {
        try
        {
            return await DecideCoreAsync(contactId, core, taskId, assignerOid, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] whether contact {ContactId} may be emailed about task {TaskId} could not be checked ({ExceptionType}); " +
                "no email (fail closed).", contactId, taskId, ex.GetType().Name);
            return AssignTaskRecipient.Refused(AssignTaskRefusal.Unverified);
        }
    }

    private async Task<AssignTaskRecipient> DecideCoreAsync(
        Guid contactId, DecisionCoreRecord? core, Guid? taskId, Guid? assignerOid, CancellationToken ct)
    {
        // ── Who the contact is and which internal users it represents: uac-r2 task 193's ONE contact -> user rule
        // (ContactUserRepresentation; status-first: a read that failed is "could not tell", never "represents nobody"; an
        // inactive or missing contact is nobody's, ADR-003; no binding column decides on the link alone). Each user's share
        // eligibility comes with it, classified as on a record that is not Restricted (as this gate always did): the Restricted
        // bar is asked below, after the count, once, for the one user it can apply to (D-199: several eligible users refuse
        // whatever the record's Restricted state). ───────────────────────────────────────────────────────────────────────
        var representation = await new ContactUserRepresentation(_identities, _links, _participations)
            .ResolveAsync(contactId, rootIsRestricted: false, BindingColumnMissingPolicy.DecideOnLink, ct).ConfigureAwait(false);
        switch (representation.Status)
        {
            case ContactRepresentationStatus.Read:
            case ContactRepresentationStatus.ColumnMissing:
                break;
            case ContactRepresentationStatus.NotFound:
            case ContactRepresentationStatus.Inactive:
                // A reassigned-away or retired assignee is not emailed.
                return Refuse(AssignTaskRefusal.NoAccess, contactId, taskId, "the contact is not active");
            default:
                return Refuse(AssignTaskRefusal.Unverified, contactId, taskId, "who the contact represents could not be read");
        }

        if (representation.Users.Count == 0)
        {
            // External only when NO internal user can be said to represent it: not by link, and not by its oid even unconfirmed
            // (OidUnconfirmed). No binding column (no row) means no onboarding, so never external.
            if (representation.Contact is { } row && representation.OidUnconfirmed is null)
                return await DecideExternalAsync(row, core, taskId, assignerOid, ct).ConfigureAwait(false);

            return Refuse(AssignTaskRefusal.NoAccess, contactId, taskId, "no internal user is confirmed for the contact");
        }

        return await DecideInternalAsync(contactId, representation.Users, core, taskId, ct).ConfigureAwait(false);
    }

    private async Task<AssignTaskRecipient> DecideInternalAsync(
        Guid contactId, IReadOnlyList<RepresentedUser> represented, DecisionCoreRecord? core, Guid? taskId, CancellationToken ct)
    {
        // Enabled interactive people first: the eligibility ContactUserRepresentation classified on a record that is not
        // Restricted (the Restricted bar is asked below, once, for the one user it can apply to).
        var people = represented
            .Where(u => u.Eligibility == InternalShareEndpoints.ShareEligibility.Eligible)
            .Select(u => u.User)
            .ToList();
        if (people.Count == 0)
            return Refuse(AssignTaskRefusal.NoAccess, contactId, taskId, "no enabled internal person represents the contact");
        if (people.Count > 1)
            return Refuse(AssignTaskRefusal.SeveralUsers, contactId, taskId, "the contact represents several users");

        var user = people[0];

        // A user flagged external is barred from a Restricted record (owner round 67): its Restricted state is read for them only.
        if (user.IsExternal == true)
        {
            bool? restricted = core is null ? null : await RestrictedAsync(core.Entity, core.Id, ct).ConfigureAwait(false);
            if (InternalShareEndpoints.ClassifyEligibility(user.IsDisabled, user.AccessMode, user.ApplicationId, user.IsExternal, restricted)
                != InternalShareEndpoints.ShareEligibility.Eligible)
            {
                return restricted is null
                    ? Refuse(AssignTaskRefusal.Unverified, contactId, taskId, "the record's Restricted state could not be read for a user flagged external")
                    : Refuse(AssignTaskRefusal.NoAccess, contactId, taskId, "the user is flagged external and the record is Restricted");
            }
        }

        // The No Access wall on the record and every secure record it is filed under.
        if (core is not null)
        {
            SecureShareWallOutcome wall;
            try
            {
                wall = await WallAsync(core.Entity, core.Id, user.SystemUserId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                    "[ASSIGN-TASK-NOTIFY] the No Access check for user {UserId} on {Entity} {RecordId} threw ({ExceptionType}).",
                    user.SystemUserId, core.Entity, core.Id, ex.GetType().Name);
                wall = SecureShareWallOutcome.Unverifiable;
            }

            switch (wall)
            {
                case SecureShareWallOutcome.NotSecure:
                case SecureShareWallOutcome.NotWalled:
                    break;
                case SecureShareWallOutcome.Walled:
                    return Refuse(AssignTaskRefusal.NoAccess, contactId, taskId, "the user is on the record's No Access list");
                default:
                    return Refuse(AssignTaskRefusal.Unverified, contactId, taskId, "the No Access check could not be made");
            }
        }

        // Dataverse's own answer: the user can read the task (a secure matter's non-member cannot).
        if (taskId is not { } task || task == Guid.Empty)
            return Refuse(AssignTaskRefusal.Unverified, contactId, taskId, "the task id is unknown, so its Read cannot be checked");

        var rights = await TaskRightsAsync(user.SystemUserId, task, ct).ConfigureAwait(false);
        if (rights is not { } answered)
            return Refuse(AssignTaskRefusal.Unverified, contactId, taskId, "Dataverse gave no answer for the user's Read on the task");
        if (!answered.HasFlag(AccessRights.Read))
        {
            // Task 207 (#3063, DI-171): Dataverse's answer is still the decider. For an Administrative-mode account it answers 403
            // (filtered privileges), which the probe maps to "no rights"; the refusal is right, but "no access to this record" misleads,
            // so this one reason names the account. Only here: no early refusal on access mode, and who is emailed does not change.
            return user.AccessMode == AdministrativeAccessMode
                ? Refuse(AssignTaskRefusal.AdministrativeAccount, contactId, taskId,
                    "the user cannot read the task, and the user account is in Administrative access mode")
                : Refuse(AssignTaskRefusal.NoAccess, contactId, taskId, "the user cannot read the task");
        }

        return AssignTaskRecipient.ForInternal(user.SystemUserId);
    }

    private async Task<AssignTaskRecipient> DecideExternalAsync(
        ContactBindingRow contact, DecisionCoreRecord? core, Guid? taskId, Guid? assignerOid, CancellationToken ct)
    {
        if (!GrantAccessNotifier.IsOnboardedWithEmail(contact))
            return Refuse(AssignTaskRefusal.NoAccess, contact.ContactId, taskId, "the external contact is not onboarded (or has no email)");

        // Never the assigner (a contact whose sign-in is the caller's own).
        if (contact.Binding.Oid is { } bound && assignerOid is { } caller && caller == bound)
            return Refuse(AssignTaskRefusal.NoAccess, contact.ContactId, taskId, "the external contact is the assigner");

        var grantTable = core?.Entity switch
        {
            AccessibleRecordSetService.MatterEntity => AccessibleRecordSetService.MatterEntity,
            AccessibleRecordSetService.ProjectEntity => AccessibleRecordSetService.ProjectEntity,
            AccessibleRecordSetService.WorkAssignmentEntity => AccessibleRecordSetService.WorkAssignmentEntity,
            _ => null,
        };
        if (grantTable is null || core is null)
            return Refuse(AssignTaskRefusal.NoAccess, contact.ContactId, taskId, "the task is not filed under a record an external grant can name");

        // A WorkforceHome contact signs in with its home directory, and the portal asks the stored link FIRST
        // (WorkforcePrincipalResolver.ResolveHomeAsync): a licensed user carrying the contact's home pair is who that sign-in
        // resolves to, so the contact's own access is not what the person sees (and the "represents" step above cannot see
        // that link: it reads sprk_primarycontact and the Spaarke-tenant oid only).
        var plane = PortalPlaneOf(contact);
        Guid? linkedUser = null;
        if (plane == ExternalContactPlane.WorkforceHome)
        {
            var link = await HomeLinkDecisionAsync(contact, ct).ConfigureAwait(false);
            switch (link.Outcome)
            {
                case HomeLinkOutcome.NotLinked:
                    break;
                case HomeLinkOutcome.Disabled:
                    return Refuse(AssignTaskRefusal.NoAccess, contact.ContactId, taskId,
                        "the contact's home sign-in is linked to a disabled user, so the portal admits it nowhere");
                case HomeLinkOutcome.Enabled when link.SystemUserId is { } user && user != Guid.Empty:
                    // #3154 (R4 D-40, owner ruling "Yes, union"): that sign-in resolves as the licensed user, whose rights
                    // include this contact's grants. Decided as that user's principal, below.
                    linkedUser = user;
                    break;
                case HomeLinkOutcome.Enabled:
                    return Refuse(AssignTaskRefusal.Unverified, contact.ContactId, taskId,
                        "the contact's home sign-in resolves as a licensed user whose id could not be read");
                default:
                    return Refuse(AssignTaskRefusal.Unverified, contact.ContactId, taskId,
                        "whether a licensed user carries the contact's home sign-in could not be read");
            }
        }

        // ONE principal per decision, the one the portal builds for this contact's sign-in: the matter Read and the events
        // list's per-row rule below are asked of the same composition. A home sign-in a licensed user carries is that user's
        // principal (#3154: its own term ∪ its derived contact's grants ∪ this linked contact's grants).
        ContactPrincipalComposition? composed;
        try
        {
            composed = linkedUser is { } systemUser
                ? await ComposeLinkedUserPrincipalAsync(contact, systemUser, ct).ConfigureAwait(false)
                : await ComposePortalPrincipalAsync(contact, plane, ct).ConfigureAwait(false);
        }
        catch (HomeTenantUnreadableException ex)
        {
            // Never an empty-tenant principal: the WorkforceHome composition needs the stored tenant (r4 task 045, #2499).
            return Refuse(AssignTaskRefusal.Unverified, contact.ContactId, taskId, ex.Message);
        }

        if (composed is null)
            return Refuse(AssignTaskRefusal.Unverified, contact.ContactId, taskId,
                "the licensed user the contact's home sign-in resolves to could not be composed");

        var rights = ContactRights(composed, grantTable, core.Id);
        if (rights is not { } answered)
            return Refuse(AssignTaskRefusal.Unverified, contact.ContactId, taskId, "the contact's grants could not be fully read");
        if (!answered.HasFlag(AccessRights.Read))
            return Refuse(AssignTaskRefusal.NoAccess, contact.ContactId, taskId, "the external contact has no active grant with Read on the record");

        // The portal's events list decides each task row on its own (tasks 039/187): a task ALSO filed to a secure record the
        // contact cannot read is withheld there, so it is not emailed with a link to a page that hides it.
        if (taskId is not { } task || task == Guid.Empty)
            return Refuse(AssignTaskRefusal.Unverified, contact.ContactId, taskId, "the task id is unknown, so the portal's rule for it cannot be asked");

        switch (await PortalListsTaskAsync(contact, composed, task, ct).ConfigureAwait(false))
        {
            case true:
                return AssignTaskRecipient.ForExternal();
            case false:
                return Refuse(AssignTaskRefusal.NoAccess, contact.ContactId, taskId,
                    "the portal's events list withholds the task (it is also filed to a secure record the contact cannot read)");
            default:
                return Refuse(AssignTaskRefusal.Unverified, contact.ContactId, taskId, "the portal's rule for the task could not be decided");
        }
    }

    private AssignTaskRecipient Refuse(AssignTaskRefusal why, Guid contactId, Guid? taskId, string reason)
    {
        if (why == AssignTaskRefusal.Unverified)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] contact {ContactId}, task {TaskId}: no email, {Reason} (fail closed).", contactId, taskId, reason);
        }
        else
        {
            _logger.LogInformation(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] contact {ContactId}, task {TaskId}: no email, {Reason}.", contactId, taskId, reason);
        }

        return AssignTaskRecipient.Refused(why);
    }

    // ── The Dataverse-facing seams ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The No Access check on the record and its secure parents, as <c>/share-user</c> and the grant notifier ask it.</summary>
    internal virtual async Task<SecureShareWallOutcome> WallAsync(string entity, Guid recordId, Guid userId, CancellationToken ct) =>
        (await _noAccessGuard.CheckRecordAndSecureParentsAsync(entity, recordId, userId, SecureWallRecordScope.AsFlagged, ct)
            .ConfigureAwait(false)).Outcome;

    /// <summary>Dataverse's rights for <paramref name="userId"/> on the task, asked app-only naming the user; null when unanswered.</summary>
    internal virtual Task<AccessRights?> TaskRightsAsync(Guid userId, Guid taskId, CancellationToken ct) =>
        _probe.GetPrincipalRightsAppOnlyOrUnknownAsync(userId, TaskEntitySet, taskId, ct);

    /// <summary>Whether a matter, project or work assignment is Restricted, its own flag or one folded from what it is filed under
    /// (the effective flags <c>/share-user</c> reads); null when it could not be read. Null for any other table too: only those
    /// three carry the flags, and the effective read answers nothing for another table without walking to its parent, so its
    /// Restricted state is not known here (fail closed).</summary>
    internal virtual async Task<bool?> RestrictedAsync(string entity, Guid recordId, CancellationToken ct)
    {
        if (!ExternalParticipationService.IsFlagBearingRootType(entity))
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] {Entity} {RecordId} carries no access flags, so whether it is Restricted cannot be read.",
                entity, recordId);
            return null;
        }

        try
        {
            var flags = await _participations.GetEffectiveRootRecordFlagsAsync(entity, new[] { recordId }, ct).ConfigureAwait(false);
            return flags.TryGetValue(recordId, out var f) && !f.IsUnreadable ? f.IsRestricted : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] the access settings of {Entity} {RecordId} could not be read ({ExceptionType}).",
                entity, recordId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Which composition the portal runs for <paramref name="contact"/>: <see cref="ExternalContactPlane.WorkforceHome"/>
    /// only for a readable WorkforceHome binding (the plane read the way every binding reader reads it,
    /// <see cref="ContactBindingRow.Binding"/>); any other binding, or none, or one that cannot be read, is
    /// <see cref="ExternalContactPlane.Ciam"/>: the smaller composition, so an unknown plane never widens who is emailed.</summary>
    internal static ExternalContactPlane PortalPlaneOf(ContactBindingRow contact) =>
        contact.Binding is { Kind: BindingKind.Bound, Plane: IdentityPlaneMarker.WorkforceHome }
            ? ExternalContactPlane.WorkforceHome
            : ExternalContactPlane.Ciam;

    /// <summary>
    /// What the portal's stored-link read says about a WorkforceHome contact's home pair (<c>sprk_externaltenantid</c>, its
    /// bound oid): <see cref="ContactBindingDecision.DecideHomeLink"/> over the same read the home sign-in makes
    /// (<see cref="IContactIdentityStore.FindHomeLinkedSystemUsersAsync"/>). The tenant is the STORED one, read by
    /// <see cref="IContactIdentityStore.ReadHomeTenantAsync"/> (r3 task 079, #2491): <paramref name="contact"/> is the
    /// <c>GetContactAsync</c> row, whose select leaves the A9 column out by design, so it carries none. A pair that cannot be
    /// read or parsed, or a read that throws, is <see cref="HomeLinkOutcome.Denied"/> (could not tell).
    /// </summary>
    internal virtual async Task<HomeLinkOutcome> HomeLinkAsync(ContactBindingRow contact, CancellationToken ct) =>
        (await HomeLinkDecisionAsync(contact, ct).ConfigureAwait(false)).Outcome;

    /// <summary><see cref="HomeLinkAsync"/>'s whole decision: the outcome and, for <see cref="HomeLinkOutcome.Enabled"/>, the
    /// user that carries the pair (#3154 review round 1: the user the gate then decides as).</summary>
    internal virtual async Task<HomeLinkDecision> HomeLinkDecisionAsync(ContactBindingRow contact, CancellationToken ct)
    {
        if (contact.Binding.Oid is not { } homeOid)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] WorkforceHome contact {ContactId} carries no readable home pair.", contact.ContactId);
            return new HomeLinkDecision(HomeLinkOutcome.Denied);
        }

        try
        {
            var tenant = await _identities.ReadHomeTenantAsync(contact.ContactId, ct).ConfigureAwait(false);
            if (tenant.HomeTenantId is not { } homeTenant)
            {
                _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                    "[ASSIGN-TASK-NOTIFY] WorkforceHome contact {ContactId} carries no readable home pair ({Status}).",
                    contact.ContactId, tenant.Status);
                return new HomeLinkDecision(HomeLinkOutcome.Denied);
            }

            var lookup = await _identities.FindHomeLinkedSystemUsersAsync(homeTenant, homeOid, ct).ConfigureAwait(false);
            return ContactBindingDecision.DecideHomeLink(lookup, homeTenant, homeOid);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] the home tenant or home link read for contact {ContactId} threw ({ExceptionType}).",
                contact.ContactId, ex.GetType().Name);
            return new HomeLinkDecision(HomeLinkOutcome.Denied);
        }
    }

    /// <summary>
    /// The principal the portal composes for <paramref name="contact"/> on <paramref name="plane"/>: a WorkforceHome contact's
    /// home sign-in (<see cref="WorkforcePrincipalStrategy.ComposeAsync"/> over the ContactOnly principal
    /// <see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.WorkforcePrincipalResolver"/> builds for it), else a CIAM sign-in
    /// (<see cref="CiamContactPrincipalStrategy.ComposeAsync"/>). An evaluator fault propagates (the decision is Unverified).
    /// The WorkforceHome principal carries the STORED home tenant (<see cref="IContactIdentityStore.ReadHomeTenantAsync"/>, as
    /// <see cref="HomeLinkAsync"/> reads it; r4 task 045, #2499): <paramref name="contact"/> is the <c>GetContactAsync</c> row,
    /// whose select leaves the A9 column out, so its <c>RawExternalTenantId</c> is always empty in production. A tenant that is
    /// missing, unparseable or whose read throws throws <see cref="HomeTenantUnreadableException"/> (the decision turns it into
    /// Unverified): an empty-tenant principal is never composed. Cancellation propagates.
    /// </summary>
    internal virtual async Task<ContactPrincipalComposition> ComposePortalPrincipalAsync(
        ContactBindingRow contact, ExternalContactPlane plane, CancellationToken ct)
    {
        var oid = contact.Binding.Oid?.ToString("D");
        if (plane == ExternalContactPlane.WorkforceHome)
        {
            var homeTenant = await ReadStoredHomeTenantAsync(contact.ContactId, ct).ConfigureAwait(false);
            var principal = WorkforcePrincipalResolution.ForContact(contact.ContactId, oid ?? string.Empty, homeTenant.ToString("D")).Principal!;
            return await WorkforcePrincipalStrategy.ComposeAsync(_accessibleSet, principal, contact.Email, ct).ConfigureAwait(false);
        }

        return await CiamContactPrincipalStrategy.ComposeAsync(_accessibleSet, contact.ContactId, contact.Email, oid, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// #3154 review round 1 (F4; R4 D-40, owner ruling "Yes, union"): the principal the portal composes for a WorkforceHome
    /// contact's home sign-in that the stored link resolves as licensed user <paramref name="systemUserId"/> — the systemuser
    /// principal <c>WorkforcePrincipalResolver</c> builds for it: the user's derived contact
    /// (<see cref="Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService.ResolveAsync"/>), and the linked
    /// WorkforceHome contact found by the same reader and decision the resolver uses
    /// (<see cref="IContactIdentityStore.FindHomeContactsAsync"/> + <see cref="ContactBindingDecision.DecideHomeContact"/>, on
    /// the stored tenant and the bound oid), composed by <see cref="WorkforcePrincipalStrategy.ComposeAsync"/>.
    /// </summary>
    /// <returns><see langword="null"/> (Unverified) when the user's derived contact cannot be read, or no identity service was
    /// supplied, or when the linked-contact lookup did not read cleanly or threw (review round 2: unknown, not "no link"). A
    /// removed or inactive linked contact adds nothing (the user's own rights still decide). An evaluator fault propagates (the
    /// decision is Unverified); an unreadable stored tenant throws
    /// <see cref="HomeTenantUnreadableException"/>. Cancellation propagates.</returns>
    internal virtual async Task<ContactPrincipalComposition?> ComposeLinkedUserPrincipalAsync(
        ContactBindingRow contact, Guid systemUserId, CancellationToken ct)
    {
        if (_userIdentity is null || contact.Binding.Oid is not { } homeOid)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] contact {ContactId}'s home sign-in resolves as user {UserId}, whose principal cannot be " +
                "composed here (no identity service or no bound oid).", contact.ContactId, systemUserId);
            return null;
        }

        var homeTenant = await ReadStoredHomeTenantAsync(contact.ContactId, ct).ConfigureAwait(false);

        Sprk.Bff.Api.Services.Ai.Membership.Models.PersonIdentity identity;
        try
        {
            identity = await _userIdentity.ResolveAsync(systemUserId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] user {UserId}'s own contact could not be read ({ExceptionType}).", systemUserId, ex.GetType().Name);
            return null;
        }

        if (identity.ContactUnreadable)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] user {UserId}'s own contact could not be read.", systemUserId);
            return null;
        }

        // #3154 review round 2: a lookup that did not read cleanly (or threw) is UNKNOWN, not "no link" — the portal then
        // fails secure records closed, and this gate cannot tell what that sign-in sees: Unverified (null), never a guess.
        Guid? linkedHomeContactId = null;
        try
        {
            var decision = ContactBindingDecision.DecideHomeContact(
                await _identities.FindHomeContactsAsync(homeTenant, homeOid, ct).ConfigureAwait(false), homeTenant, homeOid);
            if (decision is { Action: BindingAction.ResolveByOid, ContactId: { } linked } && linked != Guid.Empty)
            {
                linkedHomeContactId = linked;
            }
            else if (WorkforcePrincipalResolver.IsUnreadableHomeContactDecision(decision))
            {
                _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                    "[ASSIGN-TASK-NOTIFY] the linked WorkforceHome contact read for user {UserId} did not read cleanly ({DenyCode}).",
                    systemUserId, decision!.DenyCode);
                return null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.EmailSkipped,
                "[ASSIGN-TASK-NOTIFY] the linked WorkforceHome contact read for user {UserId} threw ({ExceptionType}).",
                systemUserId, ex.GetType().Name);
            return null;
        }

        var principal = WorkforcePrincipalResolution.ForSystemUser(
            systemUserId, identity.ContactId, homeOid.ToString("D"), homeTenant.ToString("D"), contact.Email,
            linkedHomeContactId: linkedHomeContactId).Principal!;
        return await WorkforcePrincipalStrategy.ComposeAsync(_accessibleSet, principal, contact.Email, ct).ConfigureAwait(false);
    }

    /// <summary>The contact's stored home tenant, or <see cref="HomeTenantUnreadableException"/> (fail closed; the same
    /// <c>when</c> filter as <see cref="HomeLinkAsync"/>, so the caller's cancellation still propagates).</summary>
    private async Task<Guid> ReadStoredHomeTenantAsync(Guid contactId, CancellationToken ct)
    {
        try
        {
            var tenant = await _identities.ReadHomeTenantAsync(contactId, ct).ConfigureAwait(false);
            if (tenant.HomeTenantId is { } homeTenant && homeTenant != Guid.Empty)
                return homeTenant;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new HomeTenantUnreadableException($"the home tenant read threw ({ex.GetType().Name})");
        }

        throw new HomeTenantUnreadableException("the stored home tenant is missing or unreadable");
    }

    /// <summary>A WorkforceHome contact's stored home tenant could not be read: the portal's principal cannot be composed.</summary>
    internal sealed class HomeTenantUnreadableException(string reason) : Exception(reason);

    /// <summary>The contact's rights on the record in <paramref name="composed"/> (the set the portal composed for the record's
    /// table: the grant term and vetoes, plus the two derived-member terms on the workforce plane); null when that set is
    /// known to be incomplete and the record is not in it.</summary>
    internal virtual AccessRights? ContactRights(ContactPrincipalComposition composed, string grantTable, Guid recordId)
    {
        var set = composed.SetFor(grantTable)
                  ?? throw new ArgumentOutOfRangeException(nameof(grantTable), grantTable, "Not a table an external grant can name.");
        var rights = set.RightsFor(recordId);
        return !rights.HasFlag(AccessRights.Read) && set.Capped ? null : rights;
    }

    /// <summary>
    /// Would the portal's events list show this contact the task? The list's own per-row rule for one event
    /// (<see cref="ExternalDataService.CheckLiveParentsAsync"/>: the task's three <c>sprk_regarding*</c> roots and the live roots
    /// of its other parents, the secure flags of those the contact cannot read, <see cref="ExternalMultiRootRule.ChildRowReadable"/>)
    /// on <paramref name="composed"/>, the principal the portal composes for the contact (<see cref="ComposePortalPrincipalAsync"/>).
    /// True: listed; false: withheld; null: a read the rule needed failed, or it was withheld while a composition was capped
    /// (the contact may hold the root the principal lacks).
    /// </summary>
    internal virtual async Task<bool?> PortalListsTaskAsync(
        ContactBindingRow contact, ContactPrincipalComposition composed, Guid taskId, CancellationToken ct)
    {
        var decision = await _portalData
            .CheckLiveParentsAsync(ExternalDataService.DeletableKind.Event, taskId, composed.Principal, ct)
            .ConfigureAwait(false);
        return decision switch
        {
            ExternalDataService.LiveParentDecision.Readable => true,
            ExternalDataService.LiveParentDecision.Withheld when !composed.Capped => false,
            _ => null,
        };
    }
}

/// <summary>Which of the portal's two contact compositions an external assignee gets (<see cref="AssignTaskRecipientGate.PortalPlaneOf"/>).</summary>
internal enum ExternalContactPlane
{
    /// <summary>A CIAM (portal account) sign-in: grants only (<c>includeDerivedMemberTerms: false</c>).</summary>
    Ciam,

    /// <summary>A WorkforceHome (customer home directory) sign-in: grants, standing-grant membership and organization expansion.</summary>
    WorkforceHome,
}
