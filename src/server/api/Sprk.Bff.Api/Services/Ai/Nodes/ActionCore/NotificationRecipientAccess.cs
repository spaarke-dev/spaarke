using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Services.Ai.Nodes;

/// <summary>
/// GitHub #1548 (owner direction D-98): may an appnotification about a record be written to this recipient? The ONE check every
/// appnotification write through <see cref="NotificationActionCore"/> passes (the playbook executor's single and per-item paths,
/// and <c>ActionSeam</c>). The notification playbooks run app-only, so without it a matter member who cannot read a record still
/// gets a notification naming it.
/// </summary>
/// <remarks>
/// <para><b>The rule.</b> A record is named to a recipient (a systemuser) only when ALL of these hold:</para>
/// <list type="number">
/// <item><b>Dataverse says Read.</b> <c>RetrievePrincipalAccess</c> asked app-only with Principal = the recipient
/// (<see cref="CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync"/>): ownership, Secure team ownership, business-unit
/// depth and shares are all Dataverse's. A Direct or private message thread is secured the same way (owned by the Direct message
/// owner team and shared to its participants), so this step decides it too; <c>sprk_isprivate</c> is display metadata that never
/// gates a read. A refusal on an organization-owned table (0x80040800) is not an answer, so it fails closed here.</item>
/// <item><b>No No Access entry.</b> None names the recipient (itself, a contact that represents it, or those contacts'
/// organizations: <see cref="SecureShareNoAccessGuard.ResolveSubjectsAsync(Guid, CancellationToken)"/>, the one answer) on the
/// record or on its governing core record(s) (<see cref="CoreAncestorResolver.ResolveStampsAsync"/>), read through the one
/// <see cref="INoAccessListReader"/>. Any entry counts, Secure or not: a notification only narrows.</item>
/// <item><b>Externally visible, for a flagged-external recipient.</b> When the recipient's stored <c>sprk_isexternal</c> is true
/// (<see cref="ISystemUserIdentityResolver.IsExternalAsync"/>; a blank flag is internal), THE external visibility predicate
/// (<see cref="AppOnlyExternalVisibility"/>) must answer Visible: a Restricted, internal-only or otherwise hidden record is never
/// named to them. Only Visible passes; Hidden, Undecided and a faulted decision do not.</item>
/// </list>
/// <para><b>Fail closed.</b> A missing type or id, a read that throws or answers nothing, a record that is not found, a governing
/// record that cannot be derived: no notification. Logged at Warning with ids and a reason code only, never a name, subject,
/// email or UPN. A clean refusal is logged at Information. Only the caller's own cancellation propagates.</para>
/// <para><b>Memo.</b> One instance lives for one run (one node execution, or one seam call): a definitive answer per (record,
/// recipient), and the recipient's externality and No Access subjects, are kept for that run only. A fault is never kept, so a
/// later item asks again (and fails closed again if the fault holds). Nothing is cached across runs.</para>
/// <para><b>Seams.</b> <see cref="SubjectsAsync"/> and <see cref="GoverningRecordsAsync"/> are virtual: the test seams over the
/// sealed guard and resolver, whose own logic is tested where they live.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>AssignTaskRecipientGate</c> asks a similar question
/// for one Assign Task email assignee; <see cref="CallerRecordAccessProbe"/>, <see cref="SecureShareNoAccessGuard"/>,
/// <see cref="INoAccessListReader"/>, <see cref="CoreAncestorResolver"/>, <see cref="ISystemUserIdentityResolver"/> and
/// <see cref="AppOnlyExternalVisibility"/> each answer one part, and all are called unchanged. (2) Extension: the gate decides for
/// a contact (who it represents, its external grants) and refuses on Secure-only walls, so it cannot be widened to a systemuser
/// recipient on any record without changing its owner-approved rules; <see cref="NotificationActionCore"/> is constructed inline
/// and cannot take scoped dependencies, so the composition sits beside it as one scoped class. (3) Cost of doing nothing: an
/// overdue task, a due-soon task, matter activity, a work assignment, a new email, document or event names a record (its title,
/// subject or sender) to a recipient who cannot read it (#1548).</para>
/// </remarks>
public class NotificationRecipientAccess
{
    /// <summary>The skip reason a refused notification reports (no record, id or person named).</summary>
    internal const string SkipReason = "Recipient cannot read the regarding record";

    private readonly CallerRecordAccessProbe _probe;
    private readonly SecureShareNoAccessGuard _noAccessGuard;
    private readonly INoAccessListReader _noAccessList;
    private readonly ExternalParticipationService _participations;
    private readonly CoreAncestorResolver _coreAncestors;
    private readonly ISystemUserIdentityResolver _identities;
    private readonly AppOnlyExternalVisibility _visibility;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<NotificationRecipientAccess> _logger;

    private readonly ConcurrentDictionary<(string Table, Guid RecordId, Guid RecipientId), bool> _answers = new();
    private readonly ConcurrentDictionary<Guid, bool> _externality = new();
    private readonly ConcurrentDictionary<Guid, NoAccessSubjects> _subjects = new();

    public NotificationRecipientAccess(
        CallerRecordAccessProbe probe,
        SecureShareNoAccessGuard noAccessGuard,
        INoAccessListReader noAccessList,
        ExternalParticipationService participations,
        CoreAncestorResolver coreAncestors,
        ISystemUserIdentityResolver identities,
        AppOnlyExternalVisibility visibility,
        IGenericEntityService entities,
        ILogger<NotificationRecipientAccess> logger)
    {
        _probe = probe;
        _noAccessGuard = noAccessGuard;
        _noAccessList = noAccessList;
        _participations = participations;
        _coreAncestors = coreAncestors;
        _identities = identities;
        _visibility = visibility;
        _entities = entities;
        _logger = logger;
    }

    /// <summary>
    /// Whether <paramref name="recipientId"/> may be sent a notification naming <paramref name="recordTable"/>
    /// <paramref name="recordId"/>. Never throws, except the caller's own cancellation: every fault is <c>false</c>.
    /// </summary>
    public virtual async Task<bool> MayNameRecordAsync(
        Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
    {
        var table = recordTable?.Trim().ToLowerInvariant();
        if (recipientId == Guid.Empty || recordId == Guid.Empty || string.IsNullOrEmpty(table))
        {
            _logger.LogWarning(
                "[NOTIFY-RECIPIENT-ACCESS] No notification for recipient {RecipientId} about {Table} {RecordId}: the record or recipient " +
                "is not fully named (missing_record_or_recipient), so whether the recipient can read it cannot be checked (fail closed).",
                recipientId, table, recordId);
            return false;
        }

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

        if (verdict.Answer is { } answer)
        {
            _answers[(table, recordId, recipientId)] = answer;
            if (!answer)
            {
                _logger.LogInformation(
                    "[NOTIFY-RECIPIENT-ACCESS] No notification for recipient {RecipientId} about {Table} {RecordId} ({Reason}).",
                    recipientId, table, recordId, verdict.Reason);
            }

            return answer;
        }

        _logger.LogWarning(
            "[NOTIFY-RECIPIENT-ACCESS] No notification for recipient {RecipientId} about {Table} {RecordId}: whether the recipient can " +
            "read it could not be checked ({Reason}); fail closed.",
            recipientId, table, recordId, verdict.Reason);
        return false;
    }

    private async Task<Verdict> DecideAsync(Guid recipientId, string table, Guid recordId, CancellationToken ct)
    {
        // 1. Dataverse's own answer for the recipient (ownership, Secure team ownership, BU depth, shares; a 404 is None).
        string entitySet;
        try
        {
            entitySet = await _entities.GetEntitySetNameAsync(table, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Verdict.Unknown("entity_set_unreadable:" + ex.GetType().Name);
        }

        if (string.IsNullOrWhiteSpace(entitySet))
            return Verdict.Unknown("entity_set_unreadable");

        var rights = await _probe.GetPrincipalRightsAppOnlyOrUnknownAsync(recipientId, entitySet, recordId, ct).ConfigureAwait(false);
        if (rights is not { } answered)
            return Verdict.Unknown("principal_access_unanswered");
        if (!answered.HasFlag(AccessRights.Read))
            return Verdict.Refused("recipient_cannot_read");

        // 2. No Access on the record or on any record that governs it.
        var governing = await GoverningRecordsAsync(table, recordId, ct).ConfigureAwait(false);
        if (governing is null)
            return Verdict.Unknown("governing_record_unresolved");

        var subjects = await RecipientSubjectsAsync(recipientId, ct).ConfigureAwait(false);
        if (subjects is null)
            return Verdict.Unknown("no_access_subjects_unreadable");

        var records = new List<(string Table, Guid Id)> { (table, recordId) };
        records.AddRange(governing.Where(g => g.Id != Guid.Empty && !(g.Table == table && g.Id == recordId)).Distinct());

        var candidates = new List<NoAccessCandidateRecord>(records.Count);
        foreach (var (candidateTable, candidateId) in records)
        {
            var organizations = await ReferencedOrganizationsAsync(candidateTable, candidateId, ct).ConfigureAwait(false);
            if (organizations is null)
                return Verdict.Unknown("referenced_organizations_unreadable");
            candidates.Add(new NoAccessCandidateRecord(candidateTable, candidateId, organizations));
        }

        var denied = await _noAccessList.GetDeniedRecordsAsync(subjects, candidates, ct).ConfigureAwait(false);
        if (denied is null || denied.FailedClosed)
            return Verdict.Unknown("no_access_list_unreadable");
        if (candidates.Any(c => denied.DeniedRecordIds.Contains(c.RecordId)))
            return Verdict.Refused("no_access_entry");

        // 3. A recipient flagged external sees only what THE external visibility predicate shows.
        if (await IsFlaggedExternalAsync(recipientId, ct).ConfigureAwait(false))
        {
            var visibility = await _visibility(new[] { (table, recordId) }, ct).ConfigureAwait(false);
            if (visibility.Faulted)
                return Verdict.Unknown("external_visibility_faulted");
            if (!visibility.IsVisible(table, recordId))
            {
                return visibility.IsUndecided(table, recordId)
                    ? Verdict.Unknown("external_visibility_undecided")
                    : Verdict.Refused("hidden_from_external_recipient");
            }
        }

        return Verdict.Allowed;
    }

    /// <summary>
    /// The core record(s) that govern <paramref name="table"/> <paramref name="recordId"/>: the record itself when it is a core
    /// record, its core-ancestor stamps when it is a child, none when it is filed under nothing or its table has no root in the
    /// taxonomy (a Direct message thread). <c>null</c> when the derivation failed or the record was not found (fail closed).
    /// </summary>
    internal virtual async Task<IReadOnlyList<(string Table, Guid Id)>?> GoverningRecordsAsync(
        string table, Guid recordId, CancellationToken ct)
    {
        var result = await _coreAncestors.ResolveStampsAsync(table, recordId, ct, CoreAncestorIntent.ReadOnly).ConfigureAwait(false);
        return result.Status switch
        {
            CoreAncestorStatus.CoreTarget or CoreAncestorStatus.Derived =>
                result.Stamps.Select(s => (s.EntityType.Trim().ToLowerInvariant(), s.RecordId)).ToList(),
            CoreAncestorStatus.NoAncestor or CoreAncestorStatus.Unclassified => Array.Empty<(string, Guid)>(),
            _ => null,
        };
    }

    /// <summary>The recipient's No Access subjects (the guard's one answer); <c>null</c> when any part of them could not be read.</summary>
    internal virtual async Task<NoAccessSubjects?> SubjectsAsync(Guid recipientId, CancellationToken ct)
    {
        var subjects = await _noAccessGuard.ResolveSubjectsAsync(recipientId, ct).ConfigureAwait(false);
        return subjects.Readable ? subjects.Subjects : null;
    }

    private async Task<NoAccessSubjects?> RecipientSubjectsAsync(Guid recipientId, CancellationToken ct)
    {
        if (_subjects.TryGetValue(recipientId, out var known))
            return known;

        var subjects = await SubjectsAsync(recipientId, ct).ConfigureAwait(false);
        if (subjects is not null)
            _subjects[recipientId] = subjects;
        return subjects;
    }

    /// <summary>Every organization the record references (the No Access object match by organization); <c>null</c> when unreadable.</summary>
    private async Task<IReadOnlyCollection<Guid>?> ReferencedOrganizationsAsync(string table, Guid recordId, CancellationToken ct)
    {
        // A table with no org-typed lookups references no organization: a schema fact, not a failed read.
        if (ExternalParticipationService.OrganizationLookupAttributesOf(table).Count == 0)
            return Array.Empty<Guid>();

        var referenced = await _participations.GetReferencedOrganizationIdsAsync(table, new[] { recordId }, ct).ConfigureAwait(false);
        return referenced.TryGetValue(recordId, out var organizations) && !organizations.Unreadable
            ? organizations.OrganizationIds
            : null;
    }

    private async Task<bool> IsFlaggedExternalAsync(Guid recipientId, CancellationToken ct)
    {
        if (_externality.TryGetValue(recipientId, out var known))
            return known;

        // Only a stored true is external; a missing systemuser reads as external (the resolver's fail-closed answer). A read
        // fault throws, and the whole decision fails closed.
        var external = await _identities.IsExternalAsync(recipientId, ct).ConfigureAwait(false);
        _externality[recipientId] = external;
        return external;
    }

    /// <summary>An answer (<see cref="Answer"/> set) or a fault (<see cref="Answer"/> null), with a reason code for the log.</summary>
    private readonly record struct Verdict(bool? Answer, string Reason)
    {
        public static Verdict Allowed => new(true, "readable");

        public static Verdict Refused(string reason) => new(false, reason);

        public static Verdict Unknown(string reason) => new(null, reason);
    }
}

/// <summary>
/// #1548: one run's <see cref="NotificationRecipientAccess"/>, resolved from a scope of its own on first use, so a notification that
/// names no record opens no scope. Its singleton owners (the node executor, <c>ActionSeam</c>) hold one per run; disposing it
/// disposes the scope.
/// </summary>
internal sealed class NotificationRecipientAccessLease : IDisposable
{
    private readonly IServiceScopeFactory _scopes;
    private IServiceScope? _scope;
    private NotificationRecipientAccess? _access;

    public NotificationRecipientAccessLease(IServiceScopeFactory scopes) => _scopes = scopes;

    /// <summary>The run's check. Throws when it cannot be resolved; <see cref="NotificationActionCore"/> fails closed on that.</summary>
    public NotificationRecipientAccess Get() =>
        _access ??= (_scope ??= _scopes.CreateScope()).ServiceProvider.GetRequiredService<NotificationRecipientAccess>();

    public void Dispose() => _scope?.Dispose();
}
