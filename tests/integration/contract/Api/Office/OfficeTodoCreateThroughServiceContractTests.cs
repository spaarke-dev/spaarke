using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using EntityReference = Microsoft.Xrm.Sdk.EntityReference;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// field-mapping-server-write-path-r1 task 030a (spec FR-18, NFR-07): <c>POST /api/office/todo</c> creates through the ONE server
/// create (<c>RecordCreationService</c>) as the caller, and its refusals keep the route's existing codes.
/// </summary>
/// <remarks>
/// <para>What is pinned: one app-only create through the service and none through <c>IGenericEntityService.CreateAsync</c>; the
/// caller identified by WhoAmI under their own token; the owner from the resolver; field mapping from the matter the To Do is
/// filed under, fill-only. The refusals, each with nothing written: a record the request names that the caller may not
/// AppendTo, or that no longer exists, is the route filter's ONE uniform body (403 OFFICE_009,
/// <c>source_record_inaccessible</c>), byte for byte, so "denied" and "not found" stay indistinguishable; no owner is 403
/// OFFICE_022; an I-1 stamp that cannot be derived is the route's generic 403 OFFICE_010.</para>
/// <para>The host is <see cref="TodoRegardingTestWebAppFactory"/>, whose caller's Dataverse and app-only create are
/// <see cref="OfficeTodoRecordCreationHost"/>'s.</para>
/// </remarks>
public class OfficeTodoCreateThroughServiceContractTests
    : SharedHostTest<TodoRegardingSharedHost>, IClassFixture<TodoRegardingSharedHost>
{
    // bff-test-host-sharing-r1 task 022: one host for the class (TodoRegardingSharedHost); every test arranges on the fixture after
    // the reset it runs before each test. The route filter's own refusal (FilterDenialBodyAsync) is read from the same host through
    // its optional probe override, where it used to build a second host of another factory.
    public OfficeTodoCreateThroughServiceContractTests(TodoRegardingSharedHost fixture)
        : base(fixture)
    {
    }

    private const string Route = "/api/office/todo";

    [Fact]
    public async Task Post_Todo_UnderAMatter_IsOneAppOnlyCreateThroughTheUnifiedCreate_AsTheCaller()
    {
        var factory = Fixture;
        var matterId = Guid.NewGuid();

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Review red-lines",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var (table, id, _) = factory.RecordCreation.Capture.Attempts.Should().ContainSingle(
            "the service makes ONE app-only create").Subject;
        table.Should().Be("sprk_todo");
        (await response.Content.ReadFromJsonAsync<CreateTodoResponse>())!.TodoId.Should().Be(id);
        factory.GenericCreates.Should().BeEmpty("the To Do is no longer created through IGenericEntityService.CreateAsync");
        factory.RecordCreation.CallerDataverse.Requests.Should().Contain("WhoAmI()",
            "the caller is identified under their own token (ADR-028)");

        var created = factory.CreatedEntities.Should().ContainSingle().Subject;
        created.GetAttributeValue<EntityReference>("sprk_regardingmatter")!.Id.Should().Be(matterId);
        created.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(
            new EntityReference("team", RecordOwnershipResolverDouble.DefaultTeamId));
    }

    [Fact]
    public async Task Post_Todo_UnderAMatterWithAProfile_TakesTheMattersValue_FillOnly_ReadAsTheCaller()
    {
        var factory = Fixture;
        var matterId = Guid.NewGuid();
        var matter = new Entity("sprk_matter", matterId)
        {
            ["sprk_matterdescription"] = "From the matter",
            ["sprk_mattername"] = "Acme v. Beta",
        };
        factory.SourceRows[("sprk_matter", matterId)] = matter;
        factory.RecordCreation.CallerReadableRows[matterId] = matter;
        factory.RecordCreation.FieldMappings
            .Setup(m => m.GetFieldMappingProfileWithRulesAsync("sprk_matter", "sprk_todo", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FieldMappingProfileEntity
            {
                Name = "Matter to To Do",
                SourceEntity = "sprk_matter",
                TargetEntity = "sprk_todo",
                IsActive = true,
                Rules =
                [
                    Rule("sprk_matterdescription", "sprk_description", CreateTimeFieldMapping.FieldTypeMemo, order: 0),
                    Rule("sprk_mattername", "sprk_name", CreateTimeFieldMapping.FieldTypeText, order: 1),
                ],
            });

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "What the user typed",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = factory.CreatedEntities.Should().ContainSingle().Subject;
        created.GetAttributeValue<string>("sprk_description").Should().Be("From the matter",
            "FR-18: the Matter to To Do profile fills the column the user left empty");
        created.GetAttributeValue<string>("sprk_name").Should().Be("What the user typed", "FR-02: fill-only, the user's value wins");
    }

    /// <summary>
    /// Assigned To order (owner-confirmed 2026-11-06): the user's explicit choice, then the value a field-mapping profile fills,
    /// then the user's own linked contact. Mapped beats the caller default.
    /// </summary>
    [Fact]
    public async Task Post_Todo_NoAssignee_AMappedAssignedTo_BeatsTheCallersOwnContact()
    {
        var factory = Fixture;
        var (matterId, mappedContactId, callerContactId) = ArrangeAssignedToProfile(factory);

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Assignee from the profile",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        factory.CreatedEntities.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("sprk_assignedto")
            .Should().BeEquivalentTo(new EntityReference("contact", mappedContactId),
                "no assignee was chosen, so the profile's value outranks the caller's own contact");
        mappedContactId.Should().NotBe(callerContactId);
    }

    /// <summary>The user's explicit assignee beats both the mapped value and the caller's own contact.</summary>
    [Fact]
    public async Task Post_Todo_AnExplicitAssignee_BeatsTheMappedValue_AndTheCallersOwnContact()
    {
        var factory = Fixture;
        var (matterId, mappedContactId, callerContactId) = ArrangeAssignedToProfile(factory);
        var explicitContactId = Guid.NewGuid();

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Assignee the user chose",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
            AssignedToContactId = explicitContactId,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        factory.CreatedEntities.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("sprk_assignedto")
            .Should().BeEquivalentTo(new EntityReference("contact", explicitContactId),
                "the user's explicit choice is first in the order");
        new[] { mappedContactId, callerContactId }.Should().NotContain(explicitContactId);
    }

    /// <summary>K3: the typed pair path. The record-type search answers the matter's catalog row, so the To Do carries the pair's type.</summary>
    [Fact]
    public async Task Post_Todo_UnderAMatter_WhenTheRecordTypeResolves_CarriesTheTypedPair()
    {
        var factory = Fixture;
        factory.UseRegardingRecordType(RecordTypeCatalogSetup.MatterTypeId);
        var matterId = Guid.NewGuid();

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Typed pair",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
            RegardingRecordName = "Acme v. Beta",
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = factory.CreatedEntities.Should().ContainSingle().Subject;
        created.GetAttributeValue<EntityReference>("sprk_regardingrecordtype")!.Id.Should().Be(RecordTypeCatalogSetup.MatterTypeId);
        created.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(matterId.ToString());
        created.GetAttributeValue<EntityReference>("sprk_regardingmatter")!.Id.Should().Be(matterId);
    }

    /// <summary>K3: a caller who may not AppendTo the record type the typed pair names gets the uniform refusal; nothing is written.</summary>
    [Fact]
    public async Task Post_Todo_UnderAMatter_WhenTheCallerLacksAppendToOnTheRecordType_IsTheUniformRefusal_AndNothingIsCreated()
    {
        var factory = Fixture;
        factory.UseRegardingRecordType(RecordTypeCatalogSetup.MatterTypeId);
        factory.RecordCreation.CallerDataverse.Held.Remove("prvAppendTosprk_RecordType_Ref");

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Record type not usable",
            RegardingEntityType = "Matter",
            RegardingRecordId = Guid.NewGuid(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await NormalizeAsync(response)).Should().Be(await FilterDenialBodyAsync(), "the uniform body, identical for every denial");
        AssertNothingCreated(factory);
    }

    /// <summary>
    /// K3: the record type row is also READ as the caller (the pair's type is checked before anything is written). A catalog row the
    /// caller cannot read is a refusal too: the uniform 403, nothing written.
    /// </summary>
    [Fact]
    public async Task Post_Todo_UnderAMatter_WhenTheCallerCannotReadTheRecordTypeRow_IsRefused_AndNothingIsCreated()
    {
        var factory = Fixture;
        factory.UseRegardingRecordType(RecordTypeCatalogSetup.MatterTypeId);
        factory.RecordCreation.CallerDataverse.Unreadable.Add(("sprk_recordtype_ref", RecordTypeCatalogSetup.MatterTypeId));

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Record type row unreadable",
            RegardingEntityType = "Matter",
            RegardingRecordId = Guid.NewGuid(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await NormalizeAsync(response)).Should().Be(await FilterDenialBodyAsync(), "the uniform body, identical for every denial");
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_Todo_ARegardingRecordTheCallerMayNotAppendTo_IsTheFiltersUniformRefusal_AndNothingIsCreated()
    {
        var matterId = Guid.NewGuid();
        var (status, body) = await PostAsync(world => world.NoAppendTo.Add(("sprk_matter", matterId)), new CreateTodoRequest
        {
            Name = "Not mine to file under",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
        });

        status.Should().Be(HttpStatusCode.Forbidden);
        body.Should().Be(await FilterDenialBodyAsync(), "the service's refusal is the route filter's ONE body, byte for byte");
        AssertNothingCreated(Fixture);
    }

    [Fact]
    public async Task Post_Todo_ARegardingRecordThatNoLongerExists_IsRefusedExactlyAsADeniedOne()
    {
        var matterId = Guid.NewGuid();
        var (status, body) = await PostAsync(world => world.Missing.Add(("sprk_matter", matterId)), new CreateTodoRequest
        {
            Name = "Filed under a deleted matter",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
        });

        status.Should().Be(HttpStatusCode.Forbidden);
        body.Should().Be(await FilterDenialBodyAsync(), "a caller must not learn whether the record exists");
        AssertNothingCreated(Fixture);
    }

    [Theory]
    [InlineData("sprk_document")]
    [InlineData("sprk_communication")]
    [InlineData("contact")]
    public async Task Post_Todo_ACarrierOrAssigneeTheCallerMayNotAppendTo_IsTheFiltersUniformRefusal_AndNothingIsCreated(string table)
    {
        var recordId = Guid.NewGuid();
        var request = new CreateTodoRequest
        {
            Name = "Names a record the caller may not use",
            DocumentId = table == "sprk_document" ? recordId : null,
            CommunicationId = table == "sprk_communication" ? recordId : null,
            AssignedToContactId = table == "contact" ? recordId : null,
        };

        var (status, body) = await PostAsync(world => world.NoAppendTo.Add((table, recordId)), request);

        status.Should().Be(HttpStatusCode.Forbidden);
        body.Should().Be(await FilterDenialBodyAsync());
        AssertNothingCreated(Fixture);
    }

    [Fact]
    public async Task Post_Todo_WhenNoOwnerResolves_IsOffice022_AndNothingIsCreated()
    {
        var factory = Fixture;
        factory.Ownership.TeamId = null;

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Nobody owns this",
            RegardingEntityType = "Matter",
            RegardingRecordId = Guid.NewGuid(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("errorCode").GetString().Should().Be("OFFICE_022");
        json.RootElement.GetProperty("detail").GetString().Should().Be(
            "The To Do could not be assigned an owner from the item it is filed to, so it was not created. "
            + "Check that the item still exists and that you can open it.");
        AssertNothingCreated(factory);
    }

    [Fact]
    public async Task Post_Todo_WhenTheStampCannotBeDerived_IsTheGenericOffice010_AndNothingIsCreated()
    {
        // Invoice is child-class: its stamp is read app-only, and this host's read of an invoice faults.
        var factory = Fixture;

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Stamp unavailable",
            RegardingEntityType = "Invoice",
            RegardingRecordId = Guid.NewGuid(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("errorCode").GetString().Should().Be("OFFICE_010");
        AssertNothingCreated(factory);
    }

    /// <summary>
    /// Fix round 2: a check that faulted (here the I-1 stamp read) is TRANSIENT. The route keeps 403 OFFICE_010, but its detail
    /// tells the user to try again instead of the generic "Failed to create the To Do.", and carries none of the fault.
    /// </summary>
    [Fact]
    public async Task Post_Todo_WhenACheckFaults_IsOffice010_WithTheTryAgainDetail_AndNothingIsCreated()
    {
        var factory = Fixture;

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "Stamp read faults",
            RegardingEntityType = "Invoice",
            RegardingRecordId = Guid.NewGuid(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("errorCode").GetString().Should().Be("OFFICE_010");
        json.RootElement.GetProperty("title").GetString().Should().Be("Cannot Create Entity");
        json.RootElement.GetProperty("detail").GetString().Should().Be(
            "The To Do could not be created right now, and nothing was saved. Try again in a moment. "
            + "If it keeps failing, contact your administrator.");
        AssertNothingCreated(factory);
    }

    /// <summary>Control: a refusal a retry would not clear keeps the route's generic detail.</summary>
    [Fact]
    public async Task Post_Todo_WhenTheCallerMayNotCreateToDos_IsTheGenericOffice010_NotTheTryAgainDetail()
    {
        var factory = Fixture;
        factory.RecordCreation.CallerDataverse.Held.Remove("prvCreatesprk_Todo");

        var response = await factory.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
        {
            Name = "No create right",
            RegardingEntityType = "Matter",
            RegardingRecordId = Guid.NewGuid(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("errorCode").GetString().Should().Be("OFFICE_010");
        json.RootElement.GetProperty("detail").GetString().Should().Be("Failed to create the To Do.");
        AssertNothingCreated(factory);
    }

    /// <summary>
    /// The one refusal detail also covers the assignee case, without naming any record (one string for every denial).
    /// </summary>
    [Fact]
    public void TheUniformRefusalDetail_AlsoAdvisesChoosingADifferentAssignee_AndNamesNoRecord()
    {
        Sprk.Bff.Api.Api.Filters.TodoSourceAccessFilter.DeniedDetail.Should().Be(
            "You do not have permission to create a To Do against one or more of the records it refers to, "
            + "or those records are not available. Open the record you want the To Do filed against and try "
            + "again, ask its owner to share it with you, or choose a different person to assign it to.");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A caller with a linked contact, and a Matter to To Do profile that copies a matter contact into Assigned To: the three
    /// candidates for the column (explicit, mapped, the caller's own).
    /// </summary>
    private static (Guid MatterId, Guid MappedContactId, Guid CallerContactId) ArrangeAssignedToProfile(TodoRegardingTestWebAppFactory factory)
    {
        var matterId = Guid.NewGuid();
        var mappedContactId = Guid.NewGuid();
        var callerContactId = Guid.NewGuid();
        var callerSystemUserId = Guid.NewGuid();

        factory.CallerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sprk.Bff.Api.Services.Ai.Context.CallerSystemUserResolution.Resolved(callerSystemUserId.ToString("D")));
        factory.Identity
            .Setup(i => i.ResolveAsync(callerSystemUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Sprk.Bff.Api.Services.Ai.Membership.Models.PersonIdentity(callerSystemUserId, ContactId: callerContactId));

        var matter = new Entity("sprk_matter", matterId) { ["sprk_primarycontact"] = new EntityReference("contact", mappedContactId) };
        factory.SourceRows[("sprk_matter", matterId)] = matter;
        factory.RecordCreation.CallerReadableRows[matterId] = matter;
        factory.RecordCreation.FieldMappings
            .Setup(m => m.GetFieldMappingProfileWithRulesAsync("sprk_matter", "sprk_todo", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FieldMappingProfileEntity
            {
                Name = "Matter to To Do",
                SourceEntity = "sprk_matter",
                TargetEntity = "sprk_todo",
                IsActive = true,
                Rules =
                [
                    new FieldMappingRuleEntity
                    {
                        Name = "primary contact to assigned to",
                        SourceField = "sprk_primarycontact",
                        SourceFieldType = CreateTimeFieldMapping.FieldTypeLookup,
                        TargetField = "sprk_assignedto",
                        TargetFieldType = CreateTimeFieldMapping.FieldTypeLookup,
                        MappingType = CreateTimeFieldMapping.MappingTypeCopy,
                        ExecutionOrder = 0,
                        IsActive = true,
                    },
                ],
            });
        return (matterId, mappedContactId, callerContactId);
    }

    private async Task<(HttpStatusCode Status, string Body)> PostAsync(
        Action<OfficeCallerDataverseDouble> arrange, CreateTodoRequest request)
    {
        var factory = Fixture;
        arrange(factory.RecordCreation.CallerDataverse);
        var response = await factory.CreateClient().PostAsJsonAsync(Route, request);
        return (response.StatusCode, await NormalizeAsync(response));
    }

    /// <summary>
    /// The route filter's own refusal of a record the caller cannot read (the filter denies; the service is not reached). It is asked
    /// of this host with a probe that denies every record: the same real filter chain answers, as it did on the source-access host.
    /// The override is lifted again before the caller's test goes on.
    /// </summary>
    private async Task<string> FilterDenialBodyAsync()
    {
        Fixture.Probe.Set(new DenyEveryRecordProbe());
        try
        {
            var response = await Fixture.CreateClient().PostAsJsonAsync(Route, new CreateTodoRequest
            {
                Name = "Unreadable",
                RegardingEntityType = "Matter",
                RegardingRecordId = Guid.NewGuid(),
            });
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var body = await NormalizeAsync(response);
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("errorCode").GetString().Should().Be("OFFICE_009");
            json.RootElement.GetProperty("reasonCode").GetString().Should().Be("source_record_inaccessible");
            return body;
        }
        finally
        {
            Fixture.Probe.Reset();
        }
    }

    /// <summary>A caller-rights probe on which the caller holds no right on any record (the answer Dataverse gives for "denied" and "not found").</summary>
    private sealed class DenyEveryRecordProbe : CallerRecordAccessProbe
    {
        public DenyEveryRecordProbe()
            : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
        {
        }

        public override Task<Spaarke.Dataverse.AccessRights> GetCallerRightsAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
            => Task.FromResult(Spaarke.Dataverse.AccessRights.None);
    }

    private static void AssertNothingCreated(TodoRegardingTestWebAppFactory factory)
    {
        factory.RecordCreation.Capture.Attempts.Should().BeEmpty("a refused create writes nothing");
        factory.GenericCreates.Should().BeEmpty();
    }

    /// <summary>The body with the per-request correlation id blanked (it is not record-derived).</summary>
    private static async Task<string> NormalizeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        return Regex.Replace(body, "\"correlationId\"\\s*:\\s*\"[^\"]*\"", "\"correlationId\":\"<normalized>\"");
    }

    private static FieldMappingRuleEntity Rule(string source, string target, int targetType, int order) => new()
    {
        Name = $"{source} to {target}",
        SourceField = source,
        TargetField = target,
        TargetFieldType = targetType,
        MappingType = CreateTimeFieldMapping.MappingTypeCopy,
        ExecutionOrder = order,
        IsActive = true,
    };
}
