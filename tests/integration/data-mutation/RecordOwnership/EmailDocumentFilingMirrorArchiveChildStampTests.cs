// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 2C (uac-r2 condition k, M9) —
//     EmailDocumentFilingMirror.StampArchiveChildrenAsync links a document saved under an .eml archive of C to C
//     (sprk_relatedcommunication) when it carries no communication link, conditional on its row version, and never overwrites a
//     link that is there. Report mode writes nothing. It runs before the backfill, so a stamped child is a candidate in the same run.
//
// The REAL mirror over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorArchiveChildStampTests
{
    /// <summary>A second child that already carries a link of its own (to another communication).</summary>
    private static readonly Guid LinkedChild = Guid.Parse("15415415-0000-4000-8000-000000000b01");

    /// <summary>A child of an archive of ANOTHER communication, with no link.</summary>
    private static readonly Guid ForeignChild = Guid.Parse("15415415-0000-4000-8000-000000000b02");

    private static readonly Guid ForeignArchive = Guid.Parse("15415415-0000-4000-8000-000000000b03");

    private static EntityReference EmlRef => new("sprk_document", Eml);

    private static EntityReference OtherCommunication { get; } = new("sprk_communication", Guid.Parse("15415415-0000-4000-8000-000000000b04"));

    /// <summary>C on <see cref="NewMatter"/>, its .eml, a parent-only child (no communication link), a child that already holds
    /// another communication's link, and a child of another communication's archive.</summary>
    private static EmailFilingMirrorWorld World(params (string Column, object Value)[] savedChildAlsoHolds)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));
        world.EmlArchive();
        world.Document(SavedAttachment, savedChildAlsoHolds.Prepend(("sprk_parentdocument", EmlRef)).ToArray());
        world.Document(LinkedChild, ("sprk_parentdocument", EmlRef), ("sprk_relatedcommunication", OtherCommunication));
        world.Document(ForeignArchive, ("sprk_relatedcommunication", OtherCommunication), ("sprk_isemailarchive", true));
        world.Document(ForeignChild, ("sprk_parentdocument", new EntityReference("sprk_document", ForeignArchive)));
        return world;
    }

    [Fact]
    public async Task Apply_StampsAParentOnlyChild_WithCOnly_AndNeverTouchesAChildThatHoldsALink()
    {
        var world = World();
        var linkedVersion = world.Directory.Version("sprk_document", LinkedChild);
        var foreignVersion = world.Directory.Version("sprk_document", ForeignChild);
        var emlVersion = world.Directory.Version("sprk_document", Eml);

        var result = await world.NewMirror().StampArchiveChildrenAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Stamped.Should().Be(1);
        result.Documents.Should().ContainSingle().Which.DocumentId.Should().Be(SavedAttachment);
        Held(world.Row(SavedAttachment), "sprk_relatedcommunication").Should().Be(CommunicationId);
        world.DocumentWrites.Should().ContainSingle(w => w.Id == SavedAttachment && w.Applied)
            .Which.Fields.Keys.Should().Equal(["sprk_relatedcommunication"], "the stamp writes that column and no other");
        Held(world.Row(LinkedChild), "sprk_relatedcommunication").Should().Be(OtherCommunication.Id, "a non-empty value is never overwritten");
        world.Directory.Version("sprk_document", LinkedChild).Should().Be(linkedVersion);
        world.Directory.Version("sprk_document", ForeignChild).Should().Be(foreignVersion, "a child of another communication's archive is not in scope");
        world.Directory.Version("sprk_document", Eml).Should().Be(emlVersion, "an archive is not a child");
        Held(world.Row(ForeignChild), "sprk_relatedcommunication").Should().BeNull();
        world.Directory.Assignments.Should().BeEmpty("the stamp writes one column: no owner move");
        world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task Apply_HoldsUacR2sLimits_FillOnly_ThroughTheAppPath_TheLinkColumnOnly_NoOwnerSecurityOrRecordColumn()
    {
        // Task 158 fix round 2, item B (uac-r2 ruling Q2): the stamp links the child to its own email and grants nothing.
        //  - fill-only: a filled link is never written (LinkedChild);
        //  - the payload is sprk_relatedcommunication = C and nothing else (no owner, sprk_issecure, sprk_accesspermission or
        //    any record lookup), and the child's stored values of those stay as they were;
        //  - it is written by the mirror's app-path writer as a row-versioned write, with no caller identity asked anything.
        var world = World(("sprk_issecure", true), ("sprk_accesspermission", new OptionSetValue(Restricted)));
        var before = world.Row(SavedAttachment);
        var ownerBefore = before.GetAttributeValue<EntityReference>("ownerid")?.Id;
        var linkedPayloads = new List<Dictionary<string, object>>();
        world.AppOnly
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_document", LinkedChild, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string _, Dictionary<string, object> fields, CancellationToken _) =>
            {
                linkedPayloads.Add(fields);
                return Task.CompletedTask;
            });

        var result = await world.NewMirror().StampArchiveChildrenAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Stamped.Should().Be(1);
        world.AppOnly.Verify(e => e.UpdateIfRowVersionMatchesAsync(
            "sprk_document",
            SavedAttachment,
            It.IsAny<string>(),
            It.Is<Dictionary<string, object>>(f => IsTheLinkToCOnly(f)),
            It.IsAny<CancellationToken>()), Times.Once, "the app-path writer, row-versioned, with the link column only");
        world.AppOnly.Verify(e => e.UpdateIfRowVersionMatchesAsync(
            "sprk_document", It.IsNotIn(SavedAttachment), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(),
            It.IsAny<CancellationToken>()), Times.Never, "no other document is written");
        world.AppOnly.Verify(e => e.UpdateAsync(
            "sprk_document", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()),
            Times.Never, "never an unconditional write");
        linkedPayloads.Should().BeEmpty("a filled link is never written, not even with the same value");

        var after = world.Row(SavedAttachment);
        after.GetAttributeValue<bool>("sprk_issecure").Should().BeTrue("sprk_issecure is never touched");
        after.GetAttributeValue<OptionSetValue>("sprk_accesspermission")?.Value.Should().Be(Restricted, "sprk_accesspermission is never touched");
        after.GetAttributeValue<EntityReference>("ownerid")?.Id.Should().Be(ownerBefore!.Value, "the owner is never touched");
        Held(after, "sprk_matter").Should().BeNull("no record lookup is written");
        Held(after, "sprk_parentdocument").Should().Be(Eml);
        world.Directory.Assignments.Should().BeEmpty();
        world.RightsAsked.Should().BeEmpty("no caller identity is involved: the BFF's app path");
        world.DocumentRightsAsked.Should().BeEmpty();
    }

    private static bool IsTheLinkToCOnly(Dictionary<string, object> fields) =>
        fields.Count == 1
        && fields.TryGetValue("sprk_relatedcommunication", out var value)
        && value is EntityReference link
        && link.LogicalName == "sprk_communication"
        && link.Id == CommunicationId;

    [Fact]
    public async Task Report_CountsWouldStamp_AndWritesNothing()
    {
        var world = World();
        var attempts = new List<string>();
        world.AppOnly
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string _, Dictionary<string, object> _, CancellationToken _) =>
            {
                attempts.Add($"{table} {id}");
                throw new InvalidOperationException("Test: a write was attempted.");
            });

        var result = await world.NewMirror().StampArchiveChildrenAsync(CommunicationId, apply: false, CancellationToken.None);

        result.Applied.Should().BeFalse();
        result.WouldStamp.Should().Be(1);
        result.Stamped.Should().Be(0);
        result.Failed.Should().Be(0, "a write attempt would be counted as a failure: none was made");
        attempts.Should().BeEmpty("report mode writes nothing");
        world.DocumentWrites.Should().BeEmpty();
        Held(world.Row(SavedAttachment), "sprk_relatedcommunication").Should().BeNull();
    }

    [Fact]
    public async Task ALinkSetSinceTheListing_IsAConflict_NeverOverwritten()
    {
        var world = World();
        world.BeforeDocumentWrite = id =>
        {
            if (id == SavedAttachment)
            {
                world.Directory.Write(
                    "sprk_document", id, new Dictionary<string, object?> { ["sprk_relatedcommunication"] = OtherCommunication });
            }
        };

        var result = await world.NewMirror().StampArchiveChildrenAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Conflict.Should().Be(1);
        result.Stamped.Should().Be(0);
        Held(world.Row(SavedAttachment), "sprk_relatedcommunication").Should().Be(OtherCommunication.Id, "the link that was set meanwhile stays");
    }

    [Fact]
    public async Task AStampedChild_IsABackfillCandidateInTheSameRun_WithItsLink()
    {
        var world = World();

        var stamp = await world.NewMirror().StampArchiveChildrenAsync(CommunicationId, apply: true, CancellationToken.None);
        var backfill = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        stamp.Stamped.Should().Be(1);
        backfill.Documents.Single(d => d.DocumentId == SavedAttachment).Class.Should().Be(EmailDocumentClass.ArchiveChild);
        backfill.Documents.Single(d => d.DocumentId == SavedAttachment).Outcome.Should().Be(BackfillDocumentOutcome.Filled);
        Held(world.Row(SavedAttachment), "sprk_relatedcommunication").Should().Be(CommunicationId);
        Held(world.Row(SavedAttachment), "sprk_matter").Should().Be(NewMatter);
    }

    [Fact]
    public async Task AListingOverTheCap_StampsNothing_AndSaysUnfinished()
    {
        var world = World();
        world.AppOnly
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new EntityCollection([new Entity("sprk_document", Guid.NewGuid())]) { MoreRecords = true }));

        var result = await world.NewMirror().StampArchiveChildrenAsync(CommunicationId, apply: true, CancellationToken.None);

        result.ListingTooLarge.Should().BeTrue();
        result.Documents.Should().BeEmpty();
        world.DocumentWrites.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInvoiceSubmissionC_IsSkippedAndCounted_NothingIsStamped_InApplyAndReport(bool apply)
    {
        // Part 2C2: the backfill already skips a submission C; the stamp must too (a submission email's documents stay as they are).
        var world = World();
        world.Document(Guid.Parse("15415415-0000-4000-8000-000000000a02"),
            EmailAttachmentSource, ("sprk_relatedcommunication", new EntityReference("sprk_communication", CommunicationId)),
            (InheritedAccessPermission.SubmissionMarkerColumn, true));
        var childVersion = world.Directory.Version("sprk_document", SavedAttachment);

        var result = await world.NewMirror().StampArchiveChildrenAsync(CommunicationId, apply, CancellationToken.None);

        result.Skipped.Should().Be(BackfillSkipReason.Submission);
        result.Documents.Should().BeEmpty("no child is in scope for a submission email");
        result.Stamped.Should().Be(0);
        result.WouldStamp.Should().Be(0);
        world.DocumentWrites.Should().BeEmpty();
        world.Directory.ConditionalWrites.Should().BeEmpty();
        world.Directory.Version("sprk_document", SavedAttachment).Should().Be(childVersion);
        Held(world.Row(SavedAttachment), "sprk_relatedcommunication").Should().BeNull();
    }
}
