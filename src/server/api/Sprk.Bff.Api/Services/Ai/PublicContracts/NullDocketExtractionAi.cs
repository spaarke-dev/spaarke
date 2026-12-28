namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Null-Object implementation of <see cref="IDocketExtractionAi"/> (ADR-032), resolved when <c>Rules:Extraction:Enabled=false</c> (the
/// default): returns <see cref="DocketExtractionOutcome.Disabled"/> with no fields, for any input including null, and never throws.
/// </summary>
/// <remarks>
/// P2 "graceful degradation" shape, like <see cref="NullCommunicationTriageAi"/>, not the P3 fail-fast shape: the callers are the
/// docketing intake paths, where AI off must mean "the item goes to the red manual queue and nothing else changes" (spec NFR-09). The
/// result is not a silent empty: its outcome says Disabled and its <see cref="DocketExtractionResult.FailureCode"/> is
/// <see cref="ErrorCode"/>, so the review queue can show why there are no extracted fields. No dependencies, so it cannot fail to build.
/// </remarks>
public sealed class NullDocketExtractionAi : IDocketExtractionAi
{
    /// <summary>The failure code of every result this implementation returns.</summary>
    public const string ErrorCode = "rules.extraction.disabled";

    private static readonly Task<DocketExtractionResult> Disabled =
        Task.FromResult(DocketExtractionResult.NoExtraction(DocketExtractionOutcome.Disabled, ErrorCode));

    /// <inheritdoc />
    public Task<DocketExtractionResult> ExtractAsync(DocketExtractionRequest request, CancellationToken cancellationToken = default) => Disabled;
}
