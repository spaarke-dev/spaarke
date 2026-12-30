// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3b, owner ruling 1 (2026-12-06, "only Resolved is confirmed") —
//     EmailDocumentFilingMirror.TargetsOf answers null (unconfirmed: nothing is written) for every sprk_associationstatus but
//     Resolved: Suggested, Pending Review, Unresolved, Ambiguous and no status. Every consumer inherits it: the mirror (a re-file of
//     an unconfirmed C moves no document) and the backfill (which skips C and counts the status it skipped for). A Resolved C still
//     aligns.
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's
// rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorResolvedOnlyTests
{
    /// <summary>The sentinel a theory row uses for "no status at all" (the column is null).</summary>
    private const int NoStatus = -1;

    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static (string, object) StatusColumn(int status) =>
        ("sprk_associationstatus", status == NoStatus ? null! : new OptionSetValue(status));

    public static TheoryData<int, BackfillSkipReason> UnconfirmedStatuses => new()
    {
        { AssociationStatusCodes.Suggested, BackfillSkipReason.Suggested },
        { AssociationStatusCodes.PendingReview, BackfillSkipReason.PendingReview },
        { AssociationStatusCodes.Unresolved, BackfillSkipReason.Unresolved },
        { AssociationStatusCodes.Ambiguous, BackfillSkipReason.Ambiguous },
        { NoStatus, BackfillSkipReason.NoStatus },
    };

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // TargetsOf: the one rule
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [MemberData(nameof(UnconfirmedStatuses))]
    public void TargetsOf_AnyStatusButResolved_IsUnconfirmed_AndNamesItsSkip(int status, BackfillSkipReason skip)
    {
        var communication = new Entity("sprk_communication", CommunicationId)
        {
            ["sprk_regardingmatter"] = MatterRef(NewMatter),
            ["sprk_associationstatus"] = status == NoStatus ? null : new OptionSetValue(status),
        };

        EmailDocumentFilingMirror.TargetsOf(communication).Should().BeNull("only Resolved is confirmed (owner ruling 1)");
        EmailDocumentFilingMirror.UnconfirmedSkipOf(communication).Should().Be(skip);
    }

    [Fact]
    public void TargetsOf_Resolved_IsConfirmed_AndAnUnknownValueIsNot()
    {
        var resolved = new Entity("sprk_communication", CommunicationId)
        {
            ["sprk_regardingmatter"] = MatterRef(NewMatter),
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
        };
        var unknown = new Entity("sprk_communication", CommunicationId)
        {
            ["sprk_regardingmatter"] = MatterRef(NewMatter),
            ["sprk_associationstatus"] = new OptionSetValue(100000099),
        };

        EmailDocumentFilingMirror.TargetsOf(resolved).Should().ContainKey("sprk_matter").WhoseValue!.Id.Should().Be(NewMatter);
        EmailDocumentFilingMirror.UnconfirmedSkipOf(resolved).Should().Be(BackfillSkipReason.None);
        EmailDocumentFilingMirror.TargetsOf(unknown).Should().BeNull("a value that is no known option fails closed");
        EmailDocumentFilingMirror.UnconfirmedSkipOf(unknown).Should().Be(BackfillSkipReason.OtherStatus);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The mirror: a re-file of an unconfirmed C moves no document
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [MemberData(nameof(UnconfirmedStatuses))]
    public async Task AReFileOfAnUnconfirmedC_MovesNoDocument(int status, BackfillSkipReason _)
    {
        // Must not fire: before ruling 1 a Pending Review, Unresolved, Ambiguous or no-status C counted as confirmed, so its
        // documents followed it to the new matter.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), StatusColumn(status));
        world.StandardDocuments();
        var versions = EmailDocuments.ToDictionary(d => d, d => world.Directory.Version("sprk_document", d));

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse();
        answer.DocumentFilingUnfinished.Should().BeFalse();
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "C's own re-file landed");
        world.DocumentWrites.Should().BeEmpty("an unconfirmed filing writes no document");
        world.MarkerWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
        {
            world.Directory.Version("sprk_document", document).Should().Be(versions[document]);
            Held(world.Row(document), "sprk_matter").Should().Be(OldMatter, $"{document} stays where it was");
        }
    }

    [Fact]
    public async Task AReFileOfAResolvedC_StillMovesItsDocuments()
    {
        // Must fire: the control of the case above, the same world with C Resolved.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Resolved)));
        world.StandardDocuments();

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse();
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter, $"{document} follows a Resolved C");
        Held(world.Row(HandLinked), "sprk_matter").Should().Be(OldMatter, "a hand-linked document never follows");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The backfill: an unconfirmed C is skipped and counted by its status
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static EmailFilingMirrorWorld EmptyFiled(int status)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), StatusColumn(status));
        world.EmlArchive();
        world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
        world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)));
        return world;
    }

    [Theory]
    [MemberData(nameof(UnconfirmedStatuses))]
    public async Task TheBackfillOfAnUnconfirmedC_SkipsIt_CountsItsStatus_AndWritesNothing(int status, BackfillSkipReason skip)
    {
        var world = EmptyFiled(status);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Skipped.Should().Be(skip);
        result.Documents.Should().BeEmpty("nothing of an unconfirmed C is decided");
        world.DocumentWrites.Should().BeEmpty();
        world.Directory.ConditionalWrites.Should().BeEmpty();
        world.MarkerWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_matter").Should().BeNull($"{document} is not filled");
    }

    [Fact]
    public async Task TheBackfillOfAResolvedC_FillsItsEmptyDocuments()
    {
        var world = EmptyFiled(AssociationStatusCodes.Resolved);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Skipped.Should().Be(BackfillSkipReason.None);
        result.Filled.Should().Be(3);
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter);
    }
}
