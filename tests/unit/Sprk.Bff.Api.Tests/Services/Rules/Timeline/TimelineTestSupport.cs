using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;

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
/// A small Dataverse that ANSWERS THE EVENTS FETCHXML (issue #4333): it parses the request's FetchXML and evaluates its filter, its outer links
/// and the columns it asks for over the events it is given, as the caller who can read only the events not marked <see cref="Unreadable"/>. A
/// link to an event the caller cannot read is null, as Dataverse's caller-scoped join does. It models only what the reader's query uses
/// (<c>or</c>/<c>and</c> filters; <c>in</c>, <c>eq</c> and <c>not-null</c> conditions on the event, on the type links <c>et</c> (by lookup) and <c>tc</c> (by type code) and on the Action link <c>act</c>), so
/// a query that drops an arm, asks for the wrong right or reads another link answers differently and a test about it fails.
/// </summary>
internal sealed class FetchXmlEventStore
{
    private readonly Dictionary<Guid, (JsonObject Row, Guid? RegardingEvent)> _events = [];

    /// <summary>The catalog kind of each type row, by the code the row holds (the type table: <c>sprk_eventtypecode</c> is its alternate key).</summary>
    public Dictionary<string, int> KindByTypeCode { get; } = new() { ["PAT.MAINT.FEE"] = 100000001, [GrantedPatentFixtures.GrantedCode] = 100000000 };

    /// <summary>Events the caller's own security hides (they are in no answer and in no join).</summary>
    public HashSet<Guid> Unreadable { get; } = [];

    /// <summary>Adds an event. <paramref name="regardingEvent"/> is its <c>sprk_regardingevent</c> lookup (null for none).</summary>
    public FetchXmlEventStore Add(JsonObject row, Guid? regardingEvent = null)
    {
        var copy = (JsonObject)row.DeepClone();
        foreach (var key in copy.Select(p => p.Key).Where(k => k.StartsWith("act.", StringComparison.Ordinal)).ToList())
        {
            copy.Remove(key); // the Action link is computed by the store, never seeded
        }

        _events[Guid.Parse(row["sprk_eventid"]!.GetValue<string>())] = (copy, regardingEvent);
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
        foreach (var (id, (row, regarding)) in _events.Where(e => !Unreadable.Contains(e.Key)))
        {
            var action = regarding is { } a && !Unreadable.Contains(a) && _events.TryGetValue(a, out var found) ? found.Row : null;
            if (!Matches(filter, row, action))
            {
                continue;
            }

            var answer = new JsonObject();
            foreach (var (key, value) in row)
            {
                var column = key.StartsWith('_') ? key[1..^"_value".Length] : key;
                if (key == "et.sprk_catalogkind" || asked.Contains(column))
                {
                    answer[key] = value?.DeepClone();
                }
            }

            if (row["sprk_eventtypecode"]?.GetValue<string>() is { } code && KindByTypeCode.TryGetValue(code, out var kindOfCode))
            {
                answer["tc.sprk_catalogkind"] = kindOfCode;
            }

            if (action?["_sprk_regardingipright_value"] is { } actionRight)
            {
                answer["act.sprk_regardingipright"] = actionRight.DeepClone();
            }

            rows.Add(answer);
        }

        return UserClientFake.Page(rows);
    }

    private bool Matches(System.Xml.Linq.XElement filter, JsonObject row, JsonObject? action)
    {
        var parts = filter.Elements("condition").Select(c => Holds(c, row, action))
            .Concat(filter.Elements("filter").Select(f => Matches(f, row, action))).ToList();
        return (string?)filter.Attribute("type") == "or" ? parts.Any(p => p) : parts.All(p => p);
    }

    private bool Holds(System.Xml.Linq.XElement condition, JsonObject row, JsonObject? action)
    {
        var attribute = (string)condition.Attribute("attribute")!;
        var actual = (string?)condition.Attribute("entityname") switch
        {
            null => row["_" + attribute + "_value"] ?? row[attribute],
            "act" => action?["_" + attribute + "_value"],
            "et" => row["et." + attribute],
            "tc" => row["sprk_eventtypecode"]?.GetValue<string>() is { } code && KindByTypeCode.TryGetValue(code, out var kind) ? JsonValue.Create(kind) : null,
            var other => throw new InvalidOperationException("the store does not model the link " + other),
        };
        if (actual is null)
        {
            return false;
        }

        if ((string?)condition.Attribute("operator") == "not-null")
        {
            return true; // actual is not null here
        }

        var values = condition.Elements("value").Select(v => v.Value).Concat(condition.Attribute("value") is { } one ? [one.Value] : []).ToList();
        return values.Any(v => string.Equals(v, actual.ToString(), StringComparison.OrdinalIgnoreCase));
    }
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

    public RuleSetFake SettingsRows { get; } = new();

    public FamilySourceFake Families { get; set; } = new(FamilyMembersResult.Unavailable);

    /// <summary>The fixture-backed fact source behind <see cref="Facts"/>.</summary>
    public IFactResolver Inner { get; set; } = RulesFactTestSupport.FixtureReader();

    public static async Task<TimelineHarness> CreateAsync(bool importRelease = true) => new(await EvaluationRig.CreateAsync(importRelease));

    public TimelineService Service() => new(
        Facts,
        Rig.Store.Store,
        new ActualEventReader(User, NullLogger<ActualEventReader>.Instance),
        new DocketingSettingsStore(SettingsRows.Service),
        Families,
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
        row.Remove("et.sprk_catalogkind"); // the engine writes the type CODE only, never the type lookup: the kind is found through the code
        row["act.sprk_regardingipright"] = actionRight.ToString();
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
