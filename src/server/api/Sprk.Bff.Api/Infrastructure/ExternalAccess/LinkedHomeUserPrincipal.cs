using Sprk.Bff.Api.Services.Ai.Membership;

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>
/// #3154 (R4 D-40, owner ruling "Yes, union"): the principal the portal composes for a WorkforceHome home sign-in that the
/// ADR-028 A9 stored link resolves as a licensed user — the systemuser principal <see cref="WorkforcePrincipalResolver"/>
/// builds for that sign-in: the user's derived contact (<see cref="IIdentityNormalizationService.ResolveAsync"/>) and the
/// linked WorkforceHome contact read by the same reader and decision the resolver uses
/// (<see cref="IContactIdentityStore.FindHomeContactsAsync"/> + <see cref="WorkforcePrincipalResolver.DecideLinkedHomeContact"/>:
/// an active contact joins with its grants, an inactive or removed one stays a veto subject only), composed by
/// <see cref="WorkforcePrincipalStrategy.ComposeAsync"/>.
/// <para>Moved here from <c>AssignTaskRecipientGate.ComposeLinkedUserPrincipalAsync</c> (#3154 round 3) so the grant notifier
/// asks the same composition — the read path's own decision — instead of restating its vetoes.</para>
/// </summary>
internal static class LinkedHomeUserPrincipal
{
    /// <summary>
    /// Composes the principal; <c>Composed</c> is <see langword="null"/>, with <c>Unverified</c> saying why, when the user's
    /// derived contact cannot be read, or the linked-contact lookup did not read cleanly or threw (unknown, never "no link").
    /// An evaluator fault propagates. Cancellation propagates.
    /// </summary>
    internal static async Task<(ContactPrincipalComposition? Composed, string? Unverified)> ComposeAsync(
        IContactIdentityStore identities, IIdentityNormalizationService userIdentity, IAccessibleRecordSetService accessibleSet,
        Guid systemUserId, Guid homeTenant, Guid homeOid, string? email, CancellationToken ct)
    {
        Sprk.Bff.Api.Services.Ai.Membership.Models.PersonIdentity identity;
        try
        {
            identity = await userIdentity.ResolveAsync(systemUserId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, $"the user's own contact could not be read ({ex.GetType().Name})");
        }

        if (identity.ContactUnreadable)
        {
            return (null, "the user's own contact could not be read");
        }

        WorkforcePrincipalResolver.LinkedHomeContact linked;
        try
        {
            linked = WorkforcePrincipalResolver.DecideLinkedHomeContact(
                await identities.FindHomeContactsAsync(homeTenant, homeOid, ct).ConfigureAwait(false), homeTenant, homeOid);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, $"the linked WorkforceHome contact read threw ({ex.GetType().Name})");
        }

        if (linked.Unreadable)
        {
            return (null, $"the linked WorkforceHome contact read did not read cleanly ({linked.DenyCode})");
        }

        var principal = WorkforcePrincipalResolution.ForSystemUser(
            systemUserId, identity.ContactId, homeOid.ToString("D"), homeTenant.ToString("D"), email,
            linkedHomeContactId: linked.GrantContactId, linkedHomeVetoOnlyContactId: linked.VetoOnlyContactId).Principal!;
        return (await WorkforcePrincipalStrategy.ComposeAsync(accessibleSet, principal, email, ct).ConfigureAwait(false), null);
    }
}
