using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// #4857: an email attachment's file and parent-email details are staged on the create entity, by column and value type. The tests
/// above this layer mock <c>CreateDocumentAsync</c>, so a wrong column would fail only against live Dataverse.
/// </summary>
public class DocumentAttachmentDetailsStagingTests
{
    [Fact]
    public void EveryDetail_IsStagedInItsColumn_AndNothingElse()
    {
        var document = Stage(new EmailAttachmentDetails
        {
            FileName = "report.pdf",
            FileSize = 42,
            MimeType = "application/pdf",
            FileType = "pdf",
            DocumentType = 100000007,
            RelationshipType = 100000000,
            ParentFileName = "Status.eml",
            ParentGraphItemId = "item-eml",
            ConversationIndex = "conversation",
            ParentMessageId = "<id@example.com>",
        });

        document.Attributes.ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_hasfile"] = true,
            ["sprk_filename"] = "report.pdf",
            ["sprk_filesize"] = 42,
            ["sprk_mimetype"] = "application/pdf",
            ["sprk_filetype"] = "pdf",
            ["sprk_documenttype"] = new OptionSetValue(100000007),
            ["sprk_relationshiptype"] = new OptionSetValue(100000000),
            ["sprk_parentfilename"] = "Status.eml",
            ["sprk_parentgraphitemid"] = "item-eml",
            ["sprk_emailconversationindex"] = "conversation",
            ["sprk_emailparentid"] = "<id@example.com>",
        });
        document["sprk_filesize"].Should().BeOfType<int>();
    }

    [Theory]
    [InlineData("sprk_mimetype", 100)]
    [InlineData("sprk_filetype", 10)]
    [InlineData("sprk_parentfilename", 500)]
    [InlineData("sprk_parentgraphitemid", 200)]
    [InlineData("sprk_emailconversationindex", 1000)]
    [InlineData("sprk_emailparentid", 1000)]
    public void AValueItsColumnCannotHold_IsLeftOut(string column, int columnLength)
    {
        Stage(Holding(columnLength)).Contains(column).Should().BeTrue();
        Stage(Holding(columnLength + 1)).Contains(column).Should().BeFalse("Dataverse would refuse the whole create");

        static EmailAttachmentDetails Holding(int length)
        {
            var text = new string('a', length);
            return Minimal() with
            {
                MimeType = text,
                FileType = text,
                ParentFileName = text,
                ParentGraphItemId = text,
                ConversationIndex = text,
                ParentMessageId = text,
            };
        }
    }

    [Fact]
    public void UnknownDetails_StageNoColumn() =>
        Stage(Minimal()).Attributes.Keys.Should().BeEquivalentTo(
            "sprk_hasfile", "sprk_filename", "sprk_filesize", "sprk_documenttype", "sprk_relationshiptype");

    [Fact]
    public void NoDetails_StageNothing() => Stage(null).Attributes.Should().BeEmpty();

    private static EmailAttachmentDetails Minimal() => new() { FileName = "a", FileSize = 1, DocumentType = 1, RelationshipType = 1 };

    private static Entity Stage(EmailAttachmentDetails? details)
    {
        var document = new Entity("sprk_document");
        DataverseServiceClientImpl.StageDocumentAttachmentDetails(
            document, new CreateDocumentRequest { Name = "x", ContainerId = "b!drive", AttachmentDetails = details });
        return document;
    }
}
