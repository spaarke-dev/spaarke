using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>A right as the raise decides on it, read by the server (app-only), never from a payload.</summary>
internal sealed record IpRightRaiseFacts(
    Guid RightId, Guid? FamilyId, Guid? FilingTypeId, DateOnly? FilingDate, DateOnly? NationalPhaseEntryDate);

/// <summary>Whether to raise, with which trigger and base date, and the reason code (ids and codes only).</summary>
internal sealed record IpRaiseDecision(IpCreatingTrigger? Trigger, DateOnly? BaseDate, string Code)
{
    internal bool Raises => Trigger is not null && BaseDate is not null;
}

/// <summary>What one raise came to: its code, the Action id when one was named, and the gateway's answer when it was asked.</summary>
internal sealed record IpCreatingRaiseResult(string Code, Guid? ActionId = null, IpRaiseOutcome? Raise = null);

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; owner decision B, 2026-12-16; uac-r2 ruling 1, 2026-12-16): raises a right's creating Action in the
/// request, AFTER the right's write committed. Called only from two hooks: the child-record create of a <c>sprk_ipright</c>
/// (<see cref="AfterCreateHookAsync"/>, CREATED) and the stage change that moves a right out of Planned into an active stage
/// (<see cref="AfterStageMoveHookAsync"/> from <c>IpStageChange.ApplyAsync</c>, CONFIRMED; contract §2.1 "Planned → Pending"). Pinned by
/// <c>IpCreatingActionWriterGuardTests</c>.
/// </summary>
/// <remarks>
/// <para><b>Order (uac-r2 ruling 1a).</b> (0) Reload the right app-only and decide (<see cref="Decide"/>): the trigger the hook names, only when the
/// filing type's code names a base date and that date is set; nothing for a right with only <c>sprk_targetfilingdate</c>, or an empty code
/// (EP-PAT-UP). A migration import never reaches this type: onboarding's import job writes rights in its own host, not
/// through the child-record routes, and the landing columns are never read on the user path (task 029d, <c>IpLandingColumnGuardTests</c>). (1) AppendTo on the right AS THE ACTING USER
/// (<see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync"/>, which takes the same time for an unknown and a denied
/// record): a denied or unknown right fails closed, writes nothing, and both log the one code <see cref="NotAuthorizedCode"/>.
/// (2) The Action, through <see cref="IpCreatingActionWriter"/> (app-only, deterministic id). (3) <see cref="IIpRulesEngineGateway"/> with the
/// acting user's id, only for an Action written now: a duplicate delivery or a second move out of Planned finds the writer's Action and raises
/// nothing.</para>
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
    internal const string CreatingActionCodeColumn = "sprk_creatingactioncode";
    internal const string FilingDateColumn = "sprk_filingdate";
    internal const string NationalPhaseEntryDateColumn = "sprk_nationalphaseentrydate";
    internal const string FilingTypeColumn = "sprk_filingtypeid";
    internal const string FamilyColumn = IpFamilyInvariant.FamilyColumn;
    private const string RightIdColumn = "sprk_iprightid";

    /// <summary>The creating Action code whose base date is the filing date.</summary>
    internal const string FilingCode = "ASSET.FILING.RECORDED";

    /// <summary>The creating Action code whose base date is the national (or regional) phase entry date.</summary>
    internal const string NationalPhaseEntryCode = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";

    internal const string RaiseCode = "ip_creating_action.raise";
    internal const string NoCodeCode = "ip_creating_action.no_code";
    internal const string UnknownCodeCode = "ip_creating_action.unknown_code";
    internal const string NoBaseDateCode = "ip_creating_action.no_base_date";
    internal const string NotAuthorizedCode = "ip_creating_action.not_authorized";
    internal const string RaiseFailedCode = "ip_creating_action.raise_failed";
    internal const string FaultCode = "ip_creating_action.fault";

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
    /// Whether the right raises its creating Action for <paramref name="trigger"/>: only when the filing type's code is one of the two known
    /// codes and the right's base date for it (filing date, or national phase entry date) is set. Never <c>sprk_targetfilingdate</c>. Pure.
    /// </summary>
    internal static IpRaiseDecision Decide(IpRightRaiseFacts right, string? actionCode, IpCreatingTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(right);
        if (string.IsNullOrWhiteSpace(actionCode))
            return new IpRaiseDecision(null, null, NoCodeCode);

        DateOnly? baseDate;
        switch (actionCode.Trim())
        {
            case FilingCode:
                baseDate = right.FilingDate;
                break;
            case NationalPhaseEntryCode:
                baseDate = right.NationalPhaseEntryDate;
                break;
            default:
                return new IpRaiseDecision(null, null, UnknownCodeCode);
        }

        return baseDate is null
            ? new IpRaiseDecision(null, null, NoBaseDateCode)
            : new IpRaiseDecision(trigger, baseDate, RaiseCode);
    }

    // =====================================================================================
    // The raise
    // =====================================================================================

    /// <summary>After a right was created (its write committed): CREATED. The acting user is the token's. Never throws.</summary>
    internal Task<IpCreatingRaiseResult> AfterCreateAsync(Guid rightId, string? callerToken, CancellationToken ct) =>
        RaiseAsync(rightId, IpCreatingTrigger.Created, actingUserId: null, callerToken, ct);

    /// <summary>After a stage change moved a right out of Planned into an active stage (its write committed): CONFIRMED, with the acting
    /// user's id as the route read it. Never throws.</summary>
    internal Task<IpCreatingRaiseResult> AfterConfirmAsync(Guid rightId, Guid actingUserId, string? callerToken, CancellationToken ct) =>
        RaiseAsync(rightId, IpCreatingTrigger.Confirmed, actingUserId, callerToken, ct);

    private async Task<IpCreatingRaiseResult> RaiseAsync(
        Guid rightId, IpCreatingTrigger trigger, Guid? actingUserId, string? callerToken, CancellationToken ct)
    {
        try
        {
            // 0. The right, reloaded from the server, and the decision.
            var right = await ReadRightAsync(rightId, ct).ConfigureAwait(false);
            if (right is null)
                return Done(rightId, NotAuthorizedCode); // an unknown right looks like a denied one
            var code = right.FilingTypeId is { } filingType ? await ReadCodeAsync(filingType, ct).ConfigureAwait(false) : null;
            var decision = Decide(right, code, trigger);
            if (!decision.Raises)
                return Done(rightId, decision.Code);

            // 1. AppendTo on the right, as the acting user; then who that user is (the route's answer, else the token's). Denied, unknown or
            //    unnamed: one code, nothing written.
            var rights = await _probe.GetCallerRightsForAuthorizationGateAsync(callerToken, RightEntitySet, rightId, ct).ConfigureAwait(false);
            if (!rights.HasFlag(AccessRights.AppendTo))
                return Done(rightId, NotAuthorizedCode);
            var actingUser = actingUserId is { } given && given != Guid.Empty
                ? given
                : await _probe.GetCallerSystemUserIdAsync(callerToken, ct).ConfigureAwait(false) ?? Guid.Empty;
            if (actingUser == Guid.Empty)
                return Done(rightId, NotAuthorizedCode);

            // 2. The Action, app-only, once.
            var written = await _writer.WriteAsync(
                new IpCreatingActionSpec(rightId, decision.Trigger!.Value, code!.Trim(), decision.BaseDate!.Value), ct).ConfigureAwait(false);
            if (written.Outcome != IpCreatingActionWriteOutcome.Created)
                return Done(rightId, written.Code, written.ActionId);

            // 3. The engine, with the acting user's id. A failure never reaches the right's result.
            IpRaiseOutcome raised;
            try
            {
                raised = await _gateway.RaiseCreatingActionAsync(written.ActionId, rightId, right.FamilyId, decision.Trigger.Value, actingUser, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[IP-ENGINE] creating action raise failed | RightId: {RightId} | ActionId: {ActionId} | Code: {Code} | Fault: {Fault}",
                    rightId, written.ActionId, RaiseFailedCode, ex.GetType().Name);
                return new IpCreatingRaiseResult(RaiseFailedCode, written.ActionId);
            }

            _logger.LogInformation("[IP-ENGINE] creating action raised | RightId: {RightId} | ActionId: {ActionId} | Trigger: {Trigger} | Outcome: {Outcome}",
                rightId, written.ActionId, decision.Trigger.Value, raised.Code);
            return new IpCreatingRaiseResult(raised.Code, written.ActionId, raised);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | Code: {Code} | Fault: {Fault}",
                rightId, FaultCode, ex.GetType().Name);
            return new IpCreatingRaiseResult(FaultCode);
        }
    }

    private IpCreatingRaiseResult Done(Guid rightId, string code, Guid? actionId = null)
    {
        _logger.LogInformation("[IP-ENGINE] creating action | RightId: {RightId} | ActionId: {ActionId} | Code: {Code}", rightId, actionId, code);
        return new IpCreatingRaiseResult(code, actionId);
    }

    private async Task<IpRightRaiseFacts?> ReadRightAsync(Guid rightId, CancellationToken ct)
    {
        var query = new QueryExpression(RightTable)
        {
            ColumnSet = new ColumnSet(FamilyColumn, FilingTypeColumn, FilingDateColumn, NationalPhaseEntryDateColumn),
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
                DateOf(row, NationalPhaseEntryDateColumn));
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

    /// <summary>After <c>POST /api/v1/child-records/sprk_ipright</c> created right <paramref name="id"/>. Any other table: nothing.</summary>
    internal static async Task AfterCreateHookAsync(HttpContext httpContext, string entity, Guid id, ILogger logger)
    {
        if (!string.Equals(entity, RightTable, StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            if (httpContext.RequestServices?.GetService<IpCreatingActionRaiser>() is { } raiser)
                _ = await raiser.AfterCreateAsync(id, TokenHelper.ExtractBearerTokenOrNull(httpContext), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Faulted(logger, id, ex);
        }
    }

    /// <summary>
    /// After <c>PATCH /api/ip/rights/{id}/stage</c> committed a move of right <paramref name="id"/> out of Planned into an active stage
    /// (<c>IpStageChange.ApplyAsync</c> decides that). <paramref name="actingUserId"/> is the route's answer, or <see cref="Guid.Empty"/> when it
    /// did not ask (then <c>WhoAmI</c> on the caller's client <paramref name="user"/>). No raiser wired: nothing.
    /// </summary>
    internal static async Task AfterStageMoveHookAsync(
        IpCreatingActionRaiser? raiser, Guid id, Guid actingUserId, IDataverseUserClient user, string? callerToken, ILogger logger)
    {
        if (raiser is null)
            return;
        try
        {
            if (actingUserId == Guid.Empty)
            {
                var me = await CallerWriteAuthorization.WhoAmIAsync(user, CancellationToken.None).ConfigureAwait(false);
                if (me.Failure is not null || me.SystemUserId == Guid.Empty)
                {
                    logger.LogWarning("[IP-ENGINE] creating action not raised | RightId: {RightId} | Code: {Code}", id, NotAuthorizedCode);
                    return;
                }

                actingUserId = me.SystemUserId;
            }

            _ = await raiser.AfterConfirmAsync(id, actingUserId, callerToken, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Faulted(logger, id, ex);
        }
    }

    private static void Faulted(ILogger logger, Guid id, Exception ex) =>
        logger.LogWarning("[IP-ENGINE] creating action hook faulted | RightId: {RightId} | Code: {Code} | Fault: {Fault}",
            id, FaultCode, ex.GetType().Name);
}
