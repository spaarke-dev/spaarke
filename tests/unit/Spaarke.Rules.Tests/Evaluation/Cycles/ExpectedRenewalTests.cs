using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.RenewalFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Task 405k: the renewal period a right should have, from its stored dates and the content's own rules, and one stable code for every reason
/// there is none.
/// </summary>
public sealed class ExpectedRenewalTests
{
    private static ExpectedRenewalResult Slot(IReadOnlyList<ExpectedRenewalResult> results, string slot) => Assert.Single(results, r => r.Slot == slot);

    private static ExpectedRenewalResult Of(Dictionary<string, FactValue> facts, string slot, IEnumerable<JsonObject>? rules = null) =>
        Slot(ExpectedRenewal.For(Right(facts, rules)), slot);

    /// <summary>No period, no date, no Task: the code is the whole answer.</summary>
    private static void Reason(ExpectedRenewalStatus status, string code, ExpectedRenewalResult result)
    {
        Assert.Equal((status, code), (result.Status, result.Code));
        Assert.Null(result.Period);
        Assert.Null(result.DueDate);
        Assert.Empty(result.Tasks);
        Assert.Equal(code is ExpectedRenewalCodes.MissingFact or ExpectedRenewalCodes.FactNotCounted, result.MissingFacts.Count > 0);
    }

    // ── a period ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A grant date and no Action at all give the first maintenance fee: its period, dates and Task")]
    public void GrantDate_FirstFee()
    {
        var fee = Of(Patent("2023-08-15"), PatentSlot);

        Assert.Equal((ExpectedRenewalStatus.Planned, ExpectedRenewalCodes.Planned), (fee.Status, fee.Code));
        Assert.Equal(1, fee.Period);
        Assert.Equal(Date("2023-08-15"), fee.BaseDate);
        Assert.Equal(Date("2027-02-16"), fee.DueDate); // 2027-02-15 is a federal holiday
        Assert.Equal(Date("2027-08-16"), fee.GraceEnd); // 2027-08-15 is a Sunday
        var task = Assert.Single(fee.Tasks);
        Assert.Equal(("period:1/due", "PAT.MAINT.FEE", Date("2027-02-16")), (task.MemberKey, task.TypeCode, task.DueDate));
    }

    [Theory(DisplayName = "A registration date and no Action at all give the first ten-year period of the right's own trademark slot")]
    [InlineData("US-TM-APP", TrademarkSlot, MadridSlot, "TM.RENEWAL.S8S9")]
    [InlineData("XX-TM-MD", MadridSlot, TrademarkSlot, "TM.S71.TENTH_YEAR")]
    public void RegistrationDate_FirstRenewal(string filingType, string slot, string other, string taskType)
    {
        var results = ExpectedRenewal.For(Right(Trademark("2017-03-01", filingType)));

        var renewal = Slot(results, slot);
        Assert.Equal((1, Date("2017-03-01"), Date("2027-03-01"), Date("2027-09-01")), (renewal.Period, renewal.BaseDate, renewal.DueDate, renewal.GraceEnd));
        Assert.Equal(taskType, Assert.Single(renewal.Tasks).TypeCode);
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.RuleNotMatched, Slot(results, other));
        Assert.Equal(2, results.Count); // one answer per slot of the right's country and type, and none for the patent slots
    }

    [Fact(DisplayName = "The period follows the right's own renewal state: after a paid period the next one, and an open period again")]
    public void History_ChoosesThePeriod()
    {
        Assert.Equal(2, Of(Patent("2020-02-18").Recorded(1, 1), PatentSlot).Period);
        Assert.Equal(1, Of(Patent("2023-08-15").With("asset.renewal.openPeriodNumber", Whole(1)), PatentSlot).Period);
    }

    /// <summary>What may be recorded about a right's renewals: the facts it changes.</summary>
    public static TheoryData<string> Records => new("nothing", "open", "paid", "abandoned", "later", "not payable", "reinstated", "not trusted", "do not renew", "pay", "family", "off", "monitor only", "history missing");

    [Theory(DisplayName = "405m: the dates of a named period come from the rule and the right alone, whatever is recorded about its renewals")]
    [MemberData(nameof(Records))]
    public void OfPeriod_IsTheSameWhateverIsRecorded(string record)
    {
        var facts = Patent("2023-08-15");
        facts = record switch
        {
            "open" => facts.With("asset.renewal.openPeriodNumber", Whole(1)),
            "paid" => facts.Recorded(1, 1),
            "abandoned" => facts.Recorded(1, null),
            "later" => facts.Recorded(2, 2).With("asset.renewal.openPeriodNumber", Whole(3)),
            "not payable" => facts.NotPayable(2),
            "reinstated" => facts.Recorded(2, null).With("asset.renewal.reinstatement.skippedThroughPeriod", Whole(1)).With("asset.renewal.reinstatement.reinstatedOn", Day("2026-11-01"))
                .With("asset.renewal.reinstatement.hasDesignItemRows", FactValue.OfBoolean(true)),
            "not trusted" => facts.With("asset.unavailableFacts", FactValue.OfCodes(["renewal.reinstatement"])),
            "do not renew" => facts.Instructed("DO_NOT_RENEW"),
            "pay" => facts.Instructed("PAY_AUTO", 2),
            "family" => facts.Instructed("PAY_AUTO", 5).With("asset.renewalInstruction.source", "FAMILY"),
            "off" => facts.With("asset.renewalScope.code", "OFF"),
            "monitor only" => facts.With("asset.renewalScope.code", "MONITOR_ONLY"),
            "history missing" => facts.Without("asset.renewal.lastRecordedPeriod").Without("asset.renewal.lastPaidPeriod").Without("asset.renewal.openPeriodNumber"),
            _ => facts,
        };

        foreach (var (period, due, grace) in new[] { (1, "2027-02-16", "2027-08-16"), (2, "2031-02-18", "2031-08-15"), (3, "2035-02-15", "2035-08-15") })
        {
            var plan = ExpectedRenewal.OfPeriod(Right(facts), period);
            Assert.NotNull(plan);
            Assert.Equal((period, Date(due), Date(grace)), (plan.Period, plan.DueDate, plan.GraceEnd));
        }
    }

    [Fact(DisplayName = "405m: a period inside a payment for several terms gives that payment; a period the series does not have, and one whose date is not known, give none")]
    public void OfPeriod_OfABlock_AndNone()
    {
        var block = Variant(ContentRule("US-TM-RENEWAL"), "US-TM-RENEWAL-BLOCK", r => r["cycle"]!["termsPerBlock"] = 2);
        var right = Right(Trademark("2017-03-01"), [block]);
        Assert.Equal((1, 2), (ExpectedRenewal.OfPeriod(right, 2)!.Period, ExpectedRenewal.OfPeriod(right, 2)!.ThroughPeriod));

        Assert.Null(ExpectedRenewal.OfPeriod(Right(Patent("2023-08-15")), 4));
        Assert.Null(ExpectedRenewal.OfPeriod(Right(Patent(null)), 1));
    }

    [Fact(DisplayName = "A reissue counts from the original patent and its paid fees")]
    public void Reissue_CountsFromTheOriginal()
    {
        var fee = Of(Reissue("2024-06-04", "2020-02-18").With("asset.parent.lastPaidPeriod", Whole(1)), ReissueSlot);
        Assert.Equal((2, Date("2020-02-18"), Date("2027-08-18")), (fee.Period, fee.BaseDate, fee.DueDate));
    }

    [Fact(DisplayName = "A planned period names its rule, its kind, the last term it covers and the client's deadline; a rule that sets the refused service start flag plans nothing and is shown")]
    public void PlannedPeriod_SaysAllOfItself()
    {
        var rule = Variant(ContentRule("US-PAT-MAINT-FEE"), "US-PAT-MAINT-FEE-EDITED", r =>
        {
            r["cycle"]!["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
            r["cycle"]!["instructionLead"] = "P1M";
            r["cycle"]!["instructionCloseMode"] = "confirm";
        });
        var fee = Of(Patent("2023-08-15"), PatentSlot, [rule]);
        Assert.Equal(("US-PAT-MAINT-FEE-EDITED", ParametersCyclePeriodKind.Maintenance, Date("2027-01-15")), (fee.RuleKey, fee.PeriodKind!.Value, fee.InstructionDeadline!.Value));
        Assert.False(fee.PaidOtherChannel);
        Assert.Null(fee.ThroughPeriod); // one term
        Assert.All(fee.Tasks, task => Assert.Null(task.Alternative));

        // Task 405i: a stored rule with the service start flag is refused (RV069), whatever the right's service start date is.
        var flagged = Variant(ContentRule("US-PAT-MAINT-FEE"), "US-PAT-MAINT-FEE-FLAGGED", r => r["cycle"]!["paidOtherChannelBeforeServiceStart"] = true);
        var refused = Of(Patent("2023-08-15").With("asset.renewalInstruction.serviceStartDate", Day("2027-03-01")), PatentSlot, [flagged]);
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.ContentDefect, refused);
        Assert.Empty(refused.Tasks);

        // Two terms paid in one block.
        var block = Variant(ContentRule("US-TM-RENEWAL"), "US-TM-RENEWAL-BLOCK", r => r["cycle"]!["termsPerBlock"] = 2);
        var renewal = Of(Trademark("2017-03-01"), TrademarkSlot, [block]);
        Assert.Equal((1, 2), (renewal.Period, renewal.ThroughPeriod));
    }

    [Fact(DisplayName = "Do not renew gives both sides of the period, each Task marked with its side")]
    public void DoNotRenew_BothSides()
    {
        var fee = Of(Patent("2023-08-15").Instructed("DO_NOT_RENEW"), PatentSlot);
        Assert.Equal(
            [("period:1/do-not-pay", (PlanAlternative?)PlanAlternative.DoNotPayRecord), ("period:1/due", PlanAlternative.OpenTasks)],
            fee.Tasks.Select(t => (t.MemberKey, t.Alternative)));
    }

    [Theory(DisplayName = "405ap: for a period whose walk ended at a parent or family level the expected period has the decision and the Tasks of the plan; asked twice of the same facts, it is the same period with the same fingerprint")]
    [InlineData("PARENT", "DO_NOT_RENEW")]
    [InlineData("PARENT", "PAY_AUTO")]
    [InlineData("FAMILY", "DO_NOT_RENEW")]
    [InlineData("FAMILY", "PAY_AUTO")]
    public void AWalkThatEnded_ExpectsWhatIsPlanned(string source, string code)
    {
        var facts = Patent("2023-08-15").Instructed(code, 10).With("asset.renewalInstruction.source", source);
        var rule = Variant(ContentRule("US-PAT-MAINT-FEE"), "US-PAT-MAINT-FEE-ASKED", r =>
        {
            r["cycle"]!["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
            r["cycle"]!["instructionLead"] = "P1M";
            r["cycle"]!["instructionCloseMode"] = "confirm";
        });
        var right = Right(facts, [rule]);
        var plan = Evaluator.Evaluate(Context(Action("US.PAT.GRANTED", Date("2023-08-15")), right.Facts, right.Rules));
        var raise = Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>());

        var (first, second) = (Slot(ExpectedRenewal.For(right), PatentSlot), Slot(ExpectedRenewal.For(Right(facts, [rule])), PatentSlot));

        foreach (var expected in new[] { first, second })
        {
            Assert.Equal((ExpectedRenewalStatus.Planned, 1, "NONE"), (expected.Status, expected.Period, expected.StandingDecision));
            Assert.Equal((raise.PeriodNumber, raise.DueDate, raise.StandingDecision), (expected.Period, expected.DueDate, expected.StandingDecision));
            Assert.Equal(["period:1/instruction", "period:1/due"], expected.Tasks.Select(t => t.MemberKey));
            Assert.Equal(
                plan.Intents.OfType<CreateTaskIntent>().Select(t => (t.MemberKey, t.TypeCode, (LocalDate?)t.DueDate, t.Alternative)),
                expected.Tasks.Select(t => (t.MemberKey, t.TypeCode, (LocalDate?)t.DueDate, t.Alternative)));
            Assert.Empty(expected.Review);
        }

        string Fingerprint() => RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = PatentSlot,
            ReleaseContentHash = "sha256:" + new string('a', 64),
            Facts = Snapshot(facts),
            RecordedDate = null,
            Period = first.Period,
            PeriodOutcome = RenewalPeriodOutcome.NoOutcome,
            History = RenewalHistory.Of([]),
            ParentHistoryUnreadable = false,
        }).Value!;
        Assert.NotNull(Fingerprint());
        Assert.Equal(Fingerprint(), Fingerprint());
    }

    [Fact(DisplayName = "The dates a stand-in stands on are the dates every catalog, the drafts' too, says its Action records, for exactly the five milestones")]
    public void Milestones_AgreeWithTheCatalog()
    {
        Assert.Equal(
            ["ASSET.FILING.RECORDED", "ASSET.GRANT.RECORDED", "ASSET.NATIONAL_PHASE_ENTRY.RECORDED", "ASSET.REGISTRATION.RECORDED", "US.PAT.GRANTED"],
            ExpectedRenewal.Milestones.Keys);
        var types = new[] { RepoPath("content", "docketing", "catalog"), RepoPath("content", "docketing", "drafts", "catalog") }
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.json"))
            .SelectMany(file => JsonNode.Parse(File.ReadAllText(file))!["actionTypes"]?.AsArray() ?? [])
            .ToLookup(type => type!["code"]!.GetValue<string>(), type => type!["recordsFact"]?.GetValue<string>(), StringComparer.Ordinal);
        Assert.All(ExpectedRenewal.Milestones, m =>
        {
            Assert.NotEmpty(types[m.Key]);
            Assert.All(types[m.Key], fact => Assert.Equal(m.Value, fact));
        });
    }

    // ── rights with no start Action, and the first application (task 405ak) ─────────────────────────────────────────

    /// <summary>A right of the authored annuity drafts: a German national application unless the test says otherwise.</summary>
    private static Dictionary<string, FactValue> Annuity(string office, string filingType, string stage, string lifecycle = "PENDING") => Patent(null)
        .With("asset.office.st3Code", office).With("asset.filingType.code", filingType).With("asset.status.stageCode", stage).With("asset.status.lifecycle", lifecycle);

    private static readonly Lazy<IReadOnlyList<JsonObject>> Drafts = new(() =>
        EveryRenewalRule().Where(r => r.Where.Contains("authored", StringComparison.Ordinal)).Select(r => r.Rule).ToList());

    private static ExpectedRenewalResult OfDrafts(Dictionary<string, FactValue> facts, string slot, string asOf) => Slot(ExpectedRenewal.For(Right(facts, Drafts.Value, Date(asOf))), slot);

    [Fact(DisplayName = "405ak: a loaded right with a filing, an entry or a grant and no Action gets the renewal plan of its Action, one answer for the slot")]
    public void LoadedRight_IsPlannedFromItsFacts()
    {
        // A German application, from its filing: year 3 is due at the end of the month of the second anniversary.
        var filed = OfDrafts(Annuity("DE", "XX-PAT-APP", "FILED").With("asset.dates.filing", Day("2024-03-15")), "DE-PAT-ANNUITY", "2025-01-10");
        Assert.Equal((ExpectedRenewalStatus.Planned, "DE-PAT-ANNUITY", 3, Date("2024-03-15"), Date("2026-03-31")), (filed.Status, filed.RuleKey, filed.Period, filed.BaseDate, filed.DueDate));

        // A German national phase, from its entry: counted from the PCT filing date, never the entry.
        var entered = OfDrafts(
            Annuity("DE", "XX-PAT-NP", "FILED").With("asset.dates.filing", Day("2024-09-20")).With("asset.dates.nationalPhaseEntry", Day("2024-09-20")).With("asset.dates.earliestPriority", Day("2022-03-20"))
                .Without("asset.parent").With("asset.parent.filingTypeCode", "WO-PAT-PCT").With("asset.parent.dates.filing", Day("2023-03-15")),
            "DE-PAT-ANNUITY", "2024-10-01");
        Assert.Equal((ExpectedRenewalStatus.Planned, "DE-PAT-ANNUITY-PCT", 3, Date("2023-03-15"), Date("2025-03-31")), (entered.Status, entered.RuleKey, entered.Period, entered.BaseDate, entered.DueDate));

        // A UK patent, from its grant.
        var granted = OfDrafts(Annuity("GB", "XX-PAT-APP", "GRANTED", "IN_FORCE").With("asset.dates.filing", Day("2021-03-15")).With("asset.dates.grant", Day("2023-06-10")), "GB-PAT-ANNUITY", "2023-06-10");
        Assert.Equal((ExpectedRenewalStatus.Planned, "GB-PAT-ANNUITY", 5, Date("2025-03-31")), (granted.Status, granted.RuleKey, granted.Period, granted.DueDate));
        Assert.Equal(("period:5/due", "TASK.PAY_ANNUAL_MAINTENANCE_FEE"), (Assert.Single(granted.Tasks).MemberKey, granted.Tasks[0].TypeCode));
    }

    [Fact(DisplayName = "405ak: without the date the answer is as before: missing when the right must have it, not started when the milestone has not happened; a pending right has been filed, and one in the national phase has entered it")]
    public void LoadedRight_WithoutTheDate()
    {
        const string asOf = "2025-01-10";
        var (application, entry) = (Annuity("DE", "XX-PAT-APP", "FILED"), Annuity("DE", "XX-PAT-NP", "FILED")
            .Without("asset.parent").With("asset.parent.filingTypeCode", "WO-PAT-PCT").With("asset.parent.dates.filing", Day("2023-03-15")).With("asset.dates.earliestPriority", Day("2022-03-20")));
        foreach (var (facts, fact) in new[] { (application, "asset.dates.filing"), (entry, "asset.dates.nationalPhaseEntry") })
        {
            foreach (var lifecycle in new[] { "PENDING", "IN_FORCE" })
            {
                var missing = OfDrafts(facts.With("asset.status.lifecycle", lifecycle), "DE-PAT-ANNUITY", asOf);
                Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact, missing);
                Assert.Equal([fact], missing.MissingFacts);
            }

            Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.NotStarted, OfDrafts(facts.With("asset.status.lifecycle", "PLANNED"), "DE-PAT-ANNUITY", asOf));
        }

        // A UK application that is pending: no fee before the grant. In force without a grant date, the date is missing.
        var british = Annuity("GB", "XX-PAT-APP", "FILED").With("asset.dates.filing", Day("2021-03-15"));
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.NotStarted, OfDrafts(british, "GB-PAT-ANNUITY", asOf));
        Assert.Equal(["asset.dates.grant"], OfDrafts(british.With("asset.status.lifecycle", "IN_FORCE"), "GB-PAT-ANNUITY", asOf).MissingFacts);

        // The scope is read first here too.
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.ScopeOff, OfDrafts(application.With("asset.renewalScope.code", "OFF"), "DE-PAT-ANNUITY", asOf));
    }

    [Fact(DisplayName = "405ak: in a slot several milestones start, the reason is the one of the milestone whose rule matches the right, never that another one's does not")]
    public void SeveralMilestones_TheMatchingRuleSaysWhy()
    {
        // The German slot starts from a filing, an entry or a grant. The part of a European patent has all three dates' rules asked and matches the grant's.
        var part = Annuity("DE", "XX-PAT-VAL", "GRANTED", "IN_FORCE").With("asset.dates.filing", Day("2020-03-15")).With("asset.dates.grant", Day("2023-06-10"))
            .Without("asset.parent").With("asset.parent.filingTypeCode", "EP-PAT-APP").With("asset.parent.dates.filing", Day("2020-03-15"))
            .With(IpFactDocument.FirstApplicationFilingTypeFact, "EP-PAT-APP").With(IpFactDocument.FirstApplicationFilingDateFact, Day("2020-03-15"));
        Assert.Equal((ExpectedRenewalStatus.Planned, "DE-PAT-ANNUITY-VALIDATION"), (OfDrafts(part, "DE-PAT-ANNUITY", "2023-06-10").Status, OfDrafts(part, "DE-PAT-ANNUITY", "2023-06-10").RuleKey));
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.Abandoned, OfDrafts(part.Recorded(5, null), "DE-PAT-ANNUITY", "2023-06-10"));
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.SeriesComplete, OfDrafts(part.Recorded(20, 20), "DE-PAT-ANNUITY", "2023-06-10"));

        // Must not fire: no rule matches a divisional.
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.RuleNotMatched, OfDrafts(part.With("asset.filingType.code", "XX-PAT-DIV"), "DE-PAT-ANNUITY", "2023-06-10"));
    }

    [Fact(DisplayName = "405ak: a right with no known country is not started only when no rule that may cover it has a date to start from")]
    public void UnknownCountry_AsksTheMilestonesOfTheRulesThatMayCoverIt()
    {
        var pending = Annuity("DE", "XX-PAT-APP", "FILED").With("asset.dates.filing", Day("2024-03-15")).With("asset.office.st3Code", FactValue.Null);

        // The curated rules start from a grant or a registration: as before.
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.NotStarted, Assert.Single(ExpectedRenewal.For(Right(pending))));

        // With rules that start from the filing it may have a fee due.
        Assert.Equal(["asset.office.st3Code"], Assert.Single(ExpectedRenewal.For(Right(pending, Drafts.Value))).MissingFacts);
    }

    [Fact(DisplayName = "405ak: the UK part of a European patent that came through the PCT counts from the PCT filing date; when the PCT application is not recorded, or the chain is incomplete, the answer says so, and nothing is planned from the entry")]
    public void PartOfAEuroPctPatent_CountsFromThePctFilingDate()
    {
        ExpectedRenewalResult Expected(Dictionary<string, FactValue> facts) => Slot(ExpectedRenewal.For(Right(facts, [EuroPctRule()], Date("2024-10-01"))), EuroPctSlot);

        var planned = Expected(EuroPctPart("2021-06-15"));
        Assert.Equal((ExpectedRenewalStatus.Planned, 5), (planned.Status, planned.Period));
        Assert.Equal((Date("2021-06-15"), Date("2025-06-30"), Date("2025-12-31")), (planned.BaseDate, planned.DueDate, planned.GraceEnd));

        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.FirstApplicationTypeNotCounted, Expected(EuroPctPart(null)));

        // Any ancestor without a filing type or a date: the first application is not known, and its fact is named.
        foreach (var edit in new Action<JsonObject>[]
        {
            json => json["parentChain"]![0]!["filingTypeCode"] = null,
            json => json["parentChain"]![1]!["filingDate"] = null,
            json => json["parentChain"] = new JsonArray(),
        })
        {
            var result = Expected(EuroPctPart("2021-06-15", edit));
            Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact, result);
            Assert.Equal([IpFactDocument.FirstApplicationFilingTypeFact], result.MissingFacts);
        }
    }

    [Fact(DisplayName = "405ah: a series that starts from the grant or the filing of a right outside the US is planned, for a period the right already has too; the release's catalog has every milestone, with its date")]
    public void AnyStart_PlansEverySeries()
    {
        var actions = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoPath("content", "docketing", "releases"), "2027.Q1-full-draft2", "bundle.json")))!["artifacts"]!.AsArray()
            .Where(a => a!["kind"]!.GetValue<string>() == "catalog").SelectMany(a => a!["content"]!["actionTypes"]?.AsArray() ?? []).ToList();
        Assert.All(ExpectedRenewal.Milestones, m => Assert.Contains(actions,
            a => a!["code"]!.GetValue<string>() == m.Key && a["recordsFact"]?.GetValue<string>() == m.Value));

        foreach (var (office, date, rule) in new[] { ("TW", "asset.dates.grant", "TW-DES-C2169"), ("SA", "asset.dates.filing", "SA-DES-C2222") })
        {
            var facts = Patent(null).With("asset.office.st3Code", office).With("asset.ipType", "DESIGN").With("asset.filingType.code", "XX-DES-APP")
                .With(date, Day("2024-03-01")).With("asset.renewal.openPeriodNumber", Whole(1));
            var context = Right(facts, ReleaseRules("2027.Q1-full-draft2"));

            var planned = Assert.Single(ExpectedRenewal.For(context), r => r.Status == ExpectedRenewalStatus.Planned);
            Assert.Equal((rule, 1), (planned.RuleKey, planned.Period));
        }
    }

    [Fact(DisplayName = "405ah: a planned period names the rule version and the content it was planned with; one that is not planned names none")]
    public void PlannedPeriod_NamesItsRuleVersion()
    {
        var context = Right(Patent("2023-08-15").With("asset.renewal.openPeriodNumber", Whole(1)));
        var rule = context.Rules.Single(r => r.Document.RuleKey == "US-PAT-MAINT-FEE");

        var fee = Slot(ExpectedRenewal.For(context), PatentSlot);
        Assert.Equal((rule.Document.RuleKey, rule.Document.Version, rule.ContentHash), (fee.Rule!.RuleKey, fee.Rule.Version, fee.Rule.ContentHash));
        Assert.Equal(Date("2027-08-16"), fee.GraceEnd);

        Assert.Null(Of(Patent(null).With("asset.status.lifecycle", "PENDING"), PatentSlot).Rule);
    }

    [Theory(DisplayName = "405am: with a record inside the payment after a late UK grant, the rule of the grant and the rule of a payment each plan the same rest of it, one rule for each Action, and it is the period the right should have")]
    [InlineData(5, 6, 7)]
    [InlineData(6, 7, null)]
    public void RestOfThePaymentAfterTheGrant_IsOneAnswer(int recorded, int period, int? through)
    {
        var facts = Annuity("GB", "XX-PAT-APP", "GRANTED", "IN_FORCE").With("asset.dates.filing", Day("2018-09-20")).With("asset.dates.grant", Day("2024-07-01")).Recorded(recorded, recorded);
        (int, int?, LocalDate, LocalDate?) expected = (period, through, Date("2024-10-31"), Date("2025-04-30"));

        var result = OfDrafts(facts, "GB-PAT-ANNUITY", "2024-10-15");
        Assert.Equal(expected, (result.Period!.Value, result.ThroughPeriod, result.DueDate!.Value, result.GraceEnd));

        var rules = Drafts.Value.Select(Compile).ToList();
        foreach (var (action, rule) in new[] { ("ASSET.GRANT.RECORDED", "GB-PAT-ANNUITY"), ("COMPLETION.PAY_ANNUAL_MAINTENANCE_FEE", "GB-PAT-ANNUITY-NEXT") })
        {
            var right = Right(facts, asOf: Date("2024-10-15"));
            var raise = Assert.Single(Evaluator.Evaluate(new EvaluationContext
            {
                Action = Action(action, Date("2024-10-10")),
                Facts = right.Facts,
                Rules = rules,
                Calendars = right.Calendars,
                Settings = right.Settings,
                AsOf = right.AsOf,
                CalendarKnownAt = right.CalendarKnownAt,
            }).Intents.OfType<RaiseRenewalIntent>());
            Assert.Equal(rule, raise.Rule.RuleKey);
            Assert.Equal(expected, (raise.PeriodNumber, raise.ThroughPeriodNumber, raise.DueDate, raise.GraceEnd));
        }
    }

    // ── the series whose first period a date decides (task 405am) ──────────────────────────────────────────────────

    /// <summary>The German part of a European patent filed 2018-03-15: granted on <paramref name="grant"/>, its first year is the first one that begins on or after that day.</summary>
    private static Dictionary<string, FactValue> GermanPart(string grant, string filed = "2018-03-15") => Annuity("DE", "XX-PAT-VAL", "GRANTED", "IN_FORCE")
        .With("asset.dates.filing", Day(filed)).With("asset.dates.grant", Day(grant))
        .Without("asset.parent").With("asset.parent.filingTypeCode", "EP-PAT-APP").With("asset.parent.dates.filing", Day(filed))
        .With(IpFactDocument.FirstApplicationFilingTypeFact, "EP-PAT-APP").With(IpFactDocument.FirstApplicationFilingDateFact, Day(filed));

    private static string Series(ExpectedRenewalResult result) =>
        string.Join(" ", result.Series.Select(p => p.Period + (p.ThroughPeriod == p.Period ? "" : "-" + p.ThroughPeriod) + ":" + (p.LastPayableDay is { } day ? Iso(day) : "not known")));

    [Theory(DisplayName = "405am S8-2: a series whose first year a date decides names its years from the first one to the expected one, whatever is recorded, with the last day of each")]
    [InlineData("2025-10-15", null, null, 9)]
    [InlineData("2025-10-15", null, 9, 9)]
    [InlineData("2025-04-10", 7, null, 8)]
    [InlineData("2028-01-10", 10, null, 11)]
    [InlineData("2022-02-10", null, null, 5)]
    public void SeriesFrom_IsTheFirstYearOfTheSeries(string asOf, int? recorded, int? open, int period)
    {
        var right = GermanPart("2022-02-10").Recorded(recorded, recorded).With("asset.renewal.openPeriodNumber", Whole(open));
        var result = OfDrafts(right, "DE-PAT-ANNUITY", asOf);
        Assert.Equal((ExpectedRenewalStatus.Planned, period, 5), (result.Status, result.Period, result.SeriesFrom));
        Assert.Equal(string.Join(" ", Enumerable.Range(5, period - 4).Select(year => year + ":" + (2017 + year) + "-09-30")), Series(result));
    }

    [Fact(DisplayName = "405am S8-2: a complete series names every year to its last one, recorded or not; one another rule goes on with names those before it")]
    public void SeriesFrom_WithNoYearLeft()
    {
        var old = GermanPart("2021-03-08", "2003-03-15");
        foreach (var facts in new[] { old, old.Recorded(20, 20), old.NotPayable(20) })
        {
            var ended = OfDrafts(facts, "DE-PAT-ANNUITY", "2023-10-15");
            Assert.Equal((ExpectedRenewalCodes.SeriesComplete, 19, "19:2021-09-30 20:2022-09-30"), (ended.Code, ended.SeriesFrom, Series(ended)));
        }

        // Granted before the rule's versions are in force: the cycle itself says so, with the same series.
        var before = Variant(AuthoredRule("DE-PAT-ANNUITY-VALIDATION"), "TEST-DE-LATER", r => r["effective"]!["from"] = "2023-01-01");
        var asked = Assert.Single(ExpectedRenewal.For(Right(old, [before], Date("2023-10-15"))));
        Assert.Equal((ExpectedRenewalCodes.SeriesComplete, "19:2021-09-30 20:2022-09-30"), (asked.Code, Series(asked)));

        // Year 8 is due 2025-03-31, a date this rule leaves to another one.
        var bounded = Variant(AuthoredRule("DE-PAT-ANNUITY-VALIDATION"), "TEST-DE-BOUNDED", r => r["cycle"]!["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2025-01-01" });
        var outside = Assert.Single(ExpectedRenewal.For(Right(GermanPart("2022-02-10").Recorded(7, 7), [bounded], Date("2025-04-10"))));
        Assert.Equal((ExpectedRenewalCodes.OutsideRuleRange, 5, "5:2022-09-30 6:2023-09-30 7:2024-09-30"), (outside.Code, outside.SeriesFrom, Series(outside)));
    }

    [Fact(DisplayName = "405am S8-2: years paid together are one period of the series")]
    public void SeriesFrom_WithYearsPaidTogether()
    {
        var blocks = Variant(AuthoredRule("DE-PAT-ANNUITY-VALIDATION"), "TEST-DE-BLOCKS", r => r["cycle"]!["termsPerBlock"] = 3);
        var result = Assert.Single(ExpectedRenewal.For(Right(GermanPart("2022-02-10").Recorded(7, 7), [blocks], Date("2025-04-10"))));
        Assert.Equal((8, 10, 5, "5-7:2022-09-30 8-10:2025-09-30"), (result.Period, result.ThroughPeriod, result.SeriesFrom, Series(result)));
    }

    [Fact(DisplayName = "405am S8-3: no series for a rule whose first period no date decides, a reinstated right's among them, and with nothing planned")]
    public void SeriesFrom_MustNotBeSet()
    {
        var part = GermanPart("2022-02-10");
        var reinstated = Patent("2016-02-16").Recorded(1, 1).With("asset.renewal.reinstatement.hasDesignItemRows", FactValue.OfBoolean(false))
            .With("asset.renewal.reinstatement.reinstatedOn", Day("2026-11-01")).With("asset.renewal.reinstatement.skippedThroughPeriod", FactValue.Null);
        foreach (var (result, code) in new[]
        {
            (Of(Patent("2020-02-18").Recorded(1, 1), PatentSlot), ExpectedRenewalCodes.Planned),
            (Of(reinstated, PatentSlot), ExpectedRenewalCodes.Planned),
            (Of(Patent("2005-02-15"), PatentSlot), ExpectedRenewalCodes.SeriesComplete),
            (OfDrafts(Annuity("DE", "XX-PAT-APP", "FILED").With("asset.dates.filing", Day("2018-03-15")), "DE-PAT-ANNUITY", "2025-10-15"), ExpectedRenewalCodes.Planned),
            (OfDrafts(part.Recorded(9, 8), "DE-PAT-ANNUITY", "2025-10-15"), ExpectedRenewalCodes.Abandoned),
            (OfDrafts(part.With("asset.renewalScope.code", "OFF"), "DE-PAT-ANNUITY", "2025-10-15"), ExpectedRenewalCodes.ScopeOff),
            (OfDrafts(part.With("asset.dates.grant", FactValue.Null), "DE-PAT-ANNUITY", "2025-10-15"), ExpectedRenewalCodes.MissingFact),
        })
        {
            Assert.Equal((code, null), (result.Code, result.SeriesFrom));
            Assert.Empty(result.Series);
        }

        Assert.NotEmpty(Of(reinstated, PatentSlot).PassedOver); // passed over, and still no series
    }

    // ── no period, always with a reason ─────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> NothingDue() => new()
    {
        { "abandoned", ExpectedRenewalCodes.Abandoned },
        { "last fee recorded", ExpectedRenewalCodes.SeriesComplete },
        { "every fee past, none recorded", ExpectedRenewalCodes.SeriesComplete },
        { "another filing type", ExpectedRenewalCodes.RuleNotMatched },
        { "scope off", ExpectedRenewalCodes.ScopeOff },
        { "not at a start stage", ExpectedRenewalCodes.NotStarted },
        { "not granted yet", ExpectedRenewalCodes.NotStarted },
    };

    [Theory(DisplayName = "Nothing is due: each reason has its own code")]
    [MemberData(nameof(NothingDue))]
    public void NothingDue_GivesItsCode(string right, string code)
    {
        var facts = right switch
        {
            "abandoned" => Patent("2020-02-18").Recorded(1, null),
            "last fee recorded" => Patent("2016-02-16").Recorded(3, 3),
            "every fee past, none recorded" => Patent("2005-02-15"),
            "another filing type" => Patent("2023-08-15").With("asset.filingType.code", "US-PAT-PLANT"),
            "scope off" => Patent("2023-08-15").With("asset.renewalScope.code", "OFF"),
            "not at a start stage" => Patent("2023-08-15").With("asset.status.stageCode", "LAPSED"),
            "not granted yet" => Patent(null).With("asset.status.lifecycle", "PENDING"),
            _ => throw new ArgumentOutOfRangeException(nameof(right)),
        };

        Reason(ExpectedRenewalStatus.NothingDue, code, Of(facts, PatentSlot));
    }

    [Theory(DisplayName = "With the scope off nothing is due, whatever else is missing or does not match: the scope is read first, as the planner reads it")]
    [InlineData("asset.dates.grant", false)]
    [InlineData("asset.dates.grant", true)]
    [InlineData("asset.renewal.lastPaidPeriod", false)]
    [InlineData("asset.renewalInstruction.code", false)]
    [InlineData("asset.filingType.code", false)]
    [InlineData("asset.office.st3Code", false)]
    [InlineData("asset.ipType", true)]
    public void ScopeOff_BeforeAMissingFact(string fact, bool isNull)
    {
        var facts = isNull ? Patent("2023-08-15").With(fact, FactValue.Null) : Patent("2023-08-15").Without(fact);
        Assert.Contains(ExpectedRenewal.For(Right(facts)), answer => answer.Code == ExpectedRenewalCodes.MissingFact);
        Assert.All(ExpectedRenewal.For(Right(facts.With("asset.renewalScope.code", "OFF"))), answer => Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.ScopeOff, answer));
    }

    [Theory(DisplayName = "Could not plan: a scope that is none of the three the engine knows is said, never taken as off, also where no rule covers the right or a fact is missing")]
    [InlineData("UNKNOWN")]
    [InlineData("off")]
    [InlineData("")]
    public void UnknownScope_IsNotOff(string scope)
    {
        var right = Patent("2023-08-15").With("asset.renewalScope.code", scope);
        foreach (var facts in new[] { right, right.With("asset.dates.grant", FactValue.Null), right.Without("asset.office.st3Code"), right.With("asset.office.st3Code", "EP"), right.With("asset.status.stageCode", "LAPSED") })
        {
            Assert.All(ExpectedRenewal.For(Right(facts)), answer => Reason(ExpectedRenewalStatus.CouldNotPlan, "scope_not_known", answer));
        }

        // Must not fire: the codes it knows, and a scope that is not there, which is a missing fact.
        Assert.Equal(1, Of(right.With("asset.renewalScope.code", "ENGINE_MANAGED"), PatentSlot).Period);
        Assert.Equal(1, Of(right.With("asset.renewalScope.code", "MONITOR_ONLY"), PatentSlot).Period);
        foreach (var none in new[] { right.Without("asset.renewalScope.code"), right.With("asset.renewalScope.code", FactValue.Null) })
        {
            Assert.Equal(["asset.renewalScope.code"], Of(none, PatentSlot).MissingFacts);
        }
    }

    [Fact(DisplayName = "Nothing is due: a period outside the rule's range has its own code")]
    public void OutsideRuleRange_GivesItsCode()
    {
        var rule = ContentRule("US-PAT-MAINT-FEE");
        rule["cycle"]!["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2026-12-31" };
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.OutsideRuleRange, Of(Patent("2023-08-15"), PatentSlot, [rule]));
    }

    [Theory(DisplayName = "Nothing is due: a right with no rule for its country or type gives the one answer no_rule")]
    [InlineData("EP", "PATENT")]
    [InlineData("US", "DESIGN")]
    public void NoRule_GivesItsCode(string office, string ipType)
    {
        var result = Assert.Single(ExpectedRenewal.For(Right(Patent("2023-08-15").With("asset.office.st3Code", office).With("asset.ipType", ipType))));
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.NoRule, result);
        Assert.Null(result.Slot);
    }

    // ── no renewal rule applies (task 405am) ────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "405am: no renewal rule applies to a right no rule covers, or whose country has rules and none matches it")]
    [InlineData("IT", "XX-PAT-VAL", "no_rule")]
    [InlineData("CN", "XX-PAT-APP", "no_rule")]
    [InlineData("DE", "XX-PAT-DIV", "rule_not_matched")]
    [InlineData("US", "US-PAT-PLANT", "rule_not_matched")]
    public void NoRuleApplies_WhenEverySlotSaysSo(string office, string filingType, string code)
    {
        var results = ExpectedRenewal.For(Right(Annuity(office, filingType, "GRANTED", "IN_FORCE").With("asset.dates.filing", Day("2020-03-15")).With("asset.dates.grant", Day("2023-08-15")), [.. Drafts.Value, .. RenewalRules()]));

        Assert.All(results, result => Reason(ExpectedRenewalStatus.NothingDue, code, result));
        Assert.True(ExpectedRenewal.NoRuleApplies(results));
    }

    [Fact(DisplayName = "405am: a rule applies as soon as one slot gives anything else: a period, a decided reason, or a missing fact beside slots whose rules do not match")]
    public void NoRuleApplies_IsFalseForAMix()
    {
        void Mix(string code, Dictionary<string, FactValue> facts)
        {
            var results = ExpectedRenewal.For(Right(facts));
            Assert.Contains(results, result => result.Code == ExpectedRenewalCodes.RuleNotMatched);
            Assert.Contains(results, result => result.Code == code);
            Assert.False(ExpectedRenewal.NoRuleApplies(results), code);
        }

        Mix(ExpectedRenewalCodes.Planned, Patent("2023-08-15"));
        Mix(ExpectedRenewalCodes.Abandoned, Patent("2020-02-18").Recorded(2, 1));
        Mix(ExpectedRenewalCodes.SeriesComplete, Patent("2010-02-16").Recorded(3, 3));
        Mix(ExpectedRenewalCodes.NotStarted, Patent(null).With("asset.status.lifecycle", "PENDING").With("asset.status.stageCode", "FILED"));
        Mix(ExpectedRenewalCodes.MissingFact, Patent("2023-08-15").Without("asset.renewal.lastPaidPeriod"));
    }

    [Fact(DisplayName = "405am: the filing types that owe no renewal fee are these three, each a patent type of the reference data, with a reason and a source")]
    public void FilingTypesWithoutRenewalFee_AreAClosedList()
    {
        Assert.Equal(["US-PAT-PLANT", "US-PAT-PROV", "WO-PAT-PCT"], ExpectedRenewal.FilingTypesWithoutRenewalFee.Keys);

        const int Patents = 659490000;
        var types = JsonNode.Parse(File.ReadAllText(RepoPath("scripts", "seed-data", "reference", "sprk_ipfilingtype_ref.json")))!["rows"]!.AsArray()
            .ToDictionary(row => row!["sprk_code"]!.GetValue<string>(), row => row!["sprk_iptype"]!.GetValue<int>(), StringComparer.Ordinal);
        Assert.All(ExpectedRenewal.FilingTypesWithoutRenewalFee, entry =>
        {
            Assert.Equal(Patents, types[entry.Key]);
            Assert.Matches("U\\.S\\.C\\.|Rule 96", entry.Value);
        });
    }

    [Theory(DisplayName = "Could not plan: a missing fact is named, and is never 'nothing due'")]
    [InlineData("asset.dates.grant")]
    [InlineData("asset.status.stageCode")]
    [InlineData("asset.renewal.lastPaidPeriod")]
    [InlineData("asset.renewalInstruction.code")]
    [InlineData("asset.filingType.code")]
    [InlineData("asset.entitySize")]
    public void MissingFact_IsNamed(string fact)
    {
        var result = Of(Patent("2023-08-15").Without(fact), PatentSlot);
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact, result);
        Assert.Equal([fact], result.MissingFacts);
    }

    [Fact(DisplayName = "Could not plan: a document that leaves the renewal history out and says so gives the missing facts, never 'no history'; a null history plans the first period")]
    public void DocumentWithoutHistory_IsNotNoHistory()
    {
        ExpectedRenewalResult Expected(Action<JsonObject> change)
        {
            var json = JsonNode.Parse(File.ReadAllText(RepoPath("content", "docketing", "golden", "facts", "renewal-due-trademark-us.json")))!.AsObject();
            json["contractVersion"] = "1.7.0";
            change(json);
            using var document = JsonDocument.Parse(json.ToJsonString());
            var read = IpFactDocument.Read(document.RootElement).Facts;
            return Of(read.Names.ToDictionary(name => name, name => read.TryGet(name, out var value) ? value : FactValue.Null, StringComparer.Ordinal), TrademarkSlot);
        }

        var left = Expected(json =>
        {
            json.Remove("renewal");
            json["unavailableFacts"] = new JsonArray("renewal");
        });
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact, left);
        Assert.Equal(["asset.renewal.lastPaidPeriod", "asset.renewal.lastRecordedPeriod", "asset.renewal.openPeriodNumber"], left.MissingFacts.Order(StringComparer.Ordinal));
        Assert.Null(left.Period);

        // No renewal yet.
        Assert.Equal((ExpectedRenewalStatus.Planned, 1), (Expected(json => json["renewal"] = null).Status, Expected(json => json["renewal"] = null).Period));
    }

    [Fact(DisplayName = "Could not plan: a right in force with an empty grant date, or an empty date and no known lifecycle, lacks the date")]
    public void InForceWithNoDate_LacksTheDate()
    {
        Assert.Equal(["asset.dates.grant"], Of(Patent(null), PatentSlot).MissingFacts);
        Assert.Equal(["asset.dates.grant"], Of(Patent(null).With("asset.status.lifecycle", FactValue.Null), PatentSlot).MissingFacts);
    }

    [Fact(DisplayName = "Could not plan: with no known country no rule can be ruled out, so the country is missing; before any milestone nothing is due")]
    public void UnknownCountry_IsNotNoRule()
    {
        var result = Assert.Single(ExpectedRenewal.For(Right(Patent("2023-08-15").With("asset.office.st3Code", FactValue.Null))));
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact, result);
        Assert.Equal(["asset.office.st3Code"], result.MissingFacts);

        var planned = Patent(null).With("asset.office.st3Code", FactValue.Null).With("asset.status.lifecycle", "PLANNED");
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.NotStarted, Assert.Single(ExpectedRenewal.For(Right(planned))));
    }

    [Fact(DisplayName = "Could not plan: a right whose date is before every rule version still says a fact is missing, or that it was abandoned")]
    public void DateBeforeTheRuleVersions_KeepsItsReason()
    {
        // US-TM-RENEWAL is in force from 1999-10-30 on the date of the period; a registration of 1985 plans through its period's date.
        var old = Trademark("1985-05-14");
        var planned = Of(old, TrademarkSlot);
        Assert.Equal((5, Date("2035-05-14")), (planned.Period, planned.DueDate));

        var missing = Of(old.Without("asset.renewalInstruction.code"), TrademarkSlot);
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact, missing);
        Assert.Equal(["asset.renewalInstruction.code"], missing.MissingFacts);
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.Abandoned, Of(old.Recorded(3, 2), TrademarkSlot));
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.ScopeOff, Of(old.With("asset.renewalScope.code", "OFF"), TrademarkSlot));
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.NotStarted, Of(old.With("asset.status.stageCode", "FILED"), TrademarkSlot));
    }

    [Fact(DisplayName = "Could not plan goes before nothing due: between two rules of one slot, and between the two milestones that start one slot")]
    public void CouldNotPlan_BeforeNothingDue()
    {
        // The first rule decides that the period is not its own; the second cannot be evaluated.
        var decided = Variant(ContentRule("US-PAT-MAINT-FEE"), "A-DECIDED", r => r["cycle"]!["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2026-12-31" });
        var defect = Variant(ContentRule("US-PAT-MAINT-FEE"), "B-DEFECT", r => r["cycle"]!["granularity"] = "class");
        foreach (var rule in new[] { decided, defect })
        {
            rule["hitPolicy"] = "Collect";
        }

        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.ContentDefect, Of(Patent("2023-08-15"), PatentSlot, [decided, defect]));
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.OutsideRuleRange, Of(Patent("2023-08-15"), PatentSlot, [decided]));

        // One slot started by the registration, whose series is over, and by the grant, whose date the right in force lacks.
        var byRegistration = Variant(ContentRule("US-PAT-MAINT-FEE"), "BY-REGISTRATION", r =>
        {
            r["match"]!["trigger"] = "ASSET.REGISTRATION.RECORDED";
            r["cycle"]!["base"]!["fact"] = "asset.dates.registration";
        });
        var right = Patent(null).With("asset.dates.registration", Day("2005-02-15"));
        Reason(ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.SeriesComplete, Of(right, PatentSlot, [byRegistration]));
        var both = Of(right, PatentSlot, [byRegistration, ContentRule("US-PAT-MAINT-FEE")]);
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact, both);
        Assert.Equal(["asset.dates.grant"], both.MissingFacts);
    }

    [Fact(DisplayName = "Could not plan: two matching rules, content that cannot be evaluated and a date outside the calendar each have their own code")]
    public void OtherFailures_GiveTheirCodes()
    {
        var twin = Variant(ContentRule("US-PAT-MAINT-FEE"), "US-PAT-MAINT-FEE-TWIN");
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.HitPolicyConflict, Of(Patent("2023-08-15"), PatentSlot, [ContentRule("US-PAT-MAINT-FEE"), twin]));

        // The same two rules both planning (Collect) are two periods for one slot: still not one answer.
        var both = new[] { ContentRule("US-PAT-MAINT-FEE"), twin };
        foreach (var rule in both)
        {
            rule["hitPolicy"] = "Collect";
        }

        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.HitPolicyConflict, Of(Patent("2023-08-15"), PatentSlot, both));

        var perClass = ContentRule("US-PAT-MAINT-FEE");
        perClass["cycle"]!["granularity"] = "class";
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.ContentDefect, Of(Patent("2023-08-15"), PatentSlot, [perClass]));

        // A rule that reads a fact the inputs fingerprint does not count plans a period nobody could compare later: the rule and the fact are named.
        var uncounted = ContentRule("US-PAT-MAINT-FEE");
        uncounted["match"]!["tests"]!.AsArray().Add(new JsonObject { ["attr"] = "asset.claimsCount", ["test"] = "isNull", ["value"] = true });
        var refused = Of(Patent("2023-08-15").With("asset.claimsCount", FactValue.Null), PatentSlot, [uncounted]);
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.FactNotCounted, refused);
        Assert.Equal("US-PAT-MAINT-FEE", refused.RuleKey);
        Assert.Equal(["asset.claimsCount"], refused.MissingFacts);

        // Registered 2028: due 2038, past the calendar's last covered day.
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.OutsideCalendarCoverage, Of(Trademark("2028-03-01"), TrademarkSlot));
    }
}
