using System.Text;
using System.Text.Json.Nodes;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Canonical;
using Xunit;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// The plan is a pure value with a stable canonical JSON (FR-01, FR-03): identical inputs give byte-identical output, whatever the run,
/// the culture or the property order, and the closed set of intent kinds fails closed (ADR-039).
/// </summary>
public class OutcomePlanJsonTests
{
    // The canonical JSON of PlanSamples.SmallPlan(), written out. A change that moves a byte of this is a change to the stored plan
    // contract and must be a decision, not a side effect. Keys are in RFC 8785 order (ordinal), no whitespace.
    private static string GoldenSmallPlan(string intentId) =>
        "{\"asOf\":\"2026-12-08\",\"calendarVersions\":[\"USPTO 2027.1\"],\"diagnostics\":[],\"engineVersion\":\"1.0.0\","
        + "\"intents\":[{\"blockId\":\"block-1\",\"closeMode\":\"quick\",\"closureGroup\":\"response\",\"computedDate\":\"2027-02-28\","
        + "\"dueDate\":\"2027-03-01\",\"eventKind\":\"Task\",\"finalDueDate\":\"2027-05-31\",\"gate\":\"Auto\",\"intentId\":\"" + intentId + "\","
        + "\"kind\":\"CreateTask\",\"memberKey\":\"ssp\",\"reminders\":\"standard\",\"rollReason\":\"Sunday -> Monday\",\"taskClass\":\"Mandatory\","
        + "\"trace\":{\"authorities\":[{\"authorityCode\":\"35USC133\",\"locator\":\"35 U.S.C. 133\",\"quote\":\"such period shall not be less than thirty days\"}],"
        + "\"effectiveDate\":\"2026-11-30\",\"facts\":[{\"name\":\"action.baseDate\",\"value\":\"2026-11-30\"},{\"name\":\"asset.parent\"}],"
        + "\"rule\":{\"contentHash\":\"" + PlanSamples.ContentHash + "\",\"ruleKey\":\"US-PAT-OA-NONFINAL\",\"version\":7},"
        + "\"steps\":[{\"argument\":\"action.baseDate\",\"operator\":\"anchor\",\"savedAs\":\"mailed\",\"value\":\"2026-11-30\"},"
        + "{\"argument\":\"3 months\",\"operator\":\"plus\",\"value\":\"2027-02-28\"},"
        + "{\"argument\":\"forward USPTO 2027.1\",\"operator\":\"roll\",\"value\":\"2027-03-01\"}]},"
        + "\"typeCode\":\"PAT.RESP.OA\"}],\"release\":\"2027.Q1\",\"schemaVersion\":\"1.0\","
        + "\"source\":{\"actionId\":\"action-0001\",\"actionTypeCode\":\"US.PAT.OA.NONFINAL.MAILED\"}}";

    private static string CanonicalText(OutcomePlan plan) => Encoding.UTF8.GetString(PlanJson.Canonical(plan));

    // ── Stable canonical JSON (acceptance criterion 3) ───────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "FR-03: the canonical JSON of a plan is exactly the documented bytes")]
    public void TheCanonicalJsonIsTheDocumentedBytes()
    {
        var plan = PlanSamples.SmallPlan();

        Assert.Equal(GoldenSmallPlan(plan.Intents[0].IntentId), CanonicalText(plan));
    }

    [Fact(DisplayName = "FR-03: two plans built separately from the same inputs give byte-identical canonical JSON and the same hash")]
    public void TwoFreshPlansGiveIdenticalBytes()
    {
        var first = PlanSamples.FullPlan();
        var second = PlanSamples.FullPlan();

        Assert.NotSame(first, second);
        Assert.Equal(PlanJson.Canonical(first), PlanJson.Canonical(second));
        Assert.Equal(PlanJson.Hash(first), PlanJson.Hash(second));
        Assert.True(ContentHash.IsWellFormed(PlanJson.Hash(first)));
    }

    [Theory(DisplayName = "FR-03: the canonical JSON and its hash do not depend on the thread culture")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("fr-FR")]
    public void TheBytesIgnoreTheCulture(string culture)
    {
        var expected = PlanJson.Canonical(PlanSamples.FullPlan());
        var expectedHash = PlanJson.Hash(PlanSamples.FullPlan());

        var (bytes, hash) = CultureScope.Run(culture, () => (PlanJson.Canonical(PlanSamples.FullPlan()), PlanJson.Hash(PlanSamples.FullPlan())));

        Assert.Equal(expected, bytes);
        Assert.Equal(expectedHash, hash);
    }

    [Fact(DisplayName = "FR-03: the plan survives a write and a read: parsing the written plan gives the same canonical bytes")]
    public void ARoundTripKeepsTheBytes()
    {
        var plan = PlanSamples.FullPlan();

        var parsed = PlanJson.Parse(PlanJson.Serialize(plan));

        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(parsed));
        Assert.Equal(plan.Intents.Count, parsed.Intents.Count);
        Assert.Equal(plan.Intents.Select(i => i.GetType()), parsed.Intents.Select(i => i.GetType()));
    }

    [Fact(DisplayName = "FR-03: property order in the input does not change the canonical bytes")]
    public void PropertyOrderDoesNotMatter()
    {
        var plan = PlanSamples.FullPlan();
        var reversed = ReverseProperties(JsonNode.Parse(PlanJson.Serialize(plan))!).ToJsonString();

        Assert.NotEqual(Encoding.UTF8.GetString(PlanJson.Serialize(plan)), reversed);
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(PlanJson.Parse(reversed)));
    }

    [Fact(DisplayName = "FR-03: a plan holds its intents in declared order and the order is part of the bytes")]
    public void TheOrderOfIntentsIsPartOfThePlan()
    {
        var forward = PlanSamples.Plan([PlanSamples.Intent(IntentKind.CreateTask), PlanSamples.Intent(IntentKind.Notify)]);
        var backward = PlanSamples.Plan([PlanSamples.Intent(IntentKind.Notify), PlanSamples.Intent(IntentKind.CreateTask)]);

        Assert.NotEqual(PlanJson.Hash(forward), PlanJson.Hash(backward));
    }

    [Fact(DisplayName = "FR-03: changing one date changes the hash")]
    public void ChangingADateChangesTheHash()
    {
        var plan = PlanSamples.SmallPlan();
        var later = plan with { AsOf = plan.AsOf.PlusDays(1) };

        Assert.NotEqual(PlanJson.Hash(plan), PlanJson.Hash(later));
    }

    [Fact(DisplayName = "FR-09: the derivation trace round-trips: rule, steps, facts and authorities")]
    public void TheTraceRoundTrips()
    {
        var parsed = PlanJson.Parse(PlanJson.Serialize(PlanSamples.SmallPlan()));
        var trace = parsed.Intents[0].Trace;

        Assert.Equal("US-PAT-OA-NONFINAL", trace.Rule.RuleKey);
        Assert.Equal(7, trace.Rule.Version);
        Assert.Equal(PlanSamples.ContentHash, trace.Rule.ContentHash);
        Assert.Equal(
            ["anchor mailed 2026-11-30", "plus 3 months -> 2027-02-28", "roll forward USPTO 2027.1 -> 2027-03-01"],
            trace.Steps.Select(s => s.Render()));
        Assert.Equal(["action.baseDate", "asset.parent"], trace.Facts.Select(f => f.Name));
        Assert.Null(trace.Facts[1].Value);
        Assert.Equal("35USC133", Assert.Single(trace.Authorities).AuthorityCode);
    }

    [Fact(DisplayName = "FR-09: a trace step renders as the date library's own line, with ISO dates, whatever the culture")]
    public void ATraceStepRendersLikeTheDateLibrary()
    {
        var step = new Spaarke.Rules.Dates.DateTraceStep("plus", "3 months", "due", new NodaTime.LocalDate(2027, 2, 28));

        var line = CultureScope.Run("ar-SA", () => TraceStep.From(step).Render());

        Assert.Equal(step.Render(), line);
        Assert.Equal("plus 3 months -> due 2027-02-28", line);
    }

    [Theory(DisplayName = "NFR-01: ToString of the plan types does not depend on the thread culture")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public void ToStringIgnoresTheCulture(string culture)
    {
        string Print() => string.Join("|", PlanSamples.FullPlan().Intents.Select(i => i.ToString()).Append(PlanSamples.FullPlan().ToString()));

        var invariant = CultureScope.Run("", Print);

        Assert.Equal(invariant, CultureScope.Run(culture, Print));
        Assert.Contains("2027-03-01", invariant, StringComparison.Ordinal);
    }

    // ── Negative: the closed set of intent kinds (acceptance criterion 5, ADR-039) ───────────────────────────────────────

    [Fact(DisplayName = "Negative: an unknown intent kind fails to deserialise")]
    public void AnUnknownKindFailsToDeserialise()
    {
        var json = Mutate(node => node["intents"]![0]!["kind"] = "RebuildTheDocket");

        var error = Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));

        Assert.NotEmpty(error.Detail);
    }

    [Theory(DisplayName = "Negative: a kind spelled any other way fails to deserialise (no case folding, no integers)")]
    [InlineData("createTask")]
    [InlineData("CREATETASK")]
    [InlineData("CreateEvent")]
    [InlineData("")]
    public void AMisspelledKindFails(string kind)
    {
        var json = Mutate(node => node["intents"]![0]!["kind"] = kind);

        Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));
    }

    [Fact(DisplayName = "Negative: a numeric kind fails to deserialise")]
    public void ANumericKindFails()
    {
        var json = Mutate(node => node["intents"]![0]!["kind"] = 0);

        Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));
    }

    [Fact(DisplayName = "Negative: an intent with no kind fails to deserialise")]
    public void AMissingKindFails()
    {
        var json = Mutate(node => node["intents"]![0]!.AsObject().Remove("kind"));

        Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));
    }

    [Fact(DisplayName = "Negative: a known kind carrying another kind's property fails (unknown property)")]
    public void AForeignPropertyFails()
    {
        var json = Mutate(node => node["intents"]![0]!["template"] = "deadline-created");

        Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));
    }

    [Fact(DisplayName = "Negative: a missing required property fails and names the pointer")]
    public void AMissingRequiredPropertyFails()
    {
        var json = Mutate(node => node["intents"]![0]!.AsObject().Remove("typeCode"));

        var error = Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));

        Assert.Contains("typeCode", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory(DisplayName = "Negative: a gate spelled any other way, or as a number, fails")]
    [InlineData("auto")]
    [InlineData("Allow")]
    public void ABadGateFails(string gate)
    {
        var json = Mutate(node => node["intents"]![0]!["gate"] = gate);

        Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));
    }

    [Fact(DisplayName = "Negative: a numeric gate fails")]
    public void ANumericGateFails()
    {
        var json = Mutate(node => node["intents"]![0]!["gate"] = 0);

        Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));
    }

    [Fact(DisplayName = "Negative: an explicit null fails: omit the property instead")]
    public void AnExplicitNullFails()
    {
        var json = Mutate(node => node["release"] = null);

        var error = Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));

        Assert.Equal("/release", error.Pointer);
    }

    [Fact(DisplayName = "Negative: a duplicate property fails")]
    public void ADuplicatePropertyFails()
    {
        var text = Encoding.UTF8.GetString(PlanJson.Serialize(PlanSamples.SmallPlan()));
        var json = text.Replace("\"engineVersion\":\"1.0.0\"", "\"engineVersion\":\"1.0.0\",\"engineVersion\":\"2.0.0\"", StringComparison.Ordinal);

        Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));
    }

    [Theory(DisplayName = "Negative: a date that is not yyyy-MM-dd, or does not exist, fails")]
    [InlineData("2026-12-8")]
    [InlineData("2026-02-30")]
    [InlineData("08/12/2026")]
    public void ABadDateFails(string date)
    {
        var json = Mutate(node => node["asOf"] = date);

        Assert.Throws<PlanModelException>(() => PlanJson.Parse(json));
    }

    [Fact(DisplayName = "Negative: text that is not JSON fails with a PlanModelException")]
    public void NotJsonFails()
    {
        Assert.Throws<PlanModelException>(() => PlanJson.Parse("{ not json"));
        Assert.Throws<PlanModelException>(() => PlanJson.Parse("[]"));
        Assert.False(PlanJson.TryParse("{", out var plan, out var error));
        Assert.Null(plan);
        Assert.NotNull(error);
    }

    [Fact(DisplayName = "Negative: a lone surrogate in the text fails")]
    public void ALoneSurrogateFails()
    {
        Assert.Throws<PlanModelException>(() => PlanJson.Parse("{\"engineVersion\":\"\ud800\"}"));
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static string Mutate(Action<JsonNode> change)
    {
        var node = JsonNode.Parse(PlanJson.Serialize(PlanSamples.SmallPlan()))!;
        change(node);
        return node.ToJsonString();
    }

    private static JsonNode ReverseProperties(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                var reversed = new JsonObject();
                foreach (var pair in obj.Reverse())
                {
                    reversed[pair.Key] = ReverseProperties(pair.Value!.DeepClone());
                }

                return reversed;
            case JsonArray array:
                var items = new JsonArray();
                foreach (var item in array)
                {
                    items.Add(ReverseProperties(item!.DeepClone()));
                }

                return items;
            default:
                return node.DeepClone();
        }
    }
}
