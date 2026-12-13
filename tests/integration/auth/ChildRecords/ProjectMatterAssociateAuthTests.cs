using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Auth.Admin;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.ChildRecords;

/// <summary>
/// spaarkeai-mcp-bff-api-r3 task 028 (FR-16; owner 2026-12-13, ADR-002 path C): the authorization of
/// <c>PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId}</c>, through the REAL <c>MapChildRecordEndpoints</c>.
/// </summary>
/// <remarks>
/// <para><b>Real:</b> the route mapping, both <c>RecordRouteAccessAuthorizationFilter</c> decisions, <see cref="OperationAccessPolicy"/>
/// and the handler. <b>Substituted:</b> <see cref="CallerRecordAccessProbe"/> at its virtual seam (the events suite's recording probe:
/// rights per record, None without a bearer token) and the caller's Dataverse client (<see cref="LinkUserClient"/>, the
/// <see cref="IDataverseUserClient"/> module boundary, which records every request). No HTTP handler is mocked (ADR-038).</para>
/// <para>Every negative case asserts that NOTHING reached the caller's Dataverse client: the decision runs before the write.</para>
/// </remarks>
public sealed class ProjectMatterAssociateAuthTests
{
    internal static readonly Guid ProjectId = Guid.Parse("c0280000-0000-4000-8000-000000000001");
    internal static readonly Guid MatterId = Guid.Parse("d0280000-0000-4000-8000-000000000002");

    private static HttpRequestMessage Link(Guid project, Guid matter) =>
        new(HttpMethod.Put, $"/api/v1/child-records/sprk_project/{project:D}/matters/{matter:D}");

    [Fact]
    public async Task NoCaller_Is401_AndNothingIsAskedOrWritten()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();

        var response = await host.SendAsync(Link(ProjectId, MatterId), authenticated: false);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Probe.RightsCalls.Should().BeEmpty("authentication refuses before any record is decided");
        host.User.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ProjectTheCallerCannotRead_IsTheUniform404_AndNothingIsWritten()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.Probe.Grant(ChildRecordEndpoints.MatterEntitySet, MatterId, AccessRights.Read | AccessRights.Append);
        // The project: no grant at all (an absent project and an unreadable one are the same None).

        var response = await host.SendAsync(Link(ProjectId, MatterId));

        await ShouldBeTheUniformNotFound(response);
        host.User.Requests.Should().BeEmpty("the project decision refused before the handler");
    }

    [Fact]
    public async Task MatterTheCallerCannotRead_IsTheUniform404_AndNothingIsWritten()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.Probe.Grant(ChildRecordEndpoints.ProjectEntitySet, ProjectId, AccessRights.Read | AccessRights.Append);
        host.Probe.Grant(ChildRecordEndpoints.MatterEntitySet, MatterId, AccessRights.Append); // Append without Read: unreadable

        var response = await host.SendAsync(Link(ProjectId, MatterId));

        await ShouldBeTheUniformNotFound(response);
        host.User.Requests.Should().BeEmpty("the matter decision refused before the handler");
    }

    [Fact]
    public async Task AnUnknownMatter_AndAnUnreadableOne_GetTheSameBody()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        var unreadable = Guid.Parse("d0280000-0000-4000-8000-0000000000aa");
        host.Probe.Grant(ChildRecordEndpoints.ProjectEntitySet, ProjectId, AccessRights.Read | AccessRights.Append);
        host.Probe.Grant(ChildRecordEndpoints.MatterEntitySet, unreadable, AccessRights.Write | AccessRights.Append);

        var unknown = await (await host.SendAsync(Link(ProjectId, Guid.NewGuid()))).Content.ReadFromJsonAsync<JsonObject>();
        var denied = await (await host.SendAsync(Link(ProjectId, unreadable))).Content.ReadFromJsonAsync<JsonObject>();

        unknown!.Remove("correlationId");
        denied!.Remove("correlationId");
        denied.ToJsonString().Should().Be(unknown.ToJsonString(), "the route is not an existence oracle");
        denied.ToJsonString().Should().NotContain(unreadable.ToString("D"));
    }

    [Fact]
    public async Task ReadableProjectWithoutAppend_Is403_AndNothingIsWritten()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.Probe.Grant(ChildRecordEndpoints.ProjectEntitySet, ProjectId, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo);
        host.Probe.Grant(ChildRecordEndpoints.MatterEntitySet, MatterId, AccessRights.Read | AccessRights.Append);

        var response = await host.SendAsync(Link(ProjectId, MatterId));

        await ShouldBeTheInsufficientRights403(response);
        host.User.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadableMatterWithoutAppend_Is403_AndNothingIsWritten()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.Probe.Grant(ChildRecordEndpoints.ProjectEntitySet, ProjectId, AccessRights.Read | AccessRights.Append);
        host.Probe.Grant(ChildRecordEndpoints.MatterEntitySet, MatterId, AccessRights.Read | AccessRights.Write);

        var response = await host.SendAsync(Link(ProjectId, MatterId));

        await ShouldBeTheInsufficientRights403(response);
        host.User.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadableMatterWithAppendToButNoAppend_Is403_AndNothingIsWritten()
    {
        // A many-to-many association needs Append on BOTH tables (Microsoft Learn, "Security roles and privileges for
        // Dataverse"); AppendTo (the one-to-many "attached to a parent" right) on the matter does not substitute for it.
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.Probe.Grant(ChildRecordEndpoints.ProjectEntitySet, ProjectId, AccessRights.Read | AccessRights.Append);
        host.Probe.Grant(ChildRecordEndpoints.MatterEntitySet, MatterId, AccessRights.Read | AccessRights.AppendTo);

        var response = await host.SendAsync(Link(ProjectId, MatterId));

        await ShouldBeTheInsufficientRights403(response);
        host.User.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AProbeFault_DeniesWithTheUniform404_AndNothingIsWritten()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();
        host.Probe.ThrowOnEveryCall = new HttpRequestException("RetrievePrincipalAccess unavailable");

        var response = await host.SendAsync(Link(ProjectId, MatterId));

        await ShouldBeTheUniformNotFound(response);
        host.User.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task BothRecordsAreDecidedAsTheCaller_WithTheCallersOwnToken_BeforeTheWrite()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();

        var response = await host.SendAsync(Link(ProjectId, MatterId));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        host.Probe.RightsCalls.Should().Equal(
            (ChildRecordEndpoints.ProjectEntitySet, ProjectId, true),
            (ChildRecordEndpoints.MatterEntitySet, MatterId, true));
        host.User.Requests.Should().ContainSingle().Which.Method.Should().Be("POST");
    }

    [Fact]
    public void TheTwoOperations_CostReadAndAppendOnBothSidesOfTheSymmetricNtoN()
    {
        OperationAccessPolicy.GetRequiredRights(ChildRecordEndpoints.LinkProjectOperation).Should().Be(AccessRights.Read | AccessRights.Append);
        OperationAccessPolicy.GetRequiredRights(ChildRecordEndpoints.LinkMatterOperation).Should().Be(AccessRights.Read | AccessRights.Append);
    }

    private static async Task ShouldBeTheUniformNotFound(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        json["reasonCode"]!.GetValue<string>().Should().Be("sdap.access.deny.record_unavailable");
        json.ToJsonString().Should().NotContain(ProjectId.ToString("D")).And.NotContain(MatterId.ToString("D"));
    }

    private static async Task ShouldBeTheInsufficientRights403(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        json["reasonCode"]!.GetValue<string>().Should().Be("sdap.access.deny.insufficient_rights");
        json.ToJsonString().Should().NotContain(ProjectId.ToString("D")).And.NotContain(MatterId.ToString("D"));
    }
}

/// <summary>
/// The caller's Dataverse client for the link route (the <see cref="IDataverseUserClient"/> module boundary): records every request and
/// answers the <c>$ref</c> POST with <see cref="PostAnswer"/> and the link read-back with <see cref="Linked"/>.
/// </summary>
internal sealed class LinkUserClient : IDataverseUserClient
{
    public sealed record Request(string Method, string Path, string? Body);

    private readonly List<Request> _requests = new();

    public IReadOnlyList<Request> Requests
    {
        get
        {
            lock (_requests)
            {
                return _requests.ToList();
            }
        }
    }

    /// <summary>The answer to the <c>$ref</c> POST. Default: 204.</summary>
    public DataverseUserResponse PostAnswer { get; set; } = DataverseUserResponse.Ok(204, null);

    /// <summary>Whether the read-back finds the pair linked (it answers 200 with one row, or none).</summary>
    public bool Linked { get; set; }

    /// <summary>When set, the read-back answers this failure instead.</summary>
    public DataverseUserResponse? ReadFailure { get; set; }

    private void Record(string method, string path, string? body)
    {
        lock (_requests)
        {
            _requests.Add(new Request(method, path, body));
        }
    }

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        Record("GET", relativePath, null);
        if (ReadFailure is { } failure)
            return Task.FromResult(failure);

        var rows = Linked ? $"[{{\"sprk_matterid\":\"{ProjectMatterAssociateAuthTests.MatterId:D}\"}}]" : "[]";
        using var doc = JsonDocument.Parse($"{{\"value\":{rows}}}");
        return Task.FromResult(DataverseUserResponse.Ok(200, doc.RootElement.Clone()));
    }

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken)
    {
        Record("POST", absoluteApiPath, jsonBody);
        return Task.FromResult(PostAnswer);
    }

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
        PostAsync(absoluteApiPath, jsonBody, cancellationToken);

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken)
    {
        Record("PATCH", relativePath, jsonBody);
        return Task.FromResult(DataverseUserResponse.Fail(500, "unexpected", "the link route never PATCHes"));
    }

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken)
    {
        Record("DELETE", relativePath, null);
        return Task.FromResult(DataverseUserResponse.Fail(500, "unexpected", "the link route never DELETEs"));
    }
}

/// <summary>
/// A test host over the REAL <c>MapChildRecordEndpoints</c> for the link route: the events suite's test authentication and recording
/// probe, <see cref="LinkUserClient"/> as the caller's Dataverse client, a strict app-only <see cref="IGenericEntityService"/> with no
/// setup (any app-only call fails the request), and every log entry captured.
/// </summary>
internal sealed class ProjectMatterLinkHost : IAsyncDisposable
{
    internal const string EnvironmentUrl = "https://org028.crm.dynamics.com";

    private WebApplication? _app;
    private HttpClient? _client;

    public EventEndpointsAuthorizationContractTests.RecordingProbe Probe { get; } = new();

    public LinkUserClient User { get; } = new();

    public Mock<IGenericEntityService> AppOnly { get; } = new(MockBehavior.Strict);

    public CapturingLogs Logs { get; } = new();

    public void GrantBoth()
    {
        Probe.Grant(ChildRecordEndpoints.ProjectEntitySet, ProjectMatterAssociateAuthTests.ProjectId, AccessRights.Read | AccessRights.Append);
        Probe.Grant(ChildRecordEndpoints.MatterEntitySet, ProjectMatterAssociateAuthTests.MatterId, AccessRights.Read | AccessRights.Append);
    }

    public static async Task<ProjectMatterLinkHost> StartAsync()
    {
        var host = new ProjectMatterLinkHost();
        await host.InitializeAsync();
        return host;
    }

    private async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        builder.Logging.AddProvider(Logs);

        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = EventsAuthzTestAuthHandler.SchemeName;
                o.DefaultChallengeScheme = EventsAuthzTestAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, EventsAuthzTestAuthHandler>(EventsAuthzTestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(opt =>
            opt.AddPolicy("dataverse-query", _ => RateLimitPartition.GetNoLimiter("dataverse-query-test")));

        builder.Services.AddSingleton<CallerRecordAccessProbe>(Probe);
        builder.Services.AddSingleton<IDataverseUserClient>(User);
        builder.Services.AddSingleton(AppOnly.Object);
        builder.Services.AddSingleton<IOptions<DataverseOptions>>(Options.Create(new DataverseOptions { EnvironmentUrl = EnvironmentUrl + "/" }));

        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.UseRateLimiter();

        _app.MapChildRecordEndpoints();

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, bool authenticated = true)
    {
        if (authenticated)
        {
            request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        }

        return _client!.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
