using System.Security.Claims;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// The FR-17 ranked-exceptions queue-feed (task 032) — the SOLE data source for r5's Exceptions Queue surface
/// (C-3: r1 supplies the feed, r5 builds no surface here). Composes TWO already-produced signals into ONE
/// dual-use <see cref="QueueFeedItem"/> shape (D-10):
/// <list type="bullet">
///   <item>Communications whose association still needs a human decision (unresolved / Suggested / Ambiguous —
///   <see cref="AssociationStatusCodes"/>, anything other than Resolved).</item>
///   <item>OPEN pending Job B field-update proposals (task 030's <c>sprk_emailreviewlog</c> <c>Proposed</c> rows
///   with no later terminal row for the same (communication, target entity, target field) — the SAME "open"
///   definition <c>CommunicationEnrichmentService.LoadOpenProposalFieldsAsync</c> uses, generalized here across a
///   scope of communications instead of one).</item>
/// </list>
/// <para>
/// <b>Access posture — mirrors <see cref="CommunicationThreadReadService"/> exactly (no new mechanism):</b> the
/// candidate communications are read IMPERSONATED (<c>MSCRMCallerID</c> = the caller's <c>systemuserid</c>) via
/// <see cref="IImpersonatedCommunicationQuery"/>, so Dataverse row-level security decides which communications the
/// caller may see. The SAME shared <see cref="ICommunicationAccessFilter"/> (internal-only + privilege) then runs
/// on top — no second/divergent filter. The <c>sprk_emailreviewlog</c> proposal lookup runs via
/// <see cref="IGenericEntityService"/> (app-only, the same seam task 030 uses to write these rows), but is
/// SCOPED EXCLUSIVELY to communication ids already proven visible by the impersonated read above — a proposal on a
/// communication the caller may not see is never queried for, let alone returned (no over-disclosure).
/// </para>
/// <para>
/// <b>Ranking (D-08 — no second scoring scheme):</b> every item ranks on the PARENT communication's
/// already-computed <c>sprk_triagepriority</c> (tasks 022–024) + <c>sprk_riconfidence</c> (tasks 024/025) — this
/// service performs NO re-scoring, NO new priority formula, and does not rank a proposal by its own extraction
/// confidence (that value is display-only on the DTO).
/// </para>
/// <para>
/// <b>Component Justification (CLAUDE.md §11):</b> (1) Existing — <see cref="CommunicationThreadReadService"/>
/// already composes the impersonated read + shared access filter for every other communication read surface, and
/// task 030 already writes the <c>sprk_emailreviewlog</c> Proposed-row store; there is no existing ranked,
/// scope-wide exceptions read. (2) Extension — this type is a THIN composition over those two existing primitives
/// (same query seam, same filter, same "open proposal" definition) — no new access filter, no new proposal store,
/// no new query mechanism. (3) Cost-of-doing-nothing — without it r5's Exceptions Queue surface has no data source
/// (FR-17 fails; the C-3 hand-off to r5 breaks).
/// </para>
/// </summary>
public sealed class CommunicationQueueFeedService
{
    // sprk_communication columns this feed projects (as-built, notes/messaging-schema-spec.md +
    // notes/schema-to-create.md triage fields).
    private const string CommunicationSet = "sprk_communications";
    private const string PkField = "sprk_communicationid";
    private const string SubjectField = "sprk_subject";
    private const string FromField = "sprk_from";
    private const string SentAtField = "sprk_sentat";
    private const string CreatedOnField = "createdon";
    private const string AssociationStatusField = "sprk_associationstatus";
    private const string TriagePriorityField = "sprk_triagepriority";
    private const string RiConfidenceField = "sprk_riconfidence";
    private const string InternalOnlyField = "sprk_isinternalonly";
    private const string PrivilegeField = "sprk_privilegeclassification";

    // sprk_emailreviewlog columns + as-built sprk_action option-set integers (task 012 verification, mirrored
    // from CommunicationEnrichmentService — the SAME "open proposal" tuple-walk this feed generalizes).
    private const string ReviewLogEntity = "sprk_emailreviewlog";
    private const string ReviewCommunicationField = "sprk_communication";
    private const string ReviewActionField = "sprk_action";
    private const string ReviewTargetEntityField = "sprk_targetentity";
    private const string ReviewTargetRecordIdField = "sprk_targetrecordid";
    private const string ReviewTargetFieldField = "sprk_targetfield";
    private const string ReviewConfidenceField = "sprk_confidence";
    private const string ReviewSuggestionField = "sprk_aisuggestion";
    private const string ReviewCreatedOnField = "createdon";

    private const int ReviewActionProposed = 100000001;
    private const int ReviewActionApproved = 100000002;
    private const int ReviewActionOverriden = 100000003;
    private const int ReviewActionDismissed = 100000004;
    private const int ReviewActionApplied = 100000005;

    /// <summary>The <c>sprk_targetfield</c> sentinel PREFIX Job C (task 040) writes for a create-task proposal —
    /// mirrored from <c>CommunicationEnrichmentService.CreateTaskSentinelFieldPrefix</c> (the SAME open/closed
    /// tuple-walk this feed generalizes; the constant is duplicated here the same way the option-set integers above
    /// are, with a "mirrored from" note, rather than coupling this read to the enrichment writer). An open Proposed
    /// row whose <c>sprk_targetfield</c> starts with this prefix is a Job C create-task proposal (rendered as
    /// <see cref="QueueFeedItemKinds.CreateTask"/>), not a Job B field-update.</summary>
    private const string CreateTaskSentinelFieldPrefix = "__create_task__:";

    /// <summary>Bounds the candidate communication scan per feed request (NFR-07 — no per-row fan-out).</summary>
    private const int MaxCandidateScan = 200;

    private const int DefaultTop = 50;
    private const int MaxTop = 200;

    private static readonly JsonSerializerOptions SuggestionJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IImpersonatedCommunicationQuery _query;
    private readonly ICommunicationAccessFilter _accessFilter;
    private readonly ICallerSystemUserResolver _callerResolver;
    private readonly ISystemUserIdentityResolver _identityResolver;
    private readonly IGenericEntityService _genericEntityService;
    private readonly ILogger<CommunicationQueueFeedService> _logger;

    public CommunicationQueueFeedService(
        IImpersonatedCommunicationQuery query,
        ICommunicationAccessFilter accessFilter,
        ICallerSystemUserResolver callerResolver,
        ISystemUserIdentityResolver identityResolver,
        IGenericEntityService genericEntityService,
        ILogger<CommunicationQueueFeedService> logger)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _accessFilter = accessFilter ?? throw new ArgumentNullException(nameof(accessFilter));
        _callerResolver = callerResolver ?? throw new ArgumentNullException(nameof(callerResolver));
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _genericEntityService = genericEntityService ?? throw new ArgumentNullException(nameof(genericEntityService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Returns the caller's ranked exceptions feed. <paramref name="regarding"/> (optional, <c>{entityType}:{guid}</c>)
    /// narrows the scope to one record's communications (matter / project / etc. — any ADR-024 regarding family);
    /// omitted, the scope is every communication the caller may see (bounded by <see cref="MaxCandidateScan"/>,
    /// the SAME NFR-07 bound pattern <see cref="CommunicationThreadReadService"/> uses). <paramref name="top"/>
    /// caps the returned, already-ranked item count (default <see cref="DefaultTop"/>, ceiling <see cref="MaxTop"/>).
    /// <paramref name="communicationId"/> (optional) narrows the scope to one communication, however old, for a surface that shows a single
    /// email. It only narrows the same read run AS the caller: an email the caller may not see gives an empty feed.
    /// </summary>
    public async Task<QueueFeedResult> GetQueueFeedAsync(
        string? regarding,
        int? top,
        ClaimsPrincipal? caller,
        CancellationToken ct,
        Guid? communicationId = null)
    {
        var callerSystemUserId = await ResolveCallerOrThrowAsync(caller, ct).ConfigureAwait(false);
        var pageSize = NormalizeTop(top);

        // 1) Impersonated candidate read — Dataverse row-level security decides which communications the caller
        // may see. Optional regarding facet narrows the scope; omitted, every visible communication is a candidate.
        var isExternal = await _identityResolver.IsExternalAsync(callerSystemUserId, ct).ConfigureAwait(false);
        var columns = new List<string>
        {
            PkField, SubjectField, FromField, SentAtField, CreatedOnField,
            AssociationStatusField, TriagePriorityField, RiConfidenceField, InternalOnlyField, PrivilegeField,
        };
        // D7 (task 065 fix round 5): an external caller sees a row only when its thread is explicitly Open, so the thread
        // lookup is selected for them only; an internal caller's query is unchanged.
        if (isExternal)
        {
            columns.Add(CommunicationOpenThreadGate.MessageThreadLookupValue);
        }

        var select = string.Join(',', columns);
        var clauses = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(regarding))
        {
            clauses.Add(BuildRegardingClause(regarding));
        }

        if (communicationId is { } oneCommunication)
        {
            clauses.Add(oneCommunication != Guid.Empty
                ? $"{PkField} eq {oneCommunication:D}"
                : throw BadRequest("'communicationId' must be the id of a communication."));
        }

        var filterPart = clauses.Count == 0 ? string.Empty : $"&$filter={string.Join(" and ", clauses)}";
        var odata = $"$select={select}{filterPart}&$orderby={CreatedOnField} desc&$top={MaxCandidateScan}";
        var rows = await _query.QueryAsync(CommunicationSet, odata, callerSystemUserId, ct).ConfigureAwait(false);

        var parsed = rows.Select(ParseCandidateRow).ToList();

        // 2) SAME shared access filter as every other communication read (internal-only + privilege) — no second
        // filter, no over-disclosure (NFR-03/NFR-06).
        var context = new CommunicationAccessContext(CallerSystemUserId: callerSystemUserId, IsInternalUser: !isExternal);
        var filtered = _accessFilter.FilterMessages(context, parsed.Select(p => p.Entity).ToList());

        var visibleIds = new HashSet<Guid>(filtered.Decisions.Where(d => d.Decision.IsVisible).Select(d => d.Message.Id));

        // D7 (task 065 fix round 5, ISS-009): an external caller sees a row only when its thread is EXPLICITLY Open at read
        // time. One batched read of the distinct threads of the visible rows (impersonated, like the rows themselves).
        if (isExternal && visibleIds.Count > 0)
        {
            var threadByRow = parsed.Where(p => visibleIds.Contains(p.CommunicationId))
                .GroupBy(p => p.CommunicationId)
                .ToDictionary(g => g.Key, g => g.First().ThreadId);
            var open = await CommunicationOpenThreadGate.ReadOpenThreadIdsAsync(
                threadByRow.Values,
                (odata, c) => _query.QueryAsync(CommunicationOpenThreadGate.ThreadSet, odata, callerSystemUserId, c),
                ct).ConfigureAwait(false);
            visibleIds.RemoveWhere(id => !open.Contains(threadByRow[id]));
        }

        var visibleById = parsed.Where(p => visibleIds.Contains(p.CommunicationId)).ToDictionary(p => p.CommunicationId);

        // 3) Association-exception items — visible communications whose ladder status still needs a human
        // decision (anything other than Resolved). No re-scoring: the status + rank inputs are read straight off
        // the already-persisted row.
        var exceptionItems = visibleById.Values
            .Where(c => c.AssociationStatus.HasValue && c.AssociationStatus.Value != AssociationStatusCodes.Resolved)
            .Select(c => new QueueFeedItem(
                CommunicationId: c.CommunicationId,
                Kind: QueueFeedItemKinds.AssociationException,
                Subject: c.Subject,
                From: c.From,
                SentAt: c.SentAt,
                TriagePriority: c.TriagePriority,
                RiConfidence: c.RiConfidence,
                AssociationStatus: AssociationStatusCodes.Name(c.AssociationStatus!.Value),
                ReviewLogId: null,
                TargetEntity: null,
                TargetRecordId: null,
                TargetField: null,
                FieldType: null,
                OldValue: null,
                NewValue: null,
                ProposalConfidence: null,
                CitationSource: null,
                CitationLocator: null,
                CitationQuotedText: null,
                Reason: null,
                RequireConfirm: null,
                PrivilegeFlagged: null))
            .ToList();

        // 4) Pending-proposal items — task 030's "open" definition (a Proposed row with no later terminal row for
        // the same (communication, target entity, target field)), generalized across the visible scope. Scoped
        // EXCLUSIVELY to visible communication ids (step 2) — a proposal on a communication the caller may not see
        // is never queried for.
        var proposalItems = visibleById.Count == 0
            ? new List<QueueFeedItem>()
            : await LoadOpenProposalItemsAsync(visibleById, isExternal, ct).ConfigureAwait(false);

        // 5) Rank: ascending sprk_triagepriority (lower int = more urgent; untriaged sorts last), then descending
        // sprk_riconfidence, then descending recency. Reuses existing signals only (D-08).
        var candidates = exceptionItems.Concat(proposalItems)
            .OrderBy(i => i.TriagePriority ?? int.MaxValue)
            .ThenByDescending(i => i.RiConfidence ?? 0.0)
            .ThenByDescending(i => i.SentAt ?? DateTimeOffset.MinValue)
            .ToList();
        await AskForRequestsAsync(candidates, pageSize, isExternal, ct).ConfigureAwait(false);
        var ranked = candidates.Take(pageSize).ToList();

        await AddSubmitAsRequestFactsAsync(ranked, callerSystemUserId, isExternal, ct).ConfigureAwait(false);

        _logger.LogDebug(
            "[QUEUE-FEED] caller={Caller} regarding={Regarding} candidates={Candidates} visible={Visible} exceptions={Exceptions} proposals={Proposals} returned={Returned}",
            callerSystemUserId, regarding ?? "(none)", rows.Count, visibleById.Count, exceptionItems.Count, proposalItems.Count, ranked.Count);

        return new QueueFeedResult(ranked, ranked.Count);
    }

    // ── pending proposals (task 030's "open" definition, generalized across a scope) ───────────────────

    private async Task<List<QueueFeedItem>> LoadOpenProposalItemsAsync(
        IReadOnlyDictionary<Guid, CandidateCommunication> visibleById,
        bool isExternal,
        CancellationToken ct)
    {
        var query = new QueryExpression(ReviewLogEntity)
        {
            ColumnSet = new ColumnSet(
                ReviewCommunicationField, ReviewActionField, ReviewTargetEntityField, ReviewTargetRecordIdField,
                ReviewTargetFieldField, ReviewConfidenceField, ReviewSuggestionField, ReviewCreatedOnField),
        };
        query.Criteria.AddCondition(ReviewCommunicationField, ConditionOperator.In, visibleById.Keys.Cast<object>().ToArray());
        query.AddOrder(ReviewCreatedOnField, OrderType.Ascending);

        var result = await _genericEntityService.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);

        // Walk chronologically per (communication, targetEntity, targetField): a Proposed row opens (tracked as
        // the current open row); a terminal row (Approved/Applied/Dismissed/Overriden) closes it. Whatever remains
        // open at the end of the walk is what this feed surfaces — the SAME definition
        // CommunicationEnrichmentService.LoadOpenProposalFieldsAsync uses per-communication (030 note), generalized
        // here to walk many communications' rows in one pass.
        var openByKey = new Dictionary<(Guid CommunicationId, string TargetEntity, string TargetField), Entity>();
        // "Submit as request" rows closed by a dismissal and by nothing else: one comes back below if its request can still be finished.
        var dismissedByKey = new Dictionary<(Guid CommunicationId, string TargetEntity, string TargetField), Entity>();
        foreach (var row in result.Entities)
        {
            var communicationRef = row.GetAttributeValue<EntityReference>(ReviewCommunicationField);
            var targetEntity = row.GetAttributeValue<string>(ReviewTargetEntityField)?.Trim();
            var targetField = row.GetAttributeValue<string>(ReviewTargetFieldField)?.Trim();
            if (communicationRef is null || string.IsNullOrEmpty(targetEntity) || string.IsNullOrEmpty(targetField))
            {
                continue;
            }

            var key = (communicationRef.Id, targetEntity, targetField);
            var action = row.GetAttributeValue<OptionSetValue>(ReviewActionField)?.Value;
            switch (action)
            {
                case ReviewActionProposed:
                    openByKey[key] = row;
                    dismissedByKey.Remove(key);
                    break;
                case ReviewActionDismissed:
                    if (openByKey.Remove(key, out var dismissed) && string.Equals(targetField, SubmitAsRequest.TargetField, StringComparison.Ordinal))
                    {
                        dismissedByKey[key] = dismissed;
                    }

                    break;
                case ReviewActionApproved:
                case ReviewActionApplied:
                case ReviewActionOverriden:
                    openByKey.Remove(key);
                    dismissedByKey.Remove(key);
                    break;
            }
        }

        // A dismissal and an Accept can meet: the request exists and the suggestion reads "dismissed". Accept can still finish that request, and
        // nothing else can reach it, so the suggestion stays. Not told whether there is one, the dismissal stands. An external caller cannot
        // submit.
        var dismissedWithARequest = new HashSet<Guid>();
        if (dismissedByKey.Count > 0 && !isExternal)
        {
            var emails = dismissedByKey.Keys.Select(k => k.CommunicationId).Distinct().ToList();
            var unfinished = await TryReadFactAsync("requests of dismissed suggestions", () => ReadEmailsWithARequestToFinishAsync(emails, ct), ct)
                .ConfigureAwait(false);
            foreach (var (key, row) in dismissedByKey)
            {
                if (unfinished?.Contains(key.CommunicationId) == true)
                {
                    openByKey[key] = row;
                    dismissedWithARequest.Add(row.Id);
                }
            }
        }

        var items = new List<QueueFeedItem>(openByKey.Count);
        foreach (var row in openByKey.Values)
        {
            var communicationRef = row.GetAttributeValue<EntityReference>(ReviewCommunicationField);
            if (communicationRef is null || !visibleById.TryGetValue(communicationRef.Id, out var candidate))
            {
                continue; // defensive — the id came from visibleById's own key set
            }

            var suggestion = TryParseSuggestion(row.GetAttributeValue<string>(ReviewSuggestionField));
            var proposalConfidence = row.GetAttributeValue<decimal?>(ReviewConfidenceField);
            var targetField = row.GetAttributeValue<string>(ReviewTargetFieldField);
            var targetEntity = row.GetAttributeValue<string>(ReviewTargetEntityField);
            var targetRecordId = row.GetAttributeValue<string>(ReviewTargetRecordIdField);

            // Discriminate Job C (create-task) from Job B (field-update): a create-task proposal is keyed by the
            // __create_task__ sentinel targetfield (task 040). Both kinds share the same open/closed walk above; only
            // the DTO projection differs (D-10 — one shape, no surface fork). Ranking is identical (D-08 — the parent
            // communication's triage priority + RI-confidence, never recomputed).
            if (!string.IsNullOrEmpty(targetField)
                && targetField.StartsWith(CreateTaskSentinelFieldPrefix, StringComparison.Ordinal))
            {
                items.Add(new QueueFeedItem(
                    CommunicationId: candidate.CommunicationId,
                    Kind: QueueFeedItemKinds.CreateTask,
                    Subject: candidate.Subject,
                    From: candidate.From,
                    SentAt: candidate.SentAt,
                    TriagePriority: candidate.TriagePriority,
                    RiConfidence: candidate.RiConfidence,
                    AssociationStatus: null,
                    ReviewLogId: row.Id,
                    // Regarding record the task attaches to (the confirmed association, NFR-10).
                    TargetEntity: targetEntity,
                    TargetRecordId: targetRecordId,
                    TargetField: null, // the sentinel is an internal key, never surfaced as a real field
                    FieldType: null,
                    OldValue: null,
                    NewValue: null,
                    ProposalConfidence: proposalConfidence.HasValue ? (double)proposalConfidence.Value : null,
                    CitationSource: suggestion?.Citation?.Source,
                    CitationLocator: suggestion?.Citation?.Locator,
                    CitationQuotedText: suggestion?.Citation?.QuotedText,
                    Reason: suggestion?.Reason,
                    RequireConfirm: suggestion?.RequireConfirm,
                    PrivilegeFlagged: suggestion?.PrivilegeFlagged,
                    // Create-task group: only name/description/due are extracted; the remaining FR-E5 fields are
                    // supplied by the human at apply time (task 056), null in the feed.
                    TaskName: suggestion?.Subject,
                    TaskDescription: suggestion?.Description,
                    TaskDueDate: TryParseDateOnly(suggestion?.DueDate)));
                continue;
            }

            // "Submit as request" (spaarke-intake-pipeline-r1 task 041): the same open/closed walk and ranking; the row names no field, value or
            // record, so the item does not either.
            if (string.Equals(targetField, SubmitAsRequest.TargetField, StringComparison.Ordinal))
            {
                items.Add(new QueueFeedItem(
                    CommunicationId: candidate.CommunicationId,
                    Kind: QueueFeedItemKinds.SubmitAsRequest,
                    Subject: candidate.Subject,
                    From: candidate.From,
                    SentAt: candidate.SentAt,
                    TriagePriority: candidate.TriagePriority,
                    RiConfidence: candidate.RiConfidence,
                    AssociationStatus: null,
                    ReviewLogId: row.Id,
                    TargetEntity: targetEntity,
                    TargetRecordId: null,
                    TargetField: null,
                    FieldType: null,
                    OldValue: null,
                    NewValue: null,
                    ProposalConfidence: null,
                    CitationSource: null,
                    CitationLocator: null,
                    CitationQuotedText: null,
                    Reason: null,
                    RequireConfirm: suggestion?.RequireConfirm,
                    PrivilegeFlagged: null,
                    // Already asked for a dismissed one; the open ones are asked after ranking.
                    RequestExists: dismissedWithARequest.Contains(row.Id) ? true : null));
                continue;
            }

            items.Add(new QueueFeedItem(
                CommunicationId: candidate.CommunicationId,
                Kind: QueueFeedItemKinds.PendingProposal,
                Subject: candidate.Subject,
                From: candidate.From,
                SentAt: candidate.SentAt,
                TriagePriority: candidate.TriagePriority,
                RiConfidence: candidate.RiConfidence,
                AssociationStatus: null,
                ReviewLogId: row.Id,
                TargetEntity: targetEntity,
                TargetRecordId: targetRecordId,
                TargetField: targetField,
                FieldType: suggestion?.FieldType,
                OldValue: suggestion?.OldValue,
                NewValue: suggestion?.NewValue,
                ProposalConfidence: proposalConfidence.HasValue ? (double)proposalConfidence.Value : null,
                CitationSource: suggestion?.Citation?.Source,
                CitationLocator: suggestion?.Citation?.Locator,
                CitationQuotedText: suggestion?.Citation?.QuotedText,
                Reason: suggestion?.Reason,
                RequireConfirm: suggestion?.RequireConfirm,
                PrivilegeFlagged: suggestion?.PrivilegeFlagged));
        }

        return items;
    }

    // ── what the "Submit as request" card shows beside its suggestion (intake-pipeline-r1 task 041) ─────────────

    /// <summary>
    /// Says of each submit-as-request item whether its request exists, and removes an item whose request Accept did not make: that email is
    /// submitted already, and Accept cannot finish it. It runs before the page is cut, so the next item takes the free place. One read, only
    /// when the page would hold such an item; when it fails the items stay and it is not known. An external caller, who cannot submit, is told
    /// nothing.
    /// </summary>
    private async Task AskForRequestsAsync(List<QueueFeedItem> ranked, int pageSize, bool isExternal, CancellationToken ct)
    {
        static bool IsUnasked(QueueFeedItem item) => item is { Kind: QueueFeedItemKinds.SubmitAsRequest, RequestExists: null };
        if (isExternal || !ranked.Take(pageSize).Any(IsUnasked))
        {
            return;
        }

        var emails = ranked.Where(IsUnasked).Select(i => i.CommunicationId).Distinct().ToList();
        var requests = await TryReadFactAsync(
            "requests", () => ReadRequestsAsync(emails, new ColumnSet(IntakeRunStore.RequestChannel), ct), ct).ConfigureAwait(false);
        if (requests is null)
        {
            return;
        }

        var madeByAccept = requests.ToDictionary(r => r.Email, r => IsMadeByAccept(r.Request));
        ranked.RemoveAll(i => IsUnasked(i) && madeByAccept.TryGetValue(i.CommunicationId, out var byAccept) && !byAccept);
        for (var index = 0; index < ranked.Count; index++)
        {
            if (IsUnasked(ranked[index]))
            {
                ranked[index] = ranked[index] with { RequestExists = madeByAccept.ContainsKey(ranked[index].CommunicationId) };
            }
        }
    }

    /// <summary>
    /// Adds the stored file names, whether an attachment is not stored and the attachment count to the page's submit-as-request items. One
    /// batched read each (the first two share theirs), only when the page holds such an item. A read that fails leaves its fields null
    /// ("not known") and never fails the feed. An external caller, who cannot submit, gets none of them.
    /// </summary>
    private async Task AddSubmitAsRequestFactsAsync(List<QueueFeedItem> page, Guid callerSystemUserId, bool isExternal, CancellationToken ct)
    {
        var emails = page.Where(i => i.Kind == QueueFeedItemKinds.SubmitAsRequest).Select(i => i.CommunicationId).Distinct().ToList();
        if (emails.Count == 0 || isExternal)
        {
            return;
        }

        var files = await TryReadFactAsync("attachment files", () => ReadAttachmentFilesAsync(emails, callerSystemUserId, ct), ct).ConfigureAwait(false);
        var counts = await TryReadFactAsync("attachment counts", () => ReadAttachmentCountsAsync(emails, callerSystemUserId, ct), ct).ConfigureAwait(false);

        for (var index = 0; index < page.Count; index++)
        {
            if (page[index] is { Kind: QueueFeedItemKinds.SubmitAsRequest } item)
            {
                page[index] = item with
                {
                    AttachmentNames = files is null ? null : files.Names.GetValueOrDefault(item.CommunicationId) ?? [],
                    HasUnstoredAttachment = files?.WithAnUnstoredRow.Contains(item.CommunicationId),
                    AttachmentCount = counts?.GetValueOrDefault(item.CommunicationId),
                };
            }
        }
    }

    /// <summary>One of the card's reads; null when it fails. Only the fault's type is logged.</summary>
    private async Task<T?> TryReadFactAsync<T>(string what, Func<Task<T>> read, CancellationToken ct)
        where T : class
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[QUEUE-FEED] submit-as-request {Fact} could not be read ({ExceptionType}); returned as not known.", what, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>What the attachment rows say: by email, the stored file names; and the emails with a row that names no document.</summary>
    private sealed record AttachmentFiles(Dictionary<Guid, IReadOnlyList<string>> Names, HashSet<Guid> WithAnUnstoredRow);

    /// <summary>
    /// By email, the name of each stored attachment document, once. Both reads run AS the caller: the name is the document's file name where
    /// the caller's read returns the document, else the attachment row's own name (the names the attachment-text route shows them). A row
    /// without a document, of any kind or state, is what Accept refuses (<see cref="IntakeMailboxStep.ReadAttachmentDocumentsAsync"/>).
    /// </summary>
    private async Task<AttachmentFiles> ReadAttachmentFilesAsync(
        IReadOnlyList<Guid> emails, Guid callerSystemUserId, CancellationToken ct)
    {
        var rows = await QueryByIdsAsync(
            "sprk_communicationattachments", "$select=_sprk_communication_value,_sprk_document_value,sprk_name&$orderby=createdon asc",
            "_sprk_communication_value", emails, callerSystemUserId, ct).ConfigureAwait(false);
        var attachments = rows
            .Select(r => (Email: TryGuid(r, "_sprk_communication_value"), Document: TryGuid(r, "_sprk_document_value"), Name: TryString(r, "sprk_name")))
            .Where(a => a.Email.HasValue)
            .ToList();
        var stored = attachments.Where(a => a.Document.HasValue).ToList();

        var documents = await QueryByIdsAsync(
            "sprk_documents", "$select=sprk_documentid,sprk_filename", "sprk_documentid",
            stored.Select(a => a.Document!.Value).Distinct().ToList(), callerSystemUserId, ct).ConfigureAwait(false);
        var fileNames = documents
            .Select(r => (Id: TryGuid(r, "sprk_documentid"), Name: TryString(r, "sprk_filename")))
            .Where(d => d.Id.HasValue && !string.IsNullOrWhiteSpace(d.Name))
            .ToDictionary(d => d.Id!.Value, d => d.Name!);

        return new AttachmentFiles(
            stored.GroupBy(a => a.Email!.Value).ToDictionary(
                email => email.Key,
                email => (IReadOnlyList<string>)email
                    .DistinctBy(a => a.Document)
                    .Select(a => fileNames.GetValueOrDefault(a.Document!.Value) ?? (string.IsNullOrWhiteSpace(a.Name) ? "Attachment" : a.Name))
                    .ToList()),
            attachments.Where(a => !a.Document.HasValue).Select(a => a.Email!.Value).ToHashSet());
    }

    /// <summary>
    /// By email, how many attachments it came with. No stored count means none, except on an email that says it has attachments: then the
    /// number is not known.
    /// </summary>
    private async Task<Dictionary<Guid, int?>> ReadAttachmentCountsAsync(IReadOnlyList<Guid> emails, Guid callerSystemUserId, CancellationToken ct)
    {
        var rows = await QueryByIdsAsync(
            CommunicationSet, $"$select={PkField},sprk_attachmentcount,sprk_hasattachments", PkField, emails, callerSystemUserId, ct).ConfigureAwait(false);
        return rows
            .Where(r => TryGuid(r, PkField).HasValue)
            .ToDictionary(
                r => TryGuid(r, PkField)!.Value,
                r => TryInt(r, "sprk_attachmentcount") ?? (TryBool(r, "sprk_hasattachments") == true ? (int?)null : 0));
    }

    /// <summary>Whether Accept made the request (the Console channel). The email door's is not Accept's to finish.</summary>
    private static bool IsMadeByAccept(Entity request) =>
        request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel)?.Value == IntakeChannels.Console;

    /// <summary>
    /// The emails whose request an Accept can still finish: made by Accept and not ended (Accept refuses an ended one).
    /// </summary>
    private async Task<HashSet<Guid>> ReadEmailsWithARequestToFinishAsync(IReadOnlyList<Guid> emails, CancellationToken ct) =>
        (await ReadRequestsAsync(
                emails, new ColumnSet(IntakeRunStore.RequestChannel, IntakeRunStore.RequestIntakeStage, "statecode"), ct).ConfigureAwait(false))
            .Where(r => IsMadeByAccept(r.Request) && !IntakeRunStore.HasEnded(r.Request))
            .Select(r => r.Email)
            .ToHashSet();

    /// <summary>The requests of the emails that have one. A request's id follows from its email's, so one read by id answers for all.</summary>
    private async Task<List<(Guid Email, Entity Request)>> ReadRequestsAsync(IReadOnlyList<Guid> emails, ColumnSet columns, CancellationToken ct)
    {
        var emailByRequest = emails.ToDictionary(IntakeRequestSubmitService.MailRequestIdFor);
        var query = new QueryExpression(IntakeRunStore.RequestEntity) { ColumnSet = columns };
        query.Criteria.AddCondition(
            IntakeRunStore.RequestEntity + "id", ConditionOperator.In, emailByRequest.Keys.Cast<object>().ToArray());
        var result = await _genericEntityService.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return result.Entities.Where(r => emailByRequest.ContainsKey(r.Id)).Select(r => (emailByRequest[r.Id], r)).ToList();
    }

    /// <summary>An impersonated read of the rows whose <paramref name="column"/> is one of the ids, in chunks; no ids, no read.</summary>
    private async Task<List<Dictionary<string, JsonElement>>> QueryByIdsAsync(
        string entitySet, string select, string column, IReadOnlyList<Guid> ids, Guid callerSystemUserId, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, JsonElement>>();
        foreach (var chunk in ids.Chunk(CommunicationOpenThreadGate.ChunkSize))
        {
            var odata = $"{select}&$filter={string.Join(" or ", chunk.Select(id => $"{column} eq {id:D}"))}";
            rows.AddRange(await _query.QueryAsync(entitySet, odata, callerSystemUserId, ct).ConfigureAwait(false));
        }

        return rows;
    }

    /// <summary>Parses a Job C stored <c>dueDate</c> ("yyyy-MM-dd", the format
    /// <c>CommunicationEnrichmentService.StoreCreateTaskProposedRowAsync</c> writes) to a <see cref="DateOnly"/>;
    /// null/malformed → null (the item still surfaces without a due date).</summary>
    private static DateOnly? TryParseDateOnly(string? value) =>
        DateOnly.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Best-effort parse of task 030's <c>sprk_aisuggestion</c> JSON — a malformed/missing payload degrades
    /// to null fields (the item still surfaces with its typed columns) rather than failing the whole feed.</summary>
    private ProposalSuggestion? TryParseSuggestion(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ProposalSuggestion>(json, SuggestionJsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "[QUEUE-FEED] Failed to parse sprk_aisuggestion JSON (non-fatal; proposal surfaces with typed columns only).");
            return null;
        }
    }

    private sealed record ProposalSuggestion(
        string? Field,
        string? FieldType,
        string? OldValue,
        string? NewValue,
        ProposalCitation? Citation,
        string? Reason,
        double? Confidence,
        bool? RequireConfirm,
        bool? PrivilegeFlagged,
        // Job C create-task suggestion members (task 040 StoreCreateTaskProposedRowAsync) — null on a Job B row.
        string? Kind = null,
        string? Subject = null,
        string? Description = null,
        string? DueDate = null);

    private sealed record ProposalCitation(string? Source, string? Locator, string? QuotedText);

    // ── regarding-scope facet (mirrors CommunicationThreadReadService.BuildRegardingClause — same pattern,
    // no new query mechanism) ───────────────────────────────────────────────────────────────────────────

    private static string BuildRegardingClause(string regarding)
    {
        var separator = regarding.IndexOf(':');
        if (separator <= 0 || separator == regarding.Length - 1)
        {
            throw BadRequest("'regarding' must be '{entityType}:{guid}' (e.g. sprk_matter:<guid>).");
        }

        var entityType = regarding[..separator].Trim();
        var idText = regarding[(separator + 1)..].Trim();

        var regardingField = RegardingFieldMap.FieldFor(entityType);
        if (regardingField is null)
        {
            throw BadRequest($"'{entityType}' is not a supported regarding entity type (ADR-024 family).");
        }

        if (!Guid.TryParse(idText, out var recordId) || recordId == Guid.Empty)
        {
            throw BadRequest("'regarding' record id must be a GUID.");
        }

        return $"_{regardingField}_value eq {recordId}";
    }

    // ── candidate row parsing (impersonated OData JSON rows) ───────────────────────────────────────────

    private static CandidateCommunication ParseCandidateRow(Dictionary<string, JsonElement> row)
    {
        var communicationId = TryGuid(row, PkField) ?? Guid.Empty;
        var isInternalOnly = TryBool(row, InternalOnlyField);
        var privilege = TryInt(row, PrivilegeField);

        var entity = new Entity("sprk_communication", communicationId);
        if (isInternalOnly.HasValue)
        {
            entity[InternalOnlyField] = isInternalOnly.Value;
        }
        if (privilege.HasValue)
        {
            entity[PrivilegeField] = new OptionSetValue(privilege.Value);
        }

        return new CandidateCommunication(
            CommunicationId: communicationId,
            Subject: TryString(row, SubjectField),
            From: TryString(row, FromField),
            SentAt: TryDateTimeOffset(row, SentAtField),
            AssociationStatus: TryInt(row, AssociationStatusField),
            TriagePriority: TryInt(row, TriagePriorityField),
            RiConfidence: TryDouble(row, RiConfidenceField),
            ThreadId: TryGuid(row, CommunicationOpenThreadGate.MessageThreadLookupValue) ?? Guid.Empty,
            Entity: entity);
    }

    private sealed record CandidateCommunication(
        Guid CommunicationId,
        string? Subject,
        string? From,
        DateTimeOffset? SentAt,
        int? AssociationStatus,
        int? TriagePriority,
        double? RiConfidence,
        Guid ThreadId,
        Entity Entity);

    // ── caller resolution (fail-closed — mirrors CommunicationThreadReadService.ResolveCallerOrThrowAsync) ──────

    private async Task<Guid> ResolveCallerOrThrowAsync(ClaimsPrincipal? caller, CancellationToken ct)
    {
        var resolution = await _callerResolver.ResolveAsync(caller, ct).ConfigureAwait(false);
        if (!resolution.IsResolved
            || !Guid.TryParse(resolution.SystemUserId, out var systemUserId)
            || systemUserId == Guid.Empty)
        {
            _logger.LogWarning(
                "[QUEUE-FEED] caller has no resolvable Dataverse systemuserid ({Reason}) — refusing the read (fail closed; no app-only fallback).",
                resolution.UnresolvedReason ?? "unresolved");
            throw new SdapProblemException(
                code: "QUEUE_FEED_FORBIDDEN",
                title: "Forbidden",
                detail: "The caller could not be resolved to a Dataverse user, so the queue feed cannot be read.",
                statusCode: 403);
        }

        return systemUserId;
    }

    private static int NormalizeTop(int? top) => top is null or <= 0 ? DefaultTop : Math.Min(top.Value, MaxTop);

    private static SdapProblemException BadRequest(string detail) =>
        new(code: "VALIDATION_ERROR", title: "Validation Error", detail: detail, statusCode: 400);

    // ── OData / JSON helpers (mirror CommunicationThreadReadService's row-parsing helpers) ────────────────

    private static string? TryString(Dictionary<string, JsonElement> row, string key)
        => row.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? TryInt(Dictionary<string, JsonElement> row, string key)
        => row.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static double? TryDouble(Dictionary<string, JsonElement> row, string key)
        => row.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;

    private static bool? TryBool(Dictionary<string, JsonElement> row, string key)
        => row.TryGetValue(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static Guid? TryGuid(Dictionary<string, JsonElement> row, string key)
        => row.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String && Guid.TryParse(v.GetString(), out var g) ? g : null;

    private static DateTimeOffset? TryDateTimeOffset(Dictionary<string, JsonElement> row, string key)
        => row.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var dto) ? dto : null;
}
