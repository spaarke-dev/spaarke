using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 7, invariant I-16, on the bulk path (data-onboarding task 015 slice 4d-3): <see cref="InheritedAccessPermissionDerivation"/>
/// and <see cref="InheritedAccessPermissionCheck"/> on the event, the communication and the document, the shared definitions they
/// read, and parity with the BFF's <c>InheritedAccessPermission.DecideDocument</c>. The cases run every registered entry.
/// </summary>
/// <remarks>Pure functions and an in-memory registry: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class InheritedAccessPermissionTests
{
    private const string Event = "sprk_event";
    private const string Communication = "sprk_communication";
    private const string Document = "sprk_document";
    private const string Thread = "sprk_communicationthread";
    private const string Level = "sprk_accesspermission";
    private const string Record = "sprk_accessinheritance";
    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;
    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;

    private const int Standard = 100000000;
    private const int Limited = 100000001;
    private const int Restricted = 100000002;

    private const string Differs = InheritedAccessPermissionCheck.DiffersCode;
    private const string Undecided = InheritedAccessPermissionCheck.UndecidedCode;

    private static readonly Guid MatterId = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid ProjectId = Guid.Parse("c0000000-0000-0000-0000-00000000000c");
    private static readonly Guid InvoiceId = Guid.Parse("abcdefab-1111-2222-3333-abcdefabcdef");
    private static readonly Guid ThreadId = Guid.Parse("d0000000-0000-0000-0000-00000000000d");
    private static readonly Guid MatterType = Guid.Parse("00000001-0007-0007-0102-030405060708");

    private static readonly InvariantWriteContext Context = RecordNumberFixture.Context;

    public static TheoryData<string> Tables() => new() { Event, Communication, Document };

    public static TheoryData<string> PairTables() => new() { Event, Communication };

    // ── The shared definitions ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheCodesNameAndOrder_AreStable()
    {
        InheritedAccessPermissionCheck.InvariantName.Should().Be("InheritedAccessPermission");
        InheritedAccessPermissionCheck.Order.Should().Be(280);
        InheritedAccessPermissionDerivation.Order.Should().Be(280).And.BeGreaterThan(CoreAncestorStampDerivation.Order);
        Differs.Should().Be("invariant.I-16.below_or_above_inherited");
        Undecided.Should().Be("invariant.I-16.undecided");
        InheritedAccessPermissionCheck.ParentNotFoundCode.Should().Be("invariant.I-16.parent_not_found");
        InheritedPermission.Fact.Name.Should().Be("InheritedPermission");
    }

    [Fact]
    public void TheEntries_AreForTheEventTheCommunicationAndTheDocument_NeverAMatterOrAProject()
    {
        var entries = RecordInvariants.Entries
            .Where(e => e.Invariant is InheritedAccessPermissionDerivation or InheritedAccessPermissionCheck)
            .Select(e => (e.TableLogicalName, e.Kind));

        entries.Should().Equal(
            (Communication, InvariantKind.Derivation), (Communication, InvariantKind.Check),
            (Document, InvariantKind.Derivation), (Document, InvariantKind.Check),
            (Event, InvariantKind.Derivation), (Event, InvariantKind.Check));
        foreach (var table in new[] { "sprk_matter", "sprk_project", "contact", "sprk_todo" })
        {
            FluentActions.Invoking(() => new InheritedAccessPermissionDerivation(table)).Should().Throw<ArgumentException>();
            FluentActions.Invoking(() => new InheritedAccessPermissionCheck(table)).Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void TheDeclaredColumns_AreTheLevel_AndTheRecordOnlyWhereTheBffKeepsOne()
    {
        new InheritedAccessPermissionDerivation(Event).DerivesServerOwnedColumns.Should().BeEquivalentTo([Level]);
        foreach (var table in InheritedAccessPermission.RecordTables)
            new InheritedAccessPermissionDerivation(table).DerivesServerOwnedColumns.Should().BeEquivalentTo([Level, Record]);
    }

    [Fact]
    public void TheFilingLookups_AreTheBffs()
    {
        RecordFilingLookups.ByTable.Keys.Should().BeEquivalentTo(Tables().Select(t => (string)t[0]));
        foreach (var (table, lookups) in RecordFilingLookups.ByTable)
            lookups.ToDictionary(l => l.Column, l => l.Target).Should().BeEquivalentTo(ParentLineage.ChildFiling[table], table);
        RecordFilingLookups.ByTable[Document].Select(l => l.Column).Should()
            .Contain(["sprk_matter", "sprk_parentdocument", "sprk_relatedcommunication"]).And.NotContain("sprk_currentversionid");
    }

    [Fact]
    public void EveryStampAnIntermediateGives_IsOneOfItsOwnFilingParents()
    {
        // The judgment skips a filled core lookup when its intermediate's answer was loaded. That is sound only while the walk up
        // from the intermediate reaches the same core record.
        var checkedAny = 0;
        foreach (var table in RecordColumnSets.R1CoreAncestorColumns.Keys)
            foreach (var (_, intermediate) in CoreAncestorTaxonomy.StampSourceColumns[table])
                foreach (var (column, root) in CoreAncestorResolver.IntermediateRootColumns[intermediate])
                {
                    if (!SecureChildLineage.IsRoot(root))
                        continue;
                    ParentLineage.ChildFiling[intermediate].Should().Contain(column, root, intermediate);
                    ParentLineage.ChildFiling.Should().NotContainKey(root, "a core record is always a top");
                    checkedAny++;
                }

        checkedAny.Should().BeGreaterThan(5);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(Standard, 0)]
    [InlineData(Limited, 1)]
    [InlineData(Restricted, 2)]
    [InlineData(0, -1)]
    [InlineData(100000003, -1)]
    public void TheRanking_IsOneDefinition(int? value, int rank)
    {
        AccessPermissionLevels.RankOf(value).Should().Be(rank);
        SecureRootInheritance.RankOf(value).Should().Be(rank);
        if (rank >= 0)
            AccessPermissionLevels.LevelOf(rank).Should().Be(value ?? Standard).And.Be(SecureRootInheritance.PermissionOf(rank));
    }

    [Fact]
    public void AnUnknownLevelAtAnyTop_IsUndetermined_NeverStandard()
    {
        InheritedPermission.FromTops([Restricted, 7]).Should().Be(InheritedPermission.Undetermined);
        InheritedPermission.FromTops([7]).State.Should().Be(InheritedPermissionState.Undetermined);
        InheritedPermission.FromTops([]).Should().Be(InheritedPermission.Undetermined, "a walk that reached no top told nothing");
        InheritedPermission.FromTops([null]).Level.Should().Be(Standard);
        InheritedPermission.FromTops([Standard, Limited, null]).Level.Should().Be(Limited);
        default(InheritedPermission).State.Should().Be(InheritedPermissionState.Undetermined);
        FluentActions.Invoking(() => InheritedPermission.NoParent.Level).Should().Throw<InvalidOperationException>();
        InheritedPermission.NoParent.ToString().Should().Be("NoParent");
    }

    // ── The access record's text ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheRecordsText_IsUnchangedByTheMove()
    {
        // Literal texts as the BFF stored them before the shape moved.
        const string plain = """{"v":1,"parents":["sprk_matter:a0000000-0000-0000-0000-00000000000a"],"floorSecure":false,"floorPermission":100000002,"ownSecure":false,"ownPermission":null}""";
        AccessInheritanceText.PlainInherited([("SPRK_Matter", MatterId)], Restricted).Should().Be(plain);
        AccessInheritance.Parse(plain).Value!.Serialize().Should().Be(plain);
        AccessInheritance.OwnNarrowing(Limited).Serialize().Should().Be(
            """{"v":1,"parents":[],"floorSecure":false,"floorPermission":100000000,"ownSecure":false,"ownPermission":100000001}""");
        AccessInheritance.OwnNarrowingUntilEmailIdentified(Restricted).Serialize().Should().Be(
            """{"v":1,"parents":[],"floorSecure":false,"floorPermission":100000000,"ownSecure":false,"ownPermission":100000002,"ownProvisional":true}""");
        AccessInheritance.OwnNarrowingUntilReturn(Restricted).Serialize().Should().Be(
            """{"v":1,"parents":[],"floorSecure":false,"floorPermission":100000000,"ownSecure":false,"ownPermission":100000002,"ownUntilReturn":true}""");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"v":2,"parents":[],"floorPermission":100000000}""")]
    [InlineData("""{"v":1,"floorPermission":100000000}""")]
    [InlineData("""{"v":1,"parents":[],"floorPermission":7}""")]
    [InlineData("""{"v":1,"parents":[],"floorPermission":100000000,"ownPermission":7}""")]
    [InlineData("""{"v":1,"parents":[],"floorPermission":100000000,"ownPermission":100000002,"ownProvisional":"yes"}""")]
    [InlineData("""{"v":1,"parents":[],"floorPermission":100000000,"ownPermission":100000001,"ownUntilReturn":true}""")]
    public void ATextThatIsNotARecord_IsUnreadable_InBoth(string text)
    {
        AccessInheritanceText.Parse(text).Should().Be(((AccessInheritanceFacts?)null, true));
        AccessInheritance.Parse(text).Should().Be(((AccessInheritance?)null, true));
        AccessInheritanceText.Parse(" ").Unreadable.Should().BeFalse("an empty column is no record yet");
    }

    [Fact]
    public void APlainRecord_NeedsAParentAndAKnownLevel()
    {
        FluentActions.Invoking(() => AccessInheritanceText.PlainInherited([], Standard)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => AccessInheritanceText.PlainInherited([("sprk_matter", MatterId)], 7)).Should().Throw<ArgumentException>();
    }

    // ── Create ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Event, Standard)]
    [InlineData(Event, Restricted)]
    [InlineData(Communication, Limited)]
    [InlineData(Communication, Restricted)]
    [InlineData(Document, Standard)]
    [InlineData(Document, Restricted)]
    public async Task AFiledRow_TakesItsParentsLevel_AndTheBffWouldChangeNothing(string table, int level)
    {
        var world = new World().Gives("sprk_matter", MatterId, level);
        var row = Create(table, (Matter(table), Ref("sprk_matter", MatterId)));

        var decision = await world.Decide(table, row);

        decision.Code.Should().BeNull();
        decision.DerivedValues[Level].Should().Be(new OptionSetValue(level));
        AssertTheBffChangesNothing(table, decision, [("sprk_matter", MatterId)], level);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task TheMostRestrictiveOfEveryParent_Wins_AProjectBesideTheMatterIncluded(string table)
    {
        foreach (var (matter, project, expected) in new[]
                 {
                     (Standard, Restricted, Restricted), (Restricted, Standard, Restricted), (Limited, Standard, Limited),
                     (Standard, Standard, Standard),
                 })
        {
            var world = new World().Gives("sprk_matter", MatterId, matter).Gives("sprk_project", ProjectId, project);
            var row = Create(table, (Matter(table), Ref("sprk_matter", MatterId)), (Project(table), Ref("sprk_project", ProjectId)));

            var decision = await world.Decide(table, row);

            decision.Code.Should().BeNull();
            decision.DerivedValues[Level].Should().Be(new OptionSetValue(expected));
            AssertTheBffChangesNothing(table, decision, [("sprk_matter", MatterId), ("sprk_project", ProjectId)], expected);
        }
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task APairNamingAMatter_WithItsLookupEmpty_InheritsThatMattersLevel(string table)
    {
        var world = new World().GivesPair(MatterType, MatterId, Restricted);
        InvariantRow Paired() => Create(table, (IdColumn, MatterId.ToString("D")), (TypeColumn, Type()));

        var decision = await world.Decide(table, Paired());

        decision.Code.Should().BeNull();
        decision.DerivedValues["sprk_regardingmatter"].Should().Be(Ref("sprk_matter", MatterId));
        decision.DerivedValues[Level].Should().Be(new OptionSetValue(Restricted));
        AssertTheBffChangesNothing(table, decision, [("sprk_matter", MatterId)], Restricted);
        (await new World().Decide(table, Paired())).Code.Should().Be(InheritedAccessPermissionCheck.ParentNotFoundCode);
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task ALookupFilledFromAnIntermediate_IsCoveredByTheIntermediatesAnswer(string table)
    {
        var world = new World().Gives("sprk_invoice", InvoiceId, Restricted);
        world.Rows[new("sprk_invoice", InvoiceId)] = new(
            CoreAncestorRowKind.Derived, [new CoreAncestorStamp("sprk_matter", "sprk_regardingmatter", MatterId)]);
        var row = Create(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId)));

        var decision = await world.Decide(table, row);

        decision.Code.Should().BeNull();
        decision.DerivedValues["sprk_regardingmatter"].Should().Be(Ref("sprk_matter", MatterId));
        decision.DerivedValues[Level].Should().Be(new OptionSetValue(Restricted));
        AssertTheBffChangesNothing(table, decision, [("sprk_invoice", InvoiceId), ("sprk_matter", MatterId)], Restricted);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ARowFiledUnderNothing_GetsNoLevelAndNoRecord(string table)
    {
        var decision = await new World().Decide(table, Create(table, ("sprk_description", "d")));

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().NotContainKeys(Level, Record);
    }

    [Fact]
    public async Task AThreadWithNoRegardingRecord_FilesNothing_ButStaysAParentBesideAnother()
    {
        var thread = ("sprk_communicationthread", (object?)Ref(Thread, ThreadId));
        var world = new World().Files(Thread, ThreadId, InheritedPermission.NoParent).Gives("sprk_matter", MatterId, Limited);

        var alone = await world.DecideRowSeven(Communication, Create(Communication, thread));
        var beside = await world.DecideRowSeven(
            Communication, Create(Communication, thread, ("sprk_regardingmatter", Ref("sprk_matter", MatterId))));

        alone.Code.Should().BeNull();
        alone.DerivedValues.Should().BeEmpty();
        beside.DerivedValues[Level].Should().Be(new OptionSetValue(Limited));
        AssertTheBffChangesNothing(Communication, beside, [("sprk_matter", MatterId), (Thread, ThreadId)], Limited);
    }

    [Fact]
    public async Task NoParent_FromAnythingButAThread_IsUndecided()
    {
        var world = new World().Files("sprk_matter", MatterId, InheritedPermission.NoParent);

        (await world.Decide(Event, Create(Event, ("sprk_regardingmatter", Ref("sprk_matter", MatterId))))).Code.Should().Be(Undecided);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task WhatCannotBeTold_IsRefused(string table)
    {
        var matter = (Matter(table), (object?)Ref("sprk_matter", MatterId));
        var restricted = new World().Gives("sprk_matter", MatterId, Restricted).Files("sprk_project", ProjectId, InheritedPermission.Undetermined);

        await Refused(table, Create(table, matter), new World(), InheritedAccessPermissionCheck.ParentNotFoundCode, Matter(table));
        await Refused(table, Create(table, matter, (Project(table), Ref("sprk_project", ProjectId))), restricted, Undecided, Project(table));

        var noLoader = await new World { LoadsInherited = false }.Gives("sprk_matter", MatterId, Standard).DecideRowSeven(table, Create(table, matter));
        noLoader.Code.Should().Be(Undecided);
        noLoader.Column.Should().Be(Matter(table));

        var byKey = new EntityReference("sprk_matter", "sprk_matternumber", "M-1");
        (await new World().DecideRowSeven(table, Create(table, (Matter(table), byKey)))).Code.Should().Be(Undecided);
        (await new World().DecideRowSeven(table, Create(table, (Matter(table), "a matter")))).Code.Should().Be(Undecided);
    }

    [Theory]
    [InlineData(Event, "sprk_matter", true)]
    [InlineData(Communication, "sprk_matter", true)]
    [InlineData(Event, "sprk_matter", false)]
    [InlineData(Communication, "sprk_matter", false)]
    [InlineData(Event, "sprk_project", true)]
    public async Task AFilledLookupNoAnswerCovers_IsUndecided(string table, string stampType, bool anotherRecord)
    {
        // A derivation other than the stamp fills the matter. The invoice's own rows were loaded, but it names another matter, a
        // project with the same id, or the same matter without being derived.
        var world = new World().Gives("sprk_invoice", InvoiceId, Standard);
        world.Rows[new("sprk_invoice", InvoiceId)] = new(
            anotherRecord ? CoreAncestorRowKind.Derived : CoreAncestorRowKind.ConflictingRoot,
            [new CoreAncestorStamp(stampType, "sprk_regardingmatter", anotherRecord && stampType == "sprk_matter" ? ProjectId : MatterId)]);
        var registry = new RecordInvariantRegistry(
            World.RowSevenEntries().Concat(
            [
                new InvariantEntry(table, 1, new Fills("sprk_regardingmatter", Ref("sprk_matter", MatterId))),
                new InvariantEntry(table, 1, new AsksForTheInvoice()),
            ]),
            world.Loaders);

        var decision = (await registry.EvaluateAsync(
            table, [Create(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId)))], Context)).Single();

        decision.Code.Should().Be(Undecided);
        decision.Column.Should().Be("sprk_regardingmatter");
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ASourceLevelOrRecord_IsRefused_EvenWhenItIsTheInheritedOne(string table)
    {
        var world = new World().Gives("sprk_matter", MatterId, Limited);
        foreach (var level in new[] { Standard, Limited, Restricted })
        {
            var decision = await world.Decide(
                table, Create(table, (Matter(table), Ref("sprk_matter", MatterId)), (Level, new OptionSetValue(level))));
            decision.IsAccepted.Should().BeFalse();
            decision.Column.Should().Be(Level);
            decision.Code.Should().Be(table == Event ? ColumnSupplyCheck.NotFromSourceCode : AppOnlyColumnRule.Codes.Narrowing);
        }

        // The row's own check holds without the supply check.
        foreach (var level in new[] { Standard, Restricted })
        {
            (await world.DecideRowSeven(
                    table, Create(table, (Matter(table), Ref("sprk_matter", MatterId)), (Level, new OptionSetValue(level)))))
                .Code.Should().Be(Differs);
        }

        if (table != Event)
        {
            (await world.DecideRowSeven(table, Create(table, (Matter(table), Ref("sprk_matter", MatterId)),
                (Record, AccessInheritance.OwnNarrowing(Restricted).Serialize())))).Code.Should().Be(Differs);
        }
    }

    [Fact]
    public void TheCheckAlone_RefusesARowTheDerivationDidNotFill()
    {
        var check = new InheritedAccessPermissionCheck(Event);
        var row = Create(Event, ("sprk_regardingmatter", Ref("sprk_matter", MatterId)));
        var refs = new World().Gives("sprk_matter", MatterId, Standard).Snapshot(check.FactsNeeded(row, Context));

        check.Check(row, Context, refs).Code.Should().Be(Undecided);
    }

    // ── Update ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AnUpdateThatMovesNoFiling_IsNotJudged(string table)
    {
        var row = Update(table, [("sprk_description", "d")], [(Matter(table), Ref("sprk_matter", MatterId)), (Level, new OptionSetValue(Standard))],
            StoredColumns.Of());
        var world = new World();

        (await world.DecideRowSeven(table, row)).Should().Match<InvariantRowDecision>(d => d.IsAccepted && d.DerivedValues.Count == 0);
        world.Asked.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AReFiledRow_BelowItsNewParents_IsRefused_AndOneAtOrAboveThemIsLeftForTheJob(string table)
    {
        var world = new World().Gives("sprk_matter", MatterId, Limited);
        (string, object?)[] payload = [(Matter(table), Ref("sprk_matter", MatterId))];

        InvariantRow Moved(params (string, object?)[] stored) => Update(table, payload, stored);
        foreach (var level in new[] { Limited, Restricted })
        {
            // The access record is not needed, so it need not be readable.
            var kept = await world.DecideRowSeven(
                table, Update(table, payload, [(Level, new OptionSetValue(level))], ReadAllBut(table, Record)));
            kept.Code.Should().BeNull();
            kept.DerivedValues.Should().BeEmpty("a load never writes the level or the record of a stored row");
        }

        // Standard is the column's default, so this is an ordinary row created under nothing; an empty one ranks the same.
        foreach (var row in new[] { Moved((Level, new OptionSetValue(Standard))), Moved() })
        {
            var below = await world.DecideRowSeven(table, row);
            below.Code.Should().Be(Differs);
            below.Column.Should().Be(Level);
            below.Reason.Should().Contain("File the record in Spaarke").And.Contain("do not change the level by hand");
            below.DerivedValues.Should().BeEmpty();
        }

        (await world.DecideRowSeven(table, Moved((Level, new OptionSetValue(7))))).Code.Should().Be(Undecided);
        (await world.DecideRowSeven(table, Update(table, payload, [], ReadAllBut(table, Level)))).Code.Should().Be(Undecided);

        var standard = new World().Gives("sprk_matter", MatterId, Standard);
        foreach (var row in new[] { Moved((Level, new OptionSetValue(Standard))), Moved() })
            (await standard.DecideRowSeven(table, row)).Should().Match<InvariantRowDecision>(d => d.IsAccepted && d.DerivedValues.Count == 0);
    }

    [Theory]
    [InlineData(Communication)]
    [InlineData(Document)]
    public async Task AStoredRowsOwnNarrowing_BesideAnEmptyLevel_IsNeverReplacedByTheInheritedOne(string table)
    {
        var world = new World().Gives("sprk_matter", MatterId, Standard);

        (await world.DecideRowSeven(table, Update(table, [(Matter(table), Ref("sprk_matter", MatterId))],
                [(Record, AccessInheritance.OwnNarrowing(Restricted).Serialize())])))
            .DerivedValues.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AnUpdate_StillCountsTheStoredParents(string table)
    {
        var world = new World().Gives("sprk_matter", MatterId, Standard).Gives("sprk_project", ProjectId, Restricted);
        (string, object?)[] payload = [(Matter(table), Ref("sprk_matter", MatterId))];

        (string, object?) limited = (Level, new OptionSetValue(Limited));
        (await world.DecideRowSeven(table, Update(table, payload, [limited]))).Code.Should().BeNull();
        (await world.DecideRowSeven(table, Update(table, payload, [limited, (Project(table), Ref("sprk_project", ProjectId))])))
            .Code.Should().Be(Differs, "the stored project gives Restricted");
        var unread = await world.DecideRowSeven(table, Update(table, payload, [], ReadAllBut(table, Project(table))));
        unread.Code.Should().Be(Undecided);
        unread.Column.Should().Be(Project(table));
    }

    [Fact]
    public async Task AnUpdateOfAParty_ThatFillsTheMatterFromTheStoredPair_IsJudged()
    {
        // The stamp derivation reads the party lookups too, so supplying one can move the filing.
        var world = new World().GivesPair(MatterType, MatterId, Restricted);
        var row = Update(Event, [("sprk_regardingcontact", Ref("contact", ProjectId))],
            [(IdColumn, MatterId.ToString("D")), (TypeColumn, Type()), (Level, new OptionSetValue(Limited))]);

        (await world.Decide(Event, row)).Code.Should().Be(Differs, "the filled matter gives Restricted");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The BFF's document decision over the loaded row writes neither the value nor the record (the tables that keep one).</summary>
    private static void AssertTheBffChangesNothing(
        string table, InvariantRowDecision decision, (string Table, Guid Id)[] parents, int inherited)
    {
        if (!InheritedAccessPermission.RecordsOwnNarrowing(table))
        {
            decision.DerivedValues.Should().NotContainKey(Record);
            return;
        }

        var record = (string)decision.DerivedValues[Record]!;
        var bff = InheritedAccessPermission.DecideDocument(
            ((OptionSetValue)decision.DerivedValues[Level]!).Value, record, parents, inherited);
        bff.Undetermined.Should().BeNull();
        bff.WriteValue.Should().BeFalse();
        bff.Record.Should().BeNull("the record the load wrote is current");
        AccessInheritance.Parse(record).Value.Should().Match<AccessInheritance>(r =>
            r.OwnPermission == null && !r.OwnProvisional && !r.OwnUntilReturn && !r.FloorSecure && !r.OwnSecure);
    }

    private static async Task Refused(string table, InvariantRow row, World world, string code, string column)
    {
        var decision = await world.Decide(table, row);
        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(code);
        decision.Column.Should().Be(column);
        decision.Reason.Should().NotContainAny(MatterId.ToString("D"), ProjectId.ToString("D"), "Restricted");
    }

    private static string Matter(string table) => table == Document ? "sprk_matter" : "sprk_regardingmatter";

    private static string Project(string table) => table == Document ? "sprk_project" : "sprk_regardingproject";

    private static EntityReference Ref(string table, Guid id) => new(table, id);

    private static EntityReference Type() => new("sprk_recordtype_ref", MatterType);

    private static StoredColumns ReadAllBut(string table, string column) => StoredColumns.Of(
        [.. RecordFilingLookups.ByTable[table].Select(l => l.Column).Concat([Level, Record, IdColumn, TypeColumn]).Where(c => c != column)]);

    private static Entity Row(string table, (string Column, object? Value)[] values)
    {
        var row = new Entity(table);
        foreach (var (column, value) in values)
            row[column] = value;
        return row;
    }

    private static InvariantRow Create(string table, params (string, object?)[] values) =>
        new(Row(table, values), InvariantOperation.Create);

    private static InvariantRow Update(
        string table, (string, object?)[] payload, (string, object?)[] stored, StoredColumns? read = null)
    {
        var held = Row(table, stored);
        held.Id = Guid.Parse("90000000-0000-0000-0000-000000000009");
        return new(Row(table, payload), InvariantOperation.Update(held, read ?? StoredColumns.All));
    }

    private sealed class Fills(string column, object value) : IRowDerivation
    {
        public string Name => CoreAncestorStampCheck.InvariantName;

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.Propose(new Dictionary<string, object?> { [column] = value });
    }

    private sealed class AsksForTheInvoice : IRowCheck
    {
        public string Name => "asks";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
            [CoreAncestorStampCheck.IntermediateRow.For(CoreAncestorStampCheck.IntermediateKey("sprk_invoice", InvoiceId))];

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => CheckResult.Accept;
    }

    private sealed class World
    {
        private readonly Dictionary<InheritedPermissionKey, InheritedPermission> _given = [];

        public List<InheritedPermissionKey> Asked { get; } = [];

        public bool LoadsInherited { get; init; } = true;

        public Dictionary<IntermediateRowKey, CoreAncestorRowDerivation> Rows { get; } = new(IntermediateRowKey.Comparer);

        public World Gives(string table, Guid id, int level) => Files(table, id, InheritedPermission.FromTops([level]));

        public World Files(string table, Guid id, InheritedPermission given)
        {
            _given[InheritedPermissionKey.OfRecord(table, id)] = given;
            return this;
        }

        public World GivesPair(Guid type, Guid id, int level)
        {
            _given[InheritedPermissionKey.OfPair(type, id)] = InheritedPermission.FromTops([level]);
            return this;
        }

        public IReferenceFactLoader[] Loaders =>
        [
            RecordNumberFixture.NoNumberTaken,
            new Loader<Guid, string>(RegardingRecordUrlCheck.RecordTypeTable, new Dictionary<Guid, string> { [MatterType] = "sprk_matter" }),
            new Loader<IntermediateRowKey, CoreAncestorRowDerivation>(CoreAncestorStampCheck.IntermediateRow, Rows),
            .. LoadsInherited
                ? new IReferenceFactLoader[] { new Loader<InheritedPermissionKey, InheritedPermission>(InheritedPermission.Fact, _given, Asked) }
                : [],
        ];

        public static IEnumerable<InvariantEntry> RowSevenEntries() => RecordInvariants.Entries
            .Where(e => e.Invariant is InheritedAccessPermissionDerivation or InheritedAccessPermissionCheck);

        /// <summary>Through every registered entry, as the writer hands a row in.</summary>
        public async Task<InvariantRowDecision> Decide(string table, InvariantRow row)
        {
            var handed = RecordNumberFixture.WithLegacyNumber(
                row with { SuppliedColumns = row.Row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase) });
            if (row.Operation.Kind == InvariantOperationKind.Create)
                handed = RecordNumberFixture.WithOwnerBind(handed);
            return (await new RecordInvariantRegistry(RecordInvariants.Entries, Loaders).EvaluateAsync(table, [handed], Context)).Single();
        }

        public async Task<InvariantRowDecision> DecideRowSeven(string table, InvariantRow row) =>
            (await new RecordInvariantRegistry(RowSevenEntries(), Loaders).EvaluateAsync(table, [row], Context)).Single();

        public IReferenceSnapshot Snapshot(IEnumerable<ReferenceFactRequest> requests) => new ReferenceSnapshot.Builder()
            .AddLoaded(InheritedPermission.Fact, requests.Select(r => (InheritedPermissionKey)r.Key), _given)
            .Build();

        private sealed class Loader<TKey, TValue>(
            ReferenceFactKind<TKey, TValue> kind, IReadOnlyDictionary<TKey, TValue> found, List<TKey>? asked = null)
            : ReferenceFactLoader<TKey, TValue>
            where TKey : notnull
        {
            public override ReferenceFactKind<TKey, TValue> Kind => kind;

            protected override Task<IReadOnlyDictionary<TKey, TValue>> LoadAsync(
                IReadOnlyCollection<TKey> keys, InvariantWriteContext context, CancellationToken ct)
            {
                asked?.AddRange(keys);
                return Task.FromResult(found);
            }
        }
    }
}
