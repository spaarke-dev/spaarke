using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// The decision capability (spaarkeai-mcp-bff-api-r1 task 013, design §8 B-1, spec FR-10 as amended 2026-11-07, option C): the
/// worklist, decision-plan and suppression route bodies, moved here unchanged so the REST routes and the MCP tools run one copy.
/// Task 014 adds the commit member in <c>DecisionCapability.Commit.cs</c>, a direct delegation to <see cref="DecisionCommitService"/>.
/// </summary>
/// <remarks>
/// <para><b>Unchanged rules.</b> The worklist is <see cref="SignalReadService.ReadAsync"/> as it was; the plan and suppression reads
/// are the former <c>DecisionPlanEndpoints</c> bodies line for line, in the same order: <see cref="SignalCoreRecordAccess.AuthorizeAsync"/>
/// first, then the plan (or the count), and the plan-read stamp last, only on a returned plan. Only the HTTP shaping stayed in the
/// endpoints (through <see cref="DecisionResultMapper"/>). The one addition is the caller guard: no request context or no authenticated
/// identity is <c>UserContextRequired</c> before any Dataverse call (FR-10; ADR-002 WP-6, fail closed). It uses the same test as
/// <c>RequireAuthorization</c>'s default policy (any authenticated identity), so a request that reached a REST route always passes it.</para>
/// <para><b>Placement justification (CLAUDE.md section 10; .claude/constraints/bff-extensions.md).</b> The decision slice's data owner is
/// the BFF (FR-24: Signals are readable only through BFF routes), so the second host (MCP, in the same BFF, design §14) needs the same
/// bodies in a shared place rather than a copy. No package, no AI-internal type, no background work; scoped like the services it calls
/// and registered unconditionally (SignalsModule), like the routes that use it.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: the endpoint bodies in <c>DecisionPlanEndpoints</c> and
/// <c>SignalReadEndpoints</c>. Extension: this is those bodies, moved; the endpoints keep only HTTP shaping. Cost of doing nothing: the
/// MCP tools would call endpoint code or copy it, giving the plan-read stamp and the read rules a second owner (spec §11).</para>
/// </remarks>
public sealed partial class DecisionCapability : IDecisionCapability
{
    /// <summary>
    /// The worklist read's <c>UserContextRequired</c> answer. <see cref="SignalReadResult"/> is ontology's type and has no such outcome,
    /// so it is the single-403 outcome (what <see cref="SignalReadService"/> answers when the caller client reports
    /// <c>UserContextRequired</c>) tagged with that code as its reason; <see cref="SignalReadService"/> never sets a reason on
    /// <see cref="SignalReadOutcome.CallerUnresolved"/>, so <see cref="DecisionResultMapper"/> can tell the two apart.
    /// </summary>
    public static readonly SignalReadResult UserContextRequiredReadResult =
        new(SignalReadOutcome.CallerUnresolved, null, DataverseUserClientErrorCodes.UserContextRequired);

    private readonly SignalReadService _signalRead;
    private readonly SignalCoreRecordAccess _signalAccess;
    private readonly DecisionPlanService _planService;
    private readonly RuleBodyDescriber _describer;
    private readonly SignalSuppressionService _suppression;
    private readonly IDataverseUserClient _caller;
    private readonly ILogger<SignalSuppressionService> _suppressionLogger;
    private readonly DecisionCommitService _commits;
    private readonly WorkItemPrivilege _privilege;
    private readonly DecisionPlanReadStamp? _planReadStamp;
    private readonly DecisionParameterSources? _parameterSources;
    private readonly IReadOnlyList<IWorkItemClaimHandler> _claimHandlers;

    /// <param name="suppressionLogger">The suppression route's logger, kept so its log category is unchanged by the move. Also carries the
    /// one line of a plan that is unavailable because the caller lookup failed (#4478).</param>
    /// <param name="commits">The single owner of completion (task 014); <see cref="CommitAsync"/> delegates to it unchanged.</param>
    /// <param name="privilege">FR-04's derivation (task 018): the Decide-lane page's privilege flags, read as the caller.</param>
    /// <param name="planReadStamp">Optional exactly as it was on the plan route: without it no stamp is written.</param>
    /// <param name="parameterSources">Optional exactly as it was on the plan route: without it no option list is resolved.</param>
    /// <param name="claimHandlers">spaarke-intake-pipeline-r1 task 025: the per-core-table claim handlers (DI's set; SignalsModule
    /// registers the intake one). None: no plan has a prerequisite and every claim is the uniform 404.</param>
    public DecisionCapability(
        SignalReadService signalRead,
        SignalCoreRecordAccess signalAccess,
        DecisionPlanService planService,
        RuleBodyDescriber describer,
        SignalSuppressionService suppression,
        IDataverseUserClient caller,
        ILogger<SignalSuppressionService> suppressionLogger,
        DecisionCommitService commits,
        WorkItemPrivilege privilege,
        DecisionPlanReadStamp? planReadStamp = null,
        DecisionParameterSources? parameterSources = null,
        IEnumerable<IWorkItemClaimHandler>? claimHandlers = null)
    {
        _signalRead = signalRead ?? throw new ArgumentNullException(nameof(signalRead));
        _signalAccess = signalAccess ?? throw new ArgumentNullException(nameof(signalAccess));
        _planService = planService ?? throw new ArgumentNullException(nameof(planService));
        _describer = describer ?? throw new ArgumentNullException(nameof(describer));
        _suppression = suppression ?? throw new ArgumentNullException(nameof(suppression));
        _caller = caller ?? throw new ArgumentNullException(nameof(caller));
        _suppressionLogger = suppressionLogger ?? throw new ArgumentNullException(nameof(suppressionLogger));
        _commits = commits ?? throw new ArgumentNullException(nameof(commits));
        _privilege = privilege ?? throw new ArgumentNullException(nameof(privilege));
        _planReadStamp = planReadStamp;
        _parameterSources = parameterSources;
        _claimHandlers = claimHandlers?.ToList() ?? [];
    }

    /// <summary>True when the principal carries an authenticated identity: the test <c>RequireAuthorization</c>'s default policy
    /// (<c>DenyAnonymousAuthorizationRequirement</c>) applies, so every request that reached a REST route passes it.</summary>
    internal static bool HasSignedInCaller([NotNullWhen(true)] ClaimsPrincipal? user) =>
        user is not null && user.Identities.Any(i => i.IsAuthenticated);

    /// <inheritdoc />
    public async Task<SignalReadResult> ListDecideAsync(ClaimsPrincipal? user, CancellationToken ct, WorklistSet set = WorklistSet.Lanes)
    {
        if (!HasSignedInCaller(user))
        {
            return UserContextRequiredReadResult;
        }

        return await _signalRead.ReadAsync(set, user, ct);
    }

    /// <inheritdoc />
    public async Task<SignalReadResult> GetWorkItemAsync(ClaimsPrincipal? user, Guid signalId, CancellationToken ct)
    {
        if (!HasSignedInCaller(user))
        {
            return UserContextRequiredReadResult;
        }

        return await _signalRead.ReadAsync(WorklistSet.Lanes, user, ct, extras: null, narrowing: new SignalReadNarrowing(SignalId: signalId));
    }

    /// <inheritdoc />
    public async Task<DecidePageResult> ListDecidePageAsync(ClaimsPrincipal? user, string? cursor, CancellationToken ct)
    {
        if (!HasSignedInCaller(user))
        {
            return DecidePageResult.UserContextRequired;
        }

        // A cursor that does not decode is refused before anything is read; a well-formed one that no longer matches the list is not an error.
        DecideCursor? after = null;
        if (!string.IsNullOrEmpty(cursor) && !DecideCursor.TryDecode(cursor, out after))
        {
            return DecidePageResult.CursorInvalid;
        }

        // The lane is read exactly as the Console's list is (SignalReadService, as the caller); the page only slices its result.
        var extras = new Dictionary<Guid, WorklistItemExtras>();
        var read = await _signalRead.ReadAsync(WorklistSet.Lanes, user, ct, extras);
        if (read.Outcome != SignalReadOutcome.Ok || read.Response is not { } response)
        {
            return DecidePageResult.ReadFailed(read);
        }

        var decide = response.Lanes.FirstOrDefault(l => l.Lane == "Decide");
        var (items, cores, next) = DecideLanePaging.Page(decide?.Groups ?? [], extras, after);

        // FR-04 (task 018): the page's privilege flags, derived from its items' communications with one batched read as the caller (In lists
        // of at most 200 distinct ids, so one request for a page that names up to 200; none when no item names a communication). The page arrives flagged; only an item judged not privileged is cleared.
        var flagged = await _privilege.FlaggedAsync(_caller, items.ToDictionary(i => i.SignalId, i => extras[i.SignalId].Privilege), ct);
        items = [.. items.Select(i => i with { PrivilegeFlagged = flagged.Contains(i.SignalId) })];
        return DecidePageResult.Ok(items, cores, next, response);
    }

    /// <inheritdoc />
    public async Task<DecisionPlanReadResult> GetPlanAsync(HttpContext? http, Guid signalId, CancellationToken ct)
    {
        if (http is null || !HasSignedInCaller(http.User))
        {
            return DecisionPlanReadResult.UserContextRequired;
        }

        var decision = await _signalAccess.AuthorizeAsync(signalId, ct);
        return await PlanForAsync(http, signalId, decision, ct);
    }

    /// <inheritdoc />
    public async Task<(DecisionPlanReadResult Plan, SuppressionReadResult? Suppression)> GetPlanAndSuppressionAsync(
        HttpContext? http, Guid signalId, CancellationToken ct)
    {
        if (http is null || !HasSignedInCaller(http.User))
        {
            return (DecisionPlanReadResult.UserContextRequired, null);
        }

        // NFR-01 (2026-11-25): ONE access decision for both reads. GetPlanAsync and GetSuppressionAsync each ask SignalCoreRecordAccess the
        // same question for the same Signal and caller; asked twice within one request it costs a second set of caller reads (~0.5 s) and
        // can only give the same answer. The plan goes first and decides everything as GetPlanAsync does: a refusal reads no suppression.
        var decision = await _signalAccess.AuthorizeAsync(signalId, ct);
        var plan = await PlanForAsync(http, signalId, decision, ct);
        if (plan.Outcome != DecisionPlanReadOutcome.Ok)
        {
            return (plan, null);
        }

        return (plan, await SuppressionForAsync(signalId, decision, ct));
    }

    /// <summary>The plan read after the access check: <see cref="GetPlanAsync"/>'s body from the decision on, unchanged.</summary>
    private async Task<DecisionPlanReadResult> PlanForAsync(HttpContext http, Guid signalId, SignalAccessDecision decision, CancellationToken ct)
    {
        if (decision.Outcome != SignalAccessOutcome.Allowed || decision.Lane is not { } lane || decision.PolicyVersionId is not { } versionId)
        {
            return DecisionPlanReadResult.NotAllowed(decision.Outcome);
        }

        var resolution = await _planService.GetAsync(versionId, lane, ct);
        if (resolution.Plan is not { } plan)
        {
            return DecisionPlanReadResult.Refused(resolution.RefusalReason);
        }

        // Task 154 (D-111): an OPEN inquiry's "Record the outcome" To Do is completed by recording the disposition, never by Mark
        // complete. Pass 2 F1: identified exactly as the commit route identifies it (the hint, else the To Do's matter's open
        // inquiries), from the notes and matter the gate's own "mine" read returned, as the caller; only for a To Do whose plan offers
        // Mark complete. Once the inquiry is closed the To Do is ordinary (adversarial pass 1). A fault offers nothing (503).
        if (plan.Actions.Any(a => a.Code == ResolvedDecisionPlan.MarkCompleteCode))
        {
            var inquiry = await _signalAccess.CheckSubjectTodoInquiryAsync(decision, ct);
            if (inquiry == InquiryOutcomeTodoCheck.Unavailable)
            {
                return DecisionPlanReadResult.AccessUnavailable;
            }

            if (inquiry == InquiryOutcomeTodoCheck.OpenInquiry)
            {
                plan = plan.WithoutMarkComplete();
            }
        }

        // #4478: whether this caller is a resolved internal systemuser, asked at most once for the whole plan and only by a part of it that
        // depends on the answer: the refused edits, the currency default, the rule description and an unfinished review. A lookup that
        // fails narrows the last three; it makes the plan unavailable only where the refused edits need the answer.
        var reader = _signalRead.CallerOf(http.User, ct);

        // spaarke-intake-pipeline-r1 task 025: the claim prerequisite, from the SAME fact as the worklist row's claim (the core table's
        // claim handler describing the Signal's own core record, read as the caller). A read that cannot be answered offers nothing (503):
        // a plan that needs a claim is never shown without it.
        IReadOnlyList<DecisionPlanPrerequisite>? prerequisites = null;
        DecisionPlanRefusedEdits? refusedEdits = null;
        var refusedEditsNotListed = false;
        if (WorkItemClaims.HandlerFor(_claimHandlers, lane, decision.CoreTable) is { } claims && decision.CoreId is { } claimedCore)
        {
            var claimFacts = await claims.DescribeAsync(_caller, [claimedCore], ct);
            if (claimFacts is null)
            {
                return DecisionPlanReadResult.AccessUnavailable;
            }

            if (claimFacts.TryGetValue(claimedCore, out var claimFact))
            {
                prerequisites = [DecisionPlanPrerequisite.ForClaim(claimFact)];

                // Task 015b (FR-09f): the edits left for the attorney to make by hand, shown before the decision. Read-only information on
                // the same record the caller was just authorized to read, so it does not wait for a claim. Only for an item the handler
                // described (an item that needs a claim is an intake item); a read that cannot be answered offers nothing (503), because
                // a plan that hides refused edits would let the attorney approve a copy that lacks them without knowing it.
                // #4478: for an external or unresolved caller they are not read; the plan says they are not listed, on every item of a
                // kind that can have them (the same line whether or not this one does). A caller lookup that FAILS is no answer: the
                // plan is unavailable (503), as when the edits cannot be read, so an internal attorney is never told only that they are
                // not listed because of a fault. A kind that cannot have them has nothing to read and asks nothing about the caller.
                if (claims.CanHaveRefusedEdits)
                {
                    try
                    {
                        refusedEditsNotListed = await reader.ExternalOrUnknown.Value;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        _suppressionLogger.LogWarning(
                            "Decision plan: whether the caller is internal could not be read ({ExceptionType}); answering 503.", ex.GetType().Name);
                        return DecisionPlanReadResult.AccessUnavailable;
                    }

                    if (!refusedEditsNotListed)
                    {
                        var refused = await claims.ReadRefusedEditsAsync(claimedCore, ct);
                        if (!refused.Answered)
                        {
                            return DecisionPlanReadResult.AccessUnavailable;
                        }

                        refusedEdits = refused.Edits;
                    }
                }
            }
        }

        // Task 161 (D-180): a matter with no active budget has nothing to revise, so Create budget takes Revise budget's place in the
        // plan. Read as the caller; the commit route applies the same substitution (SignalCoreRecordAccess), so the two always agree.
        // A count that cannot be read leaves Revise budget offered and never fails this read.
        plan = await _signalAccess.WithCreateBudgetWhenNoneAsync(plan, decision, ct);

        // Task 160 (D-179): the budget inquiry's To pre-fill, read as the caller; none when it cannot be read. Never fails the read.
        var inquiryRecipient = await _signalAccess.ReadInquiryRecipientAsync(plan, decision, ct);

        // Task 167 (D-193): the live option lists and starting values the plan's parameters name (Create budget's Category, Period and
        // Currency), read once per source through the one resolver. Never fails the read: a list that cannot be read is empty.
        var parameterFacts = _parameterSources is null
            ? DecisionParameterFacts.None
            : await _parameterSources.ForPlanAsync(
                http, plan,
                string.Equals(decision.CoreTable, "sprk_matter", StringComparison.OrdinalIgnoreCase) ? decision.CoreId : null, reader.Narrowed, ct);

        // "How this was determined" (task 026). A body that cannot be described is shown without the description, never
        // as a guess; it does not stop the decision from being taken. #4478: it is for a resolved internal systemuser only, so for any
        // other caller nothing is described; a version with no body has nothing to describe and asks nothing about the caller.
        var description = !string.IsNullOrWhiteSpace(resolution.RuleBodyJson)
            && await reader.Narrowed.Value
                ? null
                : (await _describer.DescribeAsync(resolution.RuleBodyJson, ct)).Description;

        // Task 043 (K4): the server's own record of when this caller read this plan, so the commit route never trusts a client
        // time to decide whether a system closure happened during the review. Best effort; it never fails the read.
        if (_planReadStamp is not null)
        {
            await _planReadStamp.StampAsync(http, signalId, ct);
        }

        // Task 191 fix round 1 (criterion 134): this caller's unfinished review of the item (a failure after writes landed), so the
        // wizard resumes it instead of starting a new review that would run those writes again. Best effort; it never fails the read.
        var unfinished = await _commits.ReadUnfinishedAsync(http, signalId, reader, ct);

        return DecisionPlanReadResult.Ok(
            DecisionPlanResponse.From(signalId, lane, versionId, plan, description, inquiryRecipient, parameterFacts, unfinished, prerequisites, refusedEdits,
                refusedEditsNotListed));
    }

    /// <inheritdoc />
    public async Task<SuppressionReadResult> GetSuppressionAsync(HttpContext? http, Guid signalId, CancellationToken ct)
    {
        if (http is null || !HasSignedInCaller(http.User))
        {
            return SuppressionReadResult.UserContextRequired;
        }

        var decision = await _signalAccess.AuthorizeAsync(signalId, ct);
        return await SuppressionForAsync(signalId, decision, ct);
    }

    /// <summary>The suppression read after the access check: <see cref="GetSuppressionAsync"/>'s body from the decision on, unchanged.</summary>
    private async Task<SuppressionReadResult> SuppressionForAsync(Guid signalId, SignalAccessDecision decision, CancellationToken ct)
    {
        if (decision.Outcome != SignalAccessOutcome.Allowed)
        {
            return SuppressionReadResult.NotAllowed(decision.Outcome);
        }

        // The caller may read this Signal and its core record, so the count is theirs to see. The count is trimmed to the Signals the
        // caller's own read returns; the Decision-Record facts for those rows (not readable to Console users) are read with the BFF's own
        // reader, and only the numbers and the date are returned.
        SuppressionStatus? status;
        try
        {
            // D-145a (task 152): a Do item's count is its person's own, and only that person is told it.
            status = await _suppression.GetStatusForSignalAsync(signalId, _caller, ct, decision.CallerContactId);
        }
        catch (SuppressionPartitionUndeterminedException)
        {
            // #1661 round 2 K5: a data condition, not a fault. A retry does not change it, so the caller is not told to retry; the
            // Signal's secure family cannot be known, so its count is never answered (never one from across the wall).
            _suppressionLogger.LogWarning("Suppression count withheld: the secure-family partition of Signal {SignalId} is undetermined; answering 503.", signalId);
            return SuppressionReadResult.PartitionUndetermined;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // AFTER Allowed: the caller is authorized, so this is a fault of ours, not a denial. A timeout (a cancellation the caller did
            // not ask for) is the same. 503 with the trace id, never a guessed count and never the uniform 404 (that answer is for "not yours").
            _suppressionLogger.LogError(ex, "Suppression count failed for an authorized caller (Signal {SignalId}); answering 503.", signalId);
            return SuppressionReadResult.Unavailable;
        }

        return status is null
            ? SuppressionReadResult.NotFound
            : SuppressionReadResult.Ok(SuppressionResponse.From(signalId, status));
    }
}
