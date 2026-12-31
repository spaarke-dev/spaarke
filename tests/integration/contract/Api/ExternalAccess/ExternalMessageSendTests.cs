using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// FR-11 (spaarke-SPA-external-access-platform-r3 task 034): <c>POST /api/v1/external/{root}/{id}/messages</c>.
/// Driven through <see cref="ExternalMessageEndpoints.PostMessageCoreAsync"/> → the PRODUCTION module registry (built by
/// <c>AddExternalAccess</c>: the real Tier-2 predicates, partner switch included) → the REAL
/// <see cref="CommunicationService.PostToRecordThreadAsync"/> (real filing step, real creator stamp). Doubled are only the
/// I/O boundaries: the Dataverse create (<see cref="IGenericEntityService"/>, which records the row), the gate's record
/// read, the ownership resolver, the thread resolver, and the channel senders — which THROW, so any email/chat send fails
/// the test. The read-back runs the REAL task-033 read over the row the post created, as Dataverse would return it.
/// </summary>
public class ExternalMessageSendTests
{
    private const int PlainText = 100000000;
    private const int Html = 100000001;
    private const int Incoming = 100000000;
    private const int Outgoing = 100000001;
    private const int StatusSend = 659490002;
    private const int StatusDelivered = 659490003;
    private const int TypeMessage = 100000004;

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly List<Entity> _created = new();
    private readonly Mock<IThreadResolver> _threads = new();
    private readonly ThrowingSender _emailSender = new(CommunicationType.Email);
    private readonly ThrowingSender _messageSender = new(CommunicationType.Message);
    private readonly Mock<ICommunicationDataverseService> _communicationDataverse = new(MockBehavior.Strict);
    private readonly RecordOwnershipResolverDouble _ownership = new();
    private readonly List<(string Entity, Guid Id, string[]? Select)> _recordReads = new();
    private readonly Dictionary<(string Entity, Guid Id), IReadOnlyDictionary<string, object?>> _records = new();
    private readonly Guid _threadId = Guid.NewGuid();

    // Task 187 D4: the post gate's secure-flag and live-parent reads, the REAL ones over a fake Web API, passed as the route
    // passes them (PostMessageAsync).
    private readonly ExternalRootEventReadTests.FakeDataverse _roots = new();

    // Read-back (task 033 read) doubles.
    private readonly Mock<IAppOnlyCommunicationQuery> _appOnly = new();
    private readonly Mock<ISystemUserIdentityResolver> _identity = new(MockBehavior.Strict);
    private string? _lastReadOData;

    public ExternalMessageSendTests()
    {
        _entities
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => _created.Add(e))
            .ReturnsAsync(() => Guid.NewGuid());
        // The shared outbound message-thread step resolves through ResolveAndAssignAsync (master #1629: it returns the
        // ThreadAssignment carrying the grant audience, not a bare thread id), so that is the seam this post reaches.
        _threads
            .Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ThreadAssignment.NoGrant(_threadId));
    }

    /// <summary>A channel sender that fails the test if the post ever reaches it (no email, no chat send — FR-11).</summary>
    private sealed class ThrowingSender : ICommunicationChannelSender
    {
        public ThrowingSender(CommunicationType type) => SupportedType = type;
        public CommunicationType SupportedType { get; }
        public int Calls { get; private set; }

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException($"FR-11: a thread post must not send ({SupportedType}).");
        }
    }

    // ── principals ──────────────────────────────────────────────────────────────────────────────────

    private static CallerPrincipal Ciam(
        Guid? project = null,
        ExternalAccessLevel projectLevel = ExternalAccessLevel.Collaborate,
        Guid? matter = null,
        AccessRights matterRights = AccessRights.Read | AccessRights.Create | AccessRights.Write,
        Guid? workAssignment = null,
        AccessRights workAssignmentRights = AccessRights.Read | AccessRights.Create | AccessRights.Write,
        Guid? contactId = null) => new()
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = contactId ?? Guid.NewGuid(),
            Email = "partner@outside.test",
            ProjectAccess = project is { } p
            ? new[] { CallerProjectAccess.FromLevel(p, projectLevel) }
            : Array.Empty<CallerProjectAccess>(),
            MatterAccess = matter is { } m
            ? new Dictionary<Guid, AccessRights> { [m] = matterRights }
            : new Dictionary<Guid, AccessRights>(),
            WorkAssignmentAccess = workAssignment is { } w
            ? new Dictionary<Guid, AccessRights> { [w] = workAssignmentRights }
            : new Dictionary<Guid, AccessRights>(),
        };

    private static CallerPrincipal WorkforceContact(Guid? project = null, Guid? contactId = null) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = contactId ?? Guid.NewGuid(),
        SystemUserId = null,
        Email = "staff@customer.test",
        ProjectAccess = project is { } p
            ? new[] { CallerProjectAccess.FromLevel(p, ExternalAccessLevel.Collaborate) }
            : Array.Empty<CallerProjectAccess>(),
    };

    private static CallerPrincipal SystemUser(Guid systemUserId, Guid? project = null) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Guid.NewGuid(), // a linked contact: the KIND is still systemuser (task 030 rule)
        SystemUserId = systemUserId,
        Email = "lawyer@spaarke.test",
        ProjectAccess = project is { } p
            ? new[] { CallerProjectAccess.FromLevel(p, ExternalAccessLevel.FullAccess) }
            : Array.Empty<CallerProjectAccess>(),
    };

    // ── fixture ─────────────────────────────────────────────────────────────────────────────────────

    private static ExternalModuleRegistry ProductionRegistry(bool partnerServiceRequestsEnabled = false)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ExternalAccess:PartnerServiceRequestsEnabled"] = partnerServiceRequestsEnabled ? "true" : "false",
        };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddExternalAccess();
        return services.BuildServiceProvider().GetRequiredService<ExternalModuleRegistry>();
    }

    private CommunicationService Service()
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = Array.Empty<ApprovedSenderConfig>(),
            DefaultMailbox = "noreply@contoso.com",
        };
        var accountService = new CommunicationAccountService(
            Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<CommunicationAccountService>>());
        var senderValidator = new ApprovedSenderValidator(
            Options.Create(options), accountService, Mock.Of<IDistributedCache>(), Mock.Of<ILogger<ApprovedSenderValidator>>());
        var dispatcher = new CommunicationChannelDispatcher(
            new ICommunicationChannelSender[] { _emailSender, _messageSender },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(Mock.Of<ILogger<EmlGenerationService>>())) });

        return new CommunicationService(
            dispatcher,
            senderValidator,
            _communicationDataverse.Object, // Strict: no systemuser/oid lookup (no OBO-style resolution) on this path
            _entities.Object,
            Mock.Of<IDocumentDataverseService>(MockBehavior.Strict),
            accountService,
            null!, // JobSubmissionService: the announcement cannot be queued (#4678), so it runs in the request
            Mock.Of<ICommunicationEnrichmentService>(MockBehavior.Strict),
            Options.Create(options),
            CoreAncestorResolverFixtures.Inert(),
            _ownership,
            Mock.Of<ILogger<CommunicationService>>(),
            _threads.Object,
            arrivedProducer: _arrived,
            restamp: _restamp);
    }

    /// <summary>#4948: set by the tests of the step after the post's create.</summary>
    private Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp? _restamp;

    [Fact]
    public async Task APost_RunsTheAfterCreateStepOnce_BeforeItsThreadStep()
    {
        // The row as filed under an invoice of the project; the invoice names another project once the post is created.
        var (project, invoice, newProject, posted) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var world = new StampWorld().Row("sprk_invoice", invoice, [("sprk_project", "sprk_project", newProject)]);
        _restamp = world.AfterWriteRestamp;
        _entities.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) =>
            {
                e["sprk_regardinginvoice"] = new EntityReference("sprk_invoice", invoice);
                e["sprk_regardingrecordid"] = invoice.ToString("D");
                e.Attributes.Remove("sprk_regardingrecordtype");
                world.Store(e, posted);
            })
            .ReturnsAsync(posted);
        Guid? atTheThreadStep = null;
        _threads.Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback(() => atTheThreadStep = world.Lookup("sprk_communication", posted, "sprk_regardingproject"))
            .ReturnsAsync(ThreadAssignment.NoGrant(_threadId));

        Created(await Post("projects", project, Ciam(project)));

        atTheThreadStep.Should().Be(newProject);
        world.Patches.Should().ContainSingle();
        AfterCreateSteps.BesidesTheStamp(world.RowOf("sprk_communication", posted))
            .Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(world.Created.Single()));
    }

    [Theory]
    [InlineData(AfterCreateSteps.Throws)]
    [InlineData(AfterCreateSteps.Fails)]
    [InlineData(AfterCreateSteps.DoesNotEnd)]
    public async Task APost_WhoseAfterCreateStepDoesNotFinish_IsAnsweredAsCreated(string state)
    {
        var project = Guid.NewGuid();
        _restamp = AfterCreateSteps.Of(state);

        Created(await Post("projects", project, Ciam(project)));

        _created.Should().ContainSingle();
        _threads.Verify(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>#4644: set by the tests that follow the post into the shared "message arrived" announcement.</summary>
    private CommunicationArrivedProducer? _arrived;

    /// <summary>The real producer over this fixture's Dataverse double; its first act is to read the message it announces.</summary>
    private CommunicationArrivedProducer Announcer() => new(
        _entities.Object,
        new CommunicationFanOutTargetingService(
            _entities.Object, new CommunicationAccessFilter(NullLogger<CommunicationAccessFilter>.Instance),
            new DenyAllThreadPrivateGrantProvider(), _identity.Object,
            new Sprk.Bff.Api.Tests.AccessControl.IdentityBinding.InMemoryContactIdentityStore(),
            NullLogger<CommunicationFanOutTargetingService>.Instance),
        new Sprk.Bff.Api.Services.Notifications.OutboxService(
            _entities.Object, NullLogger<Sprk.Bff.Api.Services.Notifications.OutboxService>.Instance),
        new NoDelivery(),
        Mock.Of<Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam>(MockBehavior.Strict),
        Mock.Of<IServiceScopeFactory>(MockBehavior.Strict),
        NullLogger<CommunicationArrivedProducer>.Instance);

    private sealed class NoDelivery() : Sprk.Bff.Api.Services.Notifications.SignalRDeliveryService(
        (ISystemUserIdentityResolver?)null, NullLogger<Sprk.Bff.Api.Services.Notifications.SignalRDeliveryService>.Instance);

    [Fact]
    public async Task APost_IsAnnouncedOnce_AndAFaultInTheAnnouncementDoesNotFailIt()
    {
        var project = Guid.NewGuid();
        var posted = Guid.NewGuid();
        _entities.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ReturnsAsync(posted);
        _entities.Setup(s => s.RetrieveAsync("sprk_communication", posted, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("transient Dataverse fault"));
        _arrived = Announcer();

        Created(await Post("projects", project, Ciam(project)));

        _entities.Verify(
            s => s.RetrieveAsync("sprk_communication", posted, It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task APostThatWasNotFiledInAConversation_IsNotAnnounced()
    {
        var project = Guid.NewGuid();
        _threads.Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no thread"));
        _arrived = Announcer();

        await Post("projects", project, Ciam(project));

        _entities.Verify(
            s => s.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private Task<IReadOnlyDictionary<string, object?>> ReadRecord(
        string entity, Guid id, string[]? select, CancellationToken ct)
    {
        _recordReads.Add((entity, id, select));
        return _records.TryGetValue((entity, id), out var record)
            ? Task.FromResult(record)
            : throw new RecordNotFoundException(entity, id);
    }

    private Task<IResult> Post(
        string root, Guid id, CallerPrincipal caller, string? body = "Can you confirm the filing date?",
        ExternalModuleRegistry? registry = null) =>
        Post(root, id, caller, new PostExternalMessageRequest { SprkBody = body }, registry);

    private Task<IResult> Post(
        string root, Guid id, CallerPrincipal caller, PostExternalMessageRequest? request,
        ExternalModuleRegistry? registry = null)
    {
        var data = _roots.NewService();
        return ExternalMessageEndpoints.PostMessageCoreAsync(
            root, id, request, caller, registry ?? ProductionRegistry(), ReadRecord, Service(), NullLogger.Instance,
            CancellationToken.None, data.GetNonSecureRootsAsync, data.GetLiveParentRootsAsync,
            hideInvoices: _invoiceHiding.Seam);
    }

    /// <summary>ebilling-r1 task 098: the (a') predicate the route passes; hides nothing unless a test says so.</summary>
    private InvoiceHidingStub _invoiceHiding = InvoiceHidingStub.NoneHidden();

    /// <summary>Task 036: a post with the Dataverse rights reader the route passes (the probe, as the caller), and (fix
    /// round 1, F1) its privilege reader.</summary>
    private Task<IResult> Post(
        string root, Guid id, CallerPrincipal caller,
        Func<string, Guid, CancellationToken, Task<AccessRights?>>? readCallerRights,
        Func<string, CancellationToken, Task<bool?>>? readCallerPrivilege = null)
    {
        var data = _roots.NewService();
        return ExternalMessageEndpoints.PostMessageCoreAsync(
            root, id, new PostExternalMessageRequest { SprkBody = "Can you confirm the filing date?" }, caller,
            ProductionRegistry(), ReadRecord, Service(), NullLogger.Instance, CancellationToken.None,
            data.GetNonSecureRootsAsync, data.GetLiveParentRootsAsync, readCallerRights, readCallerPrivilege,
            _invoiceHiding.Seam);
    }

    /// <summary>A request body bound exactly as the route binds it (System.Text.Json, web defaults).</summary>
    private static PostExternalMessageRequest Bind(string json) =>
        JsonSerializer.Deserialize<PostExternalMessageRequest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static Dictionary<string, object?> Lookup(Guid id, string entity) =>
        new(StringComparer.OrdinalIgnoreCase) { ["id"] = id, ["logicalName"] = entity, ["name"] = "n" };

    private Guid ServiceRequestRequestedBy(Guid contactId, Guid? invoice = null)
    {
        var request = Guid.NewGuid();
        var record = new Dictionary<string, object?>
        {
            ["id"] = request,
            ["sprk_requestedby"] = Lookup(contactId, "contact"),
        };
        if (invoice is { } linked)
            record["sprk_regardinginvoice"] = Lookup(linked, "sprk_invoice");
        _records[("sprk_servicerequest", request)] = record;
        return request;
    }

    private static ExternalMessageDto Created(IResult result)
    {
        var created = result.Should().BeOfType<Created<ExternalMessageDto>>().Subject;
        created.StatusCode.Should().Be(StatusCodes.Status201Created);
        return created.Value!;
    }

    private static void ShouldBeForbidden(IResult result, string reasonCode)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(reasonCode);
    }

    private static void ShouldBeBadRequest(IResult result, string errorCode)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(errorCode);
    }

    private void ShouldHaveWrittenNothing()
    {
        _created.Should().BeEmpty("a refused post creates no row");
        _entities.Verify(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _threads.VerifyNoOtherCalls();
    }

    private void ShouldHaveSentNothing()
    {
        _emailSender.Calls.Should().Be(0, "no email is sent (FR-11)");
        _messageSender.Calls.Should().Be(0, "no chat/ACS send either");
        // #4898: the row names its record's type, read once from the catalog. Nothing else is asked of this service.
        _communicationDataverse.Verify(s => s.QueryRecordTypeRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.AtMostOnce());
        _communicationDataverse.VerifyNoOtherCalls();
    }

    private Entity TheRow() => _created.Should().ContainSingle("exactly one sprk_communication").Subject;

    // ── the task-033 read over the created row ──────────────────────────────────────────────────────

    /// <summary>The created row as the app-only read would get it back from Dataverse (lookups as _x_value with their
    /// FormattedValue names; option sets as numbers).</summary>
    private static Dictionary<string, JsonElement> AsDataverseRow(
        Entity row, Guid id, string createdOn, string? sentByName = null, string? createdByContactName = null)
    {
        var result = new Dictionary<string, JsonElement>
        {
            ["sprk_communicationid"] = El(id.ToString("D")),
            ["createdon"] = El(createdOn),
            ["statecode"] = El(((OptionSetValue)row["statecode"]).Value),
        };
        foreach (var (key, value) in row.Attributes)
        {
            switch (value)
            {
                case OptionSetValue option:
                    result[key] = El(option.Value);
                    break;
                case EntityReference reference:
                    result[$"_{key}_value"] = El(reference.Id.ToString("D"));
                    var name = key switch
                    {
                        "sprk_sentby" => sentByName,
                        "sprk_createdbycontact" => createdByContactName,
                        _ => null,
                    };
                    if (name is not null)
                        result[$"_{key}_value@OData.Community.Display.V1.FormattedValue"] = El(name);
                    break;
                case string s:
                    result[key] = El(s);
                    break;
                case bool b:
                    result[key] = El(b);
                    break;
            }
        }

        // Task 130-0 fix round 3: the read selects every invoice link column, so a link that is not set comes back as an explicit null
        // (an absent column would read as an unread link, which is never visible).
        foreach (var column in InvoiceLinks.LinkColumnsOf("sprk_communication"))
            result.TryAdd($"_{column}_value", El<object?>(null));
        // Fix round 3c: and every live-parent lookup column (an absent one reads as unreadable).
        // The thread lookup is left to AppOnlySelectProjection.WithOpenThread, which gives a row without one the Open thread.
        foreach (var column in ExternalMultiRootRule.LiveParentSelect("sprk_communication").Where(c => c != "_sprk_communicationthread_value"))
            result.TryAdd(column, El<object?>(null));
        // ebilling-r1 task 130-0b F3b fix round 1: and every filing edge column the invoice ancestor walk follows (the read selects them).
        foreach (var column in InvoiceLinks.ParentValueColumnsOf("sprk_communication").Where(c => c != "_sprk_communicationthread_value"))
            result.TryAdd(column, El<object?>(null));
        // Fix round 3d: and the three root stamp columns (the post sets one; the read answers the others as explicit nulls).
        foreach (var column in new[] { "_sprk_regardingproject_value", "_sprk_regardingmatter_value", "_sprk_regardingworkassignment_value" })
            result.TryAdd(column, El<object?>(null));

        return result;
    }

    private static JsonElement El<T>(T value) => JsonSerializer.SerializeToElement(value);

    private Task<IResult> ReadBack(string root, Guid id, CallerPrincipal caller, params Dictionary<string, JsonElement>[] rows)
    {
        _appOnly
            .Setup(q => q.QueryAsync("sprk_communications", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, string?, CancellationToken>((_, odata, _) => _lastReadOData = odata)
            .ReturnsAsync(AppOnlySelectProjection.WithOpenThread(rows));
        // Owner decision D7: the read shows a row only when its thread reads Open; these cases are not about D7.
        _appOnly
            .Setup(q => q.QueryAsync("sprk_communicationthreads", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns<string, string?, CancellationToken>((_, odata, _) =>
                Task.FromResult(AppOnlySelectProjection.OpenThreadAnswer(odata)));
        var read = new CommunicationThreadReadService(
            Mock.Of<IImpersonatedCommunicationQuery>(MockBehavior.Strict),
            new CommunicationAccessFilter(Mock.Of<ILogger<CommunicationAccessFilter>>()),
            Mock.Of<ICallerSystemUserResolver>(MockBehavior.Strict),
            _identity.Object,
            Mock.Of<ILogger<CommunicationThreadReadService>>(),
            _appOnly.Object,
            // fm task 056: an environment without the private-message reference columns, so the read is unchanged.
            entities: CommunicationSchemaDouble.WithoutReferenceColumns());
        // Task 187 x D7 (merge of master into r3): the thread is also a LIVE PARENT of every message, and a read given no
        // live-parent reader resolves nothing and withholds a row that names a parent (fail closed). So the read gets the
        // reader the route passes, over a filing world that holds the shared Open thread (filed under nothing).
        var roots = new ExternalRootEventReadTests.FakeDataverse();
        roots.AddFilingRow("sprk_communicationthread", AppOnlySelectProjection.OpenThreadId);
        // ebilling-r1 task 130-0b F3b fix round 1: the same thread on the Web API side, where the invoice ancestor walk reads it by
        // key (no invoice, filed under nothing), and the walk the route passes.
        roots.AddThread(AppOnlySelectProjection.OpenThreadId, 100000000);
        var data = roots.NewService();
        return ExternalMessageEndpoints.GetMessagesCoreAsync(
            root, id, caller, ProductionRegistry(), ReadRecord, read,
            data.GetNonSecureRootsAsync, NullLogger.Instance, CancellationToken.None, data.GetLiveParentRootsAsync,
            readInvoiceAncestors: data.ReadAncestorLinksOfRowsAsync);
    }

    private static IReadOnlyList<ExternalMessageDto> Messages(IResult result) =>
        result.Should().BeOfType<Ok<ExternalCollectionResponse<ExternalMessageDto>>>().Subject.Value!.Value;

    /// <summary>The portal shows a message without its filing reference: the answer to a post too. The stored row keeps the text.</summary>
    [Fact]
    public async Task APostedText_IsStoredAsItIs_AndAnsweredWithoutItsFilingReference()
    {
        var project = Guid.NewGuid();
        var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
            $"{{\"RecordType\":\"sprk_project\",\"RecordId\":\"{project}\"}}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var text = $"Thanks.\n\n> ---\n> This message is filed with Spaarke regarding Acme. Ref: {payload}.{new string('s', 43)}";

        var dto = Created(await Post("projects", project, Ciam(project), text));

        dto.SprkBody.Should().Be("Thanks.");
        TheRow()["sprk_body"].Should().Be(text);
    }

    /// <summary>#4898: a posted message names its record's type, name, number and address, as every other sent message does.</summary>
    [Fact]
    public async Task AContactPost_NamesItsRelatedRecord()
    {
        var matter = Guid.NewGuid();
        var type = new Entity("sprk_recordtype_ref", Guid.NewGuid())
        {
            ["sprk_recorddisplayname"] = "Matter",
            [Spaarke.Dataverse.RegardingRecordType.RecordNumberFieldColumn] = "sprk_matternumber",
        };
        _communicationDataverse.Setup(s => s.QueryRecordTypeRefAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync(type);
        _entities
            .Setup(s => s.RetrieveAsync("sprk_matter", matter, It.Is<string[]>(c => c.Contains("sprk_matternumber")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_matter", matter) { ["sprk_mattername"] = "Acme v Widgets", ["sprk_matternumber"] = "MAT-1007" });

        Created(await Post("matters", matter, Ciam(matter: matter), "Can you confirm the filing date?"));

        var row = TheRow();
        row.GetAttributeValue<EntityReference>("sprk_regardingrecordtype").Id.Should().Be(type.Id);
        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("Acme v Widgets");
        row.GetAttributeValue<string>("sprk_regardingrecordnumber").Should().Be("MAT-1007");
        row.GetAttributeValue<string>("sprk_regardingrecordurl").Should().Contain(matter.ToString("D"));
    }

    // ── AC 1: accessible record → 201, one row on the record's thread, visible through the task-033 read ──────────

    [Theory]
    [InlineData("projects", "sprk_project", "sprk_regardingproject")]
    [InlineData("matters", "sprk_matter", "sprk_regardingmatter")]
    [InlineData("workassignments", "sprk_workassignment", "sprk_regardingworkassignment")]
    public async Task AccessibleRecord_ContactPost_Is201_OneRowRegardingTheRecord_AndTheThreadReadShowsItWithTheSender(
        string root, string entity, string regardingField)
    {
        var record = Guid.NewGuid();
        var me = Guid.NewGuid();
        var caller = root switch
        {
            "projects" => Ciam(project: record, contactId: me),
            "matters" => Ciam(matter: record, contactId: me),
            _ => Ciam(workAssignment: record, contactId: me),
        };

        var dto = Created(await Post(root, record, caller, "Can you confirm the filing date?"));

        var row = TheRow();
        row.LogicalName.Should().Be("sprk_communication");
        row.GetAttributeValue<EntityReference>(regardingField).Should().BeEquivalentTo(new EntityReference(entity, record));
        row.GetAttributeValue<OptionSetValue>("sprk_communicationtype").Value.Should().Be(TypeMessage);
        row.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(StatusDelivered);
        row.GetAttributeValue<OptionSetValue>("sprk_direction").Value.Should().Be(Incoming);
        row.GetAttributeValue<OptionSetValue>("sprk_bodyformat").Value.Should().Be(PlainText);
        row["sprk_isinternalonly"].Should().Be(false, "never internal-only, and explicitly so (the read hides an unset flag)");
        row.GetAttributeValue<string>("sprk_body").Should().Be("Can you confirm the filing date?");
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        dto.SprkBody.Should().Be("Can you confirm the filing date?");
        dto.SprkBodyformat.Should().Be(PlainText);
        dto.SprkDirection.Should().Be(Incoming);

        // Filed in the record's thread by the existing message-thread step (no channel key → the record's default thread).
        _threads.Verify(t => t.ResolveAndAssignAsync(
            It.Is<ThreadResolutionRequest>(r => r.ChannelType == CommunicationType.Message && !r.CreateWhenNoChannelKey),
            It.IsAny<CancellationToken>()), Times.Once);
        ShouldHaveSentNothing();

        // Read-back through the task-033 read, over the row as Dataverse returns it.
        var id = Guid.Parse(dto.SprkCommunicationid);
        var messages = Messages(await ReadBack(root, record, caller,
            AsDataverseRow(row, id, "2026-10-11T09:00:00Z", createdByContactName: "Pat Partner")));

        messages.Should().ContainSingle();
        messages[0].SprkCommunicationid.Should().Be(dto.SprkCommunicationid);
        messages[0].SprkBody.Should().Be("Can you confirm the filing date?");
        messages[0].SenderName.Should().Be("Pat Partner", "the contact author's name comes from sprk_createdbycontact");
        _lastReadOData.Should().Contain("_sprk_createdbycontact_value");
    }

    [Fact]
    public async Task SystemUserPost_Is201_Outgoing_SentByTheCaller_AndTheThreadReadShowsTheSender()
    {
        var project = Guid.NewGuid();
        var systemUserId = Guid.NewGuid();
        var caller = SystemUser(systemUserId, project);
        _identity.Setup(i => i.IsExternalAsync(systemUserId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var dto = Created(await Post("projects", project, caller));

        var row = TheRow();
        row.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(StatusSend);
        row.GetAttributeValue<OptionSetValue>("sprk_direction").Value.Should().Be(Outgoing);
        row.GetAttributeValue<EntityReference>("sprk_sentby").Should().BeEquivalentTo(new EntityReference("systemuser", systemUserId));

        var messages = Messages(await ReadBack("projects", project, caller,
            AsDataverseRow(row, Guid.Parse(dto.SprkCommunicationid), "2026-10-11T09:00:00Z", sentByName: "Lee Lawyer")));

        messages.Should().ContainSingle().Which.SenderName.Should().Be("Lee Lawyer");
    }

    // ── task 062 rework: the createdby fallback names a PERSON only, never the BFF's application user ──────────────

    private async Task<string?> SenderNameWithCreatedBy(string createdByName, Dictionary<string, object?>? createdByExpand)
    {
        var project = Guid.NewGuid();
        var caller = Ciam(project: project, contactId: Guid.NewGuid());
        var dto = Created(await Post("projects", project, caller, "From the model-driven app"));
        var dataverseRow = AsDataverseRow(TheRow(), Guid.Parse(dto.SprkCommunicationid), "2026-10-11T09:00:00Z");
        dataverseRow["_createdby_value"] = El(Guid.NewGuid().ToString("D"));
        dataverseRow["_createdby_value@OData.Community.Display.V1.FormattedValue"] = El(createdByName);
        if (createdByExpand is not null)
            dataverseRow["createdby"] = El(createdByExpand);
        // No contact name annotation and no sprk_sentby: only createdby can name the sender.
        dataverseRow.Remove("_sprk_createdbycontact_value@OData.Community.Display.V1.FormattedValue");

        var messages = Messages(await ReadBack("projects", project, caller, dataverseRow));
        _lastReadOData.Should().Contain("_createdby_value").And.Contain("&$expand=createdby($select=applicationid,accessmode)&");
        return messages.Should().ContainSingle().Subject.SenderName;
    }

    [Fact]
    public async Task ExternalRead_CreatedByIsAnApplicationUser_SenderNameIsNull()
    {
        (await SenderNameWithCreatedBy("Spaarke BFF App",
            new() { ["applicationid"] = Guid.NewGuid(), ["accessmode"] = 4 })).Should().BeNull();
    }

    [Fact]
    public async Task ExternalRead_CreatedByIsAnInteractiveUser_SenderNameIsTheirName()
    {
        (await SenderNameWithCreatedBy("Dana Dataverse",
            new() { ["applicationid"] = null, ["accessmode"] = 0 })).Should().Be("Dana Dataverse");
    }

    [Fact]
    public async Task ExternalRead_CreatedByCannotBeClassified_SenderNameIsNull()
    {
        (await SenderNameWithCreatedBy("Dana Dataverse", createdByExpand: null)).Should().BeNull();
    }

    [Fact]
    public async Task InvoiceUnderAMatterTheCallerCanCreateOn_Is201_RegardingTheInvoice()
    {
        var matter = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        _records[("sprk_invoice", invoice)] = new Dictionary<string, object?>
        {
            ["id"] = invoice,
            ["sprk_matter"] = Lookup(matter, "sprk_matter"),
        };

        Created(await Post("invoices", invoice, Ciam(matter: matter)));

        TheRow().GetAttributeValue<EntityReference>("sprk_regardinginvoice").Id.Should().Be(invoice);
    }

    /// <summary>
    /// Task 187, fix round 1, owner decision D4: the post gate is the read gate. An invoice also under a SECURE root the
    /// caller cannot read is refused (nothing written); one also under an ORDINARY root keeps option A (posted).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvoiceAlsoUnderAProjectTheCallerCannotRead_IsRefusedWhenThatProjectIsSecure_D4(bool projectIsSecure)
    {
        var matter = Guid.NewGuid();
        var project = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        _roots.AddRoot(ExternalGrantRootType.Project, project, isSecure: projectIsSecure);
        _records[("sprk_invoice", invoice)] = new Dictionary<string, object?>
        {
            ["id"] = invoice,
            ["sprk_matter"] = Lookup(matter, "sprk_matter"),
            ["sprk_project"] = Lookup(project, "sprk_project"),
        };

        var result = await Post("invoices", invoice, Ciam(matter: matter));

        if (projectIsSecure)
        {
            ShouldBeForbidden(result, ExternalMessageEndpoints.DenyRecordNotAccessible);
            ShouldHaveWrittenNothing();
        }
        else
        {
            Created(result);
        }
    }

    // ── AC 2: outside the caller's set → 403, no row (foreign record, nonexistent id, no grants at all) ──────────

    [Fact]
    public async Task AnotherPartysProject_Is403_AndCreatesNoRow()
    {
        var result = await Post("projects", Guid.NewGuid(), Ciam(project: Guid.NewGuid()));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task AnotherPartysInvoice_AndANonexistentInvoice_GetTheSame403_AndCreateNoRow()
    {
        var myMatter = Guid.NewGuid();
        var theirInvoice = Guid.NewGuid();
        _records[("sprk_invoice", theirInvoice)] = new Dictionary<string, object?>
        {
            ["id"] = theirInvoice,
            ["sprk_matter"] = Lookup(Guid.NewGuid(), "sprk_matter"),
        };

        var theirs = await Post("invoices", theirInvoice, Ciam(matter: myMatter));
        var missing = await Post("invoices", Guid.NewGuid(), Ciam(matter: myMatter));

        ShouldBeForbidden(theirs, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldBeForbidden(missing, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ((ProblemHttpResult)theirs).ProblemDetails.Detail.Should().Be(((ProblemHttpResult)missing).ProblemDetails.Detail);
        ShouldHaveWrittenNothing();
    }

    // ebilling-r1 task 098 surface (b): the post gate is the read gate, so an invoice the (a') predicate hides (or cannot
    // decide) is refused exactly as an invoice that does not exist, and nothing is written.
    // Task 130-0 fix round 1 (K1): the "fault" case moved to Task130_0_APredicateReadFault_IsTheInvoiceUnreadable503_AfterTheRecordCheck.
    [Theory]
    [InlineData("hidden")]
    public async Task Task098_AnInvoiceThePredicateHides_IsRefusedAsANonexistentInvoice_AndCreatesNoRow(string kind)
    {
        var matter = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        _records[("sprk_invoice", invoice)] = new Dictionary<string, object?>
        {
            ["id"] = invoice,
            ["sprk_matter"] = Lookup(matter, "sprk_matter"),
        };
        _invoiceHiding = kind == "hidden" ? InvoiceHidingStub.Hiding(invoice) : InvoiceHidingStub.Faulting();

        var hidden = await Post("invoices", invoice, Ciam(matter: matter));
        var missing = await Post("invoices", Guid.NewGuid(), Ciam(matter: matter));

        ShouldBeForbidden(hidden, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldBeForbidden(missing, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ((ProblemHttpResult)hidden).ProblemDetails.Detail.Should().Be(((ProblemHttpResult)missing).ProblemDetails.Detail);
        ((ProblemHttpResult)hidden).ProblemDetails.Title.Should().Be(((ProblemHttpResult)missing).ProblemDetails.Title);
        ShouldHaveWrittenNothing();
    }

    // Task 130-0 fix round 1 (K1): a failed invoice decision is "could not check" (the invoice-unreadable 503), but only for a
    // caller the record check admits; a missing invoice and one under a record the caller cannot read stay the uniform 403.
    [Fact]
    public async Task Task130_0_APredicateReadFault_IsTheInvoiceUnreadable503_AfterTheRecordCheck()
    {
        var matter = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        var elsewhere = Guid.NewGuid();
        _records[("sprk_invoice", invoice)] = new Dictionary<string, object?>
        {
            ["id"] = invoice,
            ["sprk_matter"] = Lookup(matter, "sprk_matter"),
        };
        _records[("sprk_invoice", elsewhere)] = new Dictionary<string, object?>
        {
            ["id"] = elsewhere,
            ["sprk_matter"] = Lookup(Guid.NewGuid(), "sprk_matter"),
        };
        _invoiceHiding = InvoiceHidingStub.Faulting();

        var faulted = await Post("invoices", invoice, Ciam(matter: matter));
        var missing = await Post("invoices", Guid.NewGuid(), Ciam(matter: matter));
        var unreachable = await Post("invoices", elsewhere, Ciam(matter: matter));

        var problem = faulted.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(ExternalProjectDataEndpoints.InvoiceUnreadableReasonCode);
        ShouldBeForbidden(missing, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldBeForbidden(unreachable, ExternalMessageEndpoints.DenyRecordNotAccessible);
        _invoiceHiding.Calls.Should().OnlyContain(call => call.SequenceEqual(new[] { invoice }),
            "the invoice decision is asked only after the record check admits the caller");
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task Task098_AnInvoiceThePredicateLeavesVisible_IsPosted_AsBefore()
    {
        var matter = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        _records[("sprk_invoice", invoice)] = new Dictionary<string, object?>
        {
            ["id"] = invoice,
            ["sprk_matter"] = Lookup(matter, "sprk_matter"),
        };
        _invoiceHiding = InvoiceHidingStub.Hiding(Guid.NewGuid());

        Created(await Post("invoices", invoice, Ciam(matter: matter)));
        _invoiceHiding.Calls.Should().Contain(call => call.Contains(invoice));
    }

    // ebilling-r1 task 130-0 fix round 2 (K3, D-28): an invoice's core record is exactly one of matter, project or work assignment. A
    // caller who reaches the invoice only through its work assignment posts on its thread; a grant on ANOTHER work assignment gives
    // nothing (the uniform 403); a faulted invoice decision after Read through the work assignment is the 503.
    [Fact(DisplayName = "130-0 fix2 K3 message POST (must not fire / must fire / fault): an invoice reached only through its work assignment")]
    public async Task Task130_0_K3_AnInvoiceUnderAWorkAssignment_IsPostedThroughIt()
    {
        var workAssignment = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        _records[("sprk_invoice", invoice)] = new Dictionary<string, object?>
        {
            ["id"] = invoice,
            ["sprk_regardingworkassignment"] = Lookup(workAssignment, "sprk_workassignment"),
        };
        _invoiceHiding = InvoiceHidingStub.Hiding(Guid.NewGuid());

        Created(await Post("invoices", invoice, Ciam(workAssignment: workAssignment)));

        var otherAssignment = await Post("invoices", invoice, Ciam(workAssignment: Guid.NewGuid()));
        var missing = await Post("invoices", Guid.NewGuid(), Ciam(workAssignment: Guid.NewGuid()));
        ShouldBeForbidden(otherAssignment, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ((ProblemHttpResult)otherAssignment).ProblemDetails.Detail.Should().Be(((ProblemHttpResult)missing).ProblemDetails.Detail);

        _invoiceHiding = InvoiceHidingStub.Faulting();
        var faulted = await Post("invoices", invoice, Ciam(workAssignment: workAssignment));
        var problem = faulted.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(ExternalProjectDataEndpoints.InvoiceUnreadableReasonCode);
    }

    [Theory]
    [InlineData("projects")]
    [InlineData("matters")]
    [InlineData("workassignments")]
    [InlineData("invoices")]
    [InlineData("servicerequests")]
    public async Task NonexistentRecord_Is403_NotA404_AndCreatesNoRow(string root)
    {
        var caller = Ciam(project: Guid.NewGuid(), matter: Guid.NewGuid(), workAssignment: Guid.NewGuid());

        var result = await Post(root, Guid.NewGuid(), caller, registry: ProductionRegistry(partnerServiceRequestsEnabled: true));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldHaveWrittenNothing();
    }

    [Theory]
    [InlineData("projects")]
    [InlineData("matters")]
    [InlineData("workassignments")]
    [InlineData("invoices")]
    public async Task CallerWithNoRecordGrants_Is403_WithNoDataverseReadOrWrite(string root)
    {
        var result = await Post(root, Guid.NewGuid(), Ciam());

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyRecordNotAccessible);
        _recordReads.Should().BeEmpty();
        ShouldHaveWrittenNothing();
    }

    // ── Create is required: a view-only caller reads the thread but cannot post ──────────────────────────────────

    [Fact]
    public async Task ViewOnlyProjectCaller_Is403InsufficientRights_AndCreatesNoRow()
    {
        var project = Guid.NewGuid();

        var result = await Post("projects", project, Ciam(project: project, projectLevel: ExternalAccessLevel.ViewOnly));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task ReadOnlyMatterOrWorkAssignmentCaller_Is403InsufficientRights_AndCreatesNoRow()
    {
        var matter = Guid.NewGuid();
        var workAssignment = Guid.NewGuid();
        var caller = Ciam(
            matter: matter, matterRights: AccessRights.Read,
            workAssignment: workAssignment, workAssignmentRights: AccessRights.Read);

        ShouldBeForbidden(await Post("matters", matter, caller), ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldBeForbidden(await Post("workassignments", workAssignment, caller), ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task InvoiceUnderAReadOnlyMatter_Is403InsufficientRights_AndCreatesNoRow()
    {
        var matter = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        _records[("sprk_invoice", invoice)] = new Dictionary<string, object?>
        {
            ["id"] = invoice,
            ["sprk_matter"] = Lookup(matter, "sprk_matter"),
        };

        var result = await Post("invoices", invoice, Ciam(matter: matter, matterRights: AccessRights.Read));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
    }

    // ── Task 036 (FR-20, owner round 59 item 2): a caller whose access Dataverse decided posts only where Dataverse, asked
    //    as the caller, lets it attach to the record (AppendTo) ─────────────────────────────────────────────────────────

    public static TheoryData<string> DataverseConfirmedRoots => new() { "projects", "matters", "workassignments", "invoices" };

    [Theory]
    [MemberData(nameof(DataverseConfirmedRoots))]
    public async Task Fr20_ReadAndWriteButNoAppendToInDataverse_Is403InsufficientRights_AndCreatesNoRow(string root)
    {
        var (caller, record) = SystemUserReading(root, dataverseDecides: true);
        var asked = new List<(string EntitySet, Guid RecordId)>();

        var result = await Post(root, record, caller, Dataverse(AccessRights.Read | AccessRights.Write, asked));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
        asked.Should().ContainSingle().Which.Should().Be((ConfirmedSetOf(root), record),
            "Dataverse is asked about the record the message is posted on");
    }

    [Theory]
    [MemberData(nameof(DataverseConfirmedRoots))]
    public async Task Fr20_AppendToInDataverse_Is201(string root)
    {
        var (caller, record) = SystemUserReading(root, dataverseDecides: true);
        var asked = new List<(string EntitySet, Guid RecordId)>();
        var privileges = new List<string>();

        Created(await Post(root, record, caller, Dataverse(AccessRights.Read | AccessRights.AppendTo, asked),
            Holds(privileges, ExternalMessageEndpoints.CreateMessagePrivilege)));

        TheRow();
        asked.Should().ContainSingle();
        privileges.Should().Equal(new[] { "prvCreatesprk_Communication" }, "the message row's own table privilege is asked");
    }

    // ── Task 036 fix round 1 (F1): AppendTo on the record is not enough — the message row is written app-only, so the
    //    caller must also hold Create on sprk_communication, as MDA would require of them ───────────────────────────

    [Theory]
    [MemberData(nameof(DataverseConfirmedRoots))]
    public async Task Fr20_AppendToButNoCreatePrivilegeOnTheMessageTable_Is403InsufficientRights_AndCreatesNoRow(string root)
    {
        var (caller, record) = SystemUserReading(root, dataverseDecides: true);
        var asked = new List<(string EntitySet, Guid RecordId)>();
        var privileges = new List<string>();

        var result = await Post(root, record, caller, Dataverse(AccessRights.Read | AccessRights.AppendTo, asked),
            Holds(privileges /* holds nothing */));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
        privileges.Should().Equal(new[] { ExternalMessageEndpoints.CreateMessagePrivilege });
    }

    [Fact]
    public async Task Fr20_APrivilegeReaderThatThrows_OrAnswersNothing_Is503_AndCreatesNoRow()
    {
        // Fix round 4 (F1): a privilege read that could not run is not "not held" — the post is unavailable, not refused.
        var (caller, record) = SystemUserReading("projects", dataverseDecides: true);
        var asked = new List<(string EntitySet, Guid RecordId)>();

        ShouldBeUnavailable(
            await Post("projects", record, caller, Dataverse(AccessRights.Read | AccessRights.AppendTo, asked),
                (_, _) => throw new HttpRequestException("RetrieveUserSetOfPrivilegesByNames failed")));
        ShouldBeUnavailable(
            await Post("projects", record, caller, Dataverse(AccessRights.Read | AccessRights.AppendTo, asked),
                (_, _) => Task.FromResult<bool?>(null)));
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task Fr20_NoPrivilegeReader_Is403_AndCreatesNoRow()
    {
        var (caller, record) = SystemUserReading("projects", dataverseDecides: true);
        var asked = new List<(string EntitySet, Guid RecordId)>();

        ShouldBeForbidden(
            await Post("projects", record, caller, Dataverse(AccessRights.Read | AccessRights.AppendTo, asked)),
            ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public void Fr20_TheMessageCreatePrivilege_IsTheLiveName() =>
        ExternalMessageEndpoints.CreateMessagePrivilege.Should().Be("prvCreatesprk_Communication",
            "the name the SpaarkeMaster roles carry; a wrong name is never held, so every post would deny");

    [Fact]
    public async Task Fr20_AReaderThatThrows_OrAnswersNothing_Is503_AndCreatesNoRow()
    {
        // Fix round 4 (F1): a rights read that could not run is a retry-able 503, never "you may not post here".
        var (caller, record) = SystemUserReading("projects", dataverseDecides: true);
        var asked = new List<(string EntitySet, Guid RecordId)>();

        ShouldBeUnavailable(
            await Post("projects", record, caller, (_, _, _) => throw new HttpRequestException("Dataverse unreachable")));
        ShouldBeUnavailable(await Post("projects", record, caller, Dataverse(null, asked)));
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task Fr20_NoReader_Is403_AndCreatesNoRow()
    {
        var (caller, record) = SystemUserReading("projects", dataverseDecides: true);

        ShouldBeForbidden(await Post("projects", record, caller, readCallerRights: null),
            ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
    }

    // ── Task 036 fix round 4 (F1): over the production probe and a scripted Dataverse, a question Dataverse gives no answer
    //    to (a timeout, an UNKNOWN 403, a 5xx) is a 503 and writes nothing; a real denial stays a 403 ─────────────────────

    public static TheoryData<string, string, string> WireCases()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var root in new[] { "projects", "matters", "workassignments", "invoices" })
        {
            data.Add(root, CallerRecordAccessProbeDouble.WireShape.Timeout, CallerRecordAccessProbeDouble.WireShape.Held);
            data.Add(root, CallerRecordAccessProbeDouble.WireShape.Unknown, CallerRecordAccessProbeDouble.WireShape.Held);
            data.Add(root, CallerRecordAccessProbeDouble.WireShape.ServerFault, CallerRecordAccessProbeDouble.WireShape.Held);
        }

        // The child-create privilege question, after Dataverse answered AppendTo on the record.
        data.Add("projects", CallerRecordAccessProbeDouble.WireShape.AppendTo, CallerRecordAccessProbeDouble.WireShape.Timeout);
        data.Add("projects", CallerRecordAccessProbeDouble.WireShape.AppendTo, CallerRecordAccessProbeDouble.WireShape.Unknown);
        data.Add("projects", CallerRecordAccessProbeDouble.WireShape.AppendTo, CallerRecordAccessProbeDouble.WireShape.ServerFault);
        return data;
    }

    [Theory]
    [MemberData(nameof(WireCases))]
    public async Task Fr20_DataverseGivesNoAnswer_OverTheWire_Is503_AndCreatesNoRow(string root, string rights, string privilege)
    {
        var (caller, record) = SystemUserReading(root, dataverseDecides: true);
        var probe = new CallerRecordAccessProbeDouble().UseAppOnlyWire(rights, privilege);

        ShouldBeUnavailable(await PostOverTheWire(root, record, caller, probe));
        ShouldHaveWrittenNothing();
    }

    [Theory]
    [InlineData("projects", CallerRecordAccessProbeDouble.WireShape.Denial, CallerRecordAccessProbeDouble.WireShape.Held)]
    [InlineData("invoices", CallerRecordAccessProbeDouble.WireShape.Denial, CallerRecordAccessProbeDouble.WireShape.Held)]
    [InlineData("projects", CallerRecordAccessProbeDouble.WireShape.AppendTo, CallerRecordAccessProbeDouble.WireShape.NotHeld)]
    public async Task Fr20_ARealDenial_OverTheWire_StaysA403_AndCreatesNoRow(string root, string rights, string privilege)
    {
        var (caller, record) = SystemUserReading(root, dataverseDecides: true);
        var probe = new CallerRecordAccessProbeDouble().UseAppOnlyWire(rights, privilege);

        ShouldBeForbidden(await PostOverTheWire(root, record, caller, probe), ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task Fr20_AppendToAndTheCreatePrivilege_OverTheWire_Is201()
    {
        var (caller, record) = SystemUserReading("projects", dataverseDecides: true);
        var probe = new CallerRecordAccessProbeDouble().UseAppOnlyWire(
            CallerRecordAccessProbeDouble.WireShape.AppendTo, CallerRecordAccessProbeDouble.WireShape.Held);

        Created(await PostOverTheWire("projects", record, caller, probe));
        TheRow();
    }

    [Fact]
    public async Task Fr20_ARecordOutsideTheSet_IsNotAccessible_AndAsksDataverseNothing()
    {
        var (caller, _) = SystemUserReading("projects", dataverseDecides: true);
        var asked = new List<(string EntitySet, Guid RecordId)>();

        var result = await Post("projects", Guid.NewGuid(), caller, Dataverse(AccessRights.Read | AccessRights.AppendTo, asked));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldHaveWrittenNothing();
        asked.Should().BeEmpty("the scope check runs first; Dataverse never widens a record outside the set");
    }

    [Theory]
    [MemberData(nameof(DataverseConfirmedRoots))]
    public async Task Fr20_FlagOff_TheComposedRightsDecide_AndDataverseIsNeverAsked(string root)
    {
        // The same Read-only systemuser with the flag off: Dataverse would say AppendTo, but nobody asks.
        var (caller, record) = SystemUserReading(root, dataverseDecides: false);
        var asked = new List<(string EntitySet, Guid RecordId)>();

        var result = await Post(root, record, caller, Dataverse(AccessRights.Read | AccessRights.AppendTo, asked));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyInsufficientRights);
        ShouldHaveWrittenNothing();
        asked.Should().BeEmpty("flag off is byte-equivalent: no Dataverse confirmation");
    }

    [Fact]
    public async Task Fr20_FlagOff_AFullAccessSystemUserPosts_AndDataverseIsNeverAsked()
    {
        var project = Guid.NewGuid();
        var asked = new List<(string EntitySet, Guid RecordId)>();

        Created(await Post("projects", project, SystemUser(Guid.NewGuid(), project),
            Dataverse(AccessRights.None, asked)));

        asked.Should().BeEmpty();
    }

    /// <summary>Task 036: a systemuser holding Read only on a fresh record of <paramref name="root"/> (for an invoice, on
    /// its matter) — the own term a flag-on composition gives — and that record. <paramref name="dataverseDecides"/> is the
    /// flag.</summary>
    private (CallerPrincipal Caller, Guid Record) SystemUserReading(string root, bool dataverseDecides)
    {
        var record = Guid.NewGuid();
        IReadOnlyList<CallerProjectAccess> projects = Array.Empty<CallerProjectAccess>();
        var matters = new Dictionary<Guid, AccessRights>();
        var workAssignments = new Dictionary<Guid, AccessRights>();
        switch (root)
        {
            case "projects":
                projects = new[] { CallerProjectAccess.FromLevel(record, ExternalAccessLevel.ViewOnly) };
                break;
            case "matters":
                matters[record] = AccessRights.Read;
                break;
            case "workassignments":
                workAssignments[record] = AccessRights.Read;
                break;
            default:
                var matter = Guid.NewGuid();
                _records[("sprk_invoice", record)] = new Dictionary<string, object?>
                {
                    ["id"] = record,
                    ["sprk_matter"] = Lookup(matter, "sprk_matter"),
                };
                matters[matter] = AccessRights.Read;
                break;
        }

        return (new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = Guid.NewGuid(),
            SystemUserId = Guid.NewGuid(),
            Email = "lawyer@spaarke.test",
            ProjectAccess = projects,
            MatterAccess = matters,
            WorkAssignmentAccess = workAssignments,
            DataverseConfirmsWrites = dataverseDecides,
        }, record);
    }

    private static string ConfirmedSetOf(string root) => root switch
    {
        "projects" => "sprk_projects",
        "matters" => "sprk_matters",
        "workassignments" => "sprk_workassignments",
        _ => "sprk_invoices",
    };

    /// <summary>Task 036 fix round 1 (F1): the caller holds exactly <paramref name="held"/>; every question is recorded.</summary>
    private static Func<string, CancellationToken, Task<bool?>> Holds(List<string> asked, params string[] held) =>
        (privilege, _) =>
        {
            asked.Add(privilege);
            return Task.FromResult<bool?>(held.Contains(privilege, StringComparer.Ordinal));
        };

    /// <summary>Dataverse's answer for the caller, recording every question; <see langword="null"/> is "no answer".</summary>
    private static Func<string, Guid, CancellationToken, Task<AccessRights?>> Dataverse(
        AccessRights? answer, List<(string EntitySet, Guid RecordId)> asked) =>
        (entitySet, recordId, _) =>
        {
            asked.Add((entitySet, recordId));
            return Task.FromResult(answer);
        };

    /// <summary>Task 036 fix round 4 (F1): the route's own readers (<see cref="ExternalProjectDataEndpoints.CallerRightsReader"/>,
    /// <see cref="ExternalProjectDataEndpoints.CallerPrivilegeReader"/>) over the production probe and a scripted Dataverse.</summary>
    private Task<IResult> PostOverTheWire(string root, Guid record, CallerPrincipal caller, CallerRecordAccessProbeDouble probe)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Items[CallerPrincipal.HttpContextItemsKey] = caller;
        return Post(root, record, caller,
            ExternalProjectDataEndpoints.CallerRightsReader(probe, httpContext),
            ExternalProjectDataEndpoints.CallerPrivilegeReader(probe, httpContext));
    }

    private static void ShouldBeUnavailable(IResult result)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable,
            "Dataverse gave no answer: a retry-able fault, never shown as a permission denial");
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(ExternalProjectDataEndpoints.DataverseUnavailableReasonCode);
        problem.ProblemDetails.Detail.Should().Contain("nothing was written").And.Contain("Try again");
    }

    // ── AC 3: the stored sender is the caller, whatever the request names ────────────────────────────────────────

    private const string BodyNamingAnotherSender = """
        {
          "sprk_body": "Hello",
          "sprk_createdbycontact": "11111111-1111-1111-1111-111111111111",
          "sprk_CreatedByContact@odata.bind": "/contacts(11111111-1111-1111-1111-111111111111)",
          "sprk_createdbyperson": "22222222-2222-2222-2222-222222222222",
          "sprk_CreatedByPerson@odata.bind": "/systemusers(22222222-2222-2222-2222-222222222222)",
          "createdby": "22222222-2222-2222-2222-222222222222",
          "sprk_sentby": "22222222-2222-2222-2222-222222222222",
          "sprk_from": "ceo@spaarke.test",
          "sender": "someone-else@outside.test",
          "sprk_bodyformat": 100000001,
          "sprk_isinternalonly": true
        }
        """;

    [Fact]
    public async Task ContactCaller_RequestNamingAnotherSender_IsStoredWithTheCallersContactStamp_Only()
    {
        var project = Guid.NewGuid();
        var me = Guid.NewGuid();

        Created(await Post("projects", project, WorkforceContact(project, contactId: me), Bind(BodyNamingAnotherSender)));

        var row = TheRow();
        row.GetAttributeValue<EntityReference>("sprk_createdbycontact").Should().BeEquivalentTo(new EntityReference("contact", me));
        row.Attributes.Should().NotContainKey("sprk_createdbyperson");
        row.Attributes.Should().NotContainKey("sprk_sentby");
        row.GetAttributeValue<string>("sprk_from").Should().Be("staff@customer.test");
        row.GetAttributeValue<OptionSetValue>("sprk_bodyformat").Value.Should().Be(PlainText);
        row["sprk_isinternalonly"].Should().Be(false);
        ShouldHaveSentNothing();
    }

    [Fact]
    public async Task SystemUserCaller_RequestNamingAnotherSender_IsStoredWithTheCallersPersonStamp_Only()
    {
        var project = Guid.NewGuid();
        var systemUserId = Guid.NewGuid();

        Created(await Post("projects", project, SystemUser(systemUserId, project), Bind(BodyNamingAnotherSender)));

        var row = TheRow();
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Should().BeEquivalentTo(new EntityReference("systemuser", systemUserId));
        row.GetAttributeValue<EntityReference>("sprk_sentby").Id.Should().Be(systemUserId);
        row.Attributes.Should().NotContainKey("sprk_createdbycontact", "the kind decides: a systemuser with a linked contact is a systemuser");
        row.GetAttributeValue<string>("sprk_from").Should().Be("lawyer@spaarke.test");
    }

    // ── AC 4: no email, no Graph ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task APost_NeverReachesAChannelSender_OrAnyIdentityLookup()
    {
        var project = Guid.NewGuid();

        Created(await Post("projects", project, Ciam(project: project)));

        ShouldHaveSentNothing();
        TheRow().Attributes.Keys.Should().NotContain(new[] { "sprk_graphmessageid", "sprk_acsmessageid", "sprk_acsthreadid", "sprk_to" });
    }

    // ── AC 5: attachments, empty and over-long bodies → 400 ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{ "sprk_body": "see attached", "attachments": [ { "name": "a.pdf" } ] }""")]
    [InlineData("""{ "sprk_body": "see attached", "attachmentDocumentIds": [ "a" ] }""")]
    [InlineData("""{ "sprk_body": "see attached", "sprk_hasattachments": true }""")]
    [InlineData("""{ "sprk_body": "see attached", "Files": [ "x" ] }""")]
    public async Task ARequestWithAttachments_Is400_BeforeAnyReadOrWrite(string json)
    {
        var project = Guid.NewGuid();

        var result = await Post("projects", project, Ciam(project: project), Bind(json));

        ShouldBeBadRequest(result, ExternalMessageEndpoints.ErrorAttachmentsNotSupported);
        _recordReads.Should().BeEmpty();
        ShouldHaveWrittenNothing();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t ")]
    public async Task AnEmptyBody_Is400_AndCreatesNoRow(string? body)
    {
        var project = Guid.NewGuid();

        var result = await Post("projects", project, Ciam(project: project), body);

        ShouldBeBadRequest(result, ExternalMessageEndpoints.ErrorInvalidBody);
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task AMissingRequestBody_Is400_AndCreatesNoRow()
    {
        var project = Guid.NewGuid();

        var result = await Post("projects", project, Ciam(project: project), (PostExternalMessageRequest?)null);

        ShouldBeBadRequest(result, ExternalMessageEndpoints.ErrorInvalidBody);
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task AnOverLongBody_Is400_AndCreatesNoRow_ButTheLimitItselfIsAccepted()
    {
        var project = Guid.NewGuid();
        var caller = Ciam(project: project);

        var tooLong = await Post("projects", project, caller, new string('x', CommunicationService.MaxThreadPostBodyLength + 1));
        ShouldBeBadRequest(tooLong, ExternalMessageEndpoints.ErrorInvalidBody);
        ShouldHaveWrittenNothing();

        Created(await Post("projects", project, caller, new string('x', CommunicationService.MaxThreadPostBodyLength)));
        TheRow().GetAttributeValue<string>("sprk_body").Should().HaveLength(10_000);
    }

    // ── review 033 K1: a script-bearing HTML body is stored as plain TEXT, never as HTML ─────────────────────────

    [Fact]
    public async Task AScriptBearingHtmlBody_IsStoredAndReadBackAsPlainText_NeverAsHtml()
    {
        const string hostile = "<script>alert(document.cookie)</script><img src=x onerror=\"fetch('//evil')\"><p>hi</p>";
        var project = Guid.NewGuid();
        var me = Guid.NewGuid();
        var caller = Ciam(project: project, contactId: me);

        var dto = Created(await Post("projects", project, caller,
            Bind($$"""{ "sprk_body": {{JsonSerializer.Serialize(hostile)}}, "sprk_bodyformat": {{Html}} }""")));

        var row = TheRow();
        row.GetAttributeValue<OptionSetValue>("sprk_bodyformat").Value.Should().Be(PlainText,
            "an external author's markup is text to every reader; the format is never taken from the request");
        row.GetAttributeValue<string>("sprk_body").Should().Be(hostile, "stored verbatim; every renderer escapes a plain-text body");
        dto.SprkBodyformat.Should().Be(PlainText);

        var read = Messages(await ReadBack("projects", project, caller,
            AsDataverseRow(row, Guid.Parse(dto.SprkCommunicationid), "2026-10-11T09:00:00Z")));
        read.Should().ContainSingle().Which.SprkBodyformat.Should().Be(PlainText);
    }

    // ── AC 6: the requester posts on their own service request; anyone else gets 403 ─────────────────────────────

    [Fact]
    public async Task Requester_PostsOnTheirOwnServiceRequest_Is201_RegardingTheRequest()
    {
        var me = Guid.NewGuid();
        var request = ServiceRequestRequestedBy(me);

        Created(await Post("servicerequests", request, WorkforceContact(contactId: me), "Here is the answer to your question."));

        var row = TheRow();
        row.GetAttributeValue<EntityReference>("sprk_regardingservicerequest").Id.Should().Be(request);
        row.GetAttributeValue<EntityReference>("sprk_createdbycontact").Id.Should().Be(me);
        // ebilling-r1 task 130-0b F3b: a service request is an invoice-linked child, so the root read also selects its invoice link.
        _recordReads.Should().ContainSingle().Which.Select.Should().Equal("sprk_requestedby", "sprk_regardinginvoice");
    }

    // ebilling-r1 task 130-0b F3b: a service request follows the child rule on the post route. No link and a visible invoice post as
    // before; a hidden invoice is the uniform refusal and writes nothing; a faulted decision is the invoice-unreadable 503 and writes
    // nothing (only for the requester, so it is no existence oracle).
    [Fact(DisplayName = "130-0b F3b service request post (must not fire): no link and a visible invoice post as before")]
    public async Task F3b_ServiceRequestPost_NoLinkOrAVisibleInvoice_Posts()
    {
        var me = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        _invoiceHiding = InvoiceHidingStub.Hiding(Guid.NewGuid());

        Created(await Post("servicerequests", ServiceRequestRequestedBy(me), WorkforceContact(contactId: me)));
        Created(await Post("servicerequests", ServiceRequestRequestedBy(me, invoice), WorkforceContact(contactId: me)));
        _invoiceHiding.Calls.Should().Contain(call => call.Contains(invoice), "the linked request's invoice is decided");
    }

    [Fact(DisplayName = "130-0b F3b service request post (must fire): a hidden invoice is the uniform refusal and a faulted decision the 503; nothing is written")]
    public async Task F3b_ServiceRequestPost_AHiddenInvoice_IsRefused_AndAFaultIsThe503_AndNothingIsWritten()
    {
        var me = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        var request = ServiceRequestRequestedBy(me, invoice);

        _invoiceHiding = InvoiceHidingStub.Hiding(invoice);
        var hidden = await Post("servicerequests", request, WorkforceContact(contactId: me));
        var missing = await Post("servicerequests", Guid.NewGuid(), WorkforceContact(contactId: me));
        ShouldBeForbidden(hidden, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldBeForbidden(missing, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ((ProblemHttpResult)hidden).ProblemDetails.Detail.Should().Be(((ProblemHttpResult)missing).ProblemDetails.Detail);
        ShouldHaveWrittenNothing();

        _invoiceHiding = InvoiceHidingStub.Faulting();
        var problem = (await Post("servicerequests", request, WorkforceContact(contactId: me))).Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(ExternalProjectDataEndpoints.InvoiceUnreadableReasonCode);

        // Someone else's request is the uniform refusal before any invoice decision.
        ShouldBeForbidden(
            await Post("servicerequests", request, WorkforceContact(contactId: Guid.NewGuid())),
            ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldHaveWrittenNothing();
    }

    /// <summary>
    /// Owner decision 2026-10-11 (service-request delete, option A): a request with activity is not deletable, and the
    /// requester asks legal to RECALL it. The recall IS this post on the request's own thread - no endpoint or column of
    /// its own - and, like every external post, sends no email.
    /// </summary>
    [Fact]
    public async Task Recall_TheRequesterPostsARecallRequestOnTheirServiceRequestThread_AndNothingIsEmailed()
    {
        var me = Guid.NewGuid();
        var request = ServiceRequestRequestedBy(me);

        Created(await Post("servicerequests", request, WorkforceContact(contactId: me), "Please recall this request."));

        var row = TheRow();
        row.GetAttributeValue<EntityReference>("sprk_regardingservicerequest").Id.Should().Be(request);
        row.GetAttributeValue<EntityReference>("sprk_createdbycontact").Id.Should().Be(me);
        row.GetAttributeValue<string>("sprk_body").Should().Be("Please recall this request.");
        ShouldHaveSentNothing();
    }

    [Fact]
    public async Task SomeoneElsesServiceRequest_Is403_AndCreatesNoRow()
    {
        var request = ServiceRequestRequestedBy(Guid.NewGuid());

        var result = await Post("servicerequests", request, WorkforceContact(contactId: Guid.NewGuid()));

        ShouldBeForbidden(result, ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task CiamRequester_PartnerSwitchOff_Is403_AndSwitchOn_Posts()
    {
        var me = Guid.NewGuid();
        var request = ServiceRequestRequestedBy(me);
        var caller = Ciam(contactId: me);

        ShouldBeForbidden(
            await Post("servicerequests", request, caller, registry: ProductionRegistry(partnerServiceRequestsEnabled: false)),
            ExternalMessageEndpoints.DenyRecordNotAccessible);
        ShouldHaveWrittenNothing();

        Created(await Post("servicerequests", request, caller, registry: ProductionRegistry(partnerServiceRequestsEnabled: true)));
        TheRow().GetAttributeValue<EntityReference>("sprk_createdbycontact").Id.Should().Be(me);
    }

    // ── unattributable principal → 403 before any read or write ──────────────────────────────────────────────────

    [Fact]
    public async Task AnUnattributablePrincipal_Is403_BeforeAnyReadOrWrite()
    {
        var project = Guid.NewGuid();
        var nobody = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = Guid.Empty,
            SystemUserId = null,
            ProjectAccess = new[] { CallerProjectAccess.FromLevel(project, ExternalAccessLevel.FullAccess) },
        };
        var emptySystemUser = SystemUser(Guid.Empty, project);

        ShouldBeForbidden(await Post("projects", project, nobody), ExternalMessageEndpoints.DenySenderUnattributable);
        ShouldBeForbidden(await Post("projects", project, emptySystemUser), ExternalMessageEndpoints.DenySenderUnattributable);
        _recordReads.Should().BeEmpty();
        ShouldHaveWrittenNothing();
    }

    // ── unsupported root → 404, nothing read or written ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("documents")]
    [InlineData("events")]
    [InlineData("contacts")]
    public async Task UnsupportedRoot_Is404_AndCreatesNoRow(string root)
    {
        var result = await Post(root, Guid.NewGuid(), Ciam(project: Guid.NewGuid()));

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status404NotFound);
        _recordReads.Should().BeEmpty();
        ShouldHaveWrittenNothing();
    }

    // ── the filing step's refusal surfaces, and writes nothing ───────────────────────────────────────────────────

    [Fact]
    public async Task AnOwnerRefusal_Is409_AndCreatesNoRow()
    {
        var project = Guid.NewGuid();
        _ownership.TeamId = null;

        var result = await Post("projects", project, Ciam(project: project));

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        // The pass-through uses the same extension key as the endpoint's own 400/404/500 answers (review fix): errorCode.
        problem.ProblemDetails.Extensions.Should().ContainKey("errorCode").And.NotContainKey("code");
        problem.ProblemDetails.Extensions["errorCode"].Should().BeOfType<string>().Which.Should().NotBeNullOrWhiteSpace();
        ShouldHaveWrittenNothing();
    }

    // ── review fix: isMine on the 201, and the thread request carries the row's direction ─────────────────────────

    [Fact]
    public async Task TheCreatedResponse_IsMine_ForAContactAndForASystemUser()
    {
        var project = Guid.NewGuid();
        var systemUserId = Guid.NewGuid();

        Created(await Post("projects", project, Ciam(project: project))).IsMine.Should().BeTrue();
        Created(await Post("projects", project, SystemUser(systemUserId, project))).IsMine.Should().BeTrue();
        JsonSerializer.Serialize(Created(await Post("projects", project, Ciam(project: project))))
            .Should().Contain("\"isMine\":true");
    }

    [Fact]
    public async Task ContactPost_ThreadRequestIsIncoming_MatchingTheRow()
    {
        var project = Guid.NewGuid();
        ThreadResolutionRequest? seen = null;
        _threads
            .Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ThreadResolutionRequest, CancellationToken>((r, _) => seen = r)
            .ReturnsAsync(ThreadAssignment.NoGrant(_threadId));

        Created(await Post("projects", project, Ciam(project: project)));

        TheRow().GetAttributeValue<OptionSetValue>("sprk_direction").Value.Should().Be(Incoming);
        seen.Should().NotBeNull();
        seen!.Direction.Should().Be(CommunicationDirection.Incoming, "the resolver request matches the row's direction");
        seen.Message.Direction.Should().Be(CommunicationDirection.Incoming);
    }

    [Fact]
    public async Task SystemUserPost_ThreadRequestIsOutgoing_MatchingTheRow()
    {
        var project = Guid.NewGuid();
        ThreadResolutionRequest? seen = null;
        _threads
            .Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ThreadResolutionRequest, CancellationToken>((r, _) => seen = r)
            .ReturnsAsync(ThreadAssignment.NoGrant(_threadId));

        Created(await Post("projects", project, SystemUser(Guid.NewGuid(), project)));

        TheRow().GetAttributeValue<OptionSetValue>("sprk_direction").Value.Should().Be(Outgoing);
        seen!.Direction.Should().Be(CommunicationDirection.Outgoing);
        seen.Message.Direction.Should().Be(CommunicationDirection.Outgoing);
    }

    // ── Task 065 fix round 6 (F2): a post nobody can see is never acknowledged ────────────────────────────────────

    private static void ShouldBeThreadUnavailable(IResult result)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(CommunicationService.ThreadUnavailableCode);
    }

    private (Guid CreatedId, List<Dictionary<string, object>> Updates) CaptureCreatesAndUpdates()
    {
        var createdId = Guid.NewGuid();
        _entities
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => _created.Add(e))
            .ReturnsAsync(createdId);
        var updates = new List<Dictionary<string, object>>();
        _entities
            .Setup(s => s.UpdateAsync("sprk_communication", createdId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object>, CancellationToken>((_, _, fields, _) => updates.Add(fields))
            .Returns(Task.CompletedTask);
        return (createdId, updates);
    }

    [Fact]
    public async Task WhenTheThreadStepResolvesNoThread_Is503Retryable_AndTheCreatedRowIsDeactivated()
    {
        var project = Guid.NewGuid();
        var (createdId, updates) = CaptureCreatesAndUpdates();
        _threads
            .Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ThreadAssignment?)null);

        var result = await Post("projects", project, Ciam(project: project));

        ShouldBeThreadUnavailable(result);
        TheRow(); // the row was created before the thread step ran...
        var retire = updates.Should().ContainSingle("...and is retired, not left behind").Subject;
        ((OptionSetValue)retire["statecode"]).Value.Should().Be(1, "Inactive");
        ((OptionSetValue)retire["statuscode"]).Value.Should().Be((int)CommunicationStatus.Deleted);
        result.Should().NotBeOfType<Created<ExternalMessageDto>>("no 201 for a post nobody can see");
        createdId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task WhenTheThreadStepThrows_Is503Retryable_AndTheCreatedRowIsDeactivated()
    {
        var project = Guid.NewGuid();
        var (_, updates) = CaptureCreatesAndUpdates();
        _threads
            .Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse unavailable"));

        ShouldBeThreadUnavailable(await Post("projects", project, Ciam(project: project)));

        updates.Should().ContainSingle().Which["statecode"].Should().BeOfType<OptionSetValue>().Which.Value.Should().Be(1);
    }

    [Fact]
    public async Task WhenTheThreadStepFails_AndTheRowCannotBeDeactivatedEither_StillAnswers503_NeverA201()
    {
        var project = Guid.NewGuid();
        var (createdId, _) = CaptureCreatesAndUpdates();
        _entities
            .Setup(s => s.UpdateAsync("sprk_communication", createdId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse unavailable"));
        _threads
            .Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ThreadAssignment?)null);

        ShouldBeThreadUnavailable(await Post("projects", project, Ciam(project: project)));
    }

    [Fact]
    public async Task WhenTheThreadResolves_TheRowIsNotDeactivated()
    {
        var project = Guid.NewGuid();
        var (_, updates) = CaptureCreatesAndUpdates();

        Created(await Post("projects", project, Ciam(project: project)));

        updates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APartnersPost_AsksTheResolverForAnOpenDefaultThread_D8(bool systemUserAuthor)
    {
        var project = Guid.NewGuid();
        ThreadResolutionRequest? seen = null;
        _threads
            .Setup(t => t.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ThreadResolutionRequest, CancellationToken>((r, _) => seen = r)
            .ReturnsAsync(ThreadAssignment.NoGrant(_threadId));

        Created(await Post("projects", project, systemUserAuthor ? SystemUser(Guid.NewGuid(), project) : Ciam(project: project)));

        seen.Should().NotBeNull();
        seen!.RequireOpenDefaultThread.Should().BeTrue(
            "D8: the post must not be filed into a Private default thread the author cannot read back");
        seen.CreateWhenNoChannelKey.Should().BeFalse("r4 task 022: only an internal unfiled send creates a thread with no channel key");
    }
}
