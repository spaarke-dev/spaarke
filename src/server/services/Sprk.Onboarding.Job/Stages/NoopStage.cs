using Microsoft.Extensions.Logging;

namespace Sprk.Onboarding.Job.Stages;

/// <summary>
/// The skeleton's only stage: proves argument parsing, dispatch, logging and exit codes end to end
/// (and runs inside the image in CI) without touching Azure or Dataverse. It receives
/// <see cref="Guid.Empty"/> when no batch is given.
/// </summary>
public sealed class NoopStage : IOnboardingStage
{
    private readonly ILogger<NoopStage> _logger;

    public NoopStage(ILogger<NoopStage> logger) => _logger = logger;

    public string Name => StageNames.Noop;

    public Task RunAsync(Guid batchId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _logger.LogInformation("Noop stage ran. BatchId={BatchId}", batchId);
        return Task.CompletedTask;
    }
}

/// <summary>Names of stages the job itself needs to know about.</summary>
public static class StageNames
{
    /// <summary>The stage that does nothing; needs no batch id and no stamp configuration.</summary>
    public const string Noop = "noop";

    /// <summary>Copies the source rows into staging (task 031).</summary>
    public const string Extract = "extract";

    /// <summary>Describes the staged source rows (task 031).</summary>
    public const string Profile = "profile";

    /// <summary>Applies the mapping to the staged source rows (task 034).</summary>
    public const string Map = "map";

    /// <summary>Checks the mapped rows and writes the validation report (task 034).</summary>
    public const string Validate = "validate";
}
