using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;

namespace Sprk.Onboarding.Job.Tests.Mapping.CodeLists;

/// <summary>
/// Column metadata and reference rows in memory, read as Dataverse reads them: an <c>in</c> compares text without regard to case, and a
/// long answer comes in pages. Every write is recorded and fails.
/// </summary>
internal sealed class ReadOnlyDataverse : IGenericEntityService
{
    private readonly Dictionary<string, Dictionary<string, ColumnMetadata>> _columns = new(StringComparer.Ordinal);
    private readonly List<Entity> _rows = [];

    public List<string> Writes { get; } = [];

    public List<string> MetadataReads { get; } = [];

    /// <summary>The queries, one entry for each page asked for.</summary>
    public List<(string Table, string Column, string[] Values, int Page)> Queries { get; } = [];

    public int RowsPerPage { get; set; } = 5000;

    /// <summary>Takes the reads over, for a test whose queries are of another shape; writes stay recorded and failing.</summary>
    public Func<QueryExpression, EntityCollection>? Reads { get; set; }

    /// <summary>Answers the read of one record; without it such a read fails.</summary>
    public Func<string, Guid, Entity>? Retrieves { get; set; }

    /// <summary>Answers the three questions about privileges; without them such a question fails.</summary>
    public Func<string, IReadOnlyList<TablePrivilege>>? TablePrivileges { get; set; }

    public Func<Guid, IReadOnlyList<HeldPrivilege>>? RolePrivileges { get; set; }

    public Func<Guid, IReadOnlyCollection<string>, IReadOnlyList<HeldPrivilege>>? UserPrivileges { get; set; }

    /// <summary>Answers the question for a table's audit setting; without it the question fails.</summary>
    public Func<string, TableAuditMetadata>? TableAudit { get; set; }

    public Task<TableAuditMetadata> GetTableAuditMetadataAsync(string entityLogicalName, CancellationToken ct = default) =>
        TableAudit is null ? throw new NotSupportedException() : Task.FromResult(TableAudit(entityLogicalName));

    public Task<IReadOnlyList<TablePrivilege>> GetTablePrivilegesAsync(string entityLogicalName, CancellationToken ct = default) =>
        TablePrivileges is null ? throw new NotSupportedException() : Task.FromResult(TablePrivileges(entityLogicalName));

    public Task<IReadOnlyList<HeldPrivilege>> GetRolePrivilegesAsync(Guid roleId, CancellationToken ct = default) =>
        RolePrivileges is null ? throw new NotSupportedException() : Task.FromResult(RolePrivileges(roleId));

    public Task<IReadOnlyList<HeldPrivilege>> GetHeldPrivilegesAsync(Guid userId, IReadOnlyCollection<string> names, CancellationToken ct = default) =>
        UserPrivileges is null ? throw new NotSupportedException() : Task.FromResult(UserPrivileges(userId, names));

    /// <summary>A column of a table; with options it is a choice.</summary>
    public void Column(string table, string column, params int[] options) =>
        Column(table, new ColumnMetadata(column, options.Length > 0 ? "Status" : "String", true, false, null, OptionValues: options.Length > 0 ? options : null));

    /// <summary>A column of a table with every fact the test gives it.</summary>
    public void Column(string table, ColumnMetadata metadata)
    {
        if (!_columns.TryGetValue(table, out var columns))
        {
            _columns[table] = columns = new Dictionary<string, ColumnMetadata>(StringComparer.OrdinalIgnoreCase);
        }

        columns[metadata.LogicalName] = metadata;
    }

    public Guid Row(string table, string column, string value)
    {
        var row = new Entity(table, Guid.NewGuid()) { [column] = value };
        _rows.Add(row);
        return row.Id;
    }

    public Task<IReadOnlyDictionary<string, ColumnMetadata>> GetColumnMetadataAsync(string entityLogicalName, CancellationToken ct = default)
    {
        MetadataReads.Add(entityLogicalName);
        return Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(_columns[entityLogicalName]);
    }

    public Task<EntityCollection> RetrieveMultipleAsync(QueryExpression query, CancellationToken ct = default)
    {
        if (Reads is not null)
        {
            return Task.FromResult(Reads(query));
        }

        var column = query.ColumnSet.Columns.Single();
        var condition = query.Criteria.Conditions.Single();
        if (condition.AttributeName != column || condition.Operator != ConditionOperator.In || query.Criteria.Filters.Count > 0)
        {
            throw new NotSupportedException("Only an 'in' on the match column.");
        }

        var values = condition.Values.Cast<string>().ToArray();
        var page = query.PageInfo.PageNumber;
        if (page > 1 && query.PageInfo.PagingCookie != $"page {page - 1}")
        {
            throw new InvalidOperationException("A further page is asked for with the cookie of the one before.");
        }

        Queries.Add((query.EntityName, column, values, page));
        var found = _rows
            .Where(row => row.LogicalName == query.EntityName && values.Contains(row.GetAttributeValue<string>(column), StringComparer.OrdinalIgnoreCase))
            .ToList();
        var answer = new EntityCollection { MoreRecords = found.Count > page * RowsPerPage, PagingCookie = $"page {page}" };
        answer.Entities.AddRange(found.Skip((page - 1) * RowsPerPage).Take(RowsPerPage));
        return Task.FromResult(answer);
    }

    private InvalidOperationException Write(string what)
    {
        Writes.Add(what);
        return new InvalidOperationException("Stages 1 to 4 write no row (FR-01).");
    }

    public Task<Guid> CreateAsync(Entity entity, CancellationToken ct = default) => throw Write("create");
    public Task<(Guid Id, bool Created)> UpsertAsync(Entity entity, CancellationToken ct = default) => throw Write("upsert");
    public Task UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct = default) => throw Write("update");
    public Task UpdateIfRowVersionMatchesAsync(string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct = default) => throw Write("update");
    public Task BulkUpdateAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken ct = default) => throw Write("update");
    public Task BulkUpdateIfRowVersionsMatchAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates, CancellationToken ct = default) => throw Write("update");
    public Task ExecuteTransactionAsync(IReadOnlyList<OrganizationRequest> requests, CancellationToken ct = default) => throw Write("transaction");
    public Task<BulkMessageResult> CreateMultipleAsync(IReadOnlyList<Entity> targets, bool suppressFlows, CancellationToken ct = default) => throw Write("create");
    public Task<BulkMessageResult> UpsertMultipleAsync(IReadOnlyList<Entity> targets, CancellationToken ct = default) => throw Write("upsert");
    public Task<BulkMessageResult> ExecuteMultipleContinueOnErrorAsync(IReadOnlyList<OrganizationRequest> requests, CancellationToken ct = default) => throw Write("batch");
    public Task DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct = default) => throw Write("delete");
    public Task AssociateAsync(string entityLogicalName, Guid entityId, string relationshipName, IEnumerable<EntityReference> relatedEntities, CancellationToken ct = default) => throw Write("associate");

    public Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default) =>
        Retrieves is null ? throw new NotSupportedException() : Task.FromResult(Retrieves(entityLogicalName, id));
    public Task<Entity> RetrieveByAlternateKeyAsync(string entityLogicalName, KeyAttributeCollection alternateKeyValues, string[]? columns = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<string> GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<LookupNavigationMetadata> GetLookupNavigationAsync(string childEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<string> GetCollectionNavigationAsync(string parentEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<EntityCollection> RetrieveMultipleAsync(FetchExpression fetch, CancellationToken ct = default) => throw new NotSupportedException();
}
