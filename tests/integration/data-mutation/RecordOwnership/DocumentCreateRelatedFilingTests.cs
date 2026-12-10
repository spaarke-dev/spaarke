// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155a — the Office save creates an email's documents in ONE create with C's
//     whole filing (the direct lookup AND the sprk_related{type} lookups) and C's Access Permission. This pins the create contract
//     that makes it possible: CreateDocumentRequest.RelatedFiling is staged by the REAL DataverseServiceClientImpl.CreateDocumentAsync
//     beside Association, and it is never bound from a request body (G4).
//
// What is real: DataverseServiceClientImpl.CreateDocumentAsync and its stagers, EmailDocumentFilingMap (the one column map).
// Faked at the boundary: Dataverse itself (the IOrganizationServiceAsync2 the client creates through).

using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class DocumentCreateRelatedFilingTests
{
    private static readonly Guid Matter = Guid.Parse("155a155a-0000-4000-8000-0000000000a1");
    private static readonly Guid Project = Guid.Parse("155a155a-0000-4000-8000-0000000000a2");
    private static readonly Guid Event = Guid.Parse("155a155a-0000-4000-8000-0000000000a3");
    private static readonly Guid Communication = Guid.Parse("155a155a-0000-4000-8000-0000000000c1");
    private const int Restricted = 100000002;
    private const string InheritanceRecord = "{\"own\":2}";

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(GetToken(requestContext, cancellationToken));
    }

    private static (DataverseServiceClientImpl Sut, Mock<IOrganizationServiceAsync2> Org) Rig()
    {
        var org = new Mock<IOrganizationServiceAsync2>(MockBehavior.Strict);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dataverse:ServiceUrl"] = "https://org.crm.dynamics.com",
                ["Graph:ManagedIdentity:Enabled"] = "true",
            })
            .Build();
        var sut = new DataverseServiceClientImpl(
            configuration, NullLogger<DataverseServiceClientImpl>.Instance, null, new StubCredential())
        {
            OrganizationServiceOverride = org.Object,
        };
        return (sut, org);
    }

    private static CreateDocumentRequest NewRequest() => new()
    {
        Name = "email.eml",
        ContainerId = "container-1",
        OwningTeamId = Guid.Parse("155a155a-0000-4000-8000-0000000000e1"),
    };

    /// <summary>C's filing as the plan reads it: the matter (primary), a project and an event.</summary>
    private static IReadOnlyDictionary<string, EntityReference?> CsTargets() =>
        EmailDocumentFilingMap.TargetsFor(
            [new EntityReference("sprk_matter", Matter), new EntityReference("sprk_project", Project), new EntityReference("sprk_event", Event)],
            Matter.ToString());

    [Fact]
    public async Task CreateDocumentAsync_StagesTheRelatedFilingBinds_AndTheDirectAssociation_AndTheAccessPermission_InOneCreate()
    {
        var (sut, org) = Rig();
        var creates = new List<Entity>();
        org.Setup(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback((Entity e, CancellationToken _) => creates.Add(e))
            .ReturnsAsync(Guid.NewGuid());

        var request = NewRequest();
        EmailDocumentFilingMap.TryApply(request, CsTargets()).Should().BeTrue();
        request.RelatedCommunicationId = Communication;
        request.AccessPermission = Restricted;
        request.AccessInheritanceRecord = InheritanceRecord;

        await sut.CreateDocumentAsync(request);

        var created = creates.Should().ContainSingle("ONE create call carries the whole filing").Subject;
        created.GetAttributeValue<EntityReference>("sprk_matter").Should().Be(new EntityReference("sprk_matter", Matter),
            "the direct Association: C's governing record");
        created.GetAttributeValue<EntityReference>("sprk_relatedproject").Should().Be(new EntityReference("sprk_project", Project));
        created.GetAttributeValue<EntityReference>("sprk_relatedevent").Should().Be(new EntityReference("sprk_event", Event));
        created.GetAttributeValue<EntityReference>("sprk_relatedcommunication").Id.Should().Be(Communication);
        created.GetAttributeValue<OptionSetValue>("sprk_accesspermission").Value.Should().Be(Restricted);
        created.GetAttributeValue<string>("sprk_accessinheritance").Should().Be(InheritanceRecord);
        created.GetAttributeValue<EntityReference>("ownerid").LogicalName.Should().Be("team");
    }

    [Fact]
    public void TryApply_PutsTheGoverningRecordInTheDirectAssociation_AndOnlyTheOthersInTheRelatedFiling()
    {
        var request = NewRequest();

        EmailDocumentFilingMap.TryApply(request, CsTargets()).Should().BeTrue();

        request.Association.Should().NotBeNull();
        request.Association!.Field.LogicalName.Should().Be("sprk_matter");
        request.Association.RecordId.Should().Be(Matter);
        request.RelatedFiling.Should().NotBeNull();
        request.RelatedFiling!.Select(b => b.Field.LogicalName).Should().BeEquivalentTo(new[] { "sprk_relatedproject", "sprk_relatedevent" },
            "the governing record is direct and is not repeated in a related column");
    }

    // ── MustNotFire / refusals: the stager takes only the mapping's related columns, as the Association stager takes only its map's ──

    [Theory]
    [InlineData("sprk_matter", "sprk_matter")]          // a DIRECT column: that is the Association's
    [InlineData("sprk_relatedagreement", "sprk_agreement")] // a document link the mapping does not own
    [InlineData("sprk_parentdocument", "sprk_document")]    // not a filing link at all
    public void TheStager_RefusesAColumnThatIsNotOneOfTheMappingsRelatedColumns_BeforeAnyWrite(string column, string target)
    {
        var request = NewRequest();
        var field = DocumentLinkFields.All.FirstOrDefault(f => f.LogicalName == column)
            ?? new DocumentLinkField(column, column, target);
        request.RelatedFiling = [new DocumentAssociationBind(field, Matter)];

        var act = () => DataverseServiceClientImpl.StageDocumentRelatedFiling(new Entity("sprk_document"), request);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TheStager_RefusesAnEmptyId_AndTheSameColumnTwice_AndAColumnTheAssociationAlreadyHolds()
    {
        var project = EmailDocumentFilingMap.RelatedFieldFor("sprk_project")!;
        var empty = NewRequest();
        empty.RelatedFiling = [new DocumentAssociationBind(project, Guid.Empty)];
        var twice = NewRequest();
        twice.RelatedFiling = [new DocumentAssociationBind(project, Project), new DocumentAssociationBind(project, Matter)];
        var clash = NewRequest();
        DocumentAssociationMap.TryApply(clash, "sprk_event", Event).Should().BeTrue("the Association is the event's related column");
        clash.RelatedFiling = [new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor("sprk_event")!, Event)];

        foreach (var request in new[] { empty, twice, clash })
        {
            var act = () => DataverseServiceClientImpl.StageDocumentRelatedFiling(new Entity("sprk_document"), request);
            act.Should().Throw<InvalidOperationException>();
        }
    }

    [Fact]
    public void TryApply_RefusesATargetOutsideTheMapping_AndSetsNothing()
    {
        var request = NewRequest();
        var targets = new Dictionary<string, EntityReference?>(CsTargets())
        {
            ["sprk_relatedagreement"] = new EntityReference("sprk_agreement", Guid.NewGuid()),
        };

        EmailDocumentFilingMap.TryApply(request, targets).Should().BeFalse();

        request.Association.Should().BeNull();
        request.RelatedFiling.Should().BeNull();
    }

    [Fact]
    public void NoRelatedFiling_WritesNothingExtra_TheCreateIsAsItWasForEveryOtherCaller()
    {
        var request = NewRequest();
        DocumentAssociationMap.TryApply(request, "matter", Matter).Should().BeTrue();
        var document = new Entity("sprk_document");

        DataverseServiceClientImpl.StageDocumentAssociation(document, request);
        DataverseServiceClientImpl.StageDocumentRelatedFiling(document, request);

        document.Attributes.Should().ContainSingle("only the association column is staged");
    }

    // ── G4 (brief test 11): the member is not bound from the wire ────────────────────────────────────────────────────────────

    [Fact]
    public void RelatedFiling_IsNeverBoundFromARequestBody()
    {
        const string body = """
            {"name":"x.eml","containerId":"c1",
             "relatedFiling":[{"field":{"logicalName":"sprk_relatedproject","schemaName":"sprk_RelatedProject","targetEntityLogicalName":"sprk_project"},
                               "recordId":"155a155a-0000-4000-8000-0000000000a2"}]}
            """;

        var bound = JsonSerializer.Deserialize<CreateDocumentRequest>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        bound!.RelatedFiling.Should().BeNull("a body can never file a document to a record whose AppendTo nobody checked");
        JsonSerializer.Serialize(bound, new JsonSerializerOptions(JsonSerializerDefaults.Web)).Should().NotContain("relatedFiling");
    }
}
