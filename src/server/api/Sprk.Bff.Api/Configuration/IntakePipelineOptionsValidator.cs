using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Configuration;

/// <summary>
/// Startup validation of <see cref="IntakePipelineOptions"/> (spaarke-intake-pipeline-r1 task 021c-5): <see cref="IntakePipelineOptions.MaxSubjectsPerRun"/>
/// must be within 1..<see cref="MaxSubjectsPerRunCeiling"/>.
/// </summary>
/// <remarks>
/// <para>Above the ceiling a run with that many subjects could be created (the submit route accepts up to the setting), but the engine
/// dispatch id cannot name subject 3 or later (<see cref="IntakeEngineDispatchId.MaxSubject"/> = 2, the engine's own bound), so the
/// dispatcher throws at the fourth subject's first engine step. Below 1 no submit could ever be accepted. Both are setting mistakes, so the
/// host refuses to start rather than fail later (<c>ValidateOnStart</c>, <c>JobProcessingModule</c>). Every other member keeps its own
/// read-time fallback and is not checked here.</para>
/// <para>§11: <i>Existing</i> - <see cref="IntakePipelineOptions.EffectiveMaxSubjectsPerRun"/> falls back to 3 below 1 but has no upper
/// bound. <i>Extension</i> - a read-time clamp would silently review fewer documents than the setting says; a start-time refusal names
/// the mistake. <i>Cost of doing nothing</i> - <c>IntakePipeline__MaxSubjectsPerRun=4</c> starts the host and fails the run of the first
/// four-document submit at its engine dispatch.</para>
/// </remarks>
public sealed class IntakePipelineOptionsValidator : IValidateOptions<IntakePipelineOptions>
{
    /// <summary>The highest accepted <see cref="IntakePipelineOptions.MaxSubjectsPerRun"/>: subjects 0..<see cref="IntakeEngineDispatchId.MaxSubject"/>.</summary>
    public const int MaxSubjectsPerRunCeiling = IntakeEngineDispatchId.MaxSubject + 1;

    public ValidateOptionsResult Validate(string? name, IntakePipelineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.MaxSubjectsPerRun is >= 1 and <= MaxSubjectsPerRunCeiling
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"IntakePipeline:MaxSubjectsPerRun must be between 1 and {MaxSubjectsPerRunCeiling} (the engine names subjects 0..{IntakeEngineDispatchId.MaxSubject}); "
                + $"it is {options.MaxSubjectsPerRun}. App Service form: IntakePipeline__MaxSubjectsPerRun.");
    }
}
