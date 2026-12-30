using NodaTime;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// One snapshot per intent kind (the nine kinds of design 8.1), the trace and plan renderings, and the data-driven roll sentence
/// (FR-09, FR-27). Each intent is explained with its derivation block: rule stamp, tier, steps, facts and authorities.
/// </summary>
public class IntentSnapshotTests
{
    private const string Release = "2027.Q1";

    public static IEnumerable<object[]> KindNames() => Enum.GetValues<IntentKind>().Select(kind => new object[] { kind.ToString() });

    [Theory(DisplayName = "FR-09 snapshot: every intent kind is explained with its derivation")]
    [MemberData(nameof(KindNames))]
    public void ExplainIntent_EveryKind_MatchesItsSnapshot(string kindName)
    {
        var kind = Enum.Parse<IntentKind>(kindName);

        var text = RuleExplainer.ExplainIntent(PlanSamples.Intent(kind), ContentAssurance.MigratedDraft, Release);

        Snapshot.Assert("intent." + kindName, text);
    }

    [Theory(DisplayName = "405f snapshot: a renewal says the standing instruction of its period")]
    [InlineData(RenewalStandingDecision.PayAuto, "pay-auto", "Standing instruction for this period: pay automatically")]
    [InlineData(RenewalStandingDecision.DoNotRenew, "do-not-renew", "Standing instruction for this period: do not renew")]
    [InlineData(RenewalStandingDecision.PaidOtherChannel, "paid-other-channel", "Standing instruction for this period: paid by another channel")]
    [InlineData(RenewalStandingDecision.None, "none", "No standing instruction decides this period")]
    [InlineData(null, "not-known", "Standing instruction for this period: not known")]
    public void ExplainIntent_RaiseRenewal_SaysTheStandingInstruction(string? decision, string name, string line)
    {
        var text = ExplainRenewal(decision);

        Assert.Single(text.ReplaceLineEndings("\n").Split('\n'), l => l == "  " + line);
        Assert.DoesNotContain("missed", text, StringComparison.OrdinalIgnoreCase);
        // The preview tool clips each explanation to 1,500 bytes: the line must be inside it.
        Assert.InRange(text.IndexOf(line, StringComparison.Ordinal), 0, 400);
        Snapshot.Assert("intent.variant.renewal-standing-" + name, text);
    }

    [Fact(DisplayName = "405f: a renewal stored before the plan carried the decision never reads as one with no standing instruction; an unknown value has no text")]
    public void ExplainIntent_RaiseRenewal_NotKnownIsNotNone()
    {
        Assert.NotEqual(ExplainRenewal(RenewalStandingDecision.None), ExplainRenewal(null));
        Assert.DoesNotContain("No standing instruction", ExplainRenewal(null), StringComparison.Ordinal);
        Assert.DoesNotContain("not known", ExplainRenewal(RenewalStandingDecision.None), StringComparison.Ordinal);
        Assert.Throws<ExplanationException>(() => ExplainRenewal("SOMETHING_ELSE"));
    }

    private static string ExplainRenewal(string? decision) => RuleExplainer.ExplainIntent(
        (RaiseRenewalIntent)PlanSamples.Intent(IntentKind.RaiseRenewal) with { StandingDecision = decision }, ContentAssurance.MigratedDraft, Release);

    [Fact(DisplayName = "FR-09 snapshot: a derivation trace on its own")]
    public void ExplainTrace_FullTrace_MatchesItsSnapshot() =>
        Snapshot.Assert("trace.full", RuleExplainer.ExplainTrace(PlanSamples.Trace(), ContentAssurance.HeliosDraft, Release));

    [Fact(DisplayName = "FR-09 snapshot: a trace with a missing anchor, no release and no authority")]
    public void ExplainTrace_MissingAnchorNoReleaseNoAuthority_MatchesItsSnapshot()
    {
        var trace = PlanSamples.Trace() with
        {
            Steps = [new TraceStep { Operator = "anchor", Argument = "action.baseDate|asset.dates.filing" }],
            Facts = [],
            Authorities = [],
        };

        Snapshot.Assert("trace.missing-anchor", RuleExplainer.ExplainTrace(trace, ContentAssurance.AuthoredDraft, release: null));
    }

    [Fact(DisplayName = "FR-09 snapshot: a whole plan, every intent kind and a diagnostic")]
    public void ExplainPlan_FullPlan_MatchesItsSnapshot() =>
        Snapshot.Assert("plan.full", RuleExplainer.ExplainPlan(PlanSamples.FullPlan(), _ => ContentAssurance.MigratedDraft));

    [Fact(DisplayName = "FR-09 snapshot: a plan that decided nothing, with both diagnostic kinds")]
    public void ExplainPlan_OnlyDiagnostics_MatchesItsSnapshot()
    {
        var plan = PlanSamples.Plan(
            [],
            [
                new PlanDiagnostic { Kind = PlanDiagnosticKind.MissingFact, Message = "Cannot evaluate: asset.filingDate is missing.", RuleKey = "US-PAT-ISSUE-FEE", MemberKey = "fee", MissingFacts = ["asset.filingDate"] },
                new PlanDiagnostic { Kind = PlanDiagnosticKind.HitPolicyConflict, Message = "Two Unique rules matched the slot.", RuleKey = "US-PAT-OA-NONFINAL", MissingFacts = [] },
            ]) with
        { Release = null, CalendarVersions = [] };

        Snapshot.Assert("plan.only-diagnostics", RuleExplainer.ExplainPlan(plan, _ => null));
    }

    [Fact(DisplayName = "R4c-7 snapshot: an informational NotStarted diagnostic is explained as information only")]
    public void ExplainPlan_NotStarted_MatchesItsSnapshot()
    {
        var plan = PlanSamples.Plan(
            [],
            [
                new PlanDiagnostic
                {
                    Kind = PlanDiagnosticKind.NotStarted,
                    Message = "Not started: the Action US.TM.REGISTERED arrived while the right is at stage PUBLISHED_FOR_OPPOSITION, and the series starts only at REGISTERED, IN_GRACE_PERIOD. Nothing is planned for it; information only.",
                    RuleKey = "US-TM-RENEWAL",
                    MissingFacts = [],
                    ActionTypeCode = "US.TM.REGISTERED",
                    StageCode = "PUBLISHED_FOR_OPPOSITION",
                    StartStageCodes = ["REGISTERED", "IN_GRACE_PERIOD"],
                },
            ]) with
        { Release = null, CalendarVersions = [] };

        var text = RuleExplainer.ExplainPlan(plan, _ => null);

        Assert.Contains("Not started (information only, not for review)", text, StringComparison.Ordinal);
        Snapshot.Assert("plan.not-started", text);
    }

    [Fact(DisplayName = "405c: a ScopeOff diagnostic is explained as information only; a Task created closed says nobody has to act on it")]
    public void ExplainPlan_ScopeOffAndClosedTask()
    {
        var off = PlanSamples.Plan([], [new PlanDiagnostic { Kind = PlanDiagnosticKind.ScopeOff, Message = "Renewal planning is off for the right.", RuleKey = "US-TM-RENEWAL", MissingFacts = [] }]);
        Assert.Contains("Renewal planning is off (information only, not for review) (rule US-TM-RENEWAL)", RuleExplainer.ExplainPlan(off, _ => null), StringComparison.Ordinal);

        // Task 405k: the other reasons a renewal rule plans nothing.
        foreach (var kind in new[] { PlanDiagnosticKind.Abandoned, PlanDiagnosticKind.SeriesComplete, PlanDiagnosticKind.OutsideRuleRange, PlanDiagnosticKind.RuleNotMatched })
        {
            var nothing = PlanSamples.Plan([], [new PlanDiagnostic { Kind = kind, Message = "Why.", RuleKey = "US-TM-RENEWAL", MissingFacts = [] }]);
            Assert.Contains("(information only, not for review) (rule US-TM-RENEWAL): Why.", RuleExplainer.ExplainPlan(nothing, _ => null), StringComparison.Ordinal);
        }

        // Task 405d: the two that ask for review say so by not saying the opposite.
        foreach (var kind in new[] { PlanDiagnosticKind.ReinstatementNotTrusted, PlanDiagnosticKind.ReinstatementDesignItems })
        {
            var text = RuleExplainer.ExplainPlan(PlanSamples.Plan([], [new PlanDiagnostic { Kind = kind, Message = "Why.", RuleKey = "US-TM-RENEWAL", MissingFacts = [] }]), _ => null);
            Assert.Contains(" (rule US-TM-RENEWAL): Why.", text, StringComparison.Ordinal);
            Assert.Contains("einstate", text, StringComparison.Ordinal);
            Assert.DoesNotContain("not for review", text, StringComparison.Ordinal);
        }

        // Task 405al: so do these two.
        foreach (var (kind, heading) in new[]
        {
            (PlanDiagnosticKind.FirstApplicationTypeNotCounted, "First application of a type the rule does not count from"),
            (PlanDiagnosticKind.RenewalPeriodPassedOver, "Renewal period without a record"),
        })
        {
            var text = RuleExplainer.ExplainPlan(PlanSamples.Plan([], [new PlanDiagnostic { Kind = kind, Message = "Why.", RuleKey = "DE-PAT-ANNUITY-VALIDATION", MemberKey = "period:6", MissingFacts = [] }]), _ => null);
            Assert.Contains(heading, text, StringComparison.Ordinal);
            Assert.Contains("Why.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("not for review", text, StringComparison.Ordinal);
        }

        // Task 408b-2: a left-out Task says so under a heading of its own, never as a reason nothing was decided, and has no message to show.
        var leftOut = RuleExplainer.ExplainPlan(
            PlanSamples.Plan([], [new PlanDiagnostic { Kind = PlanDiagnosticKind.LeftOutByPerson, Message = string.Empty, RuleKey = "US-PAT-OA-NONFINAL", MemberKey = "report", MissingFacts = [] }]), _ => null);
        Assert.Contains("Tasks not planned after a person left out a Task, information only (1):", leftOut, StringComparison.Ordinal);
        Assert.Contains("(information only, not for review) (rule US-PAT-OA-NONFINAL, member report). No outcome is created for it.", leftOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Reasons nothing was decided", leftOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Renewal periods", leftOut, StringComparison.Ordinal);

        var task = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with { Reminders = null };
        const string Line = "Created already closed as Abandoned, to record the decision: nobody has to act on it";
        var tier = Spaarke.Rules.Model.ContentAssurance.AuthoredDraft;
        Assert.Contains(Line, RuleExplainer.ExplainPlan(PlanSamples.Plan([task with { ClosedOutcome = Spaarke.Rules.Model.ContentCompletionOutcome.Abandoned }]), _ => tier), StringComparison.Ordinal);
        Assert.DoesNotContain(Line, RuleExplainer.ExplainPlan(PlanSamples.Plan([task]), _ => tier), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405c: each alternative of a do-not-renew period says it is one of two, what one execution creates, and the exceptions; no other Task does")]
    public void ExplainIntent_Alternatives()
    {
        var task = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with { Reminders = null };
        string Text(CreateTaskIntent intent) => RuleExplainer.ExplainIntent(intent, Spaarke.Rules.Model.ContentAssurance.AuthoredDraft, null);

        var record = Text(task with { Alternative = PlanAlternative.DoNotPayRecord, ClosedOutcome = Spaarke.Rules.Model.ContentCompletionOutcome.Abandoned });
        var open = Text(task with { Alternative = PlanAlternative.OpenTasks });
        const string Exceptions = "Open Tasks of this plan that already exist are kept, and the record is then not created. If the period is already finished in the IP record, or the IP module refuses the period or cannot answer, neither is created. Where a setting holds Tasks for a person to confirm, the record is not created, and an open Task is created only when that person confirms it. A later execution may find another answer, so both can come to exist";
        const string RecordLine = "One of two possibilities for this period. An execution creates this closed record only if the IP module confirms that the renewal is abandoned. Without that confirmation, or when renewals are not switched on in this environment, it creates the open Tasks. " + Exceptions;
        const string OpenLine = "One of two possibilities for this period. An execution creates the open Tasks if the IP module does not confirm that the renewal is abandoned, or when renewals are not switched on in this environment. With that confirmation it creates the closed do-not-pay record. " + Exceptions;
        Assert.DoesNotContain("possibilities", Text(task), StringComparison.Ordinal);

        foreach (var (text, line) in new[] { (record, RecordLine), (open, OpenLine) })
        {
            // The first line under the Task, whole inside the 1,500 bytes the preview tool cuts each explanation to.
            Assert.Equal("  " + line, text.Split('\n')[1]);
            Assert.InRange(text.IndexOf(line, StringComparison.Ordinal) + line.Length, 0, 1000);
            Assert.DoesNotContain("missed", line, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact(DisplayName = "FR-12: a plan with no intent still names the tier: draft, never verified (Wave 3a review finding 4)")]
    public void ExplainPlan_NoIntents_NamesTheTier()
    {
        var onlyDiagnostics = PlanSamples.Plan([], [new PlanDiagnostic { Kind = PlanDiagnosticKind.OutsideCalendarCoverage, Message = "The roll left the calendar.", RuleKey = "US-PAT-OA-NONFINAL", MissingFacts = [] }]);
        var empty = PlanSamples.Plan([]);

        foreach (var plan in new[] { onlyDiagnostics, empty })
        {
            var text = RuleExplainer.ExplainPlan(plan, _ => null);
            Assert.Contains("Assurance: " + AssuranceText.NotVerified, text, StringComparison.Ordinal);
            Assert.DoesNotContain("verified)", text.Replace("not counsel-verified", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        }
    }

    [Fact(DisplayName = "FR-09 snapshot: a system Action, a supersede and a date field write")]
    public void ExplainIntent_Variants_MatchTheirSnapshots()
    {
        var action = PlanSamples.Intent(IntentKind.CreateTask) as CreateTaskIntent ?? throw new InvalidOperationException();
        var systemAction = action with
        {
            EventKind = PlanEventKind.SystemAction,
            TypeCode = "SYS.HAGUE.REFUSAL_PERIOD.LAPSED",
            DueDate = null,
            ComputedDate = null,
            RollReason = null,
            FinalDueDate = null,
            BaseDate = new LocalDate(2027, 5, 3),
            BlockId = null,
            ClosureGroup = null,
            TaskClass = null,
            CloseMode = null,
            Reminders = null,
        };
        var supersede = PlanSamples.Intent(IntentKind.CloseTask) as CloseTaskIntent ?? throw new InvalidOperationException();
        supersede = supersede with { Disposition = CloseDisposition.Supersede, Outcome = null };
        var codeWrite = PlanSamples.Intent(IntentKind.UpdateField) as UpdateFieldIntent ?? throw new InvalidOperationException();
        codeWrite = codeWrite with { ValueKind = RuleValueKind.Code, DateValue = null, Value = RuleOutcomeValue.FromText("GRANTED"), Field = "asset.status.stageCode" };

        Snapshot.Assert("intent.variant.system-action", RuleExplainer.ExplainIntent(systemAction, ContentAssurance.MigratedDraft, Release));
        Snapshot.Assert("intent.variant.supersede", RuleExplainer.ExplainIntent(supersede, ContentAssurance.MigratedDraft, Release));
        Snapshot.Assert("intent.variant.code-write", RuleExplainer.ExplainIntent(codeWrite, ContentAssurance.AuthoredDraft, Release));
    }
}
