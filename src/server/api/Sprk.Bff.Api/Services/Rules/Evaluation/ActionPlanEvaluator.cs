using System.Globalization;
using Microsoft.Xrm.Sdk;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// Why <see cref="ActionPlanEvaluator"/> did not evaluate an Action, or could not load the release. The per-Action codes are final (the same
/// inputs give the same answer), so a caller may store them as a count; the release codes (<see cref="SettingsUnavailable"/>,
/// <see cref="ReleaseUnavailable"/>, <see cref="ReleaseChanged"/>) are passing and are never stored (uac-r2 pass 1 F1-1).
/// </summary>
internal static class ActionEvaluationCodes
{
    /// <summary>
    /// The right on the Action's intact evaluate run is not the Action's own (<see cref="EvaluateActionJobHandler.ActionRightOfAsync"/>): for a person's Action the
    /// link was changed or cleared after the run, for an engine Action its sealed right is another, or it also has a link and that names another. Or the
    /// Action's intact evaluate runs name different rights. Re-evaluated only through the background path.
    /// </summary>
    internal const string RightLinkMismatch = "rules.recalc.right_link_mismatch";

    /// <summary>The Action has no evaluate run: no right this application recorded for it.</summary>
    internal const string RightNoRun = "rules.recalc.right_no_run";

    /// <summary>
    /// A run row of the Action is not this application's alone (created or last modified by someone else), was marked tampered, or more than
    /// <see cref="RunRecorder.MaxRunsOfAction"/> rows name the Action.
    /// </summary>
    internal const string RightRunUntrusted = "rules.recalc.right_run_untrusted";

    /// <summary>The Action's type code is not the one its trusted evaluate run recorded (a direct edit of a BFF-locked column).</summary>
    internal const string TypeMismatch = "rules.recalc.type_mismatch";

    /// <summary>The Action row does not exist.</summary>
    internal const string ActionNotFound = "rules.recalc.action_not_found";

    /// <summary>The Action has no type code or no base date.</summary>
    internal const string ActionIncomplete = "rules.recalc.action_incomplete";

    /// <summary>The right's facts are not found, not readable by the caller, or of a contract version this build cannot read.</summary>
    internal const string FactsUnavailable = "rules.recalc.facts_unavailable";

    /// <summary>The evaluator itself threw on this Action's inputs (an engine or content defect: the same inputs throw again).</summary>
    internal const string EvaluationFault = "rules.recalc.evaluation_fault";

    /// <summary>Release load: the docketing settings could not be read. Passing: never stored.</summary>
    internal const string SettingsUnavailable = "rules.recalc.settings_unavailable";

    /// <summary>Release load: no release is applied, or it cannot be loaded. Passing: never stored.</summary>
    internal const string ReleaseUnavailable = "rules.recalc.release_unavailable";

    /// <summary>Release load: the release loaded is not the one the caller expected. Passing: never stored.</summary>
    internal const string ReleaseChanged = "rules.recalc.release_changed";

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling B, 2026-12-15): the Action has no trusted evaluate run, only intact runs of the IP member pass
    /// (<see cref="ActionPlanEvaluator.IpMemberPassKey"/>). Those stay untrusted for recalculation until IP 037b's run row is on master
    /// (issue #4340); counted, never evaluated.
    /// </summary>
    internal const string RightRunIpMemberUntrusted = "rules.recalc.right_run_ipmember";

    /// <summary>
    /// Task 411c R3 S4: more than <see cref="EngineOpenBlockReader.MaxRows"/> engine rows carry the Action's right, so its open blocks cannot be
    /// listed whole; the Action is not evaluated (never with no open blocks). Final for the same docket: counted.
    /// </summary>
    internal const string OpenBlocksTooLarge = "rules.recalc.open_blocks_too_large";

    /// <summary>Task 411c R3 S4: the right's open blocks could not be read (a fault). Passing: never stored; the run is retried.</summary>
    internal const string OpenBlocksUnavailable = "rules.recalc.open_blocks_unavailable";

    /// <summary>
    /// uac-r2 IP 062 pass 2 F2: IP's creating Action carries a base date that is not its right's date for its code (a person's edit of
    /// <c>sprk_basedate</c>, or the right's date changed): not evaluated, never on a date the person wrote.
    /// </summary>
    internal const string BaseDateMismatch = "rules.recalc.base_date_mismatch";

    /// <summary>uac-r2 IP 062 pass 2 F2: the right's date could not be read for that check. Passing: never stored; the run is retried.</summary>
    internal const string BaseDateUnavailable = "rules.recalc.base_date_unavailable";

    /// <summary>
    /// Task 500b: the Action a person confirmed as a docket candidate has another type, date or right now, or its candidate is gone or no person's confirmation:
    /// not evaluated until it is put back.
    /// </summary>
    internal const string CandidateMismatch = "rules.recalc.candidate_mismatch";

    /// <summary>Task 500b: the candidate of such an Action could not be read for that comparison. Passing: never stored; the run is retried.</summary>
    internal const string CandidateUnavailable = "rules.recalc.candidate_unavailable";

    /// <summary>The per-Action codes a caller may store as a count.</summary>
    internal static readonly IReadOnlyList<string> Final =
        [RightNoRun, RightRunUntrusted, TypeMismatch, ActionNotFound, ActionIncomplete, FactsUnavailable, EvaluationFault,
            RightRunIpMemberUntrusted, OpenBlocksTooLarge, BaseDateMismatch, CandidateMismatch,
            .. EvaluateActionJobHandler.RightNotToldReasons.Keys]; // tasks 405h, 405ad: an engine Action whose right cannot be told; RightLinkMismatch is one of them

    internal static readonly IReadOnlyList<string> All =
        [.. Final, SettingsUnavailable, ReleaseUnavailable, ReleaseChanged, OpenBlocksUnavailable, BaseDateUnavailable, CandidateUnavailable,
            ExecutorCodes.RenewalInputsUnavailable, // task 405n: what the plan's renewal parts were made from cannot be read now
            EvaluateActionJobHandler.FamilyUnreadableCode]; // task 405ag: the right's family cannot be read now
}

/// <summary>
/// The right an Action is about, as <see cref="ActionPlanEvaluator.TrustedRightAsync"/> derives it: the right, family, as-of and Action type
/// code of the Action's one trusted evaluate run, or the code saying why there is none. Exactly one of <see cref="RightId"/> and
/// <see cref="Code"/> is set. <see cref="EvaluatedAt"/> is when that run evaluated (task 411c R3 S4: the blocks created after it are not the
/// Action's open blocks); null when the run's instant does not parse. <see cref="FamilyId"/> is what the run recorded, and decides nothing: the right's
/// family is the one in its facts (task 405ag).
/// </summary>
internal sealed record ActionTrustedRight(Guid? RightId, Guid? FamilyId, LocalDate? AsOf, string? TypeCode, string? Code, Instant? EvaluatedAt = null)
{
    public static ActionTrustedRight None(string code) => new(null, null, null, null, code);
}

/// <summary>
/// The plan of one Action, the release it was evaluated under and the right of the Action's trusted evaluate run (<see cref="RightId"/>; task 411c
/// S2: recalculation compares each Task's own engine right with it), or the final code saying why it was not evaluated.
/// </summary>
internal sealed record ActionPlanEvaluation(OutcomePlan? Plan, string? ReleaseId, string? Code, Guid? RightId = null)
{
    /// <summary>
    /// Task 405n: what the plan's renewal parts were made from. Null: the plan has none, or (only while the renewal switch is off) they could not be read.
    /// </summary>
    public ActionRenewalInputs? Renewal { get; init; }

    public static ActionPlanEvaluation Evaluated(OutcomePlan plan, string releaseId, Guid rightId) => new(plan, releaseId, null, rightId);

    public static ActionPlanEvaluation Unevaluated(string code) => new(null, null, code);
}

/// <summary>The applied release's compiled index, loaded once for many evaluations, or the passing code saying why it could not be.</summary>
internal sealed record ActionReleaseLoad(CompiledRuleIndex? Index, string? Code)
{
    public string? ReleaseId => Index?.Content.ReleaseId;
}

/// <summary>
/// The one shared "read the Action, derive its right from its intact evaluate run, evaluate it against the release" (spaarke-rules-engine-r1
/// task 413a-4; uac-r2 2026-12-12 ruling (b), permanent for recalculation). Recalculation (<c>RecalculationJobHandler</c>) evaluates through
/// it; the interactive commit (task 408) may adopt it through <see cref="CheckRightAsync"/>, which has
/// the shape of its <see cref="ActionRightSource"/> seam. It is not wired to it here (a close and a confirm have their own source, task 408b B1): 408's production source stays
/// <see cref="InteractiveRulesService.NoActionRightSource"/> (the ruling does not cover the commit). Writes nothing.
/// </summary>
/// <remarks>
/// <para><b>The trusted right (ruling (b)).</b> Only the right recorded on the Action's own intact <c>rules.evaluate</c> run is trusted: a run
/// of pass <see cref="EvaluateActionJobHandler.DefaultPassKey"/> that this application alone created and last modified, not marked tampered,
/// whose identity is the Action's (<see cref="RunRecorder.IsTrustedRunOf"/>). The Action's own right only has to agree with it, and is read by the one rule
/// for that (<see cref="EvaluateActionJobHandler.ActionRightOfAsync"/>; task 405ad): the sealed right of an engine Action, never its
/// <c>sprk_regardingipright</c>, and the <c>sprk_regardingipright</c> of any other, which alone is never trusted: a person can write it. A trusted run whose
/// right is not that one, two trusted runs naming different rights, or an engine Action that also has a link to another right, is
/// <see cref="ActionEvaluationCodes.RightLinkMismatch"/>, and the Action is not evaluated. An engine Action with no right of its own has
/// a code of its own (<see cref="EvaluateActionJobHandler.RightNotToldReasons"/>). The
/// Action's type code must also be the one the run recorded (<see cref="ActionEvaluationCodes.TypeMismatch"/>). Nothing is written; the
/// Action is evaluated again only through the background path (a new evaluate run), which this class never starts.</para>
/// <para><b>Fail closed.</b> Any run row of the Action that is not this application's alone (<see cref="StoredRun.IsIntact"/> false, an
/// unreadable state, a state naming another Action, or a run marked tampered), of ANY pass, makes the Action
/// <see cref="ActionEvaluationCodes.RightRunUntrusted"/>, even when another run is trusted: a run whose content a person changed may have
/// been the Action's real right. Intact runs of another pass (the interactive commit's <c>interactive</c>, a docket build's) are not the
/// Action's evaluate run and are not read for its right: the interactive run's right came from a request.</para>
/// <para><b>Finding the runs.</b> A run row has no lookup to its Action, so the runs are found by the Action id that begins their payload
/// (<see cref="RunRecorder.FindRunsOfActionAsync"/>); each row found is then judged on its own stamps and result as above. A Task's
/// <c>sprk_runid</c> is not used: it names the last run that wrote the Task (a close, a held-change accept), not the one that created it.
/// Known limits (notes/task-413a-4-wiring.md): a person who rewrites a genuine run's payload hides that run from this search (the row is no
/// longer intact, but it is not found either); and the payload is a large text column, so the search is not indexed.</para>
/// <para><b>Evaluation.</b> As the evaluate job does it: the Action's type code and base date (read app-only), the facts of the trusted right
/// and family through the caller's resolver as the caller's identity, the release index the caller loaded once
/// (<see cref="LoadReleaseAsync"/>), every rule in, as of the trusted run's own as-of (so the comparison isolates the release change from
/// the passage of time). The caller supplies the fact resolver and caller: only a job may build the background caller
/// (<c>RulesBackgroundFactCallerTests</c>), and a resolver that cannot be built here is the caller's configuration fault, not this class's.</para>
/// <para><b>Passing versus final.</b> A read that throws (Dataverse, the facts, the file store) propagates: the caller retries and stores
/// nothing. Only final answers come back as codes (<see cref="ActionEvaluationCodes.Final"/>).</para>
/// <para><b>Renewal parts (task 405n).</b> What they were made from is recorded with the plan, as the evaluate job does, for the comparison before each
/// renewal date is written. Not known now is a passing code while the renewal switch is on.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>EvaluateActionJobHandler</c> (evaluates for a right a job
/// names, records a run, executes) and <c>InteractiveRulesService</c> (evaluates for the right a request names; its right seam answers
/// Unavailable). (2) Extension: neither derives the right from the server's own record, and both are tied to their run recording and
/// execution; this is the one piece the coordinator asked to be shared instead of a third copy. (3) Cost of doing nothing: recalculation
/// cannot evaluate any Action, so every change set is all errors (FR-04).</para>
/// </remarks>
internal sealed class ActionPlanEvaluator
{
    /// <summary>The pass of the Action's own evaluate run: the only run whose right is trusted.</summary>
    internal const string TrustedPassKey = EvaluateActionJobHandler.DefaultPassKey;

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling B): the pass key of the IP member evaluation runs (IP 037b). Not trusted for recalculation until that
    /// project's run row is on master (issue #4340): an Action with only such runs is counted as
    /// <see cref="ActionEvaluationCodes.RightRunIpMemberUntrusted"/>, never evaluated.
    /// </summary>
    internal const string IpMemberPassKey = "ipmember";

    /// <summary>The check's own list (task 405h), which holds the Action's type code, base date and right link.</summary>
    private static readonly string[] ActionColumns = EngineRowSeal.ReadColumns;

    private readonly IGenericEntityService _entities;
    private readonly RunRecorder _runs;
    private readonly RuleStore _store;
    private readonly TimeProvider _time;
    private readonly RenewalInputsReader _renewals;
    private readonly ILogger<ActionPlanEvaluator> _logger;
    private readonly DocketingRunSettingsLoader? _settings;
    private readonly EngineOpenBlockReader _openBlocks;

    public ActionPlanEvaluator(
        IGenericEntityService entities,
        RunRecorder runs,
        RuleStore store,
        TimeProvider time,
        RenewalInputsReader renewals,
        ILogger<ActionPlanEvaluator> logger,
        DocketingRunSettingsLoader? settings = null,
        EngineOpenBlockReader? openBlocks = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _renewals = renewals ?? throw new ArgumentNullException(nameof(renewals));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _settings = settings;

        // Task 411c R3 S4: the registered reader; otherwise the same reader over the same app-only service (never "no open blocks").
        _openBlocks = openBlocks ?? new EngineOpenBlockReader(entities, Microsoft.Extensions.Logging.Abstractions.NullLogger<EngineOpenBlockReader>.Instance);
    }

    /// <summary>
    /// The right of <paramref name="actionId"/>, derived from its intact evaluate run and checked against its current link (see the class
    /// remarks). Reads app-only; writes nothing. A read that throws propagates.
    /// </summary>
    public async Task<ActionTrustedRight> TrustedRightAsync(Guid actionId, CancellationToken ct)
    {
        var action = await ReadActionAsync(actionId, ct).ConfigureAwait(false);
        return action is null
            ? ActionTrustedRight.None(ActionEvaluationCodes.ActionNotFound)
            : await TrustedRightOfAsync(actionId, action, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The <see cref="ActionRightSource"/> answer from the trusted right: <see cref="ActionRightCheck.Matches"/> when it is
    /// <paramref name="requestedRightId"/>, <see cref="ActionRightCheck.Mismatch"/> when it is another right, and
    /// <see cref="ActionRightCheck.Unavailable"/> when there is no trusted right. Offered to the interactive commit (408); not wired to it here.
    /// It reads app-only: an adopter checks the caller's read on the Action first (K4).
    /// </summary>
    public async Task<ActionRightCheck> CheckRightAsync(Guid actionId, Guid requestedRightId, CancellationToken ct)
    {
        var trusted = await TrustedRightAsync(actionId, ct).ConfigureAwait(false);
        return trusted.RightId is not { } right
            ? ActionRightCheck.Unavailable
            : right == requestedRightId ? ActionRightCheck.Matches : ActionRightCheck.Mismatch;
    }

    /// <summary>
    /// The applied release's compiled index under the settings version in force (as the evaluate job loads it), loaded once for a batch of
    /// evaluations. Settings that cannot be read, or a release that is not loadable, answer a passing code; a store fault propagates.
    /// </summary>
    public async Task<ActionReleaseLoad> LoadReleaseAsync(CancellationToken ct)
    {
        if (await SettingsVersionAsync(ct).ConfigureAwait(false) is not { } settingsVersion)
            return new ActionReleaseLoad(null, ActionEvaluationCodes.SettingsUnavailable);

        var load = await _store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, settingsVersion, ct).ConfigureAwait(false);
        return load.State == RuleStoreLoadState.Loaded && load.Index is { } index
            ? new ActionReleaseLoad(index, null)
            : new ActionReleaseLoad(null, ActionEvaluationCodes.ReleaseUnavailable);
    }

    /// <summary>
    /// The plan of <paramref name="actionId"/> for its trusted right under <paramref name="release"/>, its facts read through
    /// <paramref name="facts"/> as <paramref name="caller"/>. An Action it cannot evaluate is answered with a final code
    /// (<see cref="ActionEvaluationCodes.Final"/>); a read that throws propagates (the caller retries and stores nothing). Writes nothing.
    /// <paramref name="candidates"/> reads the docket candidate of an Action that is one's (task 500b); a batch hands over what it read for all of its Actions.
    /// </summary>
    public async Task<ActionPlanEvaluation> EvaluateAsync(
        Guid actionId, IFactResolver facts, FactCaller caller, CompiledRuleIndex release, CancellationToken ct, CandidateReader? candidates = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(release);

        // 1. The Action and its trusted right.
        var action = await ReadActionAsync(actionId, ct).ConfigureAwait(false);
        if (action is null)
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.ActionNotFound);

        var trusted = await TrustedRightOfAsync(actionId, action, ct).ConfigureAwait(false);
        if (trusted is not { RightId: { } right, AsOf: { } asOf })
            return ActionPlanEvaluation.Unevaluated(trusted.Code ?? ActionEvaluationCodes.RightNoRun);

        var typeCode = action.GetAttributeValue<string>("sprk_eventtypecode")?.Trim();

        // A date-only column: its calendar date as stored, never converted through a time zone.
        var baseDate = action.GetAttributeValue<DateTime?>("sprk_basedate") is { } d ? new LocalDate(d.Year, d.Month, d.Day) : (LocalDate?)null;
        if (string.IsNullOrWhiteSpace(typeCode) || baseDate is not { } base0)
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.ActionIncomplete);

        // uac-r2 pass 1 F1-2: the type code is a BFF-locked column a direct edit can still change; it must be the one the run evaluated.
        if (!string.Equals(typeCode, trusted.TypeCode?.Trim(), StringComparison.Ordinal))
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.TypeMismatch);

        // 1b. uac-r2 IP 062 pass 2 F2: IP's creating Action (scoped by identity, review F1) is evaluated only on its right's filing type's
        //     creating code and the right's own date (people can edit both columns). A fault is passing (retried, nothing stored), as for the
        //     open blocks below. A confirmed docket candidate's Action is compared with its candidate instead (task 500b).
        var baseDateCheck = await IpActionEntry.CheckBaseDateAsync(
            _entities, actionId, null, typeCode, right, base0, ct, candidates: candidates ?? CandidateActionCheck.ReaderOver(_entities, _logger)).ConfigureAwait(false);
        if (baseDateCheck.Candidate is { } verdict)
        {
            // A mismatch is counted by its code only: whether the Action is secure has not been asked yet.
            if (verdict != CandidateActionVerdict.Unavailable)
                return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.CandidateMismatch);
            _logger.LogWarning("[RULES-RIGHT] Action {ActionId}: its candidate could not be read ({ExceptionType}, {Code}).",
                actionId, baseDateCheck.FaultType, ActionEvaluationCodes.CandidateUnavailable);
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.CandidateUnavailable);
        }

        if (baseDateCheck.Check == IpBaseDateCheck.Mismatch)
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.BaseDateMismatch);
        if (baseDateCheck.Check == IpBaseDateCheck.Unavailable)
        {
            _logger.LogWarning("[RULES-RIGHT] Action {ActionId}: its base date could not be checked ({ExceptionType}, {Code}).",
                actionId, baseDateCheck.FaultType, ActionEvaluationCodes.BaseDateUnavailable);
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.BaseDateUnavailable);
        }

        // 2. The facts of the trusted right, as the caller, for the right alone (task 405ag: the run's family is a record). A read fault propagates (passing); a contract version this build cannot read is final.
        var evaluatedAt = Instant.FromDateTimeOffset(_time.GetUtcNow());
        FactResolution resolution;
        try
        {
            resolution = await facts.ResolveAsync(new FactRequest
            {
                RightId = right,
                AsOf = evaluatedAt,
                Caller = caller,
                ActionId = actionId.ToString("D", CultureInfo.InvariantCulture),
            }, ct).ConfigureAwait(false);
        }
        catch (FactContractVersionException)
        {
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.FactsUnavailable);
        }
        catch (IpFamilyUnreadException)
        {
            // Passing, with its own code: the caller tries again and stores nothing, and its last try says why (task 405ag).
            return ActionPlanEvaluation.Unevaluated(EvaluateActionJobHandler.FamilyUnreadableCode);
        }

        if (resolution.Snapshot is not { } snapshot)
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.FactsUnavailable);

        // 2b. Task 411c R3 S4 (the task 403 hand-off): the trusted right's open blocks, app-only by the engine's own stamp, as of the trusted run:
        //     the blocks the Action created and those created after its run are not its open blocks. A read that cannot answer is a code, never
        //     an evaluation with no open blocks (uac-r2 condition 4): passing for a fault (retried, nothing stored), final for too many rows.
        var openBlocks = await _openBlocks.ReadAsync([right], actionId, trusted.EvaluatedAt, ct).ConfigureAwait(false);
        if (openBlocks.Outcome != EngineOpenBlocksOutcome.Ok)
        {
            return ActionPlanEvaluation.Unevaluated(openBlocks.Outcome == EngineOpenBlocksOutcome.TooLarge
                ? ActionEvaluationCodes.OpenBlocksTooLarge
                : ActionEvaluationCodes.OpenBlocksUnavailable);
        }

        // 3. Evaluate with the rules this Action and these open blocks can reach (the same plan as with every rule), as the job does. A throw
        //    here is the engine or the content on these inputs: final.
        var content = release.Content;
        OutcomePlan plan;
        try
        {
            plan = Evaluator.Evaluate(new EvaluationContext
            {
                Action = new EvaluationAction { ActionId = actionId.ToString("D", CultureInfo.InvariantCulture), TypeCode = typeCode!, BaseDate = base0 },
                Facts = snapshot.Facts,
                Rules = release.RulesForAction(typeCode!, openBlocks.Blocks),
                Calendars = content.Calendars,
                Parameters = content.Parameters,
                Catalog = content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = EvaluateActionJobHandler.EngineVersion, Release = content.ReleaseId },
                AsOf = asOf,
                CalendarKnownAt = evaluatedAt,
                OpenBlocks = openBlocks.Blocks,
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-RIGHT] the evaluator faulted ({ExceptionType}, {Code}).", ex.GetType().Name, ActionEvaluationCodes.EvaluationFault);
            return ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.EvaluationFault);
        }

        var evaluated = ActionPlanEvaluation.Evaluated(plan, content.ReleaseId, right);
        if (!RenewalInputsReader.HasRenewalPart(plan))
            return evaluated;

        // 4. Task 405n: what the renewal parts were made from, from the same facts. Not known now: retried, or, while the comparison decides nothing, not recorded.
        var hash = release.Key.ContentHash;
        var inputs = await _renewals.RecordAsync(plan, content, hash, snapshot, typeCode!, base0, right, ct).ConfigureAwait(false);
        return inputs is not null
            ? evaluated with { Renewal = new ActionRenewalInputs(actionId, snapshot.FamilyId, hash, inputs) }
            : _renewals.DecidesRecalculation(caller) ? ActionPlanEvaluation.Unevaluated(ExecutorCodes.RenewalInputsUnavailable) : evaluated;
    }

    private async Task<Entity?> ReadActionAsync(Guid actionId, CancellationToken ct)
    {
        if (actionId == Guid.Empty)
            return null;

        try
        {
            return await _entities.RetrieveAsync(RunRecorder.ActionEntity, actionId, ActionColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }

    private async Task<ActionTrustedRight> TrustedRightOfAsync(Guid actionId, Entity action, CancellationToken ct)
    {
        // Task 405h: an engine Action is used only when it is verified; its type code and base date are read after this.
        if (await EvaluateActionJobHandler.EngineActionRefusalAsync(_entities, action, _logger, "Action's right", ct).ConfigureAwait(false) is { } refusal)
            return ActionTrustedRight.None(refusal);

        // Task 405ad: the right the Action itself is about. None for a person's Action is answered below, with its runs, as a changed link is.
        var ofEngine = EvaluateActionJobHandler.ClaimsEngine(action);
        var own = await EvaluateActionJobHandler.ActionRightOfAsync(_entities, action, ct).ConfigureAwait(false);
        if (ofEngine && own.RightId is null)
            return ActionTrustedRight.None(own.Code!);

        var found = await _runs.FindRunsOfActionAsync(actionId, ct).ConfigureAwait(false);
        if (found.Count > RunRecorder.MaxRunsOfAction)
        {
            _logger.LogWarning("[RULES-RIGHT] more than {Max} run rows name one Action ({Code}).", RunRecorder.MaxRunsOfAction, ActionEvaluationCodes.RightRunUntrusted);
            return ActionTrustedRight.None(ActionEvaluationCodes.RightRunUntrusted);
        }

        var trusted = new List<RulesRunState>();
        var ipMember = false;
        foreach (var (rowId, stored) in found)
        {
            // Every pass is checked for integrity BEFORE the pass is looked at: a person-changed run of any pass fails the Action closed.
            if (!stored.IsIntact || stored.IsMarkedTampered || stored.State is not { } state || state.ActionEventId != actionId)
                return ActionTrustedRight.None(ActionEvaluationCodes.RightRunUntrusted);

            if (!string.Equals(state.PassKey, TrustedPassKey, StringComparison.Ordinal))
            {
                // Task 411c R3 (uac-r2 ruling B, #4340): an intact IP member run is noted, never trusted, until IP 037b's run row is on master.
                ipMember |= string.Equals(state.PassKey, IpMemberPassKey, StringComparison.Ordinal);
                continue; // an intact run of another pass (interactive, docket build, IP member): not the Action's evaluate run
            }

            // Task 411c R3 S4: the run's instant bounds the open blocks the re-evaluation sees, so a run without a readable one is not trusted
            // (the evaluate job always writes it); never re-evaluated against blocks created after it.
            if (rowId != state.RunId || !RunRecorder.IsTrustedRunOf(stored, actionId, state.RightId, TrustedPassKey)
                || state.AsOf is not { } asOfText || !LocalDatePattern.Iso.Parse(asOfText).Success
                || state.EvaluatedAt is not { } ranAtText || !InstantPattern.ExtendedIso.Parse(ranAtText).Success)
                return ActionTrustedRight.None(ActionEvaluationCodes.RightRunUntrusted);

            trusted.Add(state);
        }

        if (trusted.Count == 0)
        {
            if (!ipMember)
                return ActionTrustedRight.None(ActionEvaluationCodes.RightNoRun);

            _logger.LogWarning("[RULES-RIGHT] Action {ActionId}: only IP member runs, not trusted for recalculation yet ({Code}, #4340).",
                actionId, ActionEvaluationCodes.RightRunIpMemberUntrusted);
            return ActionTrustedRight.None(ActionEvaluationCodes.RightRunIpMemberUntrusted);
        }

        var run = trusted[0];
        var link = action.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id;
        if (trusted.Any(t => t.RightId != run.RightId) || own.RightId != run.RightId || (ofEngine && link is { } linked && linked != run.RightId))
            return ActionTrustedRight.None(ActionEvaluationCodes.RightLinkMismatch);

        return new ActionTrustedRight(run.RightId, run.FamilyId, LocalDatePattern.Iso.Parse(run.AsOf!).Value, run.ActionTypeCode, null,
            InstantPattern.ExtendedIso.Parse(run.EvaluatedAt!).Value);
    }

    /// <summary>The settings version in force (as <c>EvaluateActionJobHandler</c> reads it); null when the settings cannot be read.</summary>
    private async Task<string?> SettingsVersionAsync(CancellationToken ct)
    {
        if (_settings is null)
            return EvaluateActionJobHandler.UnversionedSettings;

        try
        {
            return await _settings.CurrentVersionAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-RIGHT] the docketing settings could not be read ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }
}
