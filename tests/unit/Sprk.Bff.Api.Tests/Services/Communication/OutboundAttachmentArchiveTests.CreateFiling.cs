// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: unit (module-boundary doubles only, ADR-038 §4)
//   - Justification: spaarkeai-word-add-in-r1 task 158 round 4a (uac-r2 create-path conditions 1-7, Q2) — a Resolved email's
//     archived .eml and attachment documents are CREATED filed like it (one create: filing, owner, Access Permission), on the
//     send paths and the on-demand archive, through EmailDocumentFilingMirror.CreateFiling.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public partial class OutboundAttachmentArchiveTests
{
    /// <summary>The communication as the send created it, under its id.</summary>
    private static Entity CreatedCommunication(Harness h) =>
        ArchivedEmlNarrowing.AsStored(h.Created.Single(c => c.Entity.LogicalName == "sprk_communication").Entity, h.CommunicationId);

    /// <summary>The owner questions asked about a document (the create's: ForChild of the document with C's filing staged).</summary>
    private static List<RecordOwnershipContext> DocumentQuestions(Harness h) =>
        h.Ownership.Requests.Where(c => c.ChildEntityLogicalName == "sprk_document").ToList();

    // ── must fire: a Resolved send's attachment and .eml are created filed like it, in one create ────────────────────

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task ResolvedSend_TheAttachmentAndTheEml_AreCreatedFiledLikeTheEmail_InTheCreateItself(SendMode mode)
    {
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync(exhibit);

        var response = await h.Sut.SendAsync(Filed(Request(mode, exhibit)), mode == SendMode.User ? UserContext() : null);

        response.ArchivedDocumentId.Should().NotBeNull("(warning: {0})", response.ArchivalWarning);
        CreatedCommunication(h).GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved, "the sender filed it");
        foreach (var (entity, _) in h.ArchivedAttachments.Concat(h.ArchivedEmls))
        {
            entity.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(FiledMatterId, "C's governing record, direct");
            entity.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        }

        h.ArchivedAttachments.Should().ContainSingle();
        DocumentQuestions(h).Should().HaveCount(2, "the owner is asked for each DOCUMENT (uac-r2 Q2)")
            .And.OnlyContain(c => c.Parents.Any(p => p.RecordId == FiledMatterId), "with C's filing staged on it");
        h.DocumentUpdates.Should().BeEmpty("filing, owner and Access Permission are all in the one create (condition 2)");
    }

    // ── idempotence (condition 7): a later mirror or backfill pass over the send's .eml and attachment plans nothing ─────

    [Fact]
    public async Task ResolvedSend_TheEmlAndAttachment_AreAlreadyAligned_AndTheirOwnerQuestionIsTheMirrorsOwn()
    {
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync(exhibit);

        await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, exhibit)));

        var targets = EmailDocumentFilingMirror.TargetsOf(CreatedCommunication(h));
        targets.Should().NotBeNull();
        var questions = DocumentQuestions(h);
        var stored = h.ArchivedEmls.Concat(h.ArchivedAttachments).Select(d => ArchivedEmlNarrowing.AsStored(d.Entity, d.Id)).ToList();
        stored.Should().HaveCount(2);
        foreach (var document in stored)
        {
            EmailDocumentFilingMirror.Aligned(document, targets!).Should().BeTrue(
                "the mirror's and the backfill's plan for it is empty: it already holds C's filing in every owned column");
            var reparent = RecordOwnershipContext.ForChild(document);
            questions.Should().Contain(q => q.Parents.SequenceEqual(reparent.Parents),
                "the create asked the owner question a re-file of the stored document asks, so both answer the same owner");
        }
    }

    // ── must not fire: an unfiled send (no status) writes no filing ─────────────────────────────────────────────────

    [Fact]
    public async Task UnresolvedSend_TheAttachmentAndEml_CarryNoFiling_AsToday()
    {
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync(exhibit);

        await h.Sut.SendAsync(Request(SendMode.SharedMailbox, exhibit));

        CreatedCommunication(h).Attributes.Should().NotContainKey("sprk_associationstatus");
        foreach (var (entity, _) in h.ArchivedAttachments.Concat(h.ArchivedEmls))
        {
            entity.GetAttributeValue<EntityReference>("sprk_matter").Should().BeNull();
            entity.Attributes.Keys.Should().NotContain(k => k.StartsWith("sprk_related", StringComparison.Ordinal) && k != "sprk_relatedcommunication");
        }

        DocumentQuestions(h).Should().BeEmpty("nothing of C's filing applies, so no document owner question is asked");
    }

    // ── a secure C: the helper asks the resolver about each document with C's secure filing staged ─────────────────────

    [Fact]
    public async Task ResolvedSendToASecureMatter_TheHelperAsksTheResolverForTheDocumentsWithTheSecureMatterStaged()
    {
        // The double below answers the Secure team for any document filed to the secure matter, so the owner that lands on the
        // document would only echo it. What the helper decides is the QUESTION: for each document it asks the resolver as a
        // child with C's secure filing staged (uac-r2 Q2), and files the document there. The real resolver's answer (the Secure
        // Record Owners team, secure-if-any) is proved over the real RecordOwnershipResolver in
        // EmailDocumentFilingCreatePathTests.ASecureEmail_ItsDocumentIsCreatedOwnedByTheSecureTeam.
        var secureMatter = Guid.NewGuid();
        var secureTeam = Guid.NewGuid();
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync([exhibit], (world, communicationId) =>
        {
            SecureMatter(world, secureMatter, "drive-secure-m7");
            world.Rows[("sprk_communication", communicationId)] = new Entity("sprk_communication", communicationId)
            {
                ["sprk_regardingmatter"] = new EntityReference("sprk_matter", secureMatter),
            };
        }, communicationFromWorld: true);
        h.Ownership.AnswerFor = c => c.ChildEntityLogicalName == "sprk_document" && c.Parents.Any(p => p.RecordId == secureMatter)
            ? RecordOwnerResolution.Owned(secureTeam) with { IsSecureOwner = true }
            : null;

        var response = await h.Sut.SendAsync(Request(SendMode.SharedMailbox, exhibit) with
        {
            Associations = [new CommunicationAssociation { EntityType = "sprk_matter", EntityId = secureMatter }],
        });

        response.ArchivedDocumentId.Should().NotBeNull("(warning: {0})", response.ArchivalWarning);
        var documents = h.ArchivedAttachments.Concat(h.ArchivedEmls).ToList();
        documents.Should().HaveCount(2);
        DocumentQuestions(h).Should().HaveCount(2, "the owner is asked once for each document, not once for C")
            .And.OnlyContain(c => c.Parents.Any(p => p.RecordId == secureMatter), "with the secure matter staged as the document's filing");
        foreach (var (entity, _) in documents)
            entity.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(secureMatter, "filed where the question was asked");
    }

    // ── round 5d item 4: the send path hands the helper the synchronizer its scope serves ─────────────────────────────────

    [Fact]
    public async Task ResolvedSendToASecureMatter_ItsDocumentsCreatedFiled_AreSharedAtOnceWithTheSecureRecordsPeople_ThroughTheScopesSynchronizer()
    {
        // CommunicationService.CreateEmailDocumentAsync resolves uac-r2's REAL synchronizer from a scope of its factory and hands
        // it to the create-time helper. Fails when that call site passes none: the documents are then shared only at the */2
        // reconcile, and the helper logs "no secure sharee mirror is composed".
        var secureMatter = Guid.NewGuid();
        var sharee = Guid.NewGuid();
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var mirror = new ShareMirror();
        mirror.World.SecureRoot("sprk_matter", secureMatter);
        mirror.Table.Seed("sprk_matter", secureMatter, Spaarke.Dataverse.DataversePrincipalRef.User(sharee), 262167);
        var log = new Sprk.Bff.Api.Tests.Auth.Finance.CapturingLogger<CommunicationService>();
        var h = await BuildAsync([exhibit], (world, communicationId) =>
        {
            SecureMatter(world, secureMatter, "drive-secure-m7");
            world.Rows[("sprk_communication", communicationId)] = new Entity("sprk_communication", communicationId)
            {
                ["sprk_regardingmatter"] = new EntityReference("sprk_matter", secureMatter),
            };
        }, communicationFromWorld: true, shareMirror: mirror, logger: log);
        h.Ownership.AnswerFor = c => c.ChildEntityLogicalName == "sprk_document" && c.Parents.Any(p => p.RecordId == secureMatter)
            ? RecordOwnerResolution.Owned(Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.SecureTeam) with { IsSecureOwner = true }
            : null;

        var response = await h.Sut.SendAsync(Request(SendMode.SharedMailbox, exhibit) with
        {
            Associations = [new CommunicationAssociation { EntityType = "sprk_matter", EntityId = secureMatter }],
        });

        response.ArchivedDocumentId.Should().NotBeNull("(warning: {0})", response.ArchivalWarning);
        var documents = h.ArchivedAttachments.Concat(h.ArchivedEmls).ToList();
        documents.Should().HaveCount(2);
        foreach (var (entity, id) in documents)
        {
            entity.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(secureMatter, "created filed");
            mirror.Table.MaskOf("sprk_document", id, Spaarke.Dataverse.DataversePrincipalRef.User(sharee))
                .Should().NotBeNull("shared at create with the person who reaches the secure matter through a share");
        }

        log.Entries.Should().NotContain(e => e.Message.Contains("no secure sharee mirror is composed"));
    }

    // ── round 5b item 1 (owner ruling 2026-10-06, option A): a secure source's copy keeps its own secure placement ───────

    [Fact]
    public async Task ResolvedSend_TheCopyOfASecureSource_KeepsOnlyItsSecureRecord_AndIsNotFiledLikeTheEmail()
    {
        // The email is Resolved on an ordinary matter (sprk_matter); the attachment's source is filed to a SECURE project
        // (sprk_project). The copy goes to the project's container carrying the project, and nothing of the email's filing is
        // added to it: it is as protected as its source (before round 5b it was filed to both, and so filed on its own for good).
        var secureProject = Guid.NewGuid();
        var source = Doc("drive-secure-p1", "item-plan", "privileged-plan.docx");
        var h = await BuildAsync([source], (world, _) =>
        {
            world.Rows[("sprk_project", secureProject)] = new Entity("sprk_project", secureProject)
            {
                ["sprk_issecure"] = true,
                ["sprk_containerid"] = "drive-secure-p1",
                ["owningbusinessunit"] = new EntityReference("businessunit", TestRecordContainerResolver.PointerWorldRootBusinessUnit),
            };
            world.SecureClaims["drive-secure-p1"] = ("sprk_project", secureProject);
            var row = TestRecordContainerResolver.DocumentPointerWorld.Document(source.Id);
            row["sprk_project"] = new EntityReference("sprk_project", secureProject);
            world.Rows[("sprk_document", source.Id)] = row;
        });

        var response = await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, source)));

        response.ArchivedDocumentId.Should().NotBeNull("(warning: {0})", response.ArchivalWarning);
        var copy = h.ArchivedAttachments.Should().ContainSingle().Subject.Entity;
        copy.GetAttributeValue<string>("sprk_graphdriveid").Should().Be("drive-secure-p1", "in its source's secure container");
        copy.GetAttributeValue<EntityReference>("sprk_project").Id.Should().Be(secureProject, "the source's secure record");
        copy.GetAttributeValue<EntityReference>("sprk_matter").Should().BeNull("never the email's matter");
        copy.Attributes.Keys.Should().NotContain(k => k.StartsWith("sprk_related", StringComparison.Ordinal) && k != "sprk_relatedcommunication");
        DocumentQuestions(h).Should().NotContain(c => c.Parents.Any(p => p.RecordId == FiledMatterId) && c.Parents.Any(p => p.RecordId == secureProject),
            "the copy is never asked about with the email's filing staged on it");
        h.ArchivedEmls.Should().ContainSingle().Which.Entity.GetAttributeValue<EntityReference>("sprk_matter").Id
            .Should().Be(FiledMatterId, "the email's own .eml is still filed like it");
        h.DocumentUpdates.Should().BeEmpty();
    }

    // ── an internal-only C: its documents stay hidden on the external lists (1 hop, derived) ─────────────────────────────

    [Fact]
    public async Task ResolvedInternalOnlySend_TheFiledAttachment_StaysHiddenExternally()
    {
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync(exhibit);

        await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, exhibit)) with { IsInternalOnly = true });

        var (attachment, id) = h.ArchivedAttachments.Should().ContainSingle().Subject;
        attachment.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(FiledMatterId, "filed like C");
        var world = new ArchivedEmlNarrowing.World();
        world.AddCommunication(h.CommunicationId, internalOnly: true, threadPrivacy: (int)ThreadPrivacyState.Open);
        var (visible, reason) = await ArchivedEmlNarrowing.ExternalAsync(ArchivedEmlNarrowing.AsStored(attachment, id), world);
        visible.Should().BeFalse("a contact of the matter never reads an internal-only email's document");
        reason.Should().Be(DocumentNarrowingReason.CommunicationHidden);
    }

    // ── condition 5: an owner refused for the document → created unfiled, as before; the email is still processed ──────

    [Fact]
    public async Task ResolvedSend_TheDocumentsOwnerRefused_TheAttachmentAndEmlAreCreatedUnfiled_AndTheSendStillSucceeds()
    {
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync(exhibit);
        h.Ownership.AnswerFor = c => c.ChildEntityLogicalName == "sprk_document"
            ? RecordOwnerResolution.Refused(RecordOwnerRefusal.SecureParentNotIsolated, "test: refused")
            : null;

        var response = await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, exhibit)));

        response.ArchivedDocumentId.Should().NotBeNull("never fail the email");
        response.ArchivalWarning.Should().BeNull();
        foreach (var (entity, _) in h.ArchivedAttachments.Concat(h.ArchivedEmls))
        {
            entity.GetAttributeValue<EntityReference>("sprk_matter").Should().BeNull("never filed outside the rules");
            entity.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId,
                "owned as before (C's content owner)");
        }

        h.ArchivedAttachments.Should().ContainSingle("created unfiled, not dropped");
        h.DocumentUpdates.Should().BeEmpty();
    }

    // ── path 3: the on-demand archive of a Received email ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(AssociationStatusCodes.Resolved, true)]
    [InlineData(AssociationStatusCodes.Suggested, false)]
    public async Task OnDemandArchive_OfAReceivedEmail_IsFiledOnlyWhenTheEmailIsResolved(int status, bool filed)
    {
        var communication = FiledCommunication(CommunicationDirection.Incoming);
        communication["sprk_associationstatus"] = new OptionSetValue(status);
        var h = await BuildAsync([], arrange: null, onDemand: new OnDemand(communication, []));

        await h.Sut.ArchiveExistingAsync(communication.Id, CancellationToken.None);

        var (eml, _) = h.ArchivedEmls.Should().ContainSingle().Subject;
        if (filed)
            eml.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(FiledMatterId);
        else
            eml.GetAttributeValue<EntityReference>("sprk_matter").Should().BeNull("only a Resolved email is confirmed (owner Q1)");
        h.DocumentUpdates.Should().BeEmpty();
    }
}
