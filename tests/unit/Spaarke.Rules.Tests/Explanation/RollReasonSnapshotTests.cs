using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Calendars.CalendarTestData;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// The "because ..." clause of the due-date sentence, rendered from the structured roll reason of the date library (tasks 104, 107,
/// 112). Each case is a real roll on a test calendar, carried through <see cref="PlanRollReason.From"/>, so the clause is the one a
/// plan stores in <see cref="CreateTaskIntent.RollReason"/>.
/// </summary>
public sealed class RollReasonSnapshotTests
{
    private static readonly Instant After = Instant.FromUtc(2027, 6, 1, 0, 0);

    internal static readonly IReadOnlyDictionary<string, Func<PlanRollReason>> Cases = new SortedDictionary<string, Func<PlanRollReason>>(StringComparer.Ordinal)
    {
        ["rollreason.not-rolled"] = () => PlanRollReason.From(RollReason.NotRolled),
        ["rollreason.open-day"] = () => Roll(Set(Office("OA")).AsOf("OA", After), "2027-06-10"),
        ["rollreason.weekend"] = () => Roll(Set(Office("OA")).AsOf("OA", After), "2027-06-12"),
        ["rollreason.weekend-and-holiday"] = () => Roll(Set(Office("OA", Closed("2027-06-14", label: "Whit Monday"))).AsOf("OA", After), "2027-06-12"),
        ["rollreason.union-member-provisional"] = () =>
        {
            var closed = Closed("2027-06-11", label: "Corpus Christi");
            closed["provisional"] = true;
            return Roll(Set(Office("OA", closed), Office("OB"), Union("UN", "OA", "OB")).AsOf("UN", After), "2027-06-11");
        },
        ["rollreason.backward"] = () => Roll(Set(Office("OA")).AsOf("OA", After), "2027-06-13", RuleRollMode.Backward),
        ["rollreason.outside-coverage"] = () => Roll(Set(Office("OA")).AsOf("OA", After), "2027-12-31", RuleRollMode.Forward, shiftOne: true),
    };

    private static PlanRollReason Roll(CalendarView view, string date, RuleRollMode mode = RuleRollMode.Forward, bool shiftOne = false)
    {
        var day = Date(date);
        return PlanRollReason.From(view.Roll(shiftOne ? day.PlusDays(1) : day, mode).Reason);
    }

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (var name in Cases.Keys)
        {
            data.Add(name);
        }

        return data;
    }

    [Theory(DisplayName = "FR-09 snapshot: the roll reason clause, one case per shape of the reason")]
    [MemberData(nameof(Names))]
    public void RollReason_MatchesSnapshot(string name)
    {
        Snapshot.Assert(name, RuleExplainer.ExplainRollReason(Cases[name]()));
    }

    [Fact(DisplayName = "FR-09: the clause does not depend on the thread culture")]
    public void RollReason_AnyCulture()
    {
        string All() => string.Join("\n", Cases.Values.Select(make => RuleExplainer.ExplainRollReason(make())));

        Assert.Equal(Canonical.CultureScope.Run("", All), Canonical.CultureScope.Run("ar-SA", All));
    }

    [Fact(DisplayName = "FR-09: the due-date sentence of a rolled Task reads the clause after 'because'")]
    public void DueLine_UsesTheClause()
    {
        var reason = RuleExplainer.ExplainRollReason(Cases["rollreason.weekend"]());
        var task = (CreateTaskIntent)Tests.Plans.PlanSamples.Intent(IntentKind.CreateTask) with
        {
            ComputedDate = new LocalDate(2027, 6, 12),
            DueDate = new LocalDate(2027, 6, 14),
            RollReason = reason,
        };

        var text = RuleExplainer.ExplainIntent(task, ContentAssurance.MigratedDraft, null);

        Assert.Contains("Computed 12 Jun 2027, rolled to Monday 14 Jun 2027 because " + reason + ".", text, StringComparison.Ordinal);
    }
}
