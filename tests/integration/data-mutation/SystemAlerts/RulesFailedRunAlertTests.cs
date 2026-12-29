using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// The rows of rules runs that ended without success (admin-monitoring-list-r1 FR-24): the real <see cref="EvaluateActionJobHandler"/> over the
/// rig of the evaluation tests, with the real <see cref="SystemAlertService"/> over an in-memory table and a group of one person.
/// </summary>
public sealed class RulesFailedRunAlertTests
{
    private const string Table = "sprk_systemalert";
    private const string GeneralKey = "rules:run-stopped-other";
    private const string UnknownTrigger = "ZZ.NO.SUCH.TRIGGER";
    private const string Secret = "Kestrel exhibits";
    private const int Final = JobContract.MaxDeliveryCount;
    private const int Open = 100000000;
    private const int Closed = 100000002;

    /// <summary>Only so that a broken time limit fails a test instead of blocking the run. No test waits for it.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(60);

    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Team = Guid.Parse("024a0000-0000-4000-8000-0000000000f1");
    private static readonly Guid Administrator = Guid.Parse("024a0000-0000-4000-8000-000000000001");

    private readonly InMemoryDataverse _alerts = new();
    private readonly ConcurrentQueue<Entity> _bells = new();
    private readonly CallerRecordAccessProbeDouble _probe = new();
    private readonly CapturingLoggerProvider _alertLogs = new();
    private readonly CapturingLogger<EvaluateActionJobHandler> _log = new();
    private readonly SystemAlertOptions _options = new() { Enabled = true, AdministratorTeamId = Team };

    /// <summary>Runs before a read of the alert row, and before the group is read for the bell.</summary>
    private Func<Task>? _beforeRow, _beforeBell;

    public RulesFailedRunAlertTests()
    {
        _alerts.Mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression query, CancellationToken _) =>
            {
                await (_beforeBell?.Invoke() ?? Task.CompletedTask);
                return new EntityCollection(query.EntityName switch
                {
                    "team" =>
                    [
                        new Entity("team", Team)
                        {
                            ["name"] = "System alerts", ["teamtype"] = new OptionSetValue(1), ["isdefault"] = false, ["systemmanaged"] = false,
                        },
                    ],
                    "systemuser" => [new Entity("systemuser", Administrator) { ["isdisabled"] = false, ["accessmode"] = new OptionSetValue(0) }],
                    _ => [],
                });
            });
        _alerts.Mock.Setup(s => s.CreateAsync(It.Is<Entity>(e => e.LogicalName == "appnotification"), It.IsAny<CancellationToken>()))
            .Returns((Entity bell, CancellationToken _) =>
            {
                _bells.Enqueue(bell);
                return Task.FromResult(Guid.NewGuid());
            });
        _probe.HoldsAppOnly(Administrator, SystemAlertRecipients.ReadPrivilege);
    }

    // ── When it raises ──────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("no base date", 1, JobStatus.Poisoned, "rules.action.incomplete", "rules:run-failed:rules.action.incomplete")]
    [InlineData("no release", Final, JobStatus.Failed, "rules.release.none", "rules:run-failed:rules.release.none")]
    [InlineData("another right", 1, JobStatus.Poisoned, "rules.evaluate.right_mismatch", GeneralKey)]
    [InlineData("no owner", Final, JobStatus.Failed, "rules.run.owner_refused", GeneralKey)]
    [InlineData("a fault before the run row", Final, JobStatus.Failed, "rules.run.fault", "rules:run-failed:rules.run.fault")]
    public async Task ProcessAsync_RunEndsForGood_LogsTheExactCodeAndRaisesOneRow(string run, int delivery, JobStatus status, string code, string key)
    {
        var rig = await RigAsync(run);
        var logged = 0;
        _beforeRow = () =>
        {
            logged = Ended(code).Count();
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(rig, delivery);

        outcome.Status.Should().Be(status);
        outcome.ErrorMessage.Should().Be(code);
        logged.Should().Be(1, "the log has the code before the alert is written");
        Ended(code).Should().ContainSingle().Which.Should().Contain(EvaluationRig.RunId(Payload()).ToString());

        var fields = _alerts.Writes.Should().ContainSingle().Which.Fields;
        fields["sprk_key"].Should().Be(key);
        ((OptionSetValue)fields["sprk_severity"]!).Value.Should().Be((int)SystemAlertSeverity.Warning);
        fields.Keys.Should().NotContain(["sprk_correlationid", "sprk_affected", "sprk_link"]);
        fields.GetValueOrDefault("sprk_reasoncode").Should().Be(key == GeneralKey ? null : code);
        _bells.Should().ContainSingle();

        string?[] never = [EvaluationRig.ActionId.ToString(), Payload().RightId.ToString(), EvaluationRig.RunId(Payload()).ToString(), key == GeneralKey ? code : null];
        foreach (var text in fields.Values.Concat(_bells.Single().Attributes.Values).OfType<string>())
        {
            never.OfType<string>().Should().NotContain(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Theory]
    [InlineData("{}", "rules.payload.invalid")]
    [InlineData(null, EvaluateActionJobHandler.PassKeyReservedCode)]
    public async Task ProcessAsync_PayloadNamesNoRun_LogsTheCodeWithTheJobAndRaisesTheGeneralCode(string? payload, string code)
    {
        var rig = await RigAsync("no release");
        var job = EvaluationRig.Job(Payload());
        job.Payload = payload is null
            ? System.Text.Json.JsonSerializer.SerializeToDocument(Payload(Sprk.Bff.Api.Services.Rules.Interactive.InteractiveRulesService.PassKey))
            : System.Text.Json.JsonDocument.Parse(payload);

        (await rig.Handler(logger: _log).ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Poisoned);

        Ended(code).Should().ContainSingle().Which.Should().Contain(job.JobId.ToString());
        _alerts.Writes.Should().ContainSingle().Which.Fields["sprk_key"].Should().Be(GeneralKey);
    }

    [Theory]
    [InlineData("rules.exec.added_later")]
    [InlineData("")]
    [InlineData("could not write " + Secret)]
    public async Task ProcessAsync_CodeNotOnTheList_RaisesTheGeneralCodeWithoutIt(string code)
    {
        var rig = await RigAsync("no release", importRelease: true);
        var found = (await rig.FindAsync(plan => plan.Intents.Count > 0))!.Value;
        rig.Rows.AddAction(EvaluationRig.ActionId, found.Trigger, new DateTime(2026, 12, 9));
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, code);

        var outcome = await rig.Handler(logger: _log).ProcessAsync(
            rig.JobFor(new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Fixture)), Final), CancellationToken.None);

        outcome.ErrorMessage.Should().Be(code);
        var fields = _alerts.Writes.Should().ContainSingle().Which.Fields;
        fields["sprk_key"].Should().Be(GeneralKey);
        fields.Should().NotContainKey("sprk_reasoncode");
        _alertLogs.AllText().Should().NotContain("added_later").And.NotContain("Kestrel");
    }

    [Fact]
    public async Task ProcessAsync_SameCodeTwiceAndAnotherOnce_CountsTwoOnOneRowAndOpensASecond()
    {
        var first = await RigAsync("no release");
        await RunAsync(first, Final, "pass-1");
        await RunAsync(first, Final, "pass-2");
        await RunAsync(await RigAsync("no base date"), delivery: 1);

        Row("rules.release.none").GetAttributeValue<int>("sprk_timesseen").Should().Be(2);
        Row("rules.action.incomplete").GetAttributeValue<int>("sprk_timesseen").Should().Be(1);
        _alerts.Writes.Select(write => write.Id).Distinct().Should().HaveCount(2);
    }

    [Fact]
    public async Task ProcessAsync_GeneralCodeRepeatsThenComesBackAfterAClose_CountsThenOpensAndRingsAgain()
    {
        var rig = await RigAsync("no owner");
        await RunAsync(rig, Final);
        rig.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(await RigAsync("another right", time: rig), delivery: 1); // another code, the same row

        Row(null).GetAttributeValue<int>("sprk_timesseen").Should().Be(2);
        Row(null).GetAttributeValue<DateTime>("sprk_lastseen").Should().Be(rig.Time.GetUtcNow().UtcDateTime);
        _bells.Should().ContainSingle("a repeat does not ring");

        await _alerts.Object.UpdateAsync(
            Table, Row(null).Id, new Dictionary<string, object> { ["sprk_alertstatus"] = new OptionSetValue(Closed) }, CancellationToken.None);
        await RunAsync(rig, Final);

        Row(null).GetAttributeValue<OptionSetValue>("sprk_alertstatus").Value.Should().Be(Open);
        Row(null).GetAttributeValue<int>("sprk_timesseen").Should().Be(1, "it is a new opening");
        _bells.Should().HaveCount(2);
    }

    // ── When it does not ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("no release", Final - 1, JobStatus.Failed)] // will be tried again
    [InlineData("success", Final, JobStatus.Completed)]
    [InlineData("completed by another delivery", Final, JobStatus.Completed)]
    [InlineData("deleted Action", Final, JobStatus.Poisoned)]
    public async Task ProcessAsync_NothingForAnAdministrator_RaisesNone(string run, int delivery, JobStatus status)
    {
        var outcome = await RunAsync(await RigAsync(run), delivery);

        outcome.Status.Should().Be(status);
        _alerts.Writes.Should().BeEmpty();
        _bells.Should().BeEmpty();
        Ended("rules.action.not_found").Should().HaveCount(status == JobStatus.Poisoned ? 1 : 0, "every run that ended is in the log");
    }

    [Fact]
    public async Task ProcessAsync_JobCancelled_ThrowsAndRaisesNone()
    {
        using var stop = new CancellationTokenSource();
        var rig = await RigAsync("success");
        rig.Facts = new StubFactResolver(_ =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        });

        var run = () => RunAsync(rig, Final, ct: stop.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
        _alerts.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_AlertsOff_ReadsAndWritesNothing()
    {
        _options.Enabled = false;

        (await RunAsync(await RigAsync("no base date"), delivery: 1)).Status.Should().Be(JobStatus.Poisoned);

        _alerts.Mock.Invocations.Should().BeEmpty();
        Ended("rules.action.incomplete").Should().ContainSingle();
    }

    // ── A fault in the alert ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("service cannot be built")]
    [InlineData("service ends in a cancellation")]
    [InlineData("table faults")]
    [InlineData("job cancelled meanwhile")]
    public async Task ProcessAsync_AlertFaults_KeepsTheOutcome(string fault)
    {
        using var stop = new CancellationTokenSource();
        var rig = await RigAsync("no base date");
        switch (fault)
        {
            case "service cannot be built": rig.MoreServices = BrokenService(new InvalidOperationException(Secret)); break;
            case "service ends in a cancellation": rig.MoreServices = BrokenService(new OperationCanceledException(Secret)); break;
            case "table faults": _beforeRow = () => throw new TimeoutException(Secret); break;
            case "job cancelled meanwhile":
                _beforeRow = () =>
                {
                    stop.Cancel();
                    return Task.CompletedTask;
                };
                break;
        }

        var outcome = await RunAsync(rig, delivery: 1, ct: stop.Token);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be("rules.action.incomplete");
        Ended("rules.action.incomplete").Should().ContainSingle();
        _alerts.Writes.Should().BeEmpty();
        (string.Join('\n', _log.Entries.Select(entry => entry.Message)) + _alertLogs.AllText()).Should().NotContain(Secret);
    }

    [Theory]
    [InlineData(true, 10)] // the limit of SystemAlertService for the row
    [InlineData(false, 20)] // the handler's own limit for the whole alert, shorter than the one for the bells
    public async Task ProcessAsync_AlertNeverAnswers_KeepsTheOutcomeWithinTheLimit(bool row, int seconds)
    {
        var rig = await RigAsync("no base date");
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Task> never = () =>
        {
            reached.TrySetResult();
            return new TaskCompletionSource().Task;
        };
        _ = row ? _beforeRow = never : _beforeBell = never;

        var run = RunAsync(rig, delivery: 1);
        await reached.Task.WaitAsync(Guard);
        rig.Time.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromTicks(1));
        run.IsCompleted.Should().BeFalse();
        rig.Time.Advance(TimeSpan.FromTicks(1));

        var outcome = await run.WaitAsync(Guard);
        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be("rules.action.incomplete");
    }

    // ── Doubles ─────────────────────────────────────────────────────────────────────────────────────

    private static EvaluateActionPayload Payload(string? passKey = null) =>
        new(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf("patent-us-continuation"), null, passKey);

    /// <summary>A rig whose run of <see cref="Payload"/> ends as <paramref name="run"/> says. <paramref name="time"/>: the rig whose clock the alerts use.</summary>
    private async Task<EvaluationRig> RigAsync(string run, bool importRelease = false, EvaluationRig? time = null)
    {
        var rig = await EvaluationRig.CreateAsync(importRelease || run is "success");
        rig.MoreServices = services => services.AddSingleton(Alerts((time ?? rig).Time));
        if (run != "deleted Action")
        {
            rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, run == "no base date" ? null : BaseDate);
        }

        switch (run)
        {
            case "another right":
                rig.Rows.LinkRight(EvaluationRig.ActionId, Guid.Parse("024a0000-0000-4000-8000-0000000000e1"));
                break;
            case "no owner":
                rig.OwnerAnswer = RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no owner");
                break;
            case "a fault before the run row":
                rig.Owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new IOException("no answer"));
                break;
            case "completed by another delivery":
                var runId = EvaluationRig.RunId(Payload());
                rig.Rows.BeforeConditionalUpdate = () => rig.Rows.ForeignWrite(runId, new Dictionary<string, object>
                {
                    [RunRecorder.ResultColumn] = new RulesRunState { RunId = runId, PassKey = "evaluate", Status = RulesRunStatus.Completed }.Serialize(),
                    [RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
                });
                break;
        }

        return rig;
    }

    private Task<JobOutcome> RunAsync(EvaluationRig rig, int delivery, string? passKey = null, CancellationToken ct = default) =>
        rig.Handler(logger: _log).ProcessAsync(rig.JobFor(Payload(passKey), delivery), ct);

    private static Action<IServiceCollection> BrokenService(Exception fault) => services => services.AddSingleton<SystemAlertService>(_ => throw fault);

    private SystemAlertService Alerts(TimeProvider time)
    {
        var table = new Mock<IGenericEntityService>(MockBehavior.Strict);
        table.Setup(s => s.RetrieveAsync(Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(async (string entity, Guid id, string[] columns, CancellationToken ct) =>
            {
                await (_beforeRow?.Invoke() ?? Task.CompletedTask);
                return await _alerts.Object.RetrieveAsync(entity, id, columns, ct);
            });
        table.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken ct) => _alerts.Object.CreateAsync(row, ct));
        table.Setup(s => s.UpdateIfRowVersionMatchesAsync(
                Table, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string entity, Guid id, string version, Dictionary<string, object> fields, CancellationToken ct) =>
                _alerts.Object.UpdateIfRowVersionMatchesAsync(entity, id, version, fields, ct));

        var options = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == _options);
        var scopes = new ServiceCollection().AddTransient<CallerRecordAccessProbe>(_ => _probe).BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        return new SystemAlertService(
            table.Object,
            options,
            new SystemAlertRecipients(
                _alerts.Object, new ConfigurationBuilder().Build(), options, Mock.Of<ISystemUserIdentityResolver>(), scopes,
                _alertLogs.CreateLogger<SystemAlertRecipients>()),
            new NotificationService(_alerts.Object, _alertLogs.CreateLogger<NotificationService>()),
            scopes,
            Options.Create(new DataverseOptions()),
            time,
            _alertLogs.CreateLogger<SystemAlertService>());
    }

    /// <summary>The row of a listed reason code, or with null the row of the general code.</summary>
    private Entity Row(string? code) => _alerts.Get(
        Table,
        (code is null
            ? SystemAlertProblem.For(SystemAlertCode.RulesRunStoppedOther, null)
            : SystemAlertProblem.For(SystemAlertCode.RulesRunFailed, AlertSubject.Reason(code)))!.RowId);

    /// <summary>The log lines, Warning or higher, that say a run ended with this code.</summary>
    private IEnumerable<string> Ended(string code) => _log.Entries
        .Where(entry => entry.Level >= LogLevel.Warning && entry.Event.Id == RulesEvaluationEvents.RunFailed.Id
                        && entry.Message.Contains($"({code})", StringComparison.Ordinal))
        .Select(entry => entry.Message);
}
