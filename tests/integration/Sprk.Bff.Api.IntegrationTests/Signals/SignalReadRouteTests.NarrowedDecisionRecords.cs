// #4478: what a Decision Record carries on the closed and decided sets, by who reads it. A caller who is not a resolved internal
// systemuser (external, unresolved, or a lookup that failed) is given the record's kept parts only; an internal caller's answer is
// unchanged. Same harness as the task 045 and 226 tests: the real route, the caller's Dataverse faked per user.
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.IntegrationTests.Signals;

public sealed partial class SignalReadRouteTests
{
    /// <summary>In every part a narrowed caller is not given: the reason, a step value, a follow-on's entity, the decider's name.</summary>
    private const string RecordMarker = "ZQX4478";
    private const string RecordMarkerId = "44780000-0000-4000-8000-00000000f011";

    private const string MarkedSteps =
        "{\"reviewId\":\"b3ef2ba5-a61f-45ac-a474-664b6dc08720\",\"resolvedSignalIds\":[],\"steps\":["
        + "{\"code\":\"reassign\",\"label\":\"Reassign\",\"taken\":true,\"values\":{\"note\":\"ZQX4478 value\"},\"outcome\":\"Done ZQX4478\","
        + "\"written\":[{\"entity\":\"sprk_ZQX4478written\",\"id\":\"44780000-0000-4000-8000-00000000f011\"}]},"
        + "{\"code\":\"extend\",\"label\":\"Extend\",\"taken\":false,\"values\":null,\"outcome\":\"Skipped\",\"written\":[]}]}";

    private const string MarkedFollowOns =
        "[{\"actionCode\":\"notify\",\"entity\":\"sprk_ZQX4478\",\"id\":\"44780000-0000-4000-8000-00000000f011\"}]";

    private static Guid MarkedRecord(World world, string number, (Guid Type, Guid Id)? core = null, string? actionCode = null, string? steps = MarkedSteps) =>
        world.Decision(readers: [Alice], number: number, decidedOn: "2026-10-12T09:30:00Z", by: $"Dana {RecordMarker}",
            reason: $"{RecordMarker} reason", steps: steps, followOns: MarkedFollowOns, name: "Judgement: Reassign", core: core, actionCode: actionCode);

    /// <summary>One Signal in <paramref name="set"/> whose record carries the marker in each withheld part. The Signal names no policy, so
    /// the policy enrichment (which answers a failed lookup with 503) reads nothing and the record's rule alone decides.</summary>
    private static (Guid Matter, Guid Signal, Guid Record) MarkedItem(World world, string set)
    {
        var m = world.Matter(readers: [Alice]);
        var record = MarkedRecord(world, "DR-04478");
        var signal = world.Signal(Decide, core: (MatterType, m), sets: [set], policy: Guid.Empty, decisionRecord: record,
            resolvedOn: set == "closedToday" ? world.Now.AddSeconds(-1) : world.Now.AddHours(-49));
        return (m, signal, record);
    }

    private static string RecordJson(Guid record, string number, string name, string steps) =>
        $"{{\"recordId\":\"{record:D}\",\"number\":\"{number}\",\"recordClass\":\"Judgement\",\"outcome\":\"Authorized\","
        + $"\"decidedOn\":\"2026-10-12T09:30:00+00:00\",{name},\"steps\":{steps}";

    /// <summary>The whole record as a narrowed caller is given it.</summary>
    private static string NarrowedRecordJson(Guid record, string number, bool withSteps) =>
        RecordJson(record, number, "\"decidedByName\":null,\"reason\":null", withSteps
            ? "[{\"code\":\"reassign\",\"taken\":true,\"values\":null,\"status\":null},{\"code\":\"extend\",\"taken\":false,\"values\":null,\"status\":null}]"
            : "null") + ",\"followOns\":[],\"summary\":\"Judgement: Reassign\"}";

    public static TheoryData<string, string> NarrowedCallersBySet
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var set in new[] { "closedToday", "closedEarlier", "decided" })
            {
                foreach (var caller in new[] { "external", "unresolved", "resolver-throws", "flag-read-throws", "lookup-failed" })
                {
                    data.Add(set, caller);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(NarrowedCallersBySet))]
    public async Task Issue4478_ANarrowedCaller_IsGivenTheRecordsKeptPartsOnly_InEverySet(string set, string caller)
    {
        var world = NarrowedCallerWorld(caller);
        var (_, signal, record) = MarkedItem(world, set);

        var response = await GetAsync(world, Alice, $"?set={set}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().NotContain(RecordMarker).And.NotContain(RecordMarkerId);
        var item = AllItems(JsonDocument.Parse(raw).RootElement).Should().ContainSingle().Subject;
        item.GetProperty("signalId").GetGuid().Should().Be(signal, "the rule removes parts of a record, never a row");
        item.GetProperty("decision").GetRawText().Should().Be(NarrowedRecordJson(record, "DR-04478", withSteps: true));
    }

    [Theory]
    [MemberData(nameof(NarrowedCallers))]
    public async Task Issue4478_ANarrowedCaller_IsGivenTheSameKeptParts_OfARecordWithNoSignal(string caller)
    {
        // A decided set of records with no Signal only: the answer that is built before any Signal rule runs.
        var world = NarrowedCallerWorld(caller);
        var m = world.Matter(readers: [Alice]);
        var record = MarkedRecord(world, "DR-04479", core: (MatterType, m), actionCode: SignalReadService.SignalLessKinds[0].Codes[0]);

        var raw = await (await GetAsync(world, Alice, "?set=decided")).Content.ReadAsStringAsync();

        raw.Should().NotContain(RecordMarker).And.NotContain(RecordMarkerId);
        UnbackedRecords(JsonDocument.Parse(raw).RootElement).Should().Equal(NarrowedRecordJson(record, "DR-04479", withSteps: false));
    }

    [Fact]
    public async Task Issue4478_ANarrowedCaller_BesideAnItem_ARecordWithNoSignal_IsNarrowedToo()
    {
        var world = new World { CallerIsExternal = true };
        var (m, _, backed) = MarkedItem(world, "decided");
        var unbacked = MarkedRecord(world, "DR-04479", core: (MatterType, m), actionCode: SignalReadService.SignalLessKinds[0].Codes[0]);

        var raw = await (await GetAsync(world, Alice, "?set=decided")).Content.ReadAsStringAsync();

        raw.Should().NotContain(RecordMarker).And.NotContain(RecordMarkerId);
        var body = JsonDocument.Parse(raw).RootElement;
        AllItems(body).Single().GetProperty("decision").GetRawText().Should().Be(NarrowedRecordJson(backed, "DR-04478", withSteps: true));
        UnbackedRecords(body).Should().Equal(NarrowedRecordJson(unbacked, "DR-04479", withSteps: false));
    }

    [Theory]
    [InlineData("closedToday")]
    [InlineData("closedEarlier")]
    [InlineData("decided")]
    public async Task Issue4478_AnInternalCaller_IsGivenTheWholeRecord_AsBefore(string set)
    {
        var world = new World();
        var (m, _, record) = MarkedItem(world, set);
        Guid? unbacked = set == "decided"
            ? MarkedRecord(world, "DR-04479", core: (MatterType, m), actionCode: SignalReadService.SignalLessKinds[0].Codes[0])
            : null;

        var body = await OkAsync(world, Alice, $"?set={set}");

        var named = $"\"decidedByName\":\"Dana {RecordMarker}\",\"reason\":\"{RecordMarker} reason\"";
        AllItems(body).Single().GetProperty("decision").GetRawText().Should().Be(
            RecordJson(record, "DR-04478", named,
                "[{\"code\":\"reassign\",\"taken\":true,\"values\":{\"note\":\"ZQX4478 value\"},\"status\":\"Done ZQX4478\"},"
                + "{\"code\":\"extend\",\"taken\":false,\"values\":null,\"status\":\"Skipped\"}]")
            + $",\"followOns\":[{{\"code\":\"notify\",\"entity\":\"sprk_ZQX4478\",\"id\":\"{RecordMarkerId}\"}}],\"summary\":\"Judgement: Reassign\"}}");
        UnbackedRecords(body).Should().Equal(unbacked is { } u
            ? [RecordJson(u, "DR-04479", named, "null") + ",\"followOns\":[],\"summary\":\"Judgement: Reassign\"}"]
            : Array.Empty<string>());
        world.ExternalFlagReads.Should().Be(1, "who the caller is is asked once per read");
    }

    [Fact]
    public async Task Issue4478_AnAnswerWithNoRecord_AsksNothingAboutTheCaller()
    {
        var world = new World();
        var m = world.Matter(readers: [Alice]);
        world.Signal(Decide, core: (MatterType, m), sets: ["closedEarlier"], policy: Guid.Empty, resolvedOn: world.Now.AddHours(-49));

        AllItems(await OkAsync(world, Alice, "?set=closedEarlier")).Should().ContainSingle();

        world.ExternalFlagReads.Should().Be(0);
    }

    private static List<string> UnbackedRecords(JsonElement body) =>
        [.. body.GetProperty("lanes").EnumerateArray().SelectMany(l => l.GetProperty("groups").EnumerateArray())
            .Where(g => g.TryGetProperty("records", out _)).SelectMany(g => g.GetProperty("records").EnumerateArray()).Select(r => r.GetRawText())];

    // ---------------------------------------------------------------------------------------------------------------
    // the closed classification of the record's members
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Every member of the record and its parts, as a narrowed caller is given it: true kept, false withheld.</summary>
    private static readonly Dictionary<Type, Dictionary<string, bool>> RecordMembers = new()
    {
        [typeof(WorklistDecisionRecord)] = new()
        {
            [nameof(WorklistDecisionRecord.RecordId)] = true,
            [nameof(WorklistDecisionRecord.Number)] = true,
            [nameof(WorklistDecisionRecord.RecordClass)] = true,
            [nameof(WorklistDecisionRecord.Outcome)] = true,
            [nameof(WorklistDecisionRecord.DecidedOn)] = true,
            [nameof(WorklistDecisionRecord.Summary)] = true,
            [nameof(WorklistDecisionRecord.Steps)] = true, // each step by its own classification below
            [nameof(WorklistDecisionRecord.DecidedByName)] = false,
            [nameof(WorklistDecisionRecord.Reason)] = false,
            [nameof(WorklistDecisionRecord.FollowOns)] = false,
        },
        [typeof(WorklistDecisionStep)] = new()
        {
            [nameof(WorklistDecisionStep.Code)] = true,
            [nameof(WorklistDecisionStep.Taken)] = true,
            [nameof(WorklistDecisionStep.Values)] = false,
            [nameof(WorklistDecisionStep.Status)] = false,
        },
    };

    private static List<string> Unclassified(Type type, IReadOnlyDictionary<string, bool> members)
    {
        var names = type.GetProperties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        return [.. names.Where(n => !members.ContainsKey(n)).Select(n => "not classified: " + n)
            .Concat(members.Keys.Where(k => !names.Contains(k)).Select(k => "no such member: " + k)).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void Issue4478_EveryMemberOfTheRecord_IsClassified_AndTheNarrowedRecordFollowsTheClassification()
    {
        foreach (var (type, members) in RecordMembers)
        {
            Unclassified(type, members).Should().BeEmpty($"a member of {type.Name} must be stated as kept or withheld for a narrowed caller");
        }

        var step = new WorklistDecisionStep("reassign", true, JsonSerializer.SerializeToElement(new { note = "x" }), "Done");
        var whole = new WorklistDecisionRecord(Guid.NewGuid(), "DR-1", "Judgement", "Authorized", DateTimeOffset.UnixEpoch, "Dana", "why", [step],
            [new WorklistDecisionFollowOn("notify", "sprk_communication", "id")], "Judgement: Reassign");
        var narrowed = whole.ForNarrowedCaller();

        Follows(whole, narrowed, except: nameof(WorklistDecisionRecord.Steps));
        Follows(step, narrowed.Steps!.Single());

        static void Follows(object source, object given, string? except = null)
        {
            foreach (var property in source.GetType().GetProperties().Where(p => p.Name != except))
            {
                var value = property.GetValue(given);
                property.GetValue(source).Should().NotBeNull($"the source fills {property.Name}, so the check below means something");
                if (RecordMembers[source.GetType()][property.Name])
                {
                    value.Should().Be(property.GetValue(source), $"{property.Name} is kept");
                }
                else
                {
                    (value is null || value is System.Collections.ICollection { Count: 0 }).Should().BeTrue($"{property.Name} is withheld");
                }
            }
        }
    }

    [Fact]
    public void Issue4478_TheClassificationGuard_FiresOnAnUnclassifiedOrGoneMember_AndNotOnAClosedMap()
    {
        Unclassified(typeof(WorklistDecisionFollowOn), new Dictionary<string, bool> { ["Code"] = false, ["Entity"] = false, ["Gone"] = true })
            .Should().Equal("no such member: Gone", "not classified: Id");
        Unclassified(typeof(WorklistDecisionFollowOn), new Dictionary<string, bool> { ["Code"] = false, ["Entity"] = false, ["Id"] = false }).Should().BeEmpty();
    }
}
