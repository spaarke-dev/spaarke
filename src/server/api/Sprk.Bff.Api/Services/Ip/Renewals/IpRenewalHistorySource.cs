using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Membership;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// The reads behind <see cref="IpRenewalHistory"/>, as the application: the rows of a set of rights, and the kinds of their creators. One place, so
/// the fact source and W3 ask for the same rows with the same columns.
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: the fact source's and W3's own queries, which this replaces, and
/// <see cref="ApplicationUserCheck"/>, whose reading of the row it uses. (2) Extension: <see cref="IpRenewalHistory"/> stays pure, so its reads need a second
/// place, and two callers share them. (3) Cost of doing nothing: two queries that must agree could differ, and the engine would plan from another
/// history than W3 enforces. Static: no registration.</para>
/// </remarks>
internal static class IpRenewalHistorySource
{
    private const int InChunk = 200;

    /// <summary>The rows' entity set, for the question whether a person holds Read on one of them.</summary>
    internal const string EntitySet = "sprk_iprenewals";

    /// <summary>The right to read the table, as Dataverse spells it (it compares the case).</summary>
    internal const string ReadPrivilege = "prvRead" + IpRenewalPeriodWriter.Table;

    /// <summary>The code of the Warning that names the ignored rows of a judged right for which <c>createdonbehalfby</c> is an application, or a
    /// user that is not known (<see cref="IpRenewalRowKind.PersonWithApplication"/>).</summary>
    internal const string PersonRowsWithApplicationCode = "ip_renewal.person_rows_with_application";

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
    /// The one row at <paramref name="rowId"/>, with the columns the judge needs and <paramref name="columns"/>; null when a completed read finds
    /// none. No answer at all throws: it is not "no row". W5 and the engine's read of one period's row ask here, so each has what
    /// <see cref="IpRenewalHistory.CountedPeriod"/> judges.
    /// </summary>
    internal static async Task<Entity?> ReadRowAsync(
        IGenericEntityService entities, Guid rowId, IReadOnlyList<string> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(columns);
        var query = new QueryExpression(IpRenewalPeriodWriter.Table) { ColumnSet = new ColumnSet([.. Columns.Union(columns)]), TopCount = 1 };
        query.Criteria.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.Equal, rowId);
        var answer = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The renewal row was not answered.");
        return answer.Entities.FirstOrDefault();
    }

    /// <summary>
    /// The rows at <paramref name="rowIds"/>, as <see cref="ReadRowAsync"/> reads one: a row that is not there is left out of a completed read. ONE query, and
    /// none for no id. No answer, or a partial one, throws.
    /// </summary>
    internal static async Task<IReadOnlyList<Entity>> ReadRowsAtAsync(
        IGenericEntityService entities, IReadOnlyCollection<Guid> rowIds, IReadOnlyList<string> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(rowIds);
        ArgumentNullException.ThrowIfNull(columns);
        if (rowIds.Count == 0)
            return [];
        var query = new QueryExpression(IpRenewalPeriodWriter.Table) { ColumnSet = new ColumnSet([.. Columns.Union(columns)]) };
        var either = new FilterExpression(LogicalOperator.Or);
        foreach (var chunk in rowIds.Chunk(InChunk))
            either.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.In, chunk.Cast<object>().ToArray());
        query.Criteria.AddFilter(either);

        var answer = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The renewal rows were not answered.");
        return answer.MoreRecords ? throw new InvalidOperationException("The renewal rows did not fit in one page.") : answer.Entities;
    }

    /// <summary>The right that the row at <paramref name="rowId"/> names, and nothing else of the row: what an access check needs before a caller may hear anything of
    /// it. Null when there is no such row. No answer throws.</summary>
    internal static async Task<Guid?> ReadRightOfAsync(IGenericEntityService entities, Guid rowId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var query = new QueryExpression(IpRenewalPeriodWriter.Table) { ColumnSet = new ColumnSet(IpRenewalPeriodWriter.RightColumn), TopCount = 1 };
        query.Criteria.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.Equal, rowId);
        var answer = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The renewal row was not answered.");
        return answer.Entities.FirstOrDefault()?.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.RightColumn)?.Id;
    }

    /// <summary>
    /// Whether <paramref name="person"/> may read every one of <paramref name="columns"/>: each that the table's metadata does not say is open has to be granted
    /// by a field security profile, the person's own or a team's, or the person is a System Administrator. No answer throws: it is not "no".
    /// </summary>
    internal static async Task<bool> MayReadColumnsAsync(
        IGenericEntityService entities, Guid person, IReadOnlyCollection<string> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(columns);
        var metadata = await entities.GetColumnMetadataAsync(IpRenewalPeriodWriter.Table, ct).ConfigureAwait(false);
        if (metadata is not { Count: > 0 })
            throw new InvalidOperationException("The columns of the renewal rows were not answered.");
        var secured = columns.Where(c => metadata.GetValueOrDefault(c)?.IsSecured != false).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var permissions = new SdkColumnReadPermissionSource(entities);
        foreach (var throughTeam in new[] { false, true })
        {
            if (secured.Count > 0)
                secured.ExceptWith(await permissions.ColumnsGrantingReadAsync(person, IpRenewalPeriodWriter.Table, [.. secured], throughTeam, ct).ConfigureAwait(false));
        }

        return secured.Count == 0 || await permissions.HoldsSystemAdministratorAsync(person, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The kind of every creator of <paramref name="rows"/> that is not <paramref name="me"/>, and of every on-behalf-of user of a person's row:
    /// each user read once, none when every row is this application's. A completed read that finds no such user is an answer
    /// (<see cref="IpRenewalCreatorKind.NotKnown"/>). A creator's read that fails throws, and nothing is kept between calls, so the retry asks
    /// again; an on-behalf-of user's is <see cref="IpRenewalCreatorKind.NotKnown"/> too, because a person's row is ignored whoever that user is.
    /// A cancellation the caller asked for ends the call in both. A fault itself is not logged: this module logs ids and codes only (ADR-015).
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, IpRenewalCreatorKind>> CreatorKindsAsync<T>(
        IGenericEntityService entities, IReadOnlyCollection<T> rows, Guid me, ILogger logger, CancellationToken ct)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(rows);
        var kinds = new Dictionary<Guid, IpRenewalCreatorKind>();
        List<Guid> NotRead(IEnumerable<Guid?> users) => users.OfType<Guid>().Where(u => u != me && !kinds.ContainsKey(u)).Distinct().ToList();

        foreach (var creator in NotRead(rows.Select(r => r.CreatedBy)))
        {
            try
            {
                kinds[creator] = await UserKindAsync(entities, creator, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning("[IP-RENEWAL] renewal row's creator not read | UserId: {UserId}", creator);
                throw new InvalidOperationException("The kind of a renewal row's creator could not be read; the renewal history cannot be judged.");
            }
        }

        var onBehalfOf = NotRead(rows.Where(r => r.CreatedBy is { } c && kinds.GetValueOrDefault(c, IpRenewalCreatorKind.Application) == IpRenewalCreatorKind.Person)
            .Select(r => r.CreatedOnBehalfBy));
        foreach (var user in onBehalfOf)
        {
            try
            {
                kinds[user] = await UserKindAsync(entities, user, ct).ConfigureAwait(false);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                kinds[user] = IpRenewalCreatorKind.NotKnown;
            }
        }

        return kinds;
    }

    /// <summary>What a user is, from a completed read; not found is <see cref="IpRenewalCreatorKind.NotKnown"/>. Any other fault is thrown.</summary>
    private static async Task<IpRenewalCreatorKind> UserKindAsync(IGenericEntityService entities, Guid user, CancellationToken ct)
    {
        try
        {
            var row = await entities.RetrieveAsync("systemuser", user, [ApplicationUserCheck.ApplicationIdAttribute], ct).ConfigureAwait(false);
            return row is null ? IpRenewalCreatorKind.NotKnown
                : ApplicationUserCheck.IsApplicationUser(row) ? IpRenewalCreatorKind.Application
                : IpRenewalCreatorKind.Person;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return IpRenewalCreatorKind.NotKnown;
        }
    }

    /// <summary>The one Warning of a right whose history is unreadable: the right's id, the row ids and why. Ids and codes only (ADR-015).</summary>
    internal static void LogUnreadable<T>(ILogger logger, Guid rightId, IpRenewalJudgedHistory<T>.Unreadable history)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(history);
        logger.LogWarning("[IP-RENEWAL] history unreadable | RightId: {RightId} | Code: {Code} | Rows: {Rows}",
            rightId, IpRenewalPeriodRules.HistoryUnreadableCode, string.Join(", ", history.Rows.Select(r => $"{r.RowId:D}={r.Reason}")));
    }

    /// <summary>The one Warning of a judged right that has rows a person created with an application, or a user that is not known, in
    /// <c>createdonbehalfby</c>, whether or not its history can be read: each row's id and which of the two; nothing when it has none. They stay ignored: the judgement does not
    /// change. Ids and codes only (ADR-015).</summary>
    internal static void LogPersonRowsWithApplication<T>(ILogger logger, Guid rightId, IpRenewalJudgedHistory<T> history)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(history);
        if (history.PersonRowsWithApplication.Count == 0)
            return;
        logger.LogWarning("[IP-RENEWAL] rows of a person with an application | RightId: {RightId} | Code: {Code} | Rows: {Rows}",
            rightId, PersonRowsWithApplicationCode, string.Join(", ", history.PersonRowsWithApplication.Select(r => $"{r.RowId:D}={r.DelegateKind}")));
    }
}
