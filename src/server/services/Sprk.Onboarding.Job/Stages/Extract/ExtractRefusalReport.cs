using Microsoft.Extensions.Logging;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Extract;

/// <summary>
/// The note <c>extract-refusal.json</c>: which file, set or columns made an extract refuse its source (task 042 slice 4, terms of uac-r2 of
/// 2026-12-26). It is for people. This class alone writes and removes it, no stage reads it and nothing is decided by it.
/// </summary>
/// <remarks>
/// It holds the run, the source code and names (<see cref="SourceNames"/>). The exception's message is not in it. A name longer than
/// <see cref="MaxNameLength"/> is cut, and of more than <see cref="MaxNames"/> names of a kind the first are kept; <c>cut</c> says that
/// either happened.
/// </remarks>
internal static class ExtractRefusalReport
{
    public const int FormatVersion = 1;

    public const int MaxNames = 50;

    public const int MaxNameLength = 128;

    /// <summary>Writes the note in place of an earlier one. A fault is logged and goes no further: the run ends with its own code.</summary>
    public static async Task WriteAsync(IStagingStore staging, Guid batchId, Guid runId, SourceReadException refusal, ILogger logger, CancellationToken ct)
    {
        try
        {
            await staging.PutReportAsync(
                batchId, StagingReportName.ExtractRefusal, BinaryData.FromObjectAsJson(Of(runId, refusal), ExtractReader.Json), overwrite: true, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError("Note on the refused extract not written. BatchId={BatchId} RunId={RunId} ExceptionType={ExceptionType}",
                batchId, runId, ex.GetType().Name);
        }
    }

    /// <summary>Removes the note of an earlier extract.</summary>
    public static Task RemoveAsync(IStagingStore staging, Guid batchId, CancellationToken ct) =>
        staging.RemoveReportAsync(batchId, StagingReportName.ExtractRefusal, ct);

    private static Content Of(Guid runId, SourceReadException refusal)
    {
        var names = refusal.Names;
        IReadOnlyList<string>[] kinds = [names.Files, names.Sets, names.Columns];
        return new Content(FormatVersion, runId, refusal.Code, Cut(names.Files), Cut(names.Sets), Cut(names.Columns),
            kinds.Any(kind => kind.Count > MaxNames || kind.Any(name => name.Length > MaxNameLength)));
    }

    private static string[] Cut(IReadOnlyList<string> names) =>
        [.. names.Take(MaxNames).Select(name => name.Length <= MaxNameLength ? name
            : name[..(char.IsHighSurrogate(name[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)])];

    private sealed record Content(
        int FormatVersion, Guid RunId, string Code, IReadOnlyList<string> Files, IReadOnlyList<string> Sets, IReadOnlyList<string> Columns, bool Cut);
}
