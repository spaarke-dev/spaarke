// -----------------------------------------------------------------------------
// DataverseWebApiWorklistConfigSeeder.cs
//
// ISS-050 (#3379): H12b scope "worklist". Creates or updates the ONE sprk_gridconfiguration row the BFF Signal read
// route needs for the Console Worklist (WorklistGridConfiguration.RowId), so a fresh stamp's Worklist works from its
// first sign-in instead of answering 503 until the first release (Deploy-Release.ps1 Phase 2b).
//
// ORDER: H12b runs after H9 (H12b <- H11 <- H7 <- H9), which is the script's ordering note (b) for a fresh
// environment: "apply the row after the BFF is provisioned". Upgrades keep Deploy-Release.ps1 Phase 2b's order (a).
//
// SEMANTICS (scripts/Apply-WorklistGridConfiguration.ps1, ported):
//   lint fails            -> Failed, nothing read or written;
//   row absent            -> POST with the fixed id;
//   row present, differs  -> PATCH sprk_name, sprk_entitylogicalname, sprk_configjson (the repo definition wins, as
//                            on every release);
//   row present, equal    -> nothing written ("unchanged");
//   row INACTIVE          -> Failed, nothing written: the route ignores it, and reactivating a row someone deactivated
//                            is an operator decision (the script never changes state either);
//   after a write the row is read back; any difference -> Failed.
//
// WHY A NEW SEEDER (CLAUDE.md §11):
//   - Existing: DataverseWebApiDataGridSeeder writes the 4 reconciliation rows (always PATCH configjson, fixed entity
//     sprk_communication, no lint, no read-back); DataverseWebApiReferenceDataSeeder writes W1's grid rows
//     create-if-missing and never updates; scripts/Apply-WorklistGridConfiguration.ps1 is release-only.
//   - Extension: this row needs the script's lint, compare-before-write, update-on-drift and read-back; folding that
//     into either seeder would branch every step of theirs. It reuses their scope seam, options, credential idiom and
//     request helpers.
//   - Cost of doing nothing: GET /api/v1/signals/worklist answers 503 for every user of a provisioned stamp until its
//     first release (ACME, 2026-11-30).
// -----------------------------------------------------------------------------

using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>H12b <see cref="IAppConfigSeeder"/> for the ontology worklist row (ISS-050).</summary>
public sealed class DataverseWebApiWorklistConfigSeeder : IAppConfigSeeder
{
    /// <summary>Named HttpClient for outbound Dataverse Web API calls.</summary>
    public const string HttpClientName = "H12b.DataverseWebApiWorklistConfigSeeder";

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<WorklistGridConfiguration> _definition;
    private readonly ILogger<DataverseWebApiWorklistConfigSeeder> _logger;

    /// <inheritdoc/>
    public string ScopeName => AppConfigSeedScopes.Worklist;

    /// <summary>Production constructor (named HttpClient, see AppConfigSeedModule).</summary>
    public DataverseWebApiWorklistConfigSeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiWorklistConfigSeeder> logger)
        : this(httpClient, options, logger,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }),
              () => WorklistGridConfiguration.Embedded)
    {
    }

    /// <summary>Test seam: injects the credential factory and the definition.</summary>
    internal DataverseWebApiWorklistConfigSeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiWorklistConfigSeeder> logger,
        Func<string, TokenCredential> credentialFactory,
        Func<WorklistGridConfiguration> definition)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        ArgumentNullException.ThrowIfNull(definition);
        _httpClient = httpClient;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
        _logger = logger;
        _credentialFactory = credentialFactory;
        _definition = definition;
    }

    /// <inheritdoc/>
    public async Task<AppConfigSeederResult> SeedAsync(AppConfigSeedInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TargetDataverseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TenantId);

        WorklistGridConfiguration definition;
        try
        {
            definition = _definition();
        }
        catch (InvalidOperationException ex)
        {
            return AppConfigSeederResult.Failed($"worklist seed FAILED: {ex.Message} Nothing was read or written.");
        }

        if (definition.Problems.Count > 0)
        {
            return AppConfigSeederResult.Failed(
                $"worklist seed FAILED: config/worklist.gridconfiguration.json failed its lint ({definition.Problems.Count} problem(s)): " +
                string.Join("; ", definition.Problems) + ". Nothing was read or written.");
        }

        if (!Uri.TryCreate(input.TargetDataverseUrl, UriKind.Absolute, out var envUri))
        {
            return AppConfigSeederResult.Failed($"worklist seed FAILED: target Dataverse URL '{input.TargetDataverseUrl}' is not a valid absolute URI.");
        }

        string token;
        try
        {
            var scope = new Uri(envUri, "/").ToString().TrimEnd('/') + "/.default";
            token = (await _credentialFactory(input.TenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "H12b worklist seeder token acquisition failed for env={EnvUrl}", input.TargetDataverseUrl);
            return AppConfigSeederResult.Failed($"worklist seed FAILED: token acquisition error: {ex.GetType().Name}: {ex.Message}");
        }

        var current = await WorklistGridConfiguration.ReadRowAsync(_httpClient, envUri, token, cancellationToken).ConfigureAwait(false);
        string action;
        switch (current)
        {
            case WorklistRowRead.Error error:
                return AppConfigSeederResult.Failed($"worklist seed FAILED: {error.Diagnostic}");
            case WorklistRowRead.Present { Row: var row } when row.StateCode != 0:
                return AppConfigSeederResult.Failed(
                    $"worklist seed FAILED: row {WorklistGridConfiguration.RowId:D} exists but is INACTIVE (statecode {row.StateCode}); the Signal read " +
                    "route reads active rows only. Nothing was written: activate the row (or delete it so H12b creates it), then resume.");
            case WorklistRowRead.Present { Row: var row } when definition.Matches(row):
                return AppConfigSeederResult.Ok($"worklist seed OK: row {WorklistGridConfiguration.RowId:D} unchanged (already equals the definition).");
            case WorklistRowRead.Present:
                action = "updated";
                var failedPatch = await SendAsync(
                    HttpMethod.Patch, new Uri(envUri, $"/api/data/v9.2/sprk_gridconfigurations({WorklistGridConfiguration.RowId:D})"), token,
                    definition.Body(), cancellationToken).ConfigureAwait(false);
                if (failedPatch is not null)
                {
                    return AppConfigSeederResult.Failed($"worklist seed FAILED: {failedPatch}");
                }

                break;
            default:
                action = "created";
                var body = definition.Body();
                body["sprk_gridconfigurationid"] = WorklistGridConfiguration.RowId;
                var failedPost = await SendAsync(
                    HttpMethod.Post, new Uri(envUri, "/api/data/v9.2/sprk_gridconfigurations"), token, body, cancellationToken).ConfigureAwait(false);
                if (failedPost is not null)
                {
                    return AppConfigSeederResult.Failed($"worklist seed FAILED: {failedPost}");
                }

                break;
        }

        // Read-back: any difference fails (the script's READ-BACK step).
        var after = await WorklistGridConfiguration.ReadRowAsync(_httpClient, envUri, token, cancellationToken).ConfigureAwait(false);
        if (after is not WorklistRowRead.Present { Row: var written } || definition.Classify(written) != WorklistRowState.InSync)
        {
            var seen = after switch
            {
                WorklistRowRead.Error e => e.Diagnostic,
                WorklistRowRead.Absent => "the row is absent",
                WorklistRowRead.Present p => $"the row is {definition.Classify(p.Row)}",
                _ => after.GetType().Name,
            };
            return AppConfigSeederResult.Failed(
                $"worklist seed FAILED: row {WorklistGridConfiguration.RowId:D} was {action} but the read-back does not match the definition ({seen}). " +
                "A resume writes it again.");
        }

        return AppConfigSeederResult.Ok($"worklist seed OK: row {WorklistGridConfiguration.RowId:D} {action}; read-back equals the definition.");
    }

    private async Task<string?> SendAsync(HttpMethod method, Uri uri, string bearerToken, Dictionary<string, object> body, CancellationToken cancellationToken)
    {
        try
        {
            using var request = WorklistGridConfiguration.BuildRequest(method, uri, bearerToken);
            request.Content = JsonContent.Create(body);
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return null;
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return $"{method} {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {WorklistGridConfiguration.Truncate(text)}";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return $"{method} {uri.AbsolutePath} failed: {ex.GetType().Name}: {ex.Message}";
        }
    }
}
