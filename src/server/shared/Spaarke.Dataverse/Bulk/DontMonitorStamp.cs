using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;

namespace Spaarke.Dataverse.Bulk;

/// <summary>
/// What the bulk writer asks about the Don't Monitor column (spaarke-data-onboarding-r1 task 044): who names it, which rows a batch's
/// trigger policy stamps, and whether a stored record carries the stamp. Nothing here sets the column: that is
/// <see cref="BulkRecordWriter"/>'s create alone.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="ImportTriggerPolicy"/> decides from facts, and
/// <see cref="ServerOwnedColumnRule"/> normalises a column name; this calls both. Extension: neither knows a row of the writer or a stored
/// record, and the writer names the column in one place only. Cost of doing nothing: no created row is stamped.</remarks>
public static class DontMonitorStamp
{
    /// <summary>Whether <paramref name="column"/> names the Don't Monitor column, in any letter case and in any form a write key has.</summary>
    public static bool Names(string column) =>
        string.Equals(ServerOwnedColumnRule.NormalizeColumn(column).Trim(), RecordColumnSets.MonitoringFlagColumn, StringComparison.Ordinal);

    /// <summary>The first (ordinal order) of <paramref name="columns"/> that names the column, or null.</summary>
    internal static string? NamedIn(IEnumerable<string> columns) => columns.Where(Names).Order(StringComparer.Ordinal).FirstOrDefault();

    /// <summary>Whether <paramref name="stored"/> carries the stamp. A column that was not read is not known to hold it: false.</summary>
    internal static bool IsHeldBy(Entity stored, StoredColumns read) =>
        read.Includes(RecordColumnSets.MonitoringFlagColumn)
        && stored.Attributes.TryGetValue(RecordColumnSets.MonitoringFlagColumn, out var flag)
        && flag is true;

    /// <summary>
    /// The name under which <paramref name="policy"/> holds <paramref name="table"/>, in any letter case; the table's own when it holds none.
    /// </summary>
    internal static string TableOf(ImportTriggerPolicy policy, string table) =>
        policy.Columns.Tables.FirstOrDefault(known => string.Equals(known, table, StringComparison.OrdinalIgnoreCase)) ?? table;

    /// <summary>Whether <paramref name="policy"/> can stamp rows of <paramref name="table"/>, a table whose rows never take the stamp.</summary>
    internal static bool AsksForAnotherTable(ImportTriggerPolicy policy, string table) =>
        !LandingColumns.MonitoringStampTables.Contains(table)
        && policy.Tables.TryGetValue(table, out var rules)
        && rules.DontMonitorWhen.Count > 0;

    /// <summary>
    /// Whether <paramref name="policy"/> stamps a created row of <paramref name="table"/> with these mapped columns. The facts are the
    /// row's values of the policy's columns (<see cref="RowFacts.FromValues"/>): a date is the day of the value that is written.
    /// </summary>
    /// <exception cref="TriggerPolicyException">The row names a policy column in another form (another letter case, a bind form), which
    /// is an unknown fact.</exception>
    /// <exception cref="BulkWriteRefusedException">A policy column holds a value that the policy cannot be asked about, or a rule for the
    /// stamp tests a column that holds a lookup: its codes are not compared until validation, load and baseline read them alike (task 045).</exception>
    internal static bool IsDecidedFor(ImportTriggerPolicy policy, string table, IReadOnlyDictionary<string, object?> attributes)
    {
        var columns = policy.Columns.ColumnsOf(table) ?? new Dictionary<string, TriggerPolicyColumnKind>();
        var facts = RowFacts.FromValues(table, policy.Columns, columns, attributes.GetValueOrDefault, column => Unreadable(table, column));

        var codes = new Dictionary<string, string?>(facts.Codes, StringComparer.Ordinal);
        foreach (var name in attributes.Keys.Where(name => !columns.ContainsKey(name)))
        {
            if (columns.ContainsKey(ServerOwnedColumnRule.NormalizeColumn(name).Trim()))
            {
                codes[ShownColumnName.Of(name)] = null; // an unknown fact, which the policy refuses
            }
        }

        if (policy.Tables.TryGetValue(table, out var rules)
            && rules.DontMonitorWhen.SelectMany(rule => rule.When).FirstOrDefault(predicate =>
                predicate.Column is { } tested && attributes.GetValueOrDefault(tested) is EntityReference) is { } onLookup)
        {
            throw Unreadable(table, onLookup.Column!);
        }

        return policy.DecideDontMonitorStamp(table, facts with { Codes = codes }).Stamp;
    }

    private static BulkWriteRefusedException Unreadable(string table, string column) => new(
        BulkWriteCodes.DontMonitorFactUnreadable,
        $"'{table}.{column}' holds a value of a type the trigger policy cannot be asked about; nothing was sent.");
}
