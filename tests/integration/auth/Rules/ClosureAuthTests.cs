using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 409a (ADR-008, ADR-003; decisions of 2026-12-11): <c>POST /api/rules/tasks/{taskId}/close</c> and
/// <c>POST /api/rules/tasks/close-bulk</c> over the real <see cref="RulesEndpoints.MapRulesEndpoints"/>, the real filters (internal callers, then the
/// caller's Write on the Task) and the real <see cref="ClosureService"/> → <see cref="EngineEventWriter"/> and <see cref="CompletionActionEnqueuer"/>
/// over an in-memory <c>sprk_event</c> table (<see cref="ClosureTestRig"/>), so "nothing was written" is a count. The caller's rights are a per-record
/// table behind the probe seam; the caller's identity is a resolver double. The right source is production's own (task 408b B1).
/// </summary>
public sealed class ClosureAuthTests : IAsyncLifetime
{
    private const string Set = "sprk_events";

    private static readonly Guid E1 = Guid.Parse("40900000-0000-4000-8000-0000000001e1");
    private static readonly Guid E2 = Guid.Parse("40900000-0000-4000-8000-0000000001e2");
    private static readonly Guid E3 = Guid.Parse("40900000-0000-4000-8000-0000000001e3");
    private static readonly Guid E4 = Guid.Parse("40900000-0000-4000-8000-0000000001e4");
    private static readonly Guid Absent = Guid.Parse("40900000-0000-4000-8000-0000000001ff");

    private ClosureTestRig _rig = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    private RightsProbe Probe { get; } = new();

    /// <summary>Who the caller is: internal, flagged external, a contact (no systemuser), or a lookup that faults.</summary>
    private string Caller { get; set; } = "internal";

    /// <summary>Whether the service is built without a right source (every other test runs production's own, task 408b B1).</summary>
    private bool Unwired { get; set; }

    public async Task InitializeAsync()
    {
        foreach (var id in new[] { E1, E2, E3, E4 })
            _rig.Rows[id] = LoneTask(id);

        // Task 409c: every Task here is raised by the rig's one source Action, which the caller may change unless a test takes it away.
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read | AccessRights.Write);

        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns(() => Caller switch
            {
                "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                _ => Task.FromResult(CallerSystemUserResolution.Resolved(ClosureTestRig.Person.ToString("D"))),
            });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(ClosureTestRig.Person, It.IsAny<CancellationToken>())).ReturnsAsync(() => Caller == "external");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = EventsAuthzTestAuthHandler.SchemeName;
                o.DefaultChallengeScheme = EventsAuthzTestAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, EventsAuthzTestAuthHandler>(EventsAuthzTestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<CallerRecordAccessProbe>(Probe);
        builder.Services.AddSingleton<ILogger<RecordRouteAccessAuthorizationFilter>>(new DecisionLogger(this));
        builder.Services.AddSingleton(callers.Object);
        builder.Services.AddSingleton(identities.Object);
        builder.Services.AddSingleton(_rig.Dataverse.Object);
        if (_clock is not null)
            builder.Services.AddSingleton(_clock);
        builder.Services.AddOptions<ClosureOptions>().Configure(o => o.BulkCap = 3);
        // The aggregator maps every Rules area; the other areas' handlers only need their parameters to be services (never built here).
        builder.Services.AddScoped<ReleaseImporter>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<RuleStore>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ReleaseRulesReader>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ProvenanceService>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ReportByVersionService>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped(_ => Unwired ? _rig.UnwiredService() : _rig.Service());

        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRulesEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
            await _app.DisposeAsync();
    }

    // ── Close: the allowed path ──

    [Fact(DisplayName = "409a AC1: an internal user with Write on the Task and its sibling closes it: 200, one write, completion enqueued")]
    public async Task Writer_ClosesTheTask()
    {
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        Probe.Grant(ClosureTestRig.SiblingB, AccessRights.Read | AccessRights.Write);

        var response = await CloseAsync(ClosureTestRig.TaskA);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["status"]!.GetValue<string>().Should().Be("Completed");
        body["siblingsClosed"]!.GetValue<int>().Should().Be(1);
        body["completion"]!.GetValue<string>().Should().Be("Enqueued");
        _rig.Writes.Should().ContainSingle();
        _rig.Submitted.Should().ContainSingle();
        _rig.Rows[ClosureTestRig.TaskA].GetAttributeValue<string>(EngineEventColumns.FieldProvenance)
            .Should().Contain(ClosureTestRig.Person.ToString("D"), "the closer is the caller's own systemuser");
        Probe.Calls.Should().BeEquivalentTo(
            [(Set, ClosureTestRig.TaskA, true), (Set, ClosureTestRig.SourceAction, true), (Set, ClosureTestRig.SiblingB, true)], o => o.WithStrictOrdering(),
            "Write on the Task (route filter), then on its source Action (409c), then on the sibling, each asked with the caller's own token");
    }

    // ── Close: Write on the Task, as the caller (seeding proof: removing the route filter turns these red) ──

    [Fact(DisplayName = "409a auth: Read without Write on the Task is 403 from the route filter (a Task with no siblings), and nothing is read or written")]
    public async Task ReadWithoutWrite_Is403()
    {
        // A lone Task, so the only Write question is the route filter's (TaskA's sibling check would also answer 403 and hide a missing filter).
        Probe.Grant(E1, AccessRights.Read);

        var response = await CloseAsync(E1);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await response.Content.ReadAsStringAsync()).Should().NotContain(ClosureCodes.SiblingNotWritable);
        Probe.Calls.Should().Equal([(Set, E1, true)]);
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Status(E1).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "409a auth: no rights on the Task is the uniform 404, byte-identical to a Task that does not exist, and nothing is written")]
    public async Task NoRights_IsTheUniform404()
    {
        var noRights = await CloseAsync(ClosureTestRig.TaskA);
        var absent = await CloseAsync(Absent);

        noRights.StatusCode.Should().Be(HttpStatusCode.NotFound);
        absent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Normalised(noRights)).Should().Be(await Normalised(absent));
        NothingTouched();
    }

    [Theory(DisplayName = "409a auth: a fault or timeout of the Task's access check refuses (uniform 404) and nothing is written")]
    [InlineData("fault")]
    [InlineData("timeout")]
    public async Task AccessCheckFault_FailsClosed(string kind)
    {
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        Probe.Faults[ClosureTestRig.TaskA] = kind == "timeout" ? new TaskCanceledException("the HttpClient timeout elapsed") : new HttpRequestException("dataverse down");

        var response = await CloseAsync(ClosureTestRig.TaskA);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        NothingTouched();
    }

    [Theory(DisplayName = "409a auth: a contact, an external caller, or a caller lookup that faults is 403 on both routes before any record is asked about")]
    [InlineData("contact")]
    [InlineData("external")]
    [InlineData("fault")]
    public async Task NotAnInternalCaller_Is403(string caller)
    {
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        Caller = caller;

        var single = await CloseAsync(ClosureTestRig.TaskA);
        var bulk = await BulkAsync(ClosureTestRig.TaskA);

        single.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        bulk.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Probe.Calls.Should().BeEmpty();
        NothingTouched();
    }

    [Fact(DisplayName = "409a AC (anonymous): an unauthenticated request is 401 on both routes and nothing is asked or written")]
    public async Task Anonymous_Is401()
    {
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);

        (await CloseAsync(ClosureTestRig.TaskA, authenticated: false)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await BulkAsync([ClosureTestRig.TaskA], authenticated: false)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Probe.Calls.Should().BeEmpty();
        NothingTouched();
    }

    // ── Task 405b: a renewal Task (the caller's Write comes before the read of IP's renewal row, the closure record and IP's outcome) ──

    [Fact(DisplayName = "405b auth: with Read but not Write on a renewal Task the close is 403, and nothing is read at IP, no closure record opened, nothing told to IP")]
    public async Task RenewalTask_ReadWithoutWrite_Is403_BeforeAnyRenewalStep()
    {
        var renewal = await WithRenewalsAsync();
        Probe.Grant(RenewalClosureTestRig.DueTask, AccessRights.Read);

        (await CloseAsync(RenewalClosureTestRig.DueTask)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        renewal.StateReads.Should().BeEmpty();
        renewal.Rig.ConfirmRuns.Should().BeEmpty();
        renewal.Rig.Writes.Should().BeEmpty();
        (renewal.IpReads, renewal.IpWrites).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405b auth: a renewal Task the caller cannot read answers Completed and Abandoned with the uniform 404, as an absent Task")]
    public async Task RenewalTask_NoRights_IsTheUniform404()
    {
        var renewal = await WithRenewalsAsync();
        var absent = await Normalised(await CloseAsync(Absent));

        foreach (var outcome in new[] { "Completed", "Abandoned" })
        {
            var response = await CloseAsync(RenewalClosureTestRig.DueTask, outcome);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await Normalised(response)).Should().Be(absent);
        }

        renewal.StateReads.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b auth: with Write the renewal Task closes, the record's closer is the caller's own systemuser, and the answer carries no IP fact")]
    public async Task RenewalTask_Writer_Closes()
    {
        var renewal = await WithRenewalsAsync();
        Probe.Grant(RenewalClosureTestRig.DueTask, AccessRights.Read | AccessRights.Write);

        var response = await CloseAsync(RenewalClosureTestRig.DueTask, on: ClosureTestRig.Today);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        renewal.Record(RenewalClosureTestRig.DueTask)!.Closure!.ClosedBy.Should().Be(ClosureTestRig.Person);
        renewal.PaidAtIp.Should().BeTrue();
        (await response.Content.ReadAsStringAsync()).Should().NotContainAny("lastPaidPeriod", "renewal", "paid", RenewalClosureTestRig.Renewal.ToString("D"));
    }

    [Theory(DisplayName = "405b auth: each renewal refusal is its status, its code and IP's code alone; no fact value, no person, no renewal id")]
    [InlineData("abandoned", 400, ClosureCodes.RenewalDecisionRequired)]
    [InlineData("state unreadable", 503, ClosureCodes.RenewalStateUnavailable)]
    [InlineData("no renewal row", 409, ClosureCodes.RenewalMissing)]
    [InlineData("paid and not applicable", 409, ClosureCodes.RenewalAlreadyPaid)]
    [InlineData("ip unavailable", 503, ClosureCodes.RenewalNotRecorded)]
    [InlineData("ip refuses", 422, ClosureCodes.RenewalRefused)]
    [InlineData("period abandoned", 409, ClosureCodes.RenewalEnded)]
    [InlineData("no date", 400, ClosureCodes.CompletedDateRequired)]
    public async Task RenewalRefusals_CarryCodesOnly(string how, int status, string code)
    {
        var renewal = await WithRenewalsAsync();
        Probe.Grant(RenewalClosureTestRig.DueTask, AccessRights.Read | AccessRights.Write);
        renewal.FailStateReads = how == "state unreadable";
        if (how == "paid and not applicable")
            renewal.PaidByAnotherChannel();
        if (how == "no renewal row")
            renewal.RenewalRow = null;
        if (how == "period abandoned")
            renewal.RenewalRow!["sprk_outcome"] = new Microsoft.Xrm.Sdk.OptionSetValue(100000003);
        renewal.FailIpReads = how == "ip unavailable";
        if (how == "ip refuses")
            renewal.Rig.OnWritten = () => renewal.RenewalRow = null; // gone between the close's check and IP's own

        var response = await CloseAsync(RenewalClosureTestRig.DueTask, how switch
        {
            "abandoned" => "Abandoned",
            "paid and not applicable" => "NotApplicable",
            _ => "Completed",
        }, on: how == "no date" ? null : ClosureTestRig.Today);

        ((int)response.StatusCode).Should().Be(status);
        (await ErrorCode(response)).Should().Be(code);
        (await response.Content.ReadAsStringAsync()).Should().NotContainAny(
            "secret-77", "2027-01-10", RenewalClosureTestRig.Renewal.ToString("D"), ClosureTestRig.Person.ToString("D"));
    }

    private TimeProvider? _clock;

    /// <summary>The same host over a rig with IP's side of a renewal attached and the renewals switch on.</summary>
    private async Task<RenewalClosureTestRig> WithRenewalsAsync()
    {
        var renewal = new RenewalClosureTestRig();
        await DisposeAsync();
        _rig = renewal.Rig;
        _clock = renewal.Clock; // a close as Completed names a date, which is not after the caller's today
        await InitializeAsync();
        return renewal;
    }

    [Theory(DisplayName = "405b item 7: a bulk close whose request is cancelled during a Task finishes that Task, tells IP and records its Action, and starts no other")]
    [InlineData("in its access check")]
    [InlineData("right after its write")]
    public async Task Bulk_Cancelled_StopsBeforeTheNextTask(string when)
    {
        var renewal = await WithRenewalsAsync();
        Probe.Grant(RenewalClosureTestRig.DueTask, AccessRights.Read | AccessRights.Write);
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        using var request = new CancellationTokenSource();
        if (when == "in its access check")
            Probe.OnAsked = request.Cancel;
        else
            renewal.Rig.OnWritten = request.Cancel;
        using var scope = _app.Services.CreateScope();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = request.Token };
        http.Request.Headers.Authorization = "Bearer caller-token";
        http.Items[RulesEndpoints.CloserItemKey] = ClosureTestRig.Person;
        var body = new TaskBulkCloseRequest(
        [
            new TaskBulkCloseItem(RenewalClosureTestRig.DueTask, "Completed", ClosureTestRig.Right, ClosureTestRig.Today),
            new TaskBulkCloseItem(E1, "Completed", ClosureTestRig.Right, null),
        ]);

        await FluentActions.Awaiting(() => RulesEndpoints.CloseTasksInBulk(
                body, http, scope.ServiceProvider.GetRequiredService<IOptions<ClosureOptions>>(), request.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        renewal.Rig.Status(RenewalClosureTestRig.DueTask).Should().Be(EventStatusCode.Completed);
        renewal.PaidAtIp.Should().BeTrue();
        renewal.Rig.Submitted.Should().ContainSingle();
        renewal.Rig.Status(E1).Should().Be(EventStatusCode.Open);
        Probe.Calls.Should().NotContain(c => c.Id == E1);
    }

    // ── Decision 3: a sibling the caller cannot write ──

    [Fact(DisplayName = "409a D3 auth: Write on the Task but only Read on a sibling it would close is 403 sibling_not_writable, and NOTHING is written")]
    public async Task SiblingReadOnly_Is403_AndNothingIsWritten()
    {
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        Probe.Grant(ClosureTestRig.SiblingB, AccessRights.Read);

        var response = await CloseAsync(ClosureTestRig.TaskA);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCode(response)).Should().Be(ClosureCodes.SiblingNotWritable);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(ClosureTestRig.SiblingB.ToString("D"));
        _rig.Writes.Should().BeEmpty();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
    }

    // ── Task 409c: Read/Write on the source Action, as the caller (uac-r2 route pass K1) ──

    [Fact(DisplayName = "409c auth must-fire: Read-only, no rights, or a faulting check on the source Action is the same 403 source_action_not_writable; nothing is written or enqueued")]
    public async Task SourceActionWithoutWrite_IsOne403_AndNothingIsWritten()
    {
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);

        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read);
        var readOnly = await CloseAsync(E1);
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.None);
        var none = await CloseAsync(E1);
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read | AccessRights.Write);
        Probe.Faults[ClosureTestRig.SourceAction] = new HttpRequestException("dataverse down");
        var fault = await CloseAsync(E1);

        foreach (var response in new[] { readOnly, none, fault })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ErrorCode(response)).Should().Be(ClosureCodes.SourceActionNotWritable);
            (await response.Content.ReadAsStringAsync()).Should().NotContain(ClosureTestRig.SourceAction.ToString("D"));
        }

        (await Normalised(none)).Should().Be(await Normalised(readOnly)).And.Be(await Normalised(fault));
        Probe.Calls.Where(c => c.Id == ClosureTestRig.SourceAction).Should().HaveCount(3).And.OnlyContain(c => c.HasToken, "asked with the caller's own token");
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Status(E1).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "409c auth must-fire: in a bulk close, each item whose source Action the caller cannot change is forbidden with source_action_not_writable and not written")]
    public async Task Bulk_SourceActionWithoutWrite_IsForbiddenPerItem()
    {
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        Probe.Grant(E2, AccessRights.Read | AccessRights.Write);
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read);

        var response = await BulkAsync(E1, E2);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["items"]!.AsArray();
        items.Select(i => i!["result"]!.GetValue<string>()).Should().Equal("forbidden", "forbidden");
        items.Select(i => i!["errorCode"]!.GetValue<string>()).Should().AllBe(ClosureCodes.SourceActionNotWritable);
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "409c #4436 must-fire: a Task naming an absent source Action answers exactly as one the caller cannot read, single and bulk (no existence signal)")]
    public async Task AbsentSourceAction_IsTheSame403AsAnUnreadableOne()
    {
        var unreadable = _rig.AddOtherAction();
        Repoint(E1, unreadable);
        Repoint(E2, Absent);
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        Probe.Grant(E2, AccessRights.Read | AccessRights.Write);

        var hidden = await CloseAsync(E1);
        var absent = await CloseAsync(E2);
        var bulk = JsonNode.Parse(await (await BulkAsync(E1, E2)).Content.ReadAsStringAsync())!["items"]!.AsArray();

        absent.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCode(absent)).Should().Be(ClosureCodes.SourceActionNotWritable);
        (await Normalised(absent)).Should().Be(await Normalised(hidden));
        bulk.Select(i => i!["result"]!.GetValue<string>()).Should().Equal("forbidden", "forbidden");
        bulk.Select(i => i!["errorCode"]!.GetValue<string>()).Should().AllBe(ClosureCodes.SourceActionNotWritable);
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b auth must-fire: source_action_deleted is told only to a caller who may write the Task, single and bulk; one who cannot read it gets the uniform 404 and one who can only read it the 403")]
    public async Task DeletedSourceAction_IsToldOnlyToAWriterOfTheTask()
    {
        foreach (var id in new[] { E1, E2, E3 })
            _rig.Rows[id].Attributes.Remove(EngineEventColumns.SourceAction);
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        Probe.Grant(E2, AccessRights.Read);

        var writer = await CloseAsync(E1);
        var reader = await CloseAsync(E2);
        var hidden = await CloseAsync(E3);
        var bulk = JsonNode.Parse(await (await BulkAsync(E1, E2, E3)).Content.ReadAsStringAsync())!["items"]!.AsArray();

        writer.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(writer)).Should().Be(ClosureCodes.SourceActionDeleted);
        reader.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        hidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Normalised(hidden)).Should().Be(await Normalised(await CloseAsync(Absent)));
        bulk.Select(i => i!["result"]!.GetValue<string>()).Should().Equal("failed", "forbidden", "notFound");
        bulk[0]!["errorCode"]!.GetValue<string>().Should().Be(ClosureCodes.SourceActionDeleted);
        bulk.Skip(1).Select(i => i!["errorCode"]!.GetValue<string>()).Should().NotContain(ClosureCodes.SourceActionDeleted);
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405an must-fire: a bulk close of a Task whose recorded Action a person deleted gives the reason a single close gives, beside the code; an item that closed names none")]
    public async Task Bulk_TheReasonOfARefusedCompletion_IsGiven()
    {
        foreach (var id in new[] { E1, E2 })
            Probe.Grant(id, AccessRights.Read | AccessRights.Write);
        (await CloseAsync(E1)).StatusCode.Should().Be(HttpStatusCode.OK);
        var (key, claim) = _rig.Claims.Rows.Should().ContainSingle().Subject;
        _rig.Claims.Rows.Clear();
        var mark = RunRecorder.DeletionMarkRequest(
            new ActionDeletionMark(claim.Id, ClosureTestRig.Right, null, [], null, NodaTime.Instant.FromUtc(2027, 1, 16, 9, 0)) { Outcome = new ActionDeletionOutcome(key, claim.Create.SourceActionId, RunId: null) },
            ofPeriod: false, Guid.NewGuid()).Target;
        mark["createdby"] = mark["modifiedby"] = new EntityReference("systemuser", ClosureTestRig.Engine);
        _rig.ConfirmRuns[mark.Id] = mark;

        var single = JsonNode.Parse(await (await CloseAsync(E1)).Content.ReadAsStringAsync())!;
        var items = JsonNode.Parse(await (await BulkAsync(E1, E2)).Content.ReadAsStringAsync())!["items"]!.AsArray();

        foreach (var answer in new[] { single, items[0]! })
            (answer["errorCode"]!.GetValue<string>(), answer["reasonCode"]!.GetValue<string>()).Should().Be((ClosureCodes.CompletionRefused, "rules.completion.deleted_by_person"));
        items[1]!["result"]!.GetValue<string>().Should().Be("succeeded");
        items[1]!.AsObject().ContainsKey("reasonCode").Should().BeFalse();
    }

    [Fact(DisplayName = "409c: a bulk close mixing Tasks under an Action the caller cannot change with one they can closes only that one, and asks about the refused Action once")]
    public async Task Bulk_RefusedAction_IsAskedOnce_AndTheOthersGoOn()
    {
        var refused = _rig.AddOtherAction();
        Repoint(E1, refused);
        Repoint(E3, refused);
        foreach (var id in new[] { E1, E2, E3 })
            Probe.Grant(id, AccessRights.Read | AccessRights.Write);
        Probe.Grant(refused, AccessRights.Read);

        var response = await BulkAsync(E1, E2, E3);

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["items"]!.AsArray().Select(i => i!["result"]!.GetValue<string>()).Should().Equal("forbidden", "succeeded", "forbidden");
        body["succeeded"]!.GetValue<int>().Should().Be(1);
        Probe.Calls.Where(c => c.Id == refused).Should().ContainSingle("a refusal is remembered for the request");
        _rig.Status(E1).Should().Be(EventStatusCode.Open);
        _rig.Status(E2).Should().Be(EventStatusCode.Completed);
        _rig.Status(E3).Should().Be(EventStatusCode.Open);
        _rig.Writes.Should().ContainSingle();
    }

    [Fact(DisplayName = "409c auth must-fire: a confirm with Read-only, no rights, a faulting check or an absent source Action is the same 403; nothing is written")]
    public async Task Confirm_SourceActionWithoutWrite_IsOne403_AndNothingIsWritten()
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);

        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read);
        var readOnly = await ConfirmAsync(ClosureTestRig.HeldItem);
        ConfirmNothingTouched();
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.None);
        var none = await ConfirmAsync(ClosureTestRig.HeldItem);
        ConfirmNothingTouched();
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read | AccessRights.Write);
        Probe.Faults[ClosureTestRig.SourceAction] = new HttpRequestException("dataverse down");
        var fault = await ConfirmAsync(ClosureTestRig.HeldItem);
        ConfirmNothingTouched();
        _rig.Repoint(ClosureTestRig.HeldItem, Absent, ClosureTestRig.HeldMember);
        var absent = await ConfirmAsync(ClosureTestRig.HeldItem);
        ConfirmNothingTouched();

        foreach (var response in new[] { readOnly, none, fault, absent })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ErrorCode(response)).Should().Be(ClosureCodes.SourceActionNotWritable);
            (await Normalised(response)).Should().Be(await Normalised(readOnly));
        }
    }

    [Fact(DisplayName = "409c auth: with no right source, a caller who cannot change the source Action is 403, not the 503 of the right seam")]
    public async Task NoRightSource_SourceActionWithoutWrite_Is403()
    {
        Unwired = true;
        await DisposeAsync();
        await InitializeAsync();
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read);

        var response = await CloseAsync(E1);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCode(response)).Should().Be(ClosureCodes.SourceActionNotWritable);
        _rig.Writes.Should().BeEmpty();
    }

    // ── Task 408b B1: the right ──

    [Fact(DisplayName = "408b B1 auth: a Task and an Action on different rights are 422 right_link_mismatch, single and per bulk item, only for a caller the filters pass; the other items close; the body names no right")]
    public async Task RightLinkMismatch_IsToldOnlyAfterTheCallerChecks()
    {
        var other = Guid.Parse("40900000-0000-4000-8000-0000000000f8");
        _rig.Rows[E1][EngineEventColumns.EngineRight] = new Microsoft.Xrm.Sdk.EntityReference(EngineEventColumns.EngineRightTable, other);
        _rig.Rows[E1].Sealed();
        Probe.Grant(E2, AccessRights.Read | AccessRights.Write);

        (await CloseAsync(E1)).StatusCode.Should().Be(HttpStatusCode.NotFound, "no Read on the Task");
        Probe.Grant(E1, AccessRights.Read);
        (await CloseAsync(E1)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "no Write on the Task");
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read);
        (await ErrorCode(await CloseAsync(E1))).Should().Be(ClosureCodes.SourceActionNotWritable, "409c's check is asked before the right");
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read | AccessRights.Write);

        var single = await CloseAsync(E1);
        Repoint(E3, _rig.AddOtherAction()); // an Action the caller has no rights on
        Probe.Grant(E3, AccessRights.Read | AccessRights.Write);
        var bulk = await BulkAsync(E1, E2, E3);

        single.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(single)).Should().Be(ClosureCodes.RightLinkMismatch);
        (await single.Content.ReadAsStringAsync()).Should().NotContainAny(other.ToString("D"), ClosureTestRig.Right.ToString("D"), ClosureTestRig.SourceAction.ToString("D"));
        var items = JsonNode.Parse(await bulk.Content.ReadAsStringAsync())!["items"]!.AsArray();
        (items[0]!["status"]!.GetValue<int>(), items[0]!["errorCode"]!.GetValue<string>()).Should().Be((422, ClosureCodes.RightLinkMismatch));
        items[2]!["errorCode"]!.GetValue<string>().Should().Be(ClosureCodes.SourceActionNotWritable);
        _rig.Status(E1).Should().Be(EventStatusCode.Open);
        _rig.Status(E2).Should().Be(EventStatusCode.Completed);
        _rig.Writes.Should().ContainSingle();
    }

    // ── Decision B2: no right source ──

    [Fact(DisplayName = "409a B2 auth: with no right source, the filters still answer first (404/403), then every close is 503 and nothing is written")]
    public async Task NoRightSource_IsReachedOnlyAfterTheFilters()
    {
        Unwired = true;
        await DisposeAsync();
        await InitializeAsync();

        (await CloseAsync(ClosureTestRig.TaskA)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read);
        (await CloseAsync(ClosureTestRig.TaskA)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        var refused = await CloseAsync(ClosureTestRig.TaskA);

        refused.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCode(refused)).Should().Be(ClosureCodes.Unavailable);
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a B2 auth (uac-r2 extra): a bulk close with no right source is 503 per authorized item; nothing is written and no sibling is read")]
    public async Task Bulk_NoRightSource_Is503PerItem()
    {
        Unwired = true;
        await DisposeAsync();
        await InitializeAsync();
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        Probe.Grant(ClosureTestRig.SiblingB, AccessRights.Read | AccessRights.Write);
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);

        var response = await BulkAsync(ClosureTestRig.TaskA, E1, E2);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["items"]!.AsArray();
        items[0]!["status"]!.GetValue<int>().Should().Be(503);
        items[0]!["errorCode"]!.GetValue<string>().Should().Be(ClosureCodes.Unavailable);
        items[1]!["status"]!.GetValue<int>().Should().Be(503);
        items[2]!["result"]!.GetValue<string>().Should().Be("notFound", "the filters still answer first");
        _rig.BlockReads.Should().Be(0);
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a F2 auth: a thrown fault on a single close answers 503 rules.closure.unavailable (a problem, not the global 500) and nothing is written")]
    public async Task SingleClose_ThrownFault_Is503()
    {
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        _rig.FaultingReads.Add(E1);

        var response = await CloseAsync(E1);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCode(response)).Should().Be(ClosureCodes.Unavailable);
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a F2 auth: a thrown fault on one bulk item answers that item 503 and the other items are still closed")]
    public async Task Bulk_ThrownFault_AnswersThatItem_AndGoesOn()
    {
        foreach (var id in new[] { E1, E2, E3 })
            Probe.Grant(id, AccessRights.Read | AccessRights.Write);
        _rig.FaultingReads.Add(E2);

        var response = await BulkAsync(E1, E2, E3);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var items = body["items"]!.AsArray();
        items.Select(i => i!["result"]!.GetValue<string>()).Should().Equal("succeeded", "failed", "succeeded");
        items[1]!["status"]!.GetValue<int>().Should().Be(503);
        items[1]!["errorCode"]!.GetValue<string>().Should().Be(ClosureCodes.Unavailable);
        _rig.Status(E1).Should().Be(EventStatusCode.Completed);
        _rig.Status(E2).Should().Be(EventStatusCode.Open);
        _rig.Status(E3).Should().Be(EventStatusCode.Completed);
    }

    [Fact(DisplayName = "409a pass 2 K4: a fault in a bulk item outside the close service (the record decision) answers that item 503 and the other items go on")]
    public async Task Bulk_FaultOutsideTheService_AnswersThatItem_AndGoesOn()
    {
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        Probe.Grant(E3, AccessRights.Read | AccessRights.Write);
        DecisionFaultFor = E2; // E2 has no Read: its decision logs the denial, and that log throws

        var response = await BulkAsync(E1, E2, E3);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["items"]!.AsArray();
        items.Select(i => i!["result"]!.GetValue<string>()).Should().Equal("succeeded", "failed", "succeeded");
        items[1]!["status"]!.GetValue<int>().Should().Be(503);
        items[1]!["errorCode"]!.GetValue<string>().Should().Be(ClosureCodes.Unavailable);
        _rig.Status(E1).Should().Be(EventStatusCode.Completed);
        _rig.Status(E2).Should().Be(EventStatusCode.Open);
        _rig.Status(E3).Should().Be(EventStatusCode.Completed);
    }

    // ── Bulk ──

    [Fact(DisplayName = "409a AC3: a bulk close of 3 items, one unauthorised (Read without Write), returns 2 succeeded and 1 forbidden; the forbidden one is not written")]
    public async Task Bulk_TwoSucceed_OneForbidden()
    {
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);
        Probe.Grant(E2, AccessRights.Read);
        Probe.Grant(E3, AccessRights.Read | AccessRights.Write);

        var response = await BulkAsync(E1, E2, E3);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["succeeded"]!.GetValue<int>().Should().Be(2);
        body["failed"]!.GetValue<int>().Should().Be(1);
        var items = body["items"]!.AsArray();
        items.Select(i => i!["result"]!.GetValue<string>()).Should().Equal("succeeded", "forbidden", "succeeded");
        items[1]!["status"]!.GetValue<int>().Should().Be(403);
        _rig.Status(E1).Should().Be(EventStatusCode.Completed);
        _rig.Status(E2).Should().Be(EventStatusCode.Open, "a refused item is never written");
        _rig.Status(E3).Should().Be(EventStatusCode.Completed);
        _rig.Writes.Should().HaveCount(2, "each item is its own write: no all-or-nothing across items");
    }

    [Fact(DisplayName = "409a bulk: an item the caller cannot read answers exactly as an absent Task (no existence signal) and is not written")]
    public async Task Bulk_NoRead_IsTheSameAsAbsent()
    {
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);

        var response = await BulkAsync(E1, E2, Absent);

        var items = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["items"]!.AsArray();
        var hidden = items[1]!.AsObject();
        var absent = items[2]!.AsObject();
        hidden["result"]!.GetValue<string>().Should().Be("notFound");
        hidden.Remove("taskId");
        absent.Remove("taskId");
        hidden.ToJsonString().Should().Be(absent.ToJsonString());
        _rig.Status(E2).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "409a AC4: a bulk request over the cap is 400 and nothing is asked or written")]
    public async Task Bulk_OverTheCap_Is400()
    {
        foreach (var id in new[] { E1, E2, E3, E4 })
            Probe.Grant(id, AccessRights.Read | AccessRights.Write);

        var response = await BulkAsync(E1, E2, E3, E4);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCode(response)).Should().Be(ClosureCodes.BulkOverCap);
        Probe.Calls.Should().BeEmpty();
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a design 8.7: a decision member in a bulk close is that item's 400 and is not written; the others close")]
    public async Task Bulk_DecisionMember_Is400ForThatItem()
    {
        _rig.Members[(EventOutcomeTestData.RuleKey, 3, ClosureTestRig.MemberA)] =
            new ClosureMemberRule(ContentCloseMode.Decision, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        Probe.Grant(E1, AccessRights.Read | AccessRights.Write);

        var response = await BulkAsync(ClosureTestRig.TaskA, E1);

        var items = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["items"]!.AsArray();
        items[0]!["status"]!.GetValue<int>().Should().Be(400);
        items[0]!["errorCode"]!.GetValue<string>().Should().Be(ClosureCodes.DecisionMember);
        items[1]!["result"]!.GetValue<string>().Should().Be("succeeded");
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "409a bulk: an empty request, or one naming a Task twice, is 400")]
    public async Task Bulk_BadShape_Is400()
    {
        (await BulkAsync()).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BulkAsync(E1, E1)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Probe.Calls.Should().BeEmpty();
    }

    // ── Task 409b: POST /api/rules/tasks/{taskId}/confirm (the same filters, then the confirm) ──

    [Fact(DisplayName = "409b AC: an internal user with Write on the held item confirms it: 200, one write, the Task's type and Confirmed, the confirmer is the caller")]
    public async Task Confirm_Writer_ConfirmsTheItem()
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);

        var response = await ConfirmAsync(ClosureTestRig.HeldItem);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["confirmationState"]!.GetValue<string>().Should().Be("Confirmed");
        body["repeated"]!.GetValue<bool>().Should().BeFalse();
        _rig.Writes.Should().ContainSingle();
        var item = _rig.Rows[ClosureTestRig.HeldItem];
        item.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(EventOutcomeTestData.RenewalTaskType);
        item.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Contain("\"confirmedBy\":\"" + ClosureTestRig.Person.ToString("D"));
        _rig.Submitted.Should().BeEmpty("a confirmation records no completion Action");
    }

    [Fact(DisplayName = "409b auth: confirming twice is 200 both times and the second writes nothing")]
    public async Task Confirm_Twice_WritesOnce()
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);

        (await ConfirmAsync(ClosureTestRig.HeldItem)).StatusCode.Should().Be(HttpStatusCode.OK);
        var again = await ConfirmAsync(ClosureTestRig.HeldItem);

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonNode.Parse(await again.Content.ReadAsStringAsync())!["repeated"]!.GetValue<bool>().Should().BeTrue();
        _rig.Writes.Should().ContainSingle();
    }

    [Fact(DisplayName = "409b must-fire: Read without Write on the item is 403 from the route filter, and nothing is read or written")]
    public async Task Confirm_ReadWithoutWrite_Is403()
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read);

        var response = await ConfirmAsync(ClosureTestRig.HeldItem);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        Probe.Calls.Should().Equal([(Set, ClosureTestRig.HeldItem, true)]);
        ConfirmNothingTouched();
    }

    [Fact(DisplayName = "409b must-fire: no rights on the item is the uniform 404, byte-identical to an item that does not exist, and nothing is written")]
    public async Task Confirm_NoRights_IsTheUniform404()
    {
        var noRights = await ConfirmAsync(ClosureTestRig.HeldItem);
        var absent = await ConfirmAsync(Absent);

        noRights.StatusCode.Should().Be(HttpStatusCode.NotFound);
        absent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Normalised(noRights)).Should().Be(await Normalised(absent));
        ConfirmNothingTouched();
    }

    [Theory(DisplayName = "409b must-fire: a fault or timeout of the item's access check refuses (uniform 404) and nothing is written")]
    [InlineData("fault")]
    [InlineData("timeout")]
    public async Task Confirm_AccessCheckFault_FailsClosed(string kind)
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);
        Probe.Faults[ClosureTestRig.HeldItem] = kind == "timeout" ? new TaskCanceledException("the HttpClient timeout elapsed") : new HttpRequestException("dataverse down");

        (await ConfirmAsync(ClosureTestRig.HeldItem)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        ConfirmNothingTouched();
    }

    [Theory(DisplayName = "409b must-fire: a contact, an external caller, or a caller lookup that faults is 403 before the item is asked about")]
    [InlineData("contact")]
    [InlineData("external")]
    [InlineData("fault")]
    public async Task Confirm_NotAnInternalCaller_Is403(string caller)
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);
        Caller = caller;

        (await ConfirmAsync(ClosureTestRig.HeldItem)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Probe.Calls.Should().BeEmpty();
        ConfirmNothingTouched();
    }

    [Fact(DisplayName = "409b must-fire: an unauthenticated confirmation is 401 and nothing is asked or written")]
    public async Task Confirm_Anonymous_Is401()
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);

        (await ConfirmAsync(ClosureTestRig.HeldItem, authenticated: false)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Probe.Calls.Should().BeEmpty();
        ConfirmNothingTouched();
    }

    [Fact(DisplayName = "409b B2 auth: with no right source the filters still answer first, then every confirmation is 503 and nothing is written")]
    public async Task Confirm_NoRightSource_IsReachedOnlyAfterTheFilters()
    {
        Unwired = true;
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read);

        (await ConfirmAsync(ClosureTestRig.HeldItem)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);
        var response = await ConfirmAsync(ClosureTestRig.HeldItem);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCode(response)).Should().Be(ClosureCodes.Unavailable);
        _rig.RunReads.Should().Be(0);
        ConfirmNothingTouched();
    }

    [Fact(DisplayName = "409b: a thrown fault on a confirmation answers 503 rules.closure.unavailable (a problem, not the global 500) and nothing is written")]
    public async Task Confirm_ThrownFault_Is503()
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);
        _rig.FaultingReads.Add(ClosureTestRig.HeldItem);

        var response = await ConfirmAsync(ClosureTestRig.HeldItem);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCode(response)).Should().Be(ClosureCodes.Unavailable);
        ConfirmNothingTouched();
    }

    [Fact(DisplayName = "409b: an item whose run did not store its plan is 409 plan_not_stored over HTTP, and nothing is written")]
    public async Task Confirm_PlanNotStored_Is409()
    {
        Probe.Grant(ClosureTestRig.HeldItem, AccessRights.Read | AccessRights.Write);
        _rig.PlanStored = false;

        var response = await ConfirmAsync(ClosureTestRig.HeldItem);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(response)).Should().Be(ClosureCodes.PlanNotStored);
        ConfirmNothingTouched();
    }

    private void ConfirmNothingTouched()
    {
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Rows[ClosureTestRig.HeldItem].GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value
            .Should().Be((int)EngineConfirmationState.Pending);
    }

    private async Task<HttpResponseMessage> ConfirmAsync(Guid item, bool authenticated = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/rules/tasks/{item:D}/confirm")
        {
            Content = JsonContent.Create(new { rightId = ClosureTestRig.Right }),
        };
        return await SendAsync(request, authenticated);
    }

    private void NothingTouched()
    {
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
    }

    /// <summary>
    /// An open engine Task that closes alone (no siblings). uac-r2 409a K3: the executor writes a member key and an intent key on every Task, and
    /// a row without them is not one it created (422 stamp_mismatch), so a lone Task is a member of its own closure group.
    /// </summary>
    private Entity LoneTask(Guid id) => _rig.LoneTask(id);

    private void Repoint(Guid task, Guid action) =>
        _rig.Repoint(task, action, _rig.Rows[task].GetAttributeValue<string>(EngineEventColumns.MemberKey));

    // ── Tasks to leave out (task 408b-2) ──

    private static readonly object[] OneToLeaveOut = [new { taskId = "task", dueDate = "2027-01-01", reason = "agreed" }];

    [Fact(DisplayName = "408b-2: production's own service refuses a list on every closing route, and nothing is written; a bulk close and a confirmation do so after the caller's rights")]
    public async Task AList_IsRefusedOnEveryRoute()
    {
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        Probe.Grant(ClosureTestRig.SiblingB, AccessRights.Read | AccessRights.Write);

        var close = await SendAsync(Post($"{ClosureTestRig.TaskA:D}/close", new { outcome = "Completed", rightId = ClosureTestRig.Right, leaveOut = OneToLeaveOut }), authenticated: true);
        close.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCode(close)).Should().Be(ClosureCodes.LeaveOutNotAvailable);

        async Task<string> BulkCode()
        {
            var bulk = await SendAsync(
                Post("close-bulk", new { items = new[] { new { taskId = ClosureTestRig.TaskA, outcome = "Completed", rightId = ClosureTestRig.Right, leaveOut = OneToLeaveOut } } }), authenticated: true);
            return JsonNode.Parse(await bulk.Content.ReadAsStringAsync())!["items"]![0]!["errorCode"]!.GetValue<string>();
        }

        async Task<string> ConfirmCode() =>
            await ErrorCode(await SendAsync(Post($"{ClosureTestRig.TaskA:D}/confirm", new { rightId = ClosureTestRig.Right, leaveOut = OneToLeaveOut }), authenticated: true));

        (await BulkCode()).Should().Be(ClosureCodes.LeaveOutNotAccepted);
        (await ConfirmCode()).Should().Be(ClosureCodes.LeaveOutNotAccepted);
        Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read);
        (await BulkCode()).Should().NotBe(ClosureCodes.LeaveOutNotAccepted);
        (await ConfirmCode()).Should().NotBe(ClosureCodes.LeaveOutNotAccepted);

        _rig.Writes.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "408b-2: over an open door the route asks for the caller's own Write on the right, and gives the plan to the caller as the server knows them")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AList_NeedsWriteOnTheRight(bool mayWriteTheRight)
    {
        var list = await ListCloseRig.CreateAsync();
        await DisposeAsync();
        _rig = list.Rows;
        _clock = list.Clock;
        await InitializeAsync();
        Probe.Grant(ClosureTestRig.TaskA, AccessRights.Read | AccessRights.Write);
        Probe.OfRights = mayWriteTheRight ? AccessRights.Read | AccessRights.Write : AccessRights.Read;

        var response = await SendAsync(
            Post($"{ClosureTestRig.TaskA:D}/close", new { outcome = "Completed", rightId = ClosureTestRig.Right, completedDate = ClosureTestRig.Today, leaveOut = list.TheFirst }), authenticated: true);

        Probe.Calls.Should().Contain((CandidateAuthorization.RightEntitySet, ClosureTestRig.Right, true));
        if (mayWriteTheRight)
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            await list.ShouldLeaveOutTheFirstAsync();
            list.Records.Should().ContainSingle().Which.ClosedBy.Should().Be(ClosureTestRig.Person);
            return;
        }

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCode(response)).Should().Be(ClosureCodes.RightNotWritable);
        list.Records.Should().BeEmpty();
        _rig.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "408b-2 auth: the preview of a close asks what a close with a list asks: 401, internal users only, Write on the Task (404 without Read), Read and Write on its Action, Write on the right; it writes nothing")]
    [InlineData("anonymous", 401, null)]
    [InlineData("contact", 403, null)]
    [InlineData("external", 403, null)]
    [InlineData("fault", 403, null)]
    [InlineData("no rights on the Task", 404, null)]
    [InlineData("Read on the Task", 403, null)]
    [InlineData("Read on the Action", 403, ClosureCodes.SourceActionNotWritable)]
    [InlineData("Read on the right", 403, ClosureCodes.RightNotWritable)]
    [InlineData("all", 200, null)]
    public async Task ThePreview_AsksWhatTheCloseAsks(string who, int status, string? code)
    {
        var list = await ListCloseRig.CreateAsync();
        await DisposeAsync();
        _rig = list.Rows;
        _clock = list.Clock;
        await InitializeAsync();
        if (who is "contact" or "external" or "fault")
            Caller = who;
        if (who != "no rights on the Task")
            Probe.Grant(ClosureTestRig.TaskA, who == "Read on the Task" ? AccessRights.Read : AccessRights.Read | AccessRights.Write);
        if (who == "Read on the Action")
            Probe.Grant(ClosureTestRig.SourceAction, AccessRights.Read);
        Probe.OfRights = who == "Read on the right" ? AccessRights.Read : AccessRights.Read | AccessRights.Write;

        var response = await SendAsync(
            Post($"{ClosureTestRig.TaskA:D}/close/preview", new { outcome = "Completed", rightId = ClosureTestRig.Right, completedDate = ClosureTestRig.Today }), authenticated: who != "anonymous");

        ((int)response.StatusCode).Should().Be(status, await response.Content.ReadAsStringAsync());
        if (code is not null)
            (await ErrorCode(response)).Should().Be(code);
        if (who == "no rights on the Task")
        {
            var absent = await SendAsync(Post($"{Absent:D}/close/preview", new { outcome = "Completed", rightId = ClosureTestRig.Right }), authenticated: true);
            (await Normalised(response)).Should().Be(await Normalised(absent));
        }

        if (status == 200)
        {
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            body.Select(p => p.Key).Should().BeEquivalentTo("canLeaveOut", "tasks", "stays", "laterTasks", "unavailableFacts");
            body["canLeaveOut"]!.GetValue<bool>().Should().BeTrue();
            body["tasks"]!.AsArray().Select(t => t!["taskId"]!.GetValue<string>()).Should().Contain(list.Tasks.Select(t => t.IntentId));
        }

        _rig.Writes.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Claims.Rows.Should().BeEmpty();
    }

    private static HttpRequestMessage Post(string route, object body) => new(HttpMethod.Post, $"/api/rules/tasks/{route}") { Content = JsonContent.Create(body) };

    private async Task<HttpResponseMessage> CloseAsync(Guid task, string outcome = "Completed", bool authenticated = true, DateOnly? on = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/rules/tasks/{task:D}/close")
        {
            Content = JsonContent.Create(new { outcome, rightId = ClosureTestRig.Right, completedDate = on }),
        };
        return await SendAsync(request, authenticated);
    }

    private Task<HttpResponseMessage> BulkAsync(params Guid[] tasks) => BulkAsync(tasks, authenticated: true);

    private async Task<HttpResponseMessage> BulkAsync(Guid[] tasks, bool authenticated)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/rules/tasks/close-bulk")
        {
            Content = JsonContent.Create(new { items = tasks.Select(t => new { taskId = t, outcome = "Completed", rightId = ClosureTestRig.Right }).ToArray() }),
        };
        return await SendAsync(request, authenticated);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, bool authenticated)
    {
        if (authenticated)
            request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        return await _client.SendAsync(request);
    }

    private static async Task<string> ErrorCode(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>();

    /// <summary>The body with its per-request correlation id removed: everything else must be byte-identical.</summary>
    private static async Task<string> Normalised(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body.Remove("correlationId");
        body.Remove("traceId");
        return body.ToJsonString();
    }

    /// <summary>The caller's rights per <c>sprk_events</c> record, and a fault per record, behind the probe seam (as the caller: no token, no rights).</summary>
    /// <summary>When set, the record decision's logging throws for this record: a fault in a bulk item OUTSIDE the close service.</summary>
    private Guid? DecisionFaultFor { get; set; }

    /// <summary>The record decision's logger, which throws on a log line naming <see cref="DecisionFaultFor"/> (uac-r2 409a pass 2 K4).</summary>
    private sealed class DecisionLogger(ClosureAuthTests owner) : ILogger<RecordRouteAccessAuthorizationFilter>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (owner.DecisionFaultFor is { } id && formatter(state, exception).Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("the decision's log sink failed");
        }
    }

    private sealed class RightsProbe : CallerRecordAccessProbe
    {
        private readonly Dictionary<Guid, AccessRights> _rights = new();

        public RightsProbe()
            : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
        {
        }

        public List<(string Set, Guid Id, bool HasToken)> Calls { get; } = [];

        public Dictionary<Guid, Exception> Faults { get; } = new();

        /// <summary>The caller's rights on every IP right (task 408b-2: a list asks for Write).</summary>
        public AccessRights OfRights { get; set; } = AccessRights.None;

        /// <summary>Runs each time a record is asked about.</summary>
        public Action? OnAsked { get; set; }

        public void Grant(Guid id, AccessRights rights) => _rights[id] = rights;

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Calls.Add((entitySet, recordId, !string.IsNullOrEmpty(callerBearerToken)));
            OnAsked?.Invoke();
            ct.ThrowIfCancellationRequested();
            if (Faults.TryGetValue(recordId, out var fault))
                return Task.FromException<AccessRights>(fault);
            if (entitySet == CandidateAuthorization.RightEntitySet)
                return Task.FromResult(string.IsNullOrEmpty(callerBearerToken) ? AccessRights.None : OfRights);

            return Task.FromResult(string.IsNullOrEmpty(callerBearerToken) || entitySet != Set
                ? AccessRights.None
                : _rights.GetValueOrDefault(recordId, AccessRights.None));
        }
    }
}
