using System.Data.Common;
using System.Data.SqlTypes;
using System.Globalization;
using System.Text;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Sources.Sql;

/// <summary>
/// Reads one row of a reader in the one text form of <see cref="SourceText"/>. It reads the columns in order, once each, as a sequential
/// reader requires.
/// </summary>
internal static class SqlSourceValues
{
    /// <summary>The longest text a cell may hold, in characters; a longer one is a row error.</summary>
    public const int MaxTextLength = 1024 * 1024;

    private const int TextBuffer = 8192;

    public static async Task<SourceRow> ReadRowAsync(
        DbDataReader reader, SqlSourceTable table, long rowNumber, CancellationToken ct)
    {
        var values = new Dictionary<string, object?>(table.Columns.Count, StringComparer.Ordinal);
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            if (await reader.IsDBNullAsync(i, ct).ConfigureAwait(false))
            {
                values[column.Name] = null;
                continue;
            }

            var text = Read(reader, i, column.Kind);
            if (text is null || (column.Kind == SqlValueKind.Text && !SourceText.IsText(text)))
            {
                var (code, what) = text is not null ? (SourceErrorCodes.EncodingInvalid, "holds a character that is no text")
                    : column.Kind == SqlValueKind.Text ? (SourceErrorCodes.CellTooLong, FormattableString.Invariant($"is longer than {MaxTextLength} characters"))
                    : (SourceErrorCodes.NumberTooLong, "holds a number with more digits than can be kept");
                return SourceChecks.Failed(
                    rowNumber, $"{table.Schema}.{table.Name}", code,
                    FormattableString.Invariant($"Row {rowNumber}: the column '{column.Name}' {what}."));
            }

            values[column.Name] = text.Length == 0 ? null : text;
        }

        return new SourceRow(rowNumber, values);
    }

    /// <summary>The value's text, or null when it cannot be kept whole.</summary>
    private static string? Read(DbDataReader reader, int ordinal, SqlValueKind kind) => kind switch
    {
        SqlValueKind.Text => Text(reader, ordinal),
        SqlValueKind.Whole => SourceText.Number(Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)),
        // SqlDecimal holds 38 digits; decimal would not.
        SqlValueKind.Decimal => SourceText.Number(reader.GetFieldValue<SqlDecimal>(ordinal).ToString()),
        SqlValueKind.Money => SourceText.Number(reader.GetDecimal(ordinal).ToString(CultureInfo.InvariantCulture)),
        SqlValueKind.Double => SourceText.Number(reader.GetDouble(ordinal).ToString("R", CultureInfo.InvariantCulture)),
        // As a float: widened to a double it would gain digits the source does not have.
        SqlValueKind.Single => SourceText.Number(reader.GetFloat(ordinal).ToString("R", CultureInfo.InvariantCulture)),
        SqlValueKind.Boolean => SourceText.Boolean(reader.GetBoolean(ordinal)),
        SqlValueKind.Date => SourceText.Date(reader.GetDateTime(ordinal), showsTime: false),
        SqlValueKind.DateTime => SourceText.Date(reader.GetDateTime(ordinal), showsTime: true),
        SqlValueKind.DateTimeOffset => SourceText.DateWithOffset(reader.GetFieldValue<DateTimeOffset>(ordinal)),
        SqlValueKind.Time => SourceText.Time(reader.GetFieldValue<TimeSpan>(ordinal)),
        SqlValueKind.Guid => SourceText.Identifier(reader.GetGuid(ordinal)),
        _ => throw new InvalidOperationException("A column kind without a rule."),
    };

    /// <summary>The text read piece by piece, or null as soon as it passes the limit: no more of it is read.</summary>
    private static string? Text(DbDataReader reader, int ordinal)
    {
        var buffer = new char[TextBuffer];
        var text = new StringBuilder();
        long offset = 0;
        int read;
        while ((read = (int)reader.GetChars(ordinal, offset, buffer, 0, buffer.Length)) > 0)
        {
            if (text.Length + read > MaxTextLength)
            {
                return null;
            }

            text.Append(buffer, 0, read);
            offset += read;
        }

        return text.ToString();
    }
}
