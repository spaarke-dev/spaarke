// -----------------------------------------------------------------------------
// H2aExistingAppSettingsTests.cs
//
// An upgrade keeps the existing app settings (#4645). The deploy replaces production's whole set, so H2a reads everything it
// holds, sends it along, and compares names with the run's first read. The runner here does what customer.bicep does on the
// site: the settings it is given joined to the template's own, which win. ArmTemplateInspectorTests pins that expression in the
// compiled template.
//
// Part of H2aBicepInfraDeployHandlerTests: the same run, probes and helpers.
// -----------------------------------------------------------------------------

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;
using Sprk.Provisioning.ControlPlane.Models;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed partial class H2aBicepInfraDeployHandlerTests
{
    private const string UnitSetting = "DirectMessage__BusinessUnitName";
    private const string TeamSetting = "DirectMessage__OwnerTeamName";
    private const string Production = "production";
    private const string Staging = "staging";

    [Fact]
    public async Task ExistingSettings_AllGoThroughTheRedeploy_TheTemplatesOwnNamesWin_AndTheNamesItChangedAreListed()
    {
        var settings = ExistingApp(new()
        {
            ["Not__Known__To__Anyone"] = "set by hand",
            ["Some__Switch"] = "false",
            ["Blank__Setting"] = "",
            ["OPENAI_ENDPOINT"] = "https://earlier.example/",
            ["Customer__Id"] = "acme",
        });
        var runner = new RedeployingRunner(settings);
        var repo = new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-keep");

        (await Handler(repo, runner, settings).HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.Slots[Production].Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["Not__Known__To__Anyone"] = "set by hand",
            ["Some__Switch"] = "false",
            ["Blank__Setting"] = "",
            ["OPENAI_ENDPOINT"] = RedeployingRunner.Template["OPENAI_ENDPOINT"],
            ["Customer__Id"] = "acme",
            ["Redis__Enabled"] = "true",
        });
        var state = repo.LastWrittenRun!.InterStepState;
        state.ProductionAppSettingNames.Should().Equal("Blank__Setting", "Customer__Id", "Not__Known__To__Anyone", "OPENAI_ENDPOINT", "Some__Switch");
        state.AppSettingNamesChangedByTemplate.Should().Equal("OPENAI_ENDPOINT");
        settings.Merges.Should().BeEmpty("the redeploy itself keeps them; nothing is written afterwards");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingSettings_ThatCannotBeRead_StopH2aBeforeAnythingIsDeployed(bool throws)
    {
        var settings = ExistingApp(new() { ["Some__Setting"] = "x" });
        settings.ReadFailure = throws ? null : "HTTP 403";
        settings.ReadThrows = throws ? new TimeoutException("ARM timed out") : null;
        var runner = new RedeployingRunner(settings);
        var drift = new FakeUpgradeDriftDetector();
        var repo = new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-unread");

        var failure = (await Handler(repo, runner, settings, drift: drift).HandleAsync(BuildEnvelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Failure>().Subject;

        (failure.RejectionCode, failure.Class).Should().Be((BicepDeployRejectionCodes.AppSettingsUnreadable, FailureClass.Resumable));
        failure.Diagnostic.Should().Contain("Nothing has been deployed").And.Contain(throws ? "ARM timed out" : "HTTP 403");
        (runner.CallCount, drift.CallCount).Should().Be((0, 0));
        repo.LastWrittenRun!.InterStepState.ProductionAppSettingNames.Should().BeNull("a failed read is not an empty one");
    }

    [Fact]
    public async Task ExistingSettings_NoAppServiceYet_NothingIsSent_AndAnEmptyFirstReadIsRecorded()
    {
        var settings = FakeAppServiceSettings.NoApp();
        var runner = new RedeployingRunner(settings);
        var repo = new FakeRepository(BuildRun(), etag: "etag-new");

        (await Handler(repo, runner, settings).HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.ReadRequests.Should().ContainSingle().Which.MissingAppIsEmpty.Should().BeTrue();
        runner.LastRequest!.ExistingAppSettings.Should().BeEmpty();
        repo.LastWrittenRun!.InterStepState.ProductionAppSettingNames.Should().NotBeNull().And.BeEmpty();
        settings.Slots[Production].Should().NotContainKeys(UnitSetting, TeamSetting);
        settings.Merges.Should().BeEmpty("H9 is the only step that writes the Direct message settings first");
    }

    [Theory]
    [InlineData("the template has no parameter")]
    [InlineData("the parameter is not secure")]
    public async Task ExistingSettings_ATemplateThatCannotKeepThem_IsNotDeployed(string template)
    {
        var settings = ExistingApp(new() { ["Some__Setting"] = "x" });
        var json = TemplateDeclaring(ArmDeploymentRunner.RequiredOutputNames);
        var runner = new RedeployingRunner(settings)
        {
            ArmTemplate = TestTemplate with
            {
                Json = template == "the parameter is not secure"
                    ? json.Replace("secureObject", "object", StringComparison.Ordinal)
                    : json.Replace("existingAppSettings", "somethingElse", StringComparison.Ordinal),
            },
        };

        var failure = (await Handler(new FakeRepository(BuildRun(), etag: "etag-old"), runner, settings)
            .HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>().Subject;

        (failure.RejectionCode, failure.Class).Should().Be((BicepDeployRejectionCodes.TemplateParametersMissing, FailureClass.Resumable));
        runner.CallCount.Should().Be(0);
    }

    // ---------- the two Direct message settings: both, neither, or stop ----------

    [Fact]
    public async Task DirectSettings_BothSet_AreStillThereOnBothSlots_WhenTheRunStopsBetweenH2aAndH9()
    {
        var settings = FakeAppServiceSettings.Configured();
        var before = settings.Slots[Production].Where(s => s.Key is UnitSetting or TeamSetting).ToList();
        settings.Slots[Staging].Remove(UnitSetting);
        settings.Slots[Staging].Remove(TeamSetting);
        var runner = new RedeployingRunner(settings);

        (await Handler(new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-pair"), runner, settings)
            .HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        // H2a is done and nothing after it has run.
        settings.Slots[Production].Should().Contain(before);
        settings.Slots[Staging].Should().Contain(before, "a swap brings no other state");
        settings.Slots[Staging]["Existing__Setting"].Should().Be("kept");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task DirectSettings_NeitherSet_BlankCountsAsAbsent_H2aWritesNeither(string? value)
    {
        var settings = new FakeAppServiceSettings();
        foreach (var slot in value is null ? [] : settings.Slots.Values.ToArray())
        {
            (slot[UnitSetting], slot[TeamSetting]) = (value!, value!);
        }
        var runner = new RedeployingRunner(settings);

        (await Handler(new FakeRepository(BuildRun(), etag: "etag-none"), runner, settings)
            .HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.Merges.Should().BeEmpty();
        settings.Slots[Production].GetValueOrDefault(UnitSetting).Should().Be(value);
        settings.Slots[Production].GetValueOrDefault(TeamSetting).Should().Be(value);
    }

    [Theory]
    [InlineData(UnitSetting, Production, null)]
    [InlineData(TeamSetting, Production, null)]
    [InlineData(TeamSetting, Production, "")]
    [InlineData(UnitSetting, Staging, null)]
    [InlineData(TeamSetting, Staging, "Another team entirely")]
    public async Task DirectSettings_ExactlyOneSet_OrSlotsThatDiffer_StopTheRun_BeforeAnythingIsDeployed(string name, string slot, string? value)
    {
        var settings = FakeAppServiceSettings.Configured();
        settings.Slots[slot].Remove(name);
        if (value is not null)
        {
            settings.Slots[slot][name] = value;
        }
        var held = settings.Slots.SelectMany(s => s.Value).Where(s => s.Key is UnitSetting or TeamSetting && s.Value.Length > 0).Select(s => s.Value).ToList();
        var runner = new RedeployingRunner(settings);
        var repo = new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-one");

        var failure = (await Handler(repo, runner, settings).HandleAsync(BuildEnvelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Failure>().Subject;

        (failure.RejectionCode, failure.Class).Should().Be((BicepDeployRejectionCodes.DirectMessageSettingsInconsistent, FailureClass.QuarantineRequired));
        failure.Diagnostic.Should().Contain(name).And.Contain(slot);
        held.Should().NotBeEmpty().And.OnlyContain(v => !failure.Diagnostic.Contains(v));
        runner.CallCount.Should().Be(0);
        settings.Merges.Should().BeEmpty();
    }

    // ---------- H2a again, after a stop halfway ----------

    [Theory]
    [InlineData("the deploy failed", false)]
    [InlineData("the deploy failed", true)]
    [InlineData("the Worker stopped after the redeploy", false)]
    [InlineData("the Worker stopped after the redeploy", true)]
    [InlineData("the read after the redeploy failed", false)]
    public async Task ExistingSettings_H2aAgainAfterAStop_ComparesWithTheRunsFirstRead_AndListsWhatIsGone(string stopped, bool lost)
    {
        var settings = ExistingApp(new() { ["Some__Setting"] = "value one", ["Other__Setting"] = "value two" });
        using var worker = new CancellationTokenSource();
        var runner = new RedeployingRunner(settings) { Loses = lost ? "Other__Setting" : null };
        BicepDeployOutcome? StopWorker()
        {
            worker.Cancel();
            throw new OperationCanceledException(worker.Token);
        }
        BicepDeployOutcome? RefuseReads()
        {
            settings.ReadFailure = "HTTP 503";
            return null;
        }
        runner.AfterRedeploy = stopped switch
        {
            "the deploy failed" => () => new BicepDeployOutcome.Failure("a later resource was refused"),
            "the Worker stopped after the redeploy" => StopWorker,
            _ => RefuseReads,
        };
        var repo = new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-again");

        var first = () => Handler(repo, runner, settings).HandleAsync(BuildEnvelope(), worker.Token);
        if (stopped.StartsWith("the Worker", StringComparison.Ordinal))
        {
            await first.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            (await first()).Should().BeOfType<HandlerResult.Failure>();
        }

        // What Cosmos holds, read again by the next delivery. Meanwhile a setting was added; the first list is not replaced.
        var stored = JsonSerializer.Deserialize<ProvisioningRun>(JsonSerializer.Serialize(repo.LastWrittenRun))!;
        stored.InterStepState.ProductionAppSettingNames.Should().Equal("Other__Setting", "Some__Setting");
        settings.ReadFailure = null;
        settings.Slots[Production]["Added__Later"] = "x";
        (runner.Loses, runner.AfterRedeploy) = (null, null);
        var again = new FakeRepository(stored, etag: "etag-again-2");
        var deploysBefore = runner.CallCount;

        var result = await Handler(again, runner, settings).HandleAsync(BuildEnvelope(), CancellationToken.None);

        again.LastWrittenRun!.InterStepState.ProductionAppSettingNames.Should().Equal("Other__Setting", "Some__Setting");
        if (!lost)
        {
            result.Should().BeOfType<HandlerResult.Success>();
            settings.Slots[Production]["Other__Setting"].Should().Be("value two");
            return;
        }
        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        (failure.RejectionCode, failure.Class).Should().Be((BicepDeployRejectionCodes.AppSettingsMissing, FailureClass.QuarantineRequired));
        failure.Diagnostic.Should().Contain("Other__Setting").And.NotContain("Some__Setting").And.NotContain("value two");
        runner.CallCount.Should().Be(deploysBefore, "nothing is deployed over an app that lost a setting");
    }

    [Fact]
    public async Task ExistingSettings_ASettingTheRedeployLoses_StopsTheRunAtOnce()
    {
        var settings = ExistingApp(new() { ["Some__Setting"] = "x", ["Other__Setting"] = "y" });
        var runner = new RedeployingRunner(settings) { Loses = "Other__Setting" };

        var failure = (await Handler(new FakeRepository(BuildRun(), etag: "etag-lost"), runner, settings)
            .HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>().Subject;

        failure.RejectionCode.Should().Be(BicepDeployRejectionCodes.AppSettingsMissing);
        failure.Diagnostic.Should().Contain("Other__Setting").And.NotContain("Some__Setting");
    }

    // ---------- values ----------

    [Theory]
    [InlineData("succeeds")]
    [InlineData("deploy fails")]
    [InlineData("deploy throws")]
    [InlineData("what-if throws")]
    public async Task ExistingSettings_NoValueReachesALog_TheRun_OrAnError(string outcome)
    {
        const string value = "a-setting-value-never-shown";
        var settings = FakeAppServiceSettings.Configured();
        settings.Slots[Production]["Some__Name"] = value;
        settings.Slots[Production]["OPENAI_ENDPOINT"] = value + "-2";
        var values = settings.Slots[Production].Values.Where(v => v != "kept").Distinct().ToList();
        var runner = new RedeployingRunner(settings);
        var arm = $"ARM says Some__Name = {string.Join(" and ", values)}";
        runner.AfterRedeploy = outcome switch
        {
            "deploy fails" => () => new BicepDeployOutcome.Failure(arm),
            "deploy throws" => () => throw new Azure.RequestFailedException(400, arm),
            _ => null,
        };
        var logger = new TextLogger<H2aBicepInfraDeployHandler>();
        var repo = new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-values");

        var result = await Handler(repo, runner, settings, logger,
            outcome == "what-if throws" ? new ThrowingDriftDetector(new InvalidOperationException(arm)) : null)
            .HandleAsync(BuildEnvelope(), CancellationToken.None);

        var texts = logger.Texts.Append(JsonSerializer.Serialize(repo.LastWrittenRun)).ToList();
        if (result is HandlerResult.Failure failure)
        {
            failure.Diagnostic.Should().Contain("ARM says Some__Name");
            texts.Add(failure.Diagnostic);
        }
        result.GetType().Should().Be(outcome == "succeeds" ? typeof(HandlerResult.Success) : typeof(HandlerResult.Failure));
        logger.Texts.Should().NotBeEmpty();
        foreach (var never in values)
        {
            texts.Should().NotContain(t => t.Contains(never, StringComparison.Ordinal), never);
        }
        runner.LastRequest?.ToString().Should().NotContain(value);
    }

    // ---------- helpers ----------

    /// <summary>An App Service in use: these settings on production, none on staging.</summary>
    private static FakeAppServiceSettings ExistingApp(Dictionary<string, string> production)
    {
        var settings = FakeAppServiceSettings.NoApp();
        settings.Slots[Production] = production;
        return settings;
    }

    private static H2aBicepInfraDeployHandler Handler(FakeRepository repo, RedeployingRunner runner, FakeAppServiceSettings settings,
        ILogger<H2aBicepInfraDeployHandler>? logger = null, IUpgradeDriftDetector? drift = null)
        => BuildHandler(repo, runner, FakeArmKeyVaultRefProbe.Match(), drift ?? new FakeUpgradeDriftDetector(), RealInspector(),
            settings: settings, logger: logger);

    /// <summary>A deploy that does to production's app settings what customer.bicep does.</summary>
    private sealed class RedeployingRunner(FakeAppServiceSettings settings) : IBicepDeployRunner
    {
        public static readonly IReadOnlyDictionary<string, string> Template = new Dictionary<string, string>
        {
            ["Customer__Id"] = "acme",
            ["OPENAI_ENDPOINT"] = "https://sprk-acme-openai.openai.azure.com/",
            ["Redis__Enabled"] = "true",
        };

        public int CallCount { get; private set; }
        public BicepDeployRequest? LastRequest { get; private set; }
        public ResolvedArmTemplate ArmTemplate { get; init; } = TestTemplate;

        /// <summary>A setting the site does not keep.</summary>
        public string? Loses { get; set; }

        /// <summary>What happens once the site is redeployed; null (or a null result) = the deploy succeeds.</summary>
        public Func<BicepDeployOutcome?>? AfterRedeploy { get; set; }

        public Task<ResolvedArmTemplate> ResolveTemplateAsync(
            Sprk.Provisioning.ControlPlane.Core.Models.TenancyModel tenancyModel, CancellationToken ct) => Task.FromResult(ArmTemplate);

        public Task<BicepDeployOutcome> DeployAsync(BicepDeployRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequest = request;
            var site = new Dictionary<string, string>(request.ExistingAppSettings ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            foreach (var (name, value) in Template)
            {
                site[name] = value;
            }
            if (Loses is not null)
            {
                site.Remove(Loses);
            }
            settings.Slots[Production] = site;
            return Task.FromResult(AfterRedeploy?.Invoke() ?? new BicepDeployOutcome.Success(BuildOutputs()));
        }
    }

    private sealed class ThrowingDriftDetector(Exception fault) : IUpgradeDriftDetector
    {
        public Task<UpgradeDriftDetectionResult> DetectDriftAsync(BicepDeployRequest request, CancellationToken ct) => throw fault;
    }
}

/// <summary>Everything a sink would write: the formatted message and the whole exception.</summary>
internal sealed class TextLogger<T> : ILogger<T>
{
    public List<string> Texts { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Texts.Add($"{formatter(state, exception)} {exception}");
}
