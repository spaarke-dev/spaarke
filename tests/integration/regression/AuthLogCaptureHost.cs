using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// bff-test-host-sharing-r1 task 035: ONE BFF host (<see cref="CustomWebAppFactory"/>'s) per test class, with a capturing logger
/// provider attached to it once, for the regression classes that assert on what the host logs for an authenticated or rejected
/// request. It replaces the per-test <c>_factory.WithWebHostBuilder(b =&gt; b.ConfigureLogging(l =&gt; l.AddProvider(logs)))</c> that
/// <c>PreAuthTokenClaimLoggingRetirementTests</c> and <c>Issue2762_AuthFailureLogTests</c> made, each test with a provider of its own.
/// </summary>
/// <remarks>
/// <para><b>Reset.</b> <see cref="Logs"/> is cleared by <c>SharedHostFixture.BeginTest</c> (registered as a reset), so a test sees only
/// the entries its own requests wrote; every test of a class asserts on that class's own request, never on the host's start-up lines.
/// A derived fixture adds its own configuration by overriding <see cref="ConfigureWebHost"/> after calling the base.</para>
/// <para>A shared host is built once; <c>WithWebHostBuilder</c> on it throws.</para>
/// </remarks>
public class AuthLogCaptureHost : CustomWebAppFactory, ISharedHostFixture
{
    private bool _hostBuilt;

    public AuthLogCaptureHost()
    {
        SharedHost = new SharedHostFixture(GetType());
        Logs = new Provider();
        SharedHost.Register(Logs.Clear);
    }

    /// <summary>The reset registry and overlap guard for this fixture (<see cref="ISharedHostFixture"/>).</summary>
    public SharedHostFixture SharedHost { get; }

    /// <summary>The entries the host wrote since the current test began.</summary>
    public Provider Logs { get; }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // A shared host is built once. WithWebHostBuilder on it would run CreateHost/ConfigureWebHost again on this instance;
        // vary the configuration with a fixture of its own instead.
        if (_hostBuilt)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} is a shared host and is built once; use a separate fixture instead of WithWebHostBuilder.");
        }

        var host = base.CreateHost(builder);
        _hostBuilt = true;
        return host;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
    }

    /// <summary>One log entry: its category, level, formatted message, exception and the values of its state.</summary>
    public sealed record Entry(string Category, LogLevel Level, string Message, Exception? Exception, IReadOnlyList<object?> State);

    /// <summary>Records every entry the host writes, at every level, until <see cref="Clear"/>.</summary>
    public sealed class Provider : ILoggerProvider
    {
        private readonly List<Entry> _entries = new();

        public IReadOnlyList<Entry> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public void Clear()
        {
            lock (_entries) _entries.Clear();
        }

        public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

        public void Dispose() { }

        private sealed class Capture(Provider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? pairs.Select(p => p.Value).ToList()
                    : new List<object?>();
                lock (owner._entries)
                {
                    owner._entries.Add(new Entry(category, logLevel, formatter(state, exception), exception, values));
                }
            }
        }
    }
}
