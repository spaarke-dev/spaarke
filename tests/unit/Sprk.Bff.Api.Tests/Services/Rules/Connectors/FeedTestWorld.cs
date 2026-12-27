using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Azure;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Tests.Services.Rules.Store;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 tasks 502 and 503: one office poller over the real rules module with only its edges replaced (Dataverse, Key Vault, the cache, the release load,
/// the clock and the HTTP transport). No request leaves the process. Application numbers are invented.
/// </summary>
internal abstract class FeedWorld : IDisposable
{
    internal const string WatchedNumber = "99000001";
    internal const string SecretName = "test-office-secret-name";
    internal const string SentinelKey = "SENTINEL-value-that-must-never-be-logged";

    internal static readonly Guid Right = Guid.Parse("50200000-0000-4000-8000-000000000001");
    internal static readonly Guid SecondRight = Guid.Parse("50200000-0000-4000-8000-000000000002");

    internal static readonly Guid SecureUnit = Guid.Parse("50200000-0000-4000-8000-0000000000b1");
    internal static readonly Guid SecureTeam = Guid.Parse("50200000-0000-4000-8000-0000000000b2");
    internal static readonly Guid OrdinaryTeam = Guid.Parse("50200000-0000-4000-8000-0000000000b3");

    private readonly ServiceProvider _provider;

    private readonly Type _job;

    protected FeedWorld(
        FeedUnderTest feed,
        bool enabled,
        bool engineOn,
        bool pollerOn,
        ICandidateStore? candidates,
        ITenantCache? cache,
        InstantTime? time,
        IDictionary<string, string?>? settings)
    {
        _job = feed.Job;
        Time = time ?? new InstantTime();
        Cache = cache ?? NewCache();
        Candidates = candidates ?? new InMemoryCandidateStore();

        var rows = Rows;
        rows.Add(SettingsTestData.Version(1, SettingsTestData.With(s =>
        {
            s["killSwitches"]!["engine"] = engineOn;
            s["killSwitches"]![feed.KillSwitch] = pollerOn;
        }), DateTime.UtcNow));
        rows.Add(SettingsTestData.Policy(SettingsTestData.VersionId(1)));
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) =>
            {
                // The watched-rights query joins the office; without a join it is the secure walk reading a parent right.
                if (q.LinkEntities.Count == 0)
                    return Task.FromResult(ParentRows(q));
                // The same query for named rights is the one asked shortly before a request.
                if (q.Criteria.Conditions.SingleOrDefault(c => c.AttributeName == "sprk_iprightid") is not { } named)
                {
                    RightQueries.Enqueue(q);
                    return Task.FromResult(new EntityCollection(Rights.Select(r => Asked(r, q)).ToList()));
                }

                RecheckQueries.Enqueue(q);
                BeforeRecheck?.Invoke();
                return Task.FromResult(new EntityCollection(Rights.Where(r => named.Values.Contains(r.Id)).Select(r => Asked(r, q)).ToList()));
            });
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipfamily"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) => Task.FromResult(ParentRows(q)));
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "businessunit"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(SecureUnits.ToList()));
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "team"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var answer = new EntityCollection(SecureTeams.ToList());
                AfterSecureTeamRead?.Invoke();
                return answer;
            });
        SecureUnits.Add(new Entity("businessunit", SecureUnit));
        SecureTeams.Add(new Entity("team", SecureTeam));
        Rights.Add(RightRow(Right, WatchedNumber, feed.IpType));

        Secrets.Setup(s => s.GetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                AfterFirstRead?.Invoke();
                return Response.FromValue(new KeyVaultSecret(SecretName, KeyValue), Mock.Of<Response>());
            });

        var values = new Dictionary<string, string?>
        {
            [feed.Section + ":Enabled"] = enabled ? "true" : "false",
            [feed.Section + ":ApiKeySecretName"] = SecretName,
        };
        foreach (var (name, value) in settings ?? new Dictionary<string, string?>())
            values[name] = value;

        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(Log));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton(rows.Service);
        services.AddSingleton(Cache);
        services.AddSingleton(Secrets.Object);
        services.AddSingleton(Candidates);
        services.AddRulesModule();
        // What the notice of a joined event needs from other modules of the host. No feed test has a decided candidate, so nothing is asked of them.
        services.AddSingleton(Mock.Of<IRecordOwnershipResolver>(MockBehavior.Strict));
        services.AddSingleton(Mock.Of<ISystemUserIdentityResolver>(MockBehavior.Strict));
        services.AddSingleton((OutboxService)RuntimeHelpers.GetUninitializedObject(typeof(OutboxService)));
        services.AddSingleton((SignalRDeliveryService)RuntimeHelpers.GetUninitializedObject(typeof(SignalRDeliveryService)));
        // ExternalAccessModule's registration in the host; the secure check reads through it and writes no share.
        services.AddScoped(sp => new SecureChildShareSynchronizer(
            sp.GetRequiredService<IGenericEntityService>(), Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
            sp.GetRequiredService<IConfiguration>(), NullLogger<SecureChildShareSynchronizer>.Instance));
        services.AddScoped<OfficeReleaseLoad>(_ => _ =>
        {
            ReleaseLoads++;
            return Task.FromResult(Release);
        });
        // Both offices, so that no feed's client can reach the network from here.
        foreach (var client in new[] { OdpClient.HttpClientName, TsdrClient.HttpClientName })
            services.AddHttpClient(client).ConfigurePrimaryHttpMessageHandler(() => Office);
        _provider = services.BuildServiceProvider();
    }

    internal InstantTime Time { get; }

    internal ITenantCache Cache { get; }

    internal ICandidateStore Candidates { get; }

    internal InMemoryCandidateStore Store => (InMemoryCandidateStore)Candidates;

    internal RuleSetFake Rows { get; } = new();

    internal List<Entity> Rights { get; } = [];

    internal ConcurrentQueue<QueryExpression> RightQueries { get; } = new();

    /// <summary>The queries for the next rights, asked shortly before a request names them.</summary>
    internal ConcurrentQueue<QueryExpression> RecheckQueries { get; } = new();

    /// <summary>Runs as each of <see cref="RecheckQueries"/> is answered; a throw is a read that faults.</summary>
    internal Action? BeforeRecheck { get; set; }

    /// <summary>Runs when the key is read, which is after the watched rights are read and before the first request.</summary>
    internal Action? AfterFirstRead { get; set; }

    /// <summary>The families and parent rights the secure walk can read.</summary>
    internal List<Entity> Parents { get; } = [];

    internal List<Entity> SecureUnits { get; } = [];

    internal List<Entity> SecureTeams { get; } = [];

    /// <summary>Runs after each read of <see cref="SecureTeams"/>, for a change between two reads.</summary>
    internal Action? AfterSecureTeamRead { get; set; }

    private EntityCollection ParentRows(QueryExpression query)
    {
        var ids = query.Criteria.Conditions.SelectMany(c => c.Values).OfType<Guid>().ToHashSet();
        return new EntityCollection(Parents.Where(p => p.LogicalName == query.EntityName && ids.Contains(p.Id))
            .Select(p => Asked(p, query)).ToList());
    }

    /// <summary>The row as Dataverse answers the query: only the columns asked for, beside the id and the joined ones.</summary>
    private static Entity Asked(Entity row, QueryExpression query)
    {
        if (query.ColumnSet.AllColumns)
            return row;
        var answer = new Entity(row.LogicalName, row.Id);
        foreach (var (column, value) in row.Attributes)
        {
            if (value is AliasedValue || column == row.LogicalName + "id" || query.ColumnSet.Columns.Contains(column))
                answer[column] = value;
        }

        return answer;
    }

    internal Mock<SecretClient> Secrets { get; } = new(MockBehavior.Strict);

    internal string KeyValue { get; set; } = SentinelKey;

    internal Sprk.Bff.Api.Services.Rules.Store.RuleStoreLoad Release { get; set; } = OfficeNoticeTestSupport.Loaded();

    internal int ReleaseLoads { get; private set; }

    internal FakeOffice Office { get; } = new();

    internal LogSink Log { get; } = new();

    internal IServiceProvider Services => _provider;

    internal IScheduledJob Job => (IScheduledJob)_provider.GetRequiredService(_job);

    internal Task<JobRunResult> RunAsync() =>
        Job.ExecuteAsync(new JobRunContext(Guid.NewGuid(), "corr-poller", JobRunTrigger.ManualAdmin, new Dictionary<string, object>()), CancellationToken.None);

    internal static ITenantCache NewCache() =>
        new TenantCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance);

    internal static Entity RightRow(Guid id, string number, int ipType = 659490000) => new("sprk_ipright", id)
    {
        ["sprk_applicationnumbernorm"] = number,
        ["sprk_iptype"] = new OptionSetValue(ipType),
        ["sprk_issecure"] = false,
        ["owningteam"] = new EntityReference("team", OrdinaryTeam),
    };

    public void Dispose() => _provider.Dispose();
}

/// <summary>What sets one feed's world apart.</summary>
internal sealed record FeedUnderTest(string Section, string KillSwitch, Type Job, int IpType);

/// <summary>A clock whose delays end at once and are recorded: a wait is asserted, never slept.</summary>
internal sealed class InstantTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    internal List<TimeSpan> Delays { get; } = [];

    internal void Advance(TimeSpan by) => _now += by;

    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>A delay is recorded but never ends by itself: only its cancellation does.</summary>
    internal bool Frozen { get; set; }

    public override long GetTimestamp() => _now.Ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Delays.Add(dueTime);
        if (Frozen)
            return System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _now += dueTime;
        return System.CreateTimer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }
}

/// <summary>The office, in process: answers by application number and records what was sent.</summary>
internal sealed class FakeOffice : HttpMessageHandler
{
    private int _inFlight;

    internal ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();

    internal Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = _ => Status(HttpStatusCode.NotFound);

    internal TimeSpan Latency { get; set; }

    /// <summary>What a request waits for before it is answered.</summary>
    internal Func<HttpRequestMessage, Task> Hold { get; set; } = _ => Task.CompletedTask;

    internal int MostAtOnce { get; private set; }

    internal IEnumerable<string> Numbers => Requests.Select(NumberIn);

    /// <summary>The office number in a request's path, without the letters an office puts before it.</summary>
    internal static string NumberIn(HttpRequestMessage request) => request.RequestUri!.Segments[^2].TrimEnd('/').TrimStart('s', 'n');

    internal static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    internal static HttpResponseMessage Status(HttpStatusCode status, TimeSpan? retryAfter = null)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };
        if (retryAfter is { } wait)
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        var now = Interlocked.Increment(ref _inFlight);
        lock (Requests)
            MostAtOnce = Math.Max(MostAtOnce, now);
        try
        {
            if (Latency > TimeSpan.Zero)
                await Task.Delay(Latency, cancellationToken);
            await Hold(request).WaitAsync(cancellationToken);
            return Answer(request);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }
}

/// <summary>Every log entry of the provider at every level: the message, the structured values and the exception.</summary>
internal sealed class LogSink : ILoggerProvider
{
    internal ConcurrentQueue<string> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Sink(categoryName, Entries);

    public void Dispose()
    {
    }

    private sealed class Sink(string category, ConcurrentQueue<string> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            entries.Enqueue($"{category} scope {state}");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(";", pairs.Select(p => $"{p.Key}={p.Value}")) : "";
            entries.Enqueue($"{category} {logLevel} {formatter(state, exception)} {values} {exception}");
        }
    }
}
