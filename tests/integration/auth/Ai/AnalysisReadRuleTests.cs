using System.Security.Claims;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Ai;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>
/// The analysis-read rule of <see cref="AnalysisAuthorizationFilter"/>, asked directly: who may read an analysis, and how a route
/// answers when a read failed (the uniform 404, or the retryable 503 where the route sets <c>faultIsUnavailable</c>).
/// </summary>
/// <remarks>
/// The route-level tests of the same rule are contract tests, which the nightly mutation run does not select (alert #1821). The
/// real evaluator, rules and narrowing run here; only the app-only row read, the caller's rights and the caller's identity are stated.
/// </remarks>
[Trait("category", "security-auth")]
public sealed class AnalysisReadRuleTests
{
    private const string MatterSet = "sprk_matters";
    private const string ServiceRequestSet = "sprk_servicerequests";
    private const string UnavailableDetail = "The request could not be completed right now. Try again shortly.";

    private readonly Guid _analysisId = Guid.NewGuid();
    private readonly PlaybookRouteAuthorizationContractTests.RecordingAccessDataSource _access = new();
    private readonly PlaybookRouteAuthorizationContractTests.RecordingSystemUserProbe _probe = new();
    private readonly Mock<IGenericEntityService> _rows = new();
    private readonly CollectingLoggerProvider _logs = new();
    private NarrowingCallerMode _caller = NarrowingCallerMode.Internal;
    private bool _probeRegistered = true;
    private bool _handlerRan;

    // ── who may read ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Read_on_the_parent_record_reaches_the_handler(bool faultIsUnavailable)
    {
        AnalysisOnAMatter(readable: true);

        await InvokeAsync(faultIsUnavailable);

        _handlerRan.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_Read_on_the_parent_record_is_the_uniform_404(bool faultIsUnavailable)
    {
        AnalysisOnAMatter(readable: false);

        AssertNotFound(await InvokeAsync(faultIsUnavailable));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_analysis_that_does_not_exist_is_the_uniform_404_also_where_a_fault_is_the_503(bool faultIsUnavailable)
    {
        RowReadFails(new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220969 }, new FaultReason("does not exist")));

        AssertNotFound(await InvokeAsync(faultIsUnavailable));

        Logged(LogLevel.Information, $"[ANALYSIS-AUTH] Analysis {_analysisId} does not exist; uniform 404");
    }

    [Fact]
    public async Task A_caller_without_a_token_is_refused_before_the_app_only_read()
    {
        AnalysisOnAMatter(readable: true);

        var targets = await AnalysisAuthorizationFilter.ResolveAnalysisReadTargetsAsync(
            Http(token: false), _analysisId, Logger(), Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

        AssertNotFound(targets.Rejection);
        _rows.Verify(
            r => r.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task An_analysis_id_that_is_missing_is_the_400_with_its_text()
    {
        var http = Http();
        http.Request.RouteValues.Clear();

        var problem = Problem(await InvokeAsync(faultIsUnavailable: false, http), StatusCodes.Status400BadRequest);

        problem.Title.Should().Be("Bad Request");
        problem.Detail.Should().Be("Analysis identifier not found in request");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc7231#section-6.5.1");
    }

    // ── an analysis with no parent is personal ────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("createdby", false)]
    [InlineData("createdby", true)]
    [InlineData("sprk_createdbyperson", false)]
    [InlineData("sprk_createdbyperson", true)]
    public async Task The_creator_reads_their_personal_analysis(string creatorColumn, bool faultIsUnavailable)
    {
        PersonalAnalysis(creatorColumn, _probe.SystemUserId!.Value);
        _probe.HeldPrivileges.Add(AnalysisAuthorizationFilter.ReadAnalysisPrivilege);

        await InvokeAsync(faultIsUnavailable);

        _handlerRan.Should().BeTrue();
    }

    [Fact]
    public async Task The_creators_one_check_is_the_table_Read_privilege_named_as_the_personal_branch()
    {
        PersonalAnalysis("createdby", _probe.SystemUserId!.Value);

        var targets = await AnalysisAuthorizationFilter.ResolveAnalysisReadTargetsAsync(Http(), _analysisId, Logger());

        targets.Rejection.Should().BeNull();
        var check = targets.Checks.Should().ContainSingle().Subject;
        check.Path.Should().Be(FinanceCheckPath.Privilege);
        check.Operation.Should().Be("prvReadsprk_analysis");
        check.Source.Should().Be("personal.creator");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_persons_personal_analysis_is_the_uniform_404(bool faultIsUnavailable)
    {
        PersonalAnalysis("sprk_createdbyperson", Guid.NewGuid());
        _probe.HeldPrivileges.Add(AnalysisAuthorizationFilter.ReadAnalysisPrivilege);

        AssertNotFound(await InvokeAsync(faultIsUnavailable));

        Logged(LogLevel.Information,
            $"[ANALYSIS-AUTH] No-anchor analysis {_analysisId} is personal and the caller did not create it; uniform 404");
    }

    // ── a question that got no answer ─────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, LogLevel, string> UnansweredQuestions => new()
    {
        { "analysis-row", LogLevel.Warning, "Analysis-read rule for {0} faulted; {1} (fail closed)" },
        { "no-probe", LogLevel.Error, "No-anchor analysis {0}: CallerRecordAccessProbe is not registered; {1} (fail closed)" },
        { "no-systemuser", LogLevel.Warning, "No-anchor analysis {0}: the caller's systemuserid could not be established; {1}" },
        { "creator-person", LogLevel.Information, "No-anchor analysis {0}: the creator person could not be read; {1} (fail closed)" },
    };

    [Theory]
    [MemberData(nameof(UnansweredQuestions))]
    public async Task A_read_that_failed_is_the_uniform_404_by_default_and_the_log_says_so(string question, LogLevel level, string line)
    {
        Unanswered(question);

        // Asked of the rule itself: the evaluator would also turn "no rejection and no check" into a 404.
        var targets = await AnalysisAuthorizationFilter.ResolveAnalysisReadTargetsAsync(Http(), _analysisId, Logger());

        AssertNotFound(targets.Rejection);
        Logged(level, "[ANALYSIS-AUTH] " + string.Format(line, _analysisId, "uniform 404"));
    }

    [Theory]
    [MemberData(nameof(UnansweredQuestions))]
    public async Task A_read_that_failed_is_the_503_where_the_route_asks_for_it_and_the_log_says_so(string question, LogLevel level, string line)
    {
        Unanswered(question);

        AssertUnavailable(await InvokeAsync(faultIsUnavailable: true));

        Logged(level, "[ANALYSIS-AUTH] " + string.Format(line, _analysisId, "503"));
    }

    [Fact]
    public async Task Rights_Dataverse_did_not_answer_are_the_503_and_not_a_refusal()
    {
        AnalysisOnAMatter(readable: true);
        _access.ThrowOnEveryCall = new TimeoutException("simulated Dataverse timeout (test)");

        AssertUnavailable(await InvokeAsync(faultIsUnavailable: true));
    }

    // ── the withholding from a caller who is not an internal user ─────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_analysis_on_a_service_request_is_withheld_from_an_external_caller_who_may_read_the_request(bool faultIsUnavailable)
    {
        AnalysisOn("sprk_regardingservicerequest", "sprk_servicerequest", ServiceRequestSet, readable: true);
        _caller = NarrowingCallerMode.External;

        AssertNotFound(await InvokeAsync(faultIsUnavailable));

        Logged(LogLevel.Information, WithheldLine("uniform 404"));
    }

    [Fact]
    public async Task A_caller_whose_external_flag_could_not_be_read_gets_the_uniform_404_by_default()
    {
        AnalysisOn("sprk_regardingservicerequest", "sprk_servicerequest", ServiceRequestSet, readable: true);
        _caller = NarrowingCallerMode.LookupFault;

        AssertNotFound(await InvokeAsync(faultIsUnavailable: false));

        Logged(LogLevel.Information, WithheldLine("uniform 404"));
    }

    [Fact]
    public async Task A_caller_whose_external_flag_could_not_be_read_gets_the_503_where_the_route_asks_for_it()
    {
        AnalysisOn("sprk_regardingservicerequest", "sprk_servicerequest", ServiceRequestSet, readable: true);
        _caller = NarrowingCallerMode.LookupFault;

        AssertUnavailable(await InvokeAsync(faultIsUnavailable: true));

        Logged(LogLevel.Information, WithheldLine("503"));
    }

    // ── the filter as a route gets it ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, StatusCodes.Status404NotFound)]
    [InlineData(true, StatusCodes.Status503ServiceUnavailable)]
    public async Task A_route_runs_the_rule_and_answers_a_fault_as_it_asked(bool faultIsUnavailable, int faultStatus)
    {
        var route = Route(faultIsUnavailable);

        AnalysisOnAMatter(readable: true);
        (await StatusAsync(route)).Should().Be(StatusCodes.Status200OK);
        _handlerRan.Should().BeTrue();

        _handlerRan = false;
        RowReadFails(new HttpRequestException("simulated Dataverse read failure (test)"));
        (await StatusAsync(route)).Should().Be(faultStatus);
        _handlerRan.Should().BeFalse();
    }

    // ── what is stated ────────────────────────────────────────────────────────────────────────────────────────────

    private void AnalysisOnAMatter(bool readable) => AnalysisOn("sprk_regardingmatter", "sprk_matter", MatterSet, readable);

    private void AnalysisOn(string column, string table, string entitySet, bool readable)
    {
        var parent = Guid.NewGuid();
        if (readable)
        {
            _access.Grant(entitySet, parent, AccessRights.Read);
        }

        RowIs(new Entity("sprk_analysis", _analysisId) { [column] = new EntityReference(table, parent) });
    }

    private void PersonalAnalysis(string creatorColumn, Guid creator) =>
        RowIs(new Entity("sprk_analysis", _analysisId) { [creatorColumn] = new EntityReference("systemuser", creator) });

    private void RowIs(Entity row) =>
        _rows.Setup(r => r.RetrieveAsync("sprk_analysis", _analysisId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(row);

    private void RowReadFails(Exception fault) =>
        _rows.Setup(r => r.RetrieveAsync("sprk_analysis", _analysisId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(fault);

    private void Unanswered(string question)
    {
        PersonalAnalysis("createdby", Guid.NewGuid());
        var fault = new HttpRequestException("simulated Dataverse read failure (test)");
        switch (question)
        {
            case "analysis-row":
                RowReadFails(fault);
                break;
            case "no-probe":
                _probeRegistered = false;
                break;
            case "no-systemuser":
                _probe.SystemUserId = null;
                break;
            case "creator-person":
                _rows.Setup(r => r.RetrieveAsync("sprk_analysis", _analysisId,
                        It.Is<string[]>(c => c.SequenceEqual(new[] { "sprk_createdbyperson" })), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(fault);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(question), question, null);
        }
    }

    private DefaultHttpContext Http(bool token = true)
    {
        var world = new AppOnlyDocumentWorld();
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IAccessDataSource>(_access)
            .AddScoped<IAuthorizationRule, OperationAccessRule>()
            .AddScoped<AuthorizationService>()
            .AddSingleton(Mock.Of<IAiAuthorizationService>())
            .AddSingleton(_rows.Object);
        StatedNarrowingCaller.AddStatedNarrowingCaller(services, () => _caller, () => world);
        if (_probeRegistered)
        {
            services.AddSingleton<CallerRecordAccessProbe>(_probe);
        }

        var http = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", Guid.NewGuid().ToString())], "test")),
        };
        http.Request.RouteValues["analysisId"] = _analysisId.ToString();
        if (token)
        {
            http.Request.Headers.Authorization = "Bearer caller-token";
        }

        return http;
    }

    private ILogger<AnalysisAuthorizationFilter> Logger() =>
        new LoggerFactory([_logs]).CreateLogger<AnalysisAuthorizationFilter>();

    private async Task<object?> InvokeAsync(bool faultIsUnavailable, HttpContext? http = null)
    {
        var filter = new AnalysisAuthorizationFilter(
            Mock.Of<IAiAuthorizationService>(), Logger(), AuthorizationMode.AnalysisAccess, faultIsUnavailable);
        return await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(http ?? Http()), _ =>
        {
            _handlerRan = true;
            return ValueTask.FromResult<object?>(Results.Ok());
        });
    }

    private RequestDelegate Route(bool faultIsUnavailable)
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        app.MapGet("/analyses/{analysisId}", () =>
        {
            _handlerRan = true;
            return Results.Ok();
        }).AddAnalysisRecordAuthorizationFilter(faultIsUnavailable);
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).Should().ContainSingle().Subject.RequestDelegate!;
    }

    private async Task<int> StatusAsync(RequestDelegate route)
    {
        var http = Http();
        await route(http);
        return http.Response.StatusCode;
    }

    // ── what is asserted ──────────────────────────────────────────────────────────────────────────────────────────

    private string WithheldLine(string answer) =>
        $"[ANALYSIS-AUTH] Analysis {_analysisId} withheld from a caller who is not an internal systemuser "
        + $"(reason=service_request_internal_only); {answer}";

    private void Logged(LogLevel level, string message) =>
        _logs.Entries.Where(e => e.Message.StartsWith("[ANALYSIS-AUTH]", StringComparison.Ordinal))
            .Select(e => (e.Level, e.Message)).Should().Equal((level, message));

    private void AssertNotFound(object? result)
    {
        var problem = Problem(result, StatusCodes.Status404NotFound);
        problem.Extensions["reasonCode"].Should().Be("sdap.access.deny.record_unavailable");
        problem.Detail.Should().NotContain(_analysisId.ToString());
    }

    private void AssertUnavailable(object? result)
    {
        var problem = Problem(result, StatusCodes.Status503ServiceUnavailable);
        problem.Title.Should().Be("Service Unavailable");
        problem.Detail.Should().Be(UnavailableDetail);
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc7231#section-6.6.4");
        problem.Extensions["reasonCode"].Should().Be("sdap.access.error.system_failure");
        problem.Extensions["correlationId"].Should().BeOfType<string>().Which.Should().NotBeEmpty();
    }

    private Microsoft.AspNetCore.Mvc.ProblemDetails Problem(object? result, int status)
    {
        _handlerRan.Should().BeFalse();
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject.ProblemDetails;
        problem.Status.Should().Be(status);
        return problem;
    }
}
