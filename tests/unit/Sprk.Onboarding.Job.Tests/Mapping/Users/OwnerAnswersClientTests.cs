using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping.Users;

/// <summary>Task 035: the owner-answers route is asked, and nothing but its answer names an owner.</summary>
public sealed class OwnerAnswersClientTests
{
    private static readonly Guid Batch = Guid.Parse("03500000-0000-4000-8000-000000000002");
    private static readonly Guid Team = Guid.Parse("03500000-0000-4000-8000-000000000003");

    private readonly Route _route = new();
    private readonly InstantTime _time = new();
    private readonly Credential _credential = new();
    private readonly TestLogs _logs = new();
    private readonly OnboardingBffOptions _options = new() { BaseUrl = "https://bff.example.test/", Scope = "api://sample/.default" };

    private OwnerAnswersClient Client =>
        new(_route, _credential, Options.Create(_options), _time, _logs.For<OwnerAnswersClient>());

    private static OwnerQuestion Question(Guid? acting = null) => new("sprk_matter", [], actingUserId: acting ?? Guid.NewGuid());

    private Task<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>> AskAsync(
        IReadOnlyCollection<OwnerQuestion> questions, OwnerAnswerUse use = OwnerAnswerUse.Write, CancellationToken ct = default) =>
        Client.AskAsync(Batch, questions, use, ct);

    [Fact]
    public async Task AskAsync_PostsEachDistinctQuestionOnceWithTheJobsToken()
    {
        var parent = new OwnerQuestionParent("sprk_regardingmatter", "sprk_matter", Guid.NewGuid());
        var first = new OwnerQuestion("sprk_event", [parent]);
        var second = Question();

        var answers = await AskAsync([first, second, new OwnerQuestion("sprk_event", [parent])]);

        answers.Should().HaveCount(2);
        answers[first].Should().Be(OwnerAnswer.Owned(Team, []));
        answers[second].Should().Be(OwnerAnswer.Owned(second.ActingUserId!.Value, []));
        var call = _route.Calls.Should().ContainSingle().Subject;
        call.Address.Should().Be($"https://bff.example.test/api/onboarding/batches/{Batch:D}/owner-answers");
        (call.Method, call.Authorization, call.ContentType).Should().Be(("POST", "Bearer token-1", "application/json"));
        _credential.Scopes.Should().Equal("api://sample/.default");
        call.Request.Questions.Should().HaveCount(2);
        var asked = call.Request.Questions.Single(question => question.Table == "sprk_event");
        asked.Parents.Should().ContainSingle().Which.Should().Be(new OwnerAnswersQuestionParent { Column = parent.Column, Id = parent.Id });
        call.Request.Questions.Single(question => question.Table == "sprk_matter").ActingUserId.Should().Be(second.ActingUserId);
    }

    [Fact]
    public async Task AskAsync_RowThatNamesNothing_IsAskedOnceAndItsFallbackAnswerIsRead()
    {
        _route.AnswerWithoutActingUser = question => new OwnerAnswerItem(
            question.Id, OwnerAnswersContract.OwnedByFallbackState, Team, null, [], OwnerAnswersContract.NoOwnerSourceReason);
        var tables = OwnershipLookups.ByTable.Keys.ToList();

        var answers = await AskAsync([.. tables.Concat(tables).Select(table => new OwnerQuestion(table, []))]);

        answers.Keys.Select(question => question.Table).Should().BeEquivalentTo(tables);
        answers.Values.Should().OnlyContain(answer => answer == OwnerAnswer.OwnedByFallback(Team, OwnerFallbackReason.NoOwnerSource));
        _route.Calls.Should().ContainSingle().Which.Request.Questions.Should().HaveCount(tables.Count).And.OnlyContain(question =>
            question.Parents.Count == 0 && question.PairTypeId == null && question.PairRecordId == null && question.ActingUserId == null);
    }

    [Fact]
    public async Task AskAsync_MoreThanOneCallHolds_AsksInParts()
    {
        var questions = Enumerable.Range(0, 450).Select(_ => Question()).ToList();

        var answers = await AskAsync(questions);

        _route.Calls.Select(call => call.Request.Questions.Count).Should().Equal(200, 200, 50);
        answers.Should().Equal(questions.ToDictionary(question => question, question => OwnerAnswer.Owned(question.ActingUserId!.Value, [])));
    }

    [Fact]
    public async Task AskAsync_ThrottledOrFailing_TriesAgainAfterTheNamedWait()
    {
        _route.Next(HttpStatusCode.TooManyRequests, retryAfter: new RetryConditionHeaderValue(TimeSpan.FromSeconds(30)));
        _route.Next(HttpStatusCode.ServiceUnavailable);
        _route.Next(HttpStatusCode.BadGateway, retryAfter: new RetryConditionHeaderValue(_time.GetUtcNow().AddSeconds(45)));
        var question = Question();

        var answers = await AskAsync([question]);

        answers[question].State.Should().Be(OwnerAnswerState.Owned);
        _route.Calls.Should().HaveCount(4);
        _time.Waits.Should().Equal(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task AskAsync_TimedOut_TriesAgain()
    {
        _route.FirstCallTimesOut = TimeSpan.FromMilliseconds(200); // the client's own time-out; the caller cancels nothing
        var question = Question();

        var answers = await AskAsync([question]);

        answers[question].State.Should().Be(OwnerAnswerState.Owned);
        _route.Calls.Should().HaveCount(2);
        _time.Waits.Should().Equal(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task AskAsync_ConnectionDropped_TriesAgain()
    {
        _route.Next(new HttpRequestException("reset"));
        var question = Question();

        var answers = await AskAsync([question]);

        answers[question].State.Should().Be(OwnerAnswerState.Owned);
        _route.Calls.Should().HaveCount(2);
        _time.Waits.Should().Equal(TimeSpan.FromSeconds(1));
    }

    [Theory]
    [InlineData("unknown table")]
    [InlineData("lookup of another table")]
    [InlineData("one lookup twice")]
    [InlineData("pair on a table without one")]
    public async Task AskAsync_QuestionTheRouteWouldRefuse_ThrowsBeforeTheFirstCall(string mistake)
    {
        var parent = new OwnerQuestionParent("sprk_regardingmatter", "sprk_matter", Guid.NewGuid());
        var wrong = mistake switch
        {
            "unknown table" => new OwnerQuestion("sprk_invoice", []),
            "lookup of another table" => new OwnerQuestion("sprk_matter", [parent]),
            "one lookup twice" => new OwnerQuestion("sprk_event", [parent, parent with { Id = Guid.NewGuid() }]),
            _ => new OwnerQuestion("contact", [], Guid.NewGuid(), Guid.NewGuid()),
        };
        // It stands after a whole call's worth of good ones, which are not asked either.
        var questions = Enumerable.Range(0, 200).Select(_ => Question()).Append(wrong).ToList();

        var thrown = await FluentActions.Awaiting(() => AskAsync(questions)).Should().ThrowAsync<ArgumentException>();

        thrown.Which.Message.Should().Contain($"'{wrong.Table}'").And.NotMatchRegex("[0-9a-f]{8}-[0-9a-f]{4}");
        _route.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AskAsync_StillFailingAfterTheLastTry_LeavesItsQuestionsUndecided()
    {
        for (var i = 0; i < 4; i++)
        {
            _route.Next(HttpStatusCode.InternalServerError);
        }

        var questions = Enumerable.Range(0, 201).Select(_ => Question()).ToList();

        var answers = await AskAsync(questions);

        _route.Calls.Should().HaveCount(5, "four tries of the first part, one of the second");
        answers.Values.Count(answer => answer == OwnerAnswer.Undecided).Should().Be(200);
        answers[questions[200]].State.Should().Be(OwnerAnswerState.Owned);
        _time.Waits.Should().Equal(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    public async Task AskAsync_RefusedCall_IsNotRepeated(HttpStatusCode status)
    {
        _route.Next(status);
        var question = Question();

        var answers = await AskAsync([question]);

        answers[question].Should().Be(OwnerAnswer.Undecided);
        _route.Calls.Should().ContainSingle();
        _logs.Lines.Should().Contain($"Owner answers: the call failed ({(int)status}).");
    }

    [Fact]
    public async Task AskAsync_WaitTooLong_GivesUpWithoutWaiting()
    {
        _route.Next(HttpStatusCode.TooManyRequests, retryAfter: new RetryConditionHeaderValue(TimeSpan.FromHours(1)));
        var question = Question();

        var answers = await AskAsync([question]);

        answers[question].Should().Be(OwnerAnswer.Undecided);
        _route.Calls.Should().ContainSingle();
        _time.Waits.Should().BeEmpty();
    }

    [Theory]
    [InlineData("token")]
    [InlineData("body")]
    public async Task AskAsync_NoReadableResponse_LeavesItsQuestionsUndecided(string failure)
    {
        if (failure == "token")
        {
            _credential.Fails = true;
        }
        else
        {
            _route.Next(HttpStatusCode.OK, "<html>not json</html>");
        }

        var question = Question();

        var answers = await AskAsync([question]);

        answers[question].Should().Be(OwnerAnswer.Undecided);
        _time.Waits.Should().BeEmpty();
    }

    [Fact]
    public async Task AskAsync_AnswersOfAStagedBatch_CountForThePreviewOnly()
    {
        _route.BatchStatus = OwnerAnswersContract.StagedStatus;
        var question = Question();

        (await AskAsync([question]))[question].Should().Be(OwnerAnswer.Undecided);
        (await AskAsync([question], OwnerAnswerUse.Preview))[question].Should().Be(OwnerAnswer.Owned(question.ActingUserId!.Value, []));
    }

    [Fact]
    public async Task AskAsync_Cancelled_Propagates()
    {
        using var cancel = new CancellationTokenSource();
        _route.OnSend = cancel.Cancel;
        _route.Next(new TaskCanceledException("cancelled"));

        await FluentActions.Awaiting(() => AskAsync([Question()], ct: cancel.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        _route.Calls.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null, "api://sample/.default", "Onboarding:Bff:BaseUrl")]
    [InlineData("http://bff.example.test", "api://sample/.default", "Onboarding:Bff:BaseUrl")]
    [InlineData("https://bff.example.test", " ", "Onboarding:Bff:Scope")]
    public async Task AskAsync_SettingMissing_ThrowsAtFirstUse(string? address, string scope, string named)
    {
        _options.BaseUrl = address;
        _options.Scope = scope;
        var client = Client; // building it reads no setting

        await FluentActions.Awaiting(() => client.AskAsync(Batch, [Question()], OwnerAnswerUse.Write, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage(named + "*");

        _route.Calls.Should().BeEmpty();
    }

    private sealed record Call(string Method, string Address, string? Authorization, string? ContentType, OwnerAnswersRequest Request);

    // ---- what the responses say of the batch ----

    /// <summary>One more question than a call holds, so there are two calls.</summary>
    private static readonly List<OwnerQuestion> TwoCalls = [.. Enumerable.Range(0, OwnerAnswersContract.MaxQuestions + 1).Select(_ => Question())];

    private Task<OwnerAnswersResult> AskWithBatchAsync(IReadOnlyCollection<OwnerQuestion> questions) =>
        Client.AskWithBatchAsync(Batch, questions, OwnerAnswerUse.Preview, CancellationToken.None);

    private void Says(int people = 3, string status = OwnerAnswersContract.StagedStatus, params string[]? columns)
    {
        _route.BatchStatus = status;
        _route.FallbackTeam = new OwnerAnswersFallbackTeam(Team, "Sample team", people);
        _route.ConferringColumns = columns is null ? null : new Dictionary<string, IReadOnlyList<string>> { ["sprk_matter"] = columns };
    }

    [Fact]
    public async Task AskWithBatchAsync_GivesStatusTeamPeopleAndColumns()
    {
        Says(3, OwnerAnswersContract.StagedStatus, "sprk_b", "sprk_a");

        var result = await AskWithBatchAsync(TwoCalls);

        _route.Calls.Should().HaveCount(2);
        result.Answers.Should().HaveCount(TwoCalls.Count).And.OnlyContain(answer => answer.Value.State == OwnerAnswerState.Owned);
        (result.BatchStatus, result.FallbackTeam!.Id, result.FallbackTeam.EnabledPeople).Should().Be(("staged", Team, 3));
        result.ConferringColumns.Should().ContainSingle().Which.Value.Should().BeEquivalentTo(["sprk_a", "sprk_b"]);
    }

    [Theory]
    [InlineData("people")]
    [InlineData("status")]
    [InlineData("columns")]
    [InlineData("team")]
    public async Task AskWithBatchAsync_TwoResponsesThatDiffer_AreABatchThatChanged(string what)
    {
        Says(3, OwnerAnswersContract.StagedStatus, "sprk_a");
        _route.OnSend = () =>
        {
            if (_route.Calls.Count < 2)
            {
                return;
            }

            switch (what)
            {
                case "people":
                    Says(4, OwnerAnswersContract.StagedStatus, "sprk_a");
                    break;
                case "status":
                    Says(3, OwnerAnswersContract.LoadingStatus, "sprk_a");
                    break;
                case "columns":
                    Says(3, OwnerAnswersContract.StagedStatus, "sprk_a", "sprk_b");
                    break;
                default:
                    _route.FallbackTeam = null;
                    break;
            }
        };

        var ask = () => AskWithBatchAsync(TwoCalls);

        (await ask.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_BATCH_CHANGED");
    }

    [Fact]
    public async Task AskWithBatchAsync_OneResponseWithoutAColumnList_ColumnsAreNotKnown()
    {
        Says(3, OwnerAnswersContract.StagedStatus, "sprk_a");
        _route.OnSend = () => _route.ConferringColumns = _route.Calls.Count < 2 ? _route.ConferringColumns : null;

        var result = await AskWithBatchAsync(TwoCalls);

        result.ConferringColumns.Should().ContainSingle().Which.Value.Should().BeNull();
        result.FallbackTeam.Should().NotBeNull();
    }

    [Fact]
    public async Task AskWithBatchAsync_ACallWithoutAResponse_LeavesItsQuestionsUndecided_AndTheBatchUntold()
    {
        Says(3, OwnerAnswersContract.StagedStatus, "sprk_a");
        _route.Next(HttpStatusCode.Forbidden);

        var result = await AskWithBatchAsync(TwoCalls);

        result.Answers.Values.Count(answer => answer.State == OwnerAnswerState.Undecided).Should().Be(OwnerAnswersContract.MaxQuestions);
        (result.BatchStatus, result.FallbackTeam).Should().Be((null, null));
        result.ConferringColumns.Should().ContainSingle().Which.Value.Should().BeNull();
    }

    /// <summary>
    /// The route in memory: unless a test says what comes next, it answers every question as owned, by the team its acting user's id
    /// names (<see cref="Team"/> when it has none), in the reverse of the order asked.
    /// </summary>
    private sealed class Route : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Queue<Func<HttpResponseMessage>> _next = new();

        public List<Call> Calls { get; } = [];

        public string BatchStatus { get; set; } = OwnerAnswersContract.LoadingStatus;

        public OwnerAnswersFallbackTeam? FallbackTeam { get; set; }

        public IReadOnlyDictionary<string, IReadOnlyList<string>>? ConferringColumns { get; set; }

        /// <summary>When set, the answer to a question that holds no acting user.</summary>
        public Func<OwnerAnswersQuestion, OwnerAnswerItem>? AnswerWithoutActingUser { get; set; }

        public Action? OnSend { get; set; }

        /// <summary>When set, the first call is never answered, and its client gives up after this long.</summary>
        public TimeSpan? FirstCallTimesOut { get; set; }

        public void Next(HttpStatusCode status, string? body = null, RetryConditionHeaderValue? retryAfter = null) => _next.Enqueue(() =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body ?? "") };
            response.Headers.RetryAfter = retryAfter;
            return response;
        });

        public void Next(Exception fault) => _next.Enqueue(() => throw fault);

        public HttpClient CreateClient(string name)
        {
            var client = new HttpClient(this, disposeHandler: false);
            if (FirstCallTimesOut is { } timeout && Calls.Count == 0)
            {
                client.Timeout = timeout;
            }

            return client;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
        {
            var request = JsonSerializer.Deserialize<OwnerAnswersRequest>(
                await message.Content!.ReadAsByteArrayAsync(CancellationToken.None), JsonSerializerOptions.Web)!;
            Calls.Add(new Call(
                message.Method.Method, message.RequestUri!.AbsoluteUri, message.Headers.Authorization?.ToString(),
                message.Content.Headers.ContentType?.MediaType, request));
            OnSend?.Invoke();
            if (FirstCallTimesOut is not null && Calls.Count == 1)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (_next.TryDequeue(out var next))
            {
                return next();
            }

            var answer = new OwnerAnswersResponse(BatchStatus,
                [.. request.Questions.Reverse().Select(question => question.ActingUserId is null && AnswerWithoutActingUser is { } given
                    ? given(question)
                    : new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, question.ActingUserId ?? Team, null, []))],
                ConferringColumns, FallbackTeam);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(answer, JsonSerializerOptions.Web)),
            };
        }
    }

    private sealed class Credential : TokenCredential
    {
        public List<string> Scopes { get; } = [];

        public bool Fails { get; set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            if (Fails)
            {
                throw new InvalidOperationException("no identity");
            }

            Scopes.AddRange(requestContext.Scopes);
            return new AccessToken("token-1", DateTimeOffset.MaxValue);
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(GetToken(requestContext, cancellationToken));
    }

    /// <summary>A clock whose waits end at once; each is recorded.</summary>
    private sealed class InstantTime : TimeProvider
    {
        public List<TimeSpan> Waits { get; } = [];

        public override DateTimeOffset GetUtcNow() => new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waits.Add(dueTime);
            return System.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
