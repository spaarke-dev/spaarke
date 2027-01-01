using System.Collections.Frozen;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// The guard terms of every Signal rule (spaarke-data-onboarding-r1 task 041, agreed with ontology-r1 and uac-r2, 2026-12-31): a record
/// whose Don't Monitor flag is Yes, a migrated history event, and a record of an import batch that has not ended
/// (<see cref="ImportBatchStatuses.EndOf"/>: Released or Rolled back, with its person) is no subject of a rule and satisfies no
/// <c>exists</c> clause. <see cref="PredicateCompiler"/> writes them into the one query it compiles; the rule's author never states them.
/// </summary>
/// <remarks>
/// <para><b>An empty value passes.</b> A row older than the flag column holds no value, and that means "not flagged"; a row with no batch was
/// not imported; an event with no source is not a history event. Each term states the empty case as its own condition, so nothing depends on
/// how a comparison treats an empty column.</para>
/// <para><b><c>notExists</c> gets no term</b>: a related row that a term covers still answers "there is one".</para>
/// <para><b>The run's batches.</b> A row whose batch is not among the batches the run read stays out, and the run goes on; the next run reads
/// the batches again and picks the row up.</para>
/// <para><b>History events.</b> Of <c>sprk_event</c> only, whatever the batch's status; no other table's source column is judged. The columns
/// and the value are <see cref="MigrationGuard"/>'s.</para>
/// <para><b>One record despite its flag.</b> A run that is about one flagged record (<see cref="SignalEvaluationRun.DespiteFlag"/>) lets that id,
/// and no other, past the flag's term, as a subject and in an <c>exists</c> clause. The other terms hold for it as for any row.</para>
/// <para><b>Two lists in code.</b> The flag's tables equal the tables whose <c>RecordTableRule</c> refuses the flag (a unit test pins it), and
/// the batch's tables are the landing tables a rule can read (<see cref="MigrationGuard.LandingTables"/>,
/// pinned the same way). This file is the one place of the Signal evaluation that reads the flag column
/// (Enforced by: <c>SignalGuardTermsGuardTests</c>).</para>
/// <para>§11: <i>Existing</i> - <c>MigrationGuard</c> judges a row already read, against one batch at a time, and knows no flag.
/// <i>Extension</i> - it builds SDK queries for consumers in <c>Spaarke.Dataverse</c>; the compiler emits FetchXML and must stay free of I/O.
/// <i>Cost of doing nothing</i> - a record that is not monitored raises Signals.</para>
/// </remarks>
internal static class SignalGuardTerms
{
    /// <summary>The Don't Monitor flag.</summary>
    internal const string FlagColumn = RecordColumnSets.MonitoringFlagColumn;

    /// <summary>The lookup to the import batch that last wrote the row.</summary>
    internal const string BatchColumn = LandingColumns.ImportBatch;

    /// <summary>What tells a migrated history event apart, on <see cref="MigrationGuard.EventTable"/>.</summary>
    internal const string EventSourceColumn = MigrationGuard.EventSourceColumn;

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

    /// <summary>The FetchXML filters that keep a row of <paramref name="table"/> which no term leaves out: one <c>or</c> filter per term
    /// of the table, for the subject's root filter or inside an <c>exists</c> link's filter.</summary>
    /// <param name="endedBatches">The batches whose rows count; empty: only rows of no batch do.</param>
    /// <param name="withBatchTerm">False: without the batch term, the other terms as they are.</param>
    /// <param name="despiteFlag">The one record that counts whatever its flag says; null: none.</param>
    internal static IEnumerable<XElement> For(
        string table, IReadOnlyCollection<Guid> endedBatches, bool withBatchTerm = true, (string Table, Guid Id)? despiteFlag = null)
    {
        if (FlagTables.Contains(table))
        {
            yield return EmptyOr(FlagColumn, NotEqual(FlagColumn, "1"), despiteFlag is { } record && record.Table == table
                ? new XElement("condition",
                    new XAttribute("attribute", table + "id"), new XAttribute("operator", "eq"), new XAttribute("value", record.Id.ToString("D")))
                : null);
        }

        if (table == MigrationGuard.EventTable)
        {
            yield return EmptyOr(EventSourceColumn,
                NotEqual(EventSourceColumn, LandingColumns.SourceMigrationValue.ToString(CultureInfo.InvariantCulture)));
        }

        if (withBatchTerm && BatchTables.Contains(table))
        {
            yield return EmptyOr(BatchColumn, endedBatches.Count == 0
                ? null
                : new XElement("condition",
                    new XAttribute("attribute", BatchColumn), new XAttribute("operator", "in"),
                    endedBatches.Order().Select(id => new XElement("value", id.ToString("D")))));
        }
    }

    /// <summary>The columns <see cref="Judge"/> judges a row of <paramref name="table"/> by; empty for a table no term covers.</summary>
    internal static string[] ColumnsFor(string table) =>
    [
        .. FlagTables.Contains(table) ? new[] { FlagColumn } : [],
        .. table == MigrationGuard.EventTable ? new[] { EventSourceColumn } : [],
        .. BatchTables.Contains(table) ? new[] { BatchColumn } : [],
    ];

    /// <summary>Which term leaves <paramref name="row"/> out, asked of a row read with <see cref="ColumnsFor"/>: the same answer as
    /// <see cref="For"/> gives in the query. The batch comes last, because it is the one a later run can answer differently by itself.</summary>
    internal static SignalGuardVerdict Judge(Entity row, IReadOnlySet<Guid> endedBatches) =>
        FlagTables.Contains(row.LogicalName) && row.GetAttributeValue<bool?>(FlagColumn) == true ? SignalGuardVerdict.Flagged
        : row.LogicalName == MigrationGuard.EventTable
            && row.GetAttributeValue<OptionSetValue>(EventSourceColumn)?.Value == LandingColumns.SourceMigrationValue ? SignalGuardVerdict.HistoryEvent
        : BatchTables.Contains(row.LogicalName) && row.GetAttributeValue<EntityReference>(BatchColumn) is { } batch
            && !endedBatches.Contains(batch.Id) ? SignalGuardVerdict.OpenBatch
        : SignalGuardVerdict.Counts;

    private static XElement NotEqual(string column, string value) =>
        new("condition", new XAttribute("attribute", column), new XAttribute("operator", "ne"), new XAttribute("value", value));

    private static XElement EmptyOr(string column, params XElement?[] conditions) =>
        new("filter", new XAttribute("type", "or"),
            new XElement("condition", new XAttribute("attribute", column), new XAttribute("operator", "null")),
            conditions);
}

/// <summary>What <see cref="SignalGuardTerms.Judge"/> answers about one row.</summary>
internal enum SignalGuardVerdict
{
    /// <summary>No term leaves the row out.</summary>
    Counts,

    /// <summary>The Don't Monitor flag is Yes.</summary>
    Flagged,

    /// <summary>A migrated history event.</summary>
    HistoryEvent,

    /// <summary>Its import batch has not ended, or is not among the batches the run read.</summary>
    OpenBatch,
}
