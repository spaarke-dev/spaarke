namespace Sprk.Onboarding.Job.Stages;

/// <summary>
/// One re-runnable stage of the onboarding pipeline (spec FR-01). The job runs exactly one stage per
/// process, chosen by <c>--stage {Name}</c>.
/// </summary>
/// <remarks>
/// Contract: each stage is registered by its own task's extension method with
/// <see cref="StageRegistrationExtensions.AddOnboardingStage{TStage}"/> (a keyed registration under its name), which
/// <see cref="OnboardingJobModule"/> calls. <see cref="StageDispatcher"/> builds ONLY the stage named on the command line,
/// after the host has started, so a stage may depend on Dataverse or the credential without breaking the other stages.
/// Two registrations with one name fail the job at start.
/// Stage names are lower-case letters, digits and hyphens (<c>extract</c>, <c>crosswalk-suggest</c>).
/// Logs and exception messages must carry ids, counts, durations and codes only (ADR-015, NFR-07).
/// </remarks>
public interface IOnboardingStage
{
    /// <summary>The stage name used on the command line.</summary>
    string Name { get; }

    /// <summary>Runs the stage for one onboarding batch. Re-running must be safe.</summary>
    /// <param name="batchId">The batch to process; <see cref="Guid.Empty"/> only for <c>noop</c>.</param>
    /// <param name="ct">Cancelled on shutdown or when the stage timeout elapses.</param>
    Task RunAsync(Guid batchId, CancellationToken ct);
}
