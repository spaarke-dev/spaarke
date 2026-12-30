using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Xunit;

namespace Sprk.Bff.Api.Tests.Filters;

/// <summary>
/// What <see cref="OwnerAnswersAuthorizationFilter"/> says and logs when it refuses, what it asks Dataverse, and which faults it answers
/// (#1821). Who is admitted is <c>OwnerAnswersRouteAuthTests</c>' subject, on the route. Also the application the rate policy counts a request
/// under, before the filter runs.
/// </summary>
public class OwnerAnswersAuthorizationFilterTests
{
    private const string Tenant = "10000000-0000-4000-8000-0000000000aa";
    private const string Client = "20000000-0000-4000-8000-0000000000cc";
    private const string TraceId = "trace-4e2";
    private static readonly Guid ObjectId = Guid.Parse("30000000-0000-4000-8000-000000000001");
    private static readonly Guid SystemUser = Guid.Parse("30000000-0000-4000-8000-000000000002");

    private readonly List<QueryExpression> _queries = [];
    private readonly List<(LogLevel Level, string Message)> _log = [];
    private readonly CancellationTokenSource _request = new();
    private Func<EntityCollection> _users = () => new([new Entity("systemuser", SystemUser) { ["isdisabled"] = false, ["applicationid"] = Guid.NewGuid() }]);
    private bool _routeRan;

    [Fact]
    public async Task TheApplicationUser_IsAskedForByObjectId_WithTheColumnsThatDecide_AndNoMoreThanTwo()
    {
        (await RunAsync(Token())).Should().Be("ran");

        var query = _queries.Should().ContainSingle().Subject;
        query.EntityName.Should().Be("systemuser");
        query.ColumnSet.Columns.Should().BeEquivalentTo("isdisabled", "applicationid");
        query.TopCount.Should().Be(2, "a second user with the object id must be seen");
        var condition = query.Criteria.Conditions.Should().ContainSingle().Subject;
        condition.AttributeName.Should().Be("azureactivedirectoryobjectid");
        condition.Values.Should().Equal(ObjectId);
        _log.Should().BeEmpty();
    }

    [Fact]
    public async Task NoSignedInCaller_IsThe401()
    {
        var problem = Refused(await RunAsync(new ClaimsPrincipal(new ClaimsIdentity())), StatusCodes.Status401Unauthorized);

        problem.Title.Should().Be("Unauthorized");
        problem.Detail.Should().Be("An application token for this API is required.");
        problem.Extensions["reasonCode"].Should().Be("sdap.access.deny.unauthenticated");
        problem.Extensions["traceId"].Should().Be(TraceId);
        _queries.Should().BeEmpty();
    }

    [Fact]
    public async Task ATokenWithoutTheRole_IsThe403ThatNamesTheRole_AndIsLogged()
    {
        var problem = Refused(await RunAsync(Token(role: "Another.Role")), StatusCodes.Status403Forbidden);

        problem.Detail.Should().Be("Only an application holding the 'Onboarding.OwnerAnswers' role may call this endpoint.");
        problem.Extensions["reasonCode"].Should().Be("sdap.access.deny.owner_answers_role");
        _log.Should().Equal((LogLevel.Warning, $"Owner answers denied (sdap.access.deny.owner_answers_role): caller oid={ObjectId}"));
        _queries.Should().BeEmpty();
    }

    [Fact]
    public async Task AnIdentityThatIsNoApplicationUser_IsThe403ThatSaysSo_AndIsLogged()
    {
        _users = () => new EntityCollection();

        var problem = Refused(await RunAsync(Token()), StatusCodes.Status403Forbidden);

        problem.Detail.Should().Be("The calling application is not one enabled application user of this environment.");
        problem.Extensions["reasonCode"].Should().Be("sdap.access.deny.owner_answers_identity");
        _log.Should().Equal((LogLevel.Warning, $"Owner answers denied (sdap.access.deny.owner_answers_identity): caller oid={ObjectId}"));
    }

    /// <summary>A cancellation the caller did not ask for is a time-out of the read; any fault is the 503 once the caller is gone, too.</summary>
    [Theory]
    [InlineData(typeof(InvalidOperationException), false)]
    [InlineData(typeof(InvalidOperationException), true)]
    [InlineData(typeof(OperationCanceledException), false)]
    public async Task AReadThatFails_IsTheRetryable503_AndIsLogged(Type fault, bool callerIsGone)
    {
        _users = () =>
        {
            if (callerIsGone) _request.Cancel();
            throw (Exception)Activator.CreateInstance(fault)!;
        };

        var problem = Refused(await RunAsync(Token()), StatusCodes.Status503ServiceUnavailable);

        problem.Title.Should().Be("Service Unavailable");
        problem.Detail.Should().Be("The owners cannot be answered right now. Try again.");
        problem.Extensions["errorCode"].Should().Be("ONBOARDING_OWNER_ANSWERS_UNAVAILABLE");
        problem.Extensions["correlationId"].Should().Be(TraceId);
        _log.Should().Equal((LogLevel.Error, $"Owner answers unavailable: the user of oid={ObjectId} could not be read ({fault.Name})"));
    }

    [Fact]
    public async Task ACancelledRequest_StaysCancelled()
    {
        _users = () =>
        {
            _request.Cancel();
            throw new OperationCanceledException(_request.Token);
        };

        var act = () => RunAsync(Token());

        await act.Should().ThrowAsync<OperationCanceledException>();
        _routeRan.Should().BeFalse();
        _log.Should().BeEmpty();
    }

    // ── The application the "job-submission" rate policy counts the request under ──

    [Theory]
    [InlineData("appid", " AbC-1 ", null, null, "abc-1")]
    [InlineData("azp", "AbC-2", null, null, "abc-2")]
    [InlineData("appid", "first", "azp", "second", "first")]
    public void AnAdmittedTokenOnAnAnswerRoute_IsCountedUnderItsApplication(
        string claim, string value, string? otherClaim, string? otherValue, string expected)
    {
        var user = Token();
        ((ClaimsIdentity)user.Identity!).AddClaim(new Claim(claim, value));
        if (otherClaim is not null)
            ((ClaimsIdentity)user.Identity!).AddClaim(new Claim(otherClaim, otherValue!));

        ApplicationCounted(user, AnswerRoute()).Should().Be(expected);
    }

    [Theory]
    [InlineData("another route")]
    [InlineData("no route")]
    [InlineData("not signed in")]
    [InlineData("no application id")]
    [InlineData("a blank application id")]
    [InlineData("another role")]
    public void AnyOtherRequest_IsCountedUnderNoApplication(string request)
    {
        var claims = Token(request == "another role" ? "Another.Role" : OwnerAnswersAuthorizationFilter.AppRoleValue).Claims.ToList();
        if (request != "no application id")
            claims.Add(new Claim("appid", request == "a blank application id" ? " " : "app-1"));
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, request == "not signed in" ? null : "test"));
        var endpoint = request switch { "another route" => new Endpoint(null, EndpointMetadataCollection.Empty, null), "no route" => null, _ => AnswerRoute() };

        ApplicationCounted(user, endpoint).Should().BeNull();
    }

    /// <summary>A route the filter's own extension is attached to, which is what marks it.</summary>
    private static Endpoint AnswerRoute()
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        app.MapPost("/answers", () => { }).AddOwnerAnswersAuthorizationFilter();
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).Should().ContainSingle().Subject;
    }

    private static string? ApplicationCounted(ClaimsPrincipal user, Endpoint? endpoint)
    {
        var http = new DefaultHttpContext
        {
            User = user,
            RequestServices = new ServiceCollection().AddSingleton<IConfiguration>(Configuration()).BuildServiceProvider(),
        };
        http.SetEndpoint(endpoint);
        return OwnerAnswersAuthorizationFilter.ImportApplicationOf(http);
    }

    private static IConfigurationRoot Configuration() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["AzureAd:TenantId"] = Tenant, ["AzureAd:ClientId"] = Client }).Build();

    private static ClaimsPrincipal Token(string role = OwnerAnswersAuthorizationFilter.AppRoleValue) => new(new ClaimsIdentity(
        [new("oid", ObjectId.ToString()), new("tid", Tenant), new("aud", Client), new("idtyp", "app"), new("roles", role)], "test"));

    private Microsoft.AspNetCore.Mvc.ProblemDetails Refused(object? result, int status)
    {
        _routeRan.Should().BeFalse();
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject.ProblemDetails;
        problem.Status.Should().Be(status);
        return problem;
    }

    private async Task<object?> RunAsync(ClaimsPrincipal user)
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                _queries.Add(query);
                return Task.FromResult(_users());
            });
        var http = new DefaultHttpContext { User = user, TraceIdentifier = TraceId, RequestAborted = _request.Token };

        return await new OwnerAnswersAuthorizationFilter(dataverse.Object, Configuration(), new CapturingLog(_log)).InvokeAsync(
            new DefaultEndpointFilterInvocationContext(http), _ => { _routeRan = true; return ValueTask.FromResult<object?>("ran"); });
    }

    private sealed class CapturingLog(List<(LogLevel, string)> entries) : ILogger<OwnerAnswersAuthorizationFilter>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            entries.Add((logLevel, formatter(state, exception)));
    }
}
