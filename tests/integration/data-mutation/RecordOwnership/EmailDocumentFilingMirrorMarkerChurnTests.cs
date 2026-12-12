// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 2C (marker churn, found by part 2A) — a retry that fails again used to
//     rewrite C's marker with the same content, so a stuck C's row version changed on every run and any writer whose write of C is
//     conditional on the version it read got a needless conflict. The marker is now written only when its content (the time it was
//     first set, the prior records, the pending documents) differs from the one C holds.
//
// The REAL mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are
// the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorMarkerChurnTests
{
    private static readonly DateTime FirstSet = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static (string, object) LinkedToC => ("sprk_relatedcommunication", CommunicationRef);

    private static string MarkerOf(Guid[] prior, Guid[] pending) =>
        EmailDocumentFilingPendingMarker.Serialize(FirstSet, prior.Select(MatterRef), pending).Value!;

    private static void CannotBeFiled(EmailFilingMirrorWorld world, params Guid[] documents) =>
        world.BeforeDocumentWrite = id =>
        {
            if (documents.Contains(id))
            {
                world.Directory.Write(
                    "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });
            }
        };

    /// <summary>C on <see cref="NewMatter"/> holding <paramref name="marker"/>, its .eml still on the old matter.</summary>
    private static EmailFilingMirrorWorld MarkedWorld(string marker)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)marker));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        return world;
    }

    [Fact]
    public async Task ARetryThatChangesNothing_WritesNothingToC_AndItsRowVersionStaysWhereItWas()
    {
        // The marker already holds what a retry would write: the records C was filed to (the old matter, and the new one a retry
        // adds to the prior it reads), the same pending document, the time it was first set.
        var world = MarkedWorld(MarkerOf([OldMatter, NewMatter], [Eml]));
        CannotBeFiled(world, Eml);
        var version = world.Directory.Version("sprk_communication", CommunicationId);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending);
        world.MarkerWrites.Should().BeEmpty("the same marker is not rewritten");
        world.Directory.Version("sprk_communication", CommunicationId).Should().Be(version, "C's row version does not move");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(MarkerOf([OldMatter, NewMatter], [Eml]));
    }

    [Fact]
    public async Task ARetryThatFailsAgain_RewritesTheMarkerAtMostOnce_ThenLeavesCsRowVersionAlone()
    {
        // The first retry may widen the prior (it reads C's filing as it is now); every retry after it changes nothing.
        var world = MarkedWorld(MarkerOf([OldMatter], [Eml]));
        CannotBeFiled(world, Eml);
        (await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None))
            .Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending);
        var writes = world.MarkerWrites.Count;
        var version = world.Directory.Version("sprk_communication", CommunicationId);

        for (var run = 0; run < 3; run++)
        {
            (await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None))
                .Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending);
        }

        world.MarkerWrites.Should().HaveCount(writes, "a stuck C is not rewritten by each run");
        world.Directory.Version("sprk_communication", CommunicationId).Should().Be(version);
        EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker)).Since
            .Should().Be(FirstSet, "the marker keeps the time it was first set");
    }

    [Fact]
    public async Task ARetryWhosePendingSetChanged_StillWritesTheMarker()
    {
        // Two documents pending; the attachment moves, the .eml cannot: the marker now lists the .eml alone.
        var world = MarkedWorld(MarkerOf([OldMatter, NewMatter], [Eml, Attachment]));
        world.Document(Attachment, LinkedToC, EmailAttachmentSource, ("sprk_matter", MatterRef(OldMatter)));
        CannotBeFiled(world, Eml);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending);
        Held(world.Row(Attachment), "sprk_matter").Should().Be(NewMatter);
        world.MarkerWrites.Should().ContainSingle("a changed pending set is written");
        EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker)).Pending
            .Should().Equal(Eml);
    }

    [Fact]
    public async Task ARetryWhosePriorGrew_StillWritesTheMarker()
    {
        // The stored prior lacks the record C is filed to now; the retry reads both, so the content differs.
        var world = MarkedWorld(MarkerOf([OldMatter], [Eml]));
        CannotBeFiled(world, Eml);

        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        world.MarkerWrites.Should().ContainSingle("a changed prior is written");
        EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker)).Prior
            .Select(r => r.Id).Should().BeEquivalentTo([OldMatter, NewMatter]);
    }

    [Fact]
    public async Task AFirstSetOfTheMarker_IsStillWritten()
    {
        // A re-file whose document cannot be moved: C holds no marker yet.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        CannotBeFiled(world, Eml);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(AccessRights.Read | AccessRights.AppendTo)));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        world.MarkerWrites.Should().ContainSingle();
        EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker)).Pending
            .Should().Contain(Eml);
    }
}
