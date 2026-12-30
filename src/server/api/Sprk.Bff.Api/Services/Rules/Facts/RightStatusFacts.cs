using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// spaarke-rules-engine-r1 task 408: the facts that are read from a right's status columns, and whether a person may read those columns. What a person
/// is shown of a plan follows their rights on them; the rules read the facts either way, so the plan and its hash are the same for everyone.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IpRenewalHistorySource"/> answers for any table and columns, and knows
/// no fact; <see cref="Execution.Outcomes.Fields.FieldAllowList"/> names the fields a rule may write. (2) Extension: neither can hold the list, the first
/// is the IP module's and the second is about writes. (3) Cost of doing nothing: each place that explains a plan keeps its
/// own list and its own question, and they drift apart.
/// </remarks>
internal static class RightStatusFacts
{
    /// <summary>The field-secured status columns of a right (<c>IpRenewalExpectedSecuredColumns.psd1</c>, <c>IpRightStatus</c>).</summary>
    internal static readonly string[] Columns = [IpStatusRules.LifecycleColumn, IpClassificationRules.StageColumn, IpStatusRules.ClosedReasonColumn];

    /// <summary>
    /// Every fact whose value is read from one of <see cref="Columns"/>, of the right itself or of its parent: the rights are per table, so one answer
    /// covers both. None is a date. <c>RightStatusFactsTests</c> derives the list from the fact document and fails when it differs.
    /// </summary>
    internal static readonly IReadOnlySet<string> Names = new HashSet<string>(StringComparer.Ordinal)
    {
        "asset.status.lifecycle",
        "asset.status.stageCode",
        "asset.status.closedReasonCode",
        "asset.status.closedReasonContinued",
        "asset.status.st27State",
        "asset.parent.lifecycle",
        "asset.parent.stageCode",
    };

    /// <summary>Whether <paramref name="person"/> may read every one of <see cref="Columns"/>; null when that is not answered, which is never "yes".</summary>
    /// <param name="entities">The Dataverse reads.</param>
    /// <param name="person">Their <c>systemuser</c>.</param>
    /// <param name="rightId">The right whose facts are shown, for the log only.</param>
    /// <param name="logger">The caller's log. Ids and exception type names only (ADR-015).</param>
    /// <param name="ct">The cancellation token.</param>
    internal static async Task<bool?> MayReadAsync(IGenericEntityService entities, Guid person, Guid rightId, ILogger logger, CancellationToken ct)
    {
        try
        {
            return await IpRenewalHistorySource.MayReadColumnsAsync(entities, person, IpFamilyInvariant.RightTable, Columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("[RULES-STATUS] right {RightId}: no answer about its status columns ({ExceptionType}).", rightId, ex.GetType().Name);
            return null;
        }
    }
}
