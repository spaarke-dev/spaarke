// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 fix round 1, finding 4(b) (uac-r2 Undo ruling Q1 condition 2): the panel's
//     Undo clears C's filing first, so the email documents that follow C are un-filed with it. Un-filing never loosens: a
//     document that leaves C keeps its stored sprk_issecure and sprk_accesspermission, a document under a secure parent stays
//     with the Secure Record Owners team, and an owner changes only through RecordOwnershipResolver. Pinned for a secure C and
//     for a Restricted C.
//
// The REAL resolver, mirror, restamper and reconciler run over EmailFilingMirrorWorld (Dataverse, the index queue and the
// caller's rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorUnfileNeverLoosensTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    /// <summary>A caller holding Full Access (Write and Delete) on every record, and Write on every email document: one who
    /// may take a document out of a secure record (uac-r2 gate F1 rule D).</summary>
    private static SecureRemovalCaller FullAccessCaller() => new(
        _ => Task.FromResult<Guid?>(OwnershipDirectory.CallerUserId),
        (_, _) => Task.FromResult(AccessRights.Read | AccessRights.Write | AccessRights.Delete | AccessRights.Append | AccessRights.AppendTo),
        (set, _, _) => Task.FromResult(set == "sprk_documents" ? ReadAndAppendTo | AccessRights.Write : ReadAndAppendTo));

    /// <summary>The Undo's first step: C's filing cleared (its matter lookup), as the person.</summary>
    private static RecordReparent ClearTheFiling() => RefileOf(FullAccessCaller(), ("sprk_regardingmatter", null));

    private static Guid? OwnerOf(EmailFilingMirrorWorld world, Guid document) =>
        world.Row(document).GetAttributeValue<EntityReference>("ownerid")?.Id;

    /// <summary>C (Resolved) filed to <paramref name="matter"/>, its .eml, its linked attachment and an attachment saved under
    /// the .eml, all filed with it and each holding <paramref name="secure"/> and <paramref name="access"/>, owned by
    /// <paramref name="team"/>.</summary>
    private static EmailFilingMirrorWorld FiledTo(Guid matter, bool secure, int access, Guid team)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(matter)));
        world.Stamps.Add("sprk_matter", matter, ("sprk_accesspermission", new OptionSetValue(access)));
        world.EmlArchive(("sprk_matter", MatterRef(matter)), ("sprk_issecure", secure));
        world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef),
            ("sprk_matter", MatterRef(matter)), ("sprk_issecure", secure));
        world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
            ("sprk_matter", MatterRef(matter)), ("sprk_issecure", secure));
        foreach (var document in EmailDocuments)
        {
            world.Directory.Write("sprk_document", document, new Dictionary<string, object?>
            {
                ["ownerid"] = new EntityReference("team", team),
                ["owningteam"] = new EntityReference("team", team),
            });
            world.Stamps.Set("sprk_document", document, "sprk_accesspermission", new OptionSetValue(access));
            world.Stamps.Set("sprk_document", document, "sprk_issecure", secure);
            world.Shares.Set("sprk_document", document, "owningteam", new EntityReference("team", team));
        }

        return world;
    }

    [Fact]
    public async Task ClearingTheFilingOfASecureC_UnfilesItsDocuments_ButEachKeepsItsSecureFlag_AndStaysWithTheSecureTeam()
    {
        var world = FiledTo(SecureMatter, secure: true, Restricted, OwnershipDirectory.SecureNamedTeam);

        var answer = await world.RefileAsync(ClearTheFiling());

        answer.IsRefused.Should().BeFalse(answer.Reason);
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_matter").Should().BeNull($"{document} follows C, so it is un-filed with it");
            world.Row(document).GetAttributeValue<bool?>("sprk_issecure").Should().BeTrue($"{document} keeps its stored secure flag");
            world.StampedAccess("sprk_document", document).Should().Be(Restricted, $"{document} keeps its stored Access Permission");
            OwnerOf(world, document).Should().Be(OwnershipDirectory.SecureNamedTeam,
                $"{document} stays with the Secure Record Owners team; un-filing never loosens");
        }
    }

    [Fact]
    public async Task ClearingTheFilingOfARestrictedC_UnfilesItsDocuments_ButEachKeepsItsRestrictedAccessPermission_AndItsOwner()
    {
        var world = FiledTo(OldMatter, secure: false, Restricted, OwnershipDirectory.ChildTeam);

        var answer = await world.RefileAsync(ClearTheFiling());

        answer.IsRefused.Should().BeFalse(answer.Reason);
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_matter").Should().BeNull($"{document} follows C, so it is un-filed with it");
            world.StampedAccess("sprk_document", document).Should().Be(Restricted, $"{document} keeps its stored Access Permission");
            world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Id == document && w.Value != Restricted,
                $"{document}'s stored value is never lowered");
            OwnerOf(world, document).Should().Be(OwnershipDirectory.ChildTeam, $"{document}'s owner is not loosened");
        }
    }
}
