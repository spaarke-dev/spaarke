using System.Collections.Concurrent;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// The bell of a system alert (admin-monitoring-list-r1 FR-11 to FR-15, NFR-01, NFR-02): who gets it, once per opening, and that no fault
/// for one person or the group touches the others, the row or the caller.
/// </summary>
public sealed class SystemAlertBellTests
{
    private const string Table = "sprk_systemalert";
    private const string Key = "jobs:failed:rules-miss-sweep";
    private const string PersonName = "Ada Example";
    private const string PersonEmail = "ada@example.test";
    private const string Note = "Restart planned by " + PersonName;

    /// <summary>Only so that a broken time limit fails a test instead of blocking the run. No test waits for it.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly Guid Team = Guid.Parse("013a0000-0000-4000-8000-0000000000f1");
    private static readonly Guid First = Guid.Parse("013a0000-0000-4000-8000-000000000001");
    private static readonly Guid Second = Guid.Parse("013a0000-0000-4000-8000-000000000002");
    private static readonly Guid Third = Guid.Parse("013a0000-0000-4000-8000-000000000003");

    private static readonly AlertSubject Job =
        AlertSubject.Job(new BackgroundJobDefinition("rules-miss-sweep", "Docketing Date-Passed Sweep", "Test", true, "0 6 * * *", null))!;

    private static readonly Guid RowId = SystemAlertProblem.For(SystemAlertCode.JobsFailed, Job)!.RowId;

    private readonly InMemoryDataverse _rows = new();
    private readonly ConcurrentQueue<Entity> _bells = new();
    private readonly Mock<ISystemUserIdentityResolver> _identities = new();
    private readonly CallerRecordAccessProbeDouble _probe = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 4, 5, 30, 0, TimeSpan.Zero));
    private readonly CapturingLoggerProvider _logs = new();
    private readonly SystemAlertOptions _options = new() { Enabled = true, AdministratorTeamId = Team };

    // The group as Dataverse answers it. The defaults are a usable group of three people who pass every check.
    private Entity? _team = new("team", Team)
    {
        ["name"] = "System alerts",
        ["teamtype"] = new OptionSetValue(1),
        ["isdefault"] = false,
        ["systemmanaged"] = false,
    };

    private List<Entity> _members = [Person(First), Person(Second), Person(Third)];
    private Exception? _groupFault;

    /// <summary>Runs before a bell is written, with its recipient.</summary>
    private Func<Guid, Task>? _beforeBell;

    /// <summary>Runs after a bell was recorded.</summary>
    private Action? _afterBell;

    public SystemAlertBellTests()
    {
        _rows.Mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => _groupFault is null
                ? new EntityCollection(query.EntityName switch
                {
                    "team" => _team is null ? [] : [_team],
                    "teamroles" or "principalobjectaccess" => [],
                    "systemuser" => _members.Take(query.TopCount!.Value).ToList(),
                    _ => throw new InvalidOperationException($"unexpected query on {query.EntityName}"),
                })
                : throw _groupFault);
        _rows.Mock.Setup(s => s.CreateAsync(It.Is<Entity>(e => e.LogicalName == "appnotification"), It.IsAny<CancellationToken>()))
            .Returns(async (Entity bell, CancellationToken _) =>
            {
                await (_beforeBell?.Invoke(RecipientOf(bell)) ?? Task.CompletedTask);
                _bells.Enqueue(bell);
                _afterBell?.Invoke();
                return Guid.NewGuid();
            });
        foreach (var member in new[] { First, Second, Third })
        {
            _probe.HoldsAppOnly(member, SystemAlertRecipients.ReadPrivilege);
        }
    }

    // ── The bell ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RaiseAsync_NewOpening_SendsEachMemberTheFixedTextsAndALinkToTheRow()
    {
        await Raise(Service());

        Recipients().Should().BeEquivalentTo([First, Second, Third]);
        _probe.AppOnlyPrivilegeCalls.Select(call => call.Privilege).Distinct().Should().Equal("prvReadsprk_systemalert");

        var bell = _bells.First();
        bell.GetAttributeValue<string>("title").Should().Be("Scheduled job keeps failing: Docketing Date-Passed Sweep");
        bell.GetAttributeValue<string>("body").Should().Be(SystemAlertCode.JobsFailed.WhatToDo);
        var action = JsonDocument.Parse(bell.GetAttributeValue<string>("data")).RootElement.GetProperty("actions")[0];
        action.GetProperty("title").GetString().Should().Be("Open the alert");
        action.GetProperty("data").GetProperty("url").GetString()
            .Should().Be($"/main.aspx?etn=sprk_systemalert&id={RowId:D}&pagetype=entityrecord");
    }

    [Fact]
    public async Task RaiseAsync_RepeatsThenANewOpening_RingsOncePerOpening()
    {
        var service = Service();

        await Raise(service);
        await Raise(service);
        await Raise(service);
        _bells.Should().HaveCount(3, "each of the three people has one bell, however often the problem repeats");

        await service.ResolveAsync(SystemAlertCode.JobsFailed, Job);
        await Raise(service);
        _bells.Should().HaveCount(6);
    }

    [Fact]
    public async Task RaiseAsync_JobThatRunsEveryHour_RingsAtTheSecondFailure()
    {
        var hourly = AlertSubject.Job(new BackgroundJobDefinition("hourly-job", "Hourly Job", "Test", true, "0 * * * *", null));
        var service = Service();

        await service.RaiseAsync(SystemAlertCode.JobsFailed, hourly);
        _bells.Should().BeEmpty();
        await service.RaiseAsync(SystemAlertCode.JobsFailed, hourly);
        _bells.Should().HaveCount(3);
    }

    [Fact]
    public async Task RaiseAsync_AdministratorWroteANote_NeitherReadsNorCopiesIt()
    {
        _rows.Seed(new Entity(Table, RowId)
        {
            ["sprk_alertstatus"] = new OptionSetValue(100000002), // Closed: the raise opens the row again and rings
            ["sprk_timesseen"] = 1,
            ["sprk_note"] = Note,
        });

        await Raise(Service());

        _bells.Should().HaveCount(3);
        _bells.SelectMany(bell => bell.Attributes.Values.OfType<string>()).Should().NotContain(text => text.Contains(Note));
        _logs.AllText().Should().NotContain(Note);
        _rows.Mock.Verify(s => s.RetrieveAsync(
            Table, It.IsAny<Guid>(), It.Is<string[]>(columns => columns.Contains("sprk_note")), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── The group ───────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("missing", "team-missing")]
    [InlineData("not eligible", "not-access-team")]
    [InlineData("empty", "no-member")]
    [InlineData("too large", "too-large")]
    [InlineData("unreadable", "unreadable")]
    [InlineData("not configured", "unconfigured")]
    public async Task RaiseAsync_GroupCannotBeUsed_NobodyGetsABellOneWarningAndTheRowStays(string group, string outcome)
    {
        switch (group)
        {
            case "missing": _team = null; break;
            case "not eligible": _team!["teamtype"] = new OptionSetValue(0); break;
            case "empty": _members = []; break;
            case "too large": _members = Enumerable.Range(0, 51).Select(_ => Person(Guid.NewGuid())).ToList(); break;
            case "unreadable": _groupFault = new TimeoutException($"fault about {PersonEmail}"); break;
            case "not configured": _options.AdministratorTeamId = null; break;
        }

        await Raise(Service());

        _bells.Should().BeEmpty();
        _logs.Entries.Where(e => e.Message.Contains("told")).Should().ContainSingle()
            .Which.Message.Should().Contain(Key).And.Contain("nobody told").And.Contain(outcome);
        RowIsOpen();
        LogsNameNobody();
    }

    // ── One person ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("disabled", "not-enabled")]
    [InlineData("external", "external")]
    [InlineData("externality fault", "TimeoutException")]
    [InlineData("no read", "no-read")]
    [InlineData("no answer", "read-unanswered")]
    public async Task RaiseAsync_OnePersonFailsACheck_OnlyThatPersonGetsNoBell(string check, string reason)
    {
        switch (check)
        {
            case "disabled": _members[1]["isdisabled"] = true; break;
            case "external": _identities.Setup(i => i.IsExternalAsync(Second, It.IsAny<CancellationToken>())).ReturnsAsync(true); break;
            case "externality fault":
                _identities.Setup(i => i.IsExternalAsync(Second, It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException($"fault about {PersonEmail}"));
                break;
            case "no read": _probe.AppOnlyHeldPrivileges[(Second, SystemAlertRecipients.ReadPrivilege)] = false; break;
            case "no answer": _probe.PrivilegeUnansweredAppOnly(Second, SystemAlertRecipients.ReadPrivilege); break;
        }

        await Raise(Service());

        Recipients().Should().BeEquivalentTo([First, Third]);
        _logs.Entries.Where(e => e.Message.Contains("not told")).Should().ContainSingle()
            .Which.Message.Should().Contain(Key).And.Contain(Second.ToString()).And.Contain(reason);
        LogsNameNobody();
    }

    [Fact]
    public async Task RaiseAsync_ChecksAreAskedAgainInTheNextOpening_NoAnswerIsKept()
    {
        var service = Service();
        await Raise(service);
        _bells.Clear();

        _probe.AppOnlyHeldPrivileges[(Second, SystemAlertRecipients.ReadPrivilege)] = false;
        await service.ResolveAsync(SystemAlertCode.JobsFailed, Job);
        await Raise(service);

        Recipients().Should().BeEquivalentTo([First, Third]);
    }

    [Fact]
    public async Task RaiseAsync_SecondBellFails_TheOthersArriveAndItIsNotSentAgain()
    {
        _beforeBell = user => user == Second ? throw new InvalidOperationException("dataverse-fault") : Task.CompletedTask;
        var service = Service();

        await Raise(service);
        _beforeBell = null;
        await Raise(service);

        Recipients().Should().BeEquivalentTo([First, Third]);
        RowIsOpen();
    }

    // ── Time ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RaiseAsync_OnePersonNeverAnswered_OthersGetTheBellAndTheCallEndsAtTheLimit()
    {
        // No asynchronous continuations: what the abandoned work still does has run when SetResult returns.
        var answer = new TaskCompletionSource<bool>();
        var othersTold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _identities.Setup(i => i.IsExternalAsync(Second, It.IsAny<CancellationToken>())).Returns(answer.Task);
        _afterBell = () =>
        {
            if (_bells.Count >= 2)
            {
                othersTold.TrySetResult();
            }
        };

        var call = Raise(Service());
        await othersTold.Task.WaitAsync(Guard);
        _time.Advance(TimeSpan.FromSeconds(30) - TimeSpan.FromTicks(1));
        call.IsCompleted.Should().BeFalse();
        _time.Advance(TimeSpan.FromTicks(1));
        await call.WaitAsync(Guard);
        await Task.Run(() => answer.SetResult(false));

        Recipients().Should().BeEquivalentTo([First, Third], "an answer after the limit sends no bell");
        _logs.AllText().Should().Contain($"System alert {Key}: not all bells sent within 30 s: given up");
        RowIsOpen();
    }

    // ── Doubles ─────────────────────────────────────────────────────────────────────────────────────

    private static Task Raise(SystemAlertService service) =>
        service.RaiseAsync(SystemAlertCode.JobsFailed, Job, reason: SystemAlertReason.RunFailed, correlationId: "run-1");

    private SystemAlertService Service()
    {
        var options = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == _options);
        var scopes = new ServiceCollection().AddTransient<CallerRecordAccessProbe>(_ => _probe).BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        var recipients = new SystemAlertRecipients(
            _rows.Object, new ConfigurationBuilder().Build(), options, _identities.Object, scopes, _logs.CreateLogger<SystemAlertRecipients>());
        return new SystemAlertService(
            _rows.Object, options, recipients, new NotificationService(_rows.Object, _logs.CreateLogger<NotificationService>()), scopes,
            Options.Create(new DataverseOptions()), _time, _logs.CreateLogger<SystemAlertService>());
    }

    /// <summary>A member as Dataverse holds it, with the name and address that must never reach a log.</summary>
    private static Entity Person(Guid id) => new("systemuser", id)
    {
        ["isdisabled"] = false,
        ["accessmode"] = new OptionSetValue(0),
        ["fullname"] = PersonName,
        ["internalemailaddress"] = PersonEmail,
    };

    private static Guid RecipientOf(Entity bell) => bell.GetAttributeValue<EntityReference>("ownerid").Id;

    private IEnumerable<Guid> Recipients() => _bells.Select(RecipientOf);

    private void RowIsOpen() =>
        _rows.Get(Table, RowId).GetAttributeValue<OptionSetValue>("sprk_alertstatus").Value.Should().Be(100000000);

    private void LogsNameNobody() => _logs.AllText().Should().NotContain(PersonName).And.NotContain(PersonEmail);
}
