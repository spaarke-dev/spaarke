// TEST-INFRASTRUCTURE MEASUREMENT — counts the in-memory hosts a test run starts.
//
// WHY (bff-test-host-sharing-r1): most of this assembly's test time is spent starting
// WebApplicationFactory hosts, many of them one per test. To cut that, and to show each change's
// effect in numbers, we need to know how many hosts a run starts, of which kind, how long each took
// to build, how many requests it served, and which test started it.
//
// HOW: set SPRK_TEST_HOST_LEDGER to a file path before `dotnet test`. Every host this assembly
// starts appends one tab-separated "start" line when its request pipeline is built, and one "stop"
// line when its services are disposed:
//   start \t <host id> \t <utc> \t <kind> \t <build ms> \t <test class> \t <test method>
//   ready \t <host id> \t <utc> \t <ms from hosting startups to ApplicationStarted>
//   req1  \t <host id> \t <utc> \t <ms the first request took> \t <its path>
//   stop  \t <host id> \t <utc> \t <requests served> \t <test class> \t <test method>
// <kind> is "bff" for the API's own Program (WebApplicationFactory<Program>) and "slim" for a
// WebApplication a test builds itself with only the endpoints it needs. <build ms> runs from the
// host's hosting startups to its pipeline. The test on a start line is the one running when the host
// started; on a stop line, the one running when the host was told to stop (ApplicationStopping), or,
// for a host never stopped, when its services were disposed ("-" when none was). xUnit runs a test
// class's constructor and InitializeAsync BEFORE it names the test (BeforeAfterTestAttribute.Before)
// and disposes the class AFTER, so a host a test-class constructor builds starts with "-" and stops
// with its test: Compare-TestHostBudget.ps1 charges such a host to its stop line's class. A host a
// class or collection fixture builds starts before the class's first test and stops after its last,
// outside every test, so both its lines say "-". A start without a stop is a host nobody disposed.
// Why ApplicationStopping and not the disposal itself: a WebApplicationFactory<Program> host runs
// Program's app.Run() on a thread of its own, and that thread disposes the services as soon as the
// host stops, racing the factory's own Dispose; that thread carries the flow the host was BUILT in
// (the constructor's, with no test named). The stop request comes from the factory's Dispose, in the
// test's flow, so a callback that does not capture a flow of its own (UnsafeRegister) sees the test.
//
// Unset (the default, and in CI), nothing is registered and nothing is written: the ledger adds no
// work to any host. It is per process and per file: each `dotnet test` run writes only to the path
// its own environment names, and shares nothing with other runs or sessions.

using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: HostingStartup(typeof(Sprk.Bff.Api.Tests.TestInfrastructure.TestHostStartLedgerStartup))]
[assembly: Sprk.Bff.Api.Tests.TestInfrastructure.TestHostStartLedgerTestMarker]

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// Registers <see cref="TestHostStartLedger"/> into every test host when
/// <see cref="TestHostStartLedger.EnvVar"/> is set. Activated like <see cref="TestHostReleaseStartup"/>.
/// </summary>
public sealed class TestHostStartLedgerStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder)
    {
        if (TestHostStartLedger.Path is null)
        {
            return;
        }

        var startedAt = Stopwatch.GetTimestamp(); // measurement only, never asserted on
        builder.ConfigureServices(services =>
        {
            // The host applies hosting startups more than once: keep the earliest timestamp.
            if (!services.Any(d => d.ServiceType == typeof(TestHostStartLedger.HostRecord)))
            {
                // A factory registration, so the container disposes the record with the host (it does not dispose instances it was given).
                services.AddSingleton(_ => new TestHostStartLedger.HostRecord(startedAt));
            }

            services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, TestHostStartLedger>());
        });
    }
}

/// <summary>
/// Names the running test for <see cref="TestHostStartLedger"/>. A minimal-API host is built on a
/// thread of its own, so the test is not on that thread's stack; the execution context flows to
/// it, and with it this AsyncLocal. Does nothing when the ledger is off.
/// </summary>
/// <remarks>
/// <see cref="After"/> leaves the name in place: xUnit disposes the test class after it, and a host the
/// class's constructor built is disposed there, so its stop line can still name the test (its start
/// line cannot: the constructor runs before <see cref="Before"/>). The next test's <see cref="Before"/>
/// replaces the name. A fixture never sees it: xUnit calls <see cref="Before"/> inside the one test's
/// own async flow, and a class or collection fixture is built and disposed outside it.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
public sealed class TestHostStartLedgerTestMarker : Xunit.Sdk.BeforeAfterTestAttribute
{
    internal static readonly AsyncLocal<string?> Current = new();

    private readonly Func<bool> _enabled;

    public TestHostStartLedgerTestMarker()
        : this(() => TestHostStartLedger.Path is not null)
    {
    }

    /// <summary>For the control tests: whether the ledger is on, without setting the process environment.</summary>
    internal TestHostStartLedgerTestMarker(Func<bool> enabled) => _enabled = enabled;

    public override void Before(MethodInfo methodUnderTest)
    {
        if (_enabled())
        {
            Current.Value = $"{methodUnderTest.ReflectedType?.FullName}\t{methodUnderTest.Name}";
        }
    }

    public override void After(MethodInfo methodUnderTest)
    {
        // Keeps Current on purpose (see remarks): the test class, and a host its constructor built, is disposed after this.
    }
}

/// <summary>Appends a start and a stop line per host to the file named by <see cref="EnvVar"/>.</summary>
internal sealed class TestHostStartLedger(TestHostStartLedger.HostRecord record) : IStartupFilter
{
    internal const string EnvVar = "SPRK_TEST_HOST_LEDGER";

    internal static readonly string? Path = Environment.GetEnvironmentVariable(EnvVar) is { Length: > 0 } p ? p : null;

    private static readonly object Gate = new();
    private static int _nextId;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        var kind = app.ApplicationServices.GetService<IWebHostEnvironment>()?.ApplicationName == typeof(Program).Assembly.GetName().Name
            ? "bff"
            : "slim";
        var buildMs = Stopwatch.GetElapsedTime(record.StartedAt).TotalMilliseconds;
        var test = RunningTest();
        Write($"start\t{record.Id}\t{DateTime.UtcNow:O}\t{kind}\t{buildMs:F0}\t{test}");

        var lifetime = app.ApplicationServices.GetService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>();
        lifetime?.ApplicationStarted.Register(() =>
            Write($"ready\t{record.Id}\t{DateTime.UtcNow:O}\t{Stopwatch.GetElapsedTime(record.StartedAt).TotalMilliseconds:F0}"));

        // UnsafeRegister: the callback runs in the flow of whoever stops the host (the test that disposes it), not in the
        // flow it was registered in (the one the host was built in). See the file header.
        lifetime?.ApplicationStopping.UnsafeRegister(static state => ((HostRecord)state!).OnStopping(), record);

        app.Use(rest => async context =>
        {
            var first = Interlocked.Increment(ref record.Requests) == 1;
            var at = Stopwatch.GetTimestamp();
            try
            {
                await rest(context);
            }
            finally
            {
                if (first)
                {
                    Write($"req1\t{record.Id}\t{DateTime.UtcNow:O}\t{Stopwatch.GetElapsedTime(at).TotalMilliseconds:F0}\t{context.Request.Path}");
                }
            }
        });
        next(app);
    };

    /// <summary>"&lt;test class&gt;\t&lt;test method&gt;" of the test running on this flow, or "-\t-" when none is.</summary>
    internal static string RunningTest() => TestHostStartLedgerTestMarker.Current.Value ?? "-\t-";

    /// <summary>A host's stop line: id, time, requests served, and the test running when it was disposed.</summary>
    internal static string StopLine(int id, DateTime utc, int requests, string test) => $"stop\t{id}\t{utc:O}\t{requests}\t{test}";

    private static void Write(string line)
    {
        lock (Gate)
        {
            File.AppendAllText(Path!, line + Environment.NewLine);
        }
    }

    /// <summary>One host's measurements; disposed with the host's services.</summary>
    internal sealed class HostRecord(long startedAt) : IDisposable
    {
        internal int Id { get; } = Interlocked.Increment(ref _nextId);

        internal long StartedAt { get; } = startedAt;

        internal int Requests;

        private string? _stoppingTest;

        /// <summary>The test that stopped the host, else (never stopped) the test running now.</summary>
        internal string TestAtStop => Volatile.Read(ref _stoppingTest) ?? RunningTest();

        /// <summary>ApplicationStopping: remembers the test running in the stopping flow (the first stop only).</summary>
        internal void OnStopping() => Interlocked.CompareExchange(ref _stoppingTest, RunningTest(), null);

        public void Dispose() => Write(StopLine(Id, DateTime.UtcNow, Volatile.Read(ref Requests), TestAtStop));
    }
}
