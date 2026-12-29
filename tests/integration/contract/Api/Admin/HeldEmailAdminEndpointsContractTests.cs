using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Api.Admin;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// The admin commands for held inbound e-mail (admin-monitoring-list-r1 FR-22): <c>GET /api/admin/communications/held</c>,
/// <c>POST .../{sequenceNumber}/send-again</c> and <c>DELETE .../{sequenceNumber}</c>. The real BFF host (real <c>SystemAdmin</c> policy,
/// routes and <see cref="DeadLetterQueueService"/>) over a fake Service Bus.
/// </summary>
public sealed class HeldEmailAdminEndpointsContractTests : IClassFixture<HeldEmailAdminEndpointsContractTests.Host>
{
    private const string Base = "/api/admin/communications/held";
    private const string Queue = "sdap-communication";
    private const string Secret = "Kestrel exhibits from counsel@firm.example";
    private static readonly Guid Communication = Guid.Parse("26250000-0000-4000-8000-0000000000f1");

    private readonly Host _host;

    public HeldEmailAdminEndpointsContractTests(Host host)
    {
        _host = host;
        _host.Arrange();
        _host.Logs.Clear();
    }

    private FakeDlqServiceBus Bus => _host.Bus;

    [Theory]
    [InlineData("GET", Base, false, HttpStatusCode.Unauthorized)]
    [InlineData("POST", Base + "/1001/send-again", false, HttpStatusCode.Unauthorized)]
    [InlineData("DELETE", Base + "/1001", false, HttpStatusCode.Unauthorized)]
    [InlineData("GET", Base, true, HttpStatusCode.Forbidden)]
    [InlineData("POST", Base + "/1001/send-again", true, HttpStatusCode.Forbidden)]
    [InlineData("DELETE", Base + "/1001", true, HttpStatusCode.Forbidden)]
    public async Task EveryCommand_WithoutSignInOrRole_IsRefused_AndDoesNotOpenTheQueue(
        string method, string path, bool signedIn, HttpStatusCode expected)
    {
        Hold();
        using var client = signedIn ? _host.CreateNonAdminClient() : _host.CreateUnauthenticatedClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        response.StatusCode.Should().Be(expected);
        Bus.ReceiverQueues.Should().BeEmpty();
        Bus.DeadLettersOf(Queue).Should().ContainSingle();
    }

    [Fact]
    public async Task List_ReadByPages_HasEveryMessageOnce_AlsoWhenTheQueueAnswersWithFewerThanAsked()
    {
        var held = Enumerable.Range(0, 23).Select(_ => Hold().SequenceNumber).ToList();
        Bus.PeekPage = 3;

        var listed = new List<long>();
        string? from = null;
        do
        {
            var (_, page) = await SendAsync(HttpMethod.Get, $"{Base}?top=10&fromSequenceNumber={from}");
            listed.AddRange(page!["emails"]!.AsArray().Select(e => (long)e!["sequenceNumber"]!));
            from = page["nextFromSequenceNumber"]?.ToString();
        }
        while (from is not null);

        listed.Should().Equal(held);
    }

    [Fact]
    public async Task List_ShowsIdsTimeAndCodesOnly()
    {
        var enqueued = DateTimeOffset.UtcNow.AddDays(-1);
        var job = Job();
        job.CorrelationId = "corr-1";
        Bus.AddDeadLetter(Queue, job, "Poisoned", secret: Secret, enqueued: enqueued, extra: Properties("StorageIncomplete", Communication));
        var gone = Hold("LeftMailbox", runReason: "MessageGone");
        var strange = Hold(Secret);
        var strangeCode = Hold("Poisoned", runReason: Secret);
        var addressAsId = Job();
        addressAsId.CorrelationId = "counsel@firm.example";
        Bus.AddDeadLetter(Queue, addressAsId, "MaxRetriesExceeded", secret: Secret);
        Bus.AddRaw(Queue, $"not a job: {Secret}", "InvalidFormat");

        var (status, body) = await SendAsync(HttpMethod.Get, Base);

        status.Should().Be(HttpStatusCode.OK);
        var emails = body!["emails"]!.AsArray();
        emails.Select(e => (string?)e!["reasonCode"]).Should().Equal(
            "StorageIncomplete", "LeftMailbox", "Unknown", "Poisoned", "MaxRetriesExceeded", "InvalidFormat");
        emails.Select(e => (bool)e!["held"]!).Should().Equal(true, false, true, true, true, true);
        emails.Select(e => (string?)e!["sendAgainRefusal"]).Should().Equal(null, null, null, null, null, HeldEmailRefusal.NotAnEmailJob);
        var first = emails[0]!.AsObject();
        first.Select(field => field.Key).Should().BeEquivalentTo(
            "sequenceNumber", "enqueuedOn", "jobId", "correlationId", "reasonCode", "communicationId", "held", "sendAgainRefusal");
        ((Guid)first["jobId"]!, (string?)first["correlationId"], (Guid)first["communicationId"]!).Should().Be((job.JobId, "corr-1", Communication));
        ((DateTimeOffset)first["enqueuedOn"]!).Should().BeCloseTo(enqueued, TimeSpan.FromSeconds(1));
        (emails[5]!["jobId"], emails[5]!["correlationId"]).Should().Be((null, null));
        body.ToJsonString().Should().NotContain("Kestrel").And.NotContain("firm.example").And.NotContain("mailbox-message");
    }

    [Theory]
    [InlineData(null, false, 30)] // not known to be filed: the run itself decides (#4825)
    [InlineData("StorageIncomplete", true, 13)]
    [InlineData("RecordOwnerUnresolved", false, 30)]
    public async Task SendAgain_PutsTheJobBackAsAFirstAttempt_AndTakesItOutOfTheList(string? runReason, bool filed, int daysOld)
    {
        var job = Job();
        job.Attempt = 3;
        job.CreatedAt = DateTimeOffset.UtcNow.AddDays(-daysOld);
        var other = Hold();
        var message = Bus.AddDeadLetter(Queue, job, "Poisoned", enqueued: DateTimeOffset.UtcNow.AddDays(-daysOld),
            extra: Properties(runReason, filed ? Communication : null));

        var (status, _) = await SendAsync(HttpMethod.Post, $"{Base}/{message.SequenceNumber}/send-again");

        status.Should().Be(HttpStatusCode.Accepted);
        var sent = Bus.Sent.Should().ContainSingle().Which;
        sent.Queue.Should().Be(Queue);
        var again = JsonSerializer.Deserialize<JobContract>(sent.Message.Body, FakeDlqServiceBus.Json)!;
        (again.JobId, again.Attempt, again.CreatedAt).Should().Be((job.JobId, 1, job.CreatedAt));
        Bus.DeadLettersOf(Queue).Should().ContainSingle().Which.SequenceNumber.Should().Be(other.SequenceNumber);
        _host.Logs.Text().Should().Contain("sent again by oid=").And.Contain(job.JobId.ToString());
    }

    [Theory]
    [InlineData("Poisoned", "StorageIncomplete", true, 14, 14, HeldEmailRefusal.TooOld)]
    [InlineData("Poisoned", "Other", true, 15, 5, HeldEmailRefusal.TooOld)] // sent again on day 10: that run renewed only some of its markers
    [InlineData("Poisoned", "StorageIncomplete", true, 0, 14, HeldEmailRefusal.TooOld)]
    [InlineData("Poisoned", "TooOldToResume", false, 0, 0, HeldEmailRefusal.TooOld)]
    [InlineData("WrongQueue", null, false, 0, 0, HeldEmailRefusal.NotAnEmailJob)]
    public async Task SendAgain_ThatCannotHelp_Is409_AndNothingMoves(
        string reason, string? runReason, bool filed, int daysOld, int daysOnTheQueue, string expectedCode)
    {
        var job = Job();
        job.CreatedAt = DateTimeOffset.UtcNow.AddDays(-daysOld);
        var message = Bus.AddDeadLetter(Queue, job, reason, enqueued: DateTimeOffset.UtcNow.AddDays(-daysOnTheQueue),
            extra: Properties(runReason, filed ? Communication : null));

        var (status, body) = await SendAsync(HttpMethod.Post, $"{Base}/{message.SequenceNumber}/send-again");

        status.Should().Be(HttpStatusCode.Conflict);
        ((string?)body!["errorCode"]).Should().Be(expectedCode);
        ((string?)body["detail"]).Should().Contain("emove it", "the text says what to do");
        Bus.Sent.Should().BeEmpty();
        Bus.DeadLettersOf(Queue).Should().ContainSingle();
    }

    [Fact]
    public async Task Remove_DeletesThatMessageOnly_AndLogsWhoRemovedWhich()
    {
        var before = Hold();
        var job = Job();
        var message = Bus.AddDeadLetter(Queue, job, "Poisoned", secret: Secret, extra: Properties("IntakeRefused", Communication));
        var after = Hold();

        var (status, _) = await SendAsync(HttpMethod.Delete, $"{Base}/{message.SequenceNumber}");

        status.Should().Be(HttpStatusCode.NoContent);
        Bus.DeadLettersOf(Queue).Select(m => m.SequenceNumber).Should().Equal(before.SequenceNumber, after.SequenceNumber);
        Bus.Sent.Should().BeEmpty();
        var log = _host.Logs.Text();
        log.Should().Contain(
            $"removed by oid=test-admin-jobs-user-id: sequence number {message.SequenceNumber}, job {job.JobId}, reason IntakeRefused, communication {Communication}");
        log.Should().NotContain("Kestrel");
    }

    [Fact]
    public async Task Remove_WhenAnotherActionHoldsTheMessage_Is409_AndNothingIsSaidToBeRemoved()
    {
        var message = Hold();
        Bus.LockedByAnother = true;

        var (status, body) = await SendAsync(HttpMethod.Delete, $"{Base}/{message.SequenceNumber}");

        status.Should().Be(HttpStatusCode.Conflict);
        ((string?)body!["errorCode"]).Should().Be(HeldEmailAdminEndpoints.BusyCode);
        Bus.DeadLettersOf(Queue).Should().ContainSingle();
        _host.Logs.Text().Should().NotContain("removed by");
    }

    [Fact]
    public async Task Remove_WhenTheAnswerOfServiceBusIsLost_Is503_AndTheLogStillSaysWho()
    {
        var message = Hold();
        Bus.AnswerLost = new ServiceBusException(Secret, ServiceBusFailureReason.ServiceTimeout);

        var (status, _) = await SendAsync(HttpMethod.Delete, $"{Base}/{message.SequenceNumber}");

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        Bus.DeadLettersOf(Queue).Should().BeEmpty();
        _host.Logs.Text().Should().Contain($"removal started by oid=test-admin-jobs-user-id: sequence number {message.SequenceNumber}")
            .And.NotContain("removed by");
    }

    [Fact]
    public async Task Remove_ByACallerWithoutAnObjectId_Is401_AndNothingIsRemoved()
    {
        var message = Hold();
        using var client = _host.CreateAdminClient();
        client.DefaultRequestHeaders.Add(AdminJobsFakeAuthHandler.NoObjectIdHeader, "1");

        var response = await client.DeleteAsync($"{Base}/{message.SequenceNumber}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the log could not say who removed it");
        Bus.DeadLettersOf(Queue).Should().ContainSingle();
    }

    [Theory]
    [InlineData("POST", "/999999/send-again")]
    [InlineData("DELETE", "/999999")]
    public async Task Command_ForAMessageThatIsNotThere_Is404(string method, string path)
    {
        Hold();

        var (status, body) = await SendAsync(new HttpMethod(method), Base + path);

        status.Should().Be(HttpStatusCode.NotFound);
        ((string?)body!["errorCode"]).Should().Be(HeldEmailAdminEndpoints.NotFoundCode);
        Bus.DeadLettersOf(Queue).Should().ContainSingle();
    }

    // Beyond the acceptance criteria: a failure must never read as success, because the caller would think the e-mail settled.
    [Theory]
    [InlineData("GET", "", HeldEmailAdminEndpoints.UnavailableCode)]
    [InlineData("DELETE", "/{0}", HeldEmailAdminEndpoints.UnavailableCode)]
    [InlineData("POST", "/{0}/send-again", HeldEmailAdminEndpoints.SendFailedCode)]
    public async Task Command_WhenServiceBusFails_Is503_AndTheMessageStays(string method, string path, string expectedCode)
    {
        var message = Hold();
        var fault = new ServiceBusException(Secret, ServiceBusFailureReason.ServiceCommunicationProblem);
        Bus.ReceiverFault = _ => method == "POST" ? null : fault;
        Bus.SendFault = _ => fault;

        var (status, body) = await SendAsync(new HttpMethod(method), Base + string.Format(path, message.SequenceNumber));

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        ((string?)body!["errorCode"]).Should().Be(expectedCode);
        body.ToJsonString().Should().NotContain("Kestrel");
        Bus.DeadLettersOf(Queue).Should().ContainSingle();
    }

    private static JobContract Job() => new()
    {
        JobType = IncomingCommunicationJobHandler.JobTypeName,
        SubjectId = "mailbox-message",
        CorrelationId = Guid.NewGuid().ToString(),
    };

    private ServiceBusReceivedMessage Hold(string reason = "Poisoned", string? runReason = null) =>
        Bus.AddDeadLetter(Queue, Job(), reason, extra: Properties(runReason, null));

    private static Dictionary<string, object> Properties(string? runReason, Guid? communicationId)
    {
        var properties = new Dictionary<string, object>();
        if (runReason is not null)
        {
            properties[HeldEmail.ReasonProperty] = runReason;
        }

        if (communicationId is { } id)
        {
            properties[HeldEmail.CommunicationIdProperty] = id.ToString("D");
        }

        return properties;
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpMethod method, string path)
    {
        using var client = _host.CreateAdminClient();
        var response = await client.SendAsync(new HttpRequestMessage(method, path));
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    /// <summary>The host of the intake admin tests, which already doubles Service Bus, with the log lines of the commands kept.</summary>
    public sealed class Host : IntakeAdminHostFixture
    {
        internal LogLines Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(Logs));
        }
    }

    internal sealed class LogLines : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];

        public string Text()
        {
            lock (_lines)
            {
                return string.Join('\n', _lines);
            }
        }

        public void Clear()
        {
            lock (_lines)
            {
                _lines.Clear();
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = formatter(state, exception);
            if (line.StartsWith("Held e-mail", StringComparison.Ordinal))
            {
                lock (_lines)
                {
                    _lines.Add(line);
                }
            }
        }

        public void Dispose()
        {
        }
    }
}
