// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 2C (owner ruling 2026-12-06 "Narrow the mirror"; uac-r2 gate checks
//     1-3) — ONE classifier (EmailDocumentClassifier.Classify) decides which of an email communication C's documents move: its
//     archives, the children of an archive, and documents linked directly to C whose sprk_sourcetype is Email Archive or Email
//     Attachment. Every other document linked to C is hand-linked (LinkedOnly): no write of any kind on any mirror path (a person's
//     re-file, a re-file with no person, the plain writers' run, the marked retry), never pending, reported. A missing or unknown
//     source type fails closed. sprk_sourcetype only NARROWS; it never grants or widens (R2-S4).
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's
// rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorHandLinkedTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    /// <summary>A document linked to C directly and filed to C's prior record, with no email source type (hand-linked).</summary>
    private static readonly Guid Linked = Guid.Parse("15415415-0000-4000-8000-000000000601");

    /// <summary>A second one, to cover several source-type spellings in one world.</summary>
    private static readonly Guid LinkedToo = Guid.Parse("15415415-0000-4000-8000-000000000602");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static (string, object) LinkedToC => ("sprk_relatedcommunication", CommunicationRef);

    private static (string, object) SourceType(int value) => ("sprk_sourcetype", new OptionSetValue(value));

    /// <summary>C on <see cref="OldMatter"/>, its standard email documents there, and <see cref="Linked"/> hand-linked to C on the
    /// same matter (so it would follow C and, with no person, would be filed to exactly C's prior records).</summary>
    private static EmailFilingMirrorWorld WorldWithAHandLinkedDocument(params (string, object)[] linkedColumns)
    {
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Document(Linked, linkedColumns.Append(LinkedToC).Append(("sprk_matter", MatterRef(OldMatter))).ToArray());
        return world;
    }

    /// <summary>Gate check 1: no filing change, no owner move, no restamp, no index job, no write of any kind.</summary>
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
        Held(world.Row(document), "sprk_matter").Should().Be(OldMatter, "it stays on the record it was filed to");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The classifier: four classes; a missing or unknown source type fails closed
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static Entity Doc(Guid id, params (string Column, object Value)[] columns)
    {
        var entity = new Entity("sprk_document", id);
        foreach (var (column, value) in columns)
            entity[column] = value;
        return entity;
    }

    [Fact]
    public void TheClassifier_GivesTheFourClasses_AndFailsClosedOnAMissingOrUnknownSourceType()
    {
        var archive = Guid.NewGuid();
        var child = Guid.NewGuid();
        var archivedAttachment = Guid.NewGuid();
        var attachment = Guid.NewGuid();
        var noType = Guid.NewGuid();
        var unknownType = Guid.NewGuid();
        var otherCommunication = Guid.NewGuid();
        var flaggedOfAnother = Guid.NewGuid();
        var elsewhereChild = Guid.NewGuid();
        var otherArchive = Guid.NewGuid();

        var classes = EmailDocumentClassifier.Classify(
            [
                Doc(archive, LinkedToC, ("sprk_isemailarchive", true)),
                Doc(child, ("sprk_parentdocument", new EntityReference("sprk_document", archive))),
                Doc(archivedAttachment, LinkedToC, SourceType(659490003)),
                Doc(attachment, LinkedToC, SourceType(659490004)),
                Doc(noType, LinkedToC),
                Doc(unknownType, LinkedToC, SourceType(659490001)),
                Doc(otherCommunication, ("sprk_relatedcommunication", new EntityReference("sprk_communication", Guid.NewGuid())), SourceType(659490004)),
                Doc(flaggedOfAnother, ("sprk_relatedcommunication", new EntityReference("sprk_communication", Guid.NewGuid())),
                    ("sprk_isemailarchive", true)),
                // Saved under an archive of ANOTHER communication: not an archive of C.
                Doc(elsewhereChild, ("sprk_parentdocument", new EntityReference("sprk_document", otherArchive)), LinkedToC),
            ],
            CommunicationId);

        classes[archive].Should().Be(EmailDocumentClass.Archive);
        classes[child].Should().Be(EmailDocumentClass.ArchiveChild);
        classes[archivedAttachment].Should().Be(EmailDocumentClass.EmailAttachment, "a directly linked document with the Email Archive source type");
        classes[attachment].Should().Be(EmailDocumentClass.EmailAttachment);
        classes[noType].Should().Be(EmailDocumentClass.LinkedOnly, "a MISSING source type fails closed (gate check 2)");
        classes[unknownType].Should().Be(EmailDocumentClass.LinkedOnly, "an unknown source type fails closed (gate check 2)");
        classes[otherCommunication].Should().Be(EmailDocumentClass.LinkedOnly, "it is linked to another communication");
        classes[flaggedOfAnother].Should().Be(EmailDocumentClass.LinkedOnly, "the archive flag alone, on another communication's row, is not an archive of C");
        classes[elsewhereChild].Should().Be(EmailDocumentClass.LinkedOnly, "its parent is no archive of C, and it has no email source type");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Gate check 1, must-not-move: a hand-linked document gets no write on any mirror path, and is counted
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task APersonsReFile_WithWrite_LeavesAHandLinkedDocumentWhereItIs_CountsIt_AndMovesTheEmailDocuments()
    {
        // The document is filed to exactly C's prior record, so under the old rule it followed C and a person with Write moved it.
        var world = WorldWithAHandLinkedDocument();
        var version = world.Directory.Version("sprk_document", Linked);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse();
        ShouldBeUntouched(world, Linked, version);
        answer.EmailDocumentsHandLinked.Should().BeEquivalentTo(new[] { Linked }, "the count appears in the result (gate check 1)");
        answer.DocumentFilingUnfinished.Should().BeFalse("a hand-linked document is never pending");
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter, "the email documents still follow C");
        world.DocumentRightsAsked.Should().NotContain(Linked, "no right is asked for a document nothing is written to");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("a hand-linked document never enters the marker");
        world.MirrorLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Information && e.Message.Contains(Linked.ToString()) && e.Message.Contains("hand-linked"));
    }

    [Fact]
    public async Task AReFileWithNoPerson_LeavesAHandLinkedDocumentFiledToExactlyCsPriorRecords_AndCountsIt()
    {
        // With no person a document filed to exactly C's prior records is vouched (NoPersonScope). A hand-linked one is no
        // candidate at all.
        var world = WorldWithAHandLinkedDocument();
        var version = world.Directory.Version("sprk_document", Linked);

        var answer = await world.RefileAsync(MoveTo(NewMatter));

        answer.IsRefused.Should().BeFalse();
        ShouldBeUntouched(world, Linked, version);
        answer.EmailDocumentsHandLinked.Should().Equal(Linked);
        answer.EmailDocumentsNotMovedWithoutPerson.Should().NotContain(Linked, "it is not an email document that merely was not vouched");
        Held(world.Row(Attachment), "sprk_matter").Should().Be(NewMatter, "the attachment with the email source type is vouched and moves");
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(659490000)] // User Upload
    [InlineData(659490001)] // Email Received
    [InlineData(659490005)] // Import
    public async Task AHandLinkedDocument_WithAnySourceTypeButTheTwoEmailOnes_IsNeverWritten_InApplyAndPassAlike(int? sourceType)
    {
        var world = WorldWithAHandLinkedDocument(sourceType is { } value ? [SourceType(value)] : []);
        var version = world.Directory.Version("sprk_document", Linked);

        await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));
        ShouldBeUntouched(world, Linked, version);

        // And again with no person, from the new filing back to the old one.
        await world.RefileAsync(MoveTo(OldMatter));
        world.Directory.Version("sprk_document", Linked).Should().Be(version);
        world.DocumentWrites.Should().NotContain(w => w.Id == Linked);
    }

    [Fact]
    public async Task APlainWritersRun_LeavesAHandLinkedDocumentWhereItIs_AndCountsIt()
    {
        var world = WorldWithAHandLinkedDocument();
        var version = world.Directory.Version("sprk_document", Linked);
        var request = MoveTo(NewMatter);

        var answer = await world.NewMirror().AroundPlainWriteAsync(
            request,
            current: null,
            _ =>
            {
                var fields = request.ParentChanges.ToDictionary(c => c.Key, c => (object?)c.Value);
                world.Directory.Write("sprk_communication", CommunicationId, fields);
                foreach (var (column, value) in fields)
                {
                    world.Stamps.Set("sprk_communication", CommunicationId, column, value);
                    world.Shares.Set("sprk_communication", CommunicationId, column, value);
                }

                return Task.FromResult(true);
            },
            CancellationToken.None);

        answer.IsRefused.Should().BeFalse();
        ShouldBeUntouched(world, Linked, version);
        answer.EmailDocumentsHandLinked.Should().Equal(Linked);
        Held(world.Row(Attachment), "sprk_matter").Should().Be(NewMatter);
    }

    [Fact]
    public async Task TheMarkedRetry_DropsAHandLinkedDocumentTheMarkerListsAsPending_AndClearsOnceTheOthersAreAligned()
    {
        // A marker written before this rule lists the hand-linked document as pending. It is dropped like any document that no
        // longer follows; the marker clears normally once the others align.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)),
            (Marker, EmailDocumentFilingPendingMarker.Serialize(
                new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)], [Eml, Linked]).Value!));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Linked, LinkedToC, ("sprk_matter", MatterRef(OldMatter)));
        var version = world.Directory.Version("sprk_document", Linked);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        ShouldBeUntouched(world, Linked, version);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("the marker clears once the others align");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Must-move: a directly linked document with an email source type still follows
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(659490004, true)]
    [InlineData(659490004, false)]
    [InlineData(659490003, true)]
    [InlineData(659490003, false)]
    public async Task ADirectlyLinkedDocument_WithAnEmailSourceType_StillFollows(int sourceType, bool byAPerson)
    {
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Document(LinkedToo, LinkedToC, SourceType(sourceType), ("sprk_matter", MatterRef(OldMatter)));

        var answer = await world.RefileAsync(MoveTo(NewMatter, byAPerson ? world.Caller(ReadAndAppendTo) : null));

        answer.EmailDocumentsHandLinked.Should().BeEmpty();
        Held(world.Row(LinkedToo), "sprk_matter").Should().Be(NewMatter);
        world.DocumentWrites.Should().ContainSingle(w => w.Id == LinkedToo && w.Applied);
    }
}
