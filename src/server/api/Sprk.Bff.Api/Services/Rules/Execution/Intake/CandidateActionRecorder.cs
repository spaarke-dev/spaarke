using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>
/// Records the one Action of a confirmed docket candidate and enqueues its evaluation (spaarke-rules-engine-r1 task 500b;
/// <see cref="ICandidateActionRecorder"/> is the contract).
/// </summary>
/// <remarks>
/// <para><b>The Action.</b> One <c>sprk_event</c> through the one server create, as the system for the person who confirmed: they are its creator person. Origin
/// System, filed under the right (its only parent, so the right gives it its owner and its access), the Action type and the base date. No rule stamp and no seal:
/// a person made it, not a rule. Nothing else of the candidate is on it.</para>
/// <para><b>Once.</b> Its id is derived from the candidate's id (<see cref="CreateOnlyRecordId.ForCandidateAction"/>, sent create-only) and its claim is
/// <see cref="ClaimOf"/>. A row is the candidate's Action only when it has that id, this application created it on nobody's behalf, its origin is System and
/// it is about the same right. The claim alone does not count.
/// Any other row at the id or the claim is logged as an error by its id, and the candidate is refused (<see cref="GateCodes.ActionIdHeld"/>).</para>
/// <para><b>A date of the right.</b> A type whose base date is one of the right's own dates (<see cref="IpCreatingActionBaseDate"/>) is entered on the right, so no
/// Action of it is created here (<see cref="GateCodes.DateOnRight"/>).</para>
/// <para><b>The lease.</b> <see cref="CandidateRightLease"/> of the right is held from the look for that row to the create; under it the candidate is read again,
/// and must still be the confirmation asked for. It is the only lease this class takes. The engine's lease per right is the evaluation job's, later and in
/// another call, so the order "candidate lease first" holds and neither waits for the other.</para>
/// <para><b>An interrupted call.</b> The evaluation is enqueued after the create, also for an Action that was already there. So a call that ended between the two
/// is completed by the next one, and <c>rules.evaluate</c> runs once per Action and release whatever the number of messages.</para>
/// <para><b>Who may.</b> The person was asked before the confirmation was stored (<see cref="CandidateDispositions"/>). This class reads the confirmation from the
/// payload and records none that names no person. Logs carry ids and codes only (ADR-015).</para>
/// </remarks>
internal sealed class CandidateActionRecorder : ICandidateActionRecorder
{
    /// <summary>What the claim of every recorded Action starts with.</summary>
    internal const string ClaimPrefix = "cand-action:";

    private static readonly string[] HolderColumns =
    [
        RunRecorder.CreatedByColumn, RunRecorder.CreatedOnBehalfByColumn, EngineEventColumns.Source, EngineEventRegardingLock.RightColumn, EngineEventColumns.IntentKey,
    ];

    private readonly RecordCreationService _records;
    private readonly IGenericEntityService _dataverse;
    private readonly ICandidateStore _store;
    private readonly JobSubmissionService _jobs;
    private readonly IScheduledJobLease _lease;
    private readonly ILogger<CandidateActionRecorder> _logger;

    public CandidateActionRecorder(
        RecordCreationService records, IGenericEntityService dataverse, ICandidateStore store, JobSubmissionService jobs, IScheduledJobLease lease,
        ILogger<CandidateActionRecorder> logger)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The claim key of the Action of candidate <paramref name="candidateId"/>.</summary>
    internal static string ClaimOf(Guid candidateId) => $"{ClaimPrefix}{candidateId:N}";

    /// <summary>The id of the Action of candidate <paramref name="candidateId"/>.</summary>
    internal static Guid ActionIdOf(Guid candidateId) => CreateOnlyRecordId.ForCandidateAction(candidateId).Value;

    /// <summary>The candidate <paramref name="claim"/> names; null when it is not written exactly as <see cref="ClaimOf"/> writes one.</summary>
    internal static Guid? CandidateOfClaim(string? claim) =>
        claim is not null && claim.StartsWith(ClaimPrefix, StringComparison.Ordinal) && Guid.TryParseExact(claim.AsSpan(ClaimPrefix.Length), "N", out var candidate)
        && candidate != Guid.Empty && string.Equals(ClaimOf(candidate), claim, StringComparison.Ordinal)
            ? candidate
            : null;

    /// <inheritdoc />
    public async Task<CandidateRecordResult> RecordAsync(DocketCandidate candidate, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        try
        {
            var result = await RecordOnceAsync(candidate, ct).ConfigureAwait(false);
            if (result is not { State: CandidateRecordState.Recorded or CandidateRecordState.AlreadyRecorded, ActionEventId: { } actionId })
                return result;

            await _jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(actionId, candidate.RightId), correlationId), ct)
                .ConfigureAwait(false);
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId}: Action {EventId} {State}; its evaluation is enqueued.", candidate.Id, actionId, result.State);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: recording its Action did not end ({ExceptionType}); the next call goes on.",
                candidate.Id, ex.GetType().Name);
            return Unavailable;
        }
    }

    /// <summary>Whether a row holds the id or the claim of the Action of <paramref name="candidateId"/>, whoever made it.</summary>
    internal async Task<bool> HasHolderAsync(Guid candidateId, CancellationToken ct) =>
        (await HoldersAsync(candidateId, ct).ConfigureAwait(false)).Count > 0;

    private static CandidateRecordResult Unavailable => new(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);

    private async Task<CandidateRecordResult> RecordOnceAsync(DocketCandidate candidate, CancellationToken ct)
    {
        await using var lease = await CandidateRightLease.TakeAsync(_lease, candidate.RightId, _logger, ct).ConfigureAwait(false);
        if (await JudgeHoldersAsync(candidate, ct).ConfigureAwait(false) is { } held)
            return held;

        var now = await _store.FindAsync(candidate.Id, ct).ConfigureAwait(false);
        if (now is null || now.Version != candidate.Version || !now.IsFinishing || now.DispositionedBy is not { } person || person == Guid.Empty)
        {
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId}: it is not the confirmation it was; nothing recorded.", candidate.Id);
            return Unavailable;
        }

        if (IpCreatingActionBaseDate.RightDateColumnOf(now.Resolution.ActionTypeCode) is not null)
        {
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId}: its date is entered on the right itself ({Code}); nothing recorded.", candidate.Id, GateCodes.DateOnRight);
            return new CandidateRecordResult(CandidateRecordState.Refused, null, GateCodes.DateOnRight);
        }

        var type = await EngineEventCreator.ResolveEventTypeAsync(_dataverse, now.Resolution.ActionTypeCode, _logger, ct).ConfigureAwait(false);
        if (type.Code == EngineEventCreator.EventTypeReadFailedCode)
            return Unavailable;

        var request = RequestFor(now, type.Kind == (int)EventTypeCatalogKind.Action ? type.Id : null);
        await lease.ConfirmAsync(ct).ConfigureAwait(false);
        var outcome = await _records.CreateAsync(request, RecordCreationPrincipal.ForSystem(RecordRequester.Of(systemUserId: person)), ct).ConfigureAwait(false);
        if (outcome.CreatedId is { } created)
            return new CandidateRecordResult(CandidateRecordState.Recorded, created);

        if (outcome.Refusal?.Code is RecordCreationService.RecordIdTakenCode or RecordCreationService.EngineClaimHeldCode
            && await JudgeHoldersAsync(candidate, ct).ConfigureAwait(false) is { } taken)
        {
            return taken;
        }

        // A refused create too: an owner or a setting an administrator can put right does not make the confirmation final.
        _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: its Action was not created: {Kind} {Code}.", candidate.Id, outcome.Refusal?.Kind, outcome.Refusal?.Code);
        return Unavailable;
    }

    /// <summary>The create of <paramref name="candidate"/>'s Action.</summary>
    private static RecordCreationRequest RequestFor(DocketCandidate candidate, Guid? eventTypeId)
    {
        var id = CreateOnlyRecordId.ForCandidateAction(candidate.Id);
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [CreateTaskHandler.NameColumn] = candidate.Resolution.ActionTypeCode,
            [EngineEventRegardingLock.TypeCodeColumn] = candidate.Resolution.ActionTypeCode,
            [EngineEventColumns.BaseDate] = CreateTaskHandler.DateText(LocalDate.FromDateOnly(candidate.OfficeDate)),
            [EngineEventColumns.Source] = EngineEventRegardingLock.SystemSourceValue,
            [CandidateEventCreator.RegardingRightBind] = $"/{IpCreatingActionRaiser.RightEntitySet}({candidate.RightId:D})",
            [EngineEventColumns.IntentKey] = ClaimOf(candidate.Id),
        };
        List<DataverseWriteItemMapper.MappedLookup> lookups =
            [new(EngineEventRegardingLock.RightColumn, IpNumbering.RightTable, IpCreatingActionRaiser.RightEntitySet, candidate.RightId)];
        if (eventTypeId is { } typeId)
        {
            body[EngineEventCreator.EventTypeBind] = $"/{EventTypeRef.EntitySet}({typeId:D})";
            lookups.Add(new(EngineEventRegardingLock.TypeLookupColumn, EventTypeColumns.Table, EventTypeRef.EntitySet, typeId));
        }

        return new RecordCreationRequest(
            EngineEventColumns.Table,
            new RecordCreationPayload.Mapped(new DataverseWriteItemMapper.MappedItem(
                JsonSerializer.Serialize(body), [.. body.Keys.Select(k => SecureRootInheritance.NormalizeColumn(k).Trim())])
            {
                Lookups = [.. lookups],
            }))
        {
            CorrelationId = id.Value.ToString("N"),
            EngineRoute = new EngineRunRoute(EngineRunKind.Intake, candidate.Id), // it may write the claim column
            CreateOnlyId = id,
            Grantor = AssignedAccessGrantor.None,
        };
    }

    /// <summary>The answer of the rows that hold the Action's id or claim: recorded, or refused; null when there is none.</summary>
    private async Task<CandidateRecordResult?> JudgeHoldersAsync(DocketCandidate candidate, CancellationToken ct)
    {
        var holders = await HoldersAsync(candidate.Id, ct).ConfigureAwait(false);
        if (holders.Count == 0)
            return null;

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            return Unavailable;

        var id = ActionIdOf(candidate.Id);
        var holder = holders.FirstOrDefault(row => row.Id == id) ?? holders[0];
        if (holder.Id != id || !IsActionOf(holder, candidate.RightId, app))
        {
            _logger.LogError("[RULES-INTAKE] candidate {CandidateId}: row {EventId} holds the id or the claim of its Action and is not its Action ({Code}); nothing recorded.",
                candidate.Id, holder.Id, GateCodes.ActionIdHeld);
            return new CandidateRecordResult(CandidateRecordState.Refused, null, GateCodes.ActionIdHeld);
        }

        return new CandidateRecordResult(CandidateRecordState.AlreadyRecorded, id);
    }

    /// <summary>
    /// Whether <paramref name="row"/>, which has the derived id, is an Action this class recorded about <paramref name="rightId"/>: created by this application
    /// (<paramref name="app"/>) on nobody's behalf, of origin System, about that right. Its creator person is the one who confirmed and decides nothing here.
    /// </summary>
    private static bool IsActionOf(Entity row, Guid rightId, Guid app) =>
        row.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id == app
        && row.GetAttributeValue<EntityReference>(RunRecorder.CreatedOnBehalfByColumn) is null
        && row.GetAttributeValue<OptionSetValue>(EngineEventColumns.Source)?.Value == EngineEventRegardingLock.SystemSourceValue
        && row.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id == rightId;

    private async Task<IReadOnlyList<Entity>> HoldersAsync(Guid candidateId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(HolderColumns), TopCount = 2 };
        query.Criteria.FilterOperator = LogicalOperator.Or;
        query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.Equal, ActionIdOf(candidateId));
        query.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.Equal, ClaimOf(candidateId));
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
    }
}
