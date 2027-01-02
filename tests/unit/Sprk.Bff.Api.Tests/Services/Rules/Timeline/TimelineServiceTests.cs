using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Tests.Validation;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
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

    private const string PaidCode = "US.PAT.MAINT.FEE.PAID";

    private static readonly Guid PaidAction = Guid.Parse("a0000000-0000-4000-8000-000000000405");

    /// <summary>The completion Action the engine recorded when period 1 of the maintenance fee was paid.</summary>
    private static JsonObject PaidPeriodOne()
    {
        var row = TimelineHarness.Action(RightA, PaidAction, PaidCode, "2029-12-01");
        row["sprk_source"] = 5;
        row["sprk_rulekey"] = "US-PAT-MAINT-FEE";
        row["sprk_ruleversion"] = "1";
        row["sprk_releaseid"] = RulesReleaseFiles.ReleaseId;
        row["sprk_contenthash"] = "sha256:" + new string('a', 64);
        row["sprk_intentkey"] = Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events.CompletionActionKey.For(RightA, PaidCode, 1);
        return row;
    }

    private static async Task<RightTimelineResponse> WithThePaidPeriodAsync(GrantedPatentFixtures fixtures, Action<TimelineHarness> arrange)
    {
        var h = await GrantedAsync(fixtures, RightA, PaidPeriodOne());
        arrange(h);
        return (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;
    }

    [Fact(DisplayName = "405ad: a corrected Action is still shown, with the mark; another Action has none")]
    public async Task Timeline_ShowsTheMark()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA, TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"), PaidPeriodOne());
        h.Mistakes.Settle(RightA, 1, "PAID", "ABANDONED");

        var timeline = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Should().HaveCount(2);
        timeline.Entries.Single(e => e.EventId == PaidAction).Correction.Should().Be(
            new TimelineDiagnostic("rules.timeline.action_corrected", "Corrected: the outcome of this renewal period was changed afterwards."));
        timeline.Entries.Single(e => e.EventId == GrantAction).Correction.Should().BeNull();
        timeline.Diagnostics.Should().BeEmpty();
        h.User.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ad: the projection starts nothing from a corrected Action")]
    public async Task Projection_LeavesTheCorrectedActionOut()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));

        var held = await WithThePaidPeriodAsync(fixtures, _ => { });
        var corrected = await WithThePaidPeriodAsync(fixtures, h => h.Mistakes.Settle(RightA, 1, "PAID", "ABANDONED"));

        held.Entries.Where(e => e.Source == TimelineSources.Projected).Should().NotBeEmpty("the paid Action starts the next period");
        held.Entries.Single(e => e.EventId == PaidAction).Correction.Should().BeNull();
        corrected.Entries.Should().ContainSingle().Which.EventId.Should().Be(PaidAction);
        corrected.Diagnostics.Should().Equal(TimelineDiagnostic.CallerScopedFacts);
    }

    [Theory(DisplayName = "405ad: an Action that could not be checked starts nothing, and the response and its entry say so; only a read that faulted says try again")]
    [InlineData(true, "It could not be checked whether this Action was corrected. Try again.")]
    [InlineData(false, "It could not be checked whether this Action was corrected.")]
    public async Task Projection_CannotTell_ShowsNoDatesAndSaysSo(bool faulted, string text)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));

        var timeline = await WithThePaidPeriodAsync(fixtures, h =>
        {
            if (faulted)
                h.Mistakes.Fault = new InvalidOperationException("ip_mistake_read.query_failed");
            else
                h.Mistakes.Settle(RightA, 1, "PAID", null);
        });

        timeline.Entries.Should().ContainSingle().Which.Correction!.Message.Should().Be(text);
        timeline.Diagnostics.Should().Equal(TimelineDiagnostic.CallerScopedFacts, TimelineDiagnostic.NextDatesNotChecked);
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

    [Theory(DisplayName = "405c: a do-not-renew period projects both alternatives; once a Task of one side is recorded, the other side is left out too")]
    [InlineData(null, "period:1/do-not-pay,period:1/due", 0)]
    [InlineData("period:1/due", "", 2)]
    [InlineData("period:1/do-not-pay", "", 2)]
    public async Task Right_DoNotRenew_ShowsBothAlternatives_UntilOneIsRecorded(string? recorded, string projected, int suppressed)
    {
        using var fixtures = new GrantedPatentFixtures(document => (document["renewalInstruction"]!["code"], document["renewalInstruction"]!["source"]) = ("DO_NOT_RENEW", "RIGHT"), (RightA, "2026-06-01"));
        var action = TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01");
        var h = recorded is null
            ? await GrantedAsync(fixtures, RightA, action)
            : await GrantedAsync(fixtures, RightA, action,
                TimelineHarness.EngineTask(RightA, Guid.NewGuid(), "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, recorded, "block-1", "2029-12-04", sourceAction: GrantAction));

        var timeline = (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        string.Join(',', timeline.Entries.Where(e => e.Source == TimelineSources.Projected && e.MemberKey!.Contains('/')).Select(e => e.MemberKey).Order(StringComparer.Ordinal))
            .Should().Be(projected);
        timeline.SuppressedProjected.Should().Be(suppressed);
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
        h.Rig.Rows.Mock.Invocations.Select(i => i.Method.Name).Distinct().Should().BeEquivalentTo(["GetCurrentIdentityIdAsync", "RetrieveMultipleAsync"],
            "of the run tables only the Tasks a person left out are read (task 408b-2), and nothing is written");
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
        var read = await h.Reader().ReadAsync([RightA], CancellationToken.None);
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

    [Fact(DisplayName = "4333 (uac-r2): a Task whose own right (A) and whose Action's right (B) are both asked for is shown under its OWN right")]
    public async Task EngineTask_WithOwnRightAndAnActionOnAnotherAskedRight_IsShownUnderItsOwn()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"), (RightB, "2026-03-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightB, OtherAction, GrantedPatentFixtures.GrantedCode, "2026-03-01"))
            .Add(TimelineHarness.EngineTask(RightA, EngineTaskId, "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "open", "2029-12-03", sourceAction: OtherAction),
                regardingEvent: OtherAction);

        var read = await ReaderOver(h).ReadAsync([RightA, RightB], CancellationToken.None);

        read.Events.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.RightId.Should().Be(RightA);
    }

    [Theory(DisplayName = "4333 (uac-r2): a row whose type LOOKUP is set is labelled from that type row only: with no kind there it is an Event, never read from its type code")]
    [InlineData("US.PAT.GRANTED")]
    [InlineData("PAT.MAINT.FEE")]
    public async Task RowWithATypeLookupButNoKind_IsNotLabelledFromItsCode(string code)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        var row = TimelineHarness.Action(RightA, GrantAction, code, "2026-06-01"); // its own right: found by arm 1
        row["et.sprk_catalogkind"] = null; // the lookup is set; the type row it points at has no kind
        store.Add(row);

        var read = await ReaderOver(h).ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle().Which.Kind.Should().Be(ActualEventKind.Event);
    }

    [Fact(DisplayName = "4333: a Task whose own right is one the caller did not ask about, under an Action on one they did, is shown under the asked right only")]
    public async Task EngineTask_WithADifferentOwnRight_IsShownUnderTheAskedRight()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(TimelineHarness.EngineTask(Hidden, EngineTaskId, "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "open", "2029-12-03", sourceAction: GrantAction),
                regardingEvent: GrantAction);

        var read = await h.Reader().ReadAsync([RightA], CancellationToken.None);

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

        var read = await h.Reader().ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.Kind.Should().Be(ActualEventKind.Task);
    }

    private static ActualEventReader ReaderOver(TimelineHarness h) => h.Reader();

    [Fact(DisplayName = "500b: the timeline's read leaves docket candidates out, and keeps an event with no type code")]
    public void FetchXml_LeavesDocketCandidatesOut()
    {
        var filters = System.Xml.Linq.XElement.Parse(ActualEventReader.FetchXmlOf([RightA])).Element("entity")!.Elements("filter").ToList();

        filters.Should().HaveCount(2, "the filters of an entity are all required");
        ((string?)filters[1].Attribute("type")).Should().Be("or");
        filters[1].Elements("condition").Select(c => ((string?)c.Attribute("attribute"), (string?)c.Attribute("operator"), (string?)c.Attribute("value")))
            .Should().Equal(("sprk_eventtypecode", "null", null), ("sprk_eventtypecode", "ne", "SYS.DOCKET_CANDIDATE"));
    }

    [Fact(DisplayName = "4333 (uac-r2): the query declares the type links, the type-code link and the Action link as OUTER links on the exact columns, each selecting its kind, the Action also its right and type")]
    public void FetchXml_DeclaresEachLink_AsOuter_OnTheExactColumns_WithItsAttributes()
    {
        var fetch = System.Xml.Linq.XElement.Parse(ActualEventReader.FetchXmlOf([RightA, RightB]));
        var links = fetch.Element("entity")!.Elements("link-entity").ToList();

        links.Select(l => (string?)l.Attribute("alias")).Should().Equal("et", "tc", "act");
        void Check(string alias, string name, string from, string to, params string[] attributes)
        {
            var link = links.Single(l => (string?)l.Attribute("alias") == alias);
            ((string?)link.Attribute("name")).Should().Be(name, alias);
            ((string?)link.Attribute("from")).Should().Be(from, alias);
            ((string?)link.Attribute("to")).Should().Be(to, alias);
            ((string?)link.Attribute("link-type")).Should().Be("outer", alias + ": an inner link would drop every row that has no match");
            link.Elements("attribute").Select(a => (string?)a.Attribute("name")).Should().Equal(attributes, alias);
        }

        Check("et", "sprk_eventtype_ref", "sprk_eventtype_refid", "sprk_eventtype_ref", "sprk_catalogkind");
        Check("tc", "sprk_eventtype_ref", "sprk_eventtypecode", "sprk_eventtypecode", "sprk_catalogkind");
        Check("act", "sprk_event", "sprk_eventid", "sprk_regardingevent", "sprk_regardingipright", "sprk_eventtype_ref");

        var nested = links.Single(l => (string?)l.Attribute("alias") == "act").Elements("link-entity").ToList();
        nested.Select(l => (string?)l.Attribute("alias")).Should().Equal("acet", "actc");
        nested.Should().OnlyContain(l => (string?)l.Attribute("link-type") == "outer" && l.Elements("attribute").Select(a => (string?)a.Attribute("name")).SequenceEqual(new[] { "sprk_catalogkind" }));
    }

    [Fact(DisplayName = "4333 (uac-r2): a Task with no right of its own whose Action's right is NOT one asked for is a 503 and no events, never shown under that other right")]
    public async Task TaskUnderAnActionOnARightNotAskedFor_IsRefused_NotShown()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.User.OnGet = _ => UserClientFake.Page([TaskNoRight(Hidden, EngineTaskId, GrantAction)]);

        var result = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.ActualUnavailable);
        result.Value.Should().BeNull();
        var read = await ReaderOver(h).ReadAsync([RightA], CancellationToken.None);
        read.Outcome.Should().Be(ActualEventsOutcome.Unavailable);
        read.Events.Should().BeEmpty();
    }

    [Fact(DisplayName = "4333 (uac-r2): a Task whose OWN right is not one asked for and that has no Action right is a 503 and no events")]
    public async Task TaskWithAnOwnRightNotAskedFor_AndNoActionRight_IsRefused_NotShown()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var h = await GrantedAsync(fixtures, RightA);
        h.User.OnGet = _ => UserClientFake.Page([TimelineHarness.EngineTask(Hidden, EngineTaskId, "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "open", "2029-12-03")]);

        var result = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.ActualUnavailable);
        result.Value.Should().BeNull();
        var read = await ReaderOver(h).ReadAsync([RightA], CancellationToken.None);
        read.Outcome.Should().Be(ActualEventsOutcome.Unavailable);
        read.Events.Should().BeEmpty();
    }

    [Fact(DisplayName = "4333 (uac-r2): the type LOOKUP wins over the code, as the label does: a Task code with an Action lookup is not pulled in by the second arm")]
    public async Task TaskCode_WithAnActionLookup_IsNotPulledInThroughTheJoin()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        var task = TaskNoRight(RightA, EngineTaskId, GrantAction); // the code PAT.MAINT.FEE is a Task type's
        task["et.sprk_catalogkind"] = 100000000; // ...but the lookup says Action
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01")).Add(task, regardingEvent: GrantAction);

        var read = await ReaderOver(h).ReadAsync([RightA], CancellationToken.None);
        read.Events.Select(e => e.EventId).Should().NotContain(EngineTaskId);

        task.Remove("et.sprk_catalogkind"); // the control: with no lookup the code decides, and the same row is found
        store.Add(task, regardingEvent: GrantAction);
        (await ReaderOver(h).ReadAsync([RightA], CancellationToken.None)).Events.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.Kind.Should().Be(ActualEventKind.Task);
    }

    [Theory(DisplayName = "4333 (uac-r2): a Task whose regarding event is not an Action (a Task, a row of no type, or a lookup that says Task over an Action code) is NOT pulled in through it")]
    [InlineData("PAT.MAINT.FEE", null, ActualEventKind.Task)]
    [InlineData("NO.SUCH.TYPE", null, ActualEventKind.Event)]
    [InlineData("US.PAT.GRANTED", 100000001, ActualEventKind.Task)]
    public async Task TaskRegardingARowThatIsNotAnAction_IsNotPulledIn(string parentCode, int? parentLookupKind, ActualEventKind parentKind)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        var parent = TimelineHarness.Action(RightA, GrantAction, parentCode, "2026-06-01"); // on the right, so the parent itself is read
        if (parentLookupKind is { } kind)
        {
            parent["et.sprk_catalogkind"] = kind;
        }
        else
        {
            parent.Remove("et.sprk_catalogkind");
        }

        store.Add(parent).Add(TaskNoRight(RightA, EngineTaskId, GrantAction), regardingEvent: GrantAction);

        var read = await ReaderOver(h).ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle().Which.Kind.Should().Be(parentKind, "the label is the lookup's, else the code's (a lookup that says Task over an Action code is a Task)");
        read.Events.Select(e => e.EventId).Should().ContainSingle().Which.Should().Be(GrantAction, "the parent is on the right itself; its child Task hangs on a row that is not an Action");
    }

    [Fact(DisplayName = "4333 (uac-r2): an Action known only by its type CODE (no type lookup) is an Action for the join, and is labelled Action")]
    public async Task ActionKnownByCodeOnly_IsAnActionForTheJoin_AndLabelledAction()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        var action = TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01");
        action.Remove("et.sprk_catalogkind"); // as the engine writes an Action: the code, never the lookup
        store.Add(action).Add(TaskNoRight(RightA, EngineTaskId, GrantAction), regardingEvent: GrantAction);

        var read = await ReaderOver(h).ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle(e => e.EventId == EngineTaskId, "the Action is an Action by its code");
        read.Events.Should().ContainSingle(e => e.EventId == GrantAction).Which.Kind.Should().Be(ActualEventKind.Action,
            "pinned: an engine-created Action carries its kind through the type code; before #4333 it was labelled Event");
        var timeline = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;
        timeline.Entries.Single(e => e.EventId == GrantAction).Kind.Should().Be("Action");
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

    [Fact(DisplayName = "4333: a family is one request whose single or-filter holds every readable member right on each of its three arms, and no unreadable member's")]
    public async Task Family_IsOneOrFilter_OverItsArms()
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
        var filter = fetch.Element("entity")!.Elements("filter").First();
        ((string?)filter.Attribute("type")).Should().Be("or");
        filter.Elements("condition").Should().HaveCount(2);
        var own = filter.Elements("condition").Single(c => (string?)c.Attribute("attribute") == "sprk_regardingipright");
        var ofEngine = filter.Elements("condition").Single(c => (string?)c.Attribute("attribute") == "sprk_engineright"); // task 405ad
        var viaAction = filter.Element("filter")!.Elements("condition").Single(c => (string?)c.Attribute("entityname") == "act");
        filter.Element("filter")!.Element("filter")!.Descendants("condition").Select(c => (string?)c.Attribute("entityname")).Should().BeEquivalentTo(["et", null, "tc"], "the kind is the lookup's, or (no lookup) the type code's");
        foreach (var arm in new[] { own, viaAction, ofEngine })
        {
            arm.Elements("value").Select(v => v.Value).Should().BeEquivalentTo(new[] { RightA.ToString(), RightB.ToString() });
        }

        timeline.Entries.Where(e => e.Kind == "Task").Should().ContainSingle().Which.RightId.Should().Be(RightB);
        timeline.Entries.Select(e => e.RightId).Should().OnlyContain(r => r == RightA || r == RightB);
    }

    // ── an engine row is on the timeline under its sealed right (task 405ad) ────────────────────────────────────────

    /// <summary>The recorded completion Action as the engine creates it: the engine's own right, and no link to one.</summary>
    private static JsonObject EngineAction(Guid? link = null)
    {
        var row = PaidPeriodOne();
        row["_sprk_regardingipright_value"] = link?.ToString();
        return row;
    }

    /// <summary>A Task of the engine that names a right of its own.</summary>
    private static JsonObject LinkedTask(Guid link) =>
        TimelineHarness.EngineTask(link, EngineTaskId, "PAT.MAINT.FEE", "US-PAT-MAINT-FEE", 1, "period:1/due", "open", "2029-12-03", sourceAction: GrantAction);

    [Fact(DisplayName = "405ad: an engine Action that names no right in its link is on the timeline of its sealed right, with its correction mark, and only there")]
    public async Task EngineAction_IsShownUnderItsSealedRight()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"), (RightB, "2026-03-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(h.EngineRows.Seal(EngineAction(), RightA));
        h.Mistakes.Settle(RightA, 1, "PAID", "ABANDONED");

        var forA = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;
        var forB = (await h.Service().GetRightAsync(RightB, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        var entry = forA.Entries.Should().ContainSingle().Subject;
        entry.Should().Match<TimelineEntry>(e => e.EventId == PaidAction && e.RightId == RightA && e.Kind == "Action");
        entry.Correction!.Code.Should().Be("rules.timeline.action_corrected");
        forB.Entries.Should().BeEmpty();
        h.User.Gets.Should().HaveCount(2, "one read of the events for each timeline");
    }

    [Fact(DisplayName = "405ad: a row the caller cannot read is on no timeline, and the application is not asked about it")]
    public async Task EngineRow_TheCallerCannotRead_IsNotShown_AndNotAskedAbout()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(h.EngineRows.Seal(EngineAction(), RightA)).Add(h.EngineRows.Seal(LinkedTask(RightA), RightA));
        store.Unreadable.Add(PaidAction);

        var read = await h.Reader().ReadAsync([RightA], CancellationToken.None);

        read.Events.Select(e => e.EventId).Should().Equal(EngineTaskId);
        h.EngineRows.Reads.Should().ContainSingle().Which.Should().Equal(EngineTaskId);
        string.Join('\n', h.ReaderLog.Lines).Should().NotContain(PaidAction.ToString()).And.NotContain("not verified");
    }

    [Theory(DisplayName = "405ad: a row whose engine right the check does not confirm is not shown for it: the answer is the one without the row, and the log counts it")]
    [InlineData("another right since it was sealed")]
    [InlineData("no seal")]
    [InlineData("made by a person")]
    [InlineData("not there for the application")]
    [InlineData("a person's row with an engine right only")]
    public async Task EngineRight_ThatIsNotVerified_IsNotShown(string how)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        var row = EngineAction();
        switch (how)
        {
            case "another right since it was sealed":
                h.EngineRows.Seal(row, RightB, after: e => e["sprk_engineright"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipright", RightA));
                break;
            case "no seal":
                h.EngineRows.Seal(row, RightA, after: e => e.Attributes.Remove("sprk_engineseal"));
                break;
            case "made by a person":
                h.EngineRows.Seal(row, RightA, before: e => e["createdby"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", Hidden));
                break;
            case "not there for the application":
                break;
            default:
                foreach (var stamp in new[] { "sprk_source", "sprk_rulekey", "sprk_ruleversion", "sprk_releaseid", "sprk_contenthash" })
                    row.Remove(stamp);
                h.EngineRows.Seal(row, RightA, before: e => e.Attributes.Remove("sprk_source"));
                break;
        }

        row["_sprk_engineright_value"] = RightA.ToString();
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01")).Add(row);

        var timeline = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Select(e => e.EventId).Should().Equal(GrantAction);
        timeline.Diagnostics.Should().BeEmpty();
        h.EngineRows.Reads.Should().ContainSingle().Which.Should().Equal(PaidAction);
        h.ReaderLog.Lines.Should().ContainSingle(l => l.Contains("1 engine row(s) not verified", StringComparison.Ordinal))
            .Which.Should().NotContain(PaidAction.ToString()).And.NotContain(RightA.ToString());
    }

    [Theory(DisplayName = "405ad: an engine row that is not verified stays on the timeline its links give it, whatever engine right it names")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EngineRow_NotVerified_IsShownForItsLinksOnly(bool ownLink)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"), (RightB, "2026-03-01"));
        var (h, store) = await StoreAsync(fixtures);
        var task = ownLink ? LinkedTask(RightA) : TaskNoRight(RightA, EngineTaskId, GrantAction);
        task["_sprk_engineright_value"] = RightB.ToString();
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(task, regardingEvent: ownLink ? null : GrantAction);

        var both = await h.Reader().ReadAsync([RightA, RightB], CancellationToken.None);
        var onlyB = await h.Reader().ReadAsync([RightB], CancellationToken.None);

        both.Events.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.RightId.Should().Be(RightA);
        onlyB.Outcome.Should().Be(ActualEventsOutcome.Ok);
        onlyB.Events.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ad: a row that only its engine right found is told apart by the kinds the second arm asks for: not verified, it is not shown")]
    [InlineData("a Task under a row that is no Action")]
    [InlineData("an Action under an Action")]
    [InlineData("a Task under a row whose type says Task over an Action code")]
    public async Task EngineRow_FoundByItsEngineRightOnly_IsNotTakenForOneOfTheJoin(string which)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        var parent = TimelineHarness.Action(RightA, GrantAction, which.Contains("no Action", StringComparison.Ordinal) ? "PAT.MAINT.FEE" : GrantedPatentFixtures.GrantedCode, "2026-06-01");
        parent.Remove("et.sprk_catalogkind");
        if (which.Contains("says Task", StringComparison.Ordinal))
            parent["et.sprk_catalogkind"] = 100000001;
        var row = TaskNoRight(RightA, EngineTaskId, GrantAction);
        if (which.StartsWith("an Action", StringComparison.Ordinal))
            row["sprk_eventtypecode"] = GrantedPatentFixtures.GrantedCode;
        row["_sprk_engineright_value"] = RightA.ToString();
        store.Add(parent).Add(row, regardingEvent: GrantAction);

        var read = await h.Reader().ReadAsync([RightA], CancellationToken.None);

        read.Events.Select(e => e.EventId).Should().Equal(GrantAction);
    }

    [Theory(DisplayName = "405ad: an engine row that its link or its Action finds as well as its engine right is one entry, under that right")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EngineRow_FoundByTwoArms_IsOneEntry(bool ownLink)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(h.EngineRows.Seal(ownLink ? LinkedTask(RightA) : TaskNoRight(RightA, EngineTaskId, GrantAction), RightA), regardingEvent: GrantAction);

        var timeline = (await h.Service().GetRightAsync(RightA, true, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.RightId.Should().Be(RightA);
        timeline.SuppressedProjected.Should().BeGreaterThan(0);
        h.ReaderLog.Lines.Should().NotContain(l => l.Contains("not verified", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "405ad: in a family, a verified engine row whose link or Action names one right and whose seal names another is one entry, under the sealed right")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Family_WithTwoRights_ShowsTheRowUnderItsSealedRight(bool ownLink)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"), (RightB, "2026-03-01"));
        var (h, store) = await StoreAsync(fixtures);
        h.Families = new FamilySourceFake(FamilyMembersResult.Found([RightA, RightB]));
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(h.EngineRows.Seal(ownLink ? LinkedTask(RightA) : TaskNoRight(RightA, EngineTaskId, GrantAction), RightB), regardingEvent: GrantAction);

        var timeline = (await h.Service().GetFamilyAsync(Family, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.RightId.Should().Be(RightB);
        timeline.Entries.Should().ContainSingle(e => e.EventId == GrantAction).Which.RightId.Should().Be(RightA);
    }

    [Theory(DisplayName = "405ad: a verified engine row whose sealed right was not asked for is not shown, also when its link or its Action names one that was")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EngineRow_OfARightNotAskedFor_IsNotShown(bool ownLink)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01"))
            .Add(h.EngineRows.Seal(ownLink ? LinkedTask(RightA) : TaskNoRight(RightA, EngineTaskId, GrantAction), Hidden), regardingEvent: GrantAction);

        var timeline = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Select(e => e.EventId).Should().Equal(GrantAction);
        JsonSerializer.Serialize(timeline).Should().NotContain(Hidden.ToString());
        string.Join('\n', h.ReaderLog.Lines).Should().Contain("1 verified row(s) of a right not asked for").And.NotContain(Hidden.ToString());
    }

    [Fact(DisplayName = "405ad: a verified engine row whose seal names no right is shown for its links, as before")]
    public async Task EngineRow_VerifiedWithoutARight_IsShownForItsLinks()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(h.EngineRows.Seal(LinkedTask(RightA), right: null));

        var read = await h.Reader().ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle().Which.RightId.Should().Be(RightA);
        h.ReaderLog.Lines.Should().NotContain(l => l.Contains("not verified", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "405ad: when the application cannot read the engine rows whole, the whole timeline is refused")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EngineRows_ThatCannotBeChecked_RefuseTheTimeline(bool faults)
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01")).Add(h.EngineRows.Seal(EngineAction(), RightA));
        h.EngineRows.Fault = faults ? new TimeoutException("the text of the fault") : null;
        h.EngineRows.MoreRecords = !faults;

        var result = await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None);

        result.Value.Should().BeNull();
        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(TimelineCodes.ActualUnavailable);
        string.Join('\n', h.ReaderLog.Lines).Should().NotContain("the text of the fault");
    }

    [Fact(DisplayName = "405ad: the application is asked about the returned engine rows only, a limited number at a time; about a person's rows never")]
    public async Task TheApplication_IsAskedAboutTheReturnedEngineRowsOnly()
    {
        var h = await TimelineHarness.CreateAsync();
        var person = TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01");
        h.User.OnGet = _ => UserClientFake.Page([person]);
        (await h.Reader().ReadAsync([RightA], CancellationToken.None)).Events.Should().ContainSingle();
        h.EngineRows.Mock.Invocations.Should().BeEmpty();

        var rows = Enumerable.Range(0, 201).Select(_ =>
        {
            var row = EngineAction();
            row["sprk_eventid"] = Guid.NewGuid().ToString();
            return h.EngineRows.Seal(row, RightA);
        }).ToList();
        h.User.OnGet = _ => UserClientFake.Page([person, .. rows]);

        var read = await h.Reader().ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().HaveCount(202);
        h.EngineRows.Reads.Select(r => r.Count).Should().Equal(200, 1);
        h.EngineRows.Reads.SelectMany(r => r).Should().BeEquivalentTo(rows.Select(r => Guid.Parse(r["sprk_eventid"]!.GetValue<string>())));
    }

    [Theory(DisplayName = "405ad: a row with any engine mark the caller can read is asked about")]
    [InlineData("sprk_source")]
    [InlineData("sprk_rulekey")]
    [InlineData("sprk_ruleversion")]
    [InlineData("sprk_releaseid")]
    [InlineData("sprk_contenthash")]
    [InlineData("_sprk_engineright_value")]
    public async Task ARowWithAnyEngineMark_IsAskedAbout(string mark)
    {
        var h = await TimelineHarness.CreateAsync();
        var row = TimelineHarness.Action(RightA, GrantAction, GrantedPatentFixtures.GrantedCode, "2026-06-01");
        row[mark] = mark == "sprk_source" ? 5 : mark == "sprk_ruleversion" ? "1" : mark.StartsWith('_') ? Hidden.ToString() : "x";
        h.User.OnGet = _ => UserClientFake.Page([row]);

        var read = await h.Reader().ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle().Which.RightId.Should().Be(RightA);
        h.EngineRows.Reads.Should().ContainSingle().Which.Should().Equal(GrantAction);
    }

    [Fact(DisplayName = "405ad: of the application's read only the right is used: every other value shown is the caller's, and none is logged")]
    public async Task OnlyTheRight_IsTakenFromTheApplicationsRead()
    {
        using var fixtures = new GrantedPatentFixtures((RightA, "2026-06-01"));
        var (h, store) = await StoreAsync(fixtures);
        store.Add(h.EngineRows.Seal(EngineAction(), RightA, before: e =>
        {
            e["sprk_eventtypecode"] = "APPLICATION.CODE";
            e["sprk_rulekey"] = "APPLICATION-RULE";
            e["sprk_eventname"] = "application name";
            e["sprk_basedate"] = new DateTime(2031, 1, 31);
        }));

        var timeline = (await h.Service().GetRightAsync(RightA, false, TimelineHarness.Caller, CancellationToken.None)).Value!;

        timeline.Entries.Should().ContainSingle().Which.Should().Match<TimelineEntry>(e => e.EventId == PaidAction && e.Date == "2029-12-01" && e.RuleKey == "US-PAT-MAINT-FEE");
        (JsonSerializer.Serialize(timeline) + string.Join('\n', h.ReaderLog.Lines)).ToUpperInvariant().Should().NotContain("APPLICATION").And.NotContain("2031-01-31");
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

    private const string FeeRule = "US-PAT-MAINT-FEE";

    /// <summary>An engine Task of <see cref="FeeRule"/> under <see cref="GrantAction"/>: created at <paramref name="created"/>, stamped <paramref name="stamped"/> (a re-stamp by recalculation moves only the stamp).</summary>
    private static ActualEvent BlockTask(string block, string member, int created, int stamped) => new(
        Guid.NewGuid(), RightA, ActualEventKind.Task, "PAT.MAINT.FEE", null, 659490001, null, new NodaTime.LocalDate(2029, 12, 3), null, null,
        true, FeeRule, stamped, member, block, GrantAction,
        Spaarke.Rules.Plans.IntentId.Compute(GrantAction.ToString("D"), FeeRule, created, Spaarke.Rules.Plans.IntentKind.CreateTask, member));

    [Fact(DisplayName = "4360: a block whose Tasks recalculation partly re-stamped is one block, grouped by the version that created the rows")]
    public void OpenBlocks_APartlyRestampedBlock_IsOneBlock()
    {
        var blocks = TimelineService.OpenBlocksOf([
            BlockTask("blk", "period:1/due", created: 1, stamped: 2),
            BlockTask("blk", "period:1/window", created: 1, stamped: 1),
            BlockTask("blk", "period:1/final", created: 1, stamped: 3),
        ]);

        var block = blocks.Should().ContainSingle("a re-stamp moves the stamp, never the version that created the row").Subject;
        block.BlockId.Should().Be("blk");
        block.RuleVersion.Should().Be(1);
        block.Members.Select(m => m.MemberKey).Should().Equal("period:1/due", "period:1/final", "period:1/window");
    }

    [Fact(DisplayName = "4360: the caller's events read carries each Task's intent key, which is what the creating version is read from")]
    public async Task ActualEventReader_CarriesTheIntentKey()
    {
        var store = new FetchXmlEventStore();
        var user = new UserClientFake { OnGet = store.Answer };
        var row = TimelineHarness.EngineTask(RightA, EngineTaskId, "PAT.MAINT.FEE", FeeRule, 2, "period:1/due", "blk", "2029-12-03", sourceAction: GrantAction);
        row["sprk_intentkey"] = "sha256:intent-1";
        store.Add(row);

        var read = await new ActualEventReader(user, new EngineRowsFake().Mock.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ActualEventReader>.Instance).ReadAsync([RightA], CancellationToken.None);

        read.Events.Should().ContainSingle(e => e.EventId == EngineTaskId).Which.IntentKey.Should().Be("sha256:intent-1");
    }

    [Fact(DisplayName = "4360 must-not-fire: rows created by two different versions stay two blocks, even when both carry the same stamp")]
    public void OpenBlocks_TwoCreatingVersions_StayTwoBlocks()
    {
        var blocks = TimelineService.OpenBlocksOf([
            BlockTask("blk", "period:1/due", created: 1, stamped: 2),
            BlockTask("blk", "period:1/window", created: 2, stamped: 2),
        ]);

        blocks.Select(b => b.RuleVersion).Should().Equal(1, 2);
        blocks.Should().OnlyContain(b => b.Members.Count == 1);
    }

    [Fact(DisplayName = "4360: a Task whose intent key does not bind to its Action keeps its stamped version (the timeline does not drop a row the caller can read)")]
    public void OpenBlocks_ATaskWithNoReadableIntentKey_KeepsItsStampedVersion()
    {
        var plain = BlockTask("blk", "period:1/due", created: 1, stamped: 1) with { IntentKey = null };
        var restamped = BlockTask("blk", "period:1/window", created: 1, stamped: 2) with { IntentKey = "sha256:not-its-key" };

        var blocks = TimelineService.OpenBlocksOf([plain, restamped]);

        blocks.Select(b => b.RuleVersion).Should().Equal(1, 2);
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

    // ── a national part of a European patent, read by IP's own fact source (task 405am) ──────────────────────────

    private static readonly Guid NationalPart = Guid.Parse("5b1c2d3e-0000-4000-8000-000000000a01");
    private static readonly Guid NationalPartFamily = Guid.Parse("5b1c2d3e-0000-4000-8000-000000000a10");
    private static readonly Guid EuropeanParent = Guid.Parse("5b1c2d3e-0000-4000-8000-000000000a02");

    [Fact(DisplayName = "405am: a national part shows renewal dates with a parent the reader can read; with a parent the reader cannot read, and with none, the answer is the same")]
    public async Task Timeline_ParentNotReadableOrAbsent_GivesTheSameAnswer()
    {
        // The German yearly fee rules as authored: the rule for a national part tests the filing type of the parent.
        var release = RulesReleaseFiles.Of(NationalPartReleaseFiles());

        var (readable, _) = await NationalPartTimelineAsync(release, hasParent: true, parentReadable: true);
        var (notReadable, askedWhenNotReadable) = await NationalPartTimelineAsync(release, hasParent: true, parentReadable: false);
        var (absent, askedWhenAbsent) = await NationalPartTimelineAsync(release, hasParent: false, parentReadable: false);

        readable.Entries.Should().Contain(e => e.Source == TimelineSources.Projected && e.Kind == "RenewalPeriod" && e.RuleKey == "DE-PAT-ANNUITY-VALIDATION");
        readable.Projection!.Diagnostics.GetRawText().Should().NotContain("NoRenewalRule");

        askedWhenNotReadable.Should().Contain(EuropeanParent, "the test's premise: the right has a parent, and the reader's access to it was asked");
        askedWhenAbsent.Should().NotContain(EuropeanParent);
        JsonSerializer.Serialize(notReadable).Should().Be(JsonSerializer.Serialize(absent));

        // The recorded Action, no renewal date, and one diagnostic: the authored rule was asked and names the fact of the parent it did not find.
        notReadable.Entries.Should().ContainSingle().Which.Source.Should().Be(TimelineSources.Actual);
        var said = notReadable.Projection!.Diagnostics.EnumerateArray().Should().ContainSingle().Subject;
        said.GetProperty("kind").GetString().Should().Be("MissingFact");
        said.GetProperty("ruleKey").GetString().Should().Be("DE-PAT-ANNUITY-VALIDATION");
        said.GetProperty("missingFacts").EnumerateArray().Select(f => f.GetString()).Should().Contain("asset.parent.filingTypeCode");
    }

    [Fact(DisplayName = "A caller without Read on the renewal table has the same timeline with and without renewal rows; one with it has the dates that follow from them")]
    public async Task Timeline_WithoutReadOnTheRenewalTable_IsTheSame_WithAndWithoutRows()
    {
        var release = RulesReleaseFiles.Of(NationalPartReleaseFiles());
        async Task<RightTimelineResponse> TimelineAsync(bool paid, bool mayReadTheTable) =>
            (await NationalPartTimelineAsync(release, hasParent: true, parentReadable: true, paid, mayReadTheTable)).Timeline;

        var (withRow, withoutRow) = (await TimelineAsync(paid: true, mayReadTheTable: false), await TimelineAsync(paid: false, mayReadTheTable: false));

        JsonSerializer.Serialize(withRow).Should().Be(JsonSerializer.Serialize(withoutRow));
        withRow.Entries.Should().NotContain(e => e.Kind == "RenewalPeriod", "no date is planned from a history the caller may not read");
        var (allowedPaid, allowedNone) = (await TimelineAsync(paid: true, mayReadTheTable: true), await TimelineAsync(paid: false, mayReadTheTable: true));
        allowedPaid.Entries.Should().Contain(e => e.Kind == "RenewalPeriod", "the control");
        JsonSerializer.Serialize(allowedPaid).Should().NotBe(JsonSerializer.Serialize(allowedNone), "the control: the row changes what a caller who may read it sees");
    }

    [Theory(DisplayName = "The family timeline is given to a caller without Read on a reinstatement's Decision Record that cannot be checked now, and fails for one with it")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task FamilyTimeline_ARecordTheCallerMayNotRead_IsNotChecked(bool lookupFault, bool ofTheParent)
    {
        var release = RulesReleaseFiles.Of(NationalPartReleaseFiles());
        async Task<TimelineResult<FamilyTimelineResponse>> FamilyAsync(bool mayReadTheRecord)
        {
            Guid record = default;
            var (h, probe) = await NationalPartHarnessAsync(release, hasParent: true, parentReadable: true, paid: true, mayReadRenewals: true,
                scenario => record = IpReinstatementSamples.StoreUndecidable(
                    scenario.World, IpReinstatementSamples.Facts(ofTheParent ? EuropeanParent : NationalPart, 3), lookupFault).Id,
                IpReinstatementSamples.BffIds(lookupFault));
            probe.AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_decisionrecords", record, mayReadTheRecord ? AccessRights.Read : AccessRights.None);
            h.Families = new FamilySourceFake(FamilyMembersResult.Found([NationalPart]));
            return await h.Service().GetFamilyAsync(NationalPartFamily, includeProjected: true, IpFactHarness.UserPrincipal(), CancellationToken.None);
        }

        var result = await FamilyAsync(mayReadTheRecord: false);

        result.Refusal.Should().BeNull();
        result.Value!.Members.Should().ContainSingle();
        var allowed = () => FamilyAsync(mayReadTheRecord: true);
        await allowed.Should().ThrowAsync<InvalidOperationException>("a failed read for a caller who may read the record");
    }

    /// <summary>The newest release's catalogs, calendars and parameters, with the authored German yearly fee rules.</summary>
    private static List<ReleaseFile> NationalPartReleaseFiles()
    {
        var content = Path.GetDirectoryName(RulesReleaseFiles.ReleasesFolder)!;
        return JsonNode.Parse(RulesReleaseFiles.Committed("2027.Q1-full-draft2").Bundle)!["artifacts"]!.AsArray()
            .Where(a => a!["kind"]!.GetValue<string>() != "rule")
            .Select(a => new ReleaseFile(a!["kind"]!.GetValue<string>(), a["content"]!.ToJsonString()))
            .Concat(Directory.EnumerateFiles(Path.Combine(content, "drafts", "authored", "rules", "DE", "PAT-ANNUITY"), "*.json")
                .Order(StringComparer.Ordinal)
                .Select(file => new ReleaseFile("rule", File.ReadAllText(file))))
            .ToList();
    }

    /// <summary>
    /// The timeline of a granted German national part, its facts read by <see cref="IpFactResolver"/> over <see cref="IpFactSource"/> from stored rows,
    /// and the rights whose access the source asked about.
    /// </summary>
    private static async Task<(RightTimelineResponse Timeline, IReadOnlyList<Guid> Asked)> NationalPartTimelineAsync(
        (byte[] Bundle, byte[] Manifest) release, bool hasParent, bool parentReadable, bool paid = false, bool mayReadRenewals = true)
    {
        var (h, probe) = await NationalPartHarnessAsync(release, hasParent, parentReadable, paid, mayReadRenewals);

        var result = await h.Service().GetRightAsync(NationalPart, includeProjected: true, IpFactHarness.UserPrincipal(), CancellationToken.None);

        result.Refusal.Should().BeNull();
        return (result.Value!, probe.AppOnlyCalls.Where(c => c.EntitySet == "sprk_iprights").Select(c => c.RecordId).ToList());
    }

    /// <summary>The harness of <see cref="NationalPartTimelineAsync"/>, with what <paramref name="alsoStore"/> adds, and the access double.</summary>
    private static async Task<(TimelineHarness Harness, CallerRecordAccessProbeDouble Probe)> NationalPartHarnessAsync(
        (byte[] Bundle, byte[] Manifest) release, bool hasParent, bool parentReadable, bool paid, bool mayReadRenewals,
        Action<IpFactsScenario>? alsoStore = null, IReadOnlySet<Guid>? bffApplicationIds = null)
    {
        var scenario = new IpFactsScenario();
        var rows = scenario.World;
        var (family, german, european, validation, application, granted) =
            (NationalPartFamily, Guid.Parse("5b1c2d3e-0000-4000-8000-000000000a11"), Guid.Parse("5b1c2d3e-0000-4000-8000-000000000a12"),
                Guid.Parse("5b1c2d3e-0000-4000-8000-000000000a13"), Guid.Parse("5b1c2d3e-0000-4000-8000-000000000a14"), Guid.Parse("5b1c2d3e-0000-4000-8000-000000000a15"));
        rows.Add("sprk_countryregion_ref", german, ("sprk_st3code", "DE"), ("sprk_officekind", InMemoryEntityWorld.Opt(100000000)));
        rows.Add("sprk_countryregion_ref", european, ("sprk_st3code", "EP"), ("sprk_officekind", InMemoryEntityWorld.Opt(100000001)));
        foreach (var (id, code, route) in new[] { (validation, "XX-PAT-VAL", 659490006), (application, "EP-PAT-APP", 659490003) })
        {
            rows.Add("sprk_ipfilingtype_ref", id, ("sprk_code", code), ("sprk_route", InMemoryEntityWorld.Opt(route)),
                ("sprk_filingkind", InMemoryEntityWorld.Opt(659490000)), ("sprk_subtype", InMemoryEntityWorld.Opt(659490000)),
                ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
        }

        rows.Add("sprk_ipstage_ref", granted, ("sprk_code", "GRANTED"), ("sprk_lifecycle", InMemoryEntityWorld.Opt(659490002)),
            ("sprk_st27state", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
        rows.Add("sprk_ipfamily", family, ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)));
        void AddGranted(Guid right, Guid filingType, Guid office, Guid? parent) => scenario.AddRight(right, family, "2020-03-15",
            ("sprk_filingtypeid", InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", filingType)), ("sprk_officeid", InMemoryEntityWorld.Ref("sprk_countryregion_ref", office)),
            ("sprk_stageid", InMemoryEntityWorld.Ref("sprk_ipstage_ref", granted)), ("sprk_lifecycle", InMemoryEntityWorld.Opt(659490002)),
            ("sprk_grantdate", InMemoryEntityWorld.Day("2024-05-15")), ("sprk_parentrightid", parent is { } id ? InMemoryEntityWorld.Ref("sprk_ipright", id) : null));
        AddGranted(NationalPart, validation, german, hasParent ? EuropeanParent : null);
        if (hasParent)
            AddGranted(EuropeanParent, application, european, null);
        if (paid)
        {
            var row = IpRenewalHistoryCases.Row(NationalPart, 8, IpFactCodes.OutcomePaid);
            rows.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray());
            rows.Row("sprk_ipright", NationalPart)["sprk_nextrenewaldate"] = InMemoryEntityWorld.Day("2028-03-31");
        }

        alsoStore?.Invoke(scenario);
        var probe = (mayReadRenewals ? scenario.WithRenewals(new CallerRecordAccessProbeDouble()) : new CallerRecordAccessProbeDouble())
            .AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_ipfamilies", family, AccessRights.Read)
            .AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_iprights", NationalPart, AccessRights.Read)
            .AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_iprights", EuropeanParent, parentReadable ? AccessRights.Read : AccessRights.None);
        var entities = rows.Entities.Object;
        var runs = new IpWizardRunWriter(entities, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance);

        var h = await TimelineHarness.CreateAsync(importRelease: false);
        (await h.Rig.Store.ImportAsync(release.Bundle, release.Manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        h.Inner = new IpFactResolver(
            new IpFactSource(entities, probe, runs, IpReinstatementSamples.Reader(entities, bffApplicationIds: bffApplicationIds), NullLogger<IpFactSource>.Instance),
            NullLogger<IpFactResolver>.Instance);
        h.User.OnGet = _ => UserClientFake.Page([TimelineHarness.Action(NationalPart, GrantAction, "ASSET.GRANT.RECORDED", "2024-05-15")]);
        return (h, probe);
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
