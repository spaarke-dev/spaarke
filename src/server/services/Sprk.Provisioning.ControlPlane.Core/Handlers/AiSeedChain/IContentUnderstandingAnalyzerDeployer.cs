// -----------------------------------------------------------------------------
// IContentUnderstandingAnalyzerDeployer.cs
//
// H12a seam for the eBilling Content Understanding setup (closes #1915 / ebilling-r1 DEF-001): the stamp's model
// defaults and its invoice analyzers. Two implementations, parity with IAiContentSeeder:
// RestApiContentUnderstandingAnalyzerDeployer (production, data-plane REST as the L2 identity) and the H12a unit
// tests' fake.
//
// §11 justification — existing: scripts/content-understanding/Deploy-Analyzers.ps1 (the operator script; the L2 Worker
// never shells out) and IAiContentSeeder (Dataverse, not Content Understanding). Extension rejected: a different service
// and API. Cost of doing nothing: an eBilling stamp gets a Content Understanding account with no analyzers, so every
// invoice extraction fails until someone runs the script by hand.
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;

/// <summary>Sets a stamp's Content Understanding model defaults and creates its invoice analyzers, create-if-missing.</summary>
public interface IContentUnderstandingAnalyzerDeployer
{
    /// <summary>
    /// Sets the defaults and creates every embedded analyzer the account does not have. An analyzer that exists and
    /// equals its file is left alone; one that exists and DIFFERS refuses the whole setup before anything is written.
    /// </summary>
    Task<ContentUnderstandingSetupOutcome> SetUpAsync(string endpoint, CancellationToken cancellationToken);
}

/// <summary>What the Content Understanding setup did.</summary>
public abstract record ContentUnderstandingSetupOutcome
{
    private ContentUnderstandingSetupOutcome()
    {
    }

    /// <summary>Defaults set; every analyzer present and equal to its file. <paramref name="Summary"/> is for runNotes.</summary>
    public sealed record Success(string Summary) : ContentUnderstandingSetupOutcome;

    /// <summary>A deployed analyzer differs from its file. Nothing was written (no defaults PATCH, no PUT).</summary>
    public sealed record Differs(string Diagnostic) : ContentUnderstandingSetupOutcome;

    /// <summary>A call failed. What was written stays (the defaults merge, created analyzers); a re-run continues.</summary>
    public sealed record Failed(string Diagnostic) : ContentUnderstandingSetupOutcome;
}
