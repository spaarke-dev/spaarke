using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features.Authentication;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 408b-2: <c>GET /api/rules/actions/{actionId}/left-out-reason</c> over the real <see cref="RulesEndpoints.MapRulesEndpoints"/>, the module's own
/// <see cref="LeftOutTaskVisibility"/> and a real <see cref="RunRecorder"/> over rows in memory. The stored choice is read only for an internal caller who can read the Action and
/// the right; every other answer is the uniform 404, and nothing is read as the application for it.
/// </summary>
public sealed class LeftOutReasonAuthTests : IAsyncLifetime
{
    private const string Reason = "agreed with the client by telephone";
    private const string RuleKey = "US-PAT-IDS-FILING";
    private const string Member = "due";

    private static readonly Guid Action = Guid.Parse("a2000000-0000-4000-8000-0000000408b2");
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid OtherRight = Guid.Parse("b3000000-0000-4000-8000-0000000408b2");
    private static readonly Guid CallerId = Guid.Parse("c2000000-0000-4000-8000-0000000408b2");
    private static readonly Guid Chooser = Guid.Parse("c3000000-0000-4000-8000-0000000408b2");

    private readonly RunRowsFake _rows = new();
    private readonly UserClientFake _user = new();
    private readonly ProvenanceHostFixture.RightsProbe _probe = new();
    private readonly LogSink _log = new();
    private readonly HashSet<Guid> _readableRights = [Right];
    private readonly StubFactResolver _facts;

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private RunRecorder _recorder = null!;
    private string _caller = "internal";
    private bool _rightFaults;

    public LeftOutReasonAuthTests()
    {
        _facts = new StubFactResolver(request => _rightFaults
            ? throw new TimeoutException("the read timed out")
            : _readableRights.Contains(request.RightId)
                ? RulesFactTestSupport.FixtureReader().ResolveAsync(request with { RightId = Right }).GetAwaiter().GetResult()
                : FactResolution.NotFound);
        _probe.CanRead(Action);
        _user.OnGet = path => path.StartsWith($"sprk_events({Action:D})", StringComparison.Ordinal)
            ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["sprk_eventid"] = Action.ToString("D") }))
            : throw new InvalidOperationException("only the Action is read as the caller here");
    }

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(_log);
        builder.Services
            .AddAuthentication(EventsAuthzTestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, EventsAuthzTestAuthHandler>(EventsAuthzTestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRulesModule();

        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns(() => _caller switch
            {
                "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                _ => Task.FromResult(CallerSystemUserResolution.Resolved(CallerId.ToString("D"))),
            });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(CallerId, It.IsAny<CancellationToken>())).ReturnsAsync(() => _caller == "external");
        builder.Services.AddSingleton(callers.Object);
        builder.Services.AddSingleton(identities.Object);
        builder.Services.AddSingleton<CallerRecordAccessProbe>(_probe);
        builder.Services.AddSingleton<IDataverseUserClient>(_user);
        builder.Services.RemoveAll<IFactResolver>();
        builder.Services.AddSingleton<IFactResolver>(_facts);
        builder.Services.RemoveAll<RunRecorder>();
        builder.Services.AddScoped(sp => new RunRecorder(
            _rows.Service, Mock.Of<IRecordOwnershipResolver>(MockBehavior.Strict), TimeProvider.System, sp.GetRequiredService<ILogger<RunRecorder>>()));

        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRulesEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
        using var scope = _app.Services.CreateScope();
        _recorder = scope.ServiceProvider.GetRequiredService<RunRecorder>();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private async Task LeaveOutAsync(string? reason = Reason, Guid? taskRight = null)
    {
        (await _recorder.RecordTaskChoiceAsync(Action, Right, "T", Chooser, [TaskChoiceRowTests.Entry(Action, taskRight ?? Right, Member, ruleKey: RuleKey, reason: reason)],
            RecordOwnerResolution.Owned(Guid.NewGuid()), CancellationToken.None)).Should().Be(TaskChoiceWriteOutcome.Stored);
        _rows.Mock.Invocations.Clear();
    }

    private static string Query(Guid? right = null, string ruleKey = RuleKey, string member = Member) =>
        $"rightId={right ?? Right:D}&ruleKey={ruleKey}&memberKey={Uri.EscapeDataString(member)}";

    private async Task<HttpResponseMessage> GetAsync(string? query = null, Guid? action = null, bool authenticated = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/rules/actions/{action ?? Action:D}/left-out-reason?{query ?? Query()}");
        if (authenticated)
            request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
        return await _client.SendAsync(request);
    }

    /// <summary>Status, headers and body of an answer, without the id of the request.</summary>
    private static async Task<string> SeenAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body.Remove("correlationId");
        body.Remove("traceId");
        return $"{(int)response.StatusCode} {response.Content.Headers.ContentType} [{response.Headers}] {body.ToJsonString()}";
    }

    /// <summary>The uniform 404, as an Action that does not exist gets it.</summary>
    private async Task<string> NotFoundAsync()
    {
        var response = await GetAsync(action: Guid.NewGuid());
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        return await SeenAsync(response);
    }

    private void NothingReadAsTheApplication() => _rows.Mock.Invocations.Should().BeEmpty("nothing is read as the application before both answers are yes");

    // ── the answers for a reader of both ──

    [Theory(DisplayName = "408b-2: an internal caller who can read the Action and the right gets the reason, or that there is none, or that it cannot be shown now; never stored by a cache")]
    [InlineData("given", LeftOutReasonResponse.Shown)]
    [InlineData("not given", LeftOutReasonResponse.None)]
    [InlineData("the text is gone", LeftOutReasonResponse.CannotBeShown)]
    [InlineData("the text is broken", LeftOutReasonResponse.CannotBeShown)]
    [InlineData("the text cannot be read", LeftOutReasonResponse.CannotBeShown)]
    public async Task ReaderOfBoth_GetsTheReason(string how, string state)
    {
        await LeaveOutAsync(how == "not given" ? null : Reason);
        var row = _rows.Runs.Single();
        if (how == "the text is gone")
            row.Attributes.Remove(TaskChoiceReasons.Column);
        if (how == "the text is broken")
            row[TaskChoiceReasons.Column] = "{ " + Reason;
        if (how == "the text cannot be read")
        {
            _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, row.Id, It.Is<string[]>(c => c.Contains(TaskChoiceReasons.Column)), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("the read timed out"));
        }

        var response = await GetAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body["state"]!.GetValue<string>().Should().Be(state);
        body.Select(p => p.Key).Should().Equal(state == LeftOutReasonResponse.Shown ? ["state", "reason"] : new[] { "state" });
        if (state == LeftOutReasonResponse.Shown)
            body["reason"]!.GetValue<string>().Should().Be(Reason);
        _facts.Requests.Should().OnlyContain(r => r.Caller.Kind == FactCallerKind.User);
        _user.Writes.Should().BeEmpty();
        _log.Lines.Should().NotBeEmpty().And.NotContain(line => line.Contains(Reason));
        new LeftOutReasonResponse(LeftOutReasonResponse.Shown, Reason).ToString().Should().NotContain(Reason);
    }

    // ── who is refused ──

    [Fact(DisplayName = "408b-2: an anonymous caller is 401 and nothing is read")]
    public async Task Anonymous_Is401()
    {
        await LeaveOutAsync();

        (await GetAsync(authenticated: false)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        _probe.Asked.Should().BeEmpty();
        NothingReadAsTheApplication();
    }

    [Theory(DisplayName = "408b-2: a contact, an external user and a caller who cannot be looked up are 403 before anything else, also with a query that names no Task")]
    [InlineData("contact")]
    [InlineData("external")]
    [InlineData("fault")]
    public async Task NotInternal_Is403(string caller)
    {
        await LeaveOutAsync();
        _caller = caller;

        (await GetAsync()).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetAsync("rightId=x")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        _probe.Asked.Should().BeEmpty();
        _facts.Requests.Should().BeEmpty();
        _user.Gets.Should().BeEmpty();
        NothingReadAsTheApplication();
    }

    [Theory(DisplayName = "408b-2: Read on the Action only, on the right only, on neither, or a question that does not answer: one and the same 404, and the choice is not read")]
    [InlineData("the Action only")]
    [InlineData("the right only")]
    [InlineData("neither")]
    [InlineData("the right does not answer")]
    [InlineData("the row of the Action is refused")]
    [InlineData("the row of the Action does not answer")]
    public async Task NotAReaderOfBoth_IsTheUniform404(string who)
    {
        await LeaveOutAsync();
        var absent = await NotFoundAsync();
        if (who is "the Action only" or "neither")
            _readableRights.Clear();
        if (who is "the right only" or "neither")
            _probe.Reset();
        if (who == "the right does not answer")
            _rightFaults = true;
        if (who == "the row of the Action is refused")
            _user.OnGet = _ => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied");
        if (who == "the row of the Action does not answer")
            _user.OnGet = _ => throw new TimeoutException("the read timed out");

        (await SeenAsync(await GetAsync())).Should().Be(absent);

        NothingReadAsTheApplication();
    }

    [Theory(DisplayName = "408b-2: a query that names no Task is 400 for a caller who can read the Action, and the 404 for one who cannot; nothing is read for it")]
    [InlineData("")]
    [InlineData("rightId=x&ruleKey=US-PAT-IDS-FILING&memberKey=due")]
    [InlineData("rightId=00000000-0000-0000-0000-000000000000&ruleKey=US-PAT-IDS-FILING&memberKey=due")]
    [InlineData("rightId=b3000000-0000-4000-8000-0000000408b2&ruleKey=no%20key&memberKey=due")]
    [InlineData("rightId=b3000000-0000-4000-8000-0000000408b2&ruleKey=US-PAT-IDS-FILING&memberKey=%20")]
    [InlineData("rightId=b3000000-0000-4000-8000-0000000408b2&ruleKey=US-PAT-IDS-FILING")]
    public async Task MalformedQuery_Is400_AfterTheFilters(string query)
    {
        await LeaveOutAsync();
        var response = await GetAsync(query);
        _probe.Reset();
        var unreadable = await GetAsync(query);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(TimelineCodes.LeftOutTaskInvalid);
        unreadable.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _facts.Requests.Should().BeEmpty();
        NothingReadAsTheApplication();
    }

    // ── a reader of both, and nothing to tell ──

    [Theory(DisplayName = "408b-2: no choice, one that is not trusted, another Task, or a Task that was created after all: the same 404")]
    [InlineData("no choice")]
    [InlineData("not trusted")]
    [InlineData("another member")]
    [InlineData("another rule")]
    [InlineData("not counted")]
    public async Task NoSuchTask_IsTheUniform404(string what)
    {
        if (what != "no choice")
            await LeaveOutAsync();
        if (what == "not trusted")
            _rows.Runs.Single()["modifiedby"] = new EntityReference("systemuser", RunRowsFake.Person);
        if (what == "not counted")
            (await _recorder.MarkTaskChoiceNotCountedAsync(Action, Right, [(Right, RuleKey, Member)], CancellationToken.None)).Should().Be(TaskChoiceRefreshOutcome.Written);

        var response = await GetAsync(what switch
        {
            "another member" => Query(member: "due/other"),
            "another rule" => Query(ruleKey: "US-PAT-OA-NONFINAL"),
            _ => Query(),
        });

        (await SeenAsync(response)).Should().Be(await NotFoundAsync());
    }

    [Theory(DisplayName = "408b-2: a Task on another right than the Action's: the 404, whichever of the two rights is named and also for a reader of both")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TaskOnAnotherRight_IsTheUniform404(bool readable)
    {
        await LeaveOutAsync(taskRight: OtherRight);
        if (readable)
            _readableRights.Add(OtherRight);

        (await SeenAsync(await GetAsync(Query(OtherRight)))).Should().Be(await NotFoundAsync());
        if (!readable)
            NothingReadAsTheApplication();
        (await SeenAsync(await GetAsync(Query(Right)))).Should().Be(await NotFoundAsync());
    }

    [Fact(DisplayName = "408b-2: a choice that cannot be read is one 503 for a reader of both, whether or not there is one, and the 404 for anybody else")]
    public async Task ChoiceUnreadable_Is503_ForAReaderOfBothOnly()
    {
        _rows.Mock.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("the read timed out"));
        var without = await GetAsync();
        await LeaveOutAsync();
        var with = await GetAsync();
        var another = await GetAsync(Query(member: "other"));

        with.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        JsonNode.Parse(await with.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(TimelineCodes.LeftOutUnavailable);
        (await SeenAsync(with)).Should().Be(await SeenAsync(without)).And.Be(await SeenAsync(another));
        _log.Lines.Should().NotContain(line => line.Contains(Reason));

        _rows.Mock.Invocations.Clear();
        _readableRights.Clear();
        (await SeenAsync(await GetAsync())).Should().Be(await NotFoundAsync());
        NothingReadAsTheApplication();
    }

    [Fact(DisplayName = "408b-2: a no to the question asked again for the entry's own right is the same 404, not an answer")]
    public async Task SecondQuestionNo_Is404()
    {
        // An answer is kept for one person and one request, so each question here gets a principal of its own.
        await LeaveOutAsync();
        var readable = _user.OnGet;
        var asked = 0;
        _user.OnGet = path => ++asked == 1 ? readable(path) : DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied");
        using var scope = _app.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Features.Set<IHttpAuthenticationFeature>(new NewPrincipalEachTime());

        var result = await RulesEndpoints.GetLeftOutReason(Action, Right.ToString("D"), RuleKey, Member, http,
            scope.ServiceProvider.GetRequiredService<LeftOutTaskVisibility>(), scope.ServiceProvider.GetRequiredService<RunRecorder>(), CancellationToken.None);

        asked.Should().Be(2);
        result.Should().BeAssignableTo<IStatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status404NotFound);
    }

    private sealed class NewPrincipalEachTime : IHttpAuthenticationFeature
    {
        public ClaimsPrincipal? User
        {
            get => new(new ClaimsIdentity("test"));
            set { }
        }
    }

    /// <summary>Every line the host logged, with the text of its exception.</summary>
    private sealed class LogSink : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

        public IReadOnlyList<string> Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
