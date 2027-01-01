using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Services.Ai.Nodes;

/// <summary>#1548: what <see cref="NotificationRecipientAccess"/> decided for one (record, recipient).</summary>
public enum NotificationRecipientDecision
{
    /// <summary>The recipient could read the record: the notification may name it.</summary>
    Allowed,

    /// <summary>A rule says the recipient cannot read it: no notification (a settled answer, like a duplicate).</summary>
    Refused,

    /// <summary>Whether the recipient can read it could not be told (a fault): no notification, reported as a failure.</summary>
    Unverified,
}

/// <summary>
/// GitHub #1548 (owner direction D-98): may an appnotification about a record be written to this recipient? The ONE check every
/// live appnotification write through <see cref="NotificationActionCore"/> passes (<c>ActionSeam</c>, for
/// <c>EbillingNotificationJobHandler</c>, <c>CommunicationArrivedProducer</c> and <c>OutputRouter</c>). The notification
/// playbook executor is dead under D-100 and is deleted by #1507; it does not ask.
/// </summary>
/// <remarks>
/// <para><b>The rule.</b> A record is named to a recipient (a systemuser) only when ALL of these hold:</para>
/// <list type="number">
/// <item><b>Dataverse says Read.</b> <c>RetrievePrincipalAccess</c> asked app-only with Principal = the recipient
/// (<see cref="CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync"/>): ownership, Secure team ownership, business-unit
/// depth and shares are all Dataverse's. A Direct or private message thread is secured the same way (its owner and the POA shares
/// to its participants), so this step decides it too; <c>sprk_isprivate</c> is display metadata that never gates a read. A refusal
/// on an organization-owned table (0x80040800) is not an answer, so it fails closed here.</item>
/// <item><b>Not walled.</b> Each governing root of the record (the record itself when it is a matter, project or work
/// assignment; its core-ancestor stamps when it is a child, <see cref="CoreAncestorResolver.ResolveStampsAsync"/>; the records
/// a RECORD thread is filed under, <see cref="RecordThreadFiling.ParentsOf"/>, for the thread and for a message in it; a Signal's
/// or Decision Record's <c>sprk_regarding{core}</c> stamp) is asked through THE write-time No Access decision,
/// <see cref="SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync(string, Guid, Guid, SecureWallRecordScope, CancellationToken)"/>
/// (<see cref="SecureWallRecordScope.AsFlagged"/>), which also walks every secure matter or project the root is filed under
/// (<c>SecureRootInheritance.ReadSecureParentsAsync</c>). It is secure-only, as access enforcement is (owner Q4 / N3): an entry
/// vetoes on a secure record or one filed below a secure record, and removes nothing on a non-secure one. A record whose
/// governing roots cannot be told (a table the resolver does not classify included) is Unverified, never "walled by nothing".</item>
/// <item><b>Externally visible, for a flagged-external recipient.</b> When the recipient's stored <c>sprk_isexternal</c> is true
/// (<see cref="ISystemUserIdentityResolver.IsExternalAsync"/>; a blank flag is internal), THE external visibility predicate
/// (<see cref="AppOnlyExternalVisibility"/>) must answer Visible. The one exception is task 197b's: a Direct thread filed under
/// nothing, which the predicate leaves Undecided only for having no root
/// (<see cref="ExternalRowVisibility.UndecidedOnlyForNoRoot"/>), is named to its own participants
/// (<see cref="IDirectThreadAccessService.GetParticipantSystemUserIdsAsync"/>).</item>
/// </list>
/// <para><b>Three answers.</b> <see cref="NotificationRecipientDecision.Refused"/> is a settled rule answer, logged at
/// Information. <see cref="NotificationRecipientDecision.Unverified"/> is a fault (a read that throws or answers nothing, a record
/// not found, a governing record that cannot be derived, an unverifiable wall), logged at Warning with ids and a reason code only,
/// never a name, subject, email or UPN. Both withhold the notification. Only the caller's own cancellation propagates.</para>
/// <para><b>Memo.</b> One instance lives for one lease: one seam call (<c>ActionSeam</c>, one recipient), or one emit of a producer that
/// checks several recipients of one record (<c>CommunicationArrivedProducer</c>, <c>CommunicationRiActionService</c>). Sharing the instance
/// across recipients is safe because every kept answer is keyed by the recipient (the settled answer per (record, recipient), the externality
/// per recipient) and every per-record read is keyed by the record (its governing roots, a thread's row and participants, its external
/// visibility), which does not depend on who is asking; one recipient's answer is never served for another. Within a decision a part read
/// twice is read once (a Direct thread's row serves both its governing roots and the task 197b exception); a repeat ask of the same
/// (record, recipient) is answered from its kept settled answer. A fault is never kept, so a later ask re-reads. Nothing is cached across
/// leases.</para>
/// <para><b>Seams.</b> <see cref="WallAsync"/> and <see cref="DirectThreadParticipantAsync"/> are virtual for tests of the
/// composition; the tests also run the real guard, resolver and thread filing over a Dataverse-level fake.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>AssignTaskRecipientGate</c> asks a similar question
/// for one Assign Task email assignee; <see cref="CallerRecordAccessProbe"/>, <see cref="SecureShareNoAccessGuard"/>,
/// <see cref="CoreAncestorResolver"/>, <see cref="RecordThreadFiling"/>, <see cref="ISystemUserIdentityResolver"/>,
/// <see cref="AppOnlyExternalVisibility"/> and <see cref="IDirectThreadAccessService"/> each answer one part, and all are called
/// unchanged. (2) Extension: the gate decides for a contact (who it represents, its external grants), so it cannot be widened to a
/// systemuser recipient on any record without changing its owner-approved rules; <see cref="NotificationActionCore"/> is
/// constructed inline and cannot take scoped dependencies, so the composition sits beside it as one scoped class. (3) Cost of
/// doing nothing: an invoice approval, a new message or a playbook notification output names a record (its title, subject or
/// sender) to a recipient who cannot read it (#1548).</para>
/// </remarks>
public class NotificationRecipientAccess
{
    /// <summary>The skip reason a refused notification reports (no record, id or person named).</summary>
    internal const string SkipReason = "Recipient cannot read the regarding record";

    /// <summary>The tables outside the access taxonomy whose own stamp says what governs a row (<see cref="GoverningRecordsAsync"/>). A table
    /// that joins <see cref="CoreAncestorResolver.StampedOutsideAccessTaxonomy"/> is not answered here by that alone.</summary>
    internal static readonly IReadOnlyList<string> GovernedByTheirStamp = ["sprk_signal", "sprk_decisionrecord"];

    private readonly CallerRecordAccessProbe _probe;
    private readonly SecureShareNoAccessGuard _noAccessGuard;
    private readonly CoreAncestorResolver _coreAncestors;
    private readonly ISystemUserIdentityResolver _identities;
    private readonly AppOnlyExternalVisibility _visibility;
    private readonly IDirectThreadAccessService _directThreads;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<NotificationRecipientAccess> _logger;

    // Per (record, recipient): settled answers only.
    private readonly ConcurrentDictionary<(string Table, Guid RecordId, Guid RecipientId), Verdict> _answers = new();

    // The refusals CheckAsync has logged.
    private readonly ConcurrentDictionary<(string Table, Guid RecordId, Guid RecipientId), bool> _refusalsLogged = new();

    // Per recipient.
    private readonly ConcurrentDictionary<Guid, bool> _externality = new();

    // Per record, for the instance's lifetime (one seam call): what governs it, its thread row, its external visibility, a thread's participants.
    private readonly ConcurrentDictionary<(string Table, Guid Id), IReadOnlyList<(string Table, Guid Id)>> _governing = new();
    private readonly ConcurrentDictionary<Guid, Entity> _threads = new();
    private readonly ConcurrentDictionary<(string Table, Guid Id), ExternalRowVisibility> _visibilities = new();
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<Guid>> _directParticipants = new();

    public NotificationRecipientAccess(
        CallerRecordAccessProbe probe,
        SecureShareNoAccessGuard noAccessGuard,
        CoreAncestorResolver coreAncestors,
        ISystemUserIdentityResolver identities,
        AppOnlyExternalVisibility visibility,
        IDirectThreadAccessService directThreads,
        IGenericEntityService entities,
        ILogger<NotificationRecipientAccess> logger)
    {
        _probe = probe;
        _noAccessGuard = noAccessGuard;
        _coreAncestors = coreAncestors;
        _identities = identities;
        _visibility = visibility;
        _directThreads = directThreads;
        _entities = entities;
        _logger = logger;
    }

    /// <summary>
    /// Whether <paramref name="recipientId"/> may be sent a notification naming <paramref name="recordTable"/>
    /// <paramref name="recordId"/>. Never throws, except the caller's own cancellation: every fault is
    /// <see cref="NotificationRecipientDecision.Unverified"/>.
    /// </summary>
    public virtual async Task<NotificationRecipientDecision> CheckAsync(
        Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
    {
        var table = TableOf(recordTable);
        var verdict = await AnswerAsync(recipientId, table, recordId, ct).ConfigureAwait(false);
        if (verdict.Reason == NotFullyNamedReason)
        {
            _logger.LogWarning(
                "[NOTIFY-RECIPIENT-ACCESS] No notification for recipient {RecipientId} about {Table} {RecordId}: the record or recipient " +
                "is not fully named (missing_record_or_recipient), so whether the recipient can read it cannot be checked (fail closed).",
                recipientId, table, recordId);
        }
        else if (verdict.Decision == NotificationRecipientDecision.Unverified)
        {
            _logger.LogWarning(
                "[NOTIFY-RECIPIENT-ACCESS] No notification for recipient {RecipientId} about {Table} {RecordId}: whether the recipient " +
                "can read it could not be checked ({Reason}); fail closed.",
                recipientId, table, recordId, verdict.Reason);
        }
        else if (verdict.Decision == NotificationRecipientDecision.Refused && _refusalsLogged.TryAdd((table!, recordId, recipientId), true))
        {
            // Once per (record, recipient), also when CheckReadAsync kept the answer first.
            _logger.LogInformation(
                "[NOTIFY-RECIPIENT-ACCESS] No notification for recipient {RecipientId} about {Table} {RecordId} ({Reason}).",
                recipientId, table, recordId, verdict.Reason);
        }

        return verdict.Decision;
    }

    /// <summary>
    /// The same answer as <see cref="CheckAsync"/>, with its reason code, for a caller that sends no notification: how far the person a run
    /// acts for may read it (<c>RunOnBehalfOfResolver</c>), and whether the person who started a run may read its documents
    /// (<c>DurableRunAccessCheck</c>, which asks a new instance every time). This type logs nothing here; the caller logs its own outcome.
    /// Never throws, except the caller's own cancellation.
    /// </summary>
    internal virtual async Task<(NotificationRecipientDecision Decision, string Reason)> CheckReadAsync(
        Guid personId, string? recordTable, Guid recordId, CancellationToken ct)
    {
        var verdict = await AnswerAsync(personId, TableOf(recordTable), recordId, ct).ConfigureAwait(false);
        return (verdict.Decision, verdict.Reason);
    }

    private const string NotFullyNamedReason = "missing_record_or_recipient";

    private static string? TableOf(string? recordTable) => recordTable?.Trim().ToLowerInvariant();

    /// <summary>
    /// The one answer both checks give: a record or person that is not fully named, and every fault, is Unverified; a settled answer is kept
    /// (<see cref="_answers"/>), an Unverified one never.
    /// </summary>
    private async Task<Verdict> AnswerAsync(Guid recipientId, string? table, Guid recordId, CancellationToken ct)
    {
        if (recipientId == Guid.Empty || recordId == Guid.Empty || string.IsNullOrEmpty(table))
            return Verdict.Unknown(NotFullyNamedReason);

        if (_answers.TryGetValue((table, recordId, recipientId), out var known))
            return known;

        Verdict verdict;
        try
        {
            verdict = await DecideAsync(recipientId, table, recordId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            verdict = Verdict.Unknown("exception:" + ex.GetType().Name);
        }

        if (verdict.Decision != NotificationRecipientDecision.Unverified)
            _answers[(table, recordId, recipientId)] = verdict;
        return verdict;
    }

    private async Task<Verdict> DecideAsync(Guid recipientId, string table, Guid recordId, CancellationToken ct)
    {
        // 1. Dataverse's own answer for the recipient (ownership, Secure team ownership, BU depth, shares; a 404 is None).
        var entitySet = await _entities.GetEntitySetNameAsync(table, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(entitySet))
            return Verdict.Unknown("entity_set_unreadable");

        var rights = await _probe.GetPrincipalRightsAppOnlyOrUnknownAsync(recipientId, entitySet, recordId, ct).ConfigureAwait(false);
        if (rights is not { } answered)
            return Verdict.Unknown("principal_access_unanswered");
        if (!answered.HasFlag(AccessRights.Read))
            return Verdict.Refused("recipient_cannot_read");

        // 2. THE No Access decision on every governing root (secure-only; it walks each root's secure parents itself).
        if (await NoAccessVerdictAsync(recipientId, table, recordId, ct).ConfigureAwait(false) is { } walled)
            return walled;

        // 3. A recipient flagged external sees only what THE external visibility predicate shows.
        if (!await IsFlaggedExternalAsync(recipientId, ct).ConfigureAwait(false))
            return Verdict.Allowed;

        var visibility = await VisibilityAsync(table, recordId, ct).ConfigureAwait(false);
        if (visibility.IsVisible(table, recordId) && !visibility.Faulted)
            return Verdict.Allowed;
        if (!visibility.IsVisible(table, recordId) && !visibility.IsUndecided(table, recordId))
            return Verdict.Refused("hidden_from_external_recipient"); // a sound rule hid it, faulted decision or not
        if (visibility.Faulted)
            return Verdict.Unknown("external_visibility_faulted");

        // Task 197b's exception, bounded as DirectMessageParticipantShares.DecideForDirectParticipantsAsync bounds it: undecided
        // ONLY for having no root, on a Direct thread filed under nothing, for one of its own participants.
        if (visibility.UndecidedOnlyForNoRoot(table, recordId)
            && string.Equals(table, RecordThreadFiling.ThreadTable, StringComparison.Ordinal))
        {
            var participant = await DirectThreadParticipantAsync(recordId, recipientId, ct).ConfigureAwait(false);
            if (participant is null)
                return Verdict.Unknown("direct_thread_unreadable");
            if (participant.Value)
                return Verdict.Allowed;
        }

        return visibility.MayAnswerLater(table, recordId)
            ? Verdict.Unknown("external_visibility_undecided")
            : Verdict.Refused("external_visibility_undecided");
    }

    /// <summary>
    /// Step 2 alone, shared (spaarke-ai-platform-consolidation-r1 task 063f, uac-r2's read-time veto): THE No Access decision for
    /// <paramref name="recipientId"/> on every governing root of <paramref name="recordTable"/> <paramref name="recordId"/>, as
    /// <see cref="CheckAsync"/> asks it. <see cref="NotificationRecipientDecision.Refused"/> when an entry walls the user off any root,
    /// <see cref="NotificationRecipientDecision.Unverified"/> when the roots or a list cannot be told (or the read faults), else
    /// <see cref="NotificationRecipientDecision.Allowed"/>. It does not ask Dataverse's rights or the external rule, logs nothing (the caller
    /// logs its own outcome) and keeps no answer. Only the caller's own cancellation propagates.
    /// </summary>
    internal virtual async Task<NotificationRecipientDecision> CheckNoAccessAsync(
        Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
    {
        var table = recordTable?.Trim().ToLowerInvariant();
        if (recipientId == Guid.Empty || recordId == Guid.Empty || string.IsNullOrEmpty(table))
            return NotificationRecipientDecision.Unverified;

        try
        {
            var walled = await NoAccessVerdictAsync(recipientId, table, recordId, ct).ConfigureAwait(false);
            return walled?.Decision ?? NotificationRecipientDecision.Allowed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return NotificationRecipientDecision.Unverified;
        }
    }

    /// <summary>Step 2: the No Access verdict over every governing root, or <see langword="null"/> when no list walls the recipient off.</summary>
    private async Task<Verdict?> NoAccessVerdictAsync(Guid recipientId, string table, Guid recordId, CancellationToken ct)
    {
        var governing = await GoverningRecordsAsync(table, recordId, ct).ConfigureAwait(false);
        if (governing.Roots is null)
            return Verdict.Unknown(governing.FaultReason);

        string? unverifiable = null;
        foreach (var (rootTable, rootId) in governing.Roots)
        {
            var wall = await WallAsync(rootTable, rootId, recipientId, ct).ConfigureAwait(false);
            if (wall.Outcome == SecureShareWallOutcome.Walled)
                return Verdict.Refused("no_access_entry"); // final: a wall on any root wins over a fault on another
            if (wall.Outcome == SecureShareWallOutcome.Unverifiable)
                unverifiable ??= "no_access_unverifiable:" + (wall.Fault ?? "unknown");
        }

        return unverifiable is not null ? Verdict.Unknown(unverifiable) : null;
    }

    /// <summary>
    /// THE write-time No Access decision for <paramref name="recipientId"/> on one governing root and every secure record it is
    /// filed under (<see cref="SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync(string, Guid, Guid, SecureWallRecordScope, CancellationToken)"/>,
    /// asked <see cref="SecureWallRecordScope.AsFlagged"/>: secure-only). Never throws a read fault (the guard answers
    /// Unverifiable).
    /// </summary>
    internal virtual Task<SecureShareWallDecision> WallAsync(string table, Guid id, Guid recipientId, CancellationToken ct) =>
        _noAccessGuard.CheckRecordAndSecureParentsAsync(table, id, recipientId, SecureWallRecordScope.AsFlagged, ct);

    /// <summary>
    /// The roots that govern <paramref name="table"/> <paramref name="recordId"/>, or the reason they cannot be told (fail closed):
    /// <list type="bullet">
    /// <item>a message thread (<see cref="RecordThreadFiling.ThreadTable"/>, which the resolver does not classify): the records a
    /// RECORD thread files its messages under (<see cref="RecordThreadFiling.ParentsOf"/>; a Direct thread files under none);</item>
    /// <item>a Signal or Decision Record (<see cref="CoreAncestorResolver.StampedOutsideAccessTaxonomy"/>, which the resolver does
    /// not classify either): the records its <c>sprk_regarding{core}</c> stamp names (<see cref="StampedRootsAsync"/>). Only the two
    /// (<see cref="GovernedByTheirStamp"/>): any other table of that list stays unclassified below, so its notification is withheld;</item>
    /// <item>any other table: its core-ancestor answer (the record itself when it is a matter, project, work assignment or service
    /// request; its stamps when it is a child) and, for a table whose rows sit in threads (<see cref="RecordThreadFiling.AppliesTo"/>:
    /// a message), ALSO the records its thread files it under (<see cref="RecordThreadFiling.ParentsAsync"/>). A table the resolver
    /// cannot classify has no known governing record, so it answers a fault, never "governed by nothing".</item>
    /// </list>
    /// Each child among the thread's parents is resolved to its own core ancestors. Empty when the record is filed under nothing.
    /// Memoized per record for the run (a fault is not kept).
    /// </summary>
    private async Task<GoverningRoots> GoverningRecordsAsync(string table, Guid recordId, CancellationToken ct)
    {
        if (_governing.TryGetValue((table, recordId), out var known))
            return GoverningRoots.Of(known);

        var collected = new List<(string Table, Guid Id)>();
        if (string.Equals(table, RecordThreadFiling.ThreadTable, StringComparison.Ordinal))
        {
            var thread = await ThreadAsync(recordId, ct).ConfigureAwait(false);
            if (thread is null)
                return GoverningRoots.Fault("governing_record_unresolved");

            var filed = await FilingRootsAsync(RecordThreadFiling.ParentsOf(thread), collected, ct).ConfigureAwait(false);
            if (filed is not null)
                return GoverningRoots.Fault(filed);
        }
        else if (GovernedByTheirStamp.Contains(table, StringComparer.Ordinal))
        {
            var stamped = await StampedRootsAsync(table, recordId, ct).ConfigureAwait(false);
            if (stamped.Roots is null)
                return stamped;
            collected.AddRange(stamped.Roots);
        }
        else
        {
            var own = await ResolvedRootsAsync(table, recordId, ct).ConfigureAwait(false);
            if (own.Roots is null)
                return own;
            collected.AddRange(own.Roots);

            if (RecordThreadFiling.AppliesTo(table))
            {
                // A message also takes its thread's filing (the one rule, RecordThreadFiling): a message whose own stamps are
                // empty still sits under the secure matter its record thread is filed under. A thread that cannot be read
                // throws (ReadThreadAsync), and the whole decision is Unverified.
                var message = await _entities
                    .RetrieveAsync(table, recordId, new[] { RecordThreadFiling.ThreadColumn }, ct).ConfigureAwait(false);
                if (message is null)
                    return GoverningRoots.Fault("governing_record_unresolved");

                var threadId = message.GetAttributeValue<EntityReference>(RecordThreadFiling.ThreadColumn)?.Id;
                var parents = await RecordThreadFiling.ParentsAsync(_entities, table, threadId, ct).ConfigureAwait(false);
                var filed = await FilingRootsAsync(parents, collected, ct).ConfigureAwait(false);
                if (filed is not null)
                    return GoverningRoots.Fault(filed);
            }
        }

        IReadOnlyList<(string Table, Guid Id)> roots = collected.Where(r => r.Id != Guid.Empty).Distinct().ToList();
        _governing[(table, recordId)] = roots;
        return GoverningRoots.Of(roots);
    }

    /// <summary>
    /// Adds the roots of each record a thread files under (<paramref name="parents"/>) to <paramref name="collected"/>: a core
    /// record itself, any other its core-ancestor answer. <c>null</c> when all were resolved, else the fault.
    /// </summary>
    private async Task<string?> FilingRootsAsync(
        IReadOnlyList<RecordOwnershipParent> parents, List<(string Table, Guid Id)> collected, CancellationToken ct)
    {
        foreach (var parent in parents)
        {
            var parentTable = parent.EntityLogicalName.Trim().ToLowerInvariant();
            if (CoreAncestorResolver.IsCoreRecordEntity(parentTable))
            {
                collected.Add((parentTable, parent.RecordId));
                continue;
            }

            var above = await ResolvedRootsAsync(parentTable, parent.RecordId, ct).ConfigureAwait(false);
            if (above.Roots is null)
                return above.FaultReason;
            collected.AddRange(above.Roots);
        }

        return null;
    }

    /// <summary>
    /// The core-ancestor answer for one record: its stamps, or none; a fault on a failed derivation, and on a table the resolver
    /// does not classify (<see cref="CoreAncestorStatus.Unclassified"/>): what governs such a record is not known, so no wall
    /// could be asked (fail closed).
    /// </summary>
    private async Task<GoverningRoots> ResolvedRootsAsync(string table, Guid recordId, CancellationToken ct)
    {
        var result = await _coreAncestors.ResolveStampsAsync(table, recordId, ct, CoreAncestorIntent.ReadOnly).ConfigureAwait(false);
        return result.Status switch
        {
            CoreAncestorStatus.CoreTarget or CoreAncestorStatus.Derived =>
                GoverningRoots.Of(result.Stamps.Select(s => (s.EntityType.Trim().ToLowerInvariant(), s.RecordId)).ToList()),
            CoreAncestorStatus.NoAncestor => GoverningRoots.Of(Array.Empty<(string, Guid)>()),
            CoreAncestorStatus.Unclassified => GoverningRoots.Fault("governing_record_unclassified"),
            _ => GoverningRoots.Fault("governing_record_unresolved"),
        };
    }

    /// <summary>
    /// The roots a Signal or Decision Record (<see cref="CoreAncestorResolver.StampedOutsideAccessTaxonomy"/>) is stamped with: the
    /// records its <c>sprk_regarding{core}</c> columns (<see cref="CoreAncestorResolver.CoreAncestorLookups"/>) name, read from the
    /// row. Only the columns the table has are read (<see cref="CoreAncestorResolver.ProbeColumnsAsync"/>); a table with none of them
    /// is a fault, as is a row that does not come back. A probe or read fault throws, and the whole decision is Unverified.
    /// </summary>
    private async Task<GoverningRoots> StampedRootsAsync(string table, Guid recordId, CancellationToken ct)
    {
        var present = await _coreAncestors.ProbeColumnsAsync(table, ct).ConfigureAwait(false);
        var stampColumns = CoreAncestorResolver.CoreAncestorLookups.Where(l => present.Contains(l.LookupAttribute)).ToList();
        if (stampColumns.Count == 0)
            return GoverningRoots.Fault("governing_stamp_columns_missing");

        var row = await _entities
            .RetrieveAsync(table, recordId, stampColumns.Select(c => c.LookupAttribute).ToArray(), ct).ConfigureAwait(false);
        if (row is null)
            return GoverningRoots.Fault("governing_record_unresolved");

        return GoverningRoots.Of(stampColumns
            .Select(c => (c.EntityType, row.GetAttributeValue<EntityReference>(c.LookupAttribute)?.Id ?? Guid.Empty))
            .Where(r => r.Item2 != Guid.Empty)
            .ToList());
    }

    /// <summary>
    /// Task 197b for a THREAD: <c>true</c> when <paramref name="threadId"/> is a Direct thread that is not the per-user master
    /// thread, names no regarding record, and lists <paramref name="recipientId"/> among its participants (its owner and POA
    /// sharees, <see cref="IDirectThreadAccessService.GetParticipantSystemUserIdsAsync"/>, which also gates on Direct topology).
    /// <c>false</c>: not such a thread, or not a participant. <c>null</c>: a read faulted (fail closed).
    /// </summary>
    internal virtual async Task<bool?> DirectThreadParticipantAsync(Guid threadId, Guid recipientId, CancellationToken ct)
    {
        var thread = await ThreadAsync(threadId, ct).ConfigureAwait(false);
        if (thread is null)
            return null;

        if (thread.GetAttributeValue<OptionSetValue>(DirectMessageParticipantShares.ThreadTypeColumn)?.Value
                != DirectMessageParticipantShares.ThreadTypeDirect
            || thread.GetAttributeValue<bool?>(DirectMessageParticipantShares.DefaultThreadColumn) == true
            || ThreadResolver.ThreadRegardingColumns.Any(c => DirectMessageParticipantShares.Names(thread, c)))
        {
            return false;
        }

        if (!_directParticipants.TryGetValue(threadId, out var participants))
        {
            // A share-read fault throws here; CheckAsync turns it into Unverified.
            participants = await _directThreads.GetParticipantSystemUserIdsAsync(threadId, ct).ConfigureAwait(false);
            _directParticipants[threadId] = participants;
        }

        return participants.Contains(recipientId);
    }

    /// <summary>The thread row (every column), read once per run; <c>null</c> when it does not come back.</summary>
    private async Task<Entity?> ThreadAsync(Guid threadId, CancellationToken ct)
    {
        if (_threads.TryGetValue(threadId, out var known))
            return known;

        var thread = await RecordThreadFiling.TryReadThreadAsync(_entities, threadId, ct).ConfigureAwait(false);
        if (thread is not null)
            _threads[threadId] = thread;
        return thread;
    }

    /// <summary>THE predicate's answer for one record, kept for the run unless it may answer differently later.</summary>
    private async Task<ExternalRowVisibility> VisibilityAsync(string table, Guid recordId, CancellationToken ct)
    {
        if (_visibilities.TryGetValue((table, recordId), out var known))
            return known;

        var visibility = await _visibility(new[] { (table, recordId) }, ct).ConfigureAwait(false);
        if (!visibility.MayAnswerLater(table, recordId))
            _visibilities[(table, recordId)] = visibility;
        return visibility;
    }

    private async Task<bool> IsFlaggedExternalAsync(Guid recipientId, CancellationToken ct)
    {
        if (_externality.TryGetValue(recipientId, out var known))
            return known;

        // Only a stored true is external; a missing systemuser reads as external (the resolver's fail-closed answer). A read
        // fault throws, and the whole decision is Unverified.
        var external = await _identities.IsExternalAsync(recipientId, ct).ConfigureAwait(false);
        _externality[recipientId] = external;
        return external;
    }

    /// <summary>The governing roots of a record, or (when <see cref="Roots"/> is <c>null</c>) why they cannot be told.</summary>
    private readonly record struct GoverningRoots(IReadOnlyList<(string Table, Guid Id)>? Roots, string FaultReason)
    {
        public static GoverningRoots Of(IReadOnlyList<(string Table, Guid Id)> roots) => new(roots, string.Empty);

        public static GoverningRoots Fault(string reason) => new(null, reason);
    }

    /// <summary>A decision with a reason code for the log.</summary>
    private readonly record struct Verdict(NotificationRecipientDecision Decision, string Reason)
    {
        public static Verdict Allowed => new(NotificationRecipientDecision.Allowed, "readable");

        public static Verdict Refused(string reason) => new(NotificationRecipientDecision.Refused, reason);

        public static Verdict Unknown(string reason) => new(NotificationRecipientDecision.Unverified, reason);
    }
}

/// <summary>
/// #1548: one run's <see cref="NotificationRecipientAccess"/>, resolved from a scope of its own on first use, so a notification that
/// names no record opens no scope. Its singleton owners hold one per use and dispose it: <c>ActionSeam</c> one per call, and <c>CommunicationArrivedProducer</c> and <c>CommunicationRiActionService</c> (#4177) one per emit, shared by the recipients of one record. Disposing it disposes the scope.
/// </summary>
internal sealed class NotificationRecipientAccessLease : IDisposable
{
    private readonly IServiceScopeFactory _scopes;
    private IServiceScope? _scope;
    private NotificationRecipientAccess? _access;

    public NotificationRecipientAccessLease(IServiceScopeFactory scopes) => _scopes = scopes;

    /// <summary>The run's check. Throws when it cannot be resolved; <see cref="NotificationActionCore"/> reports that as Unverified.</summary>
    public NotificationRecipientAccess Get() =>
        _access ??= (_scope ??= _scopes.CreateScope()).ServiceProvider.GetRequiredService<NotificationRecipientAccess>();

    public void Dispose() => _scope?.Dispose();
}
