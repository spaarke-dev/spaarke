namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Null-Object of <see cref="IDocketSignalInterpreter"/> (ADR-032), resolved when <c>Rules:Interpreter:Enabled=false</c> (the default): answers
/// <see cref="DocketInterpretationOutcome.Unresolved"/> for any input including null, and never throws. The P2 graceful shape, like
/// <see cref="NullDocketExtractionAi"/>: AI off means the item stays in the red manual queue and nothing else changes (NFR-09), and the
/// failure code says why. No dependencies, so it cannot fail to build.
/// </summary>
internal sealed class NullDocketSignalInterpreter : IDocketSignalInterpreter
{
    /// <summary>The failure code of every result this implementation returns.</summary>
    internal const string ErrorCode = "rules.interpreter.disabled";

    private static readonly Task<DocketInterpretationResult> Off = Task.FromResult(DocketInterpretationResult.Unresolved(ErrorCode));

    /// <inheritdoc />
    public Task<DocketInterpretationResult> InterpretAsync(DocketInterpretationRequest request, CancellationToken cancellationToken = default) => Off;
}
