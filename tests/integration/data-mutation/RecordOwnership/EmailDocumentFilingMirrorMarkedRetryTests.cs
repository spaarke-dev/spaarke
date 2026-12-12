// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 (uac-r2 binding condition j; owner rulings 2026-12-06) — the marked-C retry
//     (EmailDocumentFilingMirror.RetryMarkedAsync) is a pass with NO person and NO write of C's filing, run under gate F1's
//     NoPersonScope with the marker's pending ids: a pending document that still follows C moves, a document only in the
//     marker's prior does not, an invalid or overflow marker moves nothing and stays, and the marker is cleared only after the
//     pass's read-back shows nothing pending.
//
// The REAL mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are
// the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorMarkedRetryTests
{
    /// <summary>When the marker was first set (long before any run here).</summary>
    private static readonly DateTime FirstSet = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static (string, object) LinkedToC => ("sprk_relatedcommunication", CommunicationRef);

    private static string MarkerOf(Guid[] prior, Guid[] pending) =>
        EmailDocumentFilingPendingMarker.Serialize(FirstSet, prior.Select(MatterRef), pending).Value!;

    private static EmailDocumentFilingPendingMarker.ParsedMarker StoredMarker(EmailFilingMirrorWorld world) =>
        EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker));

    /// <summary>C on <see cref="NewMatter"/> (moved from <see cref="OldMatter"/> some time ago) holding <paramref name="marker"/>.</summary>
    private static EmailFilingMirrorWorld MarkedWorld(string marker)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)marker));
        return world;
    }

    private static void ShouldBeUntouched(EmailFilingMirrorWorld world, Guid document, long version)
    {
        world.Directory.Version("sprk_document", document).Should().Be(version, "no write of any kind reaches the document");
        world.DocumentWrites.Should().NotContain(w => w.Id == document);
    }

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
    // j, must fire: the pending document that still follows C moves; the marker is cleared after the read-back
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task APendingDocumentThatStillFollowsC_MovesWithNoPerson_AndTheMarkerIsClearedOnlyAfterTheReadBack()
    {
        // C was moved OldMatter → NewMatter long ago; the .eml was left pending on the old matter. The retry asks nobody's rights.
        var world = MarkedWorld(MarkerOf([OldMatter], [Eml]));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_matter", MatterRef(NewMatter)));
        var documentAtClear = (Guid?)null;
        world.BeforeMarkerWrite = () => documentAtClear = Held(world.Row(Eml), "sprk_matter");

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        world.DocumentWrites.Should().ContainSingle(w => w.Id == Eml && w.Applied);
        documentAtClear.Should().Be(NewMatter, "the marker is cleared only once the document is read back on C's filing");
        world.MarkerWrites.Should().ContainSingle().Which.Value.Should().Be(DBNull.Value);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        world.RightsAsked.Should().BeEmpty("a pass with no person asks nobody's rights");
        world.DocumentRightsAsked.Should().BeEmpty();
        world.DocumentWrites.Should().NotContain(w => w.Id == Attachment, "an aligned document is not written");
    }

    [Fact]
    public async Task ADocumentOnlyInTheMarkersPrior_NotPendingAndNotFiledToCsRecords_IsNotMoved_ButThePendingOneIs()
    {
        // The marker's prior alone vouches for nothing: the saved attachment is filed to the old matter (inside the prior, so it
        // follows C) but it is neither pending nor filed to exactly C's records, so a pass with no person leaves it.
        var world = MarkedWorld(MarkerOf([OldMatter], [Eml]));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(SavedAttachment,
            ("sprk_parentdocument", new EntityReference("sprk_document", Eml)), ("sprk_matter", MatterRef(OldMatter)));
        var savedVersion = world.Directory.Version("sprk_document", SavedAttachment);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned, "it was never pending, so nothing is left pending");
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        ShouldBeUntouched(world, SavedAttachment, savedVersion);
        Held(world.Row(SavedAttachment), "sprk_matter").Should().Be(OldMatter);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    [Fact]
    public async Task APendingDocumentThatNoLongerFollowsC_IsNeverWritten()
    {
        // Since the move the attachment was filed on its own to another project (a record C was never filed to).
        var world = MarkedWorld(MarkerOf([OldMatter], [Eml, Attachment]));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_project", ProjectRef(OtherProject)));
        var attachmentVersion = world.Directory.Version("sprk_document", Attachment);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        ShouldBeUntouched(world, Attachment, attachmentVersion);
        Held(world.Row(Attachment), "sprk_project").Should().Be(OtherProject);
    }

    [Fact]
    public async Task ARetryOfACommunicationWithNoMarker_WritesNothing()
    {
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned, "nothing is marked: nothing to retry");
        world.DocumentWrites.Should().BeEmpty("without a marker nothing is vouched and nothing moves (K1)");
        world.MarkerWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // j, must fire: an invalid or overflow marker moves nothing, stays, and is logged at Error with C's id
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<string, string> UnusableMarkers => new()
    {
        { "invalid json", "{not a marker" },
        { "overflow", EmailDocumentFilingPendingMarker.Serialize(FirstSet, [MatterRef(OldMatter)], null).Value! },
        { "unknown table", "{\"since\":\"2026-12-05T10:00:00.0000000Z\",\"prior\":[[\"not_a_table\",\"15415415-0000-4000-8000-000000000202\"]],\"pending\":[]}" },
    };

    [Theory]
    [MemberData(nameof(UnusableMarkers))]
    public async Task AnInvalidOrOverflowMarker_MovesNothing_KeepsTheMarker_AndLogsAnErrorNamingC(string _, string marker)
    {
        var world = MarkedWorld(marker);
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_matter", MatterRef(OldMatter)));

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.InvalidMarker);
        world.DocumentWrites.Should().BeEmpty("the set of documents is unknown: none moves");
        world.MarkerWrites.Should().BeEmpty("the marker is neither rewritten nor cleared");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker);
        Held(world.Row(Eml), "sprk_matter").Should().Be(OldMatter);
        world.MirrorLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Error && e.Message.Contains(CommunicationId.ToString()));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // j, must fire: a failed alignment leaves the marker set, and keeps the time it was FIRST set (condition l)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AFailedAlignment_LeavesTheMarkerSet_NamingTheDocumentStillPending_AndKeepsWhenItWasFirstSet()
    {
        var world = MarkedWorld(MarkerOf([OldMatter], [Eml]));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        CannotBeFiled(world, Eml);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending);
        Held(world.Row(Eml), "sprk_matter").Should().Be(OldMatter, "the conflicting write landed nothing");
        world.MarkerWrites.Should().NotContain(w => w.Value == DBNull.Value, "the marker is never cleared while a document is pending");
        var stored = StoredMarker(world);
        stored.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        stored.Pending.Should().Equal(Eml);
        stored.Since.Should().Be(FirstSet, "a retry that could not finish keeps the time the marker was first set, so it ages past the retry window");
    }

    [Fact]
    public async Task ARetryThatFailsOnce_ThenSucceeds_ClearsTheMarkerOnTheNextRun()
    {
        var world = MarkedWorld(MarkerOf([OldMatter], [Eml]));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        CannotBeFiled(world, Eml);
        (await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None))
            .Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending);

        world.BeforeDocumentWrite = null;
        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Round 6 item 3 (uac-r2 ruling): a move with no person never takes a document off an effectively Restricted record — it
    // waits for a person, as a secure exit does (held, Warning with the ids and sdap.restricted.exit_needs_person, still pending)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static readonly Guid WorkAssignment = Guid.Parse("15415415-0000-4000-8000-0000000006a1");
    private static readonly Guid ParentMatter = Guid.Parse("15415415-0000-4000-8000-0000000006a2");

    private static Dictionary<string, object> AccessPermission(int value) =>
        new() { ["sprk_accesspermission"] = new OptionSetValue(value) };

    /// <summary>C on <see cref="NewMatter"/>; its .eml left pending on <see cref="WorkAssignment"/> (the marker's prior), a work
    /// assignment of its own Standard filed under <see cref="ParentMatter"/> (whose own value is <paramref name="parentValue"/>).</summary>
    private static EmailFilingMirrorWorld PendingOnAWorkAssignmentUnder(int parentValue)
    {
        var world = MarkedWorld(EmailDocumentFilingPendingMarker.Serialize(
            FirstSet, [new EntityReference("sprk_workassignment", WorkAssignment)], [Eml]).Value!);
        world.Directory.WithRecord("sprk_matter", ParentMatter, OwnershipDirectory.ChildBu, isSecure: false,
            owningTeam: OwnershipDirectory.ChildTeam, extra: AccessPermission(parentValue));
        world.Directory.WithRecord("sprk_workassignment", WorkAssignment, OwnershipDirectory.ChildBu, isSecure: false,
            owningTeam: OwnershipDirectory.ChildTeam, extra: new Dictionary<string, object>
            {
                ["sprk_regardingmatter"] = MatterRef(ParentMatter),
                ["sprk_accesspermission"] = new OptionSetValue(Standard),
            });
        world.EmlArchive(("sprk_workassignment", new EntityReference("sprk_workassignment", WorkAssignment)));
        return world;
    }

    private static void ShouldBeHeldForAPerson(EmailFilingMirrorWorld world, EmailDocumentFilingMirror.MarkerRetryOutcome outcome, long version)
    {
        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending, "fails closed: unfinished, never cleared");
        ShouldBeUntouched(world, Eml, version);
        StoredMarker(world).Pending.Should().Contain(Eml, "still pending, for a person's pass");
        world.MarkerWrites.Should().NotContain(w => w.Value == DBNull.Value);
        var said = world.MirrorLog.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.Contains("was not re-filed")
                        && e.Message.Contains(Eml.ToString()) && e.Message.Contains(CommunicationId.ToString()))
            .ToList();
        said.Should().NotBeEmpty("never silent: the case is found by the ids");
        said.Should().OnlyContain(e => e.Message.Contains(EmailDocumentFilingMirror.RestrictedExitNeedsPersonReasonCode));
    }

    [Fact]
    public async Task Round6_Item3_MustFire_APendingDocumentOnARestrictedMatter_IsHeldForAPerson_WithAWarning_AndStaysPending()
    {
        var world = MarkedWorld(MarkerOf([OldMatter], [Eml]));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Directory.Update("sprk_matter", OldMatter, AccessPermission(Restricted));
        var version = world.Directory.Version("sprk_document", Eml);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        ShouldBeHeldForAPerson(world, outcome, version);
        Held(world.Row(Eml), "sprk_matter").Should().Be(OldMatter, "left on the Restricted matter");
    }

    [Fact]
    public async Task Round6_Item3_MustFire_APendingDocumentOnARecordRestrictedOnlyThroughItsParent_IsHeldForAPerson()
    {
        var world = PendingOnAWorkAssignmentUnder(Restricted);
        (await Sprk.Bff.Api.Infrastructure.ExternalAccess.EffectiveRootFlags.RestrictedThroughFilingAsync(
                world.AppOnly.Object, NullLogger.Instance, "sprk_workassignment", WorkAssignment, CancellationToken.None))
            .Should().BeTrue("the setup: its own value is Standard, its matter's Restricted");
        var version = world.Directory.Version("sprk_document", Eml);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        ShouldBeHeldForAPerson(world, outcome, version);
        Held(world.Row(Eml), "sprk_workassignment").Should().Be(WorkAssignment);
    }

    [Fact]
    public async Task Round6_Item3_FailClosed_WhenWhatTheRecordIsFiledUnderCannotBeRead_ThePendingDocumentIsHeld()
    {
        var world = PendingOnAWorkAssignmentUnder(Standard);
        world.Directory.WithUnreadable("sprk_matter");
        (await Sprk.Bff.Api.Infrastructure.ExternalAccess.EffectiveRootFlags.RestrictedThroughFilingAsync(
                world.AppOnly.Object, NullLogger.Instance, "sprk_workassignment", WorkAssignment, CancellationToken.None))
            .Should().BeNull("the setup: the filing read cannot answer");
        var version = world.Directory.Version("sprk_document", Eml);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        ShouldBeHeldForAPerson(world, outcome, version);
    }

    [Fact]
    public async Task Round6_Item3_MustNotFire_APendingDocumentOnAnOrdinaryRecord_StillMovesWithNoPerson()
    {
        // Own Standard, and not Restricted through its filing (its matter is Standard): the retry moves it, as before.
        var world = PendingOnAWorkAssignmentUnder(Standard);
        world.Directory.Update("sprk_matter", OldMatter, AccessPermission(Standard));

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        Held(world.Row(Eml), "sprk_workassignment").Should().BeNull("moved off the ordinary work assignment");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        world.MirrorLog.Entries.Should().NotContain(e => e.Message.Contains(EmailDocumentFilingMirror.RestrictedExitNeedsPersonReasonCode));
    }

    [Fact]
    public async Task Round6_Item3_APersonsReFile_OffARestrictedMatter_IsUnchanged_TheDocumentsFollowC()
    {
        // A person's pass is not held: pins today's behaviour (the .eml and the attachments follow C off the Restricted matter).
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Directory.Update("sprk_matter", OldMatter, AccessPermission(Restricted));

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(AccessRights.Read | AccessRights.AppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        Held(world.Row(Attachment), "sprk_matter").Should().Be(NewMatter);
        world.MirrorLog.Entries.Should().NotContain(e => e.Message.Contains(EmailDocumentFilingMirror.RestrictedExitNeedsPersonReasonCode));
    }
}
