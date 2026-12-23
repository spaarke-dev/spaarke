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
/// formatted-value annotations: a row at a stage a claim is possible in (<see cref="IntakeRequestStages.IsClaimable"/>: Awaiting approval or Needs
/// triage, issue #3449) needs a claim, any other row (past approval, in review, not an intake request) none; its claimer column decides the state,
/// and the column's display text, as the caller's own read returned it, is the name (uac-r2 pin 2: never an app-only read of the contact;
/// a value with no display text is "claimed" with no name). The caller's identity comes from <see cref="IntakeApprovalService.DescribeCallerClaimsAsync"/>
/// for the request's caller (the injected <see cref="IHttpContextAccessor"/>), which uses the SAME functions the claim write uses: "mine" compares
/// the claimer with the caller's single contact exactly as the claim write resolves it. An unclaimed request also carries <c>canClaim</c>: true only when the caller passes the claim's own checks (record Read and
/// Write, owning-team membership, one linked contact), so a client offers Claim only to someone who can use it; <see cref="ClaimAsync"/> stays
/// the authority and checks everything again. The identity is resolved once per call, with one batched rights lookup for all candidate rows,
/// and only when some row has a claimer or is a candidate; an unidentifiable caller, an unreadable contact or no request context is "not
/// answered" (null). Nothing is cached across callers.</para>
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

    /// <summary>The Web API name of the owner lookup's value (a team or a user; only a team id can match a team membership).</summary>
    internal const string OwnerValue = "_ownerid_value";

    private readonly IntakeApprovalService _approvals;
    private readonly IHttpContextAccessor _http;
    private readonly ILogger<IntakeWorkItemClaimHandler> _logger;

    public IntakeWorkItemClaimHandler(IntakeApprovalService approvals, IHttpContextAccessor http, ILogger<IntakeWorkItemClaimHandler> logger)
    {
        _approvals = approvals ?? throw new ArgumentNullException(nameof(approvals));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string CoreTable => IntakeRunStore.RequestEntity;

    public async Task<IReadOnlyDictionary<Guid, WorklistClaim>?> DescribeAsync(
        IDataverseUserClient caller, IReadOnlyCollection<Guid> coreIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var ids = coreIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var rows = new List<(Guid Id, int? Stage, Guid? Claimer, string? Name, Guid? OwningTeam)>();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, WorklistClaim>();
        }

        try
        {
            foreach (var chunk in ids.Chunk(SignalReadService.IdChunk))
            {
                var path = $"{IntakeApprovalService.RequestEntitySet}?$select={RequestKey},{IntakeRunStore.RequestIntakeStage},{ClaimerValue},{OwnerValue}"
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
                    // Issue #3449: only a request at a stage a claim is possible in needs a claim; any other stage is no claim at all.
                    if (ReadGuid(row, RequestKey) is { } id && chunk.Contains(id) && IntakeRequestStages.IsClaimable(ReadInt(row, IntakeRunStore.RequestIntakeStage)))
                    {
                        rows.Add((id, ReadInt(row, IntakeRunStore.RequestIntakeStage), ReadGuid(row, ClaimerValue), ReadName(row), ReadGuid(row, OwnerValue)));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Intake claim: the caller's read of the requests faulted ({ExceptionType}); no claim state", ex.GetType().Name);
            return null;
        }

        // The caller's identity is needed only when some request has a claimer ("mine") or could be claimed now (an unclaimed request at a
        // claimable stage). It is resolved ONCE for the whole call, with one batched rights lookup for the candidate rows.
        var candidates = rows.Where(r => r.Claimer is not { } c || c == Guid.Empty)
            .Select(r => (r.Id, r.OwningTeam)).ToList();
        Guid? callerContact = null;
        IReadOnlySet<Guid> claimable = new HashSet<Guid>();
        var claimabilityKnown = true;
        IReadOnlySet<Guid> unknownClaimability = new HashSet<Guid>();
        if (candidates.Count > 0 || rows.Any(r => r.Stage is not null && r.Claimer is not null))
        {
            if (_http.HttpContext is not { } http)
            {
                _logger.LogWarning("Intake claim: no request context to identify the caller; no claim state");
                return null;
            }

            var facts = await _approvals.DescribeCallerClaimsAsync(http, candidates, ct).ConfigureAwait(false);
            if (facts is null)
            {
                return null;
            }

            callerContact = facts.ContactId;
            claimabilityKnown = facts.ClaimabilityKnown;
            claimable = facts.Claimable;
            unknownClaimability = facts.UnknownClaimability ?? unknownClaimability;
        }

        var claims = new Dictionary<Guid, WorklistClaim>();
        foreach (var (id, stage, claimer, name, _) in rows)
        {
            if (ClaimOf(stage, claimer, name, callerContact, claimable.Contains(id)) is { } claim)
            {
                // A faulted team read or rights probe is "no answer", not "nothing claimable": an unclaimed request still answers Unclaimed /
                // CanClaim=false (so the decision plan keeps its unsatisfied claim gate and reads the refused edits), marked unknown so the
                // worklist keeps it in the Decide lane instead of moving it to waiting. A held request's mine/other needs only the caller's
                // contact, so it still answers.
                claims[id] = (!claimabilityKnown || unknownClaimability.Contains(id)) && claim.State == WorkItemClaimStates.Unclaimed ? claim with { ClaimabilityUnknown = true } : claim;
            }
        }

        return claims;
    }

    /// <summary>
    /// THE claim state of one request as the caller read it (pure). A stage a claim is not possible in (<see cref="IntakeRequestStages.IsClaimable"/>:
    /// Awaiting approval and Needs triage only; none at all is not an intake request): no claim, whoever holds it. No claimer:
    /// unclaimed, and <c>canClaim</c> only when <paramref name="callerPassedClaimChecks"/> (team, one contact, Read and Write). The caller's own
    /// contact: mine (no name). Anyone else: other, named only by the display text the caller's read carried.
    /// </summary>
    internal static WorklistClaim? ClaimOf(int? intakeStage, Guid? claimer, string? claimerDisplayName, Guid? callerContactId, bool callerPassedClaimChecks = false)
    {
        if (!IntakeRequestStages.IsClaimable(intakeStage))
        {
            return null;
        }

        if (claimer is not { } holder || holder == Guid.Empty)
        {
            return new WorklistClaim(WorkItemClaimStates.Unclaimed, CanClaim: callerPassedClaimChecks);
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

    public bool CanHaveRefusedEdits => true;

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
