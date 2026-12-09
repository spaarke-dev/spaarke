using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;

namespace Sprk.Bff.Api.Services.Finance;

/// <summary>
/// The one best-effort producer of the follow-ups every committed invoice change owes (ebilling-r1 task 203, owner 2026-12-09): the invoice's
/// re-index (<see cref="InvoiceIndexingJobHandler"/>, task 152) and the recalculation of its matter's and project's finance roll-up
/// (<see cref="InvoiceParentRollupJobHandler"/>). Shared by every service that changes what the index document or the counted spend holds
/// (the lifecycle move, a line decision, an adjustment, a correction's follow-through, an override, the submission commit).
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b>
/// <i>Existing:</i> nine call sites already queued the re-index through <c>InvoiceIndexingJobHandler.TryEnqueueAsync</c>, which this replaces.
/// <i>Extension:</i> that helper was extended and moved here rather than duplicated per job type: a second producer beside it would have to be
/// called at the same nine places and could drift (one change queued for the index but not the roll-up); one helper keeps "every change that
/// re-indexes also rolls up" true by construction.
/// <i>Cost of doing nothing:</i> without the roll-up job the matter's and project's Financials stay stale after an approve, export, payment,
/// rejection or adjustment until a manual Refresh.</para>
/// <para>The change is already committed when this runs, so a missing submitter (a test seam) does nothing and a failed enqueue is logged (ids
/// and the exception type only, ADR-015) and never fails or undoes the change. The two enqueues are independent: a failure of one never stops
/// the other. It ignores the caller's cancellation for the same reason (a caller that cancels now must not leave the index or the roll-up
/// stale). The next change of the invoice catches both up.</para>
/// </remarks>
internal static class InvoiceChangeJobs
{
    /// <summary>
    /// Queues the re-index and the parent roll-up of <paramref name="invoiceId"/> for one <paramref name="change"/>.
    /// </summary>
    /// <param name="jobs">The job submitter; null does nothing.</param>
    /// <param name="logger">The producer's logger.</param>
    /// <param name="invoiceId">The invoice that changed.</param>
    /// <param name="change">Unique per change (see <see cref="InvoiceIndexingJobHandler.BuildJob"/>): never a constant per invoice.</param>
    internal static async Task TryEnqueueAsync(JobSubmissionService? jobs, ILogger logger, Guid invoiceId, string change)
    {
        if (jobs is null)
        {
            return;
        }

        try
        {
            await jobs.SubmitJobAsync(InvoiceIndexingJobHandler.BuildJob(invoiceId, change, correlationId: null), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Invoice {InvoiceId}: the re-index could not be queued after change {Change} ({ExceptionType}); the index catches up at the next change",
                invoiceId, change, ex.GetType().Name);
        }

        try
        {
            await jobs.SubmitJobAsync(InvoiceParentRollupJobHandler.BuildJob(invoiceId, change, correlationId: null), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Invoice {InvoiceId}: the finance roll-up could not be queued after change {Change} ({ExceptionType}); the figures catch up at the next change or a manual Refresh",
                invoiceId, change, ex.GetType().Name);
        }
    }
}
