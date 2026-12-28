using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 4, invariant I-1, on the bulk path (data-onboarding task 015 slice 4d-2): <see cref="CoreAncestorStampDerivation"/>
/// and <see cref="CoreAncestorStampCheck"/> on <c>sprk_event</c> and <c>sprk_communication</c>. Most cases run the two entries
/// through the real registry, so a filled row is judged again. Parity with the BFF's <c>CoreAncestorRestamper.PlanStamp</c> is at
/// the end.
/// </summary>
/// <remarks>Pure functions and an in-memory registry: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class CoreAncestorStampTests
{
    private const string Event = "sprk_event";
    private const string Communication = "sprk_communication";

    private const string MatterColumn = "sprk_regardingmatter";
    private const string ProjectColumn = "sprk_regardingproject";
    private const string WorkAssignmentColumn = "sprk_regardingworkassignment";
    private const string ServiceRequestColumn = "sprk_regardingservicerequest";
    private const string EventSource = "sprk_regardingevent";
    private const string InvoiceSource = "sprk_regardinginvoice";
    private const string BudgetSource = "sprk_regardingbudget";
    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;
    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;

    private const string Undecided = CoreAncestorStampCheck.UndecidedCode;
    private const string Mismatch = CoreAncestorStampCheck.StampMismatchCode;
    private const string StoredDiffers = CoreAncestorStampCheck.StoredStampDiffersCode;
    private const string Ambiguous = CoreAncestorStampCheck.AmbiguousSourceCode;
    private const string Inconsistent = CoreAncestorStampCheck.InconsistentPairCode;
    private const string LookupMissing = CoreAncestorStampCheck.TypedLookupMissingCode;

    private static readonly Guid MatterA = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid MatterB = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid ProjectA = Guid.Parse("c0000000-0000-0000-0000-00000000000c");
    private static readonly Guid WorkAssignmentA = Guid.Parse("d0000000-0000-0000-0000-00000000000d");
    private static readonly Guid ServiceRequestA = Guid.Parse("e0000000-0000-0000-0000-00000000000e");
    private static readonly Guid SourceId = Guid.Parse("abcdefab-1111-2222-3333-abcdefabcdef");
    private static readonly Guid OtherSourceId = Guid.Parse("abcdefab-4444-5555-6666-abcdefabcdef");
    private static readonly Guid PartyId = Guid.Parse("f0000000-0000-0000-0000-00000000000f");

    private static readonly InvariantWriteContext Context = RecordNumberFixture.Context;

    /// <summary>The record type catalog: one row per table, plus a blank one.</summary>
    private static readonly IReadOnlyDictionary<string, Guid> TypeIds = new[]
        {
            "sprk_matter", "sprk_project", "sprk_workassignment", "sprk_servicerequest", "sprk_event", "sprk_invoice",
            "sprk_agreement", "sprk_budget", "sprk_reportcard", "sprk_analysis", "sprk_communication", "contact",
            "sprk_organization", "account", "sprk_document", "sprk_ipright", "blank",
        }
        .Select((table, index) => (table, id: new Guid(index + 1, 7, 7, 1, 2, 3, 4, 5, 6, 7, 8)))
        .ToDictionary(x => x.table, x => x.id);

    public static TheoryData<string> Tables() => new() { Event, Communication };

    // ── Shared data, pinned ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheCodesNameAndOrder_AreStable()
    {
        new[]
            {
                CoreAncestorStampCheck.AmbiguousSourceCode, CoreAncestorStampCheck.InconsistentPairCode,
                CoreAncestorStampCheck.SourceNotFoundCode, CoreAncestorStampCheck.SourceRootUnknownCode,
                CoreAncestorStampCheck.StampMismatchCode, CoreAncestorStampCheck.StoredStampDiffersCode,
                CoreAncestorStampCheck.TypedLookupMissingCode, CoreAncestorStampCheck.UnsupportedRegardingTableCode,
                CoreAncestorStampCheck.UnstampableCode, CoreAncestorStampCheck.UndecidedCode,
            }
            .Should().Equal(
                "invariant.I-1.ambiguous_source", "invariant.I-1.inconsistent_pair", "invariant.I-1.source_not_found",
                "invariant.I-1.source_root_unknown", "invariant.I-1.stamp_mismatch", "invariant.I-1.stored_stamp_differs",
                "invariant.I-1.typed_lookup_missing", "invariant.I-1.regarding_table_unsupported", "invariant.I-1.unstampable",
                "invariant.I-1.undecided");
        CoreAncestorStampCheck.InvariantName.Should().Be("CoreAncestorStamp");
        CoreAncestorStampCheck.Order.Should().Be(260);
        CoreAncestorStampDerivation.Order.Should().Be(260);
        CoreAncestorStampCheck.IntermediateRow.Name.Should().Be("IntermediateRow");
    }

    [Fact]
    public void TheEntries_AreOneDerivationAndOneCheck_ForTheEventAndTheCommunicationOnly()
    {
        var entries = RecordInvariants.Entries
            .Where(e => e.Invariant is CoreAncestorStampCheck or CoreAncestorStampDerivation)
            .ToList();

        entries.Select(e => (e.TableLogicalName, e.Kind, e.Order)).Should().Equal(
            (Communication, InvariantKind.Derivation, 260), (Communication, InvariantKind.Check, 260),
            (Event, InvariantKind.Derivation, 260), (Event, InvariantKind.Check, 260));
        CoreAncestorStampCheck.Order.Should().BeGreaterThan(RegardingRecordUrlCheck.Order)
            .And.BeLessThan(PrivateMessageNeverFiledCheck.Order);
    }

    [Theory]
    [InlineData("sprk_project")]
    [InlineData("sprk_todo")]
    public void TheConstructors_RefuseATableTheRuleIsNotPinnedFor(string table)
    {
        FluentActions.Invoking(() => new CoreAncestorStampCheck(table)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new CoreAncestorStampDerivation(table)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TheIntermediateKey_LowerCasesTheTable_AndItsComparerIgnoresCase()
    {
        CoreAncestorStampCheck.IntermediateKey("SPRK_Event", SourceId).Should().Be(new IntermediateRowKey(Event, SourceId));
        IntermediateRowKey.Comparer.Equals(new("SPRK_EVENT", SourceId), new(Event, SourceId)).Should().BeTrue();
        IntermediateRowKey.Comparer.GetHashCode(new("SPRK_EVENT", SourceId))
            .Should().Be(IntermediateRowKey.Comparer.GetHashCode(new(Event, SourceId)));
        IntermediateRowKey.Comparer.Equals(new(Event, SourceId), new(Event, OtherSourceId)).Should().BeFalse();
        IntermediateRowKey.Comparer.Equals(new(Event, SourceId), new("sprk_invoice", SourceId)).Should().BeFalse();
    }

    // ── Not judged ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AnUpdateNamingNoFilingColumn_IsNotJudged_OverABadStoredRow(string table)
    {
        var stored = new (string, object?)[]
        {
            (EventSource, Ref(Event, SourceId)), (InvoiceSource, Ref("sprk_invoice", OtherSourceId)),
            (MatterColumn, Ref("sprk_matter", MatterB)),
        };
        foreach (var row in new[]
                 {
                     Update(table, [("sprk_name", "n")], stored),
                     Update(table, [("sprk_name", "n"), (MatterColumn, null), (IdColumn, " ")], stored),
                     Update(table, [("sprk_name", "n")], [], StoredColumns.Of()),
                 })
        {
            var world = new World();
            var decision = await world.Decide(table, row);

            decision.IsAccepted.Should().BeTrue();
            decision.DerivedValues.Should().BeEmpty();
            new CoreAncestorStampCheck(table).FactsNeeded(row, Context).Should().BeEmpty();
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ARowFiledNowhere_OrUnderItsOwnCoreRecord_IsAccepted_AndNothingIsFilled(string table)
    {
        foreach (var row in new[]
                 {
                     Create(table, ("sprk_name", "n")),
                     Create(table, (MatterColumn, Ref("sprk_matter", MatterA)), (ProjectColumn, Ref("sprk_project", ProjectA))),
                     Update(table, [(MatterColumn, Ref("sprk_matter", MatterB))], [(MatterColumn, Ref("sprk_matter", MatterA))]),
                 })
        {
            var decision = await new World().Decide(table, row);

            decision.IsAccepted.Should().BeTrue();
            decision.DerivedValues.Should().BeEmpty();
        }
    }

    // ── Unread and unreadable values ──────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> FilingColumns()
    {
        var data = new TheoryData<string, string>();
        foreach (var column in new[]
                 {
                     "sprk_regardinganalysis", "sprk_regardingcommunication", "sprk_regardingevent", "sprk_regardinginvoice",
                     "sprk_regardingagreement", "sprk_regardingbudget", "sprk_regardingreportcard", MatterColumn, ProjectColumn,
                     WorkAssignmentColumn, ServiceRequestColumn, "sprk_regardingcontact", "sprk_regardingorganization",
                     "sprk_regardingaccount", "sprk_regardingipright", "sprk_regardingipfamily", TypeColumn, IdColumn,
                 })
        {
            data.Add(Event, column);
        }

        foreach (var column in new[]
                 {
                     "sprk_regardinginvoice", "sprk_regardingevent", "sprk_regardinganalysis", "sprk_regardingbudget",
                     "sprk_regardingreportcard", MatterColumn, ProjectColumn, WorkAssignmentColumn, ServiceRequestColumn,
                     "sprk_regardingperson", "sprk_regardingorganization", "sprk_regardingaccount", "sprk_regardingipright",
                     "sprk_regardingipfamily", TypeColumn, IdColumn,
                     PrivateContextColumns.Matter, PrivateContextColumns.Project, PrivateContextColumns.WorkAssignment,
                 })
        {
            data.Add(Communication, column);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FilingColumns))]
    public async Task AFilingColumnThatWasNotRead_IsUndecided(string table, string unread)
    {
        var all = FilingColumns().Select(x => (Table: (string)x[0], Column: (string)x[1]))
            .Where(x => x.Table == table).Select(x => x.Column).ToList();
        var sent = unread == MatterColumn ? ProjectColumn : MatterColumn;
        var row = Update(table, [(sent, Ref("sprk_matter", MatterA))], [], StoredColumns.Of([.. all.Where(c => c != unread)]));

        await Refused(table, row, new World(), Undecided, unread);

        // Read, and empty: judged and accepted.
        var read = Update(table, [(sent, Ref("sprk_matter", MatterA))], [], StoredColumns.Of([.. all]));
        (await new World().Decide(table, read)).IsAccepted.Should().BeTrue();
    }

    public static TheoryData<string, string> Lookups()
    {
        var data = new TheoryData<string, string>();
        foreach (var x in FilingColumns())
        {
            if ((string)x[1] != TypeColumn && (string)x[1] != IdColumn
                && !RecordColumnSets.R1UnsupportedRegardingLookups[(string)x[0]].Contains((string)x[1]))
                data.Add((string)x[0], (string)x[1]);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Lookups))]
    public async Task ALookupThatIsNotAReferenceById_IsUndecided_NeverReadAsNotSet(string table, string column)
    {
        object[] values =
        [
            new EntityReference("sprk_x", new KeyAttributeCollection { { "sprk_key", "k" } }),
            new EntityReference("sprk_x", Guid.Empty),
            new EntityReference("sprk_x", SourceId) { KeyAttributes = new KeyAttributeCollection { { "sprk_key", "k" } } },
            SourceId,
            "/sprk_matters(" + SourceId.ToString("D") + ")",
        ];

        foreach (var value in values)
        {
            await Refused(table, Create(table, (column, value)), new World(), Undecided, column);
            await Refused(table, Update(table, [(column, value)], []), new World(), Undecided, column);
            // Stored, with another filing column sent.
            var sent = column == "sprk_regardingorganization" ? "sprk_regardingaccount" : "sprk_regardingorganization";
            await Refused(table, Update(table, [(sent, Ref("account", PartyId))], [(column, value)]), new World(), Undecided, column);
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void APairIdThatIsNotText_IsUndecided_AndAGuidIsReadAsItsText(string table)
    {
        var world = new World();
        var bad = Create(table, (EventSource, Ref(Event, SourceId)), (IdColumn, 5), (TypeColumn, Type(Event)));
        var guid = Create(table, (EventSource, Ref(Event, SourceId)), (IdColumn, SourceId), (TypeColumn, Type(Event)));
        world.Rows[new(Event, SourceId)] = Derived();

        world.Check(table, bad).Code.Should().Be(Undecided);
        world.Check(table, bad).Column.Should().Be(IdColumn);
        world.Check(table, guid).IsAccepted.Should().BeTrue();
    }

    // ── The classification ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task TwoIntermediates_AndNoPair_AreAmbiguous(string table)
    {
        var two = new (string, object?)[]
        {
            (EventSource, Ref(Event, SourceId)), (InvoiceSource, Ref("sprk_invoice", OtherSourceId)),
        };

        await Refused(table, Create(table, two), new World(), Ambiguous);
        await Refused(table, Update(table, two, []), new World(), Ambiguous);
        await Refused(table, Update(table, [two[1]], [two[0]]), new World(), Ambiguous);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairNamingAnotherRecordThanItsTypedLookup_IsInconsistent(string table)
    {
        var party = table == Event ? "sprk_regardingcontact" : "sprk_regardingperson";

        await Refused(table,
            Create(table, (EventSource, Ref(Event, SourceId)), (IdColumn, Text(OtherSourceId)), (TypeColumn, Type(Event))),
            new World(), Inconsistent, IdColumn);
        await Refused(table,
            Create(table, (party, Ref("contact", PartyId)), (IdColumn, Text(OtherSourceId)), (TypeColumn, Type("contact"))),
            new World(), Inconsistent, IdColumn);
        new World().Check(table,
                Create(table, (EventSource, Ref(Event, SourceId)), (IdColumn, "not-an-id"), (TypeColumn, Type(Event))))
            .Code.Should().Be(Inconsistent, "row NEW-7 refuses it first in the registry");
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairNamingAHeldCoreRecord_IsADirectLink_NothingIsFilled_AndNoIntermediateIsAsked(string table)
    {
        var world = new World();
        var row = Create(table,
            (EventSource, Ref(Event, SourceId)), (InvoiceSource, Ref("sprk_invoice", OtherSourceId)),
            (MatterColumn, Ref("sprk_matter", MatterA)), (ProjectColumn, Ref("sprk_project", ProjectA)),
            (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter")));

        var decision = await world.Decide(table, row);

        decision.IsAccepted.Should().BeTrue("the other core lookups stand beside the pair's own");
        decision.DerivedValues.Should().BeEmpty();
        world.AskedRows.Should().BeEmpty();
        world.AskedTypes.Should().Equal(TypeIds["sprk_matter"]);
    }

    // ── The pair's type agrees with the lookup that holds its id ──────────────────────────────────────────────────────

    public static TheoryData<string, string> Holders()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in new[] { Event, Communication })
        {
            foreach (var holder in new[] { "core", "intermediate", "party" })
                data.Add(table, holder);
        }

        return data;
    }

    /// <summary>The lookup that holds <see cref="SourceId"/>, and the table it is for.</summary>
    private static (string Column, string Target) Holder(string table, string holder) => holder switch
    {
        "core" => (MatterColumn, "sprk_matter"),
        "intermediate" => (EventSource, Event),
        _ => (table == Event ? "sprk_regardingcontact" : "sprk_regardingperson", "contact"),
    };

    [Theory]
    [MemberData(nameof(Holders))]
    public async Task APairTypeForAnotherTableThanTheLookupHoldingItsId_IsRefused_AndTheRightOnePasses(string table, string holder)
    {
        var (column, target) = Holder(table, holder);
        var held = (column, (object?)Ref(target, SourceId));
        var id = (IdColumn, (object?)Text(SourceId));
        var right = (TypeColumn, (object?)Type(target));
        var wrong = (TypeColumn, (object?)Type("sprk_project"));
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived();

        (await world.Decide(table, Create(table, held, id, right))).Code.Should().BeNull();
        (await world.Decide(table, Update(table, [id], [held, right]))).Code.Should().BeNull();
        (await world.Decide(table, Update(table, [right], [held, id]))).Code.Should().BeNull();

        await Refused(table, Create(table, held, id, wrong), world, Inconsistent, TypeColumn);
        await Refused(table, Update(table, [id], [held, wrong]), world, Inconsistent, TypeColumn);
        await Refused(table, Update(table, [wrong], [held, id]), world, Inconsistent, TypeColumn);

        // Through every registered entry: whichever rule answers first, a wrong type is never accepted.
        var full = await world.Full().EvaluateAsync(
            table,
            [Writers(Create(table, held, id, wrong)), Update(table, [id], [held, wrong]), Update(table, [wrong], [held, id])],
            Context);
        full[0].Code.Should().Be(Inconsistent);
        full.Should().AllSatisfy(d => d.IsAccepted.Should().BeFalse());

        // The judgment itself, whatever row NEW-7 says of a payload with one half.
        foreach (var row in new[] { Update(table, [id], [held, wrong]), Update(table, [wrong], [held, id]) })
            world.Check(table, row).Code.Should().Be(Inconsistent);
    }

    [Theory]
    [MemberData(nameof(Holders))]
    public async Task ATypeThatNamesNoKnownTable_IsUndecided_WhenALookupHoldsTheId(string table, string holder)
    {
        var (column, target) = Holder(table, holder);
        var held = (column, (object?)Ref(target, SourceId));
        var id = (IdColumn, (object?)Text(SourceId));
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived();

        await Refused(table, Create(table, held, id, (TypeColumn, Type("blank"))), world, Undecided, TypeColumn);
        await Refused(table,
            Create(table, held, id, (TypeColumn, new EntityReference("sprk_recordtype_ref", OtherSourceId))),
            world, Undecided, TypeColumn);
        new CoreAncestorStampCheck(table)
            .Check(Create(table, held, id, (TypeColumn, Type(target))), Context, ReferenceSnapshot.Empty)
            .Code.Should().Be(Undecided);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task OneOfTheLookupsHoldingTheId_BeingForTheTypesTable_IsEnough(string table)
    {
        // The same id in a source and in the matter column: the type names one of them.
        var row = Create(table,
            (EventSource, Ref(Event, SourceId)), (MatterColumn, Ref("sprk_matter", SourceId)),
            (IdColumn, Text(SourceId)), (TypeColumn, Type("sprk_matter")));

        (await new World().Decide(table, row)).Code.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AWrongType_IsReportedBeforeTheClassification(string table)
    {
        // Two sources and the pair naming one of them under the wrong type: not "ambiguous".
        var row = Create(table,
            (EventSource, Ref(Event, SourceId)), (InvoiceSource, Ref("sprk_invoice", OtherSourceId)),
            (IdColumn, Text(SourceId)), (TypeColumn, Type("sprk_budget")));

        await Refused(table, row, new World(), Inconsistent, TypeColumn);
    }

    [Fact]
    public void APrivateCommunicationsPairType_IsJudgedTheSameWay()
    {
        var row = Update(Communication,
            [(TypeColumn, Type("sprk_project"))],
            [
                (PrivateContextColumns.Matter, Ref("sprk_matter", MatterB)), (MatterColumn, Ref("sprk_matter", MatterA)),
                (IdColumn, Text(MatterA)),
            ]);

        new World().Check(Communication, row).Code.Should().Be(Inconsistent);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ARowFiledUnderAnIntermediateWithItsPair_NeedsBothFacts(string table)
    {
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA));
        var row = Create(table, (EventSource, Ref(Event, SourceId)), (IdColumn, Text(SourceId)), (TypeColumn, Type(Event)));

        var asked = new CoreAncestorStampCheck(table).FactsNeeded(row, Context).Select(r => r.Key).ToList();
        var decision = await world.Decide(table, row);

        asked.Should().BeEquivalentTo(new object[] { TypeIds[Event], new IntermediateRowKey(Event, SourceId) });
        decision.Code.Should().BeNull();
        decision.DerivedValues[MatterColumn].Should().Be(Ref("sprk_matter", MatterA));
        world.AskedTypes.Should().Equal(TypeIds[Event]);
        world.AskedRows.Should().Equal(new IntermediateRowKey(Event, SourceId));
    }

    // ── A regarding lookup the rule does not support ──────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> UnsupportedLookups()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in new[] { Event, Communication })
        {
            data.Add(table, "sprk_regardingipright");
            data.Add(table, "sprk_regardingipfamily");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(UnsupportedLookups))]
    public async Task ARowHoldingAnUnsupportedRegardingLookup_IsRefused_NeverReadAsFiledNowhere(string table, string column)
    {
        var lookup = (column, (object?)Ref(column == "sprk_regardingipfamily" ? "sprk_ipfamily" : "sprk_ipright", PartyId));
        var code = CoreAncestorStampCheck.UnsupportedRegardingTableCode;
        var matter = (MatterColumn, (object?)Ref("sprk_matter", MatterA));

        await Refused(table, Create(table, lookup), new World(), code, column);
        await Refused(table, Create(table, lookup, matter), new World(), code, column);
        await Refused(table, Update(table, [lookup], []), new World(), code, column);
        await Refused(table, Update(table, [matter], [lookup]), new World(), code, column);

        // Through every entry, so no earlier rule answers in its place.
        var decisions = await new World().Full().EvaluateAsync(
            table, [Writers(Create(table, lookup)), OwnerFixture.AsLoaded(Update(table, [lookup], []))], Context);
        decisions.Should().AllSatisfy(d =>
        {
            d.Code.Should().Be(code);
            d.Column.Should().Be(column);
        });
    }

    [Theory]
    [MemberData(nameof(UnsupportedLookups))]
    public async Task AnUnsupportedLookup_UnreadOnAJudgedUpdate_IsUndecided_AndAnUnjudgedUpdateIsAccepted(
        string table, string column)
    {
        var others = FilingColumns().Select(x => (Table: (string)x[0], Column: (string)x[1]))
            .Where(x => x.Table == table && x.Column != column).Select(x => x.Column).ToArray();

        await Refused(table,
            Update(table, [(MatterColumn, Ref("sprk_matter", MatterA))], [], StoredColumns.Of(others)),
            new World(), Undecided, column);
        (await new World().Decide(table, Update(table, [("sprk_name", "n")], [(column, Ref("sprk_ipright", PartyId))])))
            .IsAccepted.Should().BeTrue();
    }

    // ── The pair names a record no typed lookup holds ─────────────────────────────────────────────────────────────────

    public static TheoryData<string, string, string> CorePairs()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var table in new[] { Event, Communication })
        {
            data.Add(table, "sprk_matter", MatterColumn);
            data.Add(table, "sprk_project", ProjectColumn);
            data.Add(table, "sprk_workassignment", WorkAssignmentColumn);
            data.Add(table, "sprk_servicerequest", ServiceRequestColumn);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CorePairs))]
    public async Task APairNamingACoreRecord_FillsItsEmptyLookup(string table, string core, string column)
    {
        var pair = new (string, object?)[] { (IdColumn, Text(MatterA)), (TypeColumn, Type(core)) };
        foreach (var row in new[]
                 {
                     Create(table, pair),
                     Update(table, pair, []),
                     // The pair is the stored one: the payload sends only a party.
                     Update(table, [("sprk_regardingorganization", Ref("sprk_organization", PartyId))], pair),
                 })
        {
            var decision = await new World().Decide(table, row);

            decision.Code.Should().BeNull();
            decision.DerivedValues.Should().ContainSingle();
            decision.DerivedValues[column].Should().Be(Ref(core, MatterA));
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairNamingACoreRecord_BesideASourceLookup_IsFilledFirst_ThenADirectLink(string table)
    {
        var world = new World();
        world.Rows[new("sprk_invoice", OtherSourceId)] = Derived(("sprk_matter", MatterB));
        var row = Create(table,
            (InvoiceSource, Ref("sprk_invoice", OtherSourceId)), (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter")));

        var decision = await world.Decide(table, row);

        decision.Code.Should().BeNull("classified after the fill, the pair names a held record");
        decision.DerivedValues.Should().ContainSingle().Which.Value.Should().Be(Ref("sprk_matter", MatterA));
        world.AskedRows.Should().BeEmpty("no stamp is taken from the invoice");
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairNamingAnotherRecordThanItsHeldCoreLookup_IsRefused_NeverOverwritten(string table)
    {
        var pairB = new (string, object?)[] { (IdColumn, Text(MatterB)), (TypeColumn, Type("sprk_matter")) };
        var matterA = (MatterColumn, (object?)Ref("sprk_matter", MatterA));

        await Refused(table, Create(table, [.. pairB, matterA]), new World(), Mismatch, MatterColumn);
        await Refused(table, Update(table, [.. pairB, matterA], []), new World(), Mismatch, MatterColumn);

        // The held lookup is the stored one, and the payload does not send it.
        var refusal = await Refused(table, Update(table, pairB, [matterA]), new World(), StoredDiffers, MatterColumn);
        refusal.Reason.Should().Contain($"send '{MatterColumn}'");
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairNamingACoreRecord_WithAnotherCoreLookupAndItsOwnEmpty_IsRefused_NotFilled(string table)
    {
        var pair = new (string, object?)[] { (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter")) };
        var project = (ProjectColumn, (object?)Ref("sprk_project", ProjectA));

        var sent = await Refused(table, Create(table, [.. pair, project]), new World(), Mismatch, ProjectColumn);
        sent.Reason.Should().Contain($"send '{MatterColumn}' as well if both are meant").And.NotContain("again");
        var stored = await Refused(table, Update(table, pair, [project]), new World(), Mismatch, ProjectColumn);
        stored.Reason.Should().Contain($"if both are meant, send '{MatterColumn}' and send the stored '{ProjectColumn}' again too");

        // Following the advice passes.
        var matter = (MatterColumn, (object?)Ref("sprk_matter", MatterA));
        (await new World().Decide(table, Create(table, [.. pair, matter, project]))).Code.Should().BeNull();
        (await new World().Decide(table, Update(table, [.. pair, matter, project], [project]))).Code.Should().BeNull();

        // Every stored core lookup is named, so following the advice once is enough.
        var assignment = (WorkAssignmentColumn, (object?)Ref("sprk_workassignment", WorkAssignmentA));
        var two = await Refused(table, Update(table, pair, [project, assignment]), new World(), Mismatch, ProjectColumn);
        two.Reason.Should().Contain($"send the stored '{ProjectColumn}', '{WorkAssignmentColumn}' again too");
        (await new World().Decide(table, Update(table, [.. pair, matter, project, assignment], [project, assignment])))
            .Code.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairNamingARecordItsTypedLookupShouldHold_AndDoesNot_IsRefused(string table)
    {
        var party = table == Event ? "sprk_regardingcontact" : "sprk_regardingperson";
        foreach (var (target, column) in new[]
                 {
                     ("sprk_event", EventSource), ("sprk_invoice", InvoiceSource), ("sprk_budget", BudgetSource),
                     ("contact", party), ("sprk_organization", "sprk_regardingorganization"), ("account", "sprk_regardingaccount"),
                 })
        {
            var pair = new (string, object?)[] { (IdColumn, Text(PartyId)), (TypeColumn, Type(target)) };

            await Refused(table, Create(table, pair), new World(), LookupMissing, column);
            await Refused(table, Update(table, pair, []), new World(), LookupMissing, column);
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairNamingAKindOfRecordNoSupportedLookupHolds_IsRefused(string table)
    {
        foreach (var target in new[] { "sprk_document", "sprk_ipright" })
        {
            var pair = new (string, object?)[] { (IdColumn, Text(PartyId)), (TypeColumn, Type(target)) };

            await Refused(table, Create(table, pair), new World(),
                CoreAncestorStampCheck.UnsupportedRegardingTableCode, TypeColumn);
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ARecordTypeThatNamesNoTable_OrWasNotLoaded_IsUndecided(string table)
    {
        foreach (var type in new[] { Type("blank"), new EntityReference("sprk_recordtype_ref", OtherSourceId) })
        {
            var row = Create(table, (IdColumn, Text(MatterA)), (TypeColumn, type));
            await Refused(table, row, new World(), Undecided, TypeColumn);
        }

        var notLoaded = new CoreAncestorStampCheck(table).Check(
            Create(table, (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter"))), Context, ReferenceSnapshot.Empty);
        notLoaded.Code.Should().Be(Undecided);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task TheCatalogsTable_IsTrimmedAndLowerCased_AndThePairIdIsReadInAnyCase(string table)
    {
        var world = new World();
        world.Types[TypeIds["blank"]] = " SPRK_Matter ";
        world.Types[TypeIds[Event]] = " SPRK_Event ";
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA));
        var braced = "{" + SourceId.ToString("D").ToUpperInvariant() + "}";

        var filled = await world.Decide(table, Create(table, (IdColumn, braced), (TypeColumn, Type("blank"))));
        var filed = await world.Decide(table,
            Create(table, (EventSource, Ref(Event, SourceId)), (IdColumn, braced), (TypeColumn, Type(Event))));

        filled.DerivedValues[MatterColumn].Should().Be(Ref("sprk_matter", SourceId));
        filed.Code.Should().BeNull("the upper-case braced id is the source's");
        filed.DerivedValues[MatterColumn].Should().Be(Ref("sprk_matter", MatterA));
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AnAlternateKeyType_IsUndecidedOnARowFiledUnderNoIntermediate_AndNotOnOneFiledUnderOne(string table)
    {
        var byKey = new EntityReference("sprk_recordtype_ref", new KeyAttributeCollection { { "sprk_recordlogicalname", "sprk_matter" } });

        await Refused(table, Create(table, (IdColumn, Text(MatterA)), (TypeColumn, byKey)), new World(), Undecided, TypeColumn);
        await Refused(table,
            Create(table, (MatterColumn, Ref("sprk_matter", MatterA)), (IdColumn, Text(MatterA)), (TypeColumn, byKey)),
            new World(), Undecided, TypeColumn);

        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived();
        (await world.Decide(table, Create(table, (EventSource, Ref(Event, SourceId)), (IdColumn, Text(SourceId)), (TypeColumn, byKey))))
            .IsAccepted.Should().BeTrue("the id names the source; row NEW-7 refuses the type");
    }

    public static TheoryData<string, string> PairsThatAreNotWhole()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in new[] { Event, Communication })
        {
            foreach (var shape in new[] { "type only", "id only", "not an id", "zero id", "wrong type table", "alternate key" })
                data.Add(table, shape);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PairsThatAreNotWhole))]
    public async Task APairThatIsNotWhole_EndsRefusedThroughEveryEntry_OnCreateAndOnAnUpdateThatSendsIt(string table, string shape)
    {
        object type = shape == "wrong type table" ? new EntityReference("sprk_matter", MatterA)
            : shape == "alternate key"
                ? new EntityReference("sprk_recordtype_ref", new KeyAttributeCollection { { "sprk_recordlogicalname", "sprk_matter" } })
                : Type("sprk_matter");
        var id = shape == "not an id" ? "not-an-id" : shape == "zero id" ? Text(Guid.Empty) : Text(MatterA);
        (string, object?)[] pair = shape switch
        {
            "type only" => [(TypeColumn, type)],
            "id only" => [(IdColumn, id)],
            _ => [(TypeColumn, type), (IdColumn, id)],
        };
        var world = new World();

        var decisions = await world.Full().EvaluateAsync(
            table, [Writers(Create(table, pair)), OwnerFixture.AsLoaded(Update(table, pair, []))], Context);

        // Never accepted as "no filing": row NEW-7 refuses each.
        decisions.Should().AllSatisfy(d =>
        {
            d.IsAccepted.Should().BeFalse();
            d.Code.Should().StartWith("invariant.NEW-7.");
        });
    }

    // ── The record it is filed under ──────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string, string> Sources()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var table in new[] { Event, Communication })
        {
            // Not the lookups a load does not take: a row that holds one is refused (tested on its own).
            foreach (var (column, intermediate) in CoreAncestorTaxonomy.StampSourceColumns[table]
                         .Where(s => !RecordColumnSets.R1UnsupportedRegardingLookups[table].Contains(s.Column)))
                data.Add(table, column, intermediate);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task ARowFiledUnderAnIntermediate_TakesItsRoot(string table, string column, string intermediate)
    {
        var world = new World();
        world.Rows[new(intermediate, SourceId)] = Derived(("sprk_matter", MatterA), ("sprk_project", ProjectA));
        var source = (column, (object?)Ref(intermediate, SourceId));

        foreach (var row in new[] { Create(table, source), Update(table, [source], []) })
        {
            var decision = await world.Decide(table, row);

            decision.Code.Should().BeNull();
            decision.DerivedValues.Should().BeEquivalentTo(new Dictionary<string, object?>
            {
                [MatterColumn] = Ref("sprk_matter", MatterA),
                [ProjectColumn] = Ref("sprk_project", ProjectA),
            });
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ASourceThatIsNotThere_OrDoesNotSayItsRoot_OrWasNotLoaded_IsRefused(string table)
    {
        var row = Create(table, (EventSource, Ref(Event, SourceId)));

        await Refused(table, row, new World(), CoreAncestorStampCheck.SourceNotFoundCode, EventSource);

        foreach (var kind in new[] { CoreAncestorRowKind.ConflictingRoot, CoreAncestorRowKind.MoreThanOneRoot })
        {
            var world = new World();
            world.Rows[new(Event, SourceId)] = new CoreAncestorRowDerivation(kind, []);
            await Refused(table, row, world, CoreAncestorStampCheck.SourceRootUnknownCode, EventSource);
        }

        var notLoaded = new CoreAncestorStampCheck(table).Check(row, Context, ReferenceSnapshot.Empty);
        notLoaded.Code.Should().Be(Undecided);
        notLoaded.Column.Should().Be(EventSource);
    }

    [Theory]
    [InlineData(Event, CoreAncestorRowKind.PrivateMessage)]
    [InlineData(Event, CoreAncestorRowKind.NoStamp)]
    [InlineData(Communication, CoreAncestorRowKind.PrivateMessage)]
    [InlineData(Communication, CoreAncestorRowKind.NoStamp)]
    public async Task ASourceWithNoRoot_GivesNone_AndASuppliedOrStoredOneIsRefused(string table, CoreAncestorRowKind kind)
    {
        var world = new World();
        // Stamps on a private message or an empty row are never taken, whatever the fact holds.
        world.Rows[new(Event, SourceId)] = new CoreAncestorRowDerivation(
            kind, [new CoreAncestorStamp("sprk_matter", MatterColumn, MatterA)]);
        var source = (EventSource, (object?)Ref(Event, SourceId));
        var matter = (MatterColumn, (object?)Ref("sprk_matter", MatterA));

        var decision = await world.Decide(table, Create(table, source));

        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().BeEmpty();
        var supplied = await Refused(table, Create(table, source, matter), world, Mismatch, MatterColumn);
        supplied.Reason.Should().Contain("gives it none, so omit it").And.NotContain("fills").And.NotContain("clear");
        var stored = await Refused(table, Update(table, [source], [matter]), world, StoredDiffers, MatterColumn);
        stored.Reason.Should().Contain("cannot clear").And.NotContain("send");
    }

    [Fact]
    public async Task APrivateCommunication_TakesNoRoot_AndASuppliedOrStoredOneIsRefused()
    {
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA));
        var source = (EventSource, (object?)Ref(Event, SourceId));
        var marker = (PrivateContextColumns.Matter, (object?)Ref("sprk_matter", MatterB));
        var matter = (MatterColumn, (object?)Ref("sprk_matter", MatterA));

        var none = await world.Decide(Communication, Update(Communication, [source], [marker]));

        none.Code.Should().BeNull("the private message rule (270) refuses the filing; this rule derives nothing");
        none.DerivedValues.Should().BeEmpty();
        await Refused(Communication, Update(Communication, [source, matter], [marker]), world, Mismatch, MatterColumn);
        await Refused(Communication, Update(Communication, [source], [marker, matter]), world, StoredDiffers, MatterColumn);

        // Nor is one filled from a pair.
        var pair = await world.Decide(Communication,
            Update(Communication, [(IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter"))], [marker]));
        pair.DerivedValues.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ASuppliedStamp_EqualToTheRoot_IsAccepted_AndAnotherOneRefused(string table)
    {
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA), ("sprk_project", ProjectA));
        var source = (EventSource, (object?)Ref(Event, SourceId));

        var equal = await world.Decide(table, Create(table, source, (MatterColumn, Ref("sprk_matter", MatterA))));
        equal.Code.Should().BeNull();
        equal.DerivedValues.Keys.Should().Equal(ProjectColumn);

        var other = await Refused(
            table, Create(table, source, (MatterColumn, Ref("sprk_matter", MatterB))), world, Mismatch, MatterColumn);
        other.Reason.Should().Contain("omit it: Spaarke fills an empty one").And.NotContain("gives it none");
        var none = await Refused(table,
            Create(table, source, (ServiceRequestColumn, Ref("sprk_servicerequest", ServiceRequestA))),
            world, Mismatch, ServiceRequestColumn);
        none.Reason.Should().Contain("gives it none, so omit it").And.NotContain("fills");
        await Refused(table, Update(table, [source, (MatterColumn, Ref("sprk_matter", MatterB))], []), world, Mismatch, MatterColumn);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AStoredStamp_ThePayloadDoesNotReplace_MustBeTheRoot(string table)
    {
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA));
        var source = (EventSource, (object?)Ref(Event, SourceId));

        var same = await world.Decide(table, Update(table, [source], [(MatterColumn, Ref("sprk_matter", MatterA))]));
        same.Code.Should().BeNull();
        same.DerivedValues.Should().BeEmpty();

        var differs = await Refused(table, Update(table, [source], [(MatterColumn, Ref("sprk_matter", MatterB))]),
            world, StoredDiffers, MatterColumn);
        differs.Reason.Should().Contain($"send '{MatterColumn}' as well");

        // Sending it is the way through.
        (await world.Decide(table,
                Update(table, [source, (MatterColumn, Ref("sprk_matter", MatterA))], [(MatterColumn, Ref("sprk_matter", MatterB))])))
            .IsAccepted.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AnUpdateMovingTheSource_NeedsTheNewStamp(string table)
    {
        var world = new World();
        world.Rows[new(Event, OtherSourceId)] = Derived(("sprk_matter", MatterB));
        var stored = new (string, object?)[] { (EventSource, Ref(Event, SourceId)), (MatterColumn, Ref("sprk_matter", MatterA)) };
        var moved = (EventSource, (object?)Ref(Event, OtherSourceId));

        await Refused(table, Update(table, [moved], stored), world, StoredDiffers, MatterColumn);

        var sent = await world.Decide(table, Update(table, [moved, (MatterColumn, Ref("sprk_matter", MatterB))], stored));
        sent.Code.Should().BeNull();
        sent.DerivedValues.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task ACoreColumnTheSourceCannotCarry_IsLeftAlone_AndAFactStampOfThatTypeIsIgnored(string table)
    {
        // A budget names its matter or project only.
        var world = new World();
        world.Rows[new("sprk_budget", SourceId)] = Derived(("sprk_matter", MatterA), ("sprk_workassignment", WorkAssignmentA));
        var budget = (BudgetSource, (object?)Ref("sprk_budget", SourceId));

        var filled = await world.Decide(table, Create(table, budget));
        var beside = await world.Decide(table,
            Create(table, budget, (WorkAssignmentColumn, Ref("sprk_workassignment", ServiceRequestA)),
                (ServiceRequestColumn, Ref("sprk_servicerequest", ServiceRequestA))));

        filled.DerivedValues.Keys.Should().Equal(MatterColumn);
        beside.Code.Should().BeNull();
        beside.DerivedValues.Keys.Should().Equal(MatterColumn);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairNamingAParty_DoesNotHideTheOneSource(string table)
    {
        var party = table == Event ? "sprk_regardingcontact" : "sprk_regardingperson";
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA));
        var row = Create(table,
            (EventSource, Ref(Event, SourceId)), (party, Ref("contact", PartyId)),
            (IdColumn, Text(PartyId)), (TypeColumn, Type("contact")));

        var decision = await world.Decide(table, row);

        decision.Code.Should().BeNull();
        decision.DerivedValues[MatterColumn].Should().Be(Ref("sprk_matter", MatterA));
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void AStampTheTableHasNoColumnFor_IsRefused_NeverDropped(string table)
    {
        // Both tables hold all four today, so the case is built with a narrower set.
        var narrow = new[] { ProjectColumn }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        var check = new CoreAncestorStampCheck(table, narrow);
        var derivation = new CoreAncestorStampDerivation(table, narrow);
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA), ("sprk_project", ProjectA));
        var filed = Create(table, (EventSource, Ref(Event, SourceId)));
        var paired = Create(table, (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter")));

        foreach (var row in new[] { filed, paired })
        {
            var refs = world.Snapshot(check.FactsNeeded(row, Context));
            var result = check.Check(row, Context, refs);

            result.Code.Should().Be(CoreAncestorStampCheck.UnstampableCode);
            result.Column.Should().Be(MatterColumn);
            derivation.Derive(row, Context, refs).Proposed.Should().BeEmpty();
        }

        // A stamp the intermediate cannot carry is not one the row would hold, so a missing column for it is no finding.
        world.Rows[new("sprk_budget", OtherSourceId)] = Derived(("sprk_workassignment", WorkAssignmentA), ("sprk_project", ProjectA));
        var budget = Create(table, (BudgetSource, Ref("sprk_budget", OtherSourceId)));
        check.Check(budget, Context, world.Snapshot(check.FactsNeeded(budget, Context))).Code.Should().BeNull();
    }

    // ── An Update that moves the regarding pair ───────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AMovedPair_ThatLeavesAStoredCoreLookup_IsRefused_AndSendingItAgainPasses(string table)
    {
        var matter = (MatterColumn, (object?)Ref("sprk_matter", MatterA));
        (string, object?)[] stored = [matter, .. Pair("sprk_matter", MatterA)];
        (string, object?)[] toProject = [(ProjectColumn, Ref("sprk_project", ProjectA)), .. Pair("sprk_project", ProjectA)];
        (string, object?)[] toContact = [(Contact(table), Ref("contact", PartyId)), .. Pair("contact", PartyId)];

        foreach (var payload in new[] { toProject, toContact })
        {
            var refusal = await Refused(table, Update(table, payload, stored), new World(), StoredDiffers, MatterColumn);
            refusal.Reason.Should().Contain($"'{MatterColumn}'").And.Contain($"'{IdColumn}'")
                .And.Contain("another regarding record").And.Contain("send that lookup again")
                .And.Contain("outside the load").And.Contain("a load never clears a value");
            // Through every entry, slice 4e's rule answers first: a load moves no stored row.
            (await new World().Full().EvaluateAsync(table, [OwnerFixture.AsLoaded(Update(table, payload, stored))], Context))
                .Single().Code.Should().Be(FilingNotMovedCheck.ReparentCode);

            var again = await new World().Decide(table, Update(table, [.. payload, matter], stored));
            again.Code.Should().BeNull();
            again.DerivedValues.Should().BeEmpty();

            // A null or blank value is not supplied: the writer drops it, so the stored lookup stays.
            foreach (var empty in new object?[] { null, "  " })
            {
                await Refused(table, Update(table, [.. payload, (MatterColumn, empty)], stored),
                    new World(), StoredDiffers, MatterColumn);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AStoredCoreLookupWithNoStoredPair_IsRefused_WhenAPairIsSent(string table)
    {
        var invoice = (InvoiceSource, (object?)Ref("sprk_invoice", OtherSourceId));
        (string, object?)[] payload = [invoice, .. Pair("sprk_invoice", OtherSourceId)];
        foreach (var (column, target, id) in new[]
                 {
                     (WorkAssignmentColumn, "sprk_workassignment", WorkAssignmentA),
                     (ServiceRequestColumn, "sprk_servicerequest", ServiceRequestA),
                 })
        {
            var held = (column, (object?)Ref(target, id));
            var world = new World();
            // Even a stored lookup that is the new source's own root is sent again.
            world.Rows[new("sprk_invoice", OtherSourceId)] = Derived((target, id));

            await Refused(table, Update(table, payload, [held]), world, StoredDiffers, column);
            (await world.Decide(table, Update(table, [.. payload, held], [held]))).Code.Should().BeNull();
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AMovedPair_ThatLeavesACoreCopyOfTheStoredSource_IsRefused(string table)
    {
        var source = (EventSource, (object?)Ref(Event, SourceId));
        var oldMatter = (MatterColumn, (object?)Ref("sprk_matter", MatterB));
        var project = (ProjectColumn, (object?)Ref("sprk_project", ProjectA));
        (string, object?)[] payload = [(MatterColumn, Ref("sprk_matter", MatterA)), .. Pair("sprk_matter", MatterA)];

        foreach (var stored in new (string, object?)[][]
                 {
                     [source, oldMatter, project],
                     [source, oldMatter, project, .. Pair(Event, SourceId)],
                 })
        {
            await Refused(table, Update(table, payload, stored), new World(), StoredDiffers, ProjectColumn);
            (await new World().Decide(table, Update(table, [.. payload, project], stored))).Code.Should().BeNull();
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task TheFirstCoreColumnLeftBehind_IsReported(string table)
    {
        (string, object?)[] stored =
        [
            (MatterColumn, Ref("sprk_matter", MatterA)), (ProjectColumn, Ref("sprk_project", ProjectA)),
            .. Pair("sprk_matter", MatterA),
        ];

        await Refused(table,
            Update(table, [(Contact(table), Ref("contact", PartyId)), .. Pair("contact", PartyId)], stored),
            new World(), StoredDiffers, ProjectColumn);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AMovedSourcePair_NeedsEveryStoredCoreLookupSentAgain_EvenOneTheNewSourceGives(string table)
    {
        var world = new World();
        world.Rows[new(Event, OtherSourceId)] = Derived(("sprk_matter", MatterA));
        var matter = (MatterColumn, (object?)Ref("sprk_matter", MatterA));
        (string, object?)[] stored = [(EventSource, Ref(Event, SourceId)), matter, .. Pair(Event, SourceId)];
        (string, object?)[] moved = [(EventSource, Ref(Event, OtherSourceId)), .. Pair(Event, OtherSourceId)];

        await Refused(table, Update(table, moved, stored), world, StoredDiffers, MatterColumn);

        var sent = await world.Decide(table, Update(table, [.. moved, matter], stored));
        sent.Code.Should().BeNull();
        sent.DerivedValues.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task APairThatDoesNotMove_AndACreate_LeaveTheOtherCoreLookupsAlone(string table)
    {
        var matter = (MatterColumn, (object?)Ref("sprk_matter", MatterA));
        var project = (ProjectColumn, (object?)Ref("sprk_project", ProjectA));
        (string, object?)[] stored = [matter, project, .. Pair("sprk_matter", MatterA)];
        var braced = "{" + MatterA.ToString("D").ToUpperInvariant() + "}";

        foreach (var row in new[]
                 {
                     Update(table, [(Contact(table), Ref("contact", PartyId))], stored),
                     Update(table, Pair("sprk_matter", MatterA), stored),
                     Update(table, [(IdColumn, braced)], stored),
                     Create(table, [matter, project, .. Pair("sprk_matter", MatterA)]),
                     Create(table, Pair("sprk_matter", MatterA)),
                 })
        {
            (await new World().Decide(table, row)).Code.Should().BeNull();
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AStoredPairIdThatIsNotAnId_IsAnotherRecord_AndOneThatWasNotRead_IsUndecided(string table)
    {
        var matter = (MatterColumn, (object?)Ref("sprk_matter", MatterA));
        (string, object?)[] payload = [(ProjectColumn, Ref("sprk_project", ProjectA)), .. Pair("sprk_project", ProjectA)];
        var read = FilingColumns().Select(x => (Table: (string)x[0], Column: (string)x[1]))
            .Where(x => x.Table == table && x.Column != IdColumn).Select(x => x.Column).ToArray();

        await Refused(table, Update(table, payload, [matter, (IdColumn, "not-an-id")]), new World(), StoredDiffers, MatterColumn);
        await Refused(table, Update(table, payload, [matter], StoredColumns.Of(read)), new World(), Undecided, IdColumn);
        (await new World().Decide(table, Update(table, payload, [], StoredColumns.Of(read)))).Code.Should().BeNull();
    }

    // ── A stored pair that is not whole ───────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> StoredHalves()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in new[] { Event, Communication })
        {
            foreach (var shape in new[] { "id only", "type only", "not an id" })
                data.Add(table, shape);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(StoredHalves))]
    public async Task AJudgedUpdateOverAStoredPairThatIsNotWhole_IsUndecided_UnlessThePayloadCompletesIt(
        string table, string shape)
    {
        var id = (IdColumn, (object?)Text(MatterA));
        var type = (TypeColumn, (object?)Type("sprk_matter"));
        (string, object?)[] stored = shape switch
        {
            "id only" => [id],
            "type only" => [type],
            _ => [(IdColumn, "not-an-id"), type],
        };
        var fault = shape == "id only" ? TypeColumn : IdColumn;
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA));

        foreach (var payload in new (string, object?)[][]
                 {
                     [(Contact(table), Ref("contact", PartyId))],
                     [(EventSource, Ref(Event, SourceId))],
                     [(MatterColumn, Ref("sprk_matter", MatterA))],
                 })
        {
            var row = Update(table, payload, stored);

            await Refused(table, row, world, Undecided, fault);
            new CoreAncestorStampCheck(table).FactsNeeded(row, Context).Should().BeEmpty();
            (await world.Full().EvaluateAsync(table, [OwnerFixture.AsLoaded(row)], Context)).Single().Code.Should().Be(Undecided);
        }

        // Completed by the payload, by both halves or by the one that is missing: judged as a whole pair.
        (string, object?)[] half = shape == "id only" ? [type] : [id];
        foreach (var payload in new[] { Pair("sprk_matter", MatterA), half })
        {
            var decision = await world.Decide(table, Update(table, payload, stored));

            decision.Code.Should().BeNull();
            decision.DerivedValues[MatterColumn].Should().Be(Ref("sprk_matter", MatterA));
        }

        // Not judged without a filing column; a Create's pair is row NEW-7's.
        (await world.Decide(table, Update(table, [("sprk_name", "n")], stored))).Code.Should().BeNull();
        world.Check(table, Create(table, stored)).Code.Should().BeNull();
    }

    // ── Facts ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public void TheFactsAsked_AreTheFactsRead(string table)
    {
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA));
        var source = (EventSource, (object?)Ref(Event, SourceId));
        var check = new CoreAncestorStampCheck(table);
        var derivation = new CoreAncestorStampDerivation(table);
        var rows = new[]
        {
            Create(table, source),
            Create(table, (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter"))),
            Create(table, source, (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter"))),
            Create(table, source, (IdColumn, Text(OtherSourceId)), (TypeColumn, Type(Event))),
            Create(table, source, (IdColumn, Text(SourceId)), (TypeColumn, Type(Event))),
            Create(table, source, (InvoiceSource, Ref("sprk_invoice", OtherSourceId))),
            Create(table, (MatterColumn, Ref("sprk_matter", MatterA))),
            Update(table, [source], [], StoredColumns.Of()),
            Update(table, [("sprk_name", "n")], [source]),
        };

        foreach (var row in rows)
        {
            var asked = check.FactsNeeded(row, Context).Select(r => (r.Kind.Name, r.Key)).ToList();
            var recording = new Recording(world.Snapshot(check.FactsNeeded(row, Context)));
            check.Check(row, Context, recording);

            recording.Read.Distinct().Should().BeEquivalentTo(asked);
            derivation.FactsNeeded(row, Context).Select(r => (r.Kind.Name, r.Key)).Should().Equal(asked);
        }
    }

    [Fact]
    public async Task ThroughTheRegistry_EachFactIsLoadedOnce_AndWithNoLoaderTheRowIsUndecided()
    {
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(("sprk_matter", MatterA));
        var filed = Create(Event, (EventSource, Ref(Event, SourceId)));
        var paired = Create(Event, (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter")));

        await world.Row4().EvaluateAsync(Event, [filed, filed, paired, paired], Context);

        world.AskedRows.Should().Equal(new IntermediateRowKey(Event, SourceId));
        world.AskedTypes.Should().Equal(TypeIds["sprk_matter"]);
        var none = new RecordInvariantRegistry(
            RecordInvariants.Entries.Where(e => e.Invariant is CoreAncestorStampCheck or CoreAncestorStampDerivation), []);
        (await none.EvaluateAsync(Event, [filed, paired], Context)).Select(d => d.Code).Should().Equal(Undecided, Undecided);
    }

    // ── Through every registered entry ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task EveryCoreColumn_IsDerivedThroughEveryEntry_Undeclared(string table)
    {
        var world = new World();
        world.Rows[new(Event, SourceId)] = Derived(
            ("sprk_matter", MatterA), ("sprk_project", ProjectA),
            ("sprk_workassignment", WorkAssignmentA), ("sprk_servicerequest", ServiceRequestA));

        var decision = (await world.Full().EvaluateAsync(
            table, [Writers(Create(table, (EventSource, Ref(Event, SourceId))))], Context)).Single();

        // The registry's derived-key judgment (rows 1 and 2) accepts each, and no derivation declares any.
        decision.Code.Should().BeNull();
        decision.DerivedValues.Keys.Except(new InheritedAccessPermissionDerivation(table).DerivesServerOwnedColumns).Should()
            .BeEquivalentTo(RecordColumnSets.R1CoreAncestorColumns[table]);
        new CoreAncestorStampDerivation(table).As<IRowDerivation>().DerivesServerOwnedColumns.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task AFilledValue_IsOnTheRowTheLaterChecksSee_AndInTheDecision(string table)
    {
        var later = new Captures();
        var world = new World();
        var registry = new RecordInvariantRegistry(
            RecordInvariants.Entries.Append(new InvariantEntry(table, 400, later)), world.Loaders);

        var decision = (await registry.EvaluateAsync(
            table, [Writers(Create(table, (IdColumn, Text(MatterA)), (TypeColumn, Type("sprk_matter"))))], Context)).Single();

        decision.Code.Should().BeNull();
        decision.DerivedValues[MatterColumn].Should().Be(Ref("sprk_matter", MatterA));
        later.Seen!.Row.GetAttributeValue<EntityReference>(MatterColumn).Should().Be(Ref("sprk_matter", MatterA));
    }

    [Fact]
    public async Task ARefusedRow_KeepsTheEarlierRowsCodes()
    {
        var ambiguous = new (string, object?)[]
        {
            (EventSource, Ref(Event, SourceId)), (InvoiceSource, Ref("sprk_invoice", OtherSourceId)),
        };

        var decisions = await new World().Full().EvaluateAsync(
            Communication,
            [
                Writers(Create(Communication, [.. ambiguous, ("createdon", DateTime.UtcNow)])),
                Writers(Create(Communication, [.. ambiguous, ("sprk_isinternalonly", true)])),
                Writers(Create(Communication, [.. ambiguous, (TypeColumn, Type(Event))])),
                Writers(Create(Communication, ambiguous)),
            ],
            Context);

        decisions.Select(d => d.Code).Should().Equal(
            ServerOwnedColumnRule.BlockedColumnCode, AppOnlyColumnRule.Codes.AccessColumn,
            TypeOnlyRegardingPairCheck.TypeOnlyPairCode, Ambiguous);
    }

    // ── Parity with the BFF's plan ────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task TheDerivedValues_AreWhatTheBffPlansForARowWithNoStamp(string table, string column, string intermediate)
    {
        (string, Guid)[] roots =
        [
            ("sprk_matter", MatterA), ("sprk_project", ProjectA),
            ("sprk_workassignment", WorkAssignmentA), ("sprk_servicerequest", ServiceRequestA),
        ];
        var carriable = CoreAncestorTaxonomy.CarriableRootTypes(intermediate);
        var fromItsColumns = Derived([.. roots.Where(r => carriable.Contains(r.Item1))]);
        var rows = new[]
        {
            fromItsColumns,
            Derived(roots),
            new CoreAncestorRowDerivation(CoreAncestorRowKind.NoStamp, []),
            new CoreAncestorRowDerivation(CoreAncestorRowKind.PrivateMessage, []),
        };

        foreach (var root in rows)
        {
            var world = new World();
            world.Rows[new(intermediate, SourceId)] = root;
            var row = Create(table, (column, Ref(intermediate, SourceId)));

            var planned = CoreAncestorRestamper.PlanStamp(
                row.Row, carriable, root.Stamps, RecordColumnSets.R1CoreAncestorColumns[table]);
            var decision = await world.Decide(table, row);

            decision.Code.Should().BeNull();
            decision.DerivedValues.Should().BeEquivalentTo(
                (planned ?? []).ToDictionary(p => p.Key, p => (object?)p.Value));
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static EntityReference Ref(string table, Guid id) => new(table, id);

    private static EntityReference Type(string table) => new("sprk_recordtype_ref", TypeIds[table]);

    private static (string, object?)[] Pair(string target, Guid id) => [(IdColumn, Text(id)), (TypeColumn, Type(target))];

    private static string Contact(string table) => table == Event ? "sprk_regardingcontact" : "sprk_regardingperson";

    private static string Text(Guid id) => id.ToString("D");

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

    /// <summary>The Create seam's row for a run over every entry.</summary>
    private static InvariantRow Writers(InvariantRow row) =>
        RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(row with
        {
            SuppliedColumns = row.Row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        }));

    private static CoreAncestorRowDerivation Derived(params (string Root, Guid Id)[] roots) =>
        new(CoreAncestorRowKind.Derived,
            roots.Select(r => new CoreAncestorStamp(r.Root, CoreAncestorTaxonomy.StampColumnFor(r.Root), r.Id)).ToArray())
        {
            RowVersion = OwnerFixture.ParentVersion,
        };

    /// <summary>Refused with the code (and column) by the two entries; the derivation proposes nothing and does not reject; the
    /// reason names no id and no table of a record type.</summary>
    private static async Task<InvariantRowDecision> Refused(
        string table, InvariantRow row, World world, string code, string? column = null)
    {
        var decision = await world.Decide(table, row);

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(code);
        if (column is not null)
            decision.Column.Should().Be(column);
        var derivation = new CoreAncestorStampDerivation(table);
        var result = derivation.Derive(row, Context, world.Snapshot(derivation.FactsNeeded(row, Context)));
        result.IsRejected.Should().BeFalse("the derivation never rejects");
        result.Proposed.Should().BeEmpty();
        foreach (var id in new[] { MatterA, MatterB, ProjectA, SourceId, OtherSourceId, PartyId })
            decision.Reason.Should().NotContainEquivalentOf(id.ToString("D")).And.NotContainEquivalentOf(id.ToString("N"));
        decision.Reason.Should().NotContain("sprk_matter").And.NotContain("sprk_document").And.NotContain("sprk_ipright");
        return decision;
    }

    private sealed class World
    {
        private readonly List<Guid> _askedTypes = [];
        private readonly List<IntermediateRowKey> _askedRows = [];

        public Dictionary<Guid, string> Types { get; } =
            TypeIds.ToDictionary(t => t.Value, t => t.Key == "blank" ? "  " : t.Key);

        public Dictionary<IntermediateRowKey, CoreAncestorRowDerivation> Rows { get; } = new(IntermediateRowKey.Comparer);

        public IReadOnlyList<Guid> AskedTypes => _askedTypes;

        public IReadOnlyList<IntermediateRowKey> AskedRows => _askedRows;

        public IReferenceFactLoader[] Loaders =>
            [RecordNumberFixture.NoNumberTaken, RecordNumberFixture.EveryParentStandard, new TypeLoader(this), new RowLoader(this), .. OwnerFixture.Loaders(Types, Rows)];

        public RecordInvariantRegistry Row4() => new(
            RecordInvariants.Entries.Where(e => e.Invariant is CoreAncestorStampCheck or CoreAncestorStampDerivation), Loaders);

        public RecordInvariantRegistry Full() => new(RecordInvariants.Entries, Loaders);

        public async Task<InvariantRowDecision> Decide(string table, InvariantRow row) =>
            (await Row4().EvaluateAsync(table, [row], Context)).Single();

        public CheckResult Check(string table, InvariantRow row)
        {
            var check = new CoreAncestorStampCheck(table);
            return check.Check(row, Context, Snapshot(check.FactsNeeded(row, Context)));
        }

        public IReferenceSnapshot Snapshot(IEnumerable<ReferenceFactRequest> requests)
        {
            var asked = requests.ToList();
            return new ReferenceSnapshot.Builder()
                .AddLoaded(RegardingRecordUrlCheck.RecordTypeTable,
                    asked.Where(r => r.Kind == RegardingRecordUrlCheck.RecordTypeTable).Select(r => (Guid)r.Key), Types)
                .AddLoaded(CoreAncestorStampCheck.IntermediateRow,
                    asked.Where(r => r.Kind == CoreAncestorStampCheck.IntermediateRow).Select(r => (IntermediateRowKey)r.Key), Rows)
                .Build();
        }

        private sealed class TypeLoader(World world) : ReferenceFactLoader<Guid, string>
        {
            public override ReferenceFactKind<Guid, string> Kind => RegardingRecordUrlCheck.RecordTypeTable;

            protected override Task<IReadOnlyDictionary<Guid, string>> LoadAsync(
                IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
            {
                world._askedTypes.AddRange(keys);
                return Task.FromResult<IReadOnlyDictionary<Guid, string>>(world.Types);
            }
        }

        private sealed class RowLoader(World world) : ReferenceFactLoader<IntermediateRowKey, CoreAncestorRowDerivation>
        {
            public override ReferenceFactKind<IntermediateRowKey, CoreAncestorRowDerivation> Kind =>
                CoreAncestorStampCheck.IntermediateRow;

            protected override Task<IReadOnlyDictionary<IntermediateRowKey, CoreAncestorRowDerivation>> LoadAsync(
                IReadOnlyCollection<IntermediateRowKey> keys, InvariantWriteContext context, CancellationToken ct)
            {
                world._askedRows.AddRange(keys);
                return Task.FromResult<IReadOnlyDictionary<IntermediateRowKey, CoreAncestorRowDerivation>>(world.Rows);
            }
        }
    }

    private sealed class Recording(IReferenceSnapshot inner) : IReferenceSnapshot
    {
        public List<(string Name, object Key)> Read { get; } = [];

        public FactLookup<TValue> Lookup<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, TKey key)
            where TKey : notnull
        {
            Read.Add((kind.Name, key));
            return inner.Lookup(kind, key);
        }
    }

    private sealed class Captures : IRowCheck
    {
        public InvariantRow? Seen { get; private set; }

        public string Name => "captures";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
        {
            Seen = row;
            return CheckResult.Accept;
        }
    }
}
