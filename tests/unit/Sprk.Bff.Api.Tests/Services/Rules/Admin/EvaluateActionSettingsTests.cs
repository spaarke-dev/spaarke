using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Admin.SettingsTestData;

namespace Sprk.Bff.Api.Tests.Services.Rules.Admin;

/// <summary>spaarke-rules-engine-r1 task 418: the evaluation job runs under the settings in force and the executor gets their gates (401 / 402 hand-offs).</summary>
public class EvaluateActionSettingsTests
{
    private static (IServiceProvider Provider, Func<GateSettings?> Gates) Provider(EvaluationRig rig, RuleSetFake settingsRows)
    {
        GateSettings? captured = null;
        var provider = new ServiceCollection()
            .AddSingleton(rig.Rows.Service)
            .AddSingleton(rig.Recorder)
            .AddSingleton(rig.Store.Store)
            .AddSingleton(rig.Facts)
            .AddScoped(_ => new DocketingRunSettingsLoader(new DocketingSettingsStore(settingsRows.Service)))
            .AddScoped(sp => sp.GetRequiredService<DocketingRunSettingsLoader>().Gates)
            .AddScoped<IPlanExecutor>(sp =>
            {
                captured = sp.GetRequiredService<GateSettings>();
                return rig.Executor;
            })
            .BuildServiceProvider();
        return (provider, () => captured);
    }

    private static RuleSetFake SettingsInForce()
    {
        var rows = new RuleSetFake();
        rows.Add(Version(1, Text(Defaults()), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        rows.Add(Version(2, With(s => s["gateOverrides"] = new JsonArray(new JsonObject { ["ruleKey"] = "US-PAT-OA-NONFINAL", ["gate"] = "Manual" })),
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
        rows.Add(Policy(VersionId(2)));
        return rows;
    }

    [Fact]
    public async Task A_run_records_the_settings_version_in_force_and_the_executor_gets_its_gates()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        found.Should().NotBeNull();
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture), null, null, null);
        var (provider, gates) = Provider(rig, SettingsInForce());

        var outcome = await rig.Handler(provider).ProcessAsync(EvaluationRig.Job(payload), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var version = VersionId(2).ToString("D");
        rig.StoredState(EvaluationRig.RunId(payload)).SettingsVersion.Should().Be(version);
        rig.Executor.Requests.Should().ContainSingle().Which.SettingsVersion.Should().Be(version);
        gates()!.ByRuleKey.Should().Equal(new Dictionary<string, ContentGate> { ["US-PAT-OA-NONFINAL"] = ContentGate.Manual });
    }

    [Fact]
    public async Task Settings_that_cannot_be_used_stop_the_run_before_evaluation_and_it_is_retried()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, "ZZ.NO.SUCH.TRIGGER", new DateTime(2026, 12, 1));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf("patent-us-continuation"), null, null, null);
        var rows = SettingsInForce();
        rows.Add(Policy(VersionId(2), id: Guid.NewGuid())); // a second DK-SETTINGS: fail closed
        var (provider, _) = Provider(rig, rows);

        var outcome = await rig.Handler(provider).ProcessAsync(EvaluationRig.Job(payload), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().Be(EvaluateActionJobHandler.SettingsUnavailableCode);
        state.SettingsVersion.Should().BeNull();
        state.PlanHash.Should().BeNull();
        rig.Executor.Requests.Should().BeEmpty();
    }
}
