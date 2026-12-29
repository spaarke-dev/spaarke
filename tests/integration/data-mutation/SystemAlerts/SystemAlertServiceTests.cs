using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// The writer of <c>sprk_systemalert</c> (admin-monitoring-list-r1 FR-02 to FR-07, FR-20): one correct row under concurrent writers, and
/// no fault, wait or cancellation that reaches the caller. The state rules have their own tests (<c>SystemAlertStateTests</c>).
/// </summary>
public sealed class SystemAlertServiceTests :
    IClassFixture<CustomWebAppFactory>,
    IClassFixture<SystemAlertServiceTests.AlertsOnHost>
{
    private const string Table = "sprk_systemalert";
    private const string Key = "jobs:failed:rules-miss-sweep";

    private const int Open = 100000000;
    private const int Acknowledged = 100000001;
    private const int Closed = 100000002;

    /// <summary>Only so that a broken time limit fails a test instead of blocking the run. No test waits for it.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly AlertSubject Job =
        AlertSubject.Job(new BackgroundJobDefinition("rules-miss-sweep", "Docketing Date-Passed Sweep", "Test", true, "0 6 * * *", null))!;

    private static readonly Guid RowId = SystemAlertProblem.For(SystemAlertCode.JobsFailed, Job)!.RowId;

    private readonly CustomWebAppFactory _defaultHost;
    private readonly AlertsOnHost _alertsOnHost;

    private readonly AlertTable _table = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 4, 5, 30, 0, TimeSpan.Zero));
    private readonly CapturingLoggerProvider _logs = new();
    private readonly SystemAlertOptions _options = new() { Enabled = true };

    public SystemAlertServiceTests(CustomWebAppFactory defaultHost, AlertsOnHost alertsOnHost)
    {
        _defaultHost = defaultHost;
        _alertsOnHost = alertsOnHost;
    }

    /// <summary>The test host with the alerts turned on (a second class fixture: the class fixture's host has no such setting).</summary>
    public sealed class AlertsOnHost : CustomWebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("SystemAlerts:Enabled", "true");
            builder.UseSetting("SystemAlerts:AdministratorTeamId", ""); // as in the settings template: no group
        }
    }

    // ── One correct row ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RaiseAsync_TwoServersRaiseTheProblemFirst_LeavesOneRowWithCounterTwo()
    {
        // Neither first read is answered before both have looked, so both servers find no row and both try to create it.
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _table.AfterRead = read =>
        {
            if (read == 2)
            {
                bothRead.SetResult();
            }

            return bothRead.Task;
        };

        await Task.WhenAll(Raise(Service()), Raise(Service())).WaitAsync(Guard);

        _table.CreateAttempts.Should().Be(2);
        _table.Writes.Select(write => write.Id).Should().Equal(RowId, RowId);
        var row = _table.Row();
        row.GetAttributeValue<int>("sprk_timesseen").Should().Be(2);
        StatusOf(row).Should().Be(Open);
        _logs.AllText().Should().NotContain("not raised");
    }

    [Fact]
    public async Task RaiseAndResolve_WholeLifeOfARow_CountsClosesAndOpensAgain()
    {
        var service = Service();

        await Raise(service);
        await Raise(service);
        _table.Row().GetAttributeValue<int>("sprk_timesseen").Should().Be(2);
        _table.Row().GetAttributeValue<string>("sprk_key").Should().Be(Key);
        _table.Row().GetAttributeValue<string>("sprk_correlationid").Should().Be("run-1");

        _table.EditByAdministrator(Acknowledged);
        await service.ResolveAsync(SystemAlertCode.JobsFailed, Job);
        StatusOf(_table.Row()).Should().Be(Closed);
        (_table.Reads, _table.Writes.Count).Should().Be((3, 3), "each call costs one read and one write");

        await Raise(service);
        var reopened = _table.Row();
        StatusOf(reopened).Should().Be(Open);
        reopened.GetAttributeValue<int>("sprk_timesseen").Should().Be(1);
        reopened.Contains("sprk_handledby").Should().BeFalse();
        reopened.Contains("sprk_note").Should().BeFalse();
    }

    [Theory]
    [InlineData(Open)]
    [InlineData(Closed)] // a write from the old read would set Open and clear name and note
    public async Task RaiseAsync_AdministratorChangesTheRowBetweenReadAndWrite_KeepsStatusNameAndNote(int statusAsRead)
    {
        _table.Seed(statusAsRead, timesSeen: 3);
        _table.BeforeWrite = attempt =>
        {
            if (attempt == 1)
            {
                _table.EditByAdministrator(Acknowledged);
            }

            return Task.CompletedTask;
        };

        await Raise(Service());

        var row = _table.Row();
        StatusOf(row).Should().Be(Acknowledged);
        row.GetAttributeValue<EntityReference>("sprk_handledby").Should().Be(AlertTable.Administrator);
        row.GetAttributeValue<string>("sprk_note").Should().Be(AlertTable.Note);
        row.GetAttributeValue<int>("sprk_timesseen").Should().Be(4);
    }

    [Fact]
    public async Task RaiseAsync_ThreeVersionConflictsInARow_WritesNothingLogsTheKeyAndReturns()
    {
        _table.Seed(Open, timesSeen: 3);
        _table.BeforeWrite = _ =>
        {
            _table.EditByAdministrator(Acknowledged);
            return Task.CompletedTask;
        };

        await Raise(Service());

        _table.UpdateAttempts.Should().Be(3);
        _table.Writes.Should().BeEmpty();
        _logs.Entries.Should().ContainSingle().Which.Message.Should().Contain(Key).And.Contain("3 times in a row");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Closed)]
    public async Task ResolveAsync_NoRowOrAClosedOne_ReadsOnceAndWritesNothing(int? status)
    {
        if (status is { } stored)
        {
            _table.Seed(stored, timesSeen: 3);
        }

        await Service().ResolveAsync(SystemAlertCode.JobsFailed, Job);

        _table.Reads.Should().Be(1);
        (_table.CreateAttempts + _table.UpdateAttempts).Should().Be(0);
        _logs.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task RaiseAsync_SubjectWasRefused_WritesNothingAndLogsTheCodeOnly()
    {
        await Service().RaiseAsync(SystemAlertCode.JobsFailed, AlertSubject.Job(null));

        _table.Reads.Should().Be(0);
        _logs.Entries.Should().ContainSingle().Which.Message.Should().Be("System alert jobs:failed not raised: its subject was refused");
    }

    // ── Nothing reaches the caller ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("read")]
    [InlineData("create")]
    [InlineData("update")]
    public async Task RaiseAsync_DataverseThrows_LogsTheKeyAndTheErrorCodeAndReturns(string failing)
    {
        if (failing == "update")
        {
            _table.Seed(Open, timesSeen: 3);
        }

        // As the Dataverse client throws it: the fault inside another exception, each with a message that can hold record data.
        Task Fail(int _) => throw new InvalidOperationException("dataverse-fault", new System.ServiceModel.FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040265), Message = "dataverse-fault" }, "dataverse-fault"));
        _table.AfterRead = failing == "read" ? Fail : null;
        _table.BeforeWrite = failing == "read" ? null : Fail;

        await Raise(Service());

        (_table.CreateAttempts + _table.UpdateAttempts).Should().Be(failing == "read" ? 0 : 1, "a fault is not tried again");
        _logs.Entries.Should().ContainSingle().Which.Message.Should().Contain(Key).And.Contain("0x80040265").And.NotContain("dataverse-fault");
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("resolve")]
    public async Task Call_SlowReadAndAWriteThatNeverAnswers_ReturnsAtTheLimitOfTheWholeCall(string write)
    {
        if (write != "create")
        {
            _table.Seed(Open, timesSeen: 3);
        }

        // The doubles ignore the cancellation token: only the service itself can end the wait.
        var (reading, readAnswer) = (NewSignal(), NewSignal());
        var writing = NewSignal();
        _table.AfterRead = _ => { reading.SetResult(); return readAnswer.Task; };
        _table.BeforeWrite = _ => { writing.SetResult(); return new TaskCompletionSource().Task; };

        var service = Service();
        var call = write == "resolve" ? service.ResolveAsync(SystemAlertCode.JobsFailed, Job) : Raise(service);
        await reading.Task.WaitAsync(Guard);
        _time.Advance(TimeSpan.FromSeconds(6));
        readAnswer.SetResult();
        await writing.Task.WaitAsync(Guard);
        _time.Advance(TimeSpan.FromSeconds(4) - TimeSpan.FromTicks(1));
        call.IsCompleted.Should().BeFalse();
        _time.Advance(TimeSpan.FromTicks(1));

        await call.WaitAsync(Guard);
        _logs.Entries.Should().ContainSingle().Which.Message.Should().Contain(Key).And.Contain("within 10 s: given up");
    }

    [Fact]
    public async Task RaiseAsync_ReadAnswersAfterTheLimit_WritesNothingLater()
    {
        // No asynchronous continuations: what the abandoned work still does has run when SetResult returns.
        var answer = new TaskCompletionSource();

        await AbandonAtTheLimitAsync(answer.Task);
        await Task.Run(answer.SetResult);

        _table.CreateAttempts.Should().Be(0);
    }

    [Fact]
    public async Task RaiseAsync_ReadFaultsAfterTheLimit_LeavesNoUnobservedException()
    {
        var marker = $"LATE-ALERT-FAULT-{Guid.NewGuid():N}";
        var unobserved = new ConcurrentQueue<string>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e) => unobserved.Enqueue(e.Exception.ToString());

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await AbandonThenFaultAsync(marker);
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        unobserved.Should().NotContain(text => text.Contains(marker));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RaiseAsync_CallerIsCancelled_ReturnsWithoutAnException(bool beforeTheCall)
    {
        using var caller = new CancellationTokenSource();
        var reading = NewSignal();
        _table.AfterRead = _ => { reading.SetResult(); return new TaskCompletionSource().Task; };
        if (beforeTheCall)
        {
            await caller.CancelAsync();
        }

        var call = Service().RaiseAsync(SystemAlertCode.JobsFailed, Job, ct: caller.Token);
        if (!beforeTheCall)
        {
            await reading.Task.WaitAsync(Guard);
            await caller.CancelAsync();
        }

        await call.WaitAsync(Guard);
        _table.CreateAttempts.Should().Be(0);
        _logs.Entries.Should().ContainSingle().Which.Message.Should().Contain(Key).And.Contain("the caller was cancelled");
    }

    // ── The setting ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Call_SettingIsOff_ReadsAndWritesNothing()
    {
        _options.Enabled = false;
        var service = Service();

        await Raise(service);
        await service.ResolveAsync(SystemAlertCode.JobsFailed, Job);

        _table.Reads.Should().Be(0);
        (_table.CreateAttempts + _table.UpdateAttempts).Should().Be(0);
        _logs.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Host_WithoutTheSetting_StartsAndWritesNoAlert() =>
        (await RaiseOnHostAsync(_defaultHost)).Should().BeEmpty("the setting is off by default");

    [Fact]
    public async Task Host_WithTheSettingOn_StartsAndWritesTheAlert() =>
        (await RaiseOnHostAsync(_alertsOnHost)).Should().Equal(nameof(IGenericEntityService.RetrieveAsync), nameof(IGenericEntityService.CreateAsync));

    /// <summary>Starts the host, raises through its own service, and returns the Dataverse calls that named the alert table.</summary>
    private static async Task<IReadOnlyList<string>> RaiseOnHostAsync(CustomWebAppFactory host)
    {
        using var client = host.CreateClient();
        (await client.GetAsync("/healthz")).StatusCode.Should().Be(HttpStatusCode.OK);

        await Raise(host.Services.GetRequiredService<SystemAlertService>());

        return Mock.Get(host.Services.GetRequiredService<IDataverseService>()).Invocations
            .Where(call => call.Arguments[0] is Table or Entity { LogicalName: Table })
            .Select(call => call.Method.Name)
            .ToList();
    }

    // ── Doubles ─────────────────────────────────────────────────────────────────────────────────────

    private static Task Raise(SystemAlertService service) =>
        service.RaiseAsync(SystemAlertCode.JobsFailed, Job, reason: SystemAlertReason.RunFailed, correlationId: "run-1");

    /// <summary>No administrator group is set here, so no bell is sent. The bell has its own tests (<c>SystemAlertBellTests</c>).</summary>
    private SystemAlertService Service()
    {
        var options = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == _options);
        return new(
            _table.Dataverse,
            options,
            new SystemAlertRecipients(
                _table.Dataverse, new ConfigurationBuilder().Build(), options, Mock.Of<ISystemUserIdentityResolver>(),
                Mock.Of<IServiceScopeFactory>(), _logs.CreateLogger<SystemAlertRecipients>()),
            new NotificationService(_table.Dataverse, _logs.CreateLogger<NotificationService>()),
            Mock.Of<IServiceScopeFactory>(),
            Options.Create(new DataverseOptions()),
            _time,
            _logs.CreateLogger<SystemAlertService>());
    }

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>("sprk_alertstatus")?.Value;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A raise whose read answers only when <paramref name="answer"/> does, ended by the time limit.</summary>
    private async Task AbandonAtTheLimitAsync(Task answer)
    {
        var reading = NewSignal();
        _table.AfterRead = _ => { reading.SetResult(); return answer; };
        var call = Raise(Service());
        await reading.Task.WaitAsync(Guard);
        _time.Advance(SystemAlertService.RowTimeLimit);
        await call.WaitAsync(Guard);
    }

    /// <summary>Not inlined: everything that refers to the abandoned work ends with this call, so the collector can take it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task AbandonThenFaultAsync(string marker)
    {
        var answer = new TaskCompletionSource();
        await AbandonAtTheLimitAsync(answer.Task);
        await Task.Run(() => answer.SetException(new InvalidOperationException(marker)));
    }

    /// <summary>
    /// The alert table over the in-memory Dataverse of the intake tests (row versions, conditional writes, faults with Dataverse's codes),
    /// with a hook after each read and before each write. A failed create is wrapped as <c>DataverseServiceClientImpl.CreateAsync</c> wraps
    /// it. Any other call (an unconditional update, a delete) is refused by the strict mock.
    /// </summary>
    private sealed class AlertTable
    {
        public const string Note = "Restart planned";
        public static readonly EntityReference Administrator = new("systemuser", Guid.Parse("012a0000-0000-4000-8000-0000000000a1"));

        private readonly InMemoryDataverse _rows = new();
        private int _reads;
        private int _writeAttempts;
        private int _createAttempts;

        public AlertTable()
        {
            _rows.ColumnAllowList[Table] = new HashSet<string> { "sprk_alertstatus", "sprk_timesseen", "versionnumber" };

            var service = new Mock<IGenericEntityService>(MockBehavior.Strict);
            service.Setup(s => s.RetrieveAsync(Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(async (string table, Guid id, string[] columns, CancellationToken ct) =>
                {
                    var read = Interlocked.Increment(ref _reads);
                    try
                    {
                        return await _rows.Object.RetrieveAsync(table, id, columns, ct);
                    }
                    finally
                    {
                        await (AfterRead?.Invoke(read) ?? Task.CompletedTask);
                    }
                });
            service.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns(async (Entity row, CancellationToken ct) =>
                {
                    Interlocked.Increment(ref _createAttempts);
                    try
                    {
                        await (BeforeWrite?.Invoke(Interlocked.Increment(ref _writeAttempts)) ?? Task.CompletedTask);
                        return await _rows.Object.CreateAsync(row, ct);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"Failed to create {row.LogicalName} record: {ex.Message}", ex);
                    }
                });
            service.Setup(s => s.UpdateIfRowVersionMatchesAsync(
                    Table, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns(async (string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken ct) =>
                {
                    await (BeforeWrite?.Invoke(Interlocked.Increment(ref _writeAttempts)) ?? Task.CompletedTask);
                    await _rows.Object.UpdateIfRowVersionMatchesAsync(table, id, version, fields, ct);
                });
            Dataverse = service.Object;
        }

        public IGenericEntityService Dataverse { get; }

        /// <summary>Runs after the row was read and before the answer is returned, with the number of the read.</summary>
        public Func<int, Task>? AfterRead { get; set; }

        /// <summary>Runs before a create or an update is applied, with the number of the attempt.</summary>
        public Func<int, Task>? BeforeWrite { get; set; }

        public int Reads => _reads;

        public int CreateAttempts => _createAttempts;

        public int UpdateAttempts => _writeAttempts - _createAttempts;

        /// <summary>The writes that were applied. An administrator's edit is not among them.</summary>
        public IReadOnlyList<WriteRecord> Writes => _rows.Writes;

        public Entity Row() => _rows.Get(Table, RowId);

        public void Seed(int status, int timesSeen) => _rows.Seed(new Entity(Table, RowId)
        {
            ["sprk_alertstatus"] = new OptionSetValue(status),
            ["sprk_timesseen"] = timesSeen,
        });

        /// <summary>What an administrator can change on the form. It gives the row a new version.</summary>
        public void EditByAdministrator(int status)
        {
            var row = Row();
            row["sprk_alertstatus"] = new OptionSetValue(status);
            row["sprk_handledby"] = Administrator;
            row["sprk_note"] = Note;
            _rows.Seed(row);
        }
    }
}
