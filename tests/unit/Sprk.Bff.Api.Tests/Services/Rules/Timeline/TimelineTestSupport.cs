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
            ["sprk_EventType_Ref"] = new JsonObject { ["sprk_catalogkind"] = 100000001 },
        };

    /// <summary>A recorded Action row.</summary>
    public static JsonObject Action(Guid right, Guid eventId, string typeCode, string baseDate) => new()
    {
        ["sprk_eventid"] = eventId.ToString(),
        ["sprk_eventname"] = "Action " + typeCode,
        ["sprk_eventtypecode"] = typeCode,
        ["statuscode"] = 659490002,
        ["sprk_basedate"] = baseDate + "T00:00:00Z",
        ["_sprk_regardingipright_value"] = right.ToString(),
        ["sprk_EventType_Ref"] = new JsonObject { ["sprk_catalogkind"] = 100000000 },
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
