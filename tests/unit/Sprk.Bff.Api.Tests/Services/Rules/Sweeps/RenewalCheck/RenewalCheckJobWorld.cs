using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405l: ticks of the real <see cref="RenewalCheckJob"/>, each a new instance with a new scope, over the two in-memory tables of <see cref="RenewalCheckServiceWorld"/> behind one
/// Dataverse. That one has no write but the check's own table and, in mode Raise, the Tasks of
/// <see cref="RenewalFindingWorld"/>, so a tick that wrote anything else would fail. Everything between the job and Dataverse is real.
/// </summary>
internal sealed class RenewalCheckJobWorld
{
    private readonly Mock<IGenericEntityService> _dataverse = new(MockBehavior.Strict);

    private RenewalCheckJobWorld(RenewalCheckServiceWorld world)
    {
        World = world;
        Finding = new RenewalFindingWorld(world);
        Release = world.Stored.Release;
        Table.Clock = Clock;
        var table = Table.Dataverse;
        _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).Returns((CancellationToken ct) => Counted(() => table.GetCurrentIdentityIdAsync(ct)));
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => Counted(() => (query.EntityName == Column.Table ? table : Stored.Dataverse).RetrieveMultipleAsync(query, ct)));
        _dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string name, Guid id, string[] columns, CancellationToken ct) => Counted(() => (name == "systemuser" ? table : Stored.Dataverse).RetrieveAsync(name, id, columns, ct)));
        _dataverse.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken ct) => Counted(() => (row.LogicalName == Column.Table ? table : Finding.Dataverse).CreateAsync(row, ct)));
        _dataverse.Setup(d => d.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken ct) => Counted(async () =>
            {
                await (requests.OfType<UpdateRequest>().Any(r => r.Target.LogicalName != Column.Table) ? Finding.Dataverse : table).ExecuteTransactionAsync(requests, ct);
                return true;
            }));
    }

    /// <summary>Two rights with nothing stored of them, and the clock at a time after the daily start.</summary>
    internal static async Task<RenewalCheckJobWorld> CreateAsync() => new(await RenewalCheckServiceWorld.CreateAsync());

    /// <summary>The answer about the identity that this application has in these worlds.</summary>
    internal static RenewalIdentityAnswer App { get; } = RenewalIdentityAnswer.NotChanged(Rights.App);

    internal RenewalCheckServiceWorld World { get; }

    /// <summary>The world of the Tasks that show findings (task 405m): the only writes of an event there are here.</summary>
    internal RenewalFindingWorld Finding { get; }

    internal Rights Stored => World.Stored;

    /// <summary>The office of a right: one the rules expect renewals of, or one they expect nothing of, so that no period of the right is missing.</summary>
    internal void ExpectRenewals(Guid right, bool expected) => Stored.Facts[right]["asset.office.st3Code"] = FactValue.OfText(expected ? "US" : "ZZ");

    internal RenewalCheckWorld Table => World.Table;

    internal FakeTimeProvider Clock => World.Clock;

    internal RenewalCheckOptions Options { get; } = new() { Mode = nameof(RenewalCheckMode.ReportOnly) };

    /// <summary>The release in force; null: none.</summary>
    internal CompiledRuleIndex? Release { get; set; }

    /// <summary>Thrown by the load of the release.</summary>
    internal Exception? LoadFault { get; set; }

    internal EventLog Log { get; } = new();

    /// <summary>The table of the system alerts, apart from everything else. The alerts are on.</summary>
    internal InMemoryDataverse Alerts { get; } = new();

    /// <summary>The row of an alert; null when it was never raised.</summary>
    internal Entity? Alert(SystemAlertCode code) =>
        Alerts.Writes.Any(w => w.Id == SystemAlertProblem.For(code, null)!.RowId) ? Alerts.Get(SystemAlertService.EntityLogicalName, SystemAlertProblem.For(code, null)!.RowId) : null;

    /// <summary>The question of the sweep of the system alerts, in an application that started at <paramref name="appStart"/>, with the settings of this world.</summary>
    internal RenewalCheckLateness Lateness(DateTimeOffset appStart) => new(
        Table.Dataverse, Table.Store, new RenewalCheckAppStart(appStart), Microsoft.Extensions.Options.Options.Create(Options), Microsoft.Extensions.Options.Options.Create(Finding.Renewals), Clock);

    /// <summary>The calls of Dataverse, reads and writes.</summary>
    internal int Calls { get; private set; }

    /// <summary>Every job that was submitted to the queue a tick has: the one way an evaluation is started (<see cref="JobSubmissionService"/>).</summary>
    internal List<JobContract> Submitted { get; } = [];

    /// <summary>Whether the queue refuses the next job.</summary>
    internal Func<bool> QueueFails { get; set; } = () => false;

    /// <summary>The settings as they are at the moment they are read, as the configuration of a running application has them.</summary>
    private sealed class Settings(RenewalCheckJobWorld world) : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public override bool TryGet(string key, out string? value)
        {
            value = key == RenewalCheckStarter.ModeKey ? world.Options.Mode
                : key == IpRenewalsOptions.EnabledKey ? world.Finding.Renewals.Enabled.ToString()
                : null;
            return value is not null;
        }
    }

    /// <summary>The one call that times out, by its number.</summary>
    internal int FaultAtCall { get; set; }

    internal async Task<Ticked> TickAsync(CancellationToken ct = default)
    {
        Stored.PlannerClock.SetUtcNow(Clock.GetUtcNow() > Stored.PlannerClock.GetUtcNow() ? Clock.GetUtcNow() : Stored.PlannerClock.GetUtcNow());
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(Log);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(_dataverse.Object);
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton(RenewalReleaseTestData.Jobs(Submitted, () => QueueFails()));
        services.AddSingleton<IOptions<RenewalCheckOptions>>(new OptionsWrapper<RenewalCheckOptions>(Options));
        services.AddScoped<OfficeReleaseLoad>(_ => _ => LoadFault is { } fault
            ? Task.FromException<RuleStoreLoad>(fault)
            : Task.FromResult(Release is { } index ? new RuleStoreLoad(RuleStoreLoadState.Loaded, index) : new RuleStoreLoad(RuleStoreLoadState.NoRelease)));
        services.AddScoped<RenewalCheckStore>();
        services.AddScoped<RenewalCheckIdentity>();
        services.AddScoped(_ => Stored.Reader());
        services.AddScoped<RenewalCheckService>();
        services.AddScoped(_ => Finding.Tasks());
        services.AddSingleton(AlertService());
        services.AddScoped(_ => Stored.StartActions());
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Add(new Settings(this)).Build());
        services.AddScoped(_ => new RunRecorder(_dataverse.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance));
        services.AddScoped<RenewalCheckStarter>();
        services.AddScoped<RenewalCheckSweep>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var result = await new RenewalCheckJob(provider.GetRequiredService<IServiceScopeFactory>(), Clock)
            .ExecuteAsync(new JobRunContext(Guid.NewGuid(), "405l-test", JobRunTrigger.Scheduled, new Dictionary<string, object>()), ct);
        using var report = JsonDocument.Parse(result.ResultJson!);
        return new Ticked(result, report.RootElement.Clone());
    }

    private SystemAlertService AlertService()
    {
        var on = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(m => m.CurrentValue == new SystemAlertOptions { Enabled = true });
        return new SystemAlertService(
            Alerts.Object, on,
            new SystemAlertRecipients(
                Alerts.Object, new ConfigurationBuilder().Build(), on, Mock.Of<ISystemUserIdentityResolver>(), Mock.Of<IServiceScopeFactory>(), Log.CreateLogger<SystemAlertRecipients>()),
            new NotificationService(Alerts.Object, Log.CreateLogger<NotificationService>()), Mock.Of<IServiceScopeFactory>(),
            Microsoft.Extensions.Options.Options.Create(new DataverseOptions()), Clock, Log.CreateLogger<SystemAlertService>());
    }

    /// <summary>A tick 15 minutes after the one before.</summary>
    internal Task<Ticked> NextTickAsync()
    {
        Clock.Advance(TimeSpan.FromMinutes(15));
        return TickAsync();
    }

    /// <summary>Ticks until the pass is complete, at most <paramref name="ticks"/> of them.</summary>
    internal async Task<Ticked> PassAsync(int ticks = 4)
    {
        for (var i = 0; i < ticks; i++)
        {
            var ticked = i == 0 ? await TickAsync() : await NextTickAsync();
            if (ticked.Code == RenewalTickCodes.Completed)
                return ticked;
        }

        throw new InvalidOperationException("The pass did not end.");
    }

    /// <summary>The state of the pass as it is stored.</summary>
    internal async Task<RenewalPassState> StateAsync() => (await StateReadAsync()).State ?? throw new InvalidOperationException("There is no state of a pass.");

    internal Task<RenewalPassStateRead> StateReadAsync() => Table.Store.ReadRunStateAsync(App, default);

    /// <summary>The stored findings about single Tasks, as Task and code.</summary>
    internal async Task<IReadOnlyList<RenewalTaskFindingRow>> TaskFindingsAsync(params Guid[] tasks) =>
        (await Table.Store.ReadOfTasksAsync(tasks.Length == 0 ? [.. Stored.Events.Keys] : tasks, App, default)).TaskFindings();

    /// <summary>How often the facts of each right were asked.</summary>
    internal IReadOnlyDictionary<Guid, int> AskedOf => Stored.Asked.GroupBy(a => a.RightId).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>The clock moves on by <paramref name="time"/> each time a page of rights was checked.</summary>
    internal void EveryPageTakes(TimeSpan time)
    {
        var last = Guid.Empty;
        Stored.Fault = q =>
        {
            if (q.EntityName == Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter.RightTable && q.Criteria.Conditions.Count > 0
                && q.Criteria.Conditions[0].Values[0] is Guid after && after != last)
            {
                last = after;
                Clock.Advance(time);
            }

            return null;
        };
    }

    private async Task<T> Counted<T>(Func<Task<T>> call) => ++Calls == FaultAtCall ? throw new TimeoutException() : await call();

    /// <summary>What a tick gave.</summary>
    internal sealed record Ticked(JobRunResult Result, JsonElement Report)
    {
        internal string Code => Report.GetProperty("code").GetString()!;

        internal JsonElement Pass => Report.GetProperty("pass");

        internal int Count(string name) => Pass.GetProperty("counts").GetProperty(name).GetInt32();
    }

    /// <summary>What was logged, by event id, whatever the type that logged it.</summary>
    internal sealed class EventLog : ILoggerFactory
    {
        internal List<(LogLevel Level, EventId Event, string Text)> Entries { get; } = [];

        internal IReadOnlyList<string> Of(EventId id) => [.. Entries.Where(e => e.Event == id).Select(e => e.Text)];

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => new Writer(this);

        public void Dispose()
        {
        }

        private sealed class Writer(EventLog log) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                log.Entries.Add((logLevel, eventId, formatter(state, exception)));
        }
    }
}
