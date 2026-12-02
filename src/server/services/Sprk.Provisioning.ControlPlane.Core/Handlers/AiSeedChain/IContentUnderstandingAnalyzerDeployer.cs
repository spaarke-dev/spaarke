// -----------------------------------------------------------------------------
// IContentUnderstandingAnalyzerDeployer.cs
//
// eBilling seam for the stamp's Content Understanding setup (closes #1915 / ebilling-r1 DEF-001): the model defaults
// and the invoice analyzers. H4b calls it before it writes the eBilling settings, so Ebilling__Enabled=true never
// reaches the BFF before the analyzers exist. Two implementations, parity with IAiContentSeeder:
// RestApiContentUnderstandingAnalyzerDeployer (production, data-plane REST as the L2 identity) and the H4b unit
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
    /// Sets the defaults and creates every embedded analyzer the account does not have. An analyzer that exists, is
    /// ready and equals its file is left alone; one that exists and DIFFERS refuses the whole setup before anything is
    /// written. <paramref name="expectedAccountName"/> is the stamp's account (<see cref="ContentUnderstandingAccount.Name"/>):
    /// an endpoint on any other host is refused before a token is requested or sent.
    /// </summary>
    Task<ContentUnderstandingSetupOutcome> SetUpAsync(string endpoint, string expectedAccountName, CancellationToken cancellationToken);
}

/// <summary>The stamp's Content Understanding account — customer.bicep's <c>contentUnderstandingName</c>.</summary>
public static class ContentUnderstandingAccount
{
    /// <summary><c>sprk-{customerId}-{environmentName}-cu</c>, exactly customer.bicep's <c>contentUnderstandingName</c>.</summary>
    public static string Name(string customerId, string environmentName) => $"sprk-{customerId}-{environmentName}-cu";

    /// <summary>
    /// True when <paramref name="host"/> is the account's data-plane host: <c>{name}.cognitiveservices.azure.com</c> or
    /// <c>{name}.services.ai.azure.com</c> (case-insensitive).
    /// </summary>
    public static bool IsAccountHost(string host, string accountName)
        => !string.IsNullOrWhiteSpace(accountName)
           && (string.Equals(host, $"{accountName}.cognitiveservices.azure.com", StringComparison.OrdinalIgnoreCase)
               || string.Equals(host, $"{accountName}.services.ai.azure.com", StringComparison.OrdinalIgnoreCase));
}

/// <summary>What the Content Understanding setup did.</summary>
public abstract record ContentUnderstandingSetupOutcome
{
    private ContentUnderstandingSetupOutcome()
    {
    }

    /// <summary>Defaults set; every analyzer present, ready and equal to its file. <paramref name="Summary"/> is for runNotes.</summary>
    public sealed record Success(string Summary) : ContentUnderstandingSetupOutcome;

    /// <summary>A deployed analyzer differs from its file. Nothing was written (no defaults PATCH, no PUT).</summary>
    public sealed record Differs(string Diagnostic) : ContentUnderstandingSetupOutcome;

    /// <summary>A call failed. What was written stays (the defaults merge, created analyzers); a re-run continues.</summary>
    public sealed record Failed(string Diagnostic) : ContentUnderstandingSetupOutcome;

    /// <summary>
    /// The endpoint is not the stamp's account (or not an https URL). No token was requested and no request was sent; a
    /// re-run with the same run inputs refuses the same way.
    /// </summary>
    public sealed record Refused(string Diagnostic) : ContentUnderstandingSetupOutcome;
}
