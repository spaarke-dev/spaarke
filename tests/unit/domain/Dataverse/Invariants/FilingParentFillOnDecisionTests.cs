using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants.FieldMappingFixture;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// What the field mapping of a row came to, beside the registry's decision (data-onboarding task 034 slice 8c): on an accepted and on a
/// rejected row, for the counts of a report only. It changes no decision, and no text or JSON holds it.
/// </summary>
/// <remarks>Pure functions over loaded facts: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class FilingParentFillOnDecisionTests
{
    private const string Planted = "Zebra-Value";
    private const string ClientName = "sprk_clientname";
    private const string AccessPermission = "sprk_accesspermission";

    private static FieldMappingFixture World()
    {
        var world = WithAnAttorney();
        world.Parent[ClientName] = Planted;
        return world;
    }

    [Fact]
    public async Task AnAcceptedRow_CarriesWhatItsMappingCameTo_AndTheSameDerivedValues()
    {
        var world = World();

        var decision = await world.Decide(NewUnderTheMatter(Event));

        decision.IsAccepted.Should().BeTrue();
        decision.Fill.Should().BeEquivalentTo(world.Outcome);
        decision.Fill!.State.Should().Be(FilingParentFillState.Applied);
        decision.Fill.Fill.Should().Contain(ClientName, Planted);
        decision.DerivedValues.Should().Contain(ClientName, Planted);
    }

    /// <summary>A row gets nothing from a parent, and the reason is still counted.</summary>
    [Fact]
    public async Task ARowThatGetsNothing_CarriesWhy()
    {
        var decision = await World().Decide(New(Event));

        decision.IsAccepted.Should().BeTrue();
        (decision.Fill!.State, decision.Fill.Reason).Should().Be((FilingParentFillState.Nothing, LoadedMappingReason.NoParent));
    }

    [Fact]
    public async Task ARejectedRow_CarriesIt_WhetherItsMappingOrAnotherRuleRefusedIt()
    {
        var several = World();
        several.Plan = MappingPlan.SeveralProfiles;

        var byMapping = await several.Decide(NewUnderTheMatter(Event));
        var byAnother = await World().Decide(NewUnderTheMatter(Event), new InvariantEntry(Event, 9_000, new Refuses()));

        (byMapping.Code, byMapping.Fill!.State).Should().Be((FieldMappingFromFilingParentCheck.CodeOf(FilingParentFillState.Undecided), FilingParentFillState.Undecided));
        (byAnother.Code, byAnother.Fill!.State).Should().Be(("test.refused", FilingParentFillState.Applied));
        byMapping.DerivedValues.Should().BeEmpty();
        byAnother.DerivedValues.Should().BeEmpty("a rejected row is never written");
    }

    [Fact]
    public async Task ARowThatNeverReachedItsMapping_CarriesNone()
    {
        var decision = await World().Decide(NewUnderTheMatter(Event), new InvariantEntry(Event, 1, new RefusesFirst()));

        (decision.Code, decision.Fill).Should().Be(("test.refused_first", null));
    }

    [Fact]
    public async Task ItIsInNoText_AndInNoJson()
    {
        var decision = (await World().Decide(NewUnderTheMatter(Event))) with { };
        var result = DerivationResult.None with { Fill = decision.Fill };

        decision.Fill!.Fill.Should().Contain(ClientName, Planted, "the case holds a value to look for");
        foreach (var text in new[] { decision.ToString(), result.ToString(), $"{decision}", $"{result}" })
        {
            text.Should().NotContain(Planted).And.NotContain("Fill").And.NotContain(nameof(FilingParentFillState.Applied));
        }

        // Without the derived values, which are the decision's own; what the mapping came to is a member of neither.
        var bare = InvariantRowDecision.Accept() with { Fill = decision.Fill };
        foreach (var json in new[] { JsonSerializer.Serialize(bare), JsonSerializer.Serialize(result) })
        {
            json.Should().NotContain(Planted).And.NotContain("Fill");
        }
    }

    /// <summary>The text forms are the ones the two records had before.</summary>
    [Fact]
    public void TheTextForms_NameEveryOtherMember()
    {
        InvariantRowDecision.Reject("code", "column", "reason", isLasting: true).ToString().Should().Be(
            "InvariantRowDecision { IsAccepted = False, Code = code, Column = column, Reason = reason, IsLasting = True, Details = , "
            + "DerivedValues = System.Collections.Generic.Dictionary`2[System.String,System.Object] }");
        DerivationResult.Reject("code", "column", "reason").ToString().Should().Be(
            "DerivationResult { IsRejected = True, Proposed = System.Collections.Generic.Dictionary`2[System.String,System.Object], Code = code, "
            + "Column = column, Reason = reason, IsLasting = False }");
        foreach (var type in new[] { typeof(InvariantRowDecision), typeof(DerivationResult) })
        {
            var text = type == typeof(InvariantRowDecision) ? InvariantRowDecision.Accept().ToString() : DerivationResult.None.ToString();
            type.GetProperties().Where(member => member.GetMethod!.IsPublic && !member.GetMethod.IsStatic).Select(member => member.Name)
                .Where(name => !text.Contains($"{name} = ", StringComparison.Ordinal)).Should().Equal("Fill");
        }
    }

    [Fact]
    public async Task ItTakesNoPartInEquality_AndEveryOtherMemberStillDoes()
    {
        var fill = (await World().Decide(NewUnderTheMatter(Event))).Fill;
        var refused = InvariantRowDecision.Reject("code", "column", "reason");
        var none = DerivationResult.None;

        (refused with { Fill = fill }).Should().Be(refused);
        (refused with { Fill = fill }).GetHashCode().Should().Be(refused.GetHashCode());
        (none with { Fill = fill }).Should().Be(none);
        (none with { Fill = fill }).GetHashCode().Should().Be(none.GetHashCode());
        InvariantRowDecision.Reject("other", "column", "reason").Should().NotBe(refused);
        DerivationResult.Reject("code", null, "reason").Should().NotBe(none);
        none.Fill.Should().BeNull("the shared result is not changed");
    }

    // ── What a report asks about the rules themselves ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Event)]
    [InlineData(Message)]
    [InlineData(Document)]
    public void TheSourceTables_AreTheFilingParents_AndNoPersonOrFirm(string table)
    {
        var sources = new FieldMappingFromFilingParentDerivation(table).SourceTables;

        sources.Should().Contain([Matter, "sprk_project", "sprk_servicerequest"]).And.BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems();
        sources.Should().NotContain(["contact", "sprk_organization", "account", RecordFilingLookups.ThreadTable]);
        sources.Should().BeSubsetOf(OwnershipLookups.ByTable[table].Select(lookup => lookup.Target));
    }

    /// <summary>A pair of every table the owner is decided from is taken as a source exactly when the table is listed.</summary>
    [Fact]
    public async Task ATableThatIsNoSource_IsRefusedAsOne()
    {
        var sources = new FieldMappingFromFilingParentDerivation(Event).SourceTables;
        foreach (var table in OwnershipParents.Tables)
        {
            var type = Guid.NewGuid();
            var world = World();
            world.Types[type] = table;
            world.Plan = MappingPlan.NoProfile;
            await world.Decide(New(Event, ("sprk_regardingrecordtype", Ref("sprk_recordtype_ref", type)), ("sprk_regardingrecordid", Guid.NewGuid().ToString("D"))));

            (world.Outcome!.State != FilingParentFillState.NotAFilingSource).Should().Be(sources.Contains(table), table);
        }
    }

    [Theory]
    [InlineData(ClientName, null)]
    [InlineData("sprk_regardingproject", LoadedMappingReason.DecidesFiling)]
    [InlineData("sprk_regardingrecordid", LoadedMappingReason.DecidesFiling)]
    [InlineData(AccessPermission, LoadedMappingReason.SuppliedElsewhere)]
    [InlineData("ownerid", AppOnlyColumnRule.Codes.Owner)]
    [InlineData(LandingColumns.SourceEtag, LoadedMappingReason.LandingColumn)]
    [InlineData("sprk_nosuchcolumn", FieldMappingReason.ColumnNotWritable)]
    public async Task WhyAColumnIsNeverFilled_IsWhatARowIsTold(string column, string? reason)
    {
        var world = World();
        world.Rules.Clear();
        world.Rules.AddRange([Copy(ClientName, column), Copy(ClientName, "sprk_description")]);
        if (reason == FieldMappingReason.ColumnNotWritable)
        {
            world.TargetOverrides[column] = null;
        }

        var why = new FieldMappingFromFilingParentDerivation(Event).WhyNeverFilled(column, world.PlanFound());
        await world.Decide(New(Event, (MatterLookup(Event), Ref(Matter, MatterId))));

        why.Should().Be(reason);
        world.Target(column).Should().Be(
            column == AccessPermission ? new MappedTargetOutcome(column, MappedTargetState.AlreadyPresent) // the inherited one
            : new MappedTargetOutcome(column, reason is null ? MappedTargetState.Filled : MappedTargetState.LeftOut, reason));
    }

    /// <summary>The version a document points at files it too, whatever version the rule brings.</summary>
    [Fact]
    public async Task WhyTheCurrentVersionOfADocumentIsNeverFilled_IsWhatARowIsTold()
    {
        const string version = "sprk_currentversionid";
        var world = World();
        world.Parent[version] = Ref("sprk_fileversion", Guid.NewGuid());
        world.Rules.Clear();
        world.Rules.Add(Copy(version, version, CreateTimeFieldMapping.FieldTypeLookup));

        var why = new FieldMappingFromFilingParentDerivation(Document).WhyNeverFilled(version, world.PlanFound());
        await world.Decide(NewUnderTheMatter(Document));

        why.Should().Be(FieldMappingReason.ValueWouldRefile);
        world.Target(version).Should().Be(new MappedTargetOutcome(version, MappedTargetState.LeftOut, why));
    }

    // ── The profile of a plan ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AFoundPlan_NamesItsProfile_AlsoWithoutAnActiveRule_AndOnceTheConferringColumnsAreKnown()
    {
        var world = new MappingWorld { Conferring = null };
        (await world.Plan()).ProfileId.Should().Be(MappingWorld.ProfileId);

        world.Conferring = new HashSet<string>();
        var known = await world.Plan();
        (known.ProfileId, known.ConferringColumns is null).Should().Be((MappingWorld.ProfileId, false));

        var idle = new MappingWorld();
        idle.Facts.Rules.ForEach(rule => rule.IsActive = false);
        var plan = await idle.Plan();
        (plan.State, plan.Rules.Length, plan.ProfileId).Should().Be((MappingPlanState.Found, 0, MappingWorld.ProfileId));
        (MappingPlan.NoProfile.ProfileId, MappingPlan.SeveralProfiles.ProfileId, MappingPlan.Undetermined.ProfileId).Should().Be((null, null, null));
        MappingPlan.Found(Matter, [], world.Facts.SourceColumns(), world.Facts.TargetColumns(), [], Guid.NewGuid())
            .Should().NotBe(MappingPlan.Found(Matter, [], world.Facts.SourceColumns(), world.Facts.TargetColumns(), [], Guid.NewGuid()));
    }

    private sealed class Refuses : IRowCheck
    {
        public string Name => "refuses";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => CheckResult.Reject("test.refused", null, "test");
    }

    private sealed class RefusesFirst : IRowDerivation
    {
        public string Name => "refuses first";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) => [];

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.Reject("test.refused_first", null, "test");
    }
}
