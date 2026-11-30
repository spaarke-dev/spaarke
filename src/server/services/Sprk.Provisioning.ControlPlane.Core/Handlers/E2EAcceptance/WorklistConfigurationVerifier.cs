// -----------------------------------------------------------------------------
// WorklistConfigurationVerifier.cs
//
// H13 step 7d (ISS-050, #3379): the stamp has the ontology worklist row (sprk_gridconfiguration ...5010) and it is
// IN SYNC with config/worklist.gridconfiguration.json, so the Console Worklist works from the first sign-in. The
// script's `-Verify -RequireRow` as an acceptance check, read-only.
//
// VERDICTS: Passed (IN SYNC) | Failed (ABSENT, INACTIVE or DRIFT: H13 quarantines; resume H12b or apply
// scripts/Apply-WorklistGridConfiguration.ps1) | Inconclusive (no Dataverse URL or tenant, a token or read failure, or
// an unreadable embedded definition: H13 fails Resumable). Never writes.
//
// PLACEMENT (CLAUDE.md §11): Existing — H12b's worklist seeder writes and reads the row back, but nothing at
// acceptance proves it is still there; Extension — reuses WorklistGridConfiguration (the same definition, compare and
// read as the seeder, so the two cannot disagree) and H12b's credential idiom; Cost of doing nothing — a stamp could
// reach Ready with a Worklist that answers 503 for every user (ACME, 2026-11-30).
// -----------------------------------------------------------------------------

using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

namespace Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;

/// <summary>H13's worklist-row check (ISS-050).</summary>
public interface IWorklistConfigurationVerifier
{
    /// <summary>Reads the row and judges it against the embedded definition. Never writes.</summary>
    Task<WorklistConfigurationOutcome> VerifyAsync(WorklistConfigurationRequest request, CancellationToken cancellationToken);
}

/// <summary>Inputs of the worklist-row check.</summary>
public sealed record WorklistConfigurationRequest(string CustomerId, string RunId, string TenantId, string DataverseUrl);

/// <summary>Outcome of the worklist-row check.</summary>
public abstract record WorklistConfigurationOutcome
{
    private WorklistConfigurationOutcome()
    {
    }

    /// <summary>The row exists, is active and equals the definition.</summary>
    public sealed record Passed(string Summary) : WorklistConfigurationOutcome;

    /// <summary>The row is absent, inactive or differs from the definition.</summary>
    public sealed record Failed(string Problem) : WorklistConfigurationOutcome;

    /// <summary>No verdict: a missing input, a token or read failure, or an unreadable embedded definition.</summary>
    public sealed record Inconclusive(string Diagnostic) : WorklistConfigurationOutcome;
}

/// <summary>Production <see cref="IWorklistConfigurationVerifier"/> (Dataverse Web API, read-only).</summary>
public sealed class WorklistConfigurationVerifier : IWorklistConfigurationVerifier
{
    /// <summary>Named HttpClient for the Dataverse read.</summary>
    public const string HttpClientName = "H13.WorklistConfigurationVerifier";

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<WorklistGridConfiguration> _definition;

    /// <summary>Production constructor: the H12b credential idiom (the L2 identity, a Dataverse app user since H10).</summary>
    public WorklistConfigurationVerifier(HttpClient httpClient, IOptions<AppConfigSeedOptions> options)
        : this(httpClient, options,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }),
              () => WorklistGridConfiguration.Embedded)
    {
    }

    /// <summary>Test seam: injects the credential factory and the definition.</summary>
    internal WorklistConfigurationVerifier(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        Func<string, TokenCredential> credentialFactory,
        Func<WorklistGridConfiguration> definition)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        ArgumentNullException.ThrowIfNull(definition);
        _httpClient = httpClient;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
        _credentialFactory = credentialFactory;
        _definition = definition;
    }

    /// <inheritdoc/>
    public async Task<WorklistConfigurationOutcome> VerifyAsync(WorklistConfigurationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.TenantId) || !Uri.TryCreate(request.DataverseUrl, UriKind.Absolute, out var envUri))
        {
            return new WorklistConfigurationOutcome.Inconclusive(
                $"The worklist check needs the tenant id and an absolute Dataverse URL (tenantId='{request.TenantId}', dataverseUrl='{request.DataverseUrl}').");
        }

        WorklistGridConfiguration definition;
        try
        {
            definition = _definition();
        }
        catch (InvalidOperationException ex)
        {
            return new WorklistConfigurationOutcome.Inconclusive($"The worklist definition could not be read: {ex.Message}");
        }

        if (definition.Problems.Count > 0)
        {
            return new WorklistConfigurationOutcome.Inconclusive(
                "config/worklist.gridconfiguration.json fails its lint, so the row cannot be judged: " + string.Join("; ", definition.Problems));
        }

        string token;
        try
        {
            var scope = new Uri(envUri, "/").ToString().TrimEnd('/') + "/.default";
            token = (await _credentialFactory(request.TenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new WorklistConfigurationOutcome.Inconclusive($"Token acquisition for the worklist check failed: {ex.GetType().Name}: {ex.Message}");
        }

        var row = WorklistGridConfiguration.RowId.ToString("D");
        return await WorklistGridConfiguration.ReadRowAsync(_httpClient, envUri, token, cancellationToken).ConfigureAwait(false) switch
        {
            WorklistRowRead.Error error => new WorklistConfigurationOutcome.Inconclusive(error.Diagnostic),
            WorklistRowRead.Absent => new WorklistConfigurationOutcome.Failed(
                $"the worklist row {row} is ABSENT, so GET /api/v1/signals/worklist answers 503 for every user"),
            WorklistRowRead.Present { Row: var present } => definition.Classify(present) switch
            {
                WorklistRowState.InSync => new WorklistConfigurationOutcome.Passed($"worklist row {row} IN SYNC"),
                WorklistRowState.Inactive => new WorklistConfigurationOutcome.Failed(
                    $"the worklist row {row} is INACTIVE (statecode {present.StateCode}); the Signal read route reads active rows only"),
                _ => new WorklistConfigurationOutcome.Failed(
                    $"the worklist row {row} DRIFTS from config/worklist.gridconfiguration.json (name, entity or configjson differ)"),
            },
            var other => new WorklistConfigurationOutcome.Inconclusive($"Unexpected read outcome {other.GetType().Name}."),
        };
    }
}
