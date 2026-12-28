// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: unit (module-boundary doubles only, ADR-038 §4)
//   - Justification: spaarkeai-word-add-in-r1 #3880 (uac-r2 request on the shared fix b60773984f) — the outbound .eml whose
//     bytes embed a Restricted document is created through the create-time filing helper with its own Restricted recorded as
//     its own even when its matter is Restricted too, so it stays Restricted when the matter later loosens (round 87); an .eml
//     with no own value follows the matter. The REAL CoreAncestorResolver decides the create and the refresh (RefreshWorld).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public partial class OutboundAttachmentArchiveTests
{
    [Fact]
    public async Task StagedOwnNarrowing_AnEmlEmbeddingARestrictedSource_UnderARestrictedMatter_StaysRestricted_WhenTheMatterLoosens()
    {
        // Must fire: own Restricted (the embedded source) equal to what the matter gives. Before the fix the create's decision
        // read it as inherited (ownPermission null), so the refresh after the matter loosened lowered the .eml to Standard.
        var secret = Doc("drive-bu-north", "item-secret", "secret.pdf");
        var (refresh, h, communication) = await RestrictedMatterArchiveAsync([secret], restrictedSource: secret);

        await h.Sut.ArchiveExistingAsync(communication.Id, CancellationToken.None);

        var (emlEntity, emlId) = h.ArchivedEmls.Should().ContainSingle().Subject;
        AccessPermissionOf(emlEntity).Should().Be(Restricted);
        var (record, unreadable) = AccessInheritance.Parse(emlEntity.GetAttributeValue<string>(AccessInheritance.Column));
        unreadable.Should().BeFalse();
        record!.OwnPermission.Should().Be(Restricted, "recorded as its own, though it equals what the matter gives");

        await LoosenTheMatterAndRefreshAsync(refresh, emlId);

        AccessPermissionOf(refresh.Rows[("sprk_document", emlId)]).Should().Be(Restricted, "its own Restricted is the floor");
    }

    [Fact]
    public async Task StagedOwnNarrowing_Control_AnEmlWithNoEmbeddedSource_UnderARestrictedMatter_FollowsTheMatterToStandard()
    {
        // Must not fire: nothing narrows the .eml, so it inherits the matter's Restricted and follows it when it loosens.
        var (refresh, h, communication) = await RestrictedMatterArchiveAsync([], restrictedSource: null);

        await h.Sut.ArchiveExistingAsync(communication.Id, CancellationToken.None);

        var (emlEntity, emlId) = h.ArchivedEmls.Should().ContainSingle().Subject;
        AccessPermissionOf(emlEntity).Should().Be(Restricted, "inherited from the Restricted matter");
        var (record, _) = AccessInheritance.Parse(emlEntity.GetAttributeValue<string>(AccessInheritance.Column));
        record!.OwnPermission.Should().BeNull("it has no own value");

        await LoosenTheMatterAndRefreshAsync(refresh, emlId);

        AccessPermissionOf(refresh.Rows[("sprk_document", emlId)]).Should().Be(Standard, "an inherited value follows its parent");
    }

    /// <summary>An outgoing Resolved email filed to a Restricted <see cref="FiledMatterId"/>, archived on demand with
    /// <paramref name="sources"/> embedded (<paramref name="restrictedSource"/> Restricted on its own).</summary>
    private static async Task<(RefreshWorld Refresh, Harness H, Entity Communication)> RestrictedMatterArchiveAsync(
        SourceDocument[] sources, SourceDocument? restrictedSource)
    {
        var refresh = new RefreshWorld();
        refresh.Rows[("sprk_matter", FiledMatterId)]["sprk_accesspermission"] = new OptionSetValue(Restricted);
        var communication = FiledCommunication(CommunicationDirection.Outgoing);
        refresh.Rows[("sprk_communication", communication.Id)] = new Entity("sprk_communication", communication.Id)
        {
            ["sprk_accesspermission"] = new OptionSetValue(Standard),
        };
        var h = await BuildAsync(
            sources,
            arrange: restrictedSource is null ? null : (world, _) => WithAccessPermission(world, restrictedSource, Restricted),
            onDemand: new OnDemand(communication, sources), refresh: refresh);
        return (refresh, h, communication);
    }

    private static async Task LoosenTheMatterAndRefreshAsync(RefreshWorld refresh, Guid emlId)
    {
        refresh.Rows[("sprk_matter", FiledMatterId)]["sprk_accesspermission"] = new OptionSetValue(Standard);
        await refresh.Resolver.RefreshInheritedAccessPermissionAsync("sprk_document", emlId, CancellationToken.None);
    }
}
