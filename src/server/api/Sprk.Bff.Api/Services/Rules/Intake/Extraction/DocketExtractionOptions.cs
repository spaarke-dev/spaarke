using System.ComponentModel.DataAnnotations;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Rules.Intake.Extraction;

/// <summary>
/// Options of docketing field extraction (ADR-018; spaarke-rules-engine-r1 task 506, FR-32, NFR-09). Section <c>Rules:Extraction</c>.
/// </summary>
/// <remarks>
/// <para><b>Enabled</b> (default false in every environment): with it off, <see cref="IDocketExtractionAi"/> resolves to
/// <see cref="NullDocketExtractionAi"/> and <see cref="DocketExtractionAi"/> is never constructed, so no Action is resolved and no model is
/// called. Switching it on is a deliberate step after task 710 has seeded the DOCKET-EXTRACT Action and Binding (owner OK).</para>
/// <para><b>PinnedModelTier</b> (default Fast, the tier task 013 measured): the facade refuses to run when the resolved Action's tier
/// differs, so a tier change on the Action row cannot bypass the re-calibration a model change requires (design 10.2, NFR-08). The tier
/// maps to a deployment through <c>DocumentIntelligence:FastModel</c> (ADR-016).</para>
/// <para><b>MaxSourceCharacters</b> (default 60,000): the facade sends nothing larger (ADR-015 data minimisation); a larger item is
/// <see cref="DocketExtractionOutcome.Unavailable"/> (<c>rules.extraction.source_too_large</c>) and goes to manual review.</para>
/// </remarks>
public sealed class DocketExtractionOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Rules:Extraction";

    /// <summary>Run extraction. Default false (Null-Object).</summary>
    public bool Enabled { get; set; }

    /// <summary>The model tier the Action must carry. Default <see cref="AiModelTier.Fast"/>.</summary>
    public AiModelTier PinnedModelTier { get; set; } = AiModelTier.Fast;

    /// <summary>The largest total source text, in characters, the facade sends to the model.</summary>
    [Range(1_000, 400_000)]
    public int MaxSourceCharacters { get; set; } = 60_000;
}
