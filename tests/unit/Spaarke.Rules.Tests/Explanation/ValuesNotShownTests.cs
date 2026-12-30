using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// The explanation of an intent with the values of named facts left out: the names stay, one fixed text stands in the place of every value, and
/// nothing else changes. Without names the text is the one the snapshots pin.
/// </summary>
public class ValuesNotShownTests
{
    private const string Fact = "asset.status.stageCode";
    private const string NotShown = "(value not shown)";
    private static readonly HashSet<string> Names = [Fact];

    private static string Explain(PlanIntent intent, IReadOnlySet<string>? notShown = null) =>
        RuleExplainer.ExplainIntent(intent, ContentAssurance.MigratedDraft, "2027.Q1", notShown);

    private static string[] Lines(string text) => text.Split('\n').Select(l => l.Trim()).ToArray();

    private static PlanIntent Reading(string? value) => PlanSamples.Intent(IntentKind.CreateTask) with
    {
        Trace = PlanSamples.Trace() with { Facts = [new TraceFact { Name = "asset.ipType", Value = "PATENT" }, new TraceFact { Name = Fact, Value = value }] },
    };

    private static UpdateFieldIntent Update(string value) => (UpdateFieldIntent)PlanSamples.Intent(IntentKind.UpdateField) with
    {
        Field = Fact,
        ValueKind = RuleValueKind.Code,
        DateValue = null,
        Value = RuleOutcomeValue.FromText(value),
    };

    private static HoldChangeIntent Hold(string? old, string recalculated) => (HoldChangeIntent)PlanSamples.Intent(IntentKind.HoldChange) with
    {
        Field = Fact,
        OldValue = old,
        NewValue = recalculated,
    };

    private static PlanIntent AnchoredOn(string fact, LocalDate? date) => PlanSamples.Intent(IntentKind.CreateTask) with
    {
        Trace = PlanSamples.Trace() with
        {
            Steps = [TraceStep.From(new DateTraceStep(DateTraceStep.AnchorOperator, fact, null, date)), TraceStep.From(new DateTraceStep("plus", "P3M", null, date?.PlusMonths(3)))],
        },
    };

    public static TheoryData<IntentKind> EveryKind => new(Enum.GetValues<IntentKind>());

    [Theory(DisplayName = "Values not shown: without names, with none, and with names the intent does not read, the text is the same byte for byte")]
    [MemberData(nameof(EveryKind))]
    public void WithoutANameItReads_TheTextIsTheSame(IntentKind kind)
    {
        var intent = PlanSamples.Intent(kind);
        var text = RuleExplainer.ExplainIntent(intent, ContentAssurance.MigratedDraft, "2027.Q1");

        Assert.Equal(text, Explain(intent, null));
        Assert.Equal(text, Explain(intent, new HashSet<string>()));
        Assert.Equal(text, Explain(intent, Names));
        Assert.DoesNotContain(NotShown, text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Values not shown: a fact read keeps its name, and a set and an empty value are the same line; every other line stays")]
    public void AFactRead_KeepsItsName()
    {
        var set = Explain(Reading("GRANTED"), Names);

        Assert.Equal(set, Explain(Reading(null), Names));
        Assert.Equal(Lines(Explain(Reading("GRANTED"))).Select(l => l == $"- {Fact} = GRANTED" ? $"- {Fact} = {NotShown}" : l), Lines(set));
        Assert.Contains("- asset.ipType = PATENT", Lines(set));
        Assert.Contains($"- {Fact} = (does not apply)", Lines(Explain(Reading(null)))); // the control: shown, they differ
    }

    [Fact(DisplayName = "Values not shown: a field update of the fact names the field only")]
    public void AFieldUpdate_NamesTheFieldOnly()
    {
        Assert.Equal($"Set {Fact} to {NotShown}", Lines(Explain(Update("GRANTED"), Names))[0]);
        Assert.Equal(Explain(Update("GRANTED"), Names), Explain(Update("CLOSED"), Names));
        Assert.Equal($"Set {Fact} to the code GRANTED", Lines(Explain(Update("GRANTED")))[0]);
    }

    [Fact(DisplayName = "Values not shown: a held update of the fact shows neither the value on the record nor the recalculated one, and a record without a value looks the same")]
    public void AHeldUpdate_ShowsNeitherValue()
    {
        var text = Explain(Hold("FILED", "GRANTED"), Names);

        Assert.Equal($"Hold a recalculated change to {Fact} for acceptance: now {NotShown}, recalculated as {NotShown} (from the release 2027.Q2)", Lines(text)[0]);
        Assert.Equal(text, Explain(Hold(null, "CLOSED"), Names));
        Assert.NotEqual(Explain(Hold("FILED", "GRANTED")), Explain(Hold(null, "GRANTED")));
    }

    [Fact(DisplayName = "Values not shown: a derivation that starts from such a date is not written, whether the date is set or missing; one that starts elsewhere stays")]
    public void ADerivationFromTheFact_IsNotWritten()
    {
        const string date = "asset.dates.grant";
        var names = new HashSet<string> { date };
        var set = Explain(AnchoredOn(date, new LocalDate(2026, 3, 4)), names);

        Assert.Equal(set, Explain(AnchoredOn(date, null), names));
        Assert.Equal(set, Explain(AnchoredOn("asset.dates.filing|" + date, null), names));
        Assert.Contains("Derivation: " + NotShown, Lines(set));
        Assert.DoesNotContain("2026", string.Join('\n', Lines(set).SkipWhile(l => !l.StartsWith("Derivation", StringComparison.Ordinal)).TakeWhile(l => l != "Facts read:")), StringComparison.Ordinal);
        Assert.Contains("Start from asset.dates.filing: 4 Mar 2026", Explain(AnchoredOn("asset.dates.filing", new LocalDate(2026, 3, 4)), names), StringComparison.Ordinal);
    }
}
