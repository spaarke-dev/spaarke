using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Models;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Ai.PublicContracts;

/// <summary>
/// Seam tests for the <see cref="IActionSeam"/> facade (task 031 / FR-07, ADR-013).
/// </summary>
/// <remarks>
/// <para>
/// PROOF of the task's core goal: each seam method is invokable and produces the correct Dataverse
/// write with <b>NO</b> <c>NodeExecutionContext</c>, <b>NO</b> playbook run, and <b>NO</b> chat session
/// constructed anywhere in this file (note the usings — none reference <c>Services.Ai.Nodes</c>,
/// <c>NodeExecutionContext</c>, <c>PlaybookNodeDto</c>, or any chat/playbook type). Only the
/// Dataverse-boundary services are doubled, exactly as the node-executor seam tests do.
/// </para>
/// <para>
/// Because the facade delegates to the SAME cores the executors call, the writes asserted here match
/// the writes task 030's characterization tests pin for the executors — that is the "byte-for-byte
/// parity" claim, demonstrated from the non-playbook entry point.
/// </para>
/// </remarks>
public class ActionSeamTests
{
    private readonly Mock<IGenericEntityService> _entityServiceMock;
    private readonly Mock<IFieldMappingDataverseService> _fieldMappingMock;
    private readonly Mock<IServiceScopeFactory> _scopeFactoryMock;

    private static readonly JsonSerializerOptions MetadataCacheJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly Guid RecipientId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CreatedNotificationId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CorrelationGuid = Guid.Parse("33333333-3333-3333-3333-333333333333");

    public ActionSeamTests()
    {
        _entityServiceMock = new Mock<IGenericEntityService>();
        _entityServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreatedNotificationId);
        _entityServiceMock
            .Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());

        _fieldMappingMock = new Mock<IFieldMappingDataverseService>();
        _fieldMappingMock
            .Setup(s => s.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _scopeFactoryMock = new Mock<IServiceScopeFactory>(MockBehavior.Strict);
    }

    /// <param name="scopeFactory">#1548: the scopes the seam resolves its recipient access check from. The default strict factory
    /// creates none, so a test whose notification names a regarding record must pass one (or it reads as unverified).</param>
    private IActionSeam CreateSeam(IServiceScopeFactory? scopeFactory = null) => new ActionSeam(
        _entityServiceMock.Object,
        _fieldMappingMock.Object,
        scopeFactory ?? _scopeFactoryMock.Object,
        Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
        new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
        Sprk.Bff.Api.Tests.TestInfrastructure.IdentityNormalizationFixtures.NoLinkedContact(),
        Moq.Mock.Of<Spaarke.Dataverse.ICommunicationDataverseService>(),
        NullLogger<ActionSeam>.Instance, new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);

    // ── CreateNotification: parity + negative case ────────────────────────────────────────────

    [Fact]
    public async Task CreateNotificationAsync_WithValidRequest_WritesSameAppNotificationFieldSetAsExecutor()
    {
        // Arrange — no NodeExecutionContext anywhere; the caller supplies plain values.
        Entity? captured = null;
        _entityServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => captured = e)
            .ReturnsAsync(CreatedNotificationId);

        var request = new CreateNotificationRequest
        {
            Title = "New document uploaded",
            Body = "A document was uploaded to your matter.",
            Category = "document-upload",
            RecipientId = RecipientId,
            Source = "playbook",
            CorrelationId = CorrelationGuid.ToString()
        };

        // Act
        var result = await CreateSeam().CreateNotificationAsync(request, CancellationToken.None);

        // Assert — result
        result.Success.Should().BeTrue();
        result.Skipped.Should().BeFalse();
        result.NotificationId.Should().Be(CreatedNotificationId);
        result.Error.Should().BeNull();

        // Assert — SAME field set the CreateNotification node executor writes today (parity with the
        // task-030 characterization test), reached without a playbook run.
        captured.Should().NotBeNull();
        captured!.LogicalName.Should().Be("appnotification");
        captured.Attributes.Keys.Should().BeEquivalentTo(new[]
        {
            "title", "body", "priority", "toasttype", "ownerid",
            "ttlinseconds", "sprk_category", "sprk_source", "sprk_playbookrunid"
        });
        captured.GetAttributeValue<OptionSetValue>("priority").Value.Should().Be(200_000_000);
        captured.GetAttributeValue<OptionSetValue>("toasttype").Value.Should().Be(200_000_000);
        captured.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(RecipientId);
        captured.GetAttributeValue<int>("ttlinseconds").Should().Be(604800);
        captured.GetAttributeValue<string>("sprk_source").Should().Be("playbook");
        captured.GetAttributeValue<string>("sprk_playbookrunid").Should().Be(CorrelationGuid.ToString());
    }

    [Fact]
    public async Task CreateNotificationAsync_WithNonPlaybookSource_WritesCallerSuppliedSourceValue()
    {
        // Proves the formerly playbook-baked field is now caller-controlled (Phase 4/5 need this).
        Entity? captured = null;
        _entityServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => captured = e)
            .ReturnsAsync(CreatedNotificationId);

        var request = new CreateNotificationRequest
        {
            Title = "Communication arrived",
            Body = "A new message arrived.",
            RecipientId = RecipientId,
            Source = "communication-arrived",
            CorrelationId = "corr-42"
        };

        var result = await CreateSeam().CreateNotificationAsync(request, CancellationToken.None);

        result.Success.Should().BeTrue();
        captured!.GetAttributeValue<string>("sprk_source").Should().Be("communication-arrived");
        captured.GetAttributeValue<string>("sprk_playbookrunid").Should().Be("corr-42");
    }

    [Fact]
    public async Task CreateNotificationAsync_WithNoRecipient_ReturnsTypedFailureAndNeverCreates()
    {
        // Negative/authorization case (criterion 7): no recipient → typed failure, not a throw/no-op.
        var request = new CreateNotificationRequest
        {
            Title = "Orphan",
            Body = "Nobody",
            RecipientId = null
        };

        var result = await CreateSeam().CreateNotificationAsync(request, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("recipientId is required");
        result.NotificationId.Should().BeNull();
        _entityServiceMock.Verify(
            s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateNotificationAsync_RegardingIdWithoutRegardingType_IsAValidationFailure_NotAnUnverifiedCheck()
    {
        // #1548: a malformed request is the caller's error, reported as such; the recipient check is never asked
        // (the default strict scope factory would make an asked check read as recipient_access_unverified).
        var request = new CreateNotificationRequest
        {
            Title = "Shared",
            Body = "Body",
            RecipientId = RecipientId,
            RegardingId = RegardingDocument,
            RegardingType = " ",
        };

        var result = await CreateSeam().CreateNotificationAsync(request, CancellationToken.None);

        result.Should().Be(new CreateNotificationResult(false, null, false, "regardingType is required when regardingId is given"));
        _entityServiceMock.Verify(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateNotificationAsync_WithDuplicateUnread_SkipsCreate()
    {
        // Idempotency parity — reached without a playbook run.
        _entityServiceMock
            .Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("appnotification") { Id = Guid.NewGuid() } }));

        var request = new CreateNotificationRequest
        {
            Title = "Dup",
            Body = "Body",
            Category = "document-upload",
            RecipientId = RecipientId,
            RegardingId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            RegardingType = "sprk_document"
        };

        // #1548: the recipient may read the document, so the duplicate check (not the access check) decides.
        var result = await CreateSeam(AllowedRecipient()).CreateNotificationAsync(request, CancellationToken.None);

        result.Success.Should().BeTrue();
        result.Skipped.Should().BeTrue();
        result.SkipReason.Should().Be("Duplicate unread notification exists");
        _entityServiceMock.Verify(
            s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ── #1548: the recipient access check's three answers, as the seam reports them ─────────────────────────────────

    private static readonly Guid RegardingDocument = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static CreateNotificationRequest Regarding() => new()
    {
        Title = "Shared",
        Body = "Body",
        Category = "document-upload",
        RecipientId = RecipientId,
        RegardingId = RegardingDocument,
        RegardingType = "sprk_document",
    };

    private static IServiceScopeFactory AllowedRecipient() =>
        NotificationRecipientAccessDoubles.ScopeFactoryWith(NotificationRecipientAccessDoubles.Answering(NotificationRecipientDecision.Allowed).Object);

    [Fact]
    public async Task CreateNotificationAsync_RecipientRefused_IsASkip_WithTheRefusalReason_AndWritesNothing()
    {
        var scopes = NotificationRecipientAccessDoubles.ScopeFactoryWith(
            NotificationRecipientAccessDoubles.Answering(NotificationRecipientDecision.Refused).Object);

        var result = await CreateSeam(scopes).CreateNotificationAsync(Regarding(), CancellationToken.None);

        result.Should().Be(new CreateNotificationResult(true, null, true, null, NotificationRecipientAccess.SkipReason));
        _entityServiceMock.Verify(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _entityServiceMock.Verify(
            s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never,
            "a withheld notification is not looked up as a duplicate");
    }

    [Fact]
    public async Task CreateNotificationAsync_RecipientUnverified_IsAFailure_WithItsCode_NotASkip()
    {
        var scopes = NotificationRecipientAccessDoubles.ScopeFactoryWith(
            NotificationRecipientAccessDoubles.Answering(NotificationRecipientDecision.Unverified).Object);

        var result = await CreateSeam(scopes).CreateNotificationAsync(Regarding(), CancellationToken.None);

        result.Should().Be(new CreateNotificationResult(false, null, false, CreateNotificationResult.RecipientAccessUnverified));
        result.Error.Should().Be("recipient_access_unverified");
        _entityServiceMock.Verify(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateNotificationAsync_CheckNotResolvable_IsUnverified_NotADuplicate()
    {
        // The default strict scope factory creates no scope: the check cannot even be resolved. Fail closed, as a failure.
        var result = await CreateSeam().CreateNotificationAsync(Regarding(), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Skipped.Should().BeFalse();
        result.Error.Should().Be(CreateNotificationResult.RecipientAccessUnverified);
        _entityServiceMock.Verify(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateNotificationAsync_RecipientAllowed_IsWritten_WithNoSkipReason()
    {
        var result = await CreateSeam(AllowedRecipient()).CreateNotificationAsync(Regarding(), CancellationToken.None);

        result.Should().Be(new CreateNotificationResult(true, CreatedNotificationId, false, null));
        result.SkipReason.Should().BeNull();
    }

    // ── CreateTask: parity + degraded success ─────────────────────────────────────────────────

    [Fact]
    public async Task CreateTaskAsync_WithValidRequest_WritesSameSprkEventTaskFieldSetAsExecutor()
    {
        // Parity with the executor: a Spaarke task is a sprk_event (event type = Task), NOT the OOB `task`
        // activity (corrected 2026-08-06). Regarding maps to sprk_event's typed lookup (sprk_matter → sprk_regardingmatter).
        var regardingId = Guid.Parse("66666666-6666-6666-6666-666666666666");
        var ownerId = Guid.Parse("77777777-7777-7777-7777-777777777777");
        var createdTaskId = Guid.Parse("55555555-5555-5555-5555-555555555555");
        Entity? captured = null;
        _entityServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => captured = e)
            .ReturnsAsync(createdTaskId);

        var request = new CreateTaskRequest
        {
            Subject = "Review contract",
            Description = "Please review.",
            DueDate = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            RegardingObjectId = regardingId,
            RegardingObjectType = "sprk_matter",
            OwnerId = ownerId
        };

        var result = await CreateSeam().CreateTaskAsync(request, CancellationToken.None);

        result.Success.Should().BeTrue();
        result.TaskId.Should().Be(createdTaskId);
        captured.Should().NotBeNull();
        captured!.LogicalName.Should().Be("sprk_event");
        captured.Attributes.Keys.Should().BeEquivalentTo(new[]
        {
            // statuscode added 2026-09-29: TaskActionCore now sets Open (659490001) EXPLICITLY, because
            // the sprk_event default is Draft(1) and DailyBriefingCollector's task channels filter on
            // statuscode = Open -- so a Draft task is invisible to the briefing meant to surface it.
            "sprk_eventname", "sprk_eventtype_ref", "sprk_description", "sprk_duedate", "sprk_regardingmatter", "ownerid",
            "statuscode",
            // The ADR-024 regarding pair, added by unified-access-control-r2 task 156 (owner decisions round 8 item 2,
            // F-051-6): id, name and url (the record type too when a sprk_recordtype_ref row is found; the mock finds none).
            "sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl"
        });
        captured.GetAttributeValue<EntityReference>("sprk_eventtype_ref").Id.Should().Be(
            Guid.Parse("124f5fc9-98ff-f011-8406-7c1e525abd8b"), "event type = Task");
        captured.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(regardingId);
        // unified-access-control-r2 task 146: owned by the record's team (the resolver's answer), not the supplied
        // user (task 152 carries the assignee in Assigned To; owner B2).
        captured.GetAttributeValue<EntityReference>("ownerid").LogicalName.Should().Be("team");
        captured.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(
            Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble.DefaultTeamId);
        captured.GetAttributeValue<EntityReference>("ownerid").Id.Should().NotBe(ownerId);
    }

    // Task 098: sprk_duedate / sprk_finalduedate are Date Only. The SDK stores a Local-kind DateTime's UTC date
    // (probed live: 22:00 EDT on 10-20 was stored as 10-21), and ToUniversalTime() moved any non-UTC midnight by the
    // machine offset. The calendar date AS WRITTEN is what reaches the column: midnight, Unspecified. On a UTC machine
    // the Local case shows the pre-fix defect only through the time component; on any machine west or east of UTC
    // it shows the day change itself. CreateTaskNodeExecutorSeamTests' offset case changes the day on every machine.
    [Theory]
    [InlineData(DateTimeKind.Local, 22)]
    [InlineData(DateTimeKind.Unspecified, 0)]
    [InlineData(DateTimeKind.Utc, 23)]
    public async Task CreateTaskAsync_WritesTheCalendarDateAsWritten(DateTimeKind kind, int hour)
    {
        Entity? captured = null;
        _entityServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => captured = e)
            .ReturnsAsync(Guid.NewGuid());

        await CreateSeam().CreateTaskAsync(new CreateTaskRequest
        {
            Subject = "Calendar date",
            DueDate = new DateTime(2026, 10, 20, hour, 0, 0, kind),
            FinalDueDate = new DateTime(2026, 10, 22, hour, 0, 0, kind),
        }, CancellationToken.None);

        var due = captured!.GetAttributeValue<DateTime>("sprk_duedate");
        due.Should().Be(new DateTime(2026, 10, 20));
        due.Kind.Should().Be(DateTimeKind.Unspecified);
        captured.GetAttributeValue<DateTime>("sprk_finalduedate").Should().Be(new DateTime(2026, 10, 22));
    }

    [Fact]
    public async Task CreateTaskAsync_RegardingAnOwnershipParentWithNoTaskColumn_IsRefusedWithItsCode_AndWritesNothing()
    {
        // UAC task 194b V-fix (verifier A F1): the ad-hoc and enrichment callers get the named reason (the ad-hoc route
        // answers it as a 422), never a degraded success.
        var result = await CreateSeam().CreateTaskAsync(
            new CreateTaskRequest { Subject = "X", RegardingObjectId = Guid.NewGuid(), RegardingObjectType = "sprk_todo" },
            CancellationToken.None);

        result.Success.Should().BeFalse();
        result.TaskId.Should().Be(Guid.Empty);
        result.Error.Should().StartWith(Sprk.Bff.Api.Services.Ai.Nodes.TaskActionCore.RegardingNotFilableCode);
        _entityServiceMock.Verify(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateTaskAsync_WhenCreateThrows_ReturnsDegradedSuccessWithEmptyTaskId()
    {
        _entityServiceMock
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse rejected"));

        var result = await CreateSeam().CreateTaskAsync(
            new CreateTaskRequest { Subject = "X" }, CancellationToken.None);

        result.Success.Should().BeTrue();
        result.TaskId.Should().Be(Guid.Empty);
    }

    // ── UpdateRecord: coercion parity + fail-loud negative case ───────────────────────────────

    [Fact]
    public async Task UpdateRecordAsync_WithTypedMappings_CoercesSamePayloadAsExecutor()
    {
        var recordId = Guid.NewGuid();
        UseMetadataFor("sprk_document", BuildDocumentMetadata());
        Dictionary<string, object?>? captured = null;
        _fieldMappingMock
            .Setup(s => s.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object?>, Guid?, CancellationToken>((_, _, fields, _, _) => captured = fields)
            .Returns(Task.CompletedTask);

        var request = new UpdateRecordRequest
        {
            EntityLogicalName = "sprk_document",
            RecordId = recordId,
            FieldMappings = new[]
            {
                new ActionFieldMapping("sprk_summary", ActionFieldType.String, "Free-form summary"),
                new ActionFieldMapping("sprk_status", ActionFieldType.Choice, "Complete",
                    new Dictionary<string, int> { ["pending"] = 100000000, ["complete"] = 100000002 }),
                new ActionFieldMapping("sprk_isconfidential", ActionFieldType.Boolean, "yes"),
                new ActionFieldMapping("sprk_partycount", ActionFieldType.Number, "42")
            }
        };

        var result = await CreateSeam().UpdateRecordAsync(request, CancellationToken.None);

        result.Success.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!["sprk_summary"].Should().Be("Free-form summary");
        captured["sprk_status"].Should().Be(100000002);
        captured["sprk_isconfidential"].Should().Be(true);
        captured["sprk_partycount"].Should().Be(42);
    }

    [Fact]
    public async Task UpdateRecordAsync_WithInvalidChoiceLabel_ReturnsTypedFailureAndNeverPatches()
    {
        var recordId = Guid.NewGuid();
        UseMetadataFor("sprk_document", BuildDocumentMetadata());

        var request = new UpdateRecordRequest
        {
            EntityLogicalName = "sprk_document",
            RecordId = recordId,
            FieldMappings = new[]
            {
                new ActionFieldMapping("sprk_documenttype", ActionFieldType.String, "Bogus")
            }
        };

        var result = await CreateSeam().UpdateRecordAsync(request, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("Bogus");
        result.Error.Should().Contain("Contract");
        _fieldMappingMock.Verify(
            s => s.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ── Invoice-family refusal (ebilling-r1 #2081 follow-up): the stable code is printed ONCE ────────────────────────────

    /// <summary>The refusal text the guard builds already carries its code in parentheses, so the seam must not prefix it again.</summary>
    private const string ReadFailedMessage =
        "The invoice-family core-record rule refused this write (invoice_family_read_failed); nothing was written.";

    [Theory]
    [InlineData(false)] // a plain rename: used to be let through unread, creating an orphan row when the id was stale
    [InlineData(true)] // a lookup write: used to be refused, but with the code printed twice
    public async Task UpdateRecordAsync_AnInvoiceFamilyRefusal_PrintsTheCodeOnce_AndPinsTheExactMessage(bool writesALookup)
    {
        // The guard cannot read the stored row, so it fails closed: a rename runs in a scope with no IGenericEntityService. A
        // lookup write needs one for its entity set (uac-r2 #2091 round 4, merged 2026-10-18), so it gets one whose row read
        // faults. A fresh scope per CreateScope: the core disposes each one it opens.
        var services = new ServiceCollection();
        if (writesALookup)
        {
            var unreadable = new Mock<IGenericEntityService>(MockBehavior.Strict);
            unreadable.Setup(e => e.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, CancellationToken _) => table + "s");
            unreadable.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("socket"));
            services.AddSingleton(unreadable.Object);
        }

        var provider = services.BuildServiceProvider();
        _scopeFactoryMock.Setup(f => f.CreateScope()).Returns(() => provider.CreateScope());

        var result = await CreateSeam().UpdateRecordAsync(new UpdateRecordRequest
        {
            EntityLogicalName = "sprk_invoice",
            RecordId = Guid.NewGuid(),
            LegacyFields = writesALookup ? null : new Dictionary<string, string?> { ["sprk_name"] = "Renamed" },
            Lookups = writesALookup ? [new ActionLookup("sprk_matter", "sprk_matter", Guid.NewGuid().ToString())] : null,
        }, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Error.Should().Be(ReadFailedMessage);
        System.Text.RegularExpressions.Regex.Matches(result.Error!, "invoice_family_read_failed").Count.Should().Be(1);
        _fieldMappingMock.Verify(
            s => s.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Task 045b: the invoice-family guard runs before the regarding-pair planner (so the test above keeps the guard's code
    /// when both reads fail). The other half: the guard's read answers and the planner's row read faults — still fail closed,
    /// the planner's own refusal, and nothing is written.
    /// </summary>
    [Fact]
    public async Task UpdateRecordAsync_AnInvoiceWhosePairPlannerReadFails_AfterTheFamilyGuardPassed_WritesNothing()
    {
        var invoice = Guid.NewGuid();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities
            .Setup(e => e.RetrieveAsync("sprk_invoice", invoice, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
                columns.Contains("sprk_regardingrecordid", StringComparer.OrdinalIgnoreCase)
                    ? Task.FromException<Entity>(new TimeoutException("socket")) // the planner's row read
                    : Task.FromResult(new Entity(table, id)));                  // the guard's stored-lookup read
        var provider = new ServiceCollection().AddSingleton(entities.Object).BuildServiceProvider();
        _scopeFactoryMock.Setup(f => f.CreateScope()).Returns(() => provider.CreateScope());

        var result = await CreateSeam().UpdateRecordAsync(new UpdateRecordRequest
        {
            EntityLogicalName = "sprk_invoice",
            RecordId = invoice,
            LegacyFields = new Dictionary<string, string?> { ["sprk_regardingrecordid"] = Guid.NewGuid().ToString("D") },
        }, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(RecordOwnerRefusal.ParentUndetermined);
        entities.Verify(e => e.RetrieveAsync("sprk_invoice", invoice,
            It.Is<string[]>(c => !c.Contains("sprk_regardingrecordid")), It.IsAny<CancellationToken>()), Times.Once,
            "the family guard read first, and passed (the payload moves no lookup it decides on)");
        _fieldMappingMock.Verify(
            s => s.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _fieldMappingMock.Verify(
            s => s.UpdateRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(), It.IsAny<Guid?>()),
            Times.Never);
        _fieldMappingMock.Verify(
            s => s.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ── UpdateRecord: a proposal a real person confirmed (#2257 with #2253) ───────────────────

    private static readonly Guid ConfirmingUser = Guid.Parse("22570000-0000-4000-8000-00000000a0c1");

    /// <summary>
    /// The #2251 / #2253 sets a playbook run's write is refused even AS its person (the must-fire tests in
    /// <c>UpdateRecordNodeExecutorRunIdentityTests</c> and <c>OutputMappingRunIdentityTests</c>): an access table, an access
    /// column on a non-root table, a secure root's container.
    /// </summary>
    public static TheoryData<string, string, string, string> AccessSetWrites => new()
    {
        { "sprk_communicationaccount", "sprk_name", "x", InheritedAccessPermission.AppOnlyAccessTableWriteReasonCode },
        { "team", "name", "x", InheritedAccessPermission.AppOnlyAccessColumnWriteReasonCode },
        { "sprk_matter", "sprk_containerid", "b!confirmed", InheritedAccessPermission.AppOnlySecureRootWriteReasonCode },
    };

    private static UpdateRecordRequest ConfirmedProposal(string table, Guid recordId, string column, string value, Guid? user) => new()
    {
        EntityLogicalName = table,
        RecordId = recordId,
        LegacyFields = new Dictionary<string, string?> { [column] = value },
        ImpersonateSystemUserId = user,
    };

    [Theory]
    [MemberData(nameof(AccessSetWrites))]
    public async Task UpdateRecordAsync_AConfirmedProposalOfARealPerson_OntoAnAccessTableOrColumn_IsWrittenAsThatPerson(
        string table, string column, string value, string code)
    {
        // Must not fire: ActionSeam's apply is the person's own confirmed edit, so the deny-lists are not asked; the
        // impersonated Dataverse write (MSCRMCallerID) decides it on that person's own privileges and field security.
        var recordId = Guid.NewGuid();

        var result = await CreateSeam().UpdateRecordAsync(
            ConfirmedProposal(table, recordId, column, value, ConfirmingUser), CancellationToken.None);

        result.Success.Should().BeTrue(result.Error);
        result.Error.Should().BeNull($"{code} is for a payload no person confirmed");
        _fieldMappingMock.Verify(s => s.UpdateExistingRecordFieldsAsync(
            table, recordId, It.Is<Dictionary<string, object?>>(f => f.ContainsKey(column)), ConfirmingUser,
            It.IsAny<CancellationToken>()), Times.Once);
        _fieldMappingMock.Verify(s => s.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), null, It.IsAny<CancellationToken>()),
            Times.Never, "a confirmed proposal is written AS its person, never app-only");
    }

    /// <summary>A communication's internal-only flag is a message column too, so a proposal written AS its person is refused it as
    /// well; with no person, the access-column refusal answers first.</summary>
    [Fact]
    public async Task UpdateRecordAsync_OntoACommunicationsInternalOnlyFlag_IsRefused_WithAPersonAndWithout()
    {
        foreach (var (user, code) in new (Guid?, string)[]
                 {
                     (ConfirmingUser, Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.MessageServicesOnlyReasonCode),
                     (null, InheritedAccessPermission.AppOnlyAccessColumnWriteReasonCode),
                 })
        {
            var result = await CreateSeam().UpdateRecordAsync(
                ConfirmedProposal("sprk_communication", Guid.NewGuid(), "sprk_isinternalonly", "false", user), CancellationToken.None);

            result.Success.Should().BeFalse();
            result.Error.Should().Contain($"({code})");
        }

        _fieldMappingMock.Verify(s => s.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [MemberData(nameof(AccessSetWrites))]
    public async Task UpdateRecordAsync_AConfirmedProposal_ThePersonMayNotWrite_IsRefusedByDataverse_AndNeverAppOnly(
        string table, string column, string value, string code)
    {
        // Skipping the deny-lists is not skipping the person's rights: Dataverse refuses the impersonated write.
        _fieldMappingMock
            .Setup(s => s.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), ConfirmingUser,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("403 (Forbidden)", inner: null, System.Net.HttpStatusCode.Forbidden));

        var act = () => CreateSeam().UpdateRecordAsync(
            ConfirmedProposal(table, Guid.NewGuid(), column, value, ConfirmingUser), CancellationToken.None);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden);
        _fieldMappingMock.Verify(s => s.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), null, It.IsAny<CancellationToken>()),
            Times.Never, $"a refused person's write is never repeated app-only ({code} not asked)");
    }

    [Theory]
    [MemberData(nameof(AccessSetWrites))]
    public async Task UpdateRecordAsync_WithNoPerson_OntoAnAccessTableOrColumn_IsRefused_AndNeverPatches(
        string table, string column, string value, string code)
    {
        // The bound: the same payload with no person to confirm it is asked every set (WriteIdentity.AppOnly).
        var result = await CreateSeam().UpdateRecordAsync(
            ConfirmedProposal(table, Guid.NewGuid(), column, value, user: null), CancellationToken.None);

        result.Success.Should().BeFalse();
        // Master merge: the seam prints the stable code once (ebilling-r1 #2081 follow-up); a refusal that already ends with
        // "(code)" is not prefixed again, so the code is asserted by that form, exactly once.
        result.Error.Should().Contain($"({code})");
        System.Text.RegularExpressions.Regex.Matches(result.Error!, System.Text.RegularExpressions.Regex.Escape(code)).Count.Should().Be(1);
        _fieldMappingMock.Verify(s => s.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Helpers (metadata cache-HIT for the Choice fail-loud path) ────────────────────────────

    private void UseMetadataFor(string entityLogicalName, EntityMetadataDto dto)
    {
        var cacheKey = $"sdap:dv:entitymetadata:v2:{entityLogicalName.ToLowerInvariant()}";
        var cacheMock = new Mock<IDistributedCache>();
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(dto, MetadataCacheJsonOptions));
        cacheMock
            .Setup(c => c.GetAsync(cacheKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(bytes);

        var metadataService = new MetadataService(
            Mock.Of<IDataverseService>(),
            cacheMock.Object,
            NullLogger<MetadataService>.Instance);

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock
            .Setup(sp => sp.GetService(typeof(MetadataService)))
            .Returns(metadataService);

        var scopeMock = new Mock<IServiceScope>();
        scopeMock.Setup(s => s.ServiceProvider).Returns(serviceProviderMock.Object);

        _scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);
    }

    private static EntityMetadataDto BuildDocumentMetadata(string entity = "sprk_document") =>
        new(
            LogicalName: entity,
            PrimaryIdAttribute: $"{entity}id",
            PrimaryNameAttribute: "sprk_name",
            Attributes: new List<AttributeDto>
            {
                new(
                    LogicalName: "sprk_documenttype",
                    AttributeType: "Picklist",
                    Format: null,
                    IsPrimaryName: false,
                    IsPrimaryId: false,
                    OptionSet: new OptionSetDto(new List<OptionDto>
                    {
                        new(100000000, "Contract", null),
                        new(100000001, "Invoice", null),
                        new(100000012, "Other", null)
                    })),
                new(
                    LogicalName: "sprk_summary",
                    AttributeType: "Memo",
                    Format: null,
                    IsPrimaryName: false,
                    IsPrimaryId: false,
                    OptionSet: null)
            });
}
