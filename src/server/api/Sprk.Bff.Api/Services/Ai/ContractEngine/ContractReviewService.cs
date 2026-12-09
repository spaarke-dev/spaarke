using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Handoff;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// Starts and reads a general contract review (specialist-legal-agents-contracts-r2 task 020; FR-02, FR-03, FR-06, FR-09, FR-13, FR-15, NFR-01),
/// behind the PublicContracts seam <see cref="IContractReviewAi"/> so the MCP tools name no AI-internal type (ADR-013).
/// </summary>
/// <remarks>
/// <para><b>Start order</b> (every step before any dispatch or model call; a refusal writes nothing): (1) the engine switch
/// (<see cref="ContractEngineOptions"/>, ADR-032): off, <see cref="ContractEngineCodes.Disabled"/> before any read or write; (2) the caller; (3) the
/// practice map (<see cref="AgreementPracticeMap"/>) and the side's shape; (4) the caller's compiled profile (<see cref="AgentProfileResolver"/>, from
/// the token only, no matter: no matter access has been proven, so none is passed, FR-11): <c>CALLER_UNRESOLVED</c>, <c>NO_PROFILE</c>,
/// <c>PROFILE_INVALID</c> and <c>PROFILE_UNAVAILABLE</c> all refuse, none falls back to a default; (5) the side: no position of the practice is
/// written for it, <see cref="ContractReviewCodes.SideMismatch"/>; (6) the document under the CALLER's Read (<see cref="IRetrievalAccessTrim"/>,
/// the one trim every AI path applies) and only then its file, followed app-only after the pointer check (<see cref="IntakeContentTextReader"/>);
/// (7) the run is issued (<see cref="ReviewIdentityService.IssueAsync"/>: run row, review id, route code, header hashes, profile version and hash,
/// type and side); (8) ONE <c>review-segment</c> dispatch (<see cref="ContractEngineDispatchService"/>). A dispatch that cannot go on ends the
/// issued run Failed, so a started run is never left Running with nothing in flight.</para>
/// <para><b>One dispatch per run.</b> The completion (<see cref="ContractReviewContinuation"/>) builds the plan inline and dispatches nothing.</para>
/// <para><b>Read.</b> <see cref="PlaybookRunRecordStore.GetOwnedReviewRunDetailAsync"/>: the owner rule is inside the query, the same as every review
/// read; another caller's run, an unknown id and a run that is not a general contract review are one <see langword="null"/>.</para>
/// <para>ADR-015: logs carry ids and closed codes only; never a document, a position, a header value or an exception message.</para>
/// <para>§11: see <see cref="IContractReviewAi"/>.</para>
/// </remarks>
public sealed class ContractReviewService : IContractReviewAi
{
    private readonly IOptionsMonitor<ContractEngineOptions> _options;
    private readonly AgentProfileResolver _profiles;
    private readonly IRetrievalAccessTrim _trim;
    private readonly IntakeContentTextReader _content;
    private readonly ReviewIdentityService _identity;
    private readonly ContractEngineDispatchService _dispatch;
    private readonly PlaybookRunRecordStore _store;
    private readonly HeaderHasher _headers;
    private readonly TimeProvider _time;
    private readonly ILogger<ContractReviewService> _logger;

    public ContractReviewService(
        IOptionsMonitor<ContractEngineOptions> options,
        AgentProfileResolver profiles,
        IRetrievalAccessTrim trim,
        IntakeContentTextReader content,
        ReviewIdentityService identity,
        ContractEngineDispatchService dispatch,
        PlaybookRunRecordStore store,
        HeaderHasher headers,
        TimeProvider time,
        ILogger<ContractReviewService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _trim = trim ?? throw new ArgumentNullException(nameof(trim));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _headers = headers ?? throw new ArgumentNullException(nameof(headers));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ContractReviewStartResult> StartAsCallerAsync(
        HttpContext http, string practice, string side, Guid documentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);

        // 1. Our own switch, before anything is read or written (ADR-032).
        if (!_options.CurrentValue.Enabled)
        {
            _logger.LogInformation("Contract review not started ({Code})", ContractEngineCodes.Disabled);
            return ContractReviewStartResult.Unavailable(ContractReviewCodes.Disabled);
        }

        // 2. The caller: the token's oid, and (below) the Dataverse user the profile resolves for. No caller, no review.
        var callerOid = CallerResolution.ResolveObjectId(http.User);
        if (callerOid is null)
        {
            return ContractReviewStartResult.Refused(AgentProfileResolutionCodes.CallerUnresolved);
        }

        // 3. The practice map and the shape of the side.
        var practiceKey = practice?.Trim();
        if (!AgreementPracticeMap.TryGetType(practiceKey, out var contractType))
        {
            return ContractReviewStartResult.Refused(ContractReviewCodes.PracticeUnknown);
        }

        var sideKey = side?.Trim();
        if (documentId == Guid.Empty || string.IsNullOrEmpty(sideKey) || !AgentProfileCompiler.Sides.Contains(sideKey))
        {
            return ContractReviewStartResult.Refused(ContractReviewCodes.InvalidInput);
        }

        // 4. The caller's own compiled profile. No matterId: matter access is not proven here, so the matter layer is never asked for.
        AgentProfileResolution resolution;
        try
        {
            resolution = await _profiles.ResolveAsync(http.User, matterId: null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning("Contract review not started ({Code}, {ExceptionType})", AgentProfileResolutionCodes.ProfileUnavailable, ex.GetType().Name);
            return ContractReviewStartResult.Unavailable(AgentProfileResolutionCodes.ProfileUnavailable);
        }

        if (!resolution.IsResolved || resolution.SystemUserId is not { } systemUserId)
        {
            var code = resolution.RefusalCode ?? AgentProfileResolutionCodes.ProfileUnavailable;
            _logger.LogInformation("Contract review not started ({Code})", code);
            return code == AgentProfileResolutionCodes.ProfileUnavailable
                ? ContractReviewStartResult.Unavailable(code)
                : ContractReviewStartResult.Refused(code);
        }

        // 5. The positions of this practice. None on any side is a gap in the profile (the caller has to write them); positions only on
        //    other sides is a real side mismatch. Either way nothing is dispatched and no model is called.
        var ofPractice = resolution.Profile.Positions
            .Where(p => string.Equals(AgreementPracticeMap.PracticeOfTopic(p.TopicId), practiceKey, StringComparison.Ordinal))
            .ToList();
        if (ofPractice.Count == 0)
        {
            _logger.LogInformation("Contract review not started ({Code})", ContractReviewCodes.NoPositionsForType);
            return ContractReviewStartResult.Refused(ContractReviewCodes.NoPositionsForType);
        }

        if (!ofPractice.Any(p => string.Equals(p.OnBehalfOf, sideKey, StringComparison.Ordinal)))
        {
            _logger.LogInformation("Contract review not started ({Code})", ContractReviewCodes.SideMismatch);
            return ContractReviewStartResult.Refused(ContractReviewCodes.SideMismatch);
        }

        // 6. The document under the CALLER's Read, before its file is touched. An unverified caller or a failed check withholds (fail closed).
        if (!_trim.CanEvaluate(callerOid))
        {
            return ContractReviewStartResult.Unavailable(ContractReviewCodes.AccessCheckFailed);
        }

        RetrievalTrimResult<Guid> readable;
        try
        {
            readable = await _trim.TrimAsync([documentId], id => id.ToString("D"), callerOid, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning("Contract review not started ({Code}, {ExceptionType})", ContractReviewCodes.AccessCheckFailed, ex.GetType().Name);
            return ContractReviewStartResult.Unavailable(ContractReviewCodes.AccessCheckFailed);
        }

        if (readable.Withheld)
        {
            return ContractReviewStartResult.Unavailable(ContractReviewCodes.AccessCheckFailed);
        }

        if (readable.Rows.Count == 0)
        {
            return ContractReviewStartResult.Refused(ContractReviewCodes.DocumentNotReadable);
        }

        IntakeSourceFile? source;
        try
        {
            source = await _content.LocateSourceAsync(documentId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning("Contract review not started ({Code}, {ExceptionType})", ContractReviewCodes.DocumentLookupFailed, ex.GetType().Name);
            return ContractReviewStartResult.Unavailable(ContractReviewCodes.DocumentLookupFailed);
        }

        if (source is null || !string.Equals(Path.GetExtension(source.FileName), ".docx", StringComparison.OrdinalIgnoreCase))
        {
            return ContractReviewStartResult.Refused(ContractReviewCodes.DocumentUnsupported);
        }

        // 7. The run: identity first, then the one dispatch.
        ReviewRunStart start = new ReviewRunStart
        {
            TriggeredBy = systemUserId,
            Kind = PlaybookRunKind.Prompted,
            CorrelationId = http.TraceIdentifier,
            Regarding = new PlaybookRunRegarding("sprk_document", documentId),
            DocumentIds = [documentId],
            ReviewType = contractType,
            ReviewSide = sideKey,
            Headers = _headers.HashRequest(http.Request?.Headers),
        }.WithProfile(resolution);

        ReviewIdentityIssue issued;
        try
        {
            issued = await _identity.IssueAsync(start, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            _logger.LogError("Contract review not started ({Code}, {ExceptionType})", ReviewIdentityCodes.RunRecordUnavailable, ex.GetType().Name);
            return ContractReviewStartResult.Unavailable(ContractReviewCodes.RunRecordUnavailable);
        }

        if (!issued.IsIssued)
        {
            return ContractReviewStartResult.Unavailable(ContractReviewCodes.RunRecordUnavailable);
        }

        var identity = issued.Identity;
        ContractEngineDispatchResult dispatched;
        try
        {
            dispatched = await _dispatch.DispatchAsync(
                new ContractEngineDispatchRequest
                {
                    RunId = identity.RunId,
                    Operation = ContractEngineOperations.ReviewSegment,
                    CorrelationId = http.TraceIdentifier,
                    OpenSource = ct => _content.OpenSourceAsync(source, ct),
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Contract review {RunId} not dispatched ({Code}, {ExceptionType})", identity.RunId, ContractReviewCodes.DispatchFailed, ex.GetType().Name);
            await EndRunAsync(identity.RunId, ContractEngineCodes.DispatchFailed).ConfigureAwait(false);
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return ContractReviewStartResult.Unavailable(ContractReviewCodes.DispatchFailed);
        }

        switch (dispatched.Status)
        {
            case ContractEngineDispatchStatus.Dispatched:
                _logger.LogInformation("Contract review {RunId} started", identity.RunId);
                return new ContractReviewStartResult
                {
                    Outcome = ContractReviewStartOutcome.Started,
                    RunId = identity.RunId,
                    ReviewId = identity.ReviewRef,
                    RouteCode = identity.RouteCode,
                    RouteCodeDisplay = identity.RouteCodeDisplay,
                    ContractType = contractType,
                    Side = sideKey,
                    ConsoleLink = http.RequestServices?.GetService<HandoffUrlBuilder>()?.BuildConsoleUrl(documentId),
                };

            case ContractEngineDispatchStatus.RunFailed:
                // The dispatch service ended the run itself.
                return ContractReviewStartResult.Unavailable(ContractReviewCodes.DispatchFailed);

            default: // Disabled (the switch flipped meanwhile) or InputInvalid: nothing is in flight, so the issued run must not stay Running.
                await EndRunAsync(identity.RunId, dispatched.Code ?? ContractEngineCodes.DispatchFailed).ConfigureAwait(false);
                return dispatched.Status == ContractEngineDispatchStatus.Disabled
                    ? ContractReviewStartResult.Unavailable(ContractReviewCodes.Disabled)
                    : ContractReviewStartResult.Unavailable(ContractReviewCodes.DispatchFailed);
        }
    }

    /// <inheritdoc />
    public async Task<ContractReviewView?> ReadAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var callerOid = CallerResolution.ResolveObjectId(http.User);
        if (callerOid is null || runId == Guid.Empty)
        {
            return null;
        }

        var detail = await _store.GetOwnedReviewRunDetailAsync(runId, callerOid, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);

        // A run that names no type and side is another function's run (a markup run, a library grid): not a general contract review.
        if (detail is null || string.IsNullOrEmpty(detail.ReviewType) || string.IsNullOrEmpty(detail.ReviewSide)
            || string.IsNullOrEmpty(detail.Run.ReviewRef) || string.IsNullOrEmpty(detail.Run.RouteCode))
        {
            return null;
        }

        return new ContractReviewView
        {
            RunId = runId,
            ReviewId = detail.Run.ReviewRef,
            RouteCode = detail.Run.RouteCode,
            RouteCodeDisplay = ReviewIdentityService.ToDisplay(detail.Run.RouteCode),
            ContractType = detail.ReviewType,
            Side = detail.ReviewSide,
            State = detail.State switch
            {
                PlaybookRunState.Pending => ContractReviewState.Pending,
                PlaybookRunState.Running => ContractReviewState.Running,
                PlaybookRunState.Completed => ContractReviewState.Completed,
                PlaybookRunState.Cancelled => ContractReviewState.Cancelled,
                _ => ContractReviewState.Failed,
            },
            FailureCode = detail.State == PlaybookRunState.Failed ? detail.ErrorCode : null,
            Outcomes = detail.Outcomes.Select(o => new ContractReviewPositionOutcome(o.TopicId, o.Outcome)).ToList(),
        };
    }

    /// <summary>Ends an issued run Failed after a dispatch that cannot go on. Best effort: never throws; a failure here is logged by type, and the run then ends by the stale rule.</summary>
    private async Task EndRunAsync(Guid runId, string code)
    {
        try
        {
            await _store.FailRunIfRunningAsync(runId, ContractEngineCodes.RunFailureCode(code), _time.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("Contract review {RunId} could not be ended ({Code}, {ExceptionType})", runId, code, ex.GetType().Name);
        }
    }
}
