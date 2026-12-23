using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Membership;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// The reads behind <see cref="IpRenewalHistory"/>, as the application: the rows of a set of rights, and the kinds of their creators. One place, so
/// the fact source and W3 ask for the same rows with the same columns.
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: the fact source's and W3's own queries, which this replaces, and
/// <see cref="ApplicationUserCheck"/>, which it calls. (2) Extension: <see cref="IpRenewalHistory"/> stays pure, so its reads need a second
/// place, and two callers share them. (3) Cost of doing nothing: two queries that must agree could differ, and the engine would plan from another
/// history than W3 enforces. Static: no registration.</para>
/// </remarks>
internal static class IpRenewalHistorySource
{
    private const int InChunk = 200;

    /// <summary>The columns the judge needs, in every reader's list (<c>IpRenewalHistoryReadersTests</c>). A reader adds its own.</summary>
    internal static readonly IReadOnlyList<string> Columns =
    [
        IpRenewalPeriodWriter.RightColumn, IpRenewalPeriodWriter.DesignItemColumn, IpRenewalPeriodWriter.PeriodColumn,
        IpRenewalPeriodWriter.PeriodsCoveredColumn, IpRenewalPeriodWriter.OutcomeColumn, IpRenewalPeriodWriter.CreatedByColumn,
        IpRenewalPeriodWriter.CreatedOnBehalfByColumn,
    ];

    /// <summary>
    /// Every row whose stored right is one of <paramref name="rightIds"/>, and every row at a computed right-level id of one of them, whatever
    /// right it names now: a moved row is found from its own right too. ONE query, so each row comes once, in one version, from one pass. A
    /// partial answer (more records than one page) throws: it is not the history.
    /// </summary>
    /// <remarks><b>Limit.</b> A design item's row moved off its right is found only from the right it names now: its id includes the design item.
    /// No writer makes such rows; the one that first does adds those ids here.</remarks>
    internal static async Task<IReadOnlyList<Entity>> ReadRowsAsync(
        IGenericEntityService entities, IReadOnlyCollection<Guid> rightIds, IReadOnlyList<string> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(rightIds);
        ArgumentNullException.ThrowIfNull(columns);
        var query = new QueryExpression(IpRenewalPeriodWriter.Table) { ColumnSet = new ColumnSet([.. columns]) };
        var either = new FilterExpression(LogicalOperator.Or);
        either.AddCondition(IpRenewalPeriodWriter.RightColumn, ConditionOperator.In, rightIds.Cast<object>().ToArray());
        foreach (var chunk in rightIds.SelectMany(r => IpRenewalPeriodRules.PeriodsById(r, designItemId: null).Keys).Chunk(InChunk))
            either.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.In, chunk.Cast<object>().ToArray());
        query.Criteria.AddFilter(either);

        var answer = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The renewal rows were not answered.");
        return answer.MoreRecords
            ? throw new InvalidOperationException("The renewal rows did not fit in one page; the renewal history cannot be judged.")
            : answer.Entities;
    }

    /// <summary>
    /// The kind of every creator of <paramref name="rows"/> that is not <paramref name="me"/>, and of every on-behalf-of user of a person's row:
    /// each user read once, none when every row is this application's. A kind that cannot be read throws, and nothing is kept between calls, so
    /// the retry asks again. The check is given no logger: it logs the fault itself, and this module logs ids and codes only (ADR-015).
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, IpRenewalCreatorKind>> CreatorKindsAsync<T>(
        IGenericEntityService entities, IReadOnlyCollection<T> rows, Guid me, ILogger logger, CancellationToken ct)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(rows);
        var kinds = new Dictionary<Guid, IpRenewalCreatorKind>();
        async Task AddAsync(IEnumerable<Guid?> users)
        {
            foreach (var user in users.OfType<Guid>().Where(u => u != me).Distinct().Where(u => !kinds.ContainsKey(u)).ToList())
            {
                if (await ApplicationUserCheck.IsApplicationUserAsync(entities, user, NullLogger.Instance, ct).ConfigureAwait(false) is not { } isApplication)
                {
                    logger.LogWarning("[IP-RENEWAL] renewal row's creator not read | UserId: {UserId}", user);
                    throw new InvalidOperationException("The kind of a renewal row's creator could not be read; the renewal history cannot be judged.");
                }

                kinds[user] = isApplication ? IpRenewalCreatorKind.Application : IpRenewalCreatorKind.Person;
            }
        }

        await AddAsync(rows.Select(r => r.CreatedBy)).ConfigureAwait(false);
        await AddAsync(rows.Where(r => r.CreatedBy is { } c && kinds.GetValueOrDefault(c, IpRenewalCreatorKind.Application) == IpRenewalCreatorKind.Person)
            .Select(r => r.CreatedOnBehalfBy)).ConfigureAwait(false);
        return kinds;
    }

    /// <summary>The one Warning of a right whose history is unreadable: the right's id, the row ids and why. Ids and codes only (ADR-015).</summary>
    internal static void LogUnreadable<T>(ILogger logger, Guid rightId, IpRenewalJudgedHistory<T>.Unreadable history)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(history);
        logger.LogWarning("[IP-RENEWAL] history unreadable | RightId: {RightId} | Code: {Code} | Rows: {Rows}",
            rightId, IpRenewalPeriodRules.HistoryUnreadableCode, string.Join(", ", history.Rows.Select(r => $"{r.RowId:D}={r.Reason}")));
    }
}
