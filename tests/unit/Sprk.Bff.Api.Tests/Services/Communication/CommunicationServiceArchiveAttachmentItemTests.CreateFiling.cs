// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: unit (module-boundary doubles only, ADR-038 §4)
//   - Justification: spaarkeai-word-add-in-r1 task 158 round 4a (uac-r2 create-path conditions; path 4) — the on-demand archive's
//     attachment documents (ArchiveExistingAttachmentsAsync) of a Resolved email are created filed like it; an unresolved one's
//     are created as before.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public partial class CommunicationServiceArchiveAttachmentItemTests
{
    private static readonly Guid FiledMatter = Guid.Parse("2246f100-0000-4000-8000-000000002301");

    /// <summary>A received email filed to <see cref="FiledMatter"/> with <paramref name="status"/>, as the on-demand archive reads it.</summary>
    private static Func<Guid, Entity> ReceivedEmail(int status) => id => new Entity("sprk_communication", id)
    {
        ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email),
        ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Incoming),
        ["sprk_associationstatus"] = new OptionSetValue(status),
        ["sprk_regardingmatter"] = new EntityReference("sprk_matter", FiledMatter),
        ["sprk_regardingrecordid"] = FiledMatter.ToString(),
    };

    [Theory]
    [InlineData(AssociationStatusCodes.Resolved, true)]
    [InlineData(AssociationStatusCodes.Suggested, false)]
    public async Task OnDemandAttachmentDocument_OfAReceivedEmail_IsFiledInItsCreate_OnlyWhenTheEmailIsResolved(int status, bool filed)
    {
        var h = Build(
            (world, c) => world.Items[(ArchiveContainer, "item-own")] = ArchiveItem(c, "contract.pdf"),
            communicationRecord: ReceivedEmail(status),
            rows: AttachmentRow("contract.pdf", ArchiveContainer, "item-own"));

        var result = await h.Sut.ArchiveExistingAsync(h.CommunicationId, CancellationToken.None);

        result.AttachmentDocumentsCreated.Should().Be(1);
        var doc = h.Created.Should().ContainSingle().Subject;
        if (filed)
            doc.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(FiledMatter, "C's governing record, in the create");
        else
            doc.GetAttributeValue<EntityReference>("sprk_matter").Should().BeNull("only a Resolved email is confirmed (owner Q1)");
        h.Updates.Should().OnlyContain(u => u.Entity == AttachmentEntity, "no follow-up write of the document (condition 2)");
    }
}
