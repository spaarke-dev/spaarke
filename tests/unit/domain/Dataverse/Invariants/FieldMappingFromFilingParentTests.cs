using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants.FieldMappingFixture;
using Check = Spaarke.Dataverse.Invariants.FieldMappingFromFilingParentCheck;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 3 on the bulk path (data-onboarding task 015 slice 4d-4): what a loaded event, communication or document gets from its
/// filing parent by the field-mapping rules, when it gets nothing, and when the row is refused. Every case runs the whole registry.
/// </summary>
/// <remarks>Pure functions over loaded facts: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class FieldMappingFromFilingParentTests
{
    private const int Restricted = AccessPermissionLevels.Restricted;
    private const int Standard = AccessPermissionLevels.Standard;

    public static TheoryData<string> Tables() => new(RecordFilingLookups.ByTable.Keys.Order(StringComparer.Ordinal));

    public static TheoryData<string> PairTables() => new(Event, Message);

    private static OptionSetValue LevelOf(int value) => new(value);

    private static (string, object?)[] Pair(Guid type, Guid id) =>
        [(RecordColumnSets.RegardingPairTypeColumn, Ref("sprk_recordtype_ref", type)), (RecordColumnSets.RegardingPairIdColumn, id.ToString("D"))];

    private static string ContactLookup(string table) =>
        CoreAncestorTaxonomy.PartyRegardingColumns[table].Single(p => p.Target == "contact").Column;

    private static async Task Refused(FieldMappingFixture world, InvariantRow row, string code = Check.UndecidedCode)
    {
        var decision = await world.Decide(row);

        decision.Code.Should().Be(code);
        decision.DerivedValues.Should().BeEmpty();
        foreach (var value in new[] { "Acme", MatterId.ToString("D"), PersonId.ToString("D"), FirmId.ToString("D") })
            decision.Reason.Should().NotContainEquivalentOf(value, "a reason names columns, never a value");
    }

    private static async Task GetsNothing(FieldMappingFixture world, InvariantRow row, string reason)
    {
        var decision = await world.Decide(row);

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().NotContainKeys("sprk_clientname", AssignedColumn(row.Row.LogicalName));
        (world.Outcome!.State, world.Outcome.Reason).Should().Be((FilingParentFillState.Nothing, reason));
    }

    // ── What a new row gets ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ANewRow_GetsItsParentsValues_TheAssignedPersonIncluded(string table)
    {
        var world = WithAnAttorney(table);

        var decision = await world.Decide(NewUnderTheMatter(table));

        decision.Code.Should().BeNull();
        decision.DerivedValues[AssignedColumn(table)].Should().Be(Ref("contact", PersonId));
        decision.DerivedValues["sprk_clientname"].Should().Be("Acme");
        world.Outcome!.State.Should().Be(FilingParentFillState.Applied);
        world.Outcome.Source.Should().Be(new MappingSourceRecord(Matter, MatterId));
        world.Outcome.Targets.Should().OnlyContain(t => t.State == MappedTargetState.Filled);
        world.Asked.Should().BeEquivalentTo(new object[]
        {
            MappingPlanKey.OfTable(table, Matter), MappingParentKey.OfRecord(table, Matter, MatterId),
        }, "one plan and one parent, asked once each");
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AFilesValue_WinsOverTheParents_AlsoWhenTheyDiffer(string table)
    {
        var world = WithAnAttorney(table);
        var column = AssignedColumn(table);

        var decision = await world.Decide(NewUnderTheMatter(table, (column, Ref("contact", FirmId)), ("sprk_clientname", "From the file")));

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().NotContainKeys(column, "sprk_clientname");
        world.Target(column).State.Should().Be(MappedTargetState.AlreadyPresent);
        world.Target("sprk_clientname").State.Should().Be(MappedTargetState.AlreadyPresent);
    }

    /// <summary>A reference by alternate key is a value the file gives, on a new row and where a load may fill the column of a stored
    /// one.</summary>
    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AFilesPersonNamedByKey_Stays_WhenTheParentNamesAnother(string table)
    {
        var column = AssignedColumn(table);
        var world = Unreleased(WithAnAttorney(table));
        foreach (var row in new Func<EntityReference, InvariantRow>[]
                 {
                     person => NewUnderTheMatter(table, (column, person)),
                     person => OfThisBatch(StoredUnderTheMatter(table, [(column, person)])),
                 })
        {
            var person = new EntityReference("contact", "emailaddress1", "someone@example.com");
            person.Id.Should().BeEmpty("premise");

            var decision = await world.Decide(row(person));

            decision.Code.Should().BeNull(decision.Reason);
            decision.DerivedValues.Should().NotContainKey(column).And.ContainKey("sprk_clientname");
            world.Target(column).Should().Be(
                new MappedTargetOutcome(column, MappedTargetState.LeftOut, LoadedMappingReason.SuppliedBySource));
        }
    }

    [Fact]
    public async Task AColumnTheSourceDeclares_IsLeftOut_AlsoWhenTheRowHoldsNoValue()
    {
        var world = WithAnAttorney();

        var decision = await world.Decide(NewUnderTheMatter(Event) with { SuppliedColumns = new[] { "SPRK_ClientName" }.ToFrozenSet() });

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues.Should().NotContainKey("sprk_clientname").And.ContainKey(Attorney);
        world.Target("sprk_clientname").Reason.Should().Be(LoadedMappingReason.SuppliedBySource);
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task ARowThatNamesItsMatterByThePairOnly_IsMappedFromThatMatter(string table)
    {
        var world = WithAnAttorney(table);

        var decision = await world.Decide(New(table, Pair(MatterType, MatterId)));

        decision.Code.Should().BeNull();
        decision.DerivedValues[AssignedColumn(table)].Should().Be(Ref("contact", PersonId));
        world.Asked.Should().BeEquivalentTo(new object[]
        {
            MappingPlanKey.OfRecordType(table, MatterType), MappingParentKey.OfPair(table, MatterType, MatterId),
        });
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task ARowUnderAnInvoice_IsMappedFromTheInvoice_NotFromTheMatterItsStampNames(string table)
    {
        var world = new FieldMappingFixture
        {
            Parent = new Entity("sprk_invoice", InvoiceId)
            {
                ["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam),
                ["sprk_clientname"] = "The invoice's",
            },
            Rules = [Copy("sprk_clientname", "sprk_clientname")],
        };
        world.SourceOverrides["sprk_accesspermission"] = null;
        world.Rows[new("sprk_invoice", InvoiceId)] = new(
            CoreAncestorRowKind.Derived, [new CoreAncestorStamp(Matter, "sprk_regardingmatter", MatterId)])
        { RowVersion = OwnerFixture.ParentVersion };

        var decision = await world.Decide(New(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId))));

        decision.Code.Should().BeNull();
        decision.DerivedValues["sprk_regardingmatter"].Should().Be(Ref(Matter, MatterId), "premise: the stamp is filled first");
        decision.DerivedValues["sprk_clientname"].Should().Be("The invoice's");
        world.Outcome!.Source!.Value.Table.Should().Be("sprk_invoice");
    }

    /// <summary>A pair's id may come as a <see cref="Guid"/>: beside a lookup to an intermediate it is read as its text is.</summary>
    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task APairsIdGivenAsAGuid_BesideTheLookupItNames_IsReadAsItsTextIs(string table)
    {
        var world = UnderTheInvoice();
        foreach (var id in new object[] { InvoiceId.ToString("D"), InvoiceId })
        {
            var decision = await world.Decide(New(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId)),
                (RecordColumnSets.RegardingPairTypeColumn, Ref("sprk_recordtype_ref", InvoiceType)), (RecordColumnSets.RegardingPairIdColumn, id)));

            decision.Code.Should().BeNull($"{id.GetType().Name}: {decision.Reason}");
            decision.DerivedValues["sprk_clientname"].Should().Be("The invoice's");
        }
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public void APairsIdOfAnotherKind_IsUndecided(string table)
    {
        var row = New(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId)),
            (RecordColumnSets.RegardingPairTypeColumn, Ref("sprk_recordtype_ref", InvoiceType)), (RecordColumnSets.RegardingPairIdColumn, 7));

        var plan = new FieldMappingFromFilingParentDerivation(table).PlanFor(row, new FieldMappingFixture().Context, ReferenceSnapshot.Empty);

        (plan.State, plan.Column).Should().Be((FilingParentFillState.Undecided, RecordColumnSets.RegardingPairIdColumn));
    }

    /// <summary>A world whose parent is an invoice under the matter, with one column to copy.</summary>
    private static FieldMappingFixture UnderTheInvoice()
    {
        var world = new FieldMappingFixture
        {
            Parent = new Entity("sprk_invoice", InvoiceId)
            {
                ["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam),
                ["sprk_clientname"] = "The invoice's",
            },
            Rules = [Copy("sprk_clientname", "sprk_clientname")],
        };
        world.SourceOverrides["sprk_accesspermission"] = null;
        return world;
    }

    [Fact]
    public void ALookupOnlyTheSecureDecisionReads_IsNoParent()
    {
        const string canonical = "sprk_canonicaldocument";
        OwnershipLookups.IsSecureOnly(Document, canonical).Should().BeTrue("premise");
        var derivation = new FieldMappingFromFilingParentDerivation(Document);
        var context = new FieldMappingFixture().Context;
        IEnumerable<object> Parents(InvariantRow row) =>
            derivation.FactsNeeded(row, context).Where(r => r.Kind == MappingParent.Fact).Select(r => r.Key);

        Parents(NewUnderTheMatter(Document, (canonical, Ref(Document, ProjectId))))
            .Should().Equal(MappingParentKey.OfRecord(Document, Matter, MatterId));
        var alone = New(Document, (canonical, Ref(Document, ProjectId)));
        Parents(alone).Should().BeEmpty();
        derivation.PlanFor(alone, context, ReferenceSnapshot.Empty).Reason.Should().Be(LoadedMappingReason.NoParent);
    }

    /// <summary>A service request gives no level and is no intermediate, so what is loaded about it says nothing of the row, and carries
    /// no version.</summary>
    [Theory]
    [InlineData(Event, true)]
    [InlineData(Event, false)]
    [InlineData(Message, true)]
    [InlineData(Message, false)]
    public async Task ARowThatNamesAServiceRequestByThePair_IsMappedFromIt(string table, bool definite)
    {
        const string request = "sprk_servicerequest";
        var world = new FieldMappingFixture
        {
            Parent = new Entity(request, ProjectId)
            {
                ["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam),
                ["sprk_clientname"] = "The request's",
            },
            Rules = [Copy("sprk_clientname", "sprk_clientname")],
            LevelAnswer = definite ? InheritedPermission.NoParent : InheritedPermission.Undetermined,
        };
        world.SourceOverrides["sprk_issecure"] = null;
        world.SourceOverrides["sprk_accesspermission"] = null;

        var decision = await world.Decide(New(table, Pair(ServiceRequestType, ProjectId)));

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues["sprk_regardingservicerequest"].Should().Be(Ref(request, ProjectId));
        decision.DerivedValues["sprk_clientname"].Should().Be("The request's");
    }

    // ── A message in a thread ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What a message in a thread gets is not told, so a report never says it is filed under nothing. The row itself is refused by
    /// the owner rules, before the mapping's own check.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoredMessage_InAThreadOnly_OrWhoseThreadWasNotRead_IsUndecided(bool read)
    {
        const string thread = "sprk_communicationthread";
        var world = WithAnAttorney(Message);
        var row = read
            ? Stored(Message, [("sprk_subject", "s")], [(thread, Ref(thread, ProjectId))])
            : Stored(Message, [("sprk_subject", "s")], [], unread: [thread]);

        var decision = await world.Decide(row);

        (decision.Code, decision.Column).Should().Be((OwnerCheck.UndecidedCode, thread));
        (world.Outcome!.State, world.Outcome.Column).Should().Be((FilingParentFillState.Undecided, thread));
    }

    [Fact]
    public async Task AStoredMessage_ReadToBelongToNoThread_IsFiledUnderNothing() =>
        await GetsNothing(WithAnAttorney(Message), Stored(Message, [("sprk_subject", "s")], []), LoadedMappingReason.NoParent);

    // ── A definite nothing: the row is accepted ───────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ARowUnderNothing_OrUnderSeveralRecords_GetsNothing(string table)
    {
        await GetsNothing(WithAnAttorney(table), New(table, ("sprk_description", "d")), LoadedMappingReason.NoParent);
        await GetsNothing(
            WithAnAttorney(table), NewUnderTheMatter(table, (ProjectLookup(table), Ref("sprk_project", ProjectId))),
            LoadedMappingReason.SourceUnclear);
    }

    [Fact]
    public async Task NoProfile_AndAProfileWithNoActiveRule_GiveNothing()
    {
        var none = WithAnAttorney();
        none.Plan = MappingPlan.NoProfile;
        none.LoadsParent = false;
        await GetsNothing(none, NewUnderTheMatter(Event), LoadedMappingReason.NoRules);

        var inactive = WithAnAttorney();
        inactive.Rules.ForEach(r => r.IsActive = false);
        await GetsNothing(inactive, NewUnderTheMatter(Event), LoadedMappingReason.NoRules);
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task APairNamingAContact_MapsNothing_AndIsReported(string table) =>
        await GetsNothing(WithAnAttorney(table), New(table, [.. Pair(PartyType, PersonId), (ContactLookup(table), Ref("contact", PersonId))]),
            LoadedMappingReason.PairNamesAParty);

    [Theory]
    [MemberData(nameof(PairTables))]
    public void APairNamingATableNothingIsFiledUnder_IsRefused(string table)
    {
        // Row 4 and the owner rules may refuse such a row first, so the judgment is asked directly.
        var refs = new ReferenceSnapshot.Builder()
            .AddLoaded(RegardingRecordUrlCheck.RecordTypeTable, [AccountType], new Dictionary<Guid, string> { [AccountType] = "account" })
            .Build();

        var result = new Check(table).Check(New(table, Pair(AccountType, FirmId)), new FieldMappingFixture().Context, refs);

        (result.Code, result.Column).Should().Be((Check.NonFilingSourceCode, RecordColumnSets.RegardingPairTypeColumn));
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public void APairWhoseTypeWasNotLoaded_IsUndecided(string table) =>
        new Check(table).Check(New(table, Pair(MatterType, MatterId)), new FieldMappingFixture().Context, ReferenceSnapshot.Empty)
            .Code.Should().Be(Check.UndecidedCode);

    [Fact]
    public async Task AnEmptySourceValue_ABlankText_AndAMisfit_CostTheirColumnOnly()
    {
        var world = WithAnAttorney();
        world.Rules.AddRange([Copy("sprk_empty", "sprk_a"), Copy("sprk_blank", "sprk_b"), Copy("sprk_long", "sprk_c")]);
        world.Parent["sprk_blank"] = "  ";
        world.Parent["sprk_long"] = "longer than four";
        world.TargetOverrides["sprk_c"] = RepairWorld.Typed("sprk_c", "String", maxLength: 4) with { IsValidForCreate = true };

        var decision = await world.Decide(NewUnderTheMatter(Event));

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().ContainKeys(Attorney, "sprk_clientname").And.NotContainKeys("sprk_a", "sprk_b", "sprk_c");
        world.Target("sprk_a").Reason.Should().Be(FieldMappingReason.NoValue);
        world.Target("sprk_b").Reason.Should().Be(FieldMappingReason.NoValue);
        world.Target("sprk_c").Reason.Should().Be(FieldMappingReason.ValueTooLong);
    }

    // ── The gate, each case with an assigned column ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task ASourceFlaggedSecure_WhileTheAnswerSaysOwned_RefusesTheRow(bool? flag)
    {
        var world = WithAnAttorney();
        world.Parent["sprk_issecure"] = flag;

        await Refused(world, NewUnderTheMatter(Event), Check.SourceSecureCode);
    }

    [Fact]
    public async Task ASourceOwnedByTheSecureTeam_WhileTheAnswerSaysOwned_RefusesTheRow()
    {
        var world = WithAnAttorney();
        world.Parent["ownerid"] = OwnerFixture.Team(SecureTeam);

        await Refused(world, NewUnderTheMatter(Event), Check.SourceSecureCode);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ARestrictedSource_GivesNothingToARowThatIsNot_AndEverythingToOneThatIs(string table)
    {
        var world = WithAnAttorney(table);
        world.Parent["sprk_accesspermission"] = LevelOf(Restricted);
        await GetsNothing(world, NewUnderTheMatter(table), FieldMappingReason.SourceRestricted);
        world.Outcome!.Targets.Should().OnlyContain(t => t.Reason == FieldMappingReason.SourceRestricted);

        world.Level = Restricted; // the row inherits it before it is mapped
        var decision = await world.Decide(NewUnderTheMatter(table));

        decision.Code.Should().BeNull();
        decision.DerivedValues[AssignedColumn(table)].Should().Be(Ref("contact", PersonId));
    }

    public static TheoryData<string, Action<FieldMappingFixture>> CannotBeTold() => new()
    {
        { "the parent was not loaded", w => w.LoadsParent = false },
        { "the parent could not be read", w => w.ParentAnswer = MappingParent.Undetermined },
        { "the parent is another record", w => w.Parent.Id = ProjectId },
        { "the plan could not be read", w => w.Plan = MappingPlan.Undetermined },
        { "two active profiles", w => w.Plan = MappingPlan.SeveralProfiles },
        { "the plan is another table's", w => w.Plan = MappingPlan.Found("sprk_project", w.Rules, w.SourceColumns(), w.TargetColumns(), []) },
        { "no target metadata", w => w.Plan = MappingPlan.Found(Matter, w.Rules, w.SourceColumns(), new Dictionary<string, ColumnMetadata>(), []) },
        { "no source metadata", w => w.Plan = MappingPlan.Found(Matter, w.Rules, new Dictionary<string, ColumnMetadata>(), w.TargetColumns(), []) },
        { "a root's metadata without its Secure flag", w => w.SourceOverrides["sprk_issecure"] = null },
        { "a root's metadata without its level", w => w.SourceOverrides["sprk_accesspermission"] = null },
        { "whether a mapped column is secured is unknown", w => w.SourceOverrides[Attorney] = RepairWorld.Typed(Attorney, "Lookup") with { IsSecured = null } },
        { "a mapped column is not proven readable", w => w.Unreadable.Add(Attorney) },
        { "the owner is not proven readable", w => w.Unreadable.Add("ownerid") },
        { "the Secure flag is not proven readable", w => w.Unreadable.Add("sprk_issecure") },
        { "the level is not proven readable", w => w.Unreadable.Add("sprk_accesspermission") },
        { "the parent has no owner", w => w.Parent["ownerid"] = null },
        { "the Secure team was not asked", w => w.SecureOwnerTeam = null },
        { "the Secure team is missing", w => w.SecureOwnerTeam = new SecureOwnerTeamAnswer(SecureOwnerTeamState.Missing) },
        { "the parent's level is no known one", w => w.Parent["sprk_accesspermission"] = LevelOf(7) },
        { "the parent has no version", w => w.ParentVersion = null },
        { "the parent was read at another version", w => w.ParentVersion = "7002" },
        { "the parent's level was read at another version", w => w.LevelVersion = "7002" },
    };

    [Theory]
    [MemberData(nameof(CannotBeTold))]
    public async Task WhatCannotBeTold_RefusesTheRow(string because, Action<FieldMappingFixture> change)
    {
        var world = WithAnAttorney();
        (await world.Decide(NewUnderTheMatter(Event))).Code.Should().BeNull("premise");
        change(world);

        var decision = await world.Decide(NewUnderTheMatter(Event));

        decision.Code.Should().Be(Check.UndecidedCode, because);
        world.Outcome!.State.Should().Be(FilingParentFillState.Undecided);
        world.Outcome.Fill.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnreadableLevelOfTheSource_IsUndecided_ButAnEmptyOneIsStandard()
    {
        var world = WithAnAttorney();
        world.Parent["sprk_accesspermission"] = null;

        (await world.Decide(NewUnderTheMatter(Event))).DerivedValues.Should().ContainKey(Attorney);
    }

    [Fact]
    public async Task ARuleThatFaults_RefusesTheRow()
    {
        var world = WithAnAttorney();
        // A choice list the engine cannot turn into text throws inside one rule.
        world.Rules.Add(Copy("sprk_faulty", "sprk_a"));
        world.Parent["sprk_faulty"] = new Faulty();

        await Refused(world, NewUnderTheMatter(Event));
        world.Outcome!.Column.Should().Be("sprk_a");
    }

    /// <summary>A value whose text cannot be made.</summary>
    private sealed class Faulty
    {
        public override string ToString() => throw new InvalidOperationException("Test: no text.");
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AStampReadAtAnotherVersionOfTheParent_RefusesTheRow(string table)
    {
        var world = new FieldMappingFixture
        {
            Parent = new Entity("sprk_invoice", InvoiceId) { ["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam), ["sprk_clientname"] = "x" },
            Rules = [Copy("sprk_clientname", "sprk_clientname")],
            StampVersion = "7002",
            LevelVersion = "7002", // the level rule compares these two itself
        };
        world.SourceOverrides["sprk_accesspermission"] = null;
        var row = New(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId)));

        await Refused(world, row);
        world.ParentVersion = "7002";
        var again = await world.Decide(New(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId))));
        again.Code.Should().BeNull(again.Reason);
        again.DerivedValues["sprk_clientname"].Should().Be("x");
    }

    /// <summary>A pair's level is loaded under the pair and is the answer the row's level comes from: it is of the version the values
    /// were read at.</summary>
    [Theory]
    [InlineData(Event, "7002")]
    [InlineData(Event, null)]
    [InlineData(Message, "7002")]
    [InlineData(Message, null)]
    public async Task ALevelLoadedByThePair_AtAnotherVersionOfTheParent_RefusesTheRow(string table, string? version)
    {
        var world = WithAnAttorney(table);
        (await world.Decide(New(table, Pair(MatterType, MatterId)))).Code.Should().BeNull("premise");
        world.LevelVersion = version;

        await Refused(world, New(table, Pair(MatterType, MatterId)));
        world.Outcome!.State.Should().Be(FilingParentFillState.Undecided);
    }

    /// <summary>The level rule refuses such a row first, so the mapping's own answer is read here.</summary>
    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AStampAtAnotherVersion_WithTheLevelAtTheRightOne_IsUndecidedByTheMappingToo(string table)
    {
        var world = UnderTheInvoice();
        world.StampVersion = "7002";

        var decision = await world.Decide(New(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId))));

        decision.Code.Should().Be(InheritedAccessPermissionCheck.UndecidedCode);
        world.Outcome!.State.Should().Be(FilingParentFillState.Undecided);
    }

    /// <summary>A stored row that holds its matter in the pair only has no ownership lookup to compare, so the source itself must be one of
    /// the records the owner was decided over.</summary>
    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AnAnswerDecidedOverNoRecord_DoesNotCoverTheOneAStoredPairNames(string table)
    {
        var world = WithAnAttorney(table);
        var row = Stored(table, [("sprk_description", "d")], Pair(MatterType, MatterId));
        world.Answer = _ => OwnerAnswer.Owned(OwnerFixture.OwnerTeam, []);

        await Refused(world, row);
        world.Outcome!.State.Should().Be(FilingParentFillState.Undecided);
    }

    [Theory]
    [InlineData(OwnerAnswerState.Undecided)]
    [InlineData(OwnerAnswerState.Refused)]
    [InlineData(OwnerAnswerState.Secure)]
    public async Task WithoutTheOwnersAnswer_NothingIsMapped_AndTheRowIsRefused(OwnerAnswerState state)
    {
        var world = WithAnAttorney();
        world.Answer = q => state switch
        {
            OwnerAnswerState.Refused => OwnerAnswer.Refused(RecordOwnerRefusal.NoOwnerSource, q.Parents.Select(p => (p.Table, p.Id))),
            OwnerAnswerState.Secure => OwnerAnswer.Secure(q.Parents.Select(p => (p.Table, p.Id))),
            _ => OwnerAnswer.Undecided,
        };

        (await world.Decide(NewUnderTheMatter(Event))).Code.Should().NotBeNull();
        world.Outcome!.State.Should().Be(FilingParentFillState.Undecided);
    }

    [Fact]
    public async Task AnAnswerDecidedOverOtherParents_MapsNothing()
    {
        var world = WithAnAttorney();
        world.Answer = _ => OwnerAnswer.Owned(OwnerFixture.OwnerTeam, [(Matter, ProjectId)]);

        (await world.Decide(NewUnderTheMatter(Event))).Code.Should().NotBeNull();
        world.Outcome!.State.Should().Be(FilingParentFillState.Undecided);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void ARowNothingFilledIn_IsRefused_WhenItHasSomethingToGet(string table)
    {
        // The check alone, as if the derivation had not run.
        var world = WithAnAttorney(table);
        var handed = RecordNumberFixture.WithOwnerBind(NewUnderTheMatter(table, ("sprk_accesspermission", LevelOf(Standard))));
        var question = new OwnerQuestion(table, [new OwnerQuestionParent(MatterLookup(table), Matter, MatterId)]);
        var refs = new ReferenceSnapshot.Builder()
            .AddLoaded(MappingPlan.Fact, [MappingPlanKey.OfTable(table, Matter)],
                new Dictionary<MappingPlanKey, MappingPlan> { [MappingPlanKey.OfTable(table, Matter)] = world.PlanFound() })
            .AddLoaded(MappingParent.Fact, [MappingParentKey.OfRecord(table, Matter, MatterId)],
                new Dictionary<MappingParentKey, MappingParent> { [MappingParentKey.OfRecord(table, Matter, MatterId)] = world.ParentFound() })
            .AddLoaded(OwnerAnswer.Fact, [question],
                new Dictionary<OwnerQuestion, OwnerAnswer> { [question] = OwnerAnswer.Owned(OwnerFixture.OwnerTeam, [(Matter, MatterId)]) })
            .Build();

        var result = new Check(table).Check(handed, world.Context, refs);

        (result.Code, result.Column).Should().Be((Check.UndecidedCode, AssignedColumn(table)));
    }

    // ── Columns another writer owns: the column is left out, never the row ────────────────────────────────────────────

    /// <summary>A rule onto every column anything in the write path refuses, supplies or stamps costs that column and not the row.</summary>
    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ARuleOntoAnyColumnWithItsOwnWriter_NeverRefusesTheRow(string table)
    {
        var policy = RecordColumnSets.R1TableColumnPolicies[table];
        var owned = RecordColumnSets.NeverDerivedColumns
            .Concat(RecordColumnSets.SearchIndexColumns)
            .Concat(RecordColumnSets.CommonServerOwnedColumns)
            .Concat(RecordColumnSets.SecureRootColumns)
            .Concat(policy.TableOwnedColumns).Concat(policy.WriterOnlyColumns)
            .Concat(RecordColumnSupply.ByTable[table].Where(c => c.Value.Derivations.Count == 0 || c.Key is "sprk_accesspermission").Select(c => c.Key))
            .Concat(CreateTimeFieldMapping.RegardingPairAndResolverColumns)
            .Concat(OwnerFixture.FilingColumns(table))
            .Concat(["sprk_sourcesystem", "sprk_sourceid", "sprk_sourceetag", "sprk_sourceasof", "sprk_importbatch", "sprk_source", "statecode"])
            .Select(c => c.ToLowerInvariant()).Distinct().ToList();
        foreach (var asText in new[] { true, false })
        {
            var world = WithAnAttorney(table);
            world.Parent["sprk_link"] = Ref("contact", FirmId);
            world.Rules.AddRange(owned.Select(c => asText
                ? Copy("sprk_clientname", c)
                : Copy("sprk_link", c, CreateTimeFieldMapping.FieldTypeLookup)));

            var decision = await world.Decide(NewUnderTheMatter(table));

            decision.Code.Should().BeNull(decision.Reason);
            decision.DerivedValues.Keys.Except(["sprk_accesspermission", RecordColumnSets.DocumentAccessRecordColumn])
                .Should().BeEquivalentTo([AssignedColumn(table), "sprk_clientname"]);
            world.Outcome!.Targets.Where(t => owned.Contains(t.Column)).Should()
                .OnlyContain(t => t.State == MappedTargetState.AlreadyPresent || (t.State == MappedTargetState.LeftOut && t.Reason != null));
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task EveryColumnOfTheSchema_CanBeARulesTarget_WithoutRefusingTheRow(string table)
    {
        var world = WithAnAttorney(table);
        world.Parent["sprk_link"] = Ref("contact", FirmId);
        foreach (var column in RecordColumnSupplyTests.SchemaColumns(table).Where(c => c != AssignedColumn(table) && c != "sprk_clientname"))
            world.Rules.Add(Copy("sprk_link", column, CreateTimeFieldMapping.FieldTypeLookup));

        var decision = await world.Decide(NewUnderTheMatter(table));

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues.Should().ContainKey(AssignedColumn(table));
    }

    [Theory]
    [InlineData("sprk_isemailarchive", true, "sdap.access.document_bff_column_server_only")]
    [InlineData("sprk_emailsubject", "Re: hearing", LoadedMappingReason.EmailMark)]
    [InlineData("sprk_sourcetype", 659490001, FieldMappingReason.ValueEmailDocumentLink)]
    [InlineData("sprk_documenttype", EmailDocumentLinkCheck.EmailDocumentType, LoadedMappingReason.EmailMark)]
    public async Task AnEmailMark_IsLeftOffAnOrdinaryDocument(string column, object value, string reason)
    {
        var world = WithAnAttorney(Document);
        var type = value is int ? CreateTimeFieldMapping.FieldTypeOptionSet
            : value is bool ? CreateTimeFieldMapping.FieldTypeBoolean : CreateTimeFieldMapping.FieldTypeText;
        world.Rules.Add(Copy("sprk_mark", column, type));
        world.Parent["sprk_mark"] = value is int option ? new OptionSetValue(option) : value;
        world.TargetOverrides[column] = RepairWorld.Typed(column, RepairWorld.AttributeTypeOf(type)) with
        {
            IsValidForCreate = true,
            OptionValues = value is int choice ? [choice, 1] : null,
        };

        var decision = await world.Decide(NewUnderTheMatter(Document));

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().NotContainKey(column).And.ContainKey("sprk_assignedtoexternal");
        world.Target(column).Should().Be(new MappedTargetOutcome(column, MappedTargetState.LeftOut, reason));
        if (column == "sprk_documenttype")
        {
            world.Parent["sprk_mark"] = new OptionSetValue(1);
            (await world.Decide(NewUnderTheMatter(Document))).DerivedValues[column].Should().Be(new OptionSetValue(1), "an ordinary type is no mark");
        }
    }

    // ── A mapped contact or organization, and the stamp ───────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AMappedParty_CannotChangeTheStampsAnswer(string table)
    {
        foreach (var (column, party) in CoreAncestorTaxonomy.PartyRegardingColumns[table])
        {
            foreach (var row in new Func<InvariantRow>[] { () => NewUnderTheMatter(table), () => New(table, Pair(MatterType, MatterId)) })
            {
                var world = WithAnAttorney(table);
                var without = await world.Decide(row());
                world.Rules.Add(Copy("sprk_party", column, CreateTimeFieldMapping.FieldTypeLookup));
                world.Parent["sprk_party"] = Ref(party, FirmId);

                var with = await world.Decide(row());

                with.Code.Should().BeNull($"{column}: {with.Reason}");
                with.DerivedValues.Where(v => v.Key != column).Should().BeEquivalentTo(without.DerivedValues, "no stamp, level or other value moves");
                with.DerivedValues.Should().ContainKey(column, "premise: the party is mapped");
            }
        }
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AMappedPartyWithTheIdThePairNames_IsLeftOut(string table)
    {
        // The stamp rule reads a party whose id is the pair's as the pair's own record.
        var column = CoreAncestorTaxonomy.PartyRegardingColumns[table].First().Column;
        var world = WithAnAttorney(table);
        world.Rules.Add(Copy("sprk_party", column, CreateTimeFieldMapping.FieldTypeLookup));
        world.Parent["sprk_party"] = Ref("contact", MatterId);

        var decision = await world.Decide(New(table, Pair(MatterType, MatterId)));

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().NotContainKey(column).And.ContainKey("sprk_regardingmatter");
        world.Target(column).State.Should().Be(MappedTargetState.LeftOut);
    }

    // ── Update ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task OnAnUpdate_AnOrdinaryColumnIsFilledOnlyWhenItWasReadAndIsEmpty(string table)
    {
        var world = WithAnAttorney(table);
        (string, object?)[] change = [("sprk_description", "d")];

        (await world.Decide(StoredUnderTheMatter(table, change))).DerivedValues["sprk_clientname"].Should().Be("Acme");

        var held = await world.Decide(StoredUnderTheMatter(table, change, [("sprk_clientname", "Held")]));
        held.Code.Should().BeNull();
        held.DerivedValues.Should().NotContainKey("sprk_clientname");
        world.Target("sprk_clientname").State.Should().Be(MappedTargetState.AlreadyPresent);

        var supplied = await world.Decide(StoredUnderTheMatter(table, [("sprk_clientname", "File")], [("sprk_clientname", "Held")]));
        supplied.DerivedValues.Should().NotContainKey("sprk_clientname");

        var unread = await world.Decide(StoredUnderTheMatter(table, change, unread: ["sprk_clientname"]));
        unread.Code.Should().BeNull(unread.Reason);
        unread.DerivedValues.Should().NotContainKey("sprk_clientname");
        world.Target("sprk_clientname").Reason.Should().Be(LoadedMappingReason.StoredValueNotRead);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task TheSameLoadTwice_FillsNothingTheSecondTime(string table)
    {
        var world = WithAnAttorney(table);
        var first = await world.Decide(NewUnderTheMatter(table));
        var stored = first.DerivedValues.Select(v => (v.Key, v.Value)).ToArray();

        var second = await world.Decide(OfThisBatch(StoredUnderTheMatter(table, [("sprk_description", "d")], stored)));

        second.Code.Should().BeNull();
        second.DerivedValues.Should().BeEmpty();
        world.Outcome!.Targets.Should().OnlyContain(t => t.State == MappedTargetState.AlreadyPresent);
    }

    [Fact]
    public async Task OnAnUpdate_AnUnknownListOfConferringColumns_IsUndecided_AndAnEmptyOneIsAnAnswer()
    {
        var row = StoredUnderTheMatter(Event, [("sprk_description", "d")]);
        var world = WithAnAttorney();
        world.Conferring = null;
        await Refused(world, row);
        (await world.Decide(NewUnderTheMatter(Event))).DerivedValues.Should().ContainKey(Attorney, "a Create does not need the list");

        world.Conferring = [];
        var decision = await world.Decide(row);
        decision.DerivedValues.Should().NotContainKey(Attorney, "the prefix holds whatever the list says").And.ContainKey("sprk_clientname");
        world.Target(Attorney).Reason.Should().Be(LoadedMappingReason.AssignedOnUpdate);
    }

    [Fact]
    public async Task AConferringColumnWithoutThePrefix_IsHeldToTheSameRule()
    {
        var world = WithAnAttorney();
        world.Conferring = ["sprk_clientname"];

        (await world.Decide(NewUnderTheMatter(Event))).DerivedValues.Should().ContainKey("sprk_clientname");
        (await world.Decide(StoredUnderTheMatter(Event, [("sprk_description", "d")]))).DerivedValues.Should().NotContainKey("sprk_clientname");
        world.Target("sprk_clientname").Reason.Should().Be(LoadedMappingReason.AssignedOnUpdate);
        (await Unreleased(world).Decide(OfThisBatch(StoredUnderTheMatter(Event, [("sprk_description", "d")])))).DerivedValues
            .Should().ContainKey("sprk_clientname");
    }

    [Fact]
    public async Task AnUpdateOfTheParty_IsNotMapped_WhenTheLoadDoesNotTouchTheFiling()
    {
        var column = CoreAncestorTaxonomy.PartyRegardingColumns[Event].First().Column;
        var world = WithAnAttorney();
        world.Rules.Add(Copy("sprk_party", column, CreateTimeFieldMapping.FieldTypeLookup));
        world.Parent["sprk_party"] = Ref("contact", FirmId);

        var decision = await world.Decide(StoredUnderTheMatter(Event, [("sprk_description", "d")]));

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().NotContainKey(column);
        world.Target(column).State.Should().Be(MappedTargetState.LeftOut);
    }

    // ── The batch that created the row fills an empty assigned column before its release ──────────────────────────────

    private static FieldMappingFixture Unreleased(FieldMappingFixture world, bool? released = false) => new()
    {
        Parent = world.Parent,
        Rules = world.Rules,
        Conferring = world.Conferring,
        Context = world.Context with { BatchReleased = released },
    };

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task TheWholeSequence_ALaterPassOfTheSameBatch_FillsThePersonItsParentGainedSince(string table)
    {
        var column = AssignedColumn(table);
        var world = Unreleased(WithAnAttorney(table));
        world.Parent[Attorney] = null;
        var first = await world.Decide(NewUnderTheMatter(table));
        first.DerivedValues.Should().NotContainKey(column);
        var stored = first.DerivedValues.Select(v => (v.Key, v.Value)).ToArray();
        InvariantRow Again() => OfThisBatch(StoredUnderTheMatter(table, [("sprk_description", "d")], stored));

        (await world.Decide(Again())).DerivedValues.Should().BeEmpty("the parent still names nobody");

        world.Parent[Attorney] = Ref("contact", PersonId);
        var second = await world.Decide(Again());
        second.Code.Should().BeNull();
        second.DerivedValues.Should().BeEquivalentTo(new Dictionary<string, object?> { [column] = Ref("contact", PersonId) });

        var released = Unreleased(world, released: true);
        (await released.Decide(Again())).DerivedValues.Should().BeEmpty("the batch is released");
        released.Target(column).Reason.Should().Be(LoadedMappingReason.AssignedOnUpdate);
    }

    public static TheoryData<string, Func<InvariantRow, InvariantRow>, Func<InvariantWriteContext, InvariantWriteContext>> OneConditionFails()
    {
        static T Same<T>(T value) => value;
        return new()
        {
            { "the batch that created the row is not stated", r => r with { CreatedByBatchId = null }, Same },
            { "another batch created the row", r => r with { CreatedByBatchId = Guid.NewGuid() }, Same },
            { "a person's write, not a batch's", Same, c => new InvariantWriteContext(new InvariantPrincipal.SystemPrincipal("job"), c.CorrelationId)
                { LoadingIdentityId = c.LoadingIdentityId, BatchReleased = c.BatchReleased } },
            { "whether the batch is released is not stated", Same, c => c with { BatchReleased = null } },
            { "the batch is released", Same, c => c with { BatchReleased = true } },
            { "the update states no version", r => r with { ConditionalRowVersion = null }, Same },
            { "the update states another version", r => r with { ConditionalRowVersion = "87" }, Same },
        };
    }

    [Theory]
    [MemberData(nameof(OneConditionFails))]
    public async Task WhenOneConditionFails_TheAssignedColumnIsLeftOut_AndTheRowIsAccepted(
        string because, Func<InvariantRow, InvariantRow> row, Func<InvariantWriteContext, InvariantWriteContext> context)
    {
        var world = WithAnAttorney();
        var ready = world.Context with { BatchReleased = false };
        var update = OfThisBatch(StoredUnderTheMatter(Event, [("sprk_description", "d")]));
        FieldMappingFixture With(InvariantWriteContext c) => new() { Parent = world.Parent, Rules = world.Rules, Context = c };
        (await With(ready).Decide(update)).DerivedValues.Should().ContainKey(Attorney, "premise");
        var changed = With(context(ready));

        var decision = await changed.Decide(row(update));

        decision.Code.Should().BeNull(because);
        decision.DerivedValues.Should().NotContainKey(Attorney, because).And.ContainKey("sprk_clientname");
        changed.Target(Attorney).Reason.Should().Be(LoadedMappingReason.AssignedOnUpdate);
    }

    [Fact]
    public void ARowChangedSinceTheLoad_AndAColumnNotReadAsEmpty_GiveNoProof()
    {
        // Check 207 refuses a changed row in the registry, so the proof is asked directly.
        var context = new FieldMappingFixture().Context with { BatchReleased = false };
        var update = OfThisBatch(StoredUnderTheMatter(Event, [], [("sprk_assignedattorney2", Ref("contact", PersonId))], unread: ["sprk_assignedlawfirm1"]));
        var proof = SameBatchRefill.Of(update, context, ReferenceSnapshot.Empty);

        proof.Should().NotBeNull();
        proof!.Allows(Attorney).Should().BeTrue();
        proof.Allows("sprk_assignedattorney2").Should().BeFalse("it holds a value");
        proof.Allows("sprk_assignedlawfirm1").Should().BeFalse("it was not read");
        foreach (var (column, value) in new (string, object?)[]
                 {
                     ("modifiedby", Ref("systemuser", PersonId)), ("modifiedonbehalfby", Ref("systemuser", PersonId)),
                 })
        {
            var changed = OfThisBatch(StoredUnderTheMatter(Event, []));
            changed.Operation.StoredRow![column] = value;
            SameBatchRefill.Of(changed, context, ReferenceSnapshot.Empty).Should().BeNull(column);
        }

        var unversioned = OfThisBatch(StoredUnderTheMatter(Event, []));
        unversioned.Operation.StoredRow!.RowVersion = null;
        SameBatchRefill.Of(unversioned with { ConditionalRowVersion = null }, context, ReferenceSnapshot.Empty).Should().BeNull();
        SameBatchRefill.Of(NewUnderTheMatter(Event) with { CreatedByBatchId = Batch }, context, ReferenceSnapshot.Empty).Should().BeNull("a Create");
    }

    // ── The checks after the mapping judge the mapped row ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task EveryCheck_SeesTheMappedValues()
    {
        var seen = new Seen();

        await WithAnAttorney().Decide(NewUnderTheMatter(Event), new InvariantEntry(Event, 1, seen));

        seen.Columns.Should().Contain([Attorney, "sprk_clientname"]);
    }

    /// <summary>Rows NEW-7 and NEW-8 judge the pair and its address. A rule cannot set either, and both still judge the mapped row.</summary>
    [Theory]
    [InlineData("sprk_regardingrecordtype", TypeOnlyRegardingPairCheck.InvariantName)]
    [InlineData("sprk_regardingrecordid", TypeOnlyRegardingPairCheck.InvariantName)]
    [InlineData("sprk_regardingrecordurl", RegardingRecordUrlCheck.InvariantName)]
    public async Task ThePairAndItsAddress_AreNeverMapped_SoTheirChecksJudgeTheSameRow(string column, string check)
    {
        RecordInvariants.Entries.Single(e => e.TableLogicalName == Event && e.Kind == InvariantKind.Check && e.Invariant.Name == check)
            .Should().NotBeNull();
        var world = WithAnAttorney();
        world.Rules.Add(Copy("sprk_clientname", column));

        var decision = await world.Decide(NewUnderTheMatter(Event));

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().NotContainKey(column);
        world.Target(column).State.Should().Be(MappedTargetState.LeftOut);

        // The check itself refuses the row a load hands in, with a mapping present.
        var bad = check == TypeOnlyRegardingPairCheck.InvariantName
            ? NewUnderTheMatter(Event, (RecordColumnSets.RegardingPairTypeColumn, Ref("sprk_recordtype_ref", MatterType)))
            : NewUnderTheMatter(Event, ("sprk_regardingrecordurl", "https://elsewhere.example/x"));
        var refused = await WithAnAttorney().Decide(bad);
        refused.Code.Should().NotBeNull().And.NotStartWith("invariant.I-3");
    }

    private sealed class Seen : IRowCheck
    {
        public List<string> Columns { get; } = [];

        public string Name => "seen";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) => [];

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
        {
            Columns.AddRange(row.Row.Attributes.Keys);
            return CheckResult.Accept;
        }
    }

    // ── The tables and the constants ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("contact")]
    public async Task AMatterAProjectAndAContact_HaveNoMapping(string table)
    {
        RecordInvariants.Entries.Where(e => e.TableLogicalName == table).Select(e => e.Invariant.Name).Should().NotContain(Check.InvariantName);
        FluentActions.Invoking(() => new Check(table)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new FieldMappingFromFilingParentDerivation(table)).Should().Throw<ArgumentException>();

        var world = WithAnAttorney();
        await world.Decide(New(table, ("sprk_name", "n")));
        world.Asked.Should().BeEmpty("no row of it has a source");
    }

    [Fact]
    public void TheSecureRoots_AndTheTablesWithALevel_AreTheBffs()
    {
        FieldMappingFromFilingParentJudgment.SecureRoots.Should().BeEquivalentTo(SecureChildLineage.Roots);
        foreach (var table in FieldMappingFromFilingParentJudgment.SecureRoots.Concat(RecordFilingLookups.ByTable.Keys))
            InheritedAccessPermission.SourceCarriesColumn(table).Should().BeTrue(table);
        (Check.UndecidedCode, Check.SourceSecureCode, Check.NonFilingSourceCode).Should()
            .Be(("invariant.I-3.undecided", "invariant.I-3.source_secure", "invariant.I-3.non_filing_source"));
    }

    [Fact]
    public void TheFacts_AreEqualByValue_AndACopyOfWhatTheyWereGiven()
    {
        FieldMappingFixture World()
        {
            var world = WithAnAttorney();
            foreach (var rule in world.Rules)
                rule.Id = MatterId;
            world.TargetOverrides["sprk_choice"] = RepairWorld.Typed("sprk_choice", "Picklist") with { OptionValues = [1, 2], Targets = ["a"] };
            world.Parent["sprk_many"] = new OptionSetValueCollection([new OptionSetValue(1)]);
            world.Parent.FormattedValues["sprk_many"] = "One";
            return world;
        }

        var (one, two) = (World(), World());
        one.PlanFound().Should().Be(two.PlanFound());
        one.PlanFound().GetHashCode().Should().Be(two.PlanFound().GetHashCode());
        one.ParentFound().Should().Be(two.ParentFound());
        one.ParentFound().GetHashCode().Should().Be(two.ParentFound().GetHashCode());

        var (plan, parent) = (one.PlanFound(), one.ParentFound());
        one.Rules[0].TargetField = "sprk_other";
        one.Parent["sprk_clientname"] = "Changed";
        plan.Should().Be(two.PlanFound(), "it was copied");
        parent.Should().Be(two.ParentFound(), "it was copied");
        one.PlanFound().Should().NotBe(two.PlanFound());
        one.ParentFound().Should().NotBe(two.ParentFound());
        two.TargetOverrides["sprk_choice"] = RepairWorld.Typed("sprk_choice", "Picklist") with { OptionValues = [1, 3], Targets = ["a"] };
        plan.Should().NotBe(two.PlanFound(), "a choice's options are part of it");
        two = World();
        two.Conferring = null;
        plan.Should().NotBe(two.PlanFound(), "an unknown list is no empty one");
        two.Unreadable.Add(Attorney);
        parent.Should().NotBe(two.ParentFound());
        MappingPlan.Undetermined.Should().NotBe(MappingPlan.NoProfile);
        default(MappingPlanState).Should().Be(MappingPlanState.Undetermined);
        default(MappingParentState).Should().Be(MappingParentState.Undetermined);
        default(FilingParentFillState).Should().Be(FilingParentFillState.Undecided);
    }

    [Fact]
    public async Task TheOutcome_NamesNoValueInItsTexts()
    {
        var world = WithAnAttorney();
        await world.Decide(NewUnderTheMatter(Event));

        world.Outcome!.ToString().Should().NotContain("Acme").And.NotContain(PersonId.ToString("D"));
        world.PlanFound().ToString().Should().Be("Found (2 rules)");
        world.ParentFound().ToString().Should().Be("Found");
    }
}
