using System.Reflection;
using System.Text.Json.Serialization;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// A plan is only useful to the executor when it can be claimed: ids that match their fields, no repeated id, a traceable rule
/// version, gates that keep the safety rules. Each test breaks one thing in a valid plan and expects one refusal at one pointer.
/// </summary>
public class OutcomePlanValidationTests
{
    [Fact(DisplayName = "A plan with one intent of every kind, and a diagnostic, is valid")]
    public void TheFullPlanIsValid()
    {
        PlanSamples.FullPlan().Validate();
    }

    [Fact(DisplayName = "A plan with no intents is valid: a run may decide nothing")]
    public void AnEmptyPlanIsValid()
    {
        PlanSamples.Plan([]).Validate();
    }

    [Fact(DisplayName = "Negative: an intent id that is not the hash of its fields is refused")]
    public void AWrongIntentIdIsRefused()
    {
        var intent = PlanSamples.Intent(IntentKind.Notify) with { IntentId = "sha256:" + new string('0', 64) };

        var error = Refused(PlanSamples.Plan([intent]));

        Assert.Equal("/intents/0/intentId", error.Pointer);
    }

    [Fact(DisplayName = "Negative: an intent whose member key changed after its id was computed is refused")]
    public void AStaleIntentIdIsRefused()
    {
        var intent = PlanSamples.Intent(IntentKind.Notify) with { MemberKey = "other" };

        Assert.Equal("/intents/0/intentId", Refused(PlanSamples.Plan([intent])).Pointer);
    }

    [Fact(DisplayName = "Negative: two intents with one id are refused: the second would be lost as a duplicate claim")]
    public void ARepeatedIdIsRefused()
    {
        var error = Refused(PlanSamples.Plan([PlanSamples.Intent(IntentKind.Notify), PlanSamples.Intent(IntentKind.Notify)]));

        Assert.Equal("/intents/1/intentId", error.Pointer);
    }

    [Fact(DisplayName = "Two intents of one kind from one rule are told apart by their member key")]
    public void MemberKeysTellIntentsApart()
    {
        var plan = PlanSamples.Plan([PlanSamples.Intent(IntentKind.Notify, "ssp"), PlanSamples.Intent(IntentKind.Notify, "ext1")]);

        plan.Validate();
        Assert.NotEqual(plan.Intents[0].IntentId, plan.Intents[1].IntentId);
    }

    [Fact(DisplayName = "Negative: a rule reference without a well-formed content hash is refused")]
    public void ABadContentHashIsRefused()
    {
        var rule = PlanSamples.Rule() with { ContentHash = "sha256:ABC" };

        Assert.Equal("/intents/0/trace/rule/contentHash", Refused(PlanSamples.Plan([PlanSamples.Intent(IntentKind.Notify, "ssp", rule)])).Pointer);
    }

    [Fact(DisplayName = "Negative: a rule version below 1 is refused")]
    public void AZeroVersionIsRefused()
    {
        var rule = PlanSamples.Rule(version: 0);

        Assert.Equal("/intents/0/trace/rule/version", RefusedBuilding(rule).Pointer);
    }

    [Fact(DisplayName = "Negative: an intent with an empty trace is refused: every outcome can show where it came from")]
    public void AnEmptyTraceIsRefused()
    {
        var intent = PlanSamples.Intent(IntentKind.Notify);
        intent = intent with { Trace = intent.Trace with { Steps = [], Facts = [] } };

        Assert.Equal("/intents/0/trace", Refused(PlanSamples.Plan([intent])).Pointer);
    }

    [Fact(DisplayName = "An intent whose trace has facts but no steps is valid (a Notify derives no date)")]
    public void FactsAloneAreATrace()
    {
        var intent = PlanSamples.Intent(IntentKind.Notify);
        intent = intent with { Trace = intent.Trace with { Steps = [] } };

        PlanSamples.Plan([intent]).Validate();
    }

    [Theory(DisplayName = "Negative: an email is a draft for a person to release: Auto and Confirm are refused (D-DK-08)")]
    [InlineData(ContentGate.Auto)]
    [InlineData(ContentGate.Confirm)]
    public void AnAutoEmailIsRefused(ContentGate gate)
    {
        var email = (EmailDraftIntent)PlanSamples.Intent(IntentKind.EmailDraft) with { Gate = gate };

        Assert.Equal("/intents/0/gate", Refused(PlanSamples.Plan([email])).Pointer);
    }

    [Theory(DisplayName = "An email draft may be tightened to Manual")]
    [InlineData(ContentGate.Draft)]
    [InlineData(ContentGate.Manual)]
    public void ADraftOrManualEmailIsValid(ContentGate gate)
    {
        PlanSamples.Plan([(EmailDraftIntent)PlanSamples.Intent(IntentKind.EmailDraft) with { Gate = gate }]).Validate();
    }

    [Fact(DisplayName = "Negative: a gate outside Auto, Confirm, Draft and Manual is refused")]
    public void AnUndefinedGateIsRefused()
    {
        var intent = PlanSamples.Intent(IntentKind.Notify) with { Gate = (ContentGate)42 };

        Assert.Equal("/intents/0/gate", Refused(PlanSamples.Plan([intent])).Pointer);
    }

    [Fact(DisplayName = "Negative: a Task with no due date is refused: the evaluator reports a missing fact instead")]
    public void ATaskWithoutADueDateIsRefused()
    {
        var task = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with { DueDate = null };

        Assert.Equal("/intents/0/dueDate", Refused(PlanSamples.Plan([task])).Pointer);
    }

    [Fact(DisplayName = "Task 421: a Task may carry an assignee role map; a system Action carrying one is refused")]
    public void OnlyATaskCarriesAssignees()
    {
        var assignees = new RuleTaskAssignees { AssignedTo = RuleAssigneeRole.AssignedAttorney1 };
        var task = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with { Assignees = assignees };
        var action = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with
        {
            EventKind = PlanEventKind.SystemAction,
            TypeCode = "US.PAT.LAPSE",
            DueDate = null,
            ComputedDate = null,
            BaseDate = new LocalDate(2027, 6, 1),
            Assignees = assignees,
        };

        PlanSamples.Plan([task]).Validate();
        Assert.Equal("/intents/0/assignees", Refused(PlanSamples.Plan([action])).Pointer);
    }

    [Fact(DisplayName = "Task 421: the assignee map round-trips through the plan JSON by role code, and an unmapped Task's JSON is unchanged")]
    public void AssigneesRoundTrip()
    {
        var plain = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask);
        var mapped = plain with { Assignees = new RuleTaskAssignees { AssignedTo1 = RuleAssigneeRole.AssignedToExternal } };

        var json = System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(PlanSamples.Plan([mapped])));

        Assert.Contains("\"assignees\":{\"assignedTo1\":\"assignedToExternal\"}", json, StringComparison.Ordinal);
        Assert.Equal(PlanJson.Canonical(PlanSamples.Plan([mapped])), PlanJson.Canonical(PlanJson.Parse(json)));
        Assert.DoesNotContain("assignees", System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(PlanSamples.Plan([plain]))), StringComparison.Ordinal);
        Assert.Equal(plain.IntentId, mapped.IntentId);
    }

    [Fact(DisplayName = "A system Action carries a base date and no due date")]
    public void ASystemActionNeedsABaseDate()
    {
        var action = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with
        {
            EventKind = PlanEventKind.SystemAction,
            TypeCode = "US.PAT.LAPSE",
            DueDate = null,
            ComputedDate = null,
            BaseDate = new LocalDate(2027, 6, 1),
        };

        PlanSamples.Plan([action]).Validate();
        Assert.Equal("/intents/0/baseDate", Refused(PlanSamples.Plan([action with { BaseDate = null }])).Pointer);
    }

    [Fact(DisplayName = "Negative: a close with no outcome, and a supersede with one, are refused")]
    public void CloseOutcomesAreChecked()
    {
        var close = (CloseTaskIntent)PlanSamples.Intent(IntentKind.CloseTask);

        Assert.Equal("/intents/0/outcome", Refused(PlanSamples.Plan([close with { Outcome = null }])).Pointer);
        Assert.Equal(
            "/intents/0/outcome",
            Refused(PlanSamples.Plan([close with { Disposition = CloseDisposition.Supersede }])).Pointer);
        PlanSamples.Plan([close with { Disposition = CloseDisposition.Supersede, Outcome = null }]).Validate();
    }

    [Fact(DisplayName = "Negative: a close that names no Task type is refused")]
    public void ACloseWithoutTaskTypesIsRefused()
    {
        var close = (CloseTaskIntent)PlanSamples.Intent(IntentKind.CloseTask) with { TaskTypes = [] };

        Assert.Equal("/intents/0/taskTypes", Refused(PlanSamples.Plan([close])).Pointer);
    }

    [Fact(DisplayName = "Negative: a date field write needs dateValue and no value; any other needs value and no dateValue")]
    public void FieldWritesAreChecked()
    {
        var date = (UpdateFieldIntent)PlanSamples.Intent(IntentKind.UpdateField);

        Assert.Equal("/intents/0/dateValue", Refused(PlanSamples.Plan([date with { DateValue = null }])).Pointer);
        Assert.Equal("/intents/0/dateValue", Refused(PlanSamples.Plan([date with { Value = RuleOutcomeValue.FromText("x") }])).Pointer);

        var code = date with { ValueKind = RuleValueKind.Code, DateValue = null, Value = RuleOutcomeValue.FromText("GRANTED") };
        PlanSamples.Plan([code]).Validate();
        Assert.Equal("/intents/0/value", Refused(PlanSamples.Plan([code with { Value = null }])).Pointer);
        Assert.Equal("/intents/0/value", Refused(PlanSamples.Plan([code with { DateValue = new LocalDate(2027, 1, 1) }])).Pointer);
    }

    [Fact(DisplayName = "Negative: a family with no members, or a repeated member key, is refused")]
    public void FamiliesAreChecked()
    {
        var family = (CreateFamilyMembersIntent)PlanSamples.Intent(IntentKind.CreateFamilyMembers);

        Assert.Equal("/intents/0/members", Refused(PlanSamples.Plan([family with { Members = [] }])).Pointer);
        Assert.Equal(
            "/intents/0/members/1/memberKey",
            Refused(PlanSamples.Plan([family with { Members = [family.Members[0], family.Members[0]] }])).Pointer);
    }

    [Fact(DisplayName = "Negative: a renewal period below 1 is refused")]
    public void ARenewalPeriodIsChecked()
    {
        var renewal = (RaiseRenewalIntent)PlanSamples.Intent(IntentKind.RaiseRenewal) with { PeriodNumber = 0 };

        Assert.Equal("/intents/0/periodNumber", Refused(PlanSamples.Plan([renewal])).Pointer);
    }

    [Fact(DisplayName = "Negative: a missing-fact diagnostic must name a fact")]
    public void ADiagnosticMustNameAFact()
    {
        var diagnostic = new PlanDiagnostic { Kind = PlanDiagnosticKind.MissingFact, Message = "Cannot evaluate.", MissingFacts = [] };

        Assert.Equal("/diagnostics/0/missingFacts", Refused(PlanSamples.Plan([], [diagnostic])).Pointer);
        PlanSamples.Plan([], [diagnostic with { Kind = PlanDiagnosticKind.HitPolicyConflict }]).Validate();
    }

    private static PlanDiagnostic NotStarted() => new()
    {
        Kind = PlanDiagnosticKind.NotStarted,
        Message = "Not started.",
        RuleKey = "US-TM-RENEWAL",
        MissingFacts = [],
        ActionTypeCode = "US.TM.REGISTERED",
        StageCode = "PUBLISHED_FOR_OPPOSITION",
        StartStageCodes = ["REGISTERED", "IN_GRACE_PERIOD"],
    };

    [Fact(DisplayName = "R4c-7: an informational NotStarted diagnostic validates and survives a JSON round trip")]
    public void ANotStartedDiagnosticIsAccepted()
    {
        var plan = PlanSamples.Plan([], [NotStarted()]);

        plan.Validate();
        var back = PlanJson.Parse(System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(plan)));
        var diagnostic = Assert.Single(back.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.NotStarted, diagnostic.Kind);
        Assert.Equal("PUBLISHED_FOR_OPPOSITION", diagnostic.StageCode);
        Assert.Equal(["REGISTERED", "IN_GRACE_PERIOD"], diagnostic.StartStageCodes);
        Assert.Equal("US.TM.REGISTERED", diagnostic.ActionTypeCode);
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(back));
    }

    [Fact(DisplayName = "R4c-7 (negative): a NotStarted diagnostic without its rule, Action, stage or start stages, or with a missing fact, is refused")]
    public void ANotStartedDiagnosticIsChecked()
    {
        Assert.Equal("/diagnostics/0/ruleKey", Refused(PlanSamples.Plan([], [NotStarted() with { RuleKey = null }])).Pointer);
        Assert.Equal("/diagnostics/0/actionTypeCode", Refused(PlanSamples.Plan([], [NotStarted() with { ActionTypeCode = " " }])).Pointer);
        Assert.Equal("/diagnostics/0/stageCode", Refused(PlanSamples.Plan([], [NotStarted() with { StageCode = null }])).Pointer);
        Assert.Equal("/diagnostics/0/startStageCodes", Refused(PlanSamples.Plan([], [NotStarted() with { StartStageCodes = [] }])).Pointer);
        Assert.Equal("/diagnostics/0/startStageCodes/1", Refused(PlanSamples.Plan([], [NotStarted() with { StartStageCodes = ["REGISTERED", ""] }])).Pointer);
        Assert.Equal("/diagnostics/0/missingFacts", Refused(PlanSamples.Plan([], [NotStarted() with { MissingFacts = ["asset.status.stageCode"] }])).Pointer);
    }

    [Fact(DisplayName = "R4c-7 (negative): only a NotStarted diagnostic carries a stage, start stages or an Action type")]
    public void TheNotStartedFieldsBelongToNotStartedOnly()
    {
        var defect = new PlanDiagnostic { Kind = PlanDiagnosticKind.ContentDefect, Message = "Defect.", MissingFacts = [] };

        PlanSamples.Plan([], [defect]).Validate();
        Assert.Equal("/diagnostics/0", Refused(PlanSamples.Plan([], [defect with { StageCode = "FILED" }])).Pointer);
        Assert.Equal("/diagnostics/0", Refused(PlanSamples.Plan([], [defect with { StartStageCodes = ["GRANTED"] }])).Pointer);
        Assert.Equal("/diagnostics/0", Refused(PlanSamples.Plan([], [defect with { ActionTypeCode = "US.PAT.GRANTED" }])).Pointer);
    }

    [Theory(DisplayName = "405c, 405k: a diagnostic that says why nothing is planned validates and round-trips; without its rule, or with a missing fact, it is refused")]
    [InlineData(PlanDiagnosticKind.ScopeOff)]
    [InlineData(PlanDiagnosticKind.Abandoned)]
    [InlineData(PlanDiagnosticKind.SeriesComplete)]
    [InlineData(PlanDiagnosticKind.OutsideRuleRange)]
    [InlineData(PlanDiagnosticKind.RuleNotMatched)]
    [InlineData(PlanDiagnosticKind.ReinstatementNotTrusted)]
    [InlineData(PlanDiagnosticKind.ReinstatementDesignItems)]
    [InlineData(PlanDiagnosticKind.FirstApplicationTypeNotCounted)]
    [InlineData(PlanDiagnosticKind.RenewalPeriodPassedOver)]
    public void AnInformationalDiagnosticIsChecked(PlanDiagnosticKind kind)
    {
        var period = kind == PlanDiagnosticKind.RenewalPeriodPassedOver ? "period:6" : null;
        var off = new PlanDiagnostic { Kind = kind, Message = "Off.", RuleKey = "US-TM-RENEWAL", MemberKey = period, MissingFacts = [] };
        var plan = PlanSamples.Plan([], [off]);

        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(PlanJson.Parse(System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(plan)))));
        Assert.Equal("/diagnostics/0/ruleKey", Refused(PlanSamples.Plan([], [off with { RuleKey = null }])).Pointer);
        Assert.Equal("/diagnostics/0/missingFacts", Refused(PlanSamples.Plan([], [off with { MissingFacts = ["asset.renewalScope.code"] }])).Pointer);
        Assert.Equal("/diagnostics/0", Refused(PlanSamples.Plan([], [off with { StageCode = "FILED" }])).Pointer);
        if (period is not null)
        {
            Assert.Equal("/diagnostics/0/memberKey", Refused(PlanSamples.Plan([], [off with { MemberKey = null }])).Pointer);
        }
    }

    [Fact(DisplayName = "408b-2: a LeftOutByPerson diagnostic names its rule and member, and has no message and no missing fact; no other kind has an empty message")]
    public void ALeftOutDiagnosticIsChecked()
    {
        var left = new PlanDiagnostic { Kind = PlanDiagnosticKind.LeftOutByPerson, Message = string.Empty, RuleKey = "US-PAT-OA-NONFINAL", MemberKey = "report", MissingFacts = [] };
        var plan = PlanSamples.Plan([], [left]);

        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(PlanJson.Parse(System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(plan)))));
        Assert.Equal("/diagnostics/0/message", Refused(PlanSamples.Plan([], [left with { Message = "Why." }])).Pointer);
        Assert.Equal("/diagnostics/0/ruleKey", Refused(PlanSamples.Plan([], [left with { RuleKey = null }])).Pointer);
        Assert.Equal("/diagnostics/0/memberKey", Refused(PlanSamples.Plan([], [left with { MemberKey = null }])).Pointer);
        Assert.Equal("/diagnostics/0/missingFacts", Refused(PlanSamples.Plan([], [left with { MissingFacts = ["member.bar.due.rolled"] }])).Pointer);
        Assert.Equal("/diagnostics/0/message", Refused(PlanSamples.Plan([], [left with { Kind = PlanDiagnosticKind.RenewalPeriodPassedOver }])).Pointer);
    }

    [Fact(DisplayName = "405c: a Task created closed is Abandoned with no reminders; any other outcome, reminders, or a system Action is refused")]
    public void AClosedTaskIsChecked()
    {
        var task = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with { Reminders = null, ClosedOutcome = ContentCompletionOutcome.Abandoned };
        Assert.Equal(PlanEventKind.Task, task.EventKind);

        var plan = PlanSamples.Plan([task]);
        var json = System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(plan));
        Assert.Contains("\"closedOutcome\":\"Abandoned\"", json, StringComparison.Ordinal);
        Assert.Equal(ContentCompletionOutcome.Abandoned, Assert.IsType<CreateTaskIntent>(Assert.Single(PlanJson.Parse(json).Intents)).ClosedOutcome);
        Assert.Contains("ClosedOutcome = Abandoned", task.ToString(), StringComparison.Ordinal);

        foreach (var outcome in Enum.GetValues<ContentCompletionOutcome>().Where(o => o != ContentCompletionOutcome.Abandoned))
        {
            Assert.Equal("/intents/0/closedOutcome", Refused(PlanSamples.Plan([task with { ClosedOutcome = outcome }])).Pointer);
        }

        Assert.Equal("/intents/0/reminders", Refused(PlanSamples.Plan([task with { Reminders = "standard" }])).Pointer);
        Assert.Equal("/intents/0/closedOutcome", Refused(PlanSamples.Plan(
            [task with { EventKind = PlanEventKind.SystemAction, BaseDate = new LocalDate(2026, 1, 5), Assignees = null }])).Pointer);
    }

    [Fact(DisplayName = "405c: an alternative round-trips; the record side must be created closed and the open side open; a stored closed Task with no mark still loads")]
    public void AnAlternativeIsChecked()
    {
        var task = (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with { Reminders = null };
        var closed = task with { ClosedOutcome = ContentCompletionOutcome.Abandoned };

        foreach (var intent in new[] { closed with { Alternative = PlanAlternative.DoNotPayRecord }, task with { Alternative = PlanAlternative.OpenTasks }, closed })
        {
            var loaded = PlanJson.Parse(System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(PlanSamples.Plan([intent]))));
            Assert.Equal(intent.Alternative, Assert.IsType<CreateTaskIntent>(Assert.Single(loaded.Intents)).Alternative);
        }

        Assert.Contains("Alternative = OpenTasks", (task with { Alternative = PlanAlternative.OpenTasks }).ToString(), StringComparison.Ordinal);
        Assert.Equal("/intents/0/alternative", Refused(PlanSamples.Plan([task with { Alternative = PlanAlternative.DoNotPayRecord }])).Pointer);
        Assert.Equal("/intents/0/alternative", Refused(PlanSamples.Plan([closed with { Alternative = PlanAlternative.OpenTasks }])).Pointer);
        Assert.Equal("/intents/0/alternative", Refused(PlanSamples.Plan(
            [task with { Alternative = PlanAlternative.OpenTasks, EventKind = PlanEventKind.SystemAction, BaseDate = new LocalDate(2026, 1, 5), Assignees = null }])).Pointer);
    }

    [Fact(DisplayName = "405c: a plan stored before the closedOutcome field still loads, as open work, and writes back the same bytes")]
    public void AStoredPlanWithoutTheFieldLoads()
    {
        var plan = PlanSamples.Plan([PlanSamples.Intent(IntentKind.CreateTask)]);
        var stored = System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan));
        Assert.DoesNotContain("closedOutcome", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("alternative", stored, StringComparison.OrdinalIgnoreCase);

        var loaded = PlanJson.Parse(stored);
        Assert.Null(Assert.IsType<CreateTaskIntent>(Assert.Single(loaded.Intents)).ClosedOutcome);
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(loaded));
    }

    [Theory(DisplayName = "405f: standingDecision is absent or one of the four values; each round-trips, and absent is written back without the member")]
    [InlineData(null)]
    [InlineData("PAY_AUTO")]
    [InlineData("DO_NOT_RENEW")]
    [InlineData("PAID_OTHER_CHANNEL")]
    [InlineData("NONE")]
    public void AStandingDecisionRoundTrips(string? value)
    {
        var plan = PlanSamples.Plan([Renewal(value)]);
        var json = System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(plan));
        Assert.Equal(value is not null, json.Contains("\"standingDecision\"", StringComparison.Ordinal));

        var loaded = PlanJson.Parse(json);

        Assert.Equal(value, Assert.IsType<RaiseRenewalIntent>(Assert.Single(loaded.Intents)).StandingDecision);
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(loaded));
        Assert.Equal(PlanJson.Hash(plan), PlanJson.Hash(loaded));
        Assert.Contains("StandingDecision = " + value, Renewal(value).ToString(), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "405f: an explicit null, another text or a non-string standingDecision is refused at the member")]
    [InlineData("null")]
    [InlineData("\"ASK\"")]
    [InlineData("\"pay_auto\"")]
    [InlineData("\"\"")]
    [InlineData("1")]
    [InlineData("true")]
    public void AnotherStandingDecisionIsRefused(string value)
    {
        const string Known = "\"standingDecision\":\"NONE\"";
        var json = System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(PlanSamples.Plan([Renewal(RenewalStandingDecision.None)])));
        Assert.Contains(Known, json, StringComparison.Ordinal);

        var error = Assert.Throws<PlanModelException>(() => PlanJson.Parse(json.Replace(Known, "\"standingDecision\":" + value, StringComparison.Ordinal)));

        Assert.Equal("/intents/0/standingDecision", error.Pointer);
    }

    [Theory(DisplayName = "405f: a plan with a standingDecision that is none of the four values cannot be written")]
    [InlineData("ASK")]
    [InlineData("")]
    public void AnotherStandingDecisionCannotBeWritten(string value) =>
        Assert.Equal("/intents/0/standingDecision", Refused(PlanSamples.Plan([Renewal(value)])).Pointer);

    private static RaiseRenewalIntent Renewal(string? standingDecision) =>
        (RaiseRenewalIntent)PlanSamples.Intent(IntentKind.RaiseRenewal) with { StandingDecision = standingDecision };

    [Fact(DisplayName = "Negative: a wrong schema version, a blank source or a blank engine version is refused")]
    public void TheHeaderIsChecked()
    {
        var plan = PlanSamples.SmallPlan();

        Assert.Equal("/schemaVersion", Refused(plan with { SchemaVersion = "2.0" }).Pointer);
        Assert.Equal("/source/actionId", Refused(plan with { Source = plan.Source with { ActionId = " " } }).Pointer);
        Assert.Equal("/source/actionTypeCode", Refused(plan with { Source = plan.Source with { ActionTypeCode = "" } }).Pointer);
        Assert.Equal("/engineVersion", Refused(plan with { EngineVersion = "" }).Pointer);
    }

    [Fact(DisplayName = "Negative: a plan that breaks an invariant cannot be written")]
    public void AnInvalidPlanCannotBeSerialised()
    {
        var plan = PlanSamples.Plan([PlanSamples.Intent(IntentKind.Notify) with { MemberKey = "other" }]);

        Assert.Throws<PlanModelException>(() => PlanJson.Serialize(plan));
        Assert.Throws<PlanModelException>(() => PlanJson.Canonical(plan));
        Assert.Throws<PlanModelException>(() => PlanJson.Hash(plan));
    }

    [Fact(DisplayName = "Negative: a plan that breaks an invariant cannot be read back, even when its JSON is well-formed")]
    public void AnInvalidPlanCannotBeParsed()
    {
        var valid = System.Text.Encoding.UTF8.GetString(PlanJson.Serialize(PlanSamples.Plan([PlanSamples.Intent(IntentKind.Notify)])));
        var tampered = valid.Replace("\"memberKey\":\"ssp\"", "\"memberKey\":\"other\"", StringComparison.Ordinal);

        var error = Assert.Throws<PlanModelException>(() => PlanJson.Parse(tampered));

        Assert.Equal("/intents/0/intentId", error.Pointer);
    }

    // ── The closed set (ADR-039) ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "ADR-039: the intent kinds, the registered discriminators and the derived types are one closed set")]
    public void TheKindsAreAClosedSet()
    {
        var registered = typeof(PlanIntent).GetCustomAttributes<JsonDerivedTypeAttribute>().ToList();
        var kindNames = Enum.GetNames<IntentKind>().Order(StringComparer.Ordinal).ToList();

        Assert.Equal(kindNames, registered.Select(a => (string)a.TypeDiscriminator!).Order(StringComparer.Ordinal));

        // Every registered type reports the kind whose name is its discriminator.
        foreach (var attribute in registered)
        {
            var instance = (PlanIntent)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(attribute.DerivedType);
            Assert.Equal((string)attribute.TypeDiscriminator!, instance.Kind.ToString());
            Assert.True(attribute.DerivedType.IsSealed);
        }

        // No other type in the assembly derives from PlanIntent.
        var derived = typeof(PlanIntent).Assembly.GetTypes().Where(t => t != typeof(PlanIntent) && typeof(PlanIntent).IsAssignableFrom(t)).ToList();
        Assert.Equal(
            registered.Select(a => a.DerivedType.FullName!).Order(StringComparer.Ordinal),
            derived.Select(t => t.FullName!).Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "ADR-039: no other assembly can add an intent kind: the base type has an abstract member only this assembly can implement")]
    public void NoOutsideTypeCanDeriveFromPlanIntent()
    {
        var kindCore = typeof(PlanIntent).GetProperty("KindCore", BindingFlags.Instance | BindingFlags.NonPublic)!;

        Assert.NotNull(kindCore);
        Assert.True(kindCore.GetMethod!.IsAbstract);
        Assert.True(kindCore.GetMethod.IsAssembly, "KindCore must be internal, so a type outside the assembly cannot implement it.");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    // ── Wave 3a review finding 2: each element of a list of names, not only its count ────────────────────────────────────

    [Theory(DisplayName = "Negative: a null or blank Task type in a close is refused at its element")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankTaskTypeIsRefused(string? taskType)
    {
        var close = (CloseTaskIntent)PlanSamples.Intent(IntentKind.CloseTask);
        close = close with { TaskTypes = [.. close.TaskTypes, taskType!] };

        var error = Refused(PlanSamples.Plan([close]));

        Assert.Equal("/intents/0/taskTypes/" + (close.TaskTypes.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), error.Pointer);
    }

    [Theory(DisplayName = "Negative: a null or blank calendar version is refused at its element")]
    [InlineData(null)]
    [InlineData("")]
    public void ABlankCalendarVersionIsRefused(string? version)
    {
        var plan = PlanSamples.Plan([]) with { CalendarVersions = ["USPTO 2027.1", version!] };

        Assert.Equal("/calendarVersions/1", Refused(plan).Pointer);
    }

    [Fact(DisplayName = "Negative: a blank missing-fact name is refused at its element")]
    public void ABlankMissingFactIsRefused()
    {
        var plan = PlanSamples.Plan([], [new PlanDiagnostic { Kind = PlanDiagnosticKind.MissingFact, Message = "Cannot evaluate.", MissingFacts = ["asset.filingDate", " "] }]);

        Assert.Equal("/diagnostics/0/missingFacts/1", Refused(plan).Pointer);
    }

    private static PlanModelException Refused(OutcomePlan plan) => Assert.Throws<PlanModelException>(plan.Validate);

    // A rule version of 0 cannot go through IntentId.Compute, so the plan for it is built by hand with a stand-in id.
    private static PlanModelException RefusedBuilding(PlanRuleReference rule)
    {
        var intent = PlanSamples.Intent(IntentKind.Notify) with { IntentId = "sha256:" + new string('0', 64) };
        intent = intent with { Trace = intent.Trace with { Rule = rule } };
        return Refused(PlanSamples.Plan([intent]));
    }
}
