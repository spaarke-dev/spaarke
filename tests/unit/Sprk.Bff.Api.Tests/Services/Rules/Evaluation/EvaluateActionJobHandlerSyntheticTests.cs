using FluentAssertions;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1, DEV vertical slice before IP task 061: a rules run over the synthetic IP portfolio says so. The run records
/// <c>FactSource = Synthetic</c> and carries the run-level diagnostic <c>rules.facts.synthetic</c> first, as a review item, so it is never a
/// plain Completed and nobody takes its output for real data. A run over the golden fixtures carries no such diagnostic.
/// </summary>
public class EvaluateActionJobHandlerSyntheticTests
{
    private const string Dev = "https://spaarkedev1.crm.dynamics.com";

    private static async Task<EvaluationRig> SyntheticRigAsync()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Facts = SyntheticPortfolioTests.Selector(SyntheticPortfolioTests.Portfolio(enabled: true, Dev, Dev));
        return rig;
    }

    [Fact]
    public async Task A_run_over_the_synthetic_portfolio_carries_rules_facts_synthetic_first_and_is_never_plain_Completed()
    {
        var rig = await SyntheticRigAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, "ASSET.FILING.RECORDED", new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, SyntheticPortfolioTests.Rights["SYNTHETIC-US-PAT-0001"]);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Completed);
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.FactSource.Should().Be(nameof(FactSource.Synthetic));
        state.Diagnostics.Should().NotBeNull();
        state.Diagnostics![0].Kind.Should().Be("rules.facts.synthetic");
        state.Diagnostics[0].Severity.Should().Be(RunDiagnosticSeverity.Review);
        state.Diagnostics[0].Kind.Length.Should().BeLessThanOrEqualTo(50);
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        rig.Executor.Requests.Should().ContainSingle("the synthetic US utility application plans at least one intent on its filing Action")
            .Which.Plan.Intents.Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_right_the_synthetic_portfolio_does_not_hold_is_unavailable_and_still_marked_synthetic()
    {
        var rig = await SyntheticRigAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, "ASSET.FILING.RECORDED", new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, Guid.Parse("5e7e71c0-0000-4000-8000-0000000009ff"));

        await rig.RunAsync(payload);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Diagnostics!.Select(d => d.Kind).Should().Equal("rules.facts.synthetic", RunDiagnostics.FactsUnavailableKind);
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
    }

    [Fact]
    public async Task A_run_over_the_golden_fixtures_carries_no_synthetic_diagnostic()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture));

        await rig.RunAsync(payload);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.FactSource.Should().Be(nameof(FactSource.Fixture));
        (state.Diagnostics ?? []).Select(d => d.Kind).Should().NotContain("rules.facts.synthetic");
    }

    [Fact]
    public async Task A_run_that_fails_after_reading_synthetic_facts_still_carries_rules_facts_synthetic()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Facts = SyntheticPortfolioTests.Selector(SyntheticPortfolioTests.Portfolio(enabled: true, Dev, Dev));
        rig.Rows.AddAction(EvaluationRig.ActionId, "ASSET.FILING.RECORDED", new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, SyntheticPortfolioTests.Rights["SYNTHETIC-US-PAT-0001"]);

        await rig.RunAsync(payload, deliveryCount: 5);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be("rules.release.none");
        state.FactSource.Should().Be(nameof(FactSource.Synthetic));
        state.Diagnostics!.Select(d => d.Kind).Should().Equal("rules.facts.synthetic");
    }

    [Fact]
    public async Task A_run_whose_synthetic_portfolio_cannot_be_read_says_which_source_failed()
    {
        var rig = await EvaluationRig.CreateAsync();
        var broken = new SyntheticPortfolio(
            new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = [Dev] }, Dev, null, () => [("SYNTHETIC-BROKEN.json", "not json")]);
        rig.Facts = SyntheticPortfolioTests.Selector(broken);
        rig.Rows.AddAction(EvaluationRig.ActionId, "ASSET.FILING.RECORDED", new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, SyntheticPortfolioTests.Rights["SYNTHETIC-US-PAT-0001"]);

        await rig.RunAsync(payload, deliveryCount: 5);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be("rules.facts.fault");
        state.Diagnostics!.Select(d => d.Kind).Should().Equal("rules.facts.synthetic");
    }
}
