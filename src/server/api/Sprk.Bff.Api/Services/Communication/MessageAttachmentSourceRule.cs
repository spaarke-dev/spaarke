using Microsoft.Extensions.DependencyInjection;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using CheckedAttachmentSource = Sprk.Bff.Api.Services.Communication.CommunicationService.CheckedAttachmentSource;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// The secure-source copy rule of the Message pre-flight (messaging-communication-app-r4 task 005, FR-09; design §6, owner
/// decision 2026-10-06 "a copy is as protected as its source"; the rule as decided by unified-access-control-r2 on
/// 2026-12-08, notes/decisions.md). The materializer writes a NEW <c>sprk_document</c> in the message's container, readable by
/// every reader of the message, so a source whose audience is narrower is refused BEFORE anything is sent:
/// <list type="bullet">
/// <item><b>(a)</b> the source sits in a SECURE record's container (<see cref="CommunicationService.DecideSourceSecurityAsync"/>,
/// the email archive's composition) and the message's destination container differs. The destination is the materializer's own
/// decision (<see cref="CommunicationContainerResolver.ResolvePreparedContainerAsync"/> over the PREPARED row, with the
/// materializer's fallback <c>Communication:ArchiveContainerId</c>), asked only when a source is secure.</item>
/// <item><b>(b) layer 1</b> the source is Restricted for copy (<see cref="IsRestrictedForCopy"/>, over THE narrowing,
/// <see cref="InternalRouteDocumentNarrowing"/>) and a participant — the sender or an addressee in To ∪ Cc ∪ Bcc — is flagged
/// external (uac-r2 197b's user read, <see cref="RestrictedExternalShareRemover.ReadUsersAsync"/>) or is an outside recipient
/// (an address with no enabled systemuser, <see cref="IContactIdentityStore.FindEnabledSystemUsersByEmailAsync"/>).</item>
/// </list>
/// </summary>
/// <remarks>
/// <para><b>Why a type of its own</b> (K7, uac-r2 2026-12-09): the app-only narrowing seams have an allow-list of consumers
/// (<c>ExternalDocumentNarrowingGuardTests.AllowedSeamConsumers</c>), keyed on the OUTERMOST type. This small top-level type is
/// the listed consumer, so the rest of <see cref="CommunicationService"/> cannot reach the seam. It is static and holds no
/// state: <see cref="CommunicationService"/> passes in what it already has (its scope factory, its archive container setting,
/// its contact identity store and its logger), so there is no DI registration.</para>
/// <para><b>Fails closed.</b> Anything that cannot be decided — a source or destination that is undecidable, ambiguous, not
/// found or faulted; a narrowing that faults or does not decide a document; an address or user flag that cannot be read; a
/// seam the host does not compose — refuses. One refusal (<see cref="CommunicationService.AttachmentSourceProtectedCode"/>, 422)
/// for every case: it carries the correlation id and the caller's own document id, and names no record, container, participant
/// or rule (the log line says which rule fired). Throws; nothing is sent or written.</para>
/// <para><b>A local upload passes by construction:</b> a record-less <c>sprk_document</c> with no Access Permission (Standard)
/// in the sender's business-unit container is neither secure nor Restricted. Known limit (accepted by uac-r2): it is refused
/// when a misprovisioned secure record claims that business-unit container (fail closed; the secure-record census reports it).</para>
/// <para><b>(c), owner 2026-12-08:</b> a Restricted-for-copy source that is allowed (no widening participant) is returned with
/// <see cref="CheckedAttachmentSource.OwnAccessPermission"/> = Restricted, from the SAME narrowing answer (not read again), so
/// the materializer creates its copy with that own narrowing (D7: a person-equivalent own Restricted with its non-provisional
/// record). Every other source is returned unchanged.</para>
/// </remarks>
internal static class MessageAttachmentSourceRule
{
    /// <summary>
    /// Applies rules (a) and (b) to <paramref name="sources"/> (the checked sources of one Message send) and returns them, each
    /// Restricted-for-copy one marked with its copy's own Restricted (c). Throws the FR-09 refusal on any refusal.
    /// </summary>
    /// <param name="request">The send request (its To, Cc and Bcc are the addressees).</param>
    /// <param name="preparedRecord">The PREPARED message row, whose container the materializer would write to.</param>
    /// <param name="senderSystemUserId">The sender's systemuser id (a participant).</param>
    /// <param name="sources">The sources that passed the check step.</param>
    /// <param name="scopeFactory">The caller's scope factory (the rule resolves its readers and the seam per call).</param>
    /// <param name="archiveContainerId">The materializer's fallback container (<c>Communication:ArchiveContainerId</c>).</param>
    /// <param name="contactIdentities">The internal-user email read; null refuses any send that names an addressee.</param>
    /// <param name="logger">The caller's logger (the refusal's warning line).</param>
    /// <param name="correlationId">The send's correlation id.</param>
    /// <param name="ct">Cancellation token.</param>
    internal static async Task<IReadOnlyList<CheckedAttachmentSource>> RefuseProtectedAttachmentSourcesAsync(
        SendCommunicationRequest request,
        DataverseEntity preparedRecord,
        Guid senderSystemUserId,
        IReadOnlyList<CheckedAttachmentSource> sources,
        IServiceScopeFactory? scopeFactory,
        string? archiveContainerId,
        IContactIdentityStore? contactIdentities,
        ILogger logger,
        string correlationId,
        CancellationToken ct)
    {
        if (sources.Count == 0)
            return sources;

        using var scope = (scopeFactory ?? throw new InvalidOperationException(
            "IServiceScopeFactory is required to check message attachment sources.")).CreateScope();
        var services = scope.ServiceProvider;

        // ── Rule (a): a secure source may be copied only into its own secure container ──────────────────────────────
        var containerResolver = services.GetService<RecordContainerResolver>();
        var destinationAsked = false;
        string? destination = null;
        foreach (var source in sources)
        {
            if (containerResolver is null || !Guid.TryParse(source.DocumentId, out var sourceId))
                throw SourceProtected(logger, source, "a", "the source cannot be decided", correlationId, null);

            CommunicationService.SourceSecurity security;
            try
            {
                security = await CommunicationService.DecideSourceSecurityAsync(containerResolver, sourceId, source.DriveId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw SourceProtected(logger, source, "a", "the source's container could not be decided", correlationId, ex);
            }

            if (security.UndecidedReason is { } undecided)
                throw SourceProtected(logger, source, "a", undecided, correlationId, null);

            if (security.SecureContainerId is not { } secureContainer)
                continue;

            if (!destinationAsked)
            {
                destinationAsked = true;
                var communicationContainers = services.GetService<CommunicationContainerResolver>();
                if (communicationContainers is null)
                    throw SourceProtected(logger, source, "a", "the message's container cannot be decided", correlationId, null);
                try
                {
                    destination = await communicationContainers.ResolvePreparedContainerAsync(
                        preparedRecord, archiveContainerId, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw SourceProtected(logger, source, "a", "the message's container could not be decided", correlationId, ex);
                }
            }

            if (string.IsNullOrWhiteSpace(destination) || !RecordContainerResolver.IsSameContainerId(secureContainer, destination))
                throw SourceProtected(logger, source, "a", "the source is in a secure record's container and the message's container differs", correlationId, null);
        }

        // ── Rule (b) layer 1: a Restricted source may not be copied to a flagged-external or outside participant ────────
        var narrowing = services.GetService<InternalRouteDocumentNarrowing>();
        if (narrowing is null)
            throw SourceProtected(logger, sources[0], "b", "the document narrowing is not composed", correlationId, null);

        DocumentNarrowingResult narrowed;
        try
        {
            narrowed = await narrowing(sources.Select(s => Guid.Parse(s.DocumentId)).ToList(), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw SourceProtected(logger, sources[0], "b", "the sources' Access Permission could not be read", correlationId, ex);
        }

        var restricted = sources.FirstOrDefault(s => IsRestrictedForCopy(narrowed, Guid.Parse(s.DocumentId)));
        if (restricted is null)
            return sources;

        var widening = await FirstWideningParticipantAsync(request, senderSystemUserId, services, contactIdentities, ct);
        if (widening is not null)
            throw SourceProtected(logger, restricted, "b", widening, correlationId, null);

        // ── (c): allowed, so each Restricted-for-copy source's copy is created with its own Restricted ─────────────────
        return sources
            .Select(s => IsRestrictedForCopy(narrowed, Guid.Parse(s.DocumentId))
                ? s with { OwnAccessPermission = Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Restricted }
                : s)
            .ToList();
    }

    /// <summary>
    /// FR-09 (b): the source is "Restricted or under a Restricted parent" — every reason THE narrowing hides it for (its own or an
    /// ancestor's Restricted or unreadable value, a chain that cannot be known, and — decision B, uac-r2 2026-12-09 — a first
    /// communication hidden by its own narrowing: <see cref="DocumentNarrowingReason.CommunicationRestricted"/>), and any answer
    /// that is not a decision (a faulted read, a document not decided). Not <see cref="DocumentNarrowingReason.CommunicationHidden"/>
    /// alone: a document hidden only because its message is internal-only or has no Open thread is not Restricted (every inbound
    /// email starts internal-only).
    /// </summary>
    internal static bool IsRestrictedForCopy(DocumentNarrowingResult narrowed, Guid documentId) =>
        narrowed.Faulted
        || narrowed.ReasonFor(documentId) is not (DocumentNarrowingReason.Visible or DocumentNarrowingReason.CommunicationHidden);

    /// <summary>
    /// FR-09 (b) layer 1's participants — the sender and every addressee in To ∪ Cc ∪ Bcc — and the first reason one of them
    /// widens a Restricted source's audience (for the log), or <c>null</c> when none does. An address that resolves to no enabled
    /// systemuser, or whose read does not complete, is an OUTSIDE RECIPIENT. A systemuser the 197b user read does not return, or a
    /// read that faults, counts as flagged external; a stored <c>sprk_isexternal = true</c> is flagged (a blank flag is internal,
    /// owner round 67, as everywhere the read is used).
    /// </summary>
    private static async Task<string?> FirstWideningParticipantAsync(
        SendCommunicationRequest request, Guid senderSystemUserId, IServiceProvider services,
        IContactIdentityStore? contactIdentities, CancellationToken ct)
    {
        var participants = new HashSet<Guid> { senderSystemUserId };
        foreach (var address in CommunicationService.DistinctRecipientAddresses(request))
        {
            if (contactIdentities is null)
                return "an addressee cannot be resolved to a user";

            SystemUserEmailLookup lookup;
            try
            {
                lookup = await contactIdentities.FindEnabledSystemUsersByEmailAsync(address, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return "an addressee could not be resolved to a user";
            }

            var matches = ContactBindingDecision.MatchingEnabledSystemUserIds(lookup, address);
            if (lookup.Status != LookupStatus.Read || matches.Count == 0)
                return "an addressee is an outside recipient";

            participants.UnionWith(matches);
        }

        if (participants.Contains(Guid.Empty))
            return "a participant has no user id";

        var userReader = services.GetService<DataverseWebApiClient>();
        if (userReader is null)
            return "the participants' external flag cannot be read";

        Dictionary<Guid, Sprk.Bff.Api.Api.ExternalAccess.InternalShareEndpoints.SystemUserRow> users;
        try
        {
            users = await RestrictedExternalShareRemover.ReadUsersAsync(userReader, participants.ToList(), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return "the participants' external flag could not be read";
        }

        return participants.Any(id => !users.TryGetValue(id, out var user) || user.IsExternal == true)
            ? "a participant is flagged external or could not be read"
            : null;
    }

    /// <summary>
    /// THE FR-09 refusal (422 <see cref="CommunicationService.AttachmentSourceProtectedCode"/>): one text for both rules, the
    /// correlation id and the caller's own document id (signed off by uac-r2). The rule and the reason go to the log only.
    /// </summary>
    private static SdapProblemException SourceProtected(
        ILogger logger, CheckedAttachmentSource source, string rule, string reason, string correlationId, Exception? fault)
    {
        logger.LogWarning(
            fault,
            "Message attachment refused by the secure-source rule (FR-09 {Rule}: {Reason}); nothing was sent | DocumentId: {DocumentId}, "
            + "CorrelationId: {CorrelationId}",
            rule, reason, source.DocumentId, correlationId);

        return new SdapProblemException(
            code: CommunicationService.AttachmentSourceProtectedCode,
            title: CommunicationService.AttachmentSourceProtectedTitle,
            detail: CommunicationService.AttachmentSourceProtectedDetail,
            statusCode: 422,
            extensions: new Dictionary<string, object>
            {
                ["correlationId"] = correlationId,
                ["failedDocumentId"] = source.DocumentId,
            });
    }
}
