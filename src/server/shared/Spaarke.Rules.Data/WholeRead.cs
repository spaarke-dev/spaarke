using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Spaarke.Rules.Data;

/// <summary>Every row that a query finds, page after page. An answer that is not whole is <see cref="IpFactsNotReadException"/>, never an empty or a shorter list.</summary>
/// <remarks>
/// <para><b>A fault of the service</b> is not caught: it reaches the caller as it is.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <c>WholeAnswer</c> of <c>Sprk.Onboarding.Job</c>, which this library may not reference.
/// Extension: that class lives in a job. Cost of doing nothing: a page that was cut off would look like "no more rows".</para>
/// </remarks>
internal static class WholeRead
{
    /// <summary>The rows asked for in one page.</summary>
    internal const int PageSize = 5000;

    /// <summary>The most pages one query is followed for. More than this is not read.</summary>
    internal const int MaxPages = 200;

    /// <summary>The ids in one condition.</summary>
    internal const int IdsPerQuery = 200;

    /// <summary>All rows of <paramref name="query"/>, each once. The query's pages are set here; one with a top is refused, because its answer is cut off on purpose.</summary>
    /// <exception cref="IpFactsNotReadException">No answer, a page that breaks off, or more than <see cref="MaxPages"/> pages.</exception>
    internal static async Task<IReadOnlyList<Entity>> RowsAsync(IGenericEntityService entities, QueryExpression query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(query);
        if (query.TopCount is not null)
            throw new ArgumentException("A query with a top does not give every row.", nameof(query));

        var rows = new List<Entity>();
        var ids = new HashSet<Guid>();
        var cookies = new HashSet<string>(StringComparer.Ordinal);
        string? cookie = null;
        for (var number = 1; number <= MaxPages; number++)
        {
            query.PageInfo = new PagingInfo { PageNumber = number, Count = PageSize, PagingCookie = cookie };
            var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw NotWhole(query, "no answer");

            // A row that was changed between two pages can be in both.
            rows.AddRange(page.Entities.Where(row => ids.Add(row.Id)));
            if (!page.MoreRecords)
                return rows;
            if (page.Entities.Count == 0)
                throw NotWhole(query, "an empty page before the last");
            if (string.IsNullOrEmpty(page.PagingCookie) || !cookies.Add(page.PagingCookie))
                throw NotWhole(query, "no way to the next page");
            cookie = page.PagingCookie;
        }

        throw NotWhole(query, "too many pages");
    }

    /// <summary>The rows of <paramref name="table"/> at <paramref name="ids"/>, by id, with <paramref name="columns"/>. An id without a row is not in the answer: the
    /// caller decides what that means.</summary>
    internal static async Task<IReadOnlyDictionary<Guid, Entity>> ByIdsAsync(
        IGenericEntityService entities, string table, string idColumn, IReadOnlyList<string> columns, IEnumerable<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(ids);
        var found = new Dictionary<Guid, Entity>();
        foreach (var group in ids.Distinct().Chunk(IdsPerQuery))
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet([.. columns]) };
            query.Criteria.AddCondition(idColumn, ConditionOperator.In, group.Cast<object>().ToArray());
            foreach (var row in await RowsAsync(entities, query, ct).ConfigureAwait(false))
                found[row.Id] = row;
        }

        return found;
    }

    /// <summary><paramref name="entities"/> for shared code that sends its own queries: each of them is read to its end here, but one with a top (<see cref="WholeReadService"/>).</summary>
    internal static IGenericEntityService Over(IGenericEntityService entities) => new WholeReadService(entities);

    /// <summary>The failure of <paramref name="query"/>. It names the table only.</summary>
    internal static IpFactsNotReadException NotWhole(QueryExpression query, string why) => new($"The rows of {query.EntityName} were not read to the end: {why}.");
}

/// <summary>Rows that the facts of a page of rights need were not read, or not all of them. It says nothing about a right, and names none: the page is tried again.</summary>
internal sealed class IpFactsNotReadException(string message) : InvalidOperationException(message);

/// <summary>
/// The application's Dataverse service for reads only: a query is read to its end (<see cref="WholeRead.RowsAsync"/>), a record by its id as it is. Every other member throws, the
/// writes and the question "who am I" too.
/// </summary>
/// <remarks>
/// <para><b>A query with a top</b> is sent as it is, because its caller asks for the first rows and not for all of them (<see cref="IpSecureTeam"/> and
/// <see cref="ApplicationDecisionRecord"/> ask for two, to know that it is not one). That caller judges the answer. No answer throws here too, and so do fewer rows than the top
/// when there are more: that is not "the first rows".</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <c>WriteRefusingEntityService</c> of the BFF, which this library may not reference and which does not
/// follow pages. Extension: <c>IpRightParents</c> and <see cref="IpRenewalHistorySource"/> send their own queries and take a service. Cost of doing nothing: a parent on a page that
/// was not fetched would look like a parent that does not exist.</para>
/// </remarks>
internal sealed class WholeReadService(IGenericEntityService entities) : IGenericEntityService
{
    private readonly IGenericEntityService _entities = entities ?? throw new ArgumentNullException(nameof(entities));

    /// <summary>Every row of the query, as one answer; of a query with a top, the answer as it is.</summary>
    /// <exception cref="IpFactsNotReadException">No answer, or one that is not whole.</exception>
    public async Task<EntityCollection> RetrieveMultipleAsync(QueryExpression query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.TopCount is not { } top)
            return new([.. await WholeRead.RowsAsync(_entities, query, ct).ConfigureAwait(false)]);
        var first = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw WholeRead.NotWhole(query, "no answer");
        return first.MoreRecords && first.Entities.Count < top ? throw WholeRead.NotWhole(query, "fewer rows than asked for, and more to come") : first;
    }

    /// <summary>One record by its id.</summary>
    public Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default) =>
        _entities.RetrieveAsync(entityLogicalName, id, columns, ct);

    Task<EntityCollection> IGenericEntityService.RetrieveMultipleAsync(FetchExpression fetch, CancellationToken ct) => throw NotARead();

    Task<Entity> IGenericEntityService.RetrieveByAlternateKeyAsync(
        string entityLogicalName, KeyAttributeCollection alternateKeyValues, string[]? columns, CancellationToken ct) => throw NotARead();

    Task<string> IGenericEntityService.GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct) => throw NotARead();

    Task<LookupNavigationMetadata> IGenericEntityService.GetLookupNavigationAsync(
        string childEntityLogicalName, string relationshipSchemaName, CancellationToken ct) => throw NotARead();

    Task<string> IGenericEntityService.GetCollectionNavigationAsync(string parentEntityLogicalName, string relationshipSchemaName, CancellationToken ct) =>
        throw NotARead();

    Task<Guid> IGenericEntityService.CreateAsync(Entity entity, CancellationToken ct) => throw NotARead();

    Task<(Guid Id, bool Created)> IGenericEntityService.UpsertAsync(Entity entity, CancellationToken ct) => throw NotARead();

    Task IGenericEntityService.UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct) => throw NotARead();

    Task IGenericEntityService.UpdateIfRowVersionMatchesAsync(
        string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct) => throw NotARead();

    Task IGenericEntityService.BulkUpdateAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken ct) =>
        throw NotARead();

    Task IGenericEntityService.DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct) => throw NotARead();

    Task IGenericEntityService.AssociateAsync(
        string entityLogicalName, Guid entityId, string relationshipName, IEnumerable<EntityReference> relatedEntities, CancellationToken ct) => throw NotARead();

    private static NotSupportedException NotARead() => new("This service reads rows, and nothing else.");
}
