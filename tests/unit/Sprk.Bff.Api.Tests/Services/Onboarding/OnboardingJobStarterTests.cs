using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// spaarke-data-onboarding-r1 task 042, slice 2: the BFF's call to the onboarding job (<see cref="OnboardingJobStarter"/>), as
/// <see cref="OnboardingAdminModule"/> registers it. Azure's answers and its token are made up; no call leaves the test.
/// </summary>
public sealed class OnboardingJobStarterTests
{
    private const string Job =
        "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-example/providers/Microsoft.App/jobs/onboarding-job";
    private const string JobUrl = "https://management.azure.com" + Job;
    private const string Version = "?api-version=2025-01-01";
    private const string Secret = "text-only-azure-knows";
    private const string Template = """
        {"containers":[{"name":"onboarding-job","image":"registry.example/job@sha256:abc","command":["dotnet","job.dll"],"args":["--stage","noop"],
          "env":[{"name":"A","value":"text-only-azure-knows"},{"name":"B","secretRef":"insights"}],
          "resources":{"cpu":2.0,"memory":"4Gi","ephemeralStorage":"8Gi"},"probes":[],"volumeMounts":null}],"initContainers":null,"volumes":[]}
        """;

    private static readonly TimeSpan WellBelowTheClientsOwnLimit = TimeSpan.FromSeconds(60); // HttpClient gives up by itself after 100

    private static readonly Guid Batch = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Run = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    private readonly FakeAzure _azure = new();
    private readonly FakeTime _time = new();
    private readonly Token _token = new();
    private readonly LogLines _log = new();

    [Fact]
    public async Task Start_SendsTheJobsOwnContainer_WithOnlyTheArgumentsReplaced()
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.Start = () => Json(HttpStatusCode.OK, """{"name":"onboarding-job-abc123","id":"x"}""");

        var start = await StartAsync();

        start.Should().Be(new OnboardingJobStart(OnboardingJobStartOutcome.Started, "onboarding-job-abc123"));
        _azure.Calls.Should().Equal("GET " + JobUrl + Version, "POST " + JobUrl + "/start" + Version);
        _azure.Tokens.Should().AllBe("Bearer made-up-token");
        _token.Scopes.Should().OnlyContain(s => s == "https://management.azure.com/.default");

        var expected = JsonNode.Parse(Template)!["containers"]![0]!.DeepClone().AsObject();
        expected.Remove("probes");
        expected.Remove("volumeMounts");
        expected["args"] = new JsonArray("--stage", "map", "--batch", Batch.ToString("D"), "--correlation-id", Run.ToString("D"));
        JsonNode.DeepEquals(JsonNode.Parse(_azure.Body!), new JsonObject { ["containers"] = new JsonArray(expected) })
            .Should().BeTrue($"every other member is the job's own. Sent: {_azure.Body}");
    }

    [Fact]
    public async Task Start_ReadsTheJobAgainEachTime()
    {
        var image = 0;
        _azure.Job = () => JobAnswer("""{"containers":[{"name":"j","image":"i:""" + ++image + "\"}]}");
        _azure.Start = () => Json(HttpStatusCode.OK, """{"name":"e-1"}""");
        var starter = Starter();

        await starter.StartAsync(ImportBatchStageRuns.MapStage, Batch, Run, CancellationToken.None);
        await starter.StartAsync(ImportBatchStageRuns.MapStage, Batch, Run, CancellationToken.None);

        _azure.Body.Should().Contain("i:2");
    }

    [Theory]
    [InlineData("""{"containers":[{"name":"a","image":"i"},{"name":"b","image":"i"}]}""")]
    [InlineData("""{"containers":[]}""")]
    [InlineData("""{"containers":[{"name":"a","image":"i"}],"initContainers":[{"name":"b","image":"i"}]}""")]
    [InlineData("""{"containers":[{"name":"a","image":"i"}],"volumes":[{"name":"v"}]}""")]
    [InlineData("""{"containers":[{"name":"a","image":"i","volumeMounts":[{"volumeName":"v"}]}]}""")]
    [InlineData("""{"containers":[{"name":"a","image":"i","probes":[{"type":"Liveness"}]}]}""")]
    [InlineData("""{"containers":[{"name":"a","image":"i","aNewMember":"x"}]}""")]
    [InlineData("""{"containers":[{"name":"a"}]}""")]
    [InlineData("""{"containers":null}""")]
    [InlineData("""{}""")]
    public async Task Start_OfAJobThatAStartBodyCannotCarry_SendsNothing(string template)
    {
        _azure.Job = () => JobAnswer(template);

        (await StartAsync()).Outcome.Should().Be(OnboardingJobStartOutcome.Failed);

        _azure.Calls.Should().ContainSingle().Which.Should().StartWith("GET ");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Start_WhenTheJobCannotBeRead_SendsNothing(HttpStatusCode status)
    {
        _azure.Job = () => Json(status, "{}");

        (await StartAsync()).Outcome.Should().Be(OnboardingJobStartOutcome.Failed);

        _azure.Calls.Should().ContainSingle();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Start_ThatAzureRefuses_Failed_IsNotRepeated_AndAzuresTextStaysOut(HttpStatusCode status)
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.Start = () => Json(status, $$$$"""{"error":{"message":"{{{{Secret}}}}"}}""");

        var start = await StartAsync();

        start.Outcome.Should().Be(OnboardingJobStartOutcome.Failed);
        _azure.Calls.Count(c => c.StartsWith("POST ", StringComparison.Ordinal)).Should().Be(1);
        start.ToString().Should().NotContain(Secret);
        _log.Lines.Should().ContainSingle().Which.Should().Contain(Run.ToString()).And.Contain(((int)status).ToString())
            .And.NotContain(Secret).And.NotContain("made-up-token");
    }

    [Fact]
    public async Task Start_WhenTheJobIsNotReadInTime_Failed_AndSendsNothing()
    {
        _azure.HangsAt = Job;
        _time.Expires = OnboardingJobStarter.ReadTimeLimit;

        (await StartAsync().WaitAsync(WellBelowTheClientsOwnLimit)).Outcome.Should().Be(OnboardingJobStartOutcome.Failed);

        _azure.Calls.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_AcceptedButNotFoundInTime_IsUnconfirmed_WhateverTheListAnswersThen(bool answersAfterTheLimit)
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.Start = () =>
        {
            _time.Expires = OnboardingJobStarter.ReadTimeLimit; // from here on: the looks, not the read of the job
            return Json(HttpStatusCode.Accepted, "");
        };
        _azure.HangsAt = Job + "/executions";
        _azure.AfterTheHang = answersAfterTheLimit ? () => throw new InvalidOperationException(Secret) : null;

        (await StartAsync().WaitAsync(WellBelowTheClientsOwnLimit)).Should().Be(new OnboardingJobStart(OnboardingJobStartOutcome.Unconfirmed));

        _log.Lines.Should().Contain(l => l.Contains("was not found") && l.Contains(Run.ToString())).And.NotContain(l => l.Contains(Secret));
    }

    [Fact]
    public async Task Execution_WhenTheListIsNotReadInTime_IsUnknown()
    {
        _azure.HangsAt = Job + "/executions";
        _time.Expires = OnboardingJobStarter.ReadTimeLimit;

        (await ReadAsync().WaitAsync(WellBelowTheClientsOwnLimit)).State.Should().Be(OnboardingJobExecutionState.Unknown);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACancelledCaller_GetsTheCancellation_NotTheFaultsText(bool starts)
    {
        using var request = new CancellationTokenSource();
        _token.BeforeTheAnswer = request.Cancel;
        _token.Fault = new InvalidOperationException(Secret);
        var starter = Starter();

        Func<Task> call = starts
            ? () => starter.StartAsync(ImportBatchStageRuns.MapStage, Batch, Run, request.Token)
            : () => starter.ReadExecutionAsync(Run, request.Token);

        (await call.Should().ThrowAsync<OperationCanceledException>()).Which.ToString().Should().NotContain(Secret);
        _azure.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Start_ThatGetsNoAnswerInTime_Failed_AndIsNotRepeated()
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.HangsAt = Job + "/start";
        _time.Expires = OnboardingJobStarter.StartTimeLimit;

        (await StartAsync().WaitAsync(WellBelowTheClientsOwnLimit)).Outcome.Should().Be(OnboardingJobStartOutcome.Failed);

        _azure.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task Start_WhoseConnectionBreaks_Failed_AndTheFaultsTextStaysOut()
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.Start = () => throw new HttpRequestException(Secret);

        (await StartAsync()).Outcome.Should().Be(OnboardingJobStartOutcome.Failed);

        _log.Lines.Should().ContainSingle().Which.Should().NotContain(Secret);
    }

    [Fact]
    public async Task Start_ThatWasSent_HasItsOutcome_AlsoWhenTheRequestIsCancelled()
    {
        using var request = new CancellationTokenSource();
        _azure.Job = () => JobAnswer(Template);
        _azure.Start = () =>
        {
            request.Cancel();
            return Json(HttpStatusCode.OK, """{"name":"e-1"}""");
        };

        var start = await Starter().StartAsync(ImportBatchStageRuns.MapStage, Batch, Run, request.Token);

        start.Outcome.Should().Be(OnboardingJobStartOutcome.Started);
    }

    [Fact]
    public async Task Start_CancelledBeforeItIsSent_Throws_AndSendsNothing()
    {
        using var request = new CancellationTokenSource();
        _azure.Job = () =>
        {
            request.Cancel();
            return JobAnswer(Template);
        };

        var start = () => Starter().StartAsync(ImportBatchStageRuns.MapStage, Batch, Run, request.Token);

        await start.Should().ThrowAsync<OperationCanceledException>();
        _azure.Calls.Should().ContainSingle();
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted, "")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, "")]
    [InlineData(HttpStatusCode.OK, """{"name":"a name\nwith a line"}""")]
    public async Task Start_AcceptedWithoutAName_IsFoundByItsRun_NotByTheNewest(HttpStatusCode status, string answer)
    {
        var looks = 0;
        _azure.Job = () => JobAnswer(Template);
        _azure.Start = () => Json(status, answer);
        _azure.List = _ => ++looks < 2
            ? List(null, Execution("newest", "Running", Guid.NewGuid()))
            : List(null, Execution("newest", "Running", Guid.NewGuid()), Execution("mine", "Running", Run));

        (await StartAsync()).Should().Be(new OnboardingJobStart(OnboardingJobStartOutcome.Started, "mine"));

        _azure.Calls.Count(c => c.StartsWith("POST ", StringComparison.Ordinal)).Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Start_AcceptedButNeverFound_IsUnconfirmed_AndNothingIsStartedAgain(bool canBeRead)
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.Start = () => Json(HttpStatusCode.Accepted, "");
        _azure.List = _ => canBeRead ? List(null) : Json(HttpStatusCode.Forbidden, "{}");

        (await StartAsync()).Should().Be(new OnboardingJobStart(OnboardingJobStartOutcome.Unconfirmed));

        _azure.Calls.Count(c => c.StartsWith("POST ", StringComparison.Ordinal)).Should().Be(1);
        _azure.Calls.Count(c => c.Contains("/executions", StringComparison.Ordinal)).Should().Be(OnboardingJobStarter.LookUps);
    }

    [Theory]
    [InlineData("load")]
    [InlineData("rollback")]
    [InlineData("Map")]
    [InlineData("map --batch x")]
    [InlineData("")]
    public async Task Start_OfAnotherStage_IsRefusedBeforeAnyCall(string stage)
    {
        var start = () => Starter().StartAsync(stage, Batch, Run, CancellationToken.None);

        await start.Should().ThrowAsync<ArgumentException>();
        _azure.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutAnId_OrAJob_NothingIsCalled()
    {
        var starter = Starter();
        await ((Func<Task>)(() => starter.StartAsync("map", Guid.Empty, Run, CancellationToken.None))).Should().ThrowAsync<ArgumentException>();
        await ((Func<Task>)(() => starter.StartAsync("map", Batch, Guid.Empty, CancellationToken.None))).Should().ThrowAsync<ArgumentException>();
        await ((Func<Task>)(() => starter.ReadExecutionAsync(Guid.Empty, CancellationToken.None))).Should().ThrowAsync<ArgumentException>();
        starter.IsConfigured.Should().BeTrue();

        var unset = Starter(job: " ");
        unset.IsConfigured.Should().BeFalse();
        await ((Func<Task>)(() => unset.StartAsync("map", Batch, Run, CancellationToken.None))).Should().ThrowAsync<InvalidOperationException>();
        await ((Func<Task>)(() => unset.ReadExecutionAsync(Run, CancellationToken.None))).Should().ThrowAsync<InvalidOperationException>();
        _azure.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Succeeded", OnboardingJobExecutionState.Ended)]
    [InlineData("Failed", OnboardingJobExecutionState.Ended)]
    [InlineData("Stopped", OnboardingJobExecutionState.Ended)]
    [InlineData("Running", OnboardingJobExecutionState.Running)]
    [InlineData("Processing", OnboardingJobExecutionState.Running)]
    [InlineData("Degraded", OnboardingJobExecutionState.Running)]
    [InlineData("Unknown", OnboardingJobExecutionState.Running)]
    [InlineData("ANewState", OnboardingJobExecutionState.Running)]
    public async Task Execution_OnlyAKnownEnd_HasEnded(string status, OnboardingJobExecutionState expected)
    {
        _azure.List = _ => List(null, Execution("other", "Running", Guid.NewGuid()), Execution("mine", status, Run));

        (await ReadAsync()).Should().Be(new OnboardingJobExecution(expected, "mine"));
    }

    [Theory]
    [InlineData("N")]
    [InlineData("B")]
    public async Task Execution_ThatNamesTheRunInAnotherFormTheJobReads_IsItsOwn(string form)
    {
        _azure.List = _ => List(null, Execution("mine", "Running", Run).Replace(Run.ToString("D"), Run.ToString(form), StringComparison.Ordinal));

        (await ReadAsync()).State.Should().Be(OnboardingJobExecutionState.Running);
    }

    [Fact]
    public async Task Execution_WhenTheRunHasTwo_EndsOnlyWithTheLast()
    {
        _azure.List = _ => List(null, Execution("one", "Failed", Run), Execution("two", "Running", Run));

        (await ReadAsync()).State.Should().Be(OnboardingJobExecutionState.Running);
    }

    [Fact]
    public async Task Execution_OnALaterPage_IsFound()
    {
        _azure.List = page => page == 1
            ? List(JobUrl.Replace("resourceGroups", "resourcegroups", StringComparison.Ordinal) + "/executions" + Version + "&$skipToken=2", Execution("other", "Running", Guid.NewGuid()))
            : List(null, Execution("mine", "Succeeded", Run));

        (await ReadAsync()).Should().Be(new OnboardingJobExecution(OnboardingJobExecutionState.Ended, "mine"));
    }

    [Fact]
    public async Task Execution_NotInAListReadToItsEnd_IsNotFound_WithTheJobsOwnTimeout()
    {
        _azure.Job = () => JobAnswer(Template, "50000");
        _azure.List = _ => List(null,
            Execution("other", "Running", Guid.NewGuid()),
            """{"name":"by-hand","properties":{"status":"Running","template":{"containers":[{"name":"j","image":"i"}]}}}""");

        (await ReadAsync()).Should().Be(
            new OnboardingJobExecution(OnboardingJobExecutionState.NotFound, null, TimeSpan.FromSeconds(50000)));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("null")]
    [InlineData("\"43200\"")]
    public async Task Execution_NotFound_ButTheJobsTimeoutIsNotClear_IsUnknown(string timeout)
    {
        _azure.Job = () => JobAnswer(Template, timeout);
        _azure.List = _ => List(null);

        (await ReadAsync()).Should().Be(new OnboardingJobExecution(OnboardingJobExecutionState.Unknown));
    }

    public static TheoryData<string, string> UnclearEntries => new()
    {
        { "no template", """{"name":"x","properties":{"status":"Running"}}""" },
        { "no containers", """{"name":"x","properties":{"status":"Running","template":{}}}""" },
        { "an argument that is no text", """{"name":"x","properties":{"template":{"containers":[{"args":["--stage",1]}]}}}""" },
        { "an argument that is null", """{"name":"x","properties":{"template":{"containers":[{"args":["--stage",null]}]}}}""" },
        { "the arguments as one text", $$$$"""{"name":"x","properties":{"template":{"containers":[{"args":["--correlation-id {{{{Run}}}}"]}]}}}""" },
        { "the run id without hyphens in another place", $$$$"""{"name":"x","properties":{"template":{"containers":[{"args":["x{{{{Run:N}}}}"]}]}}}""" },
        { "the run id as the batch", $$$$"""{"name":"x","properties":{"status":"Succeeded","template":{"containers":[{"args":["--batch","{{{{Run}}}}"]}]}}}""" },
        { "this run without a state", $$$$"""{"name":"x","properties":{"template":{"containers":[{"args":["--correlation-id","{{{{Run}}}}"]}]}}}""" },
    };

    [Theory]
    [MemberData(nameof(UnclearEntries))]
    public async Task Execution_WithOneEntryThatIsNotClear_IsUnknown(string why, string entry)
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.List = _ => List(null, entry);

        (await ReadAsync()).State.Should().Be(OnboardingJobExecutionState.Unknown, why);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"value":null}""")]
    [InlineData("""not json""")]
    public async Task Execution_WhenTheListIsInAnotherForm_IsUnknown(string answer)
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.List = _ => Json(HttpStatusCode.OK, answer);

        (await ReadAsync()).State.Should().Be(OnboardingJobExecutionState.Unknown);
    }

    [Fact]
    public async Task Execution_WhenALaterPageIsRefused_IsUnknown_AlsoIfTheRunWasSeen()
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.List = page => page == 1
            ? List(JobUrl + "/executions" + Version + "&page=2", Execution("mine", "Succeeded", Run))
            : Json(HttpStatusCode.Forbidden, "{}");

        (await ReadAsync()).State.Should().Be(OnboardingJobExecutionState.Unknown);
    }

    [Fact]
    public async Task Execution_WhenThePagesDoNotEnd_IsUnknown_AtTheBound()
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.List = page => List(JobUrl + "/executions" + Version + "&page=" + page);

        (await ReadAsync()).State.Should().Be(OnboardingJobExecutionState.Unknown);

        _azure.Calls.Should().HaveCount(OnboardingJobStarter.MaxPages);
    }

    [Theory]
    [InlineData("https://example.com" + Job + "/executions?page=2")]
    [InlineData("http://management.azure.com" + Job + "/executions?page=2")]
    [InlineData("https://management.azure.com:8443" + Job + "/executions?page=2")]
    [InlineData("https://user@management.azure.com" + Job + "/executions?page=2")]
    [InlineData("https://management.azure.com" + Job + "2/executions?page=2")]
    [InlineData("https://management.azure.com" + Job + "/executions/../../other/executions?page=2")]
    [InlineData("/executions?page=2")]
    public async Task Execution_ANextPageThatIsNotThisJobs_IsNotFollowed(string link)
    {
        _azure.Job = () => JobAnswer(Template);
        _azure.List = _ => List(link);

        (await ReadAsync()).State.Should().Be(OnboardingJobExecutionState.Unknown);

        _azure.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task Execution_WhenNoTokenIsGiven_IsUnknown_AndNothingIsCalled()
    {
        _token.Fault = new InvalidOperationException(Secret);

        (await ReadAsync()).State.Should().Be(OnboardingJobExecutionState.Unknown);

        _azure.Calls.Should().BeEmpty();
        _log.Lines.Should().ContainSingle().Which.Should().NotContain(Secret);
    }

    [Fact]
    public void TheModulesClient_FollowsNoRedirect_AndHasNoHandlerThatCouldRepeatAStart()
    {
        using var services = Services(Job, azure: null);

        var handler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(OnboardingJobStarter.HttpClientName);
        var chain = new List<HttpMessageHandler>();
        for (var at = handler; at is not null; at = (at as DelegatingHandler)?.InnerHandler)
        {
            chain.Add(at);
        }

        chain[^1].Should().BeOfType<SocketsHttpHandler>().Which.AllowAutoRedirect.Should().BeFalse();
        chain.SkipLast(1).Should().OnlyContain(h => h.GetType().Namespace!.StartsWith("Microsoft.Extensions.Http", StringComparison.Ordinal)
            && (h.GetType().Name.Contains("Logging") || h.GetType().Name.Contains("Lifetime")));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData(Job, true)]
    [InlineData("  " + Job + " ", true)]
    [InlineData(Job + "/", false)]
    [InlineData(Job + "/start", false)]
    [InlineData(Job + "?x=1", false)]
    [InlineData(Job + "\n", true)] // trimmed
    [InlineData(Job + "\n/x", false)]
    [InlineData("https://management.azure.com" + Job, false)]
    [InlineData("/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg/providers/Microsoft.App/containerApps/x1", false)]
    [InlineData("/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/../providers/Microsoft.App/jobs/x1", false)]
    [InlineData("/subscriptions/not-a-guid/resourceGroups/rg/providers/Microsoft.App/jobs/x1", false)]
    public void TheSetting_IsAWholeJobId_OrEmpty(string? value, bool isValid)
    {
        var result = new OnboardingAdminOptionsValidator().Validate(null, new OnboardingAdminOptions { JobResourceId = value });

        result.Succeeded.Should().Be(isValid);
        if (!isValid)
        {
            result.FailureMessage.Should().Contain("OnboardingAdmin:JobResourceId").And.NotContain(value!);
        }
    }

    private Task<OnboardingJobStart> StartAsync() =>
        Starter().StartAsync(ImportBatchStageRuns.MapStage, Batch, Run, CancellationToken.None);

    private Task<OnboardingJobExecution> ReadAsync() => Starter().ReadExecutionAsync(Run, CancellationToken.None);

    private OnboardingJobStarter Starter(string job = Job) => Services(job, _azure).GetRequiredService<OnboardingJobStarter>();

    private ServiceProvider Services(string job, HttpMessageHandler? azure)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OnboardingAdmin:JobResourceId"] = job }).Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.ClearProviders());
        services.AddOnboardingAdminModule(configuration);
        services.AddSingleton<TokenCredential>(_token);
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<ILogger<OnboardingJobStarter>>(_log);
        if (azure is not null)
        {
            services.AddHttpClient(OnboardingJobStarter.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => azure);
        }

        return services.BuildServiceProvider();
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage JobAnswer(string template, string timeout = "43200") =>
        Json(HttpStatusCode.OK, $$$"""{"properties":{"configuration":{"replicaTimeout":{{{timeout}}}},"template":{{{template}}}}}""");

    private static HttpResponseMessage List(string? next, params string[] executions) =>
        Json(HttpStatusCode.OK, $$$$"""{"value":[{{{{string.Join(",", executions)}}}}],"nextLink":{{{{JsonSerializer.Serialize(next)}}}}}""");

    private static string Execution(string name, string status, Guid run) => $$$$"""
        {"name":"{{{{name}}}}","properties":{"status":"{{{{status}}}}","template":{"containers":[{"name":"j","args":["--stage","map","--batch","{{{{Batch}}}}","--correlation-id","{{{{run}}}}"]}]}}}
        """;

    /// <summary>Azure Resource Manager, for this one job. A call it has no answer for fails the test through its outcome.</summary>
    private sealed class FakeAzure : HttpMessageHandler
    {
        private int _pages;

        public Func<HttpResponseMessage> Job { get; set; } = () => throw new InvalidOperationException("the job was not expected to be read");
        public Func<HttpResponseMessage> Start { get; set; } = () => throw new InvalidOperationException("no start was expected");
        public Func<int, HttpResponseMessage> List { get; set; } = _ => throw new InvalidOperationException("no list was expected");
        public string? HangsAt { get; set; }
        public Func<HttpResponseMessage>? AfterTheHang { get; set; }
        public List<string> Calls { get; } = [];
        public List<string?> Tokens { get; } = [];
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add($"{request.Method} {request.RequestUri}");
            Tokens.Add(request.Headers.Authorization?.ToString());
            if (request.RequestUri!.AbsolutePath == HangsAt)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException) when (AfterTheHang is not null)
                {
                    return AfterTheHang();
                }
            }

            if (request.Method == HttpMethod.Post)
            {
                Body = await request.Content!.ReadAsStringAsync(CancellationToken.None);
                return Start();
            }

            return request.RequestUri.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal) ? List(++_pages) : Job();
        }
    }

    private sealed class Token : TokenCredential
    {
        public Exception? Fault { get; set; }
        public Action? BeforeTheAnswer { get; set; }
        public List<string> Scopes { get; } = [];

        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) => throw new NotSupportedException();

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct)
        {
            Scopes.AddRange(context.Scopes);
            BeforeTheAnswer?.Invoke();
            return Fault is null ? new(new AccessToken("made-up-token", DateTimeOffset.MaxValue)) : throw Fault;
        }
    }

    /// <summary>A clock that passes the waits between two looks at once, and lets one time limit run out when a test says so.</summary>
    private sealed class FakeTime : TimeProvider
    {
        public TimeSpan? Expires { get; set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state,
                dueTime == OnboardingJobStarter.LookUpInterval || dueTime == Expires ? TimeSpan.FromMilliseconds(20) : Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
    }

    private sealed class LogLines : ILogger<OnboardingJobStarter>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }
}
