using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// spaarke-SPA-external-access-platform-r3 task 031 (FR-24): document list, download, versions and upload on every core
/// record an external caller can reach (project, matter, work assignment, service request), through the REAL
/// <c>/api/v1/external</c> routes and handlers.
/// </summary>
/// <remarks>
/// <para>Doubles sit at module boundaries only: the caller principal (<see cref="ICallerPrincipalResolver"/>), the
/// Dataverse data seams (<see cref="ExternalDataService"/>'s virtual members, kept in memory), the owner resolver, the
/// SPE facade (<see cref="ISpeFileOperations"/>) and the storage pointer resolver. The container resolver is the REAL one
/// over a mocked record read. The in-memory document store is keyed by the parent bind the REAL
/// <see cref="ExternalDataService.BuildDocumentCreatePayload"/> wrote, so a wrong navigation property or entity set
/// breaks the round trip instead of passing it.</para>
/// <para>Invoice (owner decision 2026-10-11, option A): its rights are INHERITED from its parent records — the union
/// over its matter and project. In this fixture each invoice's parent is a matter (<see cref="ParentMatterOf"/>) on
/// which the caller holds the stated level, unless a test sets the parents itself.</para>
/// <para>Secure records (owner decision 2026-10-11): the container resolver's record reads are configurable per record
/// (<see cref="Fixture.Rows"/>), so a service request regarding a secure matter, an invoice under one, and non-secure
/// parents of every type are resolved by the REAL resolver.</para>
/// </remarks>
[Trait("category", "external-access")]
public sealed class ExternalRecordDocumentRoutesTests : IClassFixture<ExternalRecordDocumentRoutesTests.Fixture>
{
    private static readonly Guid CallerContact = Guid.Parse("99999999-9999-9999-9999-999999999031");
    private static readonly Guid OtherContact = Guid.Parse("88888888-8888-8888-8888-888888888031");

    private static readonly Guid RecordA = Guid.Parse("a0310000-0000-4000-8000-00000000000a");
    private static readonly Guid RecordB = Guid.Parse("a0310000-0000-4000-8000-00000000000b");
    private static readonly Guid OutsideRecord = Guid.Parse("a0310000-0000-4000-8000-0000000000ff");

    private readonly Fixture _fixture;

    public ExternalRecordDocumentRoutesTests(Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    public static TheoryData<string> AllParents => new() { "projects", "matters", "workassignments", "servicerequests" };

    /// <summary>The types whose rights carry an access LEVEL (ViewOnly / Collaborate): the three accessible roots. (The invoice document
    /// routes, whose invoice inherited its parent's level, retired with ebilling-r1 task 093.)</summary>
    public static TheoryData<string> RootParents => new() { "projects", "matters", "workassignments" };

    // =====================================================================
    // AC 1: a Collaborate caller uploads and downloads the same bytes, on every type
    // =====================================================================

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task Upload_ThenDownload_ReturnsTheSameBytes_AndListsTheDocument(string segment)
    {
        _fixture.Principal = CollaborateOn(segment, RecordA);
        var bytes = "privileged contents"u8.ToArray();

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm(bytes));

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var created = await upload.Content.ReadFromJsonAsync<ExternalDocumentDto>();
        // #2687: Location names the content read, a route that exists; the download below follows it.
        upload.Headers.Location!.ToString().Should().Be($"/api/v1/external/{segment}/{RecordA}/documents/{created!.SprkDocumentid}/content");

        // The row is bound to the ROUTE record through that type's own lookup, and owned/stored from that record.
        var row = _fixture.Data.Documents.Should().ContainSingle().Subject;
        row.Payload.Should().ContainKey(ExternalDataService.GetDocumentParentBinding(KindOf(segment)).BindKey)
            .WhoseValue.Should().Be($"/{EntitySetOf(segment)}({RecordA})");
        _fixture.Ownership.Requests.Should().ContainSingle()
            .Which.TargetEntityLogicalName.Should().Be(EntityOf(segment), "the owner is resolved from the route record");

        // The REAL container resolver: a secure root's bytes go to its own container, and so do an invoice's under its
        // (secure) parent matter; a service request that regards nothing goes to the owning business unit's container.
        _fixture.Uploads.Should().ContainSingle().Which.Container.Should().Be(
            segment == "servicerequests" ? Fixture.BusinessUnitContainer : Fixture.RecordContainer);

        using var download = await client.GetAsync(upload.Headers.Location);
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(bytes);

        var listed = await client.GetFromJsonAsync<ExternalCollectionResponse<ExternalDocumentDto>>(
            $"/api/v1/external/{segment}/{RecordA}/documents");
        listed!.Value.Select(d => d.SprkDocumentid).Should().Equal(created.SprkDocumentid);
    }

    // =====================================================================
    // AC 7: uploaded rows carry the task-030 creator stamp
    // =====================================================================

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task Upload_StampsTheResolvedCallerAsCreator(string segment)
    {
        _fixture.Principal = CollaborateOn(segment, RecordA);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created);
        var row = _fixture.Data.Documents.Should().ContainSingle().Subject;
        row.Creator.Should().BeSameAs(_fixture.Principal, "the stamp comes from the principal the route resolved");
        row.Payload.Should().ContainKey(ExternalDataService.CreatedByContactBindKey)
            .WhoseValue.Should().Be($"/contacts({CallerContact:D})");
    }

    // =====================================================================
    // AC 2: a ViewOnly caller cannot upload
    // =====================================================================

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Upload_ByAViewOnlyCaller_Is403_AndWritesNothing(string segment)
    {
        _fixture.Principal = Principal(segment, RecordA, ExternalAccessLevel.ViewOnly);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Uploads.Should().BeEmpty("a ViewOnly caller never reaches SPE");
        _fixture.Data.Documents.Should().BeEmpty();

        // ViewOnly still reads: the denial is the Create gate, not a broken route.
        using var list = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // =====================================================================
    // Task 036 (FR-20, owner round 59 item 2): a caller whose access Dataverse decided (Read only on its own term) uploads
    // only where Dataverse, asked as the caller, lets it attach — AppendTo on the record; for an invoice, on the invoice
    // itself, before the secure-roots gate.
    // =====================================================================

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_Upload_ReadAndWriteButNoAppendToInDataverse_Is403_AndWritesNothing(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.Write);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Uploads.Should().BeEmpty("nothing reaches SPE unless Dataverse confirms the write");
        _fixture.Data.Documents.Should().BeEmpty();
        _fixture.Probe.AppOnlyCalls.Should().ContainSingle().Which.Should().Match<(Guid SystemUserId, string EntitySet, Guid RecordId)>(
            c => c.SystemUserId == CallerUser && c.EntitySet == EntitySetOf(segment) && c.RecordId == RecordA, "Dataverse is asked about the target record");
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_Upload_AppendToInDataverse_Is201(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        _fixture.Uploads.Should().ContainSingle();
        _fixture.Data.Documents.Should().ContainSingle();
        _fixture.Probe.AppOnlyPrivilegeCalls.Should().Equal(new[] { (CallerUser, DocumentCreatePrivilege) });
    }

    // Task 036 fix round 1 (F1): the document is written app-only, so AppendTo on the parent is not enough — the caller
    // must also hold Create on sprk_document, as MDA would require of them.
    private const string DocumentCreatePrivilege = "prvCreatesprk_Document";

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_Upload_AppendToButNoCreatePrivilegeOnSprkDocument_Is403_AndWritesNothing(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA,
            AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Forbidden, "MDA would refuse a user without prvCreatesprk_Document");
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.Documents.Should().BeEmpty();
        _fixture.Probe.AppOnlyPrivilegeCalls.Should().Equal(new[] { (CallerUser, DocumentCreatePrivilege) });
    }

    // Task 036 fix round 3 (F3-2): Dataverse's CreateAccess on the parent is the table's create privilege, not leave to
    // attach to this record. With the document Create privilege held and no AppendTo, the upload is refused.
    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_Upload_DataverseCreateAccessWithoutAppendTo_Is403_AndWritesNothing(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.Create)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Forbidden, "CreateAccess is not AppendTo");
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.Documents.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_Upload_APrivilegeReadThatFaults_Is503_AndWritesNothing(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege);
        _fixture.Probe.AppOnlyPrivilegeFault = new HttpRequestException("RetrieveUserSetOfPrivilegesByNames failed");

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        // Fix round 4 (F1): a failed privilege read adds no Create (NFR-01), and is a retry-able 503, not a denial.
        await ShouldBeDataverseUnavailable(upload);
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.Documents.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_Upload_AProbeThatFaults_Is503_AndWritesNothing(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.AppendTo);
        _fixture.Probe.AppOnlyFault = new HttpRequestException("Dataverse unreachable");

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        // Fix round 4 (F1): a failed confirmation adds no rights (NFR-01), and is a retry-able 503, not a denial.
        await ShouldBeDataverseUnavailable(upload);
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.Documents.Should().BeEmpty();
    }

    /// <summary>Task 036 fix round 4 (F1): every confirmed parent, against each way Dataverse can fail to answer — the rights
    /// question, and the sprk_document Create privilege after Dataverse answered AppendTo.</summary>
    public static TheoryData<string, string, string> ParentsByUnansweredShape()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var segment in new[] { "projects", "matters", "workassignments" })
        {
            foreach (var shape in new[]
                     {
                         CallerRecordAccessProbeDouble.WireShape.Timeout, CallerRecordAccessProbeDouble.WireShape.Unknown,
                         CallerRecordAccessProbeDouble.WireShape.ServerFault,
                     })
            {
                data.Add(segment, shape, CallerRecordAccessProbeDouble.WireShape.Held);
                data.Add(segment, CallerRecordAccessProbeDouble.WireShape.AppendTo, shape);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ParentsByUnansweredShape))]
    public async Task Fr20_Upload_DataverseGivesNoAnswer_OverTheWire_Is503_AndWritesNothing(
        string segment, string rights, string privilege)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.UseAppOnlyWire(rights, privilege);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        await ShouldBeDataverseUnavailable(upload);
        _fixture.Uploads.Should().BeEmpty("nothing reaches SPE on a question Dataverse did not answer");
        _fixture.Data.Documents.Should().BeEmpty();
    }

    [Theory]
    [InlineData("projects", CallerRecordAccessProbeDouble.WireShape.Denial, CallerRecordAccessProbeDouble.WireShape.Held)]
    [InlineData("matters", CallerRecordAccessProbeDouble.WireShape.AppendTo, CallerRecordAccessProbeDouble.WireShape.NotHeld)]
    public async Task Fr20_Upload_ARealDenial_OverTheWire_StaysA403_AndWritesNothing(string segment, string rights, string privilege)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.UseAppOnlyWire(rights, privilege);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Forbidden, await upload.Content.ReadAsStringAsync());
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.Documents.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CallerRecordAccessProbeDouble.WireShape.Timeout)]
    [InlineData(CallerRecordAccessProbeDouble.WireShape.Unknown)]
    [InlineData(CallerRecordAccessProbeDouble.WireShape.ServerFault)]
    public async Task Fr20_List_DataverseGivesNoAnswer_OverTheWire_StillLists_WithCanCreateFalse(string shape)
    {
        // The list's canCreate is a UI affordance: an unanswered question offers no upload, and the list is still served.
        _fixture.Principal = SystemUserReading("projects", RecordA, dataverseDecides: true);
        _fixture.Probe.UseAppOnlyWire(shape);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/projects/{RecordA}/documents");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ExternalDocumentListResponse>())!.CanCreate.Should().BeFalse();
    }

    private static async Task ShouldBeDataverseUnavailable(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, body);
        System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("reasonCode").GetString()
            .Should().Be("sdap.access.dataverse_unavailable");
        body.Should().Contain("nothing was written").And.Contain("Try again");
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_Upload_FlagOff_TheComposedRightsDecide_AndDataverseIsNeverAsked(string segment)
    {
        // The same Read-only caller with the flag off: Dataverse would say AppendTo, but nobody asks — still 403.
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: false);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.AppendTo);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Probe.AppOnlyCalls.Should().BeEmpty("flag off is byte-equivalent: no Dataverse confirmation");
    }

    // Task 036 fix round 1 (F4, open question g settled): a Dataverse-decided caller's list reports the UPLOAD ROUTE's own
    // answer as canCreate — one probe for the record in hand (+ the sprk_document privilege when Dataverse says AppendTo).

    public static TheoryData<string, AccessRights, bool, bool> Fr20ListCanCreateCases()
    {
        var data = new TheoryData<string, AccessRights, bool, bool>();
        foreach (var segment in new[] { "projects", "matters", "workassignments" })
        {
            data.Add(segment, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo, true, true);
            data.Add(segment, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo, false, false);
            data.Add(segment, AccessRights.Read, true, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Fr20ListCanCreateCases))]
    public async Task Fr20_List_CanCreate_IsTheUploadRoutesDataverseAnswer(
        string segment, AccessRights dataverse, bool holdsCreate, bool expected)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, dataverse);
        if (holdsCreate)
        {
            _fixture.Probe.HoldsAppOnly(CallerUser, DocumentCreatePrivilege);
        }

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");

        response.StatusCode.Should().Be(HttpStatusCode.OK, "Read is unchanged: Dataverse only widens a parent already held");
        var list = await response.Content.ReadFromJsonAsync<ExternalDocumentListResponse>();
        list!.CanCreate.Should().Be(expected);
        _fixture.Probe.AppOnlyCalls.Should().ContainSingle().Which.Should().Match<(Guid SystemUserId, string EntitySet, Guid RecordId)>(
            c => c.SystemUserId == CallerUser && c.EntitySet == EntitySetOf(segment) && c.RecordId == RecordA, "one probe, for the record in hand");
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_AProbeThatFaults_ReportsCanCreateFalse_AndStillLists(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege);
        _fixture.Probe.AppOnlyFault = new HttpRequestException("Dataverse unreachable");

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ExternalDocumentListResponse>())!.CanCreate.Should().BeFalse(
            "a failed confirmation adds no rights (NFR-01)");
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_FlagOff_ReportsCanCreateFromTheComposedRights_AndAsksDataverseNothing(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: false);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege);

        using var client = _fixture.CreateAuthenticatedClient();
        var list = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/{segment}/{RecordA}/documents");

        list!.CanCreate.Should().BeFalse("flag off, the composed Read decides, exactly as before");
        _fixture.Probe.AppOnlyCalls.Should().BeEmpty("flag off is byte-equivalent: no Dataverse confirmation");
        _fixture.Probe.AppOnlyPrivilegeCalls.Should().BeEmpty();
    }

    // R4 D-27 review F4: the delete route also asks a Dataverse-decided caller for Dataverse's Delete on the row (delete-own step
    // 2b), so the list's canDelete asks that caller's sprk_document Delete privilege, through the reader canCreate uses.
    private const string DocumentDeletePrivilege = "prvDeletesprk_Document";

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_ARoleWithCreateButNoDeletePrivilege_CanCreate_ButNotCanDelete(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege);

        using var client = _fixture.CreateAuthenticatedClient();
        var list = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/{segment}/{RecordA}/documents");

        list!.CanCreate.Should().BeTrue();
        list.CanDelete.Should().BeFalse("the delete route refuses a caller Dataverse does not grant Delete on the row");
        _fixture.Probe.AppOnlyPrivilegeCalls.Should().Contain((CallerUser, DocumentDeletePrivilege));
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_ARoleWithTheDeletePrivilege_CanDelete(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege, DocumentDeletePrivilege);

        using var client = _fixture.CreateAuthenticatedClient();
        var list = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/{segment}/{RecordA}/documents");

        list!.CanCreate.Should().BeTrue();
        list.CanDelete.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_TheDeletePrivilegeUnanswered_CanDeleteIsFalse_AndStillLists(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege)
            .PrivilegeUnansweredAppOnly(CallerUser, DocumentDeletePrivilege);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var list = await response.Content.ReadFromJsonAsync<ExternalDocumentListResponse>();
        list!.CanCreate.Should().BeTrue("only the Delete question went unanswered");
        list.CanDelete.Should().BeFalse("an unanswered question offers no Delete");
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_APrivilegeReadThatFaults_CanDeleteIsFalse_AndStillLists(string segment)
    {
        _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege, DocumentDeletePrivilege);
        _fixture.Probe.AppOnlyPrivilegeFault = new HttpRequestException("RetrieveUserSetOfPrivilegesByNames failed");

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ExternalDocumentListResponse>())!.CanDelete.Should().BeFalse();
    }

    // #3433: the privilege's depth is judged against each row's owner, so the list-level answer can say yes where the delete
    // route's own row check (Dataverse's Delete on the ROW, delete-own step 2b) says no. For a Dataverse-decided caller each row
    // the caller created carries that row answer; every other row is false. D-58 (#3744): every caller's rows carry an answer.
    private const string DocumentSet = "sprk_documents";

    /// <summary>A Dataverse-decided systemuser whose list-level <c>canDelete</c> is true on <paramref name="segment"/>'s RecordA.</summary>
    private CallerPrincipal DataverseDecidedDeleter(string segment)
    {
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege, DocumentDeletePrivilege);
        return SystemUserReading(segment, RecordA, dataverseDecides: true);
    }

    /// <summary>Each listed row's <c>canDelete</c>: <see langword="null"/> when the row carries none.</summary>
    private static async Task<(bool? Envelope, Dictionary<Guid, bool?> Rows)> CanDeleteOfListAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        bool? Of(System.Text.Json.JsonElement e) => e.TryGetProperty("canDelete", out var v) ? v.GetBoolean() : null;
        return (Of(root), root.GetProperty("value").EnumerateArray()
            .ToDictionary(r => Guid.Parse(r.GetProperty("sprk_documentid").GetString()!), Of));
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_RowCanDelete_IsTheDeleteRoutesOwnRowAnswer_OnEachRowTheCallerCreated(string segment)
    {
        var caller = _fixture.Principal = DataverseDecidedDeleter(segment);
        var granted = _fixture.Data.Seed(KindOf(segment), RecordA, "granted.pdf", "d", "i1", caller);
        var denied = _fixture.Data.Seed(KindOf(segment), RecordA, "denied.pdf", "d", "i2", caller);
        var unanswered = _fixture.Data.Seed(KindOf(segment), RecordA, "unanswered.pdf", "d", "i3", caller);
        var notMine = _fixture.Data.Seed(KindOf(segment), RecordA, "staff.pdf", "d", "i4");
        _fixture.Probe.AnswerAppOnly(CallerUser, DocumentSet, granted, AccessRights.Read | AccessRights.Delete)
            .AnswerAppOnly(CallerUser, DocumentSet, denied, AccessRights.Read | AccessRights.Write)
            .AnswerAppOnly(CallerUser, DocumentSet, unanswered, null)
            .AnswerAppOnly(CallerUser, DocumentSet, notMine, AccessRights.Read | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue("the privilege is held: the list-level answer is unchanged");
        rows[granted].Should().BeTrue("Dataverse grants the caller Delete on this row");
        rows[denied].Should().BeFalse("the privilege's depth does not reach this row: the route would answer 403");
        rows[unanswered].Should().BeFalse("an unanswered question offers no Delete (the route would answer 503)");
        rows[notMine].Should().BeFalse("a row the caller did not create is never theirs to delete");
        _fixture.Probe.AppOnlyCalls.Where(c => c.EntitySet == DocumentSet).Select(c => c.RecordId)
            .Should().BeEquivalentTo(new[] { granted, denied, unanswered }, "only the caller's own rows are asked, once each");
        _fixture.Probe.Calls.Should().BeEmpty("never OBO on the external plane");
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_WithoutTheListLevelAnswer_EveryRowCanDeleteIsFalse_AndNoRowIsAsked(string segment)
    {
        _fixture.Probe.AnswerAppOnly(CallerUser, EntitySetOf(segment), RecordA, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo)
            .HoldsAppOnly(CallerUser, DocumentCreatePrivilege);
        var caller = _fixture.Principal = SystemUserReading(segment, RecordA, dataverseDecides: true);
        var mine = _fixture.Data.Seed(KindOf(segment), RecordA, "mine.pdf", "d", "i1", caller);
        _fixture.Probe.AnswerAppOnly(CallerUser, DocumentSet, mine, AccessRights.Read | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeFalse();
        rows[mine].Should().BeFalse("the row answer never widens the list-level answer");
        _fixture.Probe.AppOnlyCalls.Should().NotContain(c => c.EntitySet == DocumentSet);
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_AboveTheRowLimit_TheCallersRowsAreFalse_WithoutAskingAnyRow(string segment)
    {
        // D-58 (#3744): above the limit the caller's own rows cannot be answered (Dataverse's Delete on each row is not asked), so
        // they are false: the client offers Delete only on an explicit true, never on the creator stamp alone. A row they did not
        // create stays false too.
        var caller = _fixture.Principal = DataverseDecidedDeleter(segment);
        var ids = Enumerable.Range(1, Sprk.Bff.Api.Api.ExternalAccess.ExternalProjectDataEndpoints.RowDeleteAffordanceRowLimit + 1)
            .Select(n => _fixture.Data.Seed(KindOf(segment), RecordA, $"mine-{n}.pdf", "d", $"i{n}", caller))
            .ToList();
        foreach (var id in ids)
            _fixture.Probe.AnswerAppOnly(CallerUser, DocumentSet, id, AccessRights.Read | AccessRights.Delete);
        var notMine = _fixture.Data.Seed(KindOf(segment), RecordA, "staff.pdf", "d", "i-staff");

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows.Should().HaveCount(ids.Count + 1);
        ids.Select(id => rows[id]).Should().OnlyContain(v => v == false,
            "above the limit the caller's own rows are not answered, so they offer no Delete (the route decides)");
        rows[notMine].Should().BeFalse("a row the caller did not create is never theirs to delete");
        _fixture.Probe.AppOnlyCalls.Should().NotContain(c => c.EntitySet == DocumentSet, "no row is asked above the limit");
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_ARowStampedByTheSystemUsersLinkedContact_IsTheCallersOwn_AndIsAsked(string segment)
    {
        // Owner decision 2026-10-11 (b): a systemuser created a row it created as its linked contact before a licence was added
        // (sprk_createdbycontact = its linked contact). That row is the caller's own, so its row Delete is asked and answered.
        var caller = _fixture.Principal = DataverseDecidedDeleter(segment);
        var asContact = _fixture.Data.Seed(KindOf(segment), RecordA, "as-contact.pdf", "d", "i1", WorkforceContact());
        caller.ContactId.Should().Be(WorkforceContact().ContactId, "the row is stamped with the caller's linked contact");
        _fixture.Probe.AnswerAppOnly(CallerUser, DocumentSet, asContact, AccessRights.Read | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows[asContact].Should().BeTrue("the linked contact's stamp is the caller's own, and Dataverse grants Delete on the row");
        _fixture.Probe.AppOnlyCalls.Where(c => c.EntitySet == DocumentSet).Select(c => c.RecordId)
            .Should().Equal(new[] { asContact }, "the caller's own row is asked once");
    }

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task List_ForAContact_ItsOwnRowFiledOnlyHere_IsTrue_ARowItDidNotCreateIsFalse_AndDataverseIsAskedNothing(string segment)
    {
        // Must not fire (D-58, #3744): the caller's own upload, filed only under this record, is the route's yes; a contact's row
        // question asks Dataverse nothing (its rights decide). Must fire: a row someone else created is false.
        var caller = _fixture.Principal = CollaborateOn(segment, RecordA);
        var mine = _fixture.Data.Seed(KindOf(segment), RecordA, "mine.pdf", "d", "i1", caller);
        var theirs = _fixture.Data.Seed(KindOf(segment), RecordA, "staff.pdf", "d", "i2");

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows[mine].Should().BeTrue("the caller created it and holds Read on its only parent");
        rows[theirs].Should().BeFalse("a row the caller did not create is never theirs to delete");
        _fixture.Probe.AppOnlyCalls.Should().BeEmpty();
    }

    // =====================================================================
    // D-58 (#3744): each row's canDelete is the delete route's OWN row decision (DeleteOwnRowDecisionAsync): the creator stamp,
    // Read on EVERY parent the row is filed under, and the row's own Delete. A document the caller uploaded that staff also filed
    // under a record the caller cannot read is refused by DELETE /documents/{id} (403), so the list must not offer it.
    // =====================================================================

    /// <summary>A parent of another type than <paramref name="segment"/>'s, which the callers of these tests hold nothing on.</summary>
    private static ExternalDataService.DocumentParentKind OtherRootKind(string segment) =>
        segment == "matters" ? ExternalDataService.DocumentParentKind.Project : ExternalDataService.DocumentParentKind.Matter;

    [Fact]
    public async Task List_ServiceRequest_TheCallersOwnUpload_AlsoFiledUnderAMatterItCannotRead_IsFalse()
    {
        // Must fire: the requester's own upload on their own request, also filed (by staff) under a matter the requester holds
        // nothing on. The delete route refuses it (no Read on the matter), so the request's list offers no Delete on it.
        // Must not fire: the requester's other upload, filed only on the request, stays true.
        var caller = _fixture.Principal = CollaborateOn("servicerequests", RecordA);
        var alsoUnderMatter = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.ServiceRequest, RecordA, "both.pdf", "d", "i1", caller);
        _fixture.Data.AlsoFile(alsoUnderMatter, ExternalDataService.DocumentParentKind.Matter, OutsideRecord);
        var onlyHere = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.ServiceRequest, RecordA, "mine.pdf", "d", "i2", caller);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows[alsoUnderMatter].Should().BeFalse("the caller holds no Read on the matter it is also filed under: the route would answer 403");
        rows[onlyHere].Should().BeTrue("filed only on the caller's own request");
        _fixture.Data.RequesterReads.Should().Be(1, "the list's own parent is decided once per request, not again per row");
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task List_TheCallersOwnUpload_AlsoFiledUnderARecordItCannotRead_IsFalse(string segment)
    {
        // Must fire (uac-r2's case): on a project (matter, work assignment) list, the creator lacks Read on one of the row's
        // parents. Must not fire: the creator's row filed only here is true.
        var caller = _fixture.Principal = CollaborateOn(segment, RecordA);
        var alsoElsewhere = _fixture.Data.Seed(KindOf(segment), RecordA, "both.pdf", "d", "i1", caller);
        _fixture.Data.AlsoFile(alsoElsewhere, OtherRootKind(segment), OutsideRecord);
        var onlyHere = _fixture.Data.Seed(KindOf(segment), RecordA, "mine.pdf", "d", "i2", caller);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows[alsoElsewhere].Should().BeFalse("no Read on the other record the row is filed under: the route would answer 403");
        rows[onlyHere].Should().BeTrue();
    }

    [Fact]
    public async Task List_TheCallersOwnUpload_AlsoFiledUnderARecordItCanRead_IsTrue()
    {
        // Must not fire (control for the test above): Read on EVERY parent holds, so the second parent changes nothing.
        var caller = _fixture.Principal = CiamOn(matter: RecordA, workAssignment: RecordB);
        var both = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, RecordA, "both.pdf", "d", "i1", caller);
        _fixture.Data.AlsoFile(both, ExternalDataService.DocumentParentKind.WorkAssignment, RecordB);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows[both].Should().BeTrue("the caller holds Read on both records the row is filed under");
    }

    [Fact]
    public async Task List_AParentReadThatFaults_MakesOnlyThatRowFalse_AndTheListIs200()
    {
        // Must fire: a row also filed under the caller's own request, whose requester read FAILS, cannot be decided, so it is
        // false (the route would answer that read's 503). The list itself still answers, and a row that needs no such read keeps
        // its true. (Without the fault the same row is true: List_EachDistinctParent_IsDecidedOnce_ForEveryRowFiledUnderIt.)
        var caller = _fixture.Principal = MatterCollaboratorWhoRequested(OutsideRecord);
        var underRequest = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, RecordA, "both.pdf", "d", "i1", caller);
        _fixture.Data.AlsoFile(underRequest, ExternalDataService.DocumentParentKind.ServiceRequest, OutsideRecord);
        var onlyHere = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, RecordA, "mine.pdf", "d", "i2", caller);
        _fixture.Data.RequesterFaults[OutsideRecord] = new ExternalDataService.DataverseUnavailableException("requester read throttled");

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows[underRequest].Should().BeFalse("a parent whose Read could not be decided offers no Delete");
        rows[onlyHere].Should().BeTrue("the fault decides only the rows filed under that parent");
    }

    [Fact]
    public async Task List_EachDistinctParent_IsDecidedOnce_ForEveryRowFiledUnderIt()
    {
        // Must not fire, and the read cost: two of the caller's rows also filed under the caller's own request are both true; that
        // request's requester is read once for the two.
        var caller = _fixture.Principal = MatterCollaboratorWhoRequested(OutsideRecord);
        var first = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, RecordA, "one.pdf", "d", "i1", caller);
        var second = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, RecordA, "two.pdf", "d", "i2", caller);
        _fixture.Data.AlsoFile(first, ExternalDataService.DocumentParentKind.ServiceRequest, OutsideRecord);
        _fixture.Data.AlsoFile(second, ExternalDataService.DocumentParentKind.ServiceRequest, OutsideRecord);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{RecordA}/documents");
        var (_, rows) = await CanDeleteOfListAsync(response);

        rows[first].Should().BeTrue();
        rows[second].Should().BeTrue();
        _fixture.Data.RequesterReads.Should().Be(1, "one read for the one distinct request, whatever the number of rows under it");
    }

    // ---------------------------------------------------------------------
    // D-58 review F3 (item 3): the invoice parents of one list are decided together (one invoice-visibility call for the invoices the
    // principal reaches through a parent); each invoice's own parents are still read once (no batched read exists). Item 4: an
    // invoice parent on a list row, and the parent bound. A row filed under an invoice lists WITH that invoice among its invoice
    // links (as the real read maps them), so the list's page filter asks the predicate about it too: the calls below are the page
    // filter's, then (a narrower delete principal only) the narrower principal's page rules, then the per-row batch.
    // ---------------------------------------------------------------------

    private static readonly Guid InvoiceOne = Guid.Parse("c0310000-0000-4000-8000-0000000000a1");
    private static readonly Guid InvoiceTwo = Guid.Parse("c0310000-0000-4000-8000-0000000000a2");

    /// <summary>A CIAM caller collaborating on matter RecordA, and <paramref name="invoices"/> filed under RecordA (so their Read
    /// is RecordA's).</summary>
    private CallerPrincipal MatterCollaboratorWithInvoices(params Guid[] invoices)
    {
        foreach (var invoice in invoices)
            _fixture.Data.InvoiceParents[invoice] = (RecordA, null);
        return CiamOn(matter: RecordA);
    }

    [Fact]
    public async Task List_TheInvoiceParentsOfOneList_AreDecidedByOneInvoiceCall_AndEachInvoiceIsReadOnce()
    {
        // Must fire (F3): N = 4 of the caller's rows under K = 2 distinct invoices put the invoice parents to the predicate in ONE
        // call (not K, not N), after the page filter's own call. Must not fire: every row is true (each invoice is visible and its
        // parent matter readable). Same principal for the list and the delete route, so no narrower principal's page rules run.
        var caller = _fixture.Principal = MatterCollaboratorWithInvoices(InvoiceOne, InvoiceTwo);
        var rows = new[] { InvoiceOne, InvoiceOne, InvoiceTwo, InvoiceTwo }.Select((invoice, n) =>
        {
            var id = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, RecordA, $"inv-{n}.pdf", "d", $"i{n}", caller);
            _fixture.Data.AlsoFile(id, ExternalDataService.DocumentParentKind.Invoice, invoice);
            return id;
        }).ToList();

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{RecordA}/documents");
        var (envelope, listed) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows.Select(r => listed[r]).Should().OnlyContain(v => v == true);
        var calls = _fixture.InvoiceHiding.Calls;
        calls.Should().HaveCount(2, "the page filter's one call for the page, and ONE per-row call for the invoice parent set");
        calls[0].Distinct().Should().BeEquivalentTo(new[] { InvoiceOne, InvoiceTwo }, "the page filter asks about the invoices the rows link to");
        calls[1].Should().BeEquivalentTo(new[] { InvoiceOne, InvoiceTwo }, "one call, each invoice once, however many rows are under it");
        _fixture.Data.InvoiceReads.Should().Be(2, "each distinct invoice's parents are read once, whatever the rows under it");
    }
    [Fact]
    public async Task List_PastTheParentBound_TheRowUnderTheUnreadInvoiceIsFalse_AndNoMoreThanTheBoundIsRead()
    {
        // Fail closed: one more distinct remote parent than the bound; the last (in row order) is not read, so its row is false.
        var bound = Sprk.Bff.Api.Api.ExternalAccess.ExternalProjectDataEndpoints.RowDeleteAffordanceRowLimit;
        var invoices = Enumerable.Range(1, bound + 1).Select(n => Guid.Parse($"c0310000-0000-4000-8001-{n:D12}")).ToArray();
        var caller = _fixture.Principal = MatterCollaboratorWithInvoices(invoices);
        var rows = invoices.Select((invoice, n) =>
        {
            var id = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, RecordA, $"b-{n}.pdf", "d", $"i{n}", caller);
            _fixture.Data.AlsoFile(id, ExternalDataService.DocumentParentKind.Invoice, invoice);
            return id;
        }).ToList();

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{RecordA}/documents");
        var (_, listed) = await CanDeleteOfListAsync(response);

        rows.Take(bound).Select(r => listed[r]).Should().OnlyContain(v => v == true);
        listed[rows[^1]].Should().BeFalse("its invoice is past the parent bound, so it was not read");
        _fixture.Data.InvoiceReads.Should().Be(bound);
    }

    // ---------------------------------------------------------------------
    // D-58 review F1 (item 1): the delete route's principal can be NARROWER than the list's (#3154: the Workforce role lacks
    // Delete on the table, so the linked WorkforceHome contact's linked-only rights are dropped). The route then decides its
    // live-parent and invoice steps for that narrower principal, so a row the list shows only through the linked contact is
    // not the caller's to delete. Here the list's own parent is read for the narrower principal too (routeParentRead null).
    // ---------------------------------------------------------------------

    private static readonly Guid LinkedOnlyMatter = Guid.Parse("c0310000-0000-4000-8000-0000000000e1");

    /// <summary>An invoice whose core lookups name BOTH project RecordA and <see cref="LinkedOnlyMatter"/>: its Read is the union
    /// (RecordA's, by the caller's own grant), its live roots are both.</summary>
    private static readonly Guid InvoiceOnProjectAndMatter = Guid.Parse("c0310000-0000-4000-8000-0000000000e2");

    /// <summary>A licensed user on project RecordA by its OWN grant, who reaches secure matter <see cref="LinkedOnlyMatter"/> only
    /// through its linked contact. The Workforce role lacks Delete on documents, so the delete route's principal has no Read on
    /// the matter.</summary>
    private CallerPrincipal UserReachingTheMatterOnlyThroughTheLinkedContact()
    {
        _fixture.Data.RootIsSecure[(ExternalGrantRootType.Matter, LinkedOnlyMatter)] = true;
        _fixture.Data.InvoiceParents[InvoiceOnProjectAndMatter] = (LinkedOnlyMatter, RecordA);
        _fixture.Data.LiveRoots[("sprk_invoice", InvoiceOnProjectAndMatter)] = new[]
        {
            (ExternalGrantRootType.Matter, LinkedOnlyMatter), (ExternalGrantRootType.Project, RecordA),
        };
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(
            Sprk.Bff.Api.Api.ExternalAccess.WorkforceRoleCeilingGate.DocumentTable, AccessRights.Delete);
        return new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            SystemUserId = CallerUser,
            ContactId = CallerContact,
            Email = "licensed@customer.test",
            ProjectAccess = new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.Collaborate) },
            MatterAccess = new Dictionary<Guid, AccessRights> { [LinkedOnlyMatter] = Collaborate },
            LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
            {
                [(ExternalGrantRootType.Matter, LinkedOnlyMatter)] = Collaborate,
            },
            LinkedContactGrantsOpenRecords = true,
        };
    }

    [Fact]
    public async Task List_ANarrowerDeletePrincipal_ARowWhoseLiveRootItReachesOnlyThroughTheLinkedContact_IsFalse()
    {
        // Must fire: the caller's row on project RecordA is also filed under an invoice it reads through RecordA (step 2 holds),
        // whose live roots include the secure matter it reaches only through the linked contact. The list shows it; the delete
        // route's principal cannot read that live root (step 3: 403). Must not fire: the caller's row only on RecordA is true
        // (the list's own parent decided for the narrower principal, no route read handed over).
        var caller = _fixture.Principal = UserReachingTheMatterOnlyThroughTheLinkedContact();
        try
        {
            var underSecureRoot = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Project, RecordA, "both.pdf", "d", "i1", caller);
            _fixture.Data.AlsoFile(underSecureRoot, ExternalDataService.DocumentParentKind.Invoice, InvoiceOnProjectAndMatter);
            var onlyHere = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Project, RecordA, "mine.pdf", "d", "i2", caller);

            using var client = _fixture.CreateAuthenticatedClient();
            using var response = await client.GetAsync($"/api/v1/external/projects/{RecordA}/documents");
            var (envelope, rows) = await CanDeleteOfListAsync(response);

            envelope.Should().BeTrue("the caller's own grant on the project holds Delete");
            rows[underSecureRoot].Should().BeFalse("its live root is readable only through the linked contact the delete route drops");
            rows[onlyHere].Should().BeTrue("filed only on the project the caller holds by its own grant");
        }
        finally
        {
            _fixture.WorkforceCeiling.Reset();
        }
    }

    [Fact]
    public async Task List_ANarrowerDeletePrincipal_ARowAlsoFiledUnderTheLinkedOnlyMatter_IsFalse()
    {
        // Must fire (the document branch with routeParentRead null): the row's second parent is the matter the delete route's
        // principal no longer reads (step 2: 403).
        var caller = _fixture.Principal = UserReachingTheMatterOnlyThroughTheLinkedContact();
        try
        {
            var underMatter = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Project, RecordA, "both.pdf", "d", "i1", caller);
            _fixture.Data.AlsoFile(underMatter, ExternalDataService.DocumentParentKind.Matter, LinkedOnlyMatter);

            using var client = _fixture.CreateAuthenticatedClient();
            using var response = await client.GetAsync($"/api/v1/external/projects/{RecordA}/documents");
            var (_, rows) = await CanDeleteOfListAsync(response);

            rows[underMatter].Should().BeFalse("the delete route's principal holds no Read on the linked-only matter");
        }
        finally
        {
            _fixture.WorkforceCeiling.Reset();
        }
    }

    // ---------------------------------------------------------------------
    // D-58 review F3 + F1, invoice parents under a NARROWER delete principal. The list's principal reaches an open (non-secure)
    // matter only through its linked contact; the delete route drops that term (#3154), so its principal holds no Read there.
    // This is the one state in which the per-row invoice decision differs from what the list already decided for the row: the
    // page filter and the narrower principal's page rules both pass, and only the per-row reach (Read through one of the
    // invoice's parents) can refuse. (With ONE principal the page filter has already asked the same predicate about the same
    // invoice, so a row under an invoice the caller cannot see never reaches the per-row decision: the row is dropped from the
    // page first. The earlier test that put such a row through the per-row decision covered a state production never reaches.)
    // ---------------------------------------------------------------------

    private static readonly Guid LinkedOnlyOpenMatter = Guid.Parse("c0310000-0000-4000-8000-0000000000e3");
    private static readonly Guid InvoiceOnLinkedOnlyOpenMatter = Guid.Parse("c0310000-0000-4000-8000-0000000000e4");
    private static readonly Guid InvoiceOnProjectOnly = Guid.Parse("c0310000-0000-4000-8000-0000000000e5");

    /// <summary>A licensed user on project RecordA by its OWN grant, who reaches the open matter <see cref="LinkedOnlyOpenMatter"/>
    /// only through its linked contact. With <paramref name="narrowed"/> the Workforce role lacks Delete on documents, so the delete
    /// route's principal has no Read on the matter; without it the role holds Delete and both principals are the same.
    /// <see cref="InvoiceOnProjectOnly"/> is read through RecordA; <see cref="InvoiceOnLinkedOnlyOpenMatter"/> only through the matter.</summary>
    private CallerPrincipal UserReachingAnOpenMatterOnlyThroughTheLinkedContact(bool narrowed)
    {
        _fixture.Data.RootIsSecure[(ExternalGrantRootType.Matter, LinkedOnlyOpenMatter)] = false;
        _fixture.Data.InvoiceParents[InvoiceOnLinkedOnlyOpenMatter] = (LinkedOnlyOpenMatter, null);
        _fixture.Data.LiveRoots[("sprk_invoice", InvoiceOnLinkedOnlyOpenMatter)] = new[] { (ExternalGrantRootType.Matter, LinkedOnlyOpenMatter) };
        _fixture.Data.InvoiceParents[InvoiceOnProjectOnly] = (null, RecordA);
        _fixture.Data.LiveRoots[("sprk_invoice", InvoiceOnProjectOnly)] = new[] { (ExternalGrantRootType.Project, RecordA) };
        if (narrowed)
        {
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(
                Sprk.Bff.Api.Api.ExternalAccess.WorkforceRoleCeilingGate.DocumentTable, AccessRights.Delete);
        }

        return new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            SystemUserId = CallerUser,
            ContactId = CallerContact,
            Email = "licensed@customer.test",
            ProjectAccess = new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.Collaborate) },
            MatterAccess = new Dictionary<Guid, AccessRights> { [LinkedOnlyOpenMatter] = Collaborate },
            LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
            {
                [(ExternalGrantRootType.Matter, LinkedOnlyOpenMatter)] = Collaborate,
            },
            LinkedContactGrantsOpenRecords = true,
        };
    }

    private Guid OwnRowUnderInvoice(CallerPrincipal caller, string name, Guid invoice)
    {
        var id = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Project, RecordA, name, "d", $"i-{name}", caller);
        _fixture.Data.AlsoFile(id, ExternalDataService.DocumentParentKind.Invoice, invoice);
        return id;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_ARowUnderAnInvoiceReachedOnlyThroughTheLinkedContact_IsFalseForTheNarrowerDeletePrincipalOnly(bool narrowed)
    {
        // Must fire (narrowed): the page filter and the narrower principal's page rules both pass the row (the invoice is visible and
        // its live root is open), and only the per-row decision refuses it: the delete route's principal holds no Read through the
        // invoice's one parent (step 2: 403). The predicate is then asked only about the invoice that principal reaches, never the
        // other. Must not fire (control, same principal): the row is true when the role keeps Delete, so the verdict above is the
        // narrower principal's and not the row's.
        var caller = _fixture.Principal = UserReachingAnOpenMatterOnlyThroughTheLinkedContact(narrowed);
        try
        {
            var viaProject = OwnRowUnderInvoice(caller, "via-project.pdf", InvoiceOnProjectOnly);
            var viaLinkedContact = OwnRowUnderInvoice(caller, "via-contact.pdf", InvoiceOnLinkedOnlyOpenMatter);

            using var client = _fixture.CreateAuthenticatedClient();
            using var response = await client.GetAsync($"/api/v1/external/projects/{RecordA}/documents");
            var (envelope, rows) = await CanDeleteOfListAsync(response);

            envelope.Should().BeTrue("the caller's own grant on the project holds Delete");
            rows[viaProject].Should().BeTrue("the invoice is read through the project the caller holds by its own grant");
            rows[viaLinkedContact].Should().Be(!narrowed, narrowed
                ? "the delete route's principal holds no Read through the invoice's only parent, the linked-only matter"
                : "with one principal the invoice is read through the matter, so the row is offered");
            var calls = _fixture.InvoiceHiding.Calls;
            calls.Should().HaveCount(narrowed ? 3 : 2, narrowed
                ? "the page filter, the narrower principal's page rules, then the per-row batch"
                : "the page filter, then the per-row batch");
            calls[^1].Should().BeEquivalentTo(narrowed ? new[] { InvoiceOnProjectOnly } : new[] { InvoiceOnProjectOnly, InvoiceOnLinkedOnlyOpenMatter },
                "the per-row batch asks only about the invoices the delete principal reaches through a parent");
        }
        finally
        {
            _fixture.WorkforceCeiling.Reset();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_ARowUnderAnInvoiceTheNarrowerDeletePrincipalCannotSee_IsFalseForThatPrincipalOnly(bool narrowed)
    {
        // Must fire (narrowed): the invoice is visible to the list's principal (so the page lists the row) and hidden from the
        // narrower delete principal (the predicate answers per principal), so the row is false: the route would answer 403 (step 4).
        // Must not fire (control): the same invoice and row with one principal are true.
        var caller = _fixture.Principal = UserReachingAnOpenMatterOnlyThroughTheLinkedContact(narrowed);
        _fixture.InvoiceHiding = InvoiceHidingStub.HidingFor(asker =>
            asker.GetAccessibleMatterIds().Contains(LinkedOnlyOpenMatter) ? Array.Empty<Guid>() : new[] { InvoiceOnProjectOnly });
        try
        {
            var row = OwnRowUnderInvoice(caller, "seen-by-the-list.pdf", InvoiceOnProjectOnly);

            using var client = _fixture.CreateAuthenticatedClient();
            using var response = await client.GetAsync($"/api/v1/external/projects/{RecordA}/documents");
            var (_, rows) = await CanDeleteOfListAsync(response);

            rows.Should().ContainKey(row, "the list's principal sees the invoice, so the page lists the row");
            rows[row].Should().Be(!narrowed, "the delete route's principal cannot see the invoice the row is filed under");
        }
        finally
        {
            _fixture.WorkforceCeiling.Reset();
        }
    }
    /// <summary>A workforce contact (the requester kind) holding Collaborate on matter RecordA, who requested
    /// <paramref name="request"/>.</summary>
    private CallerPrincipal MatterCollaboratorWhoRequested(Guid request)
    {
        _fixture.Data.Requesters[request] = CallerContact;
        return new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = CallerContact,
            Email = "staff@customer.test",
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
            MatterAccess = new Dictionary<Guid, AccessRights> { [RecordA] = Collaborate },
        };
    }

    [Theory]
    [MemberData(nameof(RootParents))]
    public async Task Fr20_List_ADataverseDecidedCallersOwnRow_AlsoFiledUnderARecordItCannotRead_IsFalse_WithoutAskingTheRow(string segment)
    {
        // Must fire: Dataverse would grant Delete on the row, but the route refuses it first for the parent it cannot read
        // (step 2 before step 2b), so the row is false and its Delete is never asked.
        var caller = _fixture.Principal = DataverseDecidedDeleter(segment);
        var alsoElsewhere = _fixture.Data.Seed(KindOf(segment), RecordA, "both.pdf", "d", "i1", caller);
        _fixture.Data.AlsoFile(alsoElsewhere, OtherRootKind(segment), OutsideRecord);
        _fixture.Probe.AnswerAppOnly(CallerUser, DocumentSet, alsoElsewhere, AccessRights.Read | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        var (envelope, rows) = await CanDeleteOfListAsync(response);

        envelope.Should().BeTrue();
        rows[alsoElsewhere].Should().BeFalse("no Read on the other record it is filed under");
        _fixture.Probe.AppOnlyCalls.Should().NotContain(c => c.EntitySet == DocumentSet, "the parent decides before the row is asked");
    }

    // =====================================================================
    // Task 054 review: the list says whether the caller can upload (so the SPA offers Upload only to one who can)
    // =====================================================================

    [Theory]
    [InlineData("projects", ExternalAccessLevel.ViewOnly, false)]
    [InlineData("projects", ExternalAccessLevel.Collaborate, true)]
    [InlineData("projects", ExternalAccessLevel.FullAccess, true)]
    [InlineData("matters", ExternalAccessLevel.ViewOnly, false)]
    [InlineData("matters", ExternalAccessLevel.Collaborate, true)]
    [InlineData("matters", ExternalAccessLevel.FullAccess, true)]
    [InlineData("workassignments", ExternalAccessLevel.ViewOnly, false)]
    [InlineData("workassignments", ExternalAccessLevel.Collaborate, true)]
    [InlineData("workassignments", ExternalAccessLevel.FullAccess, true)]
    public async Task List_ReportsCanCreate_FromTheSameRightsTheUploadRouteChecks(
        string segment, ExternalAccessLevel level, bool expectedCanCreate)
    {
        _fixture.Principal = Principal(segment, RecordA, level);

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");

        list.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await list.Content.ReadFromJsonAsync<ExternalDocumentListResponse>();
        body!.CanCreate.Should().Be(expectedCanCreate);

        // The wire member is always written, camelCase, after the existing ones (a missing member would read as "cannot").
        var raw = await client.GetStringAsync($"/api/v1/external/{segment}/{RecordA}/documents");
        raw.Should().Contain($"\"canCreate\":{(expectedCanCreate ? "true" : "false")}");
        raw.IndexOf("\"value\"", StringComparison.Ordinal).Should().BeLessThan(raw.IndexOf("\"canCreate\"", StringComparison.Ordinal));

        // And the flag agrees with the upload route's own answer for the same caller.
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());
        upload.StatusCode.Should().Be(expectedCanCreate ? HttpStatusCode.Created : HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task List_OnAServiceRequest_ForItsRequester_ReportsCanCreate()
    {
        _fixture.Principal = CollaborateOn("servicerequests", RecordA);

        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalDocumentListResponse>(
            $"/api/v1/external/servicerequests/{RecordA}/documents");

        body!.CanCreate.Should().BeTrue("the requester always holds Read and Create on their own request");
    }

    // R4 task 002 (FR-06): the list's canCreate also carries the upload route's workforce ceiling, so a workforce contact
    // whose role cannot create documents is not offered an upload the route refuses with the ceiling's 403.
    // #2688 (R4 D-3): driven over HTTP for every parent type, not the service request only.
    [Theory]
    [InlineData("servicerequests", true)]
    [InlineData("servicerequests", false)]
    [InlineData("projects", true)]
    [InlineData("projects", false)]
    [InlineData("matters", true)]
    [InlineData("matters", false)]
    [InlineData("workassignments", true)]
    [InlineData("workassignments", false)]
    public async Task List_ForAWorkforceContact_CanCreate_FollowsTheUploadRoutesCeiling(string segment, bool roleHoldsDocumentCreate)
    {
        _fixture.WorkforceCeiling.Reset();
        _fixture.Principal = WorkforceContactCollaboratingOn(segment, RecordA);
        if (!roleHoldsDocumentCreate)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(Sprk.Bff.Api.Api.ExternalAccess.WorkforceRoleCeilingGate.DocumentTable, AccessRights.Create);

        try
        {
            using var client = _fixture.CreateAuthenticatedClient();
            using var list = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");
            using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

            list.StatusCode.Should().Be(HttpStatusCode.OK, "the list's own ceiling needs Read only");
            (await list.Content.ReadFromJsonAsync<ExternalDocumentListResponse>())!.CanCreate.Should().Be(roleHoldsDocumentCreate);
            upload.StatusCode.Should().Be(roleHoldsDocumentCreate ? HttpStatusCode.Created : HttpStatusCode.Forbidden,
                "canCreate agrees with the upload route for the same caller");
        }
        finally
        {
            _fixture.WorkforceCeiling.Reset();
        }
    }

    // R4 D-27 (#2962): the list's canDelete carries the document delete route's workforce ceiling (Delete on sprk_document),
    // so a workforce contact whose role can create but not delete a document is offered Upload and no Delete. The route
    // itself refuses that caller (the ceiling filter, before the handler), whatever the list said.
    [Theory]
    [InlineData("servicerequests", true)]
    [InlineData("servicerequests", false)]
    [InlineData("projects", true)]
    [InlineData("projects", false)]
    [InlineData("matters", true)]
    [InlineData("matters", false)]
    [InlineData("workassignments", true)]
    [InlineData("workassignments", false)]
    public async Task List_ForAWorkforceContact_CanDelete_FollowsTheDeleteRoutesCeiling(string segment, bool roleHoldsDocumentDelete)
    {
        _fixture.WorkforceCeiling.Reset();
        _fixture.Principal = WorkforceContactCollaboratingOn(segment, RecordA);
        var document = _fixture.Data.Seed(KindOf(segment), RecordA, "own.pdf", "b!c", "item-own");
        if (!roleHoldsDocumentDelete)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(Sprk.Bff.Api.Api.ExternalAccess.WorkforceRoleCeilingGate.DocumentTable, AccessRights.Delete);

        try
        {
            using var client = _fixture.CreateAuthenticatedClient();
            using var list = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents");

            list.StatusCode.Should().Be(HttpStatusCode.OK, "the list's own ceiling needs Read only");
            var body = (await list.Content.ReadFromJsonAsync<ExternalDocumentListResponse>())!;
            body.CanCreate.Should().BeTrue("the role keeps Create: only Delete is taken away");
            body.CanDelete.Should().Be(roleHoldsDocumentDelete);

            if (!roleHoldsDocumentDelete)
            {
                // canDelete is a hint only: the delete route refuses the same caller on its own, before the handler.
                using var delete = await client.DeleteAsync($"/api/v1/external/documents/{document}");
                await CeilingRouteTestData.ShouldBeCeilingDenial(
                    delete, Sprk.Bff.Api.Api.ExternalAccess.WorkforceRoleCeilingGate.DenyBaselinePrivilegeMissing);
            }
        }
        finally
        {
            _fixture.WorkforceCeiling.Reset();
        }
    }

    // A caller the ceiling does not apply to (a CIAM partner) is admitted by the delete route on Read of the parent plus the
    // creator stamp (ExternalDeleteOwnTests.Creator_WithViewOnly_StillDeletes_ReadOnTheParentIsTheRule), so the list says
    // canDelete at every level; the SPA still offers Delete only with its write verdict and only on the caller's own rows.
    [Theory]
    [InlineData("projects", ExternalAccessLevel.ViewOnly)]
    [InlineData("projects", ExternalAccessLevel.Collaborate)]
    [InlineData("projects", ExternalAccessLevel.FullAccess)]
    [InlineData("matters", ExternalAccessLevel.Collaborate)]
    [InlineData("matters", ExternalAccessLevel.FullAccess)]
    [InlineData("workassignments", ExternalAccessLevel.Collaborate)]
    [InlineData("workassignments", ExternalAccessLevel.FullAccess)]
    public async Task List_ForACiamCaller_ReportsCanDelete_FromTheDeleteRoutesListLevelRule(string segment, ExternalAccessLevel level)
    {
        _fixture.Principal = Principal(segment, RecordA, level);

        using var client = _fixture.CreateAuthenticatedClient();
        var raw = await client.GetStringAsync($"/api/v1/external/{segment}/{RecordA}/documents");

        // Always written, camelCase, after canCreate (a missing member reads as "cannot" to the SPA).
        raw.Should().Contain("\"canDelete\":true");
        raw.IndexOf("\"canCreate\"", StringComparison.Ordinal).Should().BeLessThan(raw.IndexOf("\"canDelete\"", StringComparison.Ordinal));
    }

    /// <summary>A workforce contact (no Dataverse licence) holding Collaborate on a project, or the requester of a service request.</summary>
    private CallerPrincipal WorkforceContactCollaboratingOn(string segment, Guid record)
    {
        if (segment == "servicerequests")
            return CollaborateOn(segment, record);

        // #2688: the grant is held on the ROUTE's type (a project, matter or work assignment), as Principal builds it; only the
        // plane and the identity are the workforce contact's.
        var contact = WorkforceContact();
        var holds = Principal(segment, record, ExternalAccessLevel.Collaborate);
        return new CallerPrincipal
        {
            Plane = contact.Plane,
            ContactId = contact.ContactId,
            Email = contact.Email,
            ProjectAccess = holds.ProjectAccess,
            MatterAccess = holds.MatterAccess,
            WorkAssignmentAccess = holds.WorkAssignmentAccess,
        };
    }

    // =====================================================================
    // AC 3: a record outside the caller's set is 403 on list, download, versions and upload
    // =====================================================================

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task RecordOutsideTheCallersSet_Is403_OnEveryDocumentRoute_AndTouchesNoDocumentOrSpe(string segment)
    {
        _fixture.Principal = CollaborateOn(segment, RecordA);
        var documentOnOutside = _fixture.Data.Seed(KindOf(segment), OutsideRecord, "outside.pdf", "b!c", "item-outside");
        _fixture.Data.DocumentReads.Clear();

        using var client = _fixture.CreateAuthenticatedClient();
        var basePath = $"/api/v1/external/{segment}/{OutsideRecord}/documents";

        (await client.GetAsync(basePath)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync($"{basePath}/{documentOnOutside}/content")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync($"{basePath}/{documentOnOutside}/versions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsync(basePath, FileForm())).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        _fixture.Data.DocumentReads.Should().BeEmpty("the parent gate runs before any document read");
        _fixture.Downloads.Should().BeEmpty();
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.Documents.Should().ContainSingle("nothing was created");
    }

    // =====================================================================
    // The portal gives an archived email without its blind-copy line
    // =====================================================================

    private const string StoredMail =
        "From: a@example.com\r\nTo: to@example.com\r\nCc: cc@example.com\r\nBCC: hidden@example.com,\r\n\thidden2@example.com\r\n"
        + "Subject: s\r\n\r\nBcc: stays in the body\r\n";

    private const string GivenMail =
        "From: a@example.com\r\nTo: to@example.com\r\nCc: cc@example.com\r\nSubject: s\r\n\r\nBcc: stays in the body\r\n";

    private Guid SeedMail(string segment, string name, string content, bool archive)
    {
        _fixture.Principal = CollaborateOn(segment, RecordA);
        var item = $"item-{Guid.NewGuid():N}";
        _fixture.StoreItem("b!c", item, System.Text.Encoding.Latin1.GetBytes(content));
        var id = _fixture.Data.Seed(KindOf(segment), RecordA, name, "b!c", item);
        if (archive)
            _fixture.Data.EmailArchives[id] = true;
        return id;
    }

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task AnArchivedEmail_IsGivenWithoutItsBlindCopyLine_AndWithoutALength(string segment)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        foreach (var (name, archive) in new[] { ("Archived: s", true), ("s_20260101.EML", false) })
        {
            var id = SeedMail(segment, name, StoredMail, archive);
            using var response = await client.GetAsync(
                $"/api/v1/external/{segment}/{RecordA}/documents/{id}/content", HttpCompletionOption.ResponseHeadersRead);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Content.Headers.Contains("Content-Length").Should().BeFalse("no size of the stored file goes out");
            response.Headers.ETag.Should().BeNull();
            response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
            (await response.Content.ReadAsStringAsync()).Should().Be(GivenMail);
        }
    }

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task AnEmailWhoseHeaderCannotBeRead_IsNotGiven_AndAnotherFileIsUnchanged(string segment)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        var unreadable = SeedMail(segment, "s.eml", "To: to@example.com\r\nno field\r\nBcc: hidden@example.com\r\n\r\nbody", archive: true);
        using var refused = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents/{unreadable}/content");
        refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Document content is not available.").And.NotContain("hidden");

        var other = SeedMail(segment, "notes.txt", StoredMail, archive: false);
        (await client.GetStringAsync($"/api/v1/external/{segment}/{RecordA}/documents/{other}/content")).Should().Be(StoredMail);
    }

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task AnEmailsVersions_AreListedWithoutASize_AndAnotherFilesWithIt(string segment)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        foreach (var (name, archive, size) in new (string, bool, long?)[] { ("Archived: s", true, null), ("s.EML", false, null), ("notes.txt", false, 1234L) })
        {
            var id = SeedMail(segment, name, StoredMail, archive);
            var listed = await client.GetFromJsonAsync<ExternalDocumentVersionsResponse>($"/api/v1/external/{segment}/{RecordA}/documents/{id}/versions");

            var version = listed!.Versions.Should().ContainSingle().Subject;
            version.FileSizeBytes.Should().Be(size, name);
            version.VersionId.Should().Be("1.0");
            version.VersionLabel.Should().Be("1.0");
            version.CreatedAt.Should().Be(DateTimeOffset.UnixEpoch.ToString("o"));
        }
    }

    [Theory]
    [InlineData("Archived: s", "email-1.pdf", true, true)]
    [InlineData("brief", "brief.eml", false, true)] // the stored file's name
    [InlineData("brief.eml", null, null, true)] // the display name
    [InlineData("brief.pdf", "brief.pdf", false, false)]
    [InlineData("brief.pdf", "brief.pdf", null, false)]
    public async Task DocumentParentRead_KnowsAnEmailFile_ByItsFlagOrEitherName(string name, string? fileName, bool? archive, bool expected)
    {
        var row = new Dictionary<string, object?>
        {
            ["sprk_documentname"] = name,
            ["sprk_filename"] = fileName,
            ["sprk_isemailarchive"] = archive,
        };
        (await NewService(new DataverseRowHandler(row)).GetDocumentParentAndNameAsync(ExternalDataService.DocumentParentKind.Matter, Guid.NewGuid()))
            .IsEmailFile.Should().Be(expected);

        // A flag the answer does not carry is not a "no".
        row.Remove("sprk_isemailarchive");
        (await NewService(new DataverseRowHandler(row)).GetDocumentParentAndNameAsync(ExternalDataService.DocumentParentKind.Matter, Guid.NewGuid()))
            .IsEmailFile.Should().BeTrue();
    }

    // =====================================================================
    // AC 4: a document of another record is not downloadable through this route
    // =====================================================================

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task DocumentOfAnotherRecord_IsNotDownloadable_ThroughThisRecordsRoute(string segment)
    {
        // The caller can read BOTH records; the document belongs to B and is asked for through A.
        _fixture.Principal = CollaborateOn(segment, RecordA, RecordB);
        var documentOnB = _fixture.Data.Seed(KindOf(segment), RecordB, "b.pdf", "b!c", "item-b");

        using var client = _fixture.CreateAuthenticatedClient();
        var content = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents/{documentOnB}/content");
        var versions = await client.GetAsync($"/api/v1/external/{segment}/{RecordA}/documents/{documentOnB}/versions");

        content.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        versions.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Downloads.Should().BeEmpty("scoping is decided before any SPE read");

        // Positive control: through its own record it streams.
        (await client.GetAsync($"/api/v1/external/{segment}/{RecordB}/documents/{documentOnB}/content"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DocumentLinkedToAMatter_IsNotDownloadable_ThroughAProjectRouteWithAnotherLookup()
    {
        // The caller holds Read on project A; the document is linked to MATTER A (same id), not to project A. The
        // scoping read asks the PROJECT lookup, which is empty, so the project route refuses it.
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = CallerContact,
            Email = "external.user@example.test",
            ProjectAccess = new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.Collaborate) },
            MatterAccess = new Dictionary<Guid, AccessRights> { [RecordA] = Collaborate },
        };
        var matterDocument = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, RecordA, "m.pdf", "b!c", "item-m");

        using var client = _fixture.CreateAuthenticatedClient();
        var response = await client.GetAsync($"/api/v1/external/projects/{RecordA}/documents/{matterDocument}/content");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Downloads.Should().BeEmpty();
    }

    // =====================================================================
    // AC 5: a service request — the requester only
    // =====================================================================

    [Fact]
    public async Task ServiceRequest_OfAnotherRequester_Is403_OnListAndUpload()
    {
        _fixture.Principal = WorkforceContact();
        _fixture.Data.Requesters[RecordA] = OtherContact;

        using var client = _fixture.CreateAuthenticatedClient();
        var list = await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents");
        var upload = await client.PostAsync($"/api/v1/external/servicerequests/{RecordA}/documents", FileForm());

        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        upload.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Data.DocumentReads.Should().BeEmpty();
        _fixture.Uploads.Should().BeEmpty();
    }

    [Fact]
    public async Task ServiceRequest_ACiamPartnerRequester_WithThePartnerSwitchOff_Is403()
    {
        // FR-06: partners use service requests only when ExternalAccess:PartnerServiceRequestsEnabled is on (default
        // off). The rights come from the Service Requests module's own accessible set, so its switch applies here too.
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = CallerContact,
            Email = "partner@example.test",
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
        };
        _fixture.Data.Requesters[RecordA] = CallerContact;

        using var client = _fixture.CreateAuthenticatedClient();
        var list = await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents");
        var upload = await client.PostAsync($"/api/v1/external/servicerequests/{RecordA}/documents", FileForm());

        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        upload.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.RequesterReads.Should().Be(0,
            "the module grants this caller nothing, so the denial is decided before any Dataverse read");
    }

    [Fact]
    public async Task ServiceRequest_ARequesterRead_ThatFails_Is503_NotA403_AndTouchesNothing()
    {
        // A throttle or outage on the requester read is "could not tell", not "no access": 503 on every route, with
        // no SPE call, no document read and no write.
        _fixture.Principal = WorkforceContact();
        _fixture.Data.Requesters[RecordA] = CallerContact;
        _fixture.Data.RequesterFault = new ExternalDataService.DataverseUnavailableException("Dataverse answered 429.");
        var document = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.ServiceRequest, RecordA, "sr.pdf", "b!c", "item-sr");
        _fixture.Data.DocumentReads.Clear();

        using var client = _fixture.CreateAuthenticatedClient();
        var basePath = $"/api/v1/external/servicerequests/{RecordA}/documents";
        var responses = new[]
        {
            await client.GetAsync(basePath),
            await client.GetAsync($"{basePath}/{document}/content"),
            await client.GetAsync($"{basePath}/{document}/versions"),
            await client.PostAsync(basePath, FileForm()),
        };

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.ServiceUnavailable);
        (await responses[0].Content.ReadAsStringAsync()).Should().Contain("sdap.access.service_request_unreadable");
        _fixture.Data.DocumentReads.Should().BeEmpty();
        _fixture.Downloads.Should().BeEmpty();
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.Documents.Should().ContainSingle("nothing was written");

        // The same request reads normally once Dataverse answers again.
        _fixture.Data.RequesterFault = null;
        (await client.GetAsync(basePath)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ServiceRequest_ThatDoesNotExist_DeniesExactlyLikeAnotherRequestersOne()
    {
        // No existence oracle: a missing request and someone else's request give the same status and body.
        _fixture.Principal = WorkforceContact();
        _fixture.Data.Requesters[RecordA] = OtherContact;

        using var client = _fixture.CreateAuthenticatedClient();
        var missing = await client.GetAsync($"/api/v1/external/servicerequests/{OutsideRecord}/documents");
        var others = await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents");

        missing.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        others.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await missing.Content.ReadAsStringAsync()).Should().Be(await others.Content.ReadAsStringAsync());
    }

    // =====================================================================
    // ebilling-r1 task 130-0 F3b: a service request follows the child rule on the workforce routes. The invoice rule is applied AFTER
    // the requester gate (so it is no existence oracle): a request linked to an invoice the caller may not see is refused like an absent
    // one, and a decision that could not be made is the invoice-unreadable 503.
    // =====================================================================

    private static readonly Guid RequestInvoice = Guid.Parse("a0310000-0000-4000-8000-0000000000c1");

    private static async Task<HttpResponseMessage> ServiceRequestRouteAsync(HttpClient client, string route, Guid request, Guid document) => route switch
    {
        "list" => await client.GetAsync($"/api/v1/external/servicerequests/{request}/documents"),
        "content" => await client.GetAsync($"/api/v1/external/servicerequests/{request}/documents/{document}/content"),
        "versions" => await client.GetAsync($"/api/v1/external/servicerequests/{request}/documents/{document}/versions"),
        _ => await client.PostAsync($"/api/v1/external/servicerequests/{request}/documents", FileForm()),
    };

    private Guid SeedLinkedServiceRequest()
    {
        _fixture.Principal = WorkforceContact();
        _fixture.Data.Requesters[RecordA] = CallerContact;
        _fixture.Data.ServiceRequestInvoices[RecordA] = new[] { RequestInvoice };
        var document = _fixture.Data.Seed(ExternalDataService.DocumentParentKind.ServiceRequest, RecordA, "sr.pdf", "b!c", "item-sr");
        _fixture.Data.DocumentReads.Clear();
        return document;
    }

    [Theory(DisplayName = "130-0 F3b service request (must fire): a request linked to another firm's invoice is refused exactly like one that does not exist, on every route, before any document is read")]
    [InlineData("list")]
    [InlineData("content")]
    [InlineData("versions")]
    [InlineData("upload")]
    public async Task ServiceRequest_LinkedToAnotherFirmsInvoice_IsTheUniformRefusal(string route)
    {
        var document = SeedLinkedServiceRequest();
        _fixture.InvoiceHiding = InvoiceHidingStub.Hiding(RequestInvoice);

        using var client = _fixture.CreateAuthenticatedClient();
        using var hidden = await ServiceRequestRouteAsync(client, route, RecordA, document);
        using var missing = await ServiceRequestRouteAsync(client, route, OutsideRecord, document);

        hidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await hidden.Content.ReadAsStringAsync()).Should().Be(await missing.Content.ReadAsStringAsync(),
            "a request of another firm's invoice and one that does not exist are indistinguishable");
        _fixture.Data.DocumentReads.Should().BeEmpty();
        _fixture.Downloads.Should().BeEmpty();
        _fixture.Uploads.Should().BeEmpty();
        _fixture.InvoiceHiding.Calls.Should().ContainSingle().Which.Should().Equal(RequestInvoice);
    }

    [Theory(DisplayName = "130-0 F3b service request (must not fire): a request linked to an invoice the caller may see is served on every route")]
    [InlineData("list")]
    [InlineData("content")]
    [InlineData("versions")]
    [InlineData("upload")]
    public async Task ServiceRequest_LinkedToAVisibleInvoice_IsServed(string route)
    {
        var document = SeedLinkedServiceRequest();
        _fixture.InvoiceHiding = InvoiceHidingStub.NoneHidden();

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await ServiceRequestRouteAsync(client, route, RecordA, document);

        // The in-memory store has no file versions (a 404 on that route); what matters is that the invoice rule let the caller through.
        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden).And.NotBe(HttpStatusCode.ServiceUnavailable);
        if (route != "versions")
            response.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        _fixture.InvoiceHiding.Calls.Should().ContainSingle().Which.Should().Equal(RequestInvoice);
    }

    [Theory(DisplayName = "130-0 F3b service request (fault, must fire): a decision that could not be made is the invoice-unreadable 503 on every route, never the refusal")]
    [InlineData("list")]
    [InlineData("content")]
    [InlineData("versions")]
    [InlineData("upload")]
    public async Task ServiceRequest_WhenTheInvoiceDecisionFaults_IsThe503(string route)
    {
        var document = SeedLinkedServiceRequest();
        _fixture.InvoiceHiding = InvoiceHidingStub.Faulting();

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await ServiceRequestRouteAsync(client, route, RecordA, document);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, body);
        body.Should().Contain(Sprk.Bff.Api.Api.ExternalAccess.ExternalProjectDataEndpoints.InvoiceUnreadableReasonCode);
        _fixture.Data.DocumentReads.Should().BeEmpty();
        _fixture.Downloads.Should().BeEmpty();
        _fixture.Uploads.Should().BeEmpty();
    }

    [Theory(DisplayName = "F3b fix round 1 service request parity, REST plane: a request linked to another firm's invoice is the uniform refusal (as one that does not exist); one linked to the caller's own firm's invoice, or to none, is served (the assistant plane: DataverseReadQueryHandlerTests / DataverseSearchDataHandlerTests ...ServiceRequestParity)")]
    [MemberData(nameof(ServiceRequestParityCase.Kinds), MemberType = typeof(ServiceRequestParityCase))]
    public async Task ServiceRequestParity_RestPlane(string kind)
    {
        var document = SeedLinkedServiceRequest();
        var world = new Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld();
        if (ServiceRequestParityCase.InvoiceFor(world, kind) is { } invoice)
            _fixture.Data.ServiceRequestInvoices[RecordA] = new[] { invoice };
        else
            _fixture.Data.ServiceRequestInvoices.TryRemove(RecordA, out _);
        _fixture.InvoiceHiding = InvoiceHidingStub.Real(world);

        using var client = _fixture.CreateAuthenticatedClient();
        foreach (var route in new[] { "list", "content" })
        {
            using var response = await ServiceRequestRouteAsync(client, route, RecordA, document);
            if (ServiceRequestParityCase.Hidden(kind))
            {
                using var missing = await ServiceRequestRouteAsync(client, route, OutsideRecord, document);
                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, route);
                (await response.Content.ReadAsStringAsync()).Should().Be(await missing.Content.ReadAsStringAsync(), route);
            }
            else
            {
                response.StatusCode.Should().Be(HttpStatusCode.OK, $"{route}: {await response.Content.ReadAsStringAsync()}");
            }
        }

        if (ServiceRequestParityCase.Hidden(kind))
            _fixture.Downloads.Should().BeEmpty();
    }

    [Fact(DisplayName = "130-0 F3b service request (must not fire): a request with no invoice link asks no invoice decision and is served")]
    public async Task ServiceRequest_WithNoInvoiceLink_AsksNothing()
    {
        _fixture.Principal = WorkforceContact();
        _fixture.Data.Requesters[RecordA] = CallerContact;
        _fixture.InvoiceHiding = InvoiceHidingStub.Faulting();

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _fixture.InvoiceHiding.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "130-0 F3b service request (order, must fire): another requester's linked request is the uniform refusal and its invoice links are never read")]
    public async Task ServiceRequest_OfAnotherRequester_ReadsNoInvoiceLinks()
    {
        SeedLinkedServiceRequest();
        _fixture.Data.Requesters[RecordA] = OtherContact;
        _fixture.InvoiceHiding = InvoiceHidingStub.Hiding(RequestInvoice);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Data.ServiceRequestInvoiceReads.Should().Be(0, "the requester gate decides first, so the rule is no existence oracle");
        _fixture.InvoiceHiding.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "130-0 F3b service request (fault, must fire): an invoice link read that fails is the 503, never a refusal; it reads normally once Dataverse answers again")]
    public async Task ServiceRequest_WhenTheInvoiceLinkReadFails_IsThe503()
    {
        SeedLinkedServiceRequest();
        _fixture.InvoiceHiding = InvoiceHidingStub.NoneHidden();
        _fixture.Data.ServiceRequestInvoiceFault = new ExternalDataService.DataverseUnavailableException("Dataverse answered 429.");

        using var client = _fixture.CreateAuthenticatedClient();
        var basePath = $"/api/v1/external/servicerequests/{RecordA}/documents";
        using (var response = await client.GetAsync(basePath))
            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, await response.Content.ReadAsStringAsync());

        _fixture.Data.ServiceRequestInvoiceFault = null;
        using (var response = await client.GetAsync(basePath))
            response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(DisplayName = "130-0 F3b service request firms (must fire): unknown firms are the 503, a caller in no firm is the uniform refusal")]
    [InlineData("unknown", 503)]
    [InlineData("nofirm", 403)]
    public async Task ServiceRequest_TheFirmRulings(string state, int expected)
    {
        SeedLinkedServiceRequest();
        var world = new Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld();
        if (state == "unknown")
            world.CallerFirmsFault = new TimeoutException("The caller-firm read failed (test).");
        else
            world.CallerFirmsAnswer = Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerFirms.From(Array.Empty<Guid>(), unreadable: false);
        _fixture.InvoiceHiding = InvoiceHidingStub.Real(world);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents");

        ((int)response.StatusCode).Should().Be(expected, await response.Content.ReadAsStringAsync());
    }

    [Fact(DisplayName = "130-0 F3b pin: the service request invoice link read selects the registry link column; a missing column or row reads as unreadable (never 'no link')")]
    public async Task ServiceRequestInvoiceLinkRead_IsPinned_AndAbsentIsUnreadable()
    {
        var link = Guid.NewGuid();
        var linked = new DataverseRowHandler(new Dictionary<string, object?> { ["_sprk_regardinginvoice_value"] = link.ToString() });
        var explicitNull = new DataverseRowHandler(new Dictionary<string, object?> { ["_sprk_regardinginvoice_value"] = null });
        var absent = new DataverseRowHandler(new Dictionary<string, object?> { ["sprk_other"] = "x" });
        var missing = new DataverseRowHandler(row: null);

        (await NewService(linked).GetServiceRequestInvoiceLinksAsync(RecordA)).Should().Equal(link);
        linked.Urls.Should().ContainSingle().Which.Should().EndWith($"/sprk_servicerequests({RecordA})?$select=_sprk_regardinginvoice_value");
        (await NewService(explicitNull).GetServiceRequestInvoiceLinksAsync(RecordA)).Should().BeEmpty("an explicit null is not filed");
        (await NewService(absent).GetServiceRequestInvoiceLinksAsync(RecordA)).Should().Equal(ExternalDocumentNarrowing.UnreadableLink);
        (await NewService(missing).GetServiceRequestInvoiceLinksAsync(RecordA)).Should().Equal(ExternalDocumentNarrowing.UnreadableLink);
        await ((Func<Task>)(() => NewService(new StatusHandler(HttpStatusCode.ServiceUnavailable)).GetServiceRequestInvoiceLinksAsync(RecordA)))
            .Should().ThrowAsync<ExternalDataService.DataverseUnavailableException>();
    }

    // =====================================================================
    // Owner decision 2026-10-11 (1): invoice documents INHERITED the access held on the invoice's parents (option A). The invoice
    // document routes retired with ebilling-r1 task 093 (a firm reads an invoice's files through GET /invoices/{id}/files, covered by
    // ExternalInvoiceFileRoutesTests); what stays here is the invoice rule applied to OTHER records' documents.
    // =====================================================================

    private static readonly Guid MatterM = Guid.Parse("c0310000-0000-4000-8000-00000000000d");

    [Fact(DisplayName = "130-0 fix2 K1 (fail closed by type): a list row whose invoice links were never set is hidden, and the list says truncated")]
    public async Task Task130_0_ARowWhoseLinksWereNeverSet_IsHidden()
    {
        _fixture.Data.InvoiceParents[RecordA] = (MatterM, null);
        NonSecure("sprk_matter", MatterM);
        _fixture.Principal = CiamOn(matter: MatterM);
        _fixture.Data.Seed(ExternalDataService.DocumentParentKind.Matter, MatterM, "a.pdf", "b!c", "item-a");

        using var client = _fixture.CreateAuthenticatedClient();
        var listed = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/matters/{MatterM}/documents");
        _fixture.Data.ListWithUnsetLinks = true;
        var unset = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/matters/{MatterM}/documents");

        listed!.Value.Should().ContainSingle("must not fire: links set (none) list the row");
        unset!.Value.Should().BeEmpty("links that were never set read as an invoice that cannot be decided");
    }

    private static CallerPrincipal CiamOn(Guid? matter = null, Guid? workAssignment = null) => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = CallerContact,
        Email = "external.user@example.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = matter is { } m ? new Dictionary<Guid, AccessRights> { [m] = Collaborate } : new Dictionary<Guid, AccessRights>(),
        WorkAssignmentAccess = workAssignment is { } w
            ? new Dictionary<Guid, AccessRights> { [w] = Collaborate }
            : new Dictionary<Guid, AccessRights>(),
    };

    // =====================================================================
    // Owner decision 2026-10-11 (2): a document of a secure record — or of a record whose chain reaches one — goes into
    // that secure record's OWN container; every other document into the owning business unit's one container
    // =====================================================================

    private const string SecureMatterContainer = "b!secure-matter-own-container";

    private void SecureMatter(Guid matter) =>
        _fixture.Rows[("sprk_matter", matter)] = new Entity("sprk_matter", matter)
        {
            ["sprk_issecure"] = true,
            ["sprk_containerid"] = SecureMatterContainer,
            ["owningbusinessunit"] = new EntityReference("businessunit", Fixture.OwningBusinessUnitId),
        };

    private void NonSecure(string entity, Guid id) =>
        _fixture.Rows[(entity, id)] = new Entity(entity, id)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", Fixture.OwningBusinessUnitId),
        };

    private void ServiceRequestRegarding(Guid request, string column, string target, Guid targetId) =>
        _fixture.Rows[("sprk_servicerequest", request)] = new Entity("sprk_servicerequest", request)
        {
            ["owningbusinessunit"] = new EntityReference("businessunit", Fixture.OwningBusinessUnitId),
            [column] = new EntityReference(target, targetId),
        };

    [Fact]
    public async Task ServiceRequest_RegardingASecureMatter_StoresInTheMattersContainer_AndDownloadAndDeleteResolveTheSameContainer()
    {
        SecureMatter(MatterM);
        ServiceRequestRegarding(RecordA, "sprk_regardingmatter", "sprk_matter", MatterM);
        _fixture.Principal = CollaborateOn("servicerequests", RecordA);
        var bytes = "secure intake"u8.ToArray();

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/servicerequests/{RecordA}/documents", FileForm(bytes));

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        _fixture.Uploads.Should().ContainSingle().Which.Container.Should().Be(SecureMatterContainer,
            "a service request regarding a secure matter stores its documents in the matter's own container, never the "
            + "business unit's shared one");
        var documentId = Guid.Parse((await upload.Content.ReadFromJsonAsync<ExternalDocumentDto>())!.SprkDocumentid!);

        // Download, through the route, with the REAL pointer check (what DocumentStorageResolver runs) — the container
        // derived for the document is the one the upload chose, so its own file is served.
        _fixture.VerifyPointers = true;
        using var download = await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents/{documentId}/content");
        download.StatusCode.Should().Be(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(bytes);

        // Delete: DocumentCheckoutService's verified-file-first delete runs the SAME check before touching the file. It
        // accepts the secure container and refuses the business unit's.
        var resolver = _fixture.Services.GetRequiredService<RecordContainerResolver>();
        var (_, itemId) = _fixture.Data.PointersOf(documentId);
        var derived = await resolver.DeriveDocumentContainersAsync(documentId);
        derived.Decided.Should().BeTrue(derived.Reason);
        derived.IsSecure.Should().BeTrue();
        derived.AllowedContainers.Should().Equal(SecureMatterContainer);

        await resolver.Invoking(r => r.EnsureDocumentPointerContainerAsync(documentId, SecureMatterContainer, itemId))
            .Should().NotThrowAsync();
        (await resolver.Invoking(r => r.EnsureDocumentPointerContainerAsync(documentId, Fixture.BusinessUnitContainer, itemId))
                .Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>())
            .Which.Code.Should().Be(RecordContainerResolver.DocumentStorageUnverifiedCode);
    }

    [Fact]
    public async Task ServiceRequest_WhoseRowCannotBeReadByTheContainerResolver_Is503_AndStoresAndWritesNothing()
    {
        // Review K4: the service request is a CORE record, so a throttled read of its own row (its regarding chain) used to
        // reach the route as a raw fault; UploadDocumentForParent catches only SdapProblemException. Same typed 503 as
        // every other route, with no exception text.
        _fixture.Principal = CollaborateOn("servicerequests", RecordA);
        _fixture.RowFaults[("sprk_servicerequest", RecordA)] = new TimeoutException("Dataverse timed out (secret-detail)");

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/servicerequests/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await upload.Content.ReadAsStringAsync();
        body.Should().Contain(RecordContainerResolver.AncestorUnresolvedCode);
        body.Should().NotContain("secret-detail").And.NotContain("timed out");
        _fixture.Uploads.Should().BeEmpty();
        _fixture.Data.Documents.Should().BeEmpty("nothing was written");
    }

    [Fact]
    public async Task ServiceRequest_RegardingANonSecureMatter_StoresInTheBusinessUnitsContainer()
    {
        NonSecure("sprk_matter", MatterM);
        ServiceRequestRegarding(RecordA, "sprk_regardingmatter", "sprk_matter", MatterM);
        _fixture.Principal = CollaborateOn("servicerequests", RecordA);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/servicerequests/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created);
        _fixture.Uploads.Should().ContainSingle().Which.Container.Should().Be(Fixture.BusinessUnitContainer);

        var documentId = Guid.Parse((await upload.Content.ReadFromJsonAsync<ExternalDocumentDto>())!.SprkDocumentid!);
        _fixture.VerifyPointers = true;
        (await client.GetAsync($"/api/v1/external/servicerequests/{RecordA}/documents/{documentId}/content"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ServiceRequest_RegardingAnInvoiceUnderASecureMatter_StoresInTheMattersContainer()
    {
        // The chain: request -> invoice -> secure matter. The invoice is read live and walked with its own links.
        var invoice = Guid.Parse("c0310000-0000-4000-8000-0000000000aa");
        SecureMatter(MatterM);
        _fixture.Data.InvoiceParents[invoice] = (MatterM, null);
        ServiceRequestRegarding(RecordA, "sprk_regardinginvoice", "sprk_invoice", invoice);
        _fixture.Principal = CollaborateOn("servicerequests", RecordA);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/servicerequests/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        _fixture.Uploads.Should().ContainSingle().Which.Container.Should().Be(SecureMatterContainer);
    }

    [Fact]
    public async Task NonSecureParents_OfEveryType_ShareTheBusinessUnitsOneContainer_ThereIsNoContainerPerType()
    {
        // One container per customer business unit; none per record type. A non-secure project, matter, work assignment and
        // service request all store into the business unit's container.
        NonSecure("sprk_project", RecordA);
        NonSecure("sprk_matter", RecordA);
        NonSecure("sprk_workassignment", RecordA);
        _fixture.Data.Requesters[RecordA] = CallerContact;
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = CallerContact,
            Email = "staff@customer.test",
            ProjectAccess = new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.Collaborate) },
            MatterAccess = new Dictionary<Guid, AccessRights> { [RecordA] = Collaborate, [ParentMatterOf(RecordA)] = Collaborate },
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights> { [RecordA] = Collaborate },
        };

        using var client = _fixture.CreateAuthenticatedClient();
        foreach (var segment in new[] { "projects", "matters", "workassignments", "servicerequests" })
        {
            using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());
            upload.StatusCode.Should().Be(HttpStatusCode.Created, $"{segment}: {await upload.Content.ReadAsStringAsync()}");
        }

        _fixture.Uploads.Select(u => u.Container).Should().HaveCount(4).And.OnlyContain(c => c == Fixture.BusinessUnitContainer);
    }

    // =====================================================================
    // Task 063 (owner decision 2026-10-13): an external upload is queued for app-only indexing AND the document profile
    // =====================================================================

    [Theory]
    [MemberData(nameof(AllParents))]
    public async Task Upload_QueuesAppOnlyIndexing_AndTheDocumentProfile_OnceEach_ForTheNewDocument(string segment)
    {
        _fixture.Principal = CollaborateOn(segment, RecordA);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/{segment}/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var created = await upload.Content.ReadFromJsonAsync<ExternalDocumentDto>();
        var row = _fixture.Data.Documents.Should().ContainSingle().Subject;

        // Indexing: the app-only seam, with the pointers the row was written with (not a second derivation of them).
        var index = _fixture.IndexRequests.Should().ContainSingle().Subject;
        index.DocumentId.Should().Be(created!.SprkDocumentid);
        index.DriveId.Should().Be(row.DriveId);
        index.ItemId.Should().Be(row.ItemId);
        index.FileName.Should().Be("brief.pdf");
        index.FileSizeBytes.Should().Be(3);
        index.TenantId.Should().Be("test-tenant-id", "the Spaarke tenant from configuration, never the caller token's tid");
        index.Source.Should().Be("ExternalUpload");

        // Profile: one AppOnlyDocumentAnalysis job for the new document, under its document key.
        var documentId = Guid.Parse(created.SprkDocumentid!);
        var job = _fixture.SubmittedJobs.Should().ContainSingle().Subject;
        job.JobType.Should().Be(AppOnlyDocumentAnalysisJobHandler.JobTypeName);
        job.SubjectId.Should().Be(documentId.ToString());
        job.IdempotencyKey.Should().Be(AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(documentId));
        job.Payload!.RootElement.GetProperty("DocumentId").GetGuid().Should().Be(documentId);
        job.Payload.RootElement.GetProperty("Source").GetString().Should().Be("ExternalUpload");

        // Both queues run under a bounded token of their own: a hung Service Bus must not hold the 201 (was None).
        // And that token is NOT the request's own: HttpContext.RequestAborted is also cancellable and not yet cancelled, so
        // the check above alone would pass a route that still queued under the caller's token (cancelled on disconnect).
        var calls = _fixture.QueueTokens.ToList();
        calls.Should().HaveCount(2);
        calls.Should().OnlyContain(c => c.Queue.CanBeCanceled && !c.Queue.IsCancellationRequested);
        calls.Should().OnlyContain(c => c.Request.HasValue && c.Request.Value.CanBeCanceled,
            "the double must have seen the request's RequestAborted token for the comparison to mean anything");
        calls.Should().OnlyContain(c => c.Queue != c.Request!.Value, "the queues must not run under HttpContext.RequestAborted");
    }

    // The production enqueuer returns Failed (it catches its own failures); the route logs that and still answers 201.
    [Fact]
    public async Task Upload_WhenTheIndexEnqueueReturnsFailed_IsLoggedWithTheDocumentAndParent_AndStill201()
    {
        _fixture.Principal = CollaborateOn("matters", RecordA);
        _fixture.IndexReturnsFailed = true;

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/matters/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var created = await upload.Content.ReadFromJsonAsync<ExternalDocumentDto>();
        _fixture.SubmittedJobs.Should().ContainSingle("a failed index enqueue does not stop the profile");
        _fixture.Logs.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("[EXT-UPLOAD]") && e.Message.Contains("indexing")
            && e.Message.Contains(created!.SprkDocumentid!) && e.Message.Contains(RecordA.ToString()));
    }

    // The production enqueuer catches and logs its own failures; this pins the route's defensive catch, so that no
    // enqueuer (or a future one) that throws can turn a stored upload into a 500.
    [Fact]
    public async Task Upload_WhenTheIndexEnqueueThrows_IsLogged_AndStill201_AndTheProfileIsStillQueued()
    {
        _fixture.Principal = CollaborateOn("matters", RecordA);
        _fixture.IndexFault = new InvalidOperationException("service bus down");

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/matters/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var created = await upload.Content.ReadFromJsonAsync<ExternalDocumentDto>();
        created!.SprkDocumentid.Should().Be(_fixture.Data.Documents.Should().ContainSingle().Subject.Id.ToString());
        _fixture.IndexRequests.Should().ContainSingle();
        _fixture.SubmittedJobs.Should().ContainSingle("an indexing failure does not stop the profile");
        _fixture.Logs.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("[EXT-UPLOAD]") && e.Message.Contains("indexing")
            && e.Message.Contains(created.SprkDocumentid!));
    }

    [Fact]
    public async Task Upload_WhenTheProfileSubmitThrows_IsLogged_AndStill201_AndIndexingIsStillQueued()
    {
        _fixture.Principal = CollaborateOn("projects", RecordA);
        _fixture.JobFault = new InvalidOperationException("service bus down");

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/projects/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var created = await upload.Content.ReadFromJsonAsync<ExternalDocumentDto>();
        created!.SprkDocumentid.Should().Be(_fixture.Data.Documents.Should().ContainSingle().Subject.Id.ToString());
        _fixture.IndexRequests.Should().ContainSingle();
        _fixture.Logs.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("[EXT-UPLOAD]") && e.Message.Contains("profile")
            && e.Message.Contains(created.SprkDocumentid!));
    }

    [Fact]
    public async Task Upload_ANameCollision_EnqueuesNothing()
    {
        _fixture.Principal = CollaborateOn("projects", RecordA);
        _fixture.UploadFault = new SpaarkeStorageException("exists", statusCode: 409);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/projects/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Conflict);
        _fixture.IndexRequests.Should().BeEmpty();
        _fixture.SubmittedJobs.Should().BeEmpty();
    }

    [Fact]
    public async Task Upload_WithNoUploadHandle_EnqueuesNothing()
    {
        _fixture.Principal = CollaborateOn("projects", RecordA);
        _fixture.UploadReturnsNoHandle = true;

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/projects/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        _fixture.IndexRequests.Should().BeEmpty();
        _fixture.SubmittedJobs.Should().BeEmpty();
    }

    [Fact]
    public async Task Upload_WhenTheDocumentCreateFails_EnqueuesNothing()
    {
        _fixture.Principal = CollaborateOn("projects", RecordA);
        _fixture.Data.CreateFault = new HttpRequestException("dataverse down");

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/projects/{RecordA}/documents", FileForm());

        ((int)upload.StatusCode).Should().BeGreaterThanOrEqualTo(500);
        _fixture.Uploads.Should().ContainSingle("the bytes landed before the row create failed");
        _fixture.IndexRequests.Should().BeEmpty();
        _fixture.SubmittedJobs.Should().BeEmpty();
    }

    // =====================================================================
    // The list query and the create bind per parent (pure)
    // =====================================================================

    [Theory]
    [InlineData(ExternalDataService.DocumentParentKind.Project, "_sprk_project_value", "sprk_Project@odata.bind", "sprk_projects")]
    [InlineData(ExternalDataService.DocumentParentKind.Matter, "_sprk_matter_value", "sprk_Matter@odata.bind", "sprk_matters")]
    [InlineData(ExternalDataService.DocumentParentKind.WorkAssignment, "_sprk_workassignment_value", "sprk_WorkAssignment@odata.bind", "sprk_workassignments")]
    [InlineData(ExternalDataService.DocumentParentKind.ServiceRequest, "_sprk_relatedservicerequest_value", "sprk_RelatedServiceRequest@odata.bind", "sprk_servicerequests")]
    [InlineData(ExternalDataService.DocumentParentKind.Invoice, "_sprk_invoice_value", "sprk_Invoice@odata.bind", "sprk_invoices")]
    public void ParentBinding_FiltersAndBindsThroughThatTypesOwnLookup(
        ExternalDataService.DocumentParentKind kind, string valueAttribute, string bindKey, string entitySet)
    {
        var url = ExternalDataService.BuildDocumentListUrl("https://org.test/api/data/v9.2", kind, RecordA);
        Uri.UnescapeDataString(url).Should().Contain($"$filter={valueAttribute} eq {RecordA}");

        var payload = ExternalDataService.BuildDocumentCreatePayload(
            kind, RecordA, new ExternalUploadedFilePointers("b!drive", "item-1", "a.pdf", 3, null), RecordOwnershipResolverDouble.DefaultTeamId);
        payload.Should().ContainKey(bindKey).WhoseValue.Should().Be($"/{entitySet}({RecordA})");
        payload.Keys.Count(k => k.EndsWith("@odata.bind", StringComparison.Ordinal) && k != ExternalDataService.OwnerBindKey)
            .Should().Be(1, "a document is filed to exactly one parent");
    }

    // The REAL scoping and requester reads, over a transport that answers like Dataverse: only the $select columns of
    // one row. A document linked to all four parents at once tells which lookup the read asked for.

    private static readonly Guid DocProject = Guid.Parse("d0310000-0000-4000-8000-000000000001");
    private static readonly Guid DocMatter = Guid.Parse("d0310000-0000-4000-8000-000000000002");
    private static readonly Guid DocWorkAssignment = Guid.Parse("d0310000-0000-4000-8000-000000000003");
    private static readonly Guid DocServiceRequest = Guid.Parse("d0310000-0000-4000-8000-000000000004");
    private static readonly Guid DocInvoice = Guid.Parse("d0310000-0000-4000-8000-000000000005");

    [Theory]
    [InlineData(ExternalDataService.DocumentParentKind.Project, "d0310000-0000-4000-8000-000000000001")]
    [InlineData(ExternalDataService.DocumentParentKind.Matter, "d0310000-0000-4000-8000-000000000002")]
    [InlineData(ExternalDataService.DocumentParentKind.WorkAssignment, "d0310000-0000-4000-8000-000000000003")]
    [InlineData(ExternalDataService.DocumentParentKind.ServiceRequest, "d0310000-0000-4000-8000-000000000004")]
    [InlineData(ExternalDataService.DocumentParentKind.Invoice, "d0310000-0000-4000-8000-000000000005")]
    public async Task DocumentParentRead_ReturnsTheParentThroughThatTypesOwnLookup(
        ExternalDataService.DocumentParentKind kind, string expectedParent)
    {
        var transport = new DataverseRowHandler(new Dictionary<string, object?>
        {
            ["sprk_documentname"] = "brief.pdf",
            ["_sprk_project_value"] = DocProject.ToString(),
            ["_sprk_matter_value"] = DocMatter.ToString(),
            ["_sprk_workassignment_value"] = DocWorkAssignment.ToString(),
            ["_sprk_relatedservicerequest_value"] = DocServiceRequest.ToString(),
            ["_sprk_invoice_value"] = DocInvoice.ToString(),
        });

        var (parent, name) = await NewService(transport).GetDocumentParentAndNameAsync(kind, Guid.NewGuid());

        parent.Should().Be(Guid.Parse(expectedParent));
        name.Should().Be("brief.pdf");
    }

    [Fact]
    public async Task DocumentParentRead_OfADocumentNotLinkedThroughThatLookup_HasNoParent()
    {
        var transport = new DataverseRowHandler(new Dictionary<string, object?>
        {
            ["sprk_documentname"] = "brief.pdf",
            ["_sprk_project_value"] = DocProject.ToString(),
            ["_sprk_matter_value"] = null,
        });

        var (parent, _) = await NewService(transport)
            .GetDocumentParentAndNameAsync(ExternalDataService.DocumentParentKind.Matter, Guid.NewGuid());

        parent.Should().BeNull("a project document is not a matter document");
    }

    [Fact]
    public async Task ServiceRequestRequesterRead_ReturnsTheRequester_AndNullForAMissingRequest()
    {
        var found = new DataverseRowHandler(new Dictionary<string, object?> { ["_sprk_requestedby_value"] = CallerContact.ToString() });
        var missing = new DataverseRowHandler(row: null);

        (await NewService(found).GetServiceRequestRequesterAsync(RecordA)).Should().Be(CallerContact);
        found.Urls.Should().ContainSingle().Which.Should().Contain($"/sprk_servicerequests({RecordA})?$select=_sprk_requestedby_value");
        (await NewService(missing).GetServiceRequestRequesterAsync(RecordA)).Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task ServiceRequestRequesterRead_OnANon404Failure_ThrowsRatherThanReportingNoRequest(HttpStatusCode status)
    {
        var service = NewService(new StatusHandler(status));

        var act = () => service.GetServiceRequestRequesterAsync(RecordA);

        await act.Should().ThrowAsync<ExternalDataService.DataverseUnavailableException>();
    }

    [Fact]
    public async Task ServiceRequestRequesterRead_OnATransportFault_Throws_AndOnA404ReturnsNull()
    {
        var timeout = NewService(new ThrowingHandler(new TaskCanceledException("timed out")));
        var unreachable = NewService(new ThrowingHandler(new HttpRequestException("connection reset")));

        await ((Func<Task>)(() => timeout.GetServiceRequestRequesterAsync(RecordA)))
            .Should().ThrowAsync<ExternalDataService.DataverseUnavailableException>();
        await ((Func<Task>)(() => unreachable.GetServiceRequestRequesterAsync(RecordA)))
            .Should().ThrowAsync<ExternalDataService.DataverseUnavailableException>();

        // A genuine 404 is still "no such request".
        (await NewService(new StatusHandler(HttpStatusCode.NotFound)).GetServiceRequestRequesterAsync(RecordA)).Should().BeNull();
    }

    private sealed class StatusHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class ThrowingHandler(Exception fault) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromException<HttpResponseMessage>(fault);
    }

    private static ExternalDataService NewService(HttpMessageHandler transport) => new(
        new HttpClient(transport),
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.test" })
            .Build(),
        new InMemoryExternalDataService.TestCredential(),
        NullLogger<ExternalDataService>.Instance);

    /// <summary>Answers a single-row GET with only the <c>$select</c> columns of <paramref name="row"/>, or 404 when null.</summary>
    private sealed class DataverseRowHandler(IReadOnlyDictionary<string, object?>? row) : HttpMessageHandler
    {
        public List<string> Urls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
            Urls.Add(url);
            if (row is null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            var selected = url[(url.IndexOf("$select=", StringComparison.Ordinal) + "$select=".Length)..].Split(',');
            var body = selected.Where(row.ContainsKey).ToDictionary(c => c, c => row[c]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    [Fact]
    public void ProjectListUrl_IsTheShippedQuery_PlusTheOtherRootLinks()
    {
        // Task 032 (FR-26, review 031 K2) appended the two creator stamps; the task 039 fix round added the other root links
        // (typed + related twin) so a document also filed to a root the caller cannot read can be withheld. Filter and order unchanged.
        ExternalDataService.BuildDocumentListUrl("https://org.test/api/data/v9.2", ExternalDataService.DocumentParentKind.Project, RecordA)
            .Should().Be("https://org.test/api/data/v9.2/sprk_documents?$filter="
                         + Uri.EscapeDataString($"_sprk_project_value eq {RecordA}")
                         + "&$select=sprk_documentid,sprk_documentname,sprk_documenttype,sprk_filesummary,_sprk_project_value"
                         + ",_sprk_relatedproject_value,_sprk_matter_value,_sprk_relatedmatter_value"
                         + ",_sprk_workassignment_value,_sprk_relatedworkassignment_value,createdon"
                         // R3 ISS-011 (#1886): the SPE pointers, read only to derive hasFile (never put on the wire).
                         + ",sprk_graphdriveid,sprk_graphitemid"
                         + ",_sprk_createdbyperson_value,_sprk_createdbycontact_value"
                         // Task 187: the document's other parents, whose LIVE roots the rule takes in.
                         + ",_sprk_canonicaldocument_value,_sprk_invoice_value,_sprk_parentdocument_value,_sprk_relatedagreement_value"
                         + ",_sprk_relatedcommunication_value,_sprk_relatedevent_value,_sprk_relatedinvoice_value"
                         // Task 030 (uac-r2 C1): the IP links, live parents whose family withholds the document.
                         + ",_sprk_relatedipfamily_value,_sprk_relatedipright_value,_sprk_relatedtodo_value"
                         // Task 188: the document's own Access Permission, which the document narrowing reads (its two
                         // lookups, the related communication and the parent document, are already selected above).
                         + ",sprk_accesspermission"
                         // ebilling-r1 task 130-0b F3b fix round 1: the one filing edge the invoice ancestor walk follows that is
                         // not selected above (InvoiceLinks.ParentValueColumnsOf).
                         + ",_sprk_relatedservicerequest_value"
                         + "&$orderby=createdon desc,sprk_documentid asc");
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    private static readonly AccessRights Collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);

    private static ExternalDataService.DocumentParentKind KindOf(string segment) => segment switch
    {
        "projects" => ExternalDataService.DocumentParentKind.Project,
        "matters" => ExternalDataService.DocumentParentKind.Matter,
        "workassignments" => ExternalDataService.DocumentParentKind.WorkAssignment,
        "invoices" => ExternalDataService.DocumentParentKind.Invoice,
        _ => ExternalDataService.DocumentParentKind.ServiceRequest,
    };

    /// <summary>The matter an invoice of this fixture is filed under, unless a test sets the invoice's parents itself.</summary>
    private static Guid ParentMatterOf(Guid invoice)
    {
        var bytes = invoice.ToByteArray();
        bytes[0] ^= 0xFF;
        return new Guid(bytes);
    }

    private static string EntityOf(string segment) => ExternalDataService.GetDocumentParentBinding(KindOf(segment)).EntityLogicalName;

    private static string EntitySetOf(string segment) => ExternalDataService.GetDocumentParentBinding(KindOf(segment)).EntitySet;

    /// <summary>A caller holding Collaborate on <paramref name="records"/> of the route's type (for a service request: the
    /// workforce contact who requested them).</summary>
    private CallerPrincipal CollaborateOn(string segment, params Guid[] records)
    {
        if (segment == "servicerequests")
        {
            foreach (var record in records)
                _fixture.Data.Requesters[record] = CallerContact;
            return WorkforceContact();
        }

        return Principal(segment, records, ExternalAccessLevel.Collaborate);
    }

    private CallerPrincipal Principal(string segment, Guid record, ExternalAccessLevel level) =>
        Principal(segment, new[] { record }, level);

    /// <summary>A caller holding <paramref name="level"/> on <paramref name="records"/> of the route's type. For an invoice
    /// (owner option A) the level is held on the invoice's parent matter (<see cref="ParentMatterOf"/>), which is where an
    /// invoice's rights come from.</summary>
    private CallerPrincipal Principal(string segment, Guid[] records, ExternalAccessLevel level)
    {
        if (segment == "invoices")
        {
            foreach (var record in records)
                _fixture.Data.InvoiceParents[record] = (ParentMatterOf(record), null);

            return new CallerPrincipal
            {
                Plane = CallerPrincipalPlane.CiamContact,
                ContactId = CallerContact,
                Email = "external.user@example.test",
                ProjectAccess = Array.Empty<CallerProjectAccess>(),
                MatterAccess = records.ToDictionary(ParentMatterOf, _ => ExternalAccessLevels.ToAccessRights(level)),
            };
        }

        var rights = records.ToDictionary(r => r, _ => ExternalAccessLevels.ToAccessRights(level));
        return new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = CallerContact,
            Email = "external.user@example.test",
            ProjectAccess = segment == "projects"
                ? records.Select(r => CallerProjectAccess.FromLevel(r, level)).ToList()
                : Array.Empty<CallerProjectAccess>(),
            MatterAccess = segment == "matters" ? rights : new Dictionary<Guid, AccessRights>(),
            WorkAssignmentAccess = segment == "workassignments" ? rights : new Dictionary<Guid, AccessRights>(),
        };
    }

    private static readonly Guid CallerUser = Guid.Parse("77777777-7777-7777-7777-777777777031");

    /// <summary>Task 036: a licensed systemuser holding Read only on <paramref name="record"/> (for an invoice, on its
    /// parent matter) — the own term a flag-on composition gives. <paramref name="dataverseDecides"/> is the flag.</summary>
    private CallerPrincipal SystemUserReading(string segment, Guid record, bool dataverseDecides)
    {
        var reads = Principal(segment, record, ExternalAccessLevel.ViewOnly);
        return new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            SystemUserId = CallerUser,
            ContactId = CallerContact,
            Email = "licensed@customer.test",
            ProjectAccess = reads.ProjectAccess,
            MatterAccess = reads.MatterAccess,
            WorkAssignmentAccess = reads.WorkAssignmentAccess,
            DataverseConfirmsWrites = dataverseDecides,
        };
    }

    /// <summary>A workforce contact principal (a customer staff member with no Dataverse licence): a requester.</summary>
    private static CallerPrincipal WorkforceContact() => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = CallerContact,
        Email = "staff@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
    };

    private static MultipartFormDataContent FileForm(byte[]? bytes = null) => new()
    {
        { new ByteArrayContent(bytes ?? new byte[] { 1, 2, 3 }), "file", "brief.pdf" },
    };

    // =====================================================================
    // spaarke-intake-pipeline-r1 task 021c-5: an upload never starts the Front Door run. The requester chooses the documents to review
    // and submits them (POST .../servicerequests/{id}/submit); the upload route is back to its pre-021 behaviour. The intake run
    // store is the intake test bed's in-memory Dataverse, so a run the upload started would be visible here.
    // =====================================================================

    [Fact]
    public async Task UploadDocumentForParent_ToAnNdaRequestWithTheFrontDoorOn_Is201_AndStartsNoRun()
    {
        SeedIntakeRequest(RecordA, channel: null, stage: null);
        _fixture.IntakeOptions.CurrentValue = new IntakePipelineOptions
        {
            Doors = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { [FrontDoorIntake.DoorName] = true },
        };
        _fixture.Principal = CollaborateOn("servicerequests", RecordA);

        using var client = _fixture.CreateAuthenticatedClient();
        using var upload = await client.PostAsync($"/api/v1/external/servicerequests/{RecordA}/documents", FileForm());

        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        IntakeRunJobs().Should().BeEmpty("the submit route, not the upload, sends the intake run");
        (await _fixture.Intake.Store.ReadRunAsync(IntakeRunStore.RunIdFor(RecordA, FrontDoorIntake.PassKey), CancellationToken.None))
            .Should().BeNull("no run is created on upload");
        _fixture.Intake.Dataverse.Get(IntakeRunStore.RequestEntity, RecordA).Contains(IntakeRunStore.RequestIntakeStage)
            .Should().BeFalse("the request enters the pipeline at submit");
        _fixture.SubmittedJobs.Should().NotBeEmpty("the upload's own profile job is unchanged");
    }

    private IReadOnlyList<JobContract> IntakeRunJobs() =>
        _fixture.SubmittedJobs.Where(j => j.JobType == IntakeRunJobHandler.JobTypeName).ToList();

    /// <summary>A service request as the intake store reads it (synthetic): by default a Front Door NDA request at stage Submitted with no run.</summary>
    private void SeedIntakeRequest(
        Guid requestId, int requestType = FrontDoorIntake.NdaRequestType, int? channel = IntakeChannels.FrontDoor,
        int? stage = IntakeRequestStages.Submitted)
    {
        var row = new Entity(IntakeRunStore.RequestEntity, requestId)
        {
            [IntakeRunStore.RequestType] = new OptionSetValue(requestType),
        };
        if (channel is { } c)
            row[IntakeRunStore.RequestChannel] = new OptionSetValue(c);
        if (stage is { } s)
            row[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(s);
        _fixture.Intake.Dataverse.Seed(row);
    }

    // =====================================================================
    // Fixture
    // =====================================================================

    /// <summary>
    /// The external collaboration host with the routes' module-boundary doubles: the stub principal, an in-memory
    /// <see cref="ExternalDataService"/>, the owner-resolver double, an in-memory SPE facade and pointer resolver, and the
    /// REAL <see cref="RecordContainerResolver"/> over a record read that names one container for every record.
    /// </summary>
    public sealed class Fixture : ExternalCollaborationTestFixture
    {
        /// <summary>The container a project, matter or work assignment (secure) names on its own row.</summary>
        public const string RecordContainer = "b!record-container";

        /// <summary>The shared container of the business unit that owns every service request.</summary>
        public const string BusinessUnitContainer = "b!business-unit-shared-container";

        public static readonly Guid OwningBusinessUnitId = Guid.Parse("b0310000-0000-4000-8000-0000000000b1");

        /// <summary>The application id the BFF uploads as (what an app-only upload's <c>createdBy.application.id</c> says).</summary>
        private static readonly Guid BffApplicationId = Guid.Parse("b0310000-0000-4000-8000-0000000000ff");

        private readonly ExternalTodoScopeTestFixture.StubCallerPrincipalResolver _principals = new();
        private readonly ConcurrentDictionary<string, byte[]> _spe = new();

        /// <summary>The container each stored item was uploaded into (what Graph answers for an item in a drive).</summary>
        private readonly ConcurrentDictionary<string, string> _itemDrives = new();

        /// <summary>
        /// Rows the container resolver reads, by (entity, id), overriding the defaults: a project, matter or work assignment
        /// is secure with <see cref="RecordContainer"/>; a service request regards nothing; an invoice's parents are
        /// <see cref="InMemoryExternalDataService.InvoiceParents"/>; a document is the stored row. Every row names
        /// <see cref="OwningBusinessUnitId"/>, whose container is <see cref="BusinessUnitContainer"/>.
        /// </summary>
        public ConcurrentDictionary<(string Entity, Guid Id), Entity> Rows { get; } = new();

        /// <summary>Records whose container-resolver read FAILS (a throttle or outage), by (entity, id).</summary>
        public ConcurrentDictionary<(string Entity, Guid Id), Exception> RowFaults { get; } = new();

        /// <summary>
        /// When set, the download and versions routes' pointer resolution runs the REAL document-pointer check
        /// (<see cref="RecordContainerResolver.EnsureDocumentPointerContainerAsync"/>) with the STRICT derived-container
        /// rule — so the route tests prove the STRICT pointer rule, as production's <c>DocumentStorageResolver</c> and the
        /// delete-own route's <c>DocumentCheckoutService</c> will apply it once the strict rule is switched on. The
        /// INTERIM rule (production's setting today) is not exercised here: it serves the legacy business-unit-container
        /// service-request documents through the business-unit-subtree arm.
        /// </summary>
        public bool VerifyPointers { get; set; }

        public InMemoryExternalDataService Data { get; } = new();

        public RecordOwnershipResolverDouble Ownership { get; } = new();

        /// <summary>Every SPE upload, as (container, path).</summary>
        public ConcurrentQueue<(string Container, string Path)> Uploads { get; } = new();

        /// <summary>Every SPE download, as (drive, item).</summary>
        public ConcurrentQueue<(string Drive, string Item)> Downloads { get; } = new();

        /// <summary>Task 063: every app-only index request the upload route made.</summary>
        public ConcurrentQueue<PostUploadIndexingRequest> IndexRequests { get; } = new();

        /// <summary>Task 063: every job submitted to the job queue (the document profile).</summary>
        public ConcurrentQueue<JobContract> SubmittedJobs { get; } = new();

        /// <summary>
        /// Task 063: for each post-upload queue call, the token it received and the token of the request being served
        /// (<c>HttpContext.RequestAborted</c>, read through <see cref="IHttpContextAccessor"/> inside the double). A queue
        /// token that equals the request's would be cancelled with the caller's disconnect.
        /// </summary>
        public ConcurrentQueue<(CancellationToken Queue, CancellationToken? Request)> QueueTokens { get; } = new();

        /// <summary>Set to make the index enqueue throw (after recording the request).</summary>
        public Exception? IndexFault { get; set; }

        /// <summary>Set to make the index enqueue return <see cref="PostUploadIndexingResult.Failed"/> (the production enqueuer's failure shape).</summary>
        public bool IndexReturnsFailed { get; set; }

        /// <summary>Set to make the job submit throw (nothing is recorded).</summary>
        public Exception? JobFault { get; set; }

        /// <summary>Set to make the SPE upload throw.</summary>
        public Exception? UploadFault { get; set; }

        /// <summary>Set to make the SPE upload return no handle.</summary>
        public bool UploadReturnsNoHandle { get; set; }

        /// <summary>Every log entry the host wrote.</summary>
        public CapturingLoggerProvider Logs { get; } = new();

        public CallerPrincipal? Principal
        {
            get => _principals.Principal;
            set => _principals.Principal = value;
        }

        /// <summary>Task 036: the caller's own Dataverse rights, as the upload route asks a Dataverse-decided caller for them.</summary>
        public CallerRecordAccessProbeDouble Probe { get; } = new();

        /// <summary>
        /// spaarke-intake-pipeline-r1 task 021a: the intake run store's Dataverse (the intake test bed's in-memory boundary), fresh per
        /// test. Its default request and document rows use ids no route test names.
        /// </summary>
        internal IntakeRunTestBed Intake { get; private set; } = new();

        /// <summary>Tasks 021a/021c-5: the host's intake switches; default: the code defaults (the Front Door off).</summary>
        internal TestOptionsMonitor IntakeOptions { get; } = new(new IntakePipelineOptions());

        public void Reset()
        {
            Intake = new IntakeRunTestBed();
            IntakeOptions.CurrentValue = new IntakePipelineOptions();
            Data.Reset();
            Probe.Reset();
            Principal = null;
            InvoiceHiding = InvoiceHidingStub.NoneHidden();
            Ownership.TeamId = RecordOwnershipResolverDouble.DefaultTeamId;
            Ownership.Requests.Clear();
            Uploads.Clear();
            Downloads.Clear();
            IndexRequests.Clear();
            SubmittedJobs.Clear();
            QueueTokens.Clear();
            IndexFault = null;
            IndexReturnsFailed = false;
            JobFault = null;
            UploadFault = null;
            UploadReturnsNoHandle = false;
            Logs.Clear();
            _spe.Clear();
            _itemDrives.Clear();
            Rows.Clear();
            RowFaults.Clear();
            VerifyPointers = false;
        }

        /// <summary>
        /// Places <paramref name="bytes"/> in SPE as item <paramref name="itemId"/> of <paramref name="drive"/>, as if the BFF had
        /// uploaded it there — so a pointer to it passes the item-exists half of the pointer check and only the container rule
        /// can refuse it.
        /// </summary>
        public void StoreItem(string drive, string itemId, byte[] bytes)
        {
            _spe[itemId] = bytes;
            _itemDrives[itemId] = drive;
        }

        /// <summary>The served request's <c>RequestAborted</c> token, or null when no request is in flight on this flow.</summary>
        private CancellationToken? RequestAbortedToken() =>
            Services.GetRequiredService<IHttpContextAccessor>().HttpContext?.RequestAborted;

        /// <summary>The row the container resolver reads for (<paramref name="entity"/>, <paramref name="id"/>).</summary>
        private Entity RecordRow(string entity, Guid id)
        {
            if (RowFaults.TryGetValue((entity, id), out var fault))
                throw fault;

            if (Rows.TryGetValue((entity, id), out var row))
                return row;

            var businessUnit = new EntityReference("businessunit", OwningBusinessUnitId);
            switch (entity)
            {
                case "businessunit":
                    return new Entity(entity, id) { ["sprk_containerid"] = BusinessUnitContainer };
                case "sprk_servicerequest":
                    return new Entity(entity, id) { ["owningbusinessunit"] = businessUnit };
                case "sprk_invoice":
                    var (matter, project) = Data.InvoiceParents.TryGetValue(id, out var parents)
                        ? parents
                        : throw new InvalidOperationException($"Unmodelled invoice {id}");
                    var invoice = new Entity(entity, id) { ["owningbusinessunit"] = businessUnit };
                    if (matter is { } m) invoice["sprk_matter"] = new EntityReference("sprk_matter", m);
                    if (project is { } p) invoice["sprk_project"] = new EntityReference("sprk_project", p);
                    return invoice;
                case "sprk_document":
                    return Data.DocumentEntity(id, OwningBusinessUnitId);
                default:
                    return new Entity(entity, id)
                    {
                        ["sprk_issecure"] = true,
                        ["sprk_containerid"] = RecordContainer,
                        ["owningbusinessunit"] = businessUnit,
                    };
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<ICallerPrincipalResolver>(_ => _principals);
                services.AddScoped(_ => (ExternalDataService)Data);
                services.AddScoped<CallerRecordAccessProbe>(_ => Probe); // task 036 (overrides the typed client)
                services.RemoveAll<IRecordOwnershipResolver>();
                services.AddSingleton<IRecordOwnershipResolver>(Ownership);

                // The REAL container resolver, answering as production does: a project, matter and work assignment are
                // securable; a service request is NOT securable, and neither is an invoice (its flag is not a security
                // input, SecurableEntityRegistry.FlagIsNotASecurityInput) — both are decided by the records they name.
                var registry = new Mock<ISecurableEntityRegistry>();
                registry.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string entity, CancellationToken _) =>
                        entity is "sprk_servicerequest" or "sprk_invoice" or "sprk_document"
                            ? EntitySecurability.NotSecurable
                            : EntitySecurability.Securable);
                registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TestEntityCatalog.EverySecurableTableOwnsAContainer);
                var records = new Mock<IGenericEntityService>();

                records.Setup(r => r.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string entity, Guid id, string[] _, CancellationToken _) => RecordRow(entity, id));

                // SPE facade, in memory: an upload stores the bytes under a new item id; a download returns them.
                var files = new Mock<ISpeFileOperations>();
                files.Setup(f => f.GetItemCreatorAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string drive, string item, CancellationToken _) =>
                        _itemDrives.TryGetValue(item, out var stored) && stored == drive
                            ? new SpeItemCreator(item, null, BffApplicationId.ToString())
                            : null);

                var resolver = new RecordContainerResolver(
                    registry.Object, records.Object, NullLogger<RecordContainerResolver>.Instance,
                    speFiles: files.Object,
                    configuration: new ConfigurationBuilder()
                        .AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            [RecordContainerResolver.StrictDerivedContainerKey] = "true",
                            ["AzureAd:ClientId"] = BffApplicationId.ToString(),
                        })
                        .Build());
                services.RemoveAll<RecordContainerResolver>();
                services.AddSingleton(resolver);
                files.Setup(f => f.UploadSmallAsync(
                        It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<ConflictBehavior>(), It.IsAny<CancellationToken>()))
                    .Returns((string container, string path, Stream content, ConflictBehavior _, CancellationToken _) =>
                    {
                        if (UploadFault is { } uploadFault)
                            throw uploadFault;
                        if (UploadReturnsNoHandle)
                            return Task.FromResult<FileHandleDto?>(null);

                        Uploads.Enqueue((container, path));
                        using var buffer = new MemoryStream();
                        content.CopyTo(buffer);
                        var itemId = $"item-{Guid.NewGuid():N}";
                        _spe[itemId] = buffer.ToArray();
                        _itemDrives[itemId] = container;
                        return Task.FromResult<FileHandleDto?>(new FileHandleDto(itemId, path, null, buffer.Length,
                            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, false, "https://contoso.example/" + path, container));
                    });
                files.Setup(f => f.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .Returns((string drive, string item, CancellationToken _) =>
                    {
                        Downloads.Enqueue((drive, item));
                        return Task.FromResult<Stream?>(_spe.TryGetValue(item, out var stored) ? new MemoryStream(stored) : new MemoryStream());
                    });
                files.Setup(f => f.ListFileVersionsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new List<VersionInfoDto> { new("1.0", null, DateTimeOffset.UnixEpoch, 1234) });
                services.RemoveAll<ISpeFileOperations>();
                services.AddSingleton(files.Object);

                // Pointer resolver: the document row's own pointers, as the real resolver reads them — and, when
                // VerifyPointers is set, the real resolver's pointer check on them first, as DocumentStorageResolver does.
                var pointers = new Mock<IDocumentStorageResolver>();
                pointers.Setup(p => p.GetSpePointersAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .Returns(async (Guid documentId, CancellationToken ct) =>
                    {
                        var (driveId, itemId) = Data.PointersOf(documentId);
                        if (VerifyPointers)
                            await resolver.EnsureDocumentPointerContainerAsync(documentId, driveId, itemId, ct);
                        return (driveId, itemId);
                    });
                services.RemoveAll<IDocumentStorageResolver>();
                services.AddSingleton(pointers.Object);

                // Task 063: the two post-upload queues, recorded. The index enqueue records the request, then throws when
                // IndexFault is set; the job submit throws when JobFault is set.
                services.AddHttpContextAccessor();
                var indexing = new Mock<IPostUploadIndexingEnqueuer>();
                indexing.Setup(i => i.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
                    .Returns((PostUploadIndexingRequest request, CancellationToken token) =>
                    {
                        IndexRequests.Enqueue(request);
                        QueueTokens.Enqueue((token, RequestAbortedToken()));
                        if (IndexFault is { } fault)
                            return Task.FromException<PostUploadIndexingResult>(fault);
                        return Task.FromResult(IndexReturnsFailed
                            ? PostUploadIndexingResult.Failed("ServiceBusException")
                            : PostUploadIndexingResult.Submitted(Guid.NewGuid()));
                    });
                services.RemoveAll<IPostUploadIndexingEnqueuer>();
                services.AddSingleton(indexing.Object);

                var serviceBusOptions = new Mock<IOptions<ServiceBusOptions>>();
                serviceBusOptions.Setup(o => o.Value).Returns(new ServiceBusOptions { QueueName = "test-jobs" });
                var jobs = new Mock<JobSubmissionService>(
                    MockBehavior.Loose,
                    serviceBusOptions.Object,
                    NullLogger<JobSubmissionService>.Instance,
                    new Mock<ServiceBusClient>().Object);
                jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                    .Returns((JobContract job, CancellationToken token) =>
                    {
                        if (JobFault is { } fault)
                            return Task.FromException(fault);
                        SubmittedJobs.Enqueue(job);
                        QueueTokens.Enqueue((token, RequestAbortedToken()));
                        return Task.CompletedTask;
                    });
                services.RemoveAll<JobSubmissionService>();
                services.AddSingleton(jobs.Object);

                // Tasks 021a/021c-5: the REAL Front Door intake over the REAL intake run store, whose Dataverse is the intake test bed's
                // in-memory boundary (read per request, so each test's fresh bed is the one used); the job queue is the double above.
                // The host's intake switches are this fixture's, so a test that turns the door on turns it on for every route.
                services.RemoveAll<IOptionsMonitor<IntakePipelineOptions>>();
                services.AddSingleton<IOptionsMonitor<IntakePipelineOptions>>(IntakeOptions);
                services.RemoveAll<FrontDoorIntake>();
                services.AddScoped(sp => new FrontDoorIntake(
                    Intake.Store, sp.GetRequiredService<JobSubmissionService>(), Intake.CreateClassifier(), Intake.Time,
                    NullLogger<FrontDoorIntake>.Instance));

                services.AddSingleton<ILoggerProvider>(Logs);
            });
        }
    }

    /// <summary>Captures every log entry (task 063: the post-upload queue failures are logged).</summary>
    public sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<LogEntry> _entries = new();

        public IReadOnlyList<LogEntry> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public void Clear()
        {
            lock (_entries) _entries.Clear();
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);

        public void Dispose() { }

        private sealed class CapturingLogger(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (owner._entries) owner._entries.Add(new LogEntry(logLevel, formatter(state, exception)));
            }
        }
    }

    /// <summary>One captured log entry.</summary>
    public sealed record LogEntry(LogLevel Level, string Message);

    /// <summary>One stored document row: the payload the real builder produced and the creator it was stamped from.</summary>
    public sealed record StoredDocument(Guid Id, string Name, string DriveId, string ItemId,
        IReadOnlyDictionary<string, object?> Payload, CallerPrincipal? Creator);

    /// <summary>
    /// The document seams in memory. A row's parent is whatever <c>{nav}@odata.bind</c> the REAL
    /// <see cref="ExternalDataService.BuildDocumentCreatePayload"/> wrote, read back through the REAL
    /// <see cref="ExternalDataService.GetDocumentParentBinding"/> — the same lookup the list filter and the scoping read use.
    /// </summary>
    public sealed class InMemoryExternalDataService : ExternalDataService
    {
        public InMemoryExternalDataService()
            : base(new HttpClient(), new ConfigurationBuilder().Build(), new TestCredential(),
                   NullLogger<ExternalDataService>.Instance)
        {
        }

        private readonly List<StoredDocument> _documents = new();

        public IReadOnlyList<StoredDocument> Documents
        {
            get { lock (_documents) return _documents.ToList(); }
        }

        /// <summary>Service request id → requester contact. Absent = the request does not exist.</summary>
        public ConcurrentDictionary<Guid, Guid> Requesters { get; } = new();

        /// <summary>Set to make the requester read fail the way a throttled or unreachable Dataverse does.</summary>
        public Exception? RequesterFault { get; set; }

        /// <summary>D-58 (#3744): service request id → the fault its requester read fails with (only that request's read).</summary>
        public ConcurrentDictionary<Guid, Exception> RequesterFaults { get; } = new();

        /// <summary>How many times a service request's requester was read.</summary>
        public int RequesterReads;

        /// <summary>ebilling-r1 task 130-0 F3b: service request id → the invoices it links to. Absent = none.</summary>
        public ConcurrentDictionary<Guid, Guid[]> ServiceRequestInvoices { get; } = new();

        /// <summary>F3b: set to make the service request's invoice link read fail the way a throttled or unreachable Dataverse does.</summary>
        public Exception? ServiceRequestInvoiceFault { get; set; }

        /// <summary>F3b: how many times a service request's invoice links were read.</summary>
        public int ServiceRequestInvoiceReads;

        /// <summary>Every document read (list or scoping), so deny tests can assert none happened.</summary>
        public ConcurrentQueue<string> DocumentReads { get; } = new();

        /// <summary>Invoice id → its parent matter and project. Absent = the invoice does not exist.</summary>
        public ConcurrentDictionary<Guid, (Guid? MatterId, Guid? ProjectId)> InvoiceParents { get; } = new();

        /// <summary>Task 130-0 fix round 2 (K3, D-28): invoice id → its work-assignment core record. Absent = none.</summary>
        public ConcurrentDictionary<Guid, Guid> InvoiceWorkAssignments { get; } = new();

        /// <summary>Task 130-0 fix round 2 (K1): when set, the list builds its rows without setting their invoice links (a future
        /// construction site that forgets them).</summary>
        public bool ListWithUnsetLinks { get; set; }

        /// <summary>Set to make the invoice parent read fail the way a throttled or unreachable Dataverse does.</summary>
        public Exception? InvoiceFault { get; set; }

        /// <summary>How many times an invoice's parents were read.</summary>
        public int InvoiceReads;

        /// <summary>Task 063: set to make the document create fail the way an unreachable Dataverse does.</summary>
        public Exception? CreateFault { get; set; }

        // ---- Task 187 fix round 2 (F1): the invoice gate's reads (GetInvoiceLookupsAsync, the flags, the live parents) ----

        /// <summary>Invoice id → the agreement it regards (<c>sprk_regardingagreement</c>). Absent = none.</summary>
        public ConcurrentDictionary<Guid, Guid> InvoiceAgreements { get; } = new();

        /// <summary>A root's effective secure state as the secure-flag read answers it. Absent = unreadable (counts as secure).</summary>
        public ConcurrentDictionary<(ExternalGrantRootType Root, Guid Id), bool> RootIsSecure { get; } = new();

        /// <summary>Set to make the secure-flag read fail.</summary>
        public Exception? SecureFlagFault { get; set; }

        /// <summary>A parent record's live roots, as the live-parent walk answers them. Absent = not resolved (fail closed).</summary>
        public ConcurrentDictionary<(string Table, Guid Id), IReadOnlyList<(ExternalGrantRootType Root, Guid Id)>> LiveRoots { get; } = new();

        /// <summary>Set to make the live-parent walk report a fault.</summary>
        public bool LiveParentFault { get; set; }

        /// <summary>How many times the invoice gate read the invoice.</summary>
        public int InvoiceGateReads;

        public void Reset()
        {
            CreateFault = null;
            lock (_documents) _documents.Clear();
            Requesters.Clear();
            DocumentReads.Clear();
            RequesterFault = null;
            RequesterFaults.Clear();
            Interlocked.Exchange(ref RequesterReads, 0);
            ServiceRequestInvoices.Clear();
            ServiceRequestInvoiceFault = null;
            Interlocked.Exchange(ref ServiceRequestInvoiceReads, 0);
            InvoiceParents.Clear();
            InvoiceWorkAssignments.Clear();
            ListWithUnsetLinks = false;
            InvoiceFault = null;
            Interlocked.Exchange(ref InvoiceReads, 0);
            InvoiceAgreements.Clear();
            RootIsSecure.Clear();
            SecureFlagFault = null;
            LiveRoots.Clear();
            LiveParentFault = false;
            Interlocked.Exchange(ref InvoiceGateReads, 0);
        }

        // The invoice row as the gate reads it: the same parents as GetInvoiceParentsAsync, plus its agreement.
        public override Task<IReadOnlyDictionary<string, object?>> GetInvoiceLookupsAsync(
            Guid invoiceId, IReadOnlyCollection<string> lookups, CancellationToken ct = default)
        {
            Interlocked.Increment(ref InvoiceGateReads);
            if (InvoiceFault is { } fault)
                throw fault;
            if (!InvoiceParents.TryGetValue(invoiceId, out var parents))
                throw new RecordNotFoundException("sprk_invoice", invoiceId);

            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (parents.MatterId is { } matter && lookups.Contains("sprk_matter")) row["sprk_matter"] = matter;
            if (parents.ProjectId is { } project && lookups.Contains("sprk_project")) row["sprk_project"] = project;
            if (InvoiceAgreements.TryGetValue(invoiceId, out var agreement) && lookups.Contains("sprk_regardingagreement"))
                row["sprk_regardingagreement"] = agreement;
            if (InvoiceWorkAssignments.TryGetValue(invoiceId, out var workAssignment) && lookups.Contains("sprk_regardingworkassignment"))
                row["sprk_regardingworkassignment"] = workAssignment;
            return Task.FromResult<IReadOnlyDictionary<string, object?>>(row);
        }

        public override Task<NonSecureRootsRead> GetNonSecureRootsAsync(
            IReadOnlyCollection<(ExternalGrantRootType Root, Guid Id)> roots, CancellationToken ct = default)
        {
            if (SecureFlagFault is { } fault)
                throw fault;
            return Task.FromResult(new NonSecureRootsRead(
                roots.Where(r => RootIsSecure.TryGetValue(r, out var secure) && !secure).ToHashSet()));
        }

        public override Task<LiveParentRootsRead> GetLiveParentRootsAsync(
            IReadOnlyCollection<(string Table, Guid Id)> parents, CancellationToken ct = default)
        {
            var resolved = new Dictionary<(string Table, Guid Id), IReadOnlyList<(ExternalGrantRootType Root, Guid Id)>>();
            if (!LiveParentFault)
            {
                foreach (var parent in parents)
                {
                    if (LiveRoots.TryGetValue(parent, out var roots))
                        resolved[parent] = roots;
                }
            }

            return Task.FromResult(new LiveParentRootsRead(resolved, LiveParentFault));
        }

        public override Task<(Guid? MatterId, Guid? ProjectId, Guid? WorkAssignmentId)?> GetInvoiceParentsAsync(
            Guid invoiceId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref InvoiceReads);
            if (InvoiceFault is { } fault)
                throw fault;
            return Task.FromResult(InvoiceParents.TryGetValue(invoiceId, out var parents)
                ? (parents.MatterId, parents.ProjectId,
                    InvoiceWorkAssignments.TryGetValue(invoiceId, out var workAssignment) ? workAssignment : (Guid?)null)
                : ((Guid? MatterId, Guid? ProjectId, Guid? WorkAssignmentId)?)null);
        }

        /// <summary>
        /// The stored document as the container resolver reads a <c>sprk_document</c> row: each parent lookup the REAL
        /// builder bound, its owning business unit, and the field-secured copy of its item id (written by the same create).
        /// </summary>
        public Entity DocumentEntity(Guid documentId, Guid owningBusinessUnit)
        {
            var stored = Documents.Single(d => d.Id == documentId);
            var row = new Entity("sprk_document", documentId)
            {
                ["owningbusinessunit"] = new EntityReference("businessunit", owningBusinessUnit),
                [DocumentPointerBinding.BoundItemIdColumn] = stored.ItemId,
            };

            foreach (var kind in Enum.GetValues<DocumentParentKind>())
            {
                if (ParentOf(stored, kind) is { } parentId)
                {
                    var binding = GetDocumentParentBinding(kind);
                    row[binding.LookupAttribute] = new EntityReference(binding.EntityLogicalName, parentId);
                }
            }

            return row;
        }

        /// <summary>Seeds a document filed to <paramref name="parentId"/> through <paramref name="kind"/>'s lookup, stamped as
        /// created by <paramref name="creator"/> when one is given (#3433).</summary>
        public Guid Seed(DocumentParentKind kind, Guid parentId, string name, string driveId, string itemId, CallerPrincipal? creator = null)
        {
            var payload = BuildDocumentCreatePayload(kind, parentId,
                new ExternalUploadedFilePointers(driveId, itemId, name, 3, null), RecordOwnershipResolverDouble.DefaultTeamId);
            if (creator is not null)
                StampCreator(payload, creator);
            var id = Guid.NewGuid();
            lock (_documents) _documents.Add(new StoredDocument(id, name, driveId, itemId, payload, creator));
            return id;
        }

        /// <summary>D-58 (#3744): files an already-seeded document under one more parent too, through that parent type's own bind
        /// (as staff filing it under another record would), so it lists under both.</summary>
        public void AlsoFile(Guid documentId, DocumentParentKind kind, Guid parentId)
        {
            var binding = GetDocumentParentBinding(kind);
            lock (_documents)
            {
                var index = _documents.FindIndex(d => d.Id == documentId);
                var payload = new Dictionary<string, object?>(_documents[index].Payload)
                {
                    [binding.BindKey] = $"/{binding.EntitySet}({parentId})",
                };
                _documents[index] = _documents[index] with { Payload = payload };
            }
        }

        /// <summary>D-58 (#3744): the delete-own facts of a stored row, parsed by the PRODUCTION <see cref="ParseDeleteTarget"/>
        /// (review F2, item 4) over the columns the real list read selects: its creator stamps and every parent it is filed under.
        /// The list's typed-row mapping onto that parse is pinned per parent column in <c>ExternalDataServiceTests</c>.</summary>
        private static DeleteTarget DeleteTargetOf(StoredDocument d) => ParseDeleteTarget(DeletableKind.Document, RawRowOf(d));

        /// <summary>D-58 review F1: the multi-root rule input the real list read decides the row on, built by the production
        /// <see cref="DocumentRootLinks.RuleInput"/> over the same columns and the live roots <see cref="LiveRoots"/> resolves.</summary>
        private ChildRowRoots RuleRootsOf(StoredDocument d)
        {
            var row = RawRowOf(d);
            var live = new LiveParentRoots(
                ExternalMultiRootRule.LiveParentsOf("sprk_document", row)
                    .Where(p => Guid.TryParse(p.LookupValue, out _))
                    .Select(p => (Table: p.Table.ToLowerInvariant(), Id: Guid.Parse(p.LookupValue!)))
                    .Where(p => LiveRoots.ContainsKey(p))
                    .Distinct()
                    .ToDictionary(p => p, p => LiveRoots[p]),
                isComplete: true, faulted: false);
            return DocumentRootLinks.From(row).RuleInput(live);
        }

        /// <summary>The Web API row of a stored document as the list read selects it: every root, live-parent, invoice-link and
        /// delete-parent lookup column (an explicit null when not filed there) and the creator stamps.</summary>
        private static Dictionary<string, JsonElement> RawRowOf(StoredDocument d)
        {
            var row = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var nil = JsonSerializer.SerializeToElement<string?>(null);
            foreach (var column in GetDeletableBinding(DeletableKind.Document).Parents.Select(p => p.LookupValueAttribute)
                         .Concat(InvoiceLinks.LinkColumnsOf("sprk_document").Select(c => $"_{c}_value"))
                         .Concat(DocumentRootLinks.SelectColumns)
                         .Concat(ExternalMultiRootRule.LiveParentSelect("sprk_document")))
                row[column] = nil;
            foreach (var kind in Enum.GetValues<DocumentParentKind>())
            {
                if (ParentOf(d, kind) is { } parent)
                    row[GetDocumentParentBinding(kind).LookupValueAttribute] = JsonSerializer.SerializeToElement(parent.ToString("D"));
            }

            row["_sprk_createdbyperson_value"] = JsonSerializer.SerializeToElement(d.Creator?.SystemUserId?.ToString("D"));
            row["_sprk_createdbycontact_value"] = JsonSerializer.SerializeToElement(
                d.Creator is { SystemUserId: null } contact ? contact.ContactId.ToString("D") : null);
            return row;
        }

        public (string DriveId, string ItemId) PointersOf(Guid documentId)
        {
            var row = Documents.Single(d => d.Id == documentId);
            return (row.DriveId, row.ItemId);
        }

        private static Guid? ParentOf(StoredDocument row, DocumentParentKind kind)
        {
            var binding = GetDocumentParentBinding(kind);
            return row.Payload.TryGetValue(binding.BindKey, out var bind)
                   && bind is string path
                   && path.StartsWith($"/{binding.EntitySet}(", StringComparison.Ordinal)
                   && Guid.TryParse(path[(binding.EntitySet.Length + 2)..^1], out var id)
                ? id
                : null;
        }

        public override Task<ExternalCollectionResponse<ExternalDocumentDto>> GetDocumentsAsync(
            DocumentParentKind parentKind, Guid parentId, CallerPrincipal caller, CancellationToken ct = default)
        {
            DocumentReads.Enqueue($"list:{parentKind}:{parentId}");
            return Task.FromResult(new ExternalCollectionResponse<ExternalDocumentDto>
            {
                Value = Documents.Where(d => ParentOf(d, parentKind) == parentId)
                    // Task 130-0 fix round 2 (K1): a row's links are always set (the invoices it is filed under, as read); unset links hide the row.
                    .Select(d => ListWithUnsetLinks
                        ? new ExternalDocumentDto { SprkDocumentid = d.Id.ToString(), SprkName = d.Name }
                        : new ExternalDocumentDto
                        {
                            SprkDocumentid = d.Id.ToString(),
                            SprkName = d.Name,
                            // As the real read maps them (MapDocument): the invoice columns of the row, so a row filed under an
                            // invoice lists WITH that invoice among its links (the page filter then asks the predicate about it).
                            InvoiceLinks = InvoiceLinksOf("sprk_document", RawRowOf(d)),
                            // #3433: the creator stamps the real read selects, as StampCreator wrote them (a systemuser's person
                            // stamp, else the contact's).
                            SprkCreatedbypersonValue = d.Creator?.SystemUserId?.ToString(),
                            SprkCreatedbycontactValue = d.Creator is { SystemUserId: null } contact ? contact.ContactId.ToString() : null,
                            // D-58 (#3744): the delete-own facts the real read parses from the same columns.
                            DeleteTarget = DeleteTargetOf(d),
                            RuleRoots = RuleRootsOf(d),
                        })
                    .ToList(),
            });
        }

        // Every document here is filed to ONE parent (the builder binds one), so it has no other root link: the every-root
        // rule (task 039 fix round) has nothing to refuse. Documents with several roots are
        // ExternalMultiRootDocumentRouteTests, over the real service.
        public override Task<DocumentScopeRead> GetDocumentParentAndNameAsync(
            DocumentParentKind parentKind, Guid documentId, CancellationToken ct = default)
        {
            DocumentReads.Enqueue($"scope:{parentKind}:{documentId}");
            var row = Documents.SingleOrDefault(d => d.Id == documentId);
            return Task.FromResult(row is null
                ? DocumentScopeRead.Absent
                : new DocumentScopeRead(ParentOf(row, parentKind), row.Name, NoLinks)
                {
                    IsEmailFile = EmailArchives.ContainsKey(documentId) || PortalEmailFile.IsEmailName(row.Name),
                });
        }

        /// <summary>The documents flagged as an archived email (<c>sprk_isemailarchive</c>), as the real read answers it.</summary>
        public ConcurrentDictionary<Guid, bool> EmailArchives { get; } = new();

        /// <summary>
        /// Task 130-0 fix round 3: the roots of a document read that selected every invoice link column and found none set (an explicit
        /// null each, as the Web API answers a selected lookup that is not set). A <c>default</c> would carry no row, which reads as an
        /// unread link (never visible).
        /// </summary>
        public static DocumentRootLinks NoLinks { get; } = new DocumentRootLinks(null, null, null, null, null, null)
        {
            // Fix round 3c: and every live-parent lookup column as an explicit null (an absent one reads as unreadable).
            Row = InvoiceLinks.LinkColumnsOf("sprk_document").Select(c => $"_{c}_value")
                .Concat(ExternalMultiRootRule.LiveParentSelect("sprk_document"))
                // Fix round 3f: and the document narrowing's columns (the own Access Permission too), each an explicit null.
                .Concat(ExternalDocumentNarrowing.SelectColumns)
                // F3b fix round 1: and every filing edge column the invoice ancestor walk follows, each an explicit null (not filed).
                .Concat(InvoiceLinks.ParentValueColumnsOf("sprk_document"))
                .Distinct()
                .ToDictionary(c => c, _ => System.Text.Json.JsonSerializer.SerializeToElement<object?>(null)),
        };

        // The real seam's body without the transport: build the payload, stamp it (task 030), store it.
        public override Task<ExternalDocumentDto> CreateDocumentAsync(
            DocumentParentKind parentKind, Guid parentId, ExternalUploadedFilePointers pointers, Guid owningTeamId,
            CallerPrincipal creator, CancellationToken ct = default)
        {
            if (CreateFault is { } fault)
                throw fault;

            var payload = BuildDocumentCreatePayload(parentKind, parentId, pointers, owningTeamId);
            StampCreator(payload, creator);
            var id = Guid.NewGuid();
            lock (_documents) _documents.Add(new StoredDocument(id, pointers.FileName, pointers.DriveId, pointers.ItemId, payload, creator));
            return Task.FromResult(new ExternalDocumentDto { SprkDocumentid = id.ToString(), SprkName = pointers.FileName });
        }

        public override Task<Guid?> GetServiceRequestRequesterAsync(Guid serviceRequestId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref RequesterReads);
            if (RequesterFault is { } fault)
                throw fault;
            if (RequesterFaults.TryGetValue(serviceRequestId, out var oneFault))
                throw oneFault;
            return Task.FromResult(Requesters.TryGetValue(serviceRequestId, out var requester) ? requester : (Guid?)null);
        }

        public override Task<Guid[]> GetServiceRequestInvoiceLinksAsync(Guid serviceRequestId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref ServiceRequestInvoiceReads);
            if (ServiceRequestInvoiceFault is { } fault)
                throw fault;
            return Task.FromResult(ServiceRequestInvoices.TryGetValue(serviceRequestId, out var links) ? links : Array.Empty<Guid>());
        }

        internal sealed class TestCredential : TokenCredential
        {
            public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken ct) =>
                new("stub-token", DateTimeOffset.UtcNow.AddHours(1));

            public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken ct) =>
                new(new AccessToken("stub-token", DateTimeOffset.UtcNow.AddHours(1)));
        }
    }
}
