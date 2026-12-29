using FluentAssertions;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Stages.Rows;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Rows;

/// <summary>The hash of the field-mapping rules, which the load and the check after it compare with their own. All data is synthetic.</summary>
public class FieldMappingRulesTests
{
    private const string Matter = "sprk_matter";
    private const string Event = "sprk_event";

    private static readonly Guid Profile = Guid.Parse("03480000-0000-4000-8000-000000000001");
    private static readonly Guid First = Guid.Parse("03480000-0000-4000-8000-000000000002");
    private static readonly Guid Second = Guid.Parse("03480000-0000-4000-8000-000000000003");

    private static FieldMappingRuleEntity Rule(Guid id, Action<FieldMappingRuleEntity>? change = null)
    {
        var rule = new FieldMappingRuleEntity
        {
            Id = id,
            Name = "Sample",
            ProfileId = Profile,
            SourceField = "sprk_a",
            SourceFieldType = CreateTimeFieldMapping.FieldTypeText,
            TargetField = "sprk_b",
            TargetFieldType = CreateTimeFieldMapping.FieldTypeText,
            MappingType = CreateTimeFieldMapping.MappingTypeCopy,
            DefaultValue = "one",
            Expression = "{sprk_a}",
            ExecutionOrder = 1,
            IsActive = true,
        };
        change?.Invoke(rule);
        return rule;
    }

    private static MappingPlan Plan(params FieldMappingRuleEntity[] rules) => Of(Profile, false, rules);

    private static MappingPlan Of(Guid? profile, bool isSecured, params FieldMappingRuleEntity[] rules)
    {
        var columns = new Dictionary<string, ColumnMetadata> { ["sprk_a"] = new("sprk_a", "String", true, isSecured, 100) };
        return MappingPlan.Found(Matter, rules, columns, columns, [], profile);
    }

    private static string? Hash(MappingPlan plan, string target = Event, string source = Matter) => FieldMappingRules.HashOf([new(target, source, plan)]);

    [Fact]
    public void TheForm_IsFixed()
    {
        // Computed outside this code. An approval holds the hash: another text form gets another number.
        FieldMappingRules.HashOf([]).Should().Be("e081dcafe62e9fe940edef2e54a099d24c0a70889686b269a85d4371caa80b30");
        Hash(Plan(Rule(First))).Should().Be("d623cdcceb2557f1320f12f2df047519fd4bd5971a0c66aff3873688fc20937f");
    }

    public static TheoryData<string, Action<FieldMappingRuleEntity>> Changes => new()
    {
        { "id", rule => rule.Id = Second },
        { "source column", rule => rule.SourceField = "sprk_c" },
        { "target column", rule => rule.TargetField = "sprk_c" },
        { "source type", rule => rule.SourceFieldType = CreateTimeFieldMapping.FieldTypeMemo },
        { "target type", rule => rule.TargetFieldType = CreateTimeFieldMapping.FieldTypeMemo },
        { "mapping type", rule => rule.MappingType = CreateTimeFieldMapping.MappingTypeDefault },
        { "default value", rule => rule.DefaultValue = "two" },
        { "no default value", rule => rule.DefaultValue = null },
        { "empty default value", rule => rule.DefaultValue = string.Empty },
        { "expression", rule => rule.Expression = "{sprk_c}" },
        { "execution order", rule => rule.ExecutionOrder = 2 },
        { "not active", rule => rule.IsActive = false },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void EachPartOfARule_ChangesTheHash(string part, Action<FieldMappingRuleEntity> change)
    {
        Hash(Plan(Rule(First, change))).Should().NotBeNull().And.NotBe(Hash(Plan(Rule(First))), part);
    }

    [Fact]
    public void NoValueAndAnEmptyOne_AreTold_Apart() =>
        Hash(Plan(Rule(First, rule => rule.DefaultValue = null))).Should().NotBe(Hash(Plan(Rule(First, rule => rule.DefaultValue = string.Empty))));

    [Fact]
    public void TheProfileAndTheTables_ChangeTheHash()
    {
        string?[] hashes =
        [
            Hash(Plan(Rule(First))), Hash(Of(Second, false, Rule(First))), Hash(Plan(Rule(First)), target: "sprk_document"), Hash(Plan(Rule(First)), source: "sprk_project"),
            Hash(Plan()), Hash(MappingPlan.NoProfile), FieldMappingRules.HashOf([]),
        ];

        hashes.Should().OnlyHaveUniqueItems().And.NotContainNulls();
    }

    [Fact]
    public void TheOrderOfTheRead_TheNameOfARule_AndWhetherAColumnIsSecured_DoNot()
    {
        var hash = Hash(Plan(Rule(First), Rule(Second)));

        Hash(Plan(Rule(Second), Rule(First))).Should().Be(hash);
        Hash(Of(Profile, true, Rule(First), Rule(Second))).Should().Be(hash);
        Hash(Plan(Rule(First, rule => rule.Name = "Other"), Rule(Second))).Should().Be(hash);
        FieldMappingPair[] pairs = [new(Event, Matter, Plan(Rule(First))), new(Event, "sprk_project", MappingPlan.NoProfile), new("sprk_document", Matter, Plan())];
        FieldMappingRules.HashOf(pairs.Reverse()).Should().Be(FieldMappingRules.HashOf(pairs)).And.NotBeNull();
    }

    [Fact]
    public void TwoPartsOrTwoPairs_DoNotRunTogether()
    {
        Hash(Plan(Rule(First, rule => (rule.DefaultValue, rule.Expression) = ("ab", "c")))).Should()
            .NotBe(Hash(Plan(Rule(First, rule => (rule.DefaultValue, rule.Expression) = ("a", "bc")))));
        Hash(Plan(Rule(First, rule => (rule.DefaultValue, rule.Expression) = ("a1:b", "c")))).Should()
            .NotBe(Hash(Plan(Rule(First, rule => (rule.DefaultValue, rule.Expression) = ("a", "b1:c")))));

        // The same two rules, under one pair or under the other.
        string? Both(MappingPlan left, MappingPlan right) => FieldMappingRules.HashOf([new(Event, Matter, left), new(Event, "sprk_project", right)]);
        string?[] hashes =
        [
            Both(Plan(Rule(First), Rule(Second)), Plan()), Both(Plan(Rule(First)), Plan(Rule(Second))), Both(Plan(), Plan(Rule(First), Rule(Second))),
        ];
        hashes.Should().OnlyHaveUniqueItems().And.NotContainNulls();
    }

    /// <summary>A hash says which rules were used. Rules that are not told, or two profiles, have none, whatever the other pairs are.</summary>
    [Fact]
    public void RulesThatAreNotTold_HaveNoHash()
    {
        foreach (var plan in new[] { MappingPlan.Undetermined, MappingPlan.SeveralProfiles, Of(null, false, Rule(First)) })
        {
            FieldMappingRules.HashOf([new(Event, Matter, Plan(Rule(First))), new(Event, "sprk_project", plan)]).Should().BeNull(plan.ToString());
        }
    }

    [Fact]
    public async Task ThePairs_AreThoseOfTheBatchsTables_AndWithoutALoaderNothingIsTold()
    {
        var pairs = await FieldMappingRules.ReadAsync(
            [Matter, "contact", Event, "sprk_document", Event], [], new InvariantWriteContext(new InvariantPrincipal.SystemPrincipal("Sample"), null), default);

        pairs.Select(pair => pair.Target).Distinct().Should().Equal("sprk_document", Event);
        pairs.Select(pair => (pair.Target, pair.Source)).Should().OnlyHaveUniqueItems().And.Contain([(Event, Matter), (Event, "sprk_project"), ("sprk_document", Event)]);
        pairs.Select(pair => pair.Source).Should().NotContain(["contact", "sprk_organization", "account"]);
        pairs.Should().OnlyContain(pair => pair.Plan.State == MappingPlanState.Undetermined, "a rule that was not read is never an absent one");
    }
}
