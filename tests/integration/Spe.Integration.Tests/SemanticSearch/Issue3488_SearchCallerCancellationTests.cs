using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Xunit;
using static Spe.Integration.Tests.SemanticSearch.Issue3488_SearchCallerCancellationTests;

namespace Spe.Integration.Tests.SemanticSearch;

/// <summary>
/// GitHub #3488: a caller that gives up on a search (the Console aborts a superseded one) is not a server error. The
/// search and count routes log it as information, with no error and no stack.
/// </summary>
public class Issue3488_SearchCallerCancellationTests : IClassFixture<Issue3488_SearchCallerCancellationTests.Fixture>
{
    private const string TestTenantId = "test-tenant-123";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Fixture _fixture;

    public Issue3488_SearchCallerCancellationTests(Fixture fixture) => _fixture = fixture;

    [Theory]
    [InlineData("/api/ai/search")]
    [InlineData("/api/ai/search/count")]
    public async Task ARouteWhoseCallerCancels_LogsNoError(string route)
    {
        // Arrange
        var service = _fixture.Service;
        service.Reset();
        _fixture.Logs.Clear();
        var client = _fixture.CreateAuthenticatedClient(TestTenantId);
        client.Timeout = Timeout.InfiniteTimeSpan; // only the caller's token ends the request
        var request = new SemanticSearchRequest
        {
            Query = "test search query",
            Scope = "entity",
            EntityType = "matter",
            EntityId = "00000000-0000-0000-0000-000000000001"
        };
        using var callerCts = new CancellationTokenSource();

        // Act: the caller gives up while the search is running.
        var send = client.PostAsJsonAsync(route, request, JsonOptions, callerCts.Token);
        await EnteredAsync(service.Entered.Task, send);
        callerCts.Cancel();
        await FluentActions.Awaiting(() => send).Should().ThrowAsync<OperationCanceledException>();
        await service.Cancelled.Task.WaitAsync(HangGuard);
        var outcome = await _fixture.Logs.WaitForAsync(IsRouteOutcome).WaitAsync(HangGuard);

        // Assert
        outcome.Message.Should().Contain(CancelledByTheCaller);
        _fixture.Logs.Entries.Should().NotContain(
            e => e.Category == "SemanticSearchEndpoints" && e.Level >= LogLevel.Error,
            "a caller that went away is not a server error");
    }

    /// <summary>
    /// Bounds a real hang only (#4647). Every wait here ends on an event the test or the server raises; none is expected within a time.
    /// The first request of a cold host on a busy machine took more than 30 seconds to reach the search.
    /// </summary>
    internal static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(5);

    internal const string CancelledByTheCaller = "cancelled by the caller";

    /// <summary>How the route ended: the cancelled-caller line, or an error.</summary>
    internal static bool IsRouteOutcome(LogEntry entry) =>
        entry.Category == "SemanticSearchEndpoints" && (entry.Level >= LogLevel.Error || entry.Message.Contains(CancelledByTheCaller));

    /// <summary>Waits until the request is inside the call that hangs. A request that ended before it got there fails at once, with its answer.</summary>
    internal static async Task EnteredAsync(Task entered, Task<HttpResponseMessage> send)
    {
        if (await Task.WhenAny(entered, send).WaitAsync(HangGuard) == send)
        {
            using var response = await send;
            entered.IsCompleted.Should().BeTrue(
                $"the request must be running when its caller gives up, but it ended with {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    public sealed class Fixture : SemanticSearchTestFixture
    {
        public HangingSearchService Service { get; } = new();

        public CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISemanticSearchService>();
                services.AddSingleton<ISemanticSearchService>(Service);
                services.AddSingleton<ILoggerProvider>(Logs);
                services.AddLogging(logging => logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace));
            });
        }
    }

    /// <summary>A search that runs until its caller cancels it.</summary>
    public sealed class HangingSearchService : ISemanticSearchService
    {
        public TaskCompletionSource Entered { get; private set; } = NewSignal();

        public TaskCompletionSource Cancelled { get; private set; } = NewSignal();

        public void Reset()
        {
            Entered = NewSignal();
            Cancelled = NewSignal();
        }

        public Task<SemanticSearchResponse> SearchAsync(SemanticSearchRequest request, string tenantId, CancellationToken cancellationToken = default) =>
            HangAsync<SemanticSearchResponse>(cancellationToken);

        public Task<SemanticSearchCountResponse> CountAsync(SemanticSearchRequest request, string tenantId, CancellationToken cancellationToken = default) =>
            HangAsync<SemanticSearchCountResponse>(cancellationToken);

        private async Task<T> HangAsync<T>(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new InvalidOperationException("unreachable");
            }
            finally
            {
                Cancelled.TrySetResult();
            }
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed record LogEntry(string Category, LogLevel Level, string Message);

    public sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly object _gate = new();
        private readonly List<LogEntry> _entries = [];
        private readonly List<(Func<LogEntry, bool> Match, TaskCompletionSource<LogEntry> Written)> _waiters = [];

        public IReadOnlyCollection<LogEntry> Entries
        {
            get
            {
                lock (_gate)
                {
                    return _entries.ToArray();
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
            }
        }

        /// <summary>The first matching entry: one already written, or the next one, signalled as it is written (no polling).</summary>
        public Task<LogEntry> WaitForAsync(Func<LogEntry, bool> match)
        {
            lock (_gate)
            {
                if (_entries.FirstOrDefault(match) is { } written)
                {
                    return Task.FromResult(written);
                }

                var waiter = new TaskCompletionSource<LogEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((match, waiter));
                return waiter.Task;
            }
        }

        private void Add(LogEntry entry)
        {
            lock (_gate)
            {
                _entries.Add(entry);
                foreach (var (match, written) in _waiters)
                {
                    if (match(entry))
                    {
                        written.TrySetResult(entry);
                    }
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, Add);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(string category, Action<LogEntry> add) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                add(new LogEntry(category, logLevel, formatter(state, exception)));
        }
    }
}

/// <summary>
/// GitHub #3488, scope=all: the caller gives up while the per-row parent check (the caller-scoped Dataverse read) is running.
/// That is a cancelled caller, not a server error: information log, no error, no stack.
/// </summary>
public class Issue3488_CrossRecordParentCheckCancellationTests : IClassFixture<Issue3488_CrossRecordParentCheckCancellationTests.Fixture>
{
    private const string TestTenantId = "test-tenant-123";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Fixture _fixture;

    public Issue3488_CrossRecordParentCheckCancellationTests(Fixture fixture) => _fixture = fixture;

    [Fact]
    public async Task ACrossRecordSearchWhoseCallerCancelsDuringTheParentCheck_LogsNoError()
    {
        // Arrange: the index answers at once with one row under a matter; the matter's access read then hangs until cancelled.
        _fixture.Parents.Reset();
        _fixture.Logs.Clear();
        _fixture.Search.Results =
        [
            new SearchResult
            {
                DocumentId = Guid.NewGuid().ToString(),
                Name = "doc.pdf",
                CombinedScore = 0.5,
                ParentEntityType = "matter",
                ParentEntityId = Guid.NewGuid().ToString(),
            },
        ];
        var client = _fixture.CreateAuthenticatedClient(TestTenantId, Guid.NewGuid().ToString());
        client.Timeout = Timeout.InfiniteTimeSpan; // only the caller's token ends the request
        var request = new SemanticSearchRequest { Query = "test search query", Scope = "all" };
        using var callerCts = new CancellationTokenSource();

        // Act: the caller gives up while the parent check is running.
        var send = client.PostAsJsonAsync("/api/ai/search", request, JsonOptions, callerCts.Token);
        await EnteredAsync(_fixture.Parents.Entered.Task, send);
        callerCts.Cancel();
        await FluentActions.Awaiting(() => send).Should().ThrowAsync<OperationCanceledException>();
        await _fixture.Parents.Cancelled.Task.WaitAsync(HangGuard);
        var outcome = await _fixture.Logs.WaitForAsync(IsRouteOutcome).WaitAsync(HangGuard);

        // Assert
        outcome.Message.Should().Contain(CancelledByTheCaller);
        _fixture.Logs.Entries.Should().NotContain(
            e => e.Category == "SemanticSearchEndpoints" && e.Level >= LogLevel.Error,
            "a caller that went away during the parent check is not a server error");
    }

    public sealed class Fixture : SemanticSearchAuthorizationTestFixture
    {
        public HangingParentAccessDataSource Parents { get; } = new();

        public Issue3488_SearchCallerCancellationTests.CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IAccessDataSource>();
                services.AddSingleton<IAccessDataSource>(Parents);
                services.AddSingleton<ILoggerProvider>(Logs);
                services.AddLogging(logging => logging.AddFilter<Issue3488_SearchCallerCancellationTests.CapturingLoggerProvider>(null, LogLevel.Trace));
            });
        }
    }

    /// <summary>Document access answers none at once; a record (parent) access read runs until its caller cancels it.</summary>
    public sealed class HangingParentAccessDataSource : IAccessDataSource
    {
        public TaskCompletionSource Entered { get; private set; } = NewSignal();

        public TaskCompletionSource Cancelled { get; private set; } = NewSignal();

        public void Reset()
        {
            Entered = NewSignal();
            Cancelled = NewSignal();
        }

        public Task<AccessSnapshot> GetUserAccessAsync(
            string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default) =>
            Task.FromResult(new AccessSnapshot { UserId = userId, ResourceId = resourceId, AccessRights = AccessRights.None });

        public async Task<AccessSnapshot> GetRecordAccessAsync(
            string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default)
        {
            Entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("unreachable");
            }
            finally
            {
                Cancelled.TrySetResult();
            }
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
