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
/// "A private message is never filed" on the bulk path (<see cref="PrivateMessageNeverFiledCheck"/>, data-onboarding task 015
/// slice 4d-2): the filing columns pinned against the BFF's, the must-fire and must-not-fire cases, and its place among the
/// registered entries.
/// </summary>
/// <remarks>Pure functions and an in-memory registry: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class PrivateMessageNeverFiledCheckTests
{
    private const string Communication = "sprk_communication";
    private const string Marker = PrivateContextColumns.Matter;
    private const string Filed = PrivateContextReference.NotFileableCode;
    private const string Undecided = PrivateMessageNeverFiledCheck.UndecidedCode;
    private const string Reason = "A private message cannot be filed.";

    private static readonly Guid Record = Guid.Parse("a0000000-0000-0000-0000-00000000000a");

    private static readonly InvariantWriteContext Context = RecordNumberFixture.Context;

    public static TheoryData<string> Filing() => new()
    {
        "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingworkassignment", "sprk_regardingservicerequest",
        "sprk_regardinganalysis", "sprk_regardingbudget", "sprk_regardingevent", "sprk_regardinginvoice",
        "sprk_regardingreportcard", "sprk_regardingipright", "sprk_regardingipfamily", "sprk_regardingperson", "sprk_regardingorganization",
        "sprk_regardingaccount",
        "sprk_regardingrecordid", "sprk_regardingrecordtype", "sprk_regardingrecordname", "sprk_regardingrecordnumber",
        "sprk_regardingrecordurl",
    };

    // ── Shared data, pinned ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheFilingColumns_AreTheBffs_PartiesAndDisplayColumnsIncluded_AndNeverTheThread()
    {
        RecordColumnSets.CommunicationFilingColumns.Should().BeEquivalentTo(
            DirectMessageOwnerStep.PrivateFilingColumns.Concat(DirectMessageOwnerStep.PrivateDisplayColumns));
        RecordColumnSets.CommunicationFilingColumns.Should().BeEquivalentTo(Filing().Select(x => (string)x[0]));
        RecordColumnSets.CommunicationFilingColumns.Should().NotContain("sprk_communicationthread")
            .And.NotContain(PrivateContextColumns.All);
        RecordColumnSets.CommunicationFilingColumns.Comparer.Should().BeSameAs(StringComparer.OrdinalIgnoreCase);

        // Every typed lookup the stamp rule reads is a filing.
        RecordColumnSets.CommunicationFilingColumns.Should().Contain(
            CoreAncestorTaxonomy.StampSourceColumns[Communication].Select(s => s.Column)
                .Concat(CoreAncestorTaxonomy.PartyRegardingColumnNames(Communication))
                .Concat(RecordColumnSets.CommunicationCoreAncestorColumns));
    }

    [Fact]
    public void TheCodesNameAndOrder_AreStable_AndTheCodeIsTheBffs()
    {
        PrivateContextReference.NotFileableCode.Should().Be("sdap.communication.private.not_fileable")
            .And.Be(RecordOwnerRefusal.PrivateMessageNotFileable);
        PrivateMessageNeverFiledCheck.UndecidedCode.Should().Be("invariant.private_message.undecided");
        PrivateMessageNeverFiledCheck.InvariantName.Should().Be("PrivateMessageNeverFiled");
        PrivateMessageNeverFiledCheck.Order.Should().Be(270);
    }

    [Fact]
    public void ItIsRegisteredForTheCommunicationOnly_AfterTheStampBeforeTheLevel()
    {
        var entry = RecordInvariants.Entries.Should()
            .ContainSingle(e => e.Invariant is PrivateMessageNeverFiledCheck).Subject;

        entry.TableLogicalName.Should().Be(Communication);
        entry.Order.Should().Be(270);
        entry.Order.Should().BeGreaterThan(CoreAncestorStampCheck.Order).And.BeLessThan(InheritedAccessPermissionCheck.Order);
    }

    // ── Each filing alone ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Filing))]
    public void APrivateMessageWithOneFiling_IsRefused_OnCreateAndBothWaysOnUpdate(string column)
    {
        var marker = (Marker, (object?)Ref());
        var filing = (column, Value(column));

        foreach (var row in new[]
                 {
                     Create(marker, filing),
                     Update([filing], [marker]),
                     Update([marker], [filing]),
                     Update([marker, filing], []),
                 })
        {
            var result = Check(row);

            result.Code.Should().Be(Filed);
            result.Column.Should().Be(column);
            result.Reason.Should().Be(Reason);
        }
    }

    [Theory]
    [MemberData(nameof(Filing))]
    public void TheSameFiling_OnAMessageThatIsNotPrivate_IsAccepted(string column)
    {
        var filing = (column, Value(column));

        Check(Create(filing)).IsAccepted.Should().BeTrue();
        Check(Update([filing], [])).IsAccepted.Should().BeTrue();
        Check(Create((Marker, new EntityReference("sprk_matter", Guid.Empty)), filing)).IsAccepted.Should().BeTrue();
    }

    [Theory]
    [InlineData(PrivateContextColumns.Matter)]
    [InlineData(PrivateContextColumns.Project)]
    [InlineData(PrivateContextColumns.WorkAssignment)]
    public void EachReferenceColumn_MakesTheMessagePrivate(string marker) =>
        Check(Create((marker, Ref()), ("sprk_regardingmatter", Ref()))).Code.Should().Be(Filed);

    [Fact]
    public void AMessageThatIsNotFiled_IsAccepted_AndTheThreadIsNotAFiling()
    {
        var marker = (Marker, (object?)Ref());
        var thread = ("sprk_communicationthread", (object?)Ref());

        Check(Create(marker, thread, ("sprk_name", "n"), ("sprk_regardingrecordid", " "))).IsAccepted.Should().BeTrue();
        Check(Update([marker], [thread])).IsAccepted.Should().BeTrue();
        Check(Update([thread], [marker])).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void AnUpdateNamingNeitherAReferenceNorAFiling_IsNotJudged() =>
        Check(Update(
                [("sprk_name", "n"), (Marker, null)],
                [(Marker, Ref()), ("sprk_regardingmatter", Ref())]))
            .IsAccepted.Should().BeTrue();

    // ── Undecided ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AnUnreadReference_WithAFiling_IsUndecided()
    {
        var row = Update([("sprk_regardingmatter", Ref())], [], ReadAllBut(Marker));

        ShouldBeUndecided(Check(row), Marker);
    }

    [Fact]
    public void AnUnreadFiling_OnAPrivateMessage_IsUndecided()
    {
        var row = Update([(Marker, Ref())], [], ReadAllBut("sprk_regardingperson"));

        ShouldBeUndecided(Check(row), "sprk_regardingperson");
    }

    [Fact]
    public void APrivateReferenceAndAFiling_AreRefusedAsFiled_WhateverElseWasNotRead()
    {
        var row = Update(
            [(Marker, Ref()), ("sprk_regardingperson", Ref())], [],
            StoredColumns.Of());

        Check(row).Code.Should().Be(Filed);
    }

    [Fact]
    public void AMessageKnownToHaveNoFiling_IsAccepted_WhateverItsReferenceSays()
    {
        var read = ReadAllBut(PrivateContextColumns.All.ToArray());

        Check(Update([(Marker, ByKey())], [], StoredColumns.All)).IsAccepted.Should().BeTrue();
        Check(Update([(Marker, Ref())], [], read)).IsAccepted.Should().BeTrue();
        Check(Create((Marker, ByKey()))).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void AMessageKnownNotToBePrivate_IsAccepted_WhateverFilingWasNotRead() =>
        Check(Update([("sprk_regardingmatter", Ref())], [], ReadAllBut("sprk_regardingperson"))).IsAccepted.Should().BeTrue();

    [Fact]
    public void AReferenceBoundByAlternateKey_WithAFiling_IsRefusedAsFiled()
    {
        Check(Create((Marker, ByKey()), ("sprk_regardingmatter", Ref()))).Code.Should().Be(Filed);
        Check(Update([(Marker, ByKey())], [("sprk_regardingmatter", Ref())])).Code.Should().Be(Filed);
        Check(Update([("sprk_regardingmatter", Ref())], [(Marker, ByKey())])).Code.Should().Be(Filed);
    }

    // ── Through the registry over RecordInvariants.Entries ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACreateNamingAReferenceColumn_IsAnsweredByTheColumnRulesFirst()
    {
        var row = Create((Marker, Ref()), ("sprk_regardingperson", Ref()));

        var decision = await Decide(Writers(row));
        var rowTwo = new AccessColumnsCheck(Communication, RecordColumnSets.R1TableColumnPolicies[Communication])
            .Check(Writers(row), Context, ReferenceSnapshot.Empty);

        // Row 1 (the reference columns are server-owned) answers; row 2 refuses it as well, before this rule.
        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decision.Column.Should().Be(Marker);
        rowTwo.Code.Should().Be(AppOnlyColumnRule.Codes.BffOwnedCommunication);
    }

    [Fact]
    public async Task AnUpdateFilingAStoredPrivateMessage_IsRefused_AndOneThatDoesNotIsAccepted()
    {
        var filing = await Decide(Update([("sprk_regardingperson", Ref("contact"))], [(Marker, Ref())]));
        var ordinary = await Decide(Update([("sprk_name", "n")], [(Marker, Ref())]));

        filing.Code.Should().Be(Filed);
        filing.Reason.Should().Be(Reason);
        ordinary.IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task AStoredPrivateMessage_SentAStamp_IsRefused()
    {
        var decision = await Decide(Update([("sprk_regardingmatter", Ref())], [(Marker, Ref())]));

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(Filed);
    }

    [Theory]
    [InlineData("sprk_regardingipright", "sprk_ipright")]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    public async Task AStoredPrivateMessage_SentAnIpLookup_IsRefused_ByTheStampRule(string column, string target)
    {
        var decision = await Decide(Update([(column, Ref(target))], [(Marker, Ref())]));

        decision.Code.Should().Be(CoreAncestorStampCheck.UnsupportedRegardingTableCode);
        decision.Column.Should().Be(column);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static EntityReference Ref(string table = "sprk_matter") => new(table, Record);

    private static EntityReference ByKey() =>
        new("sprk_matter", new KeyAttributeCollection { { "sprk_matternumber", "n" } });

    private static object Value(string column) => column switch
    {
        "sprk_regardingrecordid" => Record.ToString("D"),
        "sprk_regardingrecordname" or "sprk_regardingrecordnumber" or "sprk_regardingrecordurl" => "text",
        "sprk_regardingrecordtype" => Ref("sprk_recordtype_ref"),
        _ => Ref(),
    };

    private static Entity Row((string Column, object? Value)[] values)
    {
        var row = new Entity(Communication);
        foreach (var (column, value) in values)
            row[column] = value;
        return row;
    }

    private static InvariantRow Create(params (string, object?)[] values) => new(Row(values), InvariantOperation.Create);

    private static InvariantRow Update((string, object?)[] payload, (string, object?)[] stored, StoredColumns? read = null)
    {
        var held = Row(stored);
        held.Id = Guid.Parse("90000000-0000-0000-0000-000000000009");
        return new(Row(payload), InvariantOperation.Update(held, read ?? StoredColumns.All));
    }

    private static StoredColumns ReadAllBut(params string[] unread) => StoredColumns.Of(
        [.. RecordColumnSets.CommunicationFilingColumns.Concat(PrivateContextColumns.All).Except(unread)]);

    private static InvariantRow Writers(InvariantRow row) => RecordNumberFixture.WithOwnerBind(row with
    {
        SuppliedColumns = row.Row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
    });

    private static CheckResult Check(InvariantRow row) =>
        new PrivateMessageNeverFiledCheck().Check(row, Context, ReferenceSnapshot.Empty);

    private static async Task<InvariantRowDecision> Decide(InvariantRow row) =>
        (await RecordNumberFixture.Registry.EvaluateAsync(Communication, [OwnerFixture.AsLoaded(row)], Context)).Single();

    private static void ShouldBeUndecided(CheckResult result, string column)
    {
        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(Undecided);
        result.Column.Should().Be(column);
        result.Reason.Should().NotContainEquivalentOf(Record.ToString("D"));
    }
}
