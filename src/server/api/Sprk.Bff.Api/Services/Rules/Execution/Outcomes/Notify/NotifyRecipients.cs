using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Services.ExternalAccess;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

/// <summary>How <see cref="NotifyRecipients.ResolveAsync"/> ended for one Notify intent's role.</summary>
internal enum NotifyRecipientStatus
{
    /// <summary>Exactly one enabled systemuser: <see cref="NotifyRecipient.SystemUserId"/>, named on <see cref="NotifyRecipient.Record"/>.</summary>
    Resolved,

    /// <summary>The role code is not one of task 421's closed role codes (a team role, a content label, anything else): no notice.</summary>
    RoleNotInMap,

    /// <summary>The role is <c>assignedToExternal</c>: no notices to external people this release (owner decision): no notice.</summary>
    ExternalRole,

    /// <summary>The role's contact did not resolve to exactly one enabled systemuser (data, not a fault): no notice.</summary>
    Unresolved,

    /// <summary>A read failed (the record, the contact, its link): fail closed. A FAULT: the handler has the run retried (task 407a, uac-r2 rulings 2026-12-13).</summary>
    Unreadable,

    /// <summary>The external-access binding column is not provisioned here, so the contact's removal marker cannot be read: a settled answer, not a fault (a retry reads the same): no notice.</summary>
    BindingColumnMissing,
}

/// <summary>
/// One Notify intent's recipient, or why there is none. Ids and codes only (ADR-015).
/// </summary>
/// <param name="Status">How the resolution ended.</param>
/// <param name="SystemUserId">The one recipient (<see cref="NotifyRecipientStatus.Resolved"/>), else null.</param>
/// <param name="Record">The record the role was read from, which the notice names; null when it was not read.</param>
/// <param name="ContactId">The role's contact, when one was read.</param>
/// <param name="Outcome">Why there is no recipient: one of <see cref="NotifyRecipients.Outcomes"/>; null when resolved.</param>
/// <param name="Fault">The exception behind an <see cref="NotifyRecipientStatus.Unreadable"/> answer, when there was one (its TYPE is logged, never its message).</param>
internal sealed record NotifyRecipient(
    NotifyRecipientStatus Status, Guid? SystemUserId, (string Table, Guid Id)? Record, Guid? ContactId, string? Outcome, Exception? Fault = null);

/// <summary>
/// The recipient of a docketing Notify outcome (spaarke-rules-engine-r1 task 407a; uac-r2 rulings P2 and C, owner rulings B, 2026-12-13): the
/// role code names one of task 421's closed role columns (<see cref="TaskAssigneeRoles.ColumnByRole"/>), read from the record a Task is about
/// (<see cref="EngineEventCreator.ReadRoleRecordAsync"/>: the source Action's core record, else the source Action); its contact maps to a
/// systemuser ONLY through <see cref="ContactUserRepresentation"/> (the stored link, or the oid binding the binder confirms; never a name or an
/// email). Pure orchestration, static (ADR-010: no registration).
/// </summary>
/// <remarks>
/// <para><b>Closed roles only (owner ruling B).</b> A role outside the closed map (a team role such as a docketing team, or a content label) is
/// not mapped: <see cref="NotifyRecipientStatus.RoleNotInMap"/>, nothing read. Teams are not resolved in R1. <c>assignedToExternal</c> never
/// notifies (no communication notices to external people this release): <see cref="NotifyRecipientStatus.ExternalRole"/>, nothing read.</para>
/// <para><b>Contact to user (uac-r2 ruling C).</b> Only an active contact without the external-access removal marker (a marker that cannot be
/// read counts as set, <see cref="Infrastructure.ExternalAccess.ContactBindingRow.IsRemoved"/>); its represented users are de-duplicated by
/// systemuserid BEFORE they are counted; exactly one must remain, and it must be an enabled person. None, several (a contact representing an
/// internal and an external user is several), a disabled or non-person user, an inactive or removed contact: <see cref="NotifyRecipientStatus.Unresolved"/>.
/// A failed read: <see cref="NotifyRecipientStatus.Unreadable"/>, a fault the handler has retried. An unprovisioned binding column (the marker
/// cannot be read): <see cref="NotifyRecipientStatus.BindingColumnMissing"/>, a settled answer a retry does not change. A user flagged
/// external is NOT hidden here: the handler's external gate skips it with the external code, so the drop keeps its true reason.</para>
/// <para><b>Shared shape.</b> <see cref="SingleEnabledUserAsync"/> and <see cref="Outcomes"/> use the same rule and the same outcome words as
/// the communication RI notice's assignee resolution on <c>fix/comms-ri-notice-team-recipients</c> (#4240), which is not on master; once both
/// are merged they should share one helper (task 407a notes, "Follow-ups").</para>
/// <para>§11: (1) Existing: <see cref="EngineEventCreator.DecideAssigneesAsync"/> (contacts for a Task's slots, no user), and
/// <see cref="ContactUserRepresentation"/> (who a contact represents). (2) Extension: both are called unchanged (the role-record read is made
/// internal and returns which record it read); this class only adds the count policy a notice needs. (3) Cost of doing nothing: a Notify intent
/// has no recipient, so notice rules have no effect (FR-18).</para>
/// </remarks>
internal static class NotifyRecipients
{
    /// <summary>The outcome words of a dropped recipient (ids-only log values; the same words as #4240's assignee outcomes where they overlap).</summary>
    internal static class Outcomes
    {
        /// <summary>The role code is not in the closed map.</summary>
        public const string RoleNotInMap = "role-not-in-map";

        /// <summary>The role is the external assignee: no notices to external people this release.</summary>
        public const string ExternalRole = "external-role";

        /// <summary>The role column is empty on the record (or holds no contact).</summary>
        public const string RoleEmpty = "role-empty";

        /// <summary>The contact represents no systemuser.</summary>
        public const string NoUser = "no-user";

        /// <summary>The contact represents more than one systemuser: none is picked.</summary>
        public const string SeveralUsers = "several-users";

        /// <summary>The contact's one user is disabled, or not a person (application, non-interactive).</summary>
        public const string IneligibleUser = "ineligible-user";

        /// <summary>The contact does not exist, or is inactive.</summary>
        public const string ContactInactive = "contact-inactive";

        /// <summary>The contact carries the external-access removal marker, or the marker could not be proven empty.</summary>
        public const string ContactRemoved = "contact-removed";

        /// <summary>A read of the contact, its link or its binding failed: fail closed (a fault: the handler has the run retried).</summary>
        public const string Unreadable = "unreadable";

        /// <summary>The binding column is not provisioned (the removal marker cannot be read): fail closed, and not a fault.</summary>
        public const string BindingColumnMissing = "binding-column-missing";

        /// <summary>The record the role is read from could not be read: fail closed.</summary>
        public const string ParentUnreadable = "parent-unreadable";
    }

    /// <summary>The external assignee role code (owner decision: never notified in R1).</summary>
    internal const string ExternalRoleCode = "assignedToExternal";

    /// <summary>
    /// The recipient of <paramref name="roleCode"/> for the run whose source Action is <paramref name="sourceActionId"/>. Never throws but for the
    /// caller's cancellation: every fault is <see cref="NotifyRecipientStatus.Unreadable"/>. App-only reads. At most two record reads plus the
    /// contact resolution.
    /// </summary>
    internal static async Task<NotifyRecipient> ResolveAsync(
        IGenericEntityService dataverse, ContactUserRepresentation people, Guid sourceActionId, string? roleCode, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(logger);

        if (!TaskAssigneeRoles.TryColumnOf(roleCode, out var column))
            return new NotifyRecipient(NotifyRecipientStatus.RoleNotInMap, null, null, null, Outcomes.RoleNotInMap);
        if (string.Equals(roleCode, ExternalRoleCode, StringComparison.Ordinal))
            return new NotifyRecipient(NotifyRecipientStatus.ExternalRole, null, null, null, Outcomes.ExternalRole);

        Entity? record;
        (string Table, Guid Id)? recordRef;
        try
        {
            (_, record, recordRef) = await EngineEventCreator.ReadRoleRecordAsync(dataverse, sourceActionId, [column], logger, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new NotifyRecipient(NotifyRecipientStatus.Unreadable, null, null, null, Outcomes.ParentUnreadable, ex);
        }

        if (record is null || recordRef is null)
            return new NotifyRecipient(NotifyRecipientStatus.Unreadable, null, null, null, Outcomes.ParentUnreadable);

        if (!(record.Contains(column) && record[column] is EntityReference { Id: var contactId } contact && contactId != Guid.Empty
              && string.Equals(contact.LogicalName, "contact", StringComparison.OrdinalIgnoreCase)))
        {
            return new NotifyRecipient(NotifyRecipientStatus.Unresolved, null, recordRef, null, Outcomes.RoleEmpty);
        }

        var (userId, outcome, fault) = await SingleEnabledUserAsync(people, contactId, ct).ConfigureAwait(false);
        if (userId is { } user)
            return new NotifyRecipient(NotifyRecipientStatus.Resolved, user, recordRef, contactId, null);

        var status = outcome switch
        {
            Outcomes.Unreadable => NotifyRecipientStatus.Unreadable,
            Outcomes.BindingColumnMissing => NotifyRecipientStatus.BindingColumnMissing,
            _ => NotifyRecipientStatus.Unresolved,
        };
        return new NotifyRecipient(status, null, recordRef, contactId, outcome, fault);
    }

    /// <summary>
    /// The ONE enabled person <paramref name="contactId"/> represents (<see cref="ContactUserRepresentation"/>), or why not (one of
    /// <see cref="Outcomes"/>). <c>rootIsRestricted: false</c>, so a flagged-external user is counted, not hidden (the caller's external gate
    /// skips it); <see cref="BindingColumnMissingPolicy.FailClosed"/>, so a binding column that is not provisioned (the removal marker cannot be
    /// read) is <see cref="Outcomes.BindingColumnMissing"/> (a settled answer, not a fault). The users are de-duplicated by systemuserid before they are counted. Never throws but for
    /// cancellation.
    /// </summary>
    internal static async Task<(Guid? UserId, string? Outcome, Exception? Fault)> SingleEnabledUserAsync(
        ContactUserRepresentation people, Guid contactId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(people);
        ContactRepresentation representation;
        try
        {
            representation = await people.ResolveAsync(contactId, rootIsRestricted: false, BindingColumnMissingPolicy.FailClosed, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, Outcomes.Unreadable, ex);
        }

        switch (representation.Status)
        {
            case ContactRepresentationStatus.Read when representation.Contact is null:
                // A Read answer always carries the contact row; none means whether it was removed cannot be told: fail closed.
                return (null, Outcomes.Unreadable, null);
            case ContactRepresentationStatus.Read when representation.Contact.IsRemoved:
                return (null, Outcomes.ContactRemoved, null);
            case ContactRepresentationStatus.Read:
                break;
            case ContactRepresentationStatus.NotFound:
            case ContactRepresentationStatus.Inactive:
                return (null, Outcomes.ContactInactive, null);
            case ContactRepresentationStatus.ColumnMissing: // under FailClosed: the removal marker cannot be read, and a retry reads the same
                return (null, Outcomes.BindingColumnMissing, null);
            default: // Unreadable
                return (null, Outcomes.Unreadable, representation.Fault);
        }

        // De-duplicated by systemuserid BEFORE the count: one user reached through its link and its oid is one user.
        var users = representation.Users.GroupBy(u => u.SystemUserId).Select(g => g.First()).ToList();
        return users.Count switch
        {
            0 => (null, Outcomes.NoUser, null),
            > 1 => (null, Outcomes.SeveralUsers, null),
            _ => users[0].Eligibility == InternalShareEndpoints.ShareEligibility.Eligible
                ? (users[0].SystemUserId, null, null)
                : (null, Outcomes.IneligibleUser, null),
        };
    }
}
