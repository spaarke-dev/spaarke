using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// What fan-out decided (#4177): the <see cref="Recipients"/> to notify, and how many distinct flagged-external systemusers were
/// skipped (<see cref="ExternalSkipped"/>), so the producer's closing log counts them. No communication notices go to external users this
/// release (owner decision), so an external systemuser is never in <see cref="Recipients"/>.
/// </summary>
public sealed record FanOutRecipients(IReadOnlyCollection<Guid> Recipients, int ExternalSkipped)
{
    /// <summary>Nobody eligible, nobody skipped.</summary>
    public static FanOutRecipients None { get; } = new(Array.Empty<Guid>(), 0);
}

/// <summary>
/// Fan-out targeting for a Layer-C notification ping (spec FR-08 / NFR-07): given a persisted
/// <c>sprk_communication</c> row and its <c>sprk_communicationthread</c>, returns the deduplicated set of
/// Dataverse <c>systemuserid</c>s eligible to receive a signal about that message. The producer (task 024)
/// loops the returned ids into
/// <c>SignalRDeliveryService.PingUserAsync(outboxRowId, systemuserid, kind)</c> — the ping's identity
/// resolver handles <c>systemuserid → oid</c> internally, so this output is exactly what the producer needs.
///
/// <para>
/// <b>ZERO new access logic (root §10 / §11).</b> Every inclusion/exclusion decision is COMPOSED from an
/// EXISTING record-security primitive — this service invents no authorization model of its own:
/// </para>
/// <list type="number">
///   <item><b>Candidate set = junction participants</b> — the message-grain <c>sprk_communicationparticipant</c>
///     index (ADR-048), never "everyone with access to the record" or a security-role query. For an email and for the
///     assessed notice it is the people on the message itself (<see cref="GetEligibleRecipientsAsync"/>). For a Message it is
///     everyone who has written in its conversation or been addressed in it, except its sender (owner, 2026-12-25, #4644;
///     <see cref="GetConversationRecipientsAsync"/>): a reply names no addressee, so its own rows hold only its sender.</item>
///   <item><b>Internal-only exclusion</b> — reuses <see cref="ICommunicationAccessFilter.EvaluateMessage"/>
///     (its fail-closed <c>IsInternalOnlyOrUnknown</c> rule): a candidate is eligible only if the filter says
///     the message is visible to a caller with that candidate's internal-user posture. An
///     <c>sprk_isinternalonly=true</c> message (or an UNREADABLE flag — fail closed) excludes every
///     non-internal candidate. The internal-only check is NOT re-implemented here.</item>
///   <item><b>Private-thread gate</b> — reuses <see cref="IThreadPrivateGrantProvider.GetActiveGrantsAsync"/>
///     (fail-closed). For a PRIVATE thread (or a thread whose privacy cannot be confirmed Open — fail closed),
///     a candidate is eligible only if the grant provider returns an active, point-forward grant for them.
///     The default <see cref="DenyAllThreadPrivateGrantProvider"/> grants nothing, so private-thread fan-out is
///     EMPTY until a real Dataverse-backed provider ships. This service does NOT bypass that default-deny.</item>
///   <item><b>Unresolved external → no recipient</b> — a junction row with <c>sprk_isresolved=false</c> (both
///     person lookups null) resolves to no <c>systemuserid</c>, so it contributes no recipient. A natural
///     exclusion, not a special case.</item>
/// </list>
///
/// <para>
/// <b>Internal is an authoritative flag, not a record type.</b> A <c>systemuser</c> participant is treated
/// as internal unless <c>systemuser.sprk_isexternal = true</c> — resolved via
/// <see cref="ISystemUserIdentityResolver.IsExternalAsync"/>. A BLANK flag is internal (owner round 67, 2026-10-06:
/// the same rule as Restricted sharing); an unresolvable user (no id, no row) is still external (fail closed).
/// An external party CAN be a licensed <c>systemuser</c> (owner confirmation 2026-07-21), so the internal-only
/// filter (rule 2) is now the LOAD-BEARING exclusion for such a user — it is no longer mere defense-in-depth
/// behind the systemuserid projection. A <c>contact</c> participant is always external and has no
/// <c>systemuserid</c>, so it never appears in the per-user fan-out regardless.
/// </para>
///
/// <para>
/// <b>Junction read is app-only and is NOT the access gate.</b> This service runs on the producer's
/// server-side path with no acting user, so it reads the junction app-only (via the singleton
/// <see cref="IGenericEntityService"/>, mirroring <see cref="CommunicationParticipantIndexer"/>'s own
/// app-only writes) to enumerate the CANDIDATE set. The candidate set is intentionally "everyone on the
/// message"; the internal-only filter + private-thread grant gate above are what restrict it. The junction
/// read never widens access — it only enumerates candidates for the gates to narrow.
/// </para>
///
/// <para>
/// <b>Required projected fields (producer contract).</b> The caller MUST project onto the passed entities:
/// the message's <c>sprk_isinternalonly</c> (+ <c>createdon</c> when the thread may be private) and the
/// thread's <c>sprk_privacystate</c>. A missing <c>sprk_isinternalonly</c> is treated as internal-only
/// (fail closed); a missing/non-Open <c>sprk_privacystate</c> (or a null thread) is treated as PRIVATE
/// (fail closed) — so a forgotten projection under-fans (safe), never over-fans (leak).
/// </para>
/// </summary>
public sealed class CommunicationFanOutTargetingService
{
    internal const string ParticipantEntity = "sprk_communicationparticipant"; // #2253 fix round 3: refused whole (AccessTables)
    private const string ParticipantCommunicationField = "sprk_communication";
    private const string ParticipantSystemUserField = "sprk_systemuser";
    private const string ParticipantContactField = "sprk_contact";
    private const string ParticipantIsResolvedField = "sprk_isresolved";
    private const string ParticipantAddressField = "sprk_addresstext";

    private const string MessageEntity = "sprk_communication";
    private const string MessageThreadField = "sprk_communicationthread";
    private const string MessageSentByField = "sprk_sentby";
    private const string MessageFromField = "sprk_from";

    /// <summary>The most distinct participant rows read for one conversation (#4644). Reaching it is logged.</summary>
    internal const int MaxConversationParticipants = 1000;

    /// <summary>The most addresses looked up for one Message, its own addressees first (#4644). Reaching it is logged.</summary>
    internal const int MaxAddressLookups = 200;

    private const int AddressLookupsAtOnce = 8;

    /// <summary>The most users asked about in one read of who is disabled (#4678).</summary>
    private const int UsersPerDisabledRead = 500;

    private const string ThreadPrivacyStateField = "sprk_privacystate";
    private const string MessageCreatedOnField = "createdon";

    private readonly IGenericEntityService _entityService;
    private readonly ICommunicationAccessFilter _accessFilter;
    private readonly IThreadPrivateGrantProvider _grantProvider;
    private readonly ISystemUserIdentityResolver _identityResolver;
    private readonly IContactIdentityStore _contactIdentities;
    private readonly ILogger<CommunicationFanOutTargetingService> _logger;

    public CommunicationFanOutTargetingService(
        IGenericEntityService entityService,
        ICommunicationAccessFilter accessFilter,
        IThreadPrivateGrantProvider grantProvider,
        ISystemUserIdentityResolver identityResolver,
        IContactIdentityStore contactIdentities,
        ILogger<CommunicationFanOutTargetingService> logger)
    {
        _entityService = entityService ?? throw new ArgumentNullException(nameof(entityService));
        _accessFilter = accessFilter ?? throw new ArgumentNullException(nameof(accessFilter));
        _grantProvider = grantProvider ?? throw new ArgumentNullException(nameof(grantProvider));
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _contactIdentities = contactIdentities ?? throw new ArgumentNullException(nameof(contactIdentities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Computes the deduplicated set of <c>systemuserid</c>s eligible to receive a Layer-C ping about
    /// <paramref name="message"/> in <paramref name="thread"/>, by composing the existing access primitives
    /// (see the type remarks). Fail-closed throughout: when a security-relevant flag cannot be read, the
    /// candidate is EXCLUDED.
    /// </summary>
    /// <param name="message">
    /// The persisted <c>sprk_communication</c> row. Carries at least <see cref="Entity.Id"/> and
    /// <c>sprk_isinternalonly</c> (and <c>createdon</c> when the thread may be private).
    /// </param>
    /// <param name="thread">
    /// The message's <c>sprk_communicationthread</c> (carrying <see cref="Entity.Id"/> +
    /// <c>sprk_privacystate</c>). A null thread — or one whose privacy is not confirmed Open — is treated as
    /// PRIVATE (fail closed) and, under the default deny-all grant provider, yields an EMPTY recipient set.
    /// </param>
    /// <param name="producer">The producer tag the external-skip line and count carry (#4240: the RI action reuses this candidate
    /// set). Defaults to the communication-arrived producer.</param>
    /// <param name="kind">The notice kind the external-skip line carries; defaults to <see cref="NotificationKind.CommunicationArrived"/>.</param>
    public async Task<FanOutRecipients> GetEligibleRecipientsAsync(
        Entity message,
        Entity? thread,
        CancellationToken ct = default,
        string producer = NotificationOwnerRefusal.ProducerCommunicationArrived,
        NotificationKind kind = NotificationKind.CommunicationArrived)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Id == Guid.Empty)
        {
            _logger.LogWarning("[FANOUT] Message has no id — no recipients (fail closed).");
            return FanOutRecipients.None;
        }

        // The message's own junction participants ONLY (ADR-048). App-only read; NOT the gate.
        var candidates = (await LoadParticipantsAsync(message.Id, ct))
            // Rule 4 — unresolved external (sprk_isresolved=false; both person lookups null) resolves to no
            // deliverable systemuserid, so it contributes no recipient (natural exclusion).
            .Where(p => p.GetAttributeValue<bool>(ParticipantIsResolvedField))
            .Select(p => new Candidate(
                p.GetAttributeValue<EntityReference>(ParticipantSystemUserField)?.Id,
                p.GetAttributeValue<EntityReference>(ParticipantContactField)?.Id))
            .Where(p => p.SystemUserId is not null || p.ContactId is not null)
            .ToList();

        return await NarrowAsync(message, thread, candidates, producer, kind, ct);
    }

    /// <summary>
    /// #4644 (owner, 2026-12-25): the people to notify of a <b>Message</b>: everyone who has written in its conversation or been
    /// addressed in it, except its sender (<c>sprk_sentby</c>, or <c>sprk_from</c> when the author is not a user). They pass the same gates as
    /// <see cref="GetEligibleRecipientsAsync"/>, and the caller still asks whether each one can read the conversation and the message.
    /// </summary>
    /// <remarks>
    /// <para>The junction holds an addressee as a contact or as a bare address, never as a systemuser, so an address is mapped to a
    /// user the way a Direct send maps its recipient: <see cref="IContactIdentityStore.FindEnabledSystemUsersByEmailAsync"/>,
    /// decided by <see cref="ContactBindingDecision.MatchingEnabledSystemUserIds"/>. Exactly one enabled user counts; none, several
    /// or an unanswered read notifies nobody for that address.</para>
    /// <para>Writers are read from the messages (<c>sprk_sentby</c>) as well as the junction: a post from the external site or the
    /// Front Door has no junction rows, and a junction write is best-effort.</para>
    /// <para>If the conversation cannot be read, the people on the message itself are still notified.</para>
    /// <para>Component justification (root CLAUDE.md §11). <i>Existing:</i> <see cref="GetEligibleRecipientsAsync"/> answers for one
    /// message. <i>Extension:</i> its gates are shared (<see cref="NarrowAsync"/>); it keeps its own set because emails and the
    /// assessed notice use it. <i>Cost of doing nothing:</i> a reply notifies nobody but its sender.</para>
    /// </remarks>
    /// <param name="message">As <see cref="GetEligibleRecipientsAsync"/>, plus <c>sprk_sentby</c> and <c>sprk_from</c>.</param>
    public async Task<FanOutRecipients> GetConversationRecipientsAsync(Entity message, Entity? thread, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Id == Guid.Empty)
        {
            _logger.LogWarning("[FANOUT] Message has no id — no recipients (fail closed).");
            return FanOutRecipients.None;
        }

        // The message's own people first: they are looked up before anyone else in a very long conversation.
        var rows = new List<Entity>(await LoadParticipantsAsync(message.Id, ct));
        var users = new HashSet<Guid>();
        if (thread is not null && thread.Id != Guid.Empty)
        {
            await ReadConversationAsync(async () => users.UnionWith(await LoadConversationWritersAsync(thread.Id, ct)));
            await ReadConversationAsync(async () => rows.AddRange(await LoadConversationParticipantsAsync(thread.Id, ct)));
        }

        var addresses = new List<string>();
        var seenAddresses = new HashSet<string>(StringComparer.Ordinal);
        var sender = message.GetAttributeValue<EntityReference>(MessageSentByField);
        // An author who is not a user is known only by address: they are not notified of their own post either.
        if (sender is null && message.GetAttributeValue<string>(MessageFromField) is { Length: > 0 } from)
            seenAddresses.Add(CommunicationParticipantIndexer.NormalizeAddress(from));

        foreach (var row in rows)
        {
            if (row.GetAttributeValue<EntityReference>(ParticipantSystemUserField) is { } user && user.Id != Guid.Empty)
            {
                users.Add(user.Id);
            }
            else if (row.GetAttributeValue<string>(ParticipantAddressField) is { } address && address.Contains('@'))
            {
                var normalized = CommunicationParticipantIndexer.NormalizeAddress(address);
                if (seenAddresses.Add(normalized))
                    addresses.Add(normalized);
            }
        }

        users.UnionWith(await FindUsersByAddressAsync(message.Id, addresses, ct));

        if (sender is not null)
            users.Remove(sender.Id);
        await RemoveDisabledUsersAsync(message.Id, users, ct);

        return await NarrowAsync(
            message, thread, users.Select(id => new Candidate(id, null)).ToList(),
            NotificationOwnerRefusal.ProducerCommunicationArrived, NotificationKind.CommunicationArrived, ct);

        // One failed read loses only the people it would have named.
        async Task ReadConversationAsync(Func<Task> read)
        {
            try
            {
                await read();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex, "[FANOUT] some of the people in thread {ThreadId} could not be read for message {MessageId}; the others are still considered.",
                    thread!.Id, message.Id);
            }
        }
    }

    /// <summary>One person a notice may go to: a systemuser or a contact (who is external and never notified).</summary>
    private readonly record struct Candidate(Guid? SystemUserId, Guid? ContactId);

    /// <summary>The gates every candidate passes, whichever set they come from (rules 2 and 3 of the type remarks, then #4177).</summary>
    private async Task<FanOutRecipients> NarrowAsync(
        Entity message, Entity? thread, IReadOnlyCollection<Candidate> candidates, string producer, NotificationKind kind, CancellationToken ct)
    {
        // Privacy posture — fail closed: only an EXPLICIT Open privacy state on a present thread avoids the
        // private-thread grant gate. A null thread, a missing/unreadable sprk_privacystate, or an explicit
        // Private state all route through the grant gate (mirrors CommunicationAccessFilter's fail-closed
        // IsInternalOnlyOrUnknown discipline — never default-allow on missing data).
        var threadIsPrivateOrUnknown = !IsExplicitlyOpen(thread);
        var threadId = thread?.Id ?? Guid.Empty;
        var messageCreatedOn = ReadCreatedOn(message);

        var recipients = new HashSet<Guid>();
        var externalSkipped = new HashSet<Guid>();
        foreach (var candidate in candidates)
        {
            // Candidate access context. INTERNAL is the AUTHORITATIVE systemuser.sprk_isexternal flag — NOT
            // "is a systemuser". An external party CAN be a licensed systemuser (owner confirmation
            // 2026-07-21), so inferring internal from record type would leak internal-only content to them.
            // A contact participant is always external. Only a stored `true` is external (a blank flag is internal —
            // owner round 67); an unresolvable systemuser is still external (fail closed).
            // (EvaluateMessage reads only the message flags + IsInternalUser, so a contact's Guid.Empty
            // systemuserid is never dereferenced.)
            var isInternal = candidate.SystemUserId is { } candidateUser
                && !await NotificationOwnerRefusal.IsExternalOrUnresolvableAsync(_identityResolver, _logger, "FANOUT", candidateUser, ct);
            var callerContext = new CommunicationAccessContext(
                CallerSystemUserId: candidate.SystemUserId ?? Guid.Empty,
                IsInternalUser: isInternal,
                CallerContactId: candidate.ContactId);

            // Rule 2 — internal-only exclusion. REUSE the existing filter (fail-closed on an unreadable
            // sprk_isinternalonly via IsInternalOnlyOrUnknown). A candidate that could not READ the message is
            // never PINGED about it.
            if (!_accessFilter.EvaluateMessage(callerContext, message).IsVisible)
                continue;

            // Rule 3 — private-thread gate. REUSE the fail-closed grant provider. For a private (or
            // privacy-unknown) thread, a candidate is eligible only with an active, point-forward grant; the
            // DenyAllThreadPrivateGrantProvider default returns none, so private-thread fan-out is empty until a
            // real provider ships. Do NOT bypass default-deny to "make it work".
            if (threadIsPrivateOrUnknown &&
                !await HasActiveGrantAsync(threadId, callerContext, messageCreatedOn, ct))
            {
                continue;
            }

            // Output grain — only a systemuser-typed candidate yields a pingable systemuserid (per-user
            // fan-out targets systemuserids; a contact is external and has none). A candidate that passed the
            // gates above but is a contact simply contributes no recipient.
            if (candidate.SystemUserId is not { } systemUserId || systemUserId == Guid.Empty)
                continue;

            // #4177 (owner decision "internal only"): no communication notices to external users this release. A flagged-external
            // (or unresolvable, fail closed) systemuser that passed the gates above would have been notified, so the skip is coded and
            // counted, once per user, and reaches the producer's closing log through FanOutRecipients.ExternalSkipped.
            if (!isInternal)
            {
                if (externalSkipped.Add(systemUserId))
                {
                    NotificationOwnerRefusal.ReportRecipientSkipped(
                        _logger, producer, systemUserId, kind, NotificationOwnerRefusal.ExternalRecipientCode,
                        NotificationOwnerTelemetry.ReasonExternalRecipient);
                }

                continue;
            }

            recipients.Add(systemUserId);
        }

        _logger.LogDebug(
            "[FANOUT] message={MessageId} thread={ThreadId} privateOrUnknown={Private} candidates={Candidates} recipients={Recipients} externalSkipped={ExternalSkipped}",
            message.Id, threadId, threadIsPrivateOrUnknown, candidates.Count, recipients.Count, externalSkipped.Count);

        return new FanOutRecipients(recipients, externalSkipped.Count);
    }

    /// <summary>
    /// Loads the message's participant junction rows (candidate set). App-only read via the canonical
    /// <see cref="IGenericEntityService"/>, filtered by the message lookup — mirrors
    /// <see cref="CommunicationParticipantIndexer"/>'s own junction queries. This is the queryable
    /// "who was on this message" index, not the access gate.
    /// </summary>
    private async Task<IReadOnlyList<Entity>> LoadParticipantsAsync(Guid messageId, CancellationToken ct)
    {
        var query = new QueryExpression(ParticipantEntity)
        {
            ColumnSet = new ColumnSet(
                ParticipantSystemUserField, ParticipantContactField, ParticipantIsResolvedField, ParticipantAddressField),
            Criteria =
            {
                Conditions =
                {
                    new ConditionExpression(ParticipantCommunicationField, ConditionOperator.Equal, messageId),
                },
            },
        };

        var result = await _entityService.RetrieveMultipleAsync(query, ct);
        return result.Entities.ToList();
    }

    /// <summary>The distinct users who wrote the active messages of <paramref name="threadId"/> (#4644). App-only, not the gate.</summary>
    private async Task<IReadOnlyList<Guid>> LoadConversationWritersAsync(Guid threadId, CancellationToken ct)
    {
        var query = new QueryExpression(MessageEntity)
        {
            ColumnSet = new ColumnSet(MessageSentByField),
            Distinct = true,
            TopCount = MaxConversationParticipants,
            Criteria =
            {
                Conditions =
                {
                    new ConditionExpression(MessageThreadField, ConditionOperator.Equal, threadId),
                    new ConditionExpression("statecode", ConditionOperator.Equal, 0),
                    new ConditionExpression(MessageSentByField, ConditionOperator.NotNull),
                },
            },
        };

        var rows = (await _entityService.RetrieveMultipleAsync(query, ct)).Entities;
        WarnAtLimit(rows.Count, threadId);
        return rows.Select(r => r.GetAttributeValue<EntityReference>(MessageSentByField)?.Id ?? Guid.Empty).Where(id => id != Guid.Empty).ToList();
    }

    /// <summary>
    /// #4678: takes the users who are disabled out of <paramref name="users"/>; they cannot open what they would be told about. Asked once
    /// for the whole set, because a writer is named by the messages and by the junction. Not a gate: when it cannot be read they stay,
    /// and the checks each recipient passes still decide.
    /// </summary>
    private async Task RemoveDisabledUsersAsync(Guid messageId, HashSet<Guid> users, CancellationToken ct)
    {
        foreach (var ids in users.ToArray().Chunk(UsersPerDisabledRead))
        {
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("systemuserid"),
                Criteria =
                {
                    Conditions =
                    {
                        new ConditionExpression("systemuserid", ConditionOperator.In, ids),
                        new ConditionExpression("isdisabled", ConditionOperator.Equal, true),
                    },
                },
            };

            try
            {
                foreach (var disabled in (await _entityService.RetrieveMultipleAsync(query, ct)).Entities)
                    users.Remove(disabled.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex, "[FANOUT] message {MessageId}: could not read which of {Count} users are disabled; they are still considered.",
                    messageId, ids.Length);
            }
        }
    }

    private void WarnAtLimit(int count, Guid threadId)
    {
        if (count >= MaxConversationParticipants)
        {
            _logger.LogWarning(
                "[FANOUT] thread {ThreadId} has at least {Max} distinct people; those past the limit are not considered.",
                threadId, MaxConversationParticipants);
        }
    }

    /// <summary>The distinct people and addresses on the active messages of <paramref name="threadId"/> (#4644). App-only, not the gate.</summary>
    private async Task<IReadOnlyList<Entity>> LoadConversationParticipantsAsync(Guid threadId, CancellationToken ct)
    {
        var query = new QueryExpression(ParticipantEntity)
        {
            ColumnSet = new ColumnSet(ParticipantSystemUserField, ParticipantAddressField),
            Distinct = true,
            TopCount = MaxConversationParticipants,
        };
        var message = query.AddLink(MessageEntity, ParticipantCommunicationField, "sprk_communicationid");
        message.LinkCriteria.AddCondition(MessageThreadField, ConditionOperator.Equal, threadId);
        message.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0); // a deleted message is an inactive row

        var rows = (await _entityService.RetrieveMultipleAsync(query, ct)).Entities.ToList();
        WarnAtLimit(rows.Count, threadId);
        return rows;
    }

    /// <summary>
    /// The one enabled systemuser each address belongs to (#4644). An address with none, several or no answer contributes nobody; a
    /// fault never stops the others. Logs counts only, never an address.
    /// </summary>
    private async Task<IReadOnlyCollection<Guid>> FindUsersByAddressAsync(Guid messageId, IReadOnlyList<string> addresses, CancellationToken ct)
    {
        var found = new HashSet<Guid>();
        var unanswered = 0;
        foreach (var batch in addresses.Take(MaxAddressLookups).Chunk(AddressLookupsAtOnce))
        {
            foreach (var (answered, user) in await Task.WhenAll(batch.Select(FindOneAsync)))
            {
                if (!answered)
                    unanswered++;
                else if (user is { } id)
                    found.Add(id);
            }
        }

        if (unanswered > 0 || addresses.Count > MaxAddressLookups)
        {
            _logger.LogWarning(
                "[FANOUT] message {MessageId}: {Unanswered} address(es) could not be looked up and {Skipped} were past the limit; nobody is notified for them.",
                messageId, unanswered, Math.Max(0, addresses.Count - MaxAddressLookups));
        }

        return found;

        async Task<(bool Answered, Guid? User)> FindOneAsync(string address)
        {
            try
            {
                var lookup = await _contactIdentities.FindEnabledSystemUsersByEmailAsync(address, ct);
                var matches = ContactBindingDecision.MatchingEnabledSystemUserIds(lookup, address);
                return (lookup.Status == LookupStatus.Read, matches.Count == 1 ? matches[0] : null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return (false, null);
            }
        }
    }

    /// <summary>
    /// True only when the thread's <c>sprk_privacystate</c> is EXPLICITLY Open. A null thread, a missing/
    /// unreadable state, or an explicit Private state all return false → the private-thread grant gate applies
    /// (fail closed).
    /// </summary>
    private static bool IsExplicitlyOpen(Entity? thread)
    {
        var state = thread?.GetAttributeValue<OptionSetValue>(ThreadPrivacyStateField);
        return state is not null && state.Value == (int)ThreadPrivacyState.Open;
    }

    /// <summary>
    /// Fail-closed active-grant check for a candidate on a private thread — composes
    /// <see cref="IThreadPrivateGrantProvider.GetActiveGrantsAsync"/> (which itself returns EMPTY on any error).
    /// A grant is honored only for THIS candidate (<see cref="ThreadPrivateGrant.PrincipalId"/> match) and only
    /// point-forward (<c>message.createdon &gt;= grant.EffectiveFrom</c>, per D-04). An unreadable
    /// <c>createdon</c> cannot satisfy the point-forward boundary, so it excludes (fail closed). Under the
    /// default deny-all provider this always returns false.
    /// </summary>
    private async Task<bool> HasActiveGrantAsync(
        Guid threadId,
        CommunicationAccessContext caller,
        DateTimeOffset? messageCreatedOn,
        CancellationToken ct)
    {
        if (threadId == Guid.Empty || caller.CallerSystemUserId == Guid.Empty)
            return false; // no thread to grant against, or a non-systemuser candidate → cannot hold a grant.

        var grants = await _grantProvider.GetActiveGrantsAsync(threadId, caller, ct);
        if (grants.Count == 0)
            return false;

        return messageCreatedOn is { } createdOn
            && grants.Any(g => g.PrincipalId == caller.CallerSystemUserId && createdOn >= g.EffectiveFrom);
    }

    private static DateTimeOffset? ReadCreatedOn(Entity message)
    {
        var value = message.GetAttributeValue<DateTime?>(MessageCreatedOnField);
        return value is { } dt ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)) : null;
    }
}
