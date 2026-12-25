using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Runs;
using Xunit;

namespace Sprk.Rules.Job.Tests;

public sealed class RunProcessorTests
{
    private static readonly Guid RunId = Guid.Parse("7a1c2f0e-3b64-4d0e-9a51-0d5a5a3c1b11");
    private static readonly byte[] Manifest = new RulesRunManifest { Version = 1, RunId = RunId, Kind = RulesRunContract.NoopKind }.ToUtf8Json();
    private static readonly RulesRunPaths Paths = new(RulesRunContract.NoopKind, RunId);

    private readonly FakeStore _store = new();
    private readonly FakeCompletions _completions = new();
    private int _evaluations;

    [Fact]
    public async Task AStagedRun_IsEvaluatedOnce_AnnouncedAndCompleted()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        var message = new FakeMessage(Request());

        (await ProcessAsync(message)).Should().BeTrue();

        message.Settlement.Should().Be("completed");
        _evaluations.Should().Be(1);
        _completions.Sent.Should().ContainSingle();
        _store.Blobs.Should().ContainKey(Paths.Completed);
        _store.Leased.Should().BeEmpty("the lease is released");
    }

    [Fact]
    public async Task ARepeatedDelivery_IsCompletedWithoutASecondEvaluationOrMessage()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        await ProcessAsync(new FakeMessage(Request()));
        var again = new FakeMessage(Request()) { DeliveryCount = 2 };

        (await ProcessAsync(again)).Should().BeTrue();

        again.Settlement.Should().Be("completed");
        _evaluations.Should().Be(1);
        _completions.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task AMessageWithoutAManifest_IsDeadLettered_AndNothingIsWritten()
    {
        var message = new FakeMessage(Request());

        await ProcessAsync(message);

        message.Settlement.Should().Be("dead-letter InvalidFormat manifest_missing");
        ExpectNothingDone(blobs: 0);
    }

    [Fact]
    public async Task AManifestThatIsNotTheOneTheMessageNames_IsDeadLettered()
    {
        _store.Blobs[Paths.Manifest] = [.. Manifest, (byte)' '];
        var message = new FakeMessage(Request());

        await ProcessAsync(message);

        message.Settlement.Should().Be("dead-letter InvalidFormat manifest_hash_mismatch");
        ExpectNothingDone(blobs: 1);
    }

    [Theory]
    [InlineData("""{"version":1,"runId":"00000000-0000-0000-0000-000000000009","kind":"noop"}""")]
    [InlineData("""{"version":2,"runId":"7a1c2f0e-3b64-4d0e-9a51-0d5a5a3c1b11","kind":"noop"}""")]
    [InlineData("""{"version":1,"runId":"7a1c2f0e-3b64-4d0e-9a51-0d5a5a3c1b11","kind":"noop","extra":1}""")]
    [InlineData("""{"version":1,"runId":"7a1c2f0e-3b64-4d0e-9a51-0d5a5a3c1b11","kind":"docket"}""")]
    [InlineData("not json")]
    public async Task AManifestForAnotherRunVersionOrKind_IsDeadLettered_EvenWhenItsHashMatches(string manifest)
    {
        var bytes = Encoding.UTF8.GetBytes(manifest);
        _store.Blobs[Paths.Manifest] = bytes;
        var message = new FakeMessage(Request(bytes));

        await ProcessAsync(message);

        message.Settlement.Should().Be("dead-letter InvalidFormat manifest_mismatch");
        ExpectNothingDone(blobs: 1);
    }

    [Fact]
    public async Task ARunAnotherExecutionHolds_IsLeftForLater()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        _store.Leased.Add(Paths.Manifest);
        var message = new FakeMessage(Request());

        (await ProcessAsync(message)).Should().BeFalse();

        message.Settlement.Should().BeNull();
        ExpectNothingDone(blobs: 1);
        _store.Leased.Should().ContainSingle("the other execution's lease is not ours to release");
    }

    [Fact]
    public async Task AFailedRun_IsNotSettled_ReleasesItsLease_AndSucceedsOnTheNextDelivery()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        var message = new FakeMessage(Request());

        (await ProcessAsync(message, (_, _) => throw new InvalidOperationException("x"))).Should().BeFalse();

        message.Settlement.Should().BeNull();
        ExpectNothingDone(blobs: 1);
        (await ProcessAsync(new FakeMessage(Request()) { DeliveryCount = 2 })).Should().BeTrue();
        _completions.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task TheFifthFailure_IsDeadLettered()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        var message = new FakeMessage(Request()) { DeliveryCount = RunProcessor.MaxDeliveryCount };

        (await ProcessAsync(message, (_, _) => throw new InvalidOperationException("x"))).Should().BeTrue();

        message.Settlement.Should().Be("dead-letter MaxRetriesExceeded processing_error");
        _completions.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task ACompletionThatCouldNotBeSent_IsSentAgainOnTheNextDelivery_WithTheSameId()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        _completions.FailNext = true;

        (await ProcessAsync(new FakeMessage(Request()))).Should().BeFalse();
        _store.Blobs.Should().NotContainKey(Paths.Completed);

        (await ProcessAsync(new FakeMessage(Request()) { DeliveryCount = 2 })).Should().BeTrue();
        _completions.Sent.Should().ContainSingle().Which.CompletionId.Should().Be($"rules-run-{RunId:D}-completed");
    }

    [Fact]
    public async Task ARunThatCannotKeepItsLease_IsStoppedBeforeItAnnouncesAnything()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        _store.RenewFails = true;
        var fast = new KeepAlive(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(60));

        (await ProcessAsync(new FakeMessage(Request()), (_, ct) => Task.Delay(Timeout.Infinite, ct), fast).WaitAsync(TimeSpan.FromSeconds(20)))
            .Should().BeFalse();

        _completions.Sent.Should().BeEmpty();
        _store.Blobs.Should().NotContainKey(Paths.Completed);
    }

    [Fact]
    public async Task OneFailedRenewal_DoesNotStopTheRun()
    {
        var renewals = 0;
        var enough = new TaskCompletionSource();
        var keepAlive = new KeepAlive(TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));

        await keepAlive.RunAsync(
            _ =>
            {
                if (++renewals == 1)
                {
                    throw new InvalidOperationException("x");
                }

                enough.TrySetResult();
                return Task.CompletedTask;
            },
            ct => enough.Task.WaitAsync(TimeSpan.FromSeconds(20), ct),
            TimeProvider.System,
            CancellationToken.None);

        renewals.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public void TheTimes_StopTheWorkBeforeTheLeaseOrTheLockLapses()
    {
        KeepAlive.Lease.Limit.Should().BeLessThan(BlobRunStore.LeaseDuration).And.BeGreaterThan(KeepAlive.Lease.Interval + KeepAlive.Lease.CallTimeout);
        KeepAlive.MessageLock.Limit.Should().BeLessThan(TimeSpan.FromMinutes(5)).And.BeGreaterThan(KeepAlive.MessageLock.Interval + KeepAlive.MessageLock.CallTimeout);
    }

    [Fact]
    public async Task ARenewalThatHangsAndIgnoresItsToken_StillStopsTheWork()
    {
        var fast = new KeepAlive(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(60));

        var run = fast.RunAsync(
            _ => new TaskCompletionSource().Task,
            ct => Task.Delay(Timeout.Infinite, ct),
            TimeProvider.System,
            CancellationToken.None);

        await FluentActions.Awaiting(() => run.WaitAsync(TimeSpan.FromSeconds(20))).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ALongRun_RenewsBothTheLockAndTheLease()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        var message = new FakeMessage(Request());
        var often = new KeepAlive(TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));

        (await ProcessAsync(
            message,
            (_, ct) => Task.WhenAll(message.Renewed.Task, _store.Renewed.Task).WaitAsync(TimeSpan.FromSeconds(20), ct),
            often)).Should().BeTrue();
    }

    [Fact]
    public async Task AFailureAfterTheCompletionWasSent_RepeatsTheCompletion_NeverLosesIt()
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        _store.CreateFails = true;
        (await ProcessAsync(new FakeMessage(Request()))).Should().BeFalse();

        _store.CreateFails = false;
        (await ProcessAsync(new FakeMessage(Request()) { DeliveryCount = 2 })).Should().BeTrue();

        _completions.Sent.Select(r => r.CompletionId).Should().HaveCount(2).And.OnlyContain(id => id == $"rules-run-{RunId:D}-completed");
    }

    [Theory]
    [InlineData("jobType", "ProcessDocument", "wrong_job_type")]
    [InlineData("subjectId", "00000000-0000-0000-0000-000000000009", "subject_mismatch")]
    [InlineData("idempotencyKey", "other", "bad_idempotency_key")]
    [InlineData("correlationId", "a\nb", "bad_correlation_id")]
    [InlineData("jobId", "00000000-0000-0000-0000-000000000000", "bad_id")]
    [InlineData("extra", "x", "not_an_envelope")]
    [InlineData("payload.kind", "docket", "unknown_kind")]
    [InlineData("payload.manifestSha256", "ABC", "bad_manifest_hash")]
    [InlineData("payload.path", "../other", "not_an_envelope")]
    public async Task AMalformedRequest_IsDeadLettered_WithAClosedCode(string field, string value, string code)
    {
        _store.Blobs[Paths.Manifest] = Manifest;
        var json = JsonNode.Parse(Request())!;
        var parts = field.Split('.');
        (parts.Length == 2 ? json[parts[0]]! : json)[parts[^1]] = value;
        var message = new FakeMessage(Encoding.UTF8.GetBytes(json.ToJsonString()));

        await ProcessAsync(message);

        message.Settlement.Should().Be("dead-letter InvalidFormat " + code);
        ExpectNothingDone(blobs: 1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public async Task ABodyThatIsNoEnvelope_IsDeadLettered(string body)
    {
        var message = new FakeMessage(Encoding.UTF8.GetBytes(body));
        await ProcessAsync(message);
        message.Settlement.Should().Be("dead-letter InvalidFormat not_an_envelope");
    }

    [Fact]
    public void TheCompletion_IsAJobContractEnvelopeWithIdsAndACodeOnly()
    {
        var request = RunRequest.TryParse(Request(), out _)!;

        var json = JsonDocument.Parse(request.ToCompletion("completed", DateTimeOffset.UnixEpoch)).RootElement;

        json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "jobId", "jobType", "subjectId", "correlationId", "idempotencyKey", "attempt", "maxAttempts", "payload", "createdAt");
        json.GetProperty("jobType").GetString().Should().Be("RulesRunCompleted");
        json.GetProperty("maxAttempts").GetInt32().Should().Be(5, "with 1 the BFF would treat the first delivery as the last");
        json.GetProperty("payload").GetRawText().Should().Be($$"""{"runId":"{{RunId}}","kind":"noop","outcome":"completed"}""");
    }

    [Fact]
    public void Settings_NameWhatIsMissing_AndRefuseASharedQueue()
    {
        var good = new Dictionary<string, string?>
        {
            ["AZURE_CLIENT_ID"] = "id",
            ["RULES_SERVICEBUS_FQDN"] = "bus",
            ["RULES_REQUEST_QUEUE"] = "a",
            ["RULES_COMPLETION_QUEUE"] = "b",
            ["RULES_RUNS_CONTAINER_URL"] = "https://account.example/rules-runs",
        };
        JobSettings.Load(good.GetValueOrDefault).RequestQueue.Should().Be("a");

        FluentActions.Invoking(() => JobSettings.Load(_ => null)).Should().Throw<InvalidOperationException>().WithMessage("*AZURE_CLIENT_ID*RULES_RUNS_CONTAINER_URL*");
        FluentActions.Invoking(() => JobSettings.Load(new Dictionary<string, string?>(good) { ["RULES_COMPLETION_QUEUE"] = "A" }.GetValueOrDefault))
            .Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => JobSettings.Load(new Dictionary<string, string?>(good) { ["RULES_RUNS_CONTAINER_URL"] = "https://account.example/c?sig=x" }.GetValueOrDefault))
            .Should().Throw<InvalidOperationException>("an address with a query could carry a SAS");
    }

    private Task<bool> ProcessAsync(IRunMessage message, Func<RunRequest, CancellationToken, Task>? evaluate = null, KeepAlive? keepAlive = null) =>
        new RunProcessor(
            _store,
            _completions,
            evaluate ?? ((_, _) => { _evaluations++; return Task.CompletedTask; }),
            keepAlive ?? KeepAlive.Lease,
            keepAlive ?? KeepAlive.MessageLock,
            TimeProvider.System).ProcessAsync(message, CancellationToken.None);

    private void ExpectNothingDone(int blobs)
    {
        _evaluations.Should().Be(0);
        _completions.Sent.Should().BeEmpty();
        _store.Blobs.Should().HaveCount(blobs);
    }

    /// <summary>The body as the BFF's JobSubmissionService writes a JobContract: camelCase, with its computed isAtMaxAttempts.</summary>
    private static byte[] Request(byte[]? manifest = null) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        jobId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
        jobType = "RulesRun",
        subjectId = RunId.ToString("D"),
        correlationId = "corr-1",
        idempotencyKey = $"rules-run-{RunId:D}",
        attempt = 1,
        maxAttempts = 5,
        payload = new { runId = RunId, kind = "noop", manifestSha256 = Convert.ToHexStringLower(SHA256.HashData(manifest ?? Manifest)) },
        createdAt = DateTimeOffset.UnixEpoch,
        isAtMaxAttempts = false,
    });

    private sealed class FakeMessage(byte[] body) : IRunMessage
    {
        public ReadOnlyMemory<byte> Body => body;
        public int DeliveryCount { get; init; } = 1;
        public string? Settlement { get; private set; }

        public TaskCompletionSource Renewed { get; } = new();

        public Task RenewLockAsync(CancellationToken ct)
        {
            Renewed.TrySetResult();
            return Task.CompletedTask;
        }

        public Task CompleteAsync(CancellationToken ct) => Settle("completed");
        public Task DeadLetterAsync(string reason, string code, CancellationToken ct) => Settle($"dead-letter {reason} {code}");

        private Task Settle(string how)
        {
            Settlement.Should().BeNull("a message is settled once");
            Settlement = how;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCompletions : ICompletionSender
    {
        public List<RunRequest> Sent { get; } = [];
        public bool FailNext { get; set; }

        public Task SendAsync(RunRequest request, string outcome, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("x");
            }

            Sent.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore : IRunStore
    {
        public Dictionary<string, byte[]> Blobs { get; } = [];
        public HashSet<string> Leased { get; } = [];
        public bool RenewFails { get; set; }
        public bool CreateFails { get; set; }
        public TaskCompletionSource Renewed { get; } = new();

        public Task<byte[]?> ReadAsync(string path, CancellationToken ct) => Task.FromResult(Blobs.GetValueOrDefault(path));
        public Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.FromResult(Blobs.ContainsKey(path));

        public Task CreateIfAbsentAsync(string path, byte[] content, CancellationToken ct)
        {
            if (CreateFails)
            {
                throw new InvalidOperationException("x");
            }

            Blobs.TryAdd(path, content);
            return Task.CompletedTask;
        }

        public Task<IRunLease?> TryLeaseAsync(string path, CancellationToken ct) =>
            Task.FromResult<IRunLease?>(Leased.Add(path) ? new Lease(this, path) : null);

        private sealed class Lease(FakeStore store, string path) : IRunLease
        {
            public Task RenewAsync(CancellationToken ct)
            {
                store.Renewed.TrySetResult();
                return store.RenewFails ? throw new InvalidOperationException("x") : Task.CompletedTask;
            }

            public Task ReleaseAsync(CancellationToken ct)
            {
                store.Leased.Remove(path);
                return Task.CompletedTask;
            }
        }
    }
}
