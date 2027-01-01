using System.Globalization;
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
/// <see cref="ServerOwnedColumnRule"/> normalises a column name; this calls both. Extension: neither knows the SDK values of a row or a
/// stored record. In the writer itself these uses of the column would stand beside the one that sets it, and the send guard could not tell
/// them apart. Cost of doing nothing: no created row is stamped.</remarks>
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
    /// row's values of the policy's columns: a choice as its number, a lookup as its id, a date as the day of the value that is written.
    /// </summary>
    /// <exception cref="TriggerPolicyException">The row names a policy column in another form (another letter case, a bind form), which
    /// is an unknown fact.</exception>
    /// <exception cref="BulkWriteRefusedException">A policy column holds a value that the policy cannot be asked about.</exception>
    internal static bool IsDecidedFor(ImportTriggerPolicy policy, string table, IReadOnlyDictionary<string, object?> attributes)
    {
        string? status = null;
        var codes = new Dictionary<string, string?>(StringComparer.Ordinal);
        var dates = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
        var columns = policy.Columns.ColumnsOf(table) ?? new Dictionary<string, TriggerPolicyColumnKind>();
        foreach (var (column, kind) in columns)
        {
            var value = attributes.GetValueOrDefault(column);
            switch (kind)
            {
                case TriggerPolicyColumnKind.Status:
                    status = TextOf(value, table, column);
                    break;
                case TriggerPolicyColumnKind.Code:
                    codes[column] = TextOf(value, table, column);
                    break;
                default:
                    dates[column] = value switch
                    {
                        null => null,
                        DateTime date => DateOnly.FromDateTime(date),
                        _ => throw Unreadable(table, column),
                    };
                    break;
            }
        }

        foreach (var name in attributes.Keys.Where(name => !columns.ContainsKey(name)))
        {
            if (columns.ContainsKey(ServerOwnedColumnRule.NormalizeColumn(name).Trim()))
            {
                codes[ShownColumnName.Of(name)] = null;
            }
        }

        return policy.DecideDontMonitorStamp(table, RowFacts.Create(table, policy.Columns, status, codes, dates, dontMonitor: false)).Stamp;
    }

    /// <summary>The value as the validation of the batch compares it.</summary>
    private static string? TextOf(object? value, string table, string column) => value switch
    {
        null => null,
        string text => text.Trim() is { Length: > 0 } code ? code : null,
        OptionSetValue option => option.Value.ToString(CultureInfo.InvariantCulture),
        EntityReference reference when reference.Id != Guid.Empty => reference.Id.ToString("D"),
        Guid id => id.ToString("D"),
        bool flag => flag ? "true" : "false",
        decimal number => number.ToString("0.############################", CultureInfo.InvariantCulture),
        int or long or short => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        _ => throw Unreadable(table, column),
    };

    private static BulkWriteRefusedException Unreadable(string table, string column) => new(
        BulkWriteCodes.DontMonitorFactUnreadable,
        $"'{table}.{column}' holds a value of a type the trigger policy cannot be asked about; nothing was sent.");
}
