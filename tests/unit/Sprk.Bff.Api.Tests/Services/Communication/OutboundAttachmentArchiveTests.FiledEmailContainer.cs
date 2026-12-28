// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: unit (module-boundary doubles only, ADR-038 §4)
//   - Justification: word-add-in-r1 task 172 — a sent email filed to a record stores its .eml in that record's container, except an
//     .eml that embeds a Restricted document: container permissions are additive-only.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public partial class OutboundAttachmentArchiveTests
{
    [Theory]
    [InlineData(false, false, ArchiveContainerId)]
    [InlineData(true, false, "drive-bu-filed")]
    [InlineData(true, true, ArchiveContainerId)]
    public async Task ASentFiledEmail_ItsEmlGoesToTheRecordsContainer_UnlessItEmbedsARestrictedDocument(
        bool on, bool restrictedSource, string container)
    {
        var unit = Guid.NewGuid();
        var source = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync([source], (world, communicationId) =>
        {
            world.FiledEmailContainerSince = on ? "2026-12-01T00:00:00Z" : null;
            world.BusinessUnits[unit] = (TestRecordContainerResolver.PointerWorldRootBusinessUnit, "drive-bu-filed");
            world.Rows[("sprk_matter", FiledMatterId)] = new Entity("sprk_matter", FiledMatterId)
            {
                ["sprk_issecure"] = false,
                ["owningbusinessunit"] = new EntityReference("businessunit", unit),
            };
            var communication = FiledCommunication(Sprk.Bff.Api.Services.Communication.Models.CommunicationDirection.Outgoing);
            communication.Id = communicationId;
            communication["createdon"] = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
            world.Rows[("sprk_communication", communicationId)] = communication;
            WithAccessPermission(world, source, restrictedSource ? Restricted : null);
        }, communicationFromWorld: true);

        var response = await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, source) with { ArchiveToSpe = false }));

        response.ArchivedDocumentId.Should().NotBeNull("(warning: {0})", response.ArchivalWarning);
        h.EmlUploads.Should().ContainSingle().Which.DriveId.Should().Be(container);
        h.ArchivedEmls.Should().ContainSingle().Which.Entity.GetAttributeValue<string>("sprk_graphdriveid").Should().Be(container);
    }
}
