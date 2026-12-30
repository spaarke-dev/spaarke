using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The intake run's reads and conditional writes (spaarke-intake-pipeline-r1 task 013, FR-07): the run
/// (<c>sprk_processingjob</c>, job type 7) and the request stage on <c>sprk_servicerequest</c>. The one writer of the run
/// state, the request's <c>sprk_intakestage</c> and <c>sprk_currentrun</c> (ADR-002, with the approval endpoint, task 017).
/// </summary>
/// <remarks>
/// <para><b>Atomic claim (ADR-004 A1 §4).</b> A delivery may write a run only while it holds the run's claim
/// (<see cref="IntakeRunClaim"/> in the stored state). The claim is taken by a write conditional on the row version the
/// delivery read (<c>If-Match</c>, <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>), so of two
/// deliveries that read the same version exactly one claims it; the other's write is refused by Dataverse. It is not
/// <c>IIdempotencyService</c>, whose lock a write to the run cannot check. The owner is one delivery (<see cref="ClaimOwner"/>: the
/// job id plus a per-delivery nonce), so two deliveries of the same message never share a fence. A claim last refreshed
/// less than <see cref="ClaimLease"/> ago by another job is refused; a later delivery of the SAME job takes it over once it
/// is <see cref="OwnerTakeoverAge"/> old (the invoice lock's rule, task 068 #1086: a duplicate send arrives within seconds, a
/// genuine redelivery only after the message lock expired). Every fenced write refreshes the claim's time, and while a delivery
/// waits on a long step it refreshes it every <see cref="ClaimHeartbeat"/> (<see cref="RefreshClaimAsync"/>, review F1), so a
/// same-job takeover happens only once the holder stopped heartbeating.</para>
/// <para><b>Every later write is fenced.</b> <see cref="WriteRunAsync"/> re-reads the row, refuses
/// (<see cref="IntakeClaimLostException"/>) when the stored claim is no longer this delivery's, applies the change to the
/// state AS STORED (so a step result the engine completion recorded meanwhile is kept) and writes conditionally on the
/// version it just read. A takeover between the read and the write fails the write; a write by the engine completion
/// (which does not claim) is retried on the new version.</para>
/// <para><b>Lookups are <see cref="EntityReference"/>s</b> (<c>sprk_servicerequest</c>, <c>sprk_outputdocument</c>,
/// <c>sprk_currentrun</c>); a bare Guid is refused by Dataverse (task 011 finding 1).</para>
/// <para><b>Intake rows only.</b> A request whose <c>sprk_intakestage</c> is null is not an intake request (ontology's
/// outbound inquiry rows) and is never processed or written (notes/decisions.md 2026-11-27).</para>
/// <para>§11: <i>Existing</i> - <c>IProcessingJobService</c> (reflection mapper, no conditional write) and
/// <c>OfficeJobStatusService</c> (Office rows). <i>Extension</i> - neither can write conditionally on a row version, and
/// the Office service must never see intake rows (FR-06b). <i>Cost of doing nothing</i> - no atomic claim, so two
/// deliveries of one run could both run its AI and create its outputs twice (FR-07b).</para>
/// </remarks>
public class IntakeRunStore
{
    internal const string RunEntity = "sprk_processingjob";
    internal const string RequestEntity = "sprk_servicerequest";
    internal const string DocumentEntity = "sprk_document";

    internal const string RunRequest = "sprk_servicerequest";
    internal const string RunJobType = "sprk_jobtype";
    internal const string RunStatus = "sprk_status";
    internal const string RunCurrentStage = "sprk_currentstage";
    internal const string RunStages = "sprk_stages";
    internal const string RunState = "sprk_stagestatus";
    internal const string RunStarted = "sprk_starteddate";
    internal const string RunCompleted = "sprk_completeddate";
    internal const string RunErrorCode = "sprk_errorcode";
    internal const string RunErrorMessage = "sprk_errormessage";
    internal const string RunCorrelation = "sprk_correlationid";
    internal const string RunHarnessKey = "sprk_harnesskey";
    internal const string RunEngineExecution = "sprk_engineexecutionid";
    internal const string RunOutputDocument = "sprk_outputdocument";
    internal const string RunIdempotencyKey = "sprk_idempotencykey";
    internal const string RunName = "sprk_name";
    internal const string RunInitiatedBy = "sprk_initiatedby";
    internal const string RunRedriveCount = "sprk_redrivecount";
    internal const string RunLastRedrive = "sprk_lastredriveon";
    internal const string RunCreatedOn = "createdon";
    internal const string RunModifiedOn = "modifiedon";
    internal const string RunPrimaryId = "sprk_processingjobid";
    internal const string RowVersionColumn = "versionnumber";

    internal const string RequestIntakeStage = "sprk_intakestage";
    internal const string RequestType = "sprk_requesttype";
    internal const string RequestChannel = "sprk_intakechannel";
    internal const string RequestCurrentRun = "sprk_currentrun";

    internal const string DocumentRequest = "sprk_relatedservicerequest";

    /// <summary>
    /// <c>sprk_stagestatus</c> is Memo(20 000) (task 021 review F1, owner 2026-12-03: three-subject intake runs). An environment whose column
    /// is still Memo(10 000) keeps working: the stored form is compact enough that the worst case of a three-subject run stays under
    /// 9 600 characters (measured 9 581; <see cref="IntakeRunState.Serialize(Guid)"/>; the three-subject worst-case seam test pins it
    /// under 9 600, the legacy column less a 400 margin).
    /// </summary>
    internal const int MaxStateLength = 20_000;

    /// <summary>Longer than one delivery's worst case (two AI calls and the writes), shorter than the processor's retry window.</summary>
    internal static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(15);

    /// <summary>How old a claim of the same job must be before a later delivery of that job takes it over (the invoice lock's value, #1086).</summary>
    internal static readonly TimeSpan OwnerTakeoverAge = TimeSpan.FromMinutes(1);

    /// <summary>The shortest claim heartbeat (<see cref="ClaimHeartbeat"/>): one fenced write per beat, so never a tight loop.</summary>
    internal static readonly TimeSpan MinClaimHeartbeat = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The longest claim heartbeat: a third of <see cref="OwnerTakeoverAge"/>, so a live holder's claim is never older than the
    /// takeover age even when two refreshes in a row fail (review F1).
    /// </summary>
    internal static readonly TimeSpan MaxClaimHeartbeat = OwnerTakeoverAge / 3;

    /// <summary>
    /// The heartbeat interval for <c>IntakePipelineOptions.ClaimHeartbeatSeconds</c>: not positive → <see cref="MaxClaimHeartbeat"/>
    /// (the default, 20 s); otherwise clamped to [<see cref="MinClaimHeartbeat"/>, <see cref="MaxClaimHeartbeat"/>].
    /// </summary>
    internal static TimeSpan ClaimHeartbeat(int seconds)
    {
        if (seconds <= 0)
        {
            return MaxClaimHeartbeat;
        }

        var interval = TimeSpan.FromSeconds(seconds);
        return interval < MinClaimHeartbeat ? MinClaimHeartbeat : interval > MaxClaimHeartbeat ? MaxClaimHeartbeat : interval;
    }

    /// <summary>The claim owner of one delivery of <paramref name="jobId"/>: <c>{jobId:N}.{nonce:N}</c>.</summary>
    public static string ClaimOwner(Guid jobId) => $"{jobId:N}.{Guid.NewGuid():N}";

    private const int MaxConcurrencyRetries = 3;

    private static readonly string[] RunColumns =
    [
        RunRequest, RunJobType, RunStatus, RunCurrentStage, RunState, RunCorrelation, RunHarnessKey, RunEngineExecution, RowVersionColumn,
    ];

    private static readonly string[] RequestColumns = [RequestIntakeStage, RequestType, RequestChannel, RequestCurrentRun, "statecode", RowVersionColumn];

    // The admin reads (task 023) have their OWN column lists, so the orchestrator's read (RunColumns) never asks for the re-drive columns:
    // a stamp where they are not created yet fails an admin read only, never a run.
    private static readonly string[] AdminListColumns =
    [
        RunRequest, RunJobType, RunStatus, RunCurrentStage, RunHarnessKey, RunCorrelation, RunErrorCode, RunErrorMessage,
        RunStarted, RunCompleted, RunCreatedOn, RunRedriveCount, RunLastRedrive,
    ];

    private static readonly string[] AdminDetailColumns = [.. AdminListColumns, RunModifiedOn, RunEngineExecution, RunState, RowVersionColumn];

    // The status read (task 024) has its own narrow list: never the admin-attention columns (sprk_errorcode, sprk_errormessage) or the
    // re-drive columns, so a requester-facing answer cannot carry them even by mistake.
    private static readonly string[] StatusColumns =
    [
        RunRequest, RunJobType, RunStatus, RunCurrentStage, RunState, RunCreatedOn, RunStarted, RunCompleted,
    ];

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly SignalEvaluationTrigger _signals;
    private readonly IntakeStatusNotifier _statusEmails;
    private readonly TimeProvider _time;
    private readonly ILogger<IntakeRunStore> _logger;

    public IntakeRunStore(
        IGenericEntityService entities, IRecordOwnershipResolver ownership, SignalEvaluationTrigger signals, IntakeStatusNotifier statusEmails,
        TimeProvider time, ILogger<IntakeRunStore> logger)
    {
        _signals = signals ?? throw new ArgumentNullException(nameof(signals));
        _statusEmails = statusEmails ?? throw new ArgumentNullException(nameof(statusEmails));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The deterministic run id of one pass over a request: the same door key always names the same run (FR-07b).</summary>
    public static Guid RunIdFor(Guid requestId, string passKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(passKey);
        return NameGuid($"intake-run|{requestId:N}|{passKey}");
    }

    /// <summary>
    /// A name-based Guid (SHA-256 of the UTF-8 name, version 5 layout): the one helper behind <see cref="RunIdFor"/> and the Console door's
    /// request and document ids (task 022), so every deterministic intake id is made the same way. The same name always gives the same id.
    /// </summary>
    internal static Guid NameGuid(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 (name-based) in the Guid byte layout
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    /// <summary>
    /// Creates the run row for a door (Front Door 021, Console 022, email 040, Copilot 044): job type Intake run, status
    /// Pending, the request as an <see cref="EntityReference"/>, and the content document ids in the state. Idempotent:
    /// the id is <see cref="RunIdFor"/>, and a row that already exists for the same request is returned, not duplicated.
    /// <para><b>Owner (unified-access-control-r2 task 146, write-path invariant I-2).</b> The run is a child of its request:
    /// its owner team comes from <see cref="IRecordOwnershipResolver"/> over the row's lookups (secure-if-any, so a request
    /// filed under a secure record gives its run the named Secure team), and a refusal creates nothing.</para>
    /// </summary>
    /// <exception cref="InvalidOperationException">A row with that id exists but belongs to another request or is not an intake run.</exception>
    /// <exception cref="IntakeRunOwnerRefusedException">No owner team resolves for the request; no row was written.</exception>
    public virtual async Task<Guid> CreateRunAsync(
        Guid requestId,
        string passKey,
        IReadOnlyList<Guid> contentDocumentIds,
        string correlationId,
        Guid? initiatedBy,
        CancellationToken ct,
        IntakeRunSeed? seed = null) =>
        (await TryCreateRunAsync(requestId, passKey, contentDocumentIds, correlationId, initiatedBy, ct, seed).ConfigureAwait(false)).RunId;

    /// <summary>
    /// <see cref="CreateRunAsync"/>, reporting whether THIS call wrote the row (task 021 review): <see cref="IntakeRunCreation.Created"/> is
    /// false when the row already existed for the same request (a retry, or a concurrent door call that created it first). Such a row
    /// holds the other caller's state, not <paramref name="seed"/>; a door that seeds the run compares it before acting on it.
    /// </summary>
    /// <exception cref="InvalidOperationException">A row with that id exists but belongs to another request or is not an intake run.</exception>
    /// <exception cref="IntakeRunOwnerRefusedException">No owner team resolves for the request; no row was written.</exception>
    public virtual async Task<IntakeRunCreation> TryCreateRunAsync(
        Guid requestId,
        string passKey,
        IReadOnlyList<Guid> contentDocumentIds,
        string correlationId,
        Guid? initiatedBy,
        CancellationToken ct,
        IntakeRunSeed? seed = null)
    {
        var runId = RunIdFor(requestId, passKey);
        var state = new IntakeRunState { ContentDocumentIds = contentDocumentIds.Distinct().ToList() };
        if (seed is not null)
        {
            // Task 021c-5: what the door decided before the run starts (the ticked subjects, the picker's cached classifications, the
            // asserted subjects and the requester's bounded notes). Classify keeps the subjects and skips the classified documents.
            state.SubjectDocumentIds = seed.SubjectDocumentIds is { Count: > 0 } subjects ? subjects.ToList() : null;
            state.Classifications = seed.Classifications is { Count: > 0 } known ? new Dictionary<Guid, IntakeClassification?>(known) : null;
            state.AssertedSubjectIds = seed.AssertedSubjectIds is { Count: > 0 } asserted ? asserted.ToList() : null;
            state.AssertionReasons = seed.AssertionReasons is { Count: > 0 } reasons ? new Dictionary<Guid, string>(reasons) : null;
        }

        var entity = new Entity(RunEntity, runId)
        {
            [RunName] = $"Intake run {runId:N}",
            [RunJobType] = new OptionSetValue((int)ProcessingJobType.IntakeRun),
            [RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Pending),
            [RunRequest] = new EntityReference(RequestEntity, requestId),
            [RunCorrelation] = correlationId,
            [RunIdempotencyKey] = $"intake-run-{runId:N}",
            [RunState] = Serialize(state, runId),
        };
        if (initiatedBy is { } user && user != Guid.Empty)
        {
            entity[RunInitiatedBy] = new EntityReference("systemuser", user);
        }

        var owner = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(entity), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
        {
            _logger.LogWarning("Intake run {RunId} not created: no owner resolved for request {RequestId} ({ReasonCode})",
                runId, requestId, owner.RefusalCode);
            throw new IntakeRunOwnerRefusedException(runId, owner.RefusalCode ?? "record_owner_unresolved");
        }

        entity["ownerid"] = new EntityReference("team", owner.OwningTeamId!.Value);
        owner.StampCreatorOn(entity);

        try
        {
            await _entities.CreateAsync(entity, ct).ConfigureAwait(false);
            return new IntakeRunCreation(runId, Created: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A duplicate create (the door retried) fails on the primary key: the run already exists. Anything else rethrows.
            var existing = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (existing is null)
            {
                throw;
            }

            if (existing.RequestId != requestId || existing.JobType != (int)ProcessingJobType.IntakeRun)
            {
                throw new InvalidOperationException($"Run {runId} exists but is not this request's intake run.");
            }

            return new IntakeRunCreation(runId, Created: false);
        }
    }

    /// <summary>Reads the run; null when it does not exist.</summary>
    public virtual async Task<IntakeRunSnapshot?> ReadRunAsync(Guid runId, CancellationToken ct)
    {
        var row = await RetrieveOrNullAsync(RunEntity, runId, RunColumns, ct).ConfigureAwait(false);
        return row is null ? null : ToRunSnapshot(row);
    }

    /// <summary>Task 041: the person the run records as its initiator, or null.</summary>
    public virtual async Task<Guid?> ReadRunInitiatorAsync(Guid runId, CancellationToken ct) =>
        (await _entities.RetrieveAsync(RunEntity, runId, [RunInitiatedBy], ct).ConfigureAwait(false)).GetAttributeValue<EntityReference>(RunInitiatedBy)?.Id;

    // ── Admin (task 023, FR-15) ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One page of intake runs, newest first, optionally of one status and one current stage. Only rows of job type Intake run are ever
    /// read (an Office row never appears, FR-06b); <see cref="IntakeRunAdminView.State"/> is not read.
    /// </summary>
    /// <param name="status">A <see cref="ProcessingJobStatus"/> value, or null for every status.</param>
    /// <param name="stage">An <see cref="IntakeRunStage"/> name (<c>sprk_currentstage</c>), or null for every stage.</param>
    /// <param name="page">1-based.</param>
    public virtual async Task<IntakeRunAdminPage> ListRunsAsync(int? status, string? stage, int pageSize, int page, CancellationToken ct)
    {
        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(AdminListColumns),
            PageInfo = new PagingInfo { Count = pageSize, PageNumber = page },
        };
        query.Criteria.AddCondition(RunJobType, ConditionOperator.Equal, (int)ProcessingJobType.IntakeRun);
        if (status is { } s)
        {
            query.Criteria.AddCondition(RunStatus, ConditionOperator.Equal, s);
        }

        if (!string.IsNullOrWhiteSpace(stage))
        {
            query.Criteria.AddCondition(RunCurrentStage, ConditionOperator.Equal, stage);
        }

        // The primary id breaks ties, so a page boundary never repeats or skips rows created in the same instant.
        query.Orders.Add(new OrderExpression(RunCreatedOn, OrderType.Descending));
        query.Orders.Add(new OrderExpression(RunPrimaryId, OrderType.Descending));

        var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return new IntakeRunAdminPage(result.Entities.Select(row => ToAdminView(row, withState: false)).ToList(), result.MoreRecords);
    }

    /// <summary>
    /// Task 041: the requests a person started from an email that have no current run and have not ended, oldest first. Such a request waits for
    /// somebody to accept the email again, or to end it. One whose accept is still under way is among them; its creation time tells.
    /// </summary>
    public virtual async Task<IReadOnlyList<IntakeRequestWithoutRun>> ListAcceptedWithoutRunAsync(int max, CancellationToken ct)
    {
        var query = new QueryExpression(RequestEntity)
        {
            ColumnSet = new ColumnSet(IntakeRequestSubmitService.RequestCommunication, RequestIntakeStage, "statecode", RunCreatedOn),
            TopCount = MaxWithoutRunRead,
        };
        query.Criteria.AddCondition(RequestChannel, ConditionOperator.Equal, IntakeChannels.Console);
        query.Criteria.AddCondition(IntakeRequestSubmitService.RequestCommunication, ConditionOperator.NotNull);
        query.Criteria.AddCondition(RequestCurrentRun, ConditionOperator.Null);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Orders.Add(new OrderExpression(RunCreatedOn, OrderType.Ascending));

        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        return [.. rows.Where(row => !HasEnded(row)).Take(max).Select(row => new IntakeRequestWithoutRun(
            row.Id, row.GetAttributeValue<EntityReference>(IntakeRequestSubmitService.RequestCommunication).Id, AsUtc(row.GetAttributeValue<DateTime?>(RunCreatedOn))))];
    }

    /// <summary>More than are listed: a request whose stage has ended is left out after the read.</summary>
    private const int MaxWithoutRunRead = 500;

    /// <summary>The run with its stored state; null when it does not exist or is not an intake run (an Office row is never returned).</summary>
    public virtual async Task<IntakeRunAdminView?> ReadRunAdminAsync(Guid runId, CancellationToken ct)
    {
        var row = await RetrieveOrNullAsync(RunEntity, runId, AdminDetailColumns, ct).ConfigureAwait(false);
        return row is null || row.GetAttributeValue<OptionSetValue>(RunJobType)?.Value != (int)ProcessingJobType.IntakeRun
            ? null
            : ToAdminView(row, withState: true);
    }

    /// <summary>
    /// The re-drive marker (task 023, FR-15 b): increments <c>sprk_redrivecount</c> (empty reads as 0) and stamps <c>sprk_lastredriveon</c>,
    /// conditional on the row version read, and BEFORE the message is re-driven, so a re-drive that then fails still shows that one was
    /// tried. A terminal run (Completed, Failed, Cancelled) is never marked, and the check is repeated on every re-read: a run that
    /// finished while the marker was retried is refused. Only those two columns are written, never the state, so a live delivery's claim
    /// is untouched (its next write re-reads on the new version). Only for a hold that waits for a decision
    /// (<see cref="IntakeRunHold.AwaitsDecision"/>) is the state in the same write: who decided, and whether the run finishes without
    /// documents. The first decision stands: another person's re-drive of that hold is <see cref="IntakeRedriveMarkOutcome.NotHeld"/>, and
    /// only the same decision by the same person is taken again (its job may not have been sent). A decision that no delivery took up within
    /// <see cref="ClaimLease"/> can be made anew.
    /// </summary>
    /// <param name="requireHeld">
    /// True for the run re-drive (#3353): the run must also be held for an administrator, checked on every re-read, so a run that was
    /// resumed while the marker was retried is refused (<see cref="IntakeRedriveMarkOutcome.NotHeld"/>). False for the DLQ re-drive, whose
    /// message is the run's own delivery.
    /// </param>
    /// <param name="decidedBy">With <paramref name="requireHeld"/>: the administrator's Entra object id.</param>
    /// <param name="withoutDocuments">Finish the run without documents. Needs <paramref name="decidedBy"/>; refused for any hold that does not
    /// wait for that decision (<see cref="IntakeRedriveMarkOutcome.NotAwaitingDecision"/>).</param>
    public virtual async Task<IntakeRedriveMark> RecordRedriveAsync(
        Guid runId, CancellationToken ct, bool requireHeld = false, string? decidedBy = null, bool withoutDocuments = false)
    {
        if (withoutDocuments && (!requireHeld || string.IsNullOrWhiteSpace(decidedBy)))
        {
            throw new ArgumentException("A run finishes without documents only by a named administrator's re-drive of the held run.", nameof(decidedBy));
        }

        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAdminAsync(runId, ct).ConfigureAwait(false);
            if (run is null)
            {
                return new IntakeRedriveMark(IntakeRedriveMarkOutcome.NotFound);
            }

            if (IsTerminalStatus(run.Status))
            {
                return new IntakeRedriveMark(IntakeRedriveMarkOutcome.Terminal);
            }

            if (requireHeld && (run.StateUnreadable || run.State?.Held is null))
            {
                return new IntakeRedriveMark(IntakeRedriveMarkOutcome.NotHeld);
            }

            if (run.RowVersion is null)
            {
                // A conditional write needs the version it is conditional on: never mark unconditionally (fail closed).
                return new IntakeRedriveMark(IntakeRedriveMarkOutcome.Changed);
            }

            var next = run.RedriveCount + 1;
            var now = _time.GetUtcNow();
            var write = new Dictionary<string, object> { [RunRedriveCount] = next, [RunLastRedrive] = now.UtcDateTime };
            if (requireHeld && run.State is { Held: { } held } state)
            {
                if (!held.AwaitsDecision)
                {
                    if (withoutDocuments)
                    {
                        return new IntakeRedriveMark(IntakeRedriveMarkOutcome.NotAwaitingDecision);
                    }
                }
                else if (held.DecidedAt is { } decidedAt && now - decidedAt < ClaimLease
                    && (held.DecidedBy != decidedBy || (state.WithoutDocuments is not null) != withoutDocuments))
                {
                    return new IntakeRedriveMark(IntakeRedriveMarkOutcome.NotHeld);
                }
                else
                {
                    state.Held = held with { DecidedBy = decidedBy, DecidedAt = now };
                    state.WithoutDocuments = withoutDocuments ? new IntakeWithoutDocuments(decidedBy!, now) : null;
                    write[RunState] = Serialize(state, runId);
                }
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion, write, ct).ConfigureAwait(false);
                return new IntakeRedriveMark(IntakeRedriveMarkOutcome.Marked, next);
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // The live delivery or an engine completion wrote in between: read again and decide again.
            }
            catch (System.Data.DBConcurrencyException)
            {
                return new IntakeRedriveMark(IntakeRedriveMarkOutcome.Changed);
            }
        }
    }

    /// <summary>
    /// Every intake run of one request, oldest first (task 024, FR-16), with its stored state. Only rows of job type Intake run linked to the
    /// request are read (an Office row never appears, FR-06b), and only the status columns: never the admin-attention text or the re-drive
    /// columns. A read fault propagates.
    /// </summary>
    public virtual async Task<IReadOnlyList<IntakeRunAdminView>> ListRequestRunsAsync(Guid requestId, CancellationToken ct)
    {
        var query = new QueryExpression(RunEntity) { ColumnSet = new ColumnSet(StatusColumns) };
        query.Criteria.AddCondition(RunRequest, ConditionOperator.Equal, requestId);
        query.Criteria.AddCondition(RunJobType, ConditionOperator.Equal, (int)ProcessingJobType.IntakeRun);
        query.Orders.Add(new OrderExpression(RunCreatedOn, OrderType.Ascending));
        query.Orders.Add(new OrderExpression(RunPrimaryId, OrderType.Ascending));

        var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return result.Entities.Select(row => ToAdminView(row, withState: true)).ToList();
    }

    private static IntakeRunAdminView ToAdminView(Entity row, bool withState)
    {
        IntakeRunState? state = null;
        var unreadable = false;
        if (withState)
        {
            try
            {
                state = IntakeRunState.Parse(row.GetAttributeValue<string>(RunState), row.Id);
            }
            catch (System.Text.Json.JsonException)
            {
                unreadable = true;
            }
        }

        return new IntakeRunAdminView
        {
            RunId = row.Id,
            RequestId = row.GetAttributeValue<EntityReference>(RunRequest)?.Id,
            Status = row.GetAttributeValue<OptionSetValue>(RunStatus)?.Value,
            CurrentStage = row.GetAttributeValue<string>(RunCurrentStage),
            HarnessKey = row.GetAttributeValue<string>(RunHarnessKey),
            CorrelationId = row.GetAttributeValue<string>(RunCorrelation),
            ErrorCode = row.GetAttributeValue<string>(RunErrorCode),
            ErrorMessage = row.GetAttributeValue<string>(RunErrorMessage),
            CreatedOn = AsUtc(row.GetAttributeValue<DateTime?>(RunCreatedOn)),
            StartedOn = AsUtc(row.GetAttributeValue<DateTime?>(RunStarted)),
            CompletedOn = AsUtc(row.GetAttributeValue<DateTime?>(RunCompleted)),
            ModifiedOn = AsUtc(row.GetAttributeValue<DateTime?>(RunModifiedOn)),
            RedriveCount = row.GetAttributeValue<int?>(RunRedriveCount) ?? 0,
            LastRedriveOn = AsUtc(row.GetAttributeValue<DateTime?>(RunLastRedrive)),
            EngineExecutionId = row.GetAttributeValue<string>(RunEngineExecution),
            State = state,
            StateUnreadable = unreadable,
            RowVersion = row.RowVersion
                ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], CultureInfo.InvariantCulture) : null),
        };
    }

    /// <summary>Dataverse returns UTC instants; a value of unspecified kind is read as UTC, never as the server's local time.</summary>
    private static DateTimeOffset? AsUtc(DateTime? value) =>
        value is { } v ? new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)) : null;

    /// <summary>Whether a request row (its stage and <c>statecode</c> read) is closed, returned or inactive.</summary>
    internal static bool HasEnded(Entity request) =>
        request.GetAttributeValue<OptionSetValue>(RequestIntakeStage)?.Value is IntakeRequestStages.Closed or IntakeRequestStages.Returned
        || request.GetAttributeValue<OptionSetValue>("statecode") is { Value: not 0 };

    /// <summary>Reads the request; null when it does not exist.</summary>
    public virtual async Task<IntakeRequestSnapshot?> ReadRequestAsync(Guid requestId, CancellationToken ct)
    {
        var row = await RetrieveOrNullAsync(RequestEntity, requestId, RequestColumns, ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        return new IntakeRequestSnapshot
        {
            RequestId = requestId,
            IntakeStage = row.GetAttributeValue<OptionSetValue>(RequestIntakeStage)?.Value,
            RequestType = row.GetAttributeValue<OptionSetValue>(RequestType)?.Value,
            Channel = row.GetAttributeValue<OptionSetValue>(RequestChannel)?.Value,
            CurrentRunId = row.GetAttributeValue<EntityReference>(RequestCurrentRun)?.Id,
            IsEnded = HasEnded(row),
            RowVersion = row.RowVersion
                ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], CultureInfo.InvariantCulture) : null),
        };
    }

    /// <summary>True when the document exists, is active and is filed on the request (<c>sprk_relatedservicerequest</c>).</summary>
    public virtual async Task<bool> IsRequestContentAsync(Guid requestId, Guid documentId, CancellationToken ct)
    {
        var row = await RetrieveOrNullAsync(DocumentEntity, documentId, ["statecode", DocumentRequest], ct).ConfigureAwait(false);
        return row is not null
            && (row.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == 0
            && row.GetAttributeValue<EntityReference>(DocumentRequest)?.Id == requestId;
    }

    /// <summary>
    /// Task 021c-4 (design §1, document gate): true only when the document exists, is active, is filed on the request
    /// (<c>sprk_relatedservicerequest</c>) AND was created by <paramref name="requester"/>. Task 021c-5 (uac-r2 ruling): "created by" is
    /// the upload writer's own creator rule (<see cref="ExternalDataService.CreatorOf"/>, the rule <c>StampCreator</c> applies), never
    /// either column. A run's outputs are filed on the request too but are created app-only with no creator stamp, so they are refused.
    /// A requester the rule names no column for (neither kind, an empty id) is always refused.
    /// </summary>
    /// <remarks>This gate only narrows: the record gate (Create on the request) runs first and is the grant. The classify and submit routes
    /// follow it with the download route's single-document readable check (secure-root rule, document narrowing, invoice hiding).</remarks>
    public virtual async Task<bool> IsRequesterContentAsync(Guid requestId, Guid documentId, CallerPrincipal requester, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requester);
        if (ExternalDataService.CreatorOf(requester) is not { } creator)
        {
            return false;
        }

        // Fail closed: a row whose state was not returned is not taken as active (an authorization gate, unlike the run's own check).
        var row = await RetrieveOrNullAsync(DocumentEntity, documentId, ["statecode", DocumentRequest, creator.Column], ct).ConfigureAwait(false);
        return row is not null
            && row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0
            && row.GetAttributeValue<EntityReference>(DocumentRequest)?.Id == requestId
            && row.GetAttributeValue<EntityReference>(creator.Column)?.Id == creator.Id;
    }

    /// <summary>The document's creator contact (<c>sprk_createdbycontact</c>), stamped by the external upload (task 030).</summary>
    internal const string DocumentCreatedByContact = ExternalDataService.CreatedByContactColumn;

    /// <summary>The document's creator person (<c>sprk_createdbyperson</c>), stamped by the external upload for a systemuser caller.</summary>
    internal const string DocumentCreatedByPerson = RecordCreatorPersonColumn.LogicalName;

    /// <summary>
    /// Task 021c-5 (design §2): the requester's other active documents filed on the request, by the same creator rule as
    /// <see cref="IsRequesterContentAsync"/>, oldest first, at most <paramref name="max"/>. The Front Door run lists them as content (never
    /// reviewed). Empty for a requester the rule names no column for. A read fault propagates.
    /// </summary>
    public virtual async Task<IReadOnlyList<Guid>> ListRequesterContentAsync(Guid requestId, CallerPrincipal requester, int max, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requester);
        if (max < 1 || ExternalDataService.CreatorOf(requester) is not { } creator)
        {
            return [];
        }

        var query = new QueryExpression(DocumentEntity) { ColumnSet = new ColumnSet(DocumentRequest) };
        query.Criteria.AddCondition(DocumentRequest, ConditionOperator.Equal, requestId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition(creator.Column, ConditionOperator.Equal, creator.Id);
        query.Orders.Add(new OrderExpression("createdon", OrderType.Ascending));
        query.Orders.Add(new OrderExpression(DocumentEntity + "id", OrderType.Ascending));
        query.PageInfo = new PagingInfo { Count = max, PageNumber = 1 };

        var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return result.Entities.Select(row => row.Id).Take(max).ToList();
    }

    /// <summary>
    /// Task 021c-5 (design §2, Q3): makes the request an intake request of <paramref name="channel"/> at Submitted, with that channel's
    /// "send email updates" default (<see cref="IntakeChannels.DefaultSendEmailUpdates"/>). Idempotent: a request already at Submitted on
    /// that channel is left as it is (a retried submit). Conditional on the row version; a concurrent change is re-read.
    /// </summary>
    /// <returns>
    /// <see cref="IntakeRequestOpenOutcome.Open"/> when the request is (now) Submitted on <paramref name="channel"/>;
    /// <see cref="IntakeRequestOpenOutcome.Elsewhere"/> when it already has another stage or channel (nothing written);
    /// <see cref="IntakeRequestOpenOutcome.Missing"/> when it does not exist.
    /// </returns>
    public virtual async Task<IntakeRequestOpenOutcome> OpenRequestAsync(Guid requestId, int channel, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var request = await ReadRequestAsync(requestId, ct).ConfigureAwait(false);
            if (request is null)
            {
                return IntakeRequestOpenOutcome.Missing;
            }

            if (request.IntakeStage is { } stage)
            {
                return stage == IntakeRequestStages.Submitted && request.Channel == channel
                    ? IntakeRequestOpenOutcome.Open
                    : IntakeRequestOpenOutcome.Elsewhere;
            }

            if (request.RowVersion is null)
            {
                throw new InvalidOperationException($"Request {requestId}: no row version was read; it is not written unconditionally.");
            }

            // Task 010 columns: sprk_intakestage is column-secured; this write is app-only as the BFF application user, its writer.
            var fields = new Dictionary<string, object>
            {
                [RequestIntakeStage] = new OptionSetValue(IntakeRequestStages.Submitted),
                [RequestChannel] = new OptionSetValue(channel),
                [IntakeStatusNotifier.RequestSendEmailUpdates] = IntakeChannels.DefaultSendEmailUpdates(channel),
            };
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RequestEntity, requestId, request.RowVersion, fields, ct).ConfigureAwait(false);
                return IntakeRequestOpenOutcome.Open;
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // Changed since the read: decide again on the new row.
            }
        }
    }

    /// <summary>
    /// Task 021c-5: points the request at <paramref name="runId"/> (<c>sprk_currentrun</c>) as soon as the door created it, before its
    /// first job runs, so "the request has a run" is true from the create on (the classify route's 409). The same rule as the Receive
    /// write: only when the request has no current run, or its current run is gone or terminal. No stage change and no status email.
    /// </summary>
    /// <param name="refuseEnded">Task 040: false for a request that has ended (<see cref="IntakeRequestSnapshot.IsEnded"/>), decided on the row
    /// the write is conditional on. For a run that would reopen it.</param>
    /// <returns>True when the run is (now) the request's current run.</returns>
    public virtual async Task<bool> MakeCurrentRunAsync(Guid requestId, Guid runId, CancellationToken ct, bool refuseEnded = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            var request = await ReadRequestAsync(requestId, ct).ConfigureAwait(false);
            if (request is null || (refuseEnded && request.IsEnded))
            {
                return false;
            }

            if (request.CurrentRunId == runId)
            {
                return true;
            }

            if (!await CanBecomeCurrentAsync(request.CurrentRunId, ct).ConfigureAwait(false))
            {
                return false;
            }

            if (request.RowVersion is null)
            {
                throw new InvalidOperationException($"Request {requestId}: no row version was read; it is not written unconditionally.");
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RequestEntity, requestId, request.RowVersion,
                    new Dictionary<string, object> { [RequestCurrentRun] = new EntityReference(RunEntity, runId) }, ct).ConfigureAwait(false);
                return true;
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
            }
        }
    }

    /// <summary>
    /// Takes the run's claim for <paramref name="owner"/> (step 0). Returns the stored state with the claim, or null when
    /// another live delivery holds it or wrote the row since <paramref name="run"/> was read (nothing written).
    /// </summary>
    public virtual async Task<IntakeRunState?> TryClaimAsync(IntakeRunSnapshot run, string owner, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var now = _time.GetUtcNow();
        if (run.State.Claim is { } held && !CanTakeOver(held, owner, now))
        {
            _logger.LogInformation("Intake run {RunId}: claimed by another delivery; not taken", run.RunId);
            return null;
        }

        if (run.RowVersion is null)
        {
            // A conditional write needs the version it is conditional on: never claim unconditionally (fail closed).
            _logger.LogWarning("Intake run {RunId}: no row version was read; the claim cannot be taken atomically", run.RunId);
            return null;
        }

        var state = run.State;
        state.Claim = new IntakeRunClaim(owner, now);
        var write = new Dictionary<string, object>();
        if (state.Held is not null)
        {
            // A held run that is delivered again (replay, re-drive) is being worked on: its attention text is cleared. If
            // the cause is still there, the delivery holds it again with fresh text.
            state.Held = null;
            write[RunErrorCode] = DBNull.Value;
            write[RunErrorMessage] = DBNull.Value;
        }

        write[RunState] = Serialize(state, run.RunId);
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, run.RunId, run.RowVersion, write, ct).ConfigureAwait(false);
            return state;
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Intake run {RunId}: changed since it was read; not claimed", run.RunId);
            return null;
        }
    }

    /// <summary>
    /// One fenced run write: re-read, refuse unless <paramref name="owner"/> still holds the claim, apply
    /// <paramref name="mutate"/> to the stored state, write the state and <paramref name="fields"/> conditionally.
    /// <paramref name="release"/> clears the claim in the same write (the last write of a delivery).
    /// </summary>
    /// <returns>The state as written.</returns>
    /// <exception cref="IntakeClaimLostException">The run is gone or another delivery holds it; nothing was written.</exception>
    public virtual async Task<IntakeRunState> WriteRunAsync(
        Guid runId,
        string owner,
        Action<IntakeRunState>? mutate,
        IReadOnlyDictionary<string, object>? fields,
        bool release,
        CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || run.State.Claim?.Owner != owner || run.RowVersion is null)
            {
                throw new IntakeClaimLostException(runId);
            }

            var state = run.State;
            mutate?.Invoke(state);

            // Released in the last write; otherwise refreshed, so a takeover only happens after the holder fell silent.
            state.Claim = release ? null : new IntakeRunClaim(owner, _time.GetUtcNow());

            var write = new Dictionary<string, object> { [RunState] = Serialize(state, runId) };
            if (fields is not null)
            {
                foreach (var (column, value) in fields)
                {
                    write[column] = value;
                }
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion, write, ct).ConfigureAwait(false);
                return state;
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // Another writer (the engine completion) wrote in between; a takeover is caught by the claim check on the re-read.
            }
            catch (System.Data.DBConcurrencyException)
            {
                throw new IntakeClaimLostException(runId);
            }
        }
    }

    /// <summary>
    /// The heartbeat (review F1): refreshes <paramref name="owner"/>'s claim time and nothing else, through the same fenced,
    /// row-version-conditional write as every other run write (<see cref="WriteRunAsync"/>).
    /// </summary>
    /// <exception cref="IntakeClaimLostException">Another delivery took the run over; nothing was written.</exception>
    public virtual Task RefreshClaimAsync(Guid runId, string owner, CancellationToken ct) =>
        WriteRunAsync(runId, owner, mutate: null, fields: null, release: false, ct);

    /// <summary>Clears this owner's claim, if it still holds it. Best effort: an unreleased claim expires after <see cref="ClaimLease"/>.</summary>
    public virtual async Task ReleaseClaimAsync(Guid runId, string owner, CancellationToken ct)
    {
        var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (run?.State.Claim?.Owner != owner || run.RowVersion is null)
        {
            return;
        }

        run.State.Claim = null;
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion,
                new Dictionary<string, object> { [RunState] = Serialize(run.State, run.RunId) }, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            // Someone wrote since the read; the claim expires on its own.
        }
    }

    /// <summary>
    /// The engine completion's write (task 014): records the result of the external step the run is awaiting and clears
    /// the wait, conditionally on the version read. The caller then enqueues an <c>IntakeRun</c> job to continue the run.
    /// </summary>
    /// <param name="expectedExecutionId">
    /// When set, the run's <see cref="IntakeRunSnapshot.EngineExecutionId"/> must equal it, checked on the same read the write is
    /// conditional on: a completion of an older dispatch attempt never records its result against a newer one (task 014).
    /// </param>
    /// <returns>
    /// False (nothing written) when the run is gone, terminal, or not awaiting <paramref name="step"/> as a DISPATCHED step
    /// (<see cref="IntakeAwaitingStep.Dispatched"/>), the step already has a result, or the execution id differs.
    /// </returns>
    /// <remarks>
    /// The orchestrator writes <c>Awaiting = {step, Dispatched: false}</c> before it sends, and the dispatched flag and the execution
    /// id in ONE write after it (review F1). Until then the execution id still names the previous dispatch, so a redelivered
    /// completion of that previous dispatch must not be recorded against the step now being sent: only a run awaiting a dispatched
    /// <paramref name="step"/> accepts a result, and the execution id then belongs to that dispatch.
    /// </remarks>
    /// <param name="acceptUnrecordedExecution">
    /// True for the timeout of a repair step (task 015b), which records a skip instead of holding: as in
    /// <see cref="StopAwaitedStepAsync"/>, a dispatch whose execution id was never recorded still applies, but only while the run's execution
    /// column is EMPTY and the dispatch is the step's current attempt. <paramref name="expectedExecutionId"/> is then required.
    /// </param>
    public virtual async Task<bool> RecordExternalStepResultAsync(
        Guid runId, string step, IntakeHarnessResultReference result, CancellationToken ct, string? expectedExecutionId = null,
        bool acceptUnrecordedExecution = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        ArgumentNullException.ThrowIfNull(result);
        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || run.RowVersion is null || IsTerminalStatus(run.Status))
            {
                return false;
            }

            var applies = acceptUnrecordedExecution && expectedExecutionId is not null
                ? AwaitsDispatch(run, step, expectedExecutionId, acceptUnrecordedExecution: true)
                : run.State.Awaiting is { Dispatched: true } awaiting && awaiting.Step == step && !run.State.Steps.ContainsKey(step)
                    && (expectedExecutionId is null
                        || (run.EngineExecutionId == expectedExecutionId && ExecutionBelongsToStep(run.State, step, expectedExecutionId)));
            if (!applies)
            {
                return false;
            }

            run.State.Steps[step] = result;
            run.State.Awaiting = null;
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion,
                    new Dictionary<string, object> { [RunState] = Serialize(run.State, run.RunId) }, ct).ConfigureAwait(false);
                return true;
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
            }
        }
    }

    /// <summary>
    /// Stops the run's wait on an external step without a result (task 014): <see cref="IntakeExternalStopKind.Hold"/> (a failed
    /// <c>check_outputs</c>, a plan that does not fit, the hard timeout: status stays In Progress, admin-attention text, nothing
    /// continues, an administrator re-drives it) or <see cref="IntakeExternalStopKind.Fail"/> (an unreadable draft: terminal Failed
    /// with the code, the request moved to Needs triage so a person sees it).
    /// </summary>
    /// <remarks>
    /// <para><b>Bound to its dispatch (review F1).</b> Applies only while the run awaits <paramref name="step"/> as a DISPATCHED step
    /// whose execution id is <paramref name="executionId"/> (the engine request's key), and is not already held. A completion or
    /// timeout of an older attempt, of a step the run has left, of a step whose dispatch is not recorded yet (the orchestrator
    /// marks it awaiting before the send and records the dispatch after), or of a run an administrator is looking at, changes
    /// nothing. A run a live delivery holds is <see cref="IntakeExternalWriteResult.Busy"/> (the caller retries), so this never
    /// writes under the orchestrator's claim. The step stays unrecorded and the wait is cleared: a re-driven run dispatches the
    /// step again (under a new attempt).</para>
    /// <para><b>Order.</b> The first write is conditional on the version read and is the fence: it clears the wait and puts the run
    /// on hold, so a result recorded since the read makes it fail and the decision is taken again on the new row. Only after it
    /// succeeded is a <see cref="IntakeExternalStopKind.Fail"/> carried on: the request moves to Needs triage, then the terminal
    /// status is written LAST. A crash in between leaves the run held (visible to an administrator) and the request in triage,
    /// never a request in triage whose run is still waiting.</para>
    /// </remarks>
    /// <param name="step">The awaited step the dispatch belongs to (an engine step is named by its operation).</param>
    /// <param name="acceptUnrecordedExecution">
    /// True for the timeout: a dispatch whose execution id was never recorded still times out, but only while the run's execution
    /// column is EMPTY and the dispatch is the step's current attempt; a column naming another dispatch is that dispatch's wait, not
    /// this one's.
    /// </param>
    public virtual async Task<IntakeExternalWriteResult> StopAwaitedStepAsync(
        Guid runId, string step, string executionId, bool acceptUnrecordedExecution, IntakeExternalStop stop, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        ArgumentNullException.ThrowIfNull(stop);
        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || run.RowVersion is null || IsTerminalStatus(run.Status) || run.State.Held is not null
                || !AwaitsDispatch(run, step, executionId, acceptUnrecordedExecution))
            {
                return IntakeExternalWriteResult.NotApplicable;
            }

            var now = _time.GetUtcNow();
            if (run.State.Claim is { } claim && now - claim.At < ClaimLease)
            {
                return IntakeExternalWriteResult.Busy;
            }

            run.State.Awaiting = null;
            run.State.Claim = null;
            run.State.Held = new IntakeRunHold(stop.Stage.ToString(), stop.Code, now);
            var fields = new Dictionary<string, object>
            {
                [RunCurrentStage] = stop.Stage.ToString(),
                [RunErrorCode] = stop.Code,
                [RunErrorMessage] = stop.Message,
                [RunState] = Serialize(run.State, run.RunId),
            };
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion, fields, ct).ConfigureAwait(false);
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // Changed since the read (a completion recorded, a claim taken): decide again on the new row. Nothing else was written.
                continue;
            }

            return stop.Kind == IntakeExternalStopKind.Fail
                ? await FailHeldRunAsync(run, stop, ct).ConfigureAwait(false)
                : IntakeExternalWriteResult.Written;
        }
    }

    /// <summary>
    /// The run awaits <paramref name="step"/> as a dispatched step whose execution id is <paramref name="executionId"/>; or, when
    /// <paramref name="acceptUnrecordedExecution"/>, awaits <paramref name="step"/> with no execution id recorded at all.
    /// </summary>
    private static bool AwaitsDispatch(IntakeRunSnapshot run, string step, string executionId, bool acceptUnrecordedExecution)
    {
        if (run.State.Awaiting is not { } awaiting || awaiting.Step != step || run.State.Steps.ContainsKey(step))
        {
            return false;
        }

        return ExecutionBelongsToStep(run.State, step, executionId)
            && ((awaiting.Dispatched && run.EngineExecutionId == executionId)
                || (acceptUnrecordedExecution && string.IsNullOrEmpty(run.EngineExecutionId) && IsCurrentAttempt(run.State, step, executionId)));
    }

    /// <summary>
    /// Task 015b-3a: an execution id that is an engine dispatch key must be a dispatch the step runs (its operation, and for an
    /// <c>operation.suffix</c> step its own attempt: <see cref="IntakeRunState.StepRunsDispatch"/>). An id of another shape carries no
    /// operation and keeps the earlier rule (only the exact-match check applies).
    /// </summary>
    private static bool ExecutionBelongsToStep(IntakeRunState state, string step, string executionId) =>
        !Engine.IntakeEngineDispatchId.TryParseKey(executionId, out var dispatch) || state.StepRunsDispatch(step, dispatch);

    /// <summary>
    /// #3353: with no execution id recorded, only the timeout of the step's CURRENT attempt applies. A leftover timeout of an earlier
    /// attempt (its send was never recorded either, and the run was re-driven onto the next attempt) must not hold the new one early.
    /// A state with no attempt for the step (written before attempts were stored) keeps the earlier step-only rule.
    /// </summary>
    private static bool IsCurrentAttempt(IntakeRunState state, string step, string executionId) =>
        !state.DispatchAttempts.TryGetValue(step, out var current)
        || !Engine.IntakeEngineDispatchId.TryParseKey(executionId, out var dispatch)
        || dispatch.DispatchAttempt == current;

    /// <summary>
    /// Finishes a <see cref="IntakeExternalStopKind.Fail"/> whose fence was written but whose second half did not complete (a fault or
    /// crash after the fence): the run is held with <paramref name="stop"/>'s code for the dispatch <paramref name="executionId"/>,
    /// awaits nothing and is not claimed. The request moves to Needs triage (idempotent) and the terminal status is written last.
    /// Anything else (a re-drive claimed it, another hold, another dispatch) is <see cref="IntakeExternalWriteResult.NotApplicable"/>.
    /// </summary>
    public virtual async Task<IntakeExternalWriteResult> FinishFencedFailAsync(Guid runId, string executionId, IntakeExternalStop stop, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        ArgumentNullException.ThrowIfNull(stop);
        if (stop.Kind != IntakeExternalStopKind.Fail)
        {
            throw new ArgumentException("Only a fail is finished after its fence.", nameof(stop));
        }

        var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (run is null || run.RowVersion is null || IsTerminalStatus(run.Status) || run.State.Awaiting is not null || run.State.Claim is not null
            || run.State.Held?.Code != stop.Code || run.EngineExecutionId != executionId)
        {
            return IntakeExternalWriteResult.NotApplicable;
        }

        return await FailHeldRunAsync(run, stop, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The one way a request is put into Needs triage and its team's Work Item raised (task 016 follow-up): the request's stage moves to
    /// Needs triage, then ONE <see cref="SignalTriggerKind.IntakeNeedsTriage"/> evaluation trigger about the request is sent (key
    /// <c>signal-eval-intake-needs-triage-{request}-{run}</c>). Shared by the orchestrator's triage step and the engine-fail path, so the
    /// item is raised the same way from both and never waits for the nightly pass.
    /// </summary>
    /// <remarks>
    /// <para><b>The stage is written once per run (task 016 review finding 3).</b> After the stage write the run records the
    /// <see cref="TriageStagedMarker"/> marker; a later pass of the same run (a retry, a re-drive after the run was held, a redelivered
    /// engine completion) finds it and does NOT write the stage again, it only re-sends the trigger (the same key). A stage check alone
    /// cannot tell these apart: In review is the stage both before triage and after <c>complete-triage</c>, so a re-drive that arrived
    /// after someone completed the triage would put the request back in Needs triage and raise a second Work Item. A crash between the
    /// stage write and the marker leaves no marker, so the next pass writes the stage again. That is usually the same value, because this
    /// path's own trigger was not sent yet; but the nightly pass can raise the item inside that window, and if someone completes the
    /// triage before the re-drive, the re-drive puts the request back in Needs triage (a known limit: two sequential writes, a crash
    /// between them, and a completion before the re-drive).</para>
    /// </remarks>
    /// <returns>
    /// False when the trigger was not queued (<see cref="SignalEvaluationTrigger.EnqueueAsync"/> never throws and answers false): the
    /// caller treats that as a retryable failure and never ends the run without its trigger. The stage write is idempotent and the
    /// trigger key is the same on every retry.
    /// </returns>
    public virtual async Task<bool> RaiseNeedsTriageAsync(Guid requestId, Guid runId, string? correlationId, CancellationToken ct)
    {
        var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (run?.State.Markers.ContainsKey(TriageStagedMarker) == true)
        {
            _logger.LogInformation("Intake run {RunId}: its triage stage was already written; only the trigger is sent again", runId);
        }
        else if (await WriteRequestStageAsync(requestId, runId, IntakeRequestStages.NeedsTriage, makeCurrentRun: false, IntakeStatusCycles.Triage, ct).ConfigureAwait(false))
        {
            await MarkContinuationEnqueuedAsync(runId, TriageStagedMarker, $"intake-triage-staged:{runId:N}", ct).ConfigureAwait(false);
        }

        return await _signals.EnqueueAsync(SignalTriggerKind.IntakeNeedsTriage, RequestEntity, requestId, runId, correlationId, ct).ConfigureAwait(false);
    }

    /// <summary>The run state marker written once its request's stage was moved to Needs triage (<see cref="RaiseNeedsTriageAsync"/>).</summary>
    internal const string TriageStagedMarker = "triage-staged";

    /// <summary>
    /// The second half of a <see cref="IntakeExternalStopKind.Fail"/>, after the fence write held the run: the request moves to Needs
    /// triage and its triage trigger is sent (<see cref="RaiseNeedsTriageAsync"/>), then the run's terminal status is written last.
    /// Skipped (the hold stands) when the held run was touched since. A trigger that was not queued is
    /// <see cref="IntakeExternalWriteResult.TriggerNotQueued"/>: the run is NOT failed, so it stays held (the fence) and a redelivery of
    /// the completion finishes the fail; the run never ends Failed without its trigger.
    /// </summary>
    private async Task<IntakeExternalWriteResult> FailHeldRunAsync(IntakeRunSnapshot fenced, IntakeExternalStop stop, CancellationToken ct)
    {
        if (fenced.RequestId is { } requestId
            && !await RaiseNeedsTriageAsync(requestId, fenced.RunId, fenced.CorrelationId, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("Intake run {RunId}: held for {Code}; the triage trigger was not queued, so the run is not failed yet ({ReasonCode})",
                fenced.RunId, stop.Code, IntakeRunCodes.TriageTriggerNotQueued);
            return IntakeExternalWriteResult.TriggerNotQueued;
        }

        for (var attempt = 1; ; attempt++)
        {
            var held = await ReadRunAsync(fenced.RunId, ct).ConfigureAwait(false);
            if (held is null || held.RowVersion is null || IsTerminalStatus(held.Status) || held.State.Claim is not null
                || held.State.Awaiting is not null || held.State.Held?.Code != stop.Code)
            {
                // A re-drive claimed the run (or a result was recorded) since the fence: the hold stands, the run is not failed over it.
                _logger.LogInformation("Intake run {RunId}: held for {Code}, then changed before it could be failed; the hold stands", fenced.RunId, stop.Code);
                return IntakeExternalWriteResult.Written;
            }

            held.State.Held = null;
            var terminal = new Dictionary<string, object>
            {
                [RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Failed),
                [RunCompleted] = _time.GetUtcNow().UtcDateTime,
                [RunState] = Serialize(held.State, held.RunId),
            };
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, fenced.RunId, held.RowVersion, terminal, ct).ConfigureAwait(false);
                return IntakeExternalWriteResult.Written;
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
            }
        }
    }

    /// <summary>
    /// Records that the continuation of an engine completion was enqueued (<paramref name="marker"/> → <paramref name="key"/>), so a
    /// duplicate of that completion enqueues nothing. Written after the send: a failure here costs one extra, harmless
    /// <c>IntakeRun</c> job on the duplicate, never a lost one. Also the triage step's post-stage marker
    /// (<see cref="TriageStagedMarker"/>): one marker, written once, on a run that is not terminal.
    /// </summary>
    public virtual async Task MarkContinuationEnqueuedAsync(Guid runId, string marker, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(marker);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || run.RowVersion is null || IsTerminalStatus(run.Status) || run.State.Markers.ContainsKey(marker))
            {
                return;
            }

            run.State.Markers[marker] = key;
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion,
                    new Dictionary<string, object> { [RunState] = Serialize(run.State, run.RunId) }, ct).ConfigureAwait(false);
                return;
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
            }
        }
    }

    /// <summary>
    /// Writes the request's intake stage (and, for Receive, its current run). Only the request's current run writes its
    /// stage, so an older run never overwrites a newer one's; a run becomes current only when the request has none, or its
    /// current run is gone or terminal (a re-driven older run never takes the request from a live newer one); a request
    /// that is not an intake request is never written. The write is conditional on the request's row version, so a
    /// concurrent change by another run is re-read, never overwritten.
    /// </summary>
    /// <remarks>
    /// <para><b>Status email (task 020, FR-12).</b> A write that landed, and a stage the request already holds for this run (a redelivery
    /// after a crash between the write and the email), tells the requester through <see cref="NotifyStageChangedAsync"/>: one email at most,
    /// the marker keyed by <paramref name="cycleKey"/> (an <see cref="IntakeStatusCycles"/> name) makes the repeat a no-op. A write that left
    /// the stage as it was (the request already showed <paramref name="stage"/>, so the requester was told) only claims the marker.</para>
    /// </remarks>
    /// <param name="cycleKey">Names this entry into <paramref name="stage"/> within the run (<see cref="IntakeStatusCycles"/>).</param>
    /// <returns>False when nothing was written (not the current run, or not an intake request).</returns>
    public virtual async Task<bool> WriteRequestStageAsync(
        Guid requestId, Guid runId, int stage, bool makeCurrentRun, string cycleKey, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleKey);
        for (var attempt = 1; ; attempt++)
        {
            var request = await ReadRequestAsync(requestId, ct).ConfigureAwait(false);
            if (request?.IntakeStage is null)
            {
                return false;
            }

            var isCurrent = request.CurrentRunId == runId;
            if (!isCurrent && !(makeCurrentRun && await CanBecomeCurrentAsync(request.CurrentRunId, ct).ConfigureAwait(false)))
            {
                _logger.LogInformation("Intake run {RunId}: not the current run of request {RequestId}; its stage is left as it is", runId, requestId);
                return false;
            }

            if (request.IntakeStage == stage && isCurrent)
            {
                await NotifyStageChangedAsync(requestId, runId, stage, cycleKey, stageUnchanged: false, ct).ConfigureAwait(false);
                return true;
            }

            if (request.RowVersion is null)
            {
                throw new InvalidOperationException($"Request {requestId}: no row version was read; its stage is not written unconditionally.");
            }

            var fields = new Dictionary<string, object> { [RequestIntakeStage] = new OptionSetValue(stage) };
            if (!isCurrent)
            {
                fields[RequestCurrentRun] = new EntityReference(RunEntity, runId);
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RequestEntity, requestId, request.RowVersion, fields, ct).ConfigureAwait(false);
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // Changed since the read (a user edit, another run): decide again on the new row.
                continue;
            }

            await NotifyStageChangedAsync(requestId, runId, stage, cycleKey, stageUnchanged: request.IntakeStage == stage, ct).ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>
    /// Owner decision 2026-12-10: writes the request type an untyped request's run inferred (<see cref="IntakeRunState.InferredRequestType"/>)
    /// onto the request's <c>sprk_requesttype</c>, the stage write's rules: only the request's current run writes, a request that is not an
    /// intake request is never written, and the write is conditional on the request's row version (a concurrent change is re-read, never
    /// overwritten). A type already on the request is NEVER overwritten (the requester's choice, or an earlier delivery's write).
    /// </summary>
    /// <returns>True when this call wrote the type; false when nothing was written.</returns>
    public virtual async Task<bool> WriteInferredRequestTypeAsync(Guid requestId, Guid runId, int requestType, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var request = await ReadRequestAsync(requestId, ct).ConfigureAwait(false);
            if (request?.IntakeStage is null || request.RequestType is not null || request.CurrentRunId != runId)
            {
                return false;
            }

            if (request.RowVersion is null)
            {
                throw new InvalidOperationException($"Request {requestId}: no row version was read; its request type is not written unconditionally.");
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(
                    RequestEntity, requestId, request.RowVersion, new Dictionary<string, object> { [RequestType] = new OptionSetValue(requestType) }, ct)
                    .ConfigureAwait(false);
                return true;
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // Changed since the read (a user edit, a stage write): decide again on the new row.
            }
        }
    }

    /// <summary>
    /// The ONE place a stage change tells the requester (task 020, FR-12; ADR-002: this store owns every request-stage write, so it is the
    /// only caller of <see cref="IntakeStatusNotifier"/>). Called after a write landed, never inside a transaction, never throws: a
    /// status email that could not be sent leaves a failure entry in the run's state and the stage write stands.
    /// </summary>
    /// <param name="stageUnchanged">
    /// True when the request already held <paramref name="stage"/> before the write (a new run's Receive writing In review over the In review
    /// a rejection already told the requester about): the marker is claimed WITHOUT sending, so neither the write nor its redelivery emails.
    /// </param>
    private async Task NotifyStageChangedAsync(Guid requestId, Guid runId, int stage, string cycleKey, bool stageUnchanged, CancellationToken ct)
    {
        var change = new IntakeStageChange(requestId, runId, stage, cycleKey);
        if (stageUnchanged)
        {
            await _statusEmails.SuppressAsync(change, ct).ConfigureAwait(false);
            return;
        }

        (IntakeStatusEmailOutcome Outcome, string? FailureCode) result;
        try
        {
            result = await _statusEmails.OnStageChangedAsync(change, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Intake run {RunId}: the status email step faulted ({ExceptionType})", runId, ex.GetType().Name);
            result = (IntakeStatusEmailOutcome.Failed, IntakeStatusNotifier.Codes.Unavailable);
        }

        if (result.Outcome == IntakeStatusEmailOutcome.Failed && result.FailureCode is { } code)
        {
            await RecordStatusEmailFailureAsync(runId, stage, code, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The state key of a failed status email: <c>status-email-failed:{stage}</c>.</summary>
    internal static string StatusEmailFailureKey(int stage) => $"status-email-failed:{stage}";

    /// <summary>
    /// Records a status email that was not sent as an entry of the run's STATE (<see cref="IntakeRunState.StatusEmailFailures"/>): the state
    /// column alone, conditional on the row version read, never the claim, status or error columns. Unlike <c>sprk_errorcode</c> it survives the
    /// run's terminal write, and a held run keeps its own error text while still showing this entry; the admin read (task 023) lists it.
    /// Best effort: a failed write is logged, never thrown (the stage write stands). Codes only (ADR-015).
    /// </summary>
    private async Task RecordStatusEmailFailureAsync(Guid runId, int stage, string code, CancellationToken ct)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
                if (run is null || run.RowVersion is null)
                {
                    return;
                }

                var state = run.State;
                state.StatusEmailFailures ??= new Dictionary<string, string>(StringComparer.Ordinal);
                state.StatusEmailFailures[StatusEmailFailureKey(stage)] = code;
                try
                {
                    await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion,
                        new Dictionary<string, object> { [RunState] = Serialize(state, runId) }, ct).ConfigureAwait(false);
                    return;
                }
                catch (System.Data.DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
                {
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Intake run {RunId}: the status email's failure entry could not be written ({ExceptionType})", runId, ex.GetType().Name);
        }
    }

    // ── Approval (task 017) ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The request's claimer: <c>sprk_assignedtointernal</c> (a contact). The ONE name of the column for the approval checks, the claim
    /// write and the executors (uac-r2, 2026-11-28): it is deliberately NOT registered as the request's ForPerson column, because the
    /// create paths would stamp the creator's contact on it and a new request would arrive already claimed.
    /// </summary>
    internal const string RequestClaimedBy = "sprk_assignedtointernal";

    private const string OwnerColumn = "ownerid";
    private const string ContactEntity = "contact";

    /// <summary>The output document's SPE location columns (the same columns the content reader reads).</summary>
    internal const string DocumentDriveId = "sprk_graphdriveid";

    /// <inheritdoc cref="DocumentDriveId"/>
    internal const string DocumentItemId = "sprk_graphitemid";

    private static readonly string[] ApprovalRequestColumns =
        [RequestIntakeStage, RequestCurrentRun, RequestClaimedBy, RequestChannel, IntakeRequesterThread.RequestedByColumn, OwnerColumn, RowVersionColumn];

    /// <summary>The request as the approval checks need it (app-only; the caller's own record check runs first). Null when it does not exist.</summary>
    public virtual async Task<IntakeApprovalRequestSnapshot?> ReadApprovalRequestAsync(Guid requestId, CancellationToken ct)
    {
        var row = await RetrieveOrNullAsync(RequestEntity, requestId, ApprovalRequestColumns, ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var owner = row.GetAttributeValue<EntityReference>(OwnerColumn);
        var claimer = row.GetAttributeValue<EntityReference>(RequestClaimedBy);
        return new IntakeApprovalRequestSnapshot
        {
            RequestId = requestId,
            IntakeStage = row.GetAttributeValue<OptionSetValue>(RequestIntakeStage)?.Value,
            CurrentRunId = row.GetAttributeValue<EntityReference>(RequestCurrentRun)?.Id,
            ClaimedByContactId = claimer is { Id: var c } && c != Guid.Empty ? c : null,
            Channel = row.GetAttributeValue<OptionSetValue>(RequestChannel)?.Value,
            RequestedByContactId = row.GetAttributeValue<EntityReference>(IntakeRequesterThread.RequestedByColumn) is { Id: var r } && r != Guid.Empty ? r : null,
            OwningTeamId = owner is { LogicalName: "team", Id: var t } && t != Guid.Empty ? t : null,
            RowVersion = row.RowVersion
                ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], CultureInfo.InvariantCulture) : null),
        };
    }

    /// <summary>
    /// The claim (uac-r2 (c), G5: checked as the user, written as the app): sets ONLY the claimer column to <paramref name="contactId"/>,
    /// conditional on the row version read (<paramref name="rowVersion"/>), so of two simultaneous claims exactly one is written. An update
    /// never creates a row, and a missing version is never written unconditionally.
    /// </summary>
    public virtual async Task<IntakeApprovalWriteResult> ClaimRequestAsync(Guid requestId, string? rowVersion, Guid contactId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(rowVersion) || contactId == Guid.Empty)
        {
            return IntakeApprovalWriteResult.NotApplicable;
        }

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RequestEntity, requestId, rowVersion,
                new Dictionary<string, object> { [RequestClaimedBy] = new EntityReference(ContactEntity, contactId) }, ct).ConfigureAwait(false);
            return IntakeApprovalWriteResult.Written;
        }
        catch (System.Data.DBConcurrencyException)
        {
            return IntakeApprovalWriteResult.Changed;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return IntakeApprovalWriteResult.NotApplicable;
        }
    }

    /// <summary>
    /// Task 016: the triage write (<c>complete-triage</c>): the request's stage from Needs triage to In review AND the
    /// <see cref="TriageCompletedMarker"/> (<paramref name="reviewKey"/>, the review that completed it) on its current run, in ONE transaction
    /// conditional on both rows as the checks read them (see <see cref="RecordApprovalAsync"/>), so a stage, claimer or owner that changed
    /// in between refuses (<see cref="IntakeApprovalWriteResult.Changed"/>) and nothing is written. On the request only the stage column is
    /// written; the claimer stays (the person who triaged it). The stamp is what lets a retry of the same review tell that its own write
    /// landed (task 016 review finding 1). A request that is not in Needs triage, a run that is not its current one, or a missing version
    /// is never written.
    /// </summary>
    public virtual async Task<IntakeApprovalWriteResult> CompleteTriageAsync(
        IntakeApprovalRequestSnapshot request, IntakeRunSnapshot run, string reviewKey, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewKey);
        if (string.IsNullOrEmpty(request.RowVersion) || request.IntakeStage != IntakeRequestStages.NeedsTriage
            || run.RowVersion is null || request.CurrentRunId != run.RunId)
        {
            return IntakeApprovalWriteResult.NotApplicable;
        }

        var state = run.State;
        state.Markers[TriageCompletedMarker] = reviewKey;
        IntakeApprovalWriteResult written;
        try
        {
            written = await WriteDecisionAsync(
                run, new Dictionary<string, object> { [RunState] = Serialize(state, run.RunId) },
                request, new Dictionary<string, object> { [RequestIntakeStage] = new OptionSetValue(IntakeRequestStages.InReview) },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return IntakeApprovalWriteResult.NotApplicable;
        }

        if (written == IntakeApprovalWriteResult.Written)
        {
            // Task 020: the review's key separates this entry into In review from the run's first (Receive). After the transaction, never in it.
            await NotifyStageChangedAsync(request.RequestId, run.RunId, IntakeRequestStages.InReview, reviewKey, stageUnchanged: false, ct).ConfigureAwait(false);
        }

        return written;
    }

    /// <summary>The run state marker of a completed triage: the key of the review that completed it (<see cref="CompleteTriageAsync"/>).</summary>
    internal const string TriageCompletedMarker = "triage-completed";

    /// <summary>
    /// The approval write (task 017): <see cref="IntakeRunState.ApprovedOn"/>, the approved versions and the approver (the request's
    /// claimer, the only one who can approve; task 043) on the run, in ONE transaction
    /// conditional on BOTH rows as they were read (ontology-r1 (b)): the run at <paramref name="run"/>'s row version, and the request at
    /// <paramref name="request"/>'s, so a request whose stage or claimer changed since the checks read it refuses the approval. The
    /// request's part writes its stage unchanged (Awaiting approval): it is the condition, not a change. Only while the run still waits
    /// for approval. Either row changed since it was read is <see cref="IntakeApprovalWriteResult.Changed"/> and nothing is written.
    /// Task 043: the same write stores <paramref name="files"/> (<see cref="IntakeRunState.ApprovedFiles"/>) and, for an Email request, who
    /// the documents go to (<see cref="IntakeRunState.ApprovedRecipient"/>).
    /// </summary>
    public virtual async Task<IntakeApprovalWriteResult> RecordApprovalAsync(
        IntakeRunSnapshot run, IntakeApprovalRequestSnapshot request, IReadOnlyDictionary<Guid, string> versions, string files, CancellationToken ct)
    {
        if (!IsDecidable(run, request) || request.IntakeStage != IntakeRequestStages.AwaitingApproval)
        {
            return IntakeApprovalWriteResult.NotApplicable;
        }

        var recipient = await ReadApprovedRecipientAsync(request, ct).ConfigureAwait(false);
        var state = run.State;
        state.ApprovedOn = _time.GetUtcNow();
        state.ApprovedVersions = new Dictionary<Guid, string>(versions);
        state.ApprovedByContactId = request.ClaimedByContactId;
        state.ApprovedFiles = files;
        state.ApprovedRecipient = recipient;
        return await WriteDecisionAsync(
            run, new Dictionary<string, object> { [RunState] = Serialize(state, run.RunId) },
            request, new Dictionary<string, object> { [RequestIntakeStage] = new OptionSetValue(IntakeRequestStages.AwaitingApproval) },
            ct).ConfigureAwait(false);
    }

    /// <summary>Who the approved documents of an Email request go to. Null for another door, and when there is no requester or it cannot be
    /// read: the approval stands, and the email door holds the return.</summary>
    private async Task<string?> ReadApprovedRecipientAsync(IntakeApprovalRequestSnapshot request, CancellationToken ct)
    {
        if (request.Channel != IntakeChannels.Email || request.RequestedByContactId is not { } contactId)
        {
            return null;
        }

        try
        {
            var contact = await _entities.RetrieveAsync(ContactEntity, contactId, [IntakeRequesterThread.AddressColumn], ct).ConfigureAwait(false);
            return IntakeApprovalFingerprint.OfRecipient(contactId, contact.GetAttributeValue<string>(IntakeRequesterThread.AddressColumn));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Intake approval: the requester of request {RequestId} could not be read ({ExceptionType}); the approval names no recipient",
                request.RequestId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The rejection write (task 017): <see cref="IntakeRunState.RejectedOn"/> and the terminal status Cancelled (never Failed) on the
    /// run, and the request's stage back to In review, in ONE transaction conditional on both rows as they were read (see
    /// <see cref="RecordApprovalAsync"/>), and only while the run still waits for approval.
    /// </summary>
    public virtual async Task<IntakeApprovalWriteResult> RecordRejectionAsync(IntakeRunSnapshot run, IntakeApprovalRequestSnapshot request, CancellationToken ct)
    {
        if (!IsDecidable(run, request) || request.IntakeStage != IntakeRequestStages.AwaitingApproval)
        {
            return IntakeApprovalWriteResult.NotApplicable;
        }

        var now = _time.GetUtcNow();
        var state = run.State;
        state.RejectedOn = now;
        state.Claim = null;
        var written = await WriteDecisionAsync(
            run,
            new Dictionary<string, object>
            {
                [RunState] = Serialize(state, run.RunId),
                [RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Cancelled),
                [RunCompleted] = now.UtcDateTime,
            },
            request, new Dictionary<string, object> { [RequestIntakeStage] = new OptionSetValue(IntakeRequestStages.InReview) },
            ct).ConfigureAwait(false);

        if (written == IntakeApprovalWriteResult.Written)
        {
            // Task 020: a run is rejected at most once (the rejection ends it), so "reject" with the run id is this entry into In review.
            await NotifyStageChangedAsync(request.RequestId, run.RunId, IntakeRequestStages.InReview, IntakeStatusCycles.Reject, stageUnchanged: false, ct).ConfigureAwait(false);
        }

        return written;
    }

    /// <summary>The run and the request it was read with are still the pair a decision may write: both versions known, the run the
    /// request's current one, waiting, and decided neither way.</summary>
    private static bool IsDecidable(IntakeRunSnapshot run, IntakeApprovalRequestSnapshot request) =>
        run.RowVersion is not null
        && request.RowVersion is not null
        && request.CurrentRunId == run.RunId
        && !IsTerminalStatus(run.Status)
        && run.State.ApprovedOn is null
        && run.State.RejectedOn is null;

    /// <summary>
    /// The run's and the request's parts of a decision as ONE transaction, each conditional on the row version it was read at: all or
    /// nothing. A version mismatch on either row is <see cref="IntakeApprovalWriteResult.Changed"/>; any other failure propagates (the
    /// outcome may be unknown after a timeout: the caller's retry re-reads and finds the decision recorded, or records it).
    /// </summary>
    private async Task<IntakeApprovalWriteResult> WriteDecisionAsync(
        IntakeRunSnapshot run, Dictionary<string, object> runFields,
        IntakeApprovalRequestSnapshot request, Dictionary<string, object> requestFields, CancellationToken ct)
    {
        try
        {
            await _entities.ExecuteTransactionAsync(
            [
                DataverseServiceClientImpl.BuildConditionalUpdate(RunEntity, run.RunId, run.RowVersion!, runFields),
                DataverseServiceClientImpl.BuildConditionalUpdate(RequestEntity, request.RequestId, request.RowVersion!, requestFields),
            ], ct).ConfigureAwait(false);
            return IntakeApprovalWriteResult.Written;
        }
        catch (Exception ex) when (ex is System.Data.DBConcurrencyException
            || (ex is not OperationCanceledException && DataverseServiceClientImpl.IsRowVersionMismatch(ex)))
        {
            return IntakeApprovalWriteResult.Changed;
        }
    }

    /// <summary>An output document's SPE location (drive id, item id), or null when the row is gone or names none.</summary>
    public virtual async Task<(string DriveId, string ItemId)?> ReadDocumentLocationAsync(Guid documentId, CancellationToken ct)
    {
        var row = await RetrieveOrNullAsync(DocumentEntity, documentId, [DocumentDriveId, DocumentItemId], ct).ConfigureAwait(false);
        var drive = row?.GetAttributeValue<string>(DocumentDriveId);
        var item = row?.GetAttributeValue<string>(DocumentItemId);
        return string.IsNullOrWhiteSpace(drive) || string.IsNullOrWhiteSpace(item) ? null : (drive, item);
    }

    private async Task<bool> CanBecomeCurrentAsync(Guid? currentRunId, CancellationToken ct)
    {
        if (currentRunId is not { } current)
        {
            return true;
        }

        var run = await ReadRunAsync(current, ct).ConfigureAwait(false);
        return run is null || IsTerminalStatus(run.Status);
    }

    internal static bool IsTerminalStatus(int? status) =>
        status is (int)ProcessingJobStatus.Completed or (int)ProcessingJobStatus.Failed or (int)ProcessingJobStatus.Cancelled;

    /// <summary>
    /// True when <paramref name="run"/> carries a claim that <paramref name="owner"/> may not take over now: the refusal rule of
    /// <see cref="TryClaimAsync"/>, so a caller can tell a live claim from a row-version conflict (#3688).
    /// </summary>
    internal bool IsClaimedByAnother(IntakeRunSnapshot run, string owner) =>
        run.State.Claim is { } held && !CanTakeOver(held, owner, _time.GetUtcNow());

    private bool CanTakeOver(IntakeRunClaim held, string owner, DateTimeOffset now)
    {
        var age = now - held.At;
        return string.Equals(JobOf(held.Owner), JobOf(owner), StringComparison.Ordinal) ? age >= OwnerTakeoverAge : age >= ClaimLease;
    }

    private static string JobOf(string owner) => owner.Split('.')[0];

    /// <summary>The run <paramref name="runId"/>'s state in its stored form (<see cref="IntakeRunState.Serialize(Guid)"/>), refused over the column's size.</summary>
    private static string Serialize(IntakeRunState state, Guid runId)
    {
        var json = state.Serialize(runId);
        if (json.Length > MaxStateLength)
        {
            throw new InvalidOperationException($"The run state is {json.Length} characters; the column holds {MaxStateLength}.");
        }

        return json;
    }

    private static IntakeRunSnapshot ToRunSnapshot(Entity row) => new()
    {
        RunId = row.Id,
        RequestId = row.GetAttributeValue<EntityReference>(RunRequest)?.Id,
        JobType = row.GetAttributeValue<OptionSetValue>(RunJobType)?.Value,
        Status = row.GetAttributeValue<OptionSetValue>(RunStatus)?.Value,
        CurrentStage = row.GetAttributeValue<string>(RunCurrentStage),
        CorrelationId = row.GetAttributeValue<string>(RunCorrelation),
        HarnessKey = row.GetAttributeValue<string>(RunHarnessKey),
        EngineExecutionId = row.GetAttributeValue<string>(RunEngineExecution),
        State = IntakeRunState.Parse(row.GetAttributeValue<string>(RunState), row.Id),
        RowVersion = row.RowVersion
            ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], CultureInfo.InvariantCulture) : null),
    };

    private async Task<Entity?> RetrieveOrNullAsync(string entity, Guid id, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(entity, id, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }
}

/// <summary>The delivery no longer holds the run's claim (another delivery took it over, or the run is gone). Nothing was written.</summary>
public sealed class IntakeClaimLostException(Guid runId)
    : Exception($"Intake run {runId}: this delivery no longer holds the run.")
{
    public Guid RunId { get; } = runId;
}

/// <summary>The run's owner team could not be resolved (<see cref="IRecordOwnershipResolver"/> refused); no run was created.</summary>
public sealed class IntakeRunOwnerRefusedException(Guid runId, string refusalCode)
    : InvalidOperationException($"Intake run {runId}: no owner team resolved ({refusalCode}); the run was not created.")
{
    public Guid RunId { get; } = runId;

    /// <summary>The resolver's stable refusal code (<see cref="RecordOwnerRefusal"/>).</summary>
    public string RefusalCode { get; } = refusalCode;
}
