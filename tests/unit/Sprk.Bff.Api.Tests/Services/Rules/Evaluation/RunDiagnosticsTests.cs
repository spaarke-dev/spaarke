using FluentAssertions;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>Run diagnostics and the result document (task 401; review R4c-7).</summary>
public class RunDiagnosticsTests
{
    private static IReadOnlyList<RunDiagnostic> WithExecution(IReadOnlyList<RunDiagnostic>? diagnostics, IReadOnlyList<IntentOutcome>? intents, RenewalInputs? inputs) =>
        RunDiagnostics.WithExecution(diagnostics, intents, inputs, null, out _);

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
            PlanDiagnosticKind.LeftOutByPerson,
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

    [Fact(DisplayName = "405n: a run whose renewal parts were superseded is completed with diagnostics, once, and a later delivery that applied them is not; its own diagnostics stay")]
    public void A_superseded_renewal_part_asks_for_review()
    {
        RunDiagnostic[] plan = [new("NotStarted", RunDiagnosticSeverity.Info)];
        IntentOutcome Outcome(string state, string? code) => new("i", "RaiseRenewal", "Auto", state, code);

        var superseded = WithExecution(plan, [Outcome("Applied", null), Outcome("NotChosen", "rules.exec.renewal_superseded")], null);
        superseded.Select(d => d.Kind).Should().Equal(RunDiagnostics.RenewalSupersededKind, "NotStarted");
        RunDiagnostics.StatusOf(superseded).Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        WithExecution(superseded, [Outcome("NotChosen", "rules.exec.renewal_superseded")], null).Should().HaveCount(2);

        var applied = WithExecution(superseded, [Outcome("Applied", null), Outcome("NotChosen", "rules.exec.period_settled")], null);
        applied.Should().Equal(plan);
        RunDiagnostics.StatusOf(applied).Should().Be(RulesRunStatus.Completed);
    }

    [Theory(DisplayName = "405n (uac-r2 2026-12-23): a run says once that another planner made its renewal plan, also beside a superseded part; it is information and changes no status; a delivery with this planner's plan does not say it")]
    [InlineData(-1, "PlannedByEarlierVersion")]
    [InlineData(1, "PlannedByLaterVersion")]
    [InlineData(0, null)]
    public void Another_planners_plan_is_said(int offset, string? kind)
    {
        var inputs = new RenewalInputs(1, Spaarke.Rules.Evaluation.Cycles.RenewalInputsFingerprint.PlannerNumber + offset, "US.PAT.GRANTED", "2023-06-13", Guid.NewGuid(), null, []);
        string[] said = kind is null ? [] : [kind];
        IntentOutcome[] applied = [new("i", "RaiseRenewal", "Auto", "Applied", null)];

        var first = WithExecution([], applied, inputs);
        first.Select(d => d.Kind).Should().Equal(said);
        RunDiagnostics.StatusOf(first).Should().Be(RulesRunStatus.Completed);
        WithExecution(first, applied, inputs).Select(d => d.Kind).Should().Equal(said);
        WithExecution(first, [new("i", "RaiseRenewal", "Auto", "NotChosen", "rules.exec.renewal_superseded")], inputs).Select(d => d.Kind)
            .Should().BeEquivalentTo([RunDiagnostics.RenewalSupersededKind, .. said]);
        WithExecution(first, applied, null).Should().BeEmpty("a plan with no renewal part says nothing about planners");
    }

    [Theory(DisplayName = "405n (uac-r2): a run that found a renewal period a person must look at is completed with diagnostics; one that found the period finished is not")]
    [InlineData("rules.exec.period_row_untrusted", true)]
    [InlineData("rules.exec.period_outcome_unknown", true)]
    [InlineData("rules.exec.period_task_unproven", true)]
    [InlineData("rules.exec.period_task_other_type", true)]
    [InlineData("rules.exec.renewal_inputs_not_comparable", true)]
    [InlineData("rules.exec.period_standing_abandoned", false)]
    [InlineData("rules.exec.period_settled", false)]
    public void A_period_to_look_at_asks_for_review(string code, bool review)
    {
        var diagnostics = WithExecution([], [new("i", "CreateTask", "Auto", "NotChosen", code)], null);

        diagnostics.Select(d => d.Kind).Should().Equal(review ? [RunDiagnostics.RenewalPeriodReviewKind] : Array.Empty<string>());
        RunDiagnostics.StatusOf(diagnostics).Should().Be(review ? RulesRunStatus.CompletedWithDiagnostics : RulesRunStatus.Completed);
        WithExecution(diagnostics, [new("i", "CreateTask", "Auto", "Applied", null)], null).Should().BeEmpty("a later delivery that applied it says so");
    }

    [Fact(DisplayName = "405ap: a period that is not raised because an earlier planner made its plan is listed once, as the execution shows it, whatever the number of its intents; the run is completed with diagnostics")]
    public void A_period_of_an_earlier_planner_is_listed_once()
    {
        const string code = "rules.exec.renewal_planner_too_old";
        var shown = new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, "US-PAT-MAINT-FEE", "period:1", Code: code);

        var kept = RunDiagnostics.WithExecution([], [new("i", "RaiseRenewal", "Auto", "NotChosen", code), new("j", "CreateTask", "Auto", "NotChosen", code)], null, [shown], out _);

        kept.Should().Equal(shown);
        RunDiagnostics.StatusOf(kept).Should().Be(RulesRunStatus.CompletedWithDiagnostics);
    }

    [Theory(DisplayName = "405ap: a Task that is not proven, or has another Task type, is listed once in a run: with its id when the execution shows the row; without one when no row, or only another one, is shown")]
    [InlineData("rules.exec.period_task_unproven")]
    [InlineData("rules.exec.period_task_other_type")]
    public void A_row_shown_with_its_id_is_listed_once(string code)
    {
        var (row, another) = (Guid.NewGuid(), Guid.NewGuid());
        var shown = new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, "US-PAT-MAINT-FEE", "period:1", Code: code, RowIds: [row]);
        var bare = new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review);
        IReadOnlyList<RunDiagnostic> With(params Guid?[] rows) =>
            RunDiagnostics.WithExecution([], rows.Select(r => new IntentOutcome("i", "CreateTask", "Auto", "NotChosen", code, LookalikeEventId: r)).ToList(), null, [shown], out _);

        With(row, row).Should().Equal(shown);
        With(row, another).Should().Equal(shown, bare);
        With(row, null).Should().Equal(shown, bare);
        RunDiagnostics.WithExecution([], [new("i", "CreateTask", "Auto", "NotChosen", code, LookalikeEventId: row)], null, [shown with { Code = "rules.exec.period_open_side_kept" }], out _)
            .Should().HaveCount(2, "the row is shown for something else");
    }

    [Fact(DisplayName = "405n: the renewal periods a delivery shows come first and replace an earlier delivery's; when the cap leaves something out, the caller is told")]
    public void What_the_execution_shows_comes_first_and_the_cap_is_told()
    {
        var plan = Enumerable.Range(0, RulesRunState.MaxDiagnostics - 1).Select(i => new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review, RuleKey: "R" + i)).ToList();
        RunDiagnostic Shown(string kind, string code) => new(kind, RunDiagnosticSeverity.Review, RuleKey: "US-PAT-MAINT-FEE", MemberKey: "period:1", Code: code);
        var first = Shown(RunDiagnostics.RenewalInputsReviewKind, "rules.exec.renewal_superseded");
        var second = Shown(RunDiagnostics.RenewalPeriodReviewKind, "rules.exec.neighbour_outcome_unknown");

        var kept = RunDiagnostics.WithExecution(plan, null, null, [first], out var truncated);
        truncated.Should().BeFalse();
        kept.Should().HaveCount(RulesRunState.MaxDiagnostics).And.StartWith(first);

        kept = RunDiagnostics.WithExecution(kept, null, null, [second], out truncated);
        truncated.Should().BeFalse("the earlier delivery's is replaced");
        kept.Should().HaveCount(RulesRunState.MaxDiagnostics).And.StartWith(second).And.NotContain(first);

        kept = RunDiagnostics.WithExecution(kept, null, null, [first, second], out truncated);
        truncated.Should().BeTrue();
        kept.Should().HaveCount(RulesRunState.MaxDiagnostics).And.StartWith([first, second]);
    }

    [Fact]
    public void Result_over_the_column_size_drops_the_plan_then_trims_diagnostics()
    {
        var state = new RulesRunState { RunId = Guid.NewGuid(), PlanHash = "sha256:" + new string('a', 64), PlanStored = true };
        var inputs = new RenewalInputs(1, 7, "US.PAT.GRANTED", "2023-06-13", Guid.NewGuid(), "asset.dates.grant", [new RenewalPeriodInput("US-PAT-MAINT-FEE", "MAINT", 1, "abc")]);
        state.RenewalInputs = inputs;
        var pass = new RunCheckPass("MAINT", ["US-PAT-MAINT-FEE", "US-PAT-MAINT-FEE-NEXT"]);
        state.CheckPass = pass;
        state.Plan = System.Text.Json.JsonDocument.Parse("{\"x\":\"" + new string('p', RulesRunState.MaxLength) + "\"}").RootElement.Clone();
        state.Diagnostics = Enumerable.Range(0, 100).Select(i => new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review, RuleKey: new string('r', 700) + i)).ToList();

        var json = state.Serialize();

        json.Length.Should().BeLessThanOrEqualTo(RulesRunState.MaxLength);
        state.PlanStored.Should().BeFalse();
        state.PlanHash.Should().NotBeNull("the hash stays when the plan is left out");
        state.DiagnosticsTruncated.Should().BeTrue();
        RulesRunState.TryParse(json)!.RenewalInputs.Should().BeEquivalentTo(inputs, "what the plan was made from stays when the plan is left out (405n)");
        RulesRunState.TryParse(json)!.CheckPass.Should().BeEquivalentTo(pass, "a check pass that is taken up again is for the same period and slot (405o)");
    }

    [Fact(DisplayName = "405o: a run that is no check pass says nothing of one, and a delivery that starts anew keeps nothing of an earlier one's")]
    public void The_check_pass_of_a_run_is_the_deliverys_own()
    {
        var state = new RulesRunState { RunId = Guid.NewGuid() };
        state.Serialize().Should().NotContainEquivalentOf("checkPass");
        state.CheckPass = new RunCheckPass("MAINT", ["US-PAT-MAINT-FEE"]);

        state.ResetForAttempt();

        state.CheckPass.Should().BeNull();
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
