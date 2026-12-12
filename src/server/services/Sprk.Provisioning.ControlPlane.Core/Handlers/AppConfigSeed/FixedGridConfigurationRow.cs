// -----------------------------------------------------------------------------
// FixedGridConfigurationRow.cs
//
// The row-generic half of "one sprk_gridconfiguration row with a fixed id, defined by a repo file": the abstract
// definition (compare, classify, request body, the shared compact serializer) and the row read. Extracted from
// WorklistGridConfiguration (ISS-050, #3379) by #3426 (D-51) so the second such row (the external record Documents grid)
// reuses it instead of copying it.
//
// CALLERS (shared, so they cannot disagree):
//   - DataverseWebApiFixedGridConfigSeeder (H12b, one registration per row): create / update / unchanged, then read back;
//   - GridConfigurationRowVerifier (H13, one check per row): read-only, the row must be IN SYNC.
//
// WHAT A DEFINITION SUPPLIES: the fixed row id, name and entity, the repo file it is embedded from, its lint
// (Problems, computed once at parse time), the compact JSON that goes into sprk_configjson, and the words the diagnostics
// use (Label, InactiveImpact, AbsentImpact, ApplyScript). The worklist's wording is the reference; nothing here is
// worklist-specific.
//
// COMPARE (scripts/Apply-*GridConfiguration.ps1, Test-RowMatches): name and entity equal, and the parsed configjson
// re-serialized compactly equals the definition's compact form (parsed definition, not whitespace).
//
// ACCESSIBILITY: the class is public only because H13's public verifier seam names it; its constructor is private
// protected and every member is internal, so nothing outside this assembly can derive from it or call it.
// -----------------------------------------------------------------------------

using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>A sprk_gridconfiguration row with a fixed id whose content is a repo definition file (#3426 generalises ISS-050).</summary>
public abstract class FixedGridConfigurationDefinition
{
    /// <summary>sprk_gridconfiguration.sprk_configjson MaxLength.</summary>
    internal const int MaxConfigJson = 20000;

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // the stored text matches what the scripts write
    };

    private protected FixedGridConfigurationDefinition(string compactJson, IReadOnlyList<string> problems)
    {
        CompactJson = compactJson;
        Problems = problems;
    }

    /// <summary>The row's fixed id.</summary>
    internal abstract Guid RowId { get; }

    /// <summary>The row's sprk_name.</summary>
    internal abstract string RowName { get; }

    /// <summary>The row's sprk_entitylogicalname.</summary>
    internal abstract string RowEntity { get; }

    /// <summary>Repo-relative path of the definition file (used in diagnostics), e.g. <c>config/worklist.gridconfiguration.json</c>.</summary>
    internal abstract string SourceFile { get; }

    /// <summary>The diagnostic prefix ("worklist": "worklist seed FAILED", "the worklist row ... is ABSENT").</summary>
    internal abstract string Label { get; }

    /// <summary>Why an INACTIVE row breaks things, e.g. "the Signal read route reads active rows only".</summary>
    internal abstract string InactiveImpact { get; }

    /// <summary>What an ABSENT row breaks, e.g. "so GET /api/v1/signals/worklist answers 503 for every user".</summary>
    internal abstract string AbsentImpact { get; }

    /// <summary>Repo-relative path of the apply script (remediation text).</summary>
    internal abstract string ApplyScript { get; }

    /// <summary>The definition as written to sprk_configjson (compact, parsed and re-serialized).</summary>
    internal string CompactJson { get; }

    /// <summary>Lint problems; empty means the definition may be written.</summary>
    internal IReadOnlyList<string> Problems { get; }

    /// <summary>Compact, re-serialized form of a parsed node (what the scripts write to sprk_configjson).</summary>
    internal static string ToCompact(JsonNode node) => node.ToJsonString(CompactOptions);

    /// <summary>The string value of a member, or null when absent or not a string.</summary>
    internal static string? Text(JsonObject o, string name)
        => o.TryGetPropertyValue(name, out var v) && v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;

    /// <summary>
    /// The live row's state against this definition: Inactive before Drift, so an inactive row is reported as such even when its
    /// content matches (the consumer reads active rows only).
    /// </summary>
    internal GridConfigurationRowState Classify(GridConfigurationRow row)
    {
        if (row.StateCode != 0)
        {
            return GridConfigurationRowState.Inactive;
        }

        return Matches(row) ? GridConfigurationRowState.InSync : GridConfigurationRowState.Drift;
    }

    /// <summary>Name, entity and parsed configjson equal the definition (the scripts' Test-RowMatches).</summary>
    internal bool Matches(GridConfigurationRow row)
    {
        if (!string.Equals(row.Name, RowName, StringComparison.Ordinal) || !string.Equals(row.Entity, RowEntity, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            return row.ConfigJson is { } live && JsonNode.Parse(live) is { } parsed
                   && string.Equals(ToCompact(parsed), CompactJson, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The body the scripts write: name, entity and the compact definition.</summary>
    internal Dictionary<string, object> Body() => new(StringComparer.Ordinal)
    {
        ["sprk_name"] = RowName,
        ["sprk_entitylogicalname"] = RowEntity,
        ["sprk_configjson"] = CompactJson,
    };

    /// <summary>Reads the row by its fixed id. The bearer token is a parameter, never held.</summary>
    internal static async Task<GridConfigurationRowRead> ReadRowAsync(
        HttpClient httpClient, Uri envUri, Guid rowId, string bearerToken, CancellationToken cancellationToken)
    {
        var uri = new Uri(envUri,
            "/api/data/v9.2/sprk_gridconfigurations?$select=sprk_gridconfigurationid,sprk_name,sprk_entitylogicalname,sprk_configjson,statecode" +
            $"&$filter=sprk_gridconfigurationid eq {rowId:D}");
        try
        {
            using var request = BuildRequest(HttpMethod.Get, uri, bearerToken);
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new GridConfigurationRowRead.Error($"GET sprk_gridconfigurations({rowId:D}) returned {(int)response.StatusCode} {response.StatusCode}. Body: {Truncate(text)}");
            }

            using var document = JsonDocument.Parse(text);
            var values = document.RootElement.GetProperty("value");
            if (values.GetArrayLength() == 0)
            {
                return new GridConfigurationRowRead.Absent();
            }

            var row = values[0];
            if (!row.TryGetProperty("statecode", out var state) || state.ValueKind != JsonValueKind.Number)
            {
                // An unreadable state is no verdict, never "inactive" (which would quarantine at H13).
                return new GridConfigurationRowRead.Error($"GET sprk_gridconfigurations({rowId:D}) returned the row without a numeric statecode.");
            }

            return new GridConfigurationRowRead.Present(new GridConfigurationRow(
                Name: OptionalText(row, "sprk_name"),
                Entity: OptionalText(row, "sprk_entitylogicalname"),
                ConfigJson: OptionalText(row, "sprk_configjson"),
                StateCode: state.GetInt32()));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new GridConfigurationRowRead.Error($"GET sprk_gridconfigurations({rowId:D}) failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    internal static HttpRequestMessage BuildRequest(HttpMethod method, Uri uri, string bearerToken)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("OData-Version", "4.0");
        request.Headers.Add("OData-MaxVersion", "4.0");
        return request;
    }

    internal static string Truncate(string s) => string.IsNullOrEmpty(s) || s.Length <= 400 ? s : s[..400] + "...[truncated]";

    private static string? OptionalText(JsonElement row, string name) => row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>A grid-configuration row as read from Dataverse.</summary>
internal sealed record GridConfigurationRow(string? Name, string? Entity, string? ConfigJson, int StateCode);

/// <summary>The row's state against the definition (the scripts' -Verify words).</summary>
internal enum GridConfigurationRowState
{
    InSync,
    Drift,
    Inactive,
}

/// <summary>Outcome of reading the row.</summary>
internal abstract record GridConfigurationRowRead
{
    private GridConfigurationRowRead()
    {
    }

    internal sealed record Absent : GridConfigurationRowRead;

    internal sealed record Present(GridConfigurationRow Row) : GridConfigurationRowRead;

    internal sealed record Error(string Diagnostic) : GridConfigurationRowRead;
}
