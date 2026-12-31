using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>The answer about one contact and one right.</summary>
/// <param name="MayRead">True: one enabled person who can read the right now. False: a definite no. Null: it could not be found out.</param>
/// <param name="Outcome">Why the contact is not one enabled person this check is for: a word of <see cref="NotifyRecipients.Outcomes"/> or
/// <see cref="RightReaderCheck.External"/>; null when the answer is about the access.</param>
/// <param name="Fault">The fault, for its type.</param>
internal readonly record struct RightReaderAnswer(bool? MayRead, string? Outcome = null, Exception? Fault = null);

/// <summary>
/// spaarke-rules-engine-r1 tasks 405d and 405m: whether a contact may be named on a Task about an IP right. It must be one enabled person who can already read the right, by
/// the check every notice asks (<see cref="NotificationOwnerRefusal.CheckRecipientAccessAsync"/>). Asked as the application; it writes nothing and gives nobody access.
/// </summary>
/// <remarks>
/// <para><b>Callers.</b> <see cref="RightNotice"/>, and the daily renewal check for the Task that shows a right's findings, which also has a person who is external left out
/// (<paramref name="identities"/> given).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the people part of <see cref="RightNotice"/>, moved here unchanged. (2) Extension: a notice is a
/// sealed engine Task under a source Action, which the renewal check's Task has not. (3) Cost of doing nothing: a second copy of an access decision.</para>
/// </remarks>
/// <param name="people">Who a contact represents.</param>
/// <param name="scopes">For the access check, which has a scope of its own.</param>
/// <param name="logger">The caller's log.</param>
/// <param name="producer">The caller's name in the log of the access check.</param>
/// <param name="identities">Says whether a person is external; null: not asked.</param>
internal sealed class RightReaderCheck(
    ContactUserRepresentation people, IServiceScopeFactory scopes, ILogger logger, string producer, ISystemUserIdentityResolver? identities = null)
{
    /// <summary>The person is external.</summary>
    internal const string External = "external";

    private readonly ContactUserRepresentation _people = people ?? throw new ArgumentNullException(nameof(people));
    private readonly IServiceScopeFactory _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));

    /// <summary>One lease for the questions of one decision.</summary>
    internal NotificationRecipientAccessLease Lease() => new(_scopes);

    /// <summary>Asks about one contact. Only the caller's own cancellation is thrown.</summary>
    internal async Task<RightReaderAnswer> AskAsync(NotificationRecipientAccessLease lease, Guid contact, Guid right, CancellationToken ct)
    {
        var (user, outcome, fault) = await NotifyRecipients.SingleEnabledUserAsync(_people, contact, ct).ConfigureAwait(false);
        if (user is not { } person)
            return new RightReaderAnswer(outcome == NotifyRecipients.Outcomes.Unreadable ? null : false, outcome, fault);

        if (identities is not null)
        {
            try
            {
                if (await identities.IsExternalAsync(person, ct).ConfigureAwait(false))
                    return new RightReaderAnswer(false, External);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return new RightReaderAnswer(null, NotifyRecipients.Outcomes.Unreadable, ex);
            }
        }

        return await NotificationOwnerRefusal.CheckRecipientAccessAsync(lease, logger, producer, person, IpFamilyInvariant.RightTable, right, ct).ConfigureAwait(false) switch
        {
            NotificationRecipientDecision.Allowed => new RightReaderAnswer(true),
            NotificationRecipientDecision.Refused => new RightReaderAnswer(false),
            _ => new RightReaderAnswer(null),
        };
    }
}
