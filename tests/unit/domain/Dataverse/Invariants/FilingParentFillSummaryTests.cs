using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants.FieldMappingFixture;
using Check = Spaarke.Dataverse.Invariants.FieldMappingFromFilingParentCheck;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// What a load reports of its field mapping (data-onboarding task 015 slice 4d-4): the counts a batch is approved on, and the rules that
/// cannot work. Every answer comes from the whole registry.
/// </summary>
/// <remarks>Pure functions over loaded facts: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class FilingParentFillSummaryTests
{
    private const string ClientName = "sprk_clientname";

    private static async Task Add(FilingParentFillSummary summary, FieldMappingFixture world, InvariantRow row)
    {
        await world.Decide(row);
        summary.Add(row.Row.LogicalName, world.Outcome!);
    }

    [Fact]
    public async Task TheRows_AreCountedByColumnAndReason_AndByTable()
    {
        var summary = new FilingParentFillSummary();
        await Add(summary, WithAnAttorney(), NewUnderTheMatter(Event));
        await Add(summary, WithAnAttorney(), NewUnderTheMatter(Event, (ClientName, "Theirs")));
        var empty = WithAnAttorney();
        empty.Parent[ClientName] = null;
        await Add(summary, empty, NewUnderTheMatter(Event));
        await Add(summary, WithAnAttorney(Message), NewUnderTheMatter(Message));
        await Add(summary, WithAnAttorney(), New(Event));

        summary.Targets.Should().BeEquivalentTo(new Dictionary<(string, MappedTargetOutcome), int>
        {
            [(Event, new(Attorney, MappedTargetState.Filled))] = 3,
            [(Event, new(ClientName, MappedTargetState.Filled))] = 1,
            [(Event, new(ClientName, MappedTargetState.AlreadyPresent))] = 1,
            [(Event, new(ClientName, MappedTargetState.LeftOut, FieldMappingReason.NoValue))] = 1,
            [(Message, new(AssignedColumn(Message), MappedTargetState.Filled))] = 1,
            [(Message, new(ClientName, MappedTargetState.Filled))] = 1,
        });
        summary.Rows.Should().BeEquivalentTo(new Dictionary<(string, FilingParentFillState, string?), int>
        {
            [(Event, FilingParentFillState.Applied, null)] = 3,
            [(Message, FilingParentFillState.Applied, null)] = 1,
            [(Event, FilingParentFillState.Nothing, LoadedMappingReason.NoParent)] = 1,
        });
        summary.Refused.Should().BeEmpty();
    }

    /// <summary>The list of people and firms does not go by the column's name.</summary>
    [Fact]
    public async Task EveryFilledPersonAndFirm_IsCounted_WhateverItsColumnIsCalled_AndNoOtherLookup()
    {
        var world = WithAnAttorney();
        foreach (var table in new[] { "sprk_organization", "account", "systemuser", "sprk_matter_type" })
        {
            var column = "sprk_x" + table;
            world.Rules.Add(Lookup(column));
            world.Parent[column] = Ref(table, FirmId);
            world.TargetOverrides[column] = RepairWorld.Typed(column, "Lookup") with { IsValidForCreate = true, Targets = [table] };
        }

        var summary = new FilingParentFillSummary();
        await Add(summary, world, NewUnderTheMatter(Event));
        await Add(summary, world, NewUnderTheMatter(Event, (Attorney, Ref("contact", FirmId))));

        world.Outcome!.Fill.Should().HaveCount(5, "premise");
        summary.PeopleAndFirms.Should().BeEquivalentTo(new Dictionary<(string, string, string), int>
        {
            [(Event, Attorney, "contact")] = 1,
            [(Event, "sprk_xsprk_organization", "sprk_organization")] = 2,
            [(Event, "sprk_xaccount", "account")] = 2,
            [(Event, "sprk_xsystemuser", "systemuser")] = 2,
        });
    }

    [Fact]
    public async Task ACopyOfAFieldSecuredColumn_IsCountedByItsRuleAndBothColumns()
    {
        var world = WithAnAttorney();
        world.SourceOverrides[Attorney] = RepairWorld.Typed(Attorney, "Lookup") with { IsSecured = true };
        var summary = new FilingParentFillSummary();
        await Add(summary, world, NewUnderTheMatter(Event));
        await Add(summary, world, NewUnderTheMatter(Event));

        summary.SecuredCopies.Should().BeEquivalentTo(new Dictionary<(string, Guid, string, string), int>
        {
            [(Event, world.Rules.Single(r => r.TargetField == Attorney).Id, Attorney, Attorney)] = 2,
        });
    }

    [Fact]
    public async Task ARefusedRow_IsCountedByItsCodeAndColumn_AndOneWithoutANameByTheSourcesColumn()
    {
        var summary = new FilingParentFillSummary();
        foreach (var target in new[] { "sprk_x", "sprk_y" })
        {
            var nameless = WithAnAttorney();
            nameless.Rules.Add(Copy("sprk_firm", target));
            nameless.Parent["sprk_firm"] = Ref("sprk_organization", FirmId);
            await Add(summary, nameless, NewUnderTheMatter(Event));
            nameless.Outcome!.Column.Should().Be(target, "premise");
        }

        var secure = WithAnAttorney();
        secure.Parent["sprk_issecure"] = true;
        await Add(summary, secure, NewUnderTheMatter(Event));
        var unread = WithAnAttorney();
        unread.Plan = MappingPlan.Undetermined;
        await Add(summary, unread, NewUnderTheMatter(Event));

        summary.Refused.Should().BeEquivalentTo(new Dictionary<FilingParentRefusal, int>
        {
            [new(Event, Check.UndecidedCode, null, "sprk_firm")] = 2,
            [new(Event, Check.SourceSecureCode, "ownerid", null)] = 1,
            [new(Event, Check.UndecidedCode, null, null)] = 1,
        });
        summary.Targets.Should().BeEmpty("a refused row gets nothing");
    }

    // ── The rules that cannot work ────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, FieldMappingRuleEntity> RulesTheEngineWarnsAbout()
    {
        const int lookup = CreateTimeFieldMapping.FieldTypeLookup;
        const int number = CreateTimeFieldMapping.FieldTypeNumber;
        const int template = CreateTimeFieldMapping.MappingTypeTemplate;
        return new()
        {
            { MappingRuleWarningCode.NoTarget, Copy(ClientName, " ") },
            { MappingRuleWarningCode.TargetIsRegarding, Copy(ClientName, "sprk_regardingrecordname") },
            { MappingRuleWarningCode.UnknownMappingType, Expression(99, "x", "sprk_x") },
            { MappingRuleWarningCode.SourceIsNoLookup, Copy(ClientName, "sprk_x", lookup) },
            { MappingRuleWarningCode.NoDefaultValue, Default("sprk_x", string.Empty) },
            { MappingRuleWarningCode.DefaultDoesNotConvert, Default("sprk_x", "many", number) },
            { MappingRuleWarningCode.ExpressionOntoLookup, Expression(template, "{sprk_clientname}", "sprk_x", lookup) },
            { MappingRuleWarningCode.NoExpression, Expression(template, string.Empty, "sprk_x") },
            { MappingRuleWarningCode.BlankPart, Expression(template, "{sprk_clientname} {sprk_empty}", "sprk_x") },
            { MappingRuleWarningCode.ResultDoesNotConvert, Expression(template, "{sprk_clientname}", "sprk_x", number) },
        };
    }

    [Theory]
    [MemberData(nameof(RulesTheEngineWarnsAbout))]
    public async Task ARuleTheEngineWarnsAbout_IsCarriedAsTheRuleAndACode_AndCountedOncePerRow(string code, FieldMappingRuleEntity rule)
    {
        var world = WithAnAttorney();
        world.Rules.Add(rule);
        var summary = new FilingParentFillSummary();
        await Add(summary, world, NewUnderTheMatter(Event));
        await Add(summary, world, NewUnderTheMatter(Event));

        world.Outcome!.State.Should().Be(FilingParentFillState.Applied);
        world.Outcome.RuleWarnings.Should().Equal(new MappingRuleWarning(rule.Id, code));
        summary.RuleWarnings.Should().BeEquivalentTo(new Dictionary<(string, MappingRuleWarning), int> { [(Event, new(rule.Id, code))] = 2 });
    }

    [Fact]
    public async Task ARuleThatWorks_OrWhoseColumnTheFileSupplies_IsNotCarried()
    {
        var world = WithAnAttorney();

        await world.Decide(NewUnderTheMatter(Event, (ClientName, "Theirs")));

        world.Outcome!.RuleWarnings.Should().BeEmpty();
    }

    [Fact]
    public async Task ARuleThatFails_IsNamedOnTheRefusal()
    {
        var world = WithAnAttorney();
        world.Rules.Add(Copy("sprk_faulty", "sprk_a"));
        world.Parent["sprk_faulty"] = new Faulty();

        (await world.Decide(NewUnderTheMatter(Event))).Code.Should().Be(Check.UndecidedCode);

        world.Outcome!.RuleWarnings.Should().Equal(new MappingRuleWarning(world.Rules[^1].Id, MappingRuleWarningCode.Failed));
    }

    /// <summary>A value whose text cannot be made.</summary>
    private sealed class Faulty
    {
        public override string ToString() => throw new InvalidOperationException("Test: no text.");
    }

    /// <summary>Each text has its code, so the two ways of telling cannot drift: only a protected target has a text alone.</summary>
    [Fact]
    public void EveryWarningText_HasItsCode_ButTheOneOfAProtectedTarget()
    {
        var rules = RulesTheEngineWarnsAbout().Select(row => (FieldMappingRuleEntity)row[1]).ToList();
        var (texts, codes) = (new List<string>(), new List<MappingRuleWarning>());
        var source = new Entity(Matter, MatterId) { [ClientName] = "Acme" };

        CreateTimeFieldMapping.ApplyFillOnly(
            rules.Append(Copy(ClientName, "sprk_protected")), new Entity(Event), source, new HashSet<string> { "sprk_protected" }, texts,
            NullLogger.Instance, ruleWarnings: codes);

        codes.Should().HaveCount(rules.Count).And.HaveCount(texts.Count - 1);
        codes.Select(c => c.RuleId).Should().BeEquivalentTo(rules.Select(r => r.Id));
    }
}
