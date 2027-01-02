using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.Auth.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.ExternalAccess;

/// <summary>
/// The group filter of the external surface (<see cref="CallerPrincipalAuthorizationFilterExtensions"/>), asked directly: which root types
/// it has composed for a request, and its answer when the handler reads one that was not (#4817, rule 3).
/// </summary>
/// <remarks>
/// The route-level tests of the same filter are contract tests, which the nightly mutation run does not select (alert #1821). The filter,
/// the declaration and the endpoint are real; only the resolver that names the caller is stated.
/// </remarks>
[Trait("category", "security-auth")]
public sealed class CallerPrincipalAuthorizationFilterTests
{
    private readonly RecordingResolver _resolver = new();
    private readonly CollectingLoggerProvider _logs = new();

    [Fact]
    public async Task A_route_that_declares_its_root_types_has_only_those_composed()
    {
        var declared = RootTypesNeeded.None;

        var (status, _) = await SendAsync(() => Results.Ok(), RootTypesReadMetadata.ForRoute(declared));

        status.Should().Be(StatusCodes.Status200OK);
        _resolver.Asked.Should().ContainSingle().Which.Should().BeSameAs(declared);
    }

    [Fact]
    public async Task A_route_that_declares_nothing_has_all_root_types_composed()
    {
        var (status, _) = await SendAsync(() => Results.Ok());

        status.Should().Be(StatusCodes.Status200OK);
        _resolver.Asked.Should().ContainSingle().Which.Should().BeSameAs(RootTypesNeeded.All);
    }

    [Fact]
    public async Task A_handler_that_reads_a_root_type_it_did_not_declare_gets_the_500_with_its_code_and_the_error_is_logged()
    {
        var fault = new RootTypeNotComposedException("MatterAccess", ExternalRootTypes.None);

        var (status, body) = await SendAsync(() => throw fault, RootTypesReadMetadata.ForRoute(RootTypesNeeded.None));

        status.Should().Be(StatusCodes.Status500InternalServerError);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("title").GetString().Should().Be("Internal Server Error");
        problem.RootElement.GetProperty("detail").GetString().Should().Be("An unexpected error occurred.");
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be("EXT_SCOPE_NOT_COMPOSED");
        body.Should().NotContain("MatterAccess", "what was read is for the log, not for the caller");

        var logged = _logs.Entries.Where(e => e.Category == typeof(CallerPrincipalAuthorizationFilterExtensions).FullName)
            .Should().ContainSingle().Subject;
        logged.Level.Should().Be(LogLevel.Error);
        logged.Message.Should().Be("[CALLER] the route under test read a root type it does not declare; the request fails (#4817).");
    }

    private async Task<(int Status, string Body)> SendAsync(Func<IResult> handler, RootTypesReadMetadata? declaration = null)
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        var route = app.MapGet("/under-test", handler).WithDisplayName("the route under test").AddCallerPrincipalAuthorizationFilter();
        if (declaration is not null)
        {
            route.WithMetadata(declaration);
        }

        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).Should().ContainSingle().Subject;
        var body = new MemoryStream();
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(_logs))
                .AddSingleton<ICallerPrincipalResolver>(_resolver)
                .BuildServiceProvider(),
        };
        http.Response.Body = body;
        http.SetEndpoint(endpoint);

        await endpoint.RequestDelegate!(http);

        return (http.Response.StatusCode, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    /// <summary>Resolves every request to one contact and records which root types it was asked to compose.</summary>
    private sealed class RecordingResolver : ICallerPrincipalResolver
    {
        public List<RootTypesNeeded> Asked { get; } = [];

        public Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct) =>
            throw new InvalidOperationException("the filter states the root types it needs");

        public Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct, RootTypesNeeded rootTypes)
        {
            Asked.Add(rootTypes);
            return Task.FromResult(CallerPrincipalResolution.Resolved(new CallerPrincipal
            {
                Plane = CallerPrincipalPlane.CiamContact,
                ContactId = Guid.NewGuid(),
                ProjectAccess = Array.Empty<CallerProjectAccess>(),
                MatterAccess = new Dictionary<Guid, AccessRights>(),
            }));
        }
    }
}
