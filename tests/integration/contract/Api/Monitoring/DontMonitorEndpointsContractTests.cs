using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Monitoring;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Api.Admin;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Monitoring;

/// <summary>The real BFF host with the Don't Monitor route, its filter and its service over one <see cref="DontMonitorWorld"/>.</summary>
public sealed class DontMonitorHostFixture : AdminJobsTestFixture
{
    internal DontMonitorWorld World { get; set; } = new(flagged: false);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DontMonitorAccess>();
            services.AddScoped(_ => World.Access);
            services.RemoveAll<DontMonitorService>();
            services.AddScoped(_ => World.Service);
        });
    }
}

/// <summary>
/// The contract of <c>POST /api/monitoring/records/{table}/{id}/dont-monitor</c> (spaarke-data-onboarding-r1 task 046): what each answer is, and
/// what is written, in which order.
/// </summary>
public sealed class DontMonitorEndpointsContractTests : IClassFixture<DontMonitorHostFixture>
{
    private const string Reason = "Agreed with the client";
    private static readonly Guid RequestId = Guid.Parse("00460000-0000-4000-8000-0000000001c1");

    private readonly DontMonitorHostFixture _fixture;

    public DontMonitorEndpointsContractTests(DontMonitorHostFixture fixture) => _fixture = fixture;

    private static object Body(bool value, object? confirm = null, string reason = Reason) => new { dontMonitor = value, reason, requestId = RequestId, confirm };

    private async Task<(HttpStatusCode Status, string? Code, JsonElement Body)> PostAsync(
        DontMonitorWorld world, object body, string table = DontMonitorWorld.Table, Guid? id = null, HttpClient? client = null)
    {
        _fixture.World = world;
        client ??= _fixture.CreateNonAdminClient();
        using var response = await client.PostAsync(
            $"/api/monitoring/records/{table}/{id ?? DontMonitorWorld.Record}/dont-monitor",
            new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
        var text = await response.Content.ReadAsStringAsync();
        var json = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        var code = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("errorCode", out var c) ? c.GetString() : null;
        if (code is not null)
            json.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        return (response.StatusCode, code, json);
    }

    private static Func<CancellationToken, Task<SignalBaselineResult>> Answers(SignalBaselineResult result) => _ => Task.FromResult(result);

    private static SignalBaselineResult Completed(int willRaise = 0, int refused = 0, int baselined = 0, int pastDue = 0, params string[] passedOver) =>
        new(SignalBaselineOutcome.Completed)
        {
            WillRaise = willRaise,
            Refused = refused,
            Baselined = baselined,
            PastDue = [.. Enumerable.Range(0, pastDue).Select(_ => new SignalBaselineItem("P", "sprk_todo", Guid.NewGuid()))],
            PassedOver = passedOver,
        };

    private static void NothingIsWritten(DontMonitorWorld world, bool flag = true)
    {
        world.Flag.Should().Be(flag);
        world.FlagWrites.Should().BeEmpty();
        world.Writer.Created.Should().BeEmpty();
    }

    // ── Set ──────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ASet_Is200_WritesTheFlagAndThenOneDecision_AndARepeatWritesNothing()
    {
        var world = new DontMonitorWorld(flagged: false);

        var (status, _, body) = await PostAsync(world, Body(true));

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("dontMonitor").GetBoolean().Should().BeTrue();
        body.GetProperty("changed").GetBoolean().Should().BeTrue();
        body.GetProperty("decisionRecordId").GetGuid().Should().Be(world.Writer.Row.Id);
        world.Steps.Should().ContainInOrder("rights", "membership", "key", "flag", "decision").And.NotContain("pass");
        world.FlagWrites.Should().ContainSingle().Which.Fields.Should().ContainSingle().Which.Key.Should().Be("sprk_dontmonitor");
        world.Writer.Row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(DontMonitorWorld.Caller);
        world.Writer.Row.GetAttributeValue<string>("sprk_reason").Should().Be(Reason);

        var again = await PostAsync(world, Body(true));

        again.Status.Should().Be(HttpStatusCode.OK);
        again.Body.GetProperty("changed").GetBoolean().Should().BeFalse();
        again.Body.GetProperty("decisionRecordId").GetGuid().Should().Be(world.Writer.Row.Id);
        world.FlagWrites.Should().ContainSingle();
    }

    [Fact]
    public async Task ARepeat_WritesNothing_AlsoWhenTheFlagWasChangedSince()
    {
        var world = new DontMonitorWorld(flagged: false);
        await world.ApplyAsync(true);
        world.SetFlag(false);

        (await world.ApplyAsync(true)).Should().Match<DontMonitorResult>(r => r.Status == DontMonitorStatus.Ok && !r.Response!.Changed);

        world.Flag.Should().BeFalse();
        world.Writer.Created.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFlagThatHasTheValue_IsNotWritten_AndItsDecisionIsRecordedWhenNoneSaysSo(bool value)
    {
        var world = new DontMonitorWorld(flagged: value);

        (await world.ApplyAsync(value)).Response!.Changed.Should().BeFalse();

        world.FlagWrites.Should().BeEmpty();
        world.Steps.Should().NotContain("pass");
        world.Writer.Row.GetAttributeValue<string>("sprk_factsnapshot").Should().Contain("no decision was recorded for it");

        // Another request now finds that the newest decision says the same.
        var other = await world.ApplyAsync(value, requestId: Guid.NewGuid());
        other.Response!.DecisionRecordId.Should().Be(world.Writer.Row.Id);
    }

    [Fact]
    public async Task AFlagThatWasChangedWithoutADecision_IsRecorded_AlsoWhenTheNewestDecisionSaysTheOther()
    {
        var world = new DontMonitorWorld(flagged: false);
        await world.ApplyAsync(true);
        world.SetFlag(false);

        (await world.ApplyAsync(false, requestId: Guid.NewGuid())).Response!.Changed.Should().BeFalse();

        world.Writer.Created.Should().HaveCount(2);
        world.Writer.Created[1].GetAttributeValue<string>("sprk_actioncode").Should().Be("monitoring.flag.clear");
    }

    [Theory]
    [InlineData("value")]
    [InlineData("reason")]
    public async Task ARequestIdOfAnotherDecision_Is409_AndNothingIsWritten(string other)
    {
        var world = new DontMonitorWorld(flagged: false);
        await world.ApplyAsync(true);

        var (status, code, _) = await PostAsync(world, other == "value" ? Body(false) : Body(true, reason: "Another good reason"));

        (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_REQUEST_ID_USED"));
        world.Flag.Should().BeTrue();
        world.Writer.Created.Should().ContainSingle();
    }

    // ── Clear ────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AClear_RunsThePassOnTheFlaggedRecord_AsksTheRightsAgain_ThenWrites()
    {
        var world = new DontMonitorWorld(flagged: true) { Pass = Answers(Completed(baselined: 3, pastDue: 2)) };

        var (status, _, body) = await PostAsync(world, Body(false));

        status.Should().Be(HttpStatusCode.OK, "past due items need no confirmation");
        world.Steps.Should().Equal("rights", "membership", "key", "pass", "rights", "membership", "flag", "decision");
        world.Flag.Should().BeFalse();
        body.GetProperty("baselined").GetInt32().Should().Be(3);
        body.GetProperty("pastDue").GetInt32().Should().Be(2);
        world.Writer.Row.GetAttributeValue<string>("sprk_actioncode").Should().Be("monitoring.flag.clear");
    }

    [Theory]
    [InlineData(SignalBaselineOutcome.Busy, HttpStatusCode.Conflict, "MONITORING_BASELINE_BUSY")]
    [InlineData(SignalBaselineOutcome.Failed, HttpStatusCode.ServiceUnavailable, "MONITORING_BASELINE_FAILED")]
    [InlineData(SignalBaselineOutcome.Refused, HttpStatusCode.ServiceUnavailable, "MONITORING_BASELINE_FAILED")]
    [InlineData(SignalBaselineOutcome.More, HttpStatusCode.ServiceUnavailable, "MONITORING_BASELINE_FAILED")]
    public async Task APassThatDidNotComplete_ClearsNothing(SignalBaselineOutcome outcome, HttpStatusCode status, string code)
    {
        // Failed is also the answer for a record that the read of the pass did not return.
        var world = new DontMonitorWorld(flagged: true) { Pass = Answers(new SignalBaselineResult(outcome, SignalBaseline.RecordNotReturned)) };

        var answer = await PostAsync(world, Body(false));

        (answer.Status, answer.Code).Should().Be((status, code));
        NothingIsWritten(world);
    }

    [Fact]
    public async Task APassThatThrows_IsFailed_AndClearsNothing()
    {
        var world = new DontMonitorWorld(flagged: true) { Pass = _ => throw new InvalidOperationException("not proven") };

        (await world.ApplyAsync(false)).Status.Should().Be(DontMonitorStatus.BaselineFailed);
        NothingIsWritten(world);
    }

    [Fact]
    public async Task APassOverItsLimit_IsFailed_AndACallerWhoWentAway_IsNot()
    {
        var world = new DontMonitorWorld(flagged: true)
        {
            Pass = async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Completed();
            },
        };

        var running = world.ApplyAsync(false);
        running.IsCompleted.Should().BeFalse();
        world.Clock.Advance(DontMonitorService.PassLimit);
        (await running).Status.Should().Be(DontMonitorStatus.BaselineFailed);

        using var gone = new CancellationTokenSource();
        var abandoned = world.ApplyAsync(false, ct: gone.Token);
        await gone.CancelAsync();
        await FluentActions.Awaiting(() => abandoned).Should().ThrowAsync<OperationCanceledException>();
        NothingIsWritten(world);
    }

    // ── What has to be confirmed ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhatThePassCouldNotTake_Is409_AndExactlyItsConfirmClears()
    {
        var world = new DontMonitorWorld(flagged: true) { Pass = Answers(Completed(2, 1, 4, 3, "READ-1", "HIDDEN-1", "HIDDEN-2")) }
            .WithPolicy("READ-1", readable: true).WithPolicy("HIDDEN-1", readable: false);

        var (status, code, body) = await PostAsync(world, Body(false));

        (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_CONFIRMATION_REQUIRED"));
        body.GetProperty("pastDue").GetInt32().Should().Be(3);
        var confirm = body.GetProperty("confirm");
        confirm.GetRawText().Should().Be("{\"willRaise\":2,\"refused\":1,\"passedOver\":[\"READ-1\"],\"passedOverOthers\":2}");
        body.GetRawText().Should().NotContain("HIDDEN");
        NothingIsWritten(world);

        var confirmed = await PostAsync(world, Body(false, confirm));

        confirmed.Status.Should().Be(HttpStatusCode.OK);
        world.Steps.Count(s => s == "pass").Should().Be(2, "the confirmation is compared with a pass of its own call");
        using var facts = JsonDocument.Parse(world.Writer.Row.GetAttributeValue<string>("sprk_factsnapshot"));
        facts.RootElement.GetProperty("facts").GetProperty("passedOverPolicies").GetInt32().Should().Be(3);
        facts.RootElement.GetRawText().Should().NotContain("READ-1").And.NotContain("HIDDEN");
    }

    [Theory]
    [InlineData(1, 1, "READ-1", 1)]
    [InlineData(2, 0, "READ-1", 1)]
    [InlineData(2, 1, "READ-2", 1)]
    [InlineData(2, 1, null, 1)]
    [InlineData(2, 1, "READ-1", 0)]
    public async Task AConfirmThatSaysAnythingElse_ClearsNothing(int willRaise, int refused, string? passedOver, int others)
    {
        var world = new DontMonitorWorld(flagged: true) { Pass = Answers(Completed(2, 1, 0, 0, "READ-1", "HIDDEN-1")) }
            .WithPolicy("READ-1", readable: true).WithPolicy("HIDDEN-1", readable: false);

        var result = await world.ApplyAsync(false, new DontMonitorConfirmation(willRaise, refused, passedOver is null ? null : [passedOver], others));

        result.Status.Should().Be(DontMonitorStatus.ConfirmationRequired);
        NothingIsWritten(world);

        (await world.ApplyAsync(false, new DontMonitorConfirmation(2, 1, ["READ-1"], 1))).Status.Should().Be(DontMonitorStatus.Ok);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 0, 1)]
    public async Task EachOfTheThree_NeedsAConfirmation(int willRaise, int refused, int passedOver)
    {
        var world = new DontMonitorWorld(flagged: true) { Pass = Answers(Completed(willRaise, refused, passedOver: [.. Enumerable.Repeat("UNKNOWN", passedOver)])) };

        (await world.ApplyAsync(false)).Status.Should().Be(DontMonitorStatus.ConfirmationRequired);
        NothingIsWritten(world);
    }

    // ── Between the pass and the write ───────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("read", DontMonitorStatus.RecordNotFound)]
    [InlineData("write", DontMonitorStatus.WriteRequired)]
    [InlineData("membership", DontMonitorStatus.AdminRequired)]
    [InlineData("no answer", DontMonitorStatus.Unavailable)]
    [InlineData("another person", DontMonitorStatus.Unavailable)]
    public async Task ARightLostDuringThePass_ClearsNothing_AlsoWithAConfirm(string lost, DontMonitorStatus expected)
    {
        var world = new DontMonitorWorld(flagged: true);
        world.Pass = _ =>
        {
            switch (lost)
            {
                case "read": world.Rights = _ => AccessRights.None; break;
                case "write": world.Rights = _ => AccessRights.Read; break;
                case "membership": world.IsMember = false; break;
                case "no answer": world.Rights = _ => null; break;
                default: world.Identity = Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerIdentityAnswer.Known(Guid.NewGuid()); break;
            }

            return Task.FromResult(Completed(willRaise: 1));
        };

        (await world.ApplyAsync(false, new DontMonitorConfirmation(1, 0, [], 0))).Status.Should().Be(expected);
        NothingIsWritten(world);
    }

    [Fact]
    public async Task ARecordWrittenMeanwhile_IsDecidedAgainOnce_AndThenIs409()
    {
        var once = new DontMonitorWorld(flagged: true);
        once.BeforeFlagWrite = () =>
        {
            once.BeforeFlagWrite = null;
            once.SetFlag(true);
        };
        (await once.ApplyAsync(false)).Response!.Changed.Should().BeTrue();
        once.Steps.Count(s => s == "pass").Should().Be(2);
        once.Writer.Created.Should().ContainSingle();

        var always = new DontMonitorWorld(flagged: true);
        always.BeforeFlagWrite = () => always.SetFlag(true);
        var (status, code, _) = await PostAsync(always, Body(false));
        (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_RECORD_CHANGED"));
        always.Writer.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task AFlagThatSomebodyElseClearedDuringThePass_IsNotSaidToBeThisPersonsChange()
    {
        var world = new DontMonitorWorld(flagged: true);
        world.Pass = _ =>
        {
            world.SetFlag(false);
            return Task.FromResult(Completed());
        };

        (await world.ApplyAsync(false)).Response!.Changed.Should().BeFalse();

        world.FlagWrites.Should().BeEmpty();
        world.Writer.Row.GetAttributeValue<string>("sprk_factsnapshot").Should().Contain("no decision was recorded for it");
    }

    // ── The Decision Record ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecordWithoutAnOwnerForItsDecision_Is409_BeforeTheFlagAndThePass(bool value)
    {
        var world = new DontMonitorWorld(flagged: !value, RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, "no unit"));

        var (status, code, _) = await PostAsync(world, Body(value));

        (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_DECISION_REFUSED"));
        world.Steps.Should().NotContain("pass");
        NothingIsWritten(world, flag: !value);
    }

    [Fact]
    public async Task ADecisionThatCannotBeWritten_Is503_AndTheSameRequestWritesIt()
    {
        var world = new DontMonitorWorld(flagged: false) { DecisionFault = new TimeoutException("Jane Example") };

        var (status, code, _) = await PostAsync(world, Body(true));

        (status, code).Should().Be((HttpStatusCode.ServiceUnavailable, "MONITORING_DECISION_NOT_RECORDED"));
        world.Flag.Should().BeTrue();
        world.Writer.Created.Should().BeEmpty();

        world.DecisionFault = null;
        (await world.ApplyAsync(true)).Status.Should().Be(DontMonitorStatus.Ok);
        world.Writer.Created.Should().ContainSingle();
    }

    [Fact]
    public async Task ACallerWhoGoesAwayAtTheFlagWrite_LeavesNoFlagWithoutItsDecision()
    {
        using var gone = new CancellationTokenSource();
        var world = new DontMonitorWorld(flagged: false) { BeforeFlagWrite = gone.Cancel };

        (await world.ApplyAsync(true, ct: gone.Token)).Status.Should().Be(DontMonitorStatus.Ok);

        world.Flag.Should().BeTrue();
        world.Writer.Created.Should().ContainSingle();
        world.Writer.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.Is<CancellationToken>(t => !t.IsCancellationRequested)), Times.Once);
    }

    // ── 400, 401, 403, 404 ───────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> Malformed() => new()
    {
        "", "null", "[]", "{", "{\"dontMonitor\":\"yes\"}",
        $"{{\"reason\":\"{Reason}\",\"requestId\":\"{RequestId}\"}}",
        $"{{\"dontMonitor\":true,\"reason\":\"{Reason}\"}}",
        $"{{\"dontMonitor\":true,\"reason\":\"{Reason}\",\"requestId\":\"{Guid.Empty}\"}}",
        $"{{\"dontMonitor\":true,\"requestId\":\"{RequestId}\"}}",
        $"{{\"dontMonitor\":true,\"reason\":\"{new string('x', 9)}   \",\"requestId\":\"{RequestId}\"}}",
        $"{{\"dontMonitor\":true,\"reason\":\"{new string('x', 501)}\",\"requestId\":\"{RequestId}\"}}",
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task AMalformedBody_Is400_AndNothingIsWritten(string body)
    {
        var world = new DontMonitorWorld(flagged: false);

        var (status, code, _) = await PostAsync(world, body);

        (status, code).Should().Be((HttpStatusCode.BadRequest, "MONITORING_INVALID_REQUEST"));
        NothingIsWritten(world, flag: false);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(500)]
    public async Task AReasonAtItsLimits_IsTaken(int length) =>
        (await PostAsync(new DontMonitorWorld(flagged: false), Body(true, reason: new string('x', length)))).Status.Should().Be(HttpStatusCode.OK);

    [Fact]
    public async Task ABodyThatNamesAPerson_ChangesNothingInTheDecision()
    {
        var world = new DontMonitorWorld(flagged: false);
        var other = Guid.NewGuid();

        var (status, _, _) = await PostAsync(world, new { dontMonitor = true, reason = Reason, requestId = RequestId, person = other, confirmedByUserId = other, userId = other });

        status.Should().Be(HttpStatusCode.OK);
        world.Writer.Row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(DontMonitorWorld.Caller);
        world.Writer.Row.GetAttributeValue<string>("sprk_factsnapshot").Should().NotContain(other.ToString());
    }

    [Fact]
    public async Task NoToken_Is401_AndNothingIsAsked()
    {
        var world = new DontMonitorWorld(flagged: false);

        (await PostAsync(world, Body(true), client: _fixture.CreateUnauthenticatedClient())).Status.Should().Be(HttpStatusCode.Unauthorized);
        world.Steps.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnknownRecord_AnUnreadableOneAndATableWithoutTheFlag_AreOne404()
    {
        var answers = new List<(HttpStatusCode, string?, string?)>();
        foreach (var (table, id) in new[]
                 {
                     ("sprk_matter", Guid.NewGuid()), ("sprk_memo", DontMonitorWorld.Record), ("sprk_billingevent", DontMonitorWorld.Record),
                     ("account", DontMonitorWorld.Record), ("sprk_matter", Guid.Empty),
                 })
        {
            var (status, code, body) = await PostAsync(new DontMonitorWorld(flagged: false), Body(true), table, id);
            answers.Add((status, code, body.GetProperty("detail").GetString()));
        }

        answers.Distinct().Should().ContainSingle().Which.Should().Match<(HttpStatusCode Status, string? Code, string? Detail)>(
            a => a.Status == HttpStatusCode.NotFound && a.Code == "MONITORING_RECORD_NOT_FOUND");
    }

    [Theory]
    [InlineData("no write", HttpStatusCode.Forbidden, "MONITORING_RECORD_WRITE_REQUIRED")]
    [InlineData("no member", HttpStatusCode.Forbidden, "MONITORING_ADMIN_REQUIRED")]
    [InlineData("membership fault", HttpStatusCode.ServiceUnavailable, "MONITORING_UNAVAILABLE")]
    public async Task ACallerWhoMayNot_IsRefused_BeforeTheBodyIsRead(string who, HttpStatusCode status, string code)
    {
        var world = new DontMonitorWorld(flagged: false);
        switch (who)
        {
            case "no write": world.Rights = _ => AccessRights.Read; break;
            case "no member": world.IsMember = false; break;
            default: world.MembershipFault = new TimeoutException(); break;
        }

        var answer = await PostAsync(world, "{ not json");

        (answer.Status, answer.Code).Should().Be((status, code));
        world.Steps.Should().NotContain("key");
        NothingIsWritten(world, flag: false);
    }

    [Fact]
    public async Task TheLog_HasNoReason()
    {
        var world = new DontMonitorWorld(flagged: true) { DecisionFault = new TimeoutException(Reason) };

        await world.ApplyAsync(false);

        world.ServiceLog.Entries.Should().NotBeEmpty();
        world.ServiceLog.Entries.Concat(world.AccessLog.Entries).Concat(world.Writer.Log.Entries).Select(e => e.Message).Should().NotContain(m => m.Contains(Reason));
    }
}
