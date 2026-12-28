using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Chat.Gate;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;

namespace Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;

// Shared by AgentProfileResolverTests (task 011, the resolver on its own) and McpProfileNarrowingTests (task 011, the resolver behind a
// real MCP route). The REAL CallerSystemUserResolver, AgentProfileStore, AgentProfileCompiler and AgentProfileResolver run over two
// hand-written boundary doubles: an oid-to-user map and an in-memory Dataverse that applies each query's criteria and column set.
// All data is synthetic.

/// <summary>Synthetic ids and builders for profile tests.</summary>
internal static class AgentProfileTestData
{
    /// <summary>The Entra object ids of three attorneys in the same firm; each maps to a Dataverse user in <see cref="AgentProfileTestRig"/>.</summary>
    public static readonly Guid CallerAOid = Guid.Parse("11000000-0000-4000-8000-00000000000a");
    public static readonly Guid CallerBOid = Guid.Parse("11000000-0000-4000-8000-00000000000b");
    public static readonly Guid CallerCOid = Guid.Parse("11000000-0000-4000-8000-00000000000c");

    /// <summary>The Dataverse <c>systemuserid</c> each maps to.</summary>
    public static readonly Guid CallerAUser = Guid.Parse("21000000-0000-4000-8000-00000000000a");
    public static readonly Guid CallerBUser = Guid.Parse("21000000-0000-4000-8000-00000000000b");
    public static readonly Guid CallerCUser = Guid.Parse("21000000-0000-4000-8000-00000000000c");

    /// <summary>An oid that maps to no active Dataverse user.</summary>
    public static readonly Guid UnknownOid = Guid.Parse("11000000-0000-4000-8000-0000000000ff");

    public static readonly Guid MatterOne = Guid.Parse("31000000-0000-4000-8000-000000000001");
    public static readonly Guid MatterTwo = Guid.Parse("31000000-0000-4000-8000-000000000002");

    public static ClaimsPrincipal Principal(Guid oid) =>
        new(new ClaimsIdentity([new Claim("oid", oid.ToString("D"))], "test"));

    /// <summary>The firm's Entra tenant: a principal that carries it uses the profile cache.</summary>
    public const string TenantId = "41000000-0000-4000-8000-000000000001";

    /// <summary>A principal with an oid and a tenant claim (the shape of a real token), so the resolver caches its rows.</summary>
    public static ClaimsPrincipal TenantPrincipal(Guid oid, string tenantId = TenantId) =>
        new(new ClaimsIdentity([new Claim("oid", oid.ToString("D")), new Claim("tid", tenantId)], "test"));

    public static AgentPosition Position(string topicId, string text, string source) =>
        new() { TopicId = topicId, Side = "mutual", Text = text, Source = source };

    public static ProfileLayer Layer(ProfileLayerKind kind, params AgentPosition[] positions) =>
        new() { Kind = kind, Positions = positions };

    /// <summary>A complete firm layer: floor Tier2a, three tools, all three model tiers, one position.</summary>
    public static ProfileLayer FirmBody() => new()
    {
        Kind = ProfileLayerKind.Firm,
        GateFloor = GateRiskTier.Tier2a,
        AllowedTools = ["review_nda", "review_contract", "export_playbook"],
        AllowedModelTiers = [AiModelTier.Fast, AiModelTier.Standard, AiModelTier.Reasoning],
        DefaultModelTier = AiModelTier.Standard,
        Positions = [Position("nda.term", "Two years from disclosure.", "firm")],
    };
}

/// <summary>The ids of one seeded profile row and the version it names.</summary>
internal readonly record struct SeededProfile(Guid ProfileId, Guid VersionId);

/// <summary>
/// The real resolver chain over an in-memory Dataverse. Seed rows with <c>Add*</c>, then resolve through <see cref="Resolver"/>.
/// <see cref="IgnoreCriteria"/> models a data layer that hands back every row regardless of the query (a bug or a mis-scoped read),
/// to prove the store does not trust its filter alone.
/// </summary>
internal sealed class AgentProfileTestRig
{
    private readonly FakeIdentityResolver _identity = new();
    private ProfileDataverse? _data;
    private AgentProfileResolver? _resolver;

    public AgentProfileTestRig()
    {
        _identity.Users[AgentProfileTestData.CallerAOid.ToString("D")] = AgentProfileTestData.CallerAUser;
        _identity.Users[AgentProfileTestData.CallerBOid.ToString("D")] = AgentProfileTestData.CallerBUser;
        _identity.Users[AgentProfileTestData.CallerCOid.ToString("D")] = AgentProfileTestData.CallerCUser;
    }

    public bool IgnoreCriteria { get; init; }

    /// <summary>The oid-to-user map (remove an entry to model a user who was disabled).</summary>
    public FakeIdentityResolver Identity => _identity;

    public ProfileDataverse Data => _data ??= new ProfileDataverse(IgnoreCriteria);

    public AgentProfileResolver Resolver => _resolver ??= new AgentProfileResolver(
        new CallerSystemUserResolver(_identity, NullLogger<CallerSystemUserResolver>.Instance),
        _identity,
        new AgentProfileStore(Data.Service, NullLogger<AgentProfileStore>.Instance),
        new AgentProfileCompiler(),
        Cache,
        NullLogger<AgentProfileResolver>.Instance);

    /// <summary>The tenant cache the resolver uses; tests may replace it before the first <see cref="Resolver"/> access.</summary>
    public ITenantCache Cache { get; set; } = new InMemoryTenantCache();

    public SeededProfile AddFirm(bool activated = true, int state = 0, ProfileLayer? body = null) =>
        Add(AgentProfileStore.FirmLayerValue, JsonSerializer.Serialize(body ?? AgentProfileTestData.FirmBody()), owner: null, matter: null, activated, state);

    public SeededProfile AddPerson(Guid owner, ProfileLayer body, Guid? roleProfile = null, bool activated = true) =>
        Add(AgentProfileStore.PersonLayerValue, JsonSerializer.Serialize(body), owner, matter: null, activated, roleProfile: roleProfile);

    /// <summary>Adds a Role-layer row; a Person row names it through <c>sprk_roleprofile</c> (owner decision 2026-12-07).</summary>
    public SeededProfile AddRole(ProfileLayer body, bool activated = true, int state = 0) =>
        Add(AgentProfileStore.RoleLayerValue, JsonSerializer.Serialize(body), owner: null, matter: null, activated, state);

    public SeededProfile AddMatter(Guid matter, ProfileLayer body) =>
        Add(AgentProfileStore.MatterLayerValue, JsonSerializer.Serialize(body), owner: null, matter);

    /// <summary>Adds a row of <paramref name="kind"/> whose body is <paramref name="json"/> as written (a Role row is 100000001).</summary>
    public SeededProfile AddRaw(ProfileLayerKind kind, Guid? owner, string json) =>
        Add(kind switch
        {
            ProfileLayerKind.Firm => AgentProfileStore.FirmLayerValue,
            ProfileLayerKind.Role => AgentProfileStore.RoleLayerValue,
            ProfileLayerKind.Person => AgentProfileStore.PersonLayerValue,
            _ => AgentProfileStore.MatterLayerValue,
        }, json, owner, matter: null);

    private SeededProfile Add(int layer, string json, Guid? owner, Guid? matter, bool activated = true, int state = 0, Guid? roleProfile = null)
    {
        var profileId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var profile = new Entity(AgentProfileStore.ProfileEntity, profileId)
        {
            ["sprk_layer"] = new OptionSetValue(layer),
            ["statecode"] = new OptionSetValue(state),
        };
        if (owner is { } user)
        {
            profile["sprk_owneruser"] = new EntityReference("systemuser", user);
        }

        if (matter is { } m)
        {
            profile["sprk_matter"] = new EntityReference("sprk_matter", m);
        }

        if (roleProfile is { } role)
        {
            profile["sprk_roleprofile"] = new EntityReference(AgentProfileStore.ProfileEntity, role);
        }

        if (activated)
        {
            profile["sprk_activeversion"] = new EntityReference(AgentProfileStore.VersionEntity, versionId);
        }

        Data.Add(profile);
        Data.Add(new Entity(AgentProfileStore.VersionEntity, versionId)
        {
            ["sprk_agentprofile"] = new EntityReference(AgentProfileStore.ProfileEntity, profileId),
            ["sprk_versionnumber"] = 1,
            ["sprk_layerjson"] = json,
            ["statecode"] = new OptionSetValue(0),
        });
        return new SeededProfile(profileId, versionId);
    }
}

/// <summary>
/// An in-memory Dataverse for the two profile tables: answers <c>RetrieveMultipleAsync(QueryExpression)</c> by applying the query's
/// criteria (equal and in; and / or, nested) and returning only the requested columns, as Dataverse does. A condition it does not
/// evaluate throws, so a query that grows an operator this fake cannot judge fails loudly instead of matching everything.
/// </summary>
internal sealed class ProfileDataverse
{
    private readonly List<Entity> _rows = [];
    private readonly bool _ignoreCriteria;
    private int _queries;

    public ProfileDataverse(bool ignoreCriteria)
    {
        _ignoreCriteria = ignoreCriteria;
        var mock = new Mock<IDataverseService>();
        mock.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => Run(query));
        mock.Setup(d => d.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) => Transact(requests));
        Service = mock.Object;
    }

    public IDataverseService Service { get; }

    /// <summary>Every transaction run, in order (task 030: the writer's creates and updates).</summary>
    public List<IReadOnlyList<OrganizationRequest>> Transactions { get; } = [];

    /// <summary>When set, the next transaction throws it before applying anything (an all-or-nothing failure).</summary>
    public Exception? TransactionFault { get; set; }

    /// <summary>
    /// Runs once at the start of the next transaction, before it is checked or applied (a race: another writer's whole write can run here, after this
    /// transaction's author read its state and before it commits).
    /// </summary>
    public Func<Task>? BeforeTransaction { get; set; }

    /// <summary>
    /// Applies a transaction all-or-nothing, as Dataverse does: a create of an id that exists fails (duplicate primary key); an update with
    /// <see cref="ConcurrencyBehavior.IfRowVersionMatches"/> fails unless its row version is the row's; anything that fails applies nothing. Creates add the row
    /// (statecode 0 when absent, row version 1); a successful update moves the row's version. A failure is a non-unknown DataverseTransactionException.
    /// </summary>
    private async Task Transact(IReadOnlyList<OrganizationRequest> requests)
    {
        if (BeforeTransaction is { } before)
        {
            BeforeTransaction = null;
            await before().ConfigureAwait(false);
        }

        Transactions.Add(requests);
        if (TransactionFault is { } fault)
        {
            TransactionFault = null;
            throw fault;
        }

        // Pass 1: judge every request against the state as it would be, applying nothing.
        var created = new HashSet<(string, Guid)>();
        for (var i = 0; i < requests.Count; i++)
        {
            switch (requests[i])
            {
                case CreateRequest create:
                    if (_rows.Any(r => r.LogicalName == create.Target.LogicalName && r.Id == create.Target.Id) || !created.Add((create.Target.LogicalName, create.Target.Id)))
                    {
                        throw new DataverseTransactionException("duplicate primary key", i, outcomeUnknown: false, null);
                    }

                    break;
                case UpdateRequest update:
                    var existing = _rows.SingleOrDefault(r => r.LogicalName == update.Target.LogicalName && r.Id == update.Target.Id);
                    if (existing is null && !created.Contains((update.Target.LogicalName, update.Target.Id)))
                    {
                        throw new DataverseTransactionException("row not found", i, outcomeUnknown: false, null);
                    }

                    if (update.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches
                        && (existing is null || update.Target.RowVersion is null || update.Target.RowVersion != existing.RowVersion))
                    {
                        throw new DataverseTransactionException("row version mismatch", i, outcomeUnknown: false, null);
                    }

                    break;
                default:
                    throw new NotSupportedException($"The in-memory Dataverse does not apply {requests[i].GetType().Name}.");
            }
        }

        // Pass 2: apply.
        foreach (var request in requests)
        {
            switch (request)
            {
                case CreateRequest create:
                    var row = new Entity(create.Target.LogicalName, create.Target.Id);
                    row.Attributes.AddRange(create.Target.Attributes);
                    if (!row.Contains("statecode"))
                    {
                        row["statecode"] = new OptionSetValue(0);
                    }

                    row.RowVersion = "1";
                    _rows.Add(row);
                    break;
                case UpdateRequest update:
                    var target = _rows.Single(r => r.LogicalName == update.Target.LogicalName && r.Id == update.Target.Id);
                    foreach (var attribute in update.Target.Attributes)
                    {
                        target[attribute.Key] = attribute.Value;
                    }

                    target.RowVersion = (int.Parse(target.RowVersion ?? "0") + 1).ToString();
                    break;
            }
        }
    }

    /// <summary>How many queries were run.</summary>
    public int Queries => Volatile.Read(ref _queries);

    /// <summary>When set, every query throws it.</summary>
    public Exception? Fault { get; set; }

    /// <summary>When set, a query that returns this many rows or more without an order and a top count returns only the first rows, in reverse order (an unordered, short page).</summary>
    public int? UnorderedPageLimit { get; set; }

    /// <summary>When set, called with each query; a returned exception is thrown for that query only.</summary>
    public Func<QueryExpression, Exception?>? QueryFault { get; set; }

    /// <summary>
    /// When set, a query it answers true for is answered with every row of its table regardless of its criteria (a data layer that ignores one
    /// query's filter); every other query still applies its criteria. Rows come back in the order they were added.
    /// </summary>
    public Func<QueryExpression, bool>? IgnoreCriteriaWhen { get; set; }

    /// <summary>When true, rows are returned without a row version (a data layer that does not supply one).</summary>
    public bool OmitRowVersion { get; set; }

    /// <summary>When true, rows come back without <see cref="Entity.RowVersion"/> but still carry the <c>versionnumber</c> attribute when it is in the column set (as a read that does not return RowVersion).</summary>
    public bool OmitEntityRowVersion { get; set; }

    public void Add(Entity row)
    {
        row.RowVersion ??= "1";
        _rows.Add(row);
    }

    public void Remove(Guid id) => _rows.RemoveAll(r => r.Id == id);

    public void Replace(Guid id, Action<Entity> change) => change(_rows.Single(r => r.Id == id));

    private EntityCollection Run(QueryExpression query)
    {
        Interlocked.Increment(ref _queries);
        if (QueryFault?.Invoke(query) is { } queryFault)
        {
            throw queryFault;
        }

        if (Fault is { } fault)
        {
            throw fault;
        }

        var matches = _rows
            .Where(r => r.LogicalName == query.EntityName)
            .Where(r => _ignoreCriteria || IgnoreCriteriaWhen?.Invoke(query) == true || Matches(r, query.Criteria))
            .ToList();
        matches = Page(matches, query);
        var projected = matches
            .Select(r => Project(r, query.ColumnSet, OmitRowVersion, OmitEntityRowVersion))
            .ToList();
        return new EntityCollection(projected) { EntityName = query.EntityName };
    }

    private List<Entity> Page(List<Entity> matches, QueryExpression query)
    {
        foreach (var order in query.Orders.Reverse())
        {
            var key = order.AttributeName;
            matches = (order.OrderType == OrderType.Descending
                ? matches.OrderByDescending(r => r.Contains(key) ? r[key] : null)
                : matches.OrderBy(r => r.Contains(key) ? r[key] : null)).ToList();
        }

        if (query.TopCount is { } top)
        {
            return matches.Take(top).ToList();
        }

        return UnorderedPageLimit is { } limit && query.Orders.Count == 0 && matches.Count >= limit
            ? Enumerable.Reverse(matches).Take(limit).ToList()
            : matches;
    }

    private static Entity Project(Entity row, ColumnSet columns, bool omitRowVersion = false, bool omitEntityRowVersion = false)
    {
        var projected = new Entity(row.LogicalName, row.Id) { RowVersion = omitRowVersion || omitEntityRowVersion ? null : row.RowVersion };
        if (!omitRowVersion && long.TryParse(row.RowVersion, out var stamp) && (columns.AllColumns || columns.Columns.Contains("versionnumber")))
        {
            projected["versionnumber"] = stamp;
        }

        IEnumerable<string> names = columns.AllColumns ? row.Attributes.Keys.ToList() : columns.Columns;
        foreach (var name in names)
        {
            if (row.Contains(name))
            {
                projected[name] = row[name];
            }
        }

        return projected;
    }

    private static bool Matches(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => Matches(row, c)).Concat(filter.Filters.Select(f => Matches(row, f))).ToList();
        return filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p);
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var value = condition.AttributeName == row.LogicalName + "id"
            ? row.Id
            : Plain(row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null);
        return condition.Operator switch
        {
            ConditionOperator.Equal => condition.Values.Count == 1 && Equals(value, condition.Values[0]),
            ConditionOperator.In => condition.Values.Contains(value),
            _ => throw new NotSupportedException($"The in-memory Dataverse does not evaluate {condition.Operator}."),
        };
    }

    private static object? Plain(object? attribute) => attribute switch
    {
        OptionSetValue option => option.Value,
        EntityReference reference => reference.Id,
        _ => attribute,
    };
}

/// <summary>
/// A hand-written oid-to-systemuser map and <c>sprk_isexternal</c> store: the boundary double under the real <c>CallerSystemUserResolver</c>
/// and <c>CallerExternality</c> (uac-r2 F1). A user is internal unless listed in <see cref="External"/> (a stored <c>true</c>);
/// <see cref="LookupFault"/> and <see cref="ExternalityFault"/> model a Dataverse fault on either read.
/// </summary>
internal sealed class FakeIdentityResolver : ISystemUserIdentityResolver
{
    public Dictionary<string, Guid> Users { get; } = new();

    /// <summary>The <c>systemuserid</c>s whose <c>sprk_isexternal</c> is stored true.</summary>
    public HashSet<Guid> External { get; } = new();

    /// <summary>When set, the oid lookup throws it (the caller resolver swallows it as <c>lookup-failed</c>).</summary>
    public Exception? LookupFault { get; set; }

    /// <summary>When set, the externality read throws it.</summary>
    public Exception? ExternalityFault { get; set; }

    /// <summary>How many externality reads were made.</summary>
    public int ExternalityReads { get; private set; }

    public Task<Guid?> ResolveSystemUserIdAsync(string oid, CancellationToken ct = default) =>
        LookupFault is { } fault
            ? throw fault
            : Task.FromResult(Users.TryGetValue(oid, out var id) ? (Guid?)id : null);

    public Task<string?> ResolveOidAsync(Guid systemUserId, CancellationToken ct = default) =>
        throw new NotSupportedException("The profile resolver only maps oid to systemuserid.");

    public Task<bool> IsExternalAsync(Guid systemUserId, CancellationToken ct = default)
    {
        ExternalityReads++;
        return ExternalityFault is { } fault ? throw fault : Task.FromResult(External.Contains(systemUserId));
    }
}
