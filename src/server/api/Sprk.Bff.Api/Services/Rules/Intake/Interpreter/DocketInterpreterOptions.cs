using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Rules.Intake.Interpreter;

/// <summary>Options of the AI signal interpreter (ADR-018; spaarke-rules-engine-r1 task 508, FR-33, NFR-09). Section <c>Rules:Interpreter</c>.</summary>
/// <remarks>
/// <para><b>Enabled</b> (default false in every environment): off resolves <see cref="NullDocketSignalInterpreter"/> and no model is called. On is a
/// deliberate step after task 710 has seeded the DOCKET-INTERPRET Action and Binding.</para>
/// <para><b>HighThresholds</b>: Action type code to the calibrated score (above 0, at most 1) at which a result that passed every check is yellow.
/// Task 509 produces them; an Action type without one is red-only, and the default is none, so everything is red.</para>
/// <para><b>CalibratedModel</b>: the model and version the thresholds were measured with, as the service names it in its answer. An answer of any
/// other model is red: a deployment can get another model under the same name. Required with thresholds, and with its version's date: a name without
/// one (an alias) stays the same when the version changes.</para>
/// <para><b>CalibratedActionVersion</b>: the version of the DOCKET-INTERPRET Action the thresholds were measured with. An edited Action row is
/// another version, and its answers are red. So are those of an Action with reference knowledge or live choices, which has no version. Required with thresholds.</para>
/// <para><b>Release rule:</b> a build goes to an environment with a threshold only when the workflow "Interpreter eval CI" is green on that exact
/// commit; otherwise the threshold is taken out first (issue 4774, condition 8).</para>
/// <para><b>PinnedModelTier</b>: an Action row with another tier does not run (NFR-08).</para>
/// </remarks>
internal sealed partial class DocketInterpreterOptions : IValidatableObject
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

    /// <summary>The answering model the thresholds were measured with (<c>answeringModel</c> of <c>interpreter-thresholds.json</c>).</summary>
    public string? CalibratedModel { get; set; }

    /// <summary>The Action version the thresholds were measured with (<c>actionVersion</c> of <c>interpreter-thresholds.json</c>).</summary>
    public string? CalibratedActionVersion { get; set; }

    /// <summary>Whether the thresholds were measured with this model. Exact, and never true when either name is unknown.</summary>
    internal bool AreMeasuredWith(string? answeringModel) =>
        !string.IsNullOrWhiteSpace(answeringModel) && string.Equals(answeringModel, CalibratedModel, StringComparison.Ordinal);

    /// <summary>Whether the thresholds were measured with this version of the Action. Exact, and never true when either is unknown.</summary>
    internal bool AreMeasuredWithAction(string? actionVersion) =>
        !string.IsNullOrWhiteSpace(actionVersion) && string.Equals(actionVersion, CalibratedActionVersion, StringComparison.Ordinal);

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Written so that NaN is refused too.
        if (HighThresholds.Values.Any(t => !(t > 0d && t <= 1d)))
        {
            yield return new ValidationResult("Every high threshold must be above 0 and at most 1.", [nameof(HighThresholds)]);
        }

        if (HighThresholds.Count > 0 && !DatedModel().IsMatch(CalibratedModel ?? string.Empty))
        {
            yield return new ValidationResult("High thresholds need the model and version they were measured with, such as gpt-4.1-mini-2025-04-14.", [nameof(CalibratedModel)]);
        }

        if (HighThresholds.Count > 0 && !Version().IsMatch(CalibratedActionVersion ?? string.Empty))
        {
            yield return new ValidationResult("High thresholds need the version of the Action they were measured with, 16 hex digits.", [nameof(CalibratedActionVersion)]);
        }
    }

    [GeneratedRegex(@"^\S+-\d{4}-\d{2}-\d{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatedModel();

    [GeneratedRegex(@"^[0-9a-f]{16}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Version();
}
