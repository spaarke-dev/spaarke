// Issue #2158 (and the sampling half of #3801) regression — user request traces were sampled away.
//
// Defect. Program.cs called UseAzureMonitor() with no options, so the distro's default sampler applied: at most
// 5 root traces a second in total, plus trace-based log sampling. The scheduled jobs' Dataverse SDK calls and
// their DefaultAzureCredential.GetToken spans run with no parent Activity (ScheduledJobHost starts none, #3125),
// so each was its own root trace — about 19 a second on dev — and spent the budget. User requests (< 0.3/s) were
// kept about 1 time in 7–10; a dropped request lost its dependency rows and its log lines with it.
// Fix: RequestFirstSampler + RequestFirstOwnSourceProcessor, set by TelemetryModule after UseAzureMonitor(): a
// root unit of work (Server, Consumer, or a Sprk.* / Spaarke.* source) at RequestRatio (1.0), every other root —
// a parentless library span of any kind — at BackgroundRatio (0.01); children follow their parent; a remote
// sampled traceparent is kept; Telemetry:Sampling:Mode=Distro restores the distro's sampler. With trace-based log
// sampling a root's ratio also decides its log lines, so job handlers and detached runs must not fall to 1%.
//
// KEEP-path classification (ADR-038 §2 + tests/CLAUDE.md): regression — "every bug = one regression file".
// Compiled into Sprk.Bff.Api.Tests via the integration\regression glob. The sampler tests drive the REAL
// RequestFirstSampler through a real OpenTelemetry TracerProvider (Activity.Recorded is what the exporter's
// batch processor checks before exporting). The wiring tests boot the REAL Program host (CustomWebAppFactory)
// with the distro wired, so the precedence they prove is Program.cs's actual registration order.

using System.Collections.Concurrent;
using System.Diagnostics;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression;

public sealed class Issue2158_RequestFirstSamplerTests
{
    private const string SampleRate = RequestFirstSampler.SampleRateAttribute;

    // ---- Sampler decisions ---------------------------------------------------------------------------------

    [Fact]
    public void RootServerSpan_AtDefaultRequestRatio_IsAlwaysSampledAtRate100()
    {
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0);

        for (var i = 0; i < 200; i++)
        {
            using var request = otel.StartRoot(ActivityKind.Server);
            request!.Recorded.Should().BeTrue("every incoming request is kept at RequestRatio 1.0");
            request.GetTagItem(SampleRate).Should().Be(100.0, "App Insights scales counts by 100 / microsoft.sample_rate");
        }
    }

    [Fact]
    public void ParentlessClientSpan_AtBackgroundRatioZero_IsNotExportedButStillReachesProcessors()
    {
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0);

        using (var background = otel.StartRoot(ActivityKind.Client))
        {
            background!.Recorded.Should().BeFalse("a parentless Dataverse/GetToken span is background work; ratio 0 keeps none");
            background.IsAllDataRequested.Should().BeTrue(
                "not kept is RecordOnly, as in the distro's samplers, never Drop: Live Metrics and standard metrics still count it");
            background.GetTagItem(SampleRate).Should().BeNull();
        }

        otel.Ended.Should().ContainSingle("processors (Live Metrics, standard-metrics extraction) still see the span")
            .Which.Recorded.Should().BeFalse("the exporter's batch processor exports Recorded spans only");
    }

    [Fact]
    public void ParentlessClientSpan_AtBackgroundRatioOne_IsSampledAtRate100()
    {
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 1.0);

        using var background = otel.StartRoot(ActivityKind.Client);

        background!.Recorded.Should().BeTrue();
        background.GetTagItem(SampleRate).Should().Be(100.0);
    }

    [Fact]
    public void ConsumerRoot_FromALibrarySource_IsKeptAtRequestRatio()
    {
        // The Service Bus processor's ProcessMessage span: an ADR-004 job handler's logs hang off it.
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0, sourcePrefix: "Azure.Messaging.ServiceBus");

        using var root = otel.StartRoot(ActivityKind.Consumer);

        root!.Recorded.Should().BeTrue("a Consumer root is a unit of work, like a request");
        root.GetTagItem(SampleRate).Should().Be(100.0);
    }

    [Theory]
    [InlineData("Sprk.Bff.Api.Ai")]
    [InlineData("Spaarke.Scheduling")]
    public void InternalRoot_FromOurOwnSource_IsKeptAtRequestRatio(string sourcePrefix)
    {
        // e.g. a detached playbook run's node span: no request around it, its logs hang off it.
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0, sourcePrefix: sourcePrefix);

        using var root = otel.StartRoot(ActivityKind.Internal);

        root!.Recorded.Should().BeTrue($"a root from our own source ({sourcePrefix}) is a unit of work");
        root.GetTagItem(SampleRate).Should().Be(100.0);
    }

    [Theory]
    [InlineData("Azure.Identity", ActivityKind.Internal)]
    [InlineData("System.Net.Http", ActivityKind.Client)]
    [InlineData("OpenTelemetry.Instrumentation.StackExchangeRedis", ActivityKind.Client)]
    [InlineData("Azure.Messaging.ServiceBus", ActivityKind.Producer)]
    [InlineData("SprkLookalike", ActivityKind.Internal)]
    public void ParentlessLibrarySpan_OfAnyKind_IsBackground(string sourcePrefix, ActivityKind kind)
    {
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0, sourcePrefix: sourcePrefix);

        using var root = otel.StartRoot(kind);

        root!.Recorded.Should().BeFalse($"a parentless {kind} span from {sourcePrefix} is library noise; BackgroundRatio 0 keeps none");
    }

    [Theory]
    [InlineData("Azure.Identity")]
    [InlineData("Azure.Messaging.ServiceBus")]
    public void HarnessSource_IsNotHeardByAProviderListeningToAllAzureSources(string sourcePrefix)
    {
        // Issue #4631: the Azure Monitor distro listens to "Azure.*". A test host running at the same time with the distro
        // wired must not vote on the harness's spans: two votes add the sample-rate tag twice, which throws.
        var heard = new ConcurrentQueue<Activity>();
        using var distro = Sdk.CreateTracerProviderBuilder()
            .AddSource("Azure.*")
            .SetSampler(new RequestFirstSampler(1.0, 1.0))
            .AddProcessor(new EndedProcessor(heard))
            .Build();
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0, sourcePrefix: sourcePrefix);

        using (var root = otel.StartRoot(ActivityKind.Consumer))
        {
            root!.GetTagItem(SampleRate).Should().Be(100.0);
        }

        heard.Should().NotContain(a => a.Source.Name == otel.Source.Name);
    }

    [Fact]
    public void OwnSourceSpan_UnderAnUnsampledLocalParent_FollowsTheParent()
    {
        using var library = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0, sourcePrefix: "Azure.Identity");
        using var own = new ActivitySource($"Sprk.Bff.Api.Ai.Issue2158.{Guid.NewGuid():N}");
        using var listener = Sdk.CreateTracerProviderBuilder()
            .AddSource(library.Source.Name, own.Name)
            .SetSampler(new RequestFirstSampler(1.0, 0.0))
            .AddProcessor(new RequestFirstOwnSourceProcessor(1.0, 0.0))
            .Build();

        using var parent = library.StartRoot(ActivityKind.Internal);
        using var child = own.StartActivity("node", ActivityKind.Internal);

        parent!.Recorded.Should().BeFalse();
        child!.Recorded.Should().BeFalse("only roots get the own-source rule; a child follows its parent");
    }


    [Fact]
    public void OwnSourceRoot_UnderAnUnsampledRemoteParent_KeptAtBackgroundRatio_IsStampedAtTheLargerRate()
    {
        // The sampler keeps this span at BackgroundRatio (an Internal span is background to it) and tags rate 50;
        // the own-source rule says it is a unit of work kept at RequestRatio, so its rate must read 100.
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.5, sourcePrefix: "Sprk.Bff.Api.Ai");
        var traceId = TraceIdKeptAt(0.5);
        var parent = new ActivityContext(traceId, ActivitySpanId.CreateRandom(), ActivityTraceFlags.None, isRemote: true);

        Activity.Current = null;
        using var root = otel.Source.StartActivity("node", ActivityKind.Internal, parent);

        root!.Recorded.Should().BeTrue();
        root.GetTagItem(SampleRate).Should().Be(100.0, "kept at the larger ratio, it stands for 100% of such roots, not 50%");
    }

    [Fact]
    public void OwnSourceSpan_UnderASampledRemoteParent_StaysAtRate100()
    {
        // Ratios chosen so that a re-stamp would be visible: the trace id is kept at 0.5, which would stamp 50.
        using var otel = new SamplerHarness(requestRatio: 0.5, backgroundRatio: 0.5, sourcePrefix: "Sprk.Bff.Api.Ai");
        var parent = new ActivityContext(TraceIdKeptAt(0.5), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded, isRemote: true);

        Activity.Current = null;
        using var root = otel.Source.StartActivity("node", ActivityKind.Internal, parent);

        root!.Recorded.Should().BeTrue("the caller's traceparent carries the sampled flag");
        root.GetTagItem(SampleRate).Should().Be(100.0, "the sampler kept it at full rate; the processor leaves it alone");
    }

    [Fact]
    public void LogInsideAPromotedOwnSourceRoot_CarriesTheRecordedFlag()
    {
        // Trace-based log sampling keeps a log line when its trace context is sampled; the promoted root must
        // already be Recorded when the log reads Activity.Current.
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0, sourcePrefix: "Sprk.Bff.Api.Ai");
        var logs = new List<(ActivityTraceId TraceId, ActivityTraceFlags Flags)>();
        using var loggerFactory = LoggerFactory.Create(b => b.AddOpenTelemetry(o => o.AddProcessor(new CapturingLogProcessor(logs))));

        using (var root = otel.StartRoot(ActivityKind.Internal))
        {
            root!.Recorded.Should().BeTrue("the processor promoted the unsampled own-source root");
            loggerFactory.CreateLogger("Issue2158").LogInformation("inside the promoted root");

            logs.Should().ContainSingle();
            logs[0].Flags.Should().HaveFlag(ActivityTraceFlags.Recorded);
            logs[0].TraceId.Should().Be(root.TraceId);
        }
    }

    private static ActivityTraceId TraceIdKeptAt(double ratio)
    {
        for (var i = 0; i < 1000; i++)
        {
            var id = ActivityTraceId.CreateRandom();
            if (RequestFirstSampler.Keeps(id, ratio))
            {
                return id;
            }
        }

        throw new InvalidOperationException($"No random trace id was kept at ratio {ratio}.");
    }

    private sealed class CapturingLogProcessor(List<(ActivityTraceId TraceId, ActivityTraceFlags Flags)> sink) : BaseProcessor<LogRecord>
    {
        // LogRecord instances are pooled: copy what the assertions need.
        public override void OnEnd(LogRecord data) => sink.Add((data.TraceId, data.TraceFlags));
    }
    [Fact]
    public void ChildOfSampledParent_IsSampledAndCarriesTheParentsRate()
    {
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.5);

        // A background root kept at 0.5 carries rate 50; find one (each try keeps with p = 0.5).
        Activity? parent = null;
        for (var i = 0; i < 200 && parent is null; i++)
        {
            var candidate = otel.StartRoot(ActivityKind.Client);
            if (candidate!.Recorded)
            {
                parent = candidate;
            }
            else
            {
                candidate.Dispose();
            }
        }

        parent.Should().NotBeNull("about half of the background roots are kept at ratio 0.5");
        parent!.GetTagItem(SampleRate).Should().Be(50.0);

        using (parent)
        using (var child = otel.Source.StartActivity("child", ActivityKind.Client))
        {
            child!.Recorded.Should().BeTrue("a child follows its sampled parent");
            child.GetTagItem(SampleRate).Should().Be(50.0, "the child's row must scale like its trace, not as a full-rate row");
        }
    }

    [Fact]
    public void ChildOfUnsampledParent_IsNotSampled_EvenAsAServerSpan()
    {
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0);

        using var parent = otel.StartRoot(ActivityKind.Internal);
        using var child = otel.Source.StartActivity("child", ActivityKind.Server);

        parent!.Recorded.Should().BeFalse();
        child!.Recorded.Should().BeFalse("a child follows its parent's decision; it is not a new root");
    }

    [Fact]
    public void RemoteSampledParent_IsHonoured_EvenWhenBothRatiosAreZero()
    {
        using var otel = new SamplerHarness(requestRatio: 0.0, backgroundRatio: 0.0);
        var traceparent = new ActivityContext(
            ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded, isRemote: true);

        Activity.Current = null;
        using var request = otel.Source.StartActivity("POST /api/x", ActivityKind.Server, traceparent);

        request!.Recorded.Should().BeTrue("the caller's traceparent carries the sampled flag");
        request.GetTagItem(SampleRate).Should().Be(100.0);
    }

    [Fact]
    public void RemoteUnsampledParent_ServerSpan_IsStillDecidedByRequestRatio()
    {
        using var otel = new SamplerHarness(requestRatio: 1.0, backgroundRatio: 0.0);
        var traceparent = new ActivityContext(
            ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.None, isRemote: true);

        Activity.Current = null;
        using var request = otel.Source.StartActivity("GET /api/x", ActivityKind.Server, traceparent);

        request!.Recorded.Should().BeTrue("an upstream caller that did not sample must not make the BFF drop its own request");
    }

    [Fact]
    public void FractionalRatio_KeepsAboutThatShare_AndDecidesTheSameTraceTheSameWay()
    {
        var sampler = new RequestFirstSampler(requestRatio: 1.0, backgroundRatio: 0.25);
        var kept = 0;
        const int Traces = 4000;

        for (var i = 0; i < Traces; i++)
        {
            var parameters = new SamplingParameters(default, ActivityTraceId.CreateRandom(), "dv", ActivityKind.Client);
            var first = sampler.ShouldSample(parameters).Decision;
            sampler.ShouldSample(parameters).Decision.Should().Be(first, "the decision is a pure function of the trace id");
            if (first == SamplingDecision.RecordAndSample)
            {
                kept++;
            }
        }

        ((double)kept / Traces).Should().BeInRange(0.20, 0.30);
    }

    // ---- Wiring against the real Program host ---------------------------------------------------------------

    [Fact]
    public void RealHost_RequestFirst_ReplacesTheDistroSampler_AndOutranksOtelSamplerSettings()
    {
        // The distro is wired (connection string present) and told by OTEL_TRACES_SAMPLER to keep NOTHING. If the
        // distro's sampler were in force, the request below would not be recorded.
        using var host = new SamplingHostFactory(new()
        {
            ["Telemetry:Sampling:Mode"] = "RequestFirst",
            ["Telemetry:Sampling:RequestRatio"] = "1.0",
            ["Telemetry:Sampling:BackgroundRatio"] = "0",
        });

        using var otel = host.ResolveTracing();
        using (var request = otel.StartRoot(ActivityKind.Server))
        {
            request!.Recorded.Should().BeTrue("RequestFirstSampler is the sampler in force, not the distro's fixed 0%");
            request.GetTagItem(SampleRate).Should().Be(100.0);
        }

        using (var background = otel.StartRoot(ActivityKind.Client))
        {
            background!.Recorded.Should().BeFalse("BackgroundRatio 0");
        }

        using (var own = host.ResolveOwnSourceTracing())
        using (var detached = own.StartRoot(ActivityKind.Internal))
        {
            detached!.Recorded.Should().BeTrue(
                "the own-source processor is on the host's provider: a Sprk.* root is a unit of work at RequestRatio");
        }

        host.Logs.Where(l => l.StartsWith("Trace sampling:", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().Be("Trace sampling: mode=RequestFirst requestRatio=1 backgroundRatio=0");
    }

    [Fact]
    public void RealHost_DistroMode_LeavesTheDistroSamplerInPlace()
    {
        using var host = new SamplingHostFactory(new()
        {
            ["Telemetry:Sampling:Mode"] = "Distro",
        });

        using var otel = host.ResolveTracing();
        using var request = otel.StartRoot(ActivityKind.Server);

        request!.Recorded.Should().BeFalse(
            "under Mode=Distro the distro's sampler (here OTEL_TRACES_SAMPLER fixed 0%) decides; OpenTelemetry's own " +
            "default would have recorded it, so this also proves the distro is wired in the host");
        using (var own = host.ResolveOwnSourceTracing())
        using (var detached = own.StartRoot(ActivityKind.Internal))
        {
            detached!.Recorded.Should().BeFalse("Mode=Distro adds no own-source processor either");
        }

        host.Logs.Should().Contain(l => l.StartsWith("Trace sampling: mode=Distro", StringComparison.Ordinal));
    }

    // ---- Startup validation -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Telemetry:Sampling:RequestRatio", "1.5")]
    [InlineData("Telemetry:Sampling:RequestRatio", "-0.1")]
    [InlineData("Telemetry:Sampling:BackgroundRatio", "2")]
    [InlineData("Telemetry:Sampling:BackgroundRatio", "-1")]
    [InlineData("Telemetry:Sampling:Mode", "7")]
    public async Task InvalidSamplingSetting_FailsStartup(string key, string value)
    {
        using var host = BuildTelemetryHost(new Dictionary<string, string?> { [key] = value });

        var start = () => host.StartAsync();

        await start.Should().ThrowAsync<OptionsValidationException>();
    }

    [Fact]
    public async Task BoundaryRatios_PassStartupValidation()
    {
        using var host = BuildTelemetryHost(new Dictionary<string, string?>
        {
            ["Telemetry:Sampling:RequestRatio"] = "0",
            ["Telemetry:Sampling:BackgroundRatio"] = "1",
        });

        await host.StartAsync();
        await host.StopAsync();
    }

    private static IHost BuildTelemetryHost(Dictionary<string, string?> settings)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            EnvironmentName = "Development",
        });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddTelemetryModule(builder.Configuration);
        builder.Services.RemoveAll<IHostedService>();
        return builder.Build();
    }

    // ---- Harness ---------------------------------------------------------------------------------------------

    /// <summary>A TracerProvider listening to one private ActivitySource, so no other provider in the test
    /// process can vote on the sampling of its spans.</summary>
    private sealed class SamplerHarness : IDisposable
    {
        private readonly TracerProvider? _ownedProvider;

        /// <summary>The production pair TelemetryModule installs — RequestFirstSampler plus
        /// RequestFirstOwnSourceProcessor — over a private source named "{sourcePrefix}.Issue2158.{guid}" (a unique
        /// suffix, so the app's exact-name AddSource registrations in other test hosts never listen to it). A name in
        /// "Azure." is put behind "Lib.", because the Azure Monitor distro listens to "Azure.*" (issue #4631); the code under
        /// test tells our own sources ("Sprk.", "Spaarke.") from all others, so the rule that applies is the same.</summary>
        public SamplerHarness(double requestRatio, double backgroundRatio, string sourcePrefix = "Lib")
        {
            var prefix = sourcePrefix.StartsWith("Azure.", StringComparison.Ordinal) ? $"Lib.{sourcePrefix}" : sourcePrefix;
            Source = new ActivitySource($"{prefix}.Issue2158.{Guid.NewGuid():N}");
            _ownedProvider = Sdk.CreateTracerProviderBuilder()
                .AddSource(Source.Name)
                .SetSampler(new RequestFirstSampler(requestRatio, backgroundRatio))
                .AddProcessor(new RequestFirstOwnSourceProcessor(requestRatio, backgroundRatio))
                .AddProcessor(new EndedProcessor(Ended))
                .Build();
        }

        public SamplerHarness(ActivitySource source)
        {
            Source = source;
        }

        public ActivitySource Source { get; }

        public ConcurrentQueue<Activity> Ended { get; } = new();

        public Activity? StartRoot(ActivityKind kind)
        {
            Activity.Current = null;
            return Source.StartActivity($"root-{kind}", kind);
        }

        public void Dispose()
        {
            _ownedProvider?.Dispose();
            Source.Dispose();
        }
    }

    private sealed class EndedProcessor(ConcurrentQueue<Activity> ended) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => ended.Enqueue(data);
    }

    /// <summary>The real Program host with the Azure Monitor distro wired (a connection string to an unroutable
    /// endpoint) and the distro's own sampler configured, through OTEL_TRACES_SAMPLER, to keep nothing.</summary>
    private sealed class SamplingHostFactory(Dictionary<string, string?> sampling) : CustomWebAppFactory
    {
        private readonly string _sourceName = $"Issue2158.Host.{Guid.NewGuid():N}";
        private readonly string _ownSourceName = $"Sprk.Bff.Api.Issue2158.Host.{Guid.NewGuid():N}";

        public ConcurrentQueue<string> Logs { get; } = new();

        /// <summary>A library-like source (not Sprk.*) the host's provider listens to.</summary>
        public SamplerHarness ResolveTracing() => Resolve(_sourceName);

        /// <summary>One of "our own" Sprk.* sources the host's provider listens to.</summary>
        public SamplerHarness ResolveOwnSourceTracing() => Resolve(_ownSourceName);

        private SamplerHarness Resolve(string sourceName)
        {
            // Building the provider runs every ConfigureOpenTelemetryTracerProvider callback in registration order.
            _ = Services.GetRequiredService<TracerProvider>();
            return new SamplerHarness(new ActivitySource(sourceName));
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(config =>
            {
                var settings = new Dictionary<string, string?>(sampling)
                {
                    ["APPLICATIONINSIGHTS_CONNECTION_STRING"] =
                        "InstrumentationKey=00000000-0000-0000-0000-000000002158;IngestionEndpoint=https://127.0.0.1:9/",
                    ["AzureMonitor:EnableLiveMetrics"] = "false",
                    ["AzureMonitor:DisableOfflineStorage"] = "true",
                    ["OTEL_TRACES_SAMPLER"] = "microsoft.fixed_percentage",
                    ["OTEL_TRACES_SAMPLER_ARG"] = "0.0",
                };
                config.AddInMemoryCollection(settings);
            });
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureLogging(logging => logging.AddProvider(new CapturingLoggerProvider(Logs)));
            builder.ConfigureTestServices(services =>
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddSource(_sourceName, _ownSourceName)));
        }
    }

    private sealed class CapturingLoggerProvider(ConcurrentQueue<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(sink);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => sink.Enqueue(formatter(state, exception));
        }
    }
}
