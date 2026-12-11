using System.Net;
using System.Net.Http.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using EntityReference = Microsoft.Xrm.Sdk.EntityReference;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// Contract tests for <c>POST /api/office/todo</c>'s FR-14 widening (spaarkeai-word-add-in-r1 task 035):
/// the document/communication "carrying" regarding, written alongside the existing record regarding, and
/// the single-slot ADR-024 resolver fields (<c>sprk_regardingrecordid</c> / <c>-name</c> / <c>-type</c>)
/// continuing to describe the RECORD, never the carrier — see
/// <c>projects/spaarkeai-word-add-in-r1/notes/035-todo-regarding-decision.md</c>.
/// </summary>
/// <remarks>
/// A SEPARATE test class + factory from the sibling <c>OfficeEndpointsContractTests.cs</c>, per this
/// task's boundary: that file is being appended to by another agent concurrently, and shared test
/// fixture/factory/auth-handler files must not be touched. <see cref="TodoRegardingTestWebAppFactory"/>
/// below subclasses the shared, public, override-able <see cref="OfficeTestWebAppFactory"/> (declared in
/// <c>OfficeEndpointsContractTests.cs</c>) and layers its own <see cref="IDataverseService"/> +
/// <see cref="CoreAncestorResolver"/> doubles on top — it does not modify that file.
/// </remarks>
[Trait("status", "repaired")]
public class OfficeTodoRegardingContractTests
    : SharedHostTest<TodoRegardingSharedHost>, IClassFixture<TodoRegardingSharedHost>
{
    // bff-test-host-sharing-r1 task 022: one host for the class (TodoRegardingSharedHost). Each test starts from the reset the
    // fixture runs before it (an empty capture, empty row tables, default doubles) and arranges on the fixture as it did on
    // its own host.
    public OfficeTodoRegardingContractTests(TodoRegardingSharedHost fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_WordDocumentAndMatterRegarding_WritesBothLookups_AndResolverFieldsDescribeTheMatter()
    {
        // Arrange — Word: a resolved sprk_document alongside the Matter the pane filed it to.
        var factory = Fixture;
        using var client = factory.CreateClient();

        var matterId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var request = new CreateTodoRequest
        {
            Name = "Review NDA red-lines",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
            RegardingRecordName = "Acme Corp — NDA",
            DocumentId = documentId,
            PriorityScore = 50,
            EffortScore = 50,
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        factory.CreatedEntities.Should().HaveCount(1);
        var entity = factory.CreatedEntities[0];

        // BOTH lookups written (constraint: "Setting only one when both are available is a defect").
        entity.GetAttributeValue<EntityReference>("sprk_regardingmatter").Should().NotBeNull();
        entity.GetAttributeValue<EntityReference>("sprk_regardingmatter")!.Id.Should().Be(matterId);
        entity.GetAttributeValue<EntityReference>("sprk_regardingdocument").Should().NotBeNull();
        entity.GetAttributeValue<EntityReference>("sprk_regardingdocument")!.Id.Should().Be(documentId);

        // Resolver fields describe the RECORD (the Matter), never the document.
        entity.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(matterId.ToString());
        entity.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("Acme Corp — NDA");
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_OutlookCommunicationAndProjectRegarding_WritesBothLookups_AndResolverFieldsDescribeTheProject()
    {
        // Arrange — Outlook: the filed sprk_communication alongside the Project the pane filed it to.
        var factory = Fixture;
        using var client = factory.CreateClient();

        var projectId = Guid.NewGuid();
        var communicationId = Guid.NewGuid();
        var request = new CreateTodoRequest
        {
            Name = "Follow up with counsel",
            RegardingEntityType = "Project",
            RegardingRecordId = projectId,
            RegardingRecordName = "Beta LLC — Renewal",
            CommunicationId = communicationId,
            PriorityScore = 50,
            EffortScore = 50,
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        factory.CreatedEntities.Should().HaveCount(1);
        var entity = factory.CreatedEntities[0];

        entity.GetAttributeValue<EntityReference>("sprk_regardingproject").Should().NotBeNull();
        entity.GetAttributeValue<EntityReference>("sprk_regardingproject")!.Id.Should().Be(projectId);
        entity.GetAttributeValue<EntityReference>("sprk_regardingcommunication").Should().NotBeNull();
        entity.GetAttributeValue<EntityReference>("sprk_regardingcommunication")!.Id.Should().Be(communicationId);

        entity.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(projectId.ToString());
        entity.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("Beta LLC — Renewal");
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_RecordOnly_NoDocumentOrCommunication_CreatesWithRecordRegardingOnly_NoError()
    {
        // Arrange — acceptance criterion 4: only a record known (no resolved document) — graceful, not an error.
        var factory = Fixture;
        using var client = factory.CreateClient();

        var matterId = Guid.NewGuid();
        var request = new CreateTodoRequest
        {
            Name = "Draft engagement letter",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
            PriorityScore = 50,
            EffortScore = 50,
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        factory.CreatedEntities.Should().HaveCount(1);
        var entity = factory.CreatedEntities[0];

        entity.GetAttributeValue<EntityReference>("sprk_regardingmatter")!.Id.Should().Be(matterId);
        entity.Contains("sprk_regardingdocument").Should().BeFalse();
        entity.Contains("sprk_regardingcommunication").Should().BeFalse();
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_WithARecordRegarding_WritesTheRecordUrlBesideTheIdAndName()
    {
        // field-mapping-server-write-path-r1 045c (gap G5, writer W11): the to-do's display columns follow its pair. The
        // writer already holds the table and the id, so the relative record URL (the format every other writer of the pair
        // uses, RegardingRecordType.BuildRecordUrl) is written with them, never left blank.
        var factory = Fixture;
        using var client = factory.CreateClient();

        var matterId = Guid.NewGuid();
        var request = new CreateTodoRequest
        {
            Name = "Draft engagement letter",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
            RegardingRecordName = "Acme Corp",
            PriorityScore = 50,
            EffortScore = 50,
        };

        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var entity = factory.CreatedEntities.Should().ContainSingle().Subject;
        entity.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(matterId.ToString());
        entity.GetAttributeValue<string>("sprk_regardingrecordurl")
            .Should().Be(RegardingRecordType.BuildRecordUrl("sprk_matter", matterId.ToString()));
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_WithOnlyACarrier_WritesNoRecordUrl()
    {
        // The URL describes the RECORD, like the id and the name: a to-do filed only to a document names no record, so no
        // URL is invented for the carrier.
        var factory = Fixture;
        using var client = factory.CreateClient();

        var request = new CreateTodoRequest
        {
            Name = "Review NDA red-lines",
            DocumentId = Guid.NewGuid(),
            PriorityScore = 50,
            EffortScore = 50,
        };

        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var entity = factory.CreatedEntities.Should().ContainSingle().Subject;
        entity.Contains("sprk_regardingrecordurl").Should().BeFalse();
        entity.Contains("sprk_regardingrecordid").Should().BeFalse();
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_WhenUnauthenticated_Returns401_AndCreatesNoRow()
    {
        // Arrange — negative case (acceptance criterion 6), extended beyond the sibling file's status-code-only
        // assertion to also prove no sprk_todo row is created.
        var factory = Fixture;
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Unauthenticated", "true");

        var request = new CreateTodoRequest
        {
            Name = "Should never be created",
            RegardingEntityType = "Matter",
            RegardingRecordId = Guid.NewGuid(),
            DocumentId = Guid.NewGuid(),
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        factory.CreatedEntities.Should().BeEmpty();
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_WithWhitespaceOnlyName_ReturnsValidationFailure_AndCreatesNoRow()
    {
        // Arrange — negative case (acceptance criterion 7): a validation failure, not an unhandled exception,
        // and (extended beyond the sibling file's assertion) no row created.
        var factory = Fixture;
        using var client = factory.CreateClient();

        var request = new CreateTodoRequest
        {
            Name = "   ",
            RegardingEntityType = "Matter",
            RegardingRecordId = Guid.NewGuid(),
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        factory.CreatedEntities.Should().BeEmpty();
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_WhenCoreAncestorStampFails_ReturnsFailure_AndCreatesNoRow()
    {
        // Arrange — the fail-closed core-ancestor stamp (OfficeService.CreateTodoAsync) MUST NOT be
        // softened to a warning. Invoice is CHILD-class (CoreAncestorResolver.ChildRecordEntities), so
        // deriving its stamp requires an IGenericEntityService.RetrieveAsync read — this factory's mock
        // throws for "sprk_invoice" on purpose so StampAsync's Error path is exercised without a real
        // Dataverse round-trip.
        var factory = Fixture;
        using var client = factory.CreateClient();

        var request = new CreateTodoRequest
        {
            Name = "Should not be created either",
            RegardingEntityType = "Invoice",
            RegardingRecordId = Guid.NewGuid(),
            DocumentId = Guid.NewGuid(),
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        // Assert — OfficeEndpoints.CreateTodoAsync maps a null service result to 403 (OFFICE_010).
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        factory.CreatedEntities.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------
    // unified-access-control-r2 task 173 (owner round 81, #1423): the owner's UAT. A To Do created through the Word add-in
    // on a document under a Restricted matter showed Standard; it now carries the matter's value in the create itself.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Post_OfficeCreateTodo_OnADocumentUnderARestrictedMatter_IsCreatedRestricted()
    {
        var factory = Fixture;
        using var client = factory.CreateClient();
        var matterId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        factory.CarrierRows[("sprk_document", documentId)] = new Entity("sprk_document", documentId)
        {
            ["sprk_matter"] = new EntityReference("sprk_matter", matterId),
        };
        factory.WalkRows[("sprk_document", documentId)] = factory.CarrierRows[("sprk_document", documentId)];
        factory.WalkRows[("sprk_matter", matterId)] = new Entity("sprk_matter", matterId)
        {
            ["sprk_accesspermission"] = new OptionSetValue(100000002),
        };

        var response = await client.PostAsJsonAsync("/api/office/todo", new CreateTodoRequest
        {
            Name = "Review the Restricted document",
            DocumentId = documentId,
            PriorityScore = 50,
            EffortScore = 50,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var entity = factory.CreatedEntities.Should().ContainSingle().Subject;
        entity.GetAttributeValue<OptionSetValue>("sprk_accesspermission")!.Value.Should().Be(100000002,
            "the To Do shows its matter's Restricted from the moment it exists (owner round 81)");
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_StandardRecordAndADocumentUnderARestrictedMatter_IsCreatedRestricted()
    {
        // The record regarding is stamped before the carrier is set; the value is computed again over both (verifier K2).
        var factory = Fixture;
        using var client = factory.CreateClient();
        var standardProject = Guid.NewGuid();
        var restrictedMatter = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        factory.CarrierRows[("sprk_document", documentId)] = new Entity("sprk_document", documentId)
        {
            ["sprk_matter"] = new EntityReference("sprk_matter", restrictedMatter),
        };
        factory.WalkRows[("sprk_document", documentId)] = factory.CarrierRows[("sprk_document", documentId)];
        factory.WalkRows[("sprk_project", standardProject)] = new Entity("sprk_project", standardProject)
        {
            ["sprk_accesspermission"] = new OptionSetValue(100000000),
        };
        factory.WalkRows[("sprk_matter", restrictedMatter)] = new Entity("sprk_matter", restrictedMatter)
        {
            ["sprk_accesspermission"] = new OptionSetValue(100000002),
        };

        var response = await client.PostAsJsonAsync("/api/office/todo", new CreateTodoRequest
        {
            Name = "Record and document",
            RegardingEntityType = "Project",
            RegardingRecordId = standardProject,
            DocumentId = documentId,
            PriorityScore = 50,
            EffortScore = 50,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        factory.CreatedEntities.Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>("sprk_accesspermission")!
            .Value.Should().Be(100000002, "the document's matter is the more restrictive parent");
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_WhenTheMatterCannotBeRead_IsStillCreated_WithoutAnAccessPermission()
    {
        // The value is display only: a parent the walk cannot read never fails the create, and no Standard is guessed.
        var factory = Fixture;
        using var client = factory.CreateClient();
        var matterId = Guid.NewGuid();
        factory.WalkRows[("sprk_project", Guid.NewGuid())] = new Entity("sprk_project"); // turns the column on; the matter read answers nothing

        var response = await client.PostAsJsonAsync("/api/office/todo", new CreateTodoRequest
        {
            Name = "Matter gone",
            RegardingEntityType = "Matter",
            RegardingRecordId = matterId,
            PriorityScore = 50,
            EffortScore = 50,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        factory.CreatedEntities.Should().ContainSingle().Which.Contains("sprk_accesspermission").Should().BeFalse();
    }

    // ---------------------------------------------------------------------------------------------
    // unified-access-control-r2 task 156, verifier round 1 item 8: a CARRIER-only To Do (no record regarding) is filed
    // under its carrier (CoreAncestorResolver.ClassifyStampSource rule 5) — so it is BORN with the carrier's root, not
    // born stale (its first upload answered container_ancestor_stale until a re-stamp landed).
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("sprk_document", "sprk_matter", "sprk_regardingmatter")]
    [InlineData("sprk_communication", "sprk_regardingproject", "sprk_regardingproject")]
    public async Task Post_OfficeCreateTodo_CarrierOnly_IsBornWithTheCarriersRoot_SoItIsNotStale(
        string carrierEntity, string carrierRootColumn, string stampColumn)
    {
        var factory = Fixture;
        using var client = factory.CreateClient();

        var carrierId = Guid.NewGuid();
        var rootId = Guid.NewGuid();
        var rootEntity = stampColumn == "sprk_regardingmatter" ? "sprk_matter" : "sprk_project";
        factory.CarrierRows[(carrierEntity, carrierId)] = new Entity(carrierEntity, carrierId)
        {
            [carrierRootColumn] = new EntityReference(rootEntity, rootId),
        };

        var request = new CreateTodoRequest
        {
            Name = "Follow up on what this came from",
            DocumentId = carrierEntity == "sprk_document" ? carrierId : null,
            CommunicationId = carrierEntity == "sprk_communication" ? carrierId : null,
            PriorityScore = 50,
            EffortScore = 50,
        };

        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var entity = factory.CreatedEntities.Should().ContainSingle().Subject;
        entity.GetAttributeValue<EntityReference>(stampColumn)!.Id.Should().Be(rootId,
            "the To Do is filed under its carrier, so it carries the carrier's root (C10 part 2) from the moment it exists");
        entity.Contains("sprk_regardingrecordid").Should().BeFalse("the pair describes a RECORD, never the carrier");

        // Fresh by the SAME rule the storage resolver and the reconciliation job apply: nothing to repair.
        var decision = CoreAncestorResolver.ClassifyStampSource(
            "sprk_todo", entity, CoreAncestorResolver.PartyRegardingColumnNames("sprk_todo"));
        decision.Kind.Should().Be(StampSourceKind.Source);
        decision.Source!.Intermediate.Should().Be(carrierEntity);
        CoreAncestorRestamper.PlanStamp(
                entity,
                CoreAncestorResolver.CarriableRootTypes(carrierEntity),
                [new CoreAncestorStamp(rootEntity, stampColumn, rootId)],
                CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute).ToHashSet(StringComparer.OrdinalIgnoreCase))
            .Should().BeNull("a copy equal to its source's live root is not stale — the first upload resolves");
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_DocumentAndEmailCarriers_NoRecord_StampsNothing()
    {
        // Two carriers and no record: nothing says which one the To Do is filed under (rule 5 → AmbiguousSource), so no
        // root is guessed — it inherits nothing, and the storage resolver refuses it as ambiguous (fail closed).
        var factory = Fixture;
        using var client = factory.CreateClient();

        var documentId = Guid.NewGuid();
        factory.CarrierRows[("sprk_document", documentId)] = new Entity("sprk_document", documentId)
        {
            ["sprk_matter"] = new EntityReference("sprk_matter", Guid.NewGuid()),
        };

        var response = await client.PostAsJsonAsync("/api/office/todo", new CreateTodoRequest
        {
            Name = "Two carriers",
            DocumentId = documentId,
            CommunicationId = Guid.NewGuid(),
            PriorityScore = 50,
            EffortScore = 50,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var entity = factory.CreatedEntities.Should().ContainSingle().Subject;
        CoreAncestorResolver.CoreAncestorLookups.Should().AllSatisfy(l => entity.Contains(l.LookupAttribute).Should().BeFalse());
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_CarrierOnly_WhenTheCarrierCannotBeRead_ReturnsFailure_AndCreatesNoRow()
    {
        // The same fail-closed contract as the record regarding: an unstamped To Do would silently inherit nothing.
        var factory = Fixture;
        using var client = factory.CreateClient();

        var documentId = Guid.NewGuid();
        factory.CarrierFaults.Add(("sprk_document", documentId));

        var response = await client.PostAsJsonAsync("/api/office/todo", new CreateTodoRequest
        {
            Name = "Carrier unreadable",
            DocumentId = documentId,
            PriorityScore = 50,
            EffortScore = 50,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        factory.CreatedEntities.Should().BeEmpty();
    }
}

/// <summary>
/// Subclasses the shared <see cref="OfficeTestWebAppFactory"/> (declared in
/// <c>OfficeEndpointsContractTests.cs</c> — public, and its <c>ConfigureWebHost</c> is override-able)
/// rather than modifying it. Replaces <see cref="IDataverseService"/> with an entity-capturing mock so
/// tests can assert exactly what <c>OfficeService.CreateTodoAsync</c> writes, and
/// <see cref="CoreAncestorResolver"/> with an instance built from an in-memory
/// <see cref="CoreAncestorResolver.EntityColumnProbe"/> — the ADR-010-sanctioned test seam — so the
/// fail-closed core-ancestor stamp can be exercised without a real Dataverse/<c>MetadataService</c>
/// round-trip (the base factory's default <c>CoreAncestorResolver</c> registration opens a real scope
/// against <c>MetadataService</c>, which is why the sibling file's happy-path To Do test stayed Skip'd).
/// </summary>
/// <remarks>
/// <para><b>Two modes</b> (bff-test-host-sharing-r1 task 022). <c>new TodoRegardingTestWebAppFactory()</c> is one host per test
/// (unchanged; <c>OfficeRecordOwnershipTests</c> and <c>TodoOwnershipParityTests</c> still use it). The protected constructor
/// taking a <see cref="SharedHostFixture"/> is the <b>shared-host mode</b>: one host for every test of a class that takes
/// <see cref="TodoRegardingSharedHost"/> as its class fixture and derives from <c>SharedHostTest&lt;TFixture&gt;</c>.</para>
/// <para><b>Reset before every test</b> in shared mode (<see cref="SharedHostFixture.BeginTest"/>): a fresh
/// <see cref="RecordCreation"/> (the caller's Dataverse, the app-only writer and its capture); the carrier, source, walk-row and
/// carrier-fault tables and the generic-create list emptied; <see cref="CallerResolver"/> and <see cref="Identity"/> reset with
/// their class defaults re-applied; the captured logs emptied; and, through the base factory, the ownership double, the
/// distributed cache and the memory cache. <see cref="Probe"/> and <see cref="RecordTypeSearchClient"/> are
/// <b>optional overrides</b> (unset = what the host registers by default, read from the registered descriptor): a test that
/// sets one asserts that the swap took effect.</para>
/// </remarks>
public class TodoRegardingTestWebAppFactory : OfficeTestWebAppFactory, ISharedHostFixture
{
    // Shared-host mode only: hands every test its own RecordCreation behind the one pair of registered services.
    private readonly TodoRecordCreationForwarder? _recordCreations;

    /// <summary>
    /// Field mapping task 030a: the To Do is created by <c>RecordCreationService</c> as the caller. This host scripts the
    /// caller's Dataverse for it and captures its one app-only create (<see cref="OfficeTodoRecordCreationHost"/>). In shared-host
    /// mode every test gets a fresh one.
    /// </summary>
    public OfficeTodoRecordCreationHost RecordCreation { get; private set; } = new();

    /// <summary>The reset registry and overlap guard; used only in the shared-host mode.</summary>
    public SharedHostFixture SharedHost { get; }

    /// <summary>
    /// Shared-host mode, optional override: the caller's record-access probe for the rest of the test (unset = the base factory's,
    /// the one the host registers). <c>OfficeTodoCreateThroughServiceContractTests</c> sets a deny-all probe to read the route
    /// filter's own refusal on this host.
    /// </summary>
    public Slot<CallerRecordAccessProbe> Probe { get; }

    /// <summary>
    /// Shared-host mode, optional override: the Dataverse Web API client <c>OfficeSearchService</c> reads the record-type catalog
    /// through (unset = the host's default). Set it with <see cref="UseRegardingRecordType"/>.
    /// </summary>
    public Slot<DataverseWebApiClient> RecordTypeSearchClient { get; }

    /// <summary>
    /// Shared-host mode: the record-type search answers <paramref name="recordTypeId"/> for the regarding table, as
    /// <see cref="RegardingRecordTypeId"/> does for a host built per test, for the rest of the current test.
    /// </summary>
    public void UseRegardingRecordType(Guid recordTypeId)
    {
        if (_recordCreations is null)
        {
            throw new InvalidOperationException(
                "UseRegardingRecordType is for the shared-host mode; a per-test host is configured through RegardingRecordTypeId.");
        }

        RecordTypeSearchClient.Set(BuildRecordTypeSearchClient(recordTypeId));
    }

    /// <summary>
    /// Every created row, in call order, as the SDK entity the old <c>IGenericEntityService.CreateAsync</c> capture held: since
    /// task 030a, the service's app-only create viewed as that entity (<see cref="RecordCreationWriteCapture"/>).
    /// </summary>
    public IReadOnlyList<Entity> CreatedEntities => RecordCreation.CreatedEntities;

    /// <summary>Every <see cref="Entity"/> passed to <c>IGenericEntityService.CreateAsync</c> (none since task 030a).</summary>
    public List<Entity> GenericCreates { get; } = new();

    /// <summary>Task 156: carrier rows (document / communication) by (entity, id) — their root columns.</summary>
    public Dictionary<(string Entity, Guid Id), Entity> CarrierRows { get; } = new();

    /// <summary>
    /// Task 030a: mapping-source rows (a matter or project the To Do is filed under) by (entity, id), as the app-only read of
    /// the field-mapping step answers them. Empty by default: the read answers nothing, as before.
    /// </summary>
    public Dictionary<(string Entity, Guid Id), Entity> SourceRows { get; } = new();

    /// <summary>
    /// Field mapping task 030a (K3): the <c>sprk_recordtype_ref</c> id the best-effort record-type search answers for the regarding
    /// table (<see cref="RecordTypeCatalogSetup.MatterTypeId"/> for a matter), so the To Do carries the typed ADR-024 pair. Null
    /// (the default) leaves the search unanswered, as before: no type, the typed lookup alone. Set before the first request.
    /// </summary>
    public Guid? RegardingRecordTypeId { get; init; }

    /// <summary>Task 156: carriers whose read fails.</summary>
    public HashSet<(string Entity, Guid Id)> CarrierFaults { get; } = new();

    /// <summary>
    /// Task 173: the rows the inherited Access Permission walk reads by id (roots and intermediates, with their
    /// <c>sprk_accesspermission</c>). Seeding any row turns the column on for every probed table; with none seeded the
    /// environment has no such column and nothing is written (the pre-173 behaviour the other tests rely on).
    /// </summary>
    public Dictionary<(string Entity, Guid Id), Entity> WalkRows { get; } = new();

    /// <summary>
    /// Task 083: the caller's resolved <c>systemuserid</c> (task 067's existing resolver). Loose by default —
    /// an unconfigured test leaves the caller Unresolved, matching the pre-083 behavior these tests already relied
    /// on (CreateTodo's owner-team resolution does not require it when a target is named).
    /// </summary>
    public Mock<Sprk.Bff.Api.Services.Ai.Context.ICallerSystemUserResolver> CallerResolver { get; } =
        new(MockBehavior.Loose);

    /// <summary>
    /// Task 083: task 141's user↔contact link, as <c>OfficeService.CreateTodoAsync</c> reads it
    /// (<c>IIdentityNormalizationService.ResolveAsync(systemUserId, ct).ContactId</c>). Loose by default — an
    /// unconfigured call returns a default (SystemUserId-only, ContactId null) <c>PersonIdentity</c>, i.e. "no
    /// linked contact", never a throw.
    /// </summary>
    public Mock<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService> Identity { get; } =
        new(MockBehavior.Loose);

    /// <summary>In-memory log capture so a test can assert the "no linked contact" warning was actually written.</summary>
    public LogCapture Logs { get; } = new();

    public TodoRegardingTestWebAppFactory()
    {
        SharedHost = new SharedHostFixture(GetType());
        Probe = new Slot<CallerRecordAccessProbe>();
        RecordTypeSearchClient = new Slot<DataverseWebApiClient>();
        ApplyDoubleDefaults();
    }

    /// <summary>
    /// Shared-host mode (see the class remarks): <paramref name="sharedHost"/> is the registry the resets below register with.
    /// Call it from a derived class that is the class fixture (<see cref="TodoRegardingSharedHost"/>).
    /// </summary>
    protected TodoRegardingTestWebAppFactory(SharedHostFixture sharedHost)
    {
        SharedHost = sharedHost;
        _recordCreations = new TodoRecordCreationForwarder();
        Probe = new Slot<CallerRecordAccessProbe>();
        RecordTypeSearchClient = new Slot<DataverseWebApiClient>();
        sharedHost.Register(Probe.Reset);
        sharedHost.Register(RecordTypeSearchClient.Reset);
        ApplyDoubleDefaults();
        EnableSharedHost(sharedHost);
        sharedHost.Register(ResetForNextTest);
    }

    /// <summary>
    /// Defaults so a test that does not touch these doubles keeps the PRE-083 behavior (caller unresolved, no contact) instead
    /// of a loose mock returning null for a sealed record and 500ing the request. A test overrides either Setup individually
    /// with its own It.IsAny/specific-id match. Shared-host mode applies them again after every reset.
    /// </summary>
    private void ApplyDoubleDefaults()
    {
        CallerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sprk.Bff.Api.Services.Ai.Context.CallerSystemUserResolution.Unresolved("test-default-unresolved"));
        Identity
            .Setup(i => i.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid systemUserId, CancellationToken _) =>
                Task.FromResult(new Sprk.Bff.Api.Services.Ai.Membership.Models.PersonIdentity(systemUserId)));
    }

    /// <summary>Shared-host mode: what one test leaves behind on the host's doubles, undone (runs at every <c>BeginTest</c>).</summary>
    private void ResetForNextTest()
    {
        RecordCreation = _recordCreations!.UseNew();
        GenericCreates.Clear();
        CarrierRows.Clear();
        SourceRows.Clear();
        CarrierFaults.Clear();
        WalkRows.Clear();
        CallerResolver.Reset();
        Identity.Reset();
        ApplyDoubleDefaults();
        Logs.Clear();
    }

    /// <summary>Columns assumed present on every probed entity — covers every sprk_regarding* lookup these tests touch.</summary>
    private static readonly IReadOnlySet<string> ProbedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_regardingmatter",
        "sprk_regardingproject",
        "sprk_regardinginvoice",
        "sprk_regardingworkassignment",
        "sprk_regardingservicerequest",
        "sprk_regardingdocument",
        "sprk_regardingcommunication",
        // Task 156: an invoice names its root through TYPED sprk_matter / sprk_project (live), and since task 156 the
        // derivation reads those — so they must be present for the invoice read (and its deliberate failure) to happen.
        "sprk_matter",
        "sprk_project",
    };

    private static readonly IReadOnlySet<string> WithAccessPermission =
        new HashSet<string>(ProbedColumns.Append("sprk_accesspermission"), StringComparer.OrdinalIgnoreCase);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            var dataverseMock = new Mock<IDataverseService>();
            dataverseMock.Setup(d => d.TestConnectionAsync()).ReturnsAsync(true);
            dataverseMock
                .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity entity, CancellationToken _) =>
                {
                    var id = Guid.NewGuid();
                    entity.Id = id;
                    GenericCreates.Add(entity);
                    return id;
                });
            // Deliberate failure seam for the fail-closed stamp test (task 035): Invoice is CHILD-class,
            // so CoreAncestorResolver.ResolveStampsAsync reads its own core-ancestor lookups via this call.
            dataverseMock
                .Setup(d => d.RetrieveAsync("sprk_invoice", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Test: simulated core-ancestor read failure for sprk_invoice."));
            // Task 030a: the field-mapping step's app-only read of the matter or project a To Do is filed under.
            foreach (var source in new[] { "sprk_matter", "sprk_project" })
            {
                dataverseMock
                    .Setup(d => d.RetrieveAsync(source, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string entity, Guid id, string[] _, CancellationToken __) =>
                        SourceRows.TryGetValue((entity, id), out var row) ? row.WithGate() : null!);
            }
            // Task 156 (verifier round 1 item 8): a carrier-only To Do is stamped from its carrier, so the carrier is READ.
            // A carrier not seeded in CarrierRows names no root (an empty row); one in CarrierFaults is unreadable.
            foreach (var carrier in new[] { "sprk_document", "sprk_communication" })
            {
                dataverseMock
                    .Setup(d => d.RetrieveAsync(carrier, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string entity, Guid id, string[] _, CancellationToken __) =>
                        CarrierFaults.Contains((entity, id))
                            ? throw new TimeoutException($"Test: {entity} {id} timed out")
                            : CarrierRows.TryGetValue((entity, id), out var row) ? row : new Entity(entity, id));
            }
            // Task 173: the parent walk's batched read (id IN (...)), answered from WalkRows for the tables seeded there.
            dataverseMock
                .Setup(d => d.RetrieveMultipleAsync(
                    It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => WalkRows.Keys.Any(k => k.Entity == q.EntityName)),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression q, CancellationToken _) =>
                {
                    var ids = q.Criteria.Conditions
                        .Where(c => c.AttributeName == q.EntityName + "id")
                        .SelectMany(c => c.Values.OfType<Guid>())
                        .ToHashSet();
                    return new EntityCollection(WalkRows
                        .Where(r => r.Key.Entity == q.EntityName && ids.Contains(r.Key.Id))
                        .Select(r => r.Value)
                        .ToList());
                });
            // Field mapping task 030a (K3): the ADR-024 record-type catalog, read app-only by the stamp derivation.
            dataverseMock
                .Setup(d => d.RetrieveMultipleAsync(
                    It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => RecordTypeCatalogSetup.IsCatalogQuery(q)),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression q, CancellationToken _) => RecordTypeCatalogSetup.Answer(q));
            services.RemoveAll<IDataverseService>();
            services.AddSingleton(dataverseMock.Object);

            if (RegardingRecordTypeId is { } recordTypeId)
            {
                // The best-effort search for the regarding table's record-type ref (OfficeSearchService, app-only Web API).
                services.RemoveAll<DataverseWebApiClient>();
                services.AddSingleton(BuildRecordTypeSearchClient(recordTypeId));
            }

            if (_recordCreations is not null)
            {
                // Shared-host mode: the two optional overrides. Each falls back to what the host registered before this point,
                // read from the registration in place (never a hard-coded double), for a test that sets neither.
                var defaultProbe = Registered<CallerRecordAccessProbe>(services);
                services.RemoveAll<CallerRecordAccessProbe>();
                services.AddScoped(sp => Probe.IsSet ? Probe.Current : defaultProbe(sp));

                var defaultSearch = Registered<OfficeSearchService>(services);
                services.RemoveAll<OfficeSearchService>();
                services.AddScoped(sp => RecordTypeSearchClient.IsSet
                    ? ActivatorUtilities.CreateInstance<OfficeSearchService>(sp, RecordTypeSearchClient.Current)
                    : defaultSearch(sp));
            }

            // CoreAncestorResolver: replace the base registration (which opens a real MetadataService
            // scope) with one built from an in-memory column probe.
            services.RemoveAll<CoreAncestorResolver>();
            services.AddSingleton(sp => new CoreAncestorResolver(
                sp.GetRequiredService<IGenericEntityService>(),
                (string _, CancellationToken _) => Task.FromResult(WalkRows.Count == 0 ? ProbedColumns : WithAccessPermission),
                sp.GetRequiredService<ILogger<CoreAncestorResolver>>()));

            // Task 083: the caller's systemuserid (task 067) and task 141's user↔contact link, both doubled
            // so a test can choose whether the caller resolves and whether their linked contact exists.
            services.RemoveAll<Sprk.Bff.Api.Services.Ai.Context.ICallerSystemUserResolver>();
            services.AddScoped(_ => CallerResolver.Object);
            services.RemoveAll<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService>();
            services.AddSingleton(Identity.Object);

            // Capture logs in-memory so a test can assert the "no linked contact" warning was actually written.
            services.AddSingleton<ILoggerProvider>(Logs);

            // Task 030a: the caller's Dataverse and the service's app-only writer (in shared-host mode, forwarding to the
            // current test's).
            if (_recordCreations is null)
            {
                RecordCreation.Register(services);
            }
            else
            {
                _recordCreations.Register(services);
            }
        });
    }

    /// <summary>The Web API client double whose record-type search answers <paramref name="recordTypeId"/> (as the per-test host built it).</summary>
    private static DataverseWebApiClient BuildRecordTypeSearchClient(Guid recordTypeId)
    {
        var searchClient = new Mock<DataverseWebApiClient>(
            MockBehavior.Loose,
            Mock.Of<IConfiguration>(c => c["Dataverse:ServiceUrl"] == "https://test.crm.dynamics.com"),
            Mock.Of<ILogger<DataverseWebApiClient>>(),
            new NoOpTokenCredential(),
            (IConfidentialClientProvider)null!);
        searchClient
            .Setup(c => c.QueryAsync<Dictionary<string, System.Text.Json.JsonElement>>(
                "sprk_recordtype_refs", It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(
                    $"{{ \"sprk_recordtype_refid\": \"{recordTypeId:D}\" }}")!,
            ]);
        return searchClient.Object;
    }

    /// <summary>Builds <typeparamref name="T"/> as the last registration of it in <paramref name="services"/> would.</summary>
    /// <remarks>Same mechanism as <c>OfficeVersionSaveOptionalSwapsHost.Registered</c> (private there, in a file this task does not own).</remarks>
    private static Func<IServiceProvider, T> Registered<T>(IServiceCollection services)
        where T : class
    {
        var descriptor = services.Last(d => d.ServiceType == typeof(T));
        if (descriptor.ImplementationFactory is { } factory)
        {
            return sp => (T)factory(sp);
        }

        if (descriptor.ImplementationInstance is { } instance)
        {
            return _ => (T)instance;
        }

        var implementation = descriptor.ImplementationType ?? typeof(T);
        return sp => (T)ActivatorUtilities.CreateInstance(sp, implementation);
    }

    /// <summary>
    /// In-memory <see cref="ILoggerProvider"/> capturing what the host logged, for assertion. Mirrors
    /// <c>ProvisionProjectTestFixture.LogCapture</c> (same shape, separate copy per this task's file-ownership
    /// boundary — see the class remarks above).
    /// </summary>
    public sealed class LogCapture : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<LogEntry> _entries = new();

        public IReadOnlyCollection<LogEntry> Entries => _entries.ToArray();

        /// <summary>Shared-host mode: forgets what the previous test's requests logged.</summary>
        public void Clear() => _entries.Clear();

        public ILogger CreateLogger(string categoryName) => new QueueLogger(_entries);

        public void Dispose() { }

        private sealed class QueueLogger : ILogger
        {
            private readonly System.Collections.Concurrent.ConcurrentQueue<LogEntry> _entries;

            public QueueLogger(System.Collections.Concurrent.ConcurrentQueue<LogEntry> entries) => _entries = entries;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
                => _entries.Enqueue(new LogEntry(logLevel, formatter(state, exception)));
        }
    }

    /// <summary>One captured log entry.</summary>
    public sealed record LogEntry(LogLevel Level, string Message);

    /// <summary>A <see cref="TokenCredential"/> that never touches the network (local, as the other Office suites' copies are).</summary>
    private sealed class NoOpTokenCredential : TokenCredential
    {
        private static AccessToken Token => new("stub-token-not-a-real-credential", DateTimeOffset.UtcNow.AddHours(1));

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(Token);
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 022: <see cref="TodoRegardingTestWebAppFactory"/> in its shared-host mode, as a class fixture (xUnit
/// needs a fixture type with one public constructor). A class that takes it derives from <c>SharedHostTest&lt;TFixture&gt;</c>.
/// </summary>
public sealed class TodoRegardingSharedHost : TodoRegardingTestWebAppFactory
{
    public TodoRegardingSharedHost()
        : base(new SharedHostFixture(typeof(TodoRegardingSharedHost)))
    {
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 022: the shared-host form of <see cref="OfficeTodoRecordCreationHost.Register"/>. A shared host
/// registers the caller's Dataverse and the app-only writer ONCE, as forwarders; each test calls <see cref="UseNew"/> (the
/// factory's reset does) for a fresh <see cref="OfficeTodoRecordCreationHost"/> the forwarders answer from, so one test's scripted
/// caller world, field-mapping setups and captured create never reach the next.
/// </summary>
/// <remarks>
/// Both To Do factories (<see cref="TodoRegardingTestWebAppFactory"/>, <see cref="TodoSourceAccessTestWebAppFactory"/>) use it.
/// It is always set (never unset between tests): the service asks for both on every create.
/// </remarks>
public sealed class TodoRecordCreationForwarder
{
    private readonly Slot<IFieldMappingDataverseService> _fieldMappings = new();
    private readonly Slot<IDataverseUserClient> _callerDataverse = new();

    public TodoRecordCreationForwarder() => UseNew();

    /// <summary>The current test's record-creation host.</summary>
    public OfficeTodoRecordCreationHost Current { get; private set; } = null!;

    /// <summary>Makes a fresh <see cref="OfficeTodoRecordCreationHost"/> the one the registered services answer from, and returns it.</summary>
    public OfficeTodoRecordCreationHost UseNew()
    {
        Current = new OfficeTodoRecordCreationHost();
        _fieldMappings.Set(Current.FieldMappings.Object);
        _callerDataverse.Set(Current.CallerDataverse);
        return Current;
    }

    /// <summary>Registers the forwarders in place of the host's own, as <see cref="OfficeTodoRecordCreationHost.Register"/> registers its doubles.</summary>
    public void Register(IServiceCollection services)
    {
        services.RemoveAll<IFieldMappingDataverseService>();
        services.AddSingleton(_fieldMappings.Proxy);
        services.RemoveAll<IDataverseUserClient>();
        services.AddSingleton(_callerDataverse.Proxy);
    }
}
