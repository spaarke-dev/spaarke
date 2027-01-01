using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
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

    /// <summary>Every party of every mapped table that has the pair, from the taxonomy: a party added there is covered at once.</summary>
    public static TheoryData<string, string, string> Parties()
    {
        var parties = new TheoryData<string, string, string>();
        foreach (var table in RecordFilingLookups.ByTable.Keys.Where(RecordColumnSets.R1RegardingPairTables.Contains).Order(StringComparer.Ordinal))
        {
            foreach (var (column, party) in CoreAncestorTaxonomy.PartyRegardingColumns[table])
                parties.Add(table, column, party);
        }

        return parties;
    }

    [Fact]
    public void ThePartiesOfAnEventAndAMessage_AreTheContactTheOrganizationAndTheAccount() =>
        Parties().Select(row => ((string)row[0], (string)row[2])).Should().BeEquivalentTo(new[]
        {
            (Event, "contact"), (Event, "sprk_organization"), (Event, "account"),
            (Message, "contact"), (Message, "sprk_organization"), (Message, "account"),
        });

    /// <summary>uac-r2 ruling: a party files nothing, so the row is filed under nothing, gets no mapping and is accepted.</summary>
    [Theory]
    [MemberData(nameof(Parties))]
    public async Task APairNamingAParty_MapsNothing_AndTheRowIsAccepted(string table, string column, string party)
    {
        var world = WithAnAttorney(table);
        var type = Guid.Parse("f6300000-0000-0000-0000-00000000000f");
        world.Types[type] = party;

        await GetsNothing(world, New(table, [.. Pair(type, FirmId), (column, Ref(party, FirmId))]), LoadedMappingReason.PairNamesAParty);

        world.Outcome!.Source.Should().Be(new MappingSourceRecord(party, FirmId));
    }

    /// <summary>A timekeeper is a party of a memo and of neither table here, so it is no answer to what files the row.</summary>
    [Theory]
    [InlineData(Event, "sprk_timekeeper")]
    [InlineData(Message, "sprk_timekeeper")]
    [InlineData(Event, "sprk_practicearea_ref")]
    [InlineData(Message, "sprk_practicearea_ref")]
    public void APairNamingATableNothingIsFiledUnder_IsRefused(string table, string named)
    {
        // Row 4 and the owner rules may refuse such a row first, so the judgment is asked directly.
        var type = Guid.Parse("f6300000-0000-0000-0000-00000000000f");
        var refs = new ReferenceSnapshot.Builder()
            .AddLoaded(RegardingRecordUrlCheck.RecordTypeTable, [type], new Dictionary<Guid, string> { [type] = named })
            .Build();

        var result = new Check(table).Check(New(table, Pair(type, FirmId)), new FieldMappingFixture().Context, refs);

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

    [Fact]
    public async Task ARuleThatReadsAnAccessModelColumn_IsNamedWithItsOwnReason_WhenNothingElseFillsTheColumn()
    {
        var world = WithAnAttorney();
        world.Parent["sprk_vendororg"] = "V-1";
        world.Rules.AddRange(
        [
            Copy("sprk_vendororg", "sprk_a"), Expression(CreateTimeFieldMapping.MappingTypeTemplate, "{sprk_vendororg}", "sprk_b"),
            Copy("sprk_vendororg", "sprk_c"), Default("sprk_c", "given"),
            Copy("sprk_vendororg", "sprk_d"), Copy("sprk_empty", "sprk_e"),
        ]);

        var decision = await world.Decide(NewUnderTheMatter(Event, ("sprk_d", "theirs")));

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues.Should().Contain("sprk_c", "given").And.NotContainKeys("sprk_a", "sprk_b", "sprk_d");
        world.Target("sprk_a").Reason.Should().Be(LoadedMappingReason.ReadsAccessModelColumn);
        world.Target("sprk_b").Reason.Should().Be(LoadedMappingReason.ReadsAccessModelColumn);
        world.Target("sprk_c").State.Should().Be(MappedTargetState.Filled);
        world.Target("sprk_d").State.Should().Be(MappedTargetState.AlreadyPresent);
        world.Target("sprk_e").Reason.Should().Be(FieldMappingReason.NoValue);
    }

    [Fact]
    public async Task EveryColumnTheWriterSets_IsLeftToTheLoad()
    {
        var world = WithAnAttorney();
        world.Rules.AddRange(LandingColumns.WriterOwned.Select(c => Copy("sprk_clientname", c)));

        (await world.Decide(NewUnderTheMatter(Event))).Code.Should().BeNull();

        LandingColumns.WriterOwned.Should().NotBeEmpty();
        foreach (var column in LandingColumns.WriterOwned)
            world.Target(column).Reason.Should().Be(LoadedMappingReason.LandingColumn, column);
    }

    /// <summary>A rule onto a message column of a communication fills nothing and its source column is not read; a rule onto the record's
    /// label fills it, and so does the same rule onto another table's column of that name.</summary>
    [Fact]
    public async Task AMessageColumnOfACommunication_IsNeverFilled()
    {
        var world = WithAnAttorney(Message);
        world.Parent["sprk_alias"] = "Acme matter";
        world.Rules.AddRange(RecordColumnSets.MessageColumns.Select(c => Copy("sprk_alias", c)).Append(Copy("sprk_clientname", "sprk_name")));

        var decision = await world.Decide(NewUnderTheMatter(Message));

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues["sprk_name"].Should().Be("Acme");
        decision.DerivedValues.Should().NotContainKeys(RecordColumnSets.MessageColumns);
        var withAReasonOfTheirOwn = LandingColumns.WriterOwned.Concat(RecordColumnSets.CommunicationAccessColumns);
        foreach (var column in RecordColumnSets.MessageColumns.Except(withAReasonOfTheirOwn, StringComparer.OrdinalIgnoreCase))
            world.Target(column).Reason.Should().Be(LoadedMappingReason.SetBySpaarke, column);
        new FieldMappingFromFilingParentJudgment(Message).ColumnsToRead(world.PlanFound(), out _).Should()
            .Contain("sprk_clientname").And.NotContain("sprk_alias");

        var onAnEvent = WithAnAttorney(Event);
        onAnEvent.Rules.Add(Copy("sprk_clientname", "sprk_subject"));
        (await onAnEvent.Decide(NewUnderTheMatter(Event))).DerivedValues["sprk_subject"].Should().Be("Acme");
    }

    /// <summary>Two reads of the same rules may return them in any order.</summary>
    [Fact]
    public async Task RulesWithTheSameExecutionOrder_ApplyByTheirId_InWhateverOrderTheyWereRead()
    {
        var (low, high, early) = (Default("sprk_a", "low"), Default("sprk_a", "high"), Default("sprk_a", "early"));
        (low.Id, high.Id, early.Id) = (Guid.Parse("00000000-0000-0000-0000-000000000001"), Guid.Parse("00000000-0000-0000-0000-000000000002"),
            Guid.Parse("00000000-0000-0000-0000-000000000003"));
        early.ExecutionOrder = 0;
        var plans = new List<MappingPlan>();
        foreach (var read in new List<FieldMappingRuleEntity>[] { [low, high, early], [high, early, low], [early, high, low] })
        {
            var world = new FieldMappingFixture { Rules = read };
            plans.Add(world.PlanFound());

            (await world.Decide(NewUnderTheMatter(Event))).DerivedValues.Should().Contain("sprk_a", "high");
        }

        plans.Should().AllBeEquivalentTo(plans[0]).And.OnlyContain(p => p.Equals(plans[0]) && p.GetHashCode() == plans[0].GetHashCode());
        plans[1].Rules.Select(r => r.Id).Should().Equal(early.Id, low.Id, high.Id);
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
        { "the parent is a record of another table", w => w.ParentAnswer = OfAnotherTable(w) },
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

    /// <summary>The parent's own answer, with its id, said to be of another table.</summary>
    private static MappingParent OfAnotherTable(FieldMappingFixture world)
    {
        var row = new Entity("sprk_project", MatterId);
        foreach (var (column, value) in world.Parent.Attributes)
            row[column] = value;
        return MappingParent.Found(row, world.SourceColumns().Keys, world.SecureOwnerTeam, world.ParentVersion);
    }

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

    // ── A part of a target's metadata that is not stated ──────────────────────────────────────────────────────────────

    private const int TextType = CreateTimeFieldMapping.FieldTypeText;
    private const int LookupType = CreateTimeFieldMapping.FieldTypeLookup;
    private const int NumberType = CreateTimeFieldMapping.FieldTypeNumber;
    private const int ChoiceType = CreateTimeFieldMapping.FieldTypeOptionSet;

    /// <summary>One target whose whole metadata takes the value, and the metadata without one part.</summary>
    public sealed record Target(string Name, object Value, int FieldType, ColumnMetadata Whole, Func<ColumnMetadata, ColumnMetadata> Without)
    {
        public override string ToString() => Name;
    }

    public static TheoryData<Target> PartsNotStated()
    {
        static ColumnMetadata Of(string type) => RepairWorld.Typed("sprk_x", type) with { IsValidForCreate = true };
        var contact = new EntityReference("contact", PersonId);
        var choice = Of("Picklist") with { OptionValues = [3, 4] };
        var several = Of("Virtual") with { OptionValues = [3, 4] };
        return new()
        {
            new Target("the type", "A", TextType, Of("String"), c => c with { AttributeType = null }),
            new Target("a lookup's tables", contact, LookupType, Of("Lookup"), c => c with { Targets = null }),
            new Target("a lookup's tables, an empty list", contact, LookupType, Of("Lookup"), c => c with { Targets = [] }),
            new Target("a number's smallest value", 5m, NumberType, Of("Decimal"), c => c with { MinValue = null }),
            new Target("a number's largest value", 5m, NumberType, Of("Decimal"), c => c with { MaxValue = null }),
            new Target("an amount's range", new Money(5m), NumberType, Of("Money"), c => c with { MinValue = null, MaxValue = null }),
            new Target("a choice's options", new OptionSetValue(3), ChoiceType, choice, c => c with { OptionValues = null }),
            new Target("the options of a choice of several", new OptionSetValueCollection([new OptionSetValue(3)]), ChoiceType, several,
                c => c with { OptionValues = null }),
        };
    }

    private static FieldMappingFixture OntoX(object? value, int type, ColumnMetadata? metadata)
    {
        var world = WithAnAttorney();
        world.Rules.Add(Copy("sprk_from", "sprk_x", type));
        world.Parent["sprk_from"] = value;
        world.TargetOverrides["sprk_x"] = metadata;
        return world;
    }

    private static InvariantRow NewOrStored(bool isNew, params (string, object?)[] columns) => isNew
        ? NewUnderTheMatter(Event, columns)
        : StoredUnderTheMatter(Event, [("sprk_description", "d"), .. columns]);

    private static async Task IsNotTold(FieldMappingFixture world, InvariantRow row, string column)
    {
        await Refused(world, row);
        (world.Outcome!.State, world.Outcome.Column).Should().Be((FilingParentFillState.Undecided, column));
        world.Outcome.Fill.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(PartsNotStated))]
    public async Task ATargetThatWouldBeFilled_ButForAPartNotStated_RefusesTheRow(Target target)
    {
        foreach (var isNew in new[] { true, false })
        {
            var whole = await OntoX(target.Value, target.FieldType, target.Whole).Decide(NewOrStored(isNew));
            whole.DerivedValues.Should().ContainKey("sprk_x", $"premise: {whole.Reason}");

            await IsNotTold(OntoX(target.Value, target.FieldType, target.Without(target.Whole)), NewOrStored(isNew), "sprk_x");
        }
    }

    /// <summary>The flag that is needed is the one of the row's own operation.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhetherTheColumnMayBeSet_IsAskedForTheRowsOwnOperation(bool isNew)
    {
        var text = RepairWorld.Typed("sprk_x", "String") with { IsValidForCreate = true };
        var (needed, other) = isNew
            ? (text with { IsValidForCreate = null }, text with { IsValidForUpdate = null })
            : (text with { IsValidForUpdate = null }, text with { IsValidForCreate = null });

        await IsNotTold(OntoX("A", TextType, needed), NewOrStored(isNew), "sprk_x");
        (await OntoX("A", TextType, other).Decide(NewOrStored(isNew))).DerivedValues["sprk_x"].Should().Be("A");
    }

    /// <summary>A target that is left out for a reason that is known stays left out, whatever else was not stated.</summary>
    [Fact]
    public async Task ATargetLeftOutForAKnownReason_CostsItsColumnOnly_WhateverIsNotStated()
    {
        ColumnMetadata Of(string type) => RepairWorld.Typed("sprk_x", type) with { IsValidForCreate = true };
        var unstated = new ColumnMetadata("sprk_x", null, null, null, null);
        (string Because, object? Value, int Type, ColumnMetadata? Metadata, (string, object?)[] Row, string? Reason)[] cases =
        [
            ("the source supplies it", "A", TextType, unstated, [("sprk_x", "File")], null),
            ("the parent has no value", null, TextType, unstated, [], FieldMappingReason.NoValue),
            ("the table has no such column", "A", TextType, null, [], FieldMappingReason.ColumnNotWritable),
            ("a load may not set it", "A", TextType, unstated with { IsValidForCreate = false }, [], FieldMappingReason.ColumnNotWritable),
            ("a text for a yes or no", "A", TextType, Of("Boolean") with { IsValidForCreate = null }, [], FieldMappingReason.ColumnNotWritable),
            ("below the smallest value", 5m, NumberType, Of("Decimal") with { MinValue = 6m, MaxValue = null }, [], FieldMappingReason.ValueOutOfRange),
            ("a text too long", "longer", TextType, Of("String") with { MaxLength = 3, IsValidForCreate = null }, [],
                FieldMappingReason.ColumnNotWritable),
            ("a table it does not take", new EntityReference("contact", PersonId), LookupType,
                Of("Lookup") with { Targets = ["account"], IsValidForCreate = null }, [], FieldMappingReason.ColumnNotWritable),
        ];
        foreach (var (because, value, type, metadata, row, reason) in cases)
        {
            var world = OntoX(value, type, metadata);

            var decision = await world.Decide(NewOrStored(true, row));

            decision.Code.Should().BeNull($"{because}: {decision.Reason}");
            decision.DerivedValues.Should().ContainKey(Attorney).And.NotContainKey("sprk_x", because);
            world.Target("sprk_x").Reason.Should().Be(reason, because);
        }

        var owned = WithAnAttorney();
        owned.Rules.Add(Copy("sprk_clientname", "sprk_containerid"));
        owned.TargetOverrides["sprk_containerid"] = unstated with { LogicalName = "sprk_containerid" };
        (await owned.Decide(NewUnderTheMatter(Event))).Code.Should().BeNull("no rule fills it, whatever its metadata says");
    }

    /// <summary>An email's mark is left off an ordinary document whatever its column's options are; an ordinary type is a value that
    /// needs them.</summary>
    [Fact]
    public async Task AnEmailMarkWhoseOptionsAreNotStated_IsStillLeftOff_AndAnOrdinaryTypeIsNotTold()
    {
        var world = WithAnAttorney(Document);
        world.Rules.Add(Copy("sprk_mark", "sprk_documenttype", ChoiceType));
        world.TargetOverrides["sprk_documenttype"] = RepairWorld.Typed("sprk_documenttype", "Picklist") with { IsValidForCreate = true };

        world.Parent["sprk_mark"] = new OptionSetValue(EmailDocumentLinkCheck.EmailDocumentType);
        (await world.Decide(NewUnderTheMatter(Document))).Code.Should().BeNull();
        world.Target("sprk_documenttype").State.Should().Be(MappedTargetState.LeftOut);

        world.Parent["sprk_mark"] = new OptionSetValue(1);
        await IsNotTold(world, NewUnderTheMatter(Document), "sprk_documenttype");
    }

    // ── A choice's label and a lookup's name ──────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, FieldMappingRuleEntity> RulesThatWriteText() => new()
    {
        { "a copy into a text", Copy("sprk_from", "sprk_x") },
        { "a copy into a memo", Copy("sprk_from", "sprk_x", CreateTimeFieldMapping.FieldTypeMemo) },
        { "a Concat", Expression(CreateTimeFieldMapping.MappingTypeConcat, "{sprk_clientname}-{sprk_from}", "sprk_x") },
        { "a Template", Expression(CreateTimeFieldMapping.MappingTypeTemplate, "For {sprk_from}", "sprk_x") },
        { "a Template into a memo", Expression(CreateTimeFieldMapping.MappingTypeTemplate, "{sprk_from}", "sprk_x", CreateTimeFieldMapping.FieldTypeMemo) },
        { "a Template into a number", Expression(CreateTimeFieldMapping.MappingTypeTemplate, "{sprk_from}", "sprk_x", NumberType) },
    };

    [Theory]
    [MemberData(nameof(RulesThatWriteText))]
    public async Task ATextMadeOfAChoiceWithoutItsLabel_OrOfALookupWithoutItsName_RefusesTheRow(string because, FieldMappingRuleEntity rule)
    {
        FieldMappingFixture World(object value, string? label = null)
        {
            var world = WithAnAttorney();
            world.Rules.Add(rule);
            world.Parent["sprk_from"] = value;
            if (label is not null)
                world.Parent.FormattedValues["sprk_from"] = label;
            return world;
        }

        EntityReference Firm(string? name) => new("sprk_organization", FirmId) { Name = name };
        OptionSetValueCollection Several() => new([new OptionSetValue(7), new OptionSetValue(8)]);
        foreach (var isNew in new[] { true, false })
        {
            foreach (var (value, label) in new (object, string?)[]
                     {
                         (new OptionSetValue(7), null), (new OptionSetValue(7), "  "), (Several(), null), (Firm(null), null), (Firm(" "), null),
                     })
            {
                await IsNotTold(World(value, label), NewOrStored(isNew), "sprk_x");
            }

            foreach (var world in new[] { World(new OptionSetValue(7), "12"), World(Several(), "12"), World(Firm("12")) })
            {
                var decision = await world.Decide(NewOrStored(isNew));
                decision.Code.Should().BeNull($"{because}: {decision.Reason}");
                decision.DerivedValues["sprk_x"]!.ToString().Should().Contain("12", because);
            }
        }
    }

    [Fact]
    public async Task ALabelOrNameNoRuleWritesAsText_IsNotNeeded()
    {
        var world = WithAnAttorney();
        world.Parent["sprk_choice"] = new OptionSetValue(3);
        world.Parent["sprk_firm"] = Ref("sprk_organization", FirmId);
        world.Rules.AddRange([
            Copy("sprk_choice", "sprk_x", ChoiceType), Copy("sprk_firm", "sprk_y", LookupType), Copy("sprk_choice", "sprk_z"),
            Copy("sprk_firm", "sprk_containerid"), Copy("sprk_choice", "sprk_w")]);
        world.TargetOverrides["sprk_x"] = RepairWorld.Typed("sprk_x", "Picklist") with { IsValidForCreate = true, OptionValues = [3] };
        world.TargetOverrides["sprk_w"] = RepairWorld.Typed("sprk_w", "String") with { IsValidForCreate = false };

        var decision = await world.Decide(NewUnderTheMatter(Event, ("sprk_z", "File")));

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues["sprk_x"].Should().Be(new OptionSetValue(3));
        decision.DerivedValues["sprk_y"].Should().Be(Ref("sprk_organization", FirmId));
        world.Target("sprk_z").State.Should().Be(MappedTargetState.AlreadyPresent);
        world.Target("sprk_containerid").State.Should().Be(MappedTargetState.LeftOut, "no rule fills it");
        world.Target("sprk_w").Reason.Should().Be(FieldMappingReason.ColumnNotWritable, "no label makes it writable");
    }

    /// <summary>A column of the shared floor is filled by no rule, so a rule onto it needs no name either.</summary>
    [Theory]
    [InlineData("createdby")]
    [InlineData("createdon")]
    [InlineData("statecode")]
    [InlineData("owningteam")]
    [InlineData("sprk_searchindexname")]
    [InlineData("sprk_regardingrecordurl")]
    [InlineData("sprk_regardingrecordname")]
    [InlineData(RecordColumnSets.EventSourceColumn)]
    public async Task ARuleOntoAColumnNoRuleFills_NeedsNoName(string column)
    {
        var world = WithAnAttorney();
        world.Parent["sprk_firm"] = Ref("sprk_organization", FirmId);
        world.Rules.Add(Copy("sprk_firm", column));

        var decision = await world.Decide(NewUnderTheMatter(Event));

        decision.Code.Should().BeNull(decision.Reason);
        world.Target(column).State.Should().Be(MappedTargetState.LeftOut);
    }

    /// <summary>Whether the label fits is not known from the option's number.</summary>
    [Fact]
    public async Task ATextWithoutItsLabel_ThatDoesNotFitEither_IsNotTold()
    {
        var world = OntoX(new OptionSetValue(659490001), TextType, RepairWorld.Typed("sprk_x", "String", maxLength: 4) with { IsValidForCreate = true });
        await IsNotTold(world, NewUnderTheMatter(Event), "sprk_x");

        world.Parent.FormattedValues["sprk_from"] = "Open";
        (await world.Decide(NewUnderTheMatter(Event))).DerivedValues["sprk_x"].Should().Be("Open");
    }

    // ── The copies of field-secured columns ───────────────────────────────────────────────────────────────────────────

    /// <summary>The outcome names each filled column that came from a field-secured one, by rule and column, and no other.</summary>
    [Fact]
    public async Task ACopyOfAFieldSecuredColumn_IsNamedWithItsRule_WhenItWasReallyFilled()
    {
        var world = WithAnAttorney(Document);
        var filled = Copy("sprk_secret", "sprk_x");
        world.Rules.AddRange([filled, Copy("sprk_secret", "sprk_emailsubject"), Copy("sprk_secret", "sprk_y"), Copy("sprk_clientname", "sprk_z")]);
        world.Parent["sprk_secret"] = "Alpha";
        world.SourceOverrides["sprk_secret"] = RepairWorld.Typed("sprk_secret", "String") with { IsSecured = true };

        var decision = await world.Decide(NewUnderTheMatter(Document, ("sprk_y", "File")));

        decision.Code.Should().BeNull(decision.Reason);
        world.Target("sprk_emailsubject").Reason.Should().Be(LoadedMappingReason.EmailMark, "premise: the shared member filled it, the load does not");
        var copy = world.Outcome!.SecuredCopies.Should().ContainSingle().Subject;
        (copy.RuleId, copy.TargetColumn).Should().Be((filled.Id, "sprk_x"));
        copy.SourceColumns.Should().Equal("sprk_secret");
        copy.ToString().Should().NotContain("Alpha");

        world.Unreadable.Add("sprk_secret");
        await Refused(world, NewUnderTheMatter(Document));
        world.Outcome!.SecuredCopies.Should().BeEmpty();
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

    /// <summary>The batch's fallback team says nothing of the record a row is filed under, whichever way the row names it.</summary>
    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AnAnswerGivenByTheFallbackTeam_NeverCoversTheRecordTheValuesComeFrom(string table)
    {
        foreach (var reason in Enum.GetValues<OwnerFallbackReason>())
        {
            foreach (var row in new[]
                     {
                         NewUnderTheMatter(table), New(table, Pair(MatterType, MatterId)),
                         Stored(table, [("sprk_description", "d")], Pair(MatterType, MatterId)),
                     })
            {
                var world = WithAnAttorney(table);
                world.Answer = _ => OwnerAnswer.OwnedByFallback(OwnerFixture.OwnerTeam, reason);

                await Refused(world, row, OwnerCheck.UndecidedCode);
                world.Outcome!.State.Should().Be(FilingParentFillState.Undecided);
            }
        }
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

    // ── What an Update reads of the stored row ────────────────────────────────────────────────────────────────────────

    /// <summary>A Restricted parent's values go into a stored row that is Restricted, by the level it holds.</summary>
    [Theory]
    [InlineData(Event, AccessPermissionLevels.Standard)]
    [InlineData(Event, AccessPermissionLevels.Limited)]
    [InlineData(Event, AccessPermissionLevels.Restricted)]
    [InlineData(Message, AccessPermissionLevels.Standard)]
    [InlineData(Message, AccessPermissionLevels.Limited)]
    [InlineData(Message, AccessPermissionLevels.Restricted)]
    [InlineData(Document, AccessPermissionLevels.Standard)]
    [InlineData(Document, AccessPermissionLevels.Limited)]
    [InlineData(Document, AccessPermissionLevels.Restricted)]
    public async Task ARestrictedParent_FillsAStoredRow_OnlyWhenTheRowIsRestricted(string table, int level)
    {
        var world = WithAnAttorney(table);
        world.Parent["sprk_accesspermission"] = LevelOf(Restricted);
        var row = StoredUnderTheMatter(table, [("sprk_description", "d")], [("sprk_accesspermission", LevelOf(level))]);

        if (level != Restricted)
        {
            await GetsNothing(world, row, FieldMappingReason.SourceRestricted);
            return;
        }

        var decision = await world.Decide(row);
        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues["sprk_clientname"].Should().Be("Acme");
    }

    /// <summary>The level rule may refuse such a row first, so the mapping's own answer is read here.</summary>
    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ARestrictedParent_AndAStoredLevelThatWasNotRead_IsUndecided(string table)
    {
        var world = WithAnAttorney(table);
        world.Parent["sprk_accesspermission"] = LevelOf(Restricted);

        await world.Decide(StoredUnderTheMatter(table, [("sprk_description", "d")], unread: ["sprk_accesspermission"]));

        (world.Outcome!.State, world.Outcome.Column).Should().Be((FilingParentFillState.Undecided, "sprk_accesspermission"));
    }

    /// <summary>The owner rules may refuse such a row first, so the mapping's own answer is read here.</summary>
    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AStoredOwnerThatWasNotRead_IsUndecided_AndNotTheAnswersTeam(string table)
    {
        var world = WithAnAttorney(table);

        await world.Decide(StoredUnderTheMatter(table, [("sprk_description", "d")], unread: ["ownerid"]));

        (world.Outcome!.State, world.Outcome.Column).Should().Be((FilingParentFillState.Undecided, "ownerid"));
    }

    /// <summary>A world whose parent is no secure root and has an Access Permission: a communication or an event.</summary>
    private static FieldMappingFixture Under(string parent) => new()
    {
        Parent = new Entity(parent, InvoiceId)
        {
            ["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam),
            ["sprk_accesspermission"] = LevelOf(Standard),
            ["sprk_clientname"] = "Acme",
        },
        Rules = [Copy("sprk_clientname", "sprk_clientname")],
    };

    /// <summary>A parent that is no secure root but has an Access Permission is described with it too.</summary>
    [Theory]
    [InlineData(Event, "sprk_regardingcommunication", Message)]
    [InlineData(Message, "sprk_regardingevent", Event)]
    public async Task AParentThatIsNoRoot_WhoseMetadataHasNoLevel_IsUndecided(string table, string lookup, string parent)
    {
        OwnershipLookups.ByTable[table].Should().Contain((lookup, parent), "premise");
        var world = Under(parent);
        InvariantRow Row() => New(table, (lookup, Ref(parent, InvoiceId)));
        (await world.Decide(Row())).DerivedValues.Should().ContainKey("sprk_clientname", "premise");

        world.SourceOverrides["sprk_accesspermission"] = null;
        await Refused(world, Row());
        world.Outcome!.State.Should().Be(FilingParentFillState.Undecided);
    }

    /// <summary>
    /// spaarke-ip-module-r1 (owner 2026-12-25): a stored document under a right. A rule that reads a column never copied from a right costs its
    /// own target only, also when the rest of its text could not be told. From a family the rule is judged as before.
    /// </summary>
    [Theory]
    [InlineData("sprk_issecure")]
    [InlineData("sprk_accesspermission")]
    [InlineData("sprk_familyvalues")]
    public async Task ADocumentUnderARight_GetsNothingFromAColumnNeverCopiedFromIt_AndIsAccepted(string column)
    {
        var right = World("sprk_ipright", "{sprk_clientname}, {" + column + "}");
        (await right.Decide(Row("sprk_ipright"))).Code.Should().BeNull();
        right.Target("sprk_clientname").State.Should().Be(MappedTargetState.Filled);
        right.Target("sprk_x").State.Should().Be(MappedTargetState.LeftOut);

        var family = World("sprk_ipfamily", "{sprk_clientname}, {" + column + "}");
        (await family.Decide(Row("sprk_ipfamily"))).DerivedValues["sprk_x"].Should().BeOfType<string>().Which.Should().StartWith("Acme,");

        var untold = World("sprk_ipright", "{sprk_from}, {" + column + "}");
        untold.Rules.Add(Copy("sprk_from", "sprk_documentdescription")); // applied, onto a column the file gives
        (await untold.Decide(Row("sprk_ipright"))).Code.Should().BeNull();
        await Refused(World("sprk_ipfamily", "{sprk_from}, {" + column + "}"), Row("sprk_ipfamily"));

        FieldMappingFixture World(string parent, string expression)
        {
            var world = Under(parent);
            world.Parent["sprk_issecure"] = false;
            world.Parent["sprk_from"] = new OptionSetValue(7); // a choice without its label
            world.Rules.Add(Expression(CreateTimeFieldMapping.MappingTypeTemplate, expression, "sprk_x"));
            return world;
        }

        InvariantRow Row(string parent) => Stored(
            Document, [("sprk_documentdescription", "File")],
            [(RecordFilingLookups.ByTable[Document].First(l => l.Target == parent).Column, Ref(parent, InvoiceId))]);
    }

    /// <summary>An event or a message under a right is not loaded, so nothing is mapped from the right.</summary>
    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AnEventOrAMessageUnderARight_IsRefused_AndTheRightIsNoSource(string table)
    {
        var world = Under("sprk_ipright");

        var decision = await world.Decide(New(table, ("sprk_regardingipright", Ref("sprk_ipright", InvoiceId))));

        decision.Code.Should().Be(CoreAncestorStampCheck.UnsupportedRegardingTableCode);
        decision.DerivedValues.Should().BeEmpty();
    }

    /// <summary>A load that names the filing again has the stamp rule judge it anyway, so a party may be filled beside it.</summary>
    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AParty_IsFilledOnAnUpdate_WhenTheLoadNamesTheFilingAgain(string table)
    {
        var column = CoreAncestorTaxonomy.PartyRegardingColumns[table].First().Column;
        var world = WithAnAttorney(table);
        world.Rules.Add(Copy("sprk_party", column, LookupType));
        world.Parent["sprk_party"] = Ref("contact", FirmId);

        var decision = await world.Decide(StoredUnderTheMatter(table, [(MatterLookup(table), Ref(Matter, MatterId))]));

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues[column].Should().Be(Ref("contact", FirmId));
    }

    /// <summary>A stored document that names its communication is an email: a mark on it changes nothing of what it is.</summary>
    [Fact]
    public async Task AnEmailMark_IsFilledOnAStoredEmailDocument()
    {
        (string, object?)[] change = [("sprk_description", "d")];
        FieldMappingFixture WithAMark(FieldMappingFixture world)
        {
            world.Rules.Add(Copy("sprk_clientname", "sprk_emailsubject"));
            return world;
        }

        var email = await WithAMark(Under(Message)).Decide(Stored(Document, change, [("sprk_relatedcommunication", Ref(Message, InvoiceId))]));
        email.Code.Should().BeNull(email.Reason);
        email.DerivedValues.Should().Contain("sprk_emailsubject", "Acme");

        var world = WithAMark(WithAnAttorney(Document));
        var ordinary = await world.Decide(StoredUnderTheMatter(Document, change));
        ordinary.Code.Should().BeNull(ordinary.Reason);
        ordinary.DerivedValues.Should().NotContainKey("sprk_emailsubject");
        world.Target("sprk_emailsubject").Reason.Should().Be(LoadedMappingReason.EmailMark);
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
            { "an engine run's write, not a migration batch's", Same, c => new InvariantWriteContext(
                new InvariantPrincipal.EngineRun("engine", Spaarke.Dataverse.Invariants.EngineRunKind.Recalculation, Batch, Batch, null, null, null, null),
                c.CorrelationId) { LoadingIdentityId = c.LoadingIdentityId, BatchReleased = c.BatchReleased } },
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
            world.Parent["sprk_firm"] = new EntityReference("sprk_organization", FirmId) { Name = "Firm" };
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
        two.Parent["sprk_firm"] = new EntityReference("sprk_organization", FirmId) { Name = "Another" };
        parent.Should().NotBe(two.ParentFound(), "a lookup's name is part of it");
        two = World();
        parent.Should().Be(two.ParentFound());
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
