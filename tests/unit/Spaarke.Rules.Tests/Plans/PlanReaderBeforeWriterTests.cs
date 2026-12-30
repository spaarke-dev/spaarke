using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// The rule beside <see cref="PlanJson"/>: a new diagnostic kind, intent kind, closed-set value or stored member of the plan model needs a fixture
/// (<c>tests/fixtures/rules-plans</c>), and its reader ships one build before its writer. The names of the model come from the serializer's own
/// contract (<see cref="PlanJson.Options"/>), so they are exactly what a stored plan can hold: <c>Type.member</c>, <c>Enum=Value</c> and
/// <c>Base:kind</c>. Each must be shown by a fixture or be on the frozen list of what was there before (<c>read-before.txt</c>).
/// </summary>
public sealed class PlanReaderBeforeWriterTests
{
    /// <summary>The size of the frozen list. It never grows: a new name needs a fixture, not a line there.</summary>
    private const int FrozenCount = 215;

    private const string Rule =
        "A new diagnostic kind, intent kind, closed-set value or stored member of the plan needs a fixture in tests/fixtures/rules-plans, and its reader " +
        "ships one build before its writer (PlanJson remarks). Do not add it to read-before.txt. Without a fixture: ";

    /// <summary>What the fixtures of the folder show: none of it is on the frozen list.</summary>
    private static readonly string[] FirstFixtures =
    [
        "CreateTaskIntent.alternative", "CreateTaskIntent.closedOutcome", "PlanAlternative=DoNotPayRecord", "PlanAlternative=OpenTasks",
        "PlanDiagnosticKind=Abandoned", "PlanDiagnosticKind=FirstApplicationTypeNotCounted", "PlanDiagnosticKind=LeftOutByPerson", "PlanDiagnosticKind=OutsideRuleRange", "PlanDiagnosticKind=ReinstatementDesignItems",
        "PlanDiagnosticKind=ReinstatementNotTrusted", "PlanDiagnosticKind=RenewalPeriodPassedOver", "PlanDiagnosticKind=RuleNotMatched", "PlanDiagnosticKind=ScopeOff",
        "PlanDiagnosticKind=SeriesComplete", "RaiseRenewalIntent.standingDecision",
    ];

    [Fact(DisplayName = "Every kind, value and member a stored plan can hold has a fixture, or was there before the fixtures")]
    public void EveryNameOfThePlanModelIsCovered()
    {
        var missing = Missing(Model(PlanJson.Options, typeof(OutcomePlan)), Shown());

        Assert.True(missing.Count == 0, Rule + string.Join(", ", missing));
    }

    [Fact(DisplayName = "The frozen list keeps its size, and no name a stored plan holds has left the model")]
    public void TheFrozenListDoesNotGrow_AndNoNameIsLost()
    {
        var frozen = Frozen();
        Assert.Equal(FrozenCount, frozen.Count);
        Assert.Equal(frozen.Count, frozen.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(frozen.Except(Model(PlanJson.Options, typeof(OutcomePlan)), StringComparer.Ordinal));
        Assert.Empty(frozen.Intersect(FirstFixtures, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "Control: without the fixtures, exactly what they show is reported")]
    public void WithoutTheFixtures_WhatTheyShowIsReported() =>
        Assert.Equal(FirstFixtures, Missing(Model(PlanJson.Options, typeof(OutcomePlan)), []));

    [Fact(DisplayName = "Control: a new member, value or kind nested anywhere in a model fires; the same model fully shown does not")]
    public void ANewNameFires()
    {
        var model = Model(PlanJson.Options, typeof(GrownPlan));
        const string Before = """{"parts":[{"kind":"Old","level":"Low"}]}""";
        const string After = """{"parts":[{"kind":"Old","level":"High","note":"n"},{"kind":"New","level":"Low"}]}""";

        Assert.Equal(["GrownPart:New", "Level=High", "NewPart.level", "NewPart.note", "OldPart.note"], model.Except(Names(typeof(GrownPlan), Before)).Order(StringComparer.Ordinal));
        Assert.Equal(["NewPart.note"], model.Except(Names(typeof(GrownPlan), After)));
    }

    private static List<string> Missing(IEnumerable<string> model, IEnumerable<string> shown) =>
        model.Except(shown, StringComparer.Ordinal).Except(Frozen(), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    private static List<string> Frozen() =>
        File.ReadAllLines(Path.Combine(PlanFixtures.Folder, "read-before.txt")).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();

    private static HashSet<string> Shown() =>
        PlanFixtures.Names().SelectMany(n => Names(typeof(OutcomePlan), PlanFixtures.Json(n))).ToHashSet(StringComparer.Ordinal);

    /// <summary>Every name the JSON contract of <paramref name="root"/> can hold.</summary>
    private static SortedSet<string> Model(JsonSerializerOptions options, Type root)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<Type>();
        var open = new Stack<Type>([root]);
        while (open.TryPop(out var type))
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (!seen.Add(type))
                continue;
            if (type.IsEnum)
            {
                names.UnionWith(Enum.GetValuesAsUnderlyingType(type).Cast<object>().Select(v => type.Name + "=" + Text(options, type, Enum.ToObject(type, v))));
                continue;
            }

            var contract = options.GetTypeInfo(type);
            if (contract.ElementType is { } element)
                open.Push(element);
            foreach (var derived in contract.PolymorphismOptions?.DerivedTypes ?? (IList<JsonDerivedType>)[])
            {
                names.Add(type.Name + ":" + derived.TypeDiscriminator);
                open.Push(derived.DerivedType);
            }

            // A [JsonIgnore] member is in the contract with no getter: a stored plan never holds it.
            foreach (var member in type.IsAbstract ? [] : contract.Properties.Where(p => p.Get is not null))
            {
                names.Add(type.Name + "." + member.Name);
                open.Push(member.PropertyType);
            }
        }

        return names;
    }

    /// <summary>The names <paramref name="json"/>, read as <paramref name="root"/>, shows.</summary>
    private static HashSet<string> Names(Type root, string json)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        Walk(document.RootElement, root);
        return names;

        void Walk(JsonElement value, Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsEnum)
            {
                names.Add(type.Name + "=" + value.GetString());
                return;
            }

            var contract = PlanJson.Options.GetTypeInfo(type);
            if (value.ValueKind == JsonValueKind.Array && contract.ElementType is { } element)
            {
                foreach (var item in value.EnumerateArray())
                    Walk(item, element);
                return;
            }

            if (value.ValueKind != JsonValueKind.Object)
                return;

            var discriminator = contract.PolymorphismOptions?.TypeDiscriminatorPropertyName;
            if (discriminator is not null)
            {
                var kind = value.GetProperty(discriminator).GetString();
                names.Add(type.Name + ":" + kind);
                type = contract.PolymorphismOptions!.DerivedTypes.Single(d => Equals(d.TypeDiscriminator, kind)).DerivedType;
                contract = PlanJson.Options.GetTypeInfo(type);
            }

            foreach (var member in value.EnumerateObject().Where(m => m.Name != discriminator))
            {
                names.Add(type.Name + "." + member.Name);
                Walk(member.Value, contract.Properties.Single(p => p.Name == member.Name).PropertyType);
            }
        }
    }

    private static string Text(JsonSerializerOptions options, Type type, object value) =>
        JsonSerializer.SerializeToElement(value, type, options).GetString()!;

    // The control model. Read through PlanJson.Options, as the plan is.
    private sealed record GrownPlan
    {
        public required IReadOnlyList<GrownPart> Parts { get; init; }
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(OldPart), "Old")]
    [JsonDerivedType(typeof(NewPart), "New")]
    private abstract record GrownPart
    {
        public Level? Level { get; init; }

        public string? Note { get; init; }
    }

    private sealed record OldPart : GrownPart;

    private sealed record NewPart : GrownPart;

    private enum Level
    {
        Low,
        High,
    }
}
