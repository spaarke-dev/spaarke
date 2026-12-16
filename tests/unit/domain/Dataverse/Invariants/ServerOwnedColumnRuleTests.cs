using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 1's pure rule (<see cref="ServerOwnedColumnRule"/>, data-onboarding task 015 step 4a): its order, its
/// <c>numberAllowed</c> parameter, and the shared copies of the BFF helpers it reads, each pinned equal to its original.
/// </summary>
/// <remarks>Pure functions, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class ServerOwnedColumnRuleTests
{
    private static readonly TableColumnPolicy Matter = RecordColumnSets.R1TableColumnPolicies["sprk_matter"];
    private static readonly TableColumnPolicy Event = RecordColumnSets.R1TableColumnPolicies["sprk_event"];
    private static readonly TableColumnPolicy Communication = RecordColumnSets.R1TableColumnPolicies["sprk_communication"];

    // ── Order ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TableOwned_IsAskedBeforeTheCommonSet_WhateverThePayloadOrder()
    {
        var hit = ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_matter", Matter, ["createdon", "SPRK_ContainerId"], numberAllowed: false);

        hit.Should().Be(new ServerOwnedColumnHit("SPRK_ContainerId", ServerOwnedColumnReason.TableOwned), "the key is answered as given");
    }

    [Fact]
    public void TheNumber_IsRefusedWithTheTableOwnedColumns_WhenNotAllowed()
    {
        var hit = ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_matter", Matter, ["createdon", "sprk_MatterNumber"], numberAllowed: false);

        hit.Should().Be(new ServerOwnedColumnHit("sprk_MatterNumber", ServerOwnedColumnReason.Number));
    }

    [Fact]
    public void TheNumber_IsSkipped_WhenAllowed_AndTheNextStepAnswers()
    {
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_matter", Matter, ["sprk_matternumber"], numberAllowed: true).Should().BeNull();
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_matter", Matter, ["sprk_matternumber", "createdon"], numberAllowed: true)
            .Should().Be(new ServerOwnedColumnHit("createdon", ServerOwnedColumnReason.Common));
    }

    [Theory]
    [InlineData("ownerid", ServerOwnedColumnReason.Common)]
    [InlineData("ModifiedOn", ServerOwnedColumnReason.Common)]
    [InlineData("sprk_createdbyperson", ServerOwnedColumnReason.CreatorPerson)]
    [InlineData("_sprk_createdbyperson_value", ServerOwnedColumnReason.CreatorPerson)]
    [InlineData("sprk_CreatedByPerson@odata.bind", ServerOwnedColumnReason.CreatorPerson)]
    [InlineData(" sprk_createdbyperson ", ServerOwnedColumnReason.CreatorPerson)]
    public void TheCommonSetAndTheCreatorPerson_AreTheSecondStep(string key, ServerOwnedColumnReason reason)
    {
        ServerOwnedColumnRule.FirstServerOwnedColumn("contact", TableColumnPolicy.None, ["firstname", key], numberAllowed: false)
            .Should().Be(new ServerOwnedColumnHit(key, reason));
    }

    [Fact]
    public void TheCommonSet_IsAskedBeforeTheBffOwnedCommunicationColumns()
    {
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_communication", Communication, ["sprk_sentby", "createdby"], numberAllowed: false)
            .Should().Be(new ServerOwnedColumnHit("createdby", ServerOwnedColumnReason.Common));
    }

    [Fact]
    public void ABffOwnedCommunicationColumn_IsAnsweredNormalised_AndTheTableMatchesTrimmedInAnyCase()
    {
        ServerOwnedColumnRule.FirstServerOwnedColumn(" SPRK_Communication ", Communication, ["sprk_subject", "sprk_DirectRecipient@odata.bind"],
                numberAllowed: false)
            .Should().Be(new ServerOwnedColumnHit("sprk_directrecipient", ServerOwnedColumnReason.BffOwnedCommunication));
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_matter", Matter, ["sprk_sentby"], numberAllowed: false)
            .Should().BeNull("only a communication or its thread has BFF-owned columns");
    }

    [Fact]
    public void AServerSetColumn_IsNotRefusedAsBffOwned_ButTheOthersStillAre()
    {
        var serverSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_sentby" };

        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_communication", Communication, ["sprk_SentBy@odata.bind"], false, serverSet)
            .Should().BeNull();
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_communication", Communication, ["sprk_sentby", "_sprk_communicationthread_value"],
                false, serverSet)
            .Should().Be(new ServerOwnedColumnHit("sprk_communicationthread", ServerOwnedColumnReason.BffOwnedCommunication));
    }

    [Fact]
    public void WriterOnly_IsTheLastStep_AndIsAnsweredNormalised()
    {
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_event", Event, ["SPRK_RuleKey", "sprk_eventname"], numberAllowed: false)
            .Should().Be(new ServerOwnedColumnHit("sprk_rulekey", ServerOwnedColumnReason.WriterOnly));
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_event", Event, ["sprk_rulekey", "createdon"], numberAllowed: false)
            .Should().Be(new ServerOwnedColumnHit("createdon", ServerOwnedColumnReason.Common), "the common set is asked first");
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_event", Event, ["sprk_rulekey", "sprk_eventnumber"], numberAllowed: false)
            .Should().Be(new ServerOwnedColumnHit("sprk_eventnumber", ServerOwnedColumnReason.Number), "the number is asked first");
    }

    [Fact]
    public void APayloadNamingNoServerOwnedColumn_HasNoHit()
    {
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_event", Event, ["sprk_eventname", "sprk_duedate", "sprk_source"], false)
            .Should().BeNull();
        ServerOwnedColumnRule.FirstServerOwnedColumn("sprk_event", Event, [], false).Should().BeNull();
    }

    [Fact]
    public void TheHitsCode_IsTheWriterOnlyCodeForAWriterOnlyColumn_AndTheBlockedCodeOtherwise()
    {
        foreach (var reason in Enum.GetValues<ServerOwnedColumnReason>())
        {
            new ServerOwnedColumnHit("c", reason).Code.Should().Be(reason == ServerOwnedColumnReason.WriterOnly
                ? ServerOwnedColumnRule.WriterOnlyColumnCode
                : ServerOwnedColumnRule.BlockedColumnCode, reason.ToString());
        }
    }

    // ── Pins: the shared copies equal the BFF originals ─────────────────────────────────────────────────────────

    private static readonly string[] KeyForms =
    [
        "sprk_regardingmatter", "sprk_RegardingMatter@odata.bind", "_sprk_regardingmatter_value", "_SPRK_X_VALUE", " sprk_x ",
        "_value", "__value", "a@b@c", "@odata.bind", "", "   ", "sprk_createdbyperson", "_sprk_createdbyperson_value",
        "sprk_CreatedByPerson@odata.bind", " SPRK_CREATEDBYPERSON ", "sprk_createdbypersonx", "sprk_sentby", "sprk_SentBy@odata.bind",
        "_sprk_communicationthread_value", "sprk_threadtype",
    ];

    public static TheoryData<string> Keys() => new(KeyForms);

    [Theory]
    [MemberData(nameof(Keys))]
    public void NormalizeColumn_EqualsSecureRootInheritances(string key) =>
        ServerOwnedColumnRule.NormalizeColumn(key).Should().Be(SecureRootInheritance.NormalizeColumn(key));

    [Theory]
    [MemberData(nameof(Keys))]
    public void NamesCreatorPersonColumn_EqualsRecordCreatorPersons(string key) =>
        ServerOwnedColumnRule.NamesCreatorPersonColumn(key).Should().Be(RecordCreatorPerson.NamesColumn(key));

    [Fact]
    public void NamesCreatorPersonColumn_OfNull_EqualsRecordCreatorPersons() =>
        ServerOwnedColumnRule.NamesCreatorPersonColumn(null).Should().Be(RecordCreatorPerson.NamesColumn(null));

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData(" SPRK_Communication ")]
    [InlineData("sprk_communicationthread")]
    [InlineData("sprk_matter")]
    [InlineData(null)]
    public void BffOwnedCommunicationColumnIn_EqualsInheritedAccessPermissions(string? table)
    {
        var keys = KeyForms.ToList();
        foreach (var key in keys)
        {
            ServerOwnedColumnRule.BffOwnedCommunicationColumnIn(table, [key])
                .Should().Be(InheritedAccessPermission.BffOwnedCommunicationColumnIn(table, [key]), key);
        }

        ServerOwnedColumnRule.BffOwnedCommunicationColumnIn(table, keys)
            .Should().Be(InheritedAccessPermission.BffOwnedCommunicationColumnIn(table, keys));
    }

    [Fact]
    public void TheCodes_EqualTheBffConstants()
    {
        ServerOwnedColumnRule.BlockedColumnCode.Should().Be(RecordCreationRefusal.BlockedColumnCode);
        ServerOwnedColumnRule.WriterOnlyColumnCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
    }
}
