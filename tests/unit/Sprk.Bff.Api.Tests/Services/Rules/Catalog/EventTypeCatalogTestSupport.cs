using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Release;

namespace Sprk.Bff.Api.Tests.Services.Rules.Catalog;

/// <summary>A catalog entry for <see cref="EventTypeCatalogFixtures.Catalog"/>.</summary>
internal sealed record ActionSpec(string Code, string Label, string Kind = "office");

/// <summary>A Task type for <see cref="EventTypeCatalogFixtures.Catalog"/>; <c>Outcomes</c> is the catalog's completionOutcomes (outcome, optional action).</summary>
internal sealed record TaskSpec(string Code, string Label, string Category = "response", params (string Outcome, string? Action)[] Outcomes);

internal static class EventTypeCatalogFixtures
{
    public const string ReleaseOne = "docketing/test/2027.Q1.1";
    public const string ReleaseTwo = "docketing/test/2027.Q1.2";

    /// <summary>
    /// A catalog with the given types, split over files of at most 1,000 of each kind (the schema caps a file at 2,000), loaded by the
    /// engine's own loader, so it satisfies the same rules a release does.
    /// </summary>
    public static CatalogSet CatalogOf(IEnumerable<ActionSpec> actions, IEnumerable<TaskSpec> tasks)
    {
        var scope = new JsonObject { ["offices"] = new JsonArray("ANY"), ["ipTypes"] = new JsonArray("PATENT") };
        var actionChunks = actions.Chunk(1000).ToList();
        var taskChunks = tasks.Chunk(1000).ToList();
        var sources = new List<CatalogSource>();
        for (var i = 0; i < Math.Max(1, Math.Max(actionChunks.Count, taskChunks.Count)); i++)
        {
            var root = new JsonObject
            {
                ["schemaVersion"] = "1.0",
                ["catalogId"] = "TEST-P" + i,
                ["assurance"] = "authored-draft",
                ["actionTypes"] = new JsonArray((i < actionChunks.Count ? actionChunks[i] : []).Select(a => (JsonNode)new JsonObject
                {
                    ["code"] = a.Code,
                    ["label"] = a.Label,
                    ["kind"] = a.Kind,
                    ["scope"] = scope.DeepClone(),
                }).ToArray()),
                ["taskTypes"] = new JsonArray((i < taskChunks.Count ? taskChunks[i] : []).Select(t => (JsonNode)new JsonObject
                {
                    ["code"] = t.Code,
                    ["label"] = t.Label,
                    ["category"] = t.Category,
                    ["completionOutcomes"] = new JsonArray((t.Outcomes.Length == 0 ? [("Completed", (string?)null)] : t.Outcomes)
                        .Select(o => (JsonNode)(o.Action is null
                            ? new JsonObject { ["outcome"] = o.Outcome }
                            : new JsonObject { ["outcome"] = o.Outcome, ["completionAction"] = o.Action })).ToArray()),
                }).ToArray()),
            };
            sources.Add(new CatalogSource("TEST-P" + i + ".json", root.ToJsonString()));
        }

        var loaded = CatalogSet.Load(sources);
        return loaded.Value ?? throw new InvalidOperationException("The test catalog does not load: " + string.Join("; ", loaded.Errors.Select(e => e.ToString())));
    }

    public static CatalogSet CatalogOf(params ActionSpec[] actions) => CatalogOf(actions, []);

    /// <summary>An Action type per code: enough for the Task types' completion actions to exist.</summary>
    public static ActionSpec A(string code, string label = "", string kind = "office") => new(code, label.Length == 0 ? "Label of " + code : label, kind);

    public static TaskSpec T(string code, string label = "", params (string, string?)[] outcomes) =>
        new(code, label.Length == 0 ? "Label of " + code : label, "response", outcomes);
}

/// <summary>
/// An in-memory <c>sprk_eventtype_ref</c> behind <see cref="IGenericEntityService"/>: the two calls the catalog sync makes. Reads page
/// by a keyset cookie and never return more than <see cref="ServerPageLimit"/> rows (so the sync's paging is exercised); a write
/// transaction is all-or-nothing, a create of an existing id faults (the platform's refusal), and every request is recorded.
/// </summary>
internal sealed class EventTypeTableFake
{
    private readonly Dictionary<Guid, Entity> _rows = [];

    public EventTypeTableFake()
    {
        Mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => Page(query));
        Mock.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) => Apply(requests));
    }

    public Mock<IGenericEntityService> Mock { get; }

    /// <summary>The most rows one read returns, whatever page size the caller asks for (Dataverse's own ceiling is 5,000).</summary>
    public int ServerPageLimit { get; set; } = 5000;

    /// <summary>Set to fail the write transaction that makes <see cref="Batches"/> this long (before it changes anything), as a Dataverse fault does.</summary>
    public int? FailAtBatchNumber { get; set; }

    /// <summary>Set to fail every read, as a missing column does.</summary>
    public Exception? FailReads { get; set; }

    public int Reads { get; set; }

    /// <summary>The size of every write transaction, in order.</summary>
    public List<int> Batches { get; } = [];

    /// <summary>Every request ever sent, in order.</summary>
    public List<OrganizationRequest> Requests { get; } = [];

    public IReadOnlyCollection<Entity> Rows => _rows.Values;

    public Entity Row(Guid id) => _rows[id];

    /// <summary>The row of a catalog type, or null.</summary>
    public Entity? Find(EventTypeCatalogKind kind, string code) =>
        _rows.Values.SingleOrDefault(r => r.GetAttributeValue<OptionSetValue>("sprk_catalogkind")?.Value == (int)kind
                                          && r.GetAttributeValue<string>("sprk_eventtypecode") == code);

    public Guid IdOf(EventTypeCatalogKind kind, string code) => ReleaseManifestRow.EventTypeIdFor((int)kind, code);

    /// <summary>A row somebody maintained by hand: a name and a code, no catalog columns.</summary>
    /// <summary>Adds a row as it is (to build a state the sync itself never makes).</summary>
    public void AddRaw(Entity row) => _rows[row.Id] = row;

    public Entity AddHandMade(string name, string? code, Guid? id = null)
    {
        var row = new Entity("sprk_eventtype_ref", id ?? Guid.NewGuid()) { ["sprk_name"] = name, ["statecode"] = new OptionSetValue(0) };
        if (code is not null)
        {
            row["sprk_eventtypecode"] = code;
        }

        _rows[row.Id] = row;
        return row;
    }

    /// <summary>A catalog row as an earlier sync left it.</summary>
    public Entity AddCatalogRow(EventTypeCatalogKind kind, string code, string label, string releaseId, bool active = true, string? removedIn = null, string? name = null)
    {
        var row = new Entity("sprk_eventtype_ref", IdOf(kind, code))
        {
            ["sprk_name"] = name ?? label,
            ["sprk_eventtypecode"] = code,
            ["sprk_catalogkind"] = new OptionSetValue((int)kind),
            ["sprk_catalogclass"] = kind == EventTypeCatalogKind.Action ? "office" : "response",
            ["sprk_cataloglabel"] = label,
            ["sprk_catalogreleaseid"] = releaseId,
            ["statecode"] = new OptionSetValue(active ? 0 : 1),
        };
        if (kind == EventTypeCatalogKind.Task)
        {
            row["sprk_completionoutcomes"] = """[{"outcome":"Completed"}]""";
        }

        if (removedIn is not null)
        {
            row["sprk_catalogremovedin"] = removedIn;
        }

        _rows[row.Id] = row;
        return row;
    }

    public EventTypeCatalogSync NewSync() => new(Mock.Object, NullLogger<EventTypeCatalogSync>.Instance);

    public static bool IsActive(Entity row) => row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0;

    private EntityCollection Page(QueryExpression query)
    {
        Reads++;
        if (FailReads is { } fault)
        {
            throw fault;
        }

        if (query.EntityName != "sprk_eventtype_ref" || query.Criteria.Conditions.Count != 0 || query.Criteria.Filters.Count != 0)
        {
            throw new InvalidOperationException("The sync must read the whole table (inactive rows too): " + query.EntityName);
        }

        var after = query.PageInfo.PagingCookie is { Length: > 0 } cookie ? Guid.Parse(cookie) : Guid.Empty;
        var ordered = _rows.Values.OrderBy(r => r.Id).Where(r => r.Id.CompareTo(after) > 0).ToList();
        var take = Math.Min(Math.Min(query.PageInfo.Count, ServerPageLimit), ordered.Count);
        var page = new EntityCollection(ordered.Take(take).Select(Clone).ToList())
        {
            EntityName = "sprk_eventtype_ref",
            MoreRecords = ordered.Count > take,
        };
        if (page.MoreRecords)
        {
            page.PagingCookie = ordered[take - 1].Id.ToString();
        }

        return page;
    }

    private Task Apply(IReadOnlyList<OrganizationRequest> requests)
    {
        Batches.Add(requests.Count);
        Requests.AddRange(requests);
        if (FailAtBatchNumber == Batches.Count)
        {
            return Task.FromException(new DataverseTransactionException("Timed out.", null, true, null));
        }

        // All or nothing: work on copies, commit at the end.
        var staged = _rows.ToDictionary(p => p.Key, p => Clone(p.Value));
        foreach (var request in requests)
        {
            switch (request)
            {
                case CreateRequest create:
                    if (staged.ContainsKey(create.Target.Id))
                    {
                        return Task.FromException(new DataverseTransactionException("Cannot insert duplicate key.", requests.ToList().IndexOf(request), false, null));
                    }

                    // sprk_eventtypecode is an alternate key: one row per code, compared without case.
                    var code = create.Target.GetAttributeValue<string>("sprk_eventtypecode");
                    if (code is not null && staged.Values.Any(r => string.Equals(r.GetAttributeValue<string>("sprk_eventtypecode"), code, StringComparison.OrdinalIgnoreCase)))
                    {
                        return Task.FromException(new DataverseTransactionException("A record with the same alternate key already exists.", requests.ToList().IndexOf(request), false, null));
                    }

                    staged[create.Target.Id] = Clone(create.Target, withDefaultState: true);
                    break;
                case UpdateRequest update:
                    if (!staged.TryGetValue(update.Target.Id, out var row))
                    {
                        return Task.FromException(new DataverseTransactionException("Does not exist.", requests.ToList().IndexOf(request), false, null));
                    }

                    foreach (var attribute in update.Target.Attributes)
                    {
                        if (attribute.Value is null)
                        {
                            row.Attributes.Remove(attribute.Key);
                        }
                        else
                        {
                            row[attribute.Key] = attribute.Value;
                        }
                    }

                    break;
                default:
                    return Task.FromException(new NotSupportedException("The sync sends creates and updates only; it never deletes: " + request.GetType().Name));
            }
        }

        _rows.Clear();
        foreach (var (key, value) in staged)
        {
            _rows[key] = value;
        }

        return Task.CompletedTask;
    }

    private static Entity Clone(Entity source) => Clone(source, withDefaultState: false);

    private static Entity Clone(Entity source, bool withDefaultState)
    {
        var copy = new Entity(source.LogicalName, source.Id);
        foreach (var attribute in source.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        if (withDefaultState && !copy.Contains("statecode"))
        {
            copy["statecode"] = new OptionSetValue(0);
        }

        return copy;
    }
}
