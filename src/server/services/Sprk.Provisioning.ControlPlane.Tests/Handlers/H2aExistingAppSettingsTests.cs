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

using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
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
        failure.Diagnostic.Should().Contain("Nothing has been deployed").And.Contain(throws ? "TimeoutException" : "HTTP 403").And.NotContain("ARM timed out");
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

        settings.ReadRequests.Should().ContainSingle().Which.MissingAppIsAnswer.Should().BeTrue();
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

    [Fact]
    public async Task DirectSettings_OnStagingOnly_StopTheRun_BeforeAnythingIsDeployed()
    {
        var settings = FakeAppServiceSettings.Configured();
        settings.Slots[Production].Remove(UnitSetting);
        settings.Slots[Production].Remove(TeamSetting);
        var runner = new RedeployingRunner(settings);

        var failure = (await Handler(new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-staging"), runner, settings)
            .HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>().Subject;

        (failure.RejectionCode, failure.Class).Should().Be((BicepDeployRejectionCodes.DirectMessageSettingsInconsistent, FailureClass.QuarantineRequired));
        failure.Diagnostic.Should().Contain("set on the staging slot and not on the production slot");
        (runner.CallCount, settings.Merges.Count).Should().Be((0, 0));
    }

    [Fact]
    public async Task Names_AreComparedCaseInsensitively_LikeTheTemplatesJoin()
    {
        var settings = FakeAppServiceSettings.Configured();
        foreach (var slot in settings.Slots.Values)
        {
            foreach (var name in new[] { UnitSetting, TeamSetting })
            {
                slot.Remove(name, out var value);
                slot[name.ToLowerInvariant()] = value!;
            }
        }
        settings.Slots[Staging].Remove(TeamSetting.ToLowerInvariant());
        settings.Slots[Staging].Remove(UnitSetting.ToLowerInvariant());
        settings.Slots[Production]["openai_endpoint"] = "https://earlier.example/";
        var repo = new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-case");

        (await Handler(repo, new RedeployingRunner(settings), settings).HandleAsync(BuildEnvelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();

        repo.LastWrittenRun!.InterStepState.AppSettingNamesChangedByTemplate.Should().Equal("openai_endpoint");
        settings.Slots[Staging].Should().ContainKeys(UnitSetting, TeamSetting);
        settings.Slots[Production].Keys.Where(k => k.StartsWith("directmessage__", StringComparison.OrdinalIgnoreCase))
            .Should().HaveCount(2, "a name in another casing is the same setting, never written twice");
    }

    // ---------- an App Service that is not there; a setting that carries a key ----------

    [Theory]
    [InlineData("provisionedOn")]
    [InlineData("upgradeOfProvisionedOn")]
    public async Task ExistingSettings_AnUpgradeWhoseAppServiceIsNotFound_StopsBeforeAnythingIsDeployed(string marker)
    {
        var settings = FakeAppServiceSettings.NoApp();
        var runner = new RedeployingRunner(settings);
        var run = BuildRun();
        run.Parameters.NonSecret[marker] = "2026-08-01T00:00:00Z";
        var repo = new FakeRepository(run, etag: "etag-404");

        var failure = (await Handler(repo, runner, settings).HandleAsync(BuildEnvelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Failure>().Subject;

        (failure.RejectionCode, failure.Class).Should().Be((BicepDeployRejectionCodes.AppServiceNotFoundOnUpgrade, FailureClass.Resumable));
        runner.CallCount.Should().Be(0);
        repo.LastWrittenRun!.InterStepState.ProductionAppSettingNames.Should().BeNull("nothing was read, so nothing is recorded");
    }

    [Fact]
    public async Task ASettingThatCarriesAKey_StopsBeforeAnythingIsSavedOrDeployed_AndTheRemedyItNamesPasses()
    {
        var named = StampKeySettingCatalog.SettingNames[0];
        var settings = ExistingApp(new()
        {
            ["Some__Setting"] = "x",
            [named] = "zq7",
            ["By__Its__Value"] = "Endpoint=x;SharedAccessKey=zq8",
            [StampKeySettingCatalog.SettingNames[1]] = "",
        });
        settings.Slots[Staging][named] = "zq7";
        var runner = new RedeployingRunner(settings);
        var repo = new FakeRepository(BuildRun(includeProvisionedOn: true), etag: "etag-key");

        var failure = (await Handler(repo, runner, settings).HandleAsync(BuildEnvelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Failure>().Subject;

        (failure.RejectionCode, failure.Class).Should().Be((BicepDeployRejectionCodes.KeySettingsPresent, FailureClass.Resumable));
        failure.Diagnostic.Should().Contain(named).And.Contain("By__Its__Value").And.Contain("the production and the staging slot, then resume")
            .And.NotContain(StampKeySettingCatalog.SettingNames[1], "a blank one carries no key").And.NotContain("zq7").And.NotContain("zq8");
        runner.CallCount.Should().Be(0);
        var stored = repo.LastWrittenRun!;
        stored.InterStepState.ProductionAppSettingNames.Should().BeNull("the first read is taken once they are gone");

        foreach (var slot in settings.Slots.Values)
        {
            slot.Remove(named);
            slot.Remove("By__Its__Value");
        }
        var again = new FakeRepository(stored, etag: "etag-key-2");
        (await Handler(again, runner, settings).HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();
        var recorded = again.LastWrittenRun!.InterStepState.ProductionAppSettingNames;
        recorded.Should().Contain("Some__Setting").And.NotContain(named);
        KeptAppSettings.Missing(recorded, settings.Slots[Production].Keys).Should().BeEmpty("H13's comparison passes too");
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

    /// <summary>What ARM may answer: it repeats a value of three characters, and one with the characters JSON writers escape differently.</summary>
    private const string ArmBodyWithValues =
        """{"error":{"code":"InvalidTemplateDeployment","message":"Some__Name = zq7, Some__Other = say \"hi\" + <b> & 'c' > d are refused.","details":[{"code":"BadRequest","message":"zq7 say \"hi\" + <b> & 'c' > d"}]}}""";

    [Theory]
    [InlineData("succeeds")]
    [InlineData("deploy refused by ARM")]
    [InlineData("deploy throws")]
    [InlineData("what-if refused by ARM")]
    [InlineData("the read throws")]
    [InlineData("the slot write throws")]
    public async Task ExistingSettings_NoValueAndNoArmTextReachesALog_TheRun_OrAnError(string outcome)
    {
        var settings = FakeAppServiceSettings.Configured();
        settings.Slots[Staging].Clear();
        settings.Slots[Production]["Some__Name"] = "zq7";
        settings.Slots[Production]["Some__Other"] = "say \"hi\" + <b> & 'c' > d";
        var http = ArmSdkTestFakes.NewHandler(request => request.RequestUri!.AbsolutePath.Contains("/deployments/", StringComparison.OrdinalIgnoreCase)
            ? ArmSdkTestFakes.JsonResponse(HttpStatusCode.BadRequest, ArmBodyWithValues)
            : ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, ArmSdkTestFakes.ResourceGroupBody("22222222-3333-4444-5555-666666666666", "rg-spaarke-acme-prod")));
        var identity = Options.Create(new ControlPlaneIdentityOptions { PrincipalObjectId = "00000000-0000-0000-0000-0000000000aa" });
        var armLog = new TextLogger<ArmDeploymentRunner>();
        var logger = new TextLogger<H2aBicepInfraDeployHandler>();
        var fault = new Azure.RequestFailedException(400, ArmBodyWithValues, "InvalidTemplateDeployment", new InvalidOperationException(ArmBodyWithValues));
        var runner = new RedeployingRunner(settings);
        runner.AfterRedeploy = outcome switch
        {
            "deploy refused by ARM" => () => new ArmDeploymentRunner(ArmSdkTestFakes.NewArmClient(http), ArmSdkTestFakes.NewBlobContainerClient(http),
                Options.Create(new BicepInfraDeployOptions()), identity, armLog).DeployAsync(runner.LastRequest!, CancellationToken.None).GetAwaiter().GetResult(),
            "deploy throws" => () => throw fault,
            _ => null,
        };
        settings.ReadThrows = outcome == "the read throws" ? fault : null;
        settings.Throws = outcome == "the slot write throws" ? fault : null;
        var run = BuildRun(includeProvisionedOn: true);
        run.Parameters.NonSecret[H2aBicepInfraDeployHandler.SubscriptionIdParameterKey] = "22222222-3333-4444-5555-666666666666";   // ARM's own client accepts only a GUID
        var repo = new FakeRepository(run, etag: "etag-values");

        var result = await Handler(repo, runner, settings, logger, outcome == "what-if refused by ARM"
                ? new ArmWhatIfDriftDetector(ArmSdkTestFakes.NewArmClient(http), identity, Microsoft.Extensions.Logging.Abstractions.NullLogger<ArmWhatIfDriftDetector>.Instance)
                : null)
            .HandleAsync(BuildEnvelope(), CancellationToken.None);

        var texts = logger.Texts.Concat(armLog.Texts).Append(repo.LastWrittenRun!.ErrorDetail ?? "")
            .Append(JsonSerializer.Serialize(repo.LastWrittenRun)).ToList();
        if (result is HandlerResult.Failure failure)
        {
            failure.Diagnostic.Should().Contain("HTTP 400, InvalidTemplateDeployment");
            repo.LastWrittenRun!.ErrorDetail.Should().Contain("HTTP 400, InvalidTemplateDeployment");
            texts.Add(failure.Diagnostic);
        }
        result.GetType().Should().Be(outcome == "succeeds" ? typeof(HandlerResult.Success) : typeof(HandlerResult.Failure));
        logger.Texts.Should().NotBeEmpty();
        foreach (var never in new[] { "zq7", "hi\\\"", "\"hi", "<b>", "are refused", "Spaarke Direct Message Owners" })
        {
            texts.Should().NotContain(t => t.Contains(never, StringComparison.Ordinal), never);
        }
        runner.LastRequest?.ToString().Should().NotContain("zq7");
    }

    // ---------- helpers ----------

    /// <summary>An App Service in use: these settings on production, none on staging.</summary>
    private static FakeAppServiceSettings ExistingApp(Dictionary<string, string> production)
    {
        var settings = FakeAppServiceSettings.NoApp();
        settings.Slots[Production] = production;
        settings.Slots[Staging] = [];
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
                foreach (var other in site.Keys.Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    site.Remove(other); // union compares names case-insensitively
                }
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
