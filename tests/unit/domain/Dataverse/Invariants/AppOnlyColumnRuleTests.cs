using System.Collections.Frozen;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 2's pure rule (<see cref="AppOnlyColumnRule"/>, data-onboarding task 015 slice 4b): each arm fires and a control
/// column does not, a missing input refuses (uac-r2 condition 2), the caller identity skips the two app-only arms, and the arm
/// order is pinned where sets overlap. The BFF's <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> calls this rule; its answers
/// over every table, column and identity are pinned by <c>RefuseAppOnlyWriteCharacterizationTests</c>.
/// </summary>
/// <remarks>Pure function, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class AppOnlyColumnRuleTests
{
    private static readonly IReadOnlySet<string> None = FrozenSet<string>.Empty;

    /// <summary>The thread's access set as the BFF declares it: it holds <c>sprk_threadtype</c>, which is also a BFF-owned thread column.</summary>
    private static readonly IReadOnlySet<string> ThreadAccessColumns = InheritedAccessPermission.AccessColumns["sprk_communicationthread"];

    private static AppOnlyColumnHit? Ask(
        string table, string[] keys, bool appOnly = true, bool isSecureRoot = false,
        IReadOnlySet<string>? accessColumns = null, IReadOnlySet<string>? writerOnlyColumns = null) =>
        AppOnlyColumnRule.FirstRefusal(table, keys, appOnly, isSecureRoot, accessColumns ?? None, writerOnlyColumns ?? None);

    // ── Must-fire: each arm ──────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 015 4b: each column arm fires on its own column (must-fire)")]
    [InlineData("sprk_document", "sprk_accesspermission", AppOnlyColumnArm.Narrowing, "sprk_accesspermission")]
    [InlineData("sprk_document", "sprk_AccessInheritance", AppOnlyColumnArm.Narrowing, "sprk_accessinheritance")]
    [InlineData("sprk_document", "sprk_restrictedbysubmission", AppOnlyColumnArm.Narrowing, "sprk_restrictedbysubmission")]
    [InlineData("SPRK_Communication", "sprk_accesspermission", AppOnlyColumnArm.Narrowing, "sprk_accesspermission")]
    [InlineData("sprk_document", "_sprk_parentdocument_value", AppOnlyColumnArm.DocumentLink, "sprk_parentdocument")]
    [InlineData("sprk_document", "sprk_RelatedCommunication@odata.bind", AppOnlyColumnArm.DocumentLink, "sprk_relatedcommunication")]
    [InlineData("sprk_document", "sprk_FilePath", AppOnlyColumnArm.DocumentBffColumn, "sprk_filepath")]
    [InlineData("sprk_communication", "sprk_sentby", AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby")]
    [InlineData("sprk_communicationthread", "sprk_isdefaultthread", AppOnlyColumnArm.BffOwnedCommunication, "sprk_isdefaultthread")]
    [InlineData("sprk_plaintable", "OwnerId", AppOnlyColumnArm.Owner, "ownerid")]
    [InlineData("sprk_plaintable", "_owninguser_value", AppOnlyColumnArm.Owner, "owninguser")]
    [InlineData("sprk_plaintable", "sprk_createdbycontact", AppOnlyColumnArm.Creator, "sprk_createdbycontact")]
    public void EachArm_Fires(string table, string key, AppOnlyColumnArm arm, string column)
    {
        Ask(table, ["sprk_name", key]).Should().Be(new AppOnlyColumnHit(arm, column));
    }

    [Fact(DisplayName = "Task 015 4b: the secure-root arm fires on a secure root's columns, app-only (must-fire)")]
    public void TheSecureRootArm_Fires()
    {
        foreach (var column in RecordColumnSets.SecureRootColumns)
        {
            Ask("sprk_matter", ["sprk_name", column], isSecureRoot: true).Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.SecureRoot, column));
        }
    }

    [Theory(DisplayName = "Task 015 4b (uac-r2 condition 4): the access-column arm fires on the table's access set, in every key form (must-fire)")]
    [InlineData("sprk_standinggrant")]
    [InlineData("SPRK_StandingGrant")]
    [InlineData("sprk_standinggrant@odata.bind")]
    [InlineData("_sprk_standinggrant_value")]
    [InlineData(" sprk_standinggrant ")]
    public void TheAccessColumnArm_Fires(string key)
    {
        Ask("contact", ["firstname", key], accessColumns: RecordColumnSets.ContactAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, "sprk_standinggrant"));
    }

    [Theory(DisplayName = "Task 015 4b (uac-r2 condition 4): the communication arm fires in every key form (must-fire)")]
    [InlineData("sprk_directrecipient")]
    [InlineData("SPRK_DirectRecipient")]
    [InlineData("sprk_DirectRecipient@odata.bind")]
    [InlineData("_sprk_directrecipient_value")]
    [InlineData(" sprk_directrecipient ")]
    public void TheCommunicationArm_Fires(string key)
    {
        Ask("SPRK_Communication", ["sprk_subject", key])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_directrecipient"));
    }

    [Fact(DisplayName = "Task 015 4b: the writer-only arm fires on the table's writer-only set, for every identity (must-fire)")]
    public void TheWriterOnlyArm_Fires()
    {
        foreach (var appOnly in new[] { true, false })
        {
            Ask("sprk_event", ["sprk_name", "sprk_RuleKey"], appOnly, writerOnlyColumns: RecordColumnSets.EventWriterOnlyColumns)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.WriterOnly, "sprk_rulekey"));
        }
    }

    // ── Must-not-fire ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 015 4b: a control column, or a set member on a table its arm does not cover, is not refused (must-not-fire)")]
    [InlineData("sprk_document", "sprk_name")]
    [InlineData("sprk_matter", "sprk_name")]
    [InlineData("sprk_communication", "sprk_restrictedbysubmission")]
    [InlineData("sprk_communication", "sprk_parentdocument")]
    [InlineData("sprk_communication", "sprk_filepath")]
    [InlineData("sprk_event", "sprk_accesspermission")]
    [InlineData("sprk_event", "sprk_sentby")]
    [InlineData("sprk_plaintable", "_value")]
    [InlineData("sprk_plaintable", "")]
    public void AControlColumn_IsNotRefused(string table, string key)
    {
        Ask(table, [key], isSecureRoot: table == "sprk_matter").Should().BeNull();
    }

    [Fact(DisplayName = "Task 015 4b: an empty payload is not refused")]
    public void AnEmptyPayload_IsNotRefused() =>
        Ask("sprk_matter", [], isSecureRoot: true, accessColumns: RecordColumnSets.ContactAccessColumns).Should().BeNull();

    [Fact(DisplayName = "Task 015 4b: as the caller (appOnly false), the secure-root and access-column arms are skipped; the others still fire")]
    public void TheCaller_SkipsTheSecureRootAndAccessColumnArms()
    {
        Ask("sprk_matter", ["sprk_issecure"], appOnly: false, isSecureRoot: true).Should().BeNull();
        Ask("contact", ["sprk_standinggrant"], appOnly: false, accessColumns: RecordColumnSets.ContactAccessColumns).Should().BeNull();

        Ask("sprk_matter", ["sprk_issecure", "ownerid"], appOnly: false, isSecureRoot: true)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Owner, "ownerid"));
        Ask("sprk_document", ["sprk_accesspermission"], appOnly: false).Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Narrowing, "sprk_accesspermission"));
        Ask("sprk_communication", ["sprk_sentby"], appOnly: false).Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby"));
    }

    // ── Fail closed (uac-r2 condition 2) ─────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 2): a null access-column set is Undecided, never no refusal")]
    public void ANullAccessColumnSet_IsUndecided()
    {
        AppOnlyColumnRule.FirstRefusal("sprk_plaintable", ["sprk_name"], true, false, null, None)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, "sprk_name"));
    }

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 2): a null writer-only set is Undecided, never no refusal")]
    public void ANullWriterOnlySet_IsUndecided()
    {
        AppOnlyColumnRule.FirstRefusal("sprk_plaintable", ["Sprk_Name@odata.bind", "ownerid"], false, false, None, null)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, "Sprk_Name@odata.bind"), "the first key, as given");
    }

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 2): a null table is Undecided; with no keys the column is empty")]
    public void ANullTable_IsUndecided()
    {
        AppOnlyColumnRule.FirstRefusal(null, [], true, false, None, None)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, string.Empty));
    }

    [Fact(DisplayName = "Task 015 4b: null keys throw")]
    public void NullKeys_Throw()
    {
        var ask = () => AppOnlyColumnRule.FirstRefusal("sprk_plaintable", null!, true, false, None, None);
        ask.Should().Throw<ArgumentNullException>();
    }

    // ── Arm order (uac-r2 condition 2) ───────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 2): sprk_threadtype, in a thread's access set AND its BFF-owned set, is AccessColumn app-only and BffOwnedCommunication as the caller")]
    public void ArmOrder_AccessColumnBeforeBffOwnedCommunication()
    {
        ThreadAccessColumns.Should().Contain("sprk_threadtype", "the pin needs a column in both sets");
        RecordColumnSets.BffOwnedCommunicationColumns["sprk_communicationthread"].Should().Contain("sprk_threadtype");

        Ask("sprk_communicationthread", ["sprk_threadtype"], appOnly: true, accessColumns: ThreadAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, "sprk_threadtype"));
        Ask("sprk_communicationthread", ["sprk_threadtype"], appOnly: false, accessColumns: ThreadAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_threadtype"));
    }

    [Fact(DisplayName = "Task 015 4b: a document's narrowing column wins over a D7 link named before it")]
    public void ArmOrder_NarrowingBeforeDocumentLink()
    {
        Ask("sprk_document", ["sprk_parentdocument", "sprk_accesspermission"])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Narrowing, "sprk_accesspermission"));
        Ask("sprk_document", ["sprk_filepath", "sprk_parentdocument"])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.DocumentLink, "sprk_parentdocument"));
    }

    [Fact(DisplayName = "Task 015 4b: a secure root's column wins over the owner named before it")]
    public void ArmOrder_SecureRootBeforeOwner()
    {
        Ask("sprk_matter", ["ownerid", "sprk_issecure"], isSecureRoot: true)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.SecureRoot, "sprk_issecure"));
        Ask("sprk_plaintable", ["sprk_createdbycontact", "ownerid"])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Owner, "ownerid"), "the owner arm comes before the creator arm");
    }

    // ── Normalisation as it stands (commit 3 changes it) ─────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b commit 2: only the writer-only and communication arms trim after normalising (a space before the @), as the BFF did")]
    public void OnlyTheWriterOnlyAndCommunicationArms_TrimAfterNormalising()
    {
        Ask("sprk_communication", ["sprk_sentby @odata.bind"])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby"));
        Ask("sprk_event", ["sprk_rulekey @odata.bind"], writerOnlyColumns: RecordColumnSets.EventWriterOnlyColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.WriterOnly, "sprk_rulekey"));
        Ask("sprk_plaintable", ["ownerid @odata.bind"]).Should().BeNull("the owner arm matches the normalised key untrimmed (commit 3 fixes this)");
    }

    // ── Codes ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b: each arm's code, and the BFF's constants are the shared codes")]
    public void TheCodes_AreTheSharedOnes()
    {
        new AppOnlyColumnHit(AppOnlyColumnArm.Narrowing, "c").Code.Should().Be("sdap.access.document_access_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.DocumentLink, "c").Code.Should().Be("sdap.access.document_link_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.DocumentBffColumn, "c").Code.Should().Be("sdap.access.document_bff_column_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.SecureRoot, "c").Code.Should().Be("sdap.access.secure_root_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, "c").Code.Should().Be("sdap.access.access_column_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.WriterOnly, "c").Code.Should().Be("record_update.changed_only_by_its_writer.column");
        new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "c").Code.Should().Be("sdap.access.communication_bff_column_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.Owner, "c").Code.Should().Be("sdap.access.owner_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.Creator, "c").Code.Should().Be("sdap.access.creator_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, "c").Code.Should().Be("sdap.access.column_rule_undecided");

        InheritedAccessPermission.AppOnlyDocumentWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.Narrowing);
        InheritedAccessPermission.AppOnlyDocumentLinkWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.DocumentLink);
        InheritedAccessPermission.AppOnlyDocumentBffColumnWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.DocumentBffColumn);
        InheritedAccessPermission.AppOnlySecureRootWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.SecureRoot);
        InheritedAccessPermission.AppOnlyAccessColumnWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.AccessColumn);
        RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode.Should().Be(ServerOwnedColumnRule.WriterOnlyColumnCode);
        InheritedAccessPermission.BffOwnedCommunicationColumnReasonCode.Should().Be(AppOnlyColumnRule.Codes.BffOwnedCommunication);
        InheritedAccessPermission.AppOnlyOwnerWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.Owner);
        InheritedAccessPermission.AppOnlyCreatorWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.Creator);
    }

    [Fact(DisplayName = "Task 015 4b: the arms are declared in precedence order, Undecided last")]
    public void TheArms_AreInPrecedenceOrder()
    {
        Enum.GetValues<AppOnlyColumnArm>().Should().Equal(
            AppOnlyColumnArm.Narrowing, AppOnlyColumnArm.DocumentLink, AppOnlyColumnArm.DocumentBffColumn, AppOnlyColumnArm.SecureRoot,
            AppOnlyColumnArm.AccessColumn, AppOnlyColumnArm.WriterOnly, AppOnlyColumnArm.BffOwnedCommunication, AppOnlyColumnArm.Owner,
            AppOnlyColumnArm.Creator, AppOnlyColumnArm.Undecided);
    }
}
