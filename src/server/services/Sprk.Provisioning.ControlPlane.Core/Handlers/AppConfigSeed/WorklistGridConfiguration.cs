// -----------------------------------------------------------------------------
// WorklistGridConfiguration.cs
//
// ISS-050 (#3379): the ONE sprk_gridconfiguration row the BFF Signal read route needs for the Console Worklist
// (SignalReadService.WorklistConfigurationId, 00000000-0000-4000-8000-000000005010). Its content is
// config/worklist.gridconfiguration.json, embedded at build time (one source of truth, the file
// scripts/Apply-WorklistGridConfiguration.ps1 applies on a release).
//
// This class is the worklist's definition: its identity, the embedded file and the C# port of that script's LINT. The
// row-generic half (compare, classify, request body, row read) is FixedGridConfigurationDefinition (#3426), shared with the
// external record Documents row; the two control-plane callers stay as they were:
//   - DataverseWebApiFixedGridConfigSeeder (H12b, scope "worklist"): create / update / unchanged, then read back;
//   - GridConfigurationRowVerifier (H13 step 7d): read-only, the row must be IN SYNC.
// LINT (the script's Test-Definition): _version 1.0 and kind worklist; entity sprk_signal; the compact JSON fits
// sprk_configjson (20000 characters); the five queries are present, well-formed FetchXML on sprk_signal, and no order
// clause names a rank, severity or high-priority column (D-42: the route ranks); the row carries no actions (FR-49).
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>The worklist grid-configuration definition and its lint (ISS-050).</summary>
internal sealed partial class WorklistGridConfiguration : FixedGridConfigurationDefinition
{
    /// <summary>Fixed id the BFF route reads (SignalReadService.WorklistConfigurationId).</summary>
    internal static readonly Guid FixedRowId = Guid.Parse("00000000-0000-4000-8000-000000005010");

    internal const string FixedRowName = "Ontology Worklist - Signal membership and order";
    internal const string FixedRowEntity = "sprk_signal";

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

    private static readonly Lazy<WorklistGridConfiguration> EmbeddedDefinition = new(() => FromJson(ReadEmbedded()));

    private WorklistGridConfiguration(string compactJson, IReadOnlyList<string> problems)
        : base(compactJson, problems)
    {
    }

    /// <inheritdoc/>
    internal override Guid RowId => FixedRowId;

    /// <inheritdoc/>
    internal override string RowName => FixedRowName;

    /// <inheritdoc/>
    internal override string RowEntity => FixedRowEntity;

    /// <inheritdoc/>
    internal override string SourceFile => "config/worklist.gridconfiguration.json";

    /// <inheritdoc/>
    internal override string Label => "worklist";

    /// <inheritdoc/>
    internal override string InactiveImpact => "the Signal read route reads active rows only";

    /// <inheritdoc/>
    internal override string AbsentImpact => "so GET /api/v1/signals/worklist answers 503 for every user";

    /// <inheritdoc/>
    internal override string ApplyScript => "scripts/Apply-WorklistGridConfiguration.ps1";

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

        var compact = ToCompact(definition);
        return new WorklistGridConfiguration(compact, Lint(definition, compact));
    }

    private static List<string> Lint(JsonObject definition, string compact)
    {
        var problems = new List<string>();
        if (Text(definition, "_version") != "1.0" || Text(definition, "kind") != "worklist")
        {
            problems.Add("definition must have _version 1.0 and kind worklist");
        }

        if (Text(definition, "entity") != FixedRowEntity)
        {
            problems.Add($"entity must be {FixedRowEntity}");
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
            if ((string?)entity?.Attribute("name") != FixedRowEntity)
            {
                problems.Add($"{name}: the query must be on {FixedRowEntity}");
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

    private static string ReadEmbedded()
    {
        using var stream = typeof(WorklistGridConfiguration).Assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedResourceName}' is missing (Sprk.Provisioning.ControlPlane.Core.csproj).");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex("rankscore|severity|highpriority", RegexOptions.IgnoreCase)]
    private static partial Regex RankOrderColumn();
}
