// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155e (#3879) — the review findings on the Outlook .eml's filing at create:
//     F1 a Resolved C whose filing names no record column keeps the pick (owner D3), its owner and its Access Permission, never C's;
//     F2 a C filed only to a service request or an organization places the .eml in that record's container and names it to the pane,
//     or refuses before any write; F4 an unanswered rights question is a retryable OFFICE_014, never the permanent 403.

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 155e: review findings F1, F2 and F4 over the shared host (<see cref="EmailFilingSaveHost"/>: the REAL route, filter,
/// <c>OfficeService</c>, create-time helper and persistence), and for F1 the REAL worker over the message the save queued
/// (<see cref="CarriedFilingWorker"/>).
/// </summary>
[Trait("status", "task-155e-word-add-in-r1")]
public sealed class OfficeEmailSaveFilingReviewFixTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeEmailSaveFilingReviewFixTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    private static readonly Guid Account = Guid.Parse("155e0000-0000-4000-8000-0000000000a2");
    private static readonly Guid ServiceRequest = Guid.Parse("155e0000-0000-4000-8000-0000000000a3");
    private static readonly Guid Organization = Guid.Parse("155e0000-0000-4000-8000-0000000000a4");
    private static readonly Guid PickTeam = Guid.Parse("155e0000-0000-4000-8000-0000000000f1");
    private static readonly Guid CommunicationTeam = Guid.Parse("155e0000-0000-4000-8000-0000000000f2");
    private const string PickContainer = "b!pick-container-155e";
    private const string FiledContainer = "b!filed-container-155e";

    // ── F1: a Resolved C with no record column keeps the pick, its owner and its access ─────────────────────────────

    [Fact]
    public async Task F1_ResolvedToAnAccountOnly_PickARestrictedSecureMatter_TheEmlAndItsChild_StayOnThePick_WithThePicksOwner_AndRestricted()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("account", Account));
        host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = PickContainer;
        host.World.EmailFiling.SeedParentAccess("sprk_matter", EmailFilingSaveHost.Y, EmailFilingSaveHost.Restricted);
        host.DocumentOwnership.AnswerFor = context => EmailFilingSaveHost.Mentions(context, EmailFilingSaveHost.Y)
            ? RecordOwnerResolution.Owned(PickTeam)
            : RecordOwnerResolution.Owned(CommunicationTeam);

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        eml.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "no record of C's filing has a document column: the pick stays");
        eml.RelatedFiling.Should().BeNull();
        eml.RelatedCommunicationId.Should().Be(host.CommunicationId);
        eml.ContainerId.Should().Be(PickContainer, "the pick's own container");
        eml.OwningTeamId.Should().Be(PickTeam, "the pick's owner, never the owner of C's filing");
        eml.AccessPermission.Should().Be(EmailFilingSaveHost.Restricted, "decided over the pick and C, never C's Standard alone");
        (await host.BodyAsync(response))["emailFiledTo"].Should().BeNull();

        // #4868: the pick is secure and keeps its files in its own container, which the worker asks before it stores.
        var containers = new TestRecordContainerResolver.DocumentPointerWorld { RootClaims = container => container != PickContainer };
        containers.AddOrdinaryRecord("matter", EmailFilingSaveHost.Y);
        containers.Rows[("sprk_matter", EmailFilingSaveHost.Y)]["sprk_issecure"] = true;
        containers.Rows[("sprk_matter", EmailFilingSaveHost.Y)]["sprk_containerid"] = PickContainer;
        containers.SecureClaims[PickContainer] = ("sprk_matter", EmailFilingSaveHost.Y);
        var worker = new CarriedFilingWorker(id => host.World.EmailFiling.CommunicationRow(id), containers.Build());
        var (payload, emlId) = SavedPayload(host);
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();

        worker.Created.Should().NotBeEmpty();
        foreach (var (child, _) in worker.Created)
        {
            child.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "as its .eml");
            child.RelatedFiling.Should().BeNull();
            child.OwningTeamId.Should().Be(PickTeam, "the .eml's owner, never C's team");
            child.AccessPermission.Should().Be(EmailFilingSaveHost.Restricted, "the .eml's decided value, never Standard");
            child.RelatedCommunicationId.Should().Be(host.CommunicationId);
            child.ParentDocumentLookup.Should().Be(emlId);
        }
    }

    // ── F2: a C filed only to a service request or an organization ──────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_servicerequest", "sprk_name", "Request S (155e)")]
    [InlineData("sprk_organization", "sprk_organizationname", "Organization O (155e)")]
    public async Task F2_ResolvedOnlyToARecordWithNoDirectColumn_TheEmlIsInThatRecordsContainer_AndEmailFiledToNamesIt(
        string table, string nameField, string name)
    {
        var record = table == "sprk_servicerequest" ? ServiceRequest : Organization;
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference(table, record));
        host.World.SecureRecords[(table, record)] = FiledContainer;
        host.World.RecordNames[(table, record)] = name;
        RegardingRecordType.GetPrimaryNameField(table).Should().Be(nameField, "precondition: the name the answer reads");

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        eml.RelatedFiling.Should().ContainSingle().Which.Should().Be(
            new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor(table)!, record), "C's filing, through its related lookup");
        eml.ContainerId.Should().Be(FiledContainer, "the container of the record the .eml is filed to, never the pick's");
        host.CommunicationWrites.Should().BeEmpty("C is never moved");

        var filedTo = (await host.BodyAsync(response))["emailFiledTo"];
        filedTo.Should().NotBeNull("the .eml is filed to a record other than the pick");
        filedTo!["entityType"]!.GetValue<string>().Should().Be(table);
        filedTo["id"]!.GetValue<Guid>().Should().Be(record);
        filedTo["name"]!.GetValue<string>().Should().Be(name);
    }

    [Fact]
    public async Task F2_ResolvedOnlyToAServiceRequestWhoseContainerCannotBeDetermined_IsRefusedBeforeAnyWrite_NotRetryableOffice014_NamingNoRecord()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_servicerequest", ServiceRequest));
        host.World.SecureRecords[("sprk_servicerequest", ServiceRequest)] = string.Empty; // secure, with no container of its own

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(ServiceRequest.ToString()).And.NotContain("sprk_servicerequest");
        host.ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task F2_ResolvedOnlyToAServiceRequestWhoseContainerAnswerIsA5xx_IsRefusedBeforeAnyWrite_RetryableOffice014_NamingNoRecord()
    {
        // The service request's table is securable, but its row reads back without its secure flag: the resolver's 503
        // (secure_flag_unreadable). A 5xx answer is a read fault, so the user may retry.
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_servicerequest", ServiceRequest));
        host.World.SecureRecords[("sprk_servicerequest", Guid.NewGuid())] = FiledContainer; // the table is securable
        host.World.RecordNames[("sprk_servicerequest", ServiceRequest)] = "Request S (155e)"; // read back with no secure flag

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeTrue("a 5xx answer is a read fault, not 'cannot be determined'");
        body.ToJsonString().Should().NotContain(ServiceRequest.ToString()).And.NotContain("sprk_servicerequest").And.NotContain("Request S");
        host.ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task F2_ResolvedOnlyToAServiceRequestWhoseReadFaults_IsRefusedBeforeAnyWrite_RetryableOffice014_NamingNoRecord()
    {
        // The container resolver's read of the service request faults (Dataverse unreachable): a transient fault, so the user may
        // retry.
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_servicerequest", ServiceRequest));
        host.World.SecureRecords[("sprk_servicerequest", ServiceRequest)] = FiledContainer; // a known table, with a container
        host.World.FaultingRecordReads.Add(("sprk_servicerequest", ServiceRequest));

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeTrue("a read fault is transient, not 'cannot be determined'");
        body.ToJsonString().Should().NotContain(ServiceRequest.ToString()).And.NotContain("sprk_servicerequest");
        host.ShouldHaveWrittenNothing();
    }

    // ── F4: an unanswered rights question is a retryable OFFICE_014 ─────────────────────────────────────────────────

    [Fact]
    public async Task F4_TheRightsQuestionOnXIsNotAnswered_IsRefused_RetryableOffice014_NothingWritten_XNotNamed()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.World.EmailFiling.SetCallerRights(EmailFilingSaveHost.X, null); // a transient fault: no answer

        var refused = await host.SaveAsync();

        refused.StatusCode.Should().NotBe(HttpStatusCode.Forbidden, "no answer is not a no");
        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeTrue();
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString()).And.NotContain(EmailFilingSaveHost.XName);
        host.ShouldHaveWrittenNothing();
        host.World.CreatedDocumentPersons.Should().BeEmpty();
    }

    /// <summary>The finalization payload the save queued, with the email marked as having attachments (as the 155c tests do).</summary>
    private static (JsonElement Payload, Guid EmlId) SavedPayload(EmailFilingSaveHost host)
    {
        var queued = host.World.FinalizationPayloads.Should().ContainSingle("the save queued one finalization message").Subject;
        var node = JsonNode.Parse(queued.GetRawText())!.AsObject();
        var emlId = node["DocumentId"]!.GetValue<Guid>();
        node["EmailMetadata"]!["HasAttachments"] = true;
        node["TriggerAiProcessing"] = false;
        return (JsonSerializer.SerializeToElement(node), emlId);
    }
}
