using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The owner and Secure rules of the bulk path (contract rows 5, 6, 15 and NEW-5; data-onboarding task 015 slice 4e), through every
/// entry of <see cref="RecordInvariants.Entries"/>, as the writer hands a row in. A direct call is used only where an earlier rule
/// answers for the same row.
/// </summary>
/// <remarks>Pure functions and an in-memory registry: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class OwnerRulesTests
{
    private const string Contact = "contact";
    private const string MatterTable = "sprk_matter";
    private const string ProjectTable = "sprk_project";
    private const string Event = "sprk_event";
    private const string Communication = "sprk_communication";
    private const string Document = "sprk_document";
    private const string ServiceRequest = "sprk_servicerequest";
    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;
    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;
    private const string Owner = "ownerid";
    private const string SecureFlag = "sprk_issecure";
    private const string Thread = "sprk_communicationthread";

    private static readonly Guid MatterId = Guid.Parse("a1000000-0000-0000-0000-00000000000a");
    private static readonly Guid ProjectId = Guid.Parse("a2000000-0000-0000-0000-00000000000a");
    private static readonly Guid RequestId = Guid.Parse("a3000000-0000-0000-0000-00000000000a");
    private static readonly Guid InvoiceId = Guid.Parse("a4000000-0000-0000-0000-00000000000a");
    private static readonly Guid PartyId = Guid.Parse("a5000000-0000-0000-0000-00000000000a");
    private static readonly Guid OtherId = Guid.Parse("a6000000-0000-0000-0000-00000000000a");
    private static readonly Guid OtherTeam = Guid.Parse("b1000000-0000-0000-0000-00000000000b");

    private static readonly Dictionary<Guid, string> Types = new()
    {
        [Guid.Parse("c1000000-0000-0000-0000-00000000000c")] = MatterTable,
        [Guid.Parse("c2000000-0000-0000-0000-00000000000c")] = Contact,
    };

    public static TheoryData<string> AllTables() => new(RecordColumnSets.R1TableColumnPolicies.Keys.Order(StringComparer.Ordinal));

    public static TheoryData<string> PairTables() => new() { Event, Communication };

    public static TheoryData<string> RootTables() => new() { MatterTable, ProjectTable };

    public static TheoryData<string> FiledTables() => new() { Event, Communication, Document };

    public static TheoryData<string, string, string> Lookups()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (table, lookups) in OwnershipLookups.ByTable.OrderBy(t => t.Key, StringComparer.Ordinal))
            foreach (var (column, target) in lookups)
                data.Add(table, column, target);
        return data;
    }

    // ── 205: a parent is named by its id alone ────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Lookups))]
    public async Task ALookupThatDecidesTheOwner_IsAReferenceByIdAlone(string table, string column, string target)
    {
        var both = new EntityReference(target, OtherId);
        both.KeyAttributes["sprk_name"] = "k";
        foreach (var value in new object[] { new EntityReference(target, "sprk_name", "k"), both, new EntityReference(target, Guid.Empty), "text" })
        {
            foreach (var row in new[] { New(table, (column, value)), Update(table, [(column, value)]), Update(table, [("sprk_description", "d")], [(column, value)]) })
            {
                var world = new World();
                var direct = new ParentByIdCheck(table).Check(row, OwnerFixture.Context, ReferenceSnapshot.Empty);
                (direct.Code, direct.Column).Should().Be((ParentByIdCheck.NotByIdCode, column));
                world.Questions(table, row).Should().BeEmpty("no owner is asked for a row that does not say what it is filed under");

                // The document's email and version rules answer first for their own two lookups.
                if (table == Document && column is "sprk_parentdocument" or "sprk_relatedcommunication")
                    continue;
                var decision = await world.Decide(table, row);
                (decision.Code, decision.Column).Should().Be((ParentByIdCheck.NotByIdCode, column));
                decision.Reason.Should().Contain("by id alone").And.Contain("Correct it");
            }
        }

        new ParentByIdCheck(table).Check(New(table, (column, new EntityReference(target, OtherId))), OwnerFixture.Context, ReferenceSnapshot.Empty)
            .IsAccepted.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(Lookups))]
    public async Task AStoredLookupThatWasNotRead_IsUndecided_WhateverTheLoadWrites(string table, string column, string target)
    {
        var decision = await new World().Decide(table, Update(table, [("sprk_description", "d")], unread: [column]));

        target.Should().NotBeEmpty();
        (decision.Code, decision.Column).Should().Be((OwnerCheck.UndecidedCode, column));
    }

    [Fact]
    public async Task ADocumentUnderAServiceRequest_IsAskedAboutById_AndRefusedByKey()
    {
        var world = new World();

        (await world.Decide(Document, New(Document, ("sprk_relatedservicerequest", Ref(ServiceRequest, RequestId))))).Code.Should().BeNull();
        world.Answers.Asked.Should().Equal(
            new OwnerQuestion(Document, [new OwnerQuestionParent("sprk_relatedservicerequest", ServiceRequest, RequestId)]));

        var byKey = await new World().Decide(
            Document, New(Document, ("sprk_relatedservicerequest", new EntityReference(ServiceRequest, "sprk_name", "k"))));
        byKey.Code.Should().Be("invariant.I-6.parent_not_by_id");
    }

    [Theory]
    [MemberData(nameof(Lookups))]
    public async Task ALookupThatDecidesTheOwner_NamesARecordOfItsOwnTable(string table, string column, string target)
    {
        foreach (var value in new[] { Ref("account", OtherId), Ref(" ", OtherId), new EntityReference { Id = OtherId } })
        {
            foreach (var row in new[] { New(table, (column, value)), Update(table, [(column, value)]), Update(table, [("sprk_description", "d")], [(column, value)]) })
            {
                var world = new World();
                var direct = new ParentByIdCheck(table).Check(row, OwnerFixture.Context, ReferenceSnapshot.Empty);
                (direct.Code, direct.Column).Should().Be(("invariant.I-6.parent_not_by_id", column));
                direct.Reason.Should().Contain($"must name a record of '{target}'");
                world.Questions(table, row).Should().BeEmpty();

                // The document's email and version rules answer first for their own two lookups.
                if (table == Document && column is "sprk_parentdocument" or "sprk_relatedcommunication")
                    continue;
                var decision = await world.Decide(table, row);
                (decision.Code, decision.Column).Should().Be((ParentByIdCheck.NotByIdCode, column));
            }
        }

        var inAnotherCase = (column, (object?)Ref(target.ToUpperInvariant(), OtherId));
        foreach (var row in new[] { New(table, inAnotherCase), Update(table, [inAnotherCase]) })
            new ParentByIdCheck(table).Check(row, OwnerFixture.Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
    }

    // ── 276: a project is loaded unfiled, once it is known not to be Secure ───────────────────────────────────────────

    /// <summary>A project whose merged row names the matter: a new one, a stored one the load files, and one filed already.</summary>
    private static InvariantRow[] ProjectsWithAPair(params (string, object?)[] stored)
    {
        var pair = Pair(MatterTable, MatterId);
        InvariantRow[] updates = [Update(ProjectTable, pair, stored), Update(ProjectTable, [("sprk_description", "d")], [.. pair, .. stored])];
        return stored.Length > 0 ? updates : [New(ProjectTable, pair), .. updates];
    }

    [Fact]
    public async Task AnOrdinaryProjectNamingARecord_WaitsForTheRefilePass()
    {
        (string, object?)[] pair = Pair(MatterTable, MatterId);
        var type = Types.Single(t => t.Value == MatterTable).Key;
        foreach (var listed in new (string, Guid)[][] { [], [(MatterTable, MatterId)] })
        {
            foreach (var row in ProjectsWithAPair())
            {
                var world = new World { Answer = _ => OwnerAnswer.Owned(OwnerFixture.OwnerTeam, listed) };
                var decision = await world.Decide(ProjectTable, row);

                decision.Code.Should().Be("invariant.I-2.project_refile");
                decision.Reason.Should().Contain("without the regarding pair").And.Contain("re-file pass");
                world.Answers.Asked.Should().Equal(new OwnerQuestion(ProjectTable, [], type, MatterId, OwnerFixture.Creator));
            }
        }

        // Half a pair in the payload is refused as one, whatever is stored.
        (await new World().Decide(ProjectTable, Update(ProjectTable, [pair[0]], [pair[1]]))).Code.Should().Be("invariant.NEW-7.type_only_pair");
        (await new World().Decide(ProjectTable, New(ProjectTable))).Code.Should().BeNull();
        (await new World().Decide(ProjectTable, Update(ProjectTable, [("sprk_description", "d")]))).Code.Should().BeNull();
    }

    [Fact]
    public async Task AProjectNamingASecureRecord_IsSecure()
    {
        foreach (var listed in new (string, Guid)[][] { [], [(MatterTable, MatterId)] })
        {
            foreach (var row in ProjectsWithAPair())
                ShouldBeSecure(await new World { Answer = _ => OwnerAnswer.Secure(listed) }.Decide(ProjectTable, row));
        }
    }

    [Theory]
    [InlineData("onboarding.owner_answers.unavailable", OwnerCheck.UndecidedCode, "load the row again when it can be told", "Correct")]
    [InlineData("record_owner_no_source", OwnerCheck.RefusedCode, "Correct what that code names", "when it can be told")]
    public async Task ARefusedAnswer_AsksForACorrection_AndOneThatCouldNotBeReadDoesNot(string answered, string code, string says, string never)
    {
        OwnerAnswer Answer(OwnerQuestion _)
        {
            var id = Guid.NewGuid();
            return OwnerAnswersContract.Read(
                new OwnerAnswersResponse("loading", [new OwnerAnswerItem(id, "refused", null, answered, [])]), [id], OwnerAnswerUse.Write)[id];
        }

        foreach (var row in ProjectsWithAPair())
        {
            var decision = await new World { Answer = Answer }.Decide(ProjectTable, row);

            decision.Code.Should().Be(code);
            decision.Reason.Should().Contain(says).And.NotContain(never);
        }
    }

    [Fact]
    public async Task AProjectNamingARecord_WhoseOwnerIsUndecidedOrRefused_KeepsThatAnswer()
    {
        foreach (var row in ProjectsWithAPair())
        {
            foreach (var (world, code) in new (World, string)[]
                     {
                         (new World { LoadsAnswers = false }, "invariant.I-6.owner_undecided"),
                         (new World { AnswersAreAbsent = true }, "invariant.I-6.owner_undecided"),
                         (new World { Answer = _ => OwnerAnswer.Undecided }, "invariant.I-6.owner_undecided"),
                         (new World { Answer = _ => OwnerAnswer.Refused("sdap.x", []) }, "invariant.I-6.owner_refused"),
                     })
            {
                var decision = await world.Decide(ProjectTable, row);
                decision.Code.Should().Be(code);
                decision.Reason.Should().NotContain("regarding pair").And.NotContain("re-file");
                if (code == OwnerCheck.RefusedCode)
                    decision.Reason.Should().Contain("sdap.x");
            }
        }
    }

    [Fact]
    public async Task ASecureFlagOnAProjectNamingARecord_IsSecure_WhateverTheAnswer()
    {
        foreach (var world in new[] { new World(), new World { LoadsAnswers = false } })
        {
            foreach (var row in ProjectsWithAPair((SecureFlag, true)))
            {
                var decision = await world.Decide(ProjectTable, row);
                ShouldBeSecure(decision);
                decision.Column.Should().Be(SecureFlag);
            }

            // Through the registry row 2 answers first: no source names the flag.
            (string, object?)[] flagged = [.. Pair(MatterTable, MatterId), (SecureFlag, true)];
            foreach (var row in new[] { New(ProjectTable, flagged), Update(ProjectTable, flagged) })
                DirectWith(world, new SecureSinglePathCheck(ProjectTable), row).Code.Should().Be("invariant.I-2.secure_single_path");
        }
    }

    [Fact]
    public async Task AProjectAPersonFiledAfterTheLoad_IsLeftAsItIs()
    {
        (string, object?)[] payload = [("sprk_description", "d")], filed = Pair(MatterTable, MatterId);

        (await new World().Decide(ProjectTable, Update(ProjectTable, payload, [.. filed, ("modifiedby", Ref("systemuser", OtherId))])))
            .Code.Should().Be("invariant.update.changed_since_load");
        (await new World().Decide(ProjectTable, Update(ProjectTable, payload, filed))).Code.Should().Be("invariant.I-2.project_refile");
    }

    [Theory]
    [InlineData(TypeColumn)]
    [InlineData(IdColumn)]
    public async Task AProjectsPairThatWasNotRead_IsUndecided_AndAnIdWithNoTypeIsToo(string half)
    {
        var row = Update(ProjectTable, [("sprk_description", "d")], unread: [half]);
        var unread = await new World().Decide(ProjectTable, row);
        (unread.Code, unread.Column).Should().Be((OwnerCheck.UndecidedCode, half), "whether it is Secure is asked first");
        var direct = new ProjectPairCheck().Check(row, OwnerFixture.Context, ReferenceSnapshot.Empty);
        (direct.Code, direct.Column).Should().Be((FilingNotMovedCheck.UndecidedCode, half));

        (string Column, object? Value) named = Pair(MatterTable, MatterId).Single(p => p.Item1 == half);
        (await new World().Decide(ProjectTable, New(ProjectTable, named))).Code.Should().StartWith("invariant.NEW-7.");
        // A stored type with no id names no record; a stored id names one of an unknown table.
        (await new World().Decide(ProjectTable, Update(ProjectTable, [("sprk_description", "d")], [named])))
            .Code.Should().Be(half == TypeColumn ? null : OwnerCheck.UndecidedCode);
    }

    // ── 207: nobody changed the row since it was loaded ───────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task AStoredRowSomebodyElseChanged_IsLeftAsItIs(string table)
    {
        (string, object?)[] payload = [("sprk_description", "d")];
        var somebody = ("modifiedby", (object?)Ref("systemuser", OtherId));
        (await new World().Decide(table, Update(table, payload))).Code.Should().BeNull();

        foreach (var (stored, unread, column) in new ((string, object?)[], string[], string)[]
                 {
                     ([somebody], [], "modifiedby"),
                     ([("modifiedby", null)], [], "modifiedby"),
                     ([("modifiedby", Ref("team", OwnerFixture.LoadingIdentity))], [], "modifiedby"),
                     ([("modifiedonbehalfby", Ref("systemuser", OtherId))], [], "modifiedonbehalfby"),
                     ([("modifiedonbehalfby", Ref("systemuser", OwnerFixture.LoadingIdentity))], ["modifiedby"], "modifiedonbehalfby"),
                     ([somebody], ["modifiedonbehalfby"], "modifiedby"),
                 })
        {
            var changed = await new World().Decide(table, Update(table, payload, stored, unread));
            (changed.Code, changed.Column).Should().Be(("invariant.update.changed_since_load", column));
            changed.Reason.Should().Contain("A person decides").And.NotContain("re-file");
        }
    }

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task WhoChangedTheRowLast_IsNeverAssumed(string table)
    {
        (string, object?)[] payload = [("sprk_description", "d")];
        foreach (var column in new[] { "modifiedby", "modifiedonbehalfby" })
        {
            var unread = await new World().Decide(table, Update(table, payload, unread: [column]));
            (unread.Code, unread.Column).Should().Be(("invariant.update.changed_since_load_undecided", column));
        }

        foreach (var identity in new Guid?[] { null, Guid.Empty })
        {
            var world = new World { Context = OwnerFixture.Context with { LoadingIdentityId = identity } };
            (await world.Decide(table, Update(table, payload))).Code.Should().Be(UnchangedSinceLoadCheck.UndecidedCode);
            (await world.Decide(table, New(table))).Code.Should().BeNull("a new row was changed by nobody");
        }
    }

    // ── 209: a load moves no stored row ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Lookups))]
    public async Task AFilingAlreadyThere_IsNeverChanged(string table, string column, string target)
    {
        if (table == Document && column is "sprk_parentdocument" or "sprk_relatedcommunication")
            return; // no load files a document there (EmailDocumentLinkCheck)

        (string, object?)[] payload = [(column, Ref(target, OtherId))];

        var moved = await new World().Decide(table, Update(table, payload, [(column, Ref(target, MatterId))]));
        (moved.Code, moved.Column).Should().Be(("invariant.I-2.reparent_single_path", column));
        moved.Reason.Should().Contain("re-file pass");

        var check = new FilingNotMovedCheck(table);
        CheckResult Direct(InvariantRow row) => check.Check(row, OwnerFixture.Context, ReferenceSnapshot.Empty);
        Direct(Update(table, payload, payload)).IsAccepted.Should().BeTrue("the same record");
        Direct(Update(table, payload)).IsAccepted.Should().BeTrue("an empty one goes on to the owner rule");
        Direct(New(table, payload)).IsAccepted.Should().BeTrue("a new row has no filing to move");
        Direct(Update(table, [(column, new EntityReference(target, "sprk_name", "k"))], payload)).Code.Should().Be(FilingNotMovedCheck.UndecidedCode);
        var unread = Direct(Update(table, payload, unread: [column]));
        (unread.Code, unread.Column).Should().Be(("invariant.I-2.undecided", column));
    }

    [Theory]
    [MemberData(nameof(Lookups))]
    public async Task TwoReferencesToDifferentTables_AreNotTheSameRecord_WhateverTheirIds(string table, string column, string target)
    {
        CheckResult Direct(params object[] values) => new FilingNotMovedCheck(table).Check(
            Update(table, [(column, values[0])], [(column, values[1])]), OwnerFixture.Context, ReferenceSnapshot.Empty);
        EntityReference its = Ref(target, OtherId), another = Ref("account", OtherId);

        foreach (var moved in new[] { Direct(its, another), Direct(another, its) })
            (moved.Code, moved.Column).Should().Be(("invariant.I-2.reparent_single_path", column));
        foreach (var blank in new[] { Direct(its, new EntityReference { Id = OtherId }), Direct(Ref(" ", OtherId), its) })
            blank.Code.Should().Be(FilingNotMovedCheck.UndecidedCode);
        Direct(its, Ref(target.ToUpperInvariant(), OtherId)).IsAccepted.Should().BeTrue("a table's name has no case");

        if (table == Document && column is "sprk_parentdocument" or "sprk_relatedcommunication")
            return; // no load files a document there (EmailDocumentLinkCheck)
        (await new World().Decide(table, Update(table, [(column, its)], [(column, another)]))).Code.Should().Be(FilingNotMovedCheck.ReparentCode);
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AStoredPair_IsNeverChanged_InEitherHalf(string table)
    {
        var stored = Pair(MatterTable, MatterId);
        (string, object?) matter = ("sprk_regardingmatter", Ref(MatterTable, MatterId));

        (await new World().Decide(table, Update(table, stored, [.. stored, matter]))).Code.Should().BeNull("the same pair");
        var asText = Update(table, [stored[0], (IdColumn, MatterId.ToString("B").ToUpperInvariant())], [.. stored, matter]);
        (await new World().Decide(table, asText)).Code.Should().BeNull("the same id, written otherwise");

        var otherId = await new World().Decide(table, Update(table, Pair(MatterTable, OtherId), [.. stored, matter]));
        (otherId.Code, otherId.Column).Should().Be((FilingNotMovedCheck.ReparentCode, IdColumn));
        var otherType = await new World().Decide(table, Update(table, Pair(Contact, MatterId), [.. stored, matter]));
        (otherType.Code, otherType.Column).Should().Be((FilingNotMovedCheck.ReparentCode, TypeColumn));
        foreach (var half in new[] { TypeColumn, IdColumn })
        {
            var unread = await new World().Decide(table, Update(table, stored, [matter], [half]));
            (unread.Code, unread.Column).Should().Be((FilingNotMovedCheck.UndecidedCode, half));
        }
    }

    // ── 275: a Secure row goes through Spaarke ────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task APairNamingASecureMatter_WithItsLookupEmpty_IsSecure(string table)
    {
        var world = new World { Answer = q => OwnerAnswer.Secure(End(q)) };

        ShouldBeSecure(await world.Decide(table, New(table, Pair(MatterTable, MatterId))));
        ShouldBeSecure(await world.Decide(table, Update(table, Pair(MatterTable, MatterId))));
        world.Answers.Asked.Should().AllSatisfy(q => (q.Parents.Length, q.PairRecordId).Should().Be((0, MatterId)));
        (await new World().Decide(table, New(table, Pair(MatterTable, MatterId)))).Code.Should().BeNull("an ordinary matter");
    }

    [Theory]
    [MemberData(nameof(FiledTables))]
    public async Task ASecureProjectBesideAnOrdinaryMatter_MakesTheRowSecure(string table)
    {
        var world = new World
        {
            Answer = q => q.Parents.Any(p => p.Id == ProjectId) ? OwnerAnswer.Secure(End(q)) : OwnerAnswer.Owned(OwnerFixture.OwnerTeam, End(q)),
        };
        var matter = (Matter(table), (object?)Ref(MatterTable, MatterId));
        var project = (Project(table), (object?)Ref(ProjectTable, ProjectId));

        ShouldBeSecure(await world.Decide(table, New(table, matter, project)));
        ShouldBeSecure(await world.Decide(table, Update(table, [matter], [project])));
        (await world.Decide(table, New(table, matter))).Code.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(FiledTables))]
    public async Task AnUpdateThatLeavesTheFilingAlone_IsStillAskedAbout(string table)
    {
        var row = Update(table, [("sprk_description", "d")], [(Matter(table), Ref(MatterTable, MatterId))]);
        var world = new World { Answer = q => OwnerAnswer.Secure(End(q)) };

        ShouldBeSecure(await world.Decide(table, row));
        world.Answers.Asked.Should().ContainSingle();
        (await new World().Decide(table, row)).Code.Should().BeNull();
        (await new World { Answer = _ => OwnerAnswer.Undecided }.Decide(table, row)).Code.Should().Be(OwnerCheck.UndecidedCode);
        (await new World { Answer = q => OwnerAnswer.Refused("sdap.x", End(q)) }.Decide(table, row)).Code.Should().Be(OwnerCheck.RefusedCode);

        var unfiled = new World();
        (await unfiled.Decide(table, Update(table, [("sprk_description", "d")]))).Code.Should().BeNull();
        unfiled.Answers.Asked.Should().BeEmpty("a stored row filed under nothing has no question");
    }

    [Theory]
    [MemberData(nameof(RootTables))]
    public async Task AStoredFlag_IsSecure_UnlessItIsAnExplicitNo(string table)
    {
        (string, object?)[] payload = [("sprk_description", "d")];
        foreach (var flag in new object?[] { true, null, "no" })
        {
            var decision = await new World().Decide(table, Update(table, payload, [(SecureFlag, flag)]));
            ShouldBeSecure(decision);
            decision.Column.Should().Be(SecureFlag);
        }

        (await new World().Decide(table, Update(table, payload, [(SecureFlag, false)]))).Code.Should().BeNull();
        var unread = await new World().Decide(table, Update(table, payload, unread: [SecureFlag]));
        (unread.Code, unread.Column).Should().Be((FilingNotMovedCheck.UndecidedCode, SecureFlag));
    }

    [Theory]
    [MemberData(nameof(RootTables))]
    public void ASuppliedFlag_IsSecure_UnlessItIsAnExplicitNo(string table)
    {
        // Through the registry row 2 answers first: no source names the flag.
        foreach (var isUpdate in new[] { false, true })
        {
            InvariantRow Row(object? flag) => isUpdate ? Update(table, [(SecureFlag, flag)]) : New(table, (SecureFlag, flag));

            DirectWith(new World(), new SecureSinglePathCheck(table), Row(true)).Code.Should().Be(SecureSinglePathCheck.SecureCode);
            DirectWith(new World(), new SecureSinglePathCheck(table), Row("yes")).Code.Should().Be(SecureSinglePathCheck.SecureCode);
            DirectWith(new World(), new SecureSinglePathCheck(table), Row(false)).Code.Should().BeNull();
            DirectWith(new World(), new SecureSinglePathCheck(table), Row(null)).Code.Should().BeNull();
        }
    }

    [Theory]
    [MemberData(nameof(RootTables))]
    public void ASuppliedNo_OverAStoredYes_IsSecure(string table)
    {
        // Through the registry row 2 answers first: no source names the flag.
        var check = new SecureSinglePathCheck(table);

        var result = DirectWith(new World(), check, Update(table, [(SecureFlag, false)], [(SecureFlag, true)]));
        (result.Code, result.Column).Should().Be(("invariant.I-2.secure_single_path", SecureFlag));
        DirectWith(new World(), check, Update(table, [(SecureFlag, false)], [(SecureFlag, false)])).IsAccepted.Should().BeTrue();
    }

    // ── A message in a thread is not asked about ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMessageThatHoldsAThread_OrWhoseThreadWasNotRead_IsUndecided(bool holdsOne)
    {
        (string, object?) matter = ("sprk_regardingmatter", Ref(MatterTable, MatterId));
        InvariantRow Message((string, object?)[] payload, params (string, object?)[] stored) => holdsOne
            ? Update(Communication, payload, [.. stored, (Thread, Ref(RecordFilingLookups.ThreadTable, OtherId))])
            : Update(Communication, payload, stored, [Thread]);
        InvariantRow unfiled = Message([("sprk_description", "d")]), filed = Message([("sprk_description", "d")], matter), filling = Message([matter]);

        foreach (var row in new[] { unfiled, filed, filling })
        {
            var world = new World();
            var decision = await world.Decide(Communication, row);
            (decision.Code, decision.Column).Should().Be(("invariant.I-6.owner_undecided", Thread));
            world.Answers.Asked.Should().BeEmpty("no question says which thread");
            world.Questions(Communication, row).Should().BeEmpty();
            DirectWith(world, new SecureSinglePathCheck(Communication), row).Code.Should().Be(OwnerCheck.UndecidedCode);
        }

        DirectWith(new World(), new OwnerCheck(Communication), filling).Code.Should().Be(OwnerCheck.UndecidedCode);

        // What is known of the row is still reported first.
        ShouldBeSecure(await new World { Scope = _ => OwnerTeamScope.SecureRecord }.Decide(Communication, unfiled));
        (await new World().Decide(Communication, Message([("sprk_description", "d")], ("modifiedby", Ref("systemuser", OtherId)))))
            .Code.Should().Be(UnchangedSinceLoadCheck.ChangedCode);
    }

    [Fact]
    public async Task AMessageKnownToHoldNoThread_IsAskedAbout()
    {
        (string, object?) matter = ("sprk_regardingmatter", Ref(MatterTable, MatterId));
        foreach (var row in new[] { New(Communication, matter), Update(Communication, [matter], [(Thread, null)]), Update(Communication, [("sprk_description", "d")], [matter, (Thread, null)]) })
        {
            var world = new World();
            (await world.Decide(Communication, row)).Code.Should().BeNull();
            world.Answers.Asked.Should().ContainSingle();
        }
    }

    [Fact]
    public void ANewMessageThatNamesAThread_IsUndecidedByBothRules()
    {
        // Through the registry row 1 answers first: no source names the thread.
        var row = New(Communication, (Thread, Ref(RecordFilingLookups.ThreadTable, OtherId)));

        foreach (var check in new IRowCheck[] { new SecureSinglePathCheck(Communication), new OwnerCheck(Communication) })
        {
            var result = DirectWith(new World(), check, row);
            (result.Code, result.Column).Should().Be((OwnerCheck.UndecidedCode, Thread));
        }
    }

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task AStoredOwnerInTheSecureUnit_IsSecure(string table)
    {
        var row = Update(table, [("sprk_description", "d")], [(Owner, OwnerFixture.Team(OtherTeam))]);

        var secure = await new World { Scope = _ => OwnerTeamScope.SecureRecord }.Decide(table, row);
        ShouldBeSecure(secure);
        secure.Column.Should().Be(Owner);
        (await new World { Scope = _ => OwnerTeamScope.InScope }.Decide(table, row)).Code.Should().BeNull();
        (await new World { Scope = _ => OwnerTeamScope.Undetermined }.Decide(table, row)).Code.Should().Be(FilingNotMovedCheck.UndecidedCode);
        (await new World { LoadsScope = false }.Decide(table, row)).Code.Should().Be(FilingNotMovedCheck.UndecidedCode);
        (await new World().Decide(table, Update(table, [("sprk_description", "d")], unread: [Owner]))).Code.Should().Be(FilingNotMovedCheck.UndecidedCode);
    }

    [Theory]
    [MemberData(nameof(FiledTables))]
    public async Task FilingUnderASecureAndRestrictedMatter_IsForTheSecurePass(string table)
    {
        var restricted = new OwnerFixture.FactLoader<InheritedPermissionKey, InheritedPermission>(
            InheritedPermission.Fact,
            _ => InheritedPermission.FromTops([AccessPermissionLevels.Restricted]) with { RowVersion = OwnerFixture.ParentVersion });
        InvariantRow Row() => Update(table, [(Matter(table), Ref(MatterTable, MatterId))]);

        ShouldBeSecure(await new World { Inherited = restricted, Answer = q => OwnerAnswer.Secure(End(q)) }.Decide(table, Row()));
        (await new World { Inherited = restricted }.Decide(table, Row())).Code.Should().Be("invariant.I-16.restricted_refile", "it is not Secure");
    }

    [Fact]
    public async Task ASecureAnswer_DecidedOverOtherParents_IsNotUsed()
    {
        var row = New(Event, ("sprk_regardingmatter", Ref(MatterTable, MatterId)));

        (await new World { Answer = _ => OwnerAnswer.Secure([(MatterTable, OtherId)]) }.Decide(Event, row)).Code.Should().Be(OwnerCheck.UndecidedCode);
    }

    // ── 300: the owner the BFF answered ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task ANewRow_BelongsToTheAnsweredTeam(string table)
    {
        var world = new World();
        (await world.Decide(table, New(table))).Code.Should().BeNull();
        // A contact belongs to the customer's own team, whoever created it, so its question holds no creator.
        world.Answers.Asked.Should().Equal(new OwnerQuestion(table, [], actingUserId: table == Contact ? null : OwnerFixture.Creator));

        foreach (var owner in new object?[] { OwnerFixture.Team(OtherTeam), Ref("systemuser", OwnerFixture.OwnerTeam), new EntityReference("team", "name", "t") })
        {
            var row = New(table);
            row.Row[Owner] = owner;
            var decision = await new World().Decide(table, row);
            (decision.Code, decision.Column).Should().Be(("invariant.I-6.owner_mismatch", Owner));
            decision.Reason.Should().Contain("Bind the answered team");
        }

        var none = New(table);
        none.Row.Attributes.Remove(Owner);
        (await new World().Decide(table, none)).Code.Should().Be(OwnerCheck.MismatchCode);
    }

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task ARefusedOwner_IsReportedWithTheResolversCode(string table)
    {
        var world = new World { Answer = q => OwnerAnswer.Refused("sdap.owner.creator_disabled", End(q)) };

        foreach (var decision in new[]
                 {
                     await world.Decide(table, New(table)),
                     Decision(DirectWith(world, new OwnerCheck(table), New(table))),
                 })
        {
            decision.Code.Should().Be("invariant.I-6.owner_refused");
            decision.Reason.Should().Contain("sdap.owner.creator_disabled").And.Contain("Correct what that code names");
        }
    }

    [Theory]
    [MemberData(nameof(FiledTables))]
    public async Task ARefusedOwner_IsReported_WhateverParentsTheAnswerLists(string table)
    {
        (string, object?) matter = (Matter(table), Ref(MatterTable, MatterId));
        foreach (var listed in new (string, Guid)[][] { [], [(MatterTable, OtherId)] })
        {
            var world = new World { Answer = _ => OwnerAnswer.Refused("sdap.x", listed) };
            foreach (var row in new[] { New(table, matter), Update(table, [matter]), Update(table, [("sprk_description", "d")], [matter]) })
            {
                var decision = await world.Decide(table, row);
                decision.Code.Should().Be("invariant.I-6.owner_refused");
                decision.Reason.Should().Contain("sdap.x");
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task ARowThatNamesNothing_IsAskedAboutWithoutACreator_AndARefusalSaysWhatToDo(string table)
    {
        foreach (var creator in new Guid?[] { null, Guid.Empty })
        {
            var world = new World();
            var decision = await world.Decide(table, New(table) with { MappedCreatorId = creator });

            world.Answers.Asked.Should().Equal(new OwnerQuestion(table, []));
            if (table == Contact)
            {
                decision.Code.Should().BeNull("a contact belongs to the customer's own team");
                continue;
            }

            (decision.Code, decision.Column, decision.IsLasting).Should().Be(("invariant.I-6.owner_refused", Owner, false));
            decision.Reason.Should().Contain("record_owner_no_source").And.Contain("names no creator").And.Contain("Map its legacy creator")
                .And.Contain("name the record it is filed under");
        }
    }

    /// <summary>Which refusal of a row that names nothing is about its owner's source is told by the question, and by the code only when a
    /// creator is mapped.</summary>
    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task WhatToDoAboutARefusal_IsSaidForARowThatNamesNothing(string table)
    {
        async Task<string> ReasonOf(string code, Guid? creator, params (string, object?)[] columns)
        {
            var decision = await new World { Answer = _ => OwnerAnswer.Refused(code, []) }.Decide(table, New(table, columns) with { MappedCreatorId = creator });
            decision.Code.Should().Be(OwnerCheck.RefusedCode);
            return decision.Reason!;
        }

        const string mayNotAct = "onboarding.owner_answers.acting_user_refused", noSource = "record_owner_no_source", generic = "Correct what that code names";
        var takesFallback = table != Contact && RecordTableRules.Find(table)!.OwnershipException is null;
        new OwnerJudgment(table).TakesFallbackTeam.Should().Be(takesFallback, "a table that keeps its creator takes no fallback team");

        foreach (var (code, creator, says) in new (string, Guid?, string)[]
                 {
                     (noSource, null, "names no creator"), ("another", null, "names no creator"), (mayNotAct, OwnerFixture.Creator, "its creator may not own it"),
                 })
        {
            var reason = await ReasonOf(code, creator);
            reason.Contains("choose a fallback team for the batch before it is approved").Should().Be(takesFallback, reason);
            reason.Contains("check that the chosen one may still own rows").Should().Be(takesFallback, "the team that was chosen may be the reason");
            reason.Should().Contain(code).And.Contain(table == Contact ? generic : says).And.EndWith("and load the row again.");
        }

        (await ReasonOf(noSource, OwnerFixture.Creator)).Should().Contain(generic, "it is the code of other refusals too");
        if (table is Event or Communication or Document)
            (await ReasonOf(mayNotAct, null, (Matter(table), Ref(MatterTable, MatterId)))).Should().Contain(generic, "it names a record");
    }

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task AFallbackTeamsAnswer_OwnsANewRowThatNamesNothing_AndNoContactOrCommunication(string table)
    {
        foreach (var (creator, reason) in new (Guid?, OwnerFallbackReason)[]
                 {
                     (null, OwnerFallbackReason.NoOwnerSource), (OwnerFixture.Creator, OwnerFallbackReason.ActingUserRefused),
                 })
        {
            var world = new World { Answer = _ => OwnerAnswer.OwnedByFallback(OwnerFixture.OwnerTeam, reason) };
            var row = New(table) with { MappedCreatorId = creator };
            var expected = table is Contact or Communication ? "invariant.I-6.owner_undecided" : null;

            (await world.Decide(table, row)).Code.Should().Be(expected);
            foreach (var check in new IRowCheck[] { new SecureSinglePathCheck(table), new OwnerCheck(table) })
                DirectWith(world, check, row).Code.Should().Be(expected);

            var another = New(table) with { MappedCreatorId = creator };
            another.Row[Owner] = OwnerFixture.Team(OtherTeam);
            (await world.Decide(table, another)).Code.Should().Be(expected ?? OwnerCheck.MismatchCode, "the bound team is the answered one");
        }
    }

    [Theory]
    [MemberData(nameof(FiledTables))]
    public async Task AFallbackTeamsAnswer_IsNotUsed_ForARowThatNamesARecord(string table)
    {
        World Fallback() => new() { Answer = _ => OwnerAnswer.OwnedByFallback(OwnerFixture.OwnerTeam, OwnerFallbackReason.NoOwnerSource) };
        (string, object?) matter = (Matter(table), Ref(MatterTable, MatterId));
        foreach (var row in new[] { New(table, matter), Update(table, [matter]), Update(table, [("sprk_description", "d")], [matter]) })
            (await Fallback().Decide(table, row)).Code.Should().Be(OwnerCheck.UndecidedCode);
    }

    /// <summary>A project's pair is in no lookup, so its record is never compared with the answer's parents.</summary>
    [Fact]
    public async Task AFallbackTeamsAnswer_IsNotUsed_ForAProjectWithAPair()
    {
        foreach (var row in ProjectsWithAPair())
        {
            var world = new World { Answer = _ => OwnerAnswer.OwnedByFallback(OwnerFixture.OwnerTeam, OwnerFallbackReason.NoOwnerSource) };
            (await world.Decide(ProjectTable, row)).Code.Should().Be("invariant.I-6.owner_undecided", "not the re-file pass's");
        }
    }

    /// <summary>The row as the derivations left it counts, and so do the question and the operation.</summary>
    [Fact]
    public void AFallbackTeamsAnswer_IsNotUsed_WhenADerivationFiledTheRow_OrForAnUpdate()
    {
        string? CodeOf(string table, InvariantRow row, OwnerQuestion? about = null)
        {
            var question = about ?? new OwnerQuestion(table, []);
            var refs = new ReferenceSnapshot.Builder().AddLoaded(OwnerAnswer.Fact, [question], new Dictionary<OwnerQuestion, OwnerAnswer>
            {
                [question] = OwnerAnswer.OwnedByFallback(OwnerFixture.OwnerTeam, OwnerFallbackReason.NoOwnerSource),
            }).Build();
            return new OwnerJudgment(table).Use(row, question, refs, out _).Code;
        }

        CodeOf(Event, New(Event)).Should().BeNull();
        CodeOf(ProjectTable, New(ProjectTable)).Should().BeNull();
        CodeOf(Event, New(Event, ("sprk_regardingmatter", Ref(MatterTable, MatterId)))).Should().Be(OwnerCheck.UndecidedCode);
        CodeOf(Event, New(Event, Pair(MatterTable, MatterId))).Should().Be(OwnerCheck.UndecidedCode);
        CodeOf(ProjectTable, New(ProjectTable, Pair(MatterTable, MatterId))).Should().Be(OwnerCheck.UndecidedCode);
        CodeOf(Event, Update(Event, [("sprk_description", "d")])).Should().Be(OwnerCheck.UndecidedCode);
        CodeOf(Event, New(Event), new OwnerQuestion(Event, [new("sprk_regardingmatter", MatterTable, MatterId)])).Should().Be(OwnerCheck.UndecidedCode);
        CodeOf(Event, New(Event), new OwnerQuestion(Event, [], OtherId, MatterId)).Should().Be(OwnerCheck.UndecidedCode);
    }

    /// <summary>What both rules report for a row that names nothing, whoever its creator is: the first of them answers.</summary>
    [Theory]
    [InlineData(MatterTable)]
    [InlineData(ProjectTable)]
    [InlineData(Event)]
    [InlineData(Document)]
    public async Task ARowThatNamesNothing_KeepsTheAnswerItWasGiven(string table)
    {
        foreach (var (answer, code) in new (OwnerAnswer, string?)[]
                 {
                     (OwnerAnswer.Refused("record_owner_no_source", []), "invariant.I-6.owner_refused"),
                     (OwnerAnswer.Undecided, "invariant.I-6.owner_undecided"),
                     (OwnerAnswer.Secure([]), "invariant.I-2.secure_single_path"),
                     (OwnerAnswer.Owned(OwnerFixture.OwnerTeam, []), null),
                     (OwnerAnswer.OwnedByFallback(OwnerFixture.OwnerTeam, OwnerFallbackReason.NoOwnerSource), null),
                 })
        {
            var world = new World { Answer = _ => answer };
            var row = New(table) with { MappedCreatorId = null };
            (await world.Decide(table, row)).Code.Should().Be(code);
            foreach (var check in new IRowCheck[] { new SecureSinglePathCheck(table), new OwnerCheck(table) })
                DirectWith(world, check, row).Code.Should().Be(code, check.Name);
        }

        new ProjectPairCheck().Check(New(ProjectTable), OwnerFixture.Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task AnOwnerThatWasNotAnswered_IsUndecided(string table)
    {
        var other = new World { Answer = _ => OwnerAnswer.Owned(OwnerFixture.OwnerTeam, [(MatterTable, OtherId)]) };
        foreach (var world in new[]
                 {
                     new World { LoadsAnswers = false }, new World { AnswersAreAbsent = true }, new World { Answer = _ => default }, other,
                 })
        {
            (await world.Decide(table, New(table))).Code.Should().Be("invariant.I-6.owner_undecided");
            DirectWith(world, new OwnerCheck(table), New(table)).Code.Should().Be(OwnerCheck.UndecidedCode);
        }
    }

    [Theory]
    [MemberData(nameof(FiledTables))]
    public async Task AnAnswer_IsUsedOnlyOverTheParentsOfTheRow(string table)
    {
        var row = New(table, (Matter(table), Ref(MatterTable, MatterId)), (Project(table), Ref(ProjectTable, ProjectId)));
        (string, Guid) matter = (MatterTable, MatterId), project = (ProjectTable, ProjectId);
        World Over(params (string, Guid)[] parents) => new() { Answer = _ => OwnerAnswer.Owned(OwnerFixture.OwnerTeam, parents) };

        (await Over(project, matter).Decide(table, row)).Code.Should().BeNull("the order does not matter");
        foreach (var world in new[] { Over(), Over(matter), Over(matter, project, (ServiceRequest, RequestId)), Over(matter, (MatterTable, ProjectId)) })
            (await world.Decide(table, row)).Code.Should().Be(OwnerCheck.UndecidedCode);
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task ALookupAnIntermediateFills_CountsAsAParent(string table)
    {
        var row = New(table, ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId)));
        var world = new World();
        world.Rows[new("sprk_invoice", InvoiceId)] = new(
            CoreAncestorRowKind.Derived, [new CoreAncestorStamp(MatterTable, "sprk_regardingmatter", MatterId)])
        { RowVersion = OwnerFixture.ParentVersion };

        (await world.Decide(table, row)).Code.Should().BeNull();
        world.Answers.Asked.Single().Parents.Should().Equal(new OwnerQuestionParent("sprk_regardinginvoice", "sprk_invoice", InvoiceId));

        world.Answer = q => OwnerAnswer.Owned(OwnerFixture.OwnerTeam, q.Parents.Select(p => (p.Table, p.Id)));
        (await world.Decide(table, row)).Code.Should().Be(OwnerCheck.UndecidedCode, "it was decided without the filled matter");
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task APairNamingAParty_IsInTheQuestionWithTheCreator_AndIsNoParent(string table)
    {
        var person = table == Event ? "sprk_regardingcontact" : "sprk_regardingperson";
        (string, object?)[] party = [.. Pair(Contact, PartyId), (person, Ref(Contact, PartyId))];
        var type = Types.Single(t => t.Value == Contact).Key;

        await NeedsItsCreator(
            table,
            [New(table, party), Update(table, [("sprk_description", "d")], party)],
            creator => new OwnerQuestion(table, [], type, PartyId, creator));
    }

    [Fact]
    public async Task ADocumentThatNamesOnlyItsCanonicalDocument_IsAskedAboutWithItsCreator()
    {
        (string, object?) canonical = ("sprk_canonicaldocument", Ref(Document, OtherId));

        await NeedsItsCreator(
            Document,
            [New(Document, canonical), Update(Document, [("sprk_description", "d")], [canonical])],
            creator => new OwnerQuestion(Document, [new("sprk_canonicaldocument", Document, OtherId)], actingUserId: creator));
    }

    /// <summary>Each row is accepted with its mapped creator and refused without one, and the BFF is asked either way.</summary>
    private static async Task NeedsItsCreator(string table, InvariantRow[] rows, Func<Guid?, OwnerQuestion> question)
    {
        foreach (var row in rows)
        {
            var world = new World();
            (await world.Decide(table, row)).Code.Should().BeNull();
            world.Answers.Asked.Should().Equal(question(OwnerFixture.Creator));

            foreach (var none in new Guid?[] { null, Guid.Empty })
            {
                var without = new World();
                var refused = await without.Decide(table, row with { MappedCreatorId = none });
                refused.Code.Should().Be("invariant.I-6.owner_refused");
                refused.Reason.Should().Contain("record_owner_no_source");
                without.Answers.Asked.Should().Equal(question(null));
            }
        }
    }

    [Theory]
    [MemberData(nameof(FiledTables))]
    public async Task ALookupThatDecidesTheOwner_LeavesTheCreatorOut_SoSiblingsShareOneQuestion(string table)
    {
        (string, object?)[] filed = [(Matter(table), Ref(MatterTable, MatterId)), .. table == Document
            ? new (string, object?)[] { ("sprk_canonicaldocument", Ref(Document, OtherId)) }
            : Pair(MatterTable, MatterId)];
        var world = new World();
        foreach (var creator in new Guid?[] { OwnerFixture.Creator, OtherId, null })
        {
            (await world.Decide(table, New(table, filed) with { MappedCreatorId = creator })).Code.Should().BeNull();
            (await world.Decide(table, Update(table, [("sprk_description", "d")], filed) with { MappedCreatorId = creator })).Code.Should().BeNull();
        }

        world.Answers.Asked.Distinct().Should().ContainSingle().Which.ActingUserId.Should().BeNull();
    }

    [Fact]
    public async Task AContactsQuestion_NeverHoldsItsCreator()
    {
        (string, object?) invoice = ("sprk_invoice", Ref("sprk_invoice", InvoiceId));
        var world = new World();

        (await world.Decide(Contact, New(Contact, invoice))).Code.Should().BeNull();
        (await world.Decide(Contact, Update(Contact, [("sprk_description", "d")], [invoice]))).Code.Should().BeNull();

        world.Answers.Asked.Should().HaveCount(2).And.OnlyContain(q => q.ActingUserId == null && q.Parents.Length == 1);
    }

    [Theory]
    [MemberData(nameof(FiledTables))]
    public async Task FillingAnEmptyFiling_KeepsTheOwner_OrWaitsForTheRefilePass(string table)
    {
        var world = new World { Answer = q => OwnerAnswer.Owned(OtherTeam, End(q)), Scope = _ => OwnerTeamScope.InScope };
        var matter = (Matter(table), (object?)Ref(MatterTable, MatterId));

        (await new World().Decide(table, Update(table, [matter]))).Code.Should().BeNull("the same team");
        var changed = await world.Decide(table, Update(table, [matter]));
        (changed.Code, changed.Column).Should().Be(("invariant.I-6.owner_would_change", Owner));
        changed.Reason.Should().Contain("re-file pass");
        (await world.Decide(table, Update(table, [("sprk_description", "d")], [matter]))).Code.Should().BeNull("no filing is filled");
        (await world.Decide(table, Update(table, [matter], [matter]))).Code.Should().BeNull("nothing is filled");

        DirectWith(world, new OwnerCheck(table), Update(table, [matter], unread: [Owner])).Code.Should().Be(OwnerCheck.UndecidedCode);
        DirectWith(new World { Answer = q => OwnerAnswer.Secure(End(q)) }, new OwnerCheck(table), Update(table, [matter]))
            .Code.Should().Be(SecureSinglePathCheck.SecureCode, "a Secure answer is never an owner");
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task FillingAnEmptyPair_ComparesTheOwnerToo(string table)
    {
        var world = new World { Answer = q => OwnerAnswer.Owned(OtherTeam, End(q)), Scope = _ => OwnerTeamScope.InScope };

        (await world.Decide(table, Update(table, Pair(MatterTable, MatterId)))).Code.Should().Be(OwnerCheck.WouldChangeCode);
        (await world.Decide(table, Update(table, Pair(MatterTable, MatterId), [("sprk_regardingmatter", Ref(MatterTable, MatterId))])))
            .Code.Should().Be(OwnerCheck.WouldChangeCode);
        (await new World().Decide(table, Update(table, Pair(MatterTable, MatterId)))).Code.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(PairTables))]
    public async Task AnUpdateNamingTheSameInvoice_WhichHasSinceGainedAMatter_ComparesTheOwner(string table)
    {
        // The matter is in no payload and in no stored lookup: the stamp derivation fills it from the invoice.
        (string, object?) invoice = ("sprk_regardinginvoice", Ref("sprk_invoice", InvoiceId));
        InvariantRow Row() => Update(table, [invoice], [invoice]);
        World Of(Guid team, bool gained)
        {
            var world = new World();
            if (gained)
            {
                world.Rows[new("sprk_invoice", InvoiceId)] = new(
                    CoreAncestorRowKind.Derived, [new CoreAncestorStamp(MatterTable, "sprk_regardingmatter", MatterId)])
                { RowVersion = OwnerFixture.ParentVersion };
            }

            world.Answer = q => OwnerAnswer.Owned(team, OwnerFixture.ParentsAtTheEnd(q, Types, world.Rows));
            return world;
        }

        var changed = await Of(OtherTeam, gained: true).Decide(table, Row());
        (changed.Code, changed.Column).Should().Be(("invariant.I-6.owner_would_change", Owner));
        (await Of(OwnerFixture.OwnerTeam, gained: true).Decide(table, Row())).Code.Should().BeNull("the same team");
        (await Of(OtherTeam, gained: false).Decide(table, Row())).Code.Should().BeNull("nothing is filled");
    }

    // ── 310: the owner's team is one the load may write for ───────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(AllTables))]
    public async Task TheOwnersTeam_IsInScope_OnCreateAndUpdate(string table)
    {
        InvariantRow Stored() => Update(table, [("sprk_description", "d")]);
        (await new World { Scope = _ => OwnerTeamScope.InScope }.Decide(table, New(table))).Code.Should().BeNull();
        foreach (var scope in new[] { OwnerTeamScope.OutOfScope, OwnerTeamScope.SecureRecord, OwnerTeamScope.ReservedOther })
        {
            var created = await new World { Scope = _ => scope }.Decide(table, New(table));
            (created.Code, created.Column).Should().Be(("invariant.owner_out_of_scope", Owner));
            created.Reason.Should().Contain("Correct the record it is filed under");
            if (scope != OwnerTeamScope.SecureRecord)
                (await new World { Scope = _ => scope }.Decide(table, Stored())).Code.Should().Be(OwnerScopeCheck.OutOfScopeCode);
        }

        foreach (var world in new[] { new World { Scope = _ => default }, new World { Scope = _ => (OwnerTeamScope)99 }, new World { LoadsScope = false } })
        {
            (await world.Decide(table, New(table))).Code.Should().Be("invariant.owner_scope_undecided");
            DirectWith(world, new OwnerScopeCheck(table), Stored()).Code.Should().Be(OwnerScopeCheck.UndecidedCode);
        }

        (await new World().Decide(table, Update(table, [("sprk_description", "d")], [(Owner, Ref("systemuser", OwnerFixture.OwnerTeam))])))
            .Code.Should().Be(OwnerScopeCheck.OutOfScopeCode, "an owner is a team");
        DirectWith(new World(), new OwnerScopeCheck(table), Update(table, [("sprk_description", "d")], unread: [Owner]))
            .Code.Should().Be(OwnerScopeCheck.UndecidedCode);
    }

    // ── All of them ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(AllTables))]
    public void WithNothingLoaded_NoRuleAcceptsARowItJudges(string table)
    {
        foreach (var check in new IRowCheck[] { new SecureSinglePathCheck(table), new OwnerCheck(table), new OwnerScopeCheck(table) })
            check.Check(New(table), OwnerFixture.Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeFalse(check.Name);
        foreach (var check in new IRowCheck[] { new SecureSinglePathCheck(table), new OwnerScopeCheck(table) })
            check.Check(Update(table, [("sprk_description", "d")]), OwnerFixture.Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeFalse(check.Name);
    }

    [Fact]
    public void ATableOutsideR1_OrWithNoOwnershipLookup_HasNoCheck()
    {
        foreach (var build in new Action[]
                 {
                     () => _ = new ParentByIdCheck(MatterTable), () => _ = new FilingNotMovedCheck(ProjectTable), () => _ = new OwnerCheck("sprk_todo"),
                     () => _ = new SecureSinglePathCheck("sprk_todo"), () => _ = new OwnerScopeCheck("sprk_todo"),
                 })
        {
            build.Should().Throw<ArgumentException>();
        }
    }

    // ── The question and the answer ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TwoQuestions_AreEqual_WhateverOrderTheirParentsComeIn()
    {
        var matter = new OwnerQuestionParent("sprk_matter", MatterTable, MatterId);
        var project = new OwnerQuestionParent("sprk_project", ProjectTable, ProjectId);
        var one = new OwnerQuestion(Document, [matter, project]);

        var same = new OwnerQuestion("SPRK_Document", [project, new OwnerQuestionParent("SPRK_Matter", "SPRK_Matter", MatterId), matter]);
        same.Should().Be(one);
        same.GetHashCode().Should().Be(one.GetHashCode());
        foreach (var other in new[]
                 {
                     new OwnerQuestion(Event, [matter, project]), new OwnerQuestion(Document, [matter]), new OwnerQuestion(Document, [matter, project], OtherId, MatterId),
                     new OwnerQuestion(Document, [matter, project with { Id = OtherId }]), new OwnerQuestion(Document, [matter, project with { Column = "sprk_relatedproject" }]),
                 })
        {
            other.Should().NotBe(one);
        }

        var nothing = new OwnerQuestion(Document, []);
        nothing.Should().Be(new OwnerQuestion("SPRK_Document", [])).And.NotBe(new OwnerQuestion(Event, []));
        nothing.GetHashCode().Should().Be(new OwnerQuestion(Document, []).GetHashCode());
        (nothing.NamesARecord, new OwnerQuestion(Document, [], actingUserId: OtherId).NamesARecord).Should().Be((false, false));
        (one.NamesARecord, new OwnerQuestion(Event, [], OtherId, MatterId).NamesARecord).Should().Be((true, true));
        new OwnerQuestion(Document, [], actingUserId: OtherId).Should().NotBe(new OwnerQuestion(Document, [], actingUserId: MatterId));
        var canonical = new OwnerQuestionParent("SPRK_CanonicalDocument", Document, ProjectId);
        new OwnerQuestion(Document, [canonical], actingUserId: OtherId).Should().NotBe(new OwnerQuestion(Document, [canonical]));
        new OwnerQuestion(Event, [], OtherId, MatterId, OtherId).Should().NotBe(new OwnerQuestion(Event, [], OtherId, MatterId));
        foreach (var build in new Action[]
                 {
                     () => _ = new OwnerQuestion(Document, [matter], actingUserId: OtherId),
                     () => _ = new OwnerQuestion(Document, [matter, canonical], actingUserId: OtherId),
                     () => _ = new OwnerQuestion(Event, [], OtherId), () => _ = new OwnerQuestion(Event, [], actingUserId: Guid.Empty),
                     () => _ = new OwnerQuestion(Event, [matter with { Id = Guid.Empty }]), () => _ = new OwnerQuestion(" ", []),
                 })
        {
            build.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void AnAnswer_GivesATeamOnlyWhenOwned()
    {
        (string, Guid) matter = (MatterTable, MatterId), project = (ProjectTable, ProjectId);
        default(OwnerAnswer).Should().Be(OwnerAnswer.Undecided);
        default(OwnerAnswer).State.Should().Be(OwnerAnswerState.Undecided);
        default(OwnerAnswer).Parents.Should().BeEmpty();
        default(OwnerTeamScope).Should().Be(OwnerTeamScope.Undetermined);
        OwnerAnswer.Owned(OtherTeam, [matter]).TeamId.Should().Be(OtherTeam);
        OwnerAnswer.Refused("c", []).RefusalCode.Should().Be("c");
        foreach (var answer in new[] { default, OwnerAnswer.Secure([matter]), OwnerAnswer.Refused("c", [matter]) })
            FluentActions.Invoking(() => answer.TeamId).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => OwnerAnswer.Secure([]).RefusalCode).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => OwnerAnswer.Owned(Guid.Empty, [])).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => OwnerAnswer.Refused(" ", [])).Should().Throw<ArgumentException>();

        var one = OwnerAnswer.Owned(OtherTeam, [matter, project]);
        (one == OwnerAnswer.Owned(OtherTeam, [project, matter, ("SPRK_Matter", MatterId)])).Should().BeTrue();
        one.GetHashCode().Should().Be(OwnerAnswer.Owned(OtherTeam, [project, matter]).GetHashCode());
        (one != OwnerAnswer.Owned(OtherTeam, [matter])).Should().BeTrue();
        one.Should().NotBe(OwnerAnswer.Owned(OtherId, [matter, project])).And.NotBe(OwnerAnswer.Secure([matter, project]));
        one.ToString().Should().Be("Owned");
        one.FallbackReason.Should().BeNull();

        var fallback = OwnerAnswer.OwnedByFallback(OtherTeam, OwnerFallbackReason.NoOwnerSource);
        (fallback.State, fallback.TeamId, fallback.FallbackReason).Should().Be((OwnerAnswerState.Owned, OtherTeam, OwnerFallbackReason.NoOwnerSource));
        fallback.Parents.Should().BeEmpty();
        var again = OwnerAnswer.OwnedByFallback(OtherTeam, OwnerFallbackReason.NoOwnerSource);
        (fallback == again, fallback.GetHashCode() == again.GetHashCode()).Should().Be((true, true));
        fallback.Should().NotBe(OwnerAnswer.Owned(OtherTeam, [])).And.NotBe(OwnerAnswer.OwnedByFallback(OtherId, OwnerFallbackReason.NoOwnerSource))
            .And.NotBe(OwnerAnswer.OwnedByFallback(OtherTeam, OwnerFallbackReason.ActingUserRefused));
        fallback.ToString().Should().Be("Owned by the fallback team NoOwnerSource");
        FluentActions.Invoking(() => OwnerAnswer.OwnedByFallback(Guid.Empty, OwnerFallbackReason.NoOwnerSource)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => OwnerAnswer.OwnedByFallback(OtherTeam, (OwnerFallbackReason)99)).Should().Throw<ArgumentException>();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static void ShouldBeSecure(InvariantRowDecision decision)
    {
        decision.Code.Should().Be("invariant.I-2.secure_single_path");
        decision.Reason.Should().Contain("The Secure pass takes the row");
    }

    private static CheckResult DirectWith(World world, IRowCheck check, InvariantRow row) =>
        check.Check(row, world.Context, world.Snapshot(check.FactsNeeded(row, world.Context)));

    private static InvariantRowDecision Decision(CheckResult result) =>
        result.IsAccepted ? InvariantRowDecision.Accept() : InvariantRowDecision.Reject(result.Code!, result.Column, result.Reason!);

    private static IReadOnlyList<(string Table, Guid Id)> End(OwnerQuestion question) => OwnerFixture.ParentsAtTheEnd(question, Types, null);

    private static string Matter(string table) => table == Document ? "sprk_matter" : "sprk_regardingmatter";

    private static string Project(string table) => table == Document ? "sprk_project" : "sprk_regardingproject";

    private static EntityReference Ref(string table, Guid id) => new(table, id);

    private static (string, object?)[] Pair(string target, Guid id) =>
        [(TypeColumn, Ref("sprk_recordtype_ref", Types.Single(t => t.Value == target).Key)), (IdColumn, id.ToString("D"))];

    /// <summary>A new row as the writer hands it in.</summary>
    private static InvariantRow New(string table, params (string Column, object? Value)[] values)
    {
        var row = new Entity(table) { ["sprk_description"] = "d" };
        foreach (var (column, value) in values)
            row[column] = value;
        return RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(new InvariantRow(row, InvariantOperation.Create)
        {
            SuppliedColumns = row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        }));
    }

    /// <summary>An Update of a row as a load left it, but for <paramref name="stored"/>, read but for <paramref name="unread"/>.</summary>
    private static InvariantRow Update(
        string table, (string Column, object? Value)[] payload, (string Column, object? Value)[]? stored = null, string[]? unread = null)
    {
        var row = new Entity(table);
        foreach (var (column, value) in payload)
            row[column] = value;
        var held = new Entity(table, Guid.Parse("90000000-0000-0000-0000-000000000009")) { RowVersion = "1" };
        var loaded = OwnerFixture.AsLoaded(new InvariantRow(row, InvariantOperation.Update(held))).Operation.StoredRow!;
        foreach (var (column, value) in stored ?? [])
            loaded[column] = value;
        foreach (var column in unread ?? [])
            loaded.Attributes.Remove(column);

        var read = unread is null
            ? StoredColumns.All
            : StoredColumns.Of([.. RecordColumnSupplyTests.SchemaColumns(table).Append("versionnumber").Except(unread)]);
        return new InvariantRow(row, InvariantOperation.Update(loaded, read)) { MappedCreatorId = OwnerFixture.Creator };
    }

    /// <summary>What a run loads: by default the owner <see cref="OwnerFixture.Answer"/> gives, and every team is in scope.</summary>
    private sealed class World
    {
        private OwnerFixture.FactLoader<OwnerQuestion, OwnerAnswer>? _answers;

        public InvariantWriteContext Context { get; init; } = OwnerFixture.Context;

        public Func<OwnerQuestion, OwnerAnswer>? Answer { get; set; }

        public Func<Guid, OwnerTeamScope> Scope { get; init; } = _ => OwnerTeamScope.InScope;

        public bool LoadsAnswers { get; init; } = true;

        public bool AnswersAreAbsent { get; init; }

        public bool LoadsScope { get; init; } = true;

        public Dictionary<IntermediateRowKey, CoreAncestorRowDerivation> Rows { get; } = new(IntermediateRowKey.Comparer);

        public OwnerFixture.FactLoader<OwnerQuestion, OwnerAnswer> Answers => _answers ??= new(
            OwnerAnswer.Fact,
            q => Answer is { } answer ? answer(q) : OwnerFixture.Answer(q, Types, Rows));

        public IReferenceFactLoader Inherited { get; init; } = RecordNumberFixture.EveryParentStandard;

        private IReferenceFactLoader[] Loaders =>
        [
            RecordNumberFixture.NoNumberTaken,
            Inherited,
            new OwnerFixture.FactLoader<Guid, string>(RegardingRecordUrlCheck.RecordTypeTable, id => Types[id]),
            new OwnerFixture.FactLoader<IntermediateRowKey, CoreAncestorRowDerivation>(
                CoreAncestorStampCheck.IntermediateRow,
                key => Rows.TryGetValue(key, out var row) ? row : new(CoreAncestorRowKind.NoStamp, []) { RowVersion = OwnerFixture.ParentVersion }),
            .. !LoadsAnswers ? [] : new IReferenceFactLoader[] { AnswersAreAbsent ? new NoAnswers() : Answers },
            new OwnerFixture.FactLoader<MappingPlanKey, MappingPlan>(MappingPlan.Fact, _ => MappingPlan.NoProfile),
            .. LoadsScope ? new IReferenceFactLoader[] { new OwnerFixture.FactLoader<Guid, OwnerTeamScope>(OwnerScopeCheck.TeamScope, Scope) } : [],
        ];

        public async Task<InvariantRowDecision> Decide(string table, InvariantRow row)
        {
            var decision = (await new RecordInvariantRegistry(RecordInvariants.Entries, Loaders).EvaluateAsync(table, [row], Context)).Single();
            foreach (var id in new[] { MatterId, ProjectId, RequestId, InvoiceId, PartyId, OtherId, OtherTeam, OwnerFixture.OwnerTeam })
                (decision.Reason ?? string.Empty).Should().NotContainEquivalentOf(id.ToString("D"), "a reason names columns, never a value");
            return decision;
        }

        /// <summary>The owner questions every entry asks about <paramref name="row"/>.</summary>
        public IEnumerable<object> Questions(string table, InvariantRow row) => RecordInvariants.Entries
            .Where(e => e.TableLogicalName == table)
            .SelectMany(e => e.Invariant.FactsNeeded(row, Context))
            .Where(r => r.Kind == OwnerAnswer.Fact)
            .Select(r => r.Key);

        public IReferenceSnapshot Snapshot(IEnumerable<ReferenceFactRequest> requests)
        {
            var asked = requests.ToList();
            var builder = new ReferenceSnapshot.Builder();
            var questions = asked.Where(r => r.Kind == OwnerAnswer.Fact).Select(r => (OwnerQuestion)r.Key).ToList();
            if (LoadsAnswers)
            {
                builder.AddLoaded(OwnerAnswer.Fact, questions, AnswersAreAbsent
                    ? new Dictionary<OwnerQuestion, OwnerAnswer>()
                    : questions.Distinct().ToDictionary(q => q, q => Answer is { } answer ? answer(q) : OwnerFixture.Answer(q, Types, Rows)));
            }

            var teams = asked.Where(r => r.Kind == OwnerScopeCheck.TeamScope).Select(r => (Guid)r.Key).ToList();
            if (LoadsScope)
                builder.AddLoaded(OwnerScopeCheck.TeamScope, teams, teams.Distinct().ToDictionary(t => t, Scope));
            return builder.Build();
        }

        private sealed class NoAnswers : ReferenceFactLoader<OwnerQuestion, OwnerAnswer>
        {
            public override ReferenceFactKind<OwnerQuestion, OwnerAnswer> Kind => OwnerAnswer.Fact;

            protected override Task<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>> LoadAsync(
                IReadOnlyCollection<OwnerQuestion> keys, InvariantWriteContext context, CancellationToken ct) =>
                Task.FromResult<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>>(new Dictionary<OwnerQuestion, OwnerAnswer>());
        }
    }
}
