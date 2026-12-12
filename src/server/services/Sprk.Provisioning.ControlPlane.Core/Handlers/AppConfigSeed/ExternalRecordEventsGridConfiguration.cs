// -----------------------------------------------------------------------------
// ExternalRecordEventsGridConfiguration.cs
//
// #2960 (D-25): the sprk_gridconfiguration row "External record events" (fixed id
// 2783b41c-d54c-43e2-82f4-52d2d18ca5fa) the external SPA loads for the Events section of a Project, Matter or Work Assignment
// (spaarke-SPA-external-access-platform-r4; the BFF read side admits the id in
// ExternalAccessModule.OutsideCounselGridConfigurationIds). Its content is
// config/external-record-events.gridconfiguration.json, embedded at build time (one source of truth, the file
// scripts/Apply-ExternalRecordEventsGridConfiguration.ps1 applies on a release).
//
// WRAPPER vs ROW: the file is a wrapper (_definition, kind, id, name, entity, description, configJson). ONLY its configJson
// member is written to sprk_configjson (exactly what the shared DataGrid reads), so CompactJson is the compact form of
// configJson, not of the wrapper; the wrapper's id, name and entity are checked against the constants here.
//
// The rows of this grid are the events route DTOs (ExternalEventDto), which the SPA hands to the grid (its rowSource). sprk_event has no external module,
// so the SPA answers the grid's column metadata from its own typed description of that DTO (api/hostGridMetadata.ts) and the
// FetchXML in the row is never executed: it names the DTO members and is kept valid for this lint only (AllowedFetchAttributes).
//
// This class is the C# port of that script's Test-Definition. CHANGE BOTH TOGETHER (the script header says the same).
// LINT, every rule of Test-Definition: _definition 1.0 and kind datagrid; id, name and entity equal the constants; configJson
// present; configJson._version 1.0; compact configJson fits sprk_configjson (20000 characters); source.type inline;
// source.fetchXml present, well-formed, on sprk_event, selecting only members this list reads and no condition or order (any
// depth) using any other member; source.layoutXml present and well-formed; the layout cells are exactly
// sprk_name, eventTypeName, sprk_status, sprk_priority, sprk_duedate, assignedToName, sprk_description, createdon in that order (owner decision 2026-12-11: the list sits full width below the record columns, so every column is shown; the SPA adds the Delete column); columns.<cell>.label is Event, Type, Status, Priority, Due, Assigned to, Description, Added; every layout cell is selected
// in the FetchXML; display.truncateWithTooltip is boolean true. Never throws for bad content: an unparseable file is one lint
// problem.
//
// PLACEMENT (CLAUDE.md §11):
//   - Existing: ExternalRecordEventsGridConfiguration and ExternalRecordDocumentsGridConfiguration are the sibling definitions;
//     DataverseWebApiFixedGridConfigSeeder and GridConfigurationRowVerifier already seed and check any FixedGridConfigurationDefinition.
//   - Extension: another subclass of FixedGridConfigurationDefinition (identity, embedded file, lint); no new seeder or verifier.
//   - Cost of doing nothing: on a stamp provisioned through L2 alone, the Events section of a Project, Matter or Work Assignment shows a load
//     error (the shared grid cannot read its configuration), as the Documents section did before #3426.
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>The external record events grid-configuration definition and its lint (#2960, D-25).</summary>
internal sealed class ExternalRecordEventsGridConfiguration : FixedGridConfigurationDefinition
{
    /// <summary>Fixed id (the BFF's OutsideCounselGridConfigurationIds names it; the SPA's RECORD_EVENTS_GRID constant is the same id).</summary>
    internal static readonly Guid FixedRowId = Guid.Parse("2783b41c-d54c-43e2-82f4-52d2d18ca5fa");

    internal const string FixedRowName = "External record events";
    internal const string FixedRowEntity = "sprk_event";

    internal const string EmbeddedResourceName =
        "Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.ExternalRecordEvents.external-record-events.gridconfiguration.json";

    /// <summary>The only members the definition's FetchXML may select or use in a condition or order: the DTO members this list reads.</summary>
    internal static readonly IReadOnlyList<string> AllowedFetchAttributes =
        ["sprk_eventid", "sprk_name", "eventTypeName", "sprk_status", "sprk_priority", "sprk_duedate", "assignedToName", "sprk_description", "createdon"];

    /// <summary>The layout cells, in order, and the label each column must carry.</summary>
    internal static readonly IReadOnlyList<(string Cell, string Label)> ExpectedColumns =
    [
        ("sprk_name", "Event"),
        ("eventTypeName", "Type"),
        ("sprk_status", "Status"),
        ("sprk_priority", "Priority"),
        ("sprk_duedate", "Due"),
        ("assignedToName", "Assigned to"),
        ("sprk_description", "Description"),
        ("createdon", "Added"),
    ];

    private static readonly Lazy<ExternalRecordEventsGridConfiguration> EmbeddedDefinition = new(() => FromJson(ReadEmbedded()));

    private ExternalRecordEventsGridConfiguration(string compactJson, IReadOnlyList<string> problems)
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
    internal override string SourceFile => "config/external-record-events.gridconfiguration.json";

    /// <inheritdoc/>
    internal override string Label => "external record events";

    /// <inheritdoc/>
    internal override string InactiveImpact =>
        "the external grid read does not filter on state, but the release script's -Verify treats an inactive row as not configured";

    /// <inheritdoc/>
    internal override string AbsentImpact => "so the Events section of a Project, Matter or Work Assignment shows a load error";

    /// <inheritdoc/>
    internal override string ApplyScript => "scripts/Apply-ExternalRecordEventsGridConfiguration.ps1";

    /// <summary>The embedded config/external-record-events.gridconfiguration.json (throws if the resource is missing: a build defect).</summary>
    internal static ExternalRecordEventsGridConfiguration Embedded => EmbeddedDefinition.Value;

    /// <summary>Parses and lints a definition. Never throws for bad content: an unparseable file is one lint problem.</summary>
    internal static ExternalRecordEventsGridConfiguration FromJson(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            return new ExternalRecordEventsGridConfiguration(string.Empty, [$"the definition is not valid JSON ({ex.Message})"]);
        }

        if (root is not JsonObject wrapper)
        {
            return new ExternalRecordEventsGridConfiguration(string.Empty, ["the definition must be a JSON object"]);
        }

        // Only the configJson member is written to sprk_configjson, so only it is compacted (and length-checked).
        var config = wrapper.TryGetPropertyValue("configJson", out var node) ? node as JsonObject : null;
        var compact = config is null ? string.Empty : ToCompact(config);
        return new ExternalRecordEventsGridConfiguration(compact, Lint(wrapper, wrapper["configJson"] is not null, config, compact));
    }

    private static List<string> Lint(JsonObject wrapper, bool hasConfigJson, JsonObject? config, string compact)
    {
        var problems = new List<string>();
        if (Text(wrapper, "_definition") != "1.0" || Text(wrapper, "kind") != "datagrid")
        {
            problems.Add("definition must have _definition 1.0 and kind datagrid");
        }

        if (!string.Equals(Text(wrapper, "id"), FixedRowId.ToString("D"), StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"id must be {FixedRowId:D}");
        }

        if (Text(wrapper, "name") != FixedRowName)
        {
            problems.Add($"name must be '{FixedRowName}'");
        }

        if (Text(wrapper, "entity") != FixedRowEntity)
        {
            problems.Add($"entity must be {FixedRowEntity}");
        }

        if (config is null)
        {
            problems.Add(hasConfigJson ? "configJson must be a JSON object" : "configJson is missing");
            return problems;
        }

        if (Text(config, "_version") != "1.0")
        {
            problems.Add("configJson._version must be 1.0");
        }

        if (compact.Length > MaxConfigJson)
        {
            problems.Add($"compact configJson is {compact.Length} characters; sprk_configjson holds {MaxConfigJson}");
        }

        var source = config["source"] as JsonObject;
        if (source is null || Text(source, "type") != "inline")
        {
            problems.Add("source.type must be inline");
        }

        XDocument? fetch = null;
        var fetchXml = source is null ? null : Text(source, "fetchXml");
        if (string.IsNullOrWhiteSpace(fetchXml))
        {
            problems.Add("source.fetchXml is missing");
        }
        else
        {
            try
            {
                fetch = XDocument.Parse(fetchXml);
            }
            catch (XmlException ex)
            {
                problems.Add($"source.fetchXml is not well-formed XML ({ex.Message})");
            }
        }

        XElement? fetchEntity = null;
        if (fetch is not null)
        {
            fetchEntity = fetch.Root is { Name.LocalName: "fetch" } fetchRoot ? fetchRoot.Element("entity") : null;
            if ((string?)fetchEntity?.Attribute("name") != FixedRowEntity)
            {
                problems.Add($"the FetchXML must be on {FixedRowEntity}");
            }

            foreach (var attribute in fetchEntity?.Elements("attribute") ?? [])
            {
                var name = (string?)attribute.Attribute("name");
                // Case-insensitive, as the script's -notcontains is.
                if (name is not null && !AllowedFetchAttributes.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    problems.Add($"the FetchXML selects {name}, which is not a member this list reads");
                }
            }

            foreach (var use in fetch.XPathSelectElements("//condition | //order"))
            {
                var name = (string?)use.Attribute("attribute");
                if (name is not null && !AllowedFetchAttributes.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    problems.Add($"the FetchXML uses {name} in a condition or order, which is not a member this list reads");
                }
            }
        }

        XDocument? layout = null;
        var layoutXml = source is null ? null : Text(source, "layoutXml");
        if (string.IsNullOrWhiteSpace(layoutXml))
        {
            problems.Add("source.layoutXml is missing");
        }
        else
        {
            try
            {
                layout = XDocument.Parse(layoutXml);
            }
            catch (XmlException ex)
            {
                problems.Add($"source.layoutXml is not well-formed XML ({ex.Message})");
            }
        }

        if (layout is not null)
        {
            var cells = layout.XPathSelectElements("//cell").Select(c => (string?)c.Attribute("name") ?? string.Empty).ToList();
            var expectedCells = ExpectedColumns.Select(c => c.Cell).ToList();
            if (!cells.SequenceEqual(expectedCells, StringComparer.Ordinal))
            {
                problems.Add($"layout cells must be exactly: {string.Join(", ", expectedCells)} (in that order); found: {string.Join(", ", cells)}");
            }

            var columns = config["columns"] as JsonObject;
            foreach (var (cell, label) in ExpectedColumns)
            {
                var actual = columns?[cell] is JsonObject column ? Text(column, "label") : null;
                if (actual != label)
                {
                    problems.Add($"columns.{cell}.label must be '{label}'");
                }
            }

            // Every layout column must be selected, or its cell renders blank for a host that runs the FetchXML.
            if (fetch is not null)
            {
                var selected = (fetchEntity?.Elements("attribute") ?? []).Select(a => (string?)a.Attribute("name")).ToList();
                foreach (var cell in cells)
                {
                    if (!selected.Contains(cell))
                    {
                        problems.Add($"layout column {cell} is not selected in the FetchXML");
                    }
                }
            }
        }

        var truncate = config["display"] is JsonObject display && display["truncateWithTooltip"] is JsonValue flag && flag.TryGetValue<bool>(out var on) && on;
        if (!truncate)
        {
            problems.Add("display.truncateWithTooltip must be true");
        }

        return problems;
    }

    private static string ReadEmbedded()
    {
        using var stream = typeof(ExternalRecordEventsGridConfiguration).Assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedResourceName}' is missing (Sprk.Provisioning.ControlPlane.Core.csproj).");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
