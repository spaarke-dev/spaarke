// -----------------------------------------------------------------------------
// DataverseWebApiFixedGridConfigSeeder.cs
//
// H12b scopes "worklist" (ISS-050, #3379) and "external-record-documents" (#3426, D-51): creates or updates ONE
// sprk_gridconfiguration row with a fixed id from its repo definition (FixedGridConfigurationDefinition), so a fresh stamp
// has the row its consumer needs from its first sign-in instead of waiting for the first release
// (Deploy-Release.ps1 Phase 2b):
//   - worklist (WorklistGridConfiguration, ...5010): the BFF Signal read route answers 503 without it;
//   - external-record-documents (ExternalRecordDocumentsGridConfiguration, 286be8b4-...): every external record's Documents
//     section shows a load error without it.
// One registration per row (AppConfigSeedModule); each carries its scope name and its definition.
//
// ORDER: H12b runs after H9 (H12b <- H11 <- H7 <- H9), which is the scripts' ordering note (b) for a fresh
// environment: "apply the row after the BFF is provisioned". Upgrades keep Deploy-Release.ps1 Phase 2b's order (a).
//
// SEMANTICS (scripts/Apply-WorklistGridConfiguration.ps1 and scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1, ported):
//   lint fails            -> Failed, nothing read or written;
//   row absent            -> POST with the fixed id;
//   row present, differs  -> PATCH sprk_name, sprk_entitylogicalname, sprk_configjson (the repo definition wins, as
//                            on every release);
//   row present, equal    -> nothing written ("unchanged");
//   row INACTIVE          -> Failed, nothing written: the consumer ignores it, and reactivating a row someone deactivated
//                            is an operator decision (the scripts never change state either);
//   after a write the row is read back; any difference -> Failed.
// Diagnostics are built from the definition (Label, SourceFile, InactiveImpact), so the worklist's wording is unchanged.
//
// WHY ONE GENERIC SEEDER (CLAUDE.md §11):
//   - Existing: DataverseWebApiDataGridSeeder writes the 4 reconciliation rows (always PATCH configjson, fixed entity
//     sprk_communication, no lint, no read-back); DataverseWebApiReferenceDataSeeder writes W1's grid rows
//     create-if-missing and never updates; the Apply-*GridConfiguration.ps1 scripts are release-only.
//   - Extension: these rows need the scripts' lint, compare-before-write, update-on-drift and read-back; folding that
//     into either seeder would branch every step of theirs. #3426 generalizes the worklist seeder (one class, one registration
//     per row) instead of copying it. It reuses their scope seam, options, credential idiom and request helpers.
//   - Cost of doing nothing: the worklist answers 503 (ACME, 2026-11-30) and every external record's Documents section shows
//     a load error with no Upload (ACME, 2026-12-03) on a stamp provisioned through L2 alone.
// -----------------------------------------------------------------------------

using System.Net.Http.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>H12b <see cref="IAppConfigSeeder"/> for one fixed-id grid-configuration row (ISS-050, #3426).</summary>
public sealed class DataverseWebApiFixedGridConfigSeeder : IAppConfigSeeder
{
    /// <summary>Named HttpClient for outbound Dataverse Web API calls (shared by every registration of this seeder).</summary>
    public const string HttpClientName = "H12b.DataverseWebApiFixedGridConfigSeeder";

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<FixedGridConfigurationDefinition> _definition;
    private readonly ILogger<DataverseWebApiFixedGridConfigSeeder> _logger;

    /// <inheritdoc/>
    public string ScopeName { get; }

    /// <summary>The definition this registration seeds (lets the DI test pin each scope to its row).</summary>
    internal FixedGridConfigurationDefinition Definition => _definition();

    /// <summary>Production constructor (named HttpClient, see AppConfigSeedModule).</summary>
    public DataverseWebApiFixedGridConfigSeeder(
        string scopeName,
        Func<FixedGridConfigurationDefinition> definition,
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiFixedGridConfigSeeder> logger)
        : this(scopeName, definition, httpClient, options, logger,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }))
    {
    }

    /// <summary>Test seam: injects the credential factory.</summary>
    internal DataverseWebApiFixedGridConfigSeeder(
        string scopeName,
        Func<FixedGridConfigurationDefinition> definition,
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiFixedGridConfigSeeder> logger,
        Func<string, TokenCredential> credentialFactory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeName);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        ScopeName = scopeName;
        _definition = definition;
        _httpClient = httpClient;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
        _logger = logger;
        _credentialFactory = credentialFactory;
    }

    /// <inheritdoc/>
    public async Task<AppConfigSeederResult> SeedAsync(AppConfigSeedInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TargetDataverseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TenantId);

        FixedGridConfigurationDefinition definition;
        try
        {
            definition = _definition();
        }
        catch (InvalidOperationException ex)
        {
            // The definition could not be read, so its Label is unknown: the scope name stands in for it.
            return AppConfigSeederResult.Failed($"{ScopeName} seed FAILED: {ex.Message} Nothing was read or written.");
        }

        var label = definition.Label;
        var rowId = definition.RowId;
        if (definition.Problems.Count > 0)
        {
            return AppConfigSeederResult.Failed(
                $"{label} seed FAILED: {definition.SourceFile} failed its lint ({definition.Problems.Count} problem(s)): " +
                string.Join("; ", definition.Problems) + ". Nothing was read or written.");
        }

        if (!Uri.TryCreate(input.TargetDataverseUrl, UriKind.Absolute, out var envUri))
        {
            return AppConfigSeederResult.Failed($"{label} seed FAILED: target Dataverse URL '{input.TargetDataverseUrl}' is not a valid absolute URI.");
        }

        string token;
        try
        {
            var scope = new Uri(envUri, "/").ToString().TrimEnd('/') + "/.default";
            token = (await _credentialFactory(input.TenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "H12b {Label} seeder token acquisition failed for env={EnvUrl}", label, input.TargetDataverseUrl);
            return AppConfigSeederResult.Failed($"{label} seed FAILED: token acquisition error: {ex.GetType().Name}: {ex.Message}");
        }

        var current = await FixedGridConfigurationDefinition.ReadRowAsync(_httpClient, envUri, rowId, token, cancellationToken).ConfigureAwait(false);
        string action;
        switch (current)
        {
            case GridConfigurationRowRead.Error error:
                return AppConfigSeederResult.Failed($"{label} seed FAILED: {error.Diagnostic}");
            case GridConfigurationRowRead.Present { Row: var row } when row.StateCode != 0:
                return AppConfigSeederResult.Failed(
                    $"{label} seed FAILED: row {rowId:D} exists but is INACTIVE (statecode {row.StateCode}); {definition.InactiveImpact}. " +
                    "Nothing was written: activate the row (or delete it so H12b creates it), then resume.");
            case GridConfigurationRowRead.Present { Row: var row } when definition.Matches(row):
                return AppConfigSeederResult.Ok($"{label} seed OK: row {rowId:D} unchanged (already equals the definition).");
            case GridConfigurationRowRead.Present:
                action = "updated";
                var failedPatch = await SendAsync(
                    HttpMethod.Patch, new Uri(envUri, $"/api/data/v9.2/sprk_gridconfigurations({rowId:D})"), token,
                    definition.Body(), cancellationToken).ConfigureAwait(false);
                if (failedPatch is not null)
                {
                    return AppConfigSeederResult.Failed($"{label} seed FAILED: {failedPatch}");
                }

                break;
            default:
                action = "created";
                var body = definition.Body();
                body["sprk_gridconfigurationid"] = rowId;
                var failedPost = await SendAsync(
                    HttpMethod.Post, new Uri(envUri, "/api/data/v9.2/sprk_gridconfigurations"), token, body, cancellationToken).ConfigureAwait(false);
                if (failedPost is not null)
                {
                    return AppConfigSeederResult.Failed($"{label} seed FAILED: {failedPost}");
                }

                break;
        }

        // Read-back: any difference fails (the scripts' READ-BACK step).
        var after = await FixedGridConfigurationDefinition.ReadRowAsync(_httpClient, envUri, rowId, token, cancellationToken).ConfigureAwait(false);
        if (after is not GridConfigurationRowRead.Present { Row: var written } || definition.Classify(written) != GridConfigurationRowState.InSync)
        {
            var seen = after switch
            {
                GridConfigurationRowRead.Error e => e.Diagnostic,
                GridConfigurationRowRead.Absent => "the row is absent",
                GridConfigurationRowRead.Present p => $"the row is {definition.Classify(p.Row)}",
                _ => after.GetType().Name,
            };
            return AppConfigSeederResult.Failed(
                $"{label} seed FAILED: row {rowId:D} was {action} but the read-back does not match the definition ({seen}). " +
                "A resume writes it again.");
        }

        return AppConfigSeederResult.Ok($"{label} seed OK: row {rowId:D} {action}; read-back equals the definition.");
    }

    private async Task<string?> SendAsync(HttpMethod method, Uri uri, string bearerToken, Dictionary<string, object> body, CancellationToken cancellationToken)
    {
        try
        {
            using var request = FixedGridConfigurationDefinition.BuildRequest(method, uri, bearerToken);
            request.Content = JsonContent.Create(body);
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return null;
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return $"{method} {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {FixedGridConfigurationDefinition.Truncate(text)}";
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
