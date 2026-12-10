// TEST-INFRASTRUCTURE FIX — a stopped test host is released from memory.
//
// THE PROBLEM (measured 2026-11-29; quality alerts #2060 and #2067, office-scope timeouts):
//   The office-scope test legs crept up to their 20-minute cap. Every WebApplicationFactory host
//   that a test started and disposed stayed in memory for the rest of the process, about 18 MB
//   each. Over 60 hosts the heap after a full GC grew from 300 MB to 1.3 GB and total GC pause
//   from under 1 s to 14 s, so a leg that builds hundreds of hosts slows down as it goes.
//
//   Three things in the framework outlive a stopped host, and each holds the host's services. They
//   only matter when one process starts many hosts:
//
//   1. The user-secrets file watcher. Test hosts run as Development, so they load secrets.json
//      with reload-on-change. When the machine has a user-secrets folder for the API, that file
//      gets a file provider of its own, rooted there, which the host never disposes (the
//      appsettings files use the content-root provider, which the host does dispose). Its watcher
//      stays registered with the operating system, and through its change callbacks it keeps the
//      configuration, the options monitors that listen to it, and everything those reach. Where
//      the folder does not exist (a CI runner), this holder does not arise.
//   2. ASP.NET Core's rate-limiting middleware (app.UseRateLimiter()). It creates one limiter for
//      the endpoint policies, and that limiter runs a 100 ms replenish timer until it is disposed.
//      The middleware never disposes it, so the timer keeps the middleware and the whole request
//      pipeline alive.
//   3. IHttpClientFactory. Each client handler it builds gets a 2-minute expiry timer that holds
//      the host's services until it fires, and the factory is not disposable.
//
//   (A fourth holder was in the API itself: console logger factories built and never disposed
//   during startup, whose queue threads kept the host-building context alive. Fixed in CacheModule
//   and CorsModule.)
//
// THE FIX:
//   The hosting startup below (the same zero-touch mechanism as TestOutboundNetworkGuard) reaches
//   every test host in this assembly, and in Mcp.Conformance.Host, which references it. Other test
//   assemblies (Sprk.Bff.Api.IntegrationTests, Spe.Integration.Tests, Spaarke.ArchTests) get only
//   the API fixes. It gives client handlers no lifetime, so they get no expiry timer, and it adds a
//   startup filter that notes the host's configuration and request pipeline. When the host's
//   services are disposed, the filter disposes the configuration's file providers and the
//   rate-limiting middleware's own limiter. Apart from handler lifetime, nothing changes while the
//   host runs.
//
// IF THE FRAMEWORK CHANGES:
//   The limiter lookup goes by the framework's internal type and field names. If they change, the
//   release finds nothing and TestHostReleaseTests fails, so the leak cannot come back silently.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

[assembly: HostingStartup(typeof(Sprk.Bff.Api.Tests.TestInfrastructure.TestHostReleaseStartup))]

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// Adds <see cref="TestHostRelease"/> to every test host. Activated by ASP.NET Core through the
/// assembly attribute above; the module initializer in TestOutboundNetworkGuard.cs already names
/// this assembly as a hosting startup assembly.
/// </summary>
public sealed class TestHostReleaseStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder) =>
        builder.ConfigureServices(services =>
        {
            // TryAddEnumerable: the host applies hosting startups more than once.
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, TestHostRelease>());

            // Holder 3 in the file header. A handler with no lifetime gets no expiry timer.
            // Rotating handlers only matters for a long-running process that must see DNS
            // changes; a test host lives for seconds. PostConfigureAll runs after the API's own
            // client registrations, so it applies to every client.
            services.PostConfigureAll<HttpClientFactoryOptions>(
                options => options.HandlerLifetime = Timeout.InfiniteTimeSpan);
        });
}

/// <summary>
/// Notes the host's configuration and request pipeline and, when the host's services are
/// disposed, releases what would otherwise keep them alive. See the file header.
/// </summary>
internal sealed class TestHostRelease : IStartupFilter, IDisposable
{
    internal const string RateLimitingMiddlewareTypeName = "Microsoft.AspNetCore.RateLimiting.RateLimitingMiddleware";
    internal const string EndpointLimiterField = "_endpointLimiter";

    private IConfigurationRoot? _configuration;
    private RequestDelegate? _pipeline;

    /// <summary>The limiters the release disposed (for the tests).</summary>
    internal IReadOnlyList<PartitionedRateLimiter<HttpContext>> ReleasedLimiters { get; private set; } = [];

    /// <summary>The configuration file providers the release disposed (for the tests).</summary>
    internal IReadOnlyList<FileConfigurationProvider> ReleasedFileProviders { get; private set; } = [];

    /// <summary>
    /// The host's configuration, as noted when the pipeline was built (for the tests).
    /// </summary>
    internal IConfigurationRoot? Configuration { get; private set; }

    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Completes when the release has run. The host can be disposed on its own thread after
    /// <c>factory.Dispose()</c> has returned, so tests wait on this before they look.
    /// </summary>
    internal Task Released => _released.Task;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        _configuration = app.ApplicationServices.GetService<IConfiguration>() as IConfigurationRoot;
        Configuration = _configuration;

        // Runs first when the pipeline is built, so "rest" is everything after it. It returns
        // "rest" itself: no extra step on any request.
        app.Use(rest =>
        {
            _pipeline = rest;
            return rest;
        });
        next(app);
    };

    public void Dispose()
    {
        var configuration = Interlocked.Exchange(ref _configuration, null);
        if (configuration is not null)
        {
            var files = configuration.Providers.OfType<FileConfigurationProvider>().ToList();
            foreach (var provider in files)
            {
                // The provider stops listening for changes; the file provider stops its watcher.
                provider.Dispose();
                (provider.Source.FileProvider as IDisposable)?.Dispose();
            }

            ReleasedFileProviders = files;
        }

        var pipeline = Interlocked.Exchange(ref _pipeline, null);
        if (pipeline is not null)
        {
            var limiters = FindEndpointLimiters(pipeline);
            foreach (var limiter in limiters)
            {
                limiter.Dispose();
            }

            ReleasedLimiters = limiters;
        }

        _released.TrySetResult();
    }

    /// <summary>
    /// Finds the endpoint limiter of every rate-limiting middleware reachable from
    /// <paramref name="pipeline"/>. Follows only the pipeline itself: delegates, their targets,
    /// a middleware's delegate fields (its <c>_next</c>), compiler-generated closures and the
    /// framework's branch options, never into the host's services.
    /// </summary>
    internal static IReadOnlyList<PartitionedRateLimiter<HttpContext>> FindEndpointLimiters(RequestDelegate pipeline)
    {
        var found = new List<PartitionedRateLimiter<HttpContext>>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        queue.Enqueue(pipeline);

        while (queue.Count > 0 && seen.Count < 10_000)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current))
            {
                continue;
            }

            if (current is Delegate d)
            {
                foreach (var single in d.GetInvocationList())
                {
                    if (single.Target is not null)
                    {
                        queue.Enqueue(single.Target);
                    }
                }

                continue;
            }

            var type = current.GetType();
            if (type.FullName == RateLimitingMiddlewareTypeName
                && type.GetField(EndpointLimiterField, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(current)
                    is PartitionedRateLimiter<HttpContext> limiter)
            {
                found.Add(limiter);
            }

            var followAll = IsClosure(type) || IsFrameworkBranchOptions(type);
            for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
            {
                foreach (var field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (field.FieldType.IsValueType || field.FieldType == typeof(string))
                    {
                        continue;
                    }

                    var value = field.GetValue(current);
                    if (value is not null && (value is Delegate || followAll || IsFrameworkBranchOptions(value.GetType())))
                    {
                        queue.Enqueue(value);
                    }
                }
            }
        }

        return found;
    }

    private static bool IsClosure(Type type) =>
        type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
        && type.Name.Contains("DisplayClass", StringComparison.Ordinal);

    // MapWhen/UseWhen/Map keep their branch pipeline in an options object, not a delegate field.
    private static bool IsFrameworkBranchOptions(Type type) =>
        type.Namespace?.StartsWith("Microsoft.AspNetCore.Builder", StringComparison.Ordinal) == true
        && type.Name.EndsWith("Options", StringComparison.Ordinal);
}
