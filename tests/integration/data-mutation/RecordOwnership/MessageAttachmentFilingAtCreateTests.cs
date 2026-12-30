// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 #3880 (owner 2026-12-14; uac-r2 plan ruling U1-U3, U5) — a chat/message attachment
//     is created filed like its Resolved group message through THE create-time filing (EmailDocumentFilingMirror.CreateFiling),
//     a Direct message's attachment keeps the message's own owner and audience, rule (c)'s own Restricted survives the filing's
//     re-decision, and the #3924 / #4114 undo paths still delete link row → document → SPE item.
//
// The REAL materializer, resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (MessageAttachmentFilingRig);
// Dataverse, SPE and the container decision are the only doubles (ADR-038 §4).

using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.MessageAttachmentFilingRig;
using EA = Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class MessageAttachmentFilingAtCreateTests
{
    private static readonly Guid UserA = Guid.Parse("38803880-0000-4000-8000-0000000005a1");
    private const int Collaborate = 262167;

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Must fire: a Resolved group message's attachment is created filed like it, in the one create
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task MustFire_AResolvedGroupMessagesAttachment_IsCreatedWithItsLookups_ItsOwnOwner_AndItsAccessPermission_InOneCreate()
    {
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);

        var result = await rig.Materializer().MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeTrue(result.Problem?.Detail);
        var created = rig.CreatedDocument;
        rig.Creates.Count(c => c.LogicalName == "sprk_document").Should().Be(1, "one create");
        Held(created, "sprk_matter").Should().Be(OldMatter, "the message's primary, in the direct lookup");
        Held(created, "sprk_relatedcommunication").Should().Be(CommunicationId, "the link that makes it the message's attachment");
        created.GetAttributeValue<OptionSetValue>("sprk_sourcetype")!.Value.Should().Be(EmailDocumentClassifier.SourceTypeMessageAttachment);
        var expected = await rig.DocumentOwnerAsync();
        expected.IsOwned.Should().BeTrue();
        Held(created, "ownerid").Should().Be(expected.OwningTeamId, "the resolver's answer for the DOCUMENT as filed");
        created.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value.Should().Be(Standard, "decided in the create");
        rig.World.DocumentWrites.Should().BeEmpty("no write after the create");
        rig.World.MarkerWrites.Should().BeEmpty();
        rig.Operations.Should().Equal("spe upload", "create sprk_document", "create sprk_communicationattachment");
    }

    [Fact]
    public async Task MustFire_WithNoFilingComposed_AResolvedMessagesAttachment_IsRefusedBeforeTheUpload()
    {
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);

        var result = await rig.Materializer(withMirror: false).MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeFalse("an unfiled attachment of a filed message is never created");
        result.Problem!.Status.Should().Be(500);
        result.Problem.Extensions["errorCode"].Should().Be("ATTACHMENT_FILING_NOT_CONFIGURED");
        rig.Operations.Should().BeEmpty("nothing is uploaded and no row is created");
    }

    [Fact]
    public async Task MustNotFire_WithNoFilingComposed_AnUnresolvedMessagesAttachment_IsCreatedAsBuilt()
    {
        var rig = new MessageAttachmentFilingRig(status: AssociationStatusCodes.Suggested, thread: GroupThread);

        var result = await rig.Materializer(withMirror: false).MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeTrue();
        rig.CreatedDocument.Contains("sprk_matter").Should().BeFalse();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Must not fire: an unresolved message's attachment is created unfiled; only the helper's one look after the create
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(AssociationStatusCodes.Suggested)]
    [InlineData(AssociationStatusCodes.PendingReview)]
    public async Task MustNotFire_AnUnresolvedMessagesAttachment_IsCreatedUnfiled_AndOnlyTheRaceCheckRuns(int status)
    {
        var rig = new MessageAttachmentFilingRig(status: status, thread: GroupThread);

        var result = await rig.Materializer().MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeTrue();
        var created = rig.CreatedDocument;
        created.Contains("sprk_matter").Should().BeFalse("nothing of the message's filing is written");
        Held(created, "ownerid").Should().Be((await rig.MessageOwnerAsync()).OwningTeamId, "the message's own owner");
        rig.World.MarkerWrites.Should().BeEmpty("the race check found the message still unresolved: no entry");
        rig.World.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task MustFire_AMessageResolvedWhileItsAttachmentWasCreated_MarksTheAttachmentForTheRetry()
    {
        // The race check (round 5d item 1) runs for a message: a confirm that lands during the create puts the attachment in C's
        // marker, so the next retry files it.
        var rig = new MessageAttachmentFilingRig(status: AssociationStatusCodes.Suggested, thread: GroupThread);
        rig.DuringDocumentCreate = () => rig.World.Directory.Write("sprk_communication", CommunicationId,
            new Dictionary<string, object?> { ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved) });

        await rig.Materializer().MaterializeAsync(rig.Send());

        var marker = EmailDocumentFilingPendingMarker.Parse(rig.World.CommunicationRow.GetAttributeValue<string>(Marker));
        marker.Created.Should().ContainKey(NewAttachment);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // U2 (owner 2026-12-14): a Direct message's attachment is not filed
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task U2_ADirectMessagesAttachment_KeepsTheMessagesOwnerAndAudience_NoRecordTeam_NoMirroredSecureSharees()
    {
        // The row as production has it at materialize time (the thread join runs after it): a Resolved Message with no typed
        // regarding and no thread. It still names a SECURE matter in its pair id (sprk_regardingrecordid, as a parent message's
        // record leaves it), a record the filing could wrongly reach; UserA reaches that matter through a share.
        var rig = new MessageAttachmentFilingRig(noRegarding: true);
        rig.World.Directory.Write("sprk_communication", CommunicationId,
            new Dictionary<string, object?> { ["sprk_regardingrecordid"] = SecureMatter.ToString() });
        rig.World.ShareTable.Seed("sprk_matter", SecureMatter, DataversePrincipalRef.User(UserA), Collaborate);

        var result = await rig.Materializer().MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeTrue(result.Problem?.Detail);
        var created = rig.CreatedDocument;
        created.Attributes.Keys.Intersect(EmailDocumentFilingMap.OwnedColumns).Should().BeEmpty("filed to no record");
        Held(created, "ownerid").Should().Be((await rig.MessageOwnerAsync()).OwningTeamId, "it keeps the message's own owner");
        var filedOwner = await rig.World.Resolver.ResolveOwnerAsync(
            RecordOwnershipContext.ForChild(new Entity("sprk_document") { ["sprk_matter"] = MatterRef(SecureMatter) }), CancellationToken.None);
        filedOwner.IsSecureOwner.Should().BeTrue("control: filed, it would be the Secure team's");
        Held(created, "ownerid").Should().NotBe(filedOwner.OwningTeamId!.Value, "no record-team ownership");
        rig.World.ShareTable.MaskOf("sprk_document", NewAttachment, DataversePrincipalRef.User(UserA))
            .Should().BeNull("no secure record's sharee is mirrored onto it");
        // Created exactly as built: the create-time filing was not asked, so it decided no Access Permission (the message's own
        // audience stays with the communication leg) and wrote no marker entry or after-create write.
        created.Attributes.Should().NotContainKey(InheritedAccessPermission.Column);
        created.Attributes.Should().NotContainKey(AccessInheritance.Column);
        rig.World.MarkerWrites.Should().BeEmpty();
        rig.World.DocumentWrites.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)] // production: the row names no thread at materialize time; the send's thread is on the request
    [InlineData(true)]  // extra case: the thread on the row too
    public async Task F1_AReplyInADirectThread_ThatNamesAMatter_IsNotFiled(bool threadOnRow)
    {
        // uac-r2 F1/F3: a reply in a 1:1 thread with Associations=[SECURE matter]: Resolved and typed, but Direct by its thread.
        // Filed, it would be the Secure team's and shared with UserA.
        var rig = new MessageAttachmentFilingRig(matter: SecureMatter, thread: DirectThread, threadOnRow: threadOnRow);
        rig.World.ShareTable.Seed("sprk_matter", SecureMatter, DataversePrincipalRef.User(UserA), Collaborate);

        var result = await rig.Materializer().MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeTrue(result.Problem?.Detail);
        AssertKeptTheMessagesAudience(rig, await rig.MessageOwnerAsync());
        rig.World.ShareTable.MaskOf("sprk_document", NewAttachment, DataversePrincipalRef.User(UserA))
            .Should().BeNull("no secure record's sharee is mirrored onto it");
    }

    [Fact]
    public async Task F1_AMessageWhoseThreadCannotBeRead_IsNotFiled()
    {
        // Fail closed: the send names a thread whose read throws (missing or unreadable): the narrower audience is kept.
        var rig = new MessageAttachmentFilingRig(thread: MissingThread);

        var result = await rig.Materializer().MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeTrue(result.Problem?.Detail);
        AssertKeptTheMessagesAudience(rig, await rig.MessageOwnerAsync());
    }

    [Fact]
    public async Task F1_AMessageInAGroupThread_ThatNamesAMatter_IsFiled()
    {
        // Control for the two above: the same send into a group (record-anchored) thread is filed (thread on the request only).
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);

        var result = await rig.Materializer().MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeTrue(result.Problem?.Detail);
        Held(rig.CreatedDocument, "sprk_matter").Should().Be(OldMatter);
        Held(rig.CreatedDocument, "ownerid").Should().Be((await rig.DocumentOwnerAsync()).OwningTeamId);
    }

    [Fact]
    public async Task F1_AMessageRegardingOnlyAContact_KeepsTheMessagesOwnerAndAudience_NoBusinessUnitTeam_AlsoAfterTheMarkerRetry()
    {
        // uac-r2 F1: a Resolved group message (not Direct: it carries a typed regarding) regarding only a CONTACT, owned as the
        // send creates it (no owner is named for an unfiled message, so its creating identity: ContactOnlyMessage). It has no
        // ownership parent to give its attachment, so the create-time filing is not asked; the attachment holds only the
        // message's contact link (item 2). The marker retry (the alignment job's entry point) then runs as the job would: the
        // attachment keeps the message's owner, gets no team and no sharee. Without the check the create-time filing is asked and
        // refused: the request names the sender (RequestedBy, as the send passes it), but the resolver's no-parent fallback asks
        // for a caller identity (CallerSystemUserId / CallerObjectId), which the create-time question does not carry, and it
        // looks through the unfiled user-owned message to no filing (record_owner_no_source). So the attachment is created
        // unfiled and marked, and the retry refuses again: the observable difference is the marker (and its refused retry), not
        // the owner.
        var contactId = Guid.Parse("38803880-0000-4000-8000-0000000000d1");
        var rig = ContactOnlyMessage(contactId);
        var messageOwner = rig.World.CommunicationRow.GetAttributeValue<EntityReference>("ownerid");

        var result = await rig.Materializer().MaterializeAsync(rig.Send());
        result.Succeeded.Should().BeTrue(result.Problem?.Detail);
        var createdOwner = rig.CreatedDocument.GetAttributeValue<EntityReference>("ownerid");

        await rig.World.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        var row = rig.World.Row(NewAttachment);
        var owner = row.GetAttributeValue<EntityReference>("ownerid");
        (owner?.LogicalName).Should().NotBe("team",
            "no business unit team that could read the attachment but not the message (after the retry: {0})", owner?.Id);
        (owner?.Id).Should().Be(createdOwner?.Id ?? Creator, "it keeps the owner it was created with (the message's answer; none named: its creator)");
        (owner?.LogicalName, owner?.Id).Should().Be((messageOwner?.LogicalName, messageOwner?.Id), "the attachment's owner is the message's");
        rig.World.Shares.OwnerWrites.Where(w => w.Id == NewAttachment).Should().BeEmpty("the reconciler re-owned it to no team");
        EmailDocumentFilingMap.OwnedColumns.Where(c => row.GetAttributeValue<EntityReference>(c) is not null)
            .Should().Equal(["sprk_relatedcontact"], "filed to no record: only the message's own contact link (item 2)");
        Held(row, "sprk_relatedcontact").Should().Be(contactId);
        rig.World.ShareTable.WriteLog.Where(w => w.RecordId == NewAttachment).Should().BeEmpty("no sharee is mirrored onto it");
        row.Attributes.Should().NotContainKey(InheritedAccessPermission.Column, "the create-time filing was not asked");
        rig.World.MarkerWrites.Should().BeEmpty("no filing of it was started, so none is left for the retry");
    }

    [Fact]
    public async Task F1_AContactOnlyMessagesAttachment_HoldsTheContactLinkAndTheMessagesOwner_AndFollowsARefileOfTheMessageToAMatter()
    {
        // uac-r2 F1 (item 2): a Resolved group message regarding only a contact keeps its owner and audience for its attachment,
        // which now also holds the message's contact link (no ownership parent, so not its owner). When the message is later
        // re-filed to a matter, the REAL mirror's prior filing (the contact) is all the attachment holds, so it follows to the
        // matter, and the matter team that can read the message can read its attachment.
        var contactId = Guid.Parse("38803880-0000-4000-8000-0000000000d1");
        var rig = ContactOnlyMessage(contactId);
        var messageOwner = rig.World.CommunicationRow.GetAttributeValue<EntityReference>("ownerid");

        var result = await rig.Materializer().MaterializeAsync(rig.Send());

        result.Succeeded.Should().BeTrue(result.Problem?.Detail);
        var created = rig.CreatedDocument;
        Held(created, "sprk_relatedcontact").Should().Be(contactId, "the message's contact link, at create");
        created.Attributes.Keys.Intersect(EmailDocumentFilingMap.OwnedColumns).Should().Equal(["sprk_relatedcontact"]);
        Held(rig.World.Row(NewAttachment), "ownerid").Should().Be(messageOwner?.Id, "the message's owner: the link is no ownership parent");
        rig.World.MarkerWrites.Should().BeEmpty();

        var answer = await rig.World.RefileAsync(MoveTo(NewMatter, rig.World.Caller(AccessRights.Read | AccessRights.AppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        // The message's pair still names the contact, so the mirror places the matter in its related column (TargetsFor).
        Held(rig.World.Row(NewAttachment), "sprk_relatedmatter").Should().Be(NewMatter, "it held only the message's prior filing, so it follows");
        Held(rig.World.Row(NewAttachment), "sprk_relatedcontact").Should().Be(contactId);
        Held(rig.World.Row(NewAttachment), "ownerid").Should().Be(Held(rig.World.CommunicationRow, "ownerid"),
            "the team that now owns the message owns its attachment too");
    }

    /// <summary>A Resolved group message regarding only <paramref name="contactId"/>, owned as the send creates it: no owner is
    /// named for an unfiled message (KeepCreator), so its creating identity, <see cref="Creator"/>.</summary>
    private static MessageAttachmentFilingRig ContactOnlyMessage(Guid contactId)
    {
        var rig = new MessageAttachmentFilingRig(noRegarding: true, thread: GroupThread);
        rig.World.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingperson"] = new EntityReference("contact", contactId),
            ["sprk_regardingrecordid"] = contactId.ToString(),
            ["ownerid"] = new EntityReference("systemuser", Creator),
            ["owningteam"] = null,
        });
        return rig;
    }

    private static void AssertKeptTheMessagesAudience(MessageAttachmentFilingRig rig, RecordOwnerResolution messageOwner)
    {
        var created = rig.CreatedDocument;
        created.Attributes.Keys.Intersect(EmailDocumentFilingMap.OwnedColumns).Should().BeEmpty("filed to no record");
        Held(created, "ownerid").Should().Be(messageOwner.OwningTeamId, "it keeps the message's own owner");
        created.Attributes.Should().NotContainKey(InheritedAccessPermission.Column, "the create-time filing was not asked");
        rig.World.MarkerWrites.Should().BeEmpty();
        rig.World.DocumentWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // U1 (rule c): the pinned own-Restricted cases, through the create-time filing for a Message source
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task U1_ARestrictedSourcesCopy_OnAResolvedGroupMessage_IsFiled_AndCarriesItsOwnRestricted_WithTheNonProvisionalRecord()
    {
        // MessageAttachmentSecureSourceRuleTests.ShouldCarryItsOwnRestricted (the OwnNarrowing(Restricted) pin), through AtCreate.
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);

        await rig.Materializer().MaterializeAsync(rig.Send(ownAccessPermission: Restricted));

        var copy = rig.CreatedDocument;
        Held(copy, "sprk_matter").Should().Be(OldMatter, "it went through the filing");
        copy.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)!.Value.Should().Be(Restricted);
        // The filing's decision re-records it with the filed parents (the pin's OwnNarrowing(Restricted) facts, decided once more):
        // its own Restricted, not provisional and not a system hold.
        var (record, unreadable) = AccessInheritance.Parse(copy.GetAttributeValue<string>(AccessInheritance.Column));
        unreadable.Should().BeFalse();
        record!.OwnPermission.Should().Be(Restricted);
        record.OwnSecure.Should().BeFalse();
        record.OwnProvisional.Should().BeFalse("not the provisional marker");
        record.OwnUntilReturn.Should().BeFalse();
        record.Parents.Should().Contain($"sprk_matter:{OldMatter:D}");
    }

    [Fact]
    public async Task U1_ARestrictedSourcesCopy_FiledToAMatter_IsHiddenFromAnExternalSharee_AndStaysRestrictedWhenItsParentWidens()
    {
        // MessageAttachmentSecureSourceRuleTests' record-filed case (550), with the copy created through AtCreate.
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);
        await rig.Materializer().MaterializeAsync(rig.Send(ownAccessPermission: Restricted));
        var copy = rig.CreatedDocument;

        var narrowing = new NarrowingWorld();
        narrowing.Communication(CommunicationId, internalOnly: false, permission: Standard);
        narrowing.Document(NewAttachment, copy.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value, CommunicationId);
        var external = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { NewAttachment }, narrowing.Query, CancellationToken.None);
        external.ReasonFor(NewAttachment).Should().Be(EA.DocumentNarrowingReason.OwnRestricted);

        var parents = ParentLineage.ParentsIn("sprk_document", c => copy.GetAttributeValue<EntityReference>(c));
        parents.Should().Contain(p => p.Table == "sprk_matter" && p.Id == OldMatter, "it is filed to the message's matter");
        var stored = copy.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)!.Value;
        var record = copy.GetAttributeValue<string>(AccessInheritance.Column);
        var underRestricted = InheritedAccessPermission.DecideDocument(stored, record, parents, Restricted);
        var widened = InheritedAccessPermission.DecideDocument(
            underRestricted.Target, underRestricted.Record?.Serialize() ?? record, parents, Standard);
        widened.Target.Should().Be(Restricted, "its own Restricted never follows a parent's widening");
    }

    [Fact]
    public async Task U1_AMessageAttachmentRestrictedOnItsOwn_StaysRestricted_AfterTheReDecision_WhenItsParentLoosens()
    {
        // Round 87 floor: created under a Restricted matter (max(own, inherited) = Restricted), then the matter loosens to Standard
        // and the REAL restamper re-decides the document: its own Restricted stays.
        var rig = new MessageAttachmentFilingRig(thread: GroupThread, parentPermission: Restricted);
        await rig.Materializer().MaterializeAsync(rig.Send(ownAccessPermission: Restricted));
        rig.World.StampedAccess("sprk_document", NewAttachment).Should().Be(Restricted);
        AccessInheritance.Parse(rig.CreatedDocument.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission
            .Should().Be(Restricted, "recorded as its own, though it equals what the matter gives");

        rig.World.Stamps.Set("sprk_matter", OldMatter, InheritedAccessPermission.Column, new OptionSetValue(Standard));
        await rig.World.Restamper.RefreshInheritedAccessPermissionAsync("sprk_document", NewAttachment, CancellationToken.None);

        rig.World.StampedAccess("sprk_document", NewAttachment).Should().Be(Restricted, "its own narrowing is the floor");
    }

    [Fact]
    public async Task U1_Control_AnAttachmentWithNoOwnValue_FollowsItsParentWhenItLoosens()
    {
        var rig = new MessageAttachmentFilingRig(thread: GroupThread, parentPermission: Restricted);
        await rig.Materializer().MaterializeAsync(rig.Send());
        rig.World.StampedAccess("sprk_document", NewAttachment).Should().Be(Restricted, "inherited from the Restricted matter");

        rig.World.Stamps.Set("sprk_matter", OldMatter, InheritedAccessPermission.Column, new OptionSetValue(Standard));
        await rig.World.Restamper.RefreshInheritedAccessPermissionAsync("sprk_document", NewAttachment, CancellationToken.None);

        rig.World.StampedAccess("sprk_document", NewAttachment).Should().Be(Standard, "control: an inherited value follows");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // U3 (task 160 veto): a filed attachment of a Restricted communication stays hidden externally
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task U3_AFiledAttachmentOfARestrictedCommunication_StaysHiddenFromAContactWithAGrantOnTheFilingRecord()
    {
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);
        await rig.Materializer().MaterializeAsync(rig.Send());
        var created = rig.CreatedDocument;
        Held(created, "sprk_matter").Should().Be(OldMatter, "filed: a contact with a grant on the matter reaches it");
        Held(created, "sprk_relatedcommunication").Should().Be(CommunicationId, "the communication leg is kept");

        // The external plane's narrowing, run for every contact who reaches the matter: the document's own value is Standard (its
        // parents loosened, say), and its communication is Restricted.
        var narrowing = new NarrowingWorld();
        narrowing.Communication(CommunicationId, internalOnly: false, permission: Restricted);
        narrowing.Document(NewAttachment, Standard, Held(created, "sprk_relatedcommunication"));
        var external = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { NewAttachment }, narrowing.Query, CancellationToken.None);

        external.ReasonFor(NewAttachment).Should().Be(EA.DocumentNarrowingReason.CommunicationRestricted);

        // Control: the same rows with the communication Standard are visible, so the hiding is the communication leg's.
        var open = new NarrowingWorld();
        open.Communication(CommunicationId, internalOnly: false, permission: Standard);
        open.Document(NewAttachment, Standard, CommunicationId);
        (await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { NewAttachment }, open.Query, CancellationToken.None))
            .ReasonFor(NewAttachment).Should().Be(EA.DocumentNarrowingReason.Visible);
    }

    [Fact]
    public async Task U3_NoFilingPathWrite_ClearsTheAttachmentsCommunicationLink_AtCreateOrOnAReFile()
    {
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);
        await rig.Materializer().MaterializeAsync(rig.Send());

        await rig.World.RefileAsync(MoveTo(NewMatter, rig.World.Caller(AccessRights.Read | AccessRights.AppendTo)));

        Held(rig.World.Row(NewAttachment), "sprk_matter").Should().Be(NewMatter, "control: the re-file moved it");
        Held(rig.World.Row(NewAttachment), "sprk_relatedcommunication").Should().Be(CommunicationId);
        rig.World.DocumentWrites.Should().NotContain(w => w.Fields.ContainsKey("sprk_relatedcommunication"));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // U5: CompensateAsync and the marker: ids and codes only; a marker naming a deleted document does not stall the retry
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task U5_AMarkerNamingAnAttachmentCompensatedAway_DoesNotStallTheRetry_AndHoldsNoName()
    {
        // The message is re-filed while its attachment is created (so the helper marks it pending on C), then the link row's
        // create fails: CompensateAsync deletes the document and its bytes, and C survives with a marker naming a deleted document.
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);
        rig.DuringDocumentCreate = () => rig.World.Directory.Write("sprk_communication", CommunicationId,
            new Dictionary<string, object?>
            {
                ["sprk_regardingmatter"] = MatterRef(NewMatter),
                ["sprk_regardingrecordid"] = NewMatter.ToString(),
            });
        rig.LinkRowFault = new InvalidOperationException("link row create failed");

        var act = () => rig.Materializer().MaterializeAsync(rig.Send());
        await act.Should().ThrowAsync<InvalidOperationException>();

        rig.Operations.Should().ContainInOrder("create sprk_document", "create sprk_communicationattachment", "delete sprk_document", "spe delete");
        var raw = rig.World.CommunicationRow.GetAttributeValue<string>(Marker);
        raw.Should().NotBeNullOrEmpty("the helper marked the attachment pending");
        EmailDocumentFilingPendingMarker.Parse(raw).Pending.Should().Contain(NewAttachment);
        raw.Should().NotContain("Settlement").And.NotContain(".pdf").And.NotContain(ItemId, "the marker holds ids and codes only");
        MarkerKeys(raw).Should().BeSubsetOf(new[] { "since", "prior", "pending", "created" });

        var outcome = await rig.World.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned, "a document that is not found is resolved");
        rig.World.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("the marker is cleared");
    }

    private static IEnumerable<string> MarkerKeys(string raw)
    {
        using var json = JsonDocument.Parse(raw);
        return json.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Must not fire: the #3924 compensation and the #4114 undo still delete link row → document → SPE item
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task MustNotFire_CompensateAsync_AfterAFiledCreate_StillDeletesTheDocumentThenItsBytes()
    {
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);
        rig.LinkRowFault = new InvalidOperationException("link row create failed");

        var act = () => rig.Materializer().MaterializeAsync(rig.Send());
        await act.Should().ThrowAsync<InvalidOperationException>();

        rig.Operations.Should().Equal(
            "spe upload", "create sprk_document", "create sprk_communicationattachment", "delete sprk_document", "spe delete");
    }

    [Fact]
    public async Task MustNotFire_UndoAsync_AfterAFiledCreate_StillDeletesLinkRow_ThenDocument_ThenBytes()
    {
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);
        var materializer = rig.Materializer();
        var stored = (await materializer.MaterializeAsync(rig.Send())).Reference!;
        Held(rig.CreatedDocument, "sprk_matter").Should().Be(OldMatter, "control: it was created filed");
        rig.Operations.Clear();

        await materializer.UndoAsync(stored, CommunicationId, "corr-3880");

        rig.Operations.Should().Equal("delete sprk_communicationattachment", "delete sprk_document", "spe delete");
    }

    // ── THE narrowing's reads: an in-memory Dataverse for the sets it reads by key (MessageAttachmentSecureSourceRuleTests' world) ──

    private sealed class NarrowingWorld
    {
        private readonly Dictionary<string, (string Key, List<Dictionary<string, JsonElement>> Rows)> _sets = new()
        {
            ["sprk_documents"] = ("sprk_documentid", new()),
            ["sprk_communications"] = ("sprk_communicationid", new()),
            ["sprk_communicationthreads"] = ("sprk_communicationthreadid", new()),
        };

        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> Query(string set, string odata, CancellationToken ct)
        {
            var (key, rows) = _sets[set];
            var ids = Regex.Matches(odata, $@"{key} eq ([0-9a-fA-F-]{{36}})").Select(m => m.Groups[1].Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var select = Regex.Match(odata, @"\$select=([^&]*)").Groups[1].Value.Split(',').ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<Dictionary<string, JsonElement>> hit = rows
                .Where(r => ids.Contains(r[key].GetString()!))
                .Select(r => r.Where(kv => select.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value))
                .ToList();
            return Task.FromResult(hit);
        }

        public void Document(Guid id, int? permission, Guid? communication) =>
            _sets["sprk_documents"].Rows.Add(Json(new Dictionary<string, object?>
            {
                ["sprk_documentid"] = id.ToString(),
                ["sprk_documentname"] = "seeded",
                ["sprk_accesspermission"] = permission,
                ["_sprk_relatedcommunication_value"] = communication?.ToString(),
                ["_sprk_parentdocument_value"] = null,
            }));

        public void Communication(Guid id, bool internalOnly, int? permission)
        {
            var thread = Guid.NewGuid();
            _sets["sprk_communicationthreads"].Rows.Add(Json(new Dictionary<string, object?>
            {
                ["sprk_communicationthreadid"] = thread.ToString(),
                ["sprk_privacystate"] = 100000000, // Open
            }));
            _sets["sprk_communications"].Rows.Add(Json(new Dictionary<string, object?>
            {
                ["sprk_communicationid"] = id.ToString(),
                ["sprk_isinternalonly"] = internalOnly,
                ["_sprk_communicationthread_value"] = thread.ToString(),
                ["sprk_accesspermission"] = permission,
                ["sprk_documentfilingpending"] = null,
            }));
        }

        private static Dictionary<string, JsonElement> Json(Dictionary<string, object?> row) =>
            row.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value));
    }
}
