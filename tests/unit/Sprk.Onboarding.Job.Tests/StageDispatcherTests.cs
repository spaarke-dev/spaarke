using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job;
using Sprk.Onboarding.Job.Stages;
using Xunit;

namespace Sprk.Onboarding.Job.Tests;

/// <summary>Argument parsing, stage dispatch and the exit-code contract (task 017).</summary>
public class StageDispatcherTests
{
    private const string Batch = "11111111-1111-1111-1111-111111111111";

    // ---- JobArguments ----

    [Fact]
    public void Parse_StageAndBatch_ReturnsInvocation()
    {
        JobArguments.TryParse(["--stage", "noop", "--batch", Batch], out var inv, out var error).Should().BeTrue(error);

        inv!.Stage.Should().Be("noop");
        inv.BatchId.Should().Be(Guid.Parse(Batch));
        inv.CorrelationId.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Parse_NoopWithoutBatch_UsesEmptyGuid_AndGeneratesCorrelationId()
    {
        JobArguments.TryParse(["--stage", "noop"], out var first, out _).Should().BeTrue();
        JobArguments.TryParse(["--stage", "noop"], out var second, out _).Should().BeTrue();

        first!.BatchId.Should().Be(Guid.Empty);
        first.CorrelationId.Should().NotBe(second!.CorrelationId);
    }

    [Fact]
    public void Parse_EqualsForm_AndSuppliedCorrelationId()
    {
        JobArguments.TryParse(["--stage=noop", "--correlation-id=run_42.a-b"], out var inv, out var error).Should().BeTrue(error);

        inv!.CorrelationId.Should().Be("run_42.a-b");
    }

    [Theory]
    [InlineData(new string[0], "--stage is required")]
    [InlineData(new[] { "--batch", Batch }, "--stage is required")]
    [InlineData(new[] { "--stage" }, "--stage requires a value")]
    [InlineData(new[] { "--stage", "--batch", Batch }, "--stage requires a value")]
    [InlineData(new[] { "--stage", "extract" }, "--batch is required")]
    [InlineData(new[] { "--stage", "noop", "--batch", "not-a-guid" }, "--batch must be a GUID")]
    [InlineData(new[] { "--stage", "Bad Stage!" }, "--stage must be")]
    [InlineData(new[] { "--stage", "noop", "--stage", "noop" }, "more than once")]
    [InlineData(new[] { "--stage", "noop", "--surprise", "x" }, "Unrecognised argument")]
    [InlineData(new[] { "--stage", "noop", "--correlation-id", "has space" }, "--correlation-id must be")]
    [InlineData(new[] { "--stage", "noop\n" }, "--stage must be")]
    [InlineData(new[] { "--stage", "noop", "--correlation-id", "run-1\n" }, "--correlation-id must be")]
    public void Parse_Invalid_ReturnsFalse_WithMessage(string[] args, string expectedFragment)
    {
        JobArguments.TryParse(args, out var inv, out var error).Should().BeFalse();

        inv.Should().BeNull();
        error.Should().Contain(expectedFragment);
    }

    [Fact]
    public void Parse_Error_NeverEchoesTheArgumentValue()
    {
        JobArguments.TryParse(["--stage", "noop", "--batch", "Acme-Corp-confidential"], out _, out var error);
        JobArguments.TryParse(["--stage", "noop", "--unknown-Acme-Corp"], out _, out var error2);

        error.Should().NotContain("Acme");
        error2.Should().NotContain("Acme");
    }

    // ---- StageDispatcher ----

    [Fact]
    public void Dispatcher_ResolvesStageByName_CaseInsensitively()
    {
        var stage = new RecordingStage("extract");
        using var provider = Provider(s => s.AddOnboardingStage<NoopStage>(StageNames.Noop).AddOnboardingStage("extract", _ => stage));
        var dispatcher = provider.GetRequiredService<StageDispatcher>();

        dispatcher.Contains("EXTRACT").Should().BeTrue();
        dispatcher.Resolve("EXTRACT").Should().BeSameAs(stage);
        dispatcher.Contains("load").Should().BeFalse();
        dispatcher.Names.Should().Equal("extract", "noop");
    }

    [Fact]
    public void Dispatcher_BuildsOnlyTheNamedStage_NeverTheOthers()
    {
        using var provider = Provider(s => AddBrokenStage(s.AddOnboardingStage<NoopStage>(StageNames.Noop)));

        // Construction and the name list must not build a stage whose dependency cannot be built.
        var dispatcher = provider.GetRequiredService<StageDispatcher>();
        dispatcher.Names.Should().Equal("needs-dv", "noop");
        dispatcher.Resolve("noop").Should().BeOfType<NoopStage>();

        var act = () => dispatcher.Resolve("needs-dv");
        act.Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void Dispatcher_Resolve_UnknownName_Throws()
    {
        using var provider = Provider(s => s.AddOnboardingStage<NoopStage>(StageNames.Noop));

        var act = () => provider.GetRequiredService<StageDispatcher>().Resolve("ghost");

        act.Should().Throw<KeyNotFoundException>().WithMessage("*'ghost'*");
    }

    [Fact]
    public void Dispatcher_DuplicateStageNames_ThrowsNamingTheDuplicate()
    {
        using var provider = Provider(s => s.AddOnboardingStage("map", _ => new RecordingStage("map")).AddOnboardingStage("map", _ => new RecordingStage("map")));

        var act = () => provider.GetRequiredService<StageDispatcher>();

        act.Should().Throw<InvalidOperationException>().WithMessage("*Duplicate*'map'*");
    }

    // ---- JobRunner: exit codes ----

    [Fact]
    public async Task Run_Noop_WithBatch_ExitsZero_AndLogsStartAndEndWithCorrelationId()
    {
        var logs = new LogCapture();

        var exit = await Run(["--stage", "noop", "--batch", Batch, "--correlation-id", "corr-1"], logs);

        exit.Should().Be(JobExitCodes.Success);
        logs.Messages.Should().Contain(m => m.Contains("Onboarding job starting") && m.Contains("corr-1") && m.Contains("Stage=noop"));
        logs.Messages.Should().Contain(m => m.Contains("Onboarding job finished") && m.Contains("corr-1") && m.Contains("ExitCode=0"));
    }

    [Fact]
    public async Task Run_Noop_WithoutBatch_ExitsZero()
    {
        (await Run(["--stage", "noop"], new LogCapture())).Should().Be(JobExitCodes.Success);
    }

    [Theory]
    [InlineData("")]
    [InlineData("--stage noop --batch zzz")]
    public async Task Run_UsageError_ExitsTwo_AndRunsNoStage(string commandLine)
    {
        var args = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var probe = new RecordingStage("probe");
        var stderr = new StringWriter();

        var exit = await Run(args, new LogCapture(), probe, stderr);

        exit.Should().Be(JobExitCodes.Usage);
        probe.Runs.Should().BeEmpty();
        stderr.ToString().Should().Contain("Usage:");
    }

    [Fact]
    public async Task Run_UnknownStage_ExitsTwo_NamingIt_AndRunsNoStage()
    {
        var probe = new RecordingStage("probe");
        var stderr = new StringWriter();

        var exit = await Run(["--stage", "ghost", "--batch", Batch], new LogCapture(), probe, stderr);

        exit.Should().Be(JobExitCodes.Usage);
        probe.Runs.Should().BeEmpty();
        stderr.ToString().Should().Contain("'ghost'");
    }

    [Fact]
    public async Task Run_DuplicateStageRegistrations_FailAtStart_NamingTheDuplicate_AndRunNoStage()
    {
        var logs = new LogCapture();
        var first = new RecordingStage("probe");
        var second = new RecordingStage("probe");

        var exit = await Run(["--stage", "probe", "--batch", Batch], logs, first, null, second, Configured);

        exit.Should().Be(JobExitCodes.Failure);
        first.Runs.Should().BeEmpty();
        second.Runs.Should().BeEmpty();
        logs.Messages.Should().Contain(m => m.Contains("Duplicate") && m.Contains("'probe'"));
    }

    [Fact]
    public async Task Run_NonNoopStage_WithValidConfiguration_RunsWithBatchId()
    {
        var probe = new RecordingStage("probe");

        var exit = await Run(["--stage", "probe", "--batch", Batch], new LogCapture(), probe, null, null, Configured);

        exit.Should().Be(JobExitCodes.Success);
        probe.Runs.Should().Equal(Guid.Parse(Batch));
    }

    [Fact]
    public async Task Run_MissingRequiredOptions_FailsAtStart_BeforeAnyStageRuns()
    {
        var logs = new LogCapture();
        var probe = new RecordingStage("probe");
        var unset = new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "", ["AZURE_CLIENT_ID"] = "" };

        var exit = await Run(["--stage", "probe", "--batch", Batch], logs, probe, null, null, unset);

        exit.Should().Be(JobExitCodes.Failure);
        probe.Runs.Should().BeEmpty();
        logs.Messages.Should().Contain(m => m.Contains("configuration is invalid") && m.Contains("Dataverse:ServiceUrl") && m.Contains("AZURE_CLIENT_ID"));
    }

    [Fact]
    public async Task Run_StageThrows_ExitsOne_AndLogsTypeButNotMessage()
    {
        var logs = new LogCapture();
        var failing = new RecordingStage("probe") { Throw = new InvalidOperationException("customer Acme Corp row 7") };

        var exit = await Run(["--stage", "probe", "--batch", Batch], logs, failing, null, null, Configured);

        exit.Should().Be(JobExitCodes.Failure);
        logs.Messages.Should().Contain(m => m.Contains("Onboarding job failed") && m.Contains("InvalidOperationException"));
        logs.Messages.Should().NotContain(m => m.Contains("Acme"));
    }

    [Fact]
    public async Task Run_StageRefuses_ExitsOne_AndLogsTheCode()
    {
        var logs = new LogCapture();
        var refusing = new RecordingStage("probe") { Throw = new StageRefusedException("SAMPLE_CODE") };

        var exit = await Run(["--stage", "probe", "--batch", Batch], logs, refusing, null, null, Configured);

        exit.Should().Be(JobExitCodes.Failure);
        logs.Messages.Should().Contain(m => m.Contains("Onboarding job refused") && m.Contains("Code=SAMPLE_CODE") && m.Contains("ExitCode=1"));
    }

    [Fact]
    public async Task Run_StageThatCannotBeBuilt_ExitsOne_LogsTypeAndCorrelationId_NotTheMessage()
    {
        var logs = new LogCapture();

        // The stage's dependency throws OptionsValidationException (the shape DataverseServiceClientImpl takes with no Dataverse URL).
        var exit = await Run(["--stage", "needs-dv", "--batch", Batch, "--correlation-id", "corr-7"], logs, null, null, null, Configured,
            services => AddBrokenStage(services));

        exit.Should().Be(JobExitCodes.Failure);
        logs.Messages.Should().Contain(m =>
            m.Contains("Stage could not be created") && m.Contains("OptionsValidationException") && m.Contains("corr-7") && m.Contains("Stage=needs-dv"));
        logs.Messages.Should().NotContain(m => m.Contains("Acme"));
    }

    [Fact]
    public async Task Run_Noop_WithNoConfiguration_AndAStageWithBrokenDependencies_StillExitsZero()
    {
        var logs = new LogCapture();

        var exit = await Run(["--stage", "noop"], logs, null, null, null, null,
            services => AddBrokenStage(services));

        exit.Should().Be(JobExitCodes.Success);
        logs.Messages.Should().Contain(m => m.Contains("Onboarding job finished") && m.Contains("Stage=noop"));
    }

    [Fact]
    public async Task Run_StageCancelled_ExitsOne()
    {
        var cancelled = new RecordingStage("probe") { Throw = new OperationCanceledException() };

        var exit = await Run(["--stage", "probe", "--batch", Batch], new LogCapture(), cancelled, null, null, Configured);

        exit.Should().Be(JobExitCodes.Failure);
    }

    // ---- helpers ----

    private static readonly Dictionary<string, string?> Configured = new()
    {
        ["Dataverse:ServiceUrl"] = "https://stamp.crm.example.invalid",
        ["AZURE_CLIENT_ID"] = "22222222-2222-2222-2222-222222222222",
        // Staging (task 019): required for every stage except noop.
        ["Staging:BlobEndpoint"] = "https://stamp.blob.core.windows.net",
        ["Staging:Container"] = "onboarding-staging",
    };

    /// <summary>Registers a stage whose dependency cannot be built (the shape of a stage that injects Dataverse with no configuration).</summary>
    private static IServiceCollection AddBrokenStage(IServiceCollection services)
    {
        services.AddSingleton<BrokenDependency>();
        return services.AddOnboardingStage<NeedsBrokenDependencyStage>("needs-dv");
    }

    private static ServiceProvider Provider(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        register(services);
        services.AddSingleton<StageDispatcher>();
        return services.BuildServiceProvider();
    }

    private static Task<int> Run(
        string[] args,
        LogCapture logs,
        RecordingStage? stage = null,
        TextWriter? stderr = null,
        RecordingStage? secondStage = null,
        Dictionary<string, string?>? configuration = null,
        Action<IServiceCollection>? register = null)
        => JobRunner.RunAsync(
            args,
            services =>
            {
                services.AddLogging(b => b.ClearProviders().AddProvider(logs));
                if (stage is not null) services.AddOnboardingStage(stage.Name, _ => stage);
                if (secondStage is not null) services.AddOnboardingStage(secondStage.Name, _ => secondStage);
                register?.Invoke(services);
            },
            configuration ?? new Dictionary<string, string?>(),
            stderr ?? new StringWriter());

    /// <summary>A dependency whose construction fails the way DataverseServiceClientImpl does with no Dataverse URL configured.</summary>
    private sealed class BrokenDependency
    {
        public BrokenDependency() =>
            throw new OptionsValidationException("OnboardingJobOptions", typeof(OnboardingJobOptions), ["Dataverse:ServiceUrl is required (customer Acme Corp)."]);
    }

    private sealed class NeedsBrokenDependencyStage(BrokenDependency dependency) : IOnboardingStage
    {
        public string Name => "needs-dv";
        public Task RunAsync(Guid batchId, CancellationToken ct) => Task.CompletedTask;
        public BrokenDependency Dependency { get; } = dependency;
    }

    private sealed class RecordingStage(string name) : IOnboardingStage
    {
        public string Name { get; } = name;
        public List<Guid> Runs { get; } = [];
        public Exception? Throw { get; init; }

        public Task RunAsync(Guid batchId, CancellationToken ct)
        {
            Runs.Add(batchId);
            return Throw is null ? Task.CompletedTask : Task.FromException(Throw);
        }
    }

    private sealed class LogCapture : ILoggerProvider, ILogger
    {
        private readonly List<string> _messages = [];
        public IReadOnlyList<string> Messages { get { lock (_messages) return _messages.ToList(); } }

        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_messages) _messages.Add(formatter(state, exception));
        }
    }
}
