using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Office;
using Xunit;
using AccessDecision = Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.CreateFiling.AccessDecision;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// spaarkeai-word-add-in-r1 task 155f (C1, uac-r2's gate condition on PR #3987): the Office setter
/// (<see cref="OfficeDocumentPersistence.ApplyEmailCommunicationOutcome"/>) never creates a linked email document WIDER than the
/// Access Permission decided for it. The typed stager (<see cref="DataverseServiceClientImpl.StageDocumentCommunicationFields"/>)
/// refuses a value without its <c>sprk_accessinheritance</c> record (task 189), so a decided value with no record used to be dropped,
/// and the document was created Standard.
/// </summary>
/// <remarks>KEEP path: tests/unit/domain/** (ADR-038 §2 — the setter and the stager are pure, no I/O).</remarks>
[Trait("status", "task-155f-word-add-in-r1")]
public class OfficeLinkedAccessWithoutRecordTests
{
    private const int Standard = 100000000;
    private const int Limited = 100000001;
    private const int Restricted = 100000002;
    private static readonly Guid CommunicationId = Guid.Parse("155f0000-0000-4000-8000-0000000000c1");

    [Theory]
    [InlineData(Limited)]
    [InlineData(Restricted)]
    public void ADecidedValueWithNoRecord_IsNeverCreatedWiderThanDecided_AndTheCreateStagesItWithARecord(int decided)
    {
        var request = new CreateDocumentRequest { Name = "Status.eml", ContainerId = "b!c" };

        OfficeDocumentPersistence.ApplyEmailCommunicationOutcome(
                request, CommunicationId, linkedAccess: new AccessDecision(true, decided, null, null))
            .Should().BeFalse("the document is linked; nothing is logged as an unidentified email");

        request.RelatedCommunicationId.Should().Be(CommunicationId);
        Rank(request.AccessPermission).Should().BeGreaterThanOrEqualTo(Rank(decided), "never wider than decided");
        request.AccessInheritanceRecord.Should().NotBeNullOrEmpty("a value is created only with its record (task 189)");

        var document = new Entity("sprk_document");
        DataverseServiceClientImpl.StageDocumentCommunicationFields(document, request);
        document["sprk_accesspermission"].Should().BeOfType<OptionSetValue>().Which.Value.Should().Be(request.AccessPermission);
        var (record, unreadable) = AccessInheritance.Parse(document.GetAttributeValue<string>("sprk_accessinheritance"));
        unreadable.Should().BeFalse();
        record!.OwnProvisional.Should().BeTrue("the provisional own narrowing, released by the link once the value can be recorded");
    }

    [Fact]
    public void ADecidedStandardWithNoRecord_WritesNoValue_TheRowKeepsItsStandardDefault()
    {
        var request = new CreateDocumentRequest { Name = "Status.eml", ContainerId = "b!c" };

        OfficeDocumentPersistence.ApplyEmailCommunicationOutcome(
            request, CommunicationId, linkedAccess: new AccessDecision(true, Standard, null, null));

        request.AccessPermission.Should().BeNull("Standard is the row's default: not wider than decided");
        request.AccessInheritanceRecord.Should().BeNull();
        request.RelatedCommunicationId.Should().Be(CommunicationId);
    }

    /// <summary>Standard 0, Limited 1, Restricted 2; no value is the row's Standard default.</summary>
    private static int Rank(int? value) => value switch
    {
        null or Standard => 0,
        Limited => 1,
        Restricted => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "not a known level"),
    };
}
