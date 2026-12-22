using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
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
        Assert.Equal(code == ExpectedRenewalCodes.MissingFact, result.MissingFacts.Count > 0);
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

    [Fact(DisplayName = "A reissue counts from the original patent and its paid fees")]
    public void Reissue_CountsFromTheOriginal()
    {
        var fee = Of(Reissue("2024-06-04", "2020-02-18").With("asset.parent.lastPaidPeriod", Whole(1)), ReissueSlot);
        Assert.Equal((2, Date("2020-02-18"), Date("2027-08-18")), (fee.Period, fee.BaseDate, fee.DueDate));
    }

    [Fact(DisplayName = "Do not renew gives both sides of the period, each Task marked with its side")]
    public void DoNotRenew_BothSides()
    {
        var fee = Of(Patent("2023-08-15").With("asset.renewalInstruction.code", "DO_NOT_RENEW"), PatentSlot);
        Assert.Equal(
            [("period:1/do-not-pay", (PlanAlternative?)PlanAlternative.DoNotPayRecord), ("period:1/due", PlanAlternative.OpenTasks)],
            fee.Tasks.Select(t => (t.MemberKey, t.Alternative)));
    }

    [Fact(DisplayName = "The dates a stand-in stands on are the dates the catalog says its Action records, for exactly the two milestones")]
    public void Milestones_AgreeWithTheCatalog()
    {
        Assert.Equal(["ASSET.REGISTRATION.RECORDED", "US.PAT.GRANTED"], ExpectedRenewal.Milestones.Keys);
        Assert.All(ExpectedRenewal.Milestones, m => Assert.Equal(m.Value, Catalog.FindActionType(m.Key)!.RecordsFact));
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

        // Registered 2028: due 2038, past the calendar's last covered day.
        Reason(ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.OutsideCalendarCoverage, Of(Trademark("2028-03-01"), TrademarkSlot));
    }
}
