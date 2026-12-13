using System.Text.Json;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Records.Jobs;

/// <summary>What <see cref="RecordPrefillQueue.QueueAsync"/> did.</summary>
internal enum RecordPrefillQueueOutcome
{
    /// <summary>The draft is at stage <c>queued</c> and the job is on the <c>sdap-jobs</c> queue.</summary>
    Queued,

    /// <summary>
    /// Nothing is queued: the job queue refused the job, the draft store could not be written, or the draft is gone. When the draft
    /// still exists it is left readable at a Failed stage (reason <c>queue_unavailable</c>), so the form stays usable.
    /// </summary>
    QueueUnavailable,

    /// <summary>
    /// The draft's pre-fill already started or finished (stage reading, extracting, done, nothing_found, not_configured or failed):
    /// nothing was changed and nothing was submitted, so the result already in the draft stays. Callers treat it as success.
    /// </summary>
    AlreadyStarted,
}

/// <summary>
/// The producer of the Copilot pre-fill job (spaarkeai-mcp-bff-api-r3 task 023, spec FR-03): writes stage <c>queued</c> into the draft,
/// then puts one <c>RecordPrefill</c> job on the existing <c>sdap-jobs</c> queue. Tasks 024 (create) and 042 (update) call it after the
/// draft is stored and return without waiting (FR-03 d).
/// </summary>
/// <remarks>
/// <para>Copies the shape of <c>OfficeProfileQueue</c>: the <see cref="JobContract"/> is built here, submitted with
/// <see cref="JobSubmissionService"/>, and a Service Bus failure maps to a retryable "not queued" answer. The payload is
/// <see cref="RecordPrefillPayload"/>: draft id, tenant, caller <c>oid</c>, kind and the enqueue time; never bytes, file names, hints or
/// values (ADR-015). No user token, OBO or <c>HttpContext</c> is read or carried (ADR-052).</para>
/// <para>The draft's kind is read from the draft inside the stage write, so the payload cannot disagree with the draft. The stage is
/// written BEFORE the submit: a job that starts within a second then finds the draft already queued, and a later "queued" can never
/// overwrite the job's own first stage.</para>
/// <para>The submit is not cancelled with the caller: a send that has started may land even if the tool call is abandoned, and the
/// draft then shows the job's progress either way.</para>
/// <para>Component justification (root section 11): existing - <c>OfficeProfileQueue</c> (a producer for the document-profile job);
/// extension - it builds a profile job for a document row and writes Dataverse status, this one a draft job; cost of doing nothing -
/// tasks 024 and 042 would each build the contract and map queue failures themselves.</para>
/// </remarks>
internal sealed class RecordPrefillQueue
{
    private readonly JobSubmissionService _jobs;
    private readonly RecordDraftStore _drafts;
    private readonly TimeProvider _time;
    private readonly ILogger<RecordPrefillQueue> _logger;

    public RecordPrefillQueue(
        JobSubmissionService jobs,
        RecordDraftStore drafts,
        TimeProvider time,
        ILogger<RecordPrefillQueue> logger)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _drafts = drafts ?? throw new ArgumentNullException(nameof(drafts));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Queues the pre-fill of <paramref name="draftId"/>. <paramref name="tenantId"/> and <paramref name="callerOid"/> are the verified
    /// token's <c>tid</c> and <c>oid</c> (the draft's keys); they travel in the job so it needs no request.
    /// </summary>
    public async Task<RecordPrefillQueueOutcome> QueueAsync(
        string draftId,
        string tenantId,
        string callerOid,
        string correlationId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draftId);
        var owner = RecordDraftOwner.TryCreate(tenantId, callerOid)
            ?? throw new ArgumentException("The tenant and caller ids must be present and safe key parts.", nameof(tenantId));

        // Stage queued, and the draft's kind for the payload. Under the store's lock like every draft write. Queued is written only on a
        // draft that has no pre-fill state yet (or is already queued): a draft already reading, extracting or finished keeps its stage
        // and its result, because the job would otherwise find the processed marker, drop, and leave "queued" until the draft expires.
        var kind = RecordDraftKind.Create;
        var alreadyStarted = false;
        var staged = await _drafts.UpdateAsync(
            owner,
            draftId,
            d =>
            {
                kind = d.Kind;
                if (d.PreFill is not null && d.PreFill.Stage != RecordPreFillStage.Queued)
                {
                    alreadyStarted = true;
                    return d;
                }

                return d with { PreFill = new RecordPreFillState(RecordPreFillStage.Queued) };
            },
            ct);
        if (!staged.IsOk)
        {
            _logger.LogWarning(
                "RecordPrefill queue: draft {DraftId} was not queued, the draft store answered {Outcome} (CorrelationId {CorrelationId}).",
                draftId, staged.Outcome, correlationId);

            // Unavailable: the draft may hold the Queued stage CreateAsync wrote, with no job behind it. Best effort to leave it Failed.
            if (staged.Outcome == RecordDraftOutcome.Unavailable)
            {
                await MarkQueueFailedAsync(owner, draftId);
            }

            return RecordPrefillQueueOutcome.QueueUnavailable;
        }

        if (alreadyStarted)
        {
            _logger.LogInformation(
                "RecordPrefill queue: draft {DraftId} is already past queued; nothing queued (CorrelationId {CorrelationId}).",
                draftId, correlationId);
            return RecordPrefillQueueOutcome.AlreadyStarted;
        }

        var job = new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RecordPrefillJobHandler.JobTypeName,
            SubjectId = draftId,
            CorrelationId = correlationId,
            IdempotencyKey = RecordPrefillJobHandler.IdempotencyKey(draftId),
            Attempt = 1,
            MaxAttempts = 3,
            Payload = JsonSerializer.SerializeToDocument(
                new RecordPrefillPayload(draftId, owner.TenantId, owner.Oid, RecordPrefillJobHandler.KindText(kind), _time.GetUtcNow()),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        };

        try
        {
            await _jobs.SubmitJobAsync(job, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Service Bus refused it (ServiceBusException), or the BFF may not send (a missing role is an UnauthorizedAccessException):
            // either way nothing is queued, so nothing will ever move the stage on from "queued". Type and reason only (ADR-015).
            _logger.LogError(
                "RecordPrefill queue: the job queue refused draft {DraftId}: {ExceptionType}{Reason} (CorrelationId {CorrelationId}).",
                draftId,
                ex.GetType().Name,
                ex is Azure.Messaging.ServiceBus.ServiceBusException sb ? $" ({sb.Reason}, transient {sb.IsTransient})" : string.Empty,
                correlationId);

            await MarkQueueFailedAsync(owner, draftId);
            return RecordPrefillQueueOutcome.QueueUnavailable;
        }

        _logger.LogInformation(
            "RecordPrefill queue: draft {DraftId} queued as job {JobId} (Kind {Kind}, Tid {Tid}, Oid {Oid}, CorrelationId {CorrelationId}).",
            draftId, job.JobId, RecordPrefillJobHandler.KindText(kind), owner.TenantId, owner.Oid, correlationId);
        return RecordPrefillQueueOutcome.Queued;
    }

    /// <summary>Leaves the draft readable at a Failed stage after a refused submit or an unavailable stage write. Best effort: a failure is logged.</summary>
    private async Task MarkQueueFailedAsync(RecordDraftOwner owner, string draftId)
    {
        try
        {
            var marked = await _drafts.UpdateAsync(
                owner,
                draftId,
                d => d with { PreFill = new RecordPreFillState(RecordPreFillStage.Failed, null, RecordPrefillJobHandler.Reasons.QueueUnavailable) },
                CancellationToken.None);
            if (!marked.IsOk)
            {
                _logger.LogWarning(
                    "RecordPrefill queue: could not mark draft {DraftId} failed after a refused queue, the draft store answered {Outcome}.",
                    draftId, marked.Outcome);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "RecordPrefill queue: could not mark draft {DraftId} failed after a refused submit: {ExceptionType}.", draftId, ex.GetType().Name);
        }
    }
}
