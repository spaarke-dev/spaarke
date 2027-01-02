using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.RenewalFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Task 405k (uac-r2 ruling 2026-12-22): the fingerprint covers every input that can change a right's renewal plan, never today's date and never
/// a run's own effects, and a fact nobody decided on fails here first.
/// </summary>
public sealed class RenewalInputsFingerprintTests
{
    private static readonly string Release = "sha256:" + new string('a', 64);

    private static RenewalFingerprint Compute(
        Dictionary<string, FactValue> facts, string slot = PatentSlot, string? release = null, RenewalPeriodOutcome? outcome = RenewalPeriodOutcome.NoOutcome, RenewalMilestoneDate? recorded = null,
        int? period = 2, int planner = RenewalInputsFingerprint.PlannerNumber, params RenewalHistoryEntry[] history) =>
        RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = slot,
            ReleaseContentHash = release ?? Release,
            Facts = Snapshot(facts),
            RecordedDate = recorded,
            Period = period,
            PeriodOutcome = outcome,
            History = history is null ? null : RenewalHistory.Of(history),
            ParentHistoryUnreadable = false,
            PlannerNumber = planner,
        });

    /// <summary>The last planner whose text names no source of a standing instruction. The values this build gives for it are the ones that planner gave (task 405ap).</summary>
    private const int BeforeSources = 7;

    private static string Value(RenewalFingerprint fingerprint)
    {
        Assert.Null(fingerprint.NotReadable);
        Assert.Matches("^[0-9a-f]{32}$", fingerprint.Value);
        return fingerprint.Value!;
    }

    private static readonly Dictionary<string, FactValue> Right1 = Reissue("2024-06-04", "2020-02-18");

    // ── the value ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "The fingerprint of fixed inputs is a fixed value under the text format's number: nothing else, such as today's date, goes into it; a change of the text raises TextFormat and the planner number")]
    public void FixedInputs_FixedValue()
    {
        // Planner 9 gives a right with no priority claim on record the text of planner 8: the claim has a line only when it is known (task 405am, S6).
        var expected = (2, "a9d73da319b988cb15e4a96c678dd26e", "eb89935d989f032dc1f7df9ee2d9cc3a", "eb89935d989f032dc1f7df9ee2d9cc3a");

        var actual = (RenewalInputsFingerprint.TextFormat, Value(Compute(Right1, ReissueSlot, planner: BeforeSources)), Value(Compute(Right1, ReissueSlot, planner: 8)), Value(Compute(Right1, ReissueSlot, planner: 9)));

        Assert.True(expected == actual,
            $"The text of the fingerprint changed: {actual}, was {expected}. Raise TextFormat and PlannerNumber with it, so a value stored before is not compared with a new one, " +
            "and add the new planner number's value here beside the ones that are pinned.");
    }

    [Fact(DisplayName = "The same facts on two days give one fingerprint, whatever is planned on each day")]
    public void TwoDays_Equal()
    {
        // The first fee of a 2020 grant is payable on the first day and past on the second, so the two days expect different periods.
        var facts = Patent("2020-02-18");
        int? Expected(LocalDate day) => ExpectedRenewal.For(Right(facts, asOf: day)).Single(r => r.Slot == PatentSlot).Period;
        Assert.Equal((1, 2), (Expected(Date("2023-08-01")), Expected(Date("2026-12-08"))));

        // Read again on another day, in another order: the same facts.
        var reread = facts.Reverse().ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        Assert.Equal(Value(Compute(facts)), Value(Compute(reread)));
    }

    public static TheoryData<string> CountedFacts()
    {
        var data = new TheoryData<string>();
        foreach (var name in RenewalInputsFingerprint.Facts.Where(f => f.Value.IsInput).Select(f => f.Key))
        {
            data.Add(name);
        }

        return data;
    }

    [Theory(DisplayName = "Each fact that counts changes the fingerprint, and changing it back gives the first value again")]
    [MemberData(nameof(CountedFacts))]
    public void EachCountedFact_ChangesIt(string fact)
    {
        var first = Value(Compute(Right1, ReissueSlot));
        var other = RenewalInputsFingerprint.Facts[fact].Kind switch
        {
            FactKind.Date => Day("2001-01-02"),
            FactKind.Integer => Whole(7),
            _ => FactValue.OfText("OTHER"),
        };

        var changed = Right1.With(fact, other);
        Assert.NotEqual(first, Value(Compute(changed, ReissueSlot)));
        Assert.Equal(first, Value(Compute(changed.With(fact, Right1[fact]), ReissueSlot)));
    }

    [Fact(DisplayName = "The facts of the ruling all count: dates, stage, lifecycle, filing type, entity size, instruction and its from-period at every level, scope, the parent's facts and whether priority is claimed")]
    public void TheRulingsInputs_AllCount() => Assert.Equal(
        [
            "asset.dates.earliestPriority", "asset.dates.filing", "asset.dates.grant", "asset.dates.nationalPhaseEntry", "asset.dates.registration", "asset.entitySize", "asset.filingType.code",
            "asset.filingType.routeCode", "asset.ipType", "asset.office.st3Code",
            "asset.parent.dates.filing", "asset.parent.dates.grant", "asset.parent.filingTypeCode", "asset.parent.lastPaidPeriod",
            "asset.parentChain.firstApplication.filingDate", "asset.parentChain.firstApplication.filingTypeCode",
            "asset.priorityClaim.code",
            "asset.renewalInstruction.belowFromPeriod.belowFromPeriod.code", "asset.renewalInstruction.belowFromPeriod.belowFromPeriod.fromPeriod",
            "asset.renewalInstruction.belowFromPeriod.belowFromPeriod.serviceStartDate", "asset.renewalInstruction.belowFromPeriod.belowFromPeriod.source",
            "asset.renewalInstruction.belowFromPeriod.code", "asset.renewalInstruction.belowFromPeriod.fromPeriod",
            "asset.renewalInstruction.belowFromPeriod.serviceStartDate", "asset.renewalInstruction.belowFromPeriod.source",
            "asset.renewalInstruction.code", "asset.renewalInstruction.fromPeriod",
            "asset.renewalInstruction.serviceStartDate", "asset.renewalInstruction.source", "asset.renewalScope.code", "asset.status.lifecycle", "asset.status.stageCode",
        ],
        RenewalInputsFingerprint.Facts.Where(f => f.Value.IsInput).Select(f => f.Key));

    [Fact(DisplayName = "An instruction with no level below it is given as null: that reads as no lower level, and a lower level that appears changes the fingerprint")]
    public void NoLowerLevel_IsNull()
    {
        const string below = "asset.renewalInstruction.belowFromPeriod";
        var none = Right1.Where(f => !f.Key.StartsWith(below, StringComparison.Ordinal)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        Assert.Equal(below + ".belowFromPeriod.code", Compute(none, ReissueSlot).NotReadable);
        none[below] = FactValue.Null;
        Assert.Equal(Value(Compute(Right1, ReissueSlot)), Value(Compute(none, ReissueSlot)));

        var one = Right1.With(below + ".code", FactValue.OfText("DO_NOT_RENEW")).With(below + ".fromPeriod", Whole(3));
        Assert.NotEqual(Value(Compute(Right1, ReissueSlot)), Value(Compute(one, ReissueSlot)));
    }

    private static readonly RenewalPeriodOutcome[] OwnEffects = [RenewalPeriodOutcome.StandingAbandoned, RenewalPeriodOutcome.PaidOtherChannelAtCreation];

    [Fact(DisplayName = "The slot, the period, the release and the outcome of the row at the period's own id count; every outcome a run does not cause is a value of its own")]
    public void SlotReleaseAndOutcome_ChangeIt()
    {
        var values = Enum.GetValues<RenewalPeriodOutcome>().Except(OwnEffects).Select(outcome => Value(Compute(Right1, ReissueSlot, outcome: outcome)))
            .Append(Value(Compute(Right1, PatentSlot)))
            .Append(Value(Compute(Right1, ReissueSlot, period: 3)))
            .Append(Value(Compute(Right1, ReissueSlot, period: null)))
            .Append(Value(Compute(Right1, ReissueSlot, release: "sha256:" + new string('b', 64))))
            .ToList();
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact(DisplayName = "A run's own effects do not count: the open row it writes and the next renewal date it sets")]
    public void OwnEffects_DoNotChangeIt()
    {
        var first = Value(Compute(Right1, ReissueSlot));
        Assert.Equal(first, Value(Compute(Right1.With("asset.renewal.openPeriodNumber", Whole(2)), ReissueSlot)));
        Assert.Equal(first, Value(Compute(Right1.With("asset.dates.nextRenewal", Day("2027-08-18")), ReissueSlot)));

        // Nor do the two outcomes the period's writer can record on it, in its row, in the history or in the facts read afterwards.
        foreach (var outcome in OwnEffects)
        {
            var after = Right1.With("asset.renewal.lastRecordedPeriod", Whole(2)).With("asset.renewal.lastPaidPeriod", Whole(2));
            Assert.Equal(first, Value(Compute(after, ReissueSlot, outcome: outcome, history: new RenewalHistoryEntry(2, 2, outcome))));
        }

        // A person's own Abandon counts, and so does correcting that row to not payable or cancelled.
        Assert.NotEqual(first, Value(Compute(Right1, ReissueSlot, outcome: RenewalPeriodOutcome.Abandoned)));
        Assert.NotEqual(first, Value(Compute(Right1, ReissueSlot, outcome: RenewalPeriodOutcome.NotPayable)));
        Assert.NotEqual(first, Value(Compute(Right1, ReissueSlot, outcome: RenewalPeriodOutcome.Cancelled)));
    }

    [Fact(DisplayName = "The trusted history of the other periods counts: recorded or paid, through the last period covered, and the lowest open period; a cancelled row counts for nothing")]
    public void HistoryOfOtherPeriods_Counts()
    {
        string With(params RenewalHistoryEntry[] history) => Value(Compute(Right1, ReissueSlot, history: history));
        var none = With();
        var paid = With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Paid));
        var abandoned = With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Abandoned));
        var block = With(new RenewalHistoryEntry(1, 3, RenewalPeriodOutcome.Paid));
        Assert.Equal(4, new HashSet<string> { none, paid, abandoned, block }.Count);

        // On another period it does not matter who decided it.
        Assert.Equal(abandoned, With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.StandingAbandoned)));
        Assert.Equal(paid, With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.PaidOtherChannelAtCreation)));
        Assert.Equal(none, With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Cancelled)));

        // An earlier period that is open is planned before this one, so it counts, on hold the same; once it is cancelled the first value is back.
        var open = With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.NoOutcome));
        Assert.DoesNotContain(open, new[] { none, paid, abandoned, block });
        Assert.Equal(open, With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.OnHold)));

        // The lowest open one counts, in any order, and a higher one beside it changes nothing.
        var third = new RenewalHistoryEntry(3, 3, RenewalPeriodOutcome.NoOutcome);
        Assert.DoesNotContain(With(third), new[] { none, open });
        Assert.Equal(open, With(third, new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.NoOutcome)));
        Assert.Equal(open, With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.NoOutcome), third));

        // The period's own row is left out, whatever it covers, and open too: a run writes it.
        Assert.Equal(none, With(new RenewalHistoryEntry(2, 2, RenewalPeriodOutcome.NoOutcome)));
        Assert.Equal(none, With(new RenewalHistoryEntry(2, 3, RenewalPeriodOutcome.Paid)));
        Assert.NotEqual(none, Value(Compute(Right1, ReissueSlot, period: 3, history: new RenewalHistoryEntry(2, 3, RenewalPeriodOutcome.Paid))));
    }

    [Fact(DisplayName = "A history the reader states as unreadable has a value of its own: not no history, not a read that failed; the parent's the same")]
    public void UnreadableHistory_IsAValueOfItsOwn()
    {
        RenewalFingerprint With(RenewalHistory? history, bool parent, RenewalPeriodOutcome? outcome = RenewalPeriodOutcome.NoOutcome, Dictionary<string, FactValue>? facts = null, int? period = 2) =>
            RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
            {
                Slot = ReissueSlot,
                ReleaseContentHash = Release,
                Facts = Snapshot(facts ?? Right1),
                RecordedDate = null,
                Period = period,
                PeriodOutcome = outcome,
                History = history,
                ParentHistoryUnreadable = parent,
            });

        var none = Value(With(RenewalHistory.Of([]), false));
        var unreadable = Value(With(RenewalHistory.Unreadable, false));
        var parentUnreadable = Value(With(RenewalHistory.Of([]), true));
        var both = Value(With(RenewalHistory.Unreadable, true));
        Assert.Equal(4, new HashSet<string> { none, unreadable, parentUnreadable, both }.Count);
        Assert.Equal("history", With(null, false).NotReadable);
        Assert.NotEqual(Value(With(RenewalHistory.Of([]), false, period: null)), Value(With(RenewalHistory.Unreadable, false, period: null))); // no period either

        // The document leaves the facts out: the stated value needs neither them nor the period's outcome; not stated, the parent's is missing.
        var left = Right1.Without("asset.parent.lastPaidPeriod");
        Assert.Equal(unreadable, Value(With(RenewalHistory.Unreadable, false, outcome: null)));
        Assert.Equal(parentUnreadable, Value(With(RenewalHistory.Of([]), true, facts: left)));
        Assert.Equal("asset.parent.lastPaidPeriod", With(RenewalHistory.Of([]), false, facts: left).NotReadable);
    }

    [Fact(DisplayName = "The date an Action records counts as the stored one: evaluating the grant gives the value the stored grant date gives later")]
    public void RecordedDate_IsOverlaid()
    {
        var grant = new RenewalMilestoneDate("asset.dates.grant", Date("2023-08-15"));
        var stored = Value(Compute(Patent("2023-08-15")));

        Assert.Equal(stored, Value(Compute(Patent(null), recorded: grant)));
        Assert.Equal(stored, Value(Compute(Patent("2023-08-15"), recorded: grant)));
        Assert.NotEqual(stored, Value(Compute(Patent("2023-08-15"), recorded: new RenewalMilestoneDate("asset.dates.grant", Date("2023-08-22")))));
        Assert.Equal("asset.dates.expiry", Compute(Patent("2023-08-15"), recorded: new RenewalMilestoneDate("asset.dates.expiry", Date("2040-01-01"))).NotReadable);
    }

    // ── a period that is not payable (task 405ad, slice 1) ──────────────────────────────────────────────────────────

    [Fact(DisplayName = "405ad: a right without a not payable period keeps its value, whatever else its history holds; so do the ones whose only not payable period is the fingerprint's own, and an unreadable history")]
    public void NoNotPayablePeriod_FingerprintIsUnchanged()
    {
        static string With(params RenewalHistoryEntry[] history) => Value(Compute(Right1, ReissueSlot, planner: BeforeSources, history: history));

        // The values of planner number 3.
        Assert.Equal("a9d73da319b988cb15e4a96c678dd26e", With());
        Assert.Equal("a9d73da319b988cb15e4a96c678dd26e", With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Cancelled)));
        Assert.Equal("c84c33555d20a0edb592585938b1d7da", With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Paid)));
        Assert.Equal("bd5f6ec7e9da11bdb4a7d7900fbe1c4f", With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Abandoned)));
        Assert.Equal("b8efd51ae0659794966f1729f65347d1", With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Paid), new RenewalHistoryEntry(3, 3, RenewalPeriodOutcome.NoOutcome)));
        Assert.Equal("6fa278eb090d3c52388174e3c994446d", Value(Compute(Right1, ReissueSlot, planner: BeforeSources, outcome: RenewalPeriodOutcome.NotPayable, history: new RenewalHistoryEntry(2, 2, RenewalPeriodOutcome.NotPayable))));
        Assert.Equal("381789f8c9d969e52545806fe532175d", Value(RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = ReissueSlot,
            ReleaseContentHash = Release,
            Facts = Snapshot(Right1),
            RecordedDate = null,
            Period = 2,
            PeriodOutcome = RenewalPeriodOutcome.NoOutcome,
            History = RenewalHistory.Unreadable,
            ParentHistoryUnreadable = false,
            PlannerNumber = BeforeSources,
        })));
    }

    [Fact(DisplayName = "405ad: the last not payable period of the other rows counts, through the last period covered; the document's fact, which would include the period's own row, does not")]
    public void NotPayableOfOtherPeriods_Counts()
    {
        static string With(params RenewalHistoryEntry[] history) => Value(Compute(Right1, ReissueSlot, period: 9, history: history));
        static RenewalHistoryEntry NotPayable(int period, int through) => new(period, through, RenewalPeriodOutcome.NotPayable);
        var (none, first, second) = (With(), With(NotPayable(1, 1)), With(NotPayable(2, 2)));
        Assert.Equal(3, new HashSet<string> { none, first, second }.Count);
        Assert.DoesNotContain(first, new[] { With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Paid)), With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Abandoned)) });

        // The highest one, in any order, and a payment for several periods through its last.
        Assert.Equal(second, With(NotPayable(2, 2), NotPayable(1, 1)));
        Assert.Equal(second, With(NotPayable(1, 1), NotPayable(2, 2)));
        Assert.Equal(second, With(NotPayable(1, 2)));

        // Its own row is left out; the row's change to another outcome takes the line away.
        Assert.Equal(first, With(NotPayable(1, 1), NotPayable(9, 9)));
        Assert.Equal(none, With(new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Cancelled)));

        const string fact = "asset.renewal.lastNotPayablePeriod";
        Assert.Equal(Value(Compute(Right1, ReissueSlot)), Value(Compute(Right1.With(fact, Whole(2)), ReissueSlot)));
        Assert.True(RenewalInputsFingerprint.Facts.TryGetValue(fact, out var decision) && decision is { IsInput: false, PlannerMayRead: true });
    }

    [Fact(DisplayName = "405ad: compared with the value of an earlier planner, a right with a not payable period has the value that planner gave it; everything else still counts")]
    public void ComparedWithAnEarlierPlanner_NotPayableHasNoLine()
    {
        static string Of(int? planner, params RenewalHistoryEntry[] history)
        {
            var input = new RenewalFingerprintInput
            {
                Slot = ReissueSlot,
                ReleaseContentHash = Release,
                Facts = Snapshot(Right1),
                RecordedDate = null,
                Period = 2,
                PeriodOutcome = RenewalPeriodOutcome.NoOutcome,
                History = RenewalHistory.Of(history),
                ParentHistoryUnreadable = false,
            };
            return Value(RenewalInputsFingerprint.Compute(planner is { } number ? With(input, number) : input));
        }

        static RenewalFingerprintInput With(RenewalFingerprintInput input, int planner) => new()
        {
            Slot = input.Slot,
            ReleaseContentHash = input.ReleaseContentHash,
            Facts = input.Facts,
            RecordedDate = input.RecordedDate,
            Period = input.Period,
            PeriodOutcome = input.PeriodOutcome,
            History = input.History,
            ParentHistoryUnreadable = input.ParentHistoryUnreadable,
            PlannerNumber = planner,
        };

        var (notPayable, paid) = (new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.NotPayable), new RenewalHistoryEntry(1, 1, RenewalPeriodOutcome.Paid));
        Assert.Equal("a9d73da319b988cb15e4a96c678dd26e", Of(3, notPayable));
        Assert.Equal(Of(BeforeSources, paid), Of(3, paid));
        Assert.NotEqual(Of(3, notPayable), Of(3, paid));

        Assert.Equal(Of(null, notPayable), Of(RenewalInputsFingerprint.PlannerNumber, notPayable));
        Assert.Equal(Of(BeforeSources, notPayable), Of(4, notPayable));
        Assert.NotEqual(Of(3, notPayable), Of(4, notPayable));
        Assert.Equal(Of(4, notPayable), Of(5, notPayable)); // a later planner's value: this build says what it knows
    }

    // ── the facts that count since planner 5 (task 405ak) ────────────────────────────────────────────────────────────

    private static readonly string[] SincePlanner5 =
        ["asset.dates.nationalPhaseEntry", "asset.parent.dates.filing", "asset.parentChain.firstApplication.filingDate", "asset.parentChain.firstApplication.filingTypeCode"];

    [Fact(DisplayName = "405ak: the plan of a part of a Euro-PCT patent is out of date when the first application's filing date changes, appears or is lost; another right's value does not depend on these facts")]
    public void TheFirstApplicationsDate_Counts()
    {
        var rule = Compile(EuroPctRule());
        Assert.Null(RenewalInputsFingerprint.NotCounted([rule], EuroPctSlot, rule.Document.RuleKey));

        string Of(string? pct) => Value(Compute(EuroPctPart(pct), EuroPctSlot, period: 5));
        var (stored, corrected, lost) = (Of("2021-06-15"), Of("2021-06-16"), Of(null));
        Assert.Equal(3, new HashSet<string> { stored, corrected, lost }.Count);
        Assert.Equal(stored, Of("2021-06-15"));

        // Null for a right without a parent that came through no PCT: the values pinned above stay.
        Assert.Equal(SincePlanner5, RenewalInputsFingerprint.Facts.Where(f => f.Value.CountsFrom == 5).Select(f => f.Key));
        Assert.DoesNotContain(RenewalInputsFingerprint.Facts.Values, decision => decision.CountsFrom is not null and not 5 and not RenewalInputsFingerprint.InstructionSourcePlanner and not 9);
    }

    [Fact(DisplayName = "405al: the date that decides the first term and the date the end is counted from are inputs like every other fact of the rule: one that does not count is named, and another grant date is another value")]
    public void TheDatesThatBoundTheSeries_Count()
    {
        static string? NotCounted(Action<JsonObject> edit)
        {
            var rule = EuroPctRule();
            edit(rule["cycle"]!.AsObject());
            var compiled = Compile(rule);
            return RenewalInputsFingerprint.NotCounted([compiled], EuroPctSlot, compiled.Document.RuleKey)?.Fact;
        }

        static JsonObject End(string fact) => new() { ["kind"] = "assetDate", ["fact"] = fact, ["period"] = "P20Y" };
        Assert.Null(NotCounted(c => c["firstTermOnOrAfter"] = "asset.dates.grant"));
        Assert.Equal("asset.dates.publication", NotCounted(c => c["firstTermOnOrAfter"] = "asset.dates.publication"));
        Assert.Null(NotCounted(c => c["until"] = End("asset.dates.filing")));
        Assert.Null(NotCounted(c => c["until"] = End("asset.parent.dates.filing")));
        Assert.Equal("asset.dates.expiry", NotCounted(c => c["until"] = End("asset.dates.expiry")));

        string Of(string grant) => Value(Compute(EuroPctPart("2021-06-15").With("asset.dates.grant", Day(grant)), EuroPctSlot, period: 5));
        Assert.NotEqual(Of("2024-09-18"), Of("2024-09-19"));
    }

    [Fact(DisplayName = "405ak: compared with the value of an earlier planner these facts have no line, also when they are missing; a date an Action records that did not count then gives that planner no value")]
    public void ComparedWithAnEarlierPlanner_TheFactsHaveNoLine()
    {
        static RenewalFingerprint Of(int planner, Dictionary<string, FactValue> facts, RenewalMilestoneDate? recorded = null) => RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = ReissueSlot,
            ReleaseContentHash = Release,
            Facts = Snapshot(facts),
            RecordedDate = recorded,
            Period = 2,
            PeriodOutcome = RenewalPeriodOutcome.NoOutcome,
            History = RenewalHistory.Of([]),
            ParentHistoryUnreadable = false,
            PlannerNumber = planner,
        });

        foreach (var fact in SincePlanner5)
        {
            var known = Right1.With(fact, RenewalInputsFingerprint.Facts[fact].Kind == FactKind.Date ? Day("2021-06-15") : FactValue.OfText("WO-PAT-PCT"));
            Assert.Equal("a9d73da319b988cb15e4a96c678dd26e", Value(Of(4, known)));
            Assert.Equal("a9d73da319b988cb15e4a96c678dd26e", Value(Of(4, Right1.Without(fact))));
            Assert.NotEqual("a9d73da319b988cb15e4a96c678dd26e", Value(Of(5, known)));
            Assert.Equal(fact, Of(5, Right1.Without(fact)).NotReadable);
        }

        var entry = new RenewalMilestoneDate("asset.dates.nationalPhaseEntry", Date("2024-09-20"));
        Assert.Equal("asset.dates.nationalPhaseEntry", Of(4, Right1, entry).NotReadable);
        Assert.Equal(Value(Of(5, Right1.With("asset.dates.nationalPhaseEntry", Day("2024-09-20")))), Value(Of(5, Right1, entry)));
    }

    // ── whose level an instruction is (task 405ap) ──────────────────────────────────────────────────────────────────

    private static readonly string[] Sources =
        ["asset.renewalInstruction.belowFromPeriod.belowFromPeriod.source", "asset.renewalInstruction.belowFromPeriod.source", "asset.renewalInstruction.source"];

    [Fact(DisplayName = "405ap: the source alone, on each of the three levels, changes the value of planner 8; the values of planners 1 to 7 name no source, whatever it is and also when it is missing")]
    public void TheSourceOfEachLevel_CountsFromPlanner8()
    {
        Assert.Equal(8, RenewalInputsFingerprint.InstructionSourcePlanner);
        Assert.Equal(Sources, RenewalInputsFingerprint.Facts.Where(f => f.Value.CountsFrom == RenewalInputsFingerprint.InstructionSourcePlanner).Select(f => f.Key));

        var three = Right1.Instructed("PAY_AUTO", 9);
        foreach (var (prefix, source) in new[] { (".belowFromPeriod", "PARENT"), (".belowFromPeriod.belowFromPeriod", "FAMILY") })
        {
            three = three.With("asset.renewalInstruction" + prefix + ".code", "PAY_AUTO").With("asset.renewalInstruction" + prefix + ".source", source);
        }

        foreach (var fact in Sources)
        {
            string Of(int planner, string source) => Value(Compute(three.With(fact, source), ReissueSlot, planner: planner));
            Assert.Equal(3, new[] { "RIGHT", "PARENT", "FAMILY" }.Select(source => Of(8, source)).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(fact, Compute(three.Without(fact), ReissueSlot, planner: 8).NotReadable);
            for (var planner = 1; planner <= BeforeSources; planner++)
            {
                Assert.Equal(Of(planner, "RIGHT"), Of(planner, "PARENT"));
                Assert.Equal(Of(planner, "RIGHT"), Value(Compute(three.Without(fact), ReissueSlot, planner: planner)));
                Assert.Equal("a9d73da319b988cb15e4a96c678dd26e", Value(Compute(Right1.Without(fact), ReissueSlot, planner: planner)));
            }
        }
    }

    // ── whether priority is claimed (task 405am, S6) ─────────────────────────────────────────────────────────────────

    private const string PriorityClaim = "asset.priorityClaim.code";

    [Fact(DisplayName = "405am: whether priority is claimed counts from planner 9: claimed, none and not known are three values, and a document that leaves it out is named; the values of planners 1 to 8 are the ones they gave, whatever it is and also when it is missing")]
    public void ThePriorityClaim_CountsFromPlanner9()
    {
        Assert.Equal(9, RenewalInputsFingerprint.PlannerNumber);
        Assert.Equal([PriorityClaim], RenewalInputsFingerprint.Facts.Where(f => f.Value.CountsFrom == 9).Select(f => f.Key));

        static RenewalFingerprint Of(int planner, Dictionary<string, FactValue> facts) => Compute(facts, ReissueSlot, planner: planner);
        Dictionary<string, FactValue>[] all = [Right1.With(PriorityClaim, "CLAIMED"), Right1.With(PriorityClaim, "NONE"), Right1.With(PriorityClaim, FactValue.Null)];
        Assert.Equal(3, all.Select(facts => Value(Of(9, facts))).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(PriorityClaim, Of(9, Right1.Without(PriorityClaim)).NotReadable);

        // The pinned values of the planners before it, for a right and for a reinstated one.
        for (var planner = 1; planner <= 8; planner++)
        {
            foreach (var facts in all.Append(Right1.Without(PriorityClaim)))
            {
                Assert.Equal(planner < 8 ? "a9d73da319b988cb15e4a96c678dd26e" : "eb89935d989f032dc1f7df9ee2d9cc3a", Value(Of(planner, facts)));
            }
        }

        Assert.Equal("a0a0fa21e6f84645cf21ade293da052c", Value(Of(BeforeSources, Reinstated1.With(PriorityClaim, "NONE"))));
    }

    // ── a reinstated right (task 405d) ───────────────────────────────────────────────────────────────────────────────

    private const string Record = "asset.renewal.reinstatement";

    private static readonly Dictionary<string, FactValue> Reinstated1 = Right1
        .With(Record + ".skippedThroughPeriod", Whole(1)).With(Record + ".reinstatedOn", Day("2026-10-01")).With(Record + ".hasDesignItemRows", FactValue.OfBoolean(false));

    [Fact(DisplayName = "405d: what decides the plan of a reinstated right counts when it is there: the limit, none included, the day and the design items; a right without a reinstatement keeps its fixed value")]
    public void AReinstatement_Counts()
    {
        var values = new[]
        {
            Right1,
            Reinstated1,
            Reinstated1.With(Record + ".skippedThroughPeriod", Whole(2)),
            Reinstated1.With(Record + ".skippedThroughPeriod", FactValue.Null),
            Reinstated1.With(Record + ".reinstatedOn", Day("2026-10-02")),
            Reinstated1.With(Record + ".hasDesignItemRows", FactValue.OfBoolean(true)),
        }.Select(facts => Value(Compute(facts, ReissueSlot))).ToList();
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("a9d73da319b988cb15e4a96c678dd26e", Value(Compute(Right1, ReissueSlot, planner: BeforeSources))); // the value it had before the planner knew reinstatements
        Assert.Equal("a0a0fa21e6f84645cf21ade293da052c", Value(Compute(Reinstated1, ReissueSlot, planner: BeforeSources)));

        // The rest of the record does not count, and neither does another fact the source could not give.
        foreach (var facts in new[]
        {
            Reinstated1.With(Record + ".recordId", "5b1c2d3e-0000-4000-8000-000000000001"),
            Reinstated1.With(Record + ".lapsedPeriod", Whole(1)),
            Reinstated1.With(Record + ".lapsedPeriodOpen", FactValue.OfBoolean(true)),
            Reinstated1.With("asset.unavailableFacts", FactValue.OfCodes(["parent.lifecycle"])),
        })
        {
            Assert.Equal(values[1], Value(Compute(facts, ReissueSlot)));
        }
    }

    [Fact(DisplayName = "405d: a reinstatement that is not trusted gives no value, never the one of a right without a reinstatement; so does one with a fact left out or of another kind, by name")]
    public void AReinstatementThatCannotBeUsed_NotComputed()
    {
        var untrusted = Compute(Right1.With("asset.unavailableFacts", FactValue.OfCodes(["renewal.reinstatement"])), ReissueSlot);
        Assert.Equal((null, Record), (untrusted.Value, untrusted.NotReadable));

        Assert.Equal([".hasDesignItemRows", ".reinstatedOn", ".skippedThroughPeriod"], RenewalInputsFingerprint.WhenPresent.Keys.Select(name => name[Record.Length..]));
        foreach (var fact in RenewalInputsFingerprint.WhenPresent.Keys)
        {
            Assert.Equal(fact, Compute(Reinstated1.Without(fact), ReissueSlot).NotReadable);
            Assert.Equal(fact, Compute(Reinstated1.With(fact, "OTHER"), ReissueSlot).NotReadable);

            // The planner reads it and no rule may.
            Assert.True(RenewalInputsFingerprint.Facts[fact] is { IsInput: false, PlannerMayRead: true });
        }
    }

    // ── not computed ────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "A counted fact that is missing or holds a value of another kind gives no value and is named")]
    [MemberData(nameof(CountedFacts))]
    public void UnreadableFact_NotComputed(string fact)
    {
        foreach (var facts in new[] { Right1.Without(fact), Right1.With(fact, FactValue.OfBoolean(true)) })
        {
            var result = Compute(facts, ReissueSlot);
            Assert.Null(result.Value);
            Assert.Equal(fact, result.NotReadable);
        }
    }

    [Fact(DisplayName = "An outcome or a history that could not be read, no slot, no period number, or no release hash gives no value; a member of an object that is null is null, not missing")]
    public void OtherInputs_NotComputed()
    {
        Assert.Equal((null, "periodOutcome"), Both(Compute(Right1, outcome: null)));
        Assert.Equal((null, "period"), Both(Compute(Right1, period: 0)));
        Assert.Equal((null, "history"), Both(Compute(Right1, history: null!)));
        Assert.Equal((null, "history"), Both(Compute(Right1, history: new RenewalHistoryEntry(1, 1, null))));
        Assert.Equal((null, "history"), Both(Compute(Right1, history: new RenewalHistoryEntry(3, 1, RenewalPeriodOutcome.Paid))));
        Value(Compute(Right1, period: null, outcome: null)); // no period, so no outcome to read
        Assert.Equal((null, "slot"), Both(Compute(Right1, slot: " ")));
        Assert.Equal((null, "releaseContentHash"), Both(Compute(Right1, release: "2027.Q1")));

        var orphan = Patent("2023-08-15");
        foreach (var name in new[] { "asset.parent.dates.grant", "asset.parent.filingTypeCode", "asset.parent.lastPaidPeriod" })
        {
            orphan.Remove(name);
        }

        Assert.Equal(Value(Compute(Patent("2023-08-15"))), Value(Compute(orphan)));

        static (string?, string?) Both(RenewalFingerprint result) => (result.Value, result.NotReadable);
    }

    // ── the pinned list ─────────────────────────────────────────────────────────────────────────────────────────────

    private const string NextRenewal = "asset.dates.nextRenewal";
    private static readonly Regex FactName = new(@"^(asset|derived|action)\.[A-Za-z0-9_.]+$", RegexOptions.CultureInvariant);
    private static readonly Regex FactLiteral = new("\"((?:asset|derived)\\.[A-Za-z0-9_.]+)\"", RegexOptions.CultureInvariant);

    /// <summary>Every fact a rule document names, anywhere in it: a match test, the cycle's base, its stop, its governing date, a written field.</summary>
    private static SortedSet<string> FactsOf(JsonNode? node)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        Walk(node);
        return found;

        void Walk(JsonNode? value)
        {
            switch (value)
            {
                case JsonObject members:
                    foreach (var member in members)
                    {
                        Walk(member.Value);
                    }

                    if (members["kind"] is JsonValue kind && kind.TryGetValue<string>(out var text) && text == "actionBaseDate")
                    {
                        found.Add("action.baseDate"); // counted from, or chosen on, a date the right does not store
                    }

                    break;
                case JsonArray items:
                    foreach (var item in items)
                    {
                        Walk(item);
                    }

                    break;
                case JsonValue scalar when scalar.TryGetValue<string>(out var name) && FactName.IsMatch(name):
                    found.Add(name);
                    break;
            }
        }
    }

    private const string FullRelease = "2027.Q1-full-draft2";
    private const string FilingRule = "AE-TM-C1007";

    [Fact(DisplayName = "A right whose renewal counts from its filing date: another filing date gives another due date and another fingerprint")]
    public void AFilingBasedRenewal_FollowsTheFilingDate()
    {
        var rules = ReleaseRules(FullRelease);
        var (first, second) = (FilingBased("2018-03-01"), FilingBased("2018-09-01"));
        LocalDate? Due(Dictionary<string, FactValue> facts)
        {
            var planned = ExpectedRenewal.For(Right(facts, rules)).Single(r => r.Slot == FilingRule);
            Assert.Equal((ExpectedRenewalStatus.Planned, FilingRule), (planned.Status, planned.RuleKey));
            return planned.DueDate;
        }

        Assert.Equal((Date("2028-03-01"), Date("2028-09-01")), (Due(first), Due(second)));
        Assert.NotEqual(Value(Compute(first, FilingRule, period: 1)), Value(Compute(second, FilingRule, period: 1)));
    }

    /// <summary>What keeps a rule from being used with the fingerprint: a fact it reads that is not decided to be an input.</summary>
    private static List<string> Undecided(IEnumerable<string> read, bool byThePlanner = false) => read
        .Where(name => !(RenewalInputsFingerprint.Facts.TryGetValue(name, out var decision) && (decision.IsInput || (byThePlanner && decision.PlannerMayRead))))
        .ToList();

    [Fact(DisplayName = "Pinned: every fact a renewal rule of the content reads is an input of the fingerprint")]
    public void EveryFactARuleReads_IsAnInput()
    {
        var rules = RenewalRules();
        Assert.True(rules.Count >= 12, "the scan sees the renewal rules of the content: " + rules.Count);
        Assert.All(rules, rule => Assert.Empty(Undecided(FactsOf(rule))));

        // Not vacuous: the facts the maintenance fees and the renewals are known to read are found.
        var read = rules.SelectMany(FactsOf).ToHashSet(StringComparer.Ordinal);
        Assert.Superset(new HashSet<string> { "asset.dates.grant", "asset.dates.registration", "asset.entitySize", "asset.filingType.code", "asset.parent.dates.grant", "asset.parent.filingTypeCode" }, read);
    }

    /// <summary>What the cycle rules among <paramref name="rules"/> read and the fingerprint does not count.</summary>
    private static List<(string Rule, string Fact)> NotCountedIn(IEnumerable<(string Where, JsonObject Rule)> rules) => rules
        .Where(r => r.Rule["ruleType"]!.GetValue<string>() == "CycleSchedule")
        .SelectMany(r => Undecided(FactsOf(r.Rule)).Select(fact => (r.Rule["ruleKey"]!.GetValue<string>(), fact)))
        .Distinct().ToList();

    [Fact(DisplayName = "Pinned: every fact a cycle rule of any committed release or any rule folder reads is an input of the fingerprint; the one exception, a spike draft in no release, counts from the Action's own date")]
    public void EveryFactACycleRuleOfAnyReleaseReads_IsAnInput()
    {
        var all = EveryRenewalRule();
        Assert.Equal([("US-TM-MADRID-S71", "action.baseDate")], NotCountedIn(all));
        Assert.Empty(NotCountedIn(all.Where(r => !r.Where.Contains("spike", StringComparison.Ordinal))));

        // The scan sees the rule folders and every release, and the facts only the full releases' cycles read.
        var releases = Directory.EnumerateDirectories(RepoPath("content", "docketing", "releases")).Select(path => Path.GetFileName(path)!).ToList();
        Assert.True(releases.Count >= 4);
        foreach (var release in releases)
        {
            var read = all.Where(r => r.Where == release && r.Rule["ruleType"]!.GetValue<string>() == "CycleSchedule").ToList();
            Assert.True(read.Count >= (release.Contains("full", StringComparison.Ordinal) ? 57 : 12), release + ": " + read.Count);
        }

        var facts = all.Where(r => r.Where == FullRelease && r.Rule["ruleType"]!.GetValue<string>() == "CycleSchedule").SelectMany(r => FactsOf(r.Rule)).ToHashSet(StringComparer.Ordinal);
        Assert.Superset(new HashSet<string> { "asset.dates.filing", "asset.dates.earliestPriority", "asset.filingType.routeCode" }, facts);

        // A field derivation is evaluated first and its result is read in place of the fact: none of them derives a fact that counts.
        var derived = all.Where(r => r.Rule["ruleType"]!.GetValue<string>() == "FieldDerivation")
            .SelectMany(r => r.Rule["outcomes"]!.AsArray().Select(outcome => outcome!["field"]?.GetValue<string>())).OfType<string>().ToHashSet(StringComparer.Ordinal);
        Assert.Contains("asset.dates.expiry", derived);
        Assert.DoesNotContain(derived, field => RenewalInputsFingerprint.Facts.TryGetValue(field, out var decision) && decision.IsInput);

        // Must fire: a release rule that reads one more fact.
        var changed = ReleaseRules(FullRelease).Single(rule => rule["ruleKey"]!.GetValue<string>() == FilingRule);
        changed["match"]!["tests"]!.AsArray().Add(new JsonObject { ["attr"] = "asset.claimsCount", ["test"] = "isNull", ["value"] = false });
        Assert.Equal([(FilingRule, "asset.claimsCount")], NotCountedIn([(FullRelease, changed)]));
    }

    [Fact(DisplayName = "The rules as they are used are asked too: the engine finds in every rule the facts the pinned scan finds, and names the first rule of the slot, the planning one first, that reads a fact that does not count")]
    public void NotCounted_NamesTheRuleAndTheFact()
    {
        Assert.All(EveryRenewalRule(), r => Assert.Equal(FactsOf(r.Rule), RenewalInputsFingerprint.FactsOf(Compile(r.Rule).Document)));

        static JsonObject Reading(string rule, string key, string fact) => Variant(ContentRule(rule), key,
            r => r["match"]!["tests"]!.AsArray().Add(new JsonObject { ["attr"] = fact, ["test"] = "isNull", ["value"] = true }));
        static (string, string)? Ask(string slot, string plannedBy, params JsonObject[] rules) =>
            RenewalInputsFingerprint.NotCounted(rules.Select(Compile), slot, plannedBy) is { } found ? (found.RuleKey, found.Fact) : null;

        Assert.Null(Ask(PatentSlot, "US-PAT-MAINT-FEE", [.. RenewalRules()]));
        var (own, sibling) = (Reading("US-PAT-MAINT-FEE", "US-PAT-Z", "asset.claimsCount"), Reading("US-PAT-MAINT-FEE", "US-PAT-A", "asset.markForm"));
        Assert.Equal(("US-PAT-Z", "asset.claimsCount"), Ask(PatentSlot, "US-PAT-Z", sibling, own));
        Assert.Equal(("US-PAT-A", "asset.markForm"), Ask(PatentSlot, "US-PAT-MAINT-FEE", own, sibling, ContentRule("US-PAT-MAINT-FEE")));
        Assert.Null(Ask(TrademarkSlot, "US-TM-RENEWAL", own, ContentRule("US-TM-RENEWAL"))); // another slot's rule

        var action = ContentRule("US-TM-RENEWAL");
        action["cycle"]!["base"] = new JsonObject { ["kind"] = "actionBaseDate" };
        Assert.Equal(("US-TM-RENEWAL", "action.baseDate"), Ask(TrademarkSlot, "US-TM-RENEWAL", action));
    }

    [Fact(DisplayName = "Pinned, must fire: a rule or a condition that reads the next renewal date, the right's or its parent's, or a fact nobody decided on")]
    public void ARuleThatReadsAnotherFact_IsCaught()
    {
        // A rule that counts from it, one that stops on it, and one version-dated by it.
        var from = ContentRule("US-TM-RENEWAL");
        from["cycle"]!["base"]!["fact"] = NextRenewal;
        Assert.Equal([NextRenewal], Undecided(FactsOf(from)));
        var until = ContentRule("US-TM-RENEWAL");
        until["cycle"]!["until"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.parent.dates.nextRenewal" };
        Assert.Equal(["asset.parent.dates.nextRenewal"], Undecided(FactsOf(until)));
        var governing = ContentRule("US-TM-RENEWAL");
        governing["governingDate"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = NextRenewal };
        Assert.Equal([NextRenewal], Undecided(FactsOf(governing)));

        // A condition on when a rule applies.
        foreach (var fact in new[] { NextRenewal, "asset.parent.dates.nextRenewal", "asset.renewal.openPeriodNumber", "asset.claimsCount", "derived.anything" })
        {
            var condition = ContentRule("US-PAT-MAINT-FEE");
            condition["match"]!["tests"]!.AsArray().Add(new JsonObject { ["attr"] = fact, ["test"] = "isNull", ["value"] = false });
            Assert.Equal([fact], Undecided(FactsOf(condition)));
        }

        // A cycle counted from the Action's own date: the right does not store it, so a later check cannot see it change.
        var action = ContentRule("US-TM-RENEWAL");
        action["cycle"]!["base"] = new JsonObject { ["kind"] = "actionBaseDate" };
        Assert.Equal(["action.baseDate"], Undecided(FactsOf(action)));

        // Must not fire: a fact that only appears in prose, and one that is an input.
        var prose = ContentRule("US-TM-RENEWAL");
        prose["description"] = "Unlike asset.dates.nextRenewal, the registration date never moves.";
        prose["match"]!["tests"]!.AsArray().Add(new JsonObject { ["attr"] = "asset.entitySize", ["test"] = "isNull", ["value"] = true });
        Assert.Empty(Undecided(FactsOf(prose)));
    }

    [Fact(DisplayName = "Pinned: every fact the planner and the matcher read is an input, or one of the few named as read but not counted")]
    public void EveryFactThePlannerReads_IsDecided()
    {
        var evaluation = RepoPath("src", "server", "shared", "Spaarke.Rules", "Evaluation");
        var files = Directory.EnumerateFiles(Path.Combine(evaluation, "Cycles"), "*.cs")
            .Where(path => Path.GetFileName(path) != "RenewalInputsFingerprint.cs")
            .Append(Path.Combine(evaluation, "RuleMatcher.cs"))
            .ToList();
        var read = files.SelectMany(path => Literals(File.ReadAllText(path))).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(Undecided(read, byThePlanner: true));
        Assert.Contains("asset.renewalInstruction.serviceStartDate", read); // not vacuous
        Assert.Contains("asset.ipType", read);

        // The evaluator behind the planner reads no fact itself: it names the kinds of base date only.
        Assert.DoesNotContain("TryRead(", File.ReadAllText(Path.Combine(evaluation, "RuleTypes", "CycleScheduleEvaluator.cs")), StringComparison.Ordinal);

        // Must fire: a planner that starts to read the next renewal date.
        Assert.Equal([NextRenewal], Undecided(Literals("internal const string NextFact = \"" + NextRenewal + "\"; // asset.claimsCount"), byThePlanner: true));

        static IEnumerable<string> Literals(string source) => FactLiteral.Matches(source).Select(match => match.Groups[1].Value);
    }

    [Fact(DisplayName = "Pinned: every fact of the IP fact contract has a decision; a new one has none, and a fact that does not count says why")]
    public void EveryContractFact_HasADecision()
    {
        var contract = GoldenFactFiles().SelectMany(file => GoldenFacts(file).Names).Concat(InstructionCaseFacts()).ToHashSet(StringComparer.Ordinal);
        Assert.True(contract.Count > 60, "the scan sees the contract's facts: " + contract.Count);
        Assert.Superset(RenewalInputsFingerprint.WhenPresent.Keys.ToHashSet(StringComparer.Ordinal), contract); // one sample holds a reinstatement
        Assert.Superset(contract, RenewalInputsFingerprint.Facts.Keys.ToHashSet(StringComparer.Ordinal));
        Assert.All(RenewalInputsFingerprint.Facts.Values, decision => Assert.NotEqual(decision.IsInput, !string.IsNullOrWhiteSpace(decision.NotAnInputBecause)));

        // Must fire: a document with a member the contract did not have.
        var json = JsonNode.Parse(File.ReadAllText(RepoPath("content", "docketing", "golden", "facts", "patent-us-continuation.json")))!.AsObject();
        json["dates"]!["annuityHoliday"] = "2027-01-01";
        using var document = System.Text.Json.JsonDocument.Parse(json.ToJsonString());
        Assert.Equal(["asset.dates.annuityHoliday"], IpFactDocument.Read(document.RootElement).Facts.Names.Where(name => !RenewalInputsFingerprint.Facts.ContainsKey(name)));
    }

    /// <summary>The names of the shared instruction cases' documents: they hold the members of a standing instruction that no golden document has.</summary>
    private static List<string> InstructionCaseFacts()
    {
        var cases = JsonNode.Parse(File.ReadAllText(RepoPath("tests", "fixtures", "ip-renewal-instruction-levels", "cases.json")))!["cases"]!.AsArray();
        var golden = File.ReadAllText(RepoPath("content", "docketing", "golden", "facts", "patent-us-continuation.json"));
        var names = new List<string>();
        foreach (var expected in cases.Select(item => item!["expectedDocument"]).OfType<JsonObject>())
        {
            var json = JsonNode.Parse(golden)!.AsObject();
            json["renewalInstruction"] = expected.DeepClone();
            using var document = System.Text.Json.JsonDocument.Parse(json.ToJsonString());
            names.AddRange(IpFactDocument.Read(document.RootElement).Facts.Names);
        }

        Assert.NotEmpty(names);
        return names;
    }
}
