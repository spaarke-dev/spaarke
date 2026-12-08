using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// spaarke-intake-pipeline-r1 task 015: the two <c>sprk_document</c> columns an intake output is CREATED with —
/// <c>sprk_relatedservicerequest</c> (the request it answers) and <c>sprk_sourcestandard</c> (the pinned standard it was produced
/// against, NFR-09) — as <see cref="DataverseServiceClientImpl.CreateDocumentAsync"/> stages them onto the create entity.
/// </summary>
/// <remarks>
/// The harness tests mock <c>CreateDocumentAsync</c>, so a wrong logical name or lookup target would pass them and fail only against
/// live Dataverse; the stager is pure, so it is asserted directly (the <c>DocumentCommunicationFieldsStagingTests</c> precedent).
/// KEEP path: tests/unit/domain/** (ADR-038 §2 — pure mapping logic).
/// </remarks>
[Trait("status", "task-015-intake-pipeline-r1")]
public class DocumentIntakeFieldsStagingTests
{
    private static readonly Guid RequestId = Guid.Parse("01500000-0000-4000-8000-0000000000a1");

    [Fact]
    public void StageDocumentIntakeFields_WritesTheRequestLookupAndTheStandardStamp()
    {
        var document = new Entity("sprk_document");

        DataverseServiceClientImpl.StageDocumentIntakeFields(document, new CreateDocumentRequest
        {
            Name = "Draft (Redline).docx",
            ContainerId = "b!c",
            RelatedServiceRequestId = RequestId,
            SourceStandard = "Spaarke NDA – Mutual v1.2",
        });

        var link = document["sprk_relatedservicerequest"].Should().BeOfType<EntityReference>().Subject;
        link.LogicalName.Should().Be("sprk_servicerequest");
        link.Id.Should().Be(RequestId);
        document["sprk_sourcestandard"].Should().Be("Spaarke NDA – Mutual v1.2");
    }

    [Fact]
    public void StageDocumentIntakeFields_Unset_WritesNothing()
    {
        var document = new Entity("sprk_document");

        DataverseServiceClientImpl.StageDocumentIntakeFields(document, new CreateDocumentRequest { Name = "a.docx", ContainerId = "b!c" });

        document.Attributes.Should().BeEmpty("every other caller's create is unchanged");
    }

    [Fact]
    public void StageDocumentIntakeFields_AnEmptyRequestId_IsRefused()
    {
        var document = new Entity("sprk_document");

        var act = () => DataverseServiceClientImpl.StageDocumentIntakeFields(
            document, new CreateDocumentRequest { Name = "a.docx", ContainerId = "b!c", RelatedServiceRequestId = Guid.Empty });

        act.Should().Throw<InvalidOperationException>();
        document.Attributes.Should().BeEmpty();
    }

    [Fact]
    public void CreateDocumentRequest_NeverBindsTheIntakeFieldsFromABody()
    {
        var bound = System.Text.Json.JsonSerializer.Deserialize<CreateDocumentRequest>(
            $$"""{"name":"a.docx","containerId":"b!c","relatedServiceRequestId":"{{RequestId}}","sourceStandard":"x"}""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        bound.RelatedServiceRequestId.Should().BeNull();
        bound.SourceStandard.Should().BeNull();
    }
}
