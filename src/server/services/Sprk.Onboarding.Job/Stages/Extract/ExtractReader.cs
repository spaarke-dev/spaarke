using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Extract;

/// <summary>What one extract staged: the run that did it, the mapping version whose format and options it used, and its source sets.</summary>
/// <remarks>It holds the customer's own set and column names: staging only, never a log line.</remarks>
public sealed record ExtractSummary
{
    /// <summary>The extract's stage run. The names of its raw tables carry this id.</summary>
    public required Guid RunId { get; init; }

    /// <summary>The mapping version that named the source format and its options.</summary>
    public required int MappingVersion { get; init; }

    /// <summary>The source sets, in source order.</summary>
    public required IReadOnlyList<ExtractedSet> Sets { get; init; }
}

/// <summary>One staged source set.</summary>
/// <param name="Key">Its key in staging and in logs (<c>set_001</c>).</param>
/// <param name="Name">Its name in the source: a file, a sheet or a table.</param>
/// <param name="Columns">Its columns, in source order.</param>
/// <param name="Rows">How many rows are staged.</param>
/// <param name="Errors">How many rows could not be read; they stand in the error table.</param>
/// <param name="ColumnsFromData">Whether the columns are only those its rows show (<see cref="Registry.SourceSet.ColumnsFromData"/>).</param>
public sealed record ExtractedSet(string Key, string Name, IReadOnlyList<string> Columns, long Rows, long Errors, bool ColumnsFromData = false);

/// <summary>One staged source row: its 1-based number in the source set, and its values by source column.</summary>
public sealed record ExtractedRow(long RowNumber, IReadOnlyDictionary<string, object?> Values);

/// <summary>One source row that could not be read. The reason holds no cell value.</summary>
public sealed record ExtractedError(string SetKey, long RowNumber, string Code, string Reason);

/// <summary>
/// Reads what an extract staged. The profile contributors, validation (task 034) and the reconciliation (task 051) read the summary and
/// the raw rows through this class only, so the form of the summary and the names of the raw tables are known in one place.
/// </summary>
/// <remarks>
/// The rows come from the area the summary names, never from another run's. Whether the summary may be used is the reader's question: a
/// decision may rest on it only when its run is Completed and is the batch's latest extract run (<c>031-stages-design.md</c> section 3).
/// </remarks>
public sealed class ExtractReader(IStagingStore staging)
{
    /// <summary>The column of a raw row that holds its number. An extract refuses a source that has a column of this name.</summary>
    internal const string RowNumberColumn = "$row";

    internal const string ErrorsKey = "errors";
    internal const string ErrorSetColumn = "set";
    internal const string ErrorRowColumn = "row";
    internal const string ErrorCodeColumn = "code";
    internal const string ErrorReasonColumn = "reason";

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    internal static BinaryData Write(ExtractSummary summary) => BinaryData.FromObjectAsJson(summary, Json);

    /// <summary>The batch's extract summary, or null when no extract has written one.</summary>
    public async Task<ExtractSummary?> ReadSummaryAsync(Guid batchId, CancellationToken ct) =>
        (await staging.GetReportAsync(batchId, StagingReportName.ExtractSummary, ct).ConfigureAwait(false))?.ToObjectFromJson<ExtractSummary>(Json);

    /// <summary>Streams the rows of <paramref name="set"/>, in source order.</summary>
    /// <exception cref="StageRefusedException">After the last row, when staging held another number of rows than the summary states.</exception>
    public async IAsyncEnumerable<ExtractedRow> ReadRowsAsync(
        Guid batchId, ExtractSummary summary, ExtractedSet set, [EnumeratorCancellation] CancellationToken ct)
    {
        long rows = 0;
        await foreach (var staged in staging.ReadRowsAsync(batchId, StagingArea.Raw, StagingPaths.ExtractTable(summary.RunId, set.Key), ct: ct).ConfigureAwait(false))
        {
            rows++;
            var values = new Dictionary<string, object?>(staged, StringComparer.Ordinal);
            yield return values.Remove(RowNumberColumn, out var number) && number is long rowNumber
                ? new ExtractedRow(rowNumber, values)
                : throw new InvalidDataException("A staged row has no row number.");
        }

        if (rows != set.Rows)
        {
            throw new StageRefusedException(StageCodes.StagedRowsDiffer);
        }
    }

    /// <summary>Streams the rows that could not be read, of every source set.</summary>
    /// <exception cref="StageRefusedException">After the last one, when staging held another number of them than the summary states.</exception>
    public async IAsyncEnumerable<ExtractedError> ReadErrorsAsync(Guid batchId, ExtractSummary summary, [EnumeratorCancellation] CancellationToken ct)
    {
        long errors = 0;
        await foreach (var staged in staging.ReadRowsAsync(batchId, StagingArea.Raw, StagingPaths.ExtractTable(summary.RunId, ErrorsKey), ct: ct).ConfigureAwait(false))
        {
            errors++;
            yield return new ExtractedError(
                (string)staged[ErrorSetColumn]!, (long)staged[ErrorRowColumn]!, (string)staged[ErrorCodeColumn]!, (string)staged[ErrorReasonColumn]!);
        }

        if (errors != summary.Sets.Sum(set => set.Errors))
        {
            throw new StageRefusedException(StageCodes.StagedRowsDiffer);
        }
    }
}
