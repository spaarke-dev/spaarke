using System.Data;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;

namespace Sprk.Onboarding.Job.Tests.Stages;

/// <summary>
/// Batches and stage runs in memory, as Dataverse treats them: a read gives the asked columns only and leaves out a secured one this
/// identity may not read, a date keeps whole seconds, and an update counts only on the row version it names. A write of a person column
/// fails the test that makes it. The identity holds the System Administrator role, which must never be taken as proof.
/// </summary>
internal sealed class OnboardingTables : IGenericEntityService
{
    public const string Batches = "sprk_importbatch";
    public const string Runs = "sprk_processingjob";

    private static readonly Guid Me = Guid.Parse("03100000-0000-4000-8000-00000000000e");
    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = [];

    /// <summary>The batch columns a field security profile lets this identity read.</summary>
    public HashSet<string> Granted { get; } =
        ["sprk_approval", "sprk_approvedmappingversion", "sprk_approvedreporthash", "sprk_triggerpolicyhash", "sprk_approvedfallbackteam"];

    /// <summary>Secured columns this identity may not read: they come back absent, as empty ones do.</summary>
    public HashSet<string> Hidden { get; } = [];

    /// <summary>Every column that was asked for.</summary>
    public HashSet<string> Asked { get; } = [];

    /// <summary>The updates that were sent, applied or not.</summary>
    public List<(string Table, Guid Id, IReadOnlyDictionary<string, object> Fields)> Updates { get; } = [];

    /// <summary>What an update fails with, by its table and fields.</summary>
    public Func<string, IReadOnlyDictionary<string, object>, Exception?>? UpdateFault { get; set; }

    /// <summary>What the question about field permissions fails with.</summary>
    public Exception? PermissionFault { get; set; }

    /// <summary>The name of the one role this identity holds.</summary>
    public string RoleName { get; set; } = "Spaarke Onboarding Migration";

    /// <summary>What a read of the identity's roles fails with.</summary>
    public Exception? RolesFault { get; set; }

    /// <summary>The tables of which a row may be updated.</summary>
    public HashSet<string> Writable { get; } = [Batches, Runs];

    /// <summary>The columns and rows of the tables that are neither batch nor run; without it a read of them fails.</summary>
    public ReadOnlyDataverse? Reference { get; set; }

    public Entity this[string table, Guid id] => _rows[(table, id)];

    public bool Holds(string table, Guid id) => _rows.ContainsKey((table, id));

    public void Add(Entity row)
    {
        row.RowVersion = "1";
        _rows.Add((row.LogicalName, row.Id), row);
    }

    /// <summary>Another writer changes a row: its version moves on. A null value empties the column.</summary>
    public void Change(string table, Guid id, params (string Column, object? Value)[] fields)
    {
        var row = _rows[(table, id)];
        foreach (var (column, value) in fields)
        {
            row[column] = value is DateTime time ? time.AddTicks(-(time.Ticks % TimeSpan.TicksPerSecond)) : value;
        }

        row.RowVersion = (int.Parse(row.RowVersion!) + 1).ToString();
    }

    public Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Asked.UnionWith(columns);
        if (!_rows.TryGetValue((entityLogicalName, id), out var stored))
        {
            throw new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969, Message = "does not exist" }, new FaultReason("does not exist"));
        }

        var row = new Entity(entityLogicalName, id) { RowVersion = stored.RowVersion };
        foreach (var column in columns.Where(column => !Hidden.Contains(column) && stored.GetAttributeValue<object>(column) is not null))
        {
            row[column] = stored[column];
        }

        return Task.FromResult(row);
    }

    public Task UpdateIfRowVersionMatchesAsync(string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!Writable.Contains(entityLogicalName))
        {
            throw NoOtherWrite();
        }

        Updates.Add((entityLogicalName, id, fields));
        if (fields.Any(field => field.Key.EndsWith("by", StringComparison.Ordinal) || field.Key.EndsWith("person", StringComparison.Ordinal) || field.Value is EntityReference))
        {
            throw new InvalidOperationException("The job writes no person column and no lookup.");
        }

        if (UpdateFault?.Invoke(entityLogicalName, fields) is { } fault)
        {
            throw fault;
        }

        if (_rows[(entityLogicalName, id)].RowVersion != rowVersion)
        {
            throw new DBConcurrencyException("row changed");
        }

        Change(entityLogicalName, id, [.. fields.Select(field => (field.Key, (object?)field.Value))]);
        return Task.CompletedTask;
    }

    public Task<EntityCollection> RetrieveMultipleAsync(QueryExpression query, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var found = new EntityCollection();
        if (query.EntityName is "systemuser" or "role")
        {
            found.Entities.Add(new Entity(query.EntityName, Me) { ["name"] = RoleName });
        }
        else if (query.EntityName == "systemuserroles")
        {
            found.Entities.Add(RolesFault is null ? new Entity(query.EntityName, Guid.NewGuid()) { ["roleid"] = Me } : throw RolesFault);
        }
        else if (query.EntityName == "teammembership")
        {
            // No team: the role comes to the user itself.
        }
        else if (query.EntityName == "fieldpermission")
        {
            if (PermissionFault is not null)
            {
                throw PermissionFault;
            }

            var asked = query.Criteria.Conditions.Single(condition => condition.AttributeName == "attributelogicalname").Values.Cast<string>();
            var own = query.LinkEntities.Any(link => link.LinkToEntityName == "systemuserprofiles");
            found.Entities.AddRange(asked.Where(column => own && Granted.Contains(column))
                .Select(column => new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = Batches, ["attributelogicalname"] = column }));
        }
        else if (query.EntityName == Runs)
        {
            found.Entities.AddRange(_rows.Values.Where(row => row.LogicalName == Runs && query.Criteria.Conditions.All(condition => Meets(row, condition))));
        }
        else
        {
            return Reference?.RetrieveMultipleAsync(query, ct) ?? throw new NotSupportedException(query.EntityName);
        }

        return Task.FromResult(found);
    }

    public Task<IReadOnlyDictionary<string, ColumnMetadata>> GetColumnMetadataAsync(string entityLogicalName, CancellationToken ct = default) =>
        Reference?.GetColumnMetadataAsync(entityLogicalName, ct) ?? throw new NotSupportedException(entityLogicalName);

    private static bool Meets(Entity row, ConditionExpression condition) =>
        condition.Operator != ConditionOperator.Equal ? throw new NotSupportedException(condition.Operator.ToString())
            : condition.Values.Single().Equals(row.GetAttributeValue<object>(condition.AttributeName) switch
            {
                EntityReference lookup => lookup.Id,
                OptionSetValue option => option.Value,
                var value => value,
            });

    private static InvalidOperationException NoOtherWrite() => new("The stages send no other write.");

    public Task<Guid> CreateAsync(Entity entity, CancellationToken ct = default) => throw NoOtherWrite();
    public Task<(Guid Id, bool Created)> UpsertAsync(Entity entity, CancellationToken ct = default) => throw NoOtherWrite();
    public Task UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct = default) => throw NoOtherWrite();
    public Task BulkUpdateAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken ct = default) => throw NoOtherWrite();
    public Task DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct = default) => throw NoOtherWrite();
    public Task AssociateAsync(string entityLogicalName, Guid entityId, string relationshipName, IEnumerable<EntityReference> relatedEntities, CancellationToken ct = default) => throw NoOtherWrite();
    public Task<Entity> RetrieveByAlternateKeyAsync(string entityLogicalName, KeyAttributeCollection alternateKeyValues, string[]? columns = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<string> GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<LookupNavigationMetadata> GetLookupNavigationAsync(string childEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<string> GetCollectionNavigationAsync(string parentEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<EntityCollection> RetrieveMultipleAsync(FetchExpression fetch, CancellationToken ct = default) => throw new NotSupportedException();
}
