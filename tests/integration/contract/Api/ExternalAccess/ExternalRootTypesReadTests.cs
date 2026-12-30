using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// #4817: which root types (P project, M matter, W work assignment) each <c>/api/v1/external</c> route composes, per caller
/// kind, through the real routes, filters, strategies and handlers. The evaluator is a recording double, so the letters are
/// the compositions that were started.
/// </summary>
[Trait("category", "external-access")]
public sealed class ExternalRootTypesReadTests : IClassFixture<ExternalRootTypesReadTests.Fixture>
{
    private const string Api = "/api/v1/external";
    private const string All = "PMW";
    private const string None = "";
    private const string WrongEntity = "sprk_issue4817";

    private static readonly Guid Record = Guid.Parse("a4817000-0000-4000-8000-0000000000a1");
    private static readonly Guid Contact = Guid.Parse("a4817000-0000-4000-8000-0000000000c1");
    private static readonly Guid LinkedContact = Guid.Parse("a4817000-0000-4000-8000-0000000000c2");
    private static readonly Guid SystemUser = Guid.Parse("a4817000-0000-4000-8000-000000000051");
    private static readonly AccessRights Collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);

    private readonly Fixture _fixture;

    public ExternalRootTypesReadTests(Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
        _fixture.Sets.Reset();
        _fixture.DataverseServiceMock
            .Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string entity, Guid id, string[] _, CancellationToken _) => new Entity(entity, id) { [entity + "id"] = id });
    }

    // ── the exact set, for every declared route and caller kind ──────────────────────────────────────────────────────

    /// <summary>Verb, path, body, and the types composed for: a licensed user, a linked licensed user, a contact, a partner.</summary>
    public static TheoryData<string, string, string?, string, string> DeclaredRoutes()
    {
        var data = new TheoryData<string, string, string?, string, string>();
        void Same(string verb, string path, string? body, string types)
        {
            foreach (var caller in Callers)
                data.Add(verb, path, body, caller, types);
        }

        Same("GET", "/api/dataverse/metadata/sprk_matter", null, None);
        Same("GET", $"/api/dataverse/savedquery/{Record}", null, None);
        Same("GET", "/api/dataverse/savedqueries/sprk_matter", null, None);
        Same("POST", "/notifications/seen", null, None);
        Same("GET", "/projects", null, "P");
        Same("GET", $"/projects/{Record}", null, "P");
        foreach (var (entity, types) in Modules)
        {
            Same("POST", "/api/dataverse/fetch", Fetch(entity), types);
            Same("GET", RecordPath(entity), null, types);
        }

        // The registry's lookup ignores case, so the declaration does.
        Same("POST", "/api/dataverse/fetch", Fetch("SPRK_Matter"), "M");
        Same("GET", RecordPath("SPRK_Matter"), null, "M");

        data.Add("GET", "/me/entitlements", null, "licensed user", None);
        data.Add("GET", "/me/entitlements", null, "linked user", All);
        data.Add("GET", "/me/entitlements", null, "contact", All);
        data.Add("GET", "/me/entitlements", null, "partner", None);
        return data;
    }

    private static readonly string[] Callers = { "licensed user", "linked user", "contact", "partner" };

    private static readonly (string Entity, string Types)[] Modules =
    {
        ("sprk_project", "P"), ("sprk_matter", "M"), ("sprk_workassignment", "W"),
        ("sprk_servicerequest", None), ("sprk_gridconfiguration", None),
        ("sprk_document", All), ("sprk_invoice", All),
    };

    [Theory]
    [MemberData(nameof(DeclaredRoutes))]
    public async Task ADeclaredRoute_ComposesExactlyItsRootTypes(string verb, string path, string? body, string caller, string types)
    {
        var (_, text) = await SendAsync(verb, path, body, caller);

        _fixture.Sets.Composed.Should().Be(types, text);
        text.Should().NotContain(CallerPrincipalAuthorizationFilterExtensions.RootTypeNotComposedCode, "the handler reads nothing it did not declare");
    }

    /// <summary>No declaration, and a request that names no registered module or cannot be read, compose all three.</summary>
    public static TheoryData<string, string, string?, string> ComposesAll()
    {
        var data = new TheoryData<string, string, string?, string>();
        foreach (var caller in Callers)
        {
            data.Add("GET", "/me", null, caller);
            data.Add("GET", "/notifications", null, caller);
            data.Add("GET", $"/projects/{Record}/documents", null, caller);
            data.Add("GET", $"/matters/{Record}/todos", null, caller);
            data.Add("POST", "/api/dataverse/fetch", Fetch("sprk_nosuchmodule"), caller);
            data.Add("POST", "/api/dataverse/fetch", Fetch(""), caller);
            data.Add("POST", "/api/dataverse/fetch", "{\"fetchXml\":\"<fetch/>\"}", caller);
            data.Add("GET", RecordPath("sprk_nosuchmodule"), null, caller);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ComposesAll))]
    public async Task AnUndeclaredRoute_OrAnUnknownModule_ComposesAllThree(string verb, string path, string? body, string caller)
    {
        var (_, text) = await SendAsync(verb, path, body, caller);

        _fixture.Sets.Composed.Should().Be(All, text);
    }

    /// <summary>A body that is not JSON is refused by the framework before the filters: nothing is composed or read.</summary>
    [Fact]
    public async Task ABodyThatIsNotJson_Is400_AndComposesNothing()
    {
        var (status, _) = await SendAsync("POST", "/api/dataverse/fetch", "{ not json", "licensed user");

        status.Should().Be(HttpStatusCode.BadRequest);
        _fixture.Sets.Composed.Should().Be(None);
    }

    // ── a linked user on each declared route, with and without the role's Read ───────────────────────────────────────

    /// <summary>Verb, path, body, the table whose Read the linked term needs, and the answers with and without it. A module
    /// fetch that admits a row reaches the app-only query, which this host answers with <c>DV_FETCH_INTERNAL_ERROR</c>.</summary>
    public static TheoryData<string, string, string?, string, string, string> LinkedRoutes => new()
    {
        { "GET", "/projects", null, "sprk_project", Record.ToString(), "\"value\":[]" },
        { "GET", $"/projects/{Record}", null, "sprk_project", Record.ToString(), "You do not have access to this project" },
        { "POST", "/api/dataverse/fetch", Fetch("sprk_project"), "sprk_project", "DV_FETCH_INTERNAL_ERROR", "\"entities\":[]" },
        { "POST", "/api/dataverse/fetch", Fetch("sprk_matter"), "sprk_matter", "DV_FETCH_INTERNAL_ERROR", "\"entities\":[]" },
        { "POST", "/api/dataverse/fetch", Fetch("sprk_workassignment"), "sprk_workassignment", "DV_FETCH_INTERNAL_ERROR", "\"entities\":[]" },
        { "GET", RecordPath("sprk_project"), null, "sprk_project", "OK {", ExternalModuleDataEndpoints.DenyRecordNotAccessible },
        { "GET", RecordPath("sprk_matter"), null, "sprk_matter", "OK {", ExternalModuleDataEndpoints.DenyRecordNotAccessible },
        { "GET", RecordPath("sprk_workassignment"), null, "sprk_workassignment", "OK {", ExternalModuleDataEndpoints.DenyRecordNotAccessible },
        { "GET", "/me/entitlements", null, "sprk_workassignment", "assigned-work", "policy-library" },
    };

    [Theory]
    [MemberData(nameof(LinkedRoutes))]
    public async Task ALinkedUser_ReadsWhatTheLinkedGrantOpens_OnlyWhenTheRoleHasRead(
        string verb, string path, string? body, string table, string withRead, string withoutRead)
    {
        _fixture.Sets.LinkedRecord = Record;

        var (status, text) = await SendAsync(verb, path, body, "linked user");
        ($"{status} {text}").Should().Contain(withRead).And.NotContain(CallerPrincipalAuthorizationFilterExtensions.RootTypeNotComposedCode);

        var map = WorkforceCeilingDouble.OwnerPrerequisite.ToDictionary(kv => kv.Key, kv => kv.Value);
        map[table] &= ~AccessRights.Read;
        _fixture.WorkforceCeiling.Ceiling = WorkforceRoleCeiling.Available(map);
        (status, text) = await SendAsync(verb, path, body, "linked user");

        ($"{status} {text}").Should().Contain(withoutRead)
            .And.NotContain(withRead)
            .And.NotContain(CallerPrincipalAuthorizationFilterExtensions.RootTypeNotComposedCode);
    }

    /// <summary>The routes that read no root type answer a linked user as they answer a licensed one, whatever the role holds.</summary>
    [Theory]
    [InlineData("GET", "/api/dataverse/savedqueries/sprk_matter", null)]
    [InlineData("GET", "/api/dataverse/savedquery/a4817000-0000-4000-8000-0000000000a1", null)]
    [InlineData("GET", "/api/dataverse/metadata/sprk_matter", null)]
    [InlineData("POST", "/notifications/seen", null)]
    [InlineData("POST", "/api/dataverse/fetch", "sprk_servicerequest")]
    [InlineData("GET", "/api/dataverse/record/sprk_gridconfiguration/a4817000-0000-4000-8000-0000000000a1", null)]
    public async Task ARouteThatReadsNoRootType_AnswersALinkedUserAsALicensedOne(string verb, string path, string? fetchEntity)
    {
        var body = fetchEntity is null ? null : Fetch(fetchEntity);
        _fixture.Sets.LinkedRecord = Record;

        var (licensed, _) = await SendAsync(verb, path, body, "licensed user");
        var (linkedWithRead, _) = await SendAsync(verb, path, body, "linked user");
        _fixture.WorkforceCeiling.Ceiling = WorkforceRoleCeiling.Unavailable("read_failed");
        var (linkedWithoutRead, _) = await SendAsync(verb, path, body, "linked user");

        linkedWithRead.Should().Be(licensed);
        linkedWithoutRead.Should().Be(licensed);
        _fixture.Sets.Composed.Should().Be(None);
    }

    // ── a contact and a partner that hold a record ───────────────────────────────────────────────────────────────────

    /// <summary>A module fetch that admits a row reaches the app-only query, which this host answers with <c>DV_FETCH_INTERNAL_ERROR</c>.</summary>
    [Theory]
    [InlineData("sprk_project", "P", "contact")]
    [InlineData("sprk_project", "P", "partner")]
    [InlineData("sprk_matter", "M", "contact")]
    [InlineData("sprk_matter", "M", "partner")]
    [InlineData("sprk_workassignment", "W", "contact")]
    [InlineData("sprk_workassignment", "W", "partner")]
    public async Task ARecordTheCallerHolds_IsRead_OverItsOwnRootTypeAlone(string entity, string types, string caller)
    {
        var (status, text) = await SendAsync("GET", RecordPath(entity), null, caller);
        status.Should().Be(HttpStatusCode.Forbidden, "the caller holds no record yet");
        text.Should().Contain(ExternalModuleDataEndpoints.DenyRecordNotAccessible);
        (_, text) = await SendAsync("POST", "/api/dataverse/fetch", Fetch(entity), caller);
        text.Should().Contain("\"entities\":[]");

        _fixture.Sets.ContactRecord = Record;
        (status, text) = await SendAsync("GET", RecordPath(entity), null, caller);
        status.Should().Be(HttpStatusCode.OK, text);
        text.Should().Contain(Record.ToString());
        _fixture.Sets.Composed.Should().Be(types);

        (_, text) = await SendAsync("POST", "/api/dataverse/fetch", Fetch(entity), caller);
        text.Should().Contain("DV_FETCH_INTERNAL_ERROR").And.NotContain(CallerPrincipalAuthorizationFilterExtensions.RootTypeNotComposedCode);
        _fixture.Sets.Composed.Should().Be(types);
    }

    // ── a statement narrower than the module's scope ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("POST", "licensed user")]
    [InlineData("POST", "contact")]
    [InlineData("POST", "partner")]
    [InlineData("GET", "licensed user")]
    [InlineData("GET", "contact")]
    [InlineData("GET", "partner")]
    public async Task AModuleThatReadsATypeItDoesNotState_FailsTheRequest(string verb, string caller)
    {
        var map = WorkforceCeilingDouble.OwnerPrerequisite.ToDictionary(kv => kv.Key, kv => kv.Value);
        map[WrongEntity] = AccessRights.Read;
        _fixture.WorkforceCeiling.Ceiling = WorkforceRoleCeiling.Available(map);

        var (status, text) = verb == "POST"
            ? await SendAsync(verb, "/api/dataverse/fetch", Fetch(WrongEntity), caller)
            : await SendAsync(verb, RecordPath(WrongEntity), null, caller);

        _fixture.Sets.Composed.Should().Be("P");
        status.Should().Be(HttpStatusCode.InternalServerError);
        using var problem = JsonDocument.Parse(text);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(CallerPrincipalAuthorizationFilterExtensions.RootTypeNotComposedCode);
        problem.RootElement.GetProperty("detail").GetString().Should().Be("An unexpected error occurred.");
        text.Should().NotContain("Exception").And.NotContain("composed only").And.NotContain("MatterAccess");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private static string RecordPath(string entity) => $"/api/dataverse/record/{entity}/{Record}?$select={entity.ToLowerInvariant()}id";

    private static string Fetch(string entity) => JsonSerializer.Serialize(new
    {
        entityName = entity,
        fetchXml = $"<fetch><entity name='{entity}'><attribute name='{entity.ToLowerInvariant()}id'/></entity></fetch>",
    });

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string verb, string path, string? body, string caller)
    {
        _fixture.Sets.Clear();
        _fixture.Workforce.Resolution = caller switch
        {
            "contact" => WorkforcePrincipalResolution.ForContact(Contact, "oid", "tid"),
            "linked user" => WorkforcePrincipalResolution.ForSystemUser(SystemUser, Contact, "oid", "tid", linkedHomeContactId: LinkedContact),
            _ => WorkforcePrincipalResolution.ForSystemUser(SystemUser, Contact, "oid", "tid"),
        };

        using var client = _fixture.CreateAuthenticatedClient(Array.Empty<Guid>(), workforce: caller != "partner");
        using var request = new HttpRequestMessage(new HttpMethod(verb), Api + path);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Records the compositions started; answers empty sets, or the one record of each type the caller was given.</summary>
    public sealed class RecordingSets : IAccessibleRecordSetService
    {
        private readonly ConcurrentQueue<string> _composed = new();

        public Guid? LinkedRecord { get; set; }

        /// <summary>The record of each type a contact and a partner hold.</summary>
        public Guid? ContactRecord { get; set; }

        /// <summary>The types composed, in the order they were started.</summary>
        public string Composed => string.Concat(_composed.Select(entity => entity switch
        {
            "sprk_project" => "P",
            "sprk_matter" => "M",
            "sprk_workassignment" => "W",
            _ => $"[{entity}]",
        }));

        public void Clear() => _composed.Clear();

        public void Reset()
        {
            Clear();
            LinkedRecord = null;
            ContactRecord = null;
        }

        public Task<AccessibleRecordSet> ComposeAsync(WorkforcePrincipal principal, string entityType, CancellationToken ct) =>
            Task.FromResult(principal.Kind == WorkforcePrincipalKind.ContactOnly
                ? Compose(entityType, ContactRecord, linked: false)
                : Compose(entityType, principal.LinkedHomeContactId is null ? null : LinkedRecord, linked: true));

        public Task<AccessibleRecordSet> ComposeForCiamContactAsync(Guid contactId, string entityType, CancellationToken ct) =>
            Task.FromResult(Compose(entityType, ContactRecord, linked: false));

        private AccessibleRecordSet Compose(string entityType, Guid? record, bool linked)
        {
            _composed.Enqueue(entityType);
            var rights = record is { } id
                ? new Dictionary<Guid, AccessRights> { [id] = Collaborate }
                : new Dictionary<Guid, AccessRights>();
            return new AccessibleRecordSet
            {
                PrincipalKind = WorkforcePrincipalKind.SystemUser,
                EntityType = entityType,
                Rights = rights,
                Sources = new AccessibleRecordSetSources(true, true, false, LinkedContactGrants: linked && record is not null),
                LinkedContactRecordIds = linked ? rights.Keys.ToHashSet() : new HashSet<Guid>(),
                LinkedContactOnlyRights = linked ? rights : new Dictionary<Guid, AccessRights>(),
            };
        }

        public Task<bool> IsRecordAccessibleAsync(WorkforcePrincipal principal, string entityType, Guid recordId, CancellationToken ct) =>
            Task.FromResult(false);

        public Task<bool> IsOperationPermittedAsync(
            WorkforcePrincipal principal, string entityType, Guid recordId, AccessRights requiredRights, CancellationToken ct) =>
            Task.FromResult(false);

        public Task<NoAccessCheckAnswer> CheckGranteeNoAccessAsync(
            string entityType, Guid recordId, Guid? granteeContactId, IReadOnlyCollection<Guid> granteeOrganizationIds, CancellationToken ct) =>
            Task.FromResult(NoAccessCheckAnswer.Unverifiable);
    }

    public sealed class SettableWorkforceResolver : IWorkforcePrincipalResolver
    {
        public WorkforcePrincipalResolution? Resolution { get; set; }

        public Task<WorkforcePrincipalResolution> ResolveAsync(ClaimsPrincipal user, CancellationToken ct) =>
            Task.FromResult(Resolution ?? throw new InvalidOperationException("No workforce caller was set."));
    }

    public class Fixture : ExternalAccessContractFixture
    {
        public RecordingSets Sets { get; } = new();

        public SettableWorkforceResolver Workforce { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IAccessibleRecordSetService>();
                services.AddSingleton<IAccessibleRecordSetService>(Sets);
                services.RemoveAll<IWorkforcePrincipalResolver>();
                services.AddSingleton<IWorkforcePrincipalResolver>(Workforce);

                // A module whose statement (projects) is not what its scope reads (matters).
                services.AddExternalModule(new ExternalModuleDescriptor
                {
                    Name = "issue-4817",
                    RecordEntity = WrongEntity,
                    RecordIdAttribute = WrongEntity + "id",
                    AccessibleRecordIds = p => p.GetAccessibleMatterIds(),
                    StatedRootTypes = ExternalRootTypes.Of(ExternalGrantRootType.Project),
                    PrimaryNameAttribute = "sprk_name",
                    ReadableColumns = new HashSet<string> { WrongEntity + "id", "sprk_name" },
                });
            });
        }
    }
}
