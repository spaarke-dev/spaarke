using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// Hand-built plans for the plan tests: one intent of every kind, with ids computed the way the evaluator will compute them. The
/// values are fixed literals (never a clock, never a new GUID), so a test that pins bytes pins them on every machine.
/// </summary>
internal static class PlanSamples
{
    internal const string ActionId = "action-0001";
    internal const string ActionTypeCode = "US.PAT.OA.NONFINAL.MAILED";
    internal const string RuleKey = "US-PAT-OA-NONFINAL";
    internal static readonly string ContentHash = "sha256:" + new string('a', 64);

    internal static readonly LocalDate Mailed = new(2026, 11, 30);

    internal static PlanRuleReference Rule(string key = RuleKey, int version = 7) =>
        new() { RuleKey = key, Version = version, ContentHash = ContentHash };

    internal static DerivationTrace Trace(PlanRuleReference? rule = null) => new()
    {
        Rule = rule ?? Rule(),
        EffectiveDate = Mailed,
        Steps =
        [
            TraceStep.From(new DateTraceStep(DateTraceStep.AnchorOperator, "action.baseDate", "mailed", Mailed)),
            TraceStep.From(new DateTraceStep("plus", "3 months", null, new LocalDate(2027, 2, 28))),
            new TraceStep { Operator = "roll", Argument = "forward USPTO 2027.1", Value = new LocalDate(2027, 3, 1) },
        ],
        Facts =
        [
            new TraceFact { Name = "action.baseDate", Value = "2026-11-30" },
            new TraceFact { Name = "asset.parent", Value = null },
        ],
        Authorities =
        [
            new TraceAuthority { AuthorityCode = "35USC133", Locator = "35 U.S.C. 133", Quote = "such period shall not be less than thirty days" },
        ],
    };

    /// <summary>One intent of <paramref name="kind"/>, id computed for <see cref="ActionId"/>.</summary>
    internal static PlanIntent Intent(IntentKind kind, string memberKey = "ssp", PlanRuleReference? rule = null)
    {
        var reference = rule ?? Rule();
        var id = IntentId.Compute(ActionId, reference, kind, memberKey);
        var trace = Trace(reference);

        return kind switch
        {
            IntentKind.CreateTask => new CreateTaskIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Auto,
                Trace = trace,
                EventKind = PlanEventKind.Task,
                TypeCode = "PAT.RESP.OA",
                BlockId = "block-1",
                ClosureGroup = "response",
                TaskClass = ContentTaskClass.Mandatory,
                CloseMode = ContentCloseMode.Quick,
                ComputedDate = new LocalDate(2027, 2, 28),
                DueDate = new LocalDate(2027, 3, 1),
                RollReason = "Sunday -> Monday",
                FinalDueDate = new LocalDate(2027, 5, 31),
                Reminders = "standard",
            },
            IntentKind.CloseTask => new CloseTaskIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Confirm,
                Trace = trace,
                Disposition = CloseDisposition.Close,
                TaskTypes = ["PAT.RESP.OA"],
                Outcome = ContentCompletionOutcome.Completed,
            },
            IntentKind.UpdateField => new UpdateFieldIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Auto,
                Trace = trace,
                Field = "asset.dates.expiry",
                ValueKind = RuleValueKind.Date,
                DateValue = new LocalDate(2046, 5, 1),
            },
            IntentKind.CreateRecord => new CreateRecordIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Confirm,
                Trace = trace,
                RecordKind = "ip.right",
                FilingTypeCode = "US-PAT-CON",
                Relation = "continuation",
            },
            IntentKind.CreateFamilyMembers => new CreateFamilyMembersIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Confirm,
                Trace = trace,
                Purpose = "pct-national-entry",
                MemberKeyKind = RuleFamilyMemberKey.Office,
                Relation = "national-phase",
                Members =
                [
                    new PlannedFamilyMember { MemberKey = "EP", FilingTypeCode = "EP-PAT-RP" },
                    new PlannedFamilyMember { MemberKey = "JP", FilingTypeCode = "XX-PAT-NP" },
                ],
            },
            IntentKind.Notify => new NotifyIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Auto,
                Trace = trace,
                Template = "deadline-created",
                RecipientRole = "docketing",
                Channel = RuleNotifyChannel.Digest,
            },
            IntentKind.EmailDraft => new EmailDraftIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Draft,
                Trace = trace,
                Template = "client-report",
                RecipientRole = "client",
                External = true,
            },
            IntentKind.RaiseRenewal => new RaiseRenewalIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Confirm,
                Trace = trace,
                PeriodNumber = 4,
                BasisDate = new LocalDate(2022, 6, 1),
                DueDate = new LocalDate(2026, 6, 1),
                GraceEnd = new LocalDate(2026, 12, 1),
                InstructionDeadline = new LocalDate(2026, 4, 1),
                NextRenewalDate = new LocalDate(2030, 6, 1),
            },
            IntentKind.HoldChange => new HoldChangeIntent
            {
                IntentId = id,
                MemberKey = memberKey,
                Gate = ContentGate.Confirm,
                Trace = trace,
                Field = "dueDate",
                OldValue = "2027-03-01",
                NewValue = "2027-03-02",
                SourceRelease = "2027.Q2",
            },
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    /// <summary>One intent of every kind, in <see cref="IntentKind"/> order.</summary>
    internal static IReadOnlyList<PlanIntent> OneOfEachKind() =>
        Enum.GetValues<IntentKind>().Select(kind => Intent(kind)).ToList();

    internal static OutcomePlan Plan(IReadOnlyList<PlanIntent> intents, IReadOnlyList<PlanDiagnostic>? diagnostics = null) => new()
    {
        SchemaVersion = OutcomePlan.SupportedSchemaVersion,
        Source = new PlanSource { ActionId = ActionId, ActionTypeCode = ActionTypeCode },
        AsOf = new LocalDate(2026, 12, 8),
        Release = "2027.Q1",
        EngineVersion = "1.0.0",
        CalendarVersions = ["USPTO 2027.1"],
        Intents = intents,
        Diagnostics = diagnostics ?? [],
    };

    internal static OutcomePlan FullPlan() => Plan(
        OneOfEachKind(),
        [
            new PlanDiagnostic
            {
                Kind = PlanDiagnosticKind.MissingFact, Message = "Cannot evaluate: asset.filingDate is missing.",
                RuleKey = "US-PAT-ISSUE-FEE", MemberKey = "fee", MissingFacts = ["asset.filingDate"],
            },
        ]);

    internal static OutcomePlan SmallPlan() => Plan([Intent(IntentKind.CreateTask)]);
}
