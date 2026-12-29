using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// The model mirrors the schema one to one (task 101, FR-01): this reads <c>rule.schema.json</c> and compares it, mechanically,
/// with the model. A property, a closed-set value or an object added to the schema (task 005 decisions, a later minor version)
/// without the model following fails here, in the build, not in a loader at run time.
/// </summary>
public class RuleSchemaMirrorTests : IDisposable
{
    private static readonly StringComparer Ordinal = StringComparer.Ordinal;

    private readonly JsonDocument _schemaDocument = JsonDocument.Parse(File.ReadAllText(RuleTestContent.SchemaPath("rule.schema.json")));

    private JsonElement Schema => _schemaDocument.RootElement;

    public void Dispose() => _schemaDocument.Dispose();

    // ── Objects: the same property names, the same required set ──────────────────────────────────────────────────────────

    public static IEnumerable<object[]> PlainObjects() =>
    [
        [typeof(RuleDocument), string.Empty],
        [typeof(RuleSourceCitation), "/$defs/sourceCitation"],
        [typeof(RuleEffective), "/$defs/effective"],
        [typeof(RuleGoverningDate), "/$defs/governingDate"],
        [typeof(RuleScope), "/$defs/scope"],
        [typeof(RuleMatch), "/$defs/match"],
        [typeof(RuleTaskMember), "/$defs/member"],
        [typeof(RuleClosingAction), "/$defs/closingAction"],
        [typeof(RuleBlockClosingAction), "/$defs/blockClosingAction"],
        [typeof(RuleClosureGroup), "/$defs/closureGroup"],
        [typeof(RuleWatch), "/$defs/watch"],
        [typeof(RuleTaskAssignees), "/$defs/taskAssignees"],
        [typeof(RuleFilingTypeOverride), "/$defs/outcome/properties/filingTypeOverrides/items"],
    ];

    [Theory(DisplayName = "Object: the model type has exactly the schema's properties, and requires exactly the schema's required ones")]
    [MemberData(nameof(PlainObjects))]
    public void AnObjectHasTheSchemasPropertiesAndRequiredSet(Type model, string schemaPointer)
    {
        var schema = At(schemaPointer);
        var properties = ModelProperties(model);

        Assert.Equal(PropertyNames(schema).Order(Ordinal), properties.Select(p => p.Name).Order(Ordinal));
        Assert.Equal(RequiredNames(schema).Order(Ordinal), properties.Where(p => p.IsRequired).Select(p => p.Name).Order(Ordinal));
    }

    // The cycle is task 102's ParametersCycleSchedule (one cycle type): read and written by RuleCycleConverter, so STJ cannot list its
    // properties. They are compared by reflection (camelCase property name), and the required set by behaviour (below).
    public static IEnumerable<object[]> CycleObjects() =>
    [
        [typeof(ParametersCycleSchedule), "/$defs/cycle"],
        [typeof(ParametersCycleBase), "/$defs/cycleBase"],
        [typeof(ParametersCycleRoll), "/$defs/rollSpec"],
        [typeof(ParametersCycleInstalment), "/$defs/cycle/properties/instalments/items"],
        [typeof(ParametersCycleUntil), "/$defs/cycle/properties/until"],
        [typeof(ParametersCycleGrace), "/$defs/cycle/properties/grace"],
        [typeof(ParametersCycleAccumulatedAtGrant), "/$defs/cycle/properties/accumulatedAtGrant"],
        [typeof(ParametersCycleDateRange), "/$defs/cycle/properties/appliesWhenCycleDate"],
    ];

    [Theory(DisplayName = "Cycle object: the one cycle type has exactly the schema's properties")]
    [MemberData(nameof(CycleObjects))]
    public void ACycleObjectHasTheSchemasProperties(Type model, string schemaPointer)
    {
        var modelNames = model.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(p => char.ToLowerInvariant(p.Name[0]) + p.Name[1..]);

        Assert.Equal(PropertyNames(At(schemaPointer)).Order(Ordinal), modelNames.Order(Ordinal));
    }

    [Fact(DisplayName = "Cycle object: a rule document's cycle is the ParametersCycleSchedule type (one cycle type)")]
    public void TheDocumentCycleIsTheParametersCycleType()
    {
        Assert.Equal(typeof(ParametersCycleSchedule), typeof(RuleDocument).GetProperty(nameof(RuleDocument.Cycle))!.PropertyType);
    }

    [Theory(DisplayName = "Cycle object: leaving out any property the schema requires of the cycle makes the document fail to load, naming it")]
    [InlineData("rule.valid.cycle-schedule-helios.json")]
    [InlineData("rule.valid.cycle-schedule.json")]
    public void ARequiredCyclePropertyCannotBeLeftOut(string file)
    {
        var required = RequiredNames(At("/$defs/cycle")).ToList();
        Assert.NotEmpty(required);

        foreach (var name in required)
        {
            var node = RuleTestContent.LoadNode(file);
            node["cycle"]!.AsObject().Remove(name);

            var ex = Assert.Throws<RuleModelException>(() => RuleJson.Parse(RuleTestContent.Text(node)));

            Assert.Contains("/cycle", ex.Pointer, StringComparison.Ordinal);
            Assert.Contains(name, ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact(DisplayName = "Every object def of the schema is mapped to a model type (a new def must come with its type)")]
    public void EveryObjectDefIsMapped()
    {
        var mapped = PlainObjects().Select(row => (string)row[1]).Where(p => p.StartsWith("/$defs/", StringComparison.Ordinal) && p.Count(c => c == '/') == 2)
            .Select(p => p["/$defs/".Length..])
            .Concat(CycleObjects().Select(row => (string)row[1]).Where(p => p.Count(c => c == '/') == 2).Select(p => p["/$defs/".Length..]))
            .Concat(["test", "step", "activation", "outcome"]) // the discriminated families, checked below
            .ToHashSet(Ordinal);

        var objectDefs = Schema.GetProperty("$defs").EnumerateObject()
            .Where(d => d.Value.TryGetProperty("properties", out _))
            .Select(d => d.Name)
            .ToHashSet(Ordinal);

        Assert.Equal(objectDefs.Order(Ordinal), mapped.Order(Ordinal));
    }

    // ── Discriminated families: the union of the derived types' properties, and the discriminator values ─────────────────

    public static IEnumerable<object[]> Families() =>
    [
        [typeof(RuleStep), "/$defs/step", "op", typeof(RuleReservedStep)],
        [typeof(RuleTest), "/$defs/test", "test", null!],
        [typeof(RuleOutcome), "/$defs/outcome", "type", typeof(RuleReservedOutcome)],
        [typeof(RuleActivation), "/$defs/activation", "on", null!],
    ];

    [Theory(DisplayName = "Family: the derived types together have exactly the schema's properties, and their discriminators are the schema's set")]
    [MemberData(nameof(Families))]
    public void AFamilyHasTheSchemasPropertiesAndDiscriminators(Type baseType, string schemaPointer, string discriminator, Type? reservedBase)
    {
        var schema = At(schemaPointer);
        var derived = RuleJson.Options.GetTypeInfo(baseType).PolymorphismOptions!.DerivedTypes;
        var implemented = derived.Where(d => reservedBase is null || !reservedBase.IsAssignableFrom(d.DerivedType)).ToList();
        var reserved = derived.Except(implemented).ToList();

        var modelProperties = implemented
            .SelectMany(d => ModelProperties(d.DerivedType).Select(p => p.Name))
            .ToHashSet(Ordinal);

        Assert.Equal(PropertyNames(schema).Where(n => n != discriminator).Order(Ordinal), modelProperties.Order(Ordinal));

        var schemaValues = At(schemaPointer + "/properties/" + discriminator).GetProperty("enum").EnumerateArray().Select(v => v.GetString()!).ToList();
        Assert.Equal(schemaValues.Order(Ordinal), implemented.Select(d => (string)d.TypeDiscriminator!).Order(Ordinal));

        // The reserved names the schema bans by a "not" guard are the model's reserved marker types, no more and no fewer.
        var schemaReserved = ReservedNames(schema, discriminator);
        Assert.Equal(schemaReserved.Order(Ordinal), reserved.Select(d => (string)d.TypeDiscriminator!).Order(Ordinal));
    }

    [Fact(DisplayName = "Family: each implemented derived type carries only properties the schema gives its discriminator value")]
    public void EachOperatorCarriesOnlyItsOwnProperties()
    {
        // A mismatch the union test cannot see: the model giving an operator a field the schema allows only on another one.
        var allowed = new Dictionary<string, string[]>(Ordinal)
        {
            ["anchor"] = ["kind", "fact", "orElse", "member", "date", "basis", "linkTypeCode", "select", "ruleKey"],
            ["plus"] = ["period", "param"],
            ["minus"] = ["period", "param"],
            ["graceAfter"] = ["period", "param"],
            ["shiftDays"] = ["days"],
            ["endOfMonth"] = [],
            ["anniversary"] = ["of", "strict", "leapDay"],
            ["earliestOf"] = ["kind", "fact", "orElse", "member", "date", "basis", "linkTypeCode", "select", "ruleKey", "period", "param", "sign", "whenNull"],
            ["latestOf"] = ["kind", "fact", "orElse", "member", "date", "basis", "linkTypeCode", "select", "ruleKey", "period", "param", "sign", "whenNull"],
            ["cap"] = ["kind", "fact", "orElse", "member", "date", "basis", "linkTypeCode", "select", "ruleKey", "period", "param", "sign", "whenNull"],
            ["window"] = ["edge", "period", "param", "sign", "from"],
            ["roll"] = ["mode", "calendar"],
            ["notificationFiction"] = ["fiction", "calendar"],
        };

        // The allow-lists above are the schema's own propertyNames enums: check them against the schema rather than trusting them.
        foreach (var (op, names) in allowed)
        {
            var branch = Schema.GetProperty("$defs").GetProperty("step").GetProperty("allOf").EnumerateArray()
                .FirstOrDefault(b => b.TryGetProperty("if", out var cond) && cond.ToString().Contains("\"" + op + "\"", StringComparison.Ordinal)
                                                                              && b.TryGetProperty("then", out var then) && then.TryGetProperty("propertyNames", out _));
            if (branch.ValueKind == JsonValueKind.Undefined)
            {
                continue; // the schema constrains no field list for this operator beyond the shared ones
            }

            var schemaNames = branch.GetProperty("then").GetProperty("propertyNames").GetProperty("enum").EnumerateArray()
                .Select(v => v.GetString()!).Where(n => n != "op");
            Assert.Subset(schemaNames.ToHashSet(Ordinal), names.ToHashSet(Ordinal));
        }

        var derived = RuleJson.Options.GetTypeInfo(typeof(RuleStep)).PolymorphismOptions!.DerivedTypes
            .Where(d => !typeof(RuleReservedStep).IsAssignableFrom(d.DerivedType));
        foreach (var type in derived)
        {
            var op = (string)type.TypeDiscriminator!;
            var modelNames = ModelProperties(type.DerivedType).Select(p => p.Name).Order(Ordinal);

            Assert.Equal(allowed[op].Order(Ordinal), modelNames);
        }
    }

    // ── Closed sets: the same values, spelled the same ───────────────────────────────────────────────────────────────────

    public static IEnumerable<object[]> ClosedSets() =>
    [
        [typeof(RuleType), "/properties/ruleType/enum", Array.Empty<string>()],
        [typeof(RuleStage), "/properties/stage/enum", Array.Empty<string>()],
        [typeof(ContentAssurance), "/$defs/assurance/enum", Array.Empty<string>()],
        [typeof(RuleMigrationConfidence), "/properties/migrationConfidence/enum", Array.Empty<string>()],
        [typeof(RuleHitPolicy), "/properties/hitPolicy/enum", Array.Empty<string>()],
        [typeof(RuleGoverningDateKind), "/$defs/governingDate/properties/kind/enum", Array.Empty<string>()],
        [typeof(ContentIpType), "/$defs/ipType/enum", Array.Empty<string>()],
        [typeof(ContentGate), "/$defs/gate/enum", Array.Empty<string>()],
        [typeof(ContentCompletionOutcome), "/$defs/completionOutcome/enum", Array.Empty<string>()],
        [typeof(ContentCloseMode), "/$defs/closeMode/enum", Array.Empty<string>()],
        [typeof(ContentTaskClass), "/$defs/taskClass/enum", Array.Empty<string>()],
        [typeof(ContentCitationPart), "/$defs/sourceCitation/properties/part/enum", Array.Empty<string>()],
        [typeof(RuleDateRefKind), "/$defs/dateRefKind/enum", new[] { "actionFactDate" }], // + the reserved kind
        [typeof(RuleMemberDateKind), "/$defs/step/properties/date/enum", Array.Empty<string>()],
        [typeof(RuleDateBasis), "/$defs/step/properties/basis/enum", Array.Empty<string>()],
        [typeof(RuleLinkSelect), "/$defs/step/properties/select/enum", Array.Empty<string>()],
        [typeof(RuleSign), "/$defs/step/properties/sign/enum", Array.Empty<string>()],
        [typeof(RuleLeapDay), "/$defs/step/properties/leapDay/enum", Array.Empty<string>()],
        [typeof(RuleWhenNull), "/$defs/step/properties/whenNull/enum", Array.Empty<string>()],
        [typeof(RuleWindowEdge), "/$defs/step/properties/edge/const", Array.Empty<string>()],
        [typeof(RuleWindowFrom), "/$defs/step/properties/from/enum", Array.Empty<string>()],
        [typeof(RuleRollMode), "/$defs/step/properties/mode/enum", Array.Empty<string>()],
        [typeof(ParametersCycleRollMode), "/$defs/rollSpec/properties/mode/enum", Array.Empty<string>()],
        [typeof(RuleClosurePolicy), "/$defs/closureGroup/properties/policy/enum", Array.Empty<string>()],
        [typeof(RuleClosingTarget), "/$defs/closingAction/properties/target/enum", Array.Empty<string>()],
        [typeof(ParametersCycleBaseKind), "/$defs/cycleBase/properties/kind/enum", Array.Empty<string>()],
        [typeof(ParametersCyclePeriodKind), "/$defs/cycle/properties/periodKind/enum", Array.Empty<string>()],
        [typeof(ParametersCycleGranularity), "/$defs/cycle/properties/granularity/enum", Array.Empty<string>()],
        [typeof(ParametersCycleUntilKind), "/$defs/cycle/properties/until/properties/kind/enum", Array.Empty<string>()],
        [typeof(ParametersCycleAccumulatedMode), "/$defs/cycle/properties/accumulatedAtGrant/properties/mode/enum", Array.Empty<string>()],
        [typeof(ParametersCycleAccumulatedThrough), "/$defs/cycle/properties/accumulatedAtGrant/properties/through/enum", Array.Empty<string>()],
        [typeof(ParametersCycleFeeFactor), "/$defs/cycle/properties/feeDependsOn/items/enum", Array.Empty<string>()],
        [typeof(ParametersCycleDateOrigin), "/$defs/cycle/properties/graceAndWindowFrom/enum", Array.Empty<string>()],
        [typeof(RuleEventKind), "/$defs/outcome/properties/eventKind/const", Array.Empty<string>()],
        [typeof(RuleValueKind), "/$defs/outcome/properties/valueKind/enum", Array.Empty<string>()],
        [typeof(RuleFamilyMemberKey), "/$defs/outcome/properties/memberKey/enum", Array.Empty<string>()],
        [typeof(RuleNotifyChannel), "/$defs/outcome/properties/channel/enum", Array.Empty<string>()],
        [typeof(RuleAssigneeRole), "/$defs/assigneeRole/enum", Array.Empty<string>()],
        [typeof(RuleNoticeTeamRole), "/$defs/teamRole/enum", Array.Empty<string>()],
    ];

    [Theory(DisplayName = "Closed set: the enum has exactly the schema's values, spelled as the schema spells them")]
    [MemberData(nameof(ClosedSets))]
    public void AClosedSetHasTheSchemasValues(Type enumType, string schemaPointer, string[] extraReserved)
    {
        var node = At(schemaPointer);
        var schemaValues = (node.ValueKind == JsonValueKind.Array ? node.EnumerateArray().Select(v => v.GetString()!) : [node.GetString()!])
            .Concat(extraReserved);

        Assert.Equal(schemaValues.Order(Ordinal), SpellingsOf(enumType).Order(Ordinal));
    }

    [Fact(DisplayName = "405am: the two optional members of the payment after the grant take in the loader exactly what the schema allows: each value of through, and endOfMonth as true alone")]
    public void ThePaymentAfterTheGrant_TakesTheSchemasValues()
    {
        var members = At("/$defs/cycle/properties/accumulatedAtGrant/properties");
        Assert.True(members.GetProperty("endOfMonth").GetProperty("const").GetBoolean());

        ContentLoadResult<ParametersCycleSchedule> Load(string member, System.Text.Json.Nodes.JsonNode? value)
        {
            var cycle = RuleTestContent.LoadNode("rule.valid.cycle-schedule.json")["cycle"]!.AsObject();
            cycle["accumulatedAtGrant"] = new System.Text.Json.Nodes.JsonObject { ["mode"] = "toGrantDate", ["dueOffset"] = "P3M", [member] = value };
            using var document = JsonDocument.Parse(cycle.ToJsonString());
            return ParametersCycleScheduleLoader.Load(document.RootElement, "rule.json", "/cycle");
        }

        foreach (var value in members.GetProperty("through").GetProperty("enum").EnumerateArray().Select(v => v.GetString()!))
        {
            Assert.True(Load("through", value).Succeeded, value);
        }

        Assert.True(Load("endOfMonth", true).Succeeded);
        foreach (var (member, value) in new (string, System.Text.Json.Nodes.JsonNode?)[] { ("through", "later"), ("through", "Grant"), ("through", true), ("through", null), ("endOfMonth", false), ("endOfMonth", "yes"), ("endOfMonth", null) })
        {
            Assert.False(Load(member, value).Succeeded, member + " " + value?.ToJsonString());
        }
    }

    public static IEnumerable<object[]> NarrowedSets() =>
    [
        [typeof(ContentCloseMode), "/$defs/watch/properties/closeMode/enum"],
        [typeof(ContentGate), "/$defs/closureGroup/properties/closeGate/enum"],
        [typeof(ContentCompletionOutcome), "/$defs/closingAction/properties/closeOutcome/enum"],
        [typeof(ContentCompletionOutcome), "/$defs/blockClosingAction/properties/closeOutcome/enum"],
        [typeof(ContentCompletionOutcome), "/$defs/outcome/properties/closeOutcome/enum"],
    ];

    [Theory(DisplayName = "Narrowed set: where the schema narrows a shared set inline, the model's enum holds every value of the narrowing")]
    [MemberData(nameof(NarrowedSets))]
    public void ANarrowedSetIsASubsetOfTheModelsEnum(Type enumType, string schemaPointer)
    {
        var narrowed = At(schemaPointer).EnumerateArray().Select(v => v.GetString()!).ToHashSet(Ordinal);

        Assert.Subset(SpellingsOf(enumType).ToHashSet(Ordinal), narrowed);
    }

    [Fact(DisplayName = "The model's constants are the schema's: schema version and the one known domain")]
    public void TheConstantsMatch()
    {
        Assert.Equal(RuleDocument.SupportedSchemaVersion, Schema.GetProperty("$defs").GetProperty("schemaVersion").GetProperty("const").GetString());
        Assert.Equal(RuleDomainName.Docketing.Value, Schema.GetProperty("properties").GetProperty("domain").GetProperty("const").GetString());
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private JsonElement At(string pointer)
    {
        var node = Schema;
        foreach (var token in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.GetProperty(token);
        }

        return node;
    }

    /// <summary>The properties a type reads and writes. A [JsonIgnore]d property (the discriminator accessor) stays in the list with no getter and no setter.</summary>
    private static List<JsonPropertyInfo> ModelProperties(Type type) =>
        RuleJson.Options.GetTypeInfo(type).Properties.Where(p => p.Get is not null || p.Set is not null).ToList();

    private static IEnumerable<string> PropertyNames(JsonElement schema) =>
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name);

    private static IEnumerable<string> RequiredNames(JsonElement schema) =>
        schema.TryGetProperty("required", out var required) ? required.EnumerateArray().Select(r => r.GetString()!) : [];

    /// <summary>The names a discriminated family reserves: the schema's first "not" guard over the discriminator property.</summary>
    private static IEnumerable<string> ReservedNames(JsonElement family, string discriminator)
    {
        if (!family.TryGetProperty("allOf", out var branches))
        {
            return [];
        }

        foreach (var branch in branches.EnumerateArray())
        {
            if (branch.TryGetProperty("not", out var not)
                && not.TryGetProperty("properties", out var properties)
                && properties.TryGetProperty(discriminator, out var reserved)
                && reserved.TryGetProperty("enum", out var names))
            {
                return names.EnumerateArray().Select(n => n.GetString()!).ToList();
            }
        }

        return [];
    }

    private static List<string> SpellingsOf(Type enumType) =>
        Enum.GetValues(enumType).Cast<object>()
            .Select(value => JsonSerializer.Serialize(value, enumType, RuleJson.Options).Trim('"'))
            .ToList();
}
