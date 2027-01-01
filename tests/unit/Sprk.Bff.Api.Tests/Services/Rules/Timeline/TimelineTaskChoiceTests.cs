using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Admin.SettingsTestData;

namespace Sprk.Bff.Api.Tests.Services.Rules.Timeline;

/// <summary>
/// Task 408b-2: the timeline and the Tasks a person left out when recording an Action. The right's filing is recorded, and the settings expect it too, so the projection simulates
/// it on its recorded date: the information disclosure Task (<c>US-PAT-IDS-FILING</c>) is then projected.
/// </summary>
public class TimelineTaskChoiceTests
{
    private const string FilingCode = "ASSET.FILING.RECORDED";
    private const string RuleKey = "US-PAT-IDS-FILING";
    private const string Filed = "2026-11-02";
    private const string Reason = "handled by the other office";

    private static readonly Guid Right = Guid.Parse("5b1c2d3e-0000-4000-8000-0000000408b1");
    private static readonly Guid OtherRight = Guid.Parse("5b1c2d3e-0000-4000-8000-0000000408b2");
    private static readonly Guid FilingAction = Guid.Parse("a0000000-0000-4000-8000-0000000408b1");
    private static readonly Guid SecondFiling = Guid.Parse("a0000000-0000-4000-8000-0000000408b3");
    private static readonly Guid Person = Guid.Parse("a0000000-0000-4000-8000-0000000408b2");
    private static readonly Guid Team = Guid.Parse("a0000000-0000-4000-8000-0000000408bd");
    private static readonly LocalDate Due = new(2027, 2, 2);

    private readonly List<JsonObject> _rows = [TimelineHarness.Action(Right, FilingAction, FilingCode, Filed)];

    /// <summary>The answer to the read of people's names; by default none of them can be read.</summary>
    private Func<string, DataverseUserResponse> _people = _ => UserClientFake.Page([]);

    private async Task<TimelineHarness> HarnessAsync(GrantedPatentFixtures fixtures)
    {
        var h = await TimelineHarness.CreateAsync();
        h.Inner = fixtures.Reader;
        h.User.OnGet = path => IsReadOfOneEvent(path)
            ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["sprk_eventid"] = path.Split('(', ')')[1] }))
            : IsReadOfPeople(path) ? _people(path) : UserClientFake.Page(_rows);
        h.SettingsRows.Add(Version(1, With(s => s["projection"]!["expectations"] = new JsonArray(new JsonObject
        {
            ["actionTypeCode"] = FilingCode,
            ["anchorFact"] = "asset.dates.filing",
            ["lag"] = "P1D",
            ["whenStageCodes"] = new JsonArray("GRANTED"),
        })), DateTime.UtcNow));
        h.SettingsRows.Add(Policy(VersionId(1)));
        return h;
    }

    private static bool IsReadOfOneEvent(string path) => path.StartsWith("sprk_events(", StringComparison.Ordinal);

    private static bool IsReadOfPeople(string path) => path.StartsWith("systemusers", StringComparison.Ordinal);

    private static JsonObject PersonRow(Guid id, string? name) => new() { ["systemuserid"] = id.ToString("D"), ["fullname"] = name };

    private static GrantedPatentFixtures Fixtures(params Guid[] more) =>
        new(document => document["dates"]!["filing"] = Filed, [(Right, "2026-12-01"), .. more.Select(right => (right, "2026-12-01"))]);

    private static async Task LeaveOutAsync(TimelineHarness h, Guid? action = null, Guid? taskRight = null, Guid? right = null, Guid? person = null) =>
        (await h.Rig.Recorder.RecordTaskChoiceAsync(action ?? FilingAction, right ?? Right, FilingCode, person ?? Person,
            [TaskChoiceRowTests.Entry(action ?? FilingAction, taskRight ?? right ?? Right, "due", Due, RuleKey, reason: Reason)], RecordOwnerResolution.Owned(Team), CancellationToken.None))
        .Should().Be(TaskChoiceWriteOutcome.Stored);

    private static Task<TimelineResult<RightTimelineResponse>> GetAsync(TimelineHarness h, bool includeProjected = true) =>
        h.Service().GetRightAsync(Right, includeProjected, TimelineHarness.Caller, CancellationToken.None);

    private static string Json<T>(TimelineResult<T> result) where T : class => JsonSerializer.Serialize(result.Value!, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static IEnumerable<TimelineEntry> IdsTasks(RightTimelineResponse timeline) => timeline.Entries.Where(e => e.RuleKey == RuleKey);

    [Fact(DisplayName = "A reader of the Action and the right: the Task is no projected item and in no count; it is listed as left out, with who, when, why and both dates")]
    public async Task GetRight_ReaderOfBoth_ShowsTheTaskAsLeftOut()
    {
        using var fixtures = Fixtures();
        var h = await HarnessAsync(fixtures);
        var without = (await GetAsync(h)).Value!;
        IdsTasks(without).Should().ContainSingle().Which.Should().Match<TimelineEntry>(e => e.Source == TimelineSources.Projected && e.Date == "2027-02-02");
        await LeaveOutAsync(h);
        h.User.Gets.Clear();

        var timeline = (await GetAsync(h)).Value!;

        h.User.Gets.Should().NotBeEmpty().And.NotContain(path => IsReadOfOneEvent(path), "the timeline has read the Action as the caller already");
        IdsTasks(timeline).Should().BeEmpty();
        timeline.Entries.Should().HaveCount(without.Entries.Count - 1);
        timeline.SuppressedProjected.Should().Be(without.SuppressedProjected);
        JsonSerializer.Serialize(timeline.Projection).Should().Be(JsonSerializer.Serialize(without.Projection));
        var left = timeline.LeftOutByPerson.Should().ContainSingle().Subject;
        (left.ActionId, left.RuleKey, left.MemberKey, left.TypeCode, left.Date, left.SeenDate, left.LeftOutBy, left.HasReason)
            .Should().Be((FilingAction, RuleKey, "due", "PAT.IDS.FILE", "2027-02-02", "2027-02-02", Person, true));
        Json(await GetAsync(h)).Should().NotContain(Reason, "the text is not stored with the run");
        left.LeftOutAt.Should().Be(h.Rig.Time.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }

    [Theory(DisplayName = "The Action was read with the timeline, and the right the Task would be on cannot be read, or does not answer: the timeline is the one without the choice, byte for byte")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetRight_NotAReaderOfTheTasksRight_IsAsWithoutAChoice(bool faults)
    {
        using var fixtures = Fixtures();
        var h = await HarnessAsync(fixtures);
        var without = Json(await GetAsync(h));
        await LeaveOutAsync(h);
        // The timeline itself needs the right: it is readable for the timeline and no longer when the Task's right is asked for.
        var asked = 0;
        h.Inner = new StubFactResolver(request => asked++ > 0 && faults
            ? throw new TimeoutException("the read timed out")
            : fixtures.Reader.ResolveAsync(asked == 1 ? request : request with { RightId = OtherRight }).GetAwaiter().GetResult());

        var with = Json(await GetAsync(h));

        asked.Should().BeGreaterThan(1, "the right is asked for the Task, also when it is the one the timeline is of");
        with.Should().Be(without);
        with.Should().NotContain("leftOut").And.NotContain(Reason);
    }

    [Fact(DisplayName = "An Action that is not in what the caller reads, named only as the source of a Task that is: what was left out of it stays hidden")]
    public async Task GetRight_ActionNotShown_StaysHidden()
    {
        using var fixtures = Fixtures();
        _rows.Clear();
        _rows.Add(TimelineHarness.Action(Right, SecondFiling, FilingCode, Filed));
        _rows.Add(TimelineHarness.EngineTask(Right, Guid.NewGuid(), "PAT.IDS.FILE", RuleKey, 1, "other", EngineOpenBlockReaderTests.BlockOf(FilingAction, RuleKey), "2027-02-05", sourceAction: FilingAction));
        var h = await HarnessAsync(fixtures);
        var without = Json(await GetAsync(h));
        await LeaveOutAsync(h);

        var with = Json(await GetAsync(h));

        with.Should().Be(without);
        with.Should().NotContain("leftOut");
    }

    [Fact(DisplayName = "A real Task with the same rule and member is shown as it is, and nothing says that it was left out")]
    public async Task GetRight_RealTask_IsShown()
    {
        using var fixtures = Fixtures();
        _rows.Add(TimelineHarness.EngineTask(Right, Guid.NewGuid(), "PAT.IDS.FILE", RuleKey, 1, "due", EngineOpenBlockReaderTests.BlockOf(FilingAction, RuleKey), "2027-02-05"));
        var h = await HarnessAsync(fixtures);
        var without = (await GetAsync(h)).Value!;
        await LeaveOutAsync(h);

        var timeline = (await GetAsync(h)).Value!;

        IdsTasks(timeline).Should().ContainSingle().Which.Source.Should().Be(TimelineSources.Actual);
        timeline.LeftOutByPerson.Should().BeNull();
        timeline.Entries.Should().HaveCount(without.Entries.Count);
    }

    [Fact(DisplayName = "The same Action type again as a new Action on that date: its Task is there")]
    public async Task GetRight_AnotherActionOfTheSameType_HasItsTask()
    {
        using var fixtures = Fixtures();
        _rows.Add(TimelineHarness.Action(Right, SecondFiling, FilingCode, Filed));
        var h = await HarnessAsync(fixtures);
        var without = Json(await GetAsync(h));
        await LeaveOutAsync(h);

        Json(await GetAsync(h)).Should().Be(without);
    }

    [Fact(DisplayName = "An entry for a Task on another right leaves out nothing here")]
    public async Task GetRight_EntryOfAnotherRight_ChangesNothing()
    {
        using var fixtures = Fixtures();
        var h = await HarnessAsync(fixtures);
        var without = Json(await GetAsync(h));
        await LeaveOutAsync(h, taskRight: OtherRight);

        Json(await GetAsync(h)).Should().Be(without);
    }

    [Fact(DisplayName = "A choice that is not trusted changes nothing")]
    public async Task GetRight_ChoiceNotTrusted_IsAsWithoutAChoice()
    {
        using var fixtures = Fixtures();
        var h = await HarnessAsync(fixtures);
        var without = Json(await GetAsync(h));
        await LeaveOutAsync(h);
        h.Rig.Rows.Rows[RunRecorder.RunIdFor(FilingAction, Right, RunRecorder.TaskChoicePassKey)]["modifiedby"] = new EntityReference("systemuser", Person);

        Json(await GetAsync(h)).Should().Be(without);
    }

    [Fact(DisplayName = "Choices that cannot be read: refused as when the recorded events cannot be read; without projected items they are not read")]
    public async Task GetRight_ChoicesUnavailable_IsRefused()
    {
        using var fixtures = Fixtures();
        var h = await HarnessAsync(fixtures);
        h.Rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => RunRowsFake.IsTaskChoiceRead(q)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("the read timed out"));

        var refusal = (await GetAsync(h)).Refusal!;
        (refusal.Status, refusal.ErrorCode).Should().Be((503, TimelineCodes.ActualUnavailable));
        (await GetAsync(h, includeProjected: false)).Value.Should().NotBeNull();
    }

    [Fact(DisplayName = "A family timeline says it on the member")]
    public async Task GetFamily_ShowsTheTaskOnItsMember()
    {
        using var fixtures = Fixtures();
        var h = await HarnessAsync(fixtures);
        h.Families = new FamilySourceFake(FamilyMembersResult.Found([Right]));
        await LeaveOutAsync(h);

        var family = (await h.Service().GetFamilyAsync(GrantedPatentFixtures.FamilyId, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        family.Members.Should().ContainSingle().Which.LeftOutByPerson.Should().ContainSingle().Which.MemberKey.Should().Be("due");
        family.Entries.Should().NotContain(e => e.RuleKey == RuleKey);
    }

    [Fact(DisplayName = "Who left the Task out is named, as the caller reads that person")]
    public async Task GetRight_NamesThePerson()
    {
        using var fixtures = Fixtures();
        _people = _ => UserClientFake.Page([PersonRow(Person, "Ada Example")]);
        var h = await HarnessAsync(fixtures);
        await LeaveOutAsync(h);

        var timeline = await GetAsync(h);

        timeline.Value!.LeftOutByPerson.Should().ContainSingle().Which.LeftOutByName.Should().Be("Ada Example");
        Json(timeline).Should().Contain("\"leftOutByName\":\"Ada Example\"");
        h.User.Gets.Where(IsReadOfPeople).Should().ContainSingle().Which.Should().Contain("$select=systemuserid,fullname").And.Contain(Person.ToString("D"));
    }

    [Theory(DisplayName = "A family timeline names each person, and asks for each of them once in one read")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetFamily_NamesEachPersonOnce(bool samePerson)
    {
        var second = samePerson ? Person : Guid.Parse("a0000000-0000-4000-8000-0000000408b9");
        using var fixtures = Fixtures(OtherRight);
        _rows.Add(TimelineHarness.Action(OtherRight, SecondFiling, FilingCode, Filed));
        _people = _ => UserClientFake.Page(samePerson ? [PersonRow(Person, "Ada Example")] : [PersonRow(second, "Ben Example"), PersonRow(Person, "Ada Example")]);
        var h = await HarnessAsync(fixtures);
        h.Families = new FamilySourceFake(FamilyMembersResult.Found([Right, OtherRight]));
        await LeaveOutAsync(h);
        await LeaveOutAsync(h, SecondFiling, right: OtherRight, person: second);

        var family = (await h.Service().GetFamilyAsync(GrantedPatentFixtures.FamilyId, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        family.Members.SelectMany(m => m.LeftOutByPerson!).Select(l => (l.ActionId, l.LeftOutByName))
            .Should().BeEquivalentTo([(FilingAction, "Ada Example"), (SecondFiling, samePerson ? "Ada Example" : "Ben Example")]);
        var read = h.User.Gets.Where(IsReadOfPeople).Should().ContainSingle().Subject;
        read.Split(Person.ToString("D")).Should().HaveCount(2);
        read.Split(second.ToString("D")).Should().HaveCount(2);
    }

    [Theory(DisplayName = "A name that cannot be read, is not there or is empty is absent, whatever the cause; the timeline is the same, and nothing stands in for the name")]
    [InlineData("no row")]
    [InlineData("another person")]
    [InlineData("no name")]
    [InlineData("blank")]
    [InlineData("refused")]
    [InlineData("no answer")]
    [InlineData("another shape")]
    public async Task GetRight_NameNotReadable_IsAbsent(string how)
    {
        using var fixtures = Fixtures();
        var h = await HarnessAsync(fixtures);
        await LeaveOutAsync(h);
        var without = Json(await GetAsync(h));
        _people = _ => how switch
        {
            "no row" => UserClientFake.Page([]),
            "another person" => UserClientFake.Page([PersonRow(Guid.NewGuid(), "Ada Example")]),
            "no name" => UserClientFake.Page([PersonRow(Person, null)]),
            "blank" => UserClientFake.Page([PersonRow(Person, "  ")]),
            "refused" => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied"),
            "no answer" => throw new TimeoutException("the read timed out"),
            _ => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement("text")),
        };

        var timeline = await GetAsync(h);

        timeline.Value!.LeftOutByPerson.Should().ContainSingle().Which.LeftOutByName.Should().BeNull();
        Json(timeline).Should().Be(without).And.NotContain("leftOutByName");
    }

    [Theory(DisplayName = "Nobody is asked for when no left-out Task is shown: none left out, or not for this caller")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetRight_NothingShown_ReadsNoName(bool leftOut)
    {
        using var fixtures = Fixtures();
        var h = await HarnessAsync(fixtures);
        if (leftOut)
            await LeaveOutAsync(h);
        var asked = 0;
        h.Inner = new StubFactResolver(request => fixtures.Reader.ResolveAsync(asked++ == 0 ? request : request with { RightId = Guid.NewGuid() }).GetAwaiter().GetResult());

        (await GetAsync(h)).Value!.LeftOutByPerson.Should().BeNull();

        h.User.Gets.Should().NotContain(path => IsReadOfPeople(path));
    }
}
