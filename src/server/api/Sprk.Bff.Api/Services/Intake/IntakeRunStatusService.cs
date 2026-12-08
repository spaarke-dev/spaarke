using System.Text.Json.Serialization;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;

namespace Sprk.Bff.Api.Services.Intake;

// =====================================================================================================================
// spaarke-intake-pipeline-r1 task 024 (spec FR-16, FR-06b, NFR-02): the run-status read of one service request, for the Console, the
// Front Door and the MCP status tool (task 044).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IntakeRunStore reads runs (the admin list and detail, task 023) and the request; OfficeJobStatusService reads Office jobs only
//     and must never return an intake run (FR-06b); IntakeRunsAdminEndpoints shows a run to a SystemAdmin, with admin-attention text.
//   Extension: the store gains one typed read (the runs of a request, status columns only); this class only shapes it into a closed DTO with
//     no admin-attention text, and holds the internal caller's record check once, so the internal route and the MCP tool share it.
//   Cost of doing nothing: a requester and the team cannot see where their intake request is (FR-16); the admin routes would be the only
//     view, and they carry admin-attention text no requester may see.
// =====================================================================================================================

/// <summary>The run status of one intake request (task 024): the request stage and every intake run, oldest first.</summary>
/// <param name="RequestId">The request.</param>
/// <param name="RequestStage">The <see cref="IntakeRequestStages"/> name (<c>Submitted</c> … <c>Closed</c>), or <c>Unknown</c>.</param>
/// <param name="Runs">The request's intake runs (job type Intake run only), oldest first.</param>
public sealed record IntakeRequestRunStatusDto(Guid RequestId, string RequestStage, IReadOnlyList<IntakeRunStatusDto> Runs);

/// <summary>One intake run: ids, status and stage names and times only. Never document text, AI output, admin-attention text or a reject reason.</summary>
/// <param name="Status">The run status (<see cref="ProcessingJobStatus"/> name), or <c>Unknown</c>.</param>
/// <param name="CurrentStage">The <see cref="IntakeRunStage"/> the run shows, or null before the first stage.</param>
/// <param name="Stages">The ten stages in order, each with its <see cref="IntakeStageStatuses"/> value.</param>
/// <param name="OutputDocumentIds">The output documents, only once the run is approved or returned; empty before (FR-11, ADR-015).</param>
/// <param name="OutputsMayBeIncomplete">Issue #3519: <c>true</c>, on EVERY run of the request, when the caller's own document list (the list the
/// external route filters the outputs by) was cut short, so an output of the run may be missing from <paramref name="OutputDocumentIds"/>.
/// It does not depend on which ids are missing: an output can also be absent because the caller may not see it (internal-only, Restricted, a
/// hidden invoice), and a per-run flag would tell the requester which run has such an output. Omitted from the JSON when <c>false</c> (a
/// complete answer is byte-for-byte what it was before the field existed); clients read a missing field as <c>false</c>. Never set by the
/// internal route.</param>
public sealed record IntakeRunStatusDto(
    Guid RunId,
    string Status,
    string? CurrentStage,
    IReadOnlyList<IntakeRunStageStatusDto> Stages,
    DateTimeOffset? CreatedOn,
    DateTimeOffset? CompletedOn,
    IReadOnlyList<Guid> OutputDocumentIds,
    [property: JsonPropertyName("outputsMayBeIncomplete")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool OutputsMayBeIncomplete = false);

/// <summary>What an <see cref="IntakeOutputDocumentFilter"/> decided (issue #3519).</summary>
/// <param name="Ids">The released output ids to keep.</param>
/// <param name="MayBeIncomplete">The list the ids were checked against was cut short (it hit its row cap, or a narrowing, invoice-hiding or
/// ancestor read failed part-way), so an id missing from <paramref name="Ids"/> may be one the caller could see but the list did not reach.
/// The service then marks every run, whichever ids are missing. Always false for the internal filter, which asks about the ids themselves
/// and has no cap.</param>
public sealed record IntakeOutputFilterResult(IReadOnlySet<Guid> Ids, bool MayBeIncomplete = false);

/// <summary>
/// Which of a request's released output document ids the caller may see (task 024, uac-r2 ruling item 3): the subset of
/// <paramref name="documentIds"/> to keep, and whether that subset may be short because the list it came from was cut short (issue #3519).
/// A fault propagates (the route's 503).
/// </summary>
public delegate Task<IntakeOutputFilterResult> IntakeOutputDocumentFilter(Guid requestId, IReadOnlyCollection<Guid> documentIds, CancellationToken ct);

/// <summary>One stage of a run: its name, its status and, when known, when it reached that status.</summary>
public sealed record IntakeRunStageStatusDto(string Name, string Status, DateTimeOffset? At);

/// <summary>The closed set of stage statuses of <see cref="IntakeRunStageStatusDto.Status"/>.</summary>
public static class IntakeStageStatuses
{
    public const string Completed = "Completed";
    public const string InProgress = "InProgress";
    public const string AwaitingApproval = "AwaitingApproval";
    public const string Rejected = "Rejected";
    public const string Held = "Held";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string Pending = "Pending";

    /// <summary>The run ended (completed, failed or cancelled) before it reached this stage.</summary>
    public const string Skipped = "Skipped";

    /// <summary>The run's stored state could not be read.</summary>
    public const string Unknown = "Unknown";
}

/// <summary>
/// The run status of an intake request (task 024, FR-16): the request's stage and its intake runs with their stages and statuses, as one
/// closed DTO. The caller is authorized BEFORE <see cref="GetAsync"/> is called: an internal caller by <see cref="CanCallerReadAsync"/>
/// (Read on the request, as the caller), an external caller by the servicerequests requester scope on the external route.
/// </summary>
/// <remarks>
/// <para><b>Fail closed.</b> <see cref="CanCallerReadAsync"/> answers false for no Read, an empty id, no token and any fault; it never throws
/// (except for the caller's own cancellation). <see cref="GetAsync"/> answers null for a request that is gone or is not an intake request (no
/// <c>sprk_intakestage</c>), and lets a read fault propagate, so the route answers 503 after authorization, never a partial answer.</para>
/// <para><b>Runs (ADR-017).</b> Read through <see cref="IntakeRunStore.ListRequestRunsAsync"/>: job type Intake run linked to the request only,
/// so an Office job never appears, and the admin-attention columns are never selected.</para>
/// <para><b>Outputs (FR-11, ADR-015).</b> Output document ids are given only for a run that is approved (approved by a person, or its approval
/// stage completed because the harness needs none) or returned, and never for a rejected run; the set is the one the approval covers
/// (<see cref="IntakeApprovalService"/>): the documents by role and the output document, narrowed to the documents the caller can reach
/// through the request and may open (<see cref="GetAsync"/>'s <c>keepOutputs</c>: <see cref="CallerReadableOutputs"/> internally, the
/// requester's own document list externally). No document text or AI output is read.</para>
/// </remarks>
public class IntakeRunStatusService
{
    /// <summary>404: the request is unknown, gone, not an intake request, or the caller may not read it. One answer for all.</summary>
    public const string RequestNotFoundCode = "INTAKE_REQUEST_NOT_FOUND";

    /// <summary>503: the caller is authorized but the status could not be read.</summary>
    public const string StatusUnavailableCode = "INTAKE_STATUS_UNAVAILABLE";

    private readonly IntakeRunStore _store;
    private readonly CallerRecordAccessProbe _probe;
    private readonly ILogger<IntakeRunStatusService> _logger;

    public IntakeRunStatusService(IntakeRunStore store, CallerRecordAccessProbe probe, ILogger<IntakeRunStatusService> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Whether an internal caller may read the request's run status: Read in <see cref="GetCallerRightsAsync"/>. No token, an empty id, no
    /// Read and any fault are all false (ADR-034 fail closed). The MCP status tool (task 044) calls this with its own caller's token.
    /// </summary>
    /// <param name="bearerToken">The caller's own bearer token (the route's <c>Authorization</c> header, or the MCP caller's).</param>
    public virtual async Task<bool> CanCallerReadAsync(string? bearerToken, Guid requestId, CancellationToken ct) =>
        (await GetCallerRightsAsync(bearerToken, requestId, ct).ConfigureAwait(false)).HasFlag(AccessRights.Read);

    /// <summary>
    /// The caller's rights on the <c>sprk_servicerequest</c>, asked as the caller through the equalised gate question
    /// (<see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync"/>). No token, an empty id and any fault are
    /// <see cref="AccessRights.None"/> (ADR-034 fail closed); only the caller's own cancellation propagates.
    /// </summary>
    public virtual async Task<AccessRights> GetCallerRightsAsync(string? bearerToken, Guid requestId, CancellationToken ct)
    {
        if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(bearerToken))
        {
            return AccessRights.None;
        }

        try
        {
            return await _probe.GetCallerRightsForAuthorizationGateAsync(bearerToken, IntakeApprovalService.RequestEntitySet, requestId, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Intake run status: the record check of request {RequestId} faulted ({ExceptionType}); denying", requestId, ex.GetType().Name);
            return AccessRights.None;
        }
    }

    /// <summary>
    /// The request's run status, or null when the request is gone or is not an intake request. Call only after the caller was authorized.
    /// A read fault propagates (the route's 503).
    /// </summary>
    /// <param name="keepOutputs">Which released output document ids the caller may see: an internal caller's
    /// <see cref="CallerReadableOutputs"/>, the external route's own document list of the request. Required, so no caller can skip the
    /// rule. Asked only when a run has released outputs; an id it does not return is dropped, and when it reports its list cut short, every
    /// run is marked <see cref="IntakeRunStatusDto.OutputsMayBeIncomplete"/> (never only the runs that lost an id, which would reveal an
    /// output the caller may not see); a fault propagates (503).</param>
    public virtual async Task<IntakeRequestRunStatusDto?> GetAsync(Guid requestId, IntakeOutputDocumentFilter keepOutputs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keepOutputs);
        var request = await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false);
        if (request?.IntakeStage is not { } stage)
        {
            return null;
        }

        var runs = (await _store.ListRequestRunsAsync(requestId, ct).ConfigureAwait(false)).Select(ToRun).ToList();
        var released = runs.SelectMany(r => r.OutputDocumentIds).Distinct().ToList();
        if (released.Count > 0)
        {
            // uac-r2 ruling, item 3: a run's state names its outputs, but only a document the caller could reach through the request is shown.
            var keep = await keepOutputs(requestId, released, ct).ConfigureAwait(false);

            // Issue #3519: never drop silently. When the list the filter used was cut short, EVERY run says its outputs may be incomplete,
            // whichever ids are missing: an id can be absent because the caller may not see it, so a per-run flag would reveal which run has
            // an output the caller cannot see. Ids are only dropped, never added.
            runs = runs.Select(r => r with
            {
                OutputDocumentIds = r.OutputDocumentIds.Where(keep.Ids.Contains).ToList(),
                OutputsMayBeIncomplete = keep.MayBeIncomplete,
            }).ToList();

            if (keep.MayBeIncomplete)
            {
                // Ids and counts only (ADR-015). Server-side only: the counts are not caller-visible.
                _logger.LogInformation(
                    "Intake run status of request {RequestId}: the caller's document list was cut short, so {Released} released output ids were checked against it and {Kept} kept; all {RunCount} run(s) are marked outputsMayBeIncomplete",
                    requestId, released.Count, released.Count(keep.Ids.Contains), runs.Count);
            }
        }

        return new IntakeRequestRunStatusDto(requestId, RequestStageName(stage), runs);
    }

    /// <summary>
    /// The output rule of an INTERNAL caller (the Console route and the MCP status tool, task 044), asked with that caller's own token: an id is
    /// kept only when its document exists, is active and is filed on the request (<see cref="RegardingRequestAsync"/>) AND the caller's own
    /// rights on it include Read (review 2: intake outputs are created Restricted, so Read on the request does not imply Read on them). The
    /// rights are asked as the caller, for the whole set at once (<see cref="CallerRecordAccessProbe.GetCallerRightsForRecordsOrUnknownAsync"/>);
    /// an answer Dataverse did not give (a fault, a throttle, no token) throws, so the route answers 503, never a partial list.
    /// </summary>
    public IntakeOutputDocumentFilter CallerReadableOutputs(string? bearerToken) => async (requestId, documentIds, ct) =>
    {
        var regarding = (await RegardingRequestAsync(requestId, documentIds, ct).ConfigureAwait(false)).ToList();
        if (regarding.Count == 0)
        {
            return new IntakeOutputFilterResult(new HashSet<Guid>());
        }

        var rights = await _probe.GetCallerRightsForRecordsOrUnknownAsync(
            bearerToken, regarding.Select(id => (DocumentEntitySet, id)).ToList(), ct).ConfigureAwait(false);
        if (rights is null || rights.Count != regarding.Count || rights.Any(r => r is null))
        {
            throw new InvalidOperationException("The caller's rights on the request's output documents could not be read.");
        }

        // The ids are asked about directly, so this filter has no list to be cut short: it never reports MayBeIncomplete.
        return new IntakeOutputFilterResult(regarding.Where((_, i) => rights[i]!.Value.HasFlag(AccessRights.Read)).ToHashSet());
    };

    /// <summary>The Dataverse entity set of <c>sprk_document</c>, for the caller's rights on an output document.</summary>
    internal const string DocumentEntitySet = "sprk_documents";

    /// <summary>The ids among <paramref name="documentIds"/> whose document exists, is active and is filed on the request
    /// (<see cref="IntakeRunStore.IsRequestContentAsync"/>, the check the run itself applies to its inputs). A read fault propagates.</summary>
    private async Task<IReadOnlySet<Guid>> RegardingRequestAsync(Guid requestId, IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
    {
        var keep = new HashSet<Guid>();
        foreach (var documentId in documentIds)
        {
            if (await _store.IsRequestContentAsync(requestId, documentId, ct).ConfigureAwait(false))
            {
                keep.Add(documentId);
            }
        }

        return keep;
    }

    internal static string RequestStageName(int stage) => stage switch
    {
        IntakeRequestStages.Submitted => "Submitted",
        IntakeRequestStages.InReview => "InReview",
        IntakeRequestStages.NeedsTriage => "NeedsTriage",
        IntakeRequestStages.AwaitingApproval => "AwaitingApproval",
        IntakeRequestStages.Returned => "Returned",
        IntakeRequestStages.Closed => "Closed",
        _ => IntakeStageStatuses.Unknown,
    };

    internal static IntakeRunStatusDto ToRun(IntakeRunAdminView run)
    {
        var state = run.StateUnreadable ? null : run.State ?? new IntakeRunState();
        return new IntakeRunStatusDto(
            run.RunId,
            run.Status is { } value && Enum.IsDefined(typeof(ProcessingJobStatus), value) ? ((ProcessingJobStatus)value).ToString() : IntakeStageStatuses.Unknown,
            run.CurrentStage,
            Enum.GetValues<IntakeRunStage>().Select(stage => StageOf(run, state, stage)).ToList(),
            run.CreatedOn,
            run.CompletedOn,
            state is not null && OutputsReleased(state) ? OutputDocumentIds(state) : []);
    }

    /// <summary>Approved (by a person, or the approval stage completed because the harness needs none) or returned, and never rejected.</summary>
    internal static bool OutputsReleased(IntakeRunState state) =>
        state.RejectedOn is null
        && (state.ApprovedOn is not null || state.IsCompleted(IntakeRunStage.Approve) || state.IsCompleted(IntakeRunStage.Return));

    /// <summary>The documents the approval covers (<see cref="IntakeApprovalService"/>): by role, and the output document; distinct, no empty id.</summary>
    private static IReadOnlyList<Guid> OutputDocumentIds(IntakeRunState state)
    {
        if (state.Outputs is not { } outputs)
        {
            return [];
        }

        return outputs.DocumentIdsByRole.Values
            .Concat(outputs.OutputDocumentId is { } single ? [single] : [])
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
    }

    private static IntakeRunStageStatusDto StageOf(IntakeRunAdminView run, IntakeRunState? state, IntakeRunStage stage)
    {
        var name = stage.ToString();
        if (state is null)
        {
            return new IntakeRunStageStatusDto(name, IntakeStageStatuses.Unknown, null);
        }

        if (stage == IntakeRunStage.Approve && state.RejectedOn is { } rejectedOn)
        {
            return new IntakeRunStageStatusDto(name, IntakeStageStatuses.Rejected, rejectedOn);
        }

        if (state.IsCompleted(stage) || (stage == IntakeRunStage.Approve && state.ApprovedOn is not null))
        {
            return new IntakeRunStageStatusDto(name, IntakeStageStatuses.Completed, CompletedAt(run, state, stage));
        }

        // A finished run is never shown as held or waiting: its stage ended Failed or Cancelled, and the stages it never reached are Skipped.
        var current = string.Equals(run.CurrentStage, name, StringComparison.Ordinal);
        var status = run.Status;
        if (IntakeRunStore.IsTerminalStatus(status))
        {
            return current && status == (int)ProcessingJobStatus.Failed ? new IntakeRunStageStatusDto(name, IntakeStageStatuses.Failed, run.CompletedOn)
                : current && status == (int)ProcessingJobStatus.Cancelled ? new IntakeRunStageStatusDto(name, IntakeStageStatuses.Cancelled, run.CompletedOn)
                : new IntakeRunStageStatusDto(name, IntakeStageStatuses.Skipped, null);
        }

        if (state.Held is { } held && string.Equals(held.Stage, name, StringComparison.Ordinal))
        {
            return new IntakeRunStageStatusDto(name, IntakeStageStatuses.Held, held.At);
        }

        if (current && stage == IntakeRunStage.Approve && state.Markers.ContainsKey("approve"))
        {
            return new IntakeRunStageStatusDto(name, IntakeStageStatuses.AwaitingApproval, null);
        }

        return new IntakeRunStageStatusDto(name, current && status == (int)ProcessingJobStatus.InProgress ? IntakeStageStatuses.InProgress : IntakeStageStatuses.Pending, null);
    }

    /// <summary>When a completed stage completed, where the run records it: Receive (started), Approve (approved), the last stage (completed).</summary>
    private static DateTimeOffset? CompletedAt(IntakeRunAdminView run, IntakeRunState state, IntakeRunStage stage) => stage switch
    {
        IntakeRunStage.Receive => run.StartedOn,
        IntakeRunStage.Approve => state.ApprovedOn,
        _ when run.Status == (int)ProcessingJobStatus.Completed && string.Equals(run.CurrentStage, stage.ToString(), StringComparison.Ordinal) => run.CompletedOn,
        _ => null,
    };
}
