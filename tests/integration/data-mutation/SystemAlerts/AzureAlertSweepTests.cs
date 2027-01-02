using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Api.Admin;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// What a run of <c>system-alert-sweep</c> writes for fired Azure alerts (admin-monitoring-list-r1 FR-26), with the real
/// <see cref="AzureAlertReader"/> as <c>SystemAlertsModule</c> registers it, the real <see cref="SystemAlertService"/> and an in-memory
/// table. Azure's answers and its token are made up; no call leaves the test.
/// </summary>
public sealed class AzureAlertSweepTests
{
    private const string Table = "sprk_systemalert";
    private const string JobsQueue = "sdap-jobs";
    private const string ResourceGroup = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-example";
    private const string NextPage = "https://management.azure.com" + ResourceGroup + "/next-page?skiptoken=2";
    private const string AiRule = "sdap-test-ai-failure-rate";
    private const int Open = 100000000;
    private const int Closed = 100000002;

    private readonly InMemoryDataverse _rows = new();
    private readonly FakeDlqServiceBus _bus = new();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly FakeAzure _azure = new();
    private readonly FakeCredential _credential = new();
    private readonly SystemAlertOptions _alertOptions = new() { Enabled = true, AzureResourceGroupId = ResourceGroup };
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 4, 5, 30, 0, TimeSpan.Zero));

    [Fact]
    public async Task Run_FiredAlertOfEachKnownRule_OpensTheRowOfItsCode()
    {
        (string Rule, string Key, SystemAlertSeverity Severity)[] known =
        [
            (AiRule, "azure:ai-failure-rate", SystemAlertSeverity.Critical),
            ("sdap-test-circuit-breaker-open", "azure:circuit-breaker-open", SystemAlertSeverity.Critical),
            ("sdap-test-rag-high-latency", "azure:search-slow", SystemAlertSeverity.Warning),
            ("sdap-test-tool-failures", "azure:tool-failures", SystemAlertSeverity.Warning),
            ("sdap-test-cache-miss-spike", "azure:cache-miss-spike", SystemAlertSeverity.Warning),
            ("sdap-test-high-token-usage", "azure:token-usage-high", SystemAlertSeverity.Warning),
            ("sdap-test-ontology-writer-failures", "azure:ontology-writer-failures", SystemAlertSeverity.Critical),
            ("sdap-test-ontology-evaluator-stalled", "azure:ontology-evaluator-stalled", SystemAlertSeverity.Critical),
            ("redis-cache-hit-rate-low-test", "azure:redis-hit-rate-low", SystemAlertSeverity.Warning),
            ("redis-cache-p95-latency-high-test", "azure:redis-slow", SystemAlertSeverity.Warning),
            ("redis-cache-memory-high-test", "azure:redis-memory-high", SystemAlertSeverity.Warning),
            ("notification-playbook-total-failure-test", "azure:notification-total-failure", SystemAlertSeverity.Critical),
            ("notification-playbook-every-user-skipped-test", "azure:notification-all-skipped", SystemAlertSeverity.Warning),
        ];
        _azure.Answer(Page(known.Select(alert => Alert(alert.Rule)).ToArray()));

        var result = await RunAsync();

        result.Success.Should().BeTrue();
        _rows.Writes.Select(write => ((string)write.Fields["sprk_key"]!, ((OptionSetValue)write.Fields["sprk_severity"]!).Value))
            .Should().BeEquivalentTo(known.Select(alert => (alert.Key, (int)alert.Severity)));
    }

    [Fact]
    public async Task Run_AlertsOfOneKindOnSeveralPages_WritesOneRowWithTheNumberFiredAndTheNewestId()
    {
        const string Newest = "11111111-2222-3333-4444-555555555555";
        _azure.Answer(
            Page([Alert(AiRule, startedAt: "05:00"), Alert("other-AI-Failure-Rate", "Resolved", startedAt: "05:20")], NextPage),
            Page([Alert("third-ai-failure-rate", id: Newest, startedAt: "05:10")]));

        await RunAsync();

        _rows.Writes.Should().ContainSingle();
        var row = Row(SystemAlertCode.AzureAiFailureRate);
        row.GetAttributeValue<int>("sprk_affected").Should().Be(2);
        row.GetAttributeValue<string>("sprk_correlationid").Should().Be(Newest);
        _azure.Requests.Select(request => request.Url).Should().Equal(
            "https://management.azure.com" + ResourceGroup
                + "/providers/Microsoft.AlertsManagement/alerts?api-version=2019-03-01&timeRange=30d&pageCount=250&includeContext=false",
            NextPage);
        _azure.Requests.Should().OnlyContain(request => request.Authorization == "Bearer made-up-token");
        _credential.Scopes.Should().Equal("https://management.azure.com/.default");
    }

    [Fact]
    public async Task Run_FiredAlertsOfUnknownRules_RaiseTheGeneralRowAndKeepTheNamesInTheLog()
    {
        _azure.Answer(Page([Alert("Kestrel-rule"), Alert("Kestrel-rule"), Alert("Kestrel-second"), Alert("Kestrel-quiet", "Resolved")]));

        await RunAsync();

        _rows.Writes.Should().ContainSingle().Which.Fields.Values.Should().NotContain(
            value => value is string && ((string)value).Contains("Kestrel"));
        var row = Row(SystemAlertCode.AzureOther);
        row.GetAttributeValue<string>("sprk_key").Should().Be("azure:other");
        row.GetAttributeValue<int>("sprk_affected").Should().Be(3);
        _logs.AllText().Should().Contain("Kestrel-rule").And.Contain("Kestrel-second");
    }

    [Fact]
    public async Task Run_AnyAnswer_LogsHowManyAlertsAzureReturnedAndHowManyAreFired()
    {
        _azure.Answer(Page([Alert("Kestrel-rule"), Alert("Kestrel-quiet", "Resolved"), Alert("Kestrel-quiet", "Resolved")]));
        await RunAsync();
        _logs.AllText().Should().Contain("Azure returned 3 alerts, 1 of them fired");

        _azure.Answer(Page([]));
        await RunAsync();
        _logs.AllText().Should().Contain("Azure returned 0 alerts, 0 of them fired");
    }

    [Fact]
    public async Task Run_FiredAlertOfAnUnknownRuleWithLineBreaksAndALongName_LogsOneShortLine()
    {
        var start = "Kestrel\r\nSecond\u2028Third";
        _azure.Answer(Page([Alert(start + new string('x', 500) + "END")]));

        await RunAsync();

        var text = _logs.AllText();
        text.Should().Contain("Kestrel  Second Third" + new string('x', AzureAlertReader.MaxRuleNameLength - start.Length));
        text.Should().NotContain(new string('x', AzureAlertReader.MaxRuleNameLength - start.Length + 1)).And.NotContain("END");
    }

    [Theory]
    [InlineData(true, Closed)]
    [InlineData(false, Open)] // an answer without an alert of this kind says nothing about it
    public async Task Run_LaterAnswer_ClosesTheRowOnlyWhenItsAlertsComeBackResolved(bool returned, int status)
    {
        _azure.Answer(Page([Alert(AiRule)]));
        await RunAsync();
        _azure.Answer(Page(returned ? [Alert(AiRule, "Resolved")] : []));

        var result = await RunAsync();

        result.Success.Should().BeTrue();
        Row(SystemAlertCode.AzureAiFailureRate).GetAttributeValue<OptionSetValue>("sprk_alertstatus").Value.Should().Be(status);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("no token")]
    [InlineData("failed")]
    [InlineData("not json")]
    [InlineData("other form")]
    [InlineData("second page fails")]
    [InlineData("too many pages")]
    [InlineData("too slow")]
    public async Task Run_ReadNotComplete_ChangesNoAzureRowAndStillChecksTheQueues(string fault)
    {
        _azure.Answer(Page([Alert(AiRule)]));
        await RunAsync();
        var before = _rows.Writes.Count;

        // What a partial read would act on: it closes one row and opens another.
        object[] partial = [Alert(AiRule, "Resolved"), Alert("redis-cache-memory-high-test")];
        _azure.Answer((request, ct) =>
        {
            switch (fault)
            {
                case "refused":
                    return Json(HttpStatusCode.Forbidden, "{}");
                case "failed":
                    throw new HttpRequestException("unreachable");
                case "not json":
                    return Json(HttpStatusCode.OK, "<html>");
                case "other form":
                    return Json(HttpStatusCode.OK, Page([.. partial, new { id = "x" }]));
                case "second page fails":
                    return request == 1
                        ? Json(HttpStatusCode.OK, Page(partial, NextPage))
                        : Json(HttpStatusCode.InternalServerError, "{}");
                case "too many pages":
                    return Json(HttpStatusCode.OK, Page(partial, request < 100 ? NextPage : null));
                default:
                    _time.Advance(TimeSpan.FromMinutes(2));
                    ct.ThrowIfCancellationRequested();
                    return Json(HttpStatusCode.OK, Page(partial));
            }
        });
        _credential.Fails = fault == "no token";
        _bus.AddRaw(JobsQueue, "{}", "MaxRetriesExceeded");

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("1 of 6 sources could not be read.");
        _rows.Writes.Skip(before).Should().ContainSingle("only the queue's row changes")
            .Which.Fields["sprk_key"].Should().Be("queues:failed:" + JobsQueue);
    }

    [Theory]
    [InlineData("http://management.azure.com/next")]
    [InlineData("https://example.com/next")]
    [InlineData("https://management.azure.com.example.com/next")]
    [InlineData("https://management.azure.com:8443/next")]
    public async Task Run_NextPageOutsideAzureResourceManager_IsNotFollowedAndChangesNothing(string link)
    {
        _azure.Answer(Page([Alert(AiRule)], link), Page([]));

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        _azure.Requests.Should().ContainSingle("the token goes nowhere else");
        _rows.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task Run_WithoutAResourceGroup_AsksAzureForNothing(string? setting)
    {
        _alertOptions.AzureResourceGroupId = setting;

        var result = await RunAsync();

        (result.Success, result.ProcessedItems).Should().Be((true, 5), "the queues, the list of held e-mails and the daily renewal check are the only sources");
        _azure.Requests.Should().BeEmpty();
        _credential.Scopes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("rg-example")]
    [InlineData(ResourceGroup + "/providers/other?x=1")]
    public async Task Run_SettingThatIsNoResourceGroupId_MakesNoCallAndIsNotSuccessful(string setting)
    {
        _alertOptions.AzureResourceGroupId = setting;

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        _azure.Requests.Should().BeEmpty();
        _credential.Scopes.Should().BeEmpty();
    }

    private static object Alert(string rule, string condition = "Fired", string? id = null, string startedAt = "05:00") => new
    {
        id = $"{ResourceGroup}/providers/Microsoft.AlertsManagement/alerts/{id ?? Guid.NewGuid().ToString()}",
        properties = new
        {
            essentials = new
            {
                alertRule = $"{ResourceGroup}/providers/microsoft.insights/metricAlerts/{rule}",
                monitorCondition = condition,
                startDateTime = $"2026-03-04T{startedAt}:00.0000000Z",
            },
        },
    };

    private static string Page(object[] alerts, string? nextLink = null) => JsonSerializer.Serialize(new { value = alerts, nextLink });

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private Entity Row(SystemAlertCode code) => _rows.Get(Table, SystemAlertProblem.For(code, null)!.RowId);

    private async Task<JobRunResult> RunAsync()
    {
        var registrations = new ServiceCollection();
        registrations.AddSystemAlertsModule();
        registrations.AddHttpClient(AzureAlertReader.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _azure);
        registrations.AddSingleton<TokenCredential>(_credential);
        registrations.AddSingleton<TimeProvider>(_time);
        registrations.AddScoped(_ => new DeadLetterQueueService(
            _bus.Client,
            new CommunicationTelemetry(),
            Options.Create(new ServiceBusOptions { QueueName = JobsQueue, IntakeEngineCompletionQueueName = "intake-done" }),
            NullLogger<DeadLetterQueueService>.Instance));
        registrations.AddScoped(_ => new RenewalCheckSource().Question(_time));
        using var services = registrations.BuildServiceProvider();
        var options = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == _alertOptions);
        var alerts = new SystemAlertService(
            _rows.Object,
            options,
            new SystemAlertRecipients(
                _rows.Object, new ConfigurationBuilder().Build(), options, Mock.Of<ISystemUserIdentityResolver>(),
                Mock.Of<IServiceScopeFactory>(), NullLogger<SystemAlertRecipients>.Instance),
            new NotificationService(_rows.Object, NullLogger<NotificationService>.Instance),
            Mock.Of<IServiceScopeFactory>(),
            Options.Create(new DataverseOptions()),
            _time,
            _logs.CreateLogger<SystemAlertService>());
        var job = new SystemAlertSweepJob(
            services.GetRequiredService<IServiceScopeFactory>(), alerts, options, _time, _logs.CreateLogger<SystemAlertSweepJob>());

        return await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), Guid.NewGuid().ToString(), JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);
    }

    /// <summary>Azure Resource Manager: answers each request by its number, from 1, and keeps what was asked.</summary>
    private sealed class FakeAzure : HttpMessageHandler
    {
        private Func<int, CancellationToken, HttpResponseMessage> _answer = (_, _) => throw new InvalidOperationException("no answer set");

        public List<(string Url, string? Authorization)> Requests { get; } = [];

        public void Answer(params string[] pages) => Answer((request, _) => Json(HttpStatusCode.OK, pages[request - 1]));

        public void Answer(Func<int, CancellationToken, HttpResponseMessage> answer)
        {
            _answer = answer;
            Requests.Clear();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString()));
            return Task.FromResult(_answer(Requests.Count, cancellationToken));
        }
    }

    private sealed class FakeCredential : TokenCredential
    {
        public bool Fails { get; set; }

        public List<string> Scopes { get; } = [];

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The reader asks asynchronously.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scopes.AddRange(requestContext.Scopes);
            return Fails
                ? throw new CredentialUnavailableException("no identity")
                : ValueTask.FromResult(new AccessToken("made-up-token", DateTimeOffset.MaxValue));
        }
    }
}
