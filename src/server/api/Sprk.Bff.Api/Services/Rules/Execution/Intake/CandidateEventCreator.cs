using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>How a candidate's create ended.</summary>
internal enum CandidateCreateOutcome
{
    /// <summary>The row was created.</summary>
    Created,

    /// <summary>A row already holds the key. Nothing was written.</summary>
    ClaimHeld,

    /// <summary>Nothing was written: the right is gone or cannot be read, or the create was refused or failed.</summary>
    NotCreated,
}

/// <summary>The result of <see cref="CandidateEventCreator.CreateAsync"/>. <see cref="Candidate"/> is the stored one, with the row's id and version 1.</summary>
internal sealed record CandidateCreateResult(CandidateCreateOutcome Outcome, DocketCandidate? Candidate, string? Code);

/// <summary>
/// The create of a docket candidate's row (spaarke-rules-engine-r1 task 500b): one <c>sprk_event</c> of type <see cref="DocketCandidate.TypeCode"/>, through the
/// one server create, as the system.
/// </summary>
/// <remarks>
/// <para><b>Filed under the right.</b> <c>sprk_regardingipright</c> is the row's only parent, so the right gives it its owner and its access. The create refuses a
/// right that does not exist or cannot be read.</para>
/// <para><b>Stamps.</b> Origin Engine, the right (<c>sprk_engineright</c>), the claim key, the seal, and no rule stamp: no reader of engine Tasks or Actions takes it
/// for one (<see cref="EngineRowSeal.Verify"/> answers <see cref="EngineRowSeal.NotEngine"/>, kind <see cref="EngineRowSeal.DocketCandidateKind"/>).</para>
/// <para><b>What is outside the payload.</b> A fixed name, the type, the right, the state, the band, the first channel, the ids and the key. The document a candidate
/// was read from is in the payload only.</para>
/// <para><b>The owner first.</b> The create is asked whether it would refuse (<see cref="RecordCreationService.DecideOnlyAsync"/>, which writes nothing). While the
/// row's owner cannot be decided it ends there, so a channel that tries again leaves no register entries behind. Any other refusal is the create's own to give.</para>
/// <para><b>The register.</b> The candidate's entry (<see cref="RunRecorder.OpenCandidateAsync"/>) is then opened directly before the row is created and marked stored
/// after it. Without an entry there is no row: when it cannot be opened, nothing is created and the caller tries again later.
/// A mark that is not made is made by <see cref="CandidateRegisterCheck"/>.</para>
/// <para><b>The id.</b> Dataverse rows are created under a fresh id (<see cref="FreshRecordId"/>), so the stored candidate takes the row's id.</para>
/// </remarks>
internal sealed class CandidateEventCreator
{
    /// <summary>The name of every candidate row.</summary>
    internal const string RowName = "Docket candidate";

    /// <summary>The bind of the right the row is filed under.</summary>
    internal const string RegardingRightBind = "sprk_RegardingIPRight@odata.bind";

    /// <summary>A stamp of the candidate cannot be sealed. Nothing was written.</summary>
    internal const string NotSealableCode = "rules.candidate.not_sealable";

    /// <summary>The candidate's register entry could not be opened. Nothing was created.</summary>
    internal const string NotRegisteredCode = "rules.candidate.not_registered";

    /// <summary>The create decided no owner for the row, whatever its own code. Nothing was written.</summary>
    internal const string OwnerNotDecidedCode = "rules.candidate.owner_not_decided";

    private readonly RecordCreationService _records;
    private readonly IGenericEntityService _dataverse;
    private readonly RunRecorder _register;
    private readonly IConfiguration _configuration;
    private readonly ILogger<CandidateEventCreator> _logger;

    public CandidateEventCreator(
        RecordCreationService records, IGenericEntityService dataverse, RunRecorder register, IConfiguration configuration, ILogger<CandidateEventCreator> logger)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _register = register ?? throw new ArgumentNullException(nameof(register));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Creates <paramref name="candidate"/>'s row, or writes nothing.</summary>
    internal async Task<CandidateCreateResult> CreateAsync(DocketCandidate candidate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.RightId == Guid.Empty)
            throw new ArgumentException("A candidate names the right it is about.", nameof(candidate));
        if (candidate.Original is not null || candidate.Sources.Count == 0)
            throw new ArgumentException("A new candidate has a source and no correction.", nameof(candidate));
        if (candidate.IsFinished)
            throw new ArgumentException("A new candidate is not finished.", nameof(candidate));

        var id = FreshRecordId.Create();
        var stored = candidate with { Id = id.Value, Version = 1 };
        var body = BodyOf(stored);
        List<DataverseWriteItemMapper.MappedLookup> lookups =
        [
            new(EngineEventRegardingLock.RightColumn, EngineEventColumns.EngineRightTable, EngineEventCreator.EngineRightEntitySet, stored.RightId),
            new(EngineEventColumns.EngineRight, EngineEventColumns.EngineRightTable, EngineEventCreator.EngineRightEntitySet, stored.RightId),
        ];

        var type = await EngineEventCreator.ResolveEventTypeAsync(_dataverse, DocketCandidate.TypeCode, _logger, ct).ConfigureAwait(false);
        if (type.Code == EngineEventCreator.EventTypeReadFailedCode)
            return new CandidateCreateResult(CandidateCreateOutcome.NotCreated, null, type.Code);
        if (type.Id is { } typeId && type.Kind == (int)EventTypeCatalogKind.Task)
        {
            body[EngineEventCreator.EventTypeBind] = $"/{EventTypeRef.EntitySet}({typeId:D})";
            lookups.Add(new(EngineEventRegardingLock.TypeLookupColumn, EventTypeColumns.Table, EventTypeRef.EntitySet, typeId));
        }

        // The seal is the last column of the finished body, over the id chosen here: the row and its seal are one create.
        if (EngineRowSeal.ForCreate(id.Value, body) is not { } seal)
            return new CandidateCreateResult(CandidateCreateOutcome.NotCreated, null, NotSealableCode);
        body[EngineEventColumns.EngineSeal] = seal;

        var request = new RecordCreationRequest(
            EngineEventColumns.Table,
            new RecordCreationPayload.Mapped(new DataverseWriteItemMapper.MappedItem(
                JsonSerializer.Serialize(body), [.. body.Keys.Select(k => SecureRootInheritance.NormalizeColumn(k).Trim())])
            {
                Lookups = [.. lookups],
            }))
        {
            CorrelationId = id.Value.ToString("N"),
            EngineRoute = new EngineRunRoute(EngineRunKind.Intake, id.Value),
            PreChosenId = id,
            Grantor = AssignedAccessGrantor.None,
        };

        if (await _records.DecideOnlyAsync(request, RecordCreationPrincipal.ForSystem(), ct).ConfigureAwait(false) is { } undecided && NoOwner(undecided))
            return NotStored(stored, undecided);

        if (!await OpenEntryAsync(stored, ct).ConfigureAwait(false))
            return new CandidateCreateResult(CandidateCreateOutcome.NotCreated, null, NotRegisteredCode);

        var outcome = await _records.CreateAsync(request, RecordCreationPrincipal.ForSystem(), ct).ConfigureAwait(false);
        if (outcome.CreatedId is not null)
        {
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId} stored under right {RightId}.", stored.Id, stored.RightId);
            await MarkStoredAsync(stored, ct).ConfigureAwait(false);
            return new CandidateCreateResult(CandidateCreateOutcome.Created, stored, null);
        }

        if (outcome.Refusal?.Code == RecordCreationService.EngineClaimHeldCode)
            return new CandidateCreateResult(CandidateCreateOutcome.ClaimHeld, null, outcome.Refusal.Code);

        return NotStored(stored, outcome.Refusal);
    }

    /// <summary>Whether the refusal says that the row has no owner: none could be decided, or the decision faulted.</summary>
    internal static bool NoOwner(RecordCreationRefusal refusal) =>
        refusal.Kind == RecordCreationRefusalKind.OwnerUnresolved || refusal.Code == RecordCreationRefusal.OwnerUnavailableCode;

    /// <summary>Logs a refused create and answers it. An owner that could not be decided has one code here (<see cref="OwnerNotDecidedCode"/>).</summary>
    private CandidateCreateResult NotStored(DocketCandidate stored, RecordCreationRefusal? refusal)
    {
        var code = refusal?.Kind == RecordCreationRefusalKind.OwnerUnresolved ? OwnerNotDecidedCode : refusal?.Code;
        _logger.LogWarning("[RULES-INTAKE] a candidate of right {RightId} was not stored: {Kind} {Code}.", stored.RightId, refusal?.Kind, code);
        return new CandidateCreateResult(CandidateCreateOutcome.NotCreated, null, code);
    }

    /// <summary>Opens the register entry; false when the candidate may not be created. A fault is an answer here, never "go on without one".</summary>
    private async Task<bool> OpenEntryAsync(DocketCandidate stored, CancellationToken ct)
    {
        try
        {
            await _register.OpenCandidateAsync(stored.Id, stored.RightId, ProcessingJobType.RulesEvaluation, _configuration, ct).ConfigureAwait(false);
            return true;
        }
        catch (RulesRunRefusedException ex)
        {
            _logger.LogError("[RULES-INTAKE] a candidate of right {RightId} was not stored: another row is at its register entry's id ({Code}, {Reason}).", stored.RightId, ex.Code, ex.Reason);
            return false;
        }
        catch (RulesRunOwnerRefusedException ex)
        {
            _logger.LogError("[RULES-INTAKE] a candidate of right {RightId} was not stored: its register entry has no owner ({Reason}).", stored.RightId, ex.RefusalCode);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-INTAKE] a candidate of right {RightId} was not stored: its register entry could not be opened ({ExceptionType}).", stored.RightId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Marks the entry stored, with the candidate's reviewer when it has one. The candidate exists whatever becomes of this write.</summary>
    private async Task MarkStoredAsync(DocketCandidate stored, CancellationToken ct)
    {
        try
        {
            await _register.ChangeCandidateAsync(stored.Id, entry => entry with { Stored = true, Reviewer = stored.OwnerId }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: its register entry was not marked stored ({ExceptionType}); the register check does it.", stored.Id, ex.GetType().Name);
        }
    }

    /// <summary>The row's columns, without its type lookup and seal.</summary>
    internal static Dictionary<string, object?> BodyOf(DocketCandidate stored)
    {
        var right = $"/{EngineEventCreator.EngineRightEntitySet}({stored.RightId:D})";
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [CreateTaskHandler.NameColumn] = RowName,
            [EngineEventRegardingLock.TypeCodeColumn] = DocketCandidate.TypeCode,
            [EngineEventColumns.Source] = EngineEventColumns.EngineSourceValue,
            [RegardingRightBind] = right,
            [EngineEventCreator.EngineRightBind] = right,
            [EngineEventColumns.IntentKey] = stored.Key.ToClaimKey(),
            [EngineEventColumns.CandidateId] = stored.Id.ToString("D"),
            [EngineEventColumns.IntakeChannel] = (int)stored.Sources[0].Channel,
            [EngineEventColumns.ConfidenceBand] = (int)stored.ShownBand,
            [EngineEventColumns.ConfirmationState] = (int)stored.State,
            [EngineEventColumns.CandidatePayload] = CandidatePayload.SerializeStored(stored),
            [EngineEventColumns.CandidateFinished] = false,
        };
    }
}
