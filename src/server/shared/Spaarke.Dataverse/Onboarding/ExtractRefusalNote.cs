using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The note <c>extract-refusal.json</c>: where an extract found its source unreadable (data-onboarding task 042, slice 4). The import job writes
/// it, the BFF shows it to a person. No decision reads it.
/// </summary>
/// <remarks>
/// It holds names of files, sets and options, and names of columns only when they come from the mapping or the format. What the first line of a
/// file holds is given by position, because in a file without a header that line is a row. No value of a cell or an option is in it.
/// </remarks>
public sealed record ExtractRefusalNote
{
    /// <summary>The one version there is.</summary>
    public const int CurrentFormat = 1;

    /// <summary>The most names, or positions, of one kind.</summary>
    public const int MaxNames = 50;

    /// <summary>The longest name.</summary>
    public const int MaxNameLength = 128;

    /// <summary>The most bytes the job writes and the BFF reads: more than four full kinds of names whose every character is escaped in six bytes.</summary>
    public const int MaxBytes = 160 * 1024;

    /// <summary>The reasons there are; the job's own codes of a source it cannot read.</summary>
    public static readonly IReadOnlySet<string> Codes = new HashSet<string>(StringComparer.Ordinal)
    {
        "cell-date-invalid",
        "cell-error",
        "cell-formula-no-value",
        "cell-invalid",
        "cell-too-long",
        "column-count",
        "column-type-unsupported",
        "columns-differ",
        "encoding-invalid",
        "file-missing",
        "header-empty",
        "header-repeated",
        "header-unreadable",
        "json-invalid",
        "json-member-invalid",
        "json-nested",
        "json-not-object",
        "json-rest-unread",
        "manifest-invalid",
        "number-too-long",
        "option-invalid",
        "option-unknown",
        "record-quote-open",
        "record-text-after-quote",
        "record-too-long",
        "row-count-differs",
        "set-repeated",
        "set-unknown",
        "source-system-differs",
        "sql-configuration-invalid",
        "sql-connect-failed",
        "sql-query-failed",
        "sql-server-invalid",
        "sql-server-missing",
        "table-unknown",
        "workbook-invalid",
    };

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        MaxDepth = 4,
    };

    /// <summary><see cref="CurrentFormat"/>.</summary>
    public required int FormatVersion { get; init; }

    /// <summary>The batch.</summary>
    public required Guid BatchId { get; init; }

    /// <summary>The extract run that refused.</summary>
    public required Guid RunId { get; init; }

    /// <summary>Why: one of <see cref="Codes"/>.</summary>
    public required string Code { get; init; }

    /// <summary>Files, by their names below the source folder.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>Source sets.</summary>
    public required IReadOnlyList<string> Sets { get; init; }

    /// <summary>Columns that the mapping or the format names.</summary>
    public required IReadOnlyList<string> Columns { get; init; }

    /// <summary>Columns of the source, counted from 1.</summary>
    public required IReadOnlyList<int> ColumnPositions { get; init; }

    /// <summary>Options of the mapping's source, by name; never what one holds.</summary>
    public required IReadOnlyList<string> Options { get; init; }

    /// <summary>Whether names or positions were left out, or a name was shortened.</summary>
    public required bool Cut { get; init; }

    /// <summary>The note's bytes.</summary>
    /// <exception cref="ArgumentException">It is not a whole note.</exception>
    public byte[] ToBytes() => IsWhole(this) ? JsonSerializer.SerializeToUtf8Bytes(this, Json) : throw new ArgumentException("This is not a whole note.");

    /// <summary>The note that <paramref name="bytes"/> hold, or null when anything in them is not as <see cref="ToBytes"/> writes it.</summary>
    public static ExtractRefusalNote? Read(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<ExtractRefusalNote>(bytes, Json) is { } note && IsWhole(note) ? note : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsWhole(ExtractRefusalNote note) =>
        note.FormatVersion == CurrentFormat && note.BatchId != Guid.Empty && note.RunId != Guid.Empty && Codes.Contains(note.Code)
        && new[] { note.Files, note.Sets, note.Columns, note.Options }.All(kind =>
            kind.Count <= MaxNames && kind.All(name => name is { Length: <= MaxNameLength }))
        && note.ColumnPositions.Count <= MaxNames && note.ColumnPositions.All(position => position >= 1);
}
