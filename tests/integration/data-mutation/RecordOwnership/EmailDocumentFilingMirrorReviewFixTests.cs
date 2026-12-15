// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154, adversarial review pass 1 — the mirror's fixes: any failure after the
//     communication's change is written still aligns its email documents or marks it (R1-1); a Suggested filing asks no right
//     for records it will not write, and a change that confirms it is asked after the write (R1-5); the communication's own
//     Access Permission is refreshed before its documents', so a document is never left above it (R1-K3).
//
// The REAL resolver, mirror and restamper over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are the
// only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorReviewFixTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    /// <summary>
    /// The email documents on the old matter in its related column only, and a document hand-linked to it: bringing the email
    /// documents to the communication's filing (its primary matter in the direct lookup) takes a write.
    /// </summary>
    private static EmailFilingMirrorWorld EmailDocumentsOnTheRelatedColumnOnly()
    {
        var world = new EmailFilingMirrorWorld();
        var onTheOldMatter = ("sprk_relatedmatter", (object)MatterRef(OldMatter));
        world.EmlArchive(onTheOldMatter);
        world.Document(Attachment,
            EmailAttachmentSource, ("sprk_relatedcommunication", new EntityReference("sprk_communication", CommunicationId)), onTheOldMatter);
        world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)), onTheOldMatter);
        return world.Document(HandLinked, ("sprk_matter", MatterRef(OldMatter)));
    }

    /// <summary>Every attempt to write a document meets another writer's change first: nothing is ever filed.</summary>
    private static void TheDocumentsCannotBeFiled(EmailFilingMirrorWorld world) =>
        world.BeforeDocumentWrite = id => world.Directory.Write(
            "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });

    /// <summary>A caller holding Read and AppendTo on every record except <paramref name="denied"/>, which it cannot use.</summary>
    private static SecureRemovalCaller CallerDeniedOn(EmailFilingMirrorWorld world, Guid denied) => new(
        _ => Task.FromResult<Guid?>(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CallerUserId),
        (_, _) => Task.FromResult(AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo),
        (set, id, _) =>
        {
            world.RightsAsked.Add((set, id));
            return Task.FromResult(id == denied ? AccessRights.None : ReadAndAppendTo);
        });

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // R1-1: any failure after the communication's change is written
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AnOwnerWriteFault_AfterTheChangeIsWritten_ThatPutsTheFilingBack_AlignsNothing_MarksNothing_AndRethrows()
    {
        // R1-1 under uac-r2 gate K1 (rule G): the move into a secure matter is written, then the owner write faults with an
        // ordinary exception (not RecordOwnerUnsettledException); the resolver puts the filing back and rethrows. C's filing as
        // re-read is the one read before the write, so nothing is aligned and nothing marked — even though the documents could
        // not have been written. (A failure that leaves the filing changed still aligns:
        // EmailDocumentFilingMirrorTests.AWriteThatCommitsAndThenThrows_StillAlignsTheDocuments_AndTheFailureIsRethrown.)
        var world = EmailDocumentsOnTheRelatedColumnOnly();
        var failure = new InvalidOperationException("Test: missing prvAssignsprk_communication");
        world.Directory.AssignmentFault = failure;
        TheDocumentsCannotBeFiled(world);

        var act = () => world.RefileAsync(MoveTo(SecureMatter, world.Caller(ReadAndAppendTo)));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure, "the writer sees the original failure");
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter, "the change was put back");
        world.DocumentWrites.Should().BeEmpty();
        world.MarkerWrites.Should().BeEmpty();
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    [Fact]
    public async Task AnOwnerWriteFault_AfterTheChangeIsWritten_LeavesTheDocumentsAsTheyWere_AndNoMarker()
    {
        // The same fault with documents that can be written: C's filing is put back, so the documents are not re-shaped (their
        // old matter stays in its related column) and nothing is marked.
        var world = EmailDocumentsOnTheRelatedColumnOnly();
        var failure = new InvalidOperationException("Test: missing prvAssignsprk_communication");
        world.Directory.AssignmentFault = failure;

        var act = () => world.RefileAsync(MoveTo(SecureMatter, world.Caller(ReadAndAppendTo)));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter, "the change was put back");
        world.DocumentWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_relatedmatter").Should().Be(OldMatter);
        world.MarkerWrites.Should().BeEmpty();
        Held(world.Row(HandLinked), "sprk_matter").Should().Be(OldMatter, "a hand-linked document is not the email's");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // R1-5: a Suggested filing
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static EmailFilingMirrorWorld SuggestedEmailFiledToAMatterAndAProject()
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        return world.StandardDocuments();
    }

    [Fact]
    public async Task ReFilingASuggestedEmail_WithACallerWhoCannotUseASecondaryRecord_IsNotRefusedForIt_AndWritesNoDocument()
    {
        var world = SuggestedEmailFiledToAMatterAndAProject();

        var answer = await world.RefileAsync(MoveTo(NewMatter, CallerDeniedOn(world, Project)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.MirrorTargetUnavailable.Should().BeFalse("a Suggested filing writes no document, so no right is asked for one");
        answer.DocumentFilingUnfinished.Should().BeFalse();
        world.RightsAsked.Should().BeEmpty();
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the communication's change is written");
        world.DocumentWrites.Should().BeEmpty();
        world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task Control_ReFilingAConfirmedEmail_WithTheSameCaller_IsRefused_AndNothingIsWritten()
    {
        // Must-not-fire control for the case above: the same filing, confirmed, asks the secondary record and refuses.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingproject", ProjectRef(Project)));
        world.StandardDocuments();

        var answer = await world.RefileAsync(MoveTo(NewMatter, CallerDeniedOn(world, Project)));

        answer.IsRefused.Should().BeTrue();
        answer.MirrorTargetUnavailable.Should().BeTrue();
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        world.DocumentWrites.Should().BeEmpty();
    }

    /// <summary>The re-file, with a change that also writes the association status (a writer that confirms with the filing).</summary>
    private static Task<RecordOwnerResolution> ReFileAndConfirmAsync(EmailFilingMirrorWorld world, Guid matter, SecureRemovalCaller caller)
    {
        var request = MoveTo(matter, caller);
        return world.Resolver.ReparentAsync(
            request,
            _ =>
            {
                world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
                {
                    ["sprk_regardingmatter"] = MatterRef(matter),
                    ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
                });
                world.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(matter));
                world.Shares.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(matter));
                return Task.CompletedTask;
            },
            CancellationToken.None);
    }

    [Fact]
    public async Task ASuggestedEmailConfirmedByTheSameChange_IsAskedAfterTheWrite_AndACallerWhoCannotUseARecord_MovesNoDocument()
    {
        // R1-5's guard: the check skipped for the Suggested row is asked of the row as re-read, which the change confirmed. The
        // caller may not use the secondary project, so no document is moved; the re-file is unfinished and the communication marked.
        var world = SuggestedEmailFiledToAMatterAndAProject();

        var answer = await ReFileAndConfirmAsync(world, NewMatter, CallerDeniedOn(world, Project));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeTrue();
        world.RightsAsked.Should().Contain(r => r.Id == Project);
        world.DocumentWrites.Should().BeEmpty("no document is filed to a record the caller may not use");
        Held(world.Row(Eml), "sprk_matter").Should().Be(OldMatter);
        world.MarkerWrites.Should().ContainSingle();
    }

    [Fact]
    public async Task Control_ASuggestedEmailConfirmedByTheSameChange_WithACallerWhoMayUseEveryRecord_MovesItsDocuments()
    {
        var world = SuggestedEmailFiledToAMatterAndAProject();

        var answer = await ReFileAndConfirmAsync(world, NewMatter, world.Caller(ReadAndAppendTo));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter, "the primary matter goes to the direct lookup");
            Held(world.Row(document), "sprk_relatedproject").Should().Be(Project, "a secondary record goes to sprk_related{type}");
        }

        world.MarkerWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // R1-K3: the communication's value before its documents'
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task MovingFromARestrictedRecordToAStandardOne_TheDocumentsInheritedRestricted_FallsToStandard_WithTheCommunication()
    {
        // The communication and its email documents inherit Restricted from the old matter (no own narrowing: each document's
        // record says the last inherited value was Restricted). After the move to a Standard matter the communication's own value
        // is refreshed first, so each document follows it down, not a reconcile cycle later.
        // #4311: the communication records its own narrowing too, so its record says the same (the environment has the column).
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Stamps.CommunicationsHaveAccessRecordColumn = true;
        world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Restricted)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)));
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_accesspermission", new OptionSetValue(Restricted));
        var inheritedRestricted = new AccessInheritance(
            Array.Empty<string>(), FloorSecure: false, FloorPermission: Restricted, OwnSecure: false, OwnPermission: null).Serialize();
        world.Stamps.Set("sprk_communication", CommunicationId, AccessInheritance.Column, inheritedRestricted);
        foreach (var document in EmailDocuments)
        {
            world.Stamps.Set("sprk_document", document, "sprk_accesspermission", new OptionSetValue(Restricted));
            world.Stamps.Set("sprk_document", document, AccessInheritance.Column, inheritedRestricted);
        }

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard);
        foreach (var document in EmailDocuments)
            world.StampedAccess("sprk_document", document).Should().Be(Standard, "never left above its communication after the move");
    }
}
