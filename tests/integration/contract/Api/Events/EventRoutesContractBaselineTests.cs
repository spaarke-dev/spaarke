using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.Integration.Contract.Signals;
using Xunit;
using EventStatusCode = Spaarke.Dataverse.EventStatusCode;
using EventsAuthHost = Sprk.Bff.Api.Tests.Api.Events.EventEndpointsAuthorizationContractTests.EventsAuthHost;

namespace Sprk.Bff.Api.Tests.Api.Events;

/// <summary>
/// spaarkeai-mcp-bff-api-r2 task 006 (spec FR-07, MUST "REST bytes unchanged"): the frozen bytes of the four event routes the
/// events capability takes over - list, get, create and complete - recorded against the UNCHANGED <c>EventEndpoints</c> before
/// the extraction and kept unchanged after it. Each case is one golden file under <c>contract/Api/Events/Baselines/</c> holding
/// the status, the Content-Type and the body bytes (<see cref="GoldenContract"/>; a missing file fails, a baseline is never
/// rewritten to make a refactor pass).
/// </summary>
/// <remarks>
/// <para><b>What is real.</b> The REAL <c>MapEventEndpoints</c> (routing, <c>RequireAuthorization</c>, binding, the validation and
/// record-access filters, the handlers, the JSON writer) and the REAL <c>RecordCreationService</c> on
/// <see cref="EventEndpointsAuthorizationContractTests.EventsAuthHost"/>, doubled only at the module boundaries that suite already
/// doubles (the caller-rights probe, the event and catalog Dataverse services, the owner resolver). Every id and date is fixed, so
/// the bytes are the same on every run.</para>
/// <para><b>Normalised, and only these.</b> <c>traceId</c> / <c>correlationId</c> (GoldenContract); the create's <c>createdOn</c>
/// and the complete's <c>actionTimestamp</c> (each the server's clock at the request); the create's new id (minted by the service),
/// replaced by <c>&lt;guid-N&gt;</c>, and its <c>Location</c> header, asserted to name that same id.</para>
/// <para><b>Not applicable.</b> No 404 on the list or the create (neither names a record by route); no 400 on get or complete (the
/// <c>{id:guid}</c> route constraint answers a malformed id before any handler) and no 403 on get (Read is all it needs, and no
/// Read is the uniform 404).</para>
/// </remarks>
public sealed class EventRoutesContractBaselineTests
{
    private const string Area = "Events";
    private const string EventsSet = "sprk_events";
    private const string AnalysesSet = "sprk_analysises";
    private const string MattersSet = "sprk_matters";
    private const string CreateEventPrivilege = "prvCreatesprk_Event";

    private static readonly Guid FirstEvent = Guid.Parse("e0060000-0000-4000-8000-0000000000a1");
    private static readonly Guid SecondEvent = Guid.Parse("e0060000-0000-4000-8000-0000000000a2");
    private static readonly Guid EventType = Guid.Parse("e0060000-0000-4000-8000-0000000000e1");
    private static readonly Guid Matter = Guid.Parse("e0060000-0000-4000-8000-0000000000b1");
    private static readonly Guid Analysis = Guid.Parse("e0060000-0000-4000-8000-0000000000c1");

    private static readonly string[] CreatedOn = ["createdOn"];
    private static readonly string[] ActionTimestamp = ["actionTimestamp"];

    // ── helpers ───────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<GoldenContract.Observed> SendAsync(EventsAuthHost host, HttpRequestMessage request, bool authenticated = true)
    {
        using var response = await host.SendAsync(request, authenticated, withToken: authenticated);
        return await GoldenContract.ObserveAsync(response);
    }

    /// <summary>Asserts the case produced the status and reason code it is named for, then compares it with its golden file.</summary>
    private static void Verify(
        string caseName, GoldenContract.Observed observed, int status, string? reasonCode = null, string[]? clockFields = null,
        bool generatedGuids = false)
    {
        observed.Status.Should().Be(status, observed.Body);
        if (reasonCode is not null)
        {
            JsonDocument.Parse(observed.Body).RootElement.GetProperty("reasonCode").GetString().Should().Be(reasonCode, observed.Body);
        }

        var body = observed.Body;
        foreach (var field in clockFields ?? [])
        {
            body = Regex.Replace(body, "(\"" + field + "\"\\s*:\\s*)\"[^\"]*\"", "$1\"" + GoldenContract.VolatilePlaceholder + "\"", RegexOptions.CultureInvariant);
        }

        GoldenContract.AssertMatches(caseName, observed with { Body = body }, generatedGuids, Area);
    }

    private static EventEntity Event(Guid id, string name, int statusCode = EventStatusCode.Open) => new()
    {
        Id = id,
        Name = name,
        Description = "Prepare the hearing bundle",
        EventTypeId = EventType,
        EventTypeName = "Deadline",
        StateCode = EventStatusCode.GetStateCode(statusCode),
        StatusCode = statusCode,
        BaseDate = new DateOnly(2026, 11, 2),
        DueDate = new DateOnly(2026, 12, 1),
        FinalDueDate = new DateOnly(2026, 12, 15),
        ApprovedDate = new DateOnly(2026, 11, 3),
        MeetingDate = new DateOnly(2026, 11, 20),
        Priority = EventPriority.High,
        Source = 0,
        RegardingRecordId = Matter.ToString("D"),
        RegardingRecordName = "Acme v Beta",
        RegardingRecordType = 1,
        CreatedOn = new DateTime(2026, 11, 1, 9, 30, 0, DateTimeKind.Utc),
        ModifiedOn = new DateTime(2026, 11, 4, 16, 45, 0, DateTimeKind.Utc),
    };

    private static void ListAnswers(EventsAuthHost host, EventEntity[] items, int totalCount) =>
        host.Events.Setup(e => e.QueryEventsAsCallerAsync(
                It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<EventOwnershipScope?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((items, totalCount));

    private static HttpRequestMessage List(string query = "") => new(HttpMethod.Get, "/api/v1/events" + query);

    private static HttpRequestMessage Get(Guid id) => new(HttpMethod.Get, $"/api/v1/events/{id}");

    private static HttpRequestMessage Complete(Guid id) => new(HttpMethod.Post, $"/api/v1/events/{id}/complete");

    private static HttpRequestMessage Create(object body) =>
        new(HttpMethod.Post, "/api/v1/events") { Content = JsonContent.Create(body) };

    // ══════════════════════════════════════════════════════════════════════════════════════════════════════════
    // GET /api/v1/events
    // ══════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task List_200_APageOfTheCallersEvents()
    {
        await using var host = await EventsAuthHost.StartAsync();
        ListAnswers(host, [Event(FirstEvent, "Hearing prep"), Event(SecondEvent, "File the brief")], totalCount: 7);

        Verify("list.200", await SendAsync(host, List("?status=open&pageSize=2")), 200);
    }

    [Fact]
    public async Task List_200_ATypeWithNoRecordTypeRow_IsAnEmptyPage()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.RecordTypes.Setup(r => r.QueryRecordTypeRefAsync("sprk_budget", It.IsAny<CancellationToken>())).ReturnsAsync((Entity?)null);

        Verify("list.200.no-type-row", await SendAsync(host, List("?regardingRecordType=7")), 200);
    }

    [Fact]
    public async Task List_400_ARegardingIdThatIsNotAGuid()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("list.400.regarding-id", await SendAsync(host, List("?regardingRecordId=abc")), 400);
    }

    [Fact]
    public async Task List_400_ARegardingTypeOutOfRange()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("list.400.regarding-type", await SendAsync(host, List("?regardingRecordType=9")), 400);
    }

    [Fact]
    public async Task List_400_APriorityNotInTheOptionSet()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("list.400.priority", await SendAsync(host, List("?priority=2")), 400);
    }

    [Fact]
    public async Task List_400_APageWindowPastTheDataverseLimit()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("list.400.window", await SendAsync(host, List("?pageNumber=51&pageSize=100")), 400);
    }

    [Fact]
    public async Task List_403_ACallerWithNoDataverseUser()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Caller.Setup(c => c.ResolveAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sprk.Bff.Api.Services.Ai.Context.CallerSystemUserResolution.Unresolved("no-matching-systemuser"));

        Verify("list.403.caller-unresolved", await SendAsync(host, List()), 403, "sdap.access.deny.caller_unresolved");
    }

    [Fact]
    public async Task List_401_NoCaller()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("list.401", await SendAsync(host, List(), authenticated: false), 401);
    }

    [Fact]
    public async Task List_500_TheQueryFaults()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Events.Setup(e => e.QueryEventsAsCallerAsync(
                It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<EventOwnershipScope?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Dataverse unavailable"));

        Verify("list.500", await SendAsync(host, List()), 500);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════════════════
    // GET /api/v1/events/{id}
    // ══════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Get_200_AReaderGetsTheEvent()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Hearing prep"));

        Verify("get.200", await SendAsync(host, Get(FirstEvent)), 200);
    }

    [Fact]
    public async Task Get_404_ACallerWithoutRead()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("get.404.no-read", await SendAsync(host, Get(FirstEvent)), 404, "sdap.access.deny.record_unavailable");
    }

    [Fact]
    public async Task Get_404_AReadableEventTheReadDoesNotFind()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync((EventEntity?)null);

        Verify("get.404.not-found", await SendAsync(host, Get(FirstEvent)), 404, "sdap.access.deny.record_unavailable");
    }

    [Fact]
    public async Task Get_500_TheReadFaults()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("Dataverse unavailable"));

        Verify("get.500", await SendAsync(host, Get(FirstEvent)), 500);
    }

    [Fact]
    public async Task Get_401_NoCaller()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("get.401", await SendAsync(host, Get(FirstEvent), authenticated: false), 401);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════════════════
    // POST /api/v1/events
    // ══════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Create_201_AnEventFiledUnderNothing()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        host.CaptureCreates();

        using var response = await host.SendAsync(Create(new { subject = "Hearing prep" }));
        var observed = await GoldenContract.ObserveAsync(response);

        Verify("create.201", observed, 201, clockFields: CreatedOn, generatedGuids: true);
        var id = JsonDocument.Parse(observed.Body).RootElement.GetProperty("id").GetGuid();
        response.Headers.Location!.ToString().Should().Be($"/api/v1/events/{id}");
    }

    [Fact]
    public async Task Create_201_AnEventFiledUnderAnAnalysis()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        host.Probe.Grant(AnalysesSet, Analysis, AccessRights.Read | AccessRights.AppendTo);
        host.Entities.Setup(e => e.GetEntitySetNameAsync("sprk_analysis", It.IsAny<CancellationToken>())).ReturnsAsync(AnalysesSet);
        host.Entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync(MattersSet);
        host.RecordTypes.Setup(r => r.QueryRecordTypeRefAsync("sprk_analysis", It.IsAny<CancellationToken>())).ReturnsAsync((Entity?)null);
        host.Entities.Setup(e => e.RetrieveAsync("sprk_analysis", Analysis, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_analysis", Analysis) { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter) });
        host.CaptureCreates();

        using var response = await host.SendAsync(Create(new { subject = "Review", regardingRecordType = 3, regardingRecordId = Analysis }));
        var observed = await GoldenContract.ObserveAsync(response);

        Verify("create.201.regarding", observed, 201, clockFields: CreatedOn, generatedGuids: true);
        var id = JsonDocument.Parse(observed.Body).RootElement.GetProperty("id").GetGuid();
        response.Headers.Location!.ToString().Should().Be($"/api/v1/events/{id}");
    }

    [Fact]
    public async Task Create_400_NoSubject()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("create.400.subject", await SendAsync(host, Create(new { subject = " " })), 400);
    }

    [Fact]
    public async Task Create_400_APriorityNotInTheOptionSet()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("create.400.priority", await SendAsync(host, Create(new { subject = "Hearing", priority = 3 })), 400);
    }

    [Fact]
    public async Task Create_400_HalfARegarding()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("create.400.half-regarding", await SendAsync(host, Create(new { subject = "Hearing", regardingRecordType = 1 })), 400);
    }

    [Fact]
    public async Task Create_400_AScheduledEndBeforeItsStart()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("create.400.dates", await SendAsync(host, Create(new { subject = "Hearing", scheduledStart = "2026-12-02", scheduledEnd = "2026-12-01" })), 400);
    }

    [Fact]
    public async Task Create_403_WithoutTheCreatePrivilege()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("create.403.privilege", await SendAsync(host, Create(new { subject = "Hearing" })), 403, "sdap.access.deny.insufficient_privilege");
    }

    [Fact]
    public async Task Create_403_WithoutAppendToOnTheRegarding()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        host.Probe.Grant(MattersSet, Matter, AccessRights.Read | AccessRights.Write);
        host.Entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync(MattersSet);

        Verify("create.403.rights", await SendAsync(host, Create(new { subject = "Hearing", regardingRecordType = 1, regardingRecordId = Matter })),
            403, "sdap.access.deny.insufficient_rights");
    }

    [Fact]
    public async Task Create_409_NoOwnerResolves()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        host.CaptureCreates();
        host.Ownership.TeamId = null;

        Verify("create.409.owner", await SendAsync(host, Create(new { subject = "Hearing prep" })), 409);
    }

    [Fact]
    public async Task Create_401_NoCaller()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("create.401", await SendAsync(host, Create(new { subject = "Hearing" }), authenticated: false), 401);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════════════════
    // POST /api/v1/events/{id}/complete
    // ══════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static void CompletesAndLogs(EventsAuthHost host, Guid id)
    {
        host.Events.Setup(e => e.UpdateEventStatusAsync(id, EventStatusCode.Completed, It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        host.Events.Setup(e => e.CreateEventLogAsync(id, EventLogAction.Completed, It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.Parse("e0060000-0000-4000-8000-0000000000f1"));
    }

    [Fact]
    public async Task Complete_200_AWriterCompletesOpenWork()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Hearing prep"));
        CompletesAndLogs(host, FirstEvent);

        Verify("complete.200", await SendAsync(host, Complete(FirstEvent)), 200, clockFields: ActionTimestamp);
    }

    // rules-engine task 405b (#4428, uac-r2 ruling 2026-12-22): no baseline file - these answers are new, asserted here.

    [Theory(DisplayName = "405b must-fire: completing a renewal due or grace Task is 409 rules.close.use_closure_route, after the access check; nothing is written")]
    [InlineData(TestInfrastructure.RenewalStampReads.RenewalDue)]
    [InlineData(TestInfrastructure.RenewalStampReads.RenewalGrace)]
    public async Task Complete_ARenewalTask_Is409UseClosureRoute(string member)
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Renewal"));
        host.RenewalStamps.MemberKeys[FirstEvent] = member;

        var observed = await SendAsync(host, Complete(FirstEvent));

        observed.Status.Should().Be(409, observed.Body);
        JsonDocument.Parse(observed.Body).RootElement.GetProperty("reasonCode").GetString().Should().Be("rules.close.use_closure_route");
        observed.Body.Should().NotContain(member).And.NotContain(FirstEvent.ToString("D"));
        NotCompleted(host);
    }

    [Theory(DisplayName = "405b must-fire (uac-r2, 2026-12-23): the 409 says where a renewal Task is completed, or, when its Action was deleted, that it can't be closed any more and who can delete it")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Complete_ARenewalTask_SaysWhatWorks(bool actionGone)
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Renewal"));
        host.RenewalStamps.MemberKeys[FirstEvent] = TestInfrastructure.RenewalStampReads.RenewalDue;
        if (actionGone)
            host.RenewalStamps.ActionGone.Add(FirstEvent);

        var observed = await SendAsync(host, Complete(FirstEvent));

        observed.Status.Should().Be(409, observed.Body);
        var detail = JsonDocument.Parse(observed.Body).RootElement.GetProperty("detail").GetString();
        detail.Should().Be(actionGone
            ? "This task was not completed: this renewal task no longer names the Action it came from (deleted or removed), so it can't be closed any more; someone who may delete records can delete it."
            : "This task was not completed: a renewal task is completed in the docket task list with Close, so that its payment is recorded and its next period is planned.");
        NotCompleted(host);
    }

    [Fact(DisplayName = "405d must-fire: completing a notice on a right is 409 under its own code, title and words, which do not speak of a renewal; nothing is written")]
    public async Task Complete_ARightNotice_Is409()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Notice"));
        host.RenewalStamps.MemberKeys[FirstEvent] = "notice:sample-a:s1";

        var observed = await SendAsync(host, Complete(FirstEvent));

        observed.Status.Should().Be(409, observed.Body);
        var problem = JsonDocument.Parse(observed.Body).RootElement;
        problem.GetProperty("reasonCode").GetString().Should().Be("rules.close.use_closure_route.notice");
        problem.GetProperty("title").GetString().Should().Be("Task closed in the docket");
        problem.GetProperty("detail").GetString().Should().Be(
            "This task was not completed: this task is completed in the docket task list with Close, so that its close is recorded.");
        NotCompleted(host);
    }

    [Theory(DisplayName = "#4428 must-fire: completing an engine Task whose type records an Action is 409 rules.close.use_closure_route, in both positions of the renewals switch, with a title and words that do not speak of a renewal; nothing is written")]
    [InlineData(TestInfrastructure.RenewalStampReads.RecordsAnAction, false, true, "This task was not completed. It has to be completed in the docket task list in Spaarke with Close, so that its next steps are started.")]
    [InlineData(TestInfrastructure.RenewalStampReads.RecordsAnAction, false, false, "This task was not completed. It has to be completed in the docket task list in Spaarke with Close, so that its next steps are started.")]
    [InlineData(TestInfrastructure.RenewalStampReads.RecordsAnAction, true, true, "This task was not completed: this task no longer names the Action it came from (deleted or removed), so it can't be closed any more; someone who may delete records can delete it.")]
    [InlineData(null, false, true, "This task was not completed. It has no task type, so it can't be completed.")]
    public async Task Complete_ATaskThatRecordsAnAction_Is409(string? type, bool actionGone, bool renewalsOn, string detail)
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Reply"));
        host.RenewalStamps.MemberKeys[FirstEvent] = TestInfrastructure.RenewalStampReads.BlockMember;
        host.RenewalStamps.TypeCodes[FirstEvent] = type;
        host.RenewalStamps.RenewalsOn = renewalsOn;
        if (actionGone)
            host.RenewalStamps.ActionGone.Add(FirstEvent);

        var observed = await SendAsync(host, Complete(FirstEvent));

        observed.Status.Should().Be(409, observed.Body);
        var problem = JsonDocument.Parse(observed.Body).RootElement;
        problem.GetProperty("reasonCode").GetString().Should().Be("rules.close.use_closure_route");
        problem.GetProperty("title").GetString().Should().Be("Task can't be completed here");
        problem.GetProperty("detail").GetString().Should().Be(detail);
        observed.Body.Should().NotContain(TestInfrastructure.RenewalStampReads.TheAction).And.NotContain(TestInfrastructure.RenewalStampReads.RecordsAnAction)
            .And.NotContain(FirstEvent.ToString("D"));
        NotCompleted(host);
    }

    [Theory(DisplayName = "#4428 fail closed: completing an engine Task with no release in force, or when its read faults, is 503 and nothing is written")]
    [InlineData(TestInfrastructure.RenewalStampReads.ReleaseRead.None)]
    [InlineData(TestInfrastructure.RenewalStampReads.ReleaseRead.Faults)]
    public async Task Complete_WithoutARelease_Is503(TestInfrastructure.RenewalStampReads.ReleaseRead release)
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Reply"));
        host.RenewalStamps.MemberKeys[FirstEvent] = TestInfrastructure.RenewalStampReads.BlockMember;
        host.RenewalStamps.Release = release;

        var observed = await SendAsync(host, Complete(FirstEvent));

        observed.Status.Should().Be(503, observed.Body);
        JsonDocument.Parse(observed.Body).RootElement.GetProperty("reasonCode").GetString().Should().Be("rules.close.use_closure_route.check_unavailable");
        JsonDocument.Parse(observed.Body).RootElement.GetProperty("title").GetString().Should().Be("Task check unavailable");
        observed.Body.Should().NotContain("secret-detail");
        NotCompleted(host);
    }

    [Theory(DisplayName = "#4428 must-not-fire: a held item (no Task type, awaiting a person's confirmation) completes on this route as before, in both positions of the renewals switch, with no read of the release")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Complete_AHeldItem_Is200(bool renewalsOn)
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Confirm: reply"));
        host.RenewalStamps.MemberKeys[FirstEvent] = TestInfrastructure.RenewalStampReads.BlockMember;
        host.RenewalStamps.TypeCodes[FirstEvent] = null;
        host.RenewalStamps.ConfirmationStates[FirstEvent] = (int)Sprk.Bff.Api.Services.Rules.Execution.EngineConfirmationState.Pending;
        host.RenewalStamps.RenewalsOn = renewalsOn;
        CompletesAndLogs(host, FirstEvent);

        var observed = await SendAsync(host, Complete(FirstEvent));

        observed.Status.Should().Be(200, observed.Body);
        host.RenewalStamps.ReleaseReads.Should().Be(0);
    }

    [Fact(DisplayName = "#4428: the complete route's description says which Tasks are 409")]
    public async Task Complete_ItsDescription_SaysWhichTasksAre409()
    {
        await using var host = await EventsAuthHost.StartAsync();

        host.DeclaredDescription("CompleteEvent").Should().Contain(
            "A renewal task of the rules engine, and any engine task whose type records an Action on completion, is 409 rules.close.use_closure_route");
    }

    [Theory(DisplayName = "#4428 must-not-fire: an engine Task whose type records nothing when it is completed completes on this route as before")]
    [InlineData(TestInfrastructure.RenewalStampReads.RenewalInstruction)]
    [InlineData(TestInfrastructure.RenewalStampReads.BlockMember)]
    public async Task Complete_AnotherEngineTask_Is200(string member)
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Hearing prep"));
        host.RenewalStamps.MemberKeys[FirstEvent] = member;
        CompletesAndLogs(host, FirstEvent);

        (await SendAsync(host, Complete(FirstEvent))).Status.Should().Be(200);
    }

    [Fact(DisplayName = "405b switch off: completing a renewal Task on this route is 200 as before; its stamps are read once, for whether it is a notice on a right (task 405d)")]
    public async Task Complete_ARenewalTask_WhileRenewalsAreOff_Is200()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Renewal"));
        host.RenewalStamps.MemberKeys[FirstEvent] = TestInfrastructure.RenewalStampReads.RenewalDue;
        host.RenewalStamps.RenewalsOn = false;
        CompletesAndLogs(host, FirstEvent);

        (await SendAsync(host, Complete(FirstEvent))).Status.Should().Be(200);

        host.RenewalStamps.Asked.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b fail closed: a stamp read that faults is 503 and nothing is written")]
    public async Task Complete_WhenTheStampsCannotBeRead_Is503()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync(Event(FirstEvent, "Hearing prep"));
        host.RenewalStamps.Fault = new TimeoutException("secret-detail");

        var observed = await SendAsync(host, Complete(FirstEvent));

        observed.Status.Should().Be(503, observed.Body);
        JsonDocument.Parse(observed.Body).RootElement.GetProperty("reasonCode").GetString().Should().Be("rules.close.use_closure_route.check_unavailable");
        observed.Body.Should().NotContain("secret-detail");
        NotCompleted(host);
    }

    [Fact(DisplayName = "405b: the complete route declares every status it answers a renewal Task with")]
    public async Task Complete_DeclaresItsRenewalAnswers()
    {
        await using var host = await EventsAuthHost.StartAsync();

        host.DeclaredStatuses("CompleteEvent").Should().Contain([409, 503]).And.OnlyHaveUniqueItems();
    }

    [Theory(DisplayName = "405b access first (and #4428): a Task that is completed elsewhere and that the caller cannot read, or cannot write, answers exactly as an ordinary event, and neither its stamps nor the release are read")]
    [InlineData(false, TestInfrastructure.RenewalStampReads.RenewalDue)]
    [InlineData(true, TestInfrastructure.RenewalStampReads.RenewalDue)]
    [InlineData(false, TestInfrastructure.RenewalStampReads.BlockMember)]
    [InlineData(true, TestInfrastructure.RenewalStampReads.BlockMember)]
    public async Task Complete_ARenewalTask_WithoutAccess_AnswersAsAnOrdinaryOne(bool reader, string member)
    {
        await using var host = await EventsAuthHost.StartAsync();
        if (reader)
        {
            host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read);
            host.Probe.Grant(EventsSet, SecondEvent, AccessRights.Read);
        }

        host.RenewalStamps.MemberKeys[FirstEvent] = member;
        host.RenewalStamps.TypeCodes[FirstEvent] = TestInfrastructure.RenewalStampReads.RecordsAnAction;

        var renewal = await SendAsync(host, Complete(FirstEvent));
        var ordinary = await SendAsync(host, Complete(SecondEvent));

        renewal.Status.Should().Be(reader ? 403 : 404, renewal.Body);
        ordinary.Status.Should().Be(renewal.Status);
        WithoutIds(renewal.Body).Should().Be(WithoutIds(ordinary.Body));
        host.RenewalStamps.Asked.Should().BeEmpty();
        host.RenewalStamps.ReleaseReads.Should().Be(0);

        static string WithoutIds(string body) =>
            Regex.Replace(body, "\"(traceId|correlationId)\"\\s*:\\s*\"[^\"]*\"", "", RegexOptions.CultureInvariant);
    }

    private static void NotCompleted(EventsAuthHost host) =>
        host.Events.Verify(
            e => e.UpdateEventStatusAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task Complete_400_AnEventThatIsNotOpenWork()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Event(FirstEvent, "Hearing prep", EventStatusCode.Completed));

        Verify("complete.400.transition", await SendAsync(host, Complete(FirstEvent)), 400);
    }

    [Fact]
    public async Task Complete_403_AReaderWithoutWrite()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read);

        Verify("complete.403.read-only", await SendAsync(host, Complete(FirstEvent)), 403, "sdap.access.deny.insufficient_rights");
    }

    [Fact]
    public async Task Complete_404_ACallerWithoutRead()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("complete.404.no-read", await SendAsync(host, Complete(FirstEvent)), 404, "sdap.access.deny.record_unavailable");
    }

    [Fact]
    public async Task Complete_404_AWritableEventTheReadDoesNotFind()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Grant(EventsSet, FirstEvent, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(FirstEvent, It.IsAny<CancellationToken>())).ReturnsAsync((EventEntity?)null);

        Verify("complete.404.not-found", await SendAsync(host, Complete(FirstEvent)), 404, "sdap.access.deny.record_unavailable");
    }

    [Fact]
    public async Task Complete_401_NoCaller()
    {
        await using var host = await EventsAuthHost.StartAsync();
        Verify("complete.401", await SendAsync(host, Complete(FirstEvent), authenticated: false), 401);
    }
}
