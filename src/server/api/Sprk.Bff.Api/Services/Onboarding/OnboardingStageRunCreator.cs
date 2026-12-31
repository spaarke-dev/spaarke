using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// The one creator of an onboarding batch's stage runs (spaarke-data-onboarding-r1 task 036b round 2; uac-r2 ruling 2026-12-08):
/// a <c>sprk_processingjob</c> row of job type 8, Queued, owned by the team the ownership resolver gives over the run's own
/// <c>sprk_importbatch</c> lookup. Copied from <c>IntakeRunStore.TryCreateRunAsync</c>.
/// </summary>
/// <remarks>
/// <para><b>Owner.</b> The creator resolves the owner itself (<see cref="IRecordOwnershipResolver.ResolveOwnerAsync"/> over
/// <see cref="RecordOwnershipContext.ForChild"/>: the batch is a non-secure core, so the configured batch approver team, task 036a).
/// <b>No method takes an owner id or a team</b> (a reflection test pins it): a caller cannot choose who owns a run. A resolver refusal
/// throws <see cref="OnboardingStageRunOwnerRefusedException"/> and no row is written.</para>
/// <para><b>Person.</b> The calling person's <c>systemuser</c> id is stamped as <c>sprk_createdbyperson</c> (through
/// <see cref="RecordCreatorPerson"/>) and <c>sprk_initiatedby</c>: the four-eyes check at approval reads <c>sprk_createdbyperson</c> of every
/// run of the batch (task 036c). The job adopts and completes the run and writes no person (<c>ImportBatchStageRuns</c>).</para>
/// <para><b>Idempotent.</b> The run id and key are batch + stage + attempt (<see cref="ImportBatchStageRuns.RunIdFor"/>); the same
/// create repeated writes nothing and returns the existing run. The run's correlation id is its own id: the value the job is started with
/// as <c>--correlation-id</c>.</para>
/// <para>§11: <i>Existing</i> - <c>IntakeRunStore.TryCreateRunAsync</c> (an intake run owned from its request). <i>Extension</i> - it is
/// intake-specific (request lookup, run state) and the job must not reference it; its pattern is copied, not forked from its code.
/// <i>Cost of doing nothing</i> - a stage run created by the job or without a resolved owner would sit under the job identity's team,
/// outside the audience of its batch.</para>
/// </remarks>
public class OnboardingStageRunCreator
{
    private const string RunEntity = "sprk_processingjob";
    private const string OwnerColumn = "ownerid";

    /// <summary>What the run was asked with: ids, hashes and a number, never content.</summary>
    internal const string PayloadColumn = "sprk_payload";

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly ILogger<OnboardingStageRunCreator> _logger;

    public OnboardingStageRunCreator(
        IGenericEntityService entities, IRecordOwnershipResolver ownership, ILogger<OnboardingStageRunCreator> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Creates the Queued run of <paramref name="stage"/>, <paramref name="attempt"/>, for <paramref name="batchId"/>; the same call
    /// repeated returns the existing run and writes nothing.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="stage">The stage name (<c>^[a-z][a-z0-9-]{0,39}$</c>).</param>
    /// <param name="attempt">The attempt, 1 or more.</param>
    /// <param name="callingPerson">The <c>systemuser</c> id of the person starting the stage (never empty: a run always names who asked).</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="voided">The approval that the start voids, when the batch is Approved: the run names it.</param>
    /// <exception cref="ArgumentException">A bad batch, stage or attempt, or no calling person.</exception>
    /// <exception cref="InvalidOperationException">A row with the run's id exists but is not this batch's stage run, or is not owned by
    /// the team the resolver gives now: it is never reused.</exception>
    /// <exception cref="OnboardingStageRunOwnerRefusedException">No owner team resolves for the batch; no row was written.</exception>
    /// <exception cref="OnboardingStageRunStartedByAnotherPersonException">The run exists and records another person (or none); it is
    /// not handed to this caller.</exception>
    public virtual async Task<ImportBatchStageRunStart> CreateRunAsync(
        Guid batchId, string stage, int attempt, Guid callingPerson, CancellationToken ct, OnboardingVoidedApproval? voided = null)
    {
        var runId = ImportBatchStageRuns.RunIdFor(batchId, stage, attempt); // validates the key before any I/O
        if (callingPerson == Guid.Empty)
        {
            throw new ArgumentException("A stage run names the person who started it.", nameof(callingPerson));
        }

        var entity = new Entity(RunEntity, runId)
        {
            [ImportBatchStageRuns.NameColumn] = $"Onboarding {stage} #{attempt} {batchId:N}",
            [ImportBatchStageRuns.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.OnboardingStage),
            [ImportBatchStageRuns.StatusColumn] = new OptionSetValue(ImportBatchStageRuns.StatusQueued),
            [ImportBatchStageRuns.BatchColumn] = new EntityReference(ImportBatchStore.EntityName, batchId),
            [ImportBatchStageRuns.StageColumn] = stage,
            [ImportBatchStageRuns.IdempotencyKeyColumn] = ImportBatchStageRuns.IdempotencyKeyFor(batchId, stage, attempt),
            [ImportBatchStageRuns.CorrelationColumn] = runId.ToString("D"),
        };

        if (voided is not null)
        {
            entity[PayloadColumn] = JsonSerializer.Serialize(new { voidedApproval = voided }, PayloadJson);
        }

        var owner = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(entity), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
        {
            _logger.LogWarning("Onboarding stage run {RunId} not created: no owner resolved for batch {BatchId} ({ReasonCode})",
                runId, batchId, owner.RefusalCode);
            throw new OnboardingStageRunOwnerRefusedException(runId, owner.RefusalCode ?? "record_owner_unresolved");
        }

        entity["ownerid"] = new EntityReference("team", owner.OwningTeamId!.Value);
        RecordCreatorPerson.Stamp(entity, callingPerson);
        entity[ImportBatchStageRuns.InitiatedByColumn] = new EntityReference("systemuser", callingPerson);

        try
        {
            await _entities.CreateAsync(entity, ct).ConfigureAwait(false);
            _logger.LogInformation("Import batch {BatchId}: stage {Stage} attempt {Attempt} queued as run {RunId}", batchId, stage, attempt, runId);
            return new ImportBatchStageRunStart(runId, Created: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A repeated create fails on the primary key: the run already exists. Anything else rethrows.
            var existing = await ReadExistingAsync(runId, ct).ConfigureAwait(false);
            if (existing is null)
            {
                throw;
            }

            if (!ImportBatchStageRuns.IsStageRunOf(existing, batchId, stage, attempt))
            {
                throw new InvalidOperationException($"Row {runId} exists but is not stage run {stage} #{attempt} of batch {batchId}.");
            }

            // The existing run is reused only when it is owned by the team resolved now: a row at the run's id under any other owner is
            // never adopted as this run.
            var existingOwner = existing.GetAttributeValue<EntityReference>(OwnerColumn);
            if (existingOwner is null
                || !string.Equals(existingOwner.LogicalName, "team", StringComparison.Ordinal)
                || existingOwner.Id != owner.OwningTeamId!.Value)
            {
                throw new InvalidOperationException(
                    $"Row {runId} is stage run {stage} #{attempt} of batch {batchId} but is not owned by the batch's resolved owner team; it is not reused.");
            }

            // uac-r2 gate review: the existing run is reused only by the person it records. The four-eyes check at approval compares the
            // approver with sprk_createdbyperson of every run of the batch, so handing another person's run to this caller would leave
            // this caller recorded on no run. A run that records nobody is not reused either (fail closed).
            var existingPerson = existing.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column);
            if (existingPerson is null
                || !string.Equals(existingPerson.LogicalName, RecordCreatorPerson.TargetEntity, StringComparison.OrdinalIgnoreCase)
                || existingPerson.Id != callingPerson)
            {
                _logger.LogWarning(
                    "Import batch {BatchId}: stage {Stage} attempt {Attempt} already has run {RunId}, started by another person; not reused",
                    batchId, stage, attempt, runId);
                throw new OnboardingStageRunStartedByAnotherPersonException(runId);
            }

            _logger.LogInformation("Import batch {BatchId}: stage {Stage} attempt {Attempt} already has run {RunId}", batchId, stage, attempt, runId);
            return new ImportBatchStageRunStart(runId, Created: false);
        }
    }

    private async Task<Entity?> ReadExistingAsync(Guid runId, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(
                RunEntity, runId, [.. ImportBatchStageRuns.IdentityColumns, OwnerColumn, RecordCreatorPerson.Column], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The read decides only whether the failed create was a duplicate; if it cannot tell, the create's own failure surfaces.
            _logger.LogWarning("Onboarding stage run {RunId}: the duplicate check could not read the row ({ExceptionType})", runId, ex.GetType().Name);
            return null;
        }
    }
}

/// <summary>An approval that a stage start voids, as the batch held it. The Decision Record itself is never changed.</summary>
public sealed record OnboardingVoidedApproval(Guid? DecisionRecordId, string? ReportHash, string? TriggerPolicyHash, int? MappingVersion);

/// <summary>The stage run's owner team could not be resolved (<see cref="IRecordOwnershipResolver"/> refused); no run was created.</summary>
public sealed class OnboardingStageRunOwnerRefusedException(Guid runId, string refusalCode)
    : InvalidOperationException($"Onboarding stage run {runId}: no owner team resolved ({refusalCode}); the run was not created.")
{
    public Guid RunId { get; } = runId;

    /// <summary>The resolver's stable refusal code (<see cref="RecordOwnerRefusal"/>).</summary>
    public string RefusalCode { get; } = refusalCode;
}

/// <summary>
/// The run of this batch, stage and attempt already exists and records another person (or none) as the person who started it; it is
/// not handed to this caller, and nothing was written. The caller starts the stage under a new attempt.
/// </summary>
/// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="OnboardingStageRunOwnerRefusedException"/> and the
/// <see cref="InvalidOperationException"/> of a row that is not this run, neither of which a caller can tell apart as "retry under a new
/// attempt". (2) Extension — a sibling type of the creator's existing refusal. (3) Cost of doing nothing — the second person would be
/// told the run was theirs while the run records the first, so the four-eyes check at approval would not see the second person.</remarks>
public sealed class OnboardingStageRunStartedByAnotherPersonException(Guid runId)
    : InvalidOperationException($"Onboarding stage run {runId} was started by another person; it is not reused for this caller.")
{
    public Guid RunId { get; } = runId;
}
