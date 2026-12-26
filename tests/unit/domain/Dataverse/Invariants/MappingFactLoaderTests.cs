using System.Collections.Frozen;
using System.Text.Json;
using FluentAssertions;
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
/// The loaders of the field-mapping facts (data-onboarding task 015 slice 4d-4): what counts as an answer, what is kept for the load, which
/// columns of a parent are read and which are proven readable. Where it matters, a case is judged by what the whole registry then does with
/// the row.
/// </summary>
/// <remarks>The Dataverse side is <see cref="MappingWorld"/>: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class MappingFactLoaderTests
{
    private const string ClientName = "sprk_clientname";

    // ── The plan ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheActiveRulesOfTheOneActiveProfile_FillTheRow()
    {
        var world = new MappingWorld();
        world.Rows[MappingWorld.Profiles].Add(MappingWorld.Profile(Guid.NewGuid(), state: 1));
        var inactive = Copy(ClientName, "sprk_inactive");
        inactive.IsActive = false;
        world.MoreRules.Add(MappingWorld.RuleRow(inactive));

        var decision = await world.Facts.Decide(NewUnderTheMatter(Event));

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues[Attorney].Should().Be(Ref("contact", PersonId));
        decision.DerivedValues[ClientName].Should().Be("Acme");
        decision.DerivedValues.Should().NotContainKey("sprk_inactive");
        (await world.Plan()).Rules.Should().HaveCount(2);
    }

    /// <summary>A load names no purpose, so a profile for one neither fills its rows nor makes the general profile one of several.</summary>
    [Fact]
    public async Task AProfileForAPurpose_BesideTheGeneralOne_IsNotRead()
    {
        var world = new MappingWorld();
        var before = await world.Plan();
        world = new MappingWorld();
        world.Rows[MappingWorld.Profiles].Insert(0, MappingWorld.Profile(Guid.NewGuid(), purpose: "divisional"));

        var plan = await world.Plan();

        (plan.State, plan.Rules.Length).Should().Be((MappingPlanState.Found, before.Rules.Length));
        (await world.Facts.Decide(NewUnderTheMatter(Event))).DerivedValues[ClientName].Should().Be("Acme");
    }

    public static TheoryData<string, Action<MappingWorld>, MappingPlanState> Plans()
    {
        var data = new TheoryData<string, Action<MappingWorld>, MappingPlanState>();
        void Case(string because, MappingPlanState state, Action<MappingWorld> change) => data.Add(because, change, state);

        Case("no profile", MappingPlanState.NoProfile, w => w.Rows[MappingWorld.Profiles].Clear());
        Case("an inactive profile only", MappingPlanState.NoProfile, w => w.Rows[MappingWorld.Profiles] = [MappingWorld.Profile(MappingWorld.ProfileId, 1)]);
        Case("a profile for a purpose only", MappingPlanState.NoProfile, w => w.Rows[MappingWorld.Profiles] = [MappingWorld.Profile(MappingWorld.ProfileId, purpose: "pct-national-entry")]);
        Case("a source's table without a record type", MappingPlanState.NoProfile, w => w.Rows[MappingWorld.Types].RemoveAt(0));
        Case("no record type for the table that is loaded", MappingPlanState.Undetermined, w => w.Rows[MappingWorld.Types].RemoveAt(2));
        Case("no record type for either table", MappingPlanState.Undetermined, w => w.Rows[MappingWorld.Types].RemoveAll(t => t.Id != InvoiceType));
        Case("no record type at all", MappingPlanState.Undetermined, w => w.Rows[MappingWorld.Types].Clear());
        Case("a profile without any rule", MappingPlanState.Undetermined, w => w.HidesRules = true);
        Case("two active profiles", MappingPlanState.SeveralProfiles, w => w.Rows[MappingWorld.Profiles].Add(MappingWorld.Profile(Guid.NewGuid())));
        Case("a further page of profiles", MappingPlanState.Undetermined, w => w.FurtherPage.Add(MappingWorld.Profiles));
        Case("a further page, although no profile came", MappingPlanState.Undetermined, w =>
        {
            w.Rows[MappingWorld.Profiles].Clear();
            w.FurtherPage.Add(MappingWorld.Profiles);
        });
        Case("the profiles could not be read", MappingPlanState.Undetermined, w => w.Faults.Add(MappingWorld.Profiles));
        Case("a further page of rules", MappingPlanState.Undetermined, w => w.FurtherPage.Add(MappingWorld.RuleRows));
        Case("the rules could not be read", MappingPlanState.Undetermined, w => w.Faults.Add(MappingWorld.RuleRows));
        Case("a rule without its id", MappingPlanState.Undetermined, w => w.Facts.Rules[0].Id = Guid.Empty);
        Case("a further page of record types", MappingPlanState.Undetermined, w => w.FurtherPage.Add(MappingWorld.Types));
        Case("the record types could not be read", MappingPlanState.Undetermined, w => w.Faults.Add(MappingWorld.Types));
        Case("two record types for the source's table", MappingPlanState.Undetermined, w => w.Rows[MappingWorld.Types].Add(MappingWorld.Type(Guid.NewGuid(), Matter)));
        Case("two record types for the row's table", MappingPlanState.Undetermined, w => w.Rows[MappingWorld.Types].Add(MappingWorld.Type(Guid.NewGuid(), Event)));
        Case("no record type for the table, and one that names none", MappingPlanState.Undetermined, w =>
        {
            w.Rows[MappingWorld.Types].RemoveAt(0);
            w.Rows[MappingWorld.Types].Add(MappingWorld.Type(Guid.NewGuid(), null));
        });
        Case("the source's columns could not be read", MappingPlanState.Undetermined, w => w.MetadataFaults.Add(Matter));
        Case("the row's columns could not be read", MappingPlanState.Undetermined, w => w.MetadataFaults.Add(Event));
        Case("the source's columns are none", MappingPlanState.Undetermined, w => w.NoMetadata.Add(Matter));
        Case("the row's columns are none", MappingPlanState.Undetermined, w => w.NoMetadata.Add(Event));
        return data;
    }

    /// <summary>No profile is an answer and the row is written; every other state refuses it.</summary>
    [Theory]
    [MemberData(nameof(Plans))]
    public async Task WhatThePlanIs_AndWhatTheRowThenGets(string because, Action<MappingWorld> change, MappingPlanState state)
    {
        var world = new MappingWorld();
        change(world);

        (await world.Plan()).State.Should().Be(state, because);
        var decision = await world.Facts.Decide(NewUnderTheMatter(Event));

        decision.DerivedValues.Should().NotContainKeys(Attorney, ClientName);
        if (state == MappingPlanState.NoProfile)
        {
            decision.Code.Should().BeNull(because);
            world.Facts.Outcome!.Reason.Should().Be(LoadedMappingReason.NoRules);
        }
        else
        {
            decision.Code.Should().Be(Check.UndecidedCode, because);
        }

        world.ReadsOf(Matter).Should().Be(0, "no rule needs the parent");
    }

    /// <summary>The rules are read whatever their flag, so a profile whose rules are all inactive is told from one whose rules did not come
    /// back: it maps nothing, which is an answer and is kept.</summary>
    [Fact]
    public async Task AProfileWithInactiveRulesOnly_MapsNothing_AndTheRowIsWritten()
    {
        var world = new MappingWorld();
        world.Facts.Rules.ForEach(rule => rule.IsActive = false);

        var plan = await world.Plan();
        var decision = await world.Facts.Decide(NewUnderTheMatter(Event));

        (plan.State, plan.Rules.Length).Should().Be((MappingPlanState.Found, 0));
        decision.Code.Should().BeNull(decision.Reason);
        world.Facts.Outcome!.Reason.Should().Be(LoadedMappingReason.NoRules);
        (world.ReadsOf(MappingWorld.RuleRows), world.ReadsOf(Matter), world.MetadataReads.Count).Should().Be((1, 0, 0));
        world.Reads.Single(q => q.EntityName == MappingWorld.RuleRows).Criteria.Conditions.Select(c => c.AttributeName).Should().Equal(MappingWorld.Profiles);
    }

    /// <summary>An inactive rule that does not say so is one that was not read whole, as an active one is.</summary>
    [Fact]
    public async Task ARuleWithoutItsActiveFlag_LeavesThePlanUndetermined()
    {
        var world = new MappingWorld();
        var row = MappingWorld.RuleRow(Copy(ClientName, "sprk_x"));
        row.Id = Guid.NewGuid();
        row.Attributes.Remove("sprk_isactive");
        world.MoreRules.Add(row);

        (await world.Plan()).State.Should().Be(MappingPlanState.Undetermined);
    }

    [Fact]
    public async Task ARecordTypeTheCatalogDoesNotHold_NamesNoPlan()
    {
        var world = new MappingWorld();

        (await world.Plan(MappingPlanKey.OfRecordType(Event, Guid.NewGuid()))).State.Should().Be(MappingPlanState.Undetermined);
        (await world.Plan(MappingPlanKey.OfRecordType(Event, MatterType))).Should().Be(await world.Plan());
    }

    /// <summary>An answer is not asked for again, and stands for the load; what could not be told is asked again by the next chunk.</summary>
    [Theory]
    [MemberData(nameof(Plans))]
    public async Task OnlyAnAnswer_IsKeptForTheLoad(string because, Action<MappingWorld> change, MappingPlanState state)
    {
        var world = new MappingWorld();
        change(world);
        (await world.Plan()).State.Should().Be(state, "premise");
        var reads = world.Reads.Count;
        world.Heal();

        var next = await world.Plan();

        next.State.Should().Be(state == MappingPlanState.Undetermined ? MappingPlanState.Found : state, because);
        (world.Reads.Count > reads).Should().Be(state == MappingPlanState.Undetermined, because);
    }

    [Theory]
    [InlineData(MappingWorld.Types)]
    [InlineData(MappingWorld.Profiles)]
    [InlineData(MappingWorld.RuleRows)]
    public async Task AReadThatFailed_IsAskedAgainByTheNextChunk_AndItsAnswerIsThenKept(string table)
    {
        var world = new MappingWorld();
        world.Faults.Add(table);
        (await world.Facts.Decide(NewUnderTheMatter(Event))).Code.Should().Be(Check.UndecidedCode);
        world.Faults.Clear();

        (await world.Facts.Decide(NewUnderTheMatter(Event))).DerivedValues.Should().ContainKey(Attorney);

        var reads = world.ReadsOf(table);
        (await world.Facts.Decide(NewUnderTheMatter(Event))).DerivedValues.Should().ContainKey(Attorney);
        world.ReadsOf(table).Should().Be(reads);
    }

    [Fact]
    public void ARuleThatDoesNotStateItIsActive_IsNotDropped()
    {
        var row = MappingWorld.RuleRow(Copy("sprk_a", "sprk_b"));
        MappingPlanSource.RuleOf(row).IsActive.Should().BeTrue("premise");
        row["sprk_isactive"] = false;
        MappingPlanSource.RuleOf(row).IsActive.Should().BeFalse("it says so");
        row.Attributes.Remove("sprk_isactive");

        var act = () => MappingPlanSource.RuleOf(row);

        act.Should().Throw<InvalidOperationException>();
    }

    /// <summary>The rule is what the profile reader makes of the same row, column by column, whether a column holds a value or not.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARule_IsReadAsTheProfileReaderReadsIt(bool whole)
    {
        var (id, profile) = (Guid.NewGuid(), Guid.NewGuid());
        var row = new Entity(MappingWorld.RuleRows, id) { ["sprk_isactive"] = true };
        var json = new Dictionary<string, object?> { ["sprk_fieldmappingruleid"] = id, ["sprk_isactive"] = true };
        void Both(string column, object sdk, object web) => (row[column], json[column]) = (sdk, web);
        if (whole)
        {
            Both("sprk_name", "n", "n");
            Both("sprk_sourcefield", " sprk_a ", " sprk_a ");
            Both("sprk_targetfield", " sprk_b ", " sprk_b ");
            Both("sprk_defaultvalue", "d", "d");
            Both("sprk_expression", "{sprk_a}", "{sprk_a}");
            Both("sprk_sourcefieldtype", new OptionSetValue(4), 4);
            Both("sprk_targetfieldtype", new OptionSetValue(100000007), 100000007);
            Both("sprk_mapping_type", new OptionSetValue(2), 2);
            Both("sprk_compatibilitymode", new OptionSetValue(1), 1);
            Both("sprk_syncmode", new OptionSetValue(1), 1);
            Both("sprk_isrequired", true, true);
            Both("sprk_iscascadingsource", true, true);
            Both("sprk_executionorder", 9, 9);
            row["sprk_fieldmappingprofile"] = new EntityReference("sprk_fieldmappingprofile", profile);
            json["_sprk_fieldmappingprofile_value"] = profile;
            row.Attributes.Keys.Append("sprk_fieldmappingruleid").Should().BeEquivalentTo(FieldMappingColumns.RuleColumns, "each column is asked for");
        }

        var read = DataverseWebApiService.MapToFieldMappingRuleEntity(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(json))!);

        MappingPlanSource.RuleOf(row).Should().BeEquivalentTo(read);
    }

    [Fact]
    public async Task TheConferringList_PassesAsGiven_AndIsAskedForUntilItIsReceived()
    {
        var world = new MappingWorld { Conferring = null };
        var stored = StoredUnderTheMatter(Event, [("sprk_description", "d")]);

        (await world.Plan()).ConferringColumns.Should().BeNull();
        (await world.Facts.Decide(NewUnderTheMatter(Event))).Code.Should().BeNull("a new row does not need it");
        (await world.Facts.Decide(stored)).Code.Should().Be(Check.UndecidedCode);
        world.ConferringFault = true;
        (await world.Plan()).ConferringColumns.Should().BeNull("a fault is no list");

        world.ConferringFault = false;
        world.Conferring = new HashSet<string> { ClientName };
        (await world.Facts.Decide(stored)).Code.Should().BeNull();
        world.Facts.Target(ClientName).Reason.Should().Be(LoadedMappingReason.AssignedOnUpdate);

        var asks = world.ConferringAsks;
        (await world.Plan()).ConferringColumns.Should().BeEquivalentTo([ClientName]);
        world.ConferringAsks.Should().Be(asks, "a received list is kept");
        world.ReadsOf(MappingWorld.RuleRows).Should().Be(1, "the rest of the plan was an answer all along");
        world.Conferring = new HashSet<string>();
        (await new MappingWorld().Plan()).ConferringColumns.Should().BeEmpty("an empty list is one");
    }

    [Fact]
    public async Task ChunksThatAskAtTheSameTime_ReadAPlanOnce()
    {
        var world = new MappingWorld { Before = _ => Task.Delay(5) };

        var plans = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => world.Plan())));

        plans.Should().OnlyContain(p => p.State == MappingPlanState.Found);
        (world.ReadsOf(MappingWorld.Types), world.ReadsOf(MappingWorld.Profiles), world.ReadsOf(MappingWorld.RuleRows)).Should().Be((1, 1, 1));
    }

    [Fact]
    public async Task TheTableOfARecordType_ComesFromTheSameCatalog()
    {
        var world = new MappingWorld();
        var (unknown, unnamed) = (Guid.NewGuid(), Guid.NewGuid());
        world.Rows[MappingWorld.Types].Add(MappingWorld.Type(unnamed, " "));

        var tables = await world.Load(RegardingRecordUrlCheck.RecordTypeTable, [MatterType, unknown, unnamed]);

        tables(MatterType).Value.Should().Be(Matter);
        tables(unknown).State.Should().Be(FactState.Absent);
        tables(unnamed).State.Should().Be(FactState.Absent);
        await world.Plan();
        world.ReadsOf(MappingWorld.Types).Should().Be(1);
    }

    [Theory]
    [InlineData("a further page")]
    [InlineData("no record type at all")]
    public async Task ACatalogThatWasNotRead_NeverReadsAsATypeThatNamesNothing(string because)
    {
        var world = new MappingWorld();
        if (because == "a further page")
            world.FurtherPage.Add(MappingWorld.Types);
        else
            world.Rows[MappingWorld.Types].Clear();

        var act = () => world.Load(RegardingRecordUrlCheck.RecordTypeTable, [MatterType]);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ── The parent ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheParent_IsReadForWhatTheRulesCopy_AndForWhatDecidesWhetherTheyMay()
    {
        var world = new MappingWorld();
        world.Facts.Rules.Add(Copy("sprk_vendororg", "sprk_firmname"));
        world.Facts.Rules.Add(Copy("sprk_gone", "sprk_x"));
        world.Facts.SourceOverrides["sprk_gone"] = null;
        world.Facts.SourceOverrides["versionnumber"] = RepairWorld.Typed("versionnumber", "BigInt");

        (await world.Facts.Decide(NewUnderTheMatter(Event))).Code.Should().BeNull();

        world.Reads.Single(q => q.EntityName == Matter).ColumnSet.Columns.Should().BeEquivalentTo(
            [Attorney, ClientName, "ownerid", "sprk_issecure", "sprk_accesspermission", "versionnumber"]);
    }

    [Fact]
    public async Task ATableWithoutASecureFlagOrALevel_IsNotAskedForThem()
    {
        var facts = new FieldMappingFixture
        {
            Rules = [Copy(ClientName, ClientName)],
            Parent = new Entity("sprk_invoice", InvoiceId) { ["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam), [ClientName] = "Acme" },
        };
        facts.SourceOverrides["sprk_issecure"] = null;
        facts.SourceOverrides["sprk_accesspermission"] = null;
        var world = new MappingWorld(facts);
        world.Rows["sprk_invoice"] = [facts.Parent];
        world.Rows[MappingWorld.Profiles][0]["sprk_sourcerecordtype"] = Ref(MappingWorld.Types, InvoiceType);

        var parent = (await world.Parent(MappingParentKey.OfRecord(Event, "sprk_invoice", InvoiceId))).Value!;

        parent.State.Should().Be(MappingParentState.Found);
        parent.IsReadable("sprk_accesspermission").Should().BeFalse();
        world.Reads.Single(q => q.EntityName == "sprk_invoice").ColumnSet.Columns.Should().BeEquivalentTo([ClientName, "ownerid"]);
    }

    [Theory]
    [InlineData("ownerid")]
    [InlineData("sprk_issecure")]
    public async Task AColumnTheMetadataDoesNotHave_IsNotAskedFor_AndNeverReadable(string column)
    {
        var world = new MappingWorld();
        world.Facts.SourceOverrides[column] = null;

        var parent = (await world.Parent()).Value!;

        (parent.State, parent.IsReadable(column)).Should().Be((MappingParentState.Found, false));
        world.Reads.Single(q => q.EntityName == Matter).ColumnSet.Columns.Should().NotContain(column);
        (await world.Facts.Decide(NewUnderTheMatter(Event))).Code.Should().Be(Check.UndecidedCode);
    }

    public static TheoryData<string, FieldMappingRuleEntity> RulesThatFillNothing() => new()
    {
        { "the load itself sets the column", Copy("sprk_hidden", "sprk_importbatch") },
        { "Spaarke sets the column", Copy("sprk_hidden", "sprk_containerid") },
        { "the column decides what the row is filed under", Copy("sprk_hidden", "sprk_regardingproject", CreateTimeFieldMapping.FieldTypeLookup) },
        { "no create and no update may set the column", Copy("sprk_hidden", "sprk_fixed") },
        { "the table has no such column", Copy("sprk_hidden", "sprk_none") },
        { "an expression onto a lookup", Expression(CreateTimeFieldMapping.MappingTypeTemplate, "{sprk_hidden}", "sprk_x", CreateTimeFieldMapping.FieldTypeLookup) },
    };

    /// <summary>What only such a rule reads is not asked for, so whether it can be read does not matter. A rule that can fill its column on
    /// some row is the control.</summary>
    [Theory]
    [MemberData(nameof(RulesThatFillNothing))]
    public async Task AColumnOnlyARuleThatFillsNothingReads_IsNotAskedFor(string because, FieldMappingRuleEntity rule)
    {
        MappingWorld World(FieldMappingRuleEntity added)
        {
            var world = new MappingWorld();
            world.Facts.Rules.Add(added);
            world.Facts.SourceOverrides["sprk_hidden"] = RepairWorld.Typed("sprk_hidden", "String") with { IsSecured = true };
            world.Facts.TargetOverrides["sprk_fixed"] = RepairWorld.Typed("sprk_fixed", "String") with { IsValidForCreate = false, IsValidForUpdate = false };
            world.Facts.TargetOverrides["sprk_none"] = null;
            return world;
        }

        var world = World(rule);
        var decision = await world.Facts.Decide(NewUnderTheMatter(Event));

        decision.Code.Should().BeNull($"{because}: {decision.Reason}");
        decision.DerivedValues.Should().ContainKey(Attorney);
        world.Facts.Target(rule.TargetField).State.Should().Be(MappedTargetState.LeftOut);
        world.Reads.Single(q => q.EntityName == Matter).ColumnSet.Columns.Should().NotContain("sprk_hidden");
        world.ReadsOf("systemuser").Should().Be(0, "no field-secured column is asked for");

        var control = World(Copy("sprk_hidden", "sprk_x"));
        (await control.Facts.Decide(NewUnderTheMatter(Event))).Code.Should().Be(Check.UndecidedCode);
        control.Reads.Single(q => q.EntityName == Matter).ColumnSet.Columns.Should().Contain("sprk_hidden");
    }

    [Fact]
    public async Task AColumnThatCannotBeWritten_KeepsItsReason()
    {
        var world = new MappingWorld();
        world.Facts.Rules.Add(Copy(ClientName, "sprk_none"));
        world.Facts.TargetOverrides["sprk_none"] = null;

        await world.Facts.Decide(NewUnderTheMatter(Event));

        world.Facts.Target("sprk_none").Reason.Should().Be(FieldMappingReason.ColumnNotWritable);
    }

    public static TheoryData<string?, string?, bool> Proofs() => new()
    {
        { "own", null, true },
        { "team", null, true },
        { "administrator", null, true },
        { null, null, false },
        { "own", "systemuser", false },
        { "own", "fieldpermission", false },
        { "administrator", "role", false },
        { "own", "role", true },
    };

    /// <summary>An absent field-secured value is an empty one only when the column is proven readable: by a profile of the identity, by one of
    /// a team, or by the System Administrator role, which is asked last. A proof that failed proves nothing, and takes nothing from the other
    /// columns.</summary>
    [Theory]
    [MemberData(nameof(Proofs))]
    public async Task AFieldSecuredColumn_IsReadable_OnlyWhenProven(string? grant, string? fault, bool proven)
    {
        var world = new MappingWorld { Grant = grant };
        world.Facts.SourceOverrides[Attorney] = RepairWorld.Typed(Attorney, "Lookup") with { IsSecured = true };
        world.Facts.Parent[Attorney] = null;
        if (fault is not null)
            world.Faults.Add(fault);

        var parent = (await world.Parent()).Value!;

        parent.IsReadable(Attorney).Should().Be(proven);
        foreach (var open in new[] { ClientName, "ownerid", "sprk_issecure", "sprk_accesspermission" })
            parent.IsReadable(open).Should().BeTrue(open);
        world.ReadsOf("role").Should().Be(grant is "own" or "team" ? 0 : 1);
        var decision = await world.Facts.Decide(NewUnderTheMatter(Event));
        decision.Code.Should().Be(proven ? null : Check.UndecidedCode);
        if (proven)
            decision.DerivedValues.Should().ContainKey(ClientName).And.NotContainKey(Attorney);
    }

    [Fact]
    public async Task AFieldSecuredColumnThatWasReallyCopied_IsNamed()
    {
        var world = new MappingWorld { Grant = "team" };
        world.Facts.SourceOverrides[Attorney] = RepairWorld.Typed(Attorney, "Lookup") with { IsSecured = true };

        (await world.Facts.Decide(NewUnderTheMatter(Event))).DerivedValues.Should().ContainKey(Attorney);

        world.Facts.Outcome!.SecuredCopies.Single().SourceColumns.Should().Equal(Attorney);
    }

    [Theory]
    [InlineData(Attorney, 0)]
    [InlineData("sprk_issecure", 1)]
    public async Task AColumnThatDoesNotSayWhetherItIsFieldSecured_IsNotProven(string column, int parentReads)
    {
        var world = new MappingWorld { Grant = "administrator" };
        world.Facts.SourceOverrides[column] = RepairWorld.Typed(column, "String") with { IsSecured = null };

        (await world.Parent()).Value!.IsReadable(column).Should().BeFalse();
        world.ReadsOf(Matter).Should().Be(parentReads, "a rule's own column that says nothing settles it before the read");
        world.ReadsOf("systemuser").Should().Be(0, "no proof makes it stated");
        (await world.Facts.Decide(NewUnderTheMatter(Event))).Code.Should().Be(Check.UndecidedCode);
    }

    [Fact]
    public async Task ARecordThatDoesNotExist_GetsNoEntry_AndRefusesItsRows()
    {
        var world = new MappingWorld();
        world.Rows[Matter].Clear();

        (await world.Parent()).State.Should().Be(FactState.Absent);
        (await world.Facts.Decide(NewUnderTheMatter(Event))).Code.Should().Be(Check.UndecidedCode);
    }

    public static TheoryData<string, Action<MappingWorld>> ParentsThatCouldNotBeTold() => new()
    {
        { "a further page", w => w.FurtherPage.Add(Matter) },
        { "a further page, although no record came", w => { w.FurtherPage.Add(Matter); w.Rows[Matter].Clear(); } },
        { "the read failed", w => w.Faults.Add(Matter) },
        { "the row has no version", w => w.Facts.Parent.RowVersion = null },
        { "the plan was not read", w => w.Faults.Add(MappingWorld.RuleRows) },
        { "no profile", w => w.Rows[MappingWorld.Profiles].Clear() },
        { "a profile without any rule", w => w.HidesRules = true },
        { "only inactive rules", w => w.Facts.Rules.ForEach(rule => rule.IsActive = false) },
    };

    /// <summary>Such an entry says "could not be told", never that the record does not exist. Without rules the row is settled before it is
    /// looked at.</summary>
    [Theory]
    [MemberData(nameof(ParentsThatCouldNotBeTold))]
    public async Task AParentThatCouldNotBeTold_OrIsNotNeeded_IsUndetermined(string because, Action<MappingWorld> change)
    {
        var world = new MappingWorld();
        change(world);

        var parent = await world.Parent();

        parent.State.Should().Be(FactState.Present, because);
        parent.Value!.State.Should().Be(MappingParentState.Undetermined, because);
        var hasRules = because is not ("no profile" or "only inactive rules");
        if (because is "the plan was not read" or "a profile without any rule" || !hasRules)
            world.ReadsOf(Matter).Should().Be(0, because);
        var decision = await world.Facts.Decide(NewUnderTheMatter(Event));
        decision.Code.Should().Be(hasRules ? Check.UndecidedCode : null, because);
        if (!hasRules)
            world.Facts.Outcome!.Reason.Should().Be(LoadedMappingReason.NoRules);
    }

    [Fact]
    public async Task TheVersionColumn_StandsInForTheRowsVersion()
    {
        var world = new MappingWorld();
        world.Facts.Parent.RowVersion = null;
        world.Facts.Parent["versionnumber"] = long.Parse(OwnerFixture.ParentVersion, System.Globalization.CultureInfo.InvariantCulture);

        (await world.Parent()).Value!.RowVersion.Should().Be(OwnerFixture.ParentVersion);
    }

    [Fact]
    public async Task AFailedReadOfOneTable_TakesNothingFromAnother()
    {
        var world = new MappingWorld();
        var profile = MappingWorld.Profile(Guid.NewGuid());
        profile["sprk_sourcerecordtype"] = Ref(MappingWorld.Types, InvoiceType);
        world.Rows[MappingWorld.Profiles].Add(profile);
        var rule = MappingWorld.RuleRow(Copy(ClientName, ClientName));
        rule[MappingWorld.Profiles] = Ref(MappingWorld.Profiles, profile.Id);
        world.MoreRules.Add(rule);
        world.Rows["sprk_invoice"] = [new Entity("sprk_invoice", InvoiceId) { RowVersion = "1", [ClientName] = "Billed" }];
        world.Faults.Add(Matter);
        var (matter, invoice) = (MappingParentKey.OfRecord(Event, Matter, MatterId), MappingParentKey.OfPair(Event, InvoiceType, InvoiceId));

        var parents = await world.Load(MappingParent.Fact, [matter, invoice]);

        parents(matter).Value!.State.Should().Be(MappingParentState.Undetermined);
        parents(invoice).Value!.State.Should().Be(MappingParentState.Found);
    }

    [Fact]
    public async Task ARecordNamedByAPairAndByALookup_IsReadOnce()
    {
        var world = new MappingWorld();
        var (pair, lookup) = (MappingParentKey.OfPair(Event, MatterType, MatterId), MappingParentKey.OfRecord(Event, Matter, MatterId));

        var parents = await world.Load(MappingParent.Fact, [pair, lookup]);

        parents(pair).Value.Should().Be(parents(lookup).Value).And.Match<MappingParent>(p => p.State == MappingParentState.Found);
        world.ReadsOf(Matter).Should().Be(1);
        world.Reads.Single(q => q.EntityName == Matter).Criteria.Conditions.Single().Values.Should().Equal(MatterId);
    }

    [Fact]
    public async Task ARowFiledByItsPair_IsMappedFromTheRecordItNames()
    {
        var world = new MappingWorld();

        var decision = await world.Facts.Decide(New(Event,
            (RecordColumnSets.RegardingPairTypeColumn, Ref(MappingWorld.Types, MatterType)),
            (RecordColumnSets.RegardingPairIdColumn, MatterId.ToString("D"))));

        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues[ClientName].Should().Be("Acme");
    }

    [Fact]
    public async Task TheSecureOwnerTeam_IsAlwaysSupplied_AndAFaultSaysItCouldNotBeTold()
    {
        var world = new MappingWorld();
        (await world.Parent()).Value!.SecureOwnerTeam.Should().Be(new SecureOwnerTeamAnswer(SecureOwnerTeamState.Known, SecureTeam));

        world.TeamFault = true;

        (await world.Parent()).Value!.SecureOwnerTeam!.Value.State.Should().Be(SecureOwnerTeamState.Ambiguous);
        (await world.Facts.Decide(NewUnderTheMatter(Event))).Code.Should().Be(Check.UndecidedCode, "a team owns the parent");
    }

    [Fact]
    public async Task ALabelAndAName_ComeWithTheParent()
    {
        var world = new MappingWorld();
        world.Facts.Rules.AddRange([Copy("sprk_choice", "sprk_x"), Copy("sprk_firm", "sprk_y")]);
        world.Facts.Parent["sprk_choice"] = new OptionSetValue(7);
        world.Facts.Parent.FormattedValues["sprk_choice"] = "Seven";
        world.Facts.Parent["sprk_firm"] = new EntityReference("sprk_organization", FirmId) { Name = "The firm" };

        var decision = await world.Facts.Decide(NewUnderTheMatter(Event));

        decision.DerivedValues["sprk_x"].Should().Be("Seven");
        decision.DerivedValues["sprk_y"].Should().Be("The firm");
    }

    // ── Cancellation ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(MappingWorld.Types)]
    [InlineData(MappingWorld.Profiles)]
    [InlineData(MappingWorld.RuleRows)]
    [InlineData(Matter)]
    [InlineData("fieldpermission")]
    public async Task AStoppedCall_IsNeverAnAnswer_ButATimeoutIsAFault(string table)
    {
        async Task<FactLookup<MappingParent>> Ask(bool stops)
        {
            using var stop = new CancellationTokenSource();
            var world = new MappingWorld { Grant = "own" };
            world.Facts.SourceOverrides[Attorney] = RepairWorld.Typed(Attorney, "Lookup") with { IsSecured = true };
            world.Before = query =>
            {
                if (query.EntityName != table)
                    return Task.CompletedTask;
                if (stops)
                    stop.Cancel();
                throw new TaskCanceledException("Test.");
            };
            var key = MappingParentKey.OfRecord(Event, Matter, MatterId);
            return (await world.Load(MappingParent.Fact, [key], stop.Token))(key);
        }

        await FluentActions.Awaiting(() => Ask(stops: true)).Should().ThrowAsync<OperationCanceledException>();
        (await Ask(stops: false)).Value!.IsReadable(Attorney).Should().BeFalse();
    }

    // ── Cost ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AThousandRowsUnderTenParents_InTwoChunks_ReadThePlanOnce_AndTheParentsOncePerChunk()
    {
        var world = new MappingWorld { Grant = "own" };
        world.Facts.SourceOverrides[Attorney] = RepairWorld.Typed(Attorney, "Lookup") with { IsSecured = true };
        var parents = Enumerable.Range(1, 10).Select(n =>
        {
            var parent = new Entity(Matter, new Guid(n, 0, 0, new byte[8])) { RowVersion = OwnerFixture.ParentVersion };
            foreach (var (column, value) in world.Facts.Parent.Attributes)
                parent[column] = value;
            parent[ClientName] = "Client " + n;
            return parent;
        }).ToList();
        world.Rows[Matter] = parents;
        var registry = world.Facts.Registry(Event);

        for (var chunk = 0; chunk < 2; chunk++)
        {
            var rows = Enumerable.Range(0, 500).Select(i =>
            {
                var row = New(Event, (MatterLookup(Event), Ref(Matter, parents[i % 10].Id)), ("sprk_eventnumber", $"LEGACY-{chunk}-{i}"));
                return RecordNumberFixture.WithOwnerBind(row with { SuppliedColumns = row.Row.Attributes.Keys.ToFrozenSet() });
            }).ToList();

            var decisions = await registry.EvaluateAsync(Event, rows, world.Facts.Context);

            decisions.Select((d, i) => (d.Code, Name: d.DerivedValues.GetValueOrDefault(ClientName)))
                .Should().Equal(rows.Select((_, i) => ((string?)null, (object?)("Client " + ((i % 10) + 1)))));
        }

        world.Reads.GroupBy(q => q.EntityName).ToDictionary(g => g.Key, g => g.Count()).Should().BeEquivalentTo(new Dictionary<string, int>
        {
            [MappingWorld.Types] = 1,
            [MappingWorld.Profiles] = 1,
            [MappingWorld.RuleRows] = 1,
            [Matter] = 2,
            ["systemuser"] = 2,
            ["fieldpermission"] = 2,
        });
        world.MetadataReads.Should().BeEquivalentTo([Matter, Event]);
        world.Reads.Where(q => q.EntityName == Matter).Should().OnlyContain(q => q.Criteria.Conditions.Single().Values.Count == 10);
    }
}
