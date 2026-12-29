// GitHub #4824: an incoming email that could not be queued was not queued again.
//
// Webhook: the notification was remembered as seen before its job was queued. When the queue failed, Graph got a 500 and sent the
// notification again, and that retry was skipped as a duplicate and answered 202. Delta check: the cursor moved on although a message of
// the batch was not queued, so the next check did not list it. The queue is doubled at the JobSubmissionService boundary.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>The queue: which messages were queued, and which fail.</summary>
public sealed class CommunicationQueueDouble
{
    public CommunicationQueueDouble()
    {
        var submission = new Mock<JobSubmissionService>(
            MockBehavior.Loose, Options.Create(new ServiceBusOptions()), NullLogger<JobSubmissionService>.Instance,
            new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        submission.Setup(s => s.SubmitCommunicationJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken _) =>
            {
                if (Down.Contains(job.SubjectId))
                {
                    throw new InvalidOperationException("the queue does not answer");
                }

                Queued.Add(job.SubjectId);
                return Task.CompletedTask;
            });
        Service = submission.Object;
    }

    public JobSubmissionService Service { get; }
    public HashSet<string> Down { get; } = [];
    public List<string> Queued { get; } = [];

    public void Reset()
    {
        Down.Clear();
        Queued.Clear();
    }
}

public sealed class IncomingWebhookHost : CustomWebAppFactory, ISharedHostFixture
{
    public const string SigningKey = "issue-4824-test-signing-key";
    public const string ClientState = "issue-4824-test-client-state";

    public IncomingWebhookHost()
    {
        SharedHost = new SharedHostFixture(GetType());
        SharedHost.Register(Queue.Reset);
    }

    public SharedHostFixture SharedHost { get; }
    public CommunicationQueueDouble Queue { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<JobSubmissionService>();
            services.AddSingleton(Queue.Service);
            services.PostConfigure<CommunicationOptions>(options =>
            {
                options.WebhookSigningKey = SigningKey;
                options.WebhookClientState = ClientState;
            });
        });
    }
}

public sealed class Issue4824_WebhookRetryIsQueuedTests : SharedHostTest<IncomingWebhookHost>, IClassFixture<IncomingWebhookHost>
{
    public Issue4824_WebhookRetryIsQueuedTests(IncomingWebhookHost fixture) : base(fixture) { }

    [Fact]
    public async Task IncomingWebhook_RetriedAfterTheQueueFailed_QueuesTheEmailOnce()
    {
        var message = NewMessage();
        Fixture.Queue.Down.Add(message);
        (await NotifyAsync(message)).Should().Be(HttpStatusCode.InternalServerError, "Graph sends it again only after a failure");
        Fixture.Queue.Queued.Should().BeEmpty();

        Fixture.Queue.Down.Clear();
        (await NotifyAsync(message)).Should().Be(HttpStatusCode.Accepted);
        (await NotifyAsync(message)).Should().Be(HttpStatusCode.Accepted);

        Fixture.Queue.Queued.Should().Equal(message);
    }

    [Fact]
    public async Task IncomingWebhook_BatchRetriedAfterOneFailed_QueuesOnlyWhatIsMissing()
    {
        var (first, second, third) = (NewMessage(), NewMessage(), NewMessage());
        Fixture.Queue.Down.Add(second);
        (await NotifyAsync(first, second, third)).Should().Be(HttpStatusCode.InternalServerError);

        Fixture.Queue.Down.Clear();
        (await NotifyAsync(first, second, third)).Should().Be(HttpStatusCode.Accepted);

        Fixture.Queue.Queued.Should().Equal(first, second, third);
    }

    private static string NewMessage() => $"msg-4824-{Guid.NewGuid():N}";

    private async Task<HttpStatusCode> NotifyAsync(params string[] messages)
    {
        var body = JsonSerializer.Serialize(new
        {
            value = messages.Select(message => new
            {
                subscriptionId = "sub-4824",
                clientState = IncomingWebhookHost.ClientState,
                changeType = "created",
                resource = $"users/mailbox@contoso.com/mailFolders/Inbox/messages/{message}",
                resourceData = new { id = message },
            }),
        });
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(IncomingWebhookHost.SigningKey), Encoding.UTF8.GetBytes(body));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/communications/incoming-webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Hub-Signature-256", $"sha256={Convert.ToHexStringLower(signature)}");
        using var client = Fixture.CreateClient();
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }
}

public sealed class Issue4824_DeltaCursorTests
{
    private readonly CommunicationQueueDouble _queue = new();
    private readonly MemoryDistributedCache _cache = new(Options.Create(new MemoryDistributedCacheOptions()));
    private readonly List<string?> _cursorsRead = [];

    private static readonly CommunicationAccount Account = new()
    {
        Id = Guid.Parse("48240000-0000-4000-8000-000000000001"),
        Name = "Intake",
        EmailAddress = "mailbox@contoso.com",
        ReceiveEnabled = true,
    };

    [Fact]
    public async Task ReconcileAccountAsync_WhenAMessageIsNotQueued_ListsTheBatchAgain_ThenMovesOn()
    {
        var sut = Service();
        await sut.ReconcileAccountAsync(Account);
        _queue.Down.Add("M2");

        (await sut.ReconcileAccountAsync(Account)).Should().Be(1, "the rest of the batch is still queued");
        _queue.Down.Clear();
        (await sut.ReconcileAccountAsync(Account)).Should().Be(2);
        (await sut.ReconcileAccountAsync(Account)).Should().Be(0);

        _cursorsRead.Should().Equal(null, "cursor-1", "cursor-1", "cursor-2");
        _queue.Queued.Should().Equal("M1", "M1", "M2");
    }

    [Fact]
    public async Task ReconcileAccountAsync_WhenTheFirstBatchIsNotQueued_ReadsTheWholeFolderAgain()
    {
        var sut = Service(firstBatch: ["M0"]);
        _queue.Down.Add("M0");
        await sut.ReconcileAccountAsync(Account);
        _queue.Down.Clear();

        await sut.ReconcileAccountAsync(Account);

        _cursorsRead.Should().Equal(null, null);
        _queue.Queued.Should().Equal("M0");
    }

    /// <summary>A mailbox folder: without a cursor <paramref name="firstBatch"/>, after cursor-1 two messages, after cursor-2 none.</summary>
    private MailboxDeltaReconciliationService Service(string[]? firstBatch = null)
    {
        var reader = new Mock<GraphMailFolderDeltaReader>(
            MockBehavior.Strict, Mock.Of<IGraphClientFactory>(), NullLogger<GraphMailFolderDeltaReader>.Instance);
        reader.Setup(r => r.QueryDeltaAsync(Account.EmailAddress, "Inbox", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, string? cursor, CancellationToken _) =>
            {
                _cursorsRead.Add(cursor);
                return cursor switch
                {
                    null => new MailFolderDeltaResult((firstBatch ?? []).Select(Message).ToArray(), "cursor-1"),
                    "cursor-1" => new MailFolderDeltaResult([Message("M1"), Message("M2")], "cursor-2"),
                    _ => new MailFolderDeltaResult([], "cursor-2"),
                };
            });
        var dataverse = Mock.Of<IDataverseService>();
        return new MailboxDeltaReconciliationService(
            reader.Object,
            new CommunicationAccountService(dataverse, dataverse, _cache, NullLogger<CommunicationAccountService>.Instance),
            _queue.Service, _cache, NullLogger<MailboxDeltaReconciliationService>.Instance);
    }

    private static DeltaMessage Message(string id) => new(MessageId: id, InternetMessageId: $"<{id}@contoso.com>", Subject: id, IsRemoved: false);
}
