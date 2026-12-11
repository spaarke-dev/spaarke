using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.Workflows;

/// <summary>
/// ADR-032 kill-switch peer of <see cref="MatterSummaryWorkflow"/>, registered when the compound AI gate is OFF
/// (<c>Analysis:Enabled=false</c> or <c>DocumentIntelligence:Enabled=false</c>). It mirrors
/// <see cref="Narrators.NullDailyBriefingNarrator"/>: the real workflow needs <see cref="AnalysisActionService"/>, which the
/// compound-OFF host does not register, and the coded-workflow assembly scan binds every workflow into the registry, so without
/// this peer the DI graph would not validate. It is the same workflow identity (it inherits <c>WorkflowClassRef</c>, so the
/// scan does not register it separately) and throws <see cref="FeatureDisabledException"/> on first use.
/// </summary>
[WorkflowHost(WorkflowHost.InRequest)] // Task 061 (FR-26): the AI-off stand-in runs where its base runs.
public sealed class NullMatterSummaryWorkflow : MatterSummaryWorkflow
{
    private const string ErrorCode = "ai.matter-summary.disabled";
    private const string DetailMessage =
        "The matter summary requires Analysis:Enabled=true AND DocumentIntelligence:Enabled=true.";

    private readonly ILogger<MatterSummaryWorkflow> _logger;

    public NullMatterSummaryWorkflow(ILogger<MatterSummaryWorkflow> logger)
        : base(logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public override Task<object?> ExecuteAsync(CodedWorkflowContext context, CancellationToken cancellationToken)
    {
        _logger.LogDebug(
            "NullMatterSummaryWorkflow.ExecuteAsync invoked while the AI feature is disabled (errorCode={ErrorCode}).",
            ErrorCode);

        throw new FeatureDisabledException(ErrorCode, DetailMessage);
    }
}
