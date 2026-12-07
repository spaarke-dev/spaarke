// -----------------------------------------------------------------------------
// ExternalRecordInvoicesGridConfiguration.cs
//
// #2960 (D-25): the sprk_gridconfiguration row "External record invoices" (fixed id
// 5697ed77-9be7-431d-b786-ee03d2040e7d) the external SPA's record template loads for the Invoices section of a Project or
// Matter (spaarke-SPA-external-access-platform-r4; the BFF read side admits the id in
// ExternalAccessModule.OutsideCounselGridConfigurationIds). Its content is
// config/external-record-invoices.gridconfiguration.json, embedded at build time (one source of truth, the file
// scripts/Apply-ExternalRecordInvoicesGridConfiguration.ps1 applies on a release).
//
// WRAPPER vs ROW: the file is a wrapper (_definition, kind, id, name, entity, description, configJson). ONLY its configJson
// member is written to sprk_configjson (exactly what the shared DataGrid reads), so CompactJson is the compact form of
// configJson, not of the wrapper; the wrapper's id, name and entity are checked against the constants here.
//
// This class is the C# port of that script's Test-Definition. CHANGE BOTH TOGETHER (the script header says the same).
// LINT, every rule of Test-Definition: _definition 1.0 and kind datagrid; id, name and entity equal the constants; configJson
// present; configJson._version 1.0; compact configJson fits sprk_configjson (20000 characters); source.type inline;
// source.fetchXml present, well-formed, on sprk_invoice, selecting only columns this list reads (AllowedFetchAttributes: the
// invoices module's ReadableColumns are the BFF's allow-list, and a column outside it fails the whole read) and no condition
// or order (any depth) using any other column; source.layoutXml present and well-formed; the layout cells are exactly
// sprk_invoicenumber, statuscode, sprk_reviewdetail, sprk_totalamount in that order; columns.<cell>.label is Invoice, Status,
// Review detail, Total; every layout cell is selected in the FetchXML; display.truncateWithTooltip is boolean true. Never
// throws for bad content: an unparseable file is one lint problem.
//
// PLACEMENT (CLAUDE.md §11):
//   - Existing: ExternalRecordDocumentsGridConfiguration is the sibling definition; DataverseWebApiFixedGridConfigSeeder and
//     GridConfigurationRowVerifier already seed and check any FixedGridConfigurationDefinition.
//   - Extension: a third subclass of FixedGridConfigurationDefinition (identity, embedded file, lint); no new seeder or verifier.
//   - Cost of doing nothing: on a stamp provisioned through L2 alone, the Invoices section of a Project or Matter shows a load
//     error (the shared grid cannot read its configuration), as the Documents section did before #3426.
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>The external record Invoices grid-configuration definition and its lint (#2960, D-25).</summary>
internal sealed class ExternalRecordInvoicesGridConfiguration : FixedGridConfigurationDefinition
{
    /// <summary>Fixed id (the BFF's OutsideCounselGridConfigurationIds names it; the SPA's RECORD_INVOICES_GRID constant is the same id).</summary>
    internal static readonly Guid FixedRowId = Guid.Parse("5697ed77-9be7-431d-b786-ee03d2040e7d");

    internal const string FixedRowName = "External record invoices";
    internal const string FixedRowEntity = "sprk_invoice";

    internal const string EmbeddedResourceName =
        "Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.ExternalRecordInvoices.external-record-invoices.gridconfiguration.json";

    /// <summary>The only columns the definition's FetchXML may select or use in a condition or order.</summary>
    internal static readonly IReadOnlyList<string> AllowedFetchAttributes =
        ["sprk_invoiceid", "sprk_name", "sprk_invoicenumber", "sprk_invoicedate", "statuscode", "sprk_reviewdetail", "sprk_totalamount"];

    /// <summary>The layout cells, in order, and the label each column must carry.</summary>
    internal static readonly IReadOnlyList<(string Cell, string Label)> ExpectedColumns =
    [
        ("sprk_invoicenumber", "Invoice"),
        ("statuscode", "Status"),
        ("sprk_reviewdetail", "Review detail"),
        ("sprk_totalamount", "Total"),
    ];

    private static readonly Lazy<ExternalRecordInvoicesGridConfiguration> EmbeddedDefinition = new(() => FromJson(ReadEmbedded()));

    private ExternalRecordInvoicesGridConfiguration(string compactJson, IReadOnlyList<string> problems)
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
    internal override string SourceFile => "config/external-record-invoices.gridconfiguration.json";

    /// <inheritdoc/>
    internal override string Label => "external record invoices";

    /// <inheritdoc/>
    internal override string InactiveImpact =>
        "the external grid read does not filter on state, but the release script's -Verify treats an inactive row as not configured";

    /// <inheritdoc/>
    internal override string AbsentImpact => "so the Invoices section of a Project or Matter shows a load error";

    /// <inheritdoc/>
    internal override string ApplyScript => "scripts/Apply-ExternalRecordInvoicesGridConfiguration.ps1";

    /// <summary>The embedded config/external-record-invoices.gridconfiguration.json (throws if the resource is missing: a build defect).</summary>
    internal static ExternalRecordInvoicesGridConfiguration Embedded => EmbeddedDefinition.Value;

    /// <summary>Parses and lints a definition. Never throws for bad content: an unparseable file is one lint problem.</summary>
    internal static ExternalRecordInvoicesGridConfiguration FromJson(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            return new ExternalRecordInvoicesGridConfiguration(string.Empty, [$"the definition is not valid JSON ({ex.Message})"]);
        }

        if (root is not JsonObject wrapper)
        {
            return new ExternalRecordInvoicesGridConfiguration(string.Empty, ["the definition must be a JSON object"]);
        }

        // Only the configJson member is written to sprk_configjson, so only it is compacted (and length-checked).
        var config = wrapper.TryGetPropertyValue("configJson", out var node) ? node as JsonObject : null;
        var compact = config is null ? string.Empty : ToCompact(config);
        return new ExternalRecordInvoicesGridConfiguration(compact, Lint(wrapper, wrapper["configJson"] is not null, config, compact));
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
                    problems.Add($"the FetchXML selects {name}, which is not a column this list reads (and may not be on the invoice module's ReadableColumns)");
                }
            }

            foreach (var use in fetch.XPathSelectElements("//condition | //order"))
            {
                var name = (string?)use.Attribute("attribute");
                if (name is not null && !AllowedFetchAttributes.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    problems.Add($"the FetchXML uses {name} in a condition or order, which is not a column this list reads");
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
        using var stream = typeof(ExternalRecordInvoicesGridConfiguration).Assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedResourceName}' is missing (Sprk.Provisioning.ControlPlane.Core.csproj).");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
