using FluentAssertions;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>Run diagnostics and the result document (task 401; review R4c-7).</summary>
public class RunDiagnosticsTests
{
    [Fact]
    public void EveryPlanDiagnosticKind_IsClassified()
    {
        var kinds = Enum.GetValues<PlanDiagnosticKind>();

        RunDiagnostics.SeverityByKind.Keys.Should().BeEquivalentTo(kinds,
            "a kind added to the plan model must be classified here (informational or review) before it ships");
    }

    [Fact]
    public void The_kinds_that_say_nothing_is_due_are_informational_and_the_other_kinds_ask_for_review()
    {
        PlanDiagnosticKind[] decided =
        [
            PlanDiagnosticKind.NotStarted, PlanDiagnosticKind.ScopeOff, PlanDiagnosticKind.Abandoned,
            PlanDiagnosticKind.SeriesComplete, PlanDiagnosticKind.OutsideRuleRange, PlanDiagnosticKind.RuleNotMatched,
        ];
        foreach (var kind in decided)
        {
            RunDiagnostics.SeverityOf(kind).Should().Be(RunDiagnosticSeverity.Info, "a decision that nothing is planned is not a problem to review: " + kind);
        }

        foreach (var kind in Enum.GetValues<PlanDiagnosticKind>().Except(decided))
        {
            RunDiagnostics.SeverityOf(kind).Should().Be(RunDiagnosticSeverity.Review, kind.ToString());
        }
    }

    [Fact]
    public void An_unclassified_kind_is_shown_as_review_never_dropped()
    {
        RunDiagnostics.SeverityOf((PlanDiagnosticKind)999).Should().Be(RunDiagnosticSeverity.Review);
    }

    [Fact]
    public void Status_ignores_information_only_diagnostics()
    {
        RunDiagnostics.StatusOf([new RunDiagnostic("NotStarted", RunDiagnosticSeverity.Info)]).Should().Be(RulesRunStatus.Completed);
        RunDiagnostics.StatusOf([]).Should().Be(RulesRunStatus.Completed);
        RunDiagnostics.StatusOf([new RunDiagnostic("NotStarted", RunDiagnosticSeverity.Info), new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review)])
            .Should().Be(RulesRunStatus.CompletedWithDiagnostics);
    }

    [Fact]
    public void Result_over_the_column_size_drops_the_plan_then_trims_diagnostics()
    {
        var state = new RulesRunState { RunId = Guid.NewGuid(), PlanHash = "sha256:" + new string('a', 64), PlanStored = true };
        state.Plan = System.Text.Json.JsonDocument.Parse("{\"x\":\"" + new string('p', RulesRunState.MaxLength) + "\"}").RootElement.Clone();
        state.Diagnostics = Enumerable.Range(0, 100).Select(i => new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review, RuleKey: new string('r', 700) + i)).ToList();

        var json = state.Serialize();

        json.Length.Should().BeLessThanOrEqualTo(RulesRunState.MaxLength);
        state.PlanStored.Should().BeFalse();
        state.PlanHash.Should().NotBeNull("the hash stays when the plan is left out");
        state.DiagnosticsTruncated.Should().BeTrue();
        RulesRunState.TryParse(json).Should().NotBeNull();
    }

    [Fact]
    public void Run_id_is_deterministic_per_action_right_and_pass()
    {
        var action = Guid.NewGuid();
        var right = Guid.NewGuid();

        RunRecorder.RunIdFor(action, right, "p").Should().Be(RunRecorder.RunIdFor(action, right, "p"));
        RunRecorder.RunIdFor(action, right, "p").Should().NotBe(RunRecorder.RunIdFor(action, right, "q"));
        RunRecorder.RunIdFor(action, right, "p").Should().NotBe(RunRecorder.RunIdFor(action, Guid.NewGuid(), "p"));
        RunRecorder.KeyFor(RunRecorder.RunIdFor(action, right, "p")).Length.Should().BeLessThanOrEqualTo(64);
    }
}
