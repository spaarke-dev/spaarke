// -----------------------------------------------------------------------------
// WorklistGridConfiguration.cs
//
// ISS-050 (#3379): the ONE sprk_gridconfiguration row the BFF Signal read route needs for the Console Worklist
// (SignalReadService.WorklistConfigurationId, 00000000-0000-4000-8000-000000005010). Its content is
// config/worklist.gridconfiguration.json, embedded at build time (one source of truth, the file
// scripts/Apply-WorklistGridConfiguration.ps1 applies on a release).
//
// This class is the C# port of that script's rules, shared by the two control-plane callers so they cannot disagree:
//   - DataverseWebApiWorklistConfigSeeder (H12b, scope "worklist"): create / update / unchanged, then read back;
//   - WorklistConfigurationVerifier (H13 step 7d): read-only, the row must be IN SYNC.
// LINT (the script's Test-Definition): _version 1.0 and kind worklist; entity sprk_signal; the compact JSON fits
// sprk_configjson (20000 characters); the five queries are present, well-formed FetchXML on sprk_signal, and no order
// clause names a rank, severity or high-priority column (D-42: the route ranks); the row carries no actions (FR-49).
// COMPARE (the script's Test-RowMatches): name and entity equal, and the parsed configjson re-serialized compactly
// equals the definition's compact form (parsed definition, not whitespace).
// -----------------------------------------------------------------------------

using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>The worklist grid-configuration definition, its lint, and the in-sync comparison (ISS-050).</summary>
internal sealed partial class WorklistGridConfiguration
{
    /// <summary>Fixed id the BFF route reads (SignalReadService.WorklistConfigurationId).</summary>
    internal static readonly Guid RowId = Guid.Parse("00000000-0000-4000-8000-000000005010");

    internal const string RowName = "Ontology Worklist - Signal membership and order";
    internal const string RowEntity = "sprk_signal";

    /// <summary>sprk_gridconfiguration.sprk_configjson MaxLength.</summary>
    internal const int MaxConfigJson = 20000;

    internal const string EmbeddedResourceName = "Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.Worklist.worklist.gridconfiguration.json";

    /// <summary>The five queries, in the script's fixed order: (name, JSON path).</summary>
    internal static readonly IReadOnlyList<(string Name, string[] Path)> Queries =
    [
        ("lane:decide", ["lanes", "decide", "fetchXml"]),
        ("lane:do", ["lanes", "do", "fetchXml"]),
        ("secondary:closedToday", ["secondary", "closedToday", "fetchXml"]),
        ("secondary:suppressed", ["secondary", "suppressed", "fetchXml"]),
        ("secondary:closedEarlier", ["secondary", "closedEarlier", "fetchXml"]),
    ];

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // the stored text matches what the script writes
    };

    private static readonly Lazy<WorklistGridConfiguration> EmbeddedDefinition = new(() => FromJson(ReadEmbedded()));

    private WorklistGridConfiguration(string compactJson, IReadOnlyList<string> problems)
    {
        CompactJson = compactJson;
        Problems = problems;
    }

    /// <summary>The definition as written to sprk_configjson (compact, parsed and re-serialized).</summary>
    internal string CompactJson { get; }

    /// <summary>Lint problems; empty means the definition may be written.</summary>
    internal IReadOnlyList<string> Problems { get; }

    /// <summary>The embedded config/worklist.gridconfiguration.json (throws if the resource is missing: a build defect).</summary>
    internal static WorklistGridConfiguration Embedded => EmbeddedDefinition.Value;

    /// <summary>Parses and lints a definition. Never throws for bad content: an unparseable file is one lint problem.</summary>
    internal static WorklistGridConfiguration FromJson(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            return new WorklistGridConfiguration(string.Empty, [$"the definition is not valid JSON ({ex.Message})"]);
        }

        if (root is not JsonObject definition)
        {
            return new WorklistGridConfiguration(string.Empty, ["the definition must be a JSON object"]);
        }

        var compact = definition.ToJsonString(CompactOptions);
        return new WorklistGridConfiguration(compact, Lint(definition, compact));
    }

    private static List<string> Lint(JsonObject definition, string compact)
    {
        var problems = new List<string>();
        if (Text(definition, "_version") != "1.0" || Text(definition, "kind") != "worklist")
        {
            problems.Add("definition must have _version 1.0 and kind worklist");
        }

        if (Text(definition, "entity") != RowEntity)
        {
            problems.Add($"entity must be {RowEntity}");
        }

        if (compact.Length > MaxConfigJson)
        {
            problems.Add($"compact JSON is {compact.Length} characters; sprk_configjson holds {MaxConfigJson}");
        }

        foreach (var (name, path) in Queries)
        {
            JsonNode? node = definition;
            foreach (var segment in path)
            {
                node = node is JsonObject o && o.TryGetPropertyValue(segment, out var next) ? next : null;
            }

            var fetchXml = node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            if (string.IsNullOrWhiteSpace(fetchXml))
            {
                problems.Add($"{name}: fetchXml is missing");
                continue;
            }

            XDocument xml;
            try
            {
                xml = XDocument.Parse(fetchXml);
            }
            catch (XmlException ex)
            {
                problems.Add($"{name}: fetchXml is not well-formed XML ({ex.Message})");
                continue;
            }

            var entity = xml.Root is { Name.LocalName: "fetch" } fetch ? fetch.Element("entity") : null;
            if ((string?)entity?.Attribute("name") != RowEntity)
            {
                problems.Add($"{name}: the query must be on {RowEntity}");
            }

            foreach (var order in entity?.Elements("order") ?? [])
            {
                var attribute = (string?)order.Attribute("attribute") ?? string.Empty;
                if (RankOrderColumn().IsMatch(attribute))
                {
                    problems.Add($"{name}: order names {attribute}; rank is applied by the route (D-42)");
                }
            }
        }

        if (definition.ContainsKey("actions") || definition.ContainsKey("secondaryActions"))
        {
            problems.Add("the row carries no actions (FR-49)");
        }

        return problems;
    }

    /// <summary>
    /// The live row's state against this definition: Inactive before Drift, so an inactive row is reported as such even when its
    /// content matches (the route reads active rows only).
    /// </summary>
    internal WorklistRowState Classify(WorklistRow row)
    {
        if (row.StateCode != 0)
        {
            return WorklistRowState.Inactive;
        }

        return Matches(row) ? WorklistRowState.InSync : WorklistRowState.Drift;
    }

    /// <summary>Name, entity and parsed configjson equal the definition (the script's Test-RowMatches).</summary>
    internal bool Matches(WorklistRow row)
    {
        if (!string.Equals(row.Name, RowName, StringComparison.Ordinal) || !string.Equals(row.Entity, RowEntity, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            return row.ConfigJson is { } live && JsonNode.Parse(live) is { } parsed
                   && string.Equals(parsed.ToJsonString(CompactOptions), CompactJson, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The body the script writes: name, entity and the compact definition.</summary>
    internal Dictionary<string, object> Body() => new(StringComparer.Ordinal)
    {
        ["sprk_name"] = RowName,
        ["sprk_entitylogicalname"] = RowEntity,
        ["sprk_configjson"] = CompactJson,
    };

    /// <summary>Reads the row by its fixed id. The bearer token is a parameter, never held.</summary>
    internal static async Task<WorklistRowRead> ReadRowAsync(HttpClient httpClient, Uri envUri, string bearerToken, CancellationToken cancellationToken)
    {
        var uri = new Uri(envUri,
            "/api/data/v9.2/sprk_gridconfigurations?$select=sprk_gridconfigurationid,sprk_name,sprk_entitylogicalname,sprk_configjson,statecode" +
            $"&$filter=sprk_gridconfigurationid eq {RowId:D}");
        try
        {
            using var request = BuildRequest(HttpMethod.Get, uri, bearerToken);
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new WorklistRowRead.Error($"GET sprk_gridconfigurations({RowId:D}) returned {(int)response.StatusCode} {response.StatusCode}. Body: {Truncate(text)}");
            }

            using var document = JsonDocument.Parse(text);
            var values = document.RootElement.GetProperty("value");
            if (values.GetArrayLength() == 0)
            {
                return new WorklistRowRead.Absent();
            }

            var row = values[0];
            if (!row.TryGetProperty("statecode", out var state) || state.ValueKind != JsonValueKind.Number)
            {
                // An unreadable state is no verdict, never "inactive" (which would quarantine at H13).
                return new WorklistRowRead.Error($"GET sprk_gridconfigurations({RowId:D}) returned the row without a numeric statecode.");
            }

            return new WorklistRowRead.Present(new WorklistRow(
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
            return new WorklistRowRead.Error($"GET sprk_gridconfigurations({RowId:D}) failed: {ex.GetType().Name}: {ex.Message}");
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

    private static string ReadEmbedded()
    {
        using var stream = typeof(WorklistGridConfiguration).Assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedResourceName}' is missing (Sprk.Provisioning.ControlPlane.Core.csproj).");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string? Text(JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) && v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;

    private static string? OptionalText(JsonElement row, string name) => row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex("rankscore|severity|highpriority", RegexOptions.IgnoreCase)]
    private static partial Regex RankOrderColumn();
}

/// <summary>The worklist row as read from Dataverse.</summary>
internal sealed record WorklistRow(string? Name, string? Entity, string? ConfigJson, int StateCode);

/// <summary>The row's state against the definition (the script's -Verify words).</summary>
internal enum WorklistRowState
{
    InSync,
    Drift,
    Inactive,
}

/// <summary>Outcome of reading the row.</summary>
internal abstract record WorklistRowRead
{
    private WorklistRowRead()
    {
    }

    internal sealed record Absent : WorklistRowRead;

    internal sealed record Present(WorklistRow Row) : WorklistRowRead;

    internal sealed record Error(string Diagnostic) : WorklistRowRead;
}
