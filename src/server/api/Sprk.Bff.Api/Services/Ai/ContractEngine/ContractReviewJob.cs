using System.Text.Json;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// The payload of a general contract review's one follow-up job (<see cref="ContractReviewJob.JobType"/>): the three ids of the
/// <c>review-segment</c> (or, for a redline summary, <c>markup</c>) dispatch whose completion it continues, never content (ADR-015). The same closed set as an engine dispatch's.
/// </summary>
internal sealed record ContractReviewJobPayload(Guid RunId, string Operation, int DispatchAttempt);

/// <summary>
/// The names and the payload of the one follow-up job a general contract review sends when its <c>review-segment</c> dispatch completes
/// (specialist-legal-agents-contracts-r2 task 020; owner decision 2026-12-09, intake-r1 and consolidation-r1 conditions in
/// <c>notes/decisions.md</c>): the position plan, the outcome rows and the run's end run in <see cref="ContractReviewJobHandler"/> (an
/// <see cref="Sprk.Bff.Api.Services.Jobs.IJobHandler"/>, ADR-004), not on intake's engine-completion processor. Task 021's redline summary uses the SAME job type,
/// sender, handler and marker: its run's <c>markup</c> dispatch is the second of the closed pair of operations a follow-up job continues
/// (<see cref="ContinuationOperations"/>), and the handler dispatches on it. There is no second job type.
/// </summary>
/// <remarks>
/// <para><b>Names only, no behaviour that sends.</b> This type holds the job type, the idempotency key, the marker's row name and the payload
/// reader. The job is built and sent only by <see cref="ContractReviewJobSender"/>, which the completion handler calls; the job's own handler
/// reaches this type to read its payload and can therefore never build a job (<c>ContractReviewJobNeverSendsGuardTests</c>).</para>
/// <para><b>One job per run, by the marker; the key does not dedupe.</b> The idempotency key is <c>contract-review-{runId}</c>
/// (<see cref="IdempotencyKey"/>) and the Service Bus message id is that key, but duplicate detection is off on the queue and the processor
/// does not check the key, so it names the job and nothing more. The completion records a marker AFTER the send
/// (<see cref="MarkerOperation"/>): a redelivery that finds the dispatch's end recorded but no marker sends again (the same key), one that
/// finds the marker sends nothing. A crash between the send and the marker, or two concurrent completion deliveries, can therefore send a
/// second job; the continuation is idempotent (one outcome row per topic, the end written once, conditional on Running), and only the model
/// call may repeat (known limit, <c>notes/decisions.md</c> 2026-12-09). The marker is a
/// <c>sprk_playbooknoderun</c> row named like an engine row (<c>engine:review-continued@1</c>, created by the store's engine-row path with an id
/// derived from the run), so the one exclusion rule hides it from every stored-run read; it needs no new column.</para>
/// </remarks>
public static class ContractReviewJob
{
    /// <summary>
    /// BFF to its own jobs queue (<c>sdap-jobs</c>), handled by <see cref="ContractReviewJobHandler"/>. A Service Bus job type string only: it is
    /// not a <c>sprk_processingjob</c> JobType choice value (contract runs live on <c>sprk_playbookrun</c>).
    /// </summary>
    public const string JobType = "ContractReview";

    /// <summary>The "operation" token of the marker row's name (<see cref="Sprk.Bff.Api.Services.Ai.PlaybookRuns.EngineNodeRunName.Build"/>): the continuation job was sent.</summary>
    public const string MarkerOperation = "review-continued";

    /// <summary>The marker row's attempt: one job per run, so always 1 (the review has one <c>review-segment</c> dispatch).</summary>
    public const int MarkerAttempt = 1;

    /// <summary>
    /// The closed pair of engine operations a follow-up job continues: <c>review-segment</c> (a general contract review's position plan) and <c>markup</c> (a redline
    /// summary). Any other operation is refused by the payload reader and the sender.
    /// </summary>
    public static readonly IReadOnlyList<string> ContinuationOperations = [ContractEngineOperations.ReviewSegment, ContractEngineOperations.Markup];

    /// <summary>True for one of <see cref="ContinuationOperations"/>.</summary>
    public static bool IsContinuationOperation(string? operation) =>
        operation is not null && ContinuationOperations.Contains(operation, StringComparer.Ordinal);

    /// <summary>The job's idempotency key and Service Bus message id: one per run.</summary>
    public static string IdempotencyKey(Guid runId) => $"contract-review-{runId:D}";

    /// <summary>
    /// Reads the payload: the dispatch the job continues. <see langword="null"/> when it is missing, not an object, not valid JSON, not a valid
    /// dispatch id, or not a dispatch of one of <see cref="ContinuationOperations"/> (the only operations a review continues from). The message is untrusted: nothing else is read.
    /// </summary>
    internal static IntakeEngineDispatchId? ParsePayload(JsonDocument? payload)
    {
        if (payload is null || payload.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            var parsed = payload.RootElement.Deserialize<ContractReviewJobPayload>(IntakeEngineJson.Options);
            if (parsed is null || parsed.Operation is null)
            {
                return null;
            }

            var id = new IntakeEngineDispatchId(parsed.RunId, parsed.Operation, parsed.DispatchAttempt);
            return id.IsValid && IsContinuationOperation(id.Operation) ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
