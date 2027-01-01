using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using ClaimTypes = System.Security.Claims.ClaimTypes;

namespace Sprk.Bff.Api.Tests.Services.Rules.Timeline;

/// <summary>
/// The caller-scoped Dataverse client of the timeline tests: serves the pages it is given for GET, records every GET path, and RECORDS (never
/// serves) any write, so a test can assert that a timeline read wrote nothing (task 420: reads only).
/// </summary>
internal sealed class UserClientFake : IDataverseUserClient
{
    public List<string> Gets { get; } = [];

    public List<string> Writes { get; } = [];

    /// <summary>The answer to the next GET; by default an empty list.</summary>
    public Func<string, DataverseUserResponse> OnGet { get; set; } = _ => Page([]);

    public static DataverseUserResponse Page(IEnumerable<JsonObject> rows, string? nextLink = null)
    {
        var body = new JsonObject { ["value"] = new JsonArray(rows.Select(r => (JsonNode?)r.DeepClone()).ToArray()) };
        if (nextLink is not null)
        {
            body["@odata.nextLink"] = nextLink;
        }

        return DataverseUserResponse.Ok(200, JsonDocument.Parse(body.ToJsonString()).RootElement.Clone());
    }

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        Gets.Add(relativePath);
        return Task.FromResult(OnGet(relativePath));
    }

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => Wrote("POST " + absoluteApiPath);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) => Wrote("POST " + absoluteApiPath);

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => Wrote("PATCH " + relativePath);

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => Wrote("DELETE " + relativePath);

    private Task<DataverseUserResponse> Wrote(string what)
    {
        Writes.Add(what);
        return Task.FromResult(DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.ServiceError, "a write was attempted"));
    }
}

/// <summary>
/// A small Dataverse that ANSWERS THE EVENTS FETCHXML (issue #4333): it parses the request's FetchXML and evaluates, over the events it is given,
/// what the query DECLARES and nothing else, as the caller who can read only the events not marked <see cref="Unreadable"/>.
/// <list type="bullet">
/// <item>A link is resolved by its exact <c>name</c>, <c>from</c> and <c>to</c> (an unknown pair throws), and only for the pairs the reader uses: an event type by its
/// lookup (<c>sprk_eventtype_ref</c>), an event type by the event's type code, and the regarding event; links may nest.</item>
/// <item>An <c>inner</c> link with no match drops the row; an <c>outer</c> one leaves the link null. A link to an event the caller cannot read is null, as
/// Dataverse's caller-scoped join does.</item>
/// <item>A linked column is in the answer (as <c>alias.column</c>) ONLY when the link declares it as an <c>attribute</c>; a root column only when the
/// entity does. Nothing is filled in from the seeded row.</item>
/// <item>Filters are <c>or</c>/<c>and</c>; conditions are <c>in</c>, <c>eq</c>, <c>null</c> and <c>not-null</c> (anything else throws), on the event or
/// on a declared link alias.</item>
/// </list>
/// So a query that drops an arm, asks for the wrong right, reads another link, declares a link inner or leaves out a column answers differently and a test
/// about it fails.
/// </summary>
internal sealed class FetchXmlEventStore
{
    /// <summary>A stored event: its row, its <c>sprk_regardingevent</c> and whether its type LOOKUP is set and the catalog kind of the type row it points at (null: that row has no kind).</summary>
    private sealed record Stored(JsonObject Row, Guid? Regarding, bool HasLookup, int? LookupKind);

    /// <summary>A row a link resolved to: how to read its columns, and the stored event when it is one (so a link can nest under it).</summary>
    private sealed record Linked(Func<string, JsonNode?> Column, Stored? Event);

    private readonly Dictionary<Guid, Stored> _events = [];

    /// <summary>The catalog kind of each type row, by the code the row holds (the type table: <c>sprk_eventtypecode</c> is its alternate key).</summary>
    public Dictionary<string, int> KindByTypeCode { get; } = new() { ["PAT.MAINT.FEE"] = 100000001, [GrantedPatentFixtures.GrantedCode] = 100000000 };

    /// <summary>Events the caller's own security hides (they are in no answer and in no join).</summary>
    public HashSet<Guid> Unreadable { get; } = [];

    /// <summary>
    /// Adds an event. <paramref name="regardingEvent"/> is its <c>sprk_regardingevent</c> lookup (null for none). A seeded <c>et.sprk_catalogkind</c> means "the
    /// event's type LOOKUP is set and points at a type row of that kind" (the key present with a null value: set, and the type row has no kind; absent: no
    /// lookup); every other <c>alias.column</c> key is dropped, because link
    /// columns are computed from the query, never seeded.
    /// </summary>
    public FetchXmlEventStore Add(JsonObject row, Guid? regardingEvent = null)
    {
        var copy = (JsonObject)row.DeepClone();
        var hasLookup = copy.ContainsKey("et.sprk_catalogkind");
        var lookupKind = copy["et.sprk_catalogkind"]?.GetValue<int>();
        copy.Remove("_sprk_eventtype_ref_value"); // the lookup column is computed from hasLookup
        foreach (var key in copy.Select(p => p.Key).Where(k => k.Contains('.', StringComparison.Ordinal)).ToList())
        {
            copy.Remove(key);
        }

        _events[Guid.Parse(row["sprk_eventid"]!.GetValue<string>())] = new Stored(copy, regardingEvent, hasLookup, lookupKind);
        return this;
    }

    /// <summary>The answer to one GET of the events set.</summary>
    public DataverseUserResponse Answer(string path)
    {
        var query = path[(path.IndexOf("fetchXml=", StringComparison.Ordinal) + "fetchXml=".Length)..];
        var fetch = System.Xml.Linq.XElement.Parse(Uri.UnescapeDataString(query));
        var entity = fetch.Element("entity")!;
        var filter = entity.Element("filter")!;
        var asked = entity.Elements("attribute").Select(a => (string)a.Attribute("name")!).ToHashSet(StringComparer.Ordinal);
        var rows = new List<JsonObject>();
        foreach (var stored in _events.Where(e => !Unreadable.Contains(e.Key)).Select(e => e.Value))
        {
            var root = EventNode(stored);
            var aliases = new Dictionary<string, Linked?>(StringComparer.Ordinal);
            if (!Bind(entity, root, aliases) || !Matches(filter, root, aliases))
            {
                continue;
            }

            var answer = new JsonObject();
            foreach (var (key, value) in stored.Row)
            {
                var column = key.StartsWith('_') ? key[1..^"_value".Length] : key;
                if (asked.Contains(column))
                {
                    answer[key] = value?.DeepClone();
                }
            }

            if (asked.Contains("sprk_eventtype_ref") && root.Column("sprk_eventtype_ref") is { } lookup)
            {
                answer["_sprk_eventtype_ref_value"] = lookup.DeepClone();
            }

            Emit(entity, aliases, answer);
            rows.Add(answer);
        }

        return UserClientFake.Page(rows);
    }

    private static Linked EventNode(Stored stored) => new(
        column => column switch
        {
            "sprk_eventtype_ref" => stored.HasLookup ? JsonValue.Create("7e000000-0000-4000-8000-000000000001") : null,
            "sprk_regardingevent" => stored.Regarding is { } r ? JsonValue.Create(r.ToString()) : null,
            _ => stored.Row["_" + column + "_value"] ?? stored.Row[column],
        },
        stored);

    private static Linked TypeNode(int? kind, string? code) => new(
        column => column switch
        {
            "sprk_catalogkind" => kind is { } k ? JsonValue.Create(k) : null,
            "sprk_eventtypecode" => code is null ? null : JsonValue.Create(code),
            _ => null,
        },
        null);

    /// <summary>Resolves each link under <paramref name="owner"/> (and the links nested in it); false when an inner link has no match (the row is dropped).</summary>
    private bool Bind(System.Xml.Linq.XElement owner, Linked? ownerNode, Dictionary<string, Linked?> aliases)
    {
        foreach (var link in owner.Elements("link-entity"))
        {
            if (link.Elements("filter").Any())
            {
                throw new InvalidOperationException("the store does not model a filter inside a link-entity (it would be ignored): " + (string?)link.Attribute("alias"));
            }

            var child = ownerNode is null ? null : Resolve(link, ownerNode);
            aliases[(string)link.Attribute("alias")!] = child;
            if (child is null && (string?)link.Attribute("link-type") != "outer")
            {
                return false;
            }

            if (!Bind(link, child, aliases))
            {
                return false;
            }
        }

        return true;
    }

    private Linked? Resolve(System.Xml.Linq.XElement link, Linked owner)
    {
        var name = (string?)link.Attribute("name");
        var from = (string?)link.Attribute("from");
        var to = (string?)link.Attribute("to");
        if (name == "sprk_eventtype_ref" && from == "sprk_eventtype_refid" && to == "sprk_eventtype_ref")
        {
            return owner.Event is { HasLookup: true } withLookup ? TypeNode(withLookup.LookupKind, null) : null;
        }

        if (name == "sprk_eventtype_ref" && from == "sprk_eventtypecode" && to == "sprk_eventtypecode")
        {
            return owner.Column("sprk_eventtypecode")?.GetValue<string>() is { } code && KindByTypeCode.TryGetValue(code, out var kind) ? TypeNode(kind, code) : null;
        }

        if (name == "sprk_event" && from == "sprk_eventid" && to == "sprk_regardingevent")
        {
            return owner.Event?.Regarding is { } regarding && !Unreadable.Contains(regarding) && _events.TryGetValue(regarding, out var found) ? EventNode(found) : null;
        }

        throw new InvalidOperationException($"the store does not model the link {name} (from {from} to {to})");
    }

    /// <summary>Writes <c>alias.column</c> for every column a link DECLARES, and nothing else.</summary>
    private static void Emit(System.Xml.Linq.XElement owner, Dictionary<string, Linked?> aliases, JsonObject answer)
    {
        foreach (var link in owner.Elements("link-entity"))
        {
            var alias = (string)link.Attribute("alias")!;
            if (aliases[alias] is { } node)
            {
                foreach (var attribute in link.Elements("attribute").Select(a => (string)a.Attribute("name")!))
                {
                    if (node.Column(attribute) is { } value)
                    {
                        answer[alias + "." + attribute] = value.DeepClone();
                    }
                }
            }

            Emit(link, aliases, answer);
        }
    }

    private static bool Matches(System.Xml.Linq.XElement filter, Linked root, Dictionary<string, Linked?> aliases)
    {
        var parts = filter.Elements("condition").Select(c => Holds(c, root, aliases))
            .Concat(filter.Elements("filter").Select(f => Matches(f, root, aliases))).ToList();
        return (string?)filter.Attribute("type") == "or" ? parts.Any(p => p) : parts.All(p => p);
    }

    private static bool Holds(System.Xml.Linq.XElement condition, Linked root, Dictionary<string, Linked?> aliases)
    {
        var entityName = (string?)condition.Attribute("entityname");
        var target = entityName is null ? root
            : aliases.TryGetValue(entityName, out var linked) ? linked
            : throw new InvalidOperationException("the query filters on a link it does not declare: " + entityName);
        var actual = target?.Column((string)condition.Attribute("attribute")!);
        var op = (string?)condition.Attribute("operator");
        if (op == "null")
        {
            return actual is null;
        }

        if (actual is null)
        {
            return false;
        }

        if (op == "not-null")
        {
            return true;
        }

        if (op is not ("in" or "eq"))
        {
            throw new InvalidOperationException("the store does not model the operator " + op);
        }

        var values = condition.Elements("value").Select(v => v.Value).Concat(condition.Attribute("value") is { } one ? [one.Value] : []).ToList();
        return values.Any(v => string.Equals(v, actual.ToString(), StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// What the application reads of the engine rows (task 405ad): the stored rows by id, each with only the columns the read asks for, as this application
/// created them. Strict: any other call to Dataverse as the application fails the test.
/// </summary>
internal sealed class EngineRowsFake
{
    private static readonly Guid App = Guid.Parse("a99a0000-0000-4000-8000-000000405ad5");
    private readonly Dictionary<Guid, Entity> _rows = [];

    public EngineRowsFake()
    {
        Mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync((QueryExpression query, CancellationToken _) =>
        {
            query.EntityName.Should().Be("sprk_event");
            var condition = query.Criteria.Conditions.Should().ContainSingle().Subject;
            condition.AttributeName.Should().Be("sprk_eventid");
            condition.Operator.Should().Be(ConditionOperator.In);
            var ids = condition.Values.Cast<Guid>().ToList();
            Reads.Add(ids);
            return Fault is not null ? throw Fault
                : new EntityCollection(ids.Where(_rows.ContainsKey).Select(id => _rows[id].To(query.ColumnSet)).ToList()) { MoreRecords = MoreRecords };
        });
    }

    public Mock<IGenericEntityService> Mock { get; } = new(MockBehavior.Strict);

    /// <summary>The ids each read asked for.</summary>
    public List<IReadOnlyList<Guid>> Reads { get; } = [];

    public Exception? Fault { get; set; }

    public bool MoreRecords { get; set; }

    /// <summary>
    /// Stores <paramref name="row"/> as the engine created it for <paramref name="right"/>, sealed, and puts that right on the caller's row too (what the caller
    /// reads of it). <paramref name="after"/> changes the stored row after it was sealed; <paramref name="before"/> before.
    /// </summary>
    public JsonObject Seal(JsonObject row, Guid? right, Action<Entity>? before = null, Action<Entity>? after = null)
    {
        string? Text(string column) => row[column]?.GetValue<string>();
        EntityReference? Lookup(string column, string table) => Text("_" + column + "_value") is { } id ? new EntityReference(table, Guid.Parse(id)) : null;
        var stored = new Entity("sprk_event", Guid.Parse(Text("sprk_eventid")!))
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = Text("sprk_rulekey"),
            [EngineEventColumns.RuleVersion] = Text("sprk_ruleversion"),
            [EngineEventColumns.ReleaseId] = Text("sprk_releaseid"),
            [EngineEventColumns.ContentHash] = Text("sprk_contenthash"),
            [EngineEventColumns.MemberKey] = Text("sprk_memberkey"),
            [EngineEventColumns.BlockId] = Text("sprk_blockid"),
            [EngineEventColumns.IntentKey] = Text("sprk_intentkey"),
            ["sprk_eventtypecode"] = Text("sprk_eventtypecode"),
            [EngineEventColumns.SourceAction] = Lookup("sprk_sourceaction", "sprk_event"),
            ["sprk_regardingipright"] = Lookup("sprk_regardingipright", "sprk_ipright"),
            [EngineEventColumns.EngineRight] = right is { } id ? new EntityReference("sprk_ipright", id) : null,
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", App),
        };
        before?.Invoke(stored);
        stored.Sealed();
        after?.Invoke(stored);
        _rows[stored.Id] = stored;
        row["_sprk_engineright_value"] = stored.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id.ToString();
        return row;
    }
}

/// <summary>The lines a class logged.</summary>
internal sealed class LogLines<T> : ILogger<T>
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Lines.Add(formatter(state, exception));
}

/// <summary>A family source that answers a fixed result and records the caller it was asked for.</summary>
internal sealed class FamilySourceFake(FamilyMembersResult result) : IFamilyMemberSource
{
    public List<(Guid FamilyId, FactCaller Caller)> Requests { get; } = [];

    public Task<FamilyMembersResult> ListMembersAsync(Guid familyId, FactCaller caller, CancellationToken cancellationToken = default)
    {
        Requests.Add((familyId, caller));
        return Task.FromResult(result);
    }
}

/// <summary>
/// The timeline service over the real committed release (<c>2027.Q1-draft</c>), the golden fact fixtures, the default docketing settings and
/// fakes for the caller's Dataverse client and the family source. The clock is the rig's (2026-12-09 12:00 UTC).
/// </summary>
internal sealed class TimelineHarness
{
    public static readonly ClaimsPrincipal Caller = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "timeline-user")], "test"));

    private TimelineHarness(EvaluationRig rig)
    {
        Rig = rig;
        Facts = new StubFactResolver(request => Inner.ResolveAsync(request).GetAwaiter().GetResult());
    }

    public EvaluationRig Rig { get; }

    public StubFactResolver Facts { get; }

    public UserClientFake User { get; } = new();

    /// <summary>What the application reads of the engine rows; none by default, so no row is verified.</summary>
    public EngineRowsFake EngineRows { get; } = new();

    /// <summary>What the events reader logged.</summary>
    public LogLines<ActualEventReader> ReaderLog { get; } = new();

    public RuleSetFake SettingsRows { get; } = new();

    public FamilySourceFake Families { get; set; } = new(FamilyMembersResult.Unavailable);

    /// <summary>IP's settled mistakes (task 405ad); none by default.</summary>
    public SettledMistakes Mistakes { get; } = new();

    /// <summary>The fixture-backed fact source behind <see cref="Facts"/>.</summary>
    public IFactResolver Inner { get; set; } = RulesFactTestSupport.FixtureReader();

    public static async Task<TimelineHarness> CreateAsync(bool importRelease = true) => new(await EvaluationRig.CreateAsync(importRelease));

    public ActualEventReader Reader() => new(User, EngineRows.Mock.Object, ReaderLog);

    public TimelineService Service() => new(
        Facts,
        Rig.Store.Store,
        Reader(),
        new DocketingSettingsStore(SettingsRows.Service),
        Families,
        new CorrectedCompletionActions(
            Mistakes.ReadAsync,
            new ReleaseRulesReader(Rig.Store.Store, new Sprk.Bff.Api.Services.Rules.Provenance.VerifiedReleaseCache(), NullLogger<ReleaseRulesReader>.Instance).ReadReleaseContentAsync,
            Moq.Mock.Of<Sprk.Bff.Api.Services.Rules.Execution.IEngineEventCreator>(Moq.MockBehavior.Strict),
            NullLogger<CorrectedCompletionActions>.Instance),
        Rig.Recorder,
        LeftOutTaskVisibilityTests.Over(Facts, User),
        User,
        Rig.Time,
        NullLogger<TimelineService>.Instance);

    /// <summary>A recorded Task row as Dataverse answers it, stamped by the engine.</summary>
    public static JsonObject EngineTask(
        Guid right, Guid eventId, string typeCode, string ruleKey, int ruleVersion, string memberKey, string blockId, string due,
        int status = 659490001, Guid? sourceAction = null) => new()
        {
            ["sprk_eventid"] = eventId.ToString(),
            ["sprk_eventname"] = "Task " + memberKey,
            ["sprk_eventtypecode"] = typeCode,
            ["statuscode"] = status,
            ["sprk_duedate"] = due + "T00:00:00Z",
            ["sprk_source"] = 5,
            ["sprk_rulekey"] = ruleKey,
            ["sprk_ruleversion"] = ruleVersion.ToString(),
            ["sprk_releaseid"] = "2027.Q1-draft",
            ["sprk_contenthash"] = "sha256:" + new string('a', 64),
            ["sprk_memberkey"] = memberKey,
            ["sprk_blockid"] = blockId,
            ["_sprk_sourceaction_value"] = sourceAction?.ToString(),
            ["_sprk_regardingipright_value"] = right.ToString(),
            ["et.sprk_catalogkind"] = 100000001,
            ["_sprk_eventtype_ref_value"] = "7e000000-0000-4000-8000-000000000001",
        };

    /// <summary>
    /// A recorded engine Task as the FetchXML read answers it when the Task carries NO right of its own and is found through its Action: the right
    /// is the Action's, under the link alias (issue #4333).
    /// </summary>
    public static JsonObject EngineTaskUnderAction(
        Guid actionRight, Guid eventId, string typeCode, string ruleKey, int ruleVersion, string memberKey, string blockId, string due, Guid sourceAction)
    {
        var row = EngineTask(actionRight, eventId, typeCode, ruleKey, ruleVersion, memberKey, blockId, due, sourceAction: sourceAction);
        row.Remove("_sprk_regardingipright_value");
        row.Remove("_sprk_eventtype_ref_value");
        row.Remove("et.sprk_catalogkind"); // the engine writes the type CODE only, never the type lookup: the kind is found through the code
        row["act.sprk_regardingipright"] = actionRight.ToString();
        row["actc.sprk_catalogkind"] = 100000000; // the Action's kind, through its code as well
        return row;
    }

    /// <summary>A recorded Action row.</summary>
    public static JsonObject Action(Guid right, Guid eventId, string typeCode, string baseDate) => new()
    {
        ["sprk_eventid"] = eventId.ToString(),
        ["sprk_eventname"] = "Action " + typeCode,
        ["sprk_eventtypecode"] = typeCode,
        ["statuscode"] = 659490002,
        ["sprk_basedate"] = baseDate + "T00:00:00Z",
        ["_sprk_regardingipright_value"] = right.ToString(),
        ["et.sprk_catalogkind"] = 100000000,
        ["_sprk_eventtype_ref_value"] = "7e000000-0000-4000-8000-000000000001",
    };
}

/// <summary>
/// Fact fixtures of US utility patents that were granted, in a folder of their own: the golden folder has no granted US patent, and the grant is
/// what the maintenance-fee cycle (<c>US-PAT-MAINT-FEE</c>, trigger <c>US.PAT.GRANTED</c>) counts from. Each is the golden continuation with a
/// new right id, the grant date, and no entity size (the rule applies to rights that are not small or micro).
/// </summary>
internal sealed class GrantedPatentFixtures : IDisposable
{
    public const string GrantedCode = "US.PAT.GRANTED";

    /// <summary>The family every generated right belongs to (the fact document names it; a request for another family is not found).</summary>
    public static readonly Guid FamilyId = Guid.Parse("fa000000-0000-4000-8000-000000000420");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "timeline-420-" + Guid.NewGuid().ToString("N"));

    public GrantedPatentFixtures(params (Guid RightId, string Grant)[] rights)
        : this(static _ => { }, rights)
    {
    }

    /// <summary>The same rights, each fact document changed by <paramref name="edit"/> before it is written.</summary>
    public GrantedPatentFixtures(Action<JsonObject> edit, params (Guid RightId, string Grant)[] rights)
    {
        Directory.CreateDirectory(_directory);
        var source = JsonNode.Parse(File.ReadAllText(Path.Combine(
            RulesFactTestSupport.FixtureDirectory, "patent-us-continuation.json")))!.AsObject();
        foreach (var (rightId, grant) in rights)
        {
            var document = source.DeepClone().AsObject();
            document["rightId"] = rightId.ToString();
            document["entitySize"] = null;
            document["status"]!["lifecycle"] = "IN_FORCE";
            document["status"]!["stageCode"] = "GRANTED";
            document["dates"]!["grant"] = grant;
            document["family"]!["id"] = FamilyId.ToString();
            edit(document);
            File.WriteAllText(Path.Combine(_directory, rightId + ".json"), document.ToJsonString());
        }

        Reader = RulesFactTestSupport.FixtureReader(_directory);
    }

    public Sprk.Bff.Api.Services.Rules.Facts.FixtureFactResolver Reader { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A temp folder left behind is harmless.
        }
    }
}
