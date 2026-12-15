using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Services.Documents;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Documents;

/// <summary>
/// spaarkeai-word-add-in-r1 task 157a (R11 / uac-r2 review S16): <c>POST /api/documents/resolve-email-identity</c> reports the email's
/// <c>sprk_communication</c> (C) and the record it is filed to when no readable <c>.eml</c> matches, only when the caller may read C (the
/// communication routes' visibility check, plus the Restricted veto for a caller who is not internal) AND the record. Every refusal is the
/// byte-identical <c>not_saved</c> body a request with no C at all gets. A resolved <c>.eml</c> answer carries C's id when the caller may
/// read C.
/// </summary>
/// <remarks>
/// The full pipeline with module-boundary doubles: the app-only Dataverse reads (archive, standalone attachments, communication lookup), the
/// access data source behind the <c>.eml</c>'s read check, the caller-rights probe (the record check), and the impersonated communication
/// query, the caller resolver and the externality lookup behind <see cref="CommunicationThreadReadService"/> (the C check).
/// </remarks>
[Trait("status", "task-157a-word-add-in-r1")]
public sealed class DocumentEmailIdentityCommunicationOnlyContractTests
    : SharedHostTest<DocumentEmailCommunicationIdentityHost>, IClassFixture<DocumentEmailCommunicationIdentityHost>
{
    public DocumentEmailIdentityCommunicationOnlyContractTests(DocumentEmailCommunicationIdentityHost fixture)
        : base(fixture)
    {
    }

    private const string Route = "/api/documents/resolve-email-identity";
    private const string MessageId = "<CAF0-157-identity@mail.example.com>";
    private const int Standard = 100000000;
    private const int Restricted = 100000002;

    private static readonly Guid CallerSystemUserId = Guid.Parse("15715715-7157-1571-5715-715715715715");

    // ── Must fire ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OnlyTheCommunicationExists_ReadableByTheCaller_ReportsItsIdAndRecord_AsNotSaved()
    {
        var world = World.Create();

        var body = JsonDocument.Parse(await RawResolve(world)).RootElement;

        body.GetProperty("resolved").GetBoolean().Should().BeFalse("the .eml is not saved: the pane still offers Save");
        body.GetProperty("reason").GetString().Should().Be("not_saved", "the reason stays backward compatible");
        body.GetProperty("communicationId").GetString().Should().Be(world.CommunicationId.ToString("D"));
        var record = body.GetProperty("communicationRecord");
        record.GetProperty("entityType").GetString().Should().Be("sprk_matter");
        record.GetProperty("id").GetString().Should().Be(world.MatterId.ToString("D"));
        record.GetProperty("displayName").GetString().Should().Be("Acme v. Widget");
    }

    [Fact]
    public async Task ExternalCaller_OnAStandardCommunicationOnAnOpenThread_IsReported()
    {
        // Must-not-fire control of the Restricted veto below: the same external caller and world, C not Restricted.
        var world = World.Create(external: true, accessPermission: Standard);

        var body = JsonDocument.Parse(await RawResolve(world)).RootElement;

        body.GetProperty("communicationId").GetString().Should().Be(world.CommunicationId.ToString("D"));
    }

    [Fact]
    public async Task RefusedSavedEml_ButReadableCommunication_ReportsTheCommunication_LikeNoSavedEml()
    {
        var world = World.Create();
        world.EmlId = Guid.NewGuid();
        world.EmlReadable = false;

        var refused = await RawResolve(world);
        world.EmlId = null;
        var noEml = await RawResolve(world);

        refused.Should().Be(noEml, "a saved .eml the caller may not read is answered exactly like none");
        JsonDocument.Parse(refused).RootElement.GetProperty("communicationId").GetString()
            .Should().Be(world.CommunicationId.ToString("D"));
    }

    [Fact]
    public async Task ResolvedEml_WhoseCommunicationTheCallerMayRead_CarriesTheCommunicationId()
    {
        var world = World.Create();
        world.EmlId = Guid.NewGuid();

        var body = JsonDocument.Parse(await RawResolve(world)).RootElement;

        body.GetProperty("resolved").GetBoolean().Should().BeTrue();
        body.GetProperty("communicationId").GetString().Should().Be(world.CommunicationId.ToString("D"));
        body.TryGetProperty("communicationRecord", out _).Should().BeFalse("a resolved answer names its record in relatedRecord");
    }

    [Fact]
    public async Task TheCommunicationLookupFaults_AnswersUnavailable_NeverNotSaved()
    {
        var world = World.Create();
        world.CommunicationLookupFaults = true;

        var response = await Send(world);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "a system fault keeps today's 503 rule");
    }

    [Fact]
    public async Task TheCallersCommunicationReadFaults_AnswersUnavailable_NeverNotSaved()
    {
        var world = World.Create();
        world.ImpersonatedReadFaults = true;

        var response = await Send(world);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task TheCommunicationLookup_IsOneAppOnlyQuery_ByTheEmailsMessageId_ForAnActiveCommunication()
    {
        var world = World.Create();

        await RawResolve(world);

        var query = world.CommunicationQueries.Should().ContainSingle().Subject;
        query.TopCount.Should().Be(1);
        query.Criteria.Conditions.Should().Contain(c =>
            c.AttributeName == "sprk_internetmessageid" && Equals(c.Values.Single(), MessageId));
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "statecode" && Equals(c.Values.Single(), 0));
    }

    // ── Must not fire: every refusal is byte-identical to the answer with no communication at all ──────────────────

    public static TheoryData<string> RefusalCases => new()
    {
        "communication-not-readable", "record-not-readable", "guest-unresolved-caller", "external-caller-restricted-communication",
        "external-caller-internal-only-communication", "unfiled-communication", "refused-eml-and-communication-not-readable",
    };

    [Theory]
    [MemberData(nameof(RefusalCases))]
    public async Task Refusal_IsByteIdentical_ToTheAnswerWithNoCommunication(string @case)
    {
        var world = World.Create();
        switch (@case)
        {
            case "communication-not-readable":
                world.CommunicationVisible = false;
                break;
            case "record-not-readable":
                world.MatterReadable = false;
                break;
            case "guest-unresolved-caller":
                world.CallerResolved = false;
                break;
            case "external-caller-restricted-communication":
                world.External = true;
                world.AccessPermission = Restricted;
                break;
            case "external-caller-internal-only-communication":
                world.External = true;
                world.InternalOnly = true;
                break;
            case "unfiled-communication":
                world.Filed = false;
                break;
            case "refused-eml-and-communication-not-readable":
                world.EmlId = Guid.NewGuid();
                world.EmlReadable = false;
                world.CommunicationVisible = false;
                break;
        }

        var refused = await RawResolve(world);
        world.CommunicationExists = false;
        world.EmlId = null;
        var none = await RawResolve(world);

        refused.Should().Be(none, "nothing in the answer may reveal that a filing exists");
        refused.Should().NotContain(world.CommunicationId.ToString("D")).And.NotContain("Acme");
        JsonDocument.Parse(refused).RootElement.GetProperty("reason").GetString().Should().Be("not_saved");
    }

    [Fact]
    public async Task ResolvedEml_WhoseCommunicationTheCallerMayNotRead_OmitsTheCommunicationId()
    {
        var world = World.Create();
        world.EmlId = Guid.NewGuid();
        world.CommunicationVisible = false;

        var raw = await RawResolve(world);

        JsonDocument.Parse(raw).RootElement.GetProperty("resolved").GetBoolean().Should().BeTrue();
        raw.Should().NotContain("communicationId");
    }

    [Fact]
    public async Task ResolvedEml_WhenTheCallersCommunicationReadFaults_StillResolves_WithoutTheCommunicationId()
    {
        var world = World.Create();
        world.EmlId = Guid.NewGuid();
        world.ImpersonatedReadFaults = true;

        var response = await Send(world);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("communicationId");
    }

    // ── The world one request runs against ─────────────────────────────────────────────────────────────────────────

    /// <summary>What one request finds: the email's communication, its record, the saved .eml, and who the caller is.</summary>
    private sealed class World
    {
        public Guid CommunicationId { get; } = Guid.NewGuid();
        public Guid MatterId { get; } = Guid.NewGuid();
        public Guid ThreadId { get; } = Guid.NewGuid();
        public bool CommunicationExists { get; set; } = true;
        public bool Filed { get; set; } = true;
        public bool CommunicationVisible { get; set; } = true;
        public bool InternalOnly { get; set; }
        public int? AccessPermission { get; set; }
        public bool MatterReadable { get; set; } = true;
        public bool CallerResolved { get; set; } = true;
        public bool External { get; set; }
        public Guid? EmlId { get; set; }
        public bool EmlReadable { get; set; } = true;
        public bool CommunicationLookupFaults { get; set; }
        public bool ImpersonatedReadFaults { get; set; }
        public List<QueryExpression> CommunicationQueries { get; } = new();

        public static World Create(bool external = false, int? accessPermission = null) =>
            new() { External = external, AccessPermission = accessPermission };
    }

    private async Task<HttpResponseMessage> Send(World world)
    {
        var host = Host(world);
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return await client.PostAsJsonAsync(Route, new { internetMessageId = MessageId });
    }

    private async Task<string> RawResolve(World world)
    {
        var response = await Send(world);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private WebApplicationFactory<Program> Host(World world)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsArchiveLookup(q)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(world.EmlId is { } emlId
                ? new List<Entity>
                {
                    DocumentEmailIdentityResolutionTests.Row(
                        emlId, ("sprk_relatedcommunication", new EntityReference("sprk_communication", world.CommunicationId))),
                }
                : new List<Entity>()));
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsStandaloneLookup(q)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) =>
            {
                world.CommunicationQueries.Add(q);
                if (world.CommunicationLookupFaults)
                    throw new HttpRequestException("Dataverse unavailable");
                return Task.FromResult(new EntityCollection(world.CommunicationExists
                    ? new List<Entity> { CommunicationRow(world) }
                    : new List<Entity>()));
            });
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string logicalName, Guid id, string[] _, CancellationToken _) => logicalName switch
            {
                "sprk_communication" when id == world.CommunicationId && world.CommunicationExists => CommunicationRow(world),
                "sprk_matter" => new Entity("sprk_matter", id) { ["sprk_mattername"] = "Acme v. Widget", ["sprk_matternumber"] = "MAT-000157" },
                _ => new Entity(logicalName, id),
            });

        var access = new Mock<IAccessDataSource>();
        access
            .Setup(a => a.GetUserAccessAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string user, string resourceId, string? _, CancellationToken _) => new AccessSnapshot
            {
                UserId = user,
                ResourceId = resourceId,
                AccessRights = world.EmlId is { } emlId && Guid.Parse(resourceId) == emlId && world.EmlReadable
                    ? AccessRights.Read
                    : AccessRights.None,
            });

        var probe = new RecordingProbe();
        if (world.MatterReadable)
            probe.Grant("sprk_matters", world.MatterId, AccessRights.Read);
        Fixture.Probe.Set(probe);

        var query = new FakeImpersonatedQuery();
        if (world.ImpersonatedReadFaults)
            query.ThrowOnSet = "sprk_communications";
        if (world.CommunicationExists && world.CommunicationVisible)
        {
            query.Visible("sprk_communications", world.CommunicationId, JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["sprk_communicationid"] = world.CommunicationId,
                ["sprk_isinternalonly"] = world.InternalOnly,
                ["_sprk_communicationthread_value"] = world.ThreadId,
            }));
        }

        query.Visible("sprk_communicationthreads", world.ThreadId, JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["sprk_communicationthreadid"] = world.ThreadId,
            ["sprk_privacystate"] = 100000000,
        }));
        Fixture.Query.Set(query);

        var callers = new Mock<ICallerSystemUserResolver>();
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(world.CallerResolved
                ? CallerSystemUserResolution.Resolved(CallerSystemUserId.ToString("D"))
                : CallerSystemUserResolution.Unresolved("no-systemuser"));
        Fixture.Callers.Set(callers.Object);

        var identity = new Mock<ISystemUserIdentityResolver>();
        identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(world.External);
        Fixture.Identity.Set(identity.Object);

        Fixture.Dataverse.Set(new Mock<IDataverseService>().Object);

        return Fixture.Use(
            // Placeholder: this route never reaches SharePoint Embedded.
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor("unused-drive", "unused-item")),
            entities,
            access);
    }

    private static Entity CommunicationRow(World world)
    {
        var row = new Entity("sprk_communication", world.CommunicationId);
        if (world.Filed)
            row["sprk_regardingmatter"] = new EntityReference("sprk_matter", world.MatterId) { Name = "MAT-000157" };
        if (world.AccessPermission is { } permission)
            row["sprk_accesspermission"] = new OptionSetValue(permission);
        return row;
    }

    private static bool IsArchiveLookup(QueryExpression q) =>
        q.EntityName == "sprk_document"
        && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_isemailarchive" && c.Operator == ConditionOperator.Equal
            && Equals(c.Values.SingleOrDefault(), true));

    private static bool IsStandaloneLookup(QueryExpression q) =>
        q.EntityName == "sprk_document"
        && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_parentdocument" && c.Operator == ConditionOperator.Null);
}

/// <summary>
/// Task 157a: <see cref="DocumentIdentityTestWebAppFactory"/>'s shared mode with the seams the communication check reads: the impersonated
/// communication query, the caller's systemuser resolver and the externality lookup (strict slots: unset throws), and the Dataverse document
/// service (the saved <c>.eml</c>'s children).
/// </summary>
public sealed class DocumentEmailCommunicationIdentityHost : DocumentIdentityTestWebAppFactory
{
    public DocumentEmailCommunicationIdentityHost()
        : base(HostMode.Shared)
    {
        Query = SharedHost.CreateSlot<IImpersonatedCommunicationQuery>();
        Callers = SharedHost.CreateSlot<ICallerSystemUserResolver>();
        Identity = SharedHost.CreateSlot<ISystemUserIdentityResolver>();
        Dataverse = SharedHost.CreateSlot<IDataverseService>();
    }

    /// <summary>The caller's impersonated communication reads.</summary>
    public Slot<IImpersonatedCommunicationQuery> Query { get; }

    /// <summary>The caller's systemuser resolution.</summary>
    public Slot<ICallerSystemUserResolver> Callers { get; }

    /// <summary>Whether the caller's systemuser is flagged external.</summary>
    public Slot<ISystemUserIdentityResolver> Identity { get; }

    /// <summary>The Dataverse document service (the saved .eml's children).</summary>
    public Slot<IDataverseService> Dataverse { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IImpersonatedCommunicationQuery>();
            services.AddSingleton(Query.Proxy);

            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddSingleton(Callers.Proxy);

            services.RemoveAll<ISystemUserIdentityResolver>();
            services.AddSingleton(Identity.Proxy);

            services.RemoveAll<IDataverseService>();
            services.AddSingleton(Dataverse.Proxy);
        });
    }
}
