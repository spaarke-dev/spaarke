namespace Spaarke.Dataverse.Onboarding;

/// <summary>Whether a stage may be started on a batch (<see cref="ImportBatchStageStarts.Check"/>).</summary>
public enum ImportBatchStageStartCheck
{
    /// <summary>The stage may start.</summary>
    Allowed,

    /// <summary>No stage of this name is started by a person's request.</summary>
    UnknownStage,

    /// <summary>The batch's status does not allow this stage.</summary>
    WrongState,

    /// <summary>The batch is Approved and the request does not say that the approval may be voided.</summary>
    WouldVoidTheApproval,
}

/// <summary>
/// The person who starts a stage, as the server that authorized them knows them. Only the BFF implements it, from its own decision about the
/// caller; the onboarding job has no person to give (<c>StageStartCallerGuardTests</c>).
/// </summary>
public interface IImportBatchStageStarter
{
    /// <summary>The <c>systemuserid</c> of the authorized caller; never the empty id.</summary>
    Guid SystemUserId { get; }
}

/// <summary>
/// Which stage a person may start on a batch of which status (spaarke-data-onboarding-r1 task 042,
/// <c>notes/042-stage-start.md</c> section 2). A pure function, with no I/O.
/// </summary>
/// <remarks>
/// <para>Every start leaves the batch Staged (<see cref="ImportBatchStore.StageForStartAsync"/>). A stage that starts elsewhere (the load, the
/// rollback) is not in this list: it brings its own rule.</para>
/// <para>Component justification (CLAUDE.md §11): Existing: <see cref="ImportBatchStateMachine"/>. Extension: it knows statuses, not stages; a
/// move to Staged is allowed there for a stage that may not make it. Cost of doing nothing: the route and the store would each keep their own
/// rule.</para>
/// </remarks>
public static class ImportBatchStageStarts
{
    /// <summary>The stages a person starts here.</summary>
    public static IReadOnlyList<string> Stages { get; } =
        [ImportBatchStageRuns.ExtractStage, ImportBatchStageRuns.ProfileStage, ImportBatchStageRuns.MapStage, ImportBatchStageRuns.ValidateStage];

    /// <summary>Whether <paramref name="stage"/> may start on a batch of <paramref name="status"/>.</summary>
    /// <param name="stage">The stage's name, in its exact case.</param>
    /// <param name="status">The batch's status; null (not known) allows nothing.</param>
    /// <param name="voidApproval">The person said that the approval may be lost. It counts for an Approved batch only.</param>
    public static ImportBatchStageStartCheck Check(string? stage, ImportBatchStatus? status, bool voidApproval)
    {
        if (stage is null || !Stages.Contains(stage, StringComparer.Ordinal))
        {
            return ImportBatchStageStartCheck.UnknownStage;
        }

        return status switch
        {
            ImportBatchStatus.Staged => ImportBatchStageStartCheck.Allowed,
            ImportBatchStatus.Draft when stage == ImportBatchStageRuns.ExtractStage => ImportBatchStageStartCheck.Allowed,
            ImportBatchStatus.Validated when stage != ImportBatchStageRuns.ProfileStage => ImportBatchStageStartCheck.Allowed,
            ImportBatchStatus.Approved when stage == ImportBatchStageRuns.ExtractStage =>
                voidApproval ? ImportBatchStageStartCheck.Allowed : ImportBatchStageStartCheck.WouldVoidTheApproval,
            _ => ImportBatchStageStartCheck.WrongState,
        };
    }
}
