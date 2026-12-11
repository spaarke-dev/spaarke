using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// spaarkeai-word-add-in-r1 task 155g (scope change from uac-r2's access review): an email document's classification —
/// <see cref="CreateDocumentRequest.IsEmailArchive"/> and <see cref="CreateDocumentRequest.SourceType"/> — is staged on the create
/// entity by <see cref="DataverseServiceClientImpl.StageDocumentEmailClassification"/>, so it is part of the ONE create write.
/// </summary>
/// <remarks>
/// Every Office test above this layer mocks <c>CreateDocumentAsync</c>, so a wrong column or value type would pass all of them and
/// fail only against live Dataverse; the stager is pure, so it is asserted directly (the <c>DocumentAssociationCreateStagingTests</c>
/// precedent). KEEP path: tests/unit/domain/** (ADR-038 §2, pure mapping).
/// </remarks>
[Trait("status", "task-155g-word-add-in-r1")]
public class DocumentEmailClassificationStagingTests
{
    [Fact]
    public void AStandaloneAttachment_IsStagedAsTheEmailAttachmentChoice_AndNothingElse()
    {
        var document = new Entity("sprk_document");

        DataverseServiceClientImpl.StageDocumentEmailClassification(document, Request(sourceType: 659490004));

        document["sprk_sourcetype"].Should().BeOfType<OptionSetValue>().Which.Value.Should().Be(659490004);
        document.Attributes.Should().ContainSingle("only the source type is staged");
    }

    [Fact]
    public void AnEml_IsStagedAsAnArchive_AndNothingElse()
    {
        var document = new Entity("sprk_document");

        DataverseServiceClientImpl.StageDocumentEmailClassification(document, Request(isEmailArchive: true));

        document["sprk_isemailarchive"].Should().Be(true);
        document.Attributes.Should().ContainSingle("only the archive flag is staged");
    }

    [Fact]
    public void NoClassification_StagesNothing()
    {
        var document = new Entity("sprk_document");

        DataverseServiceClientImpl.StageDocumentEmailClassification(document, Request());

        document.Attributes.Should().BeEmpty();
    }

    private static CreateDocumentRequest Request(int? sourceType = null, bool? isEmailArchive = null) => new()
    {
        Name = "x",
        ContainerId = "b!drive",
        SourceType = sourceType,
        IsEmailArchive = isEmailArchive,
    };
}
