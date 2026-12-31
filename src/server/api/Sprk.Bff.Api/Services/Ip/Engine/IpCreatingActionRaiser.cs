using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>A right as the raise decides on it, read by the server (app-only), never from a payload.</summary>
internal sealed record IpRightRaiseFacts(
    Guid RightId, Guid? FamilyId, Guid? FilingTypeId, DateOnly? FilingDate, DateOnly? NationalPhaseEntryDate, long? Lifecycle = null);

/// <summary>Whether to raise, with which trigger and base date, and the reason code (ids and codes only).</summary>
internal sealed record IpRaiseDecision(IpCreatingTrigger? Trigger, DateOnly? BaseDate, string Code)
{
    internal bool Raises => Trigger is not null && BaseDate is not null;
}

/// <summary>
/// uac-r2 (dateless active create, 3a): the caller a create AUTHORISED (<c>RecordCreationPrincipal.CallerPrincipal</c>), handed by
/// <c>RecordCreationService.CreateAsync</c> to <see cref="IpCreatingActionRaiser.AfterCreateHookAsync"/>: its Entra object id when the path carried
/// one, and its <c>systemuserid</c> (the create's step-1 WhoAmI under the caller's own client). The raise runs only for that same person.
/// <paramref name="ActiveAtCreate"/> (3b): the right was written in an active lifecycle (neither Planned nor Closed, from the derived lifecycle the
/// create wrote), so a create with no request to raise from is a missed raise, logged at Warning.
/// </summary>
internal sealed record IpCreatedRaiseCaller(Guid? ObjectId, Guid? SystemUserId, bool ActiveAtCreate = false);

/// <summary>What one raise came to: its code, the Action id when one was named, and the gateway's answer when it was asked.
/// <paramref name="CallerNotAnswered"/>: who the caller is got no answer, so nothing was tried or written.</summary>
internal sealed record IpCreatingRaiseResult(string Code, Guid? ActionId = null, IpRaiseOutcome? Raise = null, bool CallerNotAnswered = false);

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; owner decision B, 2026-12-16; uac-r2 ruling 1, 2026-12-16): raises a right's creating Action in the
/// request, AFTER the right's write committed. Called only from two hooks: the create of a caller's <c>sprk_ipright</c> by
/// <c>RecordCreationService.CreateAsync</c>, on every create path (<see cref="AfterCreateHookAsync"/>, CREATED, only for a right created outside Planned: a Planned right raises nothing until it leaves Planned,
/// because the engine evaluates an Action once and an Action raised at create would run against Planned facts) and the stage change that moves a right from a not-active lifecycle (Planned, Closed or none) into an active stage
/// (<see cref="AfterStageMoveHookAsync"/> from <c>IpStageChange.ApplyAsync</c>, CONFIRMED; contract §2.1, a reopen of a Closed right included). The same hook
/// runs after a filing type change of an active right that has no creating Action (<c>IpKeyFieldChange.ApplyAsync</c>). Pinned by
/// <c>IpCreatingActionWriterGuardTests</c>.
/// </summary>
/// <remarks>
/// <para><b>Order (uac-r2 ruling 1a).</b> (0) Reload the right app-only and decide (<see cref="Decide"/>): the trigger the hook names, only when the
/// filing type's code names a base date and that date is set; nothing for a right with only <c>sprk_targetfilingdate</c>, the code
/// <c>NONE</c> (EP-PAT-UP: the deliberate "no Action"), a null or empty code (a missing value: Warning), or (CREATED) a right in Planned, with no lifecycle (no stage) or Closed. A migration import never reaches this type: onboarding's import job writes rights in its own host, not
/// through the child-record routes, and the landing columns are never read on the user path (task 029d, <c>IpLandingColumnGuardTests</c>). (1) AppendTo on the right AS THE ACTING USER
/// (<see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync"/>, which takes the same time for an unknown and a denied
/// record): a denied or unknown right fails closed, writes nothing, and both log the one code <see cref="NotAuthorizedCode"/>.
/// (2) The Action, through <see cref="IpCreatingActionWriter"/> (app-only, deterministic id; at most one per right, whatever its code). One created now gets
/// the date the right has then, when that is another one than in (0). (3) <see cref="IIpRulesEngineGateway"/> with the
/// acting user's id, for the Action written now or the one this writer already holds for the right (CREATED or CONFIRMED): a duplicate
/// delivery, a second move out of Planned, a right that went back to Planned or a Closed right reopened writes nothing new, and the engine (idempotent per Action) is asked
/// again about the existing Action, so a transient Unavailable is retried by the next trigger.</para>
/// <para><b>Never changes the right's result.</b> Every outcome, fault included, is logged with ids and a code and returned; nothing throws
/// (the hooks catch anyway). A failed raise is not retried here: the re-raise sweep (uac-r2 G5) is a follow-up; until it exists a raise lost
/// after the Action was written stays lost (accepted K).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordCreationService</c>'s after-create steps (they can roll the row
/// back, so they are not after the commit), <c>IpWizardCallerGate</c> (the wizard's composed as-caller checks; it asks Write on the family and
/// more than this needs) and <see cref="CallerRecordAccessProbe"/>, called unchanged. (2) Extension: no existing component runs after a right's
/// write commits, and the gate's checks are not this check. (3) Cost of doing nothing: a right gets its filing or entry date and no creating
/// Action is ever raised, so the rules engine never evaluates it (FR-23).</para>
/// </remarks>
internal sealed class IpCreatingActionRaiser
{
    internal const string RightTable = IpFamilyInvariant.RightTable;
    internal const string RightEntitySet = "sprk_iprights";
    internal const string FilingTypeTable = "sprk_ipfilingtype_ref";
    internal const string FilingTypeIdColumn = "sprk_ipfilingtype_refid";
    internal const string CreatingActionCodeColumn = IpBaseDateMap.CreatingActionCodeColumn;
    internal const string FilingDateColumn = IpBaseDateMap.FilingDateColumn;
    internal const string NationalPhaseEntryDateColumn = IpBaseDateMap.NationalPhaseEntryDateColumn;
    internal const string FilingTypeColumn = "sprk_filingtypeid";
    internal const string FamilyColumn = IpFamilyInvariant.FamilyColumn;
    private const string RightIdColumn = "sprk_iprightid";

    /// <summary>The creating Action code whose base date is the filing date.</summary>
    internal const string FilingCode = IpBaseDateMap.FilingCode;

    /// <summary>The creating Action code whose base date is the national (or regional) phase entry date.</summary>
    internal const string NationalPhaseEntryCode = IpBaseDateMap.NationalPhaseEntryCode;

    internal const string RaiseCode = "ip_creating_action.raise";
    /// <summary>The code value that says, on purpose, "this filing type creates no Action" (EP-PAT-UP). A null, empty or whitespace code is NOT this:
    /// it is a missing value and fails closed (<see cref="NoCodeCode"/>).</summary>
    internal const string NoActionSentinel = IpBaseDateMap.NoActionSentinel;

    /// <summary>A filing type whose code is <see cref="NoActionSentinel"/> creates no Action: the expected, quiet outcome (Information).</summary>
    internal const string NoActionCode = "ip_creating_action.no_action";

    /// <summary>A filing type with a null, empty or whitespace code: a missing value, never the "no Action" exemption. Warning; nothing raised.</summary>
    internal const string NoCodeCode = "ip_creating_action.no_code";
    internal const string UnknownCodeCode = "ip_creating_action.unknown_code";
    internal const string NoBaseDateCode = "ip_creating_action.no_base_date";

    /// <summary>A right created in Planned raises no Action: CONFIRMED does, when it leaves Planned (an Action raised at create would be evaluated
    /// against Planned facts, and the engine never re-evaluates the same Action).</summary>
    internal const string PlannedCode = "ip_creating_action.planned";

    /// <summary>A right created with no stage has no lifecycle (<c>IpStatus.Evaluate</c>: no stage, no status), so it is not known to be outside
    /// Planned: nothing is decided at create; its first stage, or the move out of Planned, covers it.</summary>
    internal const string NoLifecycleCode = "ip_creating_action.no_lifecycle";

    /// <summary>A right created already Closed (create admits routine closed stages) is a dead right: nothing is written or raised at create.</summary>
    internal const string ClosedCode = "ip_creating_action.closed";
    internal const string NotAuthorizedCode = "ip_creating_action.not_authorized";

    /// <summary>The right's date changed while its Action was created: the Action runs from the new one (Information).</summary>
    internal const string BaseDateFollowedCode = "ip_creating_action.base_date_followed";

    /// <summary>The right has no date any more for the Action just created, or is gone: the Action keeps the date it was created with (Warning).</summary>
    internal const string BaseDateGoneCode = "ip_creating_action.base_date_gone";

    /// <summary>The Action just created was changed twice while it was to get the right's date: it keeps what it has (Warning).</summary>
    internal const string BaseDateConflictCode = "ip_creating_action.base_date_conflict";

    /// <summary>Whether the Action just created runs from the right's date could not be read, or its new date not written (Warning).</summary>
    internal const string BaseDateNotCheckedCode = "ip_creating_action.base_date_not_checked";

    internal const string RaiseFailedCode = "ip_creating_action.raise_failed";
    internal const string FaultCode = "ip_creating_action.fault";

    /// <summary>uac-r2 (3a): the request the create hook runs in is not the caller the create authorised (another object id, another
    /// <c>systemuserid</c> behind its token, or no identity to compare): nothing is asked, written or raised (Warning, ids only).</summary>
    internal const string CallerMismatchCode = "ip_creating_action.caller_mismatch";

    /// <summary>uac-r2 (3b): a caller's right created in an active stage with no request to raise from (no <c>HttpContext</c>: a job or
    /// scheduled host): its CREATED is not raised (Warning, ids only), so the miss is visible to the re-raise sweep (#4390), never silent.</summary>
    internal const string NoRequestCode = "ip_creating_action.no_request";

    /// <summary>uac-r2 (3b): whether a lifecycle value the create wrote is active (neither Planned nor Closed). Absent or unreadable: not active.</summary>
    internal static bool IsActiveLifecycle(object? value)
    {
        long? lifecycle = value switch
        {
            long l => l,
            int i => i,
            OptionSetValue o => o.Value,
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Number } e when e.TryGetInt64(out var n) => n,
            _ => null,
        };
        return lifecycle is { } active && active != IpFilingTypeReader.PlannedLifecycle && active != IpStatusRules.ClosedLifecycle;
    }

    private readonly IGenericEntityService _entities;
    private readonly CallerRecordAccessProbe _probe;
    private readonly IpCreatingActionWriter _writer;
    private readonly IIpRulesEngineGateway _gateway;
    private readonly ILogger<IpCreatingActionRaiser> _logger;

    public IpCreatingActionRaiser(
        IGenericEntityService entities,
        CallerRecordAccessProbe probe,
        IpCreatingActionWriter writer,
        IIpRulesEngineGateway gateway,
        ILogger<IpCreatingActionRaiser> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // =====================================================================================
    // The decision (pure)
    // =====================================================================================

    /// <summary>
    /// THE one mapping from a filing type's <c>sprk_creatingactioncode</c> to the right's base-date column (the shared <see cref="IpBaseDateMap"/>, one copy): <see cref="FilingCode"/> to
    /// <c>sprk_filingdate</c>, <see cref="NationalPhaseEntryCode"/> to <c>sprk_nationalphaseentrydate</c>. The code is trimmed first. <c>null</c> for an
    /// empty or unknown code, and for <see cref="NoActionSentinel"/> (no base date; no Action). Used by <see cref="Decide"/> and by the stage change's base-date rule
    /// (<c>IpStageChange</c>), so the date a move out of Planned requires is the date the raise runs from.
    /// </summary>
    internal static string? BaseDateColumnOf(string? actionCode) => IpBaseDateMap.Resolve(actionCode).Column;

    /// <summary>
    /// Whether the right raises its creating Action for <paramref name="trigger"/>: only when the filing type's code is one of the two known
    /// codes and the right's base date for it (<see cref="BaseDateColumnOf"/>) is set. Never <c>sprk_targetfilingdate</c>. The sentinel
    /// <see cref="NoActionSentinel"/> is the one deliberate "no Action" (<see cref="NoActionCode"/>); a null, empty or whitespace code is a missing value
    /// (<see cref="NoCodeCode"/>, fail closed). A CREATED raise is never made for a right in Planned (<see cref="PlannedCode"/>), with no lifecycle
    /// yet (<see cref="NoLifecycleCode"/>) or already Closed (<see cref="ClosedCode"/>): the first two wait for CONFIRMED. Pure.
    /// </summary>
    internal static IpRaiseDecision Decide(IpRightRaiseFacts right, string? actionCode, IpCreatingTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(right);
        if (string.IsNullOrWhiteSpace(actionCode))
            return new IpRaiseDecision(null, null, NoCodeCode);
        if (string.Equals(actionCode.Trim(), NoActionSentinel, StringComparison.Ordinal))
            return new IpRaiseDecision(null, null, NoActionCode);

        var column = BaseDateColumnOf(actionCode);
        if (column is null)
            return new IpRaiseDecision(null, null, UnknownCodeCode);

        if (trigger == IpCreatingTrigger.Created)
        {
            if (right.Lifecycle is null)
                return new IpRaiseDecision(null, null, NoLifecycleCode);
            if (right.Lifecycle == IpFilingTypeReader.PlannedLifecycle)
                return new IpRaiseDecision(null, null, PlannedCode);
            if (right.Lifecycle == IpStatusRules.ClosedLifecycle)
                return new IpRaiseDecision(null, null, ClosedCode);
        }

        var baseDate = BaseDateIn(right, column);
        return baseDate is null
            ? new IpRaiseDecision(null, null, NoBaseDateCode)
            : new IpRaiseDecision(trigger, baseDate, RaiseCode);
    }

    private static DateOnly? BaseDateIn(IpRightRaiseFacts right, string column) =>
        column == FilingDateColumn ? right.FilingDate : right.NationalPhaseEntryDate;

    // =====================================================================================
    // The raise
    // =====================================================================================

    /// <summary>After a right was created (its write committed): CREATED. The acting user is the token's; when <paramref name="expectedActingUser"/>
    /// is given (the <c>systemuserid</c> the create authorised) and the token's is another person, nothing is written or raised
    /// (<see cref="CallerMismatchCode"/>). Never throws.</summary>
    internal Task<IpCreatingRaiseResult> AfterCreateAsync(Guid rightId, string? callerToken, Guid? expectedActingUser, CancellationToken ct) =>
        RaiseAsync(rightId, IpCreatingTrigger.Created, actingUserId: null, callerToken, ct, expectedActingUser);

    /// <summary>After a stage change moved a right from Planned, Closed or no stage into an active stage (its write committed): CONFIRMED, with the acting
    /// user's id as the route read it. Never throws.</summary>
    internal Task<IpCreatingRaiseResult> AfterConfirmAsync(Guid rightId, Guid actingUserId, string? callerToken, CancellationToken ct) =>
        RaiseAsync(rightId, IpCreatingTrigger.Confirmed, actingUserId, callerToken, ct);

    private async Task<IpCreatingRaiseResult> RaiseAsync(
        Guid rightId, IpCreatingTrigger trigger, Guid? actingUserId, string? callerToken, CancellationToken ct, Guid? expectedActingUser = null)
    {
        try
        {
            // 0. The right, reloaded from the server, and the decision.
            var right = await ReadRightAsync(rightId, ct).ConfigureAwait(false);
            if (right is null)
                return Done(rightId, NotAuthorizedCode, warn: true); // an unknown right looks like a denied one
            var code = right.FilingTypeId is { } filingType ? await ReadCodeAsync(filingType, ct).ConfigureAwait(false) : null;
            var decision = Decide(right, code, trigger);
            if (!decision.Raises)
            {
                // Expected quiet outcomes (NONE, Planned / no lifecycle / Closed at create) are Information; the rest are not (uac-r2 pass 1 F3).
                // no_base_date is a Warning for both triggers: past the Planned and no-lifecycle checks it means an active right that is never docketed.
                // A null or empty code (no_code) is a Warning too: it is a missing value, not the exemption.
                var quiet = decision.Code is NoActionCode or PlannedCode or NoLifecycleCode or ClosedCode;
                return Done(rightId, decision.Code, warn: !quiet);
            }

            // 1. AppendTo on the right, as the acting user; then who that user is (the route's answer, else the token's). Denied, unknown or
            //    unnamed: one code, nothing written.
            var rights = await _probe.GetCallerRightsForAuthorizationGateAsync(callerToken, RightEntitySet, rightId, ct).ConfigureAwait(false);
            if (!rights.HasFlag(AccessRights.AppendTo))
                return Done(rightId, NotAuthorizedCode, warn: true);
            var actingUser = actingUserId is { } given && given != Guid.Empty
                ? given
                : await _probe.GetCallerSystemUserIdAsync(callerToken, ct).ConfigureAwait(false) ?? Guid.Empty;
            if (actingUser == Guid.Empty)
                return Done(rightId, NotAuthorizedCode, warn: true);
            // uac-r2 (3a): the token's person must be the one the create authorised.
            if (expectedActingUser is { } expected && expected != actingUser)
                return Done(rightId, CallerMismatchCode, warn: true);

            // 2. The Action, app-only, once per right. An Action this writer already wrote for the right (either trigger's) is not written again.
            var written = await _writer.WriteAsync(
                new IpCreatingActionSpec(rightId, decision.Trigger!.Value, code!.Trim(), decision.BaseDate!.Value), ct).ConfigureAwait(false);
            if (written.Outcome is not (IpCreatingActionWriteOutcome.Created or IpCreatingActionWriteOutcome.AlreadyRaised))
                return Done(rightId, written.Code, written.ActionId, warn: true);

            // 2b. The right's date may have changed since step 0, by a change that found no Action to keep in step: the new Action follows it.
            if (written.Outcome == IpCreatingActionWriteOutcome.Created)
                await FollowBaseDateAsync(rightId, written.ActionId, BaseDateColumnOf(code)!, decision.BaseDate!.Value, ct).ConfigureAwait(false);

            // 3. The engine, with the acting user's id, for the Action written now OR the one already there: the engine is idempotent per Action,
            //    so a delivery that finds the Action still reaches it (a transient Unavailable is retried by the next trigger). A failure never
            //    reaches the right's result.
            IpRaiseOutcome raised;
            try
            {
                raised = await _gateway.RaiseCreatingActionAsync(written.ActionId, rightId, right.FamilyId, written.Trigger, actingUser, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | ActionId: {ActionId} | Code: {Code} | Fault: {Fault}",
                    rightId, written.ActionId, RaiseFailedCode, ex.GetType().Name);
                return new IpCreatingRaiseResult(RaiseFailedCode, written.ActionId);
            }

            if (raised.Kind is IpRaiseOutcomeKind.Refused or IpRaiseOutcomeKind.Unavailable)
            {
                _logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | ActionId: {ActionId} | Trigger: {Trigger} | Outcome: {Outcome}",
                    rightId, written.ActionId, written.Trigger, raised.Code);
            }
            else
            {
                _logger.LogInformation("[IP-ENGINE] creating action raised | RightId: {RightId} | ActionId: {ActionId} | Trigger: {Trigger} | Outcome: {Outcome}",
                    rightId, written.ActionId, written.Trigger, raised.Code);
            }

            return new IpCreatingRaiseResult(raised.Code, written.ActionId, raised);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | Code: {Code} | Fault: {Fault}",
                rightId, FaultCode, ex.GetType().Name);
            return new IpCreatingRaiseResult(FaultCode);
        }
    }

    /// <summary>
    /// The right's date in <paramref name="column"/> read again after its Action was created with <paramref name="written"/>. Another date is set on the Action
    /// (<see cref="IpCreatingActionWriter.FollowBaseDateAsync"/>); when the Action was changed in between, both are read once more. Nothing here stops the raise.
    /// </summary>
    private async Task FollowBaseDateAsync(Guid rightId, Guid actionId, string column, DateOnly written, CancellationToken ct)
    {
        try
        {
            for (var again = false; ; again = true)
            {
                if (await ReadRightAsync(rightId, ct).ConfigureAwait(false) is not { } right || BaseDateIn(right, column) is not { } date)
                {
                    Log(LogLevel.Warning, BaseDateGoneCode);
                    return;
                }

                if (!again && date == written)
                    return;
                if (await _writer.FollowBaseDateAsync(rightId, actionId, date, ct).ConfigureAwait(false))
                {
                    Log(LogLevel.Information, BaseDateFollowedCode);
                    return;
                }

                if (again)
                {
                    Log(LogLevel.Warning, BaseDateConflictCode);
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log(LogLevel.Warning, BaseDateNotCheckedCode, ex.GetType().Name);
        }

        void Log(LogLevel level, string code, string fault = "none") => _logger.Log(level,
            "[IP-ENGINE] the right's date was read again after its creating action was created | RightId: {RightId} | ActionId: {ActionId} | Code: {Code} | Fault: {Fault}",
            rightId, actionId, code, fault);
    }

    private IpCreatingRaiseResult Done(Guid rightId, string code, Guid? actionId = null, bool warn = false)
    {
        if (warn)
        {
            _logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | ActionId: {ActionId} | Code: {Code}", rightId, actionId, code);
        }
        else
        {
            _logger.LogInformation("[IP-ENGINE] creating action | RightId: {RightId} | ActionId: {ActionId} | Code: {Code}", rightId, actionId, code);
        }

        return new IpCreatingRaiseResult(code, actionId);
    }

    private async Task<IpRightRaiseFacts?> ReadRightAsync(Guid rightId, CancellationToken ct)
    {
        var query = new QueryExpression(RightTable)
        {
            ColumnSet = new ColumnSet(FamilyColumn, FilingTypeColumn, FilingDateColumn, NationalPhaseEntryDateColumn, IpStatusRules.LifecycleColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RightIdColumn, ConditionOperator.Equal, rightId);
        var row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        return row is null
            ? null
            : new IpRightRaiseFacts(
                rightId,
                row.GetAttributeValue<EntityReference>(FamilyColumn)?.Id,
                row.GetAttributeValue<EntityReference>(FilingTypeColumn)?.Id,
                DateOf(row, FilingDateColumn),
                DateOf(row, NationalPhaseEntryDateColumn),
                IpFilingTypeReader.NumberOf(row, IpStatusRules.LifecycleColumn));
    }

    private async Task<string?> ReadCodeAsync(Guid filingTypeId, CancellationToken ct)
    {
        var query = new QueryExpression(FilingTypeTable) { ColumnSet = new ColumnSet(CreatingActionCodeColumn), TopCount = 1 };
        query.Criteria.AddCondition(FilingTypeIdColumn, ConditionOperator.Equal, filingTypeId);
        var row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        return row?.GetAttributeValue<string>(CreatingActionCodeColumn);
    }

    private static DateOnly? DateOf(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } value ? DateOnly.FromDateTime(value) : null;

    // =====================================================================================
    // The hooks: after a successful write; they never throw and never change the response
    // =====================================================================================

    /// <summary>
    /// After <c>RecordCreationService.CreateAsync</c> created a caller's right <paramref name="id"/> (its write committed): every create path
    /// (the child-record route, the one-member family's right, the chat create tool, the family wizard's members). <paramref name="httpContext"/>
    /// is the request the create ran in: the raiser is resolved from its services INSIDE the try (lazily, so no DI cycle with the create
    /// service) and the acting user is its bearer token's. No request, no raiser or any other table: nothing.
    /// uac-r2 (3a): <paramref name="caller"/> is the caller the create authorised. The request must be that person: its user's object id equals
    /// the create's when the create carried one; otherwise the token's <c>systemuserid</c> must equal the create's (checked by the raiser). Any
    /// other request, or a caller with neither id, raises nothing and logs <see cref="CallerMismatchCode"/> at Warning (ids only).
    /// uac-r2 (3b): no request at all for a right created in an active stage logs <see cref="NoRequestCode"/> at Warning (ids only).
    /// </summary>
    internal static async Task AfterCreateHookAsync(HttpContext? httpContext, string entity, Guid id, IpCreatedRaiseCaller caller, ILogger logger)
    {
        if (!string.Equals(entity, RightTable, StringComparison.OrdinalIgnoreCase))
            return;
        if (httpContext is null)
        {
            // uac-r2 (3b): no silent miss. A right created in Planned, Closed or with no stage raises nothing at create anyway.
            if (caller?.ActiveAtCreate == true)
                logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | Code: {Code}", id, NoRequestCode);
            return;
        }

        try
        {
            var expected = caller?.SystemUserId;
            if (caller?.ObjectId is { } oid)
            {
                if (CallerResolution.ResolveObjectIdGuid(httpContext.User) != oid)
                {
                    CallerMismatch(logger, id);
                    return;
                }

                expected = null; // the request's person is the create's: its token's systemuserid is not compared again
            }
            else if (expected is null)
            {
                CallerMismatch(logger, id);
                return;
            }

            if (httpContext.RequestServices?.GetService<IpCreatingActionRaiser>() is { } raiser)
                _ = await raiser.AfterCreateAsync(id, TokenHelper.ExtractBearerTokenOrNull(httpContext), expected, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Faulted(logger, id, ex);
        }
    }

    /// <summary>
    /// After <c>PATCH /api/ip/rights/{id}/stage</c> committed a move of right <paramref name="id"/> from Planned, Closed or no stage into an active stage
    /// (<c>IpStageChange.ApplyAsync</c> decides that), or <c>PATCH /api/ip/sprk_ipright/{id}/key-fields</c> a filing type change that calls for an Action
    /// (<c>IpKeyFieldChange.ApplyAsync</c> decides that). <paramref name="actingUserId"/> is the route's answer, or <see cref="Guid.Empty"/> when it
    /// did not ask (then <c>WhoAmI</c> on the caller's client <paramref name="user"/>). <paramref name="resolveRaiser"/> is called INSIDE the
    /// try, as the create hook resolves its raiser, so a fault building the raiser is logged with a code and the move still answers. No raiser
    /// wired (null, or it answers null): nothing. What came of the raise, for a caller that speaks of it; <c>null</c> when none was tried or the hook faulted.
    /// A <c>WhoAmI</c> without an answer (<see cref="IpCallerQuestions"/>) is <see cref="FaultCode"/> with <see cref="IpCreatingRaiseResult.CallerNotAnswered"/>,
    /// never <see cref="NotAuthorizedCode"/>.
    /// </summary>
    internal static async Task<IpCreatingRaiseResult?> AfterStageMoveHookAsync(
        Func<IpCreatingActionRaiser?>? resolveRaiser, Guid id, Guid actingUserId, IDataverseUserClient user, string? callerToken, ILogger logger)
    {
        if (resolveRaiser is null)
            return null;
        try
        {
            if (resolveRaiser() is not { } raiser)
                return null;
            if (actingUserId == Guid.Empty)
            {
                var asked = new IpCallerQuestions(user);
                (Guid SystemUserId, DataverseUserResponse? Failure) me;
                try
                {
                    me = await CallerWriteAuthorization.WhoAmIAsync(asked, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Faulted(logger, id, ex);
                    return new IpCreatingRaiseResult(FaultCode, CallerNotAnswered: true);
                }

                if (me.Failure is not null || me.SystemUserId == Guid.Empty)
                {
                    var code = asked.OneWasNotAnswered ? FaultCode : NotAuthorizedCode;
                    logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | Code: {Code}", id, code);
                    return new IpCreatingRaiseResult(code, CallerNotAnswered: asked.OneWasNotAnswered);
                }

                actingUserId = me.SystemUserId;
            }

            return await raiser.AfterConfirmAsync(id, actingUserId, callerToken, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Faulted(logger, id, ex);
            return null;
        }
    }

    private static void CallerMismatch(ILogger logger, Guid id) =>
        logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | Code: {Code}", id, CallerMismatchCode);

    private static void Faulted(ILogger logger, Guid id, Exception ex) =>
        logger.LogWarning("[IP-ENGINE] creating action hook faulted | RightId: {RightId} | Code: {Code} | Fault: {Fault}",
            id, FaultCode, ex.GetType().Name);
}
