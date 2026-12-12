// -----------------------------------------------------------------------------
// GridConfigurationRowVerifier.cs
//
// H13 steps 7d (worklist, ISS-050 #3379) and 7g (external record Documents, #3426 D-51): the stamp has the fixed-id
// sprk_gridconfiguration row and it is IN SYNC with its repo definition (config/worklist.gridconfiguration.json,
// config/external-record-documents.gridconfiguration.json), so the Console Worklist and every external record's Documents
// section work from the first sign-in. The scripts' `-Verify -RequireRow` as an acceptance check, read-only. One verifier,
// called once per row with that row's definition.
//
// VERDICTS: Passed (IN SYNC) | Failed (ABSENT, INACTIVE or DRIFT: H13 quarantines; the remedy is the definition's apply
// script) | Inconclusive (no Dataverse URL or tenant, a token or read failure, or an unreadable embedded definition: H13
// fails Resumable). Never writes. Messages are built from the definition (Label, SourceFile, AbsentImpact, InactiveImpact),
// so the worklist's wording is unchanged.
//
// PLACEMENT (CLAUDE.md §11): Existing — H12b's fixed-grid seeder writes and reads the row back, but nothing at acceptance
// proves it is still there; Extension — reuses FixedGridConfigurationDefinition (the same definition, compare and read as the
// seeder, so the two cannot disagree) and H12b's credential idiom, and generalizes ISS-050's worklist-only verifier instead of
// copying it; Cost of doing nothing — a stamp could reach Ready with a Worklist that answers 503 for every user (ACME,
// 2026-11-30) or an external Documents section that shows a load error (ACME, 2026-12-03).
// -----------------------------------------------------------------------------

using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

namespace Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;

/// <summary>H13's fixed-id grid-configuration row check (ISS-050 worklist, #3426 external record Documents).</summary>
public interface IGridConfigurationRowVerifier
{
    /// <summary>Reads the row the definition names and judges it against the definition. Never writes.</summary>
    Task<GridConfigurationRowOutcome> VerifyAsync(
        GridConfigurationRowRequest request, Func<FixedGridConfigurationDefinition> definition, CancellationToken cancellationToken);
}

/// <summary>Inputs of the row check.</summary>
public sealed record GridConfigurationRowRequest(string CustomerId, string RunId, string TenantId, string DataverseUrl);

/// <summary>Outcome of the row check.</summary>
public abstract record GridConfigurationRowOutcome
{
    private GridConfigurationRowOutcome()
    {
    }

    /// <summary>The row exists, is active and equals the definition.</summary>
    public sealed record Passed(string Summary) : GridConfigurationRowOutcome;

    /// <summary>The row is absent, inactive or differs from the definition.</summary>
    public sealed record Failed(string Problem) : GridConfigurationRowOutcome;

    /// <summary>No verdict: a missing input, a token or read failure, or an unreadable embedded definition.</summary>
    public sealed record Inconclusive(string Diagnostic) : GridConfigurationRowOutcome;
}

/// <summary>Production <see cref="IGridConfigurationRowVerifier"/> (Dataverse Web API, read-only).</summary>
public sealed class GridConfigurationRowVerifier : IGridConfigurationRowVerifier
{
    /// <summary>Named HttpClient for the Dataverse read.</summary>
    public const string HttpClientName = "H13.GridConfigurationRowVerifier";

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;

    /// <summary>Production constructor: the H12b credential idiom (the L2 identity, a Dataverse app user since H10).</summary>
    public GridConfigurationRowVerifier(HttpClient httpClient, IOptions<AppConfigSeedOptions> options)
        : this(httpClient, options, tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }))
    {
    }

    /// <summary>Test seam: injects the credential factory.</summary>
    internal GridConfigurationRowVerifier(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        Func<string, TokenCredential> credentialFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        _httpClient = httpClient;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
        _credentialFactory = credentialFactory;
    }

    /// <inheritdoc/>
    public async Task<GridConfigurationRowOutcome> VerifyAsync(
        GridConfigurationRowRequest request, Func<FixedGridConfigurationDefinition> definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(definition);

        FixedGridConfigurationDefinition resolved;
        try
        {
            resolved = definition();
        }
        catch (InvalidOperationException ex)
        {
            return new GridConfigurationRowOutcome.Inconclusive($"The grid configuration definition could not be read: {ex.Message}");
        }

        var label = resolved.Label;
        if (string.IsNullOrWhiteSpace(request.TenantId) || !Uri.TryCreate(request.DataverseUrl, UriKind.Absolute, out var envUri))
        {
            return new GridConfigurationRowOutcome.Inconclusive(
                $"The {label} check needs the tenant id and an absolute Dataverse URL (tenantId='{request.TenantId}', dataverseUrl='{request.DataverseUrl}').");
        }

        if (resolved.Problems.Count > 0)
        {
            return new GridConfigurationRowOutcome.Inconclusive(
                $"{resolved.SourceFile} fails its lint, so the row cannot be judged: " + string.Join("; ", resolved.Problems));
        }

        string token;
        try
        {
            var scope = new Uri(envUri, "/").ToString().TrimEnd('/') + "/.default";
            token = (await _credentialFactory(request.TenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new GridConfigurationRowOutcome.Inconclusive($"Token acquisition for the {label} check failed: {ex.GetType().Name}: {ex.Message}");
        }

        var row = resolved.RowId.ToString("D");
        return await FixedGridConfigurationDefinition.ReadRowAsync(_httpClient, envUri, resolved.RowId, token, cancellationToken).ConfigureAwait(false) switch
        {
            GridConfigurationRowRead.Error error => new GridConfigurationRowOutcome.Inconclusive(error.Diagnostic),
            GridConfigurationRowRead.Absent => new GridConfigurationRowOutcome.Failed(
                $"the {label} row {row} is ABSENT, {resolved.AbsentImpact}"),
            GridConfigurationRowRead.Present { Row: var present } => resolved.Classify(present) switch
            {
                GridConfigurationRowState.InSync => new GridConfigurationRowOutcome.Passed($"{label} row {row} IN SYNC"),
                GridConfigurationRowState.Inactive => new GridConfigurationRowOutcome.Failed(
                    $"the {label} row {row} is INACTIVE (statecode {present.StateCode}); {resolved.InactiveImpact}"),
                _ => new GridConfigurationRowOutcome.Failed(
                    $"the {label} row {row} DRIFTS from {resolved.SourceFile} (name, entity or configjson differ)"),
            },
            var other => new GridConfigurationRowOutcome.Inconclusive($"Unexpected read outcome {other.GetType().Name}."),
        };
    }
}
