using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// What a durable run's own row (<c>sprk_processingjob</c>, its id is the run id) says about the run: still going
/// (<see cref="PlaybookRunState.Running"/>: pending, in progress, or waiting for its next attempt) or ended.
/// </summary>
/// <param name="State">Running, Completed, Failed or Cancelled.</param>
/// <param name="CompletedAt">When it ended, if the row says so.</param>
/// <param name="ErrorCode">
/// For a failed run, a code <see cref="PlaybookFailureCategories.FromCode"/> has a category for, else
/// <see cref="PlaybookRunReasonCodes.Failed"/>; <see langword="null"/> for any other state. Never the row's own text.
/// </param>
/// <remarks>
/// Asked by <c>PlaybookRunRecordStore.AsReportedAsync</c> only, for a run whose record still says Running long after its last update, once
/// the caller's right to read the run is decided. It is a read, and it does not write: the run record stays the run's record. It lives
/// apart from that store because the store writes, and only the run row stores write <c>sprk_processingjob</c>.
/// </remarks>
internal sealed record DurableRunLiveness(PlaybookRunState State, DateTimeOffset? CompletedAt, string? ErrorCode)
{
    /// <summary>The bound on the one read. Past it there is no answer.</summary>
    internal static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(3);

    /// <summary>Outcome code of a read that faulted or ran past <see cref="ReadBudget"/>.</summary>
    internal const string ReadFailedOutcome = "durable_run_liveness_read_failed";

    /// <summary>The columns read: what the row is, its status, and how it ended. Not its error text, its state or its stage.</summary>
    internal static readonly string[] Columns =
    [
        DurableRunRowStore<IDurableRunState>.RunJobType,
        DurableRunRowStore<IDurableRunState>.RunStatus,
        DurableRunRowStore<IDurableRunState>.RunCompleted,
        DurableRunRowStore<IDurableRunState>.RunErrorCode,
    ];

    /// <summary>
    /// The durable run row whose id is <paramref name="runId"/>, read app-only, or <see langword="null"/> when there is none, the row is not a
    /// durable run, its status is unknown, or the read faulted or ran past <see cref="ReadBudget"/> (logged: outcome, run id and error type
    /// only). Only the caller's own cancellation throws.
    /// </summary>
    internal static async Task<DurableRunLiveness?> ReadAsync(
        IGenericEntityService dataverse, Guid runId, TimeProvider time, ILogger? logger, CancellationToken cancellationToken)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var query = new QueryExpression(DurableRunRowStore<IDurableRunState>.RunEntity) { ColumnSet = new ColumnSet(Columns), TopCount = 1 };
            query.Criteria.AddCondition(DurableRunRowStore<IDurableRunState>.RunEntity + "id", ConditionOperator.Equal, runId);
            var read = dataverse.RetrieveMultipleAsync(query, bound.Token);
            var rows = await read.WaitAsync(ReadBudget, time, cancellationToken).ConfigureAwait(false);
            return From(rows?.Entities?.FirstOrDefault(), runId);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            await bound.CancelAsync().ConfigureAwait(false);
            logger?.LogWarning(
                "Durable run row read failed; the run reads as its record says - Outcome: {Outcome}, RunId: {RunId}, ErrorType: {ErrorType}",
                ReadFailedOutcome, runId, ex.GetType().Name);
            return null;
        }
    }

    private static DurableRunLiveness? From(Entity? row, Guid runId)
    {
        if (row is null
            || row.Id != runId
            || row.GetAttributeValue<OptionSetValue>(DurableRunRowStore<IDurableRunState>.RunJobType)?.Value
                != DurableRunRowStore<IDurableRunState>.DurableRunJobType
            || row.GetAttributeValue<OptionSetValue>(DurableRunRowStore<IDurableRunState>.RunStatus)?.Value is not { } status)
        {
            return null;
        }

        DateTimeOffset? completedAt = row.GetAttributeValue<DateTime?>(DurableRunRowStore<IDurableRunState>.RunCompleted) is { } completed
            ? new DateTimeOffset(DateTime.SpecifyKind(completed, DateTimeKind.Utc))
            : null;
        return (ProcessingJobStatus)status switch
        {
            ProcessingJobStatus.Pending or ProcessingJobStatus.InProgress => new DurableRunLiveness(PlaybookRunState.Running, null, null),
            ProcessingJobStatus.Completed => new DurableRunLiveness(PlaybookRunState.Completed, completedAt, null),
            ProcessingJobStatus.Cancelled => new DurableRunLiveness(PlaybookRunState.Cancelled, completedAt, null),
            ProcessingJobStatus.Failed => new DurableRunLiveness(
                PlaybookRunState.Failed, completedAt, CodeOf(row.GetAttributeValue<string>(DurableRunRowStore<IDurableRunState>.RunErrorCode))),
            _ => null,
        };
    }

    private static string CodeOf(string? code) =>
        PlaybookFailureCategories.FromCode(code) == PlaybookFailureCategories.Unknown ? PlaybookRunReasonCodes.Failed : code!.Trim();
}
