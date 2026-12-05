// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 (acceptance criteria "Access floor (S10)", "No Access (S12)" and "Secondary
//     records, container outcome") — what follows an email document when the mirror re-files it: its stored Access Permission
//     (an explicit level is never lowered, the floor rises with the record it is filed to, never below its communication's),
//     the shares a secure record's people hold on it (a walled person is never given one), and the container derived for the
//     filing the mirror leaves it with.
//
// The REAL resolver, mirror, restamper, secure-child synchronizer and container resolver run over EmailFilingMirrorWorld (Dataverse,
// the index queue, the share table and the caller's rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;
using ContainerWorld = TestRecordContainerResolver.DocumentPointerWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorFloorAndSecureTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;
    private const int Collaborate = 262167;

    private static readonly Guid UserA = Guid.Parse("15415415-0000-4000-8000-0000000003a1");
    private static readonly Guid UserB = Guid.Parse("15415415-0000-4000-8000-0000000003b1");

    private static DataversePrincipalRef User(Guid id) => DataversePrincipalRef.User(id);

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Access floor (review S10)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The standard email documents on <see cref="OldMatter"/>, and both matters in the stamp world at the given levels.</summary>
    private static EmailFilingMirrorWorld WorldWithMatters(int oldLevel, int newLevel)
    {
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(oldLevel)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(newLevel)));
        return world;
    }

    private static void StoreOwnNarrowing(EmailFilingMirrorWorld world, string table, Guid id, int level)
    {
        world.Stamps.Set(table, id, "sprk_accesspermission", new OptionSetValue(level));
        world.Stamps.Set(table, id, AccessInheritance.Column, AccessInheritance.OwnNarrowing(level).Serialize());
    }

    [Fact]
    public async Task AnExplicitRestrictedOnAnEmailDocument_IsKept_WhenTheCommunicationMovesToAStandardRecord()
    {
        var world = WorldWithMatters(Standard, Standard);
        StoreOwnNarrowing(world, "sprk_document", Eml, Restricted);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        Held(world.Row(Eml), "sprk_relatedmatter").Should().Be(NewMatter, "the document did move");
        world.StampedAccess("sprk_document", Eml).Should().Be(Restricted, "an explicit level is never lowered by a re-file");
        world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_document" && w.Id == Eml && w.Value != Restricted);
    }

    [Fact]
    public async Task AStandardEmailDocument_RisesToRestricted_WhenTheCommunicationMovesToARestrictedRecord()
    {
        var world = WorldWithMatters(Standard, Restricted);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in EmailDocuments)
            world.StampedAccess("sprk_document", document).Should().Be(Restricted, "the floor rises with the record it is now filed to");
        world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Id == HandLinked, "a hand-linked document is not the email's");
    }

    [Fact]
    public async Task Control_AStandardEmailDocument_StaysStandard_WhenTheCommunicationMovesToAStandardRecord()
    {
        // Must-not-fire control for the rise above: with a Standard record nothing is raised.
        var world = WorldWithMatters(Standard, Standard);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        foreach (var document in EmailDocuments)
            (world.StampedAccess("sprk_document", document) ?? Standard).Should().Be(Standard);
        world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Value == Restricted);
    }

    [Fact]
    public async Task AnEmailDocument_IsNeverBelowItsCommunication_WhenItKeepsARestrictedSecondaryRecord_AndMovesItsPrimaryToAStandardOne()
    {
        // The communication is filed to a matter and to a Restricted project; only the matter changes. The mirror files every
        // document to ALL of the communication's records, so each document is as restricted as the communication is.
        var world = WorldWithMatters(Standard, Standard);
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingproject", ProjectRef(Project)));
        world.Stamps.Add("sprk_project", Project, ("sprk_accesspermission", new OptionSetValue(Restricted)));

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        await world.Restamper.RefreshInheritedAccessPermissionAsync("sprk_communication", CommunicationId);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted, "the Restricted project the communication keeps");
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_relatedproject").Should().Be(Project);
            world.StampedAccess("sprk_document", document).Should().BeGreaterThanOrEqualTo(
                world.StampedAccess("sprk_communication", CommunicationId)!.Value, "never below its communication's value");
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // No Access (review S12)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private readonly GrantPolicyTestDoubles.SeamNoAccessListReader _denyList = new();
    private readonly InMemoryContactIdentityStore _identities = new();

    /// <summary>Task 143's REAL guard over secure flags, the deny list above and the users it knows.</summary>
    private SecureShareNoAccessGuard SecureGuard()
    {
        _identities.AddSystemUser(UserA, oid: null, email: null);
        _identities.AddSystemUser(UserB, oid: null, email: null);
        return new SecureShareNoAccessGuard(
            new GrantPolicyTestDoubles.FlagStubParticipationService(defaultFlags: new RootRecordFlags(IsSecure: true, IsRestricted: false)),
            _denyList, _identities, AssignedAccessTestDoubles.NoFilingRows(), NullLogger<SecureShareNoAccessGuard>.Instance);
    }

    private EmailFilingMirrorWorld WorldWithTwoSharedOnTheSecureMatter()
    {
        var world = new EmailFilingMirrorWorld(SecureGuard()).StandardDocuments();
        world.Stamps.Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)));
        world.ShareTable.Seed("sprk_matter", SecureMatter, User(UserA), Collaborate);
        world.ShareTable.Seed("sprk_matter", SecureMatter, User(UserB), Collaborate);
        return world;
    }

    [Fact]
    public async Task AnEmailDocumentMovedWithItsCommunicationToASecureRecord_IsSharedWithItsPeople_ButNeverWithAWalledOne()
    {
        var world = WorldWithTwoSharedOnTheSecureMatter();
        _denyList.DenySystemUserOnRecord(UserB, SecureMatter);

        var answer = await world.RefileAsync(MoveTo(SecureMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_relatedmatter").Should().Be(SecureMatter);
            world.ShareTable.MaskOf("sprk_document", document, User(UserA)).Should().NotBeNull($"{document}: the secure record's people see its documents");
            world.ShareTable.MaskOf("sprk_document", document, User(UserB)).Should().BeNull($"{document}: B is on the secure record's No Access list");
        }
    }

    [Fact]
    public async Task Control_WithNobodyWalled_BothPeopleOfTheSecureRecordAreSharedTheEmailDocument()
    {
        // Must-not-fire control for the wall above: without the No Access entry B gets the document too, so it is the entry that
        // keeps B out and not a share that was never written.
        var world = WorldWithTwoSharedOnTheSecureMatter();

        var answer = await world.RefileAsync(MoveTo(SecureMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        foreach (var document in EmailDocuments)
        {
            world.ShareTable.MaskOf("sprk_document", document, User(UserA)).Should().NotBeNull();
            world.ShareTable.MaskOf("sprk_document", document, User(UserB)).Should().NotBeNull();
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Secondary records: the container derived for the filing the mirror leaves (review S11)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private const string PlainContainer = "b!plain-matter-container";
    private const string SecureProjectContainer = "b!secure-project-container";
    private const string OtherSecureContainer = "b!other-secure-matter-container";

    /// <summary>The container resolver's world: the plain matter in a customer unit, the secure project and secure matter each with
    /// its own container, and the document as <paramref name="filed"/> holds it NOW (its link columns copied from the mirror's row).</summary>
    private static ContainerWorld ContainerWorldOf(EmailFilingMirrorWorld mirrored)
    {
        var customer = Guid.Parse("15415415-0000-4000-8000-0000000003c1");
        var world = new ContainerWorld { ArchiveContainerId = "b!archive-container" };
        world.BusinessUnits[customer] = (TestRecordContainerResolver.PointerWorldRootBusinessUnit, PlainContainer);
        world.SecureClaims[SecureProjectContainer] = ("sprk_project", SecureProject);
        world.SecureClaims[OtherSecureContainer] = ("sprk_matter", SecureMatter);
        world.Rows[("sprk_matter", NewMatter)] = new Entity("sprk_matter", NewMatter)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", customer),
        };
        world.Rows[("sprk_project", Project)] = new Entity("sprk_project", Project)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", customer),
        };
        world.Rows[("sprk_project", SecureProject)] = new Entity("sprk_project", SecureProject)
        {
            ["sprk_issecure"] = true,
            ["sprk_containerid"] = SecureProjectContainer,
            ["owningbusinessunit"] = new EntityReference("businessunit", customer),
        };
        world.Rows[("sprk_matter", SecureMatter)] = new Entity("sprk_matter", SecureMatter)
        {
            ["sprk_issecure"] = true,
            ["sprk_containerid"] = OtherSecureContainer,
            ["owningbusinessunit"] = new EntityReference("businessunit", customer),
        };

        world.Rows[("sprk_communication", CommunicationId)] = new Entity("sprk_communication", CommunicationId)
        {
            ["owningbusinessunit"] = new EntityReference("businessunit", customer),
        };

        // Every email document as the mirror left it, the link columns only (the chain of a saved attachment runs through the .eml).
        foreach (var document in EmailDocuments)
        {
            var filed = mirrored.Row(document);
            var row = ContainerWorld.Document(document, createdBy: null, owningBusinessUnit: customer);
            foreach (var column in new[]
                     {
                         "sprk_matter", "sprk_project", "sprk_relatedmatter", "sprk_relatedproject", "sprk_relatedcommunication",
                         "sprk_parentdocument",
                     })
            {
                if (filed.GetAttributeValue<EntityReference>(column) is { } link)
                    row[column] = link;
            }

            world.Rows[("sprk_document", document)] = row;
        }

        return world;
    }

    [Fact]
    public async Task AnEmailDocument_FiledToAPlainPrimaryAndASecureSecondary_BelongsOnlyInTheSecureRecordsContainer()
    {
        // Secure dominates: SPE permissions are additive only, so the document must never be allowed in the plain record's shared
        // container because its communication has a plain primary record.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_project", SecureProject, ("sprk_accesspermission", new OptionSetValue(Standard)));

        var answer = await world.RefileAsync(RefileOf(
            world.Caller(ReadAndAppendTo),
            ("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(SecureProject))));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_relatedmatter").Should().Be(NewMatter);
            Held(world.Row(document), "sprk_relatedproject").Should().Be(SecureProject, "the secondary record goes to its related column");
        }

        // The linked attachment (a plain document of the communication) and the attachment saved under the .eml.
        foreach (var document in new[] { Attachment, SavedAttachment })
        {
            var derived = await ContainerWorldOf(world).Build().DeriveDocumentContainersAsync(document);

            derived.Decided.Should().BeTrue(derived.Reason);
            derived.AllowedContainers.Should().Equal(SecureProjectContainer);
            derived.IsSecure.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Control_AnEmailDocument_FiledToTwoPlainRecords_BelongsInThePlainRecordsContainer()
    {
        // Must-not-fire control for the secure answer above.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_project", Project, ("sprk_accesspermission", new OptionSetValue(Standard)));

        var answer = await world.RefileAsync(RefileOf(
            world.Caller(ReadAndAppendTo),
            ("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(Project))));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        var derived = await ContainerWorldOf(world).Build().DeriveDocumentContainersAsync(Attachment);

        derived.Decided.Should().BeTrue(derived.Reason);
        derived.IsSecure.Should().BeFalse();
        derived.AllowedContainers.Should().Contain(PlainContainer).And.NotContain(SecureProjectContainer);
    }
}
