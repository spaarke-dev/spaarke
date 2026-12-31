using System.Collections.Frozen;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// The two guard terms of every Signal rule (spaarke-data-onboarding-r1 task 041, agreed with ontology-r1 and uac-r2, 2026-12-31): a record
/// whose Don't Monitor flag is Yes, and a record of an import batch that is not Released, is no subject of a rule and satisfies no
/// <c>exists</c> clause. <see cref="PredicateCompiler"/> writes both into the one query it compiles; the rule's author never states them.
/// </summary>
/// <remarks>
/// <para><b>An empty value passes.</b> A row older than the flag column holds no value, and that means "not flagged"; a row with no batch was
/// not imported. Each term states the empty case as its own condition, so nothing depends on how a comparison treats an empty column.</para>
/// <para><b><c>notExists</c> gets neither term</b>: a flagged or unreleased related row still answers "there is one".</para>
/// <para><b>Two lists in code.</b> The flag's tables equal the tables whose <c>RecordTableRule</c> refuses the flag (a unit test pins it), and
/// the batch's tables are the landing tables a rule can read (<see cref="Spaarke.Dataverse.Onboarding.MigrationGuard.LandingTables"/>,
/// pinned the same way). This file is the one place that reads the flag column
/// (Enforced by: <c>SignalGuardTermsGuardTests</c>).</para>
/// <para>§11: <i>Existing</i> - <c>MigrationGuard</c> judges a row already read, against one batch at a time, and knows no flag.
/// <i>Extension</i> - it builds SDK queries for consumers in <c>Spaarke.Dataverse</c>; the compiler emits FetchXML and must stay free of I/O.
/// <i>Cost of doing nothing</i> - a flagged or unreleased record raises Signals.</para>
/// </remarks>
internal static class SignalGuardTerms
{
    /// <summary>The Don't Monitor flag.</summary>
    internal const string FlagColumn = RecordColumnSets.MonitoringFlagColumn;

    /// <summary>The lookup to the import batch that last wrote the row.</summary>
    internal const string BatchColumn = LandingColumns.ImportBatch;

    /// <summary>The tables that carry <see cref="FlagColumn"/>.</summary>
    internal static readonly FrozenSet<string> FlagTables = new[]
    {
        "sprk_matter",
        "sprk_project",
        "sprk_communication",
        "sprk_event",
        "sprk_todo",
        "sprk_workassignment",
        "sprk_invoice",
        "sprk_servicerequest",
        "sprk_budget",
        "sprk_budgetrevision",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The tables of <see cref="FlagTables"/> that carry <see cref="BatchColumn"/>.</summary>
    internal static readonly FrozenSet<string> BatchTables = new[]
    {
        "sprk_matter",
        "sprk_project",
        "sprk_communication",
        "sprk_event",
        "sprk_invoice",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The FetchXML filters that keep a row of <paramref name="table"/> which neither term leaves out: none, one or two
    /// <c>or</c> filters, for the subject's root filter or inside an <c>exists</c> link's filter.</summary>
    /// <param name="releasedBatches">The batches whose rows count; empty: only rows of no batch do.</param>
    internal static IEnumerable<XElement> For(string table, IReadOnlyCollection<Guid> releasedBatches)
    {
        if (FlagTables.Contains(table))
        {
            yield return EmptyOr(FlagColumn, new XElement("condition",
                new XAttribute("attribute", FlagColumn), new XAttribute("operator", "ne"), new XAttribute("value", "1")));
        }

        if (BatchTables.Contains(table))
        {
            yield return EmptyOr(BatchColumn, releasedBatches.Count == 0
                ? null
                : new XElement("condition",
                    new XAttribute("attribute", BatchColumn), new XAttribute("operator", "in"),
                    releasedBatches.Order().Select(id => new XElement("value", id.ToString("D")))));
        }
    }

    /// <summary>The columns <see cref="LeavesOut"/> judges a row of <paramref name="table"/> by; empty for a table neither term covers.</summary>
    internal static string[] ColumnsFor(string table) =>
    [
        .. FlagTables.Contains(table) ? new[] { FlagColumn } : [],
        .. BatchTables.Contains(table) ? new[] { BatchColumn } : [],
    ];

    /// <summary>Whether a term leaves <paramref name="row"/> out, asked of a row read with <see cref="ColumnsFor"/>: the same answer as
    /// <see cref="For"/> gives in the query.</summary>
    internal static bool LeavesOut(Entity row, IReadOnlySet<Guid> releasedBatches) =>
        (FlagTables.Contains(row.LogicalName) && row.GetAttributeValue<bool?>(FlagColumn) == true)
        || (BatchTables.Contains(row.LogicalName) && row.GetAttributeValue<EntityReference>(BatchColumn) is { } batch
            && !releasedBatches.Contains(batch.Id));

    private static XElement EmptyOr(string column, XElement? condition) =>
        new("filter", new XAttribute("type", "or"),
            new XElement("condition", new XAttribute("attribute", column), new XAttribute("operator", "null")),
            condition);
}
