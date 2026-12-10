// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155f (#3879) — uac-r2's gate condition C2 on PR #3987, option (b): an Outlook
//     .eml filed like its Resolved communication C keeps the container of the record it is placed with, and is refused before any
//     write when its owner is secure and that container is not. A secure-owned .eml never lands in a shared container, which SPE
//     cannot undo.

using System.Net;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>Task 155f C2 over the shared host (<see cref="EmailFilingSaveHost"/>: the REAL route, <c>OfficeService</c>, create-time
/// helper, container resolver and persistence).</summary>
[Trait("status", "task-155f-word-add-in-r1")]
public sealed class OfficeEmailSaveFilingSecureContainerTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeEmailSaveFilingSecureContainerTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    private static readonly Guid ServiceRequest = Guid.Parse("155f0000-0000-4000-8000-0000000000a3");
    private static readonly Guid Budget = Guid.Parse("155f0000-0000-4000-8000-0000000000a5");
    private static readonly Guid Organization = Guid.Parse("155f0000-0000-4000-8000-0000000000a4");
    private static readonly Guid Matter = Guid.Parse("155f0000-0000-4000-8000-0000000000a6");
    private static readonly Guid SecureTeam = Guid.Parse("155f0000-0000-4000-8000-0000000000f5");
    private const string ServiceRequestContainer = "b!sr-secure-155f";

    private static RecordOwnerResolution SecureOwner() => RecordOwnerResolution.Owned(SecureTeam) with { IsSecureOwner = true };

    [Fact]
    public async Task C2_ResolvedToAServiceRequestAndABudget_TheOwnerIsSecure_TheServiceRequestsContainerIsNot_IsRefusedBeforeAnyWrite()
    {
        // uac-r2's scenario: C is Resolved to a (non-secure) service request plus a budget under a secure matter. The owner is
        // secure through C; the first record of C's filing, the service request, whose container the .eml takes, is not.
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved,
            primary: new EntityReference("sprk_servicerequest", ServiceRequest),
            alsoFiledTo: [new EntityReference("sprk_budget", Budget)]);
        host.World.RecordNames[("sprk_servicerequest", ServiceRequest)] = "Request S (155f)";
        host.KnownNonSecurableTables.Add("sprk_servicerequest"); // a real table, not securable: its container is not secure
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse("the destination cannot be made secure; a retry does not change it");
        body.ToJsonString().Should().NotContain(ServiceRequest.ToString()).And.NotContain(Budget.ToString())
            .And.NotContain("sprk_servicerequest").And.NotContain("Request S");
        host.ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task C2_ResolvedToAnOrganizationOnly_TheOwnerIsSecure_TheContainerIsNot_IsRefusedBeforeAnyWrite()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_organization", Organization));
        host.World.RecordNames[("sprk_organization", Organization)] = "Organization O (155f)";
        host.KnownNonSecurableTables.Add("sprk_organization");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(Organization.ToString()).And.NotContain("Organization O");
        host.ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task C2_ResolvedToAGoverningRecordThatIsNotSecure_TheOwnerIsSecure_IsRefusedBeforeAnyWrite()
    {
        // The whole Filed path: C has a governing record (a matter that is not secure), and the .eml's owner is secure.
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_matter", Matter));
        host.World.RecordNames[("sprk_matter", Matter)] = "Matter M (155f)";
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(Matter.ToString()).And.NotContain("Matter M");
        host.ShouldHaveWrittenNothing();
    }

    // ── Must not fire: a secure owner with a secure container, or an owner that is not secure, is saved ──────────────

    [Fact]
    public async Task C2_ResolvedToAServiceRequestThatIsNotSecure_TheOwnerIsNotSecure_IsSavedInThatContainer()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_servicerequest", ServiceRequest));
        host.World.RecordNames[("sprk_servicerequest", ServiceRequest)] = "Request S (155f)";
        host.KnownNonSecurableTables.Add("sprk_servicerequest");
        host.DocumentOwnership.AnswerFor = _ => RecordOwnerResolution.Owned(SecureTeam);

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        host.World.CreatedDocumentRequests.Should().ContainSingle().Which.ContainerId
            .Should().Be(EmailFilingSaveHost.DefaultContainer, "a record that is not secure, with no business-unit container stamped");
    }

    [Fact]
    public async Task C2_ResolvedToAServiceRequestWithItsOwnSecureContainer_TheOwnerIsSecure_IsSavedInThatContainer()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_servicerequest", ServiceRequest));
        host.World.SecureRecords[("sprk_servicerequest", ServiceRequest)] = ServiceRequestContainer;
        host.World.RecordNames[("sprk_servicerequest", ServiceRequest)] = "Request S (155f)";
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        eml.ContainerId.Should().Be(ServiceRequestContainer, "the secure record's own container");
        eml.OwningTeamId.Should().Be(SecureTeam);
    }

    [Fact]
    public async Task C2_ResolvedToASecureGoverningRecord_TheOwnerIsSecure_IsSavedInItsContainer()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture); // X: a secure project with its own container
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        eml.ContainerId.Should().Be(EmailFilingSaveHost.XContainer);
        eml.OwningTeamId.Should().Be(SecureTeam);
    }
}
