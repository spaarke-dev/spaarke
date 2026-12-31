namespace Sprk.Onboarding.Job.Sources;

/// <summary>The reason codes of a source that cannot be read. Safe to log.</summary>
internal static class SourceErrorCodes
{
    // One row.
    public const string RecordTextAfterQuote = "record-text-after-quote";
    public const string RecordQuoteOpen = "record-quote-open";
    public const string RecordTooLong = "record-too-long";
    public const string ColumnCount = "column-count";
    public const string EncodingInvalid = "encoding-invalid";
    public const string CellError = "cell-error";
    public const string CellInvalid = "cell-invalid";
    public const string CellFormulaNoValue = "cell-formula-no-value";
    public const string CellDateInvalid = "cell-date-invalid";
    public const string NumberTooLong = "number-too-long";
    public const string CellTooLong = "cell-too-long";
    public const string JsonInvalid = "json-invalid";
    public const string JsonRestUnread = "json-rest-unread";
    public const string JsonNotObject = "json-not-object";
    public const string JsonNested = "json-nested";
    public const string JsonMemberInvalid = "json-member-invalid";
    public const string RowCountDiffers = "row-count-differs";

    // The source as a whole: nothing of it is read.
    public const string OptionUnknown = "option-unknown";
    public const string OptionInvalid = "option-invalid";
    public const string HeaderEmpty = "header-empty";
    public const string HeaderRepeated = "header-repeated";
    public const string HeaderUnreadable = "header-unreadable";
    public const string SetRepeated = "set-repeated";
    public const string SetUnknown = "set-unknown";
    public const string WorkbookInvalid = "workbook-invalid";
    public const string ManifestInvalid = "manifest-invalid";
    public const string TableUnknown = "table-unknown";
    public const string SourceSystemDiffers = "source-system-differs";
    public const string FileMissing = "file-missing";
    public const string ColumnsDiffer = "columns-differ";
    public const string ColumnTypeUnsupported = "column-type-unsupported";
    public const string SqlServerMissing = "sql-server-missing";
    public const string SqlServerInvalid = "sql-server-invalid";
    public const string SqlConfigurationInvalid = "sql-configuration-invalid";
    public const string SqlConnectFailed = "sql-connect-failed";
    public const string SqlQueryFailed = "sql-query-failed";
}

/// <summary>
/// A source that cannot be read at all. <see cref="Code"/> is safe to log. <see cref="Names"/> says where, for the report on the refusal
/// (<c>ExtractRefusalReport</c>) only. The message may name an option, a column or a file, so it is neither logged nor written anywhere.
/// </summary>
internal sealed class SourceReadException(string code, string message, SourceNames? names = null) : Exception(message)
{
    public string Code { get; } = code;

    public SourceNames Names { get; } = names ?? SourceNames.None;
}

/// <summary>
/// What a refusal is about: files, sets and options by name, columns by name when the mapping or the format names them, else by position.
/// What the first line of a file holds is never given by name: without a header that line is a row. Never a cell's or an option's value, or a
/// text of a server or a library.
/// </summary>
internal sealed record SourceNames
{
    public static readonly SourceNames None = new();

    public IReadOnlyList<string> Files { get; init; } = [];

    public IReadOnlyList<string> Sets { get; init; } = [];

    /// <summary>Names from the mapping or the format only.</summary>
    public IReadOnlyList<string> Columns { get; init; } = [];

    /// <summary>Columns of the source, counted from 1.</summary>
    public IReadOnlyList<int> ColumnPositions { get; init; } = [];

    public IReadOnlyList<string> Options { get; init; } = [];

    /// <summary>A refusal about an option of the mapping.</summary>
    public static SourceNames Option(string name) => new() { Options = [name] };
}
