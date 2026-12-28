using System.Diagnostics;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;

namespace Sprk.Bff.Api.Services.Rules.Evaluation.Ip;

/// <summary>Why the IP module raised its creating Action (logged only; both are evaluated the same way).</summary>
internal enum IpActionTrigger
{
    /// <summary>IP wrote the creating Action of a new right.</summary>
    Created,

    /// <summary>IP confirmed the creating Action (a wizard run committed).</summary>
    Confirmed,
}

/// <summary>How a raise ended (<see cref="IpActionEntry.RaiseAsync"/>).</summary>
internal enum IpActionEntryState
{
    /// <summary>The evaluation of the Action was enqueued.</summary>
    Enqueued,

    /// <summary>
    /// The Action's evaluate run is already complete, or in progress and not stale (a delivery may be live; IP delivers at least once):
    /// nothing new was enqueued.
    /// </summary>
    AlreadyEnqueued,

    /// <summary>Refused for good (<see cref="IpActionEntryResult.Code"/>): nothing was enqueued, and a retry gives the same answer.</summary>
    Refused,

    /// <summary>A read or the submit faulted (<see cref="IpActionEntryResult.Code"/>): nothing was enqueued; the caller retries.</summary>
    Unavailable,
}

/// <summary>The result of a raise: its state, a stable code (ids only, ADR-015) and the evaluate run it names.</summary>
internal sealed record IpActionEntryResult(IpActionEntryState State, string? Code = null, Guid? RunId = null)
{
    internal static IpActionEntryResult Enqueued(Guid runId) => new(IpActionEntryState.Enqueued, null, runId);

    internal static IpActionEntryResult AlreadyEnqueued(Guid runId) => new(IpActionEntryState.AlreadyEnqueued, null, runId);

    internal static IpActionEntryResult Refused(string code) => new(IpActionEntryState.Refused, code);

    internal static IpActionEntryResult Unavailable(string code) => new(IpActionEntryState.Unavailable, code);

    /// <summary>True when the caller may retry (<see cref="IpActionEntryState.Unavailable"/>).</summary>
    internal bool Retryable => State == IpActionEntryState.Unavailable;
}

/// <summary>The stable codes of <see cref="IpActionEntry"/> (ADR-015). Each fits <c>sprk_errorcode</c> (50 characters).</summary>
internal static class IpActionEntryCodes
{
    /// <summary>An empty Action, right, family or acting-user id, or a trigger that is not defined.</summary>
    internal const string InvalidRequest = "rules.ip_entry.invalid_request";

    /// <summary>The Action does not exist (or the application cannot read it).</summary>
    internal const string ActionNotFound = "rules.ip_entry.action_not_found";

    /// <summary>The Action is not active (<c>statecode</c> is not Active, or was not read).</summary>
    internal const string ActionInactive = "rules.ip_entry.action_inactive";

    /// <summary>
    /// uac-r2 ruling 1d: the Action was not created by this application for nobody (<c>createdby</c> is not the application, or
    /// <c>createdonbehalfby</c> is set). A person who pre-creates a row with the deterministic id, type and right is refused here.
    /// </summary>
    internal const string ActionNotAppCreated = "rules.ip_entry.action_not_app_created";

    /// <summary>
    /// The Action claims to be an engine row (<see cref="EvaluateActionJobHandler.ClaimsEngine"/>: origin Engine, an engine stamp or an engine
    /// right). IP's creating Action carries none of them, so the evaluate job would read it as an engine Action under K3 instead.
    /// </summary>
    internal const string ActionEngineRow = "rules.ip_entry.action_engine_row";

    /// <summary>The Action's <c>sprk_regardingipright</c> is not the right IP named (or is empty).</summary>
    internal const string RightMismatch = "rules.ip_entry.right_mismatch";

    /// <summary>The Action has no <c>sprk_basedate</c>.</summary>
    internal const string NoBaseDate = "rules.ip_entry.no_base_date";

    /// <summary>The Action has no <c>sprk_eventtypecode</c>.</summary>
    internal const string NoTypeCode = "rules.ip_entry.no_type_code";

    /// <summary>The right does not exist (or the application cannot read it).</summary>
    internal const string RightNotFound = "rules.ip_entry.right_not_found";

    /// <summary>The right names no filing type (<c>sprk_filingtypeid</c> empty).</summary>
    internal const string NoFilingType = "rules.ip_entry.no_filing_type";

    /// <summary>The right's filing type row does not exist.</summary>
    internal const string FilingTypeNotFound = "rules.ip_entry.filing_type_not_found";

    /// <summary>The right's filing type has no creating Action code (it raises nothing; EP-PAT-UP today).</summary>
    internal const string CreatingCodeEmpty = "rules.ip_entry.creating_code_empty";

    /// <summary>The Action's type code is not its right's filing type's creating Action code (ordinal, trimmed).</summary>
    internal const string CodeMismatch = "rules.ip_entry.code_mismatch";

    /// <summary>
    /// A row exists at the Action's evaluate run id that is not this Action's trusted run (a person's row or edit, a row marked tampered, or
    /// another identity). Never read as "already enqueued", and nothing is enqueued over it.
    /// </summary>
    internal const string RunUntrusted = "rules.ip_entry.run_untrusted";

    /// <summary>A read or the job submit faulted (including a missing IP column or table): retried by the caller.</summary>
    internal const string Unavailable = "rules.ip_entry.unavailable";

    /// <summary>
    /// uac-r2 IP 062 pass 2 F2: the Action's code has no right date column it is checked against
    /// (<see cref="IpCreatingActionBaseDate.RightDateColumnOf"/>), so its base date cannot be proven IP's. Fail closed.
    /// </summary>
    internal const string BaseDateUnmapped = "rules.ip_entry.base_date_unmapped";

    /// <summary>
    /// uac-r2 IP 062 pass 2 F2: the Action's <c>sprk_basedate</c> is not the right's date in the column its code maps to (or that date is
    /// empty). A person with Write on <c>sprk_event</c> may have edited it; the engine never dockets from a date IP did not write.
    /// </summary>
    internal const string BaseDateMismatch = "rules.ip_entry.base_date_mismatch";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
    [
        InvalidRequest, ActionNotFound, ActionInactive, ActionNotAppCreated, ActionEngineRow, RightMismatch, NoBaseDate, NoTypeCode,
        RightNotFound, NoFilingType, FilingTypeNotFound, CreatingCodeEmpty, CodeMismatch, RunUntrusted, Unavailable, BaseDateUnmapped,
        BaseDateMismatch,
    ];
}

/// <summary>The answer of <see cref="IpActionEntry.CheckBaseDateAsync"/>: its state and, when <see cref="IpBaseDateCheck.Unavailable"/>, the fault's type name.</summary>
/// <param name="Check">The state. It says everything a caller must obey: whoever reads nothing else evaluates no Action that is refused or not checked.</param>
/// <param name="FaultType">The fault's type name.</param>
/// <param name="Candidate">Task 500b: set when <paramref name="Check"/> is a mismatch or unavailable and the Action is a confirmed docket candidate's: what the
/// comparison with the candidate found, for the caller's code and words. Null for every other Action.</param>
internal sealed record IpBaseDateResult(IpBaseDateCheck Check, string? FaultType = null, CandidateActionVerdict? Candidate = null)
{
    internal static readonly IpBaseDateResult NotIpAction = new(IpBaseDateCheck.NotIpAction);

    internal static readonly IpBaseDateResult Matches = new(IpBaseDateCheck.Matches);

    internal static readonly IpBaseDateResult Mismatch = new(IpBaseDateCheck.Mismatch);

    internal static IpBaseDateResult Unavailable(string faultType) => new(IpBaseDateCheck.Unavailable, faultType);
}

/// <summary>The state of <see cref="IpActionEntry.CheckBaseDateAsync"/> (uac-r2 IP 062 pass 2 F2).</summary>
internal enum IpBaseDateCheck
{
    /// <summary>
    /// Not IP's creating Action (an engine row with no IP code, an Action this application did not create, or a confirmed docket candidate's Action that is as
    /// it was confirmed): not checked against the right.
    /// </summary>
    NotIpAction,

    /// <summary>IP's creating Action, and its base date is its right's date for its code.</summary>
    Matches,

    /// <summary>
    /// IP's creating Action whose code is not its right's filing type's mapped creating code, or whose base date is not the right's date for it
    /// (that date empty, the right or filing type gone included); or an engine row carrying an IP code.
    /// </summary>
    Mismatch,

    /// <summary>A read faulted, or the application's identity is unknown: never read as "not IP's"; the caller retries.</summary>
    Unavailable,
}

/// <summary>
/// The IP module's columns this entry point reads. <b>IP owns these columns (IP task 062)</b>: the right's filing type lookup and the filing
/// type's creating Action code. The engine only reads them, app-only; it never writes them. A rename on the IP side changes them here only.
/// </summary>
internal static class IpCreatingActionColumns
{
    /// <summary>The IP right table.</summary>
    internal const string RightTable = "sprk_ipright";

    /// <summary>The right's filing type lookup (to <see cref="FilingTypeTable"/>).</summary>
    internal const string RightFilingType = "sprk_filingtypeid";

    /// <summary>The IP filing type reference table.</summary>
    internal const string FilingTypeTable = "sprk_ipfilingtype_ref";

    /// <summary>The filing type's creating Action code: the dotted Action type code a new right of that filing type raises, or empty.</summary>
    internal const string CreatingActionCode = "sprk_creatingactioncode";

    /// <summary>The right's filing date: the base date of <see cref="IpCreatingActionBaseDate.FilingCode"/>.</summary>
    internal const string RightFilingDate = "sprk_filingdate";

    /// <summary>The right's national phase entry date: the base date of <see cref="IpCreatingActionBaseDate.NationalPhaseEntryCode"/>.</summary>
    internal const string RightNationalPhaseEntryDate = "sprk_nationalphaseentrydate";
}

/// <summary>
/// uac-r2 IP 062 pass 2 F2 (2026-12-17): the base date of IP's creating Action must be the right's own date, read app-only. Two person roles
/// (Spaarke Core User, Spaarke Office Add In User) hold Write on <c>sprk_event</c> at Deep, so a person can edit the Action's
/// <c>sprk_basedate</c> after IP writes it and before the evaluate job reads it; the engine would then docket from a date the person wrote
/// (ruling 2b). <see cref="IpActionEntry"/> checks it before it enqueues, and <see cref="EvaluateActionJobHandler"/> checks it again on the
/// date it evaluates, so an edit between the raise and the run is refused too. The code-to-column map is IP's
/// (<c>IpCreatingActionRaiser.BaseDateColumnOf</c>); a code it does not map is refused, never exempt.
/// </summary>
internal static class IpCreatingActionBaseDate
{
    /// <summary>The creating Action code of a filing (base date: the right's filing date).</summary>
    internal const string FilingCode = "ASSET.FILING.RECORDED";

    /// <summary>The creating Action code of a national phase entry (base date: the right's national phase entry date).</summary>
    internal const string NationalPhaseEntryCode = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";

    /// <summary>The right columns the check may read (both, so one read serves either code).</summary>
    internal static readonly string[] RightDateColumns = [IpCreatingActionColumns.RightFilingDate, IpCreatingActionColumns.RightNationalPhaseEntryDate];

    /// <summary>The right date column <paramref name="actionTypeCode"/> takes its base date from (ordinal, trimmed); null for any other code.</summary>
    internal static string? RightDateColumnOf(string? actionTypeCode) => actionTypeCode?.Trim() switch
    {
        FilingCode => IpCreatingActionColumns.RightFilingDate,
        NationalPhaseEntryCode => IpCreatingActionColumns.RightNationalPhaseEntryDate,
        _ => null,
    };

    /// <summary>
    /// The calendar date of a date column as stored (year, month and day of the value read, never converted through a time zone), as IP reads
    /// the right's date when it writes the Action (<c>DateOnly.FromDateTime</c>) and as the job reads <c>sprk_basedate</c>; null when empty.
    /// </summary>
    internal static NodaTime.LocalDate? DateOf(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } value ? new NodaTime.LocalDate(value.Year, value.Month, value.Day) : null;

    /// <summary>True when <paramref name="right"/> holds, in the column <paramref name="actionTypeCode"/> maps to, exactly <paramref name="baseDate"/>.</summary>
    internal static bool Matches(Entity right, string? actionTypeCode, NodaTime.LocalDate baseDate) =>
        RightDateColumnOf(actionTypeCode) is { } column && DateOf(right, column) is { } rightDate && rightDate == baseDate;
}

/// <summary>
/// The engine-owned entry point the IP module calls after it writes a creating Action (spaarke-rules-engine-r1 task 412; contract agreed with
/// ip-module-r1 and uac-r2, notes/task-412-ip-action-entry.md): it checks the Action and its right app-only, then enqueues the Action's
/// evaluation (<c>rules.evaluate</c>, pass <see cref="EvaluateActionJobHandler.DefaultPassKey"/>), once.
/// </summary>
/// <remarks>
/// <para><b>The gate is IP's.</b> IP checks AppendTo on the right as the acting user before it writes anything (uac-r2 ruling 1); that check
/// is the only access gate. This entry point never impersonates and never checks the user again: <c>actingUserId</c> is logged for audit
/// (ids only; null is the re-raise sweep, logged as <c>sweep</c>) and is never passed to a read, a write or the job. The run row records no
/// initiator (<see cref="RunRecorder"/>: the actor is the engine) and the job payload carries ids of the Action only, so the acting user is
/// in the log alone.</para>
/// <para><b>What is checked (app-only, each with its code, <see cref="IpActionEntryCodes"/>).</b> (1) The Action exists and is active; it was
/// created by this application for nobody (<c>createdby</c> the application, <c>createdonbehalfby</c> empty: ruling 1d); it is not an engine
/// row (<see cref="EvaluateActionJobHandler.ClaimsEngine"/>); its <c>sprk_regardingipright</c> is the named right; it has a base date and a
/// type code. (2) The right's filing type's creating Action code (<see cref="IpCreatingActionColumns"/>) is not empty and is the Action's type
/// code (ordinal, trimmed). (3) uac-r2 IP 062 pass 2 F2: the Action's base date is the right's date in the column its code maps to
/// (<see cref="IpCreatingActionBaseDate"/>); the evaluate job checks it again. A read fault, including a missing IP column or table, is <see cref="IpActionEntryCodes.Unavailable"/> (retryable).</para>
/// <para><b>Once (ruling 2).</b> The job is the evaluate job of the default pass: no pass key and no as-of come from IP. Its run id is
/// deterministic (<see cref="RunRecorder.RunIdFor"/>) and so is its idempotency key, so every delivery works on the same run row, and the run
/// completes at most once. A raise whose trusted run is complete is <see cref="IpActionEntryState.AlreadyEnqueued"/> and submits nothing; so is one whose
/// trusted run is InProgress and not stale (uac-r2 pass 1 F2-1: a delivery may be live; a second one would evaluate for nothing, #4382), or InProgress with
/// no readable last write. A trusted run that is Failed (its deliveries ran out), or InProgress and stale (<see cref="InProgressStaleAfter"/>
/// since its last write: its message dead-lettered), is submitted again, and the job takes it up; a row at that id that is not the Action's trusted run is refused (<see cref="IpActionEntryCodes.RunUntrusted"/>). A repeat raise
/// before the first delivery creates the run submits another message with the same run id and idempotency key (Service Bus duplicate detection
/// is off) (known limit K1). Only one of them starts executing a plan: <see cref="RunRecorder.NoteExecutionStartedAsync"/> refuses a second
/// execution start on a run whose execution began (#4382); a redelivery that resumes the stored plan can still run beside a live one, and the
/// <c>sprk_event_intentkey</c> claim is what stops that same plan creating its Tasks twice.</para>
/// <para><b>Callers.</b> Pinned (ArchTest <c>IpActionEntryCallerGuardTests</c>): no BFF method may call <see cref="RaiseAsync"/> except those
/// on its allow-list, empty until IP task 062 adds its gateway (<c>RulesEngineIpGateway</c>) with uac-r2's review. A future re-raise-only
/// sweep needs its own entry, reviewed by uac-r2; it selects only existing app-created Actions with no trusted run (it never creates
/// Actions), and before it gets an entry its path must also require (uac-r2's amended criterion): (a) a positive IP marker (IP's
/// deterministic creating-Action id, recomputed from what IP derives it from (<c>IpCreatingActionWriter.ActionIdOf</c>) and matched, or a field-secured IP marker); (b)
/// <c>modifiedby</c> the application and <c>modifiedonbehalfby</c> empty; (c) an active right and an active filing type. This type is one of
/// the evaluate-job producers (<c>EvaluateActionProducerGuardTests</c>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>CompletionActionEnqueuer</c> (the engine's one producer of
/// evaluate jobs, for Actions the engine itself records), <see cref="EvaluateActionJobHandler.CreateJob"/>, <see cref="RunRecorder"/>.
/// (2) Extension: the enqueuer creates and claims its own engine Action from a completed engine Task and checks engine stamps; IP's Action is
/// written by IP, unstamped, so none of its checks or its claim applies, and adding IP's checks to it would mix two trust models in one type.
/// This reuses its job builder and the run's determinism. (3) Cost of doing nothing: IP's creating Action is never evaluated, so a new right is
/// never docketed (no filing or national phase entry deadlines).</para>
/// </remarks>
internal class IpActionEntry
{
    /// <summary>The Action columns read: the type code, base date and right link, the state, and what K3 and <c>ClaimsEngine</c> read.</summary>
    internal static readonly string[] ActionColumns = [EventStateColumns.StateCode, .. EvaluateActionJobHandler.ClaimsEngineReadColumns];

    /// <summary>
    /// How long <c>ServiceBusJobProcessor</c> renews a message's lock: its <c>MaxAutoLockRenewalDuration</c> (10 minutes,
    /// <c>Services/Jobs/ServiceBusJobProcessor.cs</c>, an inline value there, so it is restated here and pinned to it by
    /// <c>IpActionEntryStaleWindowSourcePinTests</c>, #4386).
    /// </summary>
    internal static readonly TimeSpan ProcessorLockRenewal = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The jobs queue's own lock duration, which a lock keeps after its last renewal: <c>lockDuration: 'PT5M'</c>
    /// (<c>infrastructure/bicep/modules/service-bus.bicep</c>, line 41, every queue of the namespace, <c>sdap-jobs</c> included;
    /// pinned to it by <c>IpActionEntryStaleWindowSourcePinTests</c>, #4386).
    /// </summary>
    internal static readonly TimeSpan QueueLockDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long one delivery of the evaluate job can hold its message: renewed for <see cref="ProcessorLockRenewal"/>, then valid for one more
    /// <see cref="QueueLockDuration"/> (uac-r2 pass 2): 15 minutes. After that the broker redelivers the message. This bounds how long a
    /// message is held, not how long a handler runs: the SDK does not cancel a handler when its lock is lost.
    /// </summary>
    internal static readonly TimeSpan DeliveryBound = ProcessorLockRenewal + QueueLockDuration;

    /// <summary>
    /// uac-r2 pass 1 F2-1: when an InProgress run is stale, so no delivery of it can still be live. The job is delivered at most
    /// <see cref="JobContract.MaxDeliveryCount"/> (5) times, waiting <see cref="JobContract.RetryWindow"/> (1 + 2 + 4 + 8 = 15 minutes) between
    /// them in all, and each delivery holds its message for at most <see cref="DeliveryBound"/>: 15 + 5 x 15 = 90 minutes. It is measured from the
    /// run's last write (<see cref="LastWrittenAt"/>), which every delivery that resumes, notes a failure or starts executing moves forward, so
    /// it bounds how long the run's message can still be held after that write. Longer than the 30 minutes first suggested: a longer wait only
    /// delays the re-raise of a dead-lettered run, while a shorter one could put a second delivery on a run whose message is still held.
    /// </summary>
    internal static readonly TimeSpan InProgressStaleAfter = JobContract.RetryWindow + (JobContract.MaxDeliveryCount * DeliveryBound);

    private readonly IGenericEntityService _dataverse;
    private readonly RunRecorder _runs;
    private readonly JobSubmissionService _jobs;
    private readonly TimeProvider _time;
    private readonly ILogger<IpActionEntry> _logger;

    public IpActionEntry(IGenericEntityService dataverse, RunRecorder runs, JobSubmissionService jobs, TimeProvider time, ILogger<IpActionEntry> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Checks the creating Action <paramref name="actionEventId"/> of right <paramref name="rightId"/> app-only and enqueues its evaluation once
    /// (see the class remarks). Never throws except for the caller's cancellation.
    /// </summary>
    /// <param name="actionEventId">The creating Action IP wrote (app-only).</param>
    /// <param name="rightId">The right IP wrote it about (its <c>sprk_regardingipright</c>).</param>
    /// <param name="familyId">The family IP names, when it names one (carried to the job; a right outside it is not found).</param>
    /// <param name="trigger">Why IP raises it (logged).</param>
    /// <param name="actingUserId">The user IP checked AppendTo for, or null when the re-raise sweep raises it. Logged only; never used for access.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal virtual async Task<IpActionEntryResult> RaiseAsync(
        Guid actionEventId, Guid rightId, Guid? familyId, IpActionTrigger trigger, Guid? actingUserId, CancellationToken ct)
    {
        var actor = actingUserId is { } user ? user.ToString("D", CultureInfo.InvariantCulture) : "sweep";
        if (actionEventId == Guid.Empty || rightId == Guid.Empty || familyId == Guid.Empty || actingUserId == Guid.Empty
            || !Enum.IsDefined(trigger))
        {
            return Refuse(IpActionEntryCodes.InvalidRequest);
        }

        try
        {
            // 1. The Action, app-only.
            var action = await RetrieveOrNullAsync(RunRecorder.ActionEntity, actionEventId, ActionColumns, ct).ConfigureAwait(false);
            if (action is null)
                return Refuse(IpActionEntryCodes.ActionNotFound);
            if (action.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value != EventStatusCode.StateActive)
                return Refuse(IpActionEntryCodes.ActionInactive);

            var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (app == Guid.Empty
                || action.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id != app
                || action.GetAttributeValue<EntityReference>(RunRecorder.CreatedOnBehalfByColumn) is not null)
            {
                return Refuse(IpActionEntryCodes.ActionNotAppCreated);
            }

            if (EvaluateActionJobHandler.ClaimsEngine(action))
                return Refuse(IpActionEntryCodes.ActionEngineRow);
            if (action.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id != rightId)
                return Refuse(IpActionEntryCodes.RightMismatch);
            if (IpCreatingActionBaseDate.DateOf(action, EngineEventColumns.BaseDate) is not { } baseDate)
                return Refuse(IpActionEntryCodes.NoBaseDate);
            if (action.GetAttributeValue<string>("sprk_eventtypecode")?.Trim() is not { Length: > 0 } typeCode)
                return Refuse(IpActionEntryCodes.NoTypeCode);

            // 2. The right's filing type's creating Action code, app-only (IP's columns).
            var right = await RetrieveOrNullAsync(
                    IpCreatingActionColumns.RightTable, rightId, [IpCreatingActionColumns.RightFilingType, .. IpCreatingActionBaseDate.RightDateColumns], ct)
                .ConfigureAwait(false);
            if (right is null)
                return Refuse(IpActionEntryCodes.RightNotFound);
            if (right.GetAttributeValue<EntityReference>(IpCreatingActionColumns.RightFilingType)?.Id is not { } filingTypeId || filingTypeId == Guid.Empty)
                return Refuse(IpActionEntryCodes.NoFilingType);

            var filingType = await RetrieveOrNullAsync(IpCreatingActionColumns.FilingTypeTable, filingTypeId, [IpCreatingActionColumns.CreatingActionCode], ct)
                .ConfigureAwait(false);
            if (filingType is null)
                return Refuse(IpActionEntryCodes.FilingTypeNotFound);
            if (filingType.GetAttributeValue<string>(IpCreatingActionColumns.CreatingActionCode)?.Trim() is not { Length: > 0 } creatingCode)
                return Refuse(IpActionEntryCodes.CreatingCodeEmpty);
            if (!string.Equals(creatingCode, typeCode, StringComparison.Ordinal))
                return Refuse(IpActionEntryCodes.CodeMismatch);

            // 2b. uac-r2 IP 062 pass 2 F2: the base date is the right's own date for the code, read app-only above (never a person's edit).
            if (IpCreatingActionBaseDate.RightDateColumnOf(typeCode) is null)
                return Refuse(IpActionEntryCodes.BaseDateUnmapped);
            if (!IpCreatingActionBaseDate.Matches(right, typeCode, baseDate))
                return Refuse(IpActionEntryCodes.BaseDateMismatch);

            // 3. Once: the default pass's run (ruling 2: no pass key and no as-of from IP).
            var runId = RunRecorder.RunIdFor(actionEventId, rightId, EvaluateActionJobHandler.DefaultPassKey);
            StoredRun? stored;
            try
            {
                stored = await _runs.ReadAsync(runId, ct).ConfigureAwait(false);
            }
            catch (RulesRunRefusedException)
            {
                return Refuse(IpActionEntryCodes.RunUntrusted, runId);
            }

            if (stored is not null)
            {
                if (!RunRecorder.IsTrustedRunOf(stored, actionEventId, rightId, EvaluateActionJobHandler.DefaultPassKey))
                    return Refuse(IpActionEntryCodes.RunUntrusted, runId);

                // A complete run is "already enqueued". A Failed run (its deliveries ran out) is submitted again: the job takes it up
                // (RunRecorder.StartAsync), so a raise is never lost to it.
                if (RunRecorder.IsComplete(stored.Status))
                {
                    _logger.LogInformation(
                        "[RULES-IP-ENTRY] Action {ActionEventId}, right {RightId} ({Trigger}, actor {Actor}): run {RunId} is already complete; nothing new enqueued.",
                        actionEventId, rightId, trigger, actor, runId);
                    return IpActionEntryResult.AlreadyEnqueued(runId);
                }

                // uac-r2 pass 1 F2-1: an InProgress run nearly always has a live delivery (running, or waiting out its retry). Since #4382
                // RunRecorder.NoteExecutionStartedAsync refuses a second execution start on a run whose execution began (a second delivery no
                // longer overwrites the first one's plan or executes beside it); a second delivery would still evaluate for nothing, so a
                // live run is not submitted again. It is submitted again only when it is stale (InProgressStaleAfter since its last write: its
                // message dead-lettered); one whose last write cannot be read is never submitted again.
                if (stored.Status == RulesRunStatus.InProgress
                    && (LastWrittenAt(stored) is not { } lastWrite || _time.GetUtcNow() - lastWrite < InProgressStaleAfter))
                {
                    _logger.LogInformation(
                        "[RULES-IP-ENTRY] Action {ActionEventId}, right {RightId} ({Trigger}, actor {Actor}): run {RunId} is in progress and not stale (last write known: {LastWriteKnown}); nothing new enqueued.",
                        actionEventId, rightId, trigger, actor, runId, LastWrittenAt(stored) is not null);
                    return IpActionEntryResult.AlreadyEnqueued(runId);
                }
            }

            var correlationId = Activity.Current?.TraceId.ToString() is { Length: > 0 } trace && trace != default(ActivityTraceId).ToString()
                ? trace
                : Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            await _jobs.SubmitJobAsync(
                EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(actionEventId, rightId, familyId), correlationId), ct).ConfigureAwait(false);
            _logger.LogInformation(
                "[RULES-IP-ENTRY] Action {ActionEventId}, right {RightId} ({Trigger}, actor {Actor}): evaluation enqueued as run {RunId} (existing run: {PriorStatus}).",
                actionEventId, rightId, trigger, actor, runId, stored?.Status.ToString() ?? "none");
            return IpActionEntryResult.Enqueued(runId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The type, never the message (it can name a column or a value). A missing IP column or table lands here: retried, never refused.
            _logger.LogWarning(
                "[RULES-IP-ENTRY] Action {ActionEventId}, right {RightId} ({Trigger}, actor {Actor}): a read or the submit faulted ({ExceptionType}, {Code}); the caller retries.",
                actionEventId, rightId, trigger, actor, ex.GetType().Name, IpActionEntryCodes.Unavailable);
            return IpActionEntryResult.Unavailable(IpActionEntryCodes.Unavailable);
        }

        IpActionEntryResult Refuse(string code, Guid? runId = null)
        {
            _logger.LogWarning(
                "[RULES-IP-ENTRY] Action {ActionEventId}, right {RightId} ({Trigger}, actor {Actor}): refused ({Code}); nothing enqueued.",
                actionEventId, rightId, trigger, actor, code);
            return new IpActionEntryResult(IpActionEntryState.Refused, code, runId);
        }
    }

    /// <summary>
    /// uac-r2 IP 062 pass 2 F2 (and its review, F1): whether Action <paramref name="actionEventId"/> may be evaluated on
    /// <paramref name="typeCode"/> and <paramref name="baseDate"/>, the code and date a caller is about to evaluate it on, read app-only now.
    /// Used by the evaluate job (again after the raise) and by recalculation (<see cref="ActionPlanEvaluator"/>), both of which evaluate on the
    /// Action's stored <c>sprk_eventtypecode</c> and <c>sprk_basedate</c>, which people with Write on <c>sprk_event</c> can edit.
    /// <list type="bullet">
    /// <item><b>Scope by identity, never by code</b> (review F1: a person can edit the code out of a mapped value): every Action that is not an
    /// engine row (<see cref="EvaluateActionJobHandler.ClaimsEngine"/>), was created by this application and is not proven to be a docket candidate's
    /// (next item) is IP's creating Action: no other evaluate producer submits one (<c>EvaluateActionProducerGuardTests</c>). Its code must be, ordinally after trimming, its
    /// right's filing type's creating Action code; that code must map to a right date column
    /// (<see cref="IpCreatingActionBaseDate.RightDateColumnOf"/>); and the date must be the right's date in that column. Anything else is
    /// <see cref="IpBaseDateCheck.Mismatch"/> (final), the right, filing type or code being gone included.</item>
    /// <item><b>A confirmed docket candidate's Action</b> (task 500b) is created by this application too. It is one only when
    /// <see cref="CandidateActionCheck.CandidateOf"/> proves it; when any part of the proof is missing, the item above applies. A proven one is compared with what
    /// was confirmed, on this same <paramref name="typeCode"/>, <paramref name="baseDate"/> and <paramref name="rightId"/>, and the right is not read: equal is
    /// <see cref="IpBaseDateCheck.NotIpAction"/>, different is <see cref="IpBaseDateCheck.Mismatch"/>, and a candidate that cannot be read is
    /// <see cref="IpBaseDateCheck.Unavailable"/>. With a code IP maps it is a mismatch whatever was confirmed: that date is entered on the right.</item>
    /// <item>An engine row carrying a code IP maps is <see cref="IpBaseDateCheck.Mismatch"/> too (review known limit: a person who writes the
    /// engine stamps onto IP's Action would otherwise skip the check; no engine completion Action records an IP creating code). Any other
    /// engine row, and any Action this application did not create, is <see cref="IpBaseDateCheck.NotIpAction"/>.</item>
    /// </list>
    /// <paramref name="actionRow"/> is the caller's own read of the Action when it selected <see cref="ActionColumns"/>' engine and creator
    /// columns (the job); null reads them here (recalculation, whose read does not select the engine's columns). <paramref name="actionColumns"/> are the columns
    /// that read selected; without them nothing is proven about whose Action it is. <paramref name="candidates"/> reads a proven Action's candidate; a caller that
    /// passes none (recalculation) gets <see cref="IpBaseDateCheck.Mismatch"/> for a candidate's Action, never "not IP's". A fault, or an unknown
    /// application identity, is <see cref="IpBaseDateCheck.Unavailable"/> with the exception's type name (never its message). Never throws
    /// except for the caller's cancellation.
    /// </summary>
    internal static async Task<IpBaseDateResult> CheckBaseDateAsync(
        IGenericEntityService entities, Guid actionEventId, Entity? actionRow, string? typeCode, Guid rightId, NodaTime.LocalDate baseDate, CancellationToken ct,
        IReadOnlyCollection<string>? actionColumns = null, CandidateReader? candidates = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        try
        {
            Entity action;
            try
            {
                action = actionRow ?? await entities.RetrieveAsync(RunRecorder.ActionEntity, actionEventId, EvaluateActionJobHandler.ClaimsEngineReadColumns, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
            {
                return IpBaseDateResult.Mismatch; // gone since the caller read it: nothing to evaluate on
            }

            if (EvaluateActionJobHandler.ClaimsEngine(action))
                return IpCreatingActionBaseDate.RightDateColumnOf(typeCode) is null ? IpBaseDateResult.NotIpAction : IpBaseDateResult.Mismatch;

            var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (app == Guid.Empty)
                return IpBaseDateResult.Unavailable("NoApplicationIdentity");
            if (action.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id != app)
                return IpBaseDateResult.NotIpAction;

            // A confirmed docket candidate's Action, when it is proven to be one: compared with its candidate, not with the right.
            if (CandidateActionCheck.CandidateOf(action, actionRow is null ? EvaluateActionJobHandler.ClaimsEngineReadColumns : actionColumns ?? [], app) is { } candidateId)
            {
                if (IpCreatingActionBaseDate.RightDateColumnOf(typeCode) is not null)
                    return new IpBaseDateResult(IpBaseDateCheck.Mismatch, Candidate: CandidateActionVerdict.NotAsConfirmed);
                if (candidates is null)
                    return IpBaseDateResult.Mismatch;

                var answer = await CandidateActionCheck.CompareAsync(candidates, candidateId, action.Id, typeCode, baseDate, rightId, app, ct).ConfigureAwait(false);
                return answer.Verdict switch
                {
                    CandidateActionVerdict.Equal => IpBaseDateResult.NotIpAction,
                    CandidateActionVerdict.Unavailable => new IpBaseDateResult(IpBaseDateCheck.Unavailable, answer.FaultType, answer.Verdict),
                    _ => new IpBaseDateResult(IpBaseDateCheck.Mismatch, Candidate: answer.Verdict),
                };
            }

            // IP's creating Action: its code is its right's filing type's creating code, mapped, and its date is the right's own.
            var right = await RetrieveOrNullAsync(entities, IpCreatingActionColumns.RightTable, rightId,
                [IpCreatingActionColumns.RightFilingType, .. IpCreatingActionBaseDate.RightDateColumns], ct).ConfigureAwait(false);
            if (right?.GetAttributeValue<EntityReference>(IpCreatingActionColumns.RightFilingType)?.Id is not { } filingTypeId || filingTypeId == Guid.Empty)
                return IpBaseDateResult.Mismatch;

            var filingType = await RetrieveOrNullAsync(entities, IpCreatingActionColumns.FilingTypeTable, filingTypeId, [IpCreatingActionColumns.CreatingActionCode], ct)
                .ConfigureAwait(false);
            var creatingCode = filingType?.GetAttributeValue<string>(IpCreatingActionColumns.CreatingActionCode)?.Trim();
            if (creatingCode is not { Length: > 0 } || !string.Equals(typeCode?.Trim(), creatingCode, StringComparison.Ordinal))
                return IpBaseDateResult.Mismatch;

            return IpCreatingActionBaseDate.Matches(right, creatingCode, baseDate) ? IpBaseDateResult.Matches : IpBaseDateResult.Mismatch;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return IpBaseDateResult.Unavailable(ex.GetType().Name);
        }
    }

    /// <summary>The row app-only, or null when it does not exist (any other fault propagates).</summary>
    private static async Task<Entity?> RetrieveOrNullAsync(IGenericEntityService entities, string table, Guid id, string[] columns, CancellationToken ct)
    {
        try
        {
            return await entities.RetrieveAsync(table, id, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// When <paramref name="stored"/> was last written: its <c>modifiedon</c> (which every write moves), or the later of that and the first
    /// delivery's <see cref="RulesRunState.EvaluatedAt"/>. Null when <c>modifiedon</c> was not read: <see cref="RulesRunState.EvaluatedAt"/>
    /// alone is not enough, because it is fixed by the first delivery and a resumed Failed run keeps it.
    /// </summary>
    internal static DateTimeOffset? LastWrittenAt(StoredRun stored)
    {
        if (stored.ModifiedOn is not { } modified)
            return null;

        var lastWrite = new DateTimeOffset(modified.Kind == DateTimeKind.Local ? modified.ToUniversalTime() : DateTime.SpecifyKind(modified, DateTimeKind.Utc));
        if (stored.State?.EvaluatedAt is { } text && NodaTime.Text.InstantPattern.ExtendedIso.Parse(text) is { Success: true } evaluated
            && evaluated.Value.ToDateTimeOffset() > lastWrite)
        {
            lastWrite = evaluated.Value.ToDateTimeOffset();
        }

        return lastWrite;
    }

    /// <summary>The row app-only, or null when it does not exist (any other fault propagates: Unavailable).</summary>
    private async Task<Entity?> RetrieveOrNullAsync(string table, Guid id, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _dataverse.RetrieveAsync(table, id, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }
}
