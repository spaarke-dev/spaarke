// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 part 2 (uac-r2 gate F1, agreed design) — only an email document that
//     FOLLOWS its communication C moves with it: every record it is filed to is one C was filed to before the move (rule A/B). A
//     document filed on its own gets no write of any kind (rule C); a person's re-file needs the person's Write on each document
//     (rule D); a pass with no person moves only what the marker lists (rule E); the marker is set and cleared conditionally on
//     C's row version (rule F); C is re-read and aligned only when its filing changed (rule G, K1).
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's
// rights are the only doubles, ADR-038 §4).

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorFollowsTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    /// <summary>An ordinary matter whose Access Permission is Restricted (not a secure record).</summary>
    private static readonly Guid RestrictedMatter = Guid.Parse("15415415-0000-4000-8000-000000000301");

    /// <summary>A matter of another business unit.</summary>
    private static readonly Guid OtherUnitMatter = Guid.Parse("15415415-0000-4000-8000-000000000302");

    /// <summary>An email document of C that someone filed on its own, away from C's records.</summary>
    private static readonly Guid OnItsOwn = Guid.Parse("15415415-0000-4000-8000-000000000303");

    /// <summary>An email document of C filed to nothing.</summary>
    private static readonly Guid Unfiled = Guid.Parse("15415415-0000-4000-8000-000000000304");

    private static readonly Guid Event = Guid.Parse("15415415-0000-4000-8000-000000000305");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static (string, object) LinkedToC => ("sprk_relatedcommunication", CommunicationRef);

    /// <summary>C on <see cref="OldMatter"/> with its three email documents there (the .eml direct, the attachments related, as
    /// the create paths wrote them over time), a document hand-linked to the old matter, and <see cref="OnItsOwn"/>, linked to C
    /// but filed on its own to <paramref name="ownRecord"/> only.</summary>
    private static EmailFilingMirrorWorld WorldWithADocumentFiledOnItsOwn(Guid ownRecord)
    {
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Directory
            .WithOrdinaryRoot("sprk_matter", RestrictedMatter)
            .WithRecord("sprk_matter", OtherUnitMatter, OwnershipDirectory.CustomerChildBu, isSecure: false,
                owningTeam: OwnershipDirectory.CustomerChildTeam);
        world.Stamps.Add("sprk_matter", RestrictedMatter, ("sprk_accesspermission", new OptionSetValue(Restricted)));
        world.Document(OnItsOwn, EmailAttachmentSource, LinkedToC, ("sprk_matter", MatterRef(ownRecord)));
        return world;
    }

    private static void ShouldBeFiledOnlyTo(Entity row, Guid matter)
    {
        Held(row, "sprk_matter").Should().Be(matter, "the communication's primary goes to the direct lookup of its table");
        row.Attributes.ContainsKey("sprk_relatedmatter").Should().BeFalse("a stale related value the mirror owns is cleared");
    }

    /// <summary>Rule C: no filing change, no owner move, no restamp, no index job, no write of any kind.</summary>
    private static void ShouldBeUntouched(EmailFilingMirrorWorld world, Guid document, long version)
    {
        world.Directory.Version("sprk_document", document).Should().Be(version, "no write of any kind reaches the document");
        world.DocumentWrites.Should().NotContain(w => w.Id == document);
        world.Directory.ConditionalWrites.Should().NotContain(w => w.Id == document);
        world.Directory.Assignments.Should().NotContain(a => a.Id == document, "no team-ownership move");
        world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Id == document, "no restamp");
        world.Indexing.Verify(
            i => i.RefreshRefiledDocumentIndexAsync(
                It.Is<RefiledDocumentIndexRequest>(r => r.DocumentId == document), It.IsAny<CancellationToken>()),
            Times.Never, "no index job");
    }

    /// <summary>A marker C holds, as the mirror writes it.</summary>
    private static string MarkerOf(Guid[] prior, Guid[] pending) => EmailDocumentFilingPendingMarker.Serialize(
        new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), prior.Select(MatterRef), pending).Value!;

    private static EmailDocumentFilingPendingMarker.ParsedMarker StoredMarker(EmailFilingMirrorWorld world) =>
        EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker));

    /// <summary>Every attempt to write <paramref name="documents"/> meets another writer's change first: they are never filed.</summary>
    private static void CannotBeFiled(EmailFilingMirrorWorld world, params Guid[] documents) =>
        world.BeforeDocumentWrite = id =>
        {
            if (documents.Contains(id))
            {
                world.Directory.Write(
                    "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });
            }
        };

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // F1 must-fire: a document filed on its own stays, with no write of any kind
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<bool, string> OwnFilings => new()
    {
        { true, "restricted" },
        { false, "restricted" },
        { true, "other unit" },
        { false, "other unit" },
    };

    [Theory]
    [MemberData(nameof(OwnFilings))]
    public async Task ADocumentReFiledOnItsOwn_StaysWhereItIs_WithNoWriteOfAnyKind_WhileTheDocumentsThatFollowMove(
        bool byAPerson, string ownFiling)
    {
        // Gate F1: D, an email document of C, was re-filed on its own to a Restricted record R (or another unit's record). C moves
        // A → B — by a person with Read and AppendTo on B and Write on the documents, or with no person. D does not follow C: it
        // keeps R, its owner, its stamp, its container and its index; the documents on A move to B.
        var ownRecord = ownFiling == "restricted" ? RestrictedMatter : OtherUnitMatter;
        var world = WorldWithADocumentFiledOnItsOwn(ownRecord);
        var version = world.Directory.Version("sprk_document", OnItsOwn);

        var answer = await world.RefileAsync(MoveTo(NewMatter, byAPerson ? world.Caller(ReadAndAppendTo) : null));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse("a document filed on its own is not unfinished");
        Held(world.Row(OnItsOwn), "sprk_matter").Should().Be(ownRecord);
        ShouldBeUntouched(world, OnItsOwn, version);
        world.DocumentRightsAsked.Should().NotContain(OnItsOwn, "nothing is asked for a document that is not written");
        foreach (var document in EmailDocuments)
            ShouldBeFiledOnlyTo(world.Row(document), NewMatter);

        answer.EmailDocumentsFiledOnTheirOwn.Should().Equal(OnItsOwn);
        answer.EmailDocumentsNotWritable.Should().BeEmpty();
        world.MarkerWrites.Should().BeEmpty();
        world.MirrorLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information && e.Message.Contains("filed on their own"))
            .Which.Message.Should().Contain(OnItsOwn.ToString()).And.Contain(CommunicationId.ToString()).And.Contain("1 email");
    }

    // spaarke-ip-module-r1 task 030, uac-r2 C1: an email attachment of C on C's own matter that someone also filed under an IP
    // family (sprk_relatedipfamily, set by the family form's Documents grid) is filed on its own: it does not follow C, and the
    // mirror never writes it. No write the mirror makes names an IP column (it writes only EmailDocumentFilingMap.OwnedColumns).
    // Before C1 the IP link was not a filing link, so the attachment followed C to the new matter.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEmailDocumentAlsoFiledUnderAnIpFamily_DoesNotFollowC_AndNoWriteNamesAnIpColumn(bool byAPerson)
    {
        var family = Guid.Parse("15415415-0000-4000-8000-0000000003f1");
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Document(OnItsOwn, EmailAttachmentSource, LinkedToC, ("sprk_matter", MatterRef(OldMatter)),
            ("sprk_relatedipfamily", new EntityReference("sprk_ipfamily", family)));
        var version = world.Directory.Version("sprk_document", OnItsOwn);

        var answer = await world.RefileAsync(MoveTo(NewMatter, byAPerson ? world.Caller(ReadAndAppendTo) : null));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.Row(OnItsOwn), "sprk_matter").Should().Be(OldMatter);
        Held(world.Row(OnItsOwn), "sprk_relatedipfamily").Should().Be(family);
        ShouldBeUntouched(world, OnItsOwn, version);
        answer.EmailDocumentsFiledOnTheirOwn.Should().Equal(OnItsOwn);
        foreach (var document in EmailDocuments)
            ShouldBeFiledOnlyTo(world.Row(document), NewMatter);
        world.DocumentWrites.SelectMany(w => w.Fields.Keys)
            .Should().NotContain(["sprk_relatedipfamily", "sprk_relatedipright"], "the BFF never writes an IP link");
        EmailDocumentFilingMap.OwnedColumns.Should().NotContain(["sprk_relatedipfamily", "sprk_relatedipright"]);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Rule D: a person's Write on each document that follows
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task APersonWithoutWriteOnAFollowingDocument_LeavesIt_NeverPending_Reported_AndALaterRetryWithNoPersonDoesNotMoveIt()
    {
        // Rule D (option b): the person may not write the attachment, so it stays on the old matter and never enters the
        // marker; the .eml fails for an unrelated reason (another writer each time), so C is marked with the .eml only.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        CannotBeFiled(world, Eml);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo, null, Attachment)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeTrue("the .eml could not be moved");
        answer.EmailDocumentsNotWritable.Should().Equal(Attachment);
        answer.EmailDocumentsFiledOnTheirOwn.Should().BeEmpty();
        Held(world.Row(Attachment), "sprk_matter").Should().Be(OldMatter);
        world.DocumentWrites.Should().NotContain(w => w.Id == Attachment);
        ShouldBeFiledOnlyTo(world.Row(SavedAttachment), NewMatter);
        var marker = StoredMarker(world);
        marker.Pending.Should().Equal(Eml);
        world.MirrorLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Information && e.Message.Contains("may not be written") && e.Message.Contains(Attachment.ToString()));

        // The retry with no person (an app-context re-file of C that adds a project): it moves the .eml the marker lists, and
        // NOT the attachment, although it is on a record C was filed to before.
        world.BeforeDocumentWrite = null;
        var retry = await world.RefileAsync(RefileOf(null, ("sprk_regardingproject", ProjectRef(Project))));

        retry.IsRefused.Should().BeFalse(retry.Reason);
        retry.DocumentFilingUnfinished.Should().BeFalse();
        ShouldBeFiledOnlyTo(world.Row(Eml), NewMatter);
        Held(world.Row(Eml), "sprk_relatedproject").Should().Be(Project);
        Held(world.Row(Attachment), "sprk_matter").Should().Be(OldMatter, "a document the person might not write is never laundered");
        world.DocumentWrites.Should().NotContain(w => w.Id == Attachment);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("nothing it lists is pending any more");
    }

    [Fact]
    public async Task Control_APersonWithWriteOnTheFollowingDocuments_MovesThem()
    {
        var world = new EmailFilingMirrorWorld().StandardDocuments();

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.EmailDocumentsNotWritable.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            ShouldBeFiledOnlyTo(world.Row(document), NewMatter);
        world.DocumentRightsAsked.Should().BeEquivalentTo(EmailDocuments, "each document that follows is asked once");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Rule B: what follows
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ALegacyEventGovernedArchive_WithOnlyItsEventLink_Follows_AndMoves()
    {
        // D-218 linked an event-primary email's archive to its event only (sprk_relatedevent). The event is one C was filed to,
        // so the archive follows C when its matter moves, and takes the matter too.
        var world = new EmailFilingMirrorWorld();
        world.Directory.WithRecord("sprk_event", Event, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam);
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingevent", new EntityReference("sprk_event", Event)),
            ("sprk_regardingrecordid", Event.ToString()));
        world.EmlArchive(("sprk_relatedevent", new EntityReference("sprk_event", Event)));

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.EmailDocumentsFiledOnTheirOwn.Should().BeEmpty();
        Held(world.Row(Eml), "sprk_relatedevent").Should().Be(Event);
        Held(world.Row(Eml), "sprk_relatedmatter").Should().Be(NewMatter);
    }

    [Fact]
    public async Task ADocumentOnTheSameRecordInItsRelatedColumn_Follows_AsOneInItsDirectColumnDoes()
    {
        // The record is compared by table and id: the attachments hold the old matter in sprk_relatedmatter, the .eml in
        // sprk_matter. All follow.
        var world = new EmailFilingMirrorWorld();
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_relatedmatter", MatterRef(OldMatter)));

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.EmailDocumentsFiledOnTheirOwn.Should().BeEmpty();
        ShouldBeFiledOnlyTo(world.Row(Eml), NewMatter);
        ShouldBeFiledOnlyTo(world.Row(Attachment), NewMatter);
    }

    /// <summary>C Suggested on the old matter; its change confirms it (with the matter) as one write.</summary>
    private static Task<RecordOwnerResolution> ConfirmAsync(EmailFilingMirrorWorld world, Guid? matter, SecureRemovalCaller? caller)
    {
        var request = MoveTo(matter ?? NewMatter, caller);
        return world.Resolver.ReparentAsync(
            request,
            _ =>
            {
                var fields = new Dictionary<string, object?>
                {
                    ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
                };
                if (matter is { } moved)
                {
                    fields["sprk_regardingmatter"] = MatterRef(moved);
                    world.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(moved));
                    world.Shares.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(moved));
                }

                world.Directory.Write("sprk_communication", CommunicationId, fields);
                return Task.CompletedTask;
            },
            CancellationToken.None);
    }

    [Fact]
    public async Task ASuggestedEmailConfirmed_AnUnfiledDocumentFollows()
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        world.Document(Unfiled, EmailAttachmentSource, LinkedToC);

        var answer = await ConfirmAsync(world, NewMatter, world.Caller(ReadAndAppendTo));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.EmailDocumentsFiledOnTheirOwn.Should().BeEmpty();
        ShouldBeFiledOnlyTo(world.Row(Unfiled), NewMatter);
    }

    [Fact]
    public async Task Control_AConfirmedEmailFiledToARecord_AnUnfiledDocumentStays()
    {
        // C was filed (confirmed) to the old matter before the move, so a document filed to nothing was unfiled on its own.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Document(Unfiled, EmailAttachmentSource, LinkedToC);
        var version = world.Directory.Version("sprk_document", Unfiled);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.EmailDocumentsFiledOnTheirOwn.Should().Equal(Unfiled);
        ShouldBeUntouched(world, Unfiled, version);
        foreach (var document in EmailDocuments)
            ShouldBeFiledOnlyTo(world.Row(document), NewMatter);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Rule E: a pass with no person
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AMalformedMarker_APassWithNoPerson_MovesNothing_LeavesTheMarker_AndLogsAnError()
    {
        const string malformed = "{\"since\":\"not a time\"";
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), (Marker, (object)malformed));
        world.StandardDocuments();

        var answer = await world.RefileAsync(MoveTo(NewMatter));

        answer.DocumentFilingUnfinished.Should().BeTrue("the marker is still set");
        world.DocumentWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_matter").Should().Be(OldMatter);
        world.MarkerWrites.Should().BeEmpty();
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(malformed);
        world.MirrorLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Error && e.Message.Contains(CommunicationId.ToString()) && e.Message.Contains("invalid"));
    }

    [Fact]
    public async Task AnOverflowMarker_APassWithNoPerson_MovesNothing_AndLeavesTheMarker()
    {
        var overflow = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)], null).Value!;
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), (Marker, (object)overflow));
        world.StandardDocuments();

        var answer = await world.RefileAsync(MoveTo(NewMatter));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        world.DocumentWrites.Should().BeEmpty();
        world.MarkerWrites.Should().BeEmpty();
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(overflow);
        world.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("overflow"));
    }

    [Fact]
    public async Task AnOverflowMarker_APersonsPass_AlignsEveryFollower_AndClearsTheMarkerConditionally()
    {
        // C already on the new matter; the .eml is still on the old one (the overflow marker's prior), the attachments on the new.
        var overflow = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)], null).Value!;
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)overflow));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_matter", MatterRef(NewMatter)));
        var version = world.Directory.Version("sprk_communication", CommunicationId);

        var answer = await world.RefileAsync(RefileOf(world.Caller(ReadAndAppendTo), ("sprk_regardingproject", ProjectRef(Project))));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in new[] { Eml, Attachment })
        {
            ShouldBeFiledOnlyTo(world.Row(document), NewMatter);
            Held(world.Row(document), "sprk_relatedproject").Should().Be(Project);
        }

        world.MarkerWrites.Should().ContainSingle().Which.Value.Should().Be(DBNull.Value);
        world.Directory.ConditionalWrites.Should().ContainSingle(w =>
                w.Entity == "sprk_communication" && w.Fields.ContainsKey(Marker))
            .Which.Version.Should().NotBe(version.ToString(), "conditioned on the version read after C's own change");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    [Fact]
    public async Task APendingRetry_WithNoPerson_MovesOnlyThePendingDocuments_DropsOneThatNoLongerFollows_AndClearsWhenEmpty()
    {
        // C was moved to the new matter; the .eml and the attachment were left pending on the old one. Since then the attachment
        // was filed on its own to a Restricted record. The saved attachment is also on the old matter but NOT pending.
        var world = new EmailFilingMirrorWorld();
        world.Directory.WithOrdinaryRoot("sprk_matter", RestrictedMatter);
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)MarkerOf([OldMatter], [Eml, Attachment])));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_matter", MatterRef(RestrictedMatter)));
        world.Document(SavedAttachment,
            ("sprk_parentdocument", new EntityReference("sprk_document", Eml)), ("sprk_matter", MatterRef(OldMatter)));
        var attachmentVersion = world.Directory.Version("sprk_document", Attachment);
        var savedVersion = world.Directory.Version("sprk_document", SavedAttachment);

        var answer = await world.RefileAsync(RefileOf(null, ("sprk_regardingproject", ProjectRef(Project))));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        ShouldBeFiledOnlyTo(world.Row(Eml), NewMatter);
        ShouldBeUntouched(world, Attachment, attachmentVersion);
        answer.EmailDocumentsFiledOnTheirOwn.Should().Equal(Attachment);
        ShouldBeUntouched(world, SavedAttachment, savedVersion);
        world.MarkerWrites.Should().ContainSingle().Which.Value.Should().Be(DBNull.Value);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Rule F: the marker
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ASecondMoveWhilePending_PriorAndPendingAreUnions_AndTheDocumentsOnTheOlderFilingFollow()
    {
        // First move A → B: the .eml and the attachment cannot be written; the saved attachment moves to B.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        CannotBeFiled(world, Eml, Attachment);
        (await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)))).DocumentFilingUnfinished.Should().BeTrue();
        StoredMarker(world).Pending.Should().BeEquivalentTo(new[] { Eml, Attachment });

        // Second move B → B + project: the .eml (on A, the older filing) now moves; the attachment still cannot.
        CannotBeFiled(world, Attachment);
        var answer = await world.RefileAsync(RefileOf(world.Caller(ReadAndAppendTo), ("sprk_regardingproject", ProjectRef(Project))));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        ShouldBeFiledOnlyTo(world.Row(Eml), NewMatter);
        Held(world.Row(Eml), "sprk_relatedproject").Should().Be(Project, "a document on the older filing follows C");
        Held(world.Row(SavedAttachment), "sprk_relatedproject").Should().Be(Project);
        Held(world.Row(Attachment), "sprk_matter").Should().Be(OldMatter);
        var marker = StoredMarker(world);
        marker.Prior.Select(r => r.Id).Should().BeEquivalentTo(
            new[] { OldMatter, NewMatter, Project },
            "the union of the old prior, C's filing before this move, and the records this pass wrote documents to (gate K-a)");
        marker.Pending.Should().Equal(Attachment);
    }

    [Fact]
    public async Task AClearThatMeetsANewerVersionOfTheCommunication_LeavesTheMarker_AndIsUnfinished()
    {
        var existing = MarkerOf([OldMatter], [Eml]);
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)existing));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        var bumped = false;
        world.BeforeDocumentWrite = _ =>
        {
            if (bumped)
                return;
            bumped = true;
            world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?> { ["sprk_subject"] = "edited" });
        };

        var answer = await world.RefileAsync(RefileOf(world.Caller(ReadAndAppendTo), ("sprk_regardingproject", ProjectRef(Project))));

        answer.DocumentFilingUnfinished.Should().BeTrue("the marker could not be cleared");
        ShouldBeFiledOnlyTo(world.Row(Eml), NewMatter);
        world.MarkerWrites.Should().BeEmpty();
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(existing);
        world.Directory.ConditionalWrites.Should().Contain(w =>
            w.Entity == "sprk_communication" && w.Fields.ContainsKey(Marker) && !w.Applied);
        world.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("changed after this pass read"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMarkerThatCannotBeRead_IsNeverClearedOrOverwritten(bool aDocumentFails)
    {
        var existing = MarkerOf([OldMatter], [Eml]);
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), (Marker, (object)existing));
        world.StandardDocuments();
        if (aDocumentFails)
            CannotBeFiled(world, Attachment);
        world.AppOnly
            .Setup(e => e.RetrieveAsync(
                "sprk_communication", It.IsAny<Guid>(), It.Is<string[]>(c => c.Contains(Marker)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Dataverse timed out."));

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeTrue("whether C is marked is not known");
        world.MarkerWrites.Should().BeEmpty();
        world.Directory.ConditionalWrites.Should().NotContain(w => w.Entity == "sprk_communication" && w.Fields.ContainsKey(Marker));
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(existing);
        if (aDocumentFails)
            world.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Critical && e.Message.Contains("could not be read"));
    }

    [Fact]
    public async Task TheFirstSet_WhenTheCallerMayNotFileUnderTheConfirmedRecords_IsTheCappedOverflowMarker_AndTheGateHidesIt()
    {
        // The "caller may not file under C's records" path reads no document (fail closed), so its first set is overflow.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        world.StandardDocuments();
        var denied = new SecureRemovalCaller(
            _ => Task.FromResult<Guid?>(OwnershipDirectory.CallerUserId),
            (_, _) => Task.FromResult(AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo),
            (set, id, _) => Task.FromResult(id == Project ? AccessRights.None : ReadAndAppendTo | AccessRights.Write));

        var answer = await ConfirmAsync(world, NewMatter, denied);

        answer.DocumentFilingUnfinished.Should().BeTrue();
        world.DocumentWrites.Should().BeEmpty();
        var stored = world.CommunicationRow.GetAttributeValue<string>(Marker);
        stored.Should().NotBeNull();
        EmailDocumentFilingPendingMarker.Parse(stored).Overflow.Should().BeTrue();
        (await GateShowsAsync(stored)).Should().BeFalse("any marker hides the communication's documents from an external caller");
    }

    private static async Task<bool> GateShowsAsync(string? marker)
    {
        var thread = Guid.NewGuid();
        var row = new Dictionary<string, JsonElement>
        {
            [CommunicationOpenThreadGate.CommunicationPkField] = JsonSerializer.SerializeToElement(CommunicationId.ToString()),
            ["sprk_isinternalonly"] = JsonSerializer.SerializeToElement(false),
            [CommunicationOpenThreadGate.MessageThreadLookupValue] = JsonSerializer.SerializeToElement(thread.ToString()),
            ["sprk_accesspermission"] = JsonSerializer.SerializeToElement<object?>(null),
            [Marker] = JsonSerializer.SerializeToElement(marker),
        };
        var open = new Dictionary<string, JsonElement>
        {
            [CommunicationOpenThreadGate.ThreadPkField] = JsonSerializer.SerializeToElement(thread.ToString()),
            ["sprk_privacystate"] = JsonSerializer.SerializeToElement(100000000),
        };
        var visible = await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(
            [CommunicationId],
            (entitySet, _, _) => Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(
                entitySet == CommunicationOpenThreadGate.CommunicationSet ? [row] : [open]),
            CancellationToken.None,
            true);
        return visible.Contains(CommunicationId);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Rule G (K1): align only when C's filing changed
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TheCallersOwnChangeRefused_AlignsNothing_AndMarksNothing_EvenWhenAnotherWriterMovedTheCommunication()
    {
        // The caller's PATCH is refused by Dataverse (OwnedChildWrite's CallerWriteFailedException). Meanwhile another writer
        // moved C, so its filing as re-read differs from the one read before: still nothing is aligned on the refused caller's
        // behalf and nothing is marked.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        var refused = new OwnedChildWrite.CallerWriteFailedException(
            DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "Denied."));

        var act = () => world.Resolver.ReparentAsync(
            MoveTo(NewMatter, world.Caller(ReadAndAppendTo)),
            _ =>
            {
                world.Directory.Write("sprk_communication", CommunicationId,
                    new Dictionary<string, object?> { ["sprk_regardingproject"] = ProjectRef(Project) });
                throw refused;
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<OwnedChildWrite.CallerWriteFailedException>()).Which.Should().BeSameAs(refused);
        world.DocumentWrites.Should().BeEmpty();
        world.MarkerWrites.Should().BeEmpty();
        world.DocumentRightsAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task ASuggestedEmailConfirmed_WithNoLookupChange_StillAligns()
    {
        // The change confirms the Suggested filing and moves no lookup (the row's matter stays the old one): C's effective targets
        // went from none to the old matter, so its documents are brought to it (the attachments into the direct lookup).
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        world.EmlArchive(("sprk_relatedmatter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_relatedmatter", MatterRef(OldMatter)));

        var answer = await ConfirmAsync(world, matter: null, world.Caller(ReadAndAppendTo));

        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter, "no lookup moved");
        answer.DocumentFilingUnfinished.Should().BeFalse();
        ShouldBeFiledOnlyTo(world.Row(Eml), OldMatter);
        ShouldBeFiledOnlyTo(world.Row(Attachment), OldMatter);
    }
}
