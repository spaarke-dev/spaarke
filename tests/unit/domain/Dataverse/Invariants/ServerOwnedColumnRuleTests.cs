using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 1's pure rule (<see cref="ServerOwnedColumnRule"/>, data-onboarding task 015 step 4a): its order, its
/// <c>numberAllowed</c> parameter, and the shared helpers it reads, each pinned to literal outputs over every key form.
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

    // ── Pins: the shared helpers' behaviour, as literal outputs ─────────────────────────────────────────────────
    //
    // Each expected value is what the pre-move BFF bodies returned (SecureRootInheritance.NormalizeColumn,
    // RecordCreatorPerson.NamesColumn, InheritedAccessPermission.BffOwnedCommunicationColumnIn at 126bbf399b). The originals now
    // delegate here, so comparing the two would compare a function with itself: the pins are literals.

    [Theory]
    [InlineData("sprk_regardingmatter", "sprk_regardingmatter")]
    [InlineData("SPRK_CreatedByPerson", "sprk_createdbyperson")] // a mixed-case bare name → lower
    [InlineData("sprk_RegardingMatter@odata.bind", "sprk_regardingmatter")] // name@odata.bind → name
    [InlineData("name@odata.bind", "name")]
    [InlineData("_sprk_regardingmatter_value", "sprk_regardingmatter")] // _x_value → x
    [InlineData("_x_value", "x")]
    [InlineData("_SPRK_X_VALUE", "sprk_x")]
    [InlineData("__value", "")] // longer than "_value", so sliced: nothing is inside it
    [InlineData("_value", "_value")] // exactly "_value" has no column inside it and is kept (165d fix round)
    [InlineData("a@b@c", "a")] // cut at the FIRST '@'
    [InlineData("@odata.bind", "")]
    [InlineData(" sprk_x ", "sprk_x")] // leading and trailing spaces
    [InlineData("  _sprk_x_value  ", "sprk_x")] // trimmed before the _value form is read
    [InlineData(" sprk_X@odata.bind ", "sprk_x")]
    [InlineData("sprk_x @odata.bind", "sprk_x ")] // only the whole key is trimmed; the space before '@' stays (callers Trim again)
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void NormalizeColumn_ReturnsTheLogicalColumn_ForEachKeyForm(string key, string expected) =>
        ServerOwnedColumnRule.NormalizeColumn(key).Should().Be(expected);

    [Fact]
    public void NormalizeColumn_OfNull_IsEmpty() =>
        ServerOwnedColumnRule.NormalizeColumn(null!).Should().BeEmpty();

    [Theory]
    [InlineData("sprk_createdbyperson", true)]
    [InlineData("SPRK_CreatedByPerson", true)] // a mixed-case bare name
    [InlineData(" SPRK_CREATEDBYPERSON ", true)] // leading and trailing spaces
    [InlineData("_sprk_createdbyperson_value", true)] // the read form
    [InlineData("_SPRK_CreatedByPerson_Value", true)]
    [InlineData("sprk_CreatedByPerson@odata.bind", true)] // name@odata.bind
    [InlineData(" sprk_createdbyperson@odata.bind ", true)]
    [InlineData("sprk_createdbyperson@a@b", true)] // a@b@c: starts with the column and '@'
    [InlineData("sprk_createdbypersonx", false)]
    [InlineData("sprk_createdbyperson_value", false)] // no leading '_': not the read form
    [InlineData("_sprk_createdbyperson", false)]
    [InlineData("sprk_createdbyperson @odata.bind", false)] // a space before '@' is not the bind form
    [InlineData("_value", false)]
    [InlineData("__value", false)]
    [InlineData("a@b@c", false)]
    [InlineData("name@odata.bind", false)]
    [InlineData("@odata.bind", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void NamesCreatorPersonColumn_AnswersEachKeyForm(string? key, bool expected) =>
        ServerOwnedColumnRule.NamesCreatorPersonColumn(key).Should().Be(expected);

    [Theory]
    [InlineData("sprk_communication", "sprk_sentby", "sprk_sentby")]
    [InlineData("sprk_communication", "SPRK_SentBy", "sprk_sentby")] // a mixed-case bare name → normalised
    [InlineData("sprk_communication", "sprk_SentBy@odata.bind", "sprk_sentby")] // name@odata.bind
    [InlineData("sprk_communication", "_sprk_communicationthread_value", "sprk_communicationthread")] // _x_value
    [InlineData("sprk_communication", " sprk_directrecipient ", "sprk_directrecipient")] // leading and trailing spaces
    [InlineData("sprk_communication", "sprk_sentby @odata.bind", "sprk_sentby")] // normalised, then trimmed again
    [InlineData("sprk_communication", "sprk_privatecontextmatter@a@b", "sprk_privatecontextmatter")] // a@b@c
    [InlineData("sprk_communication", "sprk_threadtype", null)] // the thread's column, not the communication's
    [InlineData("sprk_communication", "sprk_subject", null)]
    [InlineData("sprk_communication", "_value", null)]
    [InlineData("sprk_communication", "__value", null)]
    [InlineData("sprk_communication", "a@b@c", null)]
    [InlineData(" SPRK_Communication ", "sprk_sentby", "sprk_sentby")] // the table trimmed, any case
    [InlineData("sprk_communicationthread", "sprk_ThreadType", "sprk_threadtype")]
    [InlineData("sprk_communicationthread", "_sprk_isdefaultthread_value", "sprk_isdefaultthread")]
    [InlineData("sprk_communicationthread", "sprk_sentby", null)]
    [InlineData("sprk_matter", "sprk_sentby", null)]
    [InlineData(null, "sprk_sentby", null)]
    public void BffOwnedCommunicationColumnIn_AnswersEachKeyForm(string? table, string key, string? expected) =>
        ServerOwnedColumnRule.BffOwnedCommunicationColumnIn(table, [key]).Should().Be(expected);

    [Fact]
    public void BffOwnedCommunicationColumnIn_AnswersTheFirstOwnedKey_InPayloadOrder() =>
        ServerOwnedColumnRule.BffOwnedCommunicationColumnIn(
                "sprk_communication", ["sprk_subject", "sprk_PrivateContextMatter@odata.bind", "sprk_sentby"])
            .Should().Be("sprk_privatecontextmatter");

    // ── Delegation: each BFF original still answers through the shared helper ───────────────────────────────────

    [Fact]
    public void TheBffOriginals_DelegateToTheSharedHelpers()
    {
        SecureRootInheritance.NormalizeColumn("_SPRK_X_VALUE").Should().Be("sprk_x");
        RecordCreatorPerson.NamesColumn("SPRK_CreatedByPerson").Should().BeTrue();
        InheritedAccessPermission.BffOwnedCommunicationColumnIn("sprk_communication", ["sprk_SentBy@odata.bind"]).Should().Be("sprk_sentby");
    }

    [Fact]
    public void TheCodes_EqualTheBffConstants()
    {
        ServerOwnedColumnRule.BlockedColumnCode.Should().Be(RecordCreationRefusal.BlockedColumnCode);
        ServerOwnedColumnRule.WriterOnlyColumnCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
    }
}
