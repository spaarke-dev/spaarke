using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using EntityReference = Microsoft.Xrm.Sdk.EntityReference;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// HTTP contract for <c>POST /api/office/quickcreate/matter</c> after spaarkeai-word-add-in-r1 task 030 (FR-13):
/// the Matter path runs through <c>RecordCreationService</c> — a load-bearing owner, business-unit defaults, the
/// matter-type lookup and the Field Mapping Framework — behind <c>QuickCreateSourceAccessFilter</c>. It never writes
/// <c>sprk_matternumber</c>: the platform's autonumber assigns it (<c>MAT-{SEQNUM:6}</c>, task 076, interim until the
/// numbering function), so the service leaves it out, retries a create the number's alternate key refuses, and warns when
/// the created matter came back without a number. It never rejects a missing, empty or unknown matter type.
/// </summary>
/// <remarks>
/// The REAL pipeline runs end to end (routing, OfficeAuthFilter, the source-access filter, the handler,
/// OfficeService, RecordCreationService, CreateTimeFieldMapping). Only the Dataverse boundary
/// (<see cref="IGenericEntityService"/>, <see cref="IFieldMappingDataverseService"/>), the caller → systemuser resolver,
/// and the OBO rights probe (its designated virtual seam) are substituted — configured LOCALLY in
/// <see cref="OfficeQuickCreateTestWebAppFactory"/>, so the shared <see cref="OfficeTestWebAppFactory"/> is untouched.
/// "No row created" is asserted as "neither <see cref="IGenericEntityService.CreateAsync"/> nor the creation service's write
/// (<see cref="IFieldMappingDataverseService.UpdateRecordFieldsAsync"/>) was called" (task 018b).
/// </remarks>
public class OfficeQuickCreateContractTests
    : SharedHostTest<OfficeQuickCreateSharedHost>, IClassFixture<OfficeQuickCreateSharedHost>
{
    // bff-test-host-sharing-r1 task 020: one host for the class. The fixture starts every test from the defaults a new factory had
    // (fresh mocks and caller doubles, the three default privileges, a fresh ownership double, empty caches), so a test arranges
    // through `factory` exactly as it did with a host of its own.
    public OfficeQuickCreateContractTests(OfficeQuickCreateSharedHost fixture)
        : base(fixture)
    {
    }

    private const string Route = "/api/office/quickcreate/matter";

    private static readonly Guid OwnerId = Guid.Parse("7d0e8a41-3b5c-4f2e-9a10-5c2b7e4f1a01");
    /// <summary>Task 080: every quick-created record is owned by the caller's business-unit DEFAULT OWNER TEAM (the factory's <see cref="RecordOwnershipResolverDouble"/>), never by the caller.</summary>
    private static readonly EntityReference OwnerTeam = new("team", RecordOwnershipResolverDouble.DefaultTeamId);
    private static readonly Guid MatterTypeId = Guid.Parse("b2c4e6a8-1d3f-4a5b-8c7d-9e0f1a2b3c01");
    private static readonly Guid BusinessUnitId = Guid.Parse("cb15f587-baa0-f111-aaac-000d3a99d1d7");
    private static readonly Guid SearchIndexId = Guid.Parse("fdcc183b-8b71-f111-ab0d-7ced8ddc4cc6");
    private static readonly Guid SourceProjectId = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c01");
    private static readonly Guid AccountId = Guid.Parse("9f8e7d6c-5b4a-4c3d-8e2f-1a0b9c8d7e01");

    /// <summary>The number the platform's autonumber gives the created matter (task 076).</summary>
    private const string PlatformNumber = "MAT-000042";

    // ── Happy path ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_Matter_WithMatterType_Returns201_SetsTypeAndOwner_NoSearchIndex_AndLeavesTheNumberToThePlatform()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeMatterTypeExists(factory);
        ArrangeBusinessUnit(factory);
        var created = CaptureCreate(factory);

        // Upper-case input — binding to Guid canonicalizes it, so the lookup carries the bare lower-case id (ADR-044).
        // (Brace-wrapped registry format is not accepted by System.Text.Json's Guid binding at all.)
        var response = await factory.CreateClient().PostAsJsonAsync(Route, new
        {
            name = "  Acme v. Globex  ",
            description = "From Word",
            matterTypeId = MatterTypeId.ToString("D").ToUpperInvariant(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var json = await ReadJsonAsync(response);
        json.GetProperty("id").GetString().Should().Be(created.Writes.Single().Id.ToString("D"), "the id of the row the create wrote");
        json.GetProperty("entityType").GetString().Should().Be("Matter");
        json.GetProperty("logicalName").GetString().Should().Be("sprk_matter");
        json.GetProperty("name").GetString().Should().Be("Acme v. Globex");
        json.TryGetProperty("number", out _).Should().BeFalse("the response does not carry the number; the platform assigns it on create");
        json.TryGetProperty("warnings", out _).Should().BeFalse("a fully specified create has nothing to warn about");

        var matter = created.Entity!;
        matter.GetAttributeValue<EntityReference>("sprk_mattertype").Should().BeEquivalentTo(new EntityReference("sprk_mattertype_ref", MatterTypeId));
        matter.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(OwnerTeam);
        matter.GetAttributeValue<string>("sprk_mattername").Should().Be("Acme v. Globex");
        matter.GetAttributeValue<string>("sprk_matterdescription").Should().Be("From Word");
        matter.Contains("sprk_searchindexname").Should().BeFalse("the index follows the content type, not the unit (task 041)");
        matter.Contains("sprk_ai_search_index").Should().BeFalse("the index follows the content type, not the unit (task 041)");
        AssertNumberLeftToThePlatform(matter);
        matter.Contains("sprk_containerid").Should().BeFalse("the container is derived server-side, never stamped on create (task 076 W1)");
    }

    // ── Matter type: never a rejection (owner decision 2026-09-11) ──────────────────────────────────────

    [Fact]
    public async Task Post_Matter_NameOnly_Returns201_NotA400_OwnedByCallersTeam_AndWarnsAboutTheType()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        var created = CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new { name = "Name Only Matter" });

        response.StatusCode.Should().Be(HttpStatusCode.Created, "a missing matter type is never a rejection");
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Warnings.Should().ContainSingle(w => w.Contains("No matter type was supplied"));
        created.Entity!.Contains("sprk_mattertype").Should().BeFalse();
        AssertNumberLeftToThePlatform(created.Entity);
        created.Entity.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(OwnerTeam);
    }

    [Fact]
    public async Task Post_Matter_WithEmptyGuidMatterType_IsTreatedAsNoType_Returns201()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        var created = CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(
            Route, new QuickCreateRequest { Name = "Empty Type", MatterTypeId = Guid.Empty });

        response.StatusCode.Should().Be(HttpStatusCode.Created, "Guid.Empty is a client's 'unset', not a malformed request");
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Warnings.Should().ContainSingle(w => w.Contains("No matter type was supplied"));
        created.Entity!.Contains("sprk_mattertype").Should().BeFalse();
        factory.Entities.Verify(
            e => e.RetrieveAsync("sprk_mattertype_ref", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never, "there is no type to look up");
        factory.CallerDataverse.Requests.Should().NotContain(r => r.Contains("sprk_mattertype_ref"),
            "there is no type to look up, as the caller either");
    }

    [Fact]
    public async Task Post_Matter_WithUnknownMatterType_Returns201_WithoutTheType_AndWarns()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        factory.CallerDataverse.Missing.Add(("sprk_mattertype_ref", MatterTypeId)); // the caller's read of the type: 404
        var created = CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(
            Route, new QuickCreateRequest { Name = "Ghost Type", MatterTypeId = MatterTypeId });

        response.StatusCode.Should().Be(HttpStatusCode.Created, "an unknown type is treated like a missing one — never a 400 or 500");
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        // 018a K-3: the service's one reference-drop text (the same words for "not found" and "not permitted").
        body!.Warnings.Should().ContainSingle(w => w == UnusableMatterTypeWarning);
        created.Entity!.Contains("sprk_mattertype").Should().BeFalse("a dangling lookup would fail the whole create");
        created.Entity.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(OwnerTeam);
        created.Writes.Should().ContainSingle();
    }

    [Fact]
    public async Task Post_Matter_WhenTheTypeCheckFails_CreatesWithoutTheType_AndWarnsDistinctly()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        factory.CallerDataverse.Fault = path => path.StartsWith($"sprk_mattertype_refs({MatterTypeId:D})", StringComparison.Ordinal)
            ? new TimeoutException("dataverse slow")
            : null;
        var created = CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(
            Route, new QuickCreateRequest { Name = "Transient Check", MatterTypeId = MatterTypeId });

        response.StatusCode.Should().Be(HttpStatusCode.Created, "the optional type never fails the create");
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Warnings.Should().ContainSingle(w => w.Contains("could not be checked"))
            .And.NotContain(w => w.Contains("was not found"), "an unanswered check is reported distinctly from a missing type");
        created.Entity!.Contains("sprk_mattertype").Should().BeFalse("an unverified lookup that dangled would fault the whole create");
        created.Entity.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(OwnerTeam);
    }

    // ── Field mapping ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_Matter_WithSourceContextAndProfile_AppliesEveryRule_ButNeverTheProtectedFields()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeMatterTypeExists(factory);
        ArrangeBusinessUnit(factory);
        ArrangeSourceRights(factory, AccessRights.Read);
        var created = CaptureCreate(factory);
        ArrangeProfile(factory,
            Rule("copy-text", "sprk_clientreference", 0, "sprk_clientreference", 0, mappingType: 0, order: 1),
            Rule("copy-lookup", "sprk_client", 1, "sprk_client", 1, mappingType: 0, order: 2),
            Rule("default-option", "", 0, "sprk_billingstatus", 2, mappingType: 1, order: 3, defaultValue: "3"),
            Rule("template", "", 0, "sprk_matternotes", 6, mappingType: 3, order: 4,
                expression: "Opened from {sprk_projectname} ({sprk_notonsource})"),
            Rule("number-default", "", 0, "sprk_matternumber", 0, mappingType: 1, order: 5, defaultValue: "HACK-000001"),
            Rule("number-copy", "sprk_projectnumber", 0, "sprk_matternumber", 0, mappingType: 0, order: 6),
            Rule("number-template-mis-cased", "", 0, "  SPRK_MatterNumber ", 0, mappingType: 3, order: 7,
                expression: "X-{sprk_projectnumber}"),
            Rule("number-concat", "", 0, "sprk_matternumber", 0, mappingType: 2, order: 8, expression: "{sprk_projectnumber}"),
            Rule("owner-copy", "sprk_client", 1, "ownerid", 1, mappingType: 0, order: 9),
            Rule("container-default", "", 0, "sprk_containerid", 0, mappingType: 1, order: 10, defaultValue: "b!shared"));
        var requestedColumns = ArrangeSource(factory, new Entity("sprk_project", SourceProjectId)
        {
            ["sprk_clientreference"] = "ACME-REF",
            ["sprk_client"] = new EntityReference("account", AccountId),
            ["sprk_projectname"] = "Acme Project",
            ["sprk_projectnumber"] = "PRJ-000123",
        });

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest
        {
            Name = "Acme Supply Agreement",
            MatterTypeId = MatterTypeId,
            SourceEntityType = "sprk_project",
            SourceRecordId = SourceProjectId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();

        // One source read spanning every Copy field and every placeholder, plus the source's owner and secure flag (the
        // mapping-source rule's own columns, read in the same request).
        requestedColumns.Single().Should().BeEquivalentTo(
            "sprk_clientreference", "sprk_client", "sprk_projectname", "sprk_notonsource", "sprk_projectnumber",
            "ownerid", "sprk_issecure", "sprk_accesspermission"); // task 022b: the Restricted-source check reads the source's access permission in the same request

        var matter = created.Entity!;
        matter.GetAttributeValue<string>("sprk_clientreference").Should().Be("ACME-REF");
        matter.GetAttributeValue<EntityReference>("sprk_client").Should().BeEquivalentTo(new EntityReference("account", AccountId));
        matter.GetAttributeValue<OptionSetValue>("sprk_billingstatus").Value.Should().Be(3);
        matter.GetAttributeValue<string>("sprk_matternotes").Should().Be("Opened from Acme Project ()");

        // The protected attributes: never sent on create, whatever the profile says — Default, Copy, Template,
        // Concat, and a mis-cased, padded target alike.
        AssertNumberLeftToThePlatform(matter);
        matter.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(OwnerTeam);
        matter.Contains("sprk_containerid").Should().BeFalse();

        body!.Warnings.Should().NotBeNull();
        body.Warnings!.Count(w => w.Contains("sprk_matternumber", StringComparison.OrdinalIgnoreCase)).Should().Be(4);
        body.Warnings.Should().Contain(w => w.Contains("ownerid"))
            .And.Contain(w => w.Contains("sprk_containerid"))
            .And.Contain(w => w.Contains("sprk_notonsource"));
    }

    [Fact]
    public async Task Post_Matter_WithTypeSetOnlyByFieldMapping_CarriesTheMappedType()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        ArrangeSourceRights(factory, AccessRights.Read);
        var created = CaptureCreate(factory);
        ArrangeProfile(factory, Rule("copy-type", "sprk_mattertype", 1, "sprk_mattertype", 1, mappingType: 0, order: 1));
        ArrangeSource(factory, new Entity("sprk_project", SourceProjectId)
        {
            ["sprk_mattertype"] = new EntityReference("sprk_mattertype_ref", MatterTypeId),
        });

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest
        {
            Name = "Mapped Type Matter",
            SourceEntityType = "sprk_project",
            SourceRecordId = SourceProjectId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Warnings.Should().BeNull("the type arrived through mapping, so nothing is missing");
        created.Entity!.GetAttributeValue<EntityReference>("sprk_mattertype").Id.Should().Be(MatterTypeId);
        AssertNumberLeftToThePlatform(created.Entity);
    }

    [Fact]
    public async Task Post_Matter_WhenMappingWritesANonMatterTypeValue_KeepsTheRequestedType()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeMatterTypeExists(factory);
        ArrangeBusinessUnit(factory);
        ArrangeSourceRights(factory, AccessRights.Read);
        var created = CaptureCreate(factory);
        ArrangeProfile(factory, Rule("bad-type", "sprk_client", 1, "sprk_mattertype", 1, mappingType: 0, order: 1));
        ArrangeSource(factory, new Entity("sprk_project", SourceProjectId)
        {
            ["sprk_client"] = new EntityReference("account", AccountId),
        });

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest
        {
            Name = "Bad Mapped Type",
            MatterTypeId = MatterTypeId,
            SourceEntityType = "sprk_project",
            SourceRecordId = SourceProjectId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        // Fill-only (ruling 1, 2026-10-21): the requested type wins, so the mapped value is never written or reverted.
        (body!.Warnings ?? Array.Empty<string>()).Should().NotContain(w => w.Contains("not a matter type"));
        created.Entity!.GetAttributeValue<EntityReference>("sprk_mattertype")
            .Should().BeEquivalentTo(new EntityReference("sprk_mattertype_ref", MatterTypeId),
                "a non-matter-type value would fail the whole create, so the requested type is kept");
    }

    [Fact]
    public async Task Post_Matter_WhenMappingWritesANonMatterTypeValue_AndNoTypeWasRequested_RemovesIt()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        ArrangeSourceRights(factory, AccessRights.Read);
        var created = CaptureCreate(factory);
        ArrangeProfile(factory, Rule("bad-type", "sprk_client", 1, "sprk_mattertype", 1, mappingType: 0, order: 1));
        ArrangeSource(factory, new Entity("sprk_project", SourceProjectId)
        {
            ["sprk_client"] = new EntityReference("account", AccountId),
        });

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest
        {
            Name = "Bad Mapped Type, No Request",
            SourceEntityType = "sprk_project",
            SourceRecordId = SourceProjectId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Warnings.Should().Contain(
                w => w.StartsWith("The mapped value for 'sprk_mattertype' was not written", StringComparison.Ordinal),
                "the mapped reference to another table is dropped (mapped_value_dropped)")
            .And.Contain(w => w.Contains("No matter type was supplied"));
        created.Entity!.Contains("sprk_mattertype").Should().BeFalse("a non-matter-type value would fail the whole create");
    }

    [Fact]
    public async Task Post_Matter_WhenMappingBlanksTheName_KeepsTheRequestedName()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeMatterTypeExists(factory);
        ArrangeBusinessUnit(factory);
        ArrangeSourceRights(factory, AccessRights.Read);
        var created = CaptureCreate(factory);
        ArrangeProfile(factory, Rule("blank-name", "", 0, "sprk_mattername", 0, mappingType: 3, order: 1, expression: "{sprk_notonsource}"));
        ArrangeSource(factory, new Entity("sprk_project", SourceProjectId));

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest
        {
            Name = "Requested Name",
            MatterTypeId = MatterTypeId,
            SourceEntityType = "sprk_project",
            SourceRecordId = SourceProjectId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Name.Should().Be("Requested Name");
        created.Entity!.GetAttributeValue<string>("sprk_mattername").Should().Be("Requested Name");
        (body.Warnings ?? Array.Empty<string>()).Should().NotContain(w => w.Contains("name you entered was kept"),
            "fill-only never replaces the caller's name, so there is nothing to restore");
    }

    [Fact]
    public async Task Post_Matter_WithSourceContextButNoProfile_IsAGracefulNoOp_AndStillCreatesWithOwner()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeMatterTypeExists(factory);
        ArrangeBusinessUnit(factory);
        ArrangeSourceRights(factory, AccessRights.Read);
        var created = CaptureCreate(factory);
        factory.FieldMappings
            .Setup(m => m.GetFieldMappingProfileWithRulesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((FieldMappingProfileEntity?)null);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest
        {
            Name = "No Profile Matter",
            MatterTypeId = MatterTypeId,
            SourceEntityType = "sprk_project",
            SourceRecordId = SourceProjectId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Warnings.Should().BeNull("a missing profile is a silent no-op");
        created.Entity!.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(OwnerTeam);
        created.Entity.GetAttributeValue<EntityReference>("sprk_mattertype").Id.Should().Be(MatterTypeId);
        factory.Entities.Verify(
            e => e.RetrieveAsync("sprk_project", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never, "with no profile there is nothing to read from the source record");
    }

    // ── Negative: authentication / authorization ────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_Matter_WhenUnauthenticated_Returns401_AndCreatesNothing()
    {
        var factory = Fixture;
        CaptureCreate(factory);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Unauthenticated", "true");

        var response = await client.PostAsJsonAsync(Route, new QuickCreateRequest { Name = "Anon", MatterTypeId = MatterTypeId });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_Matter_WhenCallerCannotReadTheSourceRecord_Returns403_ReadsNothing_AndCreatesNothing()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeSourceRights(factory, AccessRights.AppendTo); // holds rights, but not Read
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, SourceContextRequest("Someone Else's Project", "sprk_project"));

        await AssertSourceDeniedAsync(factory, response, "insufficient_rights");
    }

    [Fact]
    public async Task Post_Matter_WhenSourceRecordTypeCannotBeAuthorized_Returns403_WithoutAskingForRights()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, SourceContextRequest("Unmapped Type", "sprk_secretthing"));

        await AssertSourceDeniedAsync(factory, response, "entity_type_not_authorizable");
        factory.AccessProbe.Verify(
            p => p.GetCallerRightsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("sprk_secretthing", "the caller's value is logged, not echoed");
    }

    [Fact]
    public async Task Post_Matter_WhenTheRightsProbeThrows_Returns403_FailClosed()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        factory.AccessProbe
            .Setup(p => p.GetCallerRightsAsync(It.IsAny<string>(), "sprk_projects", SourceProjectId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("dataverse unreachable"));
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, SourceContextRequest("Probe Throws", "sprk_project"));

        await AssertSourceDeniedAsync(factory, response, "access_check_failed");
    }

    [Fact]
    public async Task Post_Matter_WhenCallerHasNoDataverseUser_Returns403_AndCreatesNothing()
    {
        var factory = Fixture;
        factory.CallerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(
            Route, new QuickCreateRequest { Name = "Orphan", MatterTypeId = MatterTypeId });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadProblemAsync(response)).Should().ContainKey("errorCode").WhoseValue.Should().Be("owner_unresolved");
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_Matter_WhenTheCallersTeamCannotBeResolved_Returns403_AndCreatesNothingAppOwned()
    {
        // Task 080: a RESOLVED caller whose business unit yields no default owner team. Creating the matter anyway
        // would leave it owned by the app user in the ROOT business unit — unreadable by the caller who made it.
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        factory.Ownership.TeamId = null;
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(
            Route, new QuickCreateRequest { Name = "No Team", MatterTypeId = MatterTypeId });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadProblemAsync(response)).Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_022");
        AssertNothingCreated(factory);
        factory.Ownership.Requests.Should().ContainSingle()
            .Which.CallerSystemUserId.Should().Be(OwnerId, "a new matter is filed against nothing, so the caller's unit decides");
    }

    // ── uac-r2 task 166 (S-69, owner G5): the TARGET table's Create privilege ─────────────────────────────

    /// <summary>
    /// The live privilege names (spaarkedev1 <c>privileges</c>, read-only 2026-10-03). A typo would make the probe ask
    /// about a privilege nobody holds and every quick-create of that type would 403.
    /// </summary>
    [Theory]
    [InlineData("matter", "prvCreatesprk_Matter")]
    [InlineData("project", "prvCreatesprk_Project")]
    public void CreatePrivilegeFor_IsTheLiveDataversePrivilegeName(string entityType, string privilege)
    {
        QuickCreateFieldRequirements.TryParse(entityType, out var parsed).Should().BeTrue();
        Sprk.Bff.Api.Api.Filters.QuickCreateSourceAccessFilter.CreatePrivilegeFor(parsed).Should().Be(privilege);
    }

    [Theory]
    [InlineData("account")]
    [InlineData("contact")]
    public void CreatePrivilegeFor_TypesThisRouteNeverCreates_AskNoPrivilege(string entityType)
    {
        QuickCreateFieldRequirements.TryParse(entityType, out var parsed).Should().BeTrue();
        Sprk.Bff.Api.Api.Filters.QuickCreateSourceAccessFilter.CreatePrivilegeFor(parsed).Should().BeNull();
    }

    [Theory]
    [InlineData("matter", "prvCreatesprk_Matter")]
    [InlineData("project", "prvCreatesprk_Project")]
    public async Task Post_QuickCreate_WhenTheCallerLacksTheTablesCreatePrivilege_Returns403_AndCreatesNothing(
        string entityType, string privilege)
    {
        var factory = Fixture;
        factory.HeldPrivileges.Remove(privilege);
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(
            $"/api/office/quickcreate/{entityType}", new QuickCreateRequest { Name = "No create privilege" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var problem = await ReadProblemAsync(response);
        problem.Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_009");
        problem.Should().ContainKey("reasonCode").WhoseValue.Should().Be("insufficient_privilege");
        factory.PrivilegeQuestions.Should().Equal(new[] { privilege }, "asked AS THE CALLER, by its exact live name");
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_QuickCreate_WhenThePrivilegeCheckThrows_FailsClosed_AndCreatesNothing()
    {
        var factory = Fixture;
        factory.AccessProbe
            .Setup(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("RetrieveUserSetOfPrivilegesByNames unavailable"));
        ArrangeResolvedCaller(factory);
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest { Name = "Fault" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadProblemAsync(response)).Should().ContainKey("reasonCode").WhoseValue.Should().Be("insufficient_privilege");
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_Matter_AnUnreadableSourceIsRefusedFirst_AndNoPrivilegeIsAsked()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeSourceRights(factory, AccessRights.AppendTo); // not Read
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, SourceContextRequest("Source first", "sprk_project"));

        await AssertSourceDeniedAsync(factory, response, "insufficient_rights");
        factory.PrivilegeQuestions.Should().BeEmpty("the source half (task 030) runs first and is unchanged");
    }

    /// <summary>
    /// uac-r2 task 166 r1 (verifier item 22): a caller with NO bearer token is refused at the route. The factory's
    /// default seam ignores the token, so here the privilege question is answered by the REAL probe (CallBase), whose
    /// rule is "no token, no privilege" — proving the filter hands the probe the caller's own (absent) token rather
    /// than anything that could stand in for it, and that the absence denies.
    /// </summary>
    [Theory]
    [InlineData("matter")]
    [InlineData("project")]
    public async Task Post_QuickCreate_WithNoBearerToken_Returns403_AndCreatesNothing(string entityType)
    {
        var factory = Fixture;
        var tokensSeen = new List<string?>();
        factory.AccessProbe
            .Setup(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string? token, string _, CancellationToken _) => tokensSeen.Add(token))
            .CallBase();
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        CaptureCreate(factory);

        var client = factory.CreateClient(); // TestAuthHandler authenticates WITHOUT a bearer token
        var response = await client.PostAsJsonAsync(
            $"/api/office/quickcreate/{entityType}", new QuickCreateRequest { Name = "No token" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var problem = await ReadProblemAsync(response);
        problem.Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_009");
        problem.Should().ContainKey("reasonCode").WhoseValue.Should().Be("insufficient_privilege");
        tokensSeen.Should().ContainSingle().Which.Should().BeNull("the filter forwards the CALLER's token, and there is none");
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_QuickCreate_ForwardsTheCallersOwnBearerTokenToThePrivilegeQuestion()
    {
        var factory = Fixture;
        var tokensSeen = new List<string?>();
        factory.AccessProbe
            .Setup(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string? token, string _, CancellationToken _) => tokensSeen.Add(token))
            .ReturnsAsync(false);
        ArrangeResolvedCaller(factory);
        CaptureCreate(factory);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token-166");
        var response = await client.PostAsJsonAsync(Route, new QuickCreateRequest { Name = "Token forwarded" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        tokensSeen.Should().Equal(new[] { "caller-token-166" }, "the question is asked AS THE CALLER");
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_QuickCreate_OfAnInvalidEntityType_AsksNoPrivilege_AndKeepsTheHandlers400()
    {
        var factory = Fixture;
        factory.HeldPrivileges.Clear();
        ArrangeResolvedCaller(factory);
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(
            "/api/office/quickcreate/notatype", new QuickCreateRequest { Name = "Not a type" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the handler's existing answer is unchanged");
        (await ReadProblemAsync(response)).Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_002");
        factory.PrivilegeQuestions.Should().BeEmpty("an unparseable type names no table, so no privilege is asked");
        AssertNothingCreated(factory);
    }

    [Theory]
    [InlineData("account")]
    [InlineData("contact")]
    public async Task Post_QuickCreate_OfATypeThisRouteNeverCreates_AsksNoPrivilege(string entityType)
    {
        var factory = Fixture;
        factory.HeldPrivileges.Clear();
        ArrangeResolvedCaller(factory);

        await factory.CreateClient().PostAsJsonAsync(
            $"/api/office/quickcreate/{entityType}", new QuickCreateRequest { Name = "Not created here" });

        factory.PrivilegeQuestions.Should().BeEmpty();
        AssertNothingCreated(factory);
    }

    // ── Negative: validation ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Post_Matter_WithBlankName_Returns400ProblemDetails_AndCreatesNothing(string name)
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest { Name = name });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await ReadProblemAsync(response)).Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_007");
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_Matter_WithHalfASourceContext_Returns400_AndCreatesNothing()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        CaptureCreate(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(
            Route, new QuickCreateRequest { Name = "Half Context", SourceRecordId = SourceProjectId });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        AssertNothingCreated(factory);
    }

    // ── Numbering: the platform's autonumber (task 076, interim until the numbering function) ─────────────

    [Fact]
    public async Task Post_Matter_WhenTheNumberKeyRefusesTheFirstCreate_RetriesOnce_AndStillSendsNoNumber_Returns201()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        var created = CaptureCreate(factory);
        created.FailAttempt = attempt => attempt == 1 ? NumberKeyViolation() : null;

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest { Name = "Collides Once", MatterTypeId = Guid.Empty });

        response.StatusCode.Should().Be(HttpStatusCode.Created, "a number typed in ahead of the sequence costs one retry, not the create");
        created.Attempts.Should().HaveCount(2);
        created.Attempts.ForEach(a => AssertNumberLeftToThePlatform(created.ToEntity(a.Table, a.Id, a.Fields))); // the retry too
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Id.Should().Be(created.Writes.Single().Id);
        body.Warnings.Should().NotContain(w => w.Contains("number"), "the retry got a number; nothing is missing");
    }

    [Fact]
    public async Task Post_Matter_WhenEveryNumberIsAlreadyHeld_Returns409_RecordNumberUnavailable_AfterThreeAttempts()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        var created = CaptureCreate(factory);
        created.FailAttempt = _ => NumberKeyViolation();

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest { Name = "Always Collides" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ReadProblemAsync(response)).Should().ContainKey("errorCode").WhoseValue.Should().Be("record_number_unavailable");
        created.Attempts.Should().HaveCount(3,
            "the attempts are bounded; a run of typed-ahead numbers is the operator's re-seed, not an endless loop");
        created.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Post_Matter_WhenTheCreateFaultsForAnotherReason_IsNotRetried()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeBusinessUnit(factory);
        var created = CaptureCreate(factory);
        created.FailAttempt = _ => new TimeoutException("dataverse slow");

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest { Name = "Timed Out" });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError, "unchanged: any other create fault propagates");
        created.Attempts.Should().ContainSingle("a timeout may have created the row; retrying it could create a second");
    }

    [Fact]
    public async Task Post_Matter_WhenTheCreatedMatterHasNoNumber_Returns201_AndWarnsThatItHasNoName()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeMatterTypeExists(factory);
        ArrangeBusinessUnit(factory);
        CaptureCreate(factory);
        ArrangeNumberReadBack(factory, null); // this environment has no autonumber on the column

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest { Name = "Unnumbered", MatterTypeId = MatterTypeId });

        response.StatusCode.Should().Be(HttpStatusCode.Created, "the record exists; the missing number is reported, not undone");
        var body = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        body!.Warnings.Should().ContainSingle(w => w.Contains("created without a number"));
    }

    [Fact]
    public async Task Post_Matter_WhenTheNumberCannotBeReadBack_Returns201_WithoutAWarning()
    {
        var factory = Fixture;
        ArrangeResolvedCaller(factory);
        ArrangeMatterTypeExists(factory);
        ArrangeBusinessUnit(factory);
        CaptureCreate(factory);
        factory.Entities
            .Setup(e => e.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse slow"));

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new QuickCreateRequest { Name = "Read Fails", MatterTypeId = MatterTypeId });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var json = await ReadJsonAsync(response);
        json.TryGetProperty("warnings", out _).Should().BeFalse("a failed read-back says nothing about the number, so it never alarms the user");
    }

    // ── Arrangement + assertion helpers ─────────────────────────────────────────────────────────────────

    private static QuickCreateRequest SourceContextRequest(string name, string sourceEntityType) => new()
    {
        Name = name,
        MatterTypeId = MatterTypeId,
        SourceEntityType = sourceEntityType,
        SourceRecordId = SourceProjectId,
    };

    /// <summary>
    /// No key on the create payload names the matter number, in any casing or padding: the platform's autonumber
    /// assigns it, and fills it ONLY when the create leaves it empty (measured live 2026-10-02), so a value sent here
    /// would pre-empt the sequence (task 076).
    /// </summary>
    private static void AssertNumberLeftToThePlatform(Entity matter)
        => matter.Attributes.Keys
            .Should().NotContain(key => string.Equals(key.Trim(), "sprk_matternumber", StringComparison.OrdinalIgnoreCase),
                "the platform's autonumber fills sprk_matternumber only when the create leaves it empty (task 076)");

    private static async Task AssertSourceDeniedAsync(
        OfficeQuickCreateTestWebAppFactory factory, HttpResponseMessage response, string reasonCode)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var problem = await ReadProblemAsync(response);
        problem.Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_009");
        problem.Should().ContainKey("reasonCode").WhoseValue.Should().Be(reasonCode);
        problem.Should().ContainKey("correlationId").WhoseValue.Should().NotBeNullOrEmpty();

        AssertNothingCreated(factory);
        factory.Entities.Verify(
            e => e.RetrieveAsync("sprk_project", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        factory.FieldMappings.Verify(
            m => m.GetFieldMappingProfileWithRulesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>No row: neither the old app-only create nor the creation service's step-11 write (task 018b).</summary>
    private static void AssertNothingCreated(OfficeQuickCreateTestWebAppFactory factory)
    {
        factory.Entities.Verify(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        factory.FieldMappings.Verify(
            m => m.UpdateRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(),
                It.IsAny<Guid?>()),
            Times.Never);
    }

    private static void ArrangeResolvedCaller(OfficeQuickCreateTestWebAppFactory factory)
        => factory.CallerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(OwnerId.ToString("D")));

    /// <summary>The type row the caller reads (task 018b: the reference is checked as the caller).</summary>
    private static void ArrangeMatterTypeExists(OfficeQuickCreateTestWebAppFactory factory)
        => factory.CallerDataverse.WithRow("sprk_mattertype_ref", MatterTypeId);

    /// <summary>The owning team's business unit and its search defaults (the service reads team → business unit, task 015).</summary>
    private static void ArrangeBusinessUnit(OfficeQuickCreateTestWebAppFactory factory)
    {
        factory.Entities
            .Setup(e => e.RetrieveAsync("team", OwnerTeam.Id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("team", OwnerTeam.Id) { ["businessunitid"] = new EntityReference("businessunit", BusinessUnitId) });

        factory.Entities
            .Setup(e => e.RetrieveAsync("businessunit", BusinessUnitId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("businessunit", BusinessUnitId)
            {
                ["sprk_searchindexname"] = "spaarke-files-index",
                ["sprk_ai_search_index"] = new EntityReference("sprk_aisearchindex", SearchIndexId),
            });
    }

    private static void ArrangeSourceRights(OfficeQuickCreateTestWebAppFactory factory, AccessRights rights)
        => factory.AccessProbe
            .Setup(p => p.GetCallerRightsAsync(It.IsAny<string>(), "sprk_projects", SourceProjectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights);

    private static void ArrangeProfile(OfficeQuickCreateTestWebAppFactory factory, params FieldMappingRuleEntity[] rules)
        => factory.FieldMappings
            .Setup(m => m.GetFieldMappingProfileWithRulesAsync("sprk_project", "sprk_matter", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FieldMappingProfileEntity
            {
                Id = Guid.NewGuid(),
                Name = "Project to Matter",
                SourceEntity = "sprk_project",
                TargetEntity = "sprk_matter",
                IsActive = true,
                Rules = rules.ToList(),
            });

    /// <summary>Arranges the source-record read and returns the column sets it was asked for (one entry per read).</summary>
    private static List<string[]> ArrangeSource(OfficeQuickCreateTestWebAppFactory factory, Entity source)
    {
        var requests = new List<string[]>();
        factory.Entities
            .Setup(e => e.RetrieveAsync("sprk_project", SourceProjectId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string[], CancellationToken>((_, _, columns, _) => requests.Add(columns))
            .ReturnsAsync(source.WithGate());
        return requests;
    }

    /// <summary>
    /// Captures the creation service's step-11 write (task 018b), and arranges the read-back of the created matter's number as
    /// the platform's autonumber would answer it (task 076), so every happy path exercises the "number assigned" branch.
    /// </summary>
    private static RecordCreationWriteCapture CaptureCreate(OfficeQuickCreateTestWebAppFactory factory)
    {
        var capture = factory.CaptureRecordCreationWrite();
        ArrangeNumberReadBack(factory, PlatformNumber);
        return capture;
    }

    /// <summary>
    /// The created matter's number as the read-back sees it; <see langword="null"/> = the column came back blank. Any id: the
    /// service picks the new record's id.
    /// </summary>
    private static void ArrangeNumberReadBack(OfficeQuickCreateTestWebAppFactory factory, string? number)
        => factory.Entities
            .Setup(e => e.RetrieveAsync(
                "sprk_matter", It.IsAny<Guid>(),
                It.Is<string[]>(columns => columns.Length == 1 && columns[0] == "sprk_matternumber"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) =>
                new Entity("sprk_matter", id) { ["sprk_matternumber"] = number });

    /// <summary>
    /// The alternate-key duplicate Dataverse raises when the platform's number is already held (live, 2026-10-02), as the
    /// creation service's Web API create-by-upsert receives it: a 412 Precondition Failed (task 018b).
    /// </summary>
    private static HttpRequestException NumberKeyViolation() => new(
        "Entity Key Matter Number (unique) violated. A record with the same value for Matter Number already exists.",
        inner: null, HttpStatusCode.PreconditionFailed);

    /// <summary>018a K-3: the service's words for an optional reference it did not write (not found, or not permitted).</summary>
    private const string UnusableMatterTypeWarning =
        "The value you chose for 'sprk_mattertype' was not written: it was not found, or you do not have permission to use it; "
        + "the matter was created without it.";

    private static FieldMappingRuleEntity Rule(
        string name, string sourceField, int sourceType, string targetField, int targetType,
        int mappingType, int order, string? defaultValue = null, string? expression = null) => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            SourceField = sourceField,
            SourceFieldType = sourceType,
            TargetField = targetField,
            TargetFieldType = targetType,
            MappingType = mappingType,
            ExecutionOrder = order,
            DefaultValue = defaultValue,
            Expression = expression,
            IsActive = true,
        };

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    /// <summary>The top-level string members of a ProblemDetails body (extensions are flattened to the root).</summary>
    private static async Task<Dictionary<string, string?>> ReadProblemAsync(HttpResponseMessage response)
    {
        var root = await ReadJsonAsync(response);
        return root.EnumerateObject()
            .Where(property => property.Value.ValueKind == JsonValueKind.String)
            .ToDictionary(property => property.Name, property => property.Value.GetString());
    }
}

/// <summary>
/// Office test host with the Dataverse boundary, the caller resolver and the OBO rights probe substituted, for the
/// quick-create contract. Inherits configuration, test auth and disabled rate limiting from
/// <see cref="OfficeTestWebAppFactory"/> without modifying it.
/// </summary>
/// <remarks>
/// <para><b>Two modes.</b> <c>new OfficeQuickCreateTestWebAppFactory()</c> is one host, one set of doubles, per test (unchanged for
/// every consumer that still builds one per test). The shared-host mode (bff-test-host-sharing-r1 task 020) is one host per test
/// class: a class takes <see cref="OfficeQuickCreateSharedHost"/> (or a fixture derived from this factory through the protected
/// <see cref="HostMode"/> constructor) as its <c>IClassFixture</c> and derives from <c>SharedHostTest&lt;TFixture&gt;</c>
/// (copy <c>OfficeQuickCreateContractTests</c>).</para>
/// <para><b>Reset before every test</b> (<see cref="SharedHostFixture.BeginTest"/>, called by <c>SharedHostTest</c>), so every test
/// starts as a per-test factory does: the four mocks are reset (setups and recorded invocations gone) and the defaults the
/// constructor applies are applied again; <see cref="PrivilegeQuestions"/> is emptied and <see cref="HeldPrivileges"/> holds the
/// three defaults again; <see cref="CallerRead"/> and <see cref="CallerDataverse"/> are new objects (they hold the test's rows,
/// switches and request log, and the host's registered <c>IDataverseUserClient</c> forwards to the current one). Through the base
/// factory (<see cref="OfficeTestWebAppFactory.EnableSharedHost"/>): the ownership double, the distributed cache and the memory
/// cache. Per-test identity needs no reset: the test auth handler reads it from each request.</para>
/// <para>The mocks stay the same objects for the life of the host: the host registers them once, and
/// <see cref="CallerRecordAccessProbe"/> is a class a slot cannot forward. Nothing a request starts outlives it (the owner
/// membership event is published inside the request, and the default publisher is a no-op).</para>
/// </remarks>
public class OfficeQuickCreateTestWebAppFactory : OfficeTestWebAppFactory, ISharedHostFixture
{
    /// <summary>Selects the shared-host mode in the protected constructor.</summary>
    public enum HostMode
    {
        /// <summary>One host for a test class; every test starts from the defaults (see the type remarks).</summary>
        Shared,
    }

    private static readonly string[] DefaultPrivileges = ["prvCreatesprk_Matter", "prvCreatesprk_Project", "prvCreatesprk_Invoice"];

    // Shared-host mode: the registered IDataverseUserClient forwards here. Never unset (not created through
    // SharedHostFixture.CreateSlot): every quick-create asks the caller's Dataverse, in every test.
    private readonly Slot<Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient>? _callerDataverseForwarder;

    /// <summary>The reset registry and overlap guard; used only in the shared-host mode.</summary>
    public SharedHostFixture SharedHost { get; }

    public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Loose);

    public Mock<IFieldMappingDataverseService> FieldMappings { get; } = new(MockBehavior.Loose);

    public Mock<ICallerSystemUserResolver> CallerResolver { get; } = new(MockBehavior.Loose);

    /// <summary>
    /// <see cref="CallerRecordAccessProbe.GetCallerRightsAsync"/> is the probe's designated virtual seam. Moq needs
    /// every constructor argument positionally; the last is the optional credential provider (absent in tests).
    /// </summary>
    public Mock<CallerRecordAccessProbe> AccessProbe { get; } = new(
        MockBehavior.Loose,
        new HttpClient(),
        new ConfigurationBuilder().Build(),
        NullLogger<CallerRecordAccessProbe>.Instance,
        null!, null!);

    /// <summary>Every Create-privilege question the quick-create filter asked, in order (uac-r2 task 166, S-69).</summary>
    public List<string> PrivilegeQuestions { get; } = new();

    /// <summary>
    /// The table Create privileges the caller holds. Defaults to the three quick-create creates (matter, project,
    /// invoice) so every pre-existing test keeps its meaning; a test removes one to model a caller without it.
    /// </summary>
    public HashSet<string> HeldPrivileges { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// #2188: the caller-context (OBO) read the creation service masks the mapping source through. Default: a caller who
    /// reads every column the app-only read returned, so every pre-existing test keeps its meaning; a test marks a column
    /// <see cref="MappingSourceCallerReadDouble.Secured"/> or fails the read to model field security or a fault.
    /// </summary>
    public MappingSourceCallerReadDouble CallerRead { get; private set; } = null!;

    /// <summary>
    /// Field mapping task 018b-1b: the caller's Dataverse as the host registers it. The #2188 mask read is answered by
    /// <see cref="CallerRead"/>, unchanged; the questions <c>RecordCreationService</c> asks as the caller are scripted from the
    /// suites' fixture world, with <c>WhoAmI()</c> naming the systemuser <see cref="CallerResolver"/> resolved. Anything else
    /// throws, naming the request.
    /// </summary>
    public OfficeCallerDataverseDouble CallerDataverse { get; private set; } = null!;

    /// <summary>
    /// Field mapping task 018b-1b: captures <c>RecordCreationService</c>'s step-11 write and views it as the SDK entity the old
    /// <c>IGenericEntityService.CreateAsync</c> capture held (<see cref="RecordCreationWriteCapture.Entity"/>).
    /// </summary>
    public RecordCreationWriteCapture CaptureRecordCreationWrite() => RecordCreationWriteCapture.Attach(FieldMappings, CallerDataverse);

    /// <summary>One host and one set of doubles for one test, as before bff-test-host-sharing-r1 task 020.</summary>
    public OfficeQuickCreateTestWebAppFactory()
    {
        SharedHost = new SharedHostFixture(GetType());
        ApplyDefaults();
    }

    /// <summary>
    /// The shared-host mode (see the type remarks): one host for every test of the class that takes the fixture. The constructor
    /// of a fixture derived from this factory calls it, and registers the slots of the seams it adds
    /// (<c>SharedHost.CreateSlot&lt;T&gt;()</c>), as <c>OfficeVersionSaveNarrowingHost</c> does.
    /// </summary>
    protected OfficeQuickCreateTestWebAppFactory(HostMode mode)
    {
        if (mode != HostMode.Shared)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "The shared-host constructor takes HostMode.Shared.");
        }

        SharedHost = new SharedHostFixture(GetType());
        _callerDataverseForwarder = new Slot<Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient>();
        ApplyDefaults();
        EnableSharedHost(SharedHost);
        SharedHost.Register(ResetDoubles);
    }

    /// <summary>Shared-host mode: back to what a new per-test factory holds, before every test.</summary>
    private void ResetDoubles()
    {
        Entities.Reset();
        FieldMappings.Reset();
        CallerResolver.Reset();
        AccessProbe.Reset();
        ApplyDefaults();
    }

    /// <summary>What a new factory holds: the defaults every pre-existing test relies on. Run by the constructor and, in shared-host mode, before every test.</summary>
    private void ApplyDefaults()
    {
        lock (PrivilegeQuestions)
        {
            PrivilegeQuestions.Clear();
        }

        HeldPrivileges.Clear();
        foreach (var privilege in DefaultPrivileges)
        {
            HeldPrivileges.Add(privilege);
        }

        CallerRead = MappingSourceCallerReadDouble.MirroringAppReads(Entities);
        CallerDataverse = new OfficeCallerDataverseDouble(CallerRead, ResolvedCaller);
        _callerDataverseForwarder?.Set(CallerDataverse);
        // #2191 K2: a project created from a matter or project is filed under it — the pair's type comes from the record-type
        // catalog, and the secure-root plan then reads that parent's flag. This host holds no matter or project rows, so the
        // parent read finds none and confers nothing (an ordinary create, as every pre-existing test here expects).
        Entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_matter" || q.EntityName == "sprk_project"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.EntityCollection());
        Entities.AnswersRecordTypeCatalog();

        // uac-r2 task 166 (S-69): the filter's second half asks the CALLER's table Create privilege through the
        // probe's virtual privilege seam. Answered from HeldPrivileges. (The Office test clients send no bearer
        // token — TestAuthHandler authenticates without one — so the seam does not model the real probe's
        // "no token = not held"; that rule is the real probe's own and is covered at the probe.)
        AccessProbe
            .Setup(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? _, string privilege, CancellationToken __) =>
            {
                lock (PrivilegeQuestions)
                {
                    PrivilegeQuestions.Add(privilege);
                }

                return HeldPrivileges.Contains(privilege);
            });
    }

    /// <summary>
    /// The systemuser the endpoint's resolver last resolved, read from the mock's recorded invocations (so it adds no call to
    /// it); <see langword="null"/> when none resolved.
    /// </summary>
    private Guid? ResolvedCaller()
    {
        var resolved = CallerResolver.Invocations.LastOrDefault(i => i.Method.Name == nameof(ICallerSystemUserResolver.ResolveAsync));
        return resolved?.ReturnValue is Task<CallerSystemUserResolution> { IsCompletedSuccessfully: true } task
               && task.Result is { IsResolved: true, SystemUserId: { } id }
               && Guid.TryParse(id, out var systemUserId)
            ? systemUserId
            : null;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGenericEntityService>();
            services.AddSingleton(Entities.Object);

            services.RemoveAll<IFieldMappingDataverseService>();
            services.AddSingleton(FieldMappings.Object);

            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddScoped(_ => CallerResolver.Object);

            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddSingleton(AccessProbe.Object);

            services.RemoveAll<Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient>();
            services.AddSingleton<Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient>(
                _callerDataverseForwarder is null ? CallerDataverse : _callerDataverseForwarder.Proxy);
        });
    }
}

/// <summary>
/// The class fixture of a test class that needs nothing beyond <see cref="OfficeQuickCreateTestWebAppFactory"/>'s shared-host mode.
/// xUnit builds a class fixture through its only public constructor, and the factory keeps its public per-test constructor for
/// the consumers that still build one host per test, so the shared mode is this type (or a derived fixture) — the same split as
/// <c>OfficeVersionSaveSharedHost</c>.
/// </summary>
public sealed class OfficeQuickCreateSharedHost : OfficeQuickCreateTestWebAppFactory
{
    public OfficeQuickCreateSharedHost()
        : base(HostMode.Shared)
    {
    }
}
