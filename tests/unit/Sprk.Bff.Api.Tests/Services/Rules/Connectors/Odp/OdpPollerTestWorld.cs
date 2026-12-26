using System.Collections.Concurrent;
using System.Net;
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
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Tests.Services.Rules.Store;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502: the real rules module with only its edges replaced (Dataverse, Key Vault, the cache, the release load,
/// the clock and the HTTP transport). No request leaves the process. Application numbers are invented.
/// </summary>
internal sealed class OdpWorld : IDisposable
{
    internal const string WatchedNumber = "99000001";
    internal const string SecretName = "test-odp-secret-name";
    internal const string SentinelKey = "SENTINEL-value-that-must-never-be-logged";

    internal static readonly Guid Right = Guid.Parse("50200000-0000-4000-8000-000000000001");
    internal static readonly Guid SecondRight = Guid.Parse("50200000-0000-4000-8000-000000000002");

    internal static readonly Guid SecureUnit = Guid.Parse("50200000-0000-4000-8000-0000000000b1");
    internal static readonly Guid SecureTeam = Guid.Parse("50200000-0000-4000-8000-0000000000b2");
    internal static readonly Guid OrdinaryTeam = Guid.Parse("50200000-0000-4000-8000-0000000000b3");

    private readonly ServiceProvider _provider;

    internal OdpWorld(
        bool enabled = true,
        bool engineOn = true,
        bool pollerOn = true,
        ICandidateStore? candidates = null,
        ITenantCache? cache = null,
        InstantTime? time = null,
        IDictionary<string, string?>? settings = null)
    {
        Time = time ?? new InstantTime();
        Cache = cache ?? NewCache();
        Candidates = candidates ?? new InMemoryCandidateStore();

        var rows = Rows;
        rows.Add(SettingsTestData.Version(1, SettingsTestData.With(s =>
        {
            s["killSwitches"]!["engine"] = engineOn;
            s["killSwitches"]!["usptoOdpPoller"] = pollerOn;
        }), DateTime.UtcNow));
        rows.Add(SettingsTestData.Policy(SettingsTestData.VersionId(1)));
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) =>
            {
                // The watched-rights query joins the office; without a join it is the secure walk reading a parent right.
                if (q.LinkEntities.Count == 0)
                    return Task.FromResult(ParentRows(q));
                RightQueries.Enqueue(q);
                return Task.FromResult(new EntityCollection(Rights.ToList()));
            });
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipfamily"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) => Task.FromResult(ParentRows(q)));
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "businessunit"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(SecureUnits.ToList()));
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "team"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(SecureTeams.ToList()));
        SecureUnits.Add(new Entity("businessunit", SecureUnit));
        SecureTeams.Add(new Entity("team", SecureTeam));
        Rights.Add(RightRow(Right, WatchedNumber));

        Secrets.Setup(s => s.GetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Response.FromValue(new KeyVaultSecret(SecretName, KeyValue), Mock.Of<Response>()));

        var values = new Dictionary<string, string?>
        {
            ["Rules:Connectors:Odp:Enabled"] = enabled ? "true" : "false",
            ["Rules:Connectors:Odp:ApiKeySecretName"] = SecretName,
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
        // ExternalAccessModule's registration in the host; the secure check reads through it and writes no share.
        services.AddScoped(sp => new SecureChildShareSynchronizer(
            sp.GetRequiredService<IGenericEntityService>(), Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
            sp.GetRequiredService<IConfiguration>(), NullLogger<SecureChildShareSynchronizer>.Instance));
        services.AddScoped<OfficeReleaseLoad>(_ => _ =>
        {
            ReleaseLoads++;
            return Task.FromResult(Release);
        });
        services.AddHttpClient(OdpClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Office);
        _provider = services.BuildServiceProvider();
    }

    internal InstantTime Time { get; }

    internal ITenantCache Cache { get; }

    internal ICandidateStore Candidates { get; }

    internal InMemoryCandidateStore Store => (InMemoryCandidateStore)Candidates;

    internal RuleSetFake Rows { get; } = new();

    internal List<Entity> Rights { get; } = [];

    internal ConcurrentQueue<QueryExpression> RightQueries { get; } = new();

    /// <summary>The families and parent rights the secure walk can read.</summary>
    internal List<Entity> Parents { get; } = [];

    internal List<Entity> SecureUnits { get; } = [];

    internal List<Entity> SecureTeams { get; } = [];

    private EntityCollection ParentRows(QueryExpression query)
    {
        var ids = query.Criteria.Conditions.SelectMany(c => c.Values).OfType<Guid>().ToHashSet();
        return new EntityCollection(Parents.Where(p => p.LogicalName == query.EntityName && ids.Contains(p.Id)).ToList());
    }

    internal Mock<SecretClient> Secrets { get; } = new(MockBehavior.Strict);

    internal string KeyValue { get; set; } = SentinelKey;

    internal Sprk.Bff.Api.Services.Rules.Store.RuleStoreLoad Release { get; set; } = OfficeNoticeTestSupport.Loaded();

    internal int ReleaseLoads { get; private set; }

    internal FakeOffice Office { get; } = new();

    internal LogSink Log { get; } = new();

    internal IServiceProvider Services => _provider;

    internal OdpPollerJob Job => _provider.GetRequiredService<OdpPollerJob>();

    internal Task<JobRunResult> RunAsync() =>
        Job.ExecuteAsync(new JobRunContext(Guid.NewGuid(), "corr-502", JobRunTrigger.ManualAdmin, new Dictionary<string, object>()), CancellationToken.None);

    internal static ITenantCache NewCache() =>
        new TenantCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance);

    internal static Entity RightRow(Guid id, string number, int ipType = 659490000) => new("sprk_ipright", id)
    {
        ["sprk_applicationnumbernorm"] = number,
        ["sprk_iptype"] = new OptionSetValue(ipType),
        ["sprk_issecure"] = false,
        ["owningteam"] = new EntityReference("team", OrdinaryTeam),
    };

    internal static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(OfficeNoticeTestSupport.Root, "tests/fixtures/docketing/signals/odp", name));

    internal static string Transactions(string number, params (string Code, string Date)[] events) =>
        $$"""
        {"count":1,"patentFileWrapperDataBag":[{"applicationNumberText":"{{number}}","eventDataBag":[{{string.Join(",",
            events.Select(e => $$"""{"eventCode":"{{e.Code}}","eventDate":"{{e.Date}}"}"""))}}]}]}
        """;

    public void Dispose() => _provider.Dispose();
}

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

    internal int MostAtOnce { get; private set; }

    internal IEnumerable<string> Numbers => Requests.Select(r => r.RequestUri!.Segments[^2].TrimEnd('/'));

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
