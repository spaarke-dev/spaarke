using System.Text.Json;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 025 (FR-11): the claim of an intake request's Work Item (approval or triage), the first
/// <see cref="IWorkItemClaimHandler"/>. A thin adapter over <see cref="IntakeApprovalService"/>'s existing claim chain: no new check,
/// no new write. Replaces the retired <c>POST /api/v1/intake/requests/{requestId}/claim</c>.
/// </summary>
/// <remarks>
/// <para><b>Describe (the one fact).</b> One read of the requests AS THE CALLER (through the given caller-identity client) with the
/// formatted-value annotations: a row with an intake stage is an intake request and needs a claim; its claimer column decides the state,
/// and the column's display text, as the caller's own read returned it, is the name (uac-r2 pin 2: never an app-only read of the contact;
/// a value with no display text is "claimed" with no name). "Mine" compares the claimer with the caller's own contact, resolved by the SAME
/// function the claim write uses (<see cref="IntakeApprovalService.ResolveCallerContactAsync"/>), so "mine" is exactly the claim the commit
/// route accepts. Nothing is cached across callers.</para>
/// <para><b>Claim.</b> <see cref="IntakeApprovalService.ClaimAsync"/> unchanged: the record check as the caller (Read AND Write), the owning
/// team, the caller's single linked contact, then the harness switch, the state and the conditional write (uac-r2 pin 1 order). Its
/// NotFound (any record-check failure, or a row that is not an intake request) is the route's uniform 404.</para>
/// <para><b>ADR-015.</b> Logs carry ids, counts and codes only; never a name.</para>
/// </remarks>
public sealed class IntakeWorkItemClaimHandler : IWorkItemClaimHandler
{
    // The existing intake reason codes (task 017's claim route, ADR-019); the retired route's ProblemDetails used the same values.
    public const string ForbiddenCode = "INTAKE_FORBIDDEN";
    public const string WrongStateCode = "INTAKE_RUN_WRONG_STATE";
    public const string AlreadyClaimedCode = "INTAKE_ALREADY_CLAIMED";
    public const string DisabledCode = "INTAKE_DISABLED";
    public const string UnavailableCode = "INTAKE_UNAVAILABLE";

    /// <summary>The fixed 409 detail of a request in the wrong state, for an approval claim and a triage claim alike.</summary>
    internal const string WrongStateDetail = "The request is not waiting for approval or triage.";

    /// <summary>The Web API name of the claimer lookup's value.</summary>
    internal const string ClaimerValue = "_" + IntakeRunStore.RequestClaimedBy + "_value";

    /// <summary>The annotation that carries a column's display text on a read with formatted values.</summary>
    internal const string FormattedValueSuffix = "@OData.Community.Display.V1.FormattedValue";

    private const string RequestKey = IntakeRunStore.RequestEntity + "id";

    private readonly IntakeApprovalService _approvals;
    private readonly ILogger<IntakeWorkItemClaimHandler> _logger;

    public IntakeWorkItemClaimHandler(IntakeApprovalService approvals, ILogger<IntakeWorkItemClaimHandler> logger)
    {
        _approvals = approvals ?? throw new ArgumentNullException(nameof(approvals));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string CoreTable => IntakeRunStore.RequestEntity;

    public async Task<IReadOnlyDictionary<Guid, WorklistClaim>?> DescribeAsync(
        IDataverseUserClient caller, IReadOnlyCollection<Guid> coreIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var ids = coreIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var rows = new List<(Guid Id, int? Stage, Guid? Claimer, string? Name)>();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, WorklistClaim>();
        }

        try
        {
            foreach (var chunk in ids.Chunk(SignalReadService.IdChunk))
            {
                var path = $"{IntakeApprovalService.RequestEntitySet}?$select={RequestKey},{IntakeRunStore.RequestIntakeStage},{ClaimerValue}"
                    + $"&$filter={SignalReadService.InFilter(RequestKey, chunk)}";
                var response = await caller.GetWithFormattedValuesAsync(path, ct).ConfigureAwait(false);
                if (response is null || !response.IsSuccess || response.Body is not { } body
                    || !body.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                {
                    _logger.LogWarning("Intake claim: the caller's read of {Count} request(s) failed ({ErrorCode}); no claim state",
                        chunk.Length, response?.ErrorCode ?? "no-answer");
                    return null;
                }

                foreach (var row in value.EnumerateArray())
                {
                    if (ReadGuid(row, RequestKey) is { } id && chunk.Contains(id))
                    {
                        rows.Add((id, ReadInt(row, IntakeRunStore.RequestIntakeStage), ReadGuid(row, ClaimerValue), ReadName(row)));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Intake claim: the caller's read of the requests faulted ({ExceptionType}); no claim state", ex.GetType().Name);
            return null;
        }

        // The caller's own contact is needed only when some request has a claimer.
        Guid? callerContact = null;
        if (rows.Any(r => r.Stage is not null && r.Claimer is not null))
        {
            var resolved = await ResolveCallerContactAsync(caller, ct).ConfigureAwait(false);
            if (!resolved.Answered)
            {
                return null;
            }

            callerContact = resolved.ContactId;
        }

        var claims = new Dictionary<Guid, WorklistClaim>();
        foreach (var (id, stage, claimer, name) in rows)
        {
            if (ClaimOf(stage, claimer, name, callerContact) is { } claim)
            {
                claims[id] = claim;
            }
        }

        return claims;
    }

    /// <summary>
    /// THE claim state of one request as the caller read it (pure). No intake stage: not an intake request, no claim. No claimer:
    /// unclaimed. The caller's own contact: mine (no name). Anyone else: other, named only by the display text the caller's read carried.
    /// </summary>
    internal static WorklistClaim? ClaimOf(int? intakeStage, Guid? claimer, string? claimerDisplayName, Guid? callerContactId)
    {
        if (intakeStage is null)
        {
            return null;
        }

        if (claimer is not { } holder || holder == Guid.Empty)
        {
            return new WorklistClaim(WorkItemClaimStates.Unclaimed);
        }

        if (callerContactId is { } mine && mine != Guid.Empty && mine == holder)
        {
            return new WorklistClaim(WorkItemClaimStates.Mine);
        }

        return new WorklistClaim(WorkItemClaimStates.Other, string.IsNullOrWhiteSpace(claimerDisplayName) ? null : claimerDisplayName.Trim());
    }

    /// <summary>Task 015b: the edits left to make by hand, from the request's current run (see <see cref="IntakeApprovalService.ReadRefusedEditsAsync"/>).</summary>
    public Task<WorkItemRefusedEditsRead> ReadRefusedEditsAsync(Guid coreId, CancellationToken ct) =>
        _approvals.ReadRefusedEditsAsync(coreId, ct);

    public async Task<WorkItemClaimResult> ClaimAsync(HttpContext http, Guid coreId, CancellationToken ct)
    {
        IntakeApprovalResult result;
        try
        {
            result = await _approvals.ClaimAsync(http, coreId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The service answers its own faults; anything else is still a coded answer, never a 500.
            _logger.LogWarning("Intake claim: claim of request {RequestId} faulted ({ExceptionType})", coreId, ex.GetType().Name);
            return Unavailable();
        }

        return result.Outcome switch
        {
            IntakeApprovalOutcome.Done => WorkItemClaimResult.Claimed,
            IntakeApprovalOutcome.NotFound => WorkItemClaimResult.NotFound,
            IntakeApprovalOutcome.Forbidden => new(WorkItemClaimOutcome.Forbidden, ForbiddenCode, "You cannot claim or decide this request."),
            IntakeApprovalOutcome.Disabled => new(WorkItemClaimOutcome.Disabled, DisabledCode, "Approval of this request is switched off right now. Try again later."),
            IntakeApprovalOutcome.AlreadyClaimed => new(WorkItemClaimOutcome.AlreadyClaimed, AlreadyClaimedCode, "Someone else has claimed this request."),
            IntakeApprovalOutcome.WrongState => new(WorkItemClaimOutcome.WrongState, WrongStateCode, WrongStateDetail),
            _ => Unavailable(),
        };
    }

    private static WorkItemClaimResult Unavailable() =>
        new(WorkItemClaimOutcome.Unavailable, UnavailableCode, "The request could not be claimed right now. Try again.");

    /// <summary>The caller's own contact as the claim write resolves it: one contact that represents only them, else none. A fault, or a
    /// caller the read cannot identify, is "not answered" (the describe then fails closed).</summary>
    private async Task<(bool Answered, Guid? ContactId)> ResolveCallerContactAsync(IDataverseUserClient caller, CancellationToken ct)
    {
        try
        {
            var who = await caller.GetAsync("WhoAmI()", ct).ConfigureAwait(false);
            if (who is null || !who.IsSuccess || ReadGuid(who.Body, "UserId") is not { } userId)
            {
                _logger.LogWarning("Intake claim: the caller could not be identified ({ErrorCode}); no claim state", who?.ErrorCode ?? "no-user-id");
                return (false, null);
            }

            var contact = await _approvals.ResolveCallerContactAsync(userId, ct).ConfigureAwait(false);
            if (contact.Status == UserContactStatus.Unreadable)
            {
                _logger.LogWarning("Intake claim: the caller's contact could not be read; no claim state");
                return (false, null);
            }

            return (true, contact.Status == UserContactStatus.One && !contact.ContactRepresentsOthers ? contact.ContactId : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Intake claim: the caller's contact could not be resolved ({ExceptionType}); no claim state", ex.GetType().Name);
            return (false, null);
        }
    }

    private static Guid? ReadGuid(JsonElement? row, string name) =>
        row is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            && Guid.TryParse(v.GetString(), out var id) && id != Guid.Empty
            ? id
            : null;

    private static int? ReadInt(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static string? ReadName(JsonElement row) =>
        row.TryGetProperty(ClaimerValue + FormattedValueSuffix, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
