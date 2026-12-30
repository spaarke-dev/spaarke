using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Canonical;
using Spaarke.Rules.Timeline;
using Xunit;
using Fixtures = Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Timeline.TimelineFixtures;

namespace Spaarke.Rules.Tests.Timeline;

/// <summary>
/// Task 114, acceptance criteria 3, 5 and 6: every projected item is typed Projected; a projected item cannot become a write intent;
/// the output is deterministic, byte for byte, whatever the order of the inputs, the run or the culture.
/// </summary>
public sealed class TimelineContractTests
{
    private const BindingFlags Everything = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Type[] TimelineData =
    [
        typeof(ProjectedItem), typeof(ProjectedTrigger), typeof(ProjectedRenewal), typeof(NextStep), typeof(TimelineProjection), typeof(ProjectionDiagnostic),
    ];

    /// <summary>Properties only a plan intent carries: a Task a host writes has an intent id, a gate, an event kind, a block and a due date.</summary>
    private static readonly string[] WriteIntentFields = ["intentId", "gate", "closeMode", "eventKind", "blockId", "dueDate"];

    // ── AC-3: typed Projected ───────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "AC-3: the only status a timeline item can have is Projected, and an item's status cannot be set")]
    public void Status_IsOnlyProjected()
    {
        Assert.Equal(new[] { "Projected" }, Enum.GetNames<TimelineItemStatus>());
        var status = typeof(ProjectedItem).GetProperty(nameof(ProjectedItem.Status))!;
        Assert.False(status.CanWrite);
        Assert.Null(typeof(ProjectedItem).GetField("<Status>k__BackingField", Everything)); // no stored value to set either
    }

    [Fact(DisplayName = "AC-3: every item of a projection, and its JSON, says Projected and carries none of a write intent's fields")]
    public void EveryItem_IsProjected_AndCarriesNoIntentFields()
    {
        var projection = Scenario(reversed: false);
        Assert.NotEmpty(projection.Items);
        Assert.Contains(projection.Items, i => i.Kind == ProjectedItemKind.Task);
        Assert.Contains(projection.Items, i => i.Kind == ProjectedItemKind.RenewalPeriod);
        Assert.All(projection.Items, item => Assert.Equal(TimelineItemStatus.Projected, item.Status));

        using var json = JsonDocument.Parse(TimelineJson.Serialize(projection));
        var items = json.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(projection.Items.Count, items.Count);
        foreach (var item in items)
        {
            Assert.Equal("Projected", item.GetProperty("status").GetString());
            foreach (var field in WriteIntentFields)
            {
                Assert.False(item.TryGetProperty(field, out _), "A projected item carries the write-intent field '" + field + "'.");
            }
        }
    }

    [Fact(DisplayName = "AC-3 control: a real plan intent does carry the fields the projected item must not, so the check above can fire")]
    public void Control_ARealIntentCarriesTheIntentFields()
    {
        var plan = Evaluator.Evaluate(Fixtures.NonFinalContext());
        var intent = plan.Intents[0];

        var node = JsonSerializer.SerializeToNode(intent, intent.GetType(), PlanJson.Options)!.AsObject();

        foreach (var field in new[] { "intentId", "gate", "eventKind" })
        {
            Assert.True(node.ContainsKey(field), "The control intent has no '" + field + "'.");
        }
    }

    // ── AC-5: no write path ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "AC-5: nothing public in the Timeline namespace is, holds or returns a plan intent or a plan")]
    public void TimelineSurface_HoldsNoIntent()
    {
        var types = typeof(TimelineProjector).Assembly.GetExportedTypes().Where(t => t.Namespace == typeof(TimelineProjector).Namespace).ToList();
        Assert.True(types.Count >= 10, "The scan found only " + types.Count + " public Timeline types.");

        var leaks = types.SelectMany(IntentLeaks).ToList();

        Assert.Empty(leaks);
    }

    [Fact(DisplayName = "AC-5: no projected item, step or projection derives from a plan intent, and the data types are sealed")]
    public void TimelineData_IsNotAnIntent_AndIsSealed()
    {
        foreach (var type in TimelineData)
        {
            Assert.False(typeof(PlanIntent).IsAssignableFrom(type), type.Name + " is a plan intent.");
            Assert.True(type.IsSealed, type.Name + " is not sealed, so a subclass could add a write path.");
        }

        var publicTypes = typeof(TimelineProjector).Assembly.GetExportedTypes().Where(t => t.Namespace == typeof(TimelineProjector).Namespace && t.IsClass);
        Assert.All(publicTypes, t => Assert.True(t.IsSealed, t.Name + " is not sealed or static."));
    }

    [Fact(DisplayName = "AC-5: no method in the core turns a projected item, step or projection into an intent or a plan, and none converts implicitly")]
    public void NoMethodConvertsAProjectionIntoAnIntent()
    {
        var violations = typeof(TimelineProjector).Assembly.GetTypes().SelectMany(ConversionsToIntents).ToList();

        Assert.Empty(violations);

        var operators = typeof(TimelineProjector).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(TimelineProjector).Namespace)
            .SelectMany(t => t.GetMethods(Everything))
            .Where(m => m.Name is "op_Implicit" or "op_Explicit")
            .Select(m => m.DeclaringType!.Name + "." + m.Name)
            .ToList();
        Assert.Empty(operators);
    }

    [Theory(DisplayName = "AC-5 controls: the scans fire on a type that exposes an intent, a plan or a conversion, and stay quiet on the real data types")]
    [InlineData(typeof(LeaksAnIntent), true)]
    [InlineData(typeof(LeaksAPlan), true)]
    [InlineData(typeof(LeaksAList), true)]
    [InlineData(typeof(ConvertsAnItem), true)]
    [InlineData(typeof(ProjectedItem), false)]
    [InlineData(typeof(NextStep), false)]
    [InlineData(typeof(TimelineProjection), false)]
    public void Controls_TheScansCanFire(Type type, bool shouldFire)
    {
        var fired = IntentLeaks(type).Any() || ConversionsToIntents(type).Any();

        Assert.Equal(shouldFire, fired);
    }

    // ── AC-6: deterministic ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "AC-6: the same inputs give byte-identical output on every run, and the inputs are not changed by it")]
    public void SameInputs_SameBytes()
    {
        var context = Context(Filed(), [NonFinal(), Maintenance()], openBlocks: [NonFinalBlock()]);
        var settings = Settings("P15Y", 50, ExpectFirstAction(), ExpectGrant());

        var first = TimelineJson.Canonical(TimelineProjector.Project(context, settings));
        var second = TimelineJson.Canonical(TimelineProjector.Project(context, settings));
        var third = TimelineJson.Canonical(TimelineProjector.Project(
            Context(Filed(), [NonFinal(), Maintenance()], openBlocks: [NonFinalBlock()]), // everything built again from scratch
            Settings("P15Y", 50, ExpectFirstAction(), ExpectGrant())));

        Assert.True(first.Length > 1000, "The output is only " + first.Length + " bytes; the scenario proves little.");
        Assert.Equal(first, second);
        Assert.Equal(Hash(first), Hash(second));
        Assert.Equal(Hash(first), Hash(third));
        Assert.Equal(Hash(TimelineJson.Serialize(TimelineProjector.Project(context, settings))), Hash(TimelineJson.Serialize(TimelineProjector.Project(context, settings))));
    }

    [Fact(DisplayName = "AC-6: the order of the rules, expectations, recorded Actions and open blocks does not change the output")]
    public void InputOrder_DoesNotChangeTheBytes()
    {
        Assert.Equal(TimelineJson.Canonical(Scenario(reversed: false)), TimelineJson.Canonical(Scenario(reversed: true)));
        Assert.Equal(TimelineJson.Canonical(Recorded(reversed: false)), TimelineJson.Canonical(Recorded(reversed: true)));
    }

    [Theory(DisplayName = "AC-6: the culture of the host does not change the output")]
    [InlineData("")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("tr-TR")]
    [InlineData("fa-IR")]
    public void Culture_DoesNotChangeTheBytes(string culture)
    {
        var baseline = TimelineJson.Canonical(Scenario(reversed: false));
        var recordedBaseline = TimelineJson.Canonical(Recorded(reversed: false));

        var under = CultureScope.Run(culture, () => TimelineJson.Canonical(Scenario(reversed: false)));
        var recordedUnder = CultureScope.Run(culture, () => TimelineJson.Canonical(Recorded(reversed: false)));

        Assert.Equal(baseline, under);
        Assert.Equal(recordedBaseline, recordedUnder);
    }

    [Fact(DisplayName = "AC-6: dates are written as ISO text, items run in date order, and the schema version is the one the host reads")]
    public void Output_IsIsoDatedAndInDateOrder()
    {
        var projection = Scenario(reversed: false);

        var text = Encoding.UTF8.GetString(TimelineJson.Canonical(projection));
        Assert.Contains("\"date\":\"2027-08-03\"", text, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"Projected\"", text, StringComparison.Ordinal);
        Assert.Equal(TimelineProjection.SupportedSchemaVersion, projection.SchemaVersion);
        Assert.Equal(projection.Items.Select(i => i.Date).Order(), projection.Items.Select(i => i.Date));
    }

    [Fact(DisplayName = "405am: a right without a renewal rule has its kind by name in the contract, and nothing that is not known about it")]
    public void NoRenewalRule_HasItsNameInTheContract()
    {
        var facts = With(With(InForce("2020-02-18"), "asset.office.st3Code", FactValue.OfText("IT")), "asset.filingType.code", FactValue.OfText("XX-PAT-VAL"));

        var text = Encoding.UTF8.GetString(TimelineJson.Canonical(TimelineProjector.Project(Context(facts, [Maintenance()]), Settings("P10Y", 20))));

        var said = Assert.Single(JsonNode.Parse(text)!["diagnostics"]!.AsArray())!.AsObject();
        Assert.Equal("NoRenewalRule", said["kind"]!.GetValue<string>());
        Assert.Contains("(IT, XX-PAT-VAL)", said["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain(said, member => member.Key is "ruleKey" or "memberKey" or "step" or "actionTypeCode" && member.Value is not null);
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A filed application with a first office action and the grant expected, the maintenance cycle that follows, and two open non-final blocks.</summary>
    private static TimelineProjection Scenario(bool reversed)
    {
        CompiledRule[] rules = [NonFinal(), Maintenance()];
        ExpectedActionSpec[] expectations = [ExpectFirstAction(), ExpectGrant()];
        OpenBlock[] blocks =
        [
            NonFinalBlock(),
            new OpenBlock
            {
                BlockId = BlockKeys.BlockId("action-0002", "US-PAT-OA-NONFINAL", 1),
                RuleKey = "US-PAT-OA-NONFINAL",
                RuleVersion = 1,
                BaseDate = Fixtures.Mailed,
            },
        ];
        if (reversed)
        {
            Array.Reverse(rules);
            Array.Reverse(expectations);
            Array.Reverse(blocks);
        }

        return TimelineProjector.Project(Context(Filed(), rules, openBlocks: blocks), Settings("P15Y", 50, expectations));
    }

    /// <summary>A granted right with two cycle rules on its recorded grant, and another recorded Action that starts no cycle.</summary>
    private static TimelineProjection Recorded(bool reversed)
    {
        CompiledRule[] rules = [Maintenance(), Annuity()];
        EvaluationAction[] recorded = [RecordedGrant("2020-02-18"), Fixtures.Action("US.PAT.OA.RESPONSE.FILED", Fixtures.Date("2026-11-01"), "action-response-1")];
        if (reversed)
        {
            Array.Reverse(rules);
            Array.Reverse(recorded);
        }

        return TimelineProjector.Project(Context(InForce("2020-02-18", 1, 1), rules, recorded), Settings("P20Y", 50));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>The types in the signatures of <paramref name="type"/> (fields, properties, methods, constructors) that are a plan intent or a plan.</summary>
    private static IEnumerable<string> IntentLeaks(Type type)
    {
        foreach (var field in type.GetFields(Everything))
        {
            if (Unwrap(field.FieldType).Any(IsWriteType))
            {
                yield return type.Name + "." + field.Name;
            }
        }

        foreach (var property in type.GetProperties(Everything))
        {
            if (Unwrap(property.PropertyType).Any(IsWriteType))
            {
                yield return type.Name + "." + property.Name;
            }
        }

        foreach (var method in type.GetMethods(Everything).Cast<MethodBase>().Concat(type.GetConstructors(Everything)))
        {
            var returned = method is MethodInfo info ? Unwrap(info.ReturnType) : [];
            if (returned.Any(IsWriteType) || method.GetParameters().SelectMany(p => Unwrap(p.ParameterType)).Any(IsWriteType))
            {
                yield return type.Name + "." + method.Name;
            }
        }
    }

    /// <summary>Methods that take a timeline data type and give back an intent or a plan: the path a projected item would need to be written.</summary>
    private static IEnumerable<string> ConversionsToIntents(Type type)
    {
        foreach (var method in type.GetMethods(Everything))
        {
            var takesTimeline = method.GetParameters().SelectMany(p => Unwrap(p.ParameterType)).Any(t => TimelineData.Contains(t));
            if (takesTimeline && Unwrap(method.ReturnType).Any(IsWriteType))
            {
                yield return type.Name + "." + method.Name;
            }
        }
    }

    private static bool IsWriteType(Type type) => typeof(PlanIntent).IsAssignableFrom(type) || type == typeof(OutcomePlan);

    private static List<Type> Unwrap(Type type)
    {
        var found = new List<Type>();
        Collect(type, found);
        return found;
    }

    private static void Collect(Type type, List<Type> found)
    {
        found.Add(type);
        if (type.HasElementType)
        {
            Collect(type.GetElementType()!, found);
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                Collect(argument, found);
            }
        }
    }

    // The deliberate leaks the scans must catch.
    public sealed class LeaksAnIntent
    {
        public CreateTaskIntent? Intent { get; init; }
    }

    public sealed class LeaksAPlan
    {
        public OutcomePlan? Plan() => null;
    }

    public sealed class LeaksAList
    {
        public IReadOnlyList<PlanIntent> Intents { get; init; } = [];
    }

    public sealed class ConvertsAnItem
    {
        public static CreateTaskIntent? From(ProjectedItem item) => item is null ? null : null;
    }
}
