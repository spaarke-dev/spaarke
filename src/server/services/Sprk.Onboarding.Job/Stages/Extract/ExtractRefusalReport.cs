using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Extract;

/// <summary>
/// Writes and removes the note on a refused source (<see cref="ExtractRefusalNote"/>, task 042 slice 4). This class alone does; no stage reads
/// the note and nothing is decided by it.
/// </summary>
/// <remarks>The exception's message is not in the note. What is over the note's limits is left out or shortened, and the note says so.</remarks>
internal static class ExtractRefusalReport
{
    /// <summary>Writes the note in place of an earlier one. A fault is logged and goes no further: the run ends with its own code.</summary>
    public static async Task WriteAsync(IStagingStore staging, Guid batchId, Guid runId, SourceReadException refusal, ILogger logger, CancellationToken ct)
    {
        try
        {
            await staging.PutReportAsync(
                batchId, StagingReportName.ExtractRefusal, BinaryData.FromBytes(Of(batchId, runId, refusal).ToBytes()), overwrite: true, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError("Note on the refused extract not written. BatchId={BatchId} RunId={RunId} ExceptionType={ExceptionType}",
                batchId, runId, ex.GetType().Name);
        }
    }

    /// <summary>Removes the note of an earlier extract. A fault is logged and goes no further: a note that stays names another run, so it is not
    /// shown.</summary>
    public static async Task RemoveAsync(IStagingStore staging, Guid batchId, Guid runId, ILogger logger, CancellationToken ct)
    {
        try
        {
            await staging.RemoveReportAsync(batchId, StagingReportName.ExtractRefusal, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Note on an earlier refused extract not removed. BatchId={BatchId} RunId={RunId} ExceptionType={ExceptionType}",
                batchId, runId, ex.GetType().Name);
        }
    }

    private static ExtractRefusalNote Of(Guid batchId, Guid runId, SourceReadException refusal)
    {
        var names = refusal.Names;
        IReadOnlyList<string>[] kinds = [names.Files, names.Sets, names.Columns, names.Options];
        return new ExtractRefusalNote
        {
            FormatVersion = ExtractRefusalNote.CurrentFormat,
            BatchId = batchId,
            RunId = runId,
            Code = refusal.Code,
            Files = Cut(names.Files),
            Sets = Cut(names.Sets),
            Columns = Cut(names.Columns),
            ColumnPositions = [.. names.ColumnPositions.Take(ExtractRefusalNote.MaxNames)],
            Options = Cut(names.Options),
            Cut = names.ColumnPositions.Count > ExtractRefusalNote.MaxNames
                || kinds.Any(kind => kind.Count > ExtractRefusalNote.MaxNames || kind.Any(name => name.Length > ExtractRefusalNote.MaxNameLength)),
        };
    }

    private static string[] Cut(IReadOnlyList<string> names) => [.. names.Take(ExtractRefusalNote.MaxNames).Select(Shortened)];

    /// <summary>At most <see cref="ExtractRefusalNote.MaxNameLength"/> characters, without half of a character that takes two.</summary>
    private static string Shortened(string name)
    {
        const int Limit = ExtractRefusalNote.MaxNameLength;
        return name.Length <= Limit ? name : name[..(char.IsHighSurrogate(name[Limit - 1]) ? Limit - 1 : Limit)];
    }
}
