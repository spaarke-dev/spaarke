using System.ComponentModel.DataAnnotations;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Rules.Intake.Interpreter;

/// <summary>Options of the AI signal interpreter (ADR-018; spaarke-rules-engine-r1 task 508, FR-33, NFR-09). Section <c>Rules:Interpreter</c>.</summary>
/// <remarks>
/// <para><b>Enabled</b> (default false in every environment): off resolves <see cref="NullDocketSignalInterpreter"/> and no model is called. On is a
/// deliberate step after task 710 has seeded the DOCKET-INTERPRET Action and Binding.</para>
/// <para><b>HighThresholds</b>: Action type code to the calibrated score (above 0, at most 1) at which a result that passed every check is yellow.
/// Task 509 produces them; an Action type without one is red-only, and the default is none, so everything is red.</para>
/// <para><b>PinnedModelTier</b>: the thresholds hold for one model, so an Action row with another tier does not run (NFR-08).</para>
/// </remarks>
internal sealed class DocketInterpreterOptions : IValidatableObject
{
    /// <summary>The configuration section.</summary>
    internal const string SectionName = "Rules:Interpreter";

    /// <summary>Run the interpreter. Default false (Null-Object).</summary>
    public bool Enabled { get; set; }

    /// <summary>The model tier the Action must carry.</summary>
    public AiModelTier PinnedModelTier { get; set; } = AiModelTier.Fast;

    /// <summary>The largest total source text, in characters, sent to the model.</summary>
    [Range(1_000, 400_000)]
    public int MaxSourceCharacters { get; set; } = 60_000;

    /// <summary>How many days before receipt the office's date may lie and still be plausible.</summary>
    [Range(1, 3_650)]
    public int MaxBaseDateAgeDays { get; set; } = 365;

    /// <summary>High threshold per Action type code.</summary>
    public Dictionary<string, double> HighThresholds { get; set; } = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Written so that NaN is refused too.
        if (HighThresholds.Values.Any(t => !(t > 0d && t <= 1d)))
        {
            yield return new ValidationResult("Every high threshold must be above 0 and at most 1.", [nameof(HighThresholds)]);
        }
    }
}
