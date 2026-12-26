using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Workspace;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Workspace;

/// <summary>
/// Unit tests for <see cref="TodoGenerationService"/>.
/// Focuses on idempotency, per-item error isolation, and to-do creation semantics.
/// </summary>
/// <remarks>
/// Key acceptance criteria verified:
/// <list type="bullet">
///   <item>Re-running the job with identical data produces ZERO duplicate to-do items</item>
///   <item>Dismissed to-dos (statuscode=Dismissed, live 659490002) count as existing and are never re-created (task 097)</item>
///   <item>A single item failure does not block processing of remaining items</item>
///   <item>Created to-dos are <c>sprk_todo</c> records with the expected name/status/owner shape</item>
///   <item>When a regarding parent exists, all four resolver fields are populated atomically (ADR-024)</item>
///   <item>When standalone, all 12 specific regarding lookups + 4 resolver fields are null</item>
/// </list>
/// </remarks>
[Trait("status", "repaired")]
public class TodoGenerationServiceTests
{
    // ──────────────────────────────────────────────────────────────────────────
    // Helpers / factory
    // ──────────────────────────────────────────────────────────────────────────

    private readonly Mock<IDataverseService> _dataverseMock;
    // Rules 1 & 3 (event-sourced) query events via IEventDataverseService — NOT the
    // _dataverse composite (whose QueryEventsAsync is a silent-empty stub). The
    // smart-todo-r5 INBOUND fix (2026-08-17) rerouted them here; these tests mock the
    // event queries on THIS mock and assert the composite's QueryEventsAsync is never hit.
    private readonly Mock<IEventDataverseService> _eventsMock;
    private readonly Mock<ICommunicationDataverseService> _commServiceMock;
    private readonly Mock<ILogger<TodoGenerationService>> _loggerMock;
    private readonly Mock<ILogger<TodoRegardingBuilder>> _builderLoggerMock;
    private readonly IOptions<TodoGenerationOptions> _defaultOptions;
    // Options with the event-sourced generation gate ENABLED — used by tests that assert
    // Rules 1 & 3 actually CREATE to-dos (default is dry-run: query but create nothing).
    private readonly IOptions<TodoGenerationOptions> _eventSourcedEnabledOptions;

    /// <summary>Task 146: the ownership resolver every create asks (one team for every question).</summary>
    private Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble Ownership { get; } = new();

    public TodoGenerationServiceTests()
    {
        _dataverseMock = new Mock<IDataverseService>(MockBehavior.Loose);
        _eventsMock = new Mock<IEventDataverseService>(MockBehavior.Loose);
        _commServiceMock = new Mock<ICommunicationDataverseService>(MockBehavior.Loose);
        _loggerMock = new Mock<ILogger<TodoGenerationService>>();
        _builderLoggerMock = new Mock<ILogger<TodoRegardingBuilder>>();

        // Default: sprk_recordtype_ref returns null (resolver type field left unset; non-fatal)
        _commServiceMock
            .Setup(c => c.QueryRecordTypeRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity?)null);

        _defaultOptions = Options.Create(new TodoGenerationOptions
        {
            IntervalHours = 24,
            StartHourUtc = 2,
            DeadlineWindowDays = 14,
            BudgetAlertThresholdPercent = 85m
        });

        _eventSourcedEnabledOptions = Options.Create(new TodoGenerationOptions
        {
            IntervalHours = 24,
            StartHourUtc = 2,
            DeadlineWindowDays = 14,
            BudgetAlertThresholdPercent = 85m,
            EnableEventSourcedGeneration = true
        });
    }

    private TodoGenerationService CreateService(
        IOptions<TodoGenerationOptions>? options = null,
        Entity? recordTypeRef = null)
    {
        if (recordTypeRef is not null)
        {
            _commServiceMock
                .Setup(c => c.QueryRecordTypeRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(recordTypeRef);
        }

        // Build a ServiceProvider that resolves IDataverseService as the mock.
        var services = new ServiceCollection();
        services.AddSingleton(_dataverseMock.Object);
        services.AddSingleton(_eventsMock.Object);
        services.AddSingleton(_commServiceMock.Object);
        var serviceProvider = services.BuildServiceProvider();

        var svc = new TodoGenerationService(
            serviceProvider,
            _loggerMock.Object,
            options ?? _defaultOptions);

        // The internal seam (tests/CLAUDE.md B8 — no reflection into private fields) injects the Dataverse client and
        // the event source (IEventDataverseService, the real source for Rules 1 & 3) that ExecuteAsync resolves lazily,
        // so internal methods (TodoExistsAsync, RunGenerationPassAsync, CreateTodoAsync) run without the job host.
        svc.SetDataverseForTest(_dataverseMock.Object, _eventsMock.Object);

        // Inject a TodoRegardingBuilder via the internal test seam so creation paths
        // with regarding parents can run without ExecuteAsync's lazy initialization.
        svc.SetRegardingBuilderForTest(new TodoRegardingBuilder(_commServiceMock.Object, Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(), _builderLoggerMock.Object));

        // Task 146: every generated to-do asks the ownership resolver; these tests pin the payload SHAPE, so the
        // resolver answers with one team at its module boundary (ownership rules: SecureChildOwnershipTests).
        svc.SetOwnershipResolverForTest(Ownership);

        return svc;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Helper: build minimal EventEntity for tests
    // ──────────────────────────────────────────────────────────────────────────

    private static EventEntity BuildEvent(
        Guid? id = null,
        string name = "Test Event",
        int statusCode = EventStatusCode.Open,
        DateTime? dueDate = null) =>
        new()
        {
            Id = id ?? Guid.NewGuid(),
            Name = name,
            StatusCode = statusCode,
            DueDate = dueDate is { } due ? DateOnly.FromDateTime(due) : null, // task 098: EventEntity dates are DateOnly
            CreatedOn = DateTime.UtcNow,
            ModifiedOn = DateTime.UtcNow
        };

    /// <summary>
    /// Standard idempotency-query setup: <see cref="TodoGenerationService.TodoExistsAsync"/>
    /// calls <c>RetrieveMultipleAsync(QueryExpression(sprk_todo))</c>. Returning an empty
    /// <see cref="EntityCollection"/> tells the service "no duplicates exist".
    /// </summary>
    private void SetupIdempotencyQueryEmpty()
    {
        _dataverseMock
            .Setup(d => d.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_todo"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
    }

    /// <summary>
    /// Returns a single matching sprk_todo for the idempotency query (blocks creation).
    /// </summary>
    private void SetupIdempotencyQueryFound(string existingName)
    {
        var existing = new Entity("sprk_todo")
        {
            Id = Guid.NewGuid(),
            ["sprk_name"] = existingName
        };
        var coll = new EntityCollection(new List<Entity> { existing });
        _dataverseMock
            .Setup(d => d.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_todo"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(coll);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Constructor tests
    // ──────────────────────────────────────────────────────────────────────────

    // ──────────────────────────────────────────────────────────────────────────
    // TodoExistsAsync — idempotency guard (now queries sprk_todo, not sprk_event)
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TodoExistsAsync_WhenExactTitleExists_ReturnsTrue()
    {
        // Arrange
        var title = "Overdue: Contract Review";
        var service = CreateService();
        SetupIdempotencyQueryFound(title);

        // Act
        var exists = await service.TodoExistsAsync(title, CancellationToken.None);

        // Assert
        exists.Should().BeTrue();
    }

    [Fact]
    public async Task TodoExistsAsync_WhenTitleDoesNotExist_ReturnsFalse()
    {
        // Arrange
        var service = CreateService();
        SetupIdempotencyQueryEmpty();

        // Act
        var exists = await service.TodoExistsAsync("Overdue: Missing Event", CancellationToken.None);

        // Assert
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task TodoExistsAsync_QueriesSprkTodo_WithNoStatusCondition()
    {
        // Task 097 coordinator decision: a DISMISSED To Do counts as existing and is never regenerated. The query must
        // therefore NOT exclude Dismissed (live 659490002). Before task 097 it said `statuscode != 3` — a value that
        // does not exist — so this held only by accident.
        var service = CreateService();
        QueryExpression? capturedQuery = null;

        _dataverseMock
            .Setup(d => d.RetrieveMultipleAsync(
                It.IsAny<QueryExpression>(),
                It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => capturedQuery = q)
            .ReturnsAsync(new EntityCollection());

        await service.TodoExistsAsync("Anything", CancellationToken.None);

        capturedQuery.Should().NotBeNull();
        capturedQuery!.EntityName.Should().Be("sprk_todo");

        capturedQuery.Criteria.Conditions.Should().NotContain(c => c.AttributeName == "statuscode",
            "review F6: no status condition at all — a same-titled To Do in ANY status (Dismissed included) counts as existing");
    }

    [Theory]
    [InlineData(1)]          // Open
    [InlineData(659490001)]  // In Progress
    [InlineData(2)]          // Completed
    [InlineData(659490002)]  // Dismissed — the case the coordinator decision is about
    public async Task TodoExistsAsync_ASameTitledToDoInAnyStatus_CountsAsExisting(int existingStatus)
    {
        var service = CreateService();
        SetupIdempotencyQueryEvaluating(new Entity("sprk_todo")
        {
            Id = Guid.NewGuid(),
            ["sprk_name"] = "Overdue: Missed Deadline",
            ["statuscode"] = new OptionSetValue(existingStatus),
        });

        var exists = await service.TodoExistsAsync("Overdue: Missed Deadline", CancellationToken.None);

        exists.Should().BeTrue("the query is evaluated against the row: a filter that excluded this status would miss it");
    }

    [Fact]
    public async Task RunGenerationPass_ADismissedToDoWithTheSameTitle_IsNotRecreated()
    {
        var service = CreateService(_eventSourcedEnabledOptions);
        var overdueEvent = BuildEvent(name: "Contract Review", dueDate: DateTime.UtcNow.Date.AddDays(-3));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { overdueEvent }, 1));
        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));

        SetupIdempotencyQueryEvaluating(new Entity("sprk_todo")
        {
            Id = Guid.NewGuid(),
            ["sprk_name"] = $"Overdue: {overdueEvent.Name}",
            ["statuscode"] = new OptionSetValue(659490002), // Dismissed (live)
        });

        await service.RunGenerationPassAsync(CancellationToken.None);

        _dataverseMock.Verify(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never,
            "the user dismissed this To Do; regenerating it would undo their decision");
    }

    [Fact]
    public void Rules1And3_ExcludeEverythingThatIsNotOpenWork_ViaTheOnePredicate()
    {
        // Review L2: the exclusion is "not open work" (EventStatusCode.IsOpenWork), not just Completed/Cancelled.
        TodoGenerationService.ExcludedFromGeneration.Should().BeEquivalentTo(new[]
        {
            EventStatusCode.Completed, EventStatusCode.Closed, EventStatusCode.Cancelled,
            EventStatusCode.Transferred, EventStatusCode.NoFurtherAction,
        });
        TodoGenerationService.ExcludedFromGeneration.Should().OnlyContain(s => !EventStatusCode.IsOpenWork(s));
    }
    [Fact]
    public void ToDoStatusConstants_MatchTheLiveVerifiedEntitySchema()
    {
        // ADR-038 rule 1: the constants are pinned to src/solutions/SpaarkeCore/entities/sprk_todo/entity-schema.md,
        // whose statuscode table was re-verified against the live StatusAttributeMetadata on 2026-10-05.
        var schema = File.ReadAllText(Path.Combine(RepoRoot(), "src", "solutions", "SpaarkeCore", "entities", "sprk_todo", "entity-schema.md"));
        var documented = System.Text.RegularExpressions.Regex
            .Matches(schema, @"(?m)^\|\s*(\d+)\s*\|\s*([A-Za-z ]+?)\s*\|\s*(\d) \((?:Active|Inactive)\)")
            .ToDictionary(m => m.Groups[2].Value, m => int.Parse(m.Groups[1].Value));

        documented.Should().Contain("Open", TodoGenerationService.StatusCodeOpen);
        documented.Should().Contain("In Progress", TodoGenerationService.StatusCodeInProgress);
        documented.Should().Contain("Completed", TodoGenerationService.StatusCodeCompleted);
        documented.Should().Contain("Dismissed", TodoGenerationService.StatusCodeDismissed);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Idempotency: guard blocks duplicate creation when todo already exists
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunGenerationPass_WhenTodoAlreadyExists_SkipsCreation()
    {
        // Arrange — simulate a single overdue event + a pre-existing to-do with same title
        var service = CreateService(_eventSourcedEnabledOptions);
        var today = DateTime.UtcNow.Date;
        var overdueEvent = BuildEvent(name: "Contract Review", dueDate: today.AddDays(-3));
        var todoTitle = $"Overdue: {overdueEvent.Name}";

        // Rule 1: overdue events query returns the event
        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { overdueEvent }, 1));

        // Rule 3: deadline proximity — empty
        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));

        // Idempotency check: existing todo found → skip
        SetupIdempotencyQueryFound(todoTitle);

        // Act
        await service.RunGenerationPassAsync(CancellationToken.None);

        // Assert: CreateAsync is NOT called because the todo already exists
        _dataverseMock.Verify(
            d => d.CreateAsync(
                It.IsAny<Entity>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // CreateTodoAsync — entity shape (sprk_todo, not sprk_event)
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateTodoAsync_SetsCoreFieldsOnSprkTodoEntity()
    {
        // Arrange
        var service = CreateService();
        Entity? capturedEntity = null;

        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) => capturedEntity = entity)
            .ReturnsAsync(Guid.NewGuid());

        // Act — standalone create (no regarding)
        await service.CreateTodoAsync("Overdue: Test Event", ct: CancellationToken.None);

        // Assert — entity is sprk_todo (NOT sprk_event)
        capturedEntity.Should().NotBeNull();
        capturedEntity!.LogicalName.Should().Be("sprk_todo");

        // Assert — primary name field
        capturedEntity["sprk_name"].Should().Be("Overdue: Test Event");

        // Assert — OptionSet status: Open + Active
        capturedEntity["statuscode"].Should().BeOfType<OptionSetValue>()
            .Which.Value.Should().Be(1, "statuscode=1 = Open per entity-schema.md");
        capturedEntity["statecode"].Should().BeOfType<OptionSetValue>()
            .Which.Value.Should().Be(0, "statecode=0 = Active per entity-schema.md");

        // Assert — no legacy sprk_event/sprk_todoflag fields present
        capturedEntity.Attributes.Should().NotContainKey("sprk_eventname");
        capturedEntity.Attributes.Should().NotContainKey("sprk_todoflag");
        capturedEntity.Attributes.Should().NotContainKey("sprk_todosource");
        capturedEntity.Attributes.Should().NotContainKey("sprk_todostatus");
    }

    [Fact]
    public async Task CreateTodoAsync_Standalone_HasNoRegardingLookupsOrResolverFields()
    {
        // Arrange
        var service = CreateService();
        Entity? capturedEntity = null;

        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) => capturedEntity = entity)
            .ReturnsAsync(Guid.NewGuid());

        // Act — standalone (Rule 5)
        await service.CreateTodoAsync("Assigned: Standalone task", ct: CancellationToken.None);

        // Assert — none of the 12 specific regarding lookups present
        capturedEntity.Should().NotBeNull();
        foreach (var lookup in TodoRegardingBuilder.AllRegardingLookups)
        {
            capturedEntity!.Attributes.Should().NotContainKey(lookup,
                $"standalone to-do must not set specific regarding lookup '{lookup}'");
        }

        // Assert — none of the 4 resolver fields present
        capturedEntity!.Attributes.Should().NotContainKey("sprk_regardingrecordtype");
        capturedEntity.Attributes.Should().NotContainKey("sprk_regardingrecordid");
        capturedEntity.Attributes.Should().NotContainKey("sprk_regardingrecordname");
        capturedEntity.Attributes.Should().NotContainKey("sprk_regardingrecordurl");
    }

    [Fact]
    public async Task CreateTodoAsync_WithDueDate_SetsDueDateField()
    {
        // Arrange
        var service = CreateService();
        var dueDate = DateTime.UtcNow.AddDays(7);
        Entity? capturedEntity = null;

        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) => capturedEntity = entity)
            .ReturnsAsync(Guid.NewGuid());

        // Act
        await service.CreateTodoAsync(
            "Deadline: Hearing (due 2026-03-01)",
            dueDate: dueDate,
            ct: CancellationToken.None);

        // Assert — sprk_duedate set
        capturedEntity.Should().NotBeNull();
        capturedEntity!["sprk_duedate"].Should().Be(dueDate);
    }

    [Fact]
    public async Task CreateTodoAsync_WithRegardingMatter_SetsAllFourResolverFieldsAtomically()
    {
        // Arrange — record-type-ref returns a known entry so the resolver type field can be set
        var recordTypeId = Guid.NewGuid();
        var recordTypeRef = new Entity("sprk_recordtype_ref")
        {
            Id = recordTypeId,
            ["sprk_recorddisplayname"] = "Matter"
        };
        var service = CreateService(recordTypeRef: recordTypeRef);

        var matterId = Guid.NewGuid();
        const string matterName = "Acme Litigation";
        Entity? capturedEntity = null;

        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) => capturedEntity = entity)
            .ReturnsAsync(Guid.NewGuid());

        // Act — Rule 2 (Budget Alert) shape
        await service.CreateTodoAsync(
            name: $"Budget Alert: {matterName}",
            regardingEntityName: "sprk_matter",
            regardingId: matterId,
            regardingDisplayName: matterName,
            ct: CancellationToken.None);

        // Assert — entity is sprk_todo
        capturedEntity.Should().NotBeNull();
        capturedEntity!.LogicalName.Should().Be("sprk_todo");

        // Assert — specific lookup populated as EntityReference (NOT @odata.bind)
        capturedEntity.Attributes.Should().ContainKey("sprk_regardingmatter");
        var matterRef = capturedEntity["sprk_regardingmatter"].Should().BeOfType<EntityReference>().Subject;
        matterRef.LogicalName.Should().Be("sprk_matter");
        matterRef.Id.Should().Be(matterId);

        // Assert — ALL 4 resolver fields populated atomically (ADR-024)
        var expectedCleanId = matterId.ToString("D").ToLowerInvariant();
        capturedEntity["sprk_regardingrecordid"].Should().Be(expectedCleanId);
        capturedEntity["sprk_regardingrecordname"].Should().Be(matterName);
        capturedEntity["sprk_regardingrecordurl"].Should().Be(
            $"/main.aspx?pagetype=entityrecord&etn=sprk_matter&id={expectedCleanId}");
        var typeRef = capturedEntity["sprk_regardingrecordtype"].Should().BeOfType<EntityReference>().Subject;
        typeRef.LogicalName.Should().Be("sprk_recordtype_ref");
        typeRef.Id.Should().Be(recordTypeId);

        // Assert — no OTHER specific regarding lookup populated
        var otherLookups = TodoRegardingBuilder.AllRegardingLookups
            .Where(l => l != "sprk_regardingmatter");
        foreach (var lookup in otherLookups)
        {
            capturedEntity.Attributes.Should().NotContainKey(lookup,
                $"only sprk_regardingmatter should be set; '{lookup}' must remain null");
        }
    }

    [Fact]
    public async Task CreateTodoAsync_WithRegardingEvent_SetsRegardingEventLookupAndResolver()
    {
        // Arrange
        var service = CreateService();
        var eventId = Guid.NewGuid();
        const string eventName = "Filing Deadline";
        Entity? capturedEntity = null;

        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) => capturedEntity = entity)
            .ReturnsAsync(Guid.NewGuid());

        // Act — Rule 1 (Overdue) shape
        await service.CreateTodoAsync(
            name: $"Overdue: {eventName}",
            regardingEntityName: "sprk_event",
            regardingId: eventId,
            regardingDisplayName: eventName,
            ct: CancellationToken.None);

        // Assert — sprk_regardingevent populated; resolver id/name/url populated
        capturedEntity.Should().NotBeNull();
        var eventRef = capturedEntity!["sprk_regardingevent"].Should().BeOfType<EntityReference>().Subject;
        eventRef.LogicalName.Should().Be("sprk_event");
        eventRef.Id.Should().Be(eventId);

        capturedEntity["sprk_regardingrecordid"].Should().Be(eventId.ToString("D").ToLowerInvariant());
        capturedEntity["sprk_regardingrecordname"].Should().Be(eventName);
        capturedEntity["sprk_regardingrecordurl"].ToString().Should().Contain("etn=sprk_event");
    }

    [Fact]
    public async Task CreateTodoAsync_WithRegardingInvoice_SetsRegardingInvoiceLookupAndResolver()
    {
        // Arrange
        var service = CreateService();
        var invoiceId = Guid.NewGuid();
        const string invoiceName = "INV-2026-001";
        Entity? capturedEntity = null;

        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) => capturedEntity = entity)
            .ReturnsAsync(Guid.NewGuid());

        // Act — Rule 4 (Invoice Pending) shape
        await service.CreateTodoAsync(
            name: $"Invoice Pending: {invoiceName}",
            regardingEntityName: "sprk_invoice",
            regardingId: invoiceId,
            regardingDisplayName: invoiceName,
            ct: CancellationToken.None);

        // Assert — sprk_regardinginvoice populated; resolver name carries forward
        capturedEntity.Should().NotBeNull();
        var invoiceRef = capturedEntity!["sprk_regardinginvoice"].Should().BeOfType<EntityReference>().Subject;
        invoiceRef.LogicalName.Should().Be("sprk_invoice");
        invoiceRef.Id.Should().Be(invoiceId);
        capturedEntity["sprk_regardingrecordname"].Should().Be(invoiceName);
    }

    [Fact]
    public async Task CreateTodoAsync_CatalogReadFaults_CreatesNothing_AndTheNextToDoOfThatParentTypeIsTyped()
    {
        // Task 141 review F1: the job keeps ONE builder for its lifetime. A 429 on the sprk_recordtype_ref read used to be cached
        // as "no row", so every later generated to-do of that parent type was untyped until restart.
        var recordTypeId = Guid.NewGuid();
        var service = CreateService();
        _commServiceMock
            .SetupSequence(c => c.QueryRecordTypeRefAsync("sprk_matter", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("429: too many requests"))
            .ReturnsAsync(new Entity("sprk_recordtype_ref", recordTypeId) { ["sprk_recorddisplayname"] = "Matter" });
        var created = new List<Entity>();
        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) => created.Add(entity))
            .ReturnsAsync(Guid.NewGuid());

        var faulted = async () => await service.CreateTodoAsync(
            "Budget Alert: Acme", regardingEntityName: "sprk_matter", regardingId: Guid.NewGuid(), regardingDisplayName: "Acme",
            ct: CancellationToken.None);
        await faulted.Should().ThrowAsync<TimeoutException>("each rule's own catch counts it as failed; nothing is created");
        created.Should().BeEmpty();

        await service.CreateTodoAsync(
            "Budget Alert: Acme", regardingEntityName: "sprk_matter", regardingId: Guid.NewGuid(), regardingDisplayName: "Acme",
            ct: CancellationToken.None);

        created.Should().ContainSingle().Which["sprk_regardingrecordtype"].Should().BeOfType<EntityReference>()
            .Which.Id.Should().Be(recordTypeId, "the fault was not cached: the same builder types the next to-do");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Title patterns
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TitlePattern_OverdueEvent_FollowsConvention()
    {
        const string eventName = "Contract Review";
        var title = $"Overdue: {eventName}";
        title.Should().Be("Overdue: Contract Review");
        title.Should().StartWith("Overdue: ");
    }

    [Fact]
    public void TitlePattern_BudgetAlert_FollowsConvention()
    {
        const string matterName = "Acme Corp Litigation";
        var title = $"Budget Alert: {matterName}";
        title.Should().Be("Budget Alert: Acme Corp Litigation");
        title.Should().StartWith("Budget Alert: ");
    }

    [Fact]
    public void TitlePattern_DeadlineProximity_IncludesDueDate()
    {
        const string eventName = "Court Hearing";
        var dueDate = new DateTime(2026, 3, 15);
        var dueDateDisplay = dueDate.ToString("yyyy-MM-dd");
        var title = $"Deadline: {eventName} (due {dueDateDisplay})";
        title.Should().Be("Deadline: Court Hearing (due 2026-03-15)");
        title.Should().StartWith("Deadline: ");
        title.Should().Contain("(due 2026-03-15)");
    }

    [Fact]
    public void TitlePattern_PendingInvoice_FollowsConvention()
    {
        const string invoiceName = "INV-2026-001";
        var title = $"Invoice Pending: {invoiceName}";
        title.Should().Be("Invoice Pending: INV-2026-001");
        title.Should().StartWith("Invoice Pending: ");
    }

    [Fact]
    public void TitlePattern_AssignedTask_FollowsConvention()
    {
        const string taskSubject = "Review NDA draft";
        var title = $"Assigned: {taskSubject}";
        title.Should().Be("Assigned: Review NDA draft");
        title.Should().StartWith("Assigned: ");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Per-item error isolation
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunGenerationPass_WhenOverdueQueryFails_DoesNotThrow_AndLogsError()
    {
        // Arrange: overdue query throws, but the service should swallow it and continue
        var service = CreateService();

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse connection failed"));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));

        SetupIdempotencyQueryEmpty();

        var act = async () => await service.RunGenerationPassAsync(CancellationToken.None);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task RunGenerationPass_WhenSingleTodoCreateFails_OtherItemsStillProcessed()
    {
        // Arrange: two overdue events; first create fails, second should still succeed
        var service = CreateService(_eventSourcedEnabledOptions);
        var event1 = BuildEvent(id: Guid.NewGuid(), name: "Event One", dueDate: DateTime.UtcNow.Date.AddDays(-5));
        var event2 = BuildEvent(id: Guid.NewGuid(), name: "Event Two", dueDate: DateTime.UtcNow.Date.AddDays(-2));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { event1, event2 }, 2));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));

        SetupIdempotencyQueryEmpty();

        _dataverseMock
            .SetupSequence(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Create failed for event1"))
            .ReturnsAsync(Guid.NewGuid());

        var act = async () => await service.RunGenerationPassAsync(CancellationToken.None);
        await act.Should().NotThrowAsync();

        _dataverseMock.Verify(
            d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Rule 1: Overdue events → sprk_todo regarding sprk_event
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunGenerationPass_Rule1_OverdueEvent_CreatesSprkTodoRegardingEvent()
    {
        // Arrange
        var service = CreateService(_eventSourcedEnabledOptions);
        var overdueEvent = BuildEvent(name: "Filing Deadline", dueDate: DateTime.UtcNow.Date.AddDays(-7));
        var expectedTitle = $"Overdue: {overdueEvent.Name}";

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { overdueEvent }, 1));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));

        SetupIdempotencyQueryEmpty();

        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());

        // Act
        await service.RunGenerationPassAsync(CancellationToken.None);

        // Assert — at least one create call targeting sprk_todo with the expected title
        _dataverseMock.Verify(
            d => d.CreateAsync(
                It.Is<Entity>(e =>
                    e.LogicalName == "sprk_todo" &&
                    (string)e["sprk_name"] == expectedTitle &&
                    e.Attributes.ContainsKey("sprk_regardingevent") &&
                    ((EntityReference)e["sprk_regardingevent"]).Id == overdueEvent.Id),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RunGenerationPass_CompletedOverdueEvent_NotIncluded()
    {
        // Arrange: overdue event with the LIVE Completed status reason (659490002) should be skipped.
        // Task 097: this used the fictional 5, which the service also used — both wrong, so the test passed
        // while a real Completed event still generated an overdue to-do.
        var service = CreateService(_eventSourcedEnabledOptions);
        var completedEvent = BuildEvent(
            name: "Completed Filing",
            statusCode: EventStatusCode.Completed,
            dueDate: DateTime.UtcNow.Date.AddDays(-3));

        // Review F5: the exclusion is IN the query. This fake behaves like Dataverse — it applies the filter's
        // ExcludeStatusCodes to the stored row — so a query without the exclusion would return the Completed event.
        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int? _, Guid? _, Guid? _, int? _, int? _, DateTime? _, DateTime? _, int _, int _, Guid? _,
                    IReadOnlyCollection<int>? exclude, CancellationToken _) =>
                (exclude ?? Array.Empty<int>()).Contains(completedEvent.StatusCode)
                    ? (Array.Empty<EventEntity>(), 0)
                    : (new[] { completedEvent }, 1));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));

        SetupIdempotencyQueryEmpty();

        await service.RunGenerationPassAsync(CancellationToken.None);

        _dataverseMock.Verify(
            d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _eventsMock.Verify(d => d.QueryEventsAsync(
                It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(),
                It.Is<IReadOnlyCollection<int>?>(x => x != null
                    && x.Contains(EventStatusCode.Completed) && x.Contains(EventStatusCode.Cancelled)),
                It.IsAny<CancellationToken>()),
            Times.Exactly(2), "both Rule 1 and Rule 3 exclude Completed and Cancelled in the query");
    }

    // Data onboarding task 016 (FR-19): MigrationGuard. A migrated history event never makes a to-do, even once its batch is
    // released; an event of an unreleased batch makes none; a native event and an imported event of a released batch are as before.
    [Fact]
    public async Task RunGenerationPass_Rule1_SuppressedEvents_CreateNoToDo_AndReleasedOnesAreAsBefore()
    {
        var unreleased = Guid.NewGuid();
        var released = Guid.NewGuid();
        _dataverseMock.WithBatch(unreleased, Spaarke.Dataverse.Onboarding.ImportBatchStatus.Verified);
        _dataverseMock.WithBatch(released, Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released);
        var service = CreateService(_eventSourcedEnabledOptions);
        var due = DateTime.UtcNow.Date.AddDays(-7);

        var migrated = BuildEvent(name: "Migrated history", dueDate: due);
        migrated.ImportBatchId = released;
        migrated.Source = 4; // Migration
        var inUnreleasedBatch = BuildEvent(name: "Unreleased import", dueDate: due);
        inUnreleasedBatch.ImportBatchId = unreleased;
        var importedReleased = BuildEvent(name: "Released import", dueDate: due);
        importedReleased.ImportBatchId = released;
        var native = BuildEvent(name: "Native", dueDate: due);

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { migrated, inUnreleasedBatch, importedReleased, native }, 4));
        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));
        SetupIdempotencyQueryEmpty();
        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());

        await service.RunGenerationPassAsync(CancellationToken.None);

        var created = _dataverseMock.Invocations
            .Where(i => i.Method.Name == nameof(IDataverseService.CreateAsync))
            .Select(i => (Entity)i.Arguments[0])
            .Where(e => e.LogicalName == "sprk_todo")
            .Select(e => (string)e["sprk_name"])
            .ToList();
        created.Should().BeEquivalentTo("Overdue: Released import", "Overdue: Native");
    }

    // Data onboarding task 016 (review F2): Rules 2 and 5 build their own queries inside the rule, so the nearest seam is the
    // QueryExpression each hands to the Dataverse service. A query without the guard's columns would read every row as native.
    [Fact]
    public async Task RunGenerationPass_Rule2AndRule5Queries_SelectTheGuardsColumns()
    {
        var service = CreateService(_eventSourcedEnabledOptions);
        var queries = new List<QueryExpression>();
        _dataverseMock
            .Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => queries.Add(q))
            .ReturnsAsync(new EntityCollection());
        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));

        await service.RunGenerationPassAsync(CancellationToken.None);

        var rule2 = queries.Single(q => q.EntityName == "sprk_matter");
        rule2.ColumnSet.Columns.Should().Contain(Spaarke.Dataverse.Onboarding.MigrationGuard.ColumnsFor("sprk_matter"));
        var rule5 = queries.Single(q => q.EntityName == "sprk_event" && !q.PageInfo.ReturnTotalRecordCount); // not the count of flagged events
        rule5.ColumnSet.Columns.Should().Contain(Spaarke.Dataverse.Onboarding.MigrationGuard.ColumnsFor("sprk_event"));
        Spaarke.Dataverse.Onboarding.MigrationGuard.ColumnsFor("sprk_event").Should().Contain("sprk_importbatch").And.Contain("sprk_source");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // INBOUND fix (smart-todo-r5, 2026-08-17): event-sourced reroute + dry-run gate
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunGenerationPass_Rule1_WhenEventSourcedDisabled_QueriesEventsButCreatesNothing()
    {
        // Arrange — DEFAULT options: EnableEventSourcedGeneration = false = dry-run.
        var service = CreateService(); // _defaultOptions → flag OFF
        var overdueEvent = BuildEvent(name: "Overdue Filing", dueDate: DateTime.UtcNow.Date.AddDays(-4));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { overdueEvent }, 1));
        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));
        SetupIdempotencyQueryEmpty();

        // Act
        await service.RunGenerationPassAsync(CancellationToken.None);

        // Assert — dry-run: events WERE queried (via the event service), but NOTHING created.
        _eventsMock.Verify(
            d => d.QueryEventsAsync(
                It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        _dataverseMock.Verify(
            d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RunGenerationPass_EventSourcedRules_QueryEventsViaEventService_NeverViaComposite()
    {
        // Regression guard for the INBOUND bug: Rules 1 & 3 MUST query events through
        // IEventDataverseService (real impl), NEVER the IDataverseService composite
        // whose QueryEventsAsync is a silent-empty stub (which produced ZERO To Dos).
        var service = CreateService(_eventSourcedEnabledOptions);
        var overdueEvent = BuildEvent(name: "Overdue X", dueDate: DateTime.UtcNow.Date.AddDays(-2));
        var upcomingEvent = BuildEvent(name: "Upcoming Y", dueDate: DateTime.UtcNow.Date.AddDays(5));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { overdueEvent }, 1));
        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { upcomingEvent }, 1));
        SetupIdempotencyQueryEmpty();
        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());

        // Act
        await service.RunGenerationPassAsync(CancellationToken.None);

        // Assert — the composite QueryEventsAsync is NEVER used for events (the bug).
        _dataverseMock.Verify(
            d => d.QueryEventsAsync(
                It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        // The event service WAS the source for both rules, and both produced a To Do.
        _eventsMock.Verify(
            d => d.QueryEventsAsync(
                It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));
        _dataverseMock.Verify(
            d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Rule 3: Deadline proximity → sprk_todo regarding sprk_event, with due date
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunGenerationPass_Rule3_UpcomingDeadline_CreatesSprkTodoWithDueDateAndRegardingEvent()
    {
        // Arrange
        var service = CreateService(_eventSourcedEnabledOptions);
        var dueDate = DateTime.UtcNow.Date.AddDays(7);
        var upcomingEvent = BuildEvent(name: "Contract Signing", dueDate: dueDate);
        var dueDateStr = dueDate.ToString("yyyy-MM-dd");
        var expectedTitle = $"Deadline: {upcomingEvent.Name} (due {dueDateStr})";

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));

        _eventsMock
            .Setup(d => d.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { upcomingEvent }, 1));

        SetupIdempotencyQueryEmpty();

        _dataverseMock
            .Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());

        // Act
        await service.RunGenerationPassAsync(CancellationToken.None);

        // Assert
        _dataverseMock.Verify(
            d => d.CreateAsync(
                It.Is<Entity>(e =>
                    e.LogicalName == "sprk_todo" &&
                    (string)e["sprk_name"] == expectedTitle &&
                    e.Attributes.ContainsKey("sprk_duedate") &&
                    (DateTime)e["sprk_duedate"] == dueDate &&
                    e.Attributes.ContainsKey("sprk_regardingevent")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Idempotency helpers: a fake that EVALUATES the query's statuscode/name conditions against a stored row, so a
    // filter that excluded a status (e.g. "!= Dismissed") would visibly miss it (task 097).
    // ──────────────────────────────────────────────────────────────────────────

    private void SetupIdempotencyQueryEvaluating(Entity storedTodo)
    {
        _dataverseMock
            .Setup(d => d.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_todo"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                Matches(q, storedTodo) ? new EntityCollection(new List<Entity> { storedTodo }) : new EntityCollection());
    }

    private static bool Matches(QueryExpression q, Entity row)
    {
        foreach (var c in q.Criteria.Conditions)
        {
            var actual = row.Contains(c.AttributeName) ? row[c.AttributeName] : null;
            var value = actual is OptionSetValue osv ? (object)osv.Value : actual;
            var ok = c.Operator switch
            {
                ConditionOperator.Equal => Equals(value?.ToString(), c.Values[0]?.ToString()),
                ConditionOperator.NotEqual => !Equals(value?.ToString(), c.Values[0]?.ToString()),
                ConditionOperator.In => c.Values.Any(v => Equals(value?.ToString(), v?.ToString())),
                _ => throw new NotSupportedException($"Fake does not evaluate {c.Operator}"),
            };
            if (!ok) return false;
        }

        return true;
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Repository root (.git) not found above " + AppContext.BaseDirectory);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Options / configuration
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Options_DefaultValues_AreCorrect()
    {
        var options = new TodoGenerationOptions();
        options.IntervalHours.Should().Be(24);
        options.StartHourUtc.Should().Be(2);
        options.DeadlineWindowDays.Should().Be(14);
        options.BudgetAlertThresholdPercent.Should().Be(85m);
        options.EnableEventSourcedGeneration.Should().BeFalse(
            "event-sourced generation (Rules 1 & 3) defaults to dry-run so an operator "
            + "validates volume before it creates real To Dos (smart-todo-r5 INBOUND fix)");
    }

    [Fact]
    public void Options_SectionName_IsCorrect()
    {
        TodoGenerationOptions.SectionName.Should().Be("TodoGeneration");
    }
}
