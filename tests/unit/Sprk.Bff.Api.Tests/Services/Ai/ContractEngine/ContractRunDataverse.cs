using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The Dataverse seam of the contract engine tests (specialist-legal-agents-contracts-r2 task 014 part B; ADR-038): an in-memory row store
/// for <c>PlaybookRunRecordStore</c> that interprets the store's Equal conditions and models Dataverse's row version
/// (<c>versionnumber</c>, bumped on every write) so <see cref="UpdateIfRowVersionMatchesAsync"/> can lose a race exactly as the real
/// <c>ConcurrencyBehavior.IfRowVersionMatches</c> does. Reads hand out copies, so a version read stays the version read.
/// </summary>
internal sealed class ContractRunDataverse : IGenericEntityService
{
    public const string RunTable = "sprk_playbookrun";
    public const string NodeRunTable = "sprk_playbooknoderun";
    public const string Version = "versionnumber";

    private readonly object _gate = new();
    private readonly Dictionary<(string Entity, Guid Id), Entity> _rows = new();

    /// <summary>Throws from <see cref="CreateAsync"/> for an entity this returns true for (a Dataverse fault on the dispatch row).</summary>
    public Func<Entity, bool>? FailCreateWhen { get; set; }

    /// <summary>Throws from <see cref="UpsertAsync"/> for an entity this returns true for (the run row cannot be written).</summary>
    public Func<Entity, bool>? FailUpsertWhen { get; set; }

    /// <summary>Throws from every query (a read fault).</summary>
    public bool FailReads { get; set; }

    /// <summary>Runs just before a conditional update is checked (outside the lock): lets a test make a concurrent writer win.</summary>
    public Action<string, Guid>? BeforeConditionalUpdate { get; set; }

    /// <summary>Runs at the start of <see cref="CreateAsync"/> (outside the lock): lets a test make a second writer create its row first, so this create meets a duplicate id.</summary>
    public Action<Entity>? BeforeCreate { get; set; }

    public List<Entity> Created { get; } = new();

    public List<QueryExpression> Queries { get; } = new();

    public List<(string Entity, Guid Id, string Version, Dictionary<string, object> Fields)> ConditionalUpdates { get; } = new();

    public List<(string Entity, Guid Id, Dictionary<string, object> Fields)> UnconditionalUpdates { get; } = new();

    public List<string> Events { get; } = new();

    private readonly Dictionary<Guid, Guid> _userOids = new();
    private readonly HashSet<Guid> _disabledUsers = new();

    /// <summary>A Dataverse user (<c>systemuserid</c>) with its Entra object id: the owner join of a review read matches a run's <c>sprk_triggeredby</c> against it.</summary>
    public void AddUser(Guid systemUserId, Guid oid) => _userOids[systemUserId] = oid;

    /// <summary>Marks a user disabled (<c>isdisabled</c>): its runs no longer join (issue #1576).</summary>
    public void DisableUser(Guid systemUserId) => _disabledUsers.Add(systemUserId);

    public Entity Seed(Entity row, long version = 1)
    {
        var copy = Clone(row);
        copy[Version] = version;
        lock (_gate)
        {
            _rows[(copy.LogicalName, copy.Id)] = copy;
        }

        return copy;
    }

    /// <summary>A contract review run row (it carries a review ref) in <paramref name="state"/> (0 Pending, 1 Running, 2 Completed, 3 Failed, 4 Cancelled).</summary>
    public Guid SeedReviewRun(Guid? runId = null, int state = 1, DateTime? modifiedOn = null, DateTime? startedOn = null)
    {
        var id = runId ?? Guid.NewGuid();
        var row = new Entity(RunTable, id)
        {
            ["sprk_status"] = new OptionSetValue(state),
            ["sprk_reviewref"] = "spk-rv-" + id.ToString("N"),
            ["sprk_runkind"] = new OptionSetValue((int)Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunKind.Prompted),
        };
        if (modifiedOn is { } modified)
        {
            row["modifiedon"] = modified;
        }

        if (startedOn is { } started)
        {
            row["sprk_startedon"] = started;
        }

        Seed(row);
        return id;
    }

    /// <summary>A run row with no review ref (not a contract review run).</summary>
    public Guid SeedPlainRun(Guid? runId = null, int state = 1)
    {
        var id = runId ?? Guid.NewGuid();
        Seed(new Entity(RunTable, id) { ["sprk_status"] = new OptionSetValue(state) });
        return id;
    }

    /// <summary>An engine-dispatch node-run row as the store writes it (Running by default).</summary>
    public Guid SeedEngineRow(Guid runId, string name, int status = 1, int sequence = 1, DateTime? startedOn = null)
    {
        var id = Guid.NewGuid();
        Seed(new Entity(NodeRunTable, id)
        {
            ["sprk_name"] = name,
            ["sprk_playbookrunid"] = new EntityReference(RunTable, runId),
            ["sprk_status"] = new OptionSetValue(status),
            ["sprk_sequence"] = sequence,
            ["sprk_startedon"] = startedOn ?? new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
        });
        return id;
    }

    public Entity? Row(string entity, Guid id)
    {
        lock (_gate)
        {
            return _rows.TryGetValue((entity, id), out var row) ? Clone(row) : null;
        }
    }

    public IReadOnlyList<Entity> Rows(string entity)
    {
        lock (_gate)
        {
            return _rows.Values.Where(r => r.LogicalName == entity).Select(Clone).ToList();
        }
    }

    public IReadOnlyList<Entity> NodeRows(Guid runId) =>
        Rows(NodeRunTable).Where(r => r.GetAttributeValue<EntityReference>("sprk_playbookrunid")?.Id == runId).ToList();

    public int StatusOf(string entity, Guid id) => Row(entity, id)!.GetAttributeValue<OptionSetValue>("sprk_status").Value;

    public long VersionOf(string entity, Guid id) => Row(entity, id)!.GetAttributeValue<long>(Version);

    /// <summary>A concurrent writer: changes the row (and so its version) out from under whoever read it.</summary>
    public void ChangeBehindTheBack(string entity, Guid id, Dictionary<string, object> fields)
    {
        lock (_gate)
        {
            Apply(_rows[(entity, id)], fields);
        }
    }

    public Task<Guid> CreateAsync(Entity entity, CancellationToken ct = default)
    {
        BeforeCreate?.Invoke(entity);
        lock (_gate)
        {
            if (FailCreateWhen?.Invoke(entity) == true)
            {
                throw new InvalidOperationException("Dataverse unavailable (test).");
            }

            var id = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
            if (_rows.ContainsKey((entity.LogicalName, id)))
            {
                throw new InvalidOperationException("Cannot insert duplicate key (test).");
            }

            var row = Clone(entity);
            row.Id = id;
            row[Version] = 1L;
            _rows[(entity.LogicalName, id)] = row;
            Created.Add(Clone(entity));
            Events.Add($"create:{entity.LogicalName}");
            return Task.FromResult(id);
        }
    }

    public Task<(Guid Id, bool Created)> UpsertAsync(Entity entity, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (FailUpsertWhen?.Invoke(entity) == true)
            {
                throw new InvalidOperationException("Dataverse unavailable (test).");
            }

            var created = !_rows.TryGetValue((entity.LogicalName, entity.Id), out var row);
            row ??= new Entity(entity.LogicalName, entity.Id) { [Version] = 0L };
            Apply(row, entity.Attributes.ToDictionary(a => a.Key, a => a.Value));
            _rows[(entity.LogicalName, entity.Id)] = row;
            return Task.FromResult((entity.Id, created));
        }
    }

    public Task UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct = default)
    {
        lock (_gate)
        {
            UnconditionalUpdates.Add((entityLogicalName, id, new Dictionary<string, object>(fields)));
            Events.Add($"update:{entityLogicalName}");
            Apply(_rows[(entityLogicalName, id)], fields);
            return Task.CompletedTask;
        }
    }

    public Task UpdateIfRowVersionMatchesAsync(string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct = default)
    {
        BeforeConditionalUpdate?.Invoke(entityLogicalName, id);
        lock (_gate)
        {
            var row = _rows[(entityLogicalName, id)];
            if (row.GetAttributeValue<long>(Version).ToString(System.Globalization.CultureInfo.InvariantCulture) != rowVersion)
            {
                Events.Add($"conflict:{entityLogicalName}");
                throw new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch (test).");
            }

            ConditionalUpdates.Add((entityLogicalName, id, rowVersion, new Dictionary<string, object>(fields)));
            Events.Add($"conditional-update:{entityLogicalName}");
            Apply(row, fields);
            return Task.CompletedTask;
        }
    }

    public Task<EntityCollection> RetrieveMultipleAsync(QueryExpression query, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Queries.Add(query);
            if (FailReads)
            {
                throw new InvalidOperationException("Dataverse unavailable (test).");
            }

            var matches = _rows.Values
                .Where(r => r.LogicalName == query.EntityName)
                .Where(r => query.Criteria.Conditions.All(c => Matches(r, query.EntityName, c)) && JoinsStarter(r, query))
                .Select(r => Project(r, query))
                .ToList();
            if (query.TopCount is { } top)
            {
                matches = matches.Take(top).ToList();
            }

            return Task.FromResult(new EntityCollection(matches));
        }
    }

    /// <summary>A copy of the row with ONLY the requested columns (and its id), as Dataverse returns it: production code that reads a column it did not ask for gets nothing, and a test fails.</summary>
    private Entity Project(Entity row, QueryExpression query)
    {
        var columns = query.ColumnSet;
        Entity copy;
        if (columns is null || columns.AllColumns)
        {
            copy = Clone(row);
        }
        else
        {
            copy = new Entity(row.LogicalName, row.Id);
            foreach (var column in columns.Columns)
            {
                if (row.Contains(column))
                {
                    copy[column] = row[column];
                }
            }
        }

        // The owner join's column comes back under its link alias, as Dataverse returns it.
        foreach (var link in query.LinkEntities.Where(l => l.Columns.Columns.Contains("azureactivedirectoryobjectid")))
        {
            var user = row.GetAttributeValue<EntityReference>("sprk_triggeredby")!;
            copy[$"{link.EntityAlias}.azureactivedirectoryobjectid"] = new AliasedValue("systemuser", "azureactivedirectoryobjectid", _userOids[user.Id]);
        }

        return copy;
    }

    /// <summary>An inner join from <c>sprk_triggeredby</c> to <c>systemuser</c>, filtered by its Equal link criteria (oid and <c>isdisabled</c>).</summary>
    private bool JoinsStarter(Entity row, QueryExpression query)
    {
        foreach (var link in query.LinkEntities)
        {
            if (link.LinkToEntityName != "systemuser" || link.LinkFromAttributeName != "sprk_triggeredby" || link.JoinOperator != JoinOperator.Inner)
            {
                throw new NotSupportedException("ContractRunDataverse joins only sprk_triggeredby to systemuser.");
            }

            if (row.GetAttributeValue<EntityReference>("sprk_triggeredby") is not { } user
                || !_userOids.TryGetValue(user.Id, out var oid)
                || !link.LinkCriteria.Conditions.All(c => c.Operator == ConditionOperator.Equal && c.AttributeName switch
                {
                    "azureactivedirectoryobjectid" => Equals(oid, c.Values[0]),
                    "isdisabled" => Equals(_disabledUsers.Contains(user.Id), c.Values[0]),
                    _ => throw new NotSupportedException($"ContractRunDataverse does not join on {c.AttributeName}."),
                }))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Matches(Entity row, string entityName, ConditionExpression condition)
    {
        if (condition.Operator == ConditionOperator.NotNull)
        {
            return row.Contains(condition.AttributeName) && row[condition.AttributeName] is not null;
        }

        if (condition.Operator == ConditionOperator.BeginsWith)
        {
            return row.Contains(condition.AttributeName) && row[condition.AttributeName] is string text
                && text.StartsWith((string)condition.Values[0], StringComparison.Ordinal);
        }

        if (condition.Operator != ConditionOperator.Equal)
        {
            throw new NotSupportedException($"ContractRunDataverse does not model {condition.Operator}.");
        }

        var expected = condition.Values[0];
        if (condition.AttributeName == entityName + "id")
        {
            return Equals(row.Id, expected);
        }

        var actual = row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null;
        return actual switch
        {
            EntityReference reference => Equals(reference.Id, expected),
            OptionSetValue option => Equals(option.Value, expected),
            _ => Equals(actual, expected),
        };
    }

    private static void Apply(Entity row, Dictionary<string, object> fields)
    {
        foreach (var (key, value) in fields)
        {
            if (value is DBNull)
            {
                row.Attributes.Remove(key);
            }
            else if (value is not null)
            {
                row[key] = value;
            }
        }

        row[Version] = row.GetAttributeValue<long>(Version) + 1;
    }

    private static Entity Clone(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id);
        foreach (var attribute in source.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        return copy;
    }

    // ---- not used by PlaybookRunRecordStore's contract engine paths ----
    public Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default) => throw new NotImplementedException();
    public Task BulkUpdateAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<Entity> RetrieveByAlternateKeyAsync(string entityLogicalName, KeyAttributeCollection alternateKeyValues, string[]? columns = null, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<string> GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<LookupNavigationMetadata> GetLookupNavigationAsync(string childEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<string> GetCollectionNavigationAsync(string parentEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<EntityCollection> RetrieveMultipleAsync(FetchExpression fetch, CancellationToken ct = default) => throw new NotImplementedException();
    public Task DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct = default) => throw new NotImplementedException();
    public Task AssociateAsync(string entityLogicalName, Guid entityId, string relationshipName, IEnumerable<EntityReference> relatedEntities, CancellationToken ct = default) => throw new NotImplementedException();
}
