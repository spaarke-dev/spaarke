using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>What the approve request asserts it approves: the batch's current report hash, mapping version and trigger policy hash.</summary>
public sealed record OnboardingApprovalInput(string ReportHash, int MappingVersion, string TriggerPolicyHash);

/// <summary>How one approval ended.</summary>
public enum OnboardingApprovalOutcome
{
    /// <summary>The batch is now Approved (200).</summary>
    Approved,

    /// <summary>The batch already was Approved by this caller with these inputs: a repeat; nothing was written (200).</summary>
    AlreadyApproved,

    /// <summary>No such batch, or the caller may not read it: ONE answer (404).</summary>
    NotFound,

    /// <summary>The batch is not in a state that can be approved with these inputs (409).</summary>
    WrongState,

    /// <summary>The batch, its staged report or its policy differ from the request, or changed during the approval (409).</summary>
    Changed,

    /// <summary>The batch's creator is not known, or four-eyes is on and another person of the batch is not known (409).</summary>
    StagerUnknown,

    /// <summary>Four-eyes is on and the approver staged or validated the batch, or chose what the approval covers (403).</summary>
    FourEyesRequired,

    /// <summary>The report states no person in the chosen fallback team, or not how many there are (409).</summary>
    FallbackTeamWithoutPeople,

    /// <summary>The batch, the staging store, the report file store or the Decision Record could not be used; nothing was approved (503).</summary>
    Unavailable,
}

/// <summary>The result of <see cref="OnboardingApprovalService.ApproveAsync"/>: an outcome, its stable code (ADR-019) and the ids on success.</summary>
public sealed record OnboardingApprovalResult(
    OnboardingApprovalOutcome Outcome, string? Code, string Detail, Guid? DecisionRecordId = null, Guid? ReportFileId = null)
{
    /// <summary>True for <see cref="OnboardingApprovalOutcome.Approved"/> and <see cref="OnboardingApprovalOutcome.AlreadyApproved"/>.</summary>
    public bool Succeeded => Outcome is OnboardingApprovalOutcome.Approved or OnboardingApprovalOutcome.AlreadyApproved;
}

/// <summary>
/// Approves a validated import batch (spaarke-data-onboarding-r1 task 036c, spec FR-03; D-ON-18, D-ON-23; uac-r2 rulings 2026-12-08).
/// </summary>
/// <remarks>
/// <para><b>Order</b> (the route's filter has already admitted a member of the approver team):</para>
/// <list type="number">
/// <item>The caller's own Read on the batch (their token), then the batch app-only. No Read, or no batch: ONE answer, 404 (item e); the
/// log says when the 404 came from the Read probe (a role without Read on <c>sprk_importbatch</c>, deployment guide §7.6). A batch that
/// cannot be read, or an environment without the three fallback team columns, is 503.</item>
/// <item>State: Validated goes on, with its validation time (<c>sprk_statuschangedon</c>, the cycle the record's key names). Approved with
/// the same approved inputs, approved by this caller, is the idempotent repeat (200, nothing written). Anything else is 409 WRONG_STATE.</item>
/// <item>The request's report hash and mapping version equal the batch's, and its policy hash equals the hash of the stored policy
/// (<see cref="ImportBatchStateMachine.PolicyHashOf"/>), else 409 CHANGED.</item>
/// <item>The fallback team as chosen, as approved, and its author (task 035): one that reads empty is empty only while the application's
/// read of the three columns is proven (<see cref="SecuredColumnReadProof"/>), else 503.</item>
/// <item>The batch's creator is known (<c>sprk_createdbyperson</c>), whatever the four-eyes switch: the record names them. Unknown: 409
/// STAGER_UNKNOWN. Then four-eyes (switch on): the approver against the batch's own <c>sprk_createdbyperson</c> (task 048: the creator chose the trigger
/// policy request), its <c>sprk_triggerpolicyrequestedby</c> (task 048, uac-r2 F1(A): the author of the request in force, which no stage
/// start overwrites), its <c>sprk_fallbackteamby</c> (who chose or cleared the fallback team; nobody when neither a team nor a person is
/// recorded), <c>sprk_stagedby</c> and the <c>sprk_createdbyperson</c> of EVERY stage run of the batch. Any unknown person: 409
/// STAGER_UNKNOWN. A match: 403 FOUR_EYES_REQUIRED. Switch off: the stager and run persons are recorded.</item>
/// <item>The staged report: size capped before the read, SHA-256 compared with <c>sprk_reporthash</c> before anything is copied, and the
/// policy hash and the fallback team it states compared with the request and the batch. A mismatch: 409 CHANGED, nothing copied. With a
/// chosen team the report also states at least one person in it, else 409 FALLBACK_TEAM_WITHOUT_PEOPLE.</item>
/// <item>Copy the report as a Servable <c>sprk_storedfile</c> under the batch (deterministic id from the batch and the report hash).</item>
/// <item>Write the approval's Decision Record (keyed by the batch, the approved values, the approver and the validation cycle; derived id;
/// a retry by the same approver in the same cycle finds it).</item>
/// <item>Move the batch Validated to Approved, conditioned on the row version read in step 1, writing the approved hash, version, policy hash,
/// fallback team (or an explicit null) and the link to the record in the SAME update (the store requires the link to be an approval of this batch, item l).</item>
/// <item>A move that did not apply (a lost race) is read again: Approved with THIS record as its link is the repeat's 200 (a concurrent
/// request of the same approval won); anything else keeps its 409.</item>
/// </list>
/// <para><b>Retry.</b> Every write before the transition is idempotent (the file's id and the record's key are deterministic), so a
/// retry after any step converges: it finds the file and the record and makes the transition. The record is written BEFORE the transition
/// because the store reads it to accept the link. Known limit: a transition that then loses (the batch was re-staged meanwhile) leaves a
/// Decision Record of an approval that never took effect; it is append-only and names the report it covered. Such a record never blocks a
/// later approval (another approver or a later cycle has another key) and never approves the batch by itself: the store accepts only the
/// record named in the transition, and a request names only the record of its own key.</para>
/// <para><b>Persons.</b> The approver is the caller the filter resolved from their own token (item g); no person comes from the request.
/// The Approved move records no person column on the batch (the store's contract): the approver is the record's <c>sprk_confirmedby</c>.</para>
/// </remarks>
public class OnboardingApprovalService
{
    public const string InvalidRequestCode = "ONBOARDING_INVALID_REQUEST";
    public const string StagerUnknownCode = "ONBOARDING_STAGER_UNKNOWN";
    public const string FourEyesRequiredCode = "ONBOARDING_FOUR_EYES_REQUIRED";
    public const string UnavailableCode = "ONBOARDING_APPROVAL_UNAVAILABLE";
    public const string FallbackTeamWithoutPeopleCode = "ONBOARDING_FALLBACK_TEAM_WITHOUT_PEOPLE";

    /// <summary>The report's top-level property that states the trigger policy hash the job validated under (the job's report contract).</summary>
    internal const string ReportPolicyHashProperty = "triggerPolicyHash";

    /// <summary>The report's top-level property that states the batch's fallback team: its id, or null when the batch has none.</summary>
    internal const string ReportFallbackTeamProperty = "fallbackTeam";

    /// <summary>The report's top-level property that states how many enabled people that team has: a whole number, or null when that is not
    /// known.</summary>
    internal const string ReportFallbackTeamPeopleProperty = "fallbackTeamPeople";

    /// <summary>Dataverse's ObjectDoesNotExist fault code (0x80040217) as a signed 32-bit integer.</summary>
    private const int ObjectDoesNotExistErrorCode = -2147220969;

    /// <summary>The most stage runs read for the four-eyes check; a batch with more refuses (the check cannot be complete).</summary>
    internal const int MaxStageRuns = 500;

    private readonly ImportBatchStore _store = null!;
    private readonly IGenericEntityService _entities = null!;
    private readonly OnboardingStagedReportReader _reports = null!;
    private readonly StoredFileService _files = null!;
    private readonly DecisionRecordWriter _decisions = null!;
    private readonly CallerRecordAccessProbe _probe = null!;
    private readonly IOptions<OnboardingAdminOptions> _options = null!;
    private readonly ILogger<OnboardingApprovalService> _logger = null!;

    public OnboardingApprovalService(
        ImportBatchStore store,
        IGenericEntityService entities,
        OnboardingStagedReportReader reports,
        StoredFileService files,
        DecisionRecordWriter decisions,
        CallerRecordAccessProbe probe,
        IOptions<OnboardingAdminOptions> options,
        ILogger<OnboardingApprovalService> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _reports = reports ?? throw new ArgumentNullException(nameof(reports));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>For a route test double only (Moq): no collaborator is set, so the real <see cref="ApproveAsync"/> cannot run on it.</summary>
    protected OnboardingApprovalService()
    {
    }

    /// <summary>The report file's id: deterministic from the batch and the report it holds, so a retry meets the first attempt's file.</summary>
    public static Guid ReportFileIdOf(Guid batchId, string reportHash) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"onboarding-report:{batchId:D}:{reportHash.Trim().ToLowerInvariant()}"))).AsSpan(0, 16));

    /// <summary>Approves <paramref name="batchId"/> for <paramref name="approverSystemUserId"/> (the filter's resolved caller).</summary>
    /// <param name="callerBearerToken">The caller's own token: their Read on the batch is asked with it.</param>
    public virtual async Task<OnboardingApprovalResult> ApproveAsync(
        Guid batchId, OnboardingApprovalInput input, Guid approverSystemUserId, string? callerBearerToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (approverSystemUserId == Guid.Empty)
        {
            throw new ArgumentException("The approver is the resolved caller; it is never empty.", nameof(approverSystemUserId));
        }

        // (1) The caller's own Read on the batch FIRST, then the batch: one answer for "no such batch" and "you may not read it". The
        // rights question is asked in both cases, and the probe answers a missing and an unreadable record on the same schedule, so the
        // two take the same time; nothing is read app-only for a batch the caller cannot read.
        if (!await CallerMayReadAsync(callerBearerToken, batchId, ct).ConfigureAwait(false))
        {
            // Operator-facing only (ids, no content; the HTTP answer is the same 404 as a missing batch): an approver team whose role
            // grants no Read on sprk_importbatch gets this for every batch (deployment guide §7.6, approver-role prerequisites).
            _logger.LogInformation(
                "Import batch {BatchId}: 404 from the caller's own Read probe: approver {ApproverId} has no Read on this sprk_importbatch, or it does not exist",
                batchId, approverSystemUserId);
            return NotFound();
        }

        ImportBatchSnapshot? batch;
        try
        {
            batch = await _store.ReadAsync(
                batchId,
                [ImportBatchStore.CreatedByPersonColumn, ImportBatchStore.TriggerPolicyRequestedByColumn, .. ImportBatchSecuredColumns.FallbackTeam],
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("Import batch {BatchId}: could not be read for the approval ({Fault})", batchId, ex.GetType().Name);
            return Unavailable("The batch could not be read.");
        }

        if (batch is null)
        {
            return NotFound();
        }

        // (2) State.
        if (batch.Status == ImportBatchStatus.Approved)
        {
            return await RepeatAsync(batch, input, approverSystemUserId, ct).ConfigureAwait(false);
        }

        if (batch.Status != ImportBatchStatus.Validated)
        {
            return WrongState("The batch can be approved only while it is Validated.");
        }

        // The validation cycle the approval names (the Decision Record key): the time the batch entered Validated. Every move stamps it,
        // so a row without it was not written by the batch store; it is refused rather than approved under a key no cycle owns.
        if (batch.StatusChangedOn is not { } validatedOn || validatedOn == default)
        {
            _logger.LogWarning("Import batch {BatchId}: Validated with no sprk_statuschangedon; not approved", batchId);
            return WrongState("The batch's validation time is not recorded, so it cannot be approved.");
        }

        // (3) The request names exactly what the batch holds.
        if (!InputsMatch(batch, input))
        {
            return Changed("The report hash, mapping version or trigger policy hash differs from the batch's.");
        }

        // The fallback team: what is chosen, what is approved and who chose, each known or proven empty.
        if (!await FallbackTeamIsKnownAsync(batch, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("Import batch {BatchId}: its fallback team columns could not be read; not approved", batchId);
            return Unavailable("The batch's fallback team could not be read.");
        }

        // (4) The record names the batch's creator whatever the four-eyes setting is (uac-r2 DEF-45), so an unknown creator refuses first.
        var creator = PersonOf(batch, ImportBatchStore.CreatedByPersonColumn);
        if (creator is null)
        {
            _logger.LogWarning("Import batch {BatchId}: the person who created it is unknown; not approved", batchId);
            return new OnboardingApprovalResult(OnboardingApprovalOutcome.StagerUnknown, StagerUnknownCode,
                "Who created this batch is not known, so it cannot be approved.");
        }

        // Four-eyes.
        var options = _options.Value;
        var runPersons = await StageRunPersonsAsync(batchId, ct).ConfigureAwait(false);
        if (options.RequireFourEyes)
        {
            // Task 048 (uac-r2 2026-12-09, answer d): the batch's creator chose content the approval covers (the trigger policy request,
            // the source system), so the creator is barred as the stager and the runs' persons are.
            // uac-r2 F1(A): the author of the request in force; a stage start never overwrites it, so it is barred however often the batch
            // was staged after the change.
            var requester = PersonOf(batch, ImportBatchStore.TriggerPolicyRequestedByColumn);
            if (runPersons is null || batch.StagedById is not { } stager || stager == Guid.Empty || runPersons.Count == 0
                || runPersons.Any(p => p is null || p == Guid.Empty) || requester is null
                || (batch.FallbackTeamId is not null && batch.FallbackTeamById is null))
            {
                _logger.LogWarning(
                    "Import batch {BatchId}: four-eyes is on and a person who staged or validated it, wrote its policy request or chose its fallback team is unknown; not approved", batchId);
                return new OnboardingApprovalResult(OnboardingApprovalOutcome.StagerUnknown, StagerUnknownCode,
                    "Who staged or validated this batch, wrote its trigger policy request or chose its fallback team is not known, so it cannot be approved while four-eyes is on.");
            }

            if (creator == approverSystemUserId || requester == approverSystemUserId || stager == approverSystemUserId
                || runPersons.Contains(approverSystemUserId) || batch.FallbackTeamById == approverSystemUserId)
            {
                _logger.LogInformation(
                    "Import batch {BatchId}: the approver created, staged or validated it, or chose what it covers; four-eyes refuses", batchId);
                return new OnboardingApprovalResult(OnboardingApprovalOutcome.FourEyesRequired, FourEyesRequiredCode,
                    "A person who created, staged or validated this batch, wrote its trigger policy request, or chose or cleared its fallback team, cannot approve it.");
            }
        }

        // (5) The staged report, verified before anything is copied.
        var report = await _reports.ReadVerifiedAsync(batchId, batch.ReportHash!, ct).ConfigureAwait(false);
        switch (report.Status)
        {
            case OnboardingStagedReportStatus.NotConfigured:
                return Unavailable("The onboarding staging store is not configured.");
            case OnboardingStagedReportStatus.Missing:
            case OnboardingStagedReportStatus.TooLarge:
            case OnboardingStagedReportStatus.HashMismatch:
                return Changed("The staged validation report is missing, too large, or not the report the batch was validated with.");
        }

        if (!string.Equals(PolicyHashStatedBy(report.Content!), input.TriggerPolicyHash.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Changed("The staged validation report states another trigger policy.");
        }

        var (teamIsStated, statedTeam, people) = FallbackTeamStatedBy(report.Content!);
        if (!teamIsStated || statedTeam != batch.FallbackTeamId)
        {
            return Changed("The staged validation report does not state the batch's fallback team.");
        }

        if (batch.FallbackTeamId is { } team && people is null or < 1)
        {
            _logger.LogInformation("Import batch {BatchId}: the report states no person in the fallback team {TeamId}; not approved", batchId, team);
            return new OnboardingApprovalResult(OnboardingApprovalOutcome.FallbackTeamWithoutPeople, FallbackTeamWithoutPeopleCode,
                "The validation report does not state at least one enabled person in the batch's fallback team, so the batch cannot be approved.");
        }

        // (6) The report, copied under the batch.
        var fileId = ReportFileIdOf(batchId, batch.ReportHash!);
        var spec = new StoredFileRowSpec
        {
            FileId = fileId,
            Purpose = StoredFilePurpose.ImportReport,
            Parent = new StoredFileParent(StoredFileParentKind.ImportBatch, batchId),
            Name = $"import-report-{batchId:N}.json",
            ContentType = "application/json",
        };
        var file = await _files.CreateForAppAsync(spec, new MemoryStream(report.Content!, writable: false), approverSystemUserId, ct).ConfigureAwait(false);
        if (!file.IsCreated)
        {
            _logger.LogWarning("Import batch {BatchId}: the report file was refused ({Code}, owner {OwnerCode}); not approved",
                batchId, file.RefusalCode, file.OwnerRefusalCode);
            return Unavailable("The validation report could not be stored.");
        }

        // (7) The approval's Decision Record, keyed by this approver and this validation cycle (validatedOn, checked in step 2): a retry
        // of this attempt converges on it; another approver, or a later cycle, writes its own (review pass 1, F1).
        DecisionRecordWriteResult record;
        try
        {
            record = await _decisions.WriteImportBatchDecisionAsync(new ImportBatchDecisionRecordRequest(
                batchId, approverSystemUserId, batch.ReportHash!, batch.MappingVersion!.Value, input.TriggerPolicyHash.Trim().ToLowerInvariant(),
                batch.StagedById, runPersons ?? [], options.RequireFourEyes, fileId, validatedOn,
                CreatedBy: creator,
                PolicyRequestedBy: PersonOf(batch, ImportBatchStore.TriggerPolicyRequestedByColumn),
                FallbackTeamId: batch.FallbackTeamId),
                ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex) when (ex.IsOtherContent)
        {
            return WrongState("Your approval of this validation is already recorded with other stagers or another four-eyes setting.");
        }
        catch (DecisionRecordRefusedException ex)
        {
            _logger.LogWarning("Import batch {BatchId}: the approval's Decision Record was refused ({Reason}); not approved", batchId, ex.Reason);
            return Unavailable("The approval could not be recorded.");
        }

        // (8) Validated to Approved, conditioned on the version step 1 read, with the link in the same update.
        var transition = await _store.TransitionAsync(batch, ImportBatchStatus.Approved, failureCode: null,
            new Dictionary<string, object>
            {
                [ImportBatchStore.ApprovedMappingVersionColumn] = batch.MappingVersion!.Value,
                [ImportBatchStore.ApprovedReportHashColumn] = batch.ReportHash!,
                [ImportBatchStore.TriggerPolicyHashColumn] = input.TriggerPolicyHash.Trim().ToLowerInvariant(),
                [ImportBatchStore.ApprovalColumn] = new EntityReference("sprk_decisionrecord", record.RecordId),
                [ImportBatchStore.ApprovedFallbackTeamColumn] = batch.FallbackTeamId is { } chosen ? new EntityReference("team", chosen) : DBNull.Value,
            }, ct).ConfigureAwait(false);

        switch (transition.Outcome)
        {
            case ImportBatchTransitionOutcome.Applied or ImportBatchTransitionOutcome.NoOp:
                return new OnboardingApprovalResult(OnboardingApprovalOutcome.Approved, null, "Approved.", record.RecordId, fileId);
            case ImportBatchTransitionOutcome.NotFound:
                return NotFound();
        }

        // (9) A lost race (review pass 1, F1): a concurrent request of this same approval (the same derived record) may have made the
        // move. Then this approval DID take effect, and the answer is the repeat's 200, not a failure.
        if (await ApprovedWithAsync(batchId, record.RecordId, fileId, ct).ConfigureAwait(false) is { } won)
        {
            return won;
        }

        return transition.Outcome == ImportBatchTransitionOutcome.Changed
            ? Changed("The batch changed during the approval; read it again.")
            : WrongState("The batch can no longer be approved with these inputs.");
    }

    /// <summary>
    /// After a transition that did not apply: the batch read again, and the repeat's answer when it is now Approved with EXACTLY this
    /// request's record as its approval (a concurrent request of the same approver in the same cycle won the race); null otherwise.
    /// </summary>
    private async Task<OnboardingApprovalResult?> ApprovedWithAsync(Guid batchId, Guid recordId, Guid fileId, CancellationToken ct)
    {
        var now = await _store.ReadAsync(batchId, extraColumns: null, ct).ConfigureAwait(false);
        if (now is not { Status: ImportBatchStatus.Approved, ApprovalId: { } approval } || approval != recordId)
        {
            return null;
        }

        _logger.LogInformation(
            "Import batch {BatchId}: the transition lost a race to a request of the same approval (Decision Record {RecordId}); answered as a repeat",
            batchId, recordId);
        return new OnboardingApprovalResult(OnboardingApprovalOutcome.AlreadyApproved, null, "Already approved.", recordId, fileId);
    }

    /// <summary>An Approved batch: a repeat only when the approved inputs equal the request and the recorded approver is this caller.</summary>
    private async Task<OnboardingApprovalResult> RepeatAsync(
        ImportBatchSnapshot batch, OnboardingApprovalInput input, Guid approver, CancellationToken ct)
    {
        var same = batch.ApprovalId is { } approval && approval != Guid.Empty
            && batch.ApprovedMappingVersion == input.MappingVersion
            && string.Equals(batch.ApprovedReportHash, input.ReportHash.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(batch.TriggerPolicyHash, input.TriggerPolicyHash.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!same)
        {
            return WrongState("The batch is already approved with other inputs.");
        }

        Entity? record;
        try
        {
            record = await _entities.RetrieveAsync("sprk_decisionrecord", batch.ApprovalId!.Value, ["sprk_confirmedby"], ct).ConfigureAwait(false);
        }
        catch (System.ServiceModel.FaultException<OrganizationServiceFault> ex) when (ex.Detail?.ErrorCode == ObjectDoesNotExistErrorCode)
        {
            record = null;
        }

        if (record?.GetAttributeValue<EntityReference>("sprk_confirmedby")?.Id != approver)
        {
            return WrongState("The batch is already approved by someone else.");
        }

        return new OnboardingApprovalResult(OnboardingApprovalOutcome.AlreadyApproved, null, "Already approved.", batch.ApprovalId,
            ReportFileIdOf(batch.Id, batch.ApprovedReportHash!));
    }

    private static bool InputsMatch(ImportBatchSnapshot batch, OnboardingApprovalInput input) =>
        batch.MappingVersion is { } version && version == input.MappingVersion
        && !string.IsNullOrEmpty(batch.ReportHash)
        && string.Equals(batch.ReportHash, input.ReportHash.Trim(), StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrEmpty(batch.TriggerPolicy)
        && string.Equals(ImportBatchStateMachine.PolicyHashOf(batch.TriggerPolicy), input.TriggerPolicyHash.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The caller's own Read on the batch (their token). No Read, or an access refusal, is "not readable"; another fault propagates.</summary>
    private async Task<bool> CallerMayReadAsync(string? callerBearerToken, Guid batchId, CancellationToken ct)
    {
        try
        {
            var rights = await _probe.GetCallerRightsForAuthorizationGateAsync(
                callerBearerToken, StoredFileSchema.EntitySetOf(StoredFileParentKind.ImportBatch), batchId, ct).ConfigureAwait(false);
            return rights.HasFlag(AccessRights.Read);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The <c>sprk_createdbyperson</c> of every stage run of the batch (job type 8), null for a run that names nobody; null for the whole
    /// list when there are more than <see cref="MaxStageRuns"/> (the four-eyes check could not be complete). A batch signal claim
    /// (<see cref="ImportBatchStageRuns.IsSignalClaim"/>) is a job type 8 row of the batch but not a stage run: it names nobody, so counting
    /// it would make the check fail on a batch whose runs all name a person, and would spend the <see cref="MaxStageRuns"/> allowance.
    /// </summary>
    private async Task<IReadOnlyList<Guid?>?> StageRunPersonsAsync(Guid batchId, CancellationToken ct)
    {
        var query = new QueryExpression(ImportBatchStageRuns.RunEntity)
        {
            ColumnSet = new ColumnSet(RecordCreatorPerson.Column, ImportBatchStageRuns.IdempotencyKeyColumn),
            TopCount = MaxStageRuns + 1,
            NoLock = true,
        };
        query.Criteria.AddCondition(ImportBatchStageRuns.BatchColumn, ConditionOperator.Equal, batchId);
        query.Criteria.AddCondition(ImportBatchStageRuns.JobTypeColumn, ConditionOperator.Equal, ImportBatchStageRuns.JobType);
        query.Criteria.AddFilter(ImportBatchStageRuns.NotASignalClaimFilter());
        var rows = ((IReadOnlyList<Entity>?)(await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities ?? [])
            .Where(r => !ImportBatchStageRuns.IsSignalClaim(r)) // the query already excludes them; this keeps the rule true of any substitute
            .ToList();
        if (rows.Count > MaxStageRuns)
        {
            return null;
        }

        return rows.Select(r => r.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column)?.Id).ToList();
    }

    /// <summary>
    /// Whether the batch's three fallback team columns are known: each names a record of its own table, or is empty while the application's
    /// read of all three is proven. The proof is made for this call and not kept.
    /// </summary>
    private async Task<bool> FallbackTeamIsKnownAsync(ImportBatchSnapshot batch, CancellationToken ct)
    {
        Guid?[] held = [batch.FallbackTeamId, batch.ApprovedFallbackTeamId, batch.FallbackTeamById];
        if (held.Contains(Guid.Empty))
        {
            return false;
        }

        return !held.Contains(null)
            || await new SecuredColumnReadProof(
                    new SdkColumnReadPermissionSource(_entities), ImportBatchStore.EntityName, ImportBatchSecuredColumns.FallbackTeam, _logger)
                .IsProvenAsync(ct).ConfigureAwait(false);
    }

    /// <summary>A person lookup read into the snapshot's extras; null when absent or empty.</summary>
    private static Guid? PersonOf(ImportBatchSnapshot batch, string column) =>
        batch.Extra.TryGetValue(column, out var value) && value is Guid id && id != Guid.Empty ? id : null;

    /// <summary>The trigger policy hash the report states (<see cref="ReportPolicyHashProperty"/>); null when it states none or is not JSON.</summary>
    internal static string? PolicyHashStatedBy(byte[] report)
    {
        try
        {
            using var document = JsonDocument.Parse(report);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(ReportPolicyHashProperty, out var hash) && hash.ValueKind == JsonValueKind.String
                ? hash.GetString()?.Trim()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The fallback team the report states (<see cref="ReportFallbackTeamProperty"/>) and how many people it has
    /// (<see cref="ReportFallbackTeamPeopleProperty"/>). Not stated: the member is missing or neither an id nor null, or the report is not JSON.</summary>
    internal static (bool IsStated, Guid? TeamId, long? People) FallbackTeamStatedBy(byte[] report)
    {
        try
        {
            using var document = JsonDocument.Parse(report);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(ReportFallbackTeamProperty, out var stated))
            {
                return default;
            }

            long? people = document.RootElement.TryGetProperty(ReportFallbackTeamPeopleProperty, out var count)
                && count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out var number)
                    ? number
                    : null;
            return stated.ValueKind == JsonValueKind.Null ? (true, null, people)
                : stated.ValueKind == JsonValueKind.String && Guid.TryParseExact(stated.GetString()!.Trim(), "D", out var team) ? (true, team, people)
                : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static OnboardingApprovalResult NotFound() =>
        new(OnboardingApprovalOutcome.NotFound, ImportBatchStore.NotFoundCode, "No such import batch.");

    private static OnboardingApprovalResult WrongState(string detail) =>
        new(OnboardingApprovalOutcome.WrongState, ImportBatchStateMachine.WrongStateCode, detail);

    private static OnboardingApprovalResult Changed(string detail) =>
        new(OnboardingApprovalOutcome.Changed, ImportBatchStore.ChangedCode, detail);

    private static OnboardingApprovalResult Unavailable(string detail) =>
        new(OnboardingApprovalOutcome.Unavailable, UnavailableCode, detail + " Nothing was approved; try again.");
}
