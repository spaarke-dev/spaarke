using System.Diagnostics.CodeAnalysis;
using Azure;
using Azure.AI.DocumentIntelligence;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai;

/// <summary>
/// bff-performance-r1 task 012: TextExtractorService holds one Document Intelligence client per
/// configuration, and waits for a started analysis with a short poll loop instead of the SDK's fixed wait.
/// No network: the operation is a hand-written fake whose status advances one step per poll.
/// </summary>
public class TextExtractorDocIntelPollTests
{
    private static TextExtractorService CreateService(DocumentIntelligenceOptions options) =>
        new(Options.Create(options),
            NullLogger<TextExtractorService>.Instance,
            new TenantCache(
                new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
                NullLogger<TenantCache>.Instance));

    private static DocumentIntelligenceOptions KeyOptions(string endpoint = "https://test.cognitiveservices.azure.com/", string key = "test-key") =>
        new() { DocIntelEndpoint = endpoint, DocIntelKey = key };

    // ---------- client reuse ----------

    [Fact]
    public void GetDocIntelClient_TwoCallsWithTheSameConfiguration_ReturnTheSameClient()
    {
        var service = CreateService(KeyOptions());

        var first = service.GetDocIntelClient();
        var second = service.GetDocIntelClient();

        second.Should().BeSameAs(first);
    }

    [Fact]
    public void GetDocIntelClient_WhenTheEndpointChanges_BuildsAClientForTheNewEndpoint()
    {
        var options = KeyOptions();
        var service = CreateService(options);
        var first = service.GetDocIntelClient();

        options.DocIntelEndpoint = "https://other.cognitiveservices.azure.com/";
        var second = service.GetDocIntelClient();

        second.Should().NotBeSameAs(first);
    }

    [Fact]
    public void GetDocIntelClient_WithNoKeyAndNoCredential_ThrowsAsBefore()
    {
        var service = CreateService(new DocumentIntelligenceOptions { DocIntelEndpoint = "https://test.cognitiveservices.azure.com/" });

        var act = () => service.GetDocIntelClient();

        act.Should().Throw<InvalidOperationException>().WithMessage("*no credential*");
    }

    // ---------- poll loop ----------

    [Fact]
    public async Task WaitForAnalysisAsync_AnalysisFinishesOnTheSecondPoll_ReturnsAfterTwoShortWaits()
    {
        var operation = new FakeOperation(completeAfterPolls: 2);
        var waits = new List<TimeSpan>();

        var result = await TextExtractorService.WaitForAnalysisAsync(
            operation, (interval, _) => { waits.Add(interval); return Task.CompletedTask; }, CancellationToken.None);

        result.Content.Should().Be("done");
        waits.Should().Equal(TextExtractorService.DocIntelFastPollInterval, TextExtractorService.DocIntelFastPollInterval);
        TextExtractorService.DocIntelFastPollInterval.Should().BeLessThan(TimeSpan.FromSeconds(1),
            "an analysis the service has already finished must not wait the SDK's full first second");
    }

    [Fact]
    public async Task WaitForAnalysisAsync_AlreadyCompleted_DoesNotWaitOrPoll()
    {
        var operation = new FakeOperation(completeAfterPolls: 0);
        var waited = false;

        var result = await TextExtractorService.WaitForAnalysisAsync(
            operation, (_, _) => { waited = true; return Task.CompletedTask; }, CancellationToken.None);

        result.Content.Should().Be("done");
        waited.Should().BeFalse();
        operation.Polls.Should().Be(0);
    }

    [Fact]
    public async Task WaitForAnalysisAsync_AfterTheFastWindow_HonoursRetryAfter()
    {
        var operation = new FakeOperation(completeAfterPolls: 100, retryAfter: "4");
        var waits = new List<TimeSpan>();

        var run = TextExtractorService.WaitForAnalysisAsync(
            operation,
            (interval, _) =>
            {
                waits.Add(interval);
                if (waits.Count >= 14) throw new OperationCanceledException(); // stop the otherwise long loop
                return Task.CompletedTask;
            },
            CancellationToken.None);

        Func<Task> act = () => run;
        await act.Should().ThrowAsync<OperationCanceledException>();

        var fast = (int)(TextExtractorService.DocIntelFastPollWindow / TextExtractorService.DocIntelFastPollInterval);
        waits.Take(fast).Should().OnlyContain(w => w == TextExtractorService.DocIntelFastPollInterval);
        waits.Skip(fast).Should().OnlyContain(w => w == TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("0", 1)]
    [InlineData("-3", 1)]
    [InlineData("Wed, 21 Oct 2026 07:28:00 GMT", 1)]
    [InlineData("2", 2)]
    [InlineData("3", 3)]
    [InlineData("600", 10)]
    public void NextDocIntelPollDelay_AfterTheFastWindow_UsesRetryAfterWhenUsable(string? header, int expectedSeconds)
    {
        var delay = TextExtractorService.NextDocIntelPollDelay(TextExtractorService.DocIntelFastPollWindow, header);

        delay.Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Fact]
    public async Task WaitForAnalysisAsync_CancelledToken_StopsTheWaitWithOperationCanceled()
    {
        var operation = new FakeOperation(completeAfterPolls: 100);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => TextExtractorService.WaitForAnalysisAsync(operation, delay: null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        operation.Polls.Should().Be(0, "the wait ends before another status request is sent");
    }

    [Fact]
    public async Task WaitForAnalysisAsync_TimeoutTokenFiresMidWait_StopsTheWait()
    {
        var operation = new FakeOperation(completeAfterPolls: 100);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var act = () => TextExtractorService.WaitForAnalysisAsync(operation, delay: null, timeout.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task WaitForAnalysisAsync_FailedAnalysis_SurfacesTheServiceError()
    {
        var operation = new FakeOperation(completeAfterPolls: 1, failure: new RequestFailedException(400, "InvalidContent"));

        var act = () => TextExtractorService.WaitForAnalysisAsync(operation, (_, _) => Task.CompletedTask, CancellationToken.None);

        (await act.Should().ThrowAsync<RequestFailedException>()).Which.Status.Should().Be(400);
    }

    // ---------- fakes ----------

    /// <summary>A started Document Intelligence analysis: each status request advances it one step.</summary>
    private sealed class FakeOperation : Operation<AnalyzeResult>
    {
        private readonly int _completeAfterPolls;
        private readonly RequestFailedException? _failure;
        private readonly FakeResponse _response;

        public FakeOperation(int completeAfterPolls, string? retryAfter = null, RequestFailedException? failure = null)
        {
            _completeAfterPolls = completeAfterPolls;
            _failure = failure;
            _response = new FakeResponse(retryAfter);
        }

        public int Polls { get; private set; }

        public override string Id => "fake-operation";

        public override bool HasCompleted => Polls >= _completeAfterPolls;

        public override bool HasValue => HasCompleted && _failure is null;

        public override AnalyzeResult Value =>
            !HasCompleted ? throw new InvalidOperationException("The operation has not completed.")
            : _failure is not null ? throw _failure
            : DocumentIntelligenceModelFactory.AnalyzeResult(modelId: "prebuilt-read", content: "done");

        public override Response GetRawResponse() => _response;

        public override Response UpdateStatus(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Polls++;
            return _response;
        }

        public override ValueTask<Response> UpdateStatusAsync(CancellationToken cancellationToken = default) =>
            new(UpdateStatus(cancellationToken));

        public override ValueTask<Response<AnalyzeResult>> WaitForCompletionAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The poll loop under test must not use the SDK wait.");

        public override ValueTask<Response<AnalyzeResult>> WaitForCompletionAsync(TimeSpan pollingInterval, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The poll loop under test must not use the SDK wait.");
    }

    private sealed class FakeResponse : Response
    {
        private readonly string? _retryAfter;

        public FakeResponse(string? retryAfter) => _retryAfter = retryAfter;

        public override int Status => 202;
        public override string ReasonPhrase => "Accepted";
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = "fake";

        public override void Dispose() { }

        protected override bool TryGetHeader(string name, [NotNullWhen(true)] out string? value)
        {
            value = string.Equals(name, "Retry-After", StringComparison.OrdinalIgnoreCase) ? _retryAfter : null;
            return value is not null;
        }

        protected override bool TryGetHeaderValues(string name, [NotNullWhen(true)] out IEnumerable<string>? values)
        {
            values = TryGetHeader(name, out var single) ? new[] { single } : null;
            return values is not null;
        }

        protected override bool ContainsHeader(string name) => TryGetHeader(name, out _);

        protected override IEnumerable<HttpHeader> EnumerateHeaders() =>
            _retryAfter is null ? Array.Empty<HttpHeader>() : new[] { new HttpHeader("Retry-After", _retryAfter) };
    }
}
