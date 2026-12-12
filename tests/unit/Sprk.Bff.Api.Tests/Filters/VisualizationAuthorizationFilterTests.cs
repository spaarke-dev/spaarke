using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Visualization;
using Xunit;

namespace Sprk.Bff.Api.Tests.Filters;

/// <summary>
/// <see cref="VisualizationAuthorizationFilter"/> at its seams: the ProblemDetails a caller receives for each refusal, what the
/// filter logs when the handler or the access check throws, which route shape reads a document id, and the guards of
/// <see cref="VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(HttpContext?, Guid, VisualizationQueryParameters?, Func{Guid, VisualizationOptions, CancellationToken, Task{DocumentGraphResponse}}, CancellationToken)"/>.
/// The route-level behaviour over a real host is pinned by <c>VisualizationAuthorizationSharedMethodTests</c> and
/// <c>VisualizationRowAuthorizationContractTests</c>; these cases pin the details those leave unasserted (#1821).
/// </summary>
public class VisualizationAuthorizationFilterTests
{
    private const string CallerOid = "6f0c1a52-0000-4000-8000-000000001821";
    private const string TenantId = "7a1d0000-0000-4000-8000-000000001821";
    private static readonly Guid DocumentId = Guid.Parse("18210000-0000-4000-8000-000000000001");

    private const string Rfc7235Unauthorized = "https://tools.ietf.org/html/rfc7235#section-3.1";
    private const string Rfc7231BadRequest = "https://tools.ietf.org/html/rfc7231#section-6.5.1";
    private const string Rfc7231Forbidden = "https://tools.ietf.org/html/rfc7231#section-6.5.3";
    private const string Rfc7231ServerError = "https://tools.ietf.org/html/rfc7231#section-6.6.1";

    // ══ Request shape ═══════════════════════════════════════════════════════════════════════════════════════════════

    private static ClaimsPrincipal Caller(bool withOid = true, bool withTenant = true)
    {
        var claims = new List<Claim>();
        if (withOid)
        {
            claims.Add(new Claim("oid", CallerOid));
        }

        if (withTenant)
        {
            claims.Add(new Claim("tid", TenantId));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
    }

    private static DefaultHttpContext Http(bool withOid = true, bool withToken = true, IServiceProvider? services = null)
    {
        var http = new DefaultHttpContext { User = Caller(withOid) };
        if (withToken)
        {
            http.Request.Headers.Authorization = "Bearer caller-token";
        }

        if (services is not null)
        {
            http.RequestServices = services;
        }

        return http;
    }

    private static Mock<IAiAuthorizationService> Authorizer(AuthorizationResult result)
    {
        var mock = new Mock<IAiAuthorizationService>();
        mock.Setup(a => a.AuthorizeAsync(
                It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        return mock;
    }

    private static Mock<IAiAuthorizationService> ThrowingAuthorizer(Exception exception)
    {
        var mock = new Mock<IAiAuthorizationService>();
        mock.Setup(a => a.AuthorizeAsync(
                It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(exception);
        return mock;
    }

    private static EndpointFilterInvocationContext ContextFor(HttpContext http, Guid? documentId = null)
    {
        if (documentId is { } id)
        {
            http.Request.RouteValues["documentId"] = id.ToString();
        }

        return EndpointFilterInvocationContext.Create(http);
    }

    private static EndpointFilterDelegate Next(Func<ValueTask<object?>> handler) => _ => handler();

    private static EndpointFilterDelegate HandlerOk() => Next(() => ValueTask.FromResult<object?>("handler"));

    private static ProblemDetails ProblemOf(object? result, int expectedStatus)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(expectedStatus);
        return problem.ProblemDetails;
    }

    private static VisualizationAuthorizationFilter SourceFilter(IAiAuthorizationService authorization, ILogger<VisualizationAuthorizationFilter>? logger = null) =>
        new(authorization, logger, VisualizationAuthorizationSubject.SourceDocument);

    // ══ ProblemDetails a caller receives ════════════════════════════════════════════════════════════════════════════

    [Fact(DisplayName = "No caller oid: 401 Unauthorized with the RFC 7235 type and the identity detail")]
    public async Task NoCallerOid_Is401WithUnauthorizedTitleAndType()
    {
        var filter = SourceFilter(Authorizer(AuthorizationResult.Authorized([DocumentId])).Object);

        var result = await filter.InvokeAsync(ContextFor(Http(withOid: false), DocumentId), HandlerOk());

        var problem = ProblemOf(result, 401);
        problem.Title.Should().Be("Unauthorized");
        problem.Type.Should().Be(Rfc7235Unauthorized);
        problem.Detail.Should().Be("User identity not found");
    }

    [Fact(DisplayName = "No bearer token: 401 Unauthorized naming the missing credential, not a silent deny")]
    public async Task NoBearerToken_Is401WithTheMissingCredentialDetail()
    {
        var authorizer = Authorizer(AuthorizationResult.Authorized([DocumentId]));
        var filter = SourceFilter(authorizer.Object);

        var result = await filter.InvokeAsync(ContextFor(Http(withToken: false), DocumentId), HandlerOk());

        var problem = ProblemOf(result, 401);
        problem.Title.Should().Be("Unauthorized");
        problem.Type.Should().Be(Rfc7235Unauthorized);
        problem.Detail.Should().Be("A caller bearer token is required to evaluate access.");
        authorizer.Verify(
            a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Never, "access is never evaluated app-only");
    }

    [Fact(DisplayName = "No document id on the request: 400 Bad Request with the RFC 7231 type and the identifier detail")]
    public async Task NoDocumentId_Is400WithBadRequestTitleAndType()
    {
        var authorizer = Authorizer(AuthorizationResult.Authorized([DocumentId]));
        var filter = SourceFilter(authorizer.Object);

        var result = await filter.InvokeAsync(ContextFor(Http()), HandlerOk());

        var problem = ProblemOf(result, 400);
        problem.Title.Should().Be("Bad Request");
        problem.Type.Should().Be(Rfc7231BadRequest);
        problem.Detail.Should().Be("Document identifier not found or invalid in request");
        authorizer.Verify(
            a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName = "Access denied with a reason: 403 Forbidden carries the authorization service's own reason")]
    public async Task AccessDenied_Is403WithTheServicesReason()
    {
        var filter = SourceFilter(Authorizer(AuthorizationResult.Denied("Caller lacks Read on the source document")).Object);

        var result = await filter.InvokeAsync(ContextFor(Http(), DocumentId), HandlerOk());

        var problem = ProblemOf(result, 403);
        problem.Title.Should().Be("Forbidden");
        problem.Type.Should().Be(Rfc7231Forbidden);
        problem.Detail.Should().Be("Caller lacks Read on the source document");
    }

    [Fact(DisplayName = "Access denied with no reason: 403 Forbidden falls back to the generic document detail")]
    public async Task AccessDeniedWithoutReason_Is403WithTheFallbackDetail()
    {
        var filter = SourceFilter(Authorizer(new AuthorizationResult(false, null, [])).Object);

        var result = await filter.InvokeAsync(ContextFor(Http(), DocumentId), HandlerOk());

        var problem = ProblemOf(result, 403);
        problem.Title.Should().Be("Forbidden");
        problem.Detail.Should().Be("Access denied to document");
    }

    [Fact(DisplayName = "Access check throws: 500 Internal Server Error with the RFC 7231 type, and the exception is logged with its ids")]
    public async Task AccessCheckThrows_Is500AndLogsTheException()
    {
        var failure = new InvalidOperationException("dataverse unreachable");
        var logger = new CapturedLogger<VisualizationAuthorizationFilter>();
        var filter = SourceFilter(ThrowingAuthorizer(failure).Object, logger);

        var result = await filter.InvokeAsync(ContextFor(Http(), DocumentId), HandlerOk());

        var problem = ProblemOf(result, 500);
        problem.Title.Should().Be("Internal Server Error");
        problem.Type.Should().Be(Rfc7231ServerError);
        problem.Detail.Should().Be("Authorization check failed");

        var entry = logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Subject;
        entry.Exception.Should().BeSameAs(failure);
        entry.Message.Should().Contain("Authorization check failed with exception");
        entry.Message.Should().Contain($"DocumentId={DocumentId}");
        entry.Message.Should().Contain($"UserId={CallerOid}");
    }

    // ══ The handler runs inside the document route's try, and outside the content route's ═══════════════════════════

    [Fact(DisplayName = "Document route: an exception escaping the handler answers 500 and is logged with the exception, document and caller")]
    public async Task DocumentRoute_HandlerThrows_Is500AndLogged()
    {
        var failure = new InvalidOperationException("handler blew up");
        var logger = new CapturedLogger<VisualizationAuthorizationFilter>();
        var filter = SourceFilter(Authorizer(AuthorizationResult.Authorized([DocumentId])).Object, logger);

        var result = await filter.InvokeAsync(
            ContextFor(Http(), DocumentId),
            Next(() => throw failure));

        var problem = ProblemOf(result, 500);
        problem.Title.Should().Be("Internal Server Error");
        problem.Detail.Should().Be("Authorization check failed");

        var entry = logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Subject;
        entry.Exception.Should().BeSameAs(failure, "the log entry carries the exception, not just its text");
        entry.Message.Should().Contain("[VISUALIZATION-AUTH] Authorization check failed with exception");
        entry.Message.Should().Contain($"DocumentId={DocumentId}");
        entry.Message.Should().Contain($"UserId={CallerOid}");
    }

    [Fact(DisplayName = "Document route: the handler's own answer is passed through untouched")]
    public async Task DocumentRoute_HandlerSucceeds_ReturnsTheHandlersAnswer()
    {
        var http = Http();
        var filter = SourceFilter(Authorizer(AuthorizationResult.Authorized([DocumentId])).Object);

        var result = await filter.InvokeAsync(ContextFor(http, DocumentId), HandlerOk());

        result.Should().Be("handler");
        http.Items[VisualizationAuthorization.HttpContextItemsKey].Should().BeOfType<VisualizationAuthorization>()
            .Which.Should().Match<VisualizationAuthorization>(a =>
                a.RequiresPerRowDocumentAuthorization && a.Subject == VisualizationAuthorizationSubject.SourceDocument);
    }

    [Fact(DisplayName = "Content route: an exception from the handler is NOT caught here; it reaches the global handler")]
    public async Task ContentRoute_HandlerThrows_PropagatesUncaught()
    {
        var failure = new InvalidOperationException("handler blew up");
        var logger = new CapturedLogger<VisualizationAuthorizationFilter>();
        var filter = new VisualizationAuthorizationFilter(
            Authorizer(AuthorizationResult.Authorized([DocumentId])).Object, logger, VisualizationAuthorizationSubject.UploadedContent);

        var act = async () => await filter.InvokeAsync(ContextFor(Http()), Next(() => throw failure));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
    }

    [Fact(DisplayName = "Content route: publishes the per-row obligation, reaches the handler and never reads a document id off the request")]
    public async Task ContentRoute_Allowed_PublishesObligationWithoutReadingADocumentId()
    {
        var http = Http();
        var context = new ArgumentsTrackingContext(http);
        var authorizer = Authorizer(AuthorizationResult.Authorized([DocumentId]));
        var filter = new VisualizationAuthorizationFilter(authorizer.Object, null, VisualizationAuthorizationSubject.UploadedContent);

        var result = await filter.InvokeAsync(context, HandlerOk());

        result.Should().Be("handler");
        context.ArgumentsReads.Should().Be(0, "an upload has no stored document to name, so no id is looked for on the request");
        http.Items[VisualizationAuthorization.HttpContextItemsKey].Should().BeOfType<VisualizationAuthorization>()
            .Which.Should().Match<VisualizationAuthorization>(a =>
                a.RequiresPerRowDocumentAuthorization && a.Subject == VisualizationAuthorizationSubject.UploadedContent);
        authorizer.Verify(
            a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Never, "nothing is stored yet to authorize against");
    }

    [Fact(DisplayName = "Document route: a document id bound as an endpoint argument is found where the request carries no route value")]
    public async Task DocumentRoute_ReadsTheIdFromTheEndpointArguments()
    {
        var http = Http();
        var context = new ArgumentsTrackingContext(http, DocumentId);
        var authorizer = Authorizer(AuthorizationResult.Authorized([DocumentId]));
        var filter = SourceFilter(authorizer.Object);

        var result = await filter.InvokeAsync(context, HandlerOk());

        result.Should().Be("handler");
        context.ArgumentsReads.Should().BeGreaterThan(0);
        authorizer.Verify(
            a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.Is<IReadOnlyList<Guid>>(ids => ids.Single() == DocumentId), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ══ GetRelatedDocumentsAsCallerAsync ════════════════════════════════════════════════════════════════════════════

    private static Task<DocumentGraphResponse> NoNeighbours(Guid id, VisualizationOptions options, CancellationToken ct) =>
        Task.FromResult(new DocumentGraphResponse());

    private static IServiceProvider Services(IAiAuthorizationService authorization, ILogger<VisualizationAuthorizationFilter>? logger = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(authorization);
        if (logger is not null)
        {
            services.AddSingleton(logger);
        }

        return services.BuildServiceProvider();
    }

    [Fact(DisplayName = "Shared method: a null search delegate throws ArgumentNullException before anything else is decided")]
    public async Task SharedMethod_NullFindRelated_Throws()
    {
        // A null context would otherwise answer UserContextRequired; the guard must come first.
        var act = async () => await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            httpContext: null, DocumentId, query: null, findRelated: null!, CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentNullException>()).Which.ParamName.Should().Be("findRelated");
    }

    [Fact(DisplayName = "Shared method: a principal whose identities are all unauthenticated is UserContextRequired")]
    public async Task SharedMethod_NoAuthenticatedIdentity_IsUserContextRequired()
    {
        var authorizer = Authorizer(AuthorizationResult.Authorized([DocumentId]));
        var http = Http(services: Services(authorizer.Object));
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", CallerOid), new Claim("tid", TenantId)])); // no auth type: unauthenticated

        var access = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            http, DocumentId, query: null, NoNeighbours, CancellationToken.None);

        access.Outcome.Should().Be(VisualizationAccessOutcome.UserContextRequired);
    }

    [Fact(DisplayName = "Shared method: one authenticated identity among unauthenticated ones is an authenticated caller")]
    public async Task SharedMethod_AuthenticatedIdentityAmongUnauthenticatedOnes_IsAuthenticated()
    {
        var authorizer = Authorizer(AuthorizationResult.Authorized([DocumentId]));
        var http = Http(services: Services(authorizer.Object));
        var anonymous = new ClaimsIdentity(); // IsAuthenticated == false
        var authenticated = new ClaimsIdentity([new Claim("oid", CallerOid), new Claim("tid", TenantId)], "Test");
        http.User = new ClaimsPrincipal([anonymous, authenticated]);

        var access = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            http, DocumentId, query: null, NoNeighbours, CancellationToken.None);

        access.Outcome.Should().Be(VisualizationAccessOutcome.Allowed,
            "any authenticated identity makes the caller authenticated; requiring all of them would refuse a multi-identity principal");
    }

    [Fact(DisplayName = "Shared method: a missing bearer token is refused with the token detail")]
    public async Task SharedMethod_NoToken_IsMissingCallerTokenWithDetail()
    {
        var http = Http(withToken: false, services: Services(Authorizer(AuthorizationResult.Authorized([DocumentId])).Object));

        var access = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            http, DocumentId, query: null, NoNeighbours, CancellationToken.None);

        access.Outcome.Should().Be(VisualizationAccessOutcome.MissingCallerToken);
        access.Detail.Should().Be("A caller bearer token is required to evaluate access.");
    }

    [Fact(DisplayName = "Shared method: an empty document id is refused with the identifier detail")]
    public async Task SharedMethod_EmptyDocumentId_IsInvalidDocumentIdWithDetail()
    {
        var http = Http(services: Services(Authorizer(AuthorizationResult.Authorized([DocumentId])).Object));

        var access = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            http, Guid.Empty, query: null, NoNeighbours, CancellationToken.None);

        access.Outcome.Should().Be(VisualizationAccessOutcome.InvalidDocumentId);
        access.Detail.Should().Be("Document identifier not found or invalid in request");
    }

    [Fact(DisplayName = "Shared method: a denial carries the service's reason, or the generic detail when it gives none")]
    public async Task SharedMethod_Denied_CarriesReasonOrFallback()
    {
        var withReason = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            Http(services: Services(Authorizer(AuthorizationResult.Denied("no Read on the source")).Object)),
            DocumentId, query: null, NoNeighbours, CancellationToken.None);
        var withoutReason = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            Http(services: Services(Authorizer(new AuthorizationResult(false, null, [])).Object)),
            DocumentId, query: null, NoNeighbours, CancellationToken.None);

        withReason.Outcome.Should().Be(VisualizationAccessOutcome.DocumentAccessDenied);
        withReason.Detail.Should().Be("no Read on the source");
        withoutReason.Outcome.Should().Be(VisualizationAccessOutcome.DocumentAccessDenied);
        withoutReason.Detail.Should().Be("Access denied to document");
    }

    [Fact(DisplayName = "Shared method: the search logs through the logger the request's services supply")]
    public async Task SharedMethod_UsesTheSuppliedLogger()
    {
        var logger = new CapturedLogger<VisualizationAuthorizationFilter>();
        var http = Http(services: Services(Authorizer(AuthorizationResult.Authorized([DocumentId])).Object, logger));

        var access = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            http, DocumentId, query: null, NoNeighbours, CancellationToken.None);

        access.Outcome.Should().Be(VisualizationAccessOutcome.Allowed);
        logger.Entries.Should().Contain(
            e => e.Level == LogLevel.Information && e.Message.Contains("[VISUALIZATION] Getting related documents"),
            "the result phase writes to the same logger as the request phase, not to a null sink");
        logger.Entries.Should().Contain(
            e => e.Level == LogLevel.Information && e.Message.Contains("[VISUALIZATION] Found related documents"));
    }

    [Fact(DisplayName = "Shared method: with no logger registered the search still completes")]
    public async Task SharedMethod_NoLoggerRegistered_StillCompletes()
    {
        var http = Http(services: Services(Authorizer(AuthorizationResult.Authorized([DocumentId])).Object));

        var access = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            http, DocumentId, query: null, NoNeighbours, CancellationToken.None);

        access.Outcome.Should().Be(VisualizationAccessOutcome.Allowed);
    }

    // ══ Doubles ═════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>An invocation context that counts reads of <see cref="Arguments"/>, to show which routes look for an id there.</summary>
    private sealed class ArgumentsTrackingContext(HttpContext httpContext, params object?[] arguments) : EndpointFilterInvocationContext
    {
        private readonly List<object?> _arguments = [.. arguments];

        public int ArgumentsReads { get; private set; }

        public override HttpContext HttpContext { get; } = httpContext;

        public override IList<object?> Arguments
        {
            get
            {
                ArgumentsReads++;
                return _arguments;
            }
        }

        public override T GetArgument<T>(int index) => (T)_arguments[index]!;
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    /// <summary>Records every entry so a test can assert the level, the rendered message and the attached exception.</summary>
    private sealed class CapturedLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
    }
}
