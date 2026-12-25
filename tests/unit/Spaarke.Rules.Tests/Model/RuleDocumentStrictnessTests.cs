using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// The model is strict where the schema is closed (FR-01): it loads exactly what the schema allows, and it names where it refused.
/// Each test changes one thing in a valid example and expects one result.
/// </summary>
public class RuleDocumentStrictnessTests
{
    private const string Family = "rule.valid.deadline-family.json";
    private const string ClosedByAction = "rule.valid.deadline-family-closed-by-action.json";
    private const string Cycle = "rule.valid.cycle-schedule-helios.json";
    private const string Notice = "rule.valid.notice.json";
    private const string FieldDerivation = "rule.valid.field-derivation.json";

    private static RuleModelException Refused(JsonNode document) =>
        Assert.Throws<RuleModelException>(() => RuleJson.Parse(RuleTestContent.Text(document)));

    private static RuleModelException Refused(string file, Action<JsonNode> change)
    {
        var node = RuleTestContent.LoadNode(file);
        change(node);
        return Refused(node);
    }

    // ── Unknown property (acceptance criterion: an unknown property fails deserialisation) ───────────────────────────────

    [Fact(DisplayName = "Negative: the 001 example with an unknown property fails to load")]
    public void TheUnknownPropertyExampleFailsToLoad()
    {
        var error = Assert.Throws<RuleModelException>(() => RuleJson.Parse(RuleTestContent.ReadExample("rule.invalid.unknown-property.json")));

        Assert.Contains("could not be mapped", error.Detail, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Negative: an unknown property fails to load at any depth, and the pointer names the object it is in")]
    [InlineData("/")]
    [InlineData("/match")]
    [InlineData("/match/tests/0")]
    [InlineData("/effective")]
    [InlineData("/members/0")]
    [InlineData("/members/0/activation")]
    [InlineData("/members/0/formula/0")]
    [InlineData("/members/0/formula/1")]
    [InlineData("/members/0/formula/2")]
    [InlineData("/closureGroups/0")]
    [InlineData("/closureGroups/0/closingActions/0")]
    [InlineData("/blockClosingActions/0")]
    [InlineData("/sources/0")]
    public void AnUnknownPropertyFailsAtAnyDepth(string objectPointer)
    {
        var node = RuleTestContent.LoadNode(Family);
        var target = objectPointer == "/" ? node : Navigate(node, objectPointer);
        target.AsObject()["bogus"] = 1;

        var error = Refused(node);

        Assert.Equal((objectPointer == "/" ? string.Empty : objectPointer) + "/bogus", error.Pointer);
    }

    [Fact(DisplayName = "Negative: an unknown property fails to load inside an outcome, a watch, a cycle and an unrecognised-free block")]
    public void AnUnknownPropertyFailsInOutcomeWatchAndCycle()
    {
        Assert.Contains("bogus", Refused(Notice, n => n["outcomes"]![0]!["bogus"] = true).Message, StringComparison.Ordinal);
        Assert.Contains("bogus", Refused("rule.valid.watch.json", n => n["watch"]!["bogus"] = true).Message, StringComparison.Ordinal);
        Assert.Contains("bogus", Refused(Cycle, n => n["cycle"]!["base"]!["bogus"] = true).Message, StringComparison.Ordinal);
        Assert.Contains("bogus", Refused(Cycle, n => n["cycle"]!["roll"]!["bogus"] = true).Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Negative: a property the schema gives to another operator is unknown on this one (a plus step has no calendar)")]
    public void AFieldOfAnotherOperatorIsUnknown()
    {
        var error = Refused(Family, n => n["members"]![0]!["formula"]![1]!["calendar"] = "USPTO");

        Assert.Contains("calendar", error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Negative: property names are case-sensitive")]
    public void PropertyNamesAreCaseSensitive()
    {
        var node = RuleTestContent.LoadNode(Family);
        node.AsObject().Remove("ruleKey");
        node["RuleKey"] = "US-PAT-OA-NONFINAL";

        Refused(node);
    }

    // ── Required, null, duplicate, wrong type ────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Negative: a missing required property fails to load")]
    [InlineData("ruleKey")]
    [InlineData("version")]
    [InlineData("effective")]
    [InlineData("match")]
    [InlineData("sources")]
    [InlineData("hitPolicy")]
    public void AMissingRequiredPropertyFails(string property)
    {
        var error = Refused(Family, n => n.AsObject().Remove(property));

        Assert.Contains(property, error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Negative: a missing required property of a nested object fails to load")]
    public void AMissingNestedRequiredPropertyFails()
    {
        Refused(Family, n => n["members"]![0]!.AsObject().Remove("gate"));
        Refused(Family, n => n["members"]![0]!["formula"]![0]!.AsObject().Remove("kind"));
        Refused(Family, n => n["closureGroups"]![0]!.AsObject().Remove("closeGate"));
        Refused(Family, n => n["match"]!["tests"]![0]!.AsObject().Remove("values"));
    }

    [Fact(DisplayName = "Negative: an explicit null fails to load, and the pointer names it (the schema has no nullable field)")]
    public void AnExplicitNullFails()
    {
        var error = Refused(Family, n => n["description"] = null);

        Assert.Equal("/description", error.Pointer);

        Assert.Equal("/members/0/finalDueMember", Refused(Family, n => n["members"]![0]!["finalDueMember"] = null).Pointer);
        Assert.Equal("/match/tests/0/values/0", Refused(Family, n => n["match"]!["tests"]![0]!["values"]![0] = null).Pointer);
    }

    [Fact(DisplayName = "Negative: a duplicate property fails to load")]
    public void ADuplicatePropertyFails()
    {
        var json = RuleTestContent.Text(RuleTestContent.LoadNode(Family)).Replace("\"version\":1", "\"version\":1,\"version\":2", StringComparison.Ordinal);

        Assert.Throws<RuleModelException>(() => RuleJson.Parse(json));
    }

    [Theory(DisplayName = "Negative: malformed JSON, a non-object root and an empty document fail to load")]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("{\"a\":1,}")]
    [InlineData("{/*c*/}")]
    public void MalformedDocumentsFail(string json)
    {
        Assert.Throws<RuleModelException>(() => RuleJson.Parse(json));
    }

    [Theory(DisplayName = "Negative: a lone surrogate (as a character or as a JSON escape, in a value or a key) fails to load instead of becoming U+FFFD")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ALoneSurrogateFailsToLoad(bool asEscape, bool inKey)
    {
        // The character form is built at run time: a lone surrogate in a C# attribute argument does not survive compilation.
        var text = asEscape ? "\\ud800" : ((char)0xD800).ToString();
        var json = inKey ? "{\"" + text + "\":1}" : "{\"title\":\"" + text + "\"}";

        var ex = Assert.Throws<RuleModelException>(() => RuleJson.Parse(json));

        Assert.NotEmpty(ex.Detail);
    }

    [Fact(DisplayName = "Negative: a value of the wrong JSON type fails to load")]
    public void AWrongJsonTypeFails()
    {
        Refused(Family, n => n["version"] = "1");
        Refused(Family, n => n["title"] = 5);
        Refused(Family, n => n["members"] = "none");
        Refused(Family, n => n["scope"]!["offices"] = "US");
        Refused(Family, n => n["match"]!["tests"]![1]!["matchesNull"] = "yes");
        Refused(Family, n => n["match"]!["tests"]![0]!["values"]![0] = true);
    }

    // ── Closed sets ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Negative: an unknown closed-set value fails to load (including a wrong case and an integer)")]
    [InlineData("deadlinefamily")]
    [InlineData("Deadline")]
    [InlineData("")]
    public void AnUnknownEnumValueFails(string value)
    {
        Refused(Family, n => n["ruleType"] = value);
    }

    [Theory(DisplayName = "Negative (task 606b): an unknown stage fails to load, with the pointer on stage: not a stage, another case, an integer, empty")]
    [InlineData("PENDING")]
    [InlineData("filing")]
    [InlineData("Prosecution")]
    [InlineData("")]
    public void AnUnknownStageFails(string value)
    {
        Assert.Equal("/stage", Refused(Family, n => n["stage"] = value).Pointer);
    }

    [Fact(DisplayName = "Negative (task 606b): a stage is never read from an integer or null")]
    public void AStageIsNeverAnIntegerOrNull()
    {
        Refused(Family, n => n["stage"] = 1);
        Refused(Family, n => n["stage"] = null);
    }

    [Fact(DisplayName = "Negative: a closed set is never read from an integer, and a name is case-sensitive")]
    public void AnEnumIsNeverReadFromAnIntegerOrAnotherCase()
    {
        Refused(Family, n => n["ruleType"] = 0);
        Refused(Family, n => n["hitPolicy"] = "unique");
        Refused(Family, n => n["assurance"] = "Migrated-Draft");
        Refused(Family, n => n["members"]![0]!["closeMode"] = "Confirm");
        Refused(Family, n => n["scope"]!["ipTypes"]![0] = "patent");
    }

    [Fact(DisplayName = "Negative: 'verified' is not an assurance in v1 (the 001 example)")]
    public void VerifiedIsNotAnAssurance()
    {
        Assert.Throws<RuleModelException>(() => RuleJson.Parse(RuleTestContent.ReadExample("rule.invalid.verified-assurance.json")));
    }

    [Fact(DisplayName = "Negative: an unknown operator, test, outcome type and activation fail to load")]
    public void AnUnknownDiscriminatorFails()
    {
        Refused(Family, n => n["members"]![0]!["formula"]![1]!["op"] = "multiply");
        Refused(Family, n => n["members"]![0]!["activation"]!["on"] = "never");
        Refused(Family, n => n["match"]!["tests"]![0]!["test"] = "regex");
        Refused(Notice, n => n["outcomes"]![0]!["type"] = "Teleport");
    }

    [Fact(DisplayName = "Negative: a step or an outcome without its discriminator fails to load, and the pointer names the object")]
    public void AMissingDiscriminatorFails()
    {
        Assert.Equal("/members/0/formula/1", Refused(Family, n => n["members"]![0]!["formula"]![1]!.AsObject().Remove("op")).Pointer);
        Assert.Equal("/outcomes/0", Refused(Notice, n => n["outcomes"]![0]!.AsObject().Remove("type")).Pointer);
    }

    [Fact(DisplayName = "Negative: an unknown operator or activation names the discriminator value and the object")]
    public void AnUnknownDiscriminatorIsNamed()
    {
        var step = Refused(Family, n => n["members"]![0]!["formula"]![1]!["op"] = "multiply");
        var activation = Refused(Family, n => n["members"]![0]!["activation"]!["on"] = "never");

        Assert.Equal("/members/0/formula/1", step.Pointer);
        Assert.Contains("'multiply'", step.Detail, StringComparison.Ordinal);
        Assert.Equal("/members/0/activation", activation.Pointer);
        Assert.DoesNotContain("LineNumber", step.Detail, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Negative: the cycle base accepts only its three kinds (memberDate belongs to a formula, not to a base)")]
    public void ACycleBaseKindIsASubset()
    {
        Refused(Cycle, n => n["cycle"]!["base"]!["kind"] = "memberDate");
    }

    // ── Flags, integers, dates ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Negative: a flag written false fails to load: absent is the one spelling of false")]
    [InlineData("terminal")]
    public void AFlagWrittenFalseFails(string flag)
    {
        var error = Refused(ClosedByAction, n => n["members"]![0]![flag] = false);

        Assert.Contains("flag", error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Negative: the inferred and reviewed flags and the cycle flags cannot be false either")]
    public void TheOtherFlagsCannotBeFalse()
    {
        Refused(Family, n => n["closureGroups"]![0]!["inferred"] = false);
        Refused(Family, n => n["closureGroups"]![1]!["reviewed"] = false);
        Refused(Cycle, n => n["cycle"]!["inheritPaidTermsFromParent"] = false);
        Refused(Cycle, n => n["cycle"]!["paidOtherChannelBeforeServiceStart"] = false);
    }

    [Fact(DisplayName = "An absent flag is false and a present one is true")]
    public void AFlagIsPresentOrAbsent()
    {
        var document = RuleJson.Parse(RuleTestContent.ReadExample(Family));

        Assert.True(document.Members![3].Terminal);
        Assert.False(document.Members[0].Terminal);
        Assert.True(document.ClosureGroups![0].Inferred);
        Assert.False(document.ClosureGroups[0].Reviewed);
    }

    [Fact(DisplayName = "An integer is an integer whatever its spelling: 1, 1.0 and 1e0 load alike")]
    public void AnIntegerHasOneMeaning()
    {
        foreach (var spelling in new[] { "1", "1.0", "1e0", "10e-1" })
        {
            var json = RuleTestContent.Text(RuleTestContent.LoadNode(Family)).Replace("\"version\":1", "\"version\":" + spelling, StringComparison.Ordinal);

            Assert.Equal(1, RuleJson.Parse(json).Version);
        }
    }

    [Theory(DisplayName = "Negative: a fraction, a huge number or a non-number where an integer is required fails to load")]
    [InlineData("1.5")]
    [InlineData("99999999999999999999999")]
    [InlineData("\"1\"")]
    [InlineData("true")]
    public void ANonIntegerFails(string version)
    {
        var json = RuleTestContent.Text(RuleTestContent.LoadNode(Family)).Replace("\"version\":1", "\"version\":" + version, StringComparison.Ordinal);

        Assert.Throws<RuleModelException>(() => RuleJson.Parse(json));
    }

    [Theory(DisplayName = "Negative: an integer beyond 2^53 fails to load at its pointer (CanonicalJson could not hash it)")]
    [InlineData("9007199254740993")]
    [InlineData("-9007199254740993")]
    [InlineData("9007199254740993.0")]
    [InlineData("9223372036854775807")]
    public void AnIntegerBeyondTheSafeRangeFailsAtItsPointer(string literal)
    {
        var inTest = new JsonObject { ["attr"] = "asset.x", ["test"] = "in" };
        var range = new JsonObject { ["attr"] = "asset.y", ["test"] = "range" };

        var testValue = Refused(FieldDerivation, n => { inTest["values"] = new JsonArray(JsonNode.Parse(literal)); n["match"]!["tests"] = new JsonArray(inTest); });
        Assert.Equal("/match/tests/0/values/0", testValue.Pointer);

        var bound = Refused(FieldDerivation, n => { range["min"] = JsonNode.Parse(literal); n["match"]!["tests"] = new JsonArray(range); });
        Assert.Equal("/match/tests/0/min", bound.Pointer);

        var outcome = Refused(FieldDerivation, n => n["outcomes"]![0]!["value"] = JsonNode.Parse(literal));
        Assert.Equal("/outcomes/0/value", outcome.Pointer);
    }

    [Theory(DisplayName = "2^53 itself is the largest integer a rule may hold, and it hashes")]
    [InlineData("9007199254740992")]
    [InlineData("-9007199254740992")]
    public void TheSafeRangeEdgeLoadsAndHashes(string literal)
    {
        var node = RuleTestContent.LoadNode(FieldDerivation);
        node["match"]!["tests"] = new JsonArray(new JsonObject { ["attr"] = "asset.y", ["test"] = "range", ["min"] = JsonNode.Parse(literal) });

        var document = RuleJson.Parse(RuleTestContent.Text(node));

        Assert.Equal(long.Parse(literal, System.Globalization.CultureInfo.InvariantCulture), ((RangeTest)document.Match.Tests[0]).Min!.Value.Integer);
        Assert.NotEmpty(Spaarke.Rules.Canonical.CanonicalJson.Serialize(document));
    }

    [Theory(DisplayName = "Negative: a date that is not yyyy-MM-dd, or does not exist, fails to load")]
    [InlineData("2024-1-1")]
    [InlineData("2024/01/01")]
    [InlineData("20240101")]
    [InlineData("2024-02-30")]
    [InlineData("2024-13-01")]
    [InlineData("2024-01-01T00:00:00Z")]
    [InlineData("٢٠٢٤-01-01")]
    [InlineData("")]
    public void ABadDateFails(string date)
    {
        var error = Refused(Family, n => n["effective"]!["from"] = date);

        Assert.Equal("/effective/from", error.Pointer);
    }

    [Fact(DisplayName = "A leap day is a valid date")]
    public void ALeapDayLoads()
    {
        var node = RuleTestContent.LoadNode(Family);
        node["effective"]!["from"] = "2024-02-29";

        var document = RuleJson.Parse(RuleTestContent.Text(node));

        Assert.Equal(new NodaTime.LocalDate(2024, 2, 29), document.Effective.From);
    }

    // ── Key order ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "The discriminator may appear anywhere in its object (key order never changes meaning)")]
    public void ADiscriminatorMayComeLast()
    {
        var node = RuleTestContent.LoadNode(Family);
        foreach (var member in node["members"]!.AsArray())
        {
            foreach (var step in member!["formula"]!.AsArray())
            {
                var obj = step!.AsObject();
                var op = obj["op"]!.GetValue<string>();
                obj.Remove("op");
                obj["op"] = op; // now the last property
            }

            var activation = member["activation"]!.AsObject();
            var on = activation["on"]!.GetValue<string>();
            activation.Remove("on");
            activation["on"] = on;
        }

        var document = RuleJson.Parse(RuleTestContent.Text(node));

        Assert.IsType<AnchorStep>(document.Members![0].Formula[0]);
        Assert.IsType<TriggerActivation>(document.Members[0].Activation);
    }

    // ── Loading surfaces ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Bytes load like text, and a UTF-8 byte-order mark is skipped")]
    public void BytesLoadLikeText()
    {
        var text = RuleTestContent.ReadExample(Notice);
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(bytes).ToArray();

        Assert.Equal(RuleJson.Parse(text).RuleKey, RuleJson.Parse(bytes).RuleKey);
        Assert.Equal(RuleJson.Parse(text).RuleKey, RuleJson.Parse(withBom).RuleKey);
    }

    [Fact(DisplayName = "TryParse reports a failure instead of throwing it")]
    public void TryParseReportsFailure()
    {
        Assert.True(RuleJson.TryParse(RuleTestContent.ReadExample(Notice), out var document, out var none));
        Assert.NotNull(document);
        Assert.Null(none);

        Assert.False(RuleJson.TryParse("{}", out var missing, out var error));
        Assert.Null(missing);
        Assert.NotNull(error);
    }

    [Fact(DisplayName = "The pointer of a failure is an RFC 6901 pointer into the document")]
    public void ThePointerIsARfc6901Pointer()
    {
        Assert.Equal("/members/0/formula/1/calendar", Pointer(Family, "/members/0/formula/1", "calendar", "USPTO"));
        Assert.Equal("/outcomes/1/gate", Pointer(Notice, "/outcomes/1", "gate", "Teleport"));
        Assert.Equal("/cycle/roll/mode", Pointer(Cycle, "/cycle/roll", "mode", "sideways"));
    }

    private static string Pointer(string file, string objectPointer, string property, string value)
    {
        var node = RuleTestContent.LoadNode(file);
        Navigate(node, objectPointer).AsObject()[property] = value;

        var error = Assert.Throws<RuleModelException>(() => RuleJson.Parse(RuleTestContent.Text(node)));

        // An unknown property reports the object; an unknown value reports the value. Both name the property in the message.
        return error.Pointer.EndsWith(property, StringComparison.Ordinal) ? error.Pointer : error.Pointer + "/" + property;
    }

    private static JsonNode Navigate(JsonNode root, string pointer)
    {
        var node = root;
        foreach (var token in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node is JsonArray array ? array[int.Parse(token, System.Globalization.CultureInfo.InvariantCulture)]! : node![token]!;
        }

        return node!;
    }
}
