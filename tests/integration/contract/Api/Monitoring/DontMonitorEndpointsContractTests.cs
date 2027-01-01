using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Monitoring;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Api.Admin;
using Sprk.Bff.Api.Tests.TestInfrastructure;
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

    private static JsonElement Facts(Entity row)
    {
        using var snapshot = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_factsnapshot"));
        return snapshot.RootElement.GetProperty("facts").Clone();
    }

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

        (await world.ApplyAsync(true)).Should().Match<DontMonitorResult>(r => r.Status == DontMonitorStatus.Ok && r.Response!.Changed == false);

        world.Flag.Should().BeFalse();
        world.Writer.Created.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFlagThatHasTheValue_IsNotWritten_AndEachRequestIdHasItsOwnDecision(bool value)
    {
        var world = new DontMonitorWorld(flagged: value);

        foreach (var requestId in new[] { Guid.NewGuid(), Guid.NewGuid() })
        {
            var first = await world.ApplyAsync(value, new DontMonitorConfirmation(7, 7, [], 7), requestId);
            var repeat = await world.ApplyAsync(value, requestId: requestId);

            first.Response!.Changed.Should().BeFalse();
            repeat.Response.Should().Be(first.Response);
        }

        world.FlagWrites.Should().BeEmpty();
        world.Steps.Should().NotContain("pass");
        world.Writer.Created.Should().HaveCount(2).And.OnlyHaveUniqueItems(row => row.Id);
        var facts = Facts(world.Writer.Created[1]);
        facts.GetProperty("flagChanged").GetBoolean().Should().BeFalse();
        facts.GetRawText().Should().NotContain("willRaise");
        facts.TryGetProperty("baselineRan", out _).Should().Be(!value, "only a clear has a baseline");
    }

    [Fact]
    public async Task ARequestWhoseDecisionWasNeverWritten_IsDecidedAnew_AfterAnotherOne()
    {
        var (k1, k2) = (Guid.NewGuid(), Guid.NewGuid());
        object With(bool value, Guid requestId) => new { dontMonitor = value, reason = Reason, requestId };
        var world = new DontMonitorWorld(flagged: false) { DecisionFault = new TimeoutException() };

        (await PostAsync(world, With(true, k1))).Code.Should().Be("MONITORING_DECISION_NOT_RECORDED");
        world.Steps.Count(s => s == "decision").Should().Be(2);
        world.ServiceLog.Entries.Should().ContainSingle(e => e.EventId == DecisionRecordEvents.DontMonitorNotRecorded);
        world.DecisionFault = null;
        (await PostAsync(world, With(false, k2))).Status.Should().Be(HttpStatusCode.OK);
        world.Flag.Should().BeFalse();
        world.Steps.Clear();
        (await PostAsync(world, With(true, k1))).Body.GetProperty("changed").GetBoolean().Should().BeTrue();

        world.Flag.Should().BeTrue();
        world.Steps.Should().ContainInOrder("rights", "membership", "flag", "decision");
        world.Writer.Created.Select(row => row.GetAttributeValue<string>("sprk_actioncode")).Should().Equal("monitoring.flag.clear", "monitoring.flag.set");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ARecordOfTheSameRequestId_WrittenMeanwhile_IsFoundBeforeTheFlagWrite(bool value, bool otherContent)
    {
        // The other attempt ends in the pass, or for a set while the record is read.
        var world = new DontMonitorWorld(flagged: !value);
        var asked = 0;
        async Task OtherAttemptAsync()
        {
            var request = DontMonitorWorld.Request(value, reason: otherContent ? "Another good reason" : Reason);
            await world.Writer.Writer.WriteDontMonitorDecisionAsync(request, await world.Writer.Writer.PreflightDontMonitorDecisionAsync(request));
        }

        if (value)
        {
            world.ReadFault = query =>
            {
                if (query.EntityName == DontMonitorWorld.Table && ++asked == 1) OtherAttemptAsync().GetAwaiter().GetResult();
                return null;
            };
        }
        else
        {
            world.Pass = async _ =>
            {
                await OtherAttemptAsync();
                return Completed();
            };
        }

        var result = await world.ApplyAsync(value);

        result.Status.Should().Be(otherContent ? DontMonitorStatus.RequestIdUsed : DontMonitorStatus.Ok);
        (result.Response?.Changed ?? false).Should().BeFalse();
        world.FlagWrites.Should().BeEmpty();
        world.Writer.Created.Should().ContainSingle();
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
        world.Steps.Should().Equal("rights", "membership", "key", "pass", "rights", "membership", "key", "flag", "decision");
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
        confirmed.Body.GetProperty("baselined").GetInt32().Should().Be(4, "the first call wrote them, and they still stand");
        var facts = Facts(world.Writer.Row);
        facts.GetProperty("standAsBaselinedWhenCleared").GetInt32().Should().Be(4);
        facts.GetProperty("passedOverPolicies").GetInt32().Should().Be(3);
        facts.GetRawText().Should().NotContain("READ-1").And.NotContain("HIDDEN");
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
        var (status, code, body) = await PostAsync(always, Body(false));
        (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_RECORD_CHANGED"));
        body.GetProperty("detail").GetString().Should().Be(TheRecordChanged);
        always.Writer.Created.Should().BeEmpty();
        TheUnknownWriteIsLogged(always, false, "DBConcurrencyException", "RecordChanged");
    }

    [Fact]
    public async Task ARecordWrittenDuringThePass_IsEvaluatedAgainOnce_BeforeTheFlagIsCleared()
    {
        var once = new DontMonitorWorld(flagged: true);
        var willRaise = 0;
        once.Pass = _ =>
        {
            var result = new SignalBaselineResult(SignalBaselineOutcome.Completed) { WillRaise = willRaise };
            if (willRaise == 0) once.SetFlag(true);
            willRaise = 1;
            return Task.FromResult(result);
        };
        var asked = await once.ApplyAsync(false);
        (asked.Status, asked.Confirm!.WillRaise).Should().Be((DontMonitorStatus.ConfirmationRequired, 1), "the second pass evaluates the record as it is now");
        NothingIsWritten(once);

        var always = new DontMonitorWorld(flagged: true);
        always.Pass = _ =>
        {
            always.SetFlag(true);
            return Task.FromResult(new SignalBaselineResult(SignalBaselineOutcome.Completed));
        };
        (await always.ApplyAsync(false)).Status.Should().Be(DontMonitorStatus.RecordChanged);
        always.Steps.Count(s => s == "pass").Should().Be(2);
        NothingIsWritten(always);
        always.ServiceLog.Entries.Should().NotContain(e => e.EventId == DecisionRecordEvents.DontMonitorNotAnswered);
    }

    // ── After a flag write that met another row version: it can have landed ──────────────────────────────────────────────

    private const string TheRecordChanged = "The record changed while the request ran. Check the record and send the request again.";

    private static void TheUnknownWriteIsLogged(DontMonitorWorld world, bool value, params string[] says)
    {
        world.ServiceLog.Entries.Should().NotContain(e => e.EventId == DecisionRecordEvents.DontMonitorNotRecorded);
        world.ServiceLog.Entries.Should().ContainSingle(e => e.EventId == DecisionRecordEvents.DontMonitorNotAnswered).Which.Message.Should()
            .ContainAll([value.ToString(), DontMonitorWorld.Record.ToString(), RequestId.ToString(), .. says])
            .And.NotContainAny(Reason, DontMonitorWorld.Caller.ToString());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task AfterAConflict_TheDecisionIsWritten_AlsoWhenTheCallerHasGone_OrItsFirstTryFails(bool value, bool gone)
    {
        using var caller = new CancellationTokenSource();
        var world = new DontMonitorWorld(flagged: !value);
        world.BeforeFlagWrite = () =>
        {
            world.SetFlag(value);
            if (gone) caller.Cancel();
        };
        world.OnDecision = _ =>
        {
            world.OnDecision = null;
            return gone ? null : new TimeoutException();
        };

        (await world.ApplyAsync(value, ct: caller.Token)).Should().Match<DontMonitorResult>(r => r.Status == DontMonitorStatus.Ok && r.Response!.Changed == null);

        NobodyCanTell(world, value ? "Monitoring is off" : "Monitoring is on");
        world.Steps.Count(s => s == "decision").Should().Be(gone ? 1 : 2);
        world.Writer.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.Is<CancellationToken>(t => t.IsCancellationRequested)), Times.Never);
        world.ServiceLog.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AfterAConflict_ADecisionThatCannotBeWritten_IsLoggedOnce_AndNotSaidToBeUnchanged(bool value)
    {
        var world = new DontMonitorWorld(flagged: !value) { DecisionFault = new TimeoutException() };
        world.BeforeFlagWrite = () => world.SetFlag(value);

        var (status, code, body) = await PostAsync(world, Body(value));

        (status, code).Should().Be((HttpStatusCode.ServiceUnavailable, "MONITORING_DECISION_NOT_RECORDED"));
        body.GetProperty("detail").GetString().Should().StartWith("Don't Monitor was changed");
        world.Steps.Count(s => s == "decision").Should().Be(2);
        var error = world.ServiceLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which;
        error.EventId.Should().Be(DecisionRecordEvents.DontMonitorNotRecorded);
        error.Message.Should().Contain(RequestId.ToString());
    }

    [Theory]
    [InlineData("unfiled", true, "RecordUnfiled")]
    [InlineData("unfiled", false, "RecordUnfiled")]
    [InlineData("its record is unfiled", true, "ParentUnfiled")]
    [InlineData("busy", false, "BaselineBusy")]
    [InlineData("to confirm", false, "ConfirmationRequired")]
    [InlineData("a fault", true, "Unavailable")]
    public async Task AfterAConflict_AnyOtherEnd_IsLoggedOnce_AndNoAnswerSaysThatNothingWasChanged(string end, bool value, string logged)
    {
        foreach (var gone in new[] { false, true })
        {
            using var caller = new CancellationTokenSource();
            var world = end == "its record is unfiled" ? Chain("sprk_todo > sprk_event", flagged: !value, filed: true) : Filed("sprk_todo", flagged: !value, teamOwned: false, filed: true);
            var passes = 0;
            world.Pass = _ => Task.FromResult(++passes == 1 ? Completed() : end == "busy" ? new SignalBaselineResult(SignalBaselineOutcome.Busy) : Completed(willRaise: 1));
            world.BeforeFlagWrite = () =>
            {
                world.SetFlag(end is "busy" or "to confirm" ? !value : value);
                if (end == "unfiled") world.Row.Attributes.Remove("sprk_regardingmatter");
                if (end == "its record is unfiled") world.Writer.Rows.Single(r => r.Key.Table == "sprk_event").Value.Attributes.Remove("sprk_regardingmatter");
                if (end == "a fault") world.ReadFault = query => query.EntityName != "sprk_todo" ? null : gone ? new OperationCanceledException() : new TimeoutException();
                if (gone) caller.Cancel();
            };

            DontMonitorStatus status;
            if (gone)
            {
                status = (await world.ApplyAsync(value, ct: caller.Token)).Status;
            }
            else
            {
                var (_, code, body) = await PostAsync(world, Body(value), "sprk_todo");
                status = code == "MONITORING_RECORD_CHANGED" ? DontMonitorStatus.RecordChanged : DontMonitorStatus.Unavailable;
                body.GetProperty("detail").GetString().Should().Be(
                    end == "a fault" ? "The request could not be carried out now. Send the same request again." : TheRecordChanged);
            }

            status.Should().Be(end == "a fault" ? DontMonitorStatus.Unavailable : DontMonitorStatus.RecordChanged);
            TheUnknownWriteIsLogged(world, value, "sprk_todo", "DBConcurrencyException", logged);
            world.Writer.Created.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task AFlagThatSomebodyElseClearedDuringThePass_IsNotSaidToBeThisPersonsChange()
    {
        var world = new DontMonitorWorld(flagged: true);
        world.Pass = _ =>
        {
            world.SetFlag(false);
            return Task.FromResult(Completed(baselined: 2));
        };

        (await world.ApplyAsync(false)).Response!.Changed.Should().BeFalse();

        world.FlagWrites.Should().BeEmpty();
        world.Steps.Count(s => s == "pass").Should().Be(1);
        var facts = Facts(world.Writer.Row);
        facts.GetProperty("flagChanged").GetBoolean().Should().BeFalse();
        facts.GetProperty("standAsBaselinedWhenCleared").GetInt32().Should().Be(2, "its pass did run");
        facts.TryGetProperty("baselineRan", out _).Should().BeFalse();
    }

    private static void NobodyCanTell(DontMonitorWorld world, string outcome)
    {
        var facts = Facts(world.Writer.Created.Should().ContainSingle().Which);
        facts.GetProperty("flagChanged").GetString().Should().Be("unknown");
        facts.GetProperty("note").GetString().Should().Contain("not known");
        facts.GetRawText().Should().NotContain("already").And.NotContain("baselineRan");
        world.Writer.Row.GetAttributeValue<string>("sprk_steps").Should().Contain("Unknown").And.NotContain("Unchanged");
        world.Writer.Row.GetAttributeValue<string>("sprk_name").Should().Contain(outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConflictWithTheOwnWriteThatHadLanded_IsNotSaidToBeAnybodysChange(bool value)
    {
        var world = new DontMonitorWorld(flagged: !value) { Pass = Answers(Completed(baselined: 2)) };
        world.BeforeFlagWrite = () => world.SetFlag(value);

        var (status, _, body) = await PostAsync(world, Body(value));

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("changed").ValueKind.Should().Be(JsonValueKind.Null);
        NobodyCanTell(world, value ? "Monitoring is off, by whom is not known" : "Monitoring is on, by whom is not known");
        world.Steps.Count(s => s == "pass").Should().Be(value ? 0 : 1);
        if (!value) Facts(world.Writer.Row).GetProperty("standAsBaselinedWhenCleared").GetInt32().Should().Be(2, "the pass of the first attempt ran");

        (await PostAsync(world, Body(value))).Body.GetProperty("changed").GetBoolean().Should().BeFalse("the repeat finds the record and writes nothing");
    }

    [Theory]
    [InlineData(false)] // after the first pass, before its write
    [InlineData(true)] // during the second pass
    public async Task AFlagThatSomebodyElseClearedBeforeAWriteThatConflicts_KeepsTheNumbersOfTheLastPass(bool inTheSecondPass)
    {
        var world = new DontMonitorWorld(flagged: true);
        var passes = 0;
        world.Pass = _ =>
        {
            if (++passes == 2) world.SetFlag(false);
            return Task.FromResult(Completed(baselined: passes * 2));
        };
        world.Rights = _ =>
        {
            if (passes == 1) world.SetFlag(inTheSecondPass);
            return AccessRights.Read | AccessRights.Write;
        };

        (await world.ApplyAsync(false)).Should().Match<DontMonitorResult>(r => r.Status == DontMonitorStatus.Ok && r.Response!.Changed == null);

        world.FlagWrites.Should().BeEmpty();
        passes.Should().Be(inTheSecondPass ? 2 : 1);
        NobodyCanTell(world, "Monitoring is on, by whom is not known");
        Facts(world.Writer.Row).GetProperty("standAsBaselinedWhenCleared").GetInt32().Should().Be(passes * 2);
    }

    [Fact]
    public async Task ARecordOfTheSameRequestId_FoundAfterAConflict_IsNotSaidToBeUnchanged()
    {
        var world = new DontMonitorWorld(flagged: false);
        world.BeforeFlagWrite = () =>
        {
            world.BeforeFlagWrite = null;
            world.ApplyAsync(true).GetAwaiter().GetResult().Response!.Changed.Should().BeTrue();
        };

        (await world.ApplyAsync(true)).Should().Match<DontMonitorResult>(r => r.Status == DontMonitorStatus.Ok && r.Response!.Changed == null);

        world.FlagWrites.Should().ContainSingle();
        world.Writer.Created.Should().ContainSingle();
    }

    // ── The Decision Record ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecordWithoutAnOwnerForItsDecision_Is409_BeforeTheFlagAndThePass(bool value)
    {
        var world = new DontMonitorWorld(flagged: !value, RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, "no unit"));

        var (status, code, body) = await PostAsync(world, Body(value));

        (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_DECISION_REFUSED"));
        body.GetProperty("detail").GetString().Should().Be("No Decision Record can be filed about this record, so nothing was changed.");
        world.Steps.Should().NotContain("pass");
        NothingIsWritten(world, flag: !value);
    }

    private const string FileTheRecordFirst =
        "No Decision Record can be filed about this record, so nothing was changed. File the record first, for example under its matter, and send the request again.";

    private const string ItsRecordIsNotFiled =
        "No Decision Record can be filed about this record, so nothing was changed. The record this one belongs to is not filed yet.";

    /// <summary>The four tables whose rows may be filed under nothing, and a matter of the directory.</summary>
    private static DontMonitorWorld Filed(string table, bool flagged, bool teamOwned, bool filed = false)
    {
        var matter = Guid.NewGuid();
        var extra = filed ? new Dictionary<string, object> { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter) } : [];
        var owners = OwnershipDirectory.Standard().WithOrdinaryRoot("sprk_matter", matter)
            .WithRecord(table, DontMonitorWorld.Record, OwnershipDirectory.GeneralBu, owningTeam: teamOwned ? OwnershipDirectory.GeneralTeam : null, extra: extra);
        var world = new DontMonitorWorld(flagged, table: table, owners: owners.Resolver());
        foreach (var column in owners.Row(table, DontMonitorWorld.Record).Attributes.Where(a => a.Key != "versionnumber"))
            world.Row[column.Key] = column.Value;
        return world;
    }

    [Theory]
    [InlineData("sprk_communication", false)]
    [InlineData("sprk_communication", true)]
    [InlineData("sprk_todo", false)]
    [InlineData("sprk_event", false)]
    [InlineData("sprk_servicerequest", false)]
    public async Task ARecordFiledUnderNothing_Is409_BeforeTheFlagAndThePass(string table, bool teamOwned)
    {
        foreach (var value in new[] { true, false })
        {
            var world = Filed(table, flagged: !value, teamOwned);

            var (status, code, body) = await PostAsync(world, Body(value), table);

            (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_DECISION_REFUSED"));
            body.GetProperty("detail").GetString().Should().Be(FileTheRecordFirst);
            world.Steps.Should().NotContain("pass");
            NothingIsWritten(world, flag: !value);
        }
    }

    [Theory]
    [InlineData("sprk_servicerequest", true, false)]
    [InlineData("sprk_todo", true, false)]
    [InlineData("sprk_event", true, false)]
    [InlineData("sprk_communication", false, true)]
    [InlineData("sprk_todo", false, true)]
    [InlineData("sprk_event", false, true)]
    [InlineData("sprk_servicerequest", false, true)]
    public async Task ARecordThatIsFiled_OrIsATeamsAndNoCommunication_IsTaken(string table, bool teamOwned, bool filed)
    {
        foreach (var value in new[] { true, false })
        {
            var world = Filed(table, flagged: !value, teamOwned, filed);

            (await PostAsync(world, Body(value), table)).Status.Should().Be(HttpStatusCode.OK);

            world.Flag.Should().Be(value);
            world.Writer.Created.Should().ContainSingle();
        }
    }

    private static readonly Guid ChainMatter = Guid.Parse("00460000-0000-4000-8000-0000000002a1");
    private static readonly Guid ChainBudget = Guid.Parse("00460000-0000-4000-8000-0000000002a2");

    /// <summary>
    /// A chain of records, the one the decision is about first and each filed under the next: "table" is a person's, "table*" a team's, "table!" a
    /// secure root. It ends at a matter of the directory, or under nothing. The owner is the real resolver's.
    /// </summary>
    private static DontMonitorWorld Chain(string chain, bool flagged, bool filed = false, bool alsoUnderABudget = false)
    {
        var tables = chain.Split(" > ");
        var owners = OwnershipDirectory.Standard();
        var ids = tables.Select((_, i) => i == 0 ? DontMonitorWorld.Record : Guid.NewGuid()).ToArray();
        string Name(int i) => tables[i].TrimEnd('*', '!');
        static string Link(string from, string target) => (from, target) switch
        {
            ("sprk_ipright", "sprk_ipfamily") => "sprk_familyid",
            ("sprk_ipright", "sprk_ipright") => "sprk_parentrightid",
            ("sprk_ipright", "sprk_matter") => "sprk_matterid",
            _ => "sprk_regarding" + target["sprk_".Length..],
        };
        for (var i = 0; i < tables.Length; i++)
        {
            var extra = new Dictionary<string, object>();
            if (i + 1 < tables.Length)
                extra[Link(Name(i), Name(i + 1))] = new EntityReference(Name(i + 1), ids[i + 1]);
            else if (filed)
                extra[Link(Name(i), "sprk_matter")] = new EntityReference("sprk_matter", ChainMatter);
            if (i == 0 && alsoUnderABudget)
            {
                extra["sprk_regardingrecordid"] = ids[1].ToString("D"); // the next record is its first link
                extra["sprk_regardingbudget"] = new EntityReference("sprk_budget", ChainBudget);
            }

            if (tables[i].EndsWith('!'))
                owners.WithSecureRoot(Name(i), ids[i]);
            else
                owners.WithRecord(Name(i), ids[i], OwnershipDirectory.GeneralBu, isSecure: Name(i) == "sprk_ipfamily" ? false : null,
                    owningTeam: tables[i].EndsWith('*') ? OwnershipDirectory.GeneralTeam : null, extra: extra);
        }

        owners.WithOrdinaryRoot("sprk_matter", ChainMatter)
            .WithRecord("sprk_budget", ChainBudget, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam);
        var world = new DontMonitorWorld(flagged, table: Name(0), owners: owners.Resolver());
        if (chain.EndsWith('!')) world.Writer.ReadBackTeam = OwnershipDirectory.SecureNamedTeam;
        for (var i = 0; i < tables.Length; i++)
        {
            var row = owners.Row(Name(i), ids[i]);
            if (i > 0) world.Writer.Rows[(row.LogicalName, ids[i])] = row;
            else foreach (var column in row.Attributes.Where(a => a.Key != "versionnumber")) world.Row[column.Key] = column.Value;
        }

        return world;
    }

    [Theory]
    [InlineData("sprk_todo > sprk_communication")]
    [InlineData("sprk_todo > sprk_communication*")]
    [InlineData("sprk_event > sprk_event")]
    [InlineData("sprk_communication > sprk_event")]
    [InlineData("sprk_communication* > sprk_event", false)]
    [InlineData("sprk_todo > sprk_document")]
    [InlineData("sprk_todo > sprk_analysis")]
    [InlineData("sprk_todo > sprk_event > sprk_communication*")]
    [InlineData("sprk_servicerequest > sprk_communication")]
    [InlineData("sprk_servicerequest > sprk_todo*")]
    [InlineData("sprk_servicerequest > sprk_event*")]
    [InlineData("sprk_servicerequest > sprk_servicerequest")]
    public async Task ARecordWhoseChainEndsUnderNothing_Is409_BeforeTheFlagAndThePass_AndUnderAMatterItIsTaken(string chain, bool refused = true)
    {
        var table = chain.Split(' ')[0].TrimEnd('*');
        foreach (var value in new[] { true, false })
        {
            var world = Chain(chain, flagged: !value);

            var (status, code, body) = await PostAsync(world, Body(value), table);

            if (refused)
            {
                (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_DECISION_REFUSED"));
                body.GetProperty("detail").GetString().Should().Be(table == "sprk_servicerequest" ? FileTheRecordFirst : ItsRecordIsNotFiled);
                world.Steps.Should().NotContain("pass");
                NothingIsWritten(world, flag: !value);
            }
            else
            {
                status.Should().Be(HttpStatusCode.OK, "a team owns the record itself");
            }

            if (table == "sprk_servicerequest") continue; // what files its link does not file the request
            var filed = Chain(chain, flagged: !value, filed: true);
            (await PostAsync(filed, Body(value), table)).Status.Should().Be(HttpStatusCode.OK);
            filed.Writer.Created.Should().ContainSingle();
        }
    }

    [Theory]
    [InlineData("sprk_todo* > sprk_communication*")] // the To Do gives the owner itself
    [InlineData("sprk_todo* > sprk_communication")]
    [InlineData("sprk_todo > sprk_event*")]
    [InlineData("sprk_servicerequest* > sprk_communication")]
    [InlineData("sprk_servicerequest > sprk_document")]
    [InlineData("sprk_todo* > sprk_servicerequest*")]
    [InlineData("sprk_event* > sprk_servicerequest*")]
    [InlineData("sprk_communication* > sprk_servicerequest*")]
    public async Task ARecordThatATeamOwns_OrThatGetsItsOwnerFromOne_IsTaken(string chain)
    {
        foreach (var value in new[] { true, false })
            (await PostAsync(Chain(chain, flagged: !value), Body(value), chain.Split(' ')[0].TrimEnd('*'))).Status.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("sprk_todo")]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    public async Task ATeamsRecord_UnderAPersonsServiceRequest_IsTakenOnceTheRequestIsFiled(string table)
    {
        foreach (var value in new[] { true, false })
        {
            var world = Chain(table + "* > sprk_servicerequest", flagged: !value);

            var (status, code, body) = await PostAsync(world, Body(value), table);

            (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_DECISION_REFUSED"));
            body.GetProperty("detail").GetString().Should().Be(ItsRecordIsNotFiled);
            world.Steps.Should().NotContain("pass");
            NothingIsWritten(world, flag: !value);

            var filed = Chain(table + "* > sprk_servicerequest", flagged: !value, filed: true);
            (await PostAsync(filed, Body(value), table)).Status.Should().Be(HttpStatusCode.OK);
            filed.Writer.Created.Should().ContainSingle();
        }
    }

    [Theory]
    [InlineData("sprk_todo > sprk_ipfamily")]
    [InlineData("sprk_event > sprk_ipfamily")]
    [InlineData("sprk_communication > sprk_ipfamily")]
    [InlineData("sprk_event > sprk_ipright > sprk_ipfamily")]
    [InlineData("sprk_event > sprk_ipright* > sprk_ipfamily")]
    [InlineData("sprk_todo > sprk_ipfamily!")]
    [InlineData("sprk_event > sprk_ipfamily!")]
    [InlineData("sprk_communication > sprk_ipfamily!")]
    public async Task ARecordUnderAnIpFamily_IsTaken_AndASecureFamilyGivesTheSecureOwner(string chain)
    {
        foreach (var value in new[] { true, false })
        {
            var world = Chain(chain, flagged: !value);

            (await PostAsync(world, Body(value), chain.Split(' ')[0])).Status.Should().Be(HttpStatusCode.OK);

            world.Flag.Should().Be(value);
            world.Writer.Created.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("ownerid").Id
                .Should().Be(chain.EndsWith('!') ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.GeneralTeam);
        }
    }

    [Theory]
    [InlineData("sprk_event > sprk_ipright")]
    [InlineData("sprk_event > sprk_ipright*")]
    [InlineData("sprk_event > sprk_ipright", "its matter")]
    [InlineData("sprk_event > sprk_ipright*", "its matter")]
    [InlineData("sprk_event > sprk_ipright* > sprk_ipfamily", "only the family stamp")]
    [InlineData("sprk_event > sprk_ipright > sprk_ipright > sprk_ipfamily")] // the family of its parent right
    [InlineData("sprk_event > sprk_ipright* > sprk_ipright* > sprk_ipfamily")]
    public async Task ARecordUnderAnIpRightWithoutAFamily_Is409_BeforeTheFlagAndThePass(string chain, string? names = null)
    {
        foreach (var value in new[] { true, false })
        {
            var world = Chain(chain, flagged: !value, filed: names == "its matter");
            if (names == "only the family stamp")
            {
                var right = world.Writer.Rows.Single(r => r.Key.Table == "sprk_ipright").Value;
                right["sprk_regardingipfamily"] = right["sprk_familyid"];
                right.Attributes.Remove("sprk_familyid");
            }

            var (status, code, body) = await PostAsync(world, Body(value), "sprk_event");

            (status, code).Should().Be((HttpStatusCode.Conflict, "MONITORING_DECISION_REFUSED"));
            body.GetProperty("detail").GetString().Should().Be(ItsRecordIsNotFiled);
            world.Steps.Should().NotContain("pass");
            NothingIsWritten(world, flag: !value);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AToDoWhoseFirstLinkIsAnUnfiledEvent_IsRefused_AlsoWhenItNamesABudget(bool value)
    {
        var world = Chain("sprk_todo > sprk_event", flagged: !value, alsoUnderABudget: true);

        var (_, code, body) = await PostAsync(world, Body(value), "sprk_todo");

        code.Should().Be("MONITORING_DECISION_REFUSED");
        body.GetProperty("detail").GetString().Should().Be(ItsRecordIsNotFiled);
        NothingIsWritten(world, flag: !value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheFilingOfTheRecordThatGaveTheOwner_ThatCannotBeRead_Is503_AndNothingIsWritten(bool value)
    {
        var world = Chain("sprk_todo > sprk_communication*", flagged: !value);
        world.ReadFault = query => query.EntityName == "sprk_communication" ? new TimeoutException() : null;

        (await PostAsync(world, Body(value), "sprk_todo")).Code.Should().Be("MONITORING_UNAVAILABLE");

        world.Steps.Should().NotContain("pass");
        NothingIsWritten(world, flag: !value);
    }

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_todo")]
    [InlineData("sprk_event")]
    [InlineData("sprk_servicerequest")]
    public async Task AFilingThatCannotBeRead_Is503_AndNothingIsWritten(string table)
    {
        var world = Filed(table, flagged: false, teamOwned: true, filed: true);
        world.ReadFault = query => query.EntityName == table && query.ColumnSet.AllColumns ? new TimeoutException() : null;

        (await PostAsync(world, Body(true), table)).Code.Should().Be("MONITORING_UNAVAILABLE");

        NothingIsWritten(world, flag: false);
    }

    [Theory]
    [InlineData(true)] // the record landed, and its answer did not
    [InlineData(false)]
    public async Task ADecisionWhoseFirstTryTimesOut_IsTriedOnceMore_AndIs200_WithOneRecord(bool landed)
    {
        var world = new DontMonitorWorld(flagged: false);
        world.OnDecision = row =>
        {
            world.OnDecision = null;
            if (landed) world.Writer.Created.Add(row);
            return new TimeoutException();
        };

        var (status, _, body) = await PostAsync(world, Body(true));

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("changed").GetBoolean().Should().BeTrue();
        body.GetProperty("decisionRecordId").GetGuid().Should().Be(world.Writer.Row.Id);
        world.Steps.Count(s => s == "decision").Should().Be(2);
        world.ServiceLog.Entries.Should().NotContain(e => e.EventId == DecisionRecordEvents.DontMonitorNotRecorded);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task ACreateThatNeverAnswers_IsGivenUp_AndBothTriesEndWithinTheWriteLimit(int unanswered, bool recorded)
    {
        var world = new DontMonitorWorld(flagged: false);
        var creates = 0;
        world.Writer.Org.Setup(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).Returns((Entity row, CancellationToken _) =>
            ++creates <= unanswered ? new TaskCompletionSource<Guid>().Task : Task.FromResult(row.Id));

        var running = world.ApplyAsync(true);
        for (var tries = 0; tries < unanswered; tries++)
        {
            running.IsCompleted.Should().BeFalse();
            world.Clock.Advance(DontMonitorService.WriteLimit / 2);
            var next = tries + 2;
            SpinWait.SpinUntil(() => running.IsCompleted || creates >= next, TimeSpan.FromSeconds(10)).Should().BeTrue();
        }

        (await running.WaitAsync(TimeSpan.FromSeconds(10))).Status.Should().Be(recorded ? DontMonitorStatus.Ok : DontMonitorStatus.DecisionNotRecorded);
        creates.Should().Be(2);
    }

    public static TheoryData<Exception> Faults() => new(new TimeoutException(), new InvalidOperationException(), new OperationCanceledException(), new DBConcurrencyException());

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task AnyFaultAfterTheFlagWrite_IsNotRecorded_AndNeverUnavailable(Exception fault)
    {
        var world = new DontMonitorWorld(flagged: false) { DecisionFault = fault };

        (await world.ApplyAsync(true)).Status.Should().Be(DontMonitorStatus.DecisionNotRecorded);

        world.Steps.Count(s => s == "decision").Should().Be(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFlagWriteThatIsNotAnswered_IsUnavailable_AndLoggedOnce_AlsoWhenTheCallerHasGone(bool gone)
    {
        using var caller = new CancellationTokenSource();
        var world = new DontMonitorWorld(flagged: false);
        world.BeforeFlagWrite = () =>
        {
            if (gone) caller.Cancel();
            throw new TimeoutException("Jane Example");
        };

        (await world.ApplyAsync(true, ct: caller.Token)).Status.Should().Be(DontMonitorStatus.Unavailable);

        var error = world.ServiceLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which;
        error.EventId.Should().Be(DecisionRecordEvents.DontMonitorNotAnswered);
        error.Message.Should().ContainAll("True", "sprk_matter", DontMonitorWorld.Record.ToString(), RequestId.ToString(), "TimeoutException")
            .And.NotContainAny(Reason, DontMonitorWorld.Caller.ToString(), "Jane");
        NothingIsWritten(world, flag: false);
    }

    [Fact]
    public async Task ADecisionThatCannotBeWritten_Is503_AndARepeatRecordsTheValueThatTheFlagHas()
    {
        var world = new DontMonitorWorld(flagged: false) { DecisionFault = new TimeoutException("Jane Example") };

        var (status, code, body) = await PostAsync(world, Body(true));

        (status, code).Should().Be((HttpStatusCode.ServiceUnavailable, "MONITORING_DECISION_NOT_RECORDED"));
        body.GetProperty("detail").GetString().Should().Contain("not of this change");
        world.Flag.Should().BeTrue();
        world.Writer.Created.Should().BeEmpty();
        world.ServiceLog.Entries.Should().ContainSingle(e => e.EventId == DecisionRecordEvents.DontMonitorNotRecorded).Which.Message.Should()
            .ContainAll("sprk_matter", DontMonitorWorld.Record.ToString(), RequestId.ToString())
            .And.NotContainAny(Reason, DontMonitorWorld.Caller.ToString(), "Jane");

        world.DecisionFault = null;
        (await world.ApplyAsync(true)).Status.Should().Be(DontMonitorStatus.Ok);
        Facts(world.Writer.Created.Should().ContainSingle().Which).GetProperty("flagChanged").GetBoolean().Should().BeFalse();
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
