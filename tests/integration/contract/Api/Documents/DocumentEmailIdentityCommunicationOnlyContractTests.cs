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
    public async Task ResolvedEml_WhoseCommunicationTheCallerMayRead_CarriesTheCommunicationIdAndItsRecord()
    {
        var world = World.Create();
        world.EmlId = Guid.NewGuid();

        var body = JsonDocument.Parse(await RawResolve(world)).RootElement;

        body.GetProperty("resolved").GetBoolean().Should().BeTrue();
        body.GetProperty("communicationId").GetString().Should().Be(world.CommunicationId.ToString("D"));

        // Fix round 1, D-R1: the resolved answer also names C's OWN filing, the record Change and Clear act on.
        var record = body.GetProperty("communicationRecord");
        record.GetProperty("entityType").GetString().Should().Be("sprk_matter");
        record.GetProperty("id").GetString().Should().Be(world.MatterId.ToString("D"));
        record.GetProperty("displayName").GetString().Should().Be("Acme v. Widget");
    }

    [Fact]
    public async Task ScenarioA_ResolvedEmlFiledElsewhereThanItsCommunication_ReportsTheCommunicationsOwnRecord()
    {
        // Fix round 1, D-R1 (review scenario A): the .eml's own slot names one matter, C is filed to another. Change and Clear act on C, so
        // communicationRecord must be C's record, never the .eml's relatedRecord.
        var world = World.Create();
        world.EmlId = Guid.NewGuid();
        world.EmlMatterId = Guid.NewGuid();

        var body = JsonDocument.Parse(await RawResolve(world)).RootElement;

        body.GetProperty("relatedRecord").GetProperty("id").GetString().Should().Be(world.EmlMatterId.Value.ToString("D"));
        body.GetProperty("communicationRecord").GetProperty("id").GetString().Should().Be(world.MatterId.ToString("D"));
    }

    [Fact]
    public async Task ScenarioB_ResolvedEmlFiled_ButItsCommunicationUnfiled_CarriesNoCommunicationRecord()
    {
        // Fix round 1, D-R1 (review scenario B): the .eml names a record, C is filed to none. No communicationRecord, so the pane offers no
        // Change (it would otherwise move or clear a filing C does not have).
        var world = World.Create();
        world.EmlId = Guid.NewGuid();
        world.EmlMatterId = Guid.NewGuid();
        world.Filed = false;

        var raw = await RawResolve(world);

        JsonDocument.Parse(raw).RootElement.GetProperty("communicationId").GetString().Should().Be(world.CommunicationId.ToString("D"));
        raw.Should().NotContain("communicationRecord");
    }

    [Fact]
    public async Task ResolvedEml_WhoseCommunicationsRecordTheCallerMayNotRead_OmitsTheCommunicationRecord()
    {
        var world = World.Create();
        world.EmlId = Guid.NewGuid();
        world.EmlMatterId = Guid.NewGuid();
        world.MatterReadable = false;

        var raw = await RawResolve(world);

        raw.Should().NotContain("communicationRecord").And.NotContain(world.MatterId.ToString("D"));
    }

    [Fact]
    public async Task InternalCaller_OnARestrictedCommunication_IsReported()
    {
        // Fix round 1 (F3), must-not-fire control of the Restricted veto: it applies to a caller who is not internal only.
        var world = World.Create(external: false, accessPermission: Restricted);

        var body = JsonDocument.Parse(await RawResolve(world)).RootElement;

        body.GetProperty("communicationId").GetString().Should().Be(world.CommunicationId.ToString("D"));
        body.GetProperty("communicationRecord").GetProperty("id").GetString().Should().Be(world.MatterId.ToString("D"));
    }

    [Fact]
    public async Task ResolvedEml_ExternalCaller_OnAStandardCommunication_CarriesTheCommunicationIdAndRecord()
    {
        // Must-not-fire control of the resolved Restricted veto below: the same external caller and world, C not Restricted.
        var world = World.Create(external: true, accessPermission: Standard);
        world.EmlId = Guid.NewGuid();

        var body = JsonDocument.Parse(await RawResolve(world)).RootElement;

        body.GetProperty("resolved").GetBoolean().Should().BeTrue();
        body.GetProperty("communicationId").GetString().Should().Be(world.CommunicationId.ToString("D"));
        body.GetProperty("communicationRecord").GetProperty("id").GetString().Should().Be(world.MatterId.ToString("D"));
    }

    [Fact]
    public async Task ResolvedEml_ExternalCaller_OnARestrictedCommunication_OmitsTheCommunicationIdAndRecord()
    {
        // Fix round 1 (F3): the Restricted veto on the resolved answer.
        var world = World.Create(external: true, accessPermission: Restricted);
        world.EmlId = Guid.NewGuid();

        var raw = await RawResolve(world);

        JsonDocument.Parse(raw).RootElement.GetProperty("resolved").GetBoolean().Should().BeTrue();
        raw.Should().NotContain("communicationId").And.NotContain("communicationRecord");
    }

    [Fact]
    public async Task TheCommunicationLookupFaults_AnswersUnavailable_NeverNotSaved()
    {
        var world = World.Create();
        world.CommunicationLookupFaults = true;

        var response = await Send(world);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "a system fault keeps today's 503 rule");
    }

    /// <summary>A Dataverse message naming the caller's missing table privilege (the shape of a live 0x80040220).</summary>
    private static string MissingPrivilegeText(string privilege) =>
        $"Principal user (Id=15715715-7157-1571-5715-715715715715, type=8, roleCount=1, privilegeCount=402, accessMode=0), is missing " +
        $"{privilege} privilege (Id=0b3e3c4d-1d8b-4f2c-9a6e-157157157157) on OTC=10157 for entity 'sprk_communication'.";

    public static TheoryData<string> ReadFaults => new()
    {
        "plain-fault", "impersonation-privilege-403", "other-table-privilege-403", "other-code-403",
    };

    [Theory]
    [MemberData(nameof(ReadFaults))]
    public async Task TheCallersCommunicationReadFaults_AnswersUnavailable_NeverNotSaved(string fault)
    {
        // Every fault of the caller's C read that is NOT the caller's own missing Read privilege on sprk_communication stays 503 (fix round 1
        // keeps that rule; only the missing-privilege 403 below is a decision).
        var world = World.Create();
        world.ImpersonatedReadThrows = fault switch
        {
            "plain-fault" => new HttpRequestException("impersonated read faulted"),
            "impersonation-privilege-403" => new DataverseForbiddenException("0x80040220", MissingPrivilegeText("prvActOnBehalfOfAnotherUser")),
            "other-table-privilege-403" => new DataverseForbiddenException("0x80040220", MissingPrivilegeText("prvReadsprk_communicationthread")),
            "other-code-403" => new DataverseForbiddenException("0x80040313", MissingPrivilegeText("prvReadsprk_communication")),
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        var response = await Send(world);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task CallerWithoutReadPrivilegeOnCommunication_IsByteIdentical_ToTheAnswerWithNoCommunication()
    {
        // Fix round 1 (F1, S16 503 oracle): a caller who holds no Read privilege on sprk_communication made the C read throw a 403, which
        // answered 503 only when a filed C matched. It is the caller's own role, a decision: the byte-identical not_saved.
        var world = World.Create();
        world.ImpersonatedReadThrows = new DataverseForbiddenException("0x80040220", MissingPrivilegeText("prvReadsprk_communication"));

        var refused = await RawResolve(world);
        world.CommunicationExists = false;
        var none = await RawResolve(world);

        refused.Should().Be(none, "a missing Read privilege must not tell a caller that a filed communication exists");
        JsonDocument.Parse(refused).RootElement.GetProperty("reason").GetString().Should().Be("not_saved");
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

    // ── Fix round 2b: communicationStatus, C's association status, exactly where communicationRecord is ─────────────

    private const int Resolved = 100000000;
    private const int Suggested = 100000003;

    [Theory]
    [InlineData(false, Suggested)]
    [InlineData(false, Resolved)]
    [InlineData(true, Suggested)]
    [InlineData(true, Resolved)]
    public async Task ReadableCommunicationWithARecord_CarriesItsAssociationStatus(bool resolvedEml, int status)
    {
        // Fix round 2b: the dialog restores C's prior status after a failed Clear, so the answer that names C's record also names its
        // status, on the C-only answer and on the resolved answer alike.
        var world = World.Create();
        world.AssociationStatus = status;
        if (resolvedEml)
            world.EmlId = Guid.NewGuid();

        var body = JsonDocument.Parse(await RawResolve(world)).RootElement;

        body.GetProperty("resolved").GetBoolean().Should().Be(resolvedEml);
        body.GetProperty("communicationRecord").GetProperty("id").GetString().Should().Be(world.MatterId.ToString("D"));
        body.GetProperty("communicationStatus").GetInt32().Should().Be(status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadableCommunicationWithARecord_AndNoStatus_OmitsTheStatus(bool resolvedEml)
    {
        var world = World.Create();
        if (resolvedEml)
            world.EmlId = Guid.NewGuid();

        var raw = await RawResolve(world);

        JsonDocument.Parse(raw).RootElement.GetProperty("communicationRecord").GetProperty("id").GetString()
            .Should().Be(world.MatterId.ToString("D"));
        raw.Should().NotContain("communicationStatus", "a communication with no status leaves the field out");
    }

    public static TheoryData<string> ResolvedWithoutRecordCases => new()
    {
        "communication-unfiled", "record-not-readable", "communication-not-readable", "external-caller-restricted-communication",
    };

    [Theory]
    [MemberData(nameof(ResolvedWithoutRecordCases))]
    public async Task ResolvedEml_WithoutACommunicationRecord_OmitsTheStatus(string @case)
    {
        var world = World.Create();
        world.EmlId = Guid.NewGuid();
        world.EmlMatterId = Guid.NewGuid();
        world.AssociationStatus = Suggested;
        switch (@case)
        {
            case "communication-unfiled":
                world.Filed = false;
                break;
            case "record-not-readable":
                world.MatterReadable = false;
                break;
            case "communication-not-readable":
                world.CommunicationVisible = false;
                break;
            case "external-caller-restricted-communication":
                world.External = true;
                world.AccessPermission = Restricted;
                break;
        }

        var raw = await RawResolve(world);

        JsonDocument.Parse(raw).RootElement.GetProperty("resolved").GetBoolean().Should().BeTrue();
        raw.Should().NotContain("communicationRecord").And.NotContain("communicationStatus");
    }

    [Theory]
    [MemberData(nameof(RefusalCases))]
    public async Task Refusal_OfACommunicationWithAStatus_IsByteIdentical_ToTheAnswerWithNoCommunication(string @case)
    {
        // The refusal bodies stay byte-identical when C carries a status: the status is given only with communicationRecord.
        var world = World.Create();
        world.AssociationStatus = Suggested;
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

        refused.Should().Be(none);
        refused.Should().NotContain("communicationStatus").And.NotContain(Suggested.ToString(System.Globalization.CultureInfo.InvariantCulture));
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

        /// <summary>C's <c>sprk_associationstatus</c> (fix round 2b); returned only when a read asks for that column.</summary>
        public int? AssociationStatus { get; set; }

        public bool MatterReadable { get; set; } = true;
        public bool CallerResolved { get; set; } = true;
        public bool External { get; set; }
        public Guid? EmlId { get; set; }
        public bool EmlReadable { get; set; } = true;
        public bool CommunicationLookupFaults { get; set; }
        public bool ImpersonatedReadFaults { get; set; }

        /// <summary>When set, the caller's impersonated C read throws this (fix round 1: a 403 of a given shape).</summary>
        public Exception? ImpersonatedReadThrows { get; set; }

        /// <summary>When set, the saved .eml's own matter slot (fix round 1, scenario A: filed elsewhere than C).</summary>
        public Guid? EmlMatterId { get; set; }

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
                ? new List<Entity> { EmlRow(world, emlId) }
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
                    ? new List<Entity> { CommunicationRow(world, q.ColumnSet.Columns) }
                    : new List<Entity>()));
            });
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string logicalName, Guid id, string[] columns, CancellationToken _) => logicalName switch
            {
                "sprk_communication" when id == world.CommunicationId && world.CommunicationExists => CommunicationRow(world, columns),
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
        if (world.EmlMatterId is { } emlMatterId)
            probe.Grant("sprk_matters", emlMatterId, AccessRights.Read);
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
        Fixture.Query.Set(world.ImpersonatedReadThrows is { } thrown
            ? new ThrowingCommunicationQuery(query, thrown)
            : query);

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

    private static Entity EmlRow(World world, Guid emlId)
    {
        var row = DocumentEmailIdentityResolutionTests.Row(
            emlId, ("sprk_relatedcommunication", new EntityReference("sprk_communication", world.CommunicationId)));
        if (world.EmlMatterId is { } matterId)
            row["sprk_matter"] = new EntityReference("sprk_matter", matterId) { Name = "MAT-OTHER" };
        return row;
    }

    /// <summary>The caller's C read (<c>sprk_communications</c>) throws a given exception; every other read is the inner fake's.</summary>
    private sealed class ThrowingCommunicationQuery(FakeImpersonatedQuery inner, Exception thrown) : IImpersonatedCommunicationQuery
    {
        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
            string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct) =>
            entitySetName == "sprk_communications"
                ? throw thrown
                : inner.QueryAsync(entitySetName, odataQuery, callerSystemUserId, ct);
    }

    private static Entity CommunicationRow(World world, IEnumerable<string> columns)
    {
        var row = new Entity("sprk_communication", world.CommunicationId);
        if (world.Filed)
            row["sprk_regardingmatter"] = new EntityReference("sprk_matter", world.MatterId) { Name = "MAT-000157" };
        if (world.AccessPermission is { } permission)
            row["sprk_accesspermission"] = new OptionSetValue(permission);

        // Fix round 2b: the status comes back only from a read that asks for it, so a test proves the existing read fetches it.
        if (world.AssociationStatus is { } status && columns.Contains("sprk_associationstatus"))
            row["sprk_associationstatus"] = new OptionSetValue(status);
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
