using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Admin.SettingsTestData;

namespace Sprk.Bff.Api.Tests.Services.Rules.Timeline;

/// <summary>
/// spaarke-rules-engine-r1 task 420: the timeline of a right and of a family, over the real committed release (2027.Q1-draft), the real projection
/// (task 114), the real default settings (task 418), fact fixtures and a fake of the caller's Dataverse client.
/// </summary>
public class TimelineServiceTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly Guid RightA = Guid.Parse("5b1c2d3e-0000-4000-8000-000000000901");
    private static readonly Guid RightB = Guid.Parse("5b1c2d3e-0000-4000-8000-000000000902");
    private static readonly Guid RightC = Guid.Parse("5b1c2d3e-0000-4000-8000-000000000903");
    private static readonly Guid Hidden = Guid.Parse("5b1c2d3e-0000-4000-8000-0000000009ff");
    private static readonly Guid Family = GrantedPatentFixtures.FamilyId;
    private static readonly Guid GrantAction = Guid.Parse("a0000000-0000-4000-8000-000000000a01");

    private static void SetProjectionSettings(TimelineHarness h, Action<JsonObject> edit)
    {
        h.SettingsRows.Add(Version(1, With(s => edit(s["projection"]!.AsObject())), DateTime.UtcNow));
        h.SettingsRows.Add(Policy(VersionId(1)));
    }

    private static async Task<TimelineHarness> GrantedAsync(GrantedPatentFixtures fixtures, Guid right, params JsonObject[] rows)
    {
        var h = await TimelineHarness.CreateAsync();
        h.Inner = fixtures.Reader;
        h.User.OnGet = _ => UserClientFake.Page(rows);
        return h;
    }

    // ── one right ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "420: a right's timeline holds its recorded Action and the items the rules would create, marked Projected, in date order")]
    public async Task Right_HoldsActualAndProjectedItemsInDateOrder()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA, TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"));

        var result = await h.Service().GetRightAsync(RightA, includeProjected: true, TimelineHarness.Caller, CancellationToken.None);

        var timeline = result.Value!;
        timeline.IncludeProjected.Should().BeTrue();
        timeline.Entries.Select(e => e.Source).Distinct().Should().BeEquivalentTo(TimelineSources.Actual, TimelineSources.Projected);
        timeline.Entries.Select(e => e.Date).Should().BeInAscendingOrder(StringComparer.Ordinal);
        timeline.Entries[0].Should().Match<TimelineEntry>(e => e.Source == TimelineSources.Actual && e.Kind == "Action" && e.EventId == GrantAction && e.Date == "2026-06-01");

        var projected = timeline.Entries.Where(e => e.Source == TimelineSources.Projected).ToList();
        projected.Should().NotBeEmpty();
        projected.Should().OnlyContain(e => e.Status == "Projected" && e.EventId == null && e.DateBasis == "Computed" && e.RuleKey == "US-PAT-MAINT-FEE");
        projected.Should().OnlyContain(e => e.Projected != null && e.Projected.Value.GetProperty("status").GetString() == "Projected");
        projected.Select(e => e.Kind).Should().Contain(["Task", "RenewalPeriod"]);
        projected.Single(e => e.MemberKey == "period:1/due").Date.Should().Be("2029-12-03"); // 3y6m after the grant, rolled off a Saturday by USPTO
        timeline.Projection!.HorizonEnd.Should().Be("2046-12-09"); // the default settings' P20Y from the as-of date
        timeline.Projection.AsOf.Should().Be("2026-12-09");
        timeline.AsOf.Should().Be("2026-12-09");
    }

    [Fact(DisplayName = "420: without includeProjected nothing is projected, no release or settings is read, and the right is still read as the caller")]
    public async Task Right_WithoutProjection_IsActualOnly_ButStillReadAsTheCaller()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA, TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"));

        var result = await h.Service().GetRightAsync(RightA, includeProjected: false, TimelineHarness.Caller, CancellationToken.None);

        result.Value!.Entries.Should().ContainSingle().Which.Source.Should().Be(TimelineSources.Actual);
        result.Value.Projection.Should().BeNull();
        h.Facts.Requests.Should().ContainSingle().Which.Caller.Kind.Should().Be(FactCallerKind.User);
        h.Facts.Requests[0].Caller.User.Should().BeSameAs(TimelineHarness.Caller);
        h.SettingsRows.Mock.Invocations.Should().BeEmpty("settings are read only to project");
    }

    [Fact(DisplayName = "420: the horizon of the settings is respected, and a smaller step limit stops the projection sooner")]
    public async Task Right_RespectsHorizonAndStepLimit()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var action = TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01");

        var wide = await (await GrantedAsync(fixtures, RightA, action)).Service()
            .GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);

        var narrowHarness = await GrantedAsync(fixtures, RightA, action);
        SetProjectionSettings(narrowHarness, p => p["horizon"] = "P4Y");
        var narrow = await narrowHarness.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);

        var shortHarness = await GrantedAsync(fixtures, RightA, action);
        SetProjectionSettings(shortHarness, p => p["maxSteps"] = 1);
        var shortRun = await shortHarness.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);

        narrow.Value!.Projection!.HorizonEnd.Should().Be("2030-12-09");
        narrow.Value.Entries.Where(e => e.Source == TimelineSources.Projected).Should().OnlyContain(e => string.CompareOrdinal(e.Date, "2030-12-09") <= 0);
        narrow.Value.Entries.Count(e => e.Source == TimelineSources.Projected)
            .Should().BeLessThan(wide.Value!.Entries.Count(e => e.Source == TimelineSources.Projected));
        shortRun.Value!.Projection!.MaxSteps.Should().Be(1);
        shortRun.Value.Projection.StepsTaken.Should().Be(1);
        shortRun.Value.Entries.Count(e => e.Source == TimelineSources.Projected)
            .Should().BeLessThan(wide.Value.Entries.Count(e => e.Source == TimelineSources.Projected));
    }

    [Fact(DisplayName = "420: a recorded engine Task wins over the projected Task of the same rule and member, and the count says so")]
    public async Task Right_RecordedEngineTask_SuppressesTheProjectedOne()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var task = TimelineHarness.EngineTask(RightA, Guid.NewGuid(), "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "block-1", "2029-12-04", sourceAction: GrantAction);
        var h = await GrantedAsync(fixtures, RightA, TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"), task);

        var timeline = (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.SuppressedProjected.Should().Be(1);
        timeline.Entries.Where(e => e.MemberKey == "period:1/due").Should().ContainSingle().Which
            .Should().Match<TimelineEntry>(e => e.Source == TimelineSources.Actual && e.Kind == "Task" && e.Status == "Open" && e.Date == "2029-12-04");
        timeline.Entries.Should().Contain(e => e.Source == TimelineSources.Projected && e.MemberKey == "period:2/due");
    }

    [Fact(DisplayName = "420: a Task that is not stamped by the engine suppresses nothing, and shows no rule or member")]
    public async Task Right_ManualTask_SuppressesNothing()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var manual = TimelineHarness.EngineTask(RightA, Guid.NewGuid(), "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "block-1", "2029-12-04");
        manual["sprk_source"] = 1; // a person created it, whatever stamps it carries
        var h = await GrantedAsync(fixtures, RightA, TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"), manual);

        var timeline = (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.SuppressedProjected.Should().Be(0);
        timeline.Entries.Single(e => e.Source == TimelineSources.Actual && e.Kind == "Task").Should().Match<TimelineEntry>(e => e.RuleKey == null && e.MemberKey == null);
        timeline.Entries.Should().Contain(e => e.Source == TimelineSources.Projected && e.MemberKey == "period:1/due");
    }

    [Fact(DisplayName = "420: an expected milestone that is already recorded is reported as a diagnostic the response carries")]
    public async Task Right_CarriesTheExpectedMilestoneRecordedDiagnostic()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        SetProjectionSettings(h, p => p["expectations"] = new JsonArray(new JsonObject
        {
            ["actionTypeCode"] = GrantedPatentFixtures.GrantedCode,
            ["anchorFact"] = "asset.dates.filing",
            ["lag"] = "P2Y",
            ["whenStageCodes"] = new JsonArray("GRANTED"),
        }));

        var timeline = (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Projection!.Diagnostics.GetRawText().Should().Contain("\"kind\":\"ExpectedMilestoneRecorded\"");
        timeline.Entries.Should().Contain(e => e.Source == TimelineSources.Projected && e.DateBasis == "Computed");
    }

    [Fact(DisplayName = "420: a right the caller cannot read is the uniform not-found, the same as an absent one, and no event is read")]
    public async Task Right_Unreadable_IsTheUniformNotFound_AndReadsNoEvents()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.Inner = new StubFactResolver(_ => FactResolution.NotFound).AsResolver();

        var unreadable = await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);
        var absent = await h.Service().GetRightAsync(Guid.NewGuid(), true, TimelineHarness.Caller, CancellationToken.None);

        unreadable.Refusal.Should().BeSameAs(TimelineRefusal.NotFound).And.BeSameAs(absent.Refusal);
        unreadable.Refusal!.Status.Should().Be(404);
        unreadable.Value.Should().BeNull();
        h.User.Gets.Should().BeEmpty("nothing is read before the caller is known to be able to read the right");
        h.SettingsRows.Mock.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "420: a fact source this build cannot read is a 503, never a 404 or an empty timeline")]
    public async Task Right_FactContractMismatch_Is503()
    {
        var h = await TimelineHarness.CreateAsync();
        h.Inner = new ThrowingFactResolver();

        var result = await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.FactsContractVersion);
    }

    [Fact(DisplayName = "420: reading a timeline writes nothing: no write to Dataverse as the caller, no row created or updated, no run recorded")]
    public async Task Right_Read_WritesNothing()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA, TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"));
        var family = new FamilySourceFake(FamilyMembersResult.Found([RightA]));
        h.Families = family;
        var storeWrites = h.Rig.Store.RuleSets.Mock.Invocations.Count(i => i.Method.Name != "RetrieveMultipleAsync");

        await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);
        await h.Service().GetFamilyAsync(Family, true, TimelineHarness.Caller, CancellationToken.None);

        h.User.Writes.Should().BeEmpty();
        h.User.Gets.Should().NotBeEmpty().And.OnlyContain(path => path.StartsWith("sprk_events?", StringComparison.Ordinal));
        h.SettingsRows.Mock.Verify(e => e.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        h.SettingsRows.Mock.Verify(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Rig.Rows.Mock.Invocations.Should().BeEmpty("the run tables are never touched");
        h.Rig.Store.RuleSets.Mock.Invocations.Count(i => i.Method.Name != "RetrieveMultipleAsync").Should().Be(storeWrites, "the rules store is only read");
    }

    // ── the release and the settings ───────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "420: with no release applied a projected timeline is a 503, and an actual-only timeline still works")]
    public async Task Right_NoRelease_Is503_ForProjection_Only()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await TimelineHarness.CreateAsync(importRelease: false);
        h.Inner = fixtures.Reader;

        var projected = await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);
        var actual = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        projected.Refusal!.Status.Should().Be(503);
        projected.Refusal.ErrorCode.Should().Be(TimelineCodes.ReleaseUnavailable);
        actual.Value!.Entries.Should().BeEmpty();
    }

    [Theory(DisplayName = "420: settings with no usable projection section are a 503, not a default")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("{\"projection\":{\"horizon\":\"soon\",\"maxSteps\":200,\"expectations\":[]}}")]
    [InlineData("{\"projection\":{\"horizon\":\"P20Y\",\"maxSteps\":\"many\",\"expectations\":[]}}")]
    [InlineData("{\"projection\":{\"horizon\":\"P20Y\",\"maxSteps\":200,\"expectations\":[{\"actionTypeCode\":\"X\"}]}}")]
    [InlineData("{\"projection\":{\"horizon\":\"P20Y\",\"maxSteps\":5000,\"expectations\":[]}}")]
    public async Task Right_UnusableSettings_Are503(string body)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.SettingsRows.Add(Version(1, body, DateTime.UtcNow));
        h.SettingsRows.Add(Policy(VersionId(1)));

        var result = await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.SettingsUnavailable);
    }

    // ── the recorded events ────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "420: a refused or failed events read is a refusal with its own code, never an empty timeline")]
    [InlineData(DataverseUserClientErrorCodes.UserContextRequired, 403, TimelineCodes.UserContextRequired)]
    [InlineData(DataverseUserClientErrorCodes.AccessDenied, 403, TimelineCodes.EventsForbidden)]
    [InlineData(DataverseUserClientErrorCodes.ServiceError, 503, TimelineCodes.ActualUnavailable)]
    [InlineData(DataverseUserClientErrorCodes.RateLimited, 503, TimelineCodes.ActualUnavailable)]
    [InlineData(DataverseUserClientErrorCodes.BadRequest, 503, TimelineCodes.ActualUnavailable)]
    public async Task Right_FailedEventsRead_IsARefusal(string clientCode, int status, string errorCode)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.User.OnGet = _ => DataverseUserResponse.Fail(400, clientCode, "x");

        var result = await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(status);
        result.Refusal.ErrorCode.Should().Be(errorCode);
        result.Value.Should().BeNull();
    }

    [Fact(DisplayName = "420: the events are read in ONE request, and a row seen twice is one event")]
    public async Task Events_AreReadInOneRequest_AndOnceEach()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        var action = TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01");
        h.User.OnGet = _ => UserClientFake.Page([action, action]);

        var timeline = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Should().ContainSingle().Which.EventId.Should().Be(GrantAction);
        h.User.Gets.Should().ContainSingle().Which.Should().StartWith("sprk_events?fetchXml=");
    }

    [Fact(DisplayName = "420: more events than one timeline covers is a 422, not a cut-off list")]
    public async Task Events_OverTheCap_Is422()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.User.OnGet = _ => UserClientFake.Page(Enumerable.Range(0, ActualEventReader.MaxRows + 1)
            .Select(_ => TimelineHarness.Action(RightA, Guid.NewGuid(), "US.PAT.OA.NONFINAL.MAILED", "2026-08-01")));

        var result = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(422);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.ActualTooLarge);
    }

    [Theory(DisplayName = "420: an answer that is not a page of rows, or a next link outside the Web API, is a 503")]
    [InlineData("{\"nope\":1}")]
    [InlineData("{\"value\":{}}")]
    public async Task Events_UnexpectedShape_Is503(string body)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.User.OnGet = _ => DataverseUserResponse.Ok(200, JsonDocument.Parse(body).RootElement.Clone());

        var result = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.ActualUnavailable);
    }

    [Fact(DisplayName = "420: an answer that says more records exist is a 422, however few rows it holds")]
    public async Task Events_MoreRecords_Is422()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.User.OnGet = _ => DataverseUserResponse.Ok(200, JsonDocument.Parse(
            "{\"value\":[],\"@Microsoft.Dynamics.CRM.morerecords\":true}").RootElement.Clone());

        var result = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(422);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.ActualTooLarge);
    }

    [Fact(DisplayName = "420: a row the reader cannot attribute to a right (neither its own nor its Action's) is a 503, not a dropped row")]
    public async Task Events_RowWithNoRight_Is503()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        var orphan = TimelineHarness.EngineTask(RightA, Guid.NewGuid(), "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "open", "2029-12-03");
        orphan.Remove("_sprk_regardingipright_value");
        h.User.OnGet = _ => UserClientFake.Page([orphan]);

        var result = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.ActualUnavailable);
    }

    // ── an engine Task is on the timeline through its Action (issue #4333) ──────────────────────────────────────────

    private static readonly Guid OtherAction = Guid.Parse("a0000000-0000-4000-8000-000000000a02");
    private static readonly Guid EngineTaskId = Guid.Parse("7a5c0000-0000-4000-8000-000000000b01");

    private static JsonObject TaskNoRight(Guid right, Guid id, Guid sourceAction, string member = "period:1/due") =>
        TimelineHarness.EngineTaskUnderAction(right, id, "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, member, "open", "2029-12-03", sourceAction);

    private static async Task<(TimelineHarness H, FetchXmlEventStore Store)> StoreAsync(GrantedPatentFixtures fixtures)
    {
        var h = await TimelineHarness.CreateAsync();
        h.Inner = fixtures.Reader;
        var store = new FetchXmlEventStore();
        h.User.OnGet = store.Answer;
        return (h, store);
    }

    [Fact(DisplayName = "4333: an engine Task that carries no right of its own, filed under an Action on the right, is on the right's timeline under that right, and it suppresses its projected twin")]
    public async Task EngineTask_UnderAnActionOnTheRight_Appears()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(TaskNoRight(RightA, EngineTaskId, GrantAction), regardingEvent: GrantAction);

        var timeline = (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        var task = timeline.Entries.Should().ContainSingle(e => e.Source == TimelineSources.Actual && e.Kind == "Task").Subject;
        task.EventId.Should().Be(EngineTaskId);
        task.RightId.Should().Be(RightA);
        task.Date.Should().Be("2029-12-03");
        timeline.Entries.Should().ContainSingle(e => e.Source == TimelineSources.Actual && e.Kind == "Action" && e.EventId == GrantAction);
        timeline.SuppressedProjected.Should().BeGreaterThan(0, "the real Task now suppresses its projected twin, as a Task carrying the right does");
        h.User.Gets.Should().ContainSingle("the join does not cost a second request");
    }

    [Fact(DisplayName = "4333: a Task under an Action on ANOTHER right is not on this right's timeline, and the other right's own timeline has it")]
    public async Task EngineTask_UnderAnActionOnAnotherRight_DoesNotAppear()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"), (RightB, "2026-03-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(TimelineHarness.Action(RightB, OtherAction, GrantedPatentFixtures.GrantedCode, "2026-03-01"))
            .Add(TaskNoRight(RightB, EngineTaskId, OtherAction), regardingEvent: OtherAction);

        var forA = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;
        var forB = (await h.Service().GetRightAsync(RightB, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        forA.Entries.Should().NotContain(e => e.EventId == EngineTaskId || e.EventId == OtherAction);
        // The service also filters by right, so prove the QUERY itself: the reader's answer for RightA holds nothing of RightB's.
        var read = await new ActualEventReader(h.User, Microsoft.Extensions.Logging.Abstractions.NullLogger<ActualEventReader>.Instance)
            .ReadAsync([RightA], CancellationToken.None);
        read.Events.Select(e => e.EventId).Should().Equal(GrantAction);
        forB.Entries.Should().Contain(e => e.EventId == EngineTaskId && e.RightId == RightB);
    }

    [Fact(DisplayName = "4333 (uac-r2): a caller who cannot read the Action does not get its Tasks through the join; one who can, does")]
    public async Task EngineTask_WhoseActionTheCallerCannotRead_IsNotReturnedThroughTheJoin()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(TaskNoRight(RightA, EngineTaskId, GrantAction), regardingEvent: GrantAction);

        var allowed = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;
        allowed.Entries.Should().Contain(e => e.EventId == EngineTaskId, "the control: the same data is returned when the caller can read the Action");

        store.Unreadable.Add(GrantAction);
        var denied = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;
        denied.Entries.Should().NotContain(e => e.EventId == EngineTaskId || e.EventId == GrantAction, "the Task is readable but its Action is not: the join returns nothing");
    }

    [Fact(DisplayName = "4333: a Task that matches both ways (its own right and its Action's) is on the timeline once, and the right is its own")]
    public async Task EngineTask_MatchingBothWays_IsOneEntry()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(TimelineHarness.EngineTask(RightA, EngineTaskId, "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "open", "2029-12-03", sourceAction: GrantAction),
                regardingEvent: GrantAction);

        var timeline = (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Where(e => e.EventId == EngineTaskId).Should().ContainSingle();
    }

    [Fact(DisplayName = "4333: a Task whose own right is one the caller did not ask about, under an Action on one they did, is shown under the asked right only")]
    public async Task EngineTask_WithADifferentOwnRight_IsShownUnderTheAskedRight()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(TimelineHarness.EngineTask(Hidden, EngineTaskId, "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "open", "2029-12-03", sourceAction: GrantAction),
                regardingEvent: GrantAction);

        var read = await new ActualEventReader(h.User, Microsoft.Extensions.Logging.Abstractions.NullLogger<ActualEventReader>.Instance)
            .ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.RightId.Should().Be(RightA);
        read.Events.Should().OnlyContain(e => e.RightId == RightA);
    }

    [Theory(DisplayName = "4333: an event whose type is not a Task type (an Action type's code, or a code no type row holds) regarding an Action of the right is NOT pulled in through the join")]
    [InlineData("US.PAT.GRANTED")]
    [InlineData("NO.SUCH.TYPE")]
    public async Task NonTaskEvent_RegardingAnAction_IsNotPulledIn(string typeCode)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        var other = TaskNoRight(RightA, EngineTaskId, GrantAction);
        other["sprk_eventtypecode"] = typeCode;
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01")).Add(other, regardingEvent: GrantAction);

        var timeline = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Should().NotContain(e => e.EventId == EngineTaskId);
    }

    [Fact(DisplayName = "4333: a Task made by a person (its type lookup set, no type code row needed) with no right of its own is found through its Action too")]
    public async Task TaskWithTheTypeLookup_UnderAnAction_IsFound()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        var task = TaskNoRight(RightA, EngineTaskId, GrantAction);
        task["sprk_eventtypecode"] = "NOT.IN.THE.TYPE.TABLE";
        task["et.sprk_catalogkind"] = 100000001;
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01")).Add(task, regardingEvent: GrantAction);

        var read = await new ActualEventReader(h.User, Microsoft.Extensions.Logging.Abstractions.NullLogger<ActualEventReader>.Instance)
            .ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.Kind.Should().Be(ActualEventKind.Task);
    }

    [Fact(DisplayName = "4333: an answer that fills the page (MaxRows rows) is a 422, because a full page may have a next page")]
    public async Task Events_AFullPage_Is422()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.User.OnGet = _ => UserClientFake.Page(Enumerable.Range(0, ActualEventReader.MaxRows)
            .Select(_ => TimelineHarness.Action(RightA, Guid.NewGuid(), "US.PAT.OA.NONFINAL.MAILED", "2026-08-01")));

        var result = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(422);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.ActualTooLarge);
    }

    [Fact(DisplayName = "4333: a family is one request whose single or-filter holds every readable member right on both arms, and no unreadable member's")]
    public async Task Family_IsOneOrFilter_OverBothArms()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"), (RightB, "2026-03-01"));
        var (h, store) = await StoreAsync(fixtures);
        h.Families = new FamilySourceFake(FamilyMembersResult.Found([RightA, RightB, Hidden]));
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(TimelineHarness.Action(RightB, OtherAction, GrantedPatentFixtures.GrantedCode, "2026-03-01"))
            .Add(TaskNoRight(RightB, EngineTaskId, OtherAction), regardingEvent: OtherAction);

        var timeline = (await h.Service().GetFamilyAsync(Family, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        h.User.Gets.Should().ContainSingle("a family is one events read, not one per member");
        var fetch = System.Xml.Linq.XElement.Parse(Uri.UnescapeDataString(h.User.Gets[0][(h.User.Gets[0].IndexOf("fetchXml=", StringComparison.Ordinal) + 9)..]));
        var filter = fetch.Element("entity")!.Elements("filter").Should().ContainSingle().Subject;
        ((string?)filter.Attribute("type")).Should().Be("or");
        var own = filter.Elements("condition").Should().ContainSingle().Subject;
        var viaAction = filter.Element("filter")!.Elements("condition").Single(c => (string?)c.Attribute("entityname") == "act");
        filter.Element("filter")!.Element("filter")!.Elements("condition").Select(c => (string?)c.Attribute("entityname")).Should().BeEquivalentTo(["et", "tc"], "the kind is read through the lookup or the type code");
        foreach (var arm in new[] { own, viaAction })
        {
            arm.Elements("value").Select(v => v.Value).Should().BeEquivalentTo(new[] { RightA.ToString(), RightB.ToString() });
        }

        timeline.Entries.Where(e => e.Kind == "Task").Should().ContainSingle().Which.RightId.Should().Be(RightB);
        timeline.Entries.Select(e => e.RightId).Should().OnlyContain(r => r == RightA || r == RightB);
    }

    [Fact(DisplayName = "420: open blocks are the blocks with an engine Task that is not completed, closed, cancelled or transferred, with the Action's base date")]
    public void OpenBlocks_AreBuiltFromEngineTasksOnly()
    {
        var action = new ActualEvent(GrantAction, RightA, ActualEventKind.Action, GrantedPatentFixtures.GrantedCode, null, 659490002,
            new NodaTime.LocalDate(2026, 6, 1), null, null, null, false, null, null, null, null, null);
        ActualEvent Task(string block, string member, int status, bool engine = true) => new(
            Guid.NewGuid(), RightA, ActualEventKind.Task, "PAT.MAINT.FEE", null, status, null, new NodaTime.LocalDate(2029, 12, 3), null, null,
            engine, "US-PAT-MAINT-FEE", 1, member, block, GrantAction);

        var blocks = TimelineService.OpenBlocksOf([
            action,
            Task("open", "period:1/due", 659490001),
            Task("open", "period:1/window", 659490002),
            Task("done", "period:2/due", 659490002),
            Task("done", "period:2/window", 659490004),
            Task("manual", "period:3/due", 659490001, engine: false),
        ]);

        var block = blocks.Should().ContainSingle().Subject;
        block.BlockId.Should().Be("open");
        block.BaseDate.Should().Be(new NodaTime.LocalDate(2026, 6, 1));
        block.Members.Select(m => m.MemberKey).Should().Equal("period:1/due", "period:1/window");
    }

    [Fact(DisplayName = "420 F3b (uac-r2 pass 1): a Task the caller cannot read is not in the OBO read, so it suppresses nothing and the projected entry stays")]
    public async Task Right_TaskTheCallerCannotRead_SuppressesNothing()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        // The engine's Task for period:1 exists in Dataverse, but the caller's own security hides it: the OBO read returns the Action only.
        var h = await GrantedAsync(fixtures, RightA, TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"));

        var timeline = (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.SuppressedProjected.Should().Be(0);
        timeline.Entries.Should().Contain(e => e.Source == TimelineSources.Projected && e.MemberKey == "period:1/due");
        timeline.Entries.Should().NotContain(e => e.Source == TimelineSources.Actual && e.Kind == "Task");
        h.User.Gets.Should().ContainSingle().Which.Should().StartWith("sprk_events?");
        h.User.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "420 caveat: with includeProjected the response carries the one constant caller-scoped-facts diagnostic, identical with and without a hidden member; without it, none")]
    public async Task Caveat_IsConstant_WhenProjected_AndAbsentOtherwise()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"), (RightB, "2026-03-01"));
        async Task<FamilyTimelineResponse> FamilyAsync(bool projected, params Guid[] listed)
        {
            var h = await TimelineHarness.CreateAsync();
            h.Inner = fixtures.Reader;
            h.Families = new FamilySourceFake(FamilyMembersResult.Found(listed));
            return (await h.Service().GetFamilyAsync(Family, projected, TimelineHarness.Caller, CancellationToken.None)).Value!;
        }

        var expected = new TimelineDiagnostic("rules.timeline.caller_scoped_facts", "Computed from the rights you can see; the docket is set by the background run.");
        var allVisible = await FamilyAsync(true, RightA, RightB);
        var oneHidden = await FamilyAsync(true, RightA, RightB, Hidden);
        var onlyHiddenLink = await FamilyAsync(true, RightA, Hidden);
        var noProjection = await FamilyAsync(false, RightA, RightB, Hidden);

        allVisible.Diagnostics.Should().Equal(expected);
        oneHidden.Diagnostics.Should().Equal(expected); // the caveat is the same whether or not a member is hidden from the caller
        onlyHiddenLink.Diagnostics.Should().Equal(expected);
        noProjection.Diagnostics.Should().BeEmpty();

        var h1 = await GrantedAsync(fixtures, RightA);
        (await h1.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!.Diagnostics.Should().Equal(expected);
        (await h1.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!.Diagnostics.Should().BeEmpty();
    }

    // ── a family ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "420: a family's timeline merges its members in date order with one events read, and omits a member the caller cannot read")]
    public async Task Family_MergesMembersInDateOrder_AndOmitsUnreadableMembers()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"), (RightB, "2026-03-01"), (RightC, "2025-12-01"));
        var h = await TimelineHarness.CreateAsync();
        h.Inner = fixtures.Reader;
        h.Families = new FamilySourceFake(FamilyMembersResult.Found([RightC, RightA, Hidden, RightB]));
        h.User.OnGet = _ => UserClientFake.Page([
            TimelineHarness.Action(RightA, Guid.NewGuid(), GrantedPatentFixtures.GrantedCode, "2026-06-01"),
            TimelineHarness.Action(RightB, Guid.NewGuid(), GrantedPatentFixtures.GrantedCode, "2026-03-01"),
            TimelineHarness.Action(RightC, Guid.NewGuid(), GrantedPatentFixtures.GrantedCode, "2025-12-01"),
        ]);

        var result = await h.Service().GetFamilyAsync(Family, true, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal.Should().BeNull();
        var timeline = result.Value!;
        timeline.FamilyId.Should().Be(Family);
        timeline.Members.Select(m => m.RightId).Should().Equal(RightA, RightB, RightC); // right id order; Hidden is not there
        timeline.Entries.Select(e => e.Date).Should().BeInAscendingOrder(StringComparer.Ordinal);
        timeline.Entries.Select(e => e.RightId).Distinct().Should().BeEquivalentTo(new[] { RightA, RightB, RightC });
        timeline.Entries.Select(e => e.RightId).Should().NotContain(Hidden);
        timeline.Entries.Take(3).Select(e => e.RightId).Should().Equal(RightC, RightB, RightA); // the three grant Actions, by date
        timeline.Entries.Where(e => e.Source == TimelineSources.Projected).Select(e => e.RightId).Distinct().Should().HaveCount(3);
        h.User.Gets.Should().ContainSingle("a family is one events read, not one per member");
        // F3a (uac-r2 pass 1): events are read only for the rights whose facts the caller could read, never for everything the family source listed.
        var eventsQuery = h.User.Gets[0];
        eventsQuery.Should().Contain(RightA.ToString()).And.Contain(RightB.ToString()).And.Contain(RightC.ToString());
        eventsQuery.Should().NotContain(Hidden.ToString(), "a member whose facts the caller cannot read is not asked about in the events query either");
        h.Families.Requests.Should().ContainSingle().Which.Caller.Kind.Should().Be(FactCallerKind.User);
        h.Facts.Requests.Should().OnlyContain(r => r.FamilyId == Family && r.Caller.Kind == FactCallerKind.User);
    }

    [Fact(DisplayName = "420: a family with no member the caller can read is the uniform not-found")]
    public async Task Family_WithNoReadableMember_IsTheUniformNotFound()
    {
        var h = await TimelineHarness.CreateAsync();
        h.Inner = new StubFactResolver(_ => FactResolution.NotFound).AsResolver();
        h.Families = new FamilySourceFake(FamilyMembersResult.Found([Hidden, RightA]));

        var result = await h.Service().GetFamilyAsync(Family, true, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal.Should().BeSameAs(TimelineRefusal.NotFound);
        h.User.Gets.Should().BeEmpty();
    }

    [Fact(DisplayName = "420: a family the source says is not found is the uniform not-found; with no family source it is a 503")]
    public async Task Family_NotFoundAndUnavailable()
    {
        var h = await TimelineHarness.CreateAsync();
        h.Families = new FamilySourceFake(FamilyMembersResult.NotFound);
        (await h.Service().GetFamilyAsync(Family, true, TimelineHarness.Caller, CancellationToken.None)).Refusal.Should().BeSameAs(TimelineRefusal.NotFound);

        h.Families = new FamilySourceFake(FamilyMembersResult.Unavailable);
        var unavailable = await h.Service().GetFamilyAsync(Family, true, TimelineHarness.Caller, CancellationToken.None);
        unavailable.Refusal!.Status.Should().Be(503);
        unavailable.Refusal.ErrorCode.Should().Be(TimelineCodes.FamilyUnavailable);
        h.Facts.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "420: a family of more members than a timeline covers is a 422 before anything is read")]
    public async Task Family_OverTheCap_Is422()
    {
        var h = await TimelineHarness.CreateAsync();
        h.Families = new FamilySourceFake(FamilyMembersResult.Found(Enumerable.Range(0, TimelineService.MaxFamilyMembers + 1).Select(_ => Guid.NewGuid()).ToList()));

        var result = await h.Service().GetFamilyAsync(Family, true, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(422);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.FamilyTooLarge);
        h.Facts.Requests.Should().BeEmpty();
        h.User.Gets.Should().BeEmpty();
    }

    [Fact(DisplayName = "420 M9: a 30-member family with projection is computed well inside the 5 s budget (compute side; Dataverse is a fake)")]
    public async Task Family_Of30_IsWithinTheBudget()
    {
        var rights = Enumerable.Range(1, TimelineService.MaxFamilyMembers).Select(i => Guid.Parse($"5b1c2d3e-0000-4000-8000-0000000{i:D5}")).ToArray();
        using var fixtures = new GrantedPatentFixtures(rights.Select((r, i) => (r, new NodaTime.LocalDate(2026, 1, 1).PlusDays(i * 10).ToString("yyyy-MM-dd", null))).ToArray());
        var h = await TimelineHarness.CreateAsync();
        h.Inner = fixtures.Reader;
        h.Families = new FamilySourceFake(FamilyMembersResult.Found(rights));
        h.User.OnGet = _ => UserClientFake.Page(rights.Select(r => TimelineHarness.Action(r, Guid.NewGuid(), GrantedPatentFixtures.GrantedCode, "2026-02-01")));

        var service = h.Service();
        await service.GetFamilyAsync(Family, true, TimelineHarness.Caller, CancellationToken.None); // warm: the compiled index and the first read
        var clock = Stopwatch.StartNew();
        var result = await service.GetFamilyAsync(Family, true, TimelineHarness.Caller, CancellationToken.None);
        clock.Stop();
        result.Refusal.Should().BeNull();

        result.Value!.Members.Should().HaveCount(30);
        result.Value.Entries.Count(e => e.Source == TimelineSources.Projected).Should().BeGreaterThan(30);
        output.WriteLine($"M9: 30-member family, projected, {clock.ElapsedMilliseconds} ms, {result.Value.Entries.Count} entries");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "NFR-02: a 30-member family in 5 s at p95; measured here {0} ms", clock.ElapsedMilliseconds);
    }
}

/// <summary>A fact source that is on a MAJOR contract version this build cannot read.</summary>
internal sealed class ThrowingFactResolver : IFactResolver
{
    public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default) =>
        throw new Spaarke.Rules.Evaluation.FactContractVersionException("2.0.0");
}

internal static class StubFactResolverExtensions
{
    public static IFactResolver AsResolver(this Sprk.Bff.Api.Tests.Services.Rules.Evaluation.StubFactResolver stub) => stub;
}
