using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Xunit;

namespace Spe.Integration.Tests.SemanticSearch;

/// <summary>
/// GitHub #3488: a caller that gives up on a search (the Console aborts a superseded one) is not a server error. The
/// search and count routes log it as information, with no error and no stack.
/// </summary>
public class Issue3488_SearchCallerCancellationTests : IClassFixture<Issue3488_SearchCallerCancellationTests.Fixture>
{
    private const string TestTenantId = "test-tenant-123";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);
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
        await service.Entered.Task.WaitAsync(Guard);
        callerCts.Cancel();
        await FluentActions.Awaiting(() => send).Should().ThrowAsync<OperationCanceledException>();
        await service.Cancelled.Task.WaitAsync(Guard);
        await _fixture.Logs.WaitForAsync(e => e.Category == "SemanticSearchEndpoints" && e.Message.Contains("cancelled by the caller"), Guard);

        // Assert
        _fixture.Logs.Entries.Should().NotContain(
            e => e.Category == "SemanticSearchEndpoints" && e.Level >= LogLevel.Error,
            "a caller that went away is not a server error");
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
        private readonly ConcurrentQueue<LogEntry> _entries = new();

        public IReadOnlyCollection<LogEntry> Entries => _entries.ToArray();

        public void Clear() => _entries.Clear();

        public async Task WaitForAsync(Func<LogEntry, bool> match, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!_entries.Any(match))
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException("the expected log entry was not written");
                }

                await Task.Delay(20);
            }
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue(new LogEntry(category, logLevel, formatter(state, exception)));
        }
    }
}
