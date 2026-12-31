using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai;

/// <summary>
/// The prompt check reads text of any length in parts: every part keeps the limits of the service, nothing is left out, one hit
/// blocks, and only a scan in which every part was answered counts as checked.
/// </summary>
public sealed class PromptShieldPartsTests
{
    private const int Max = PromptShieldCallPlan.MaxChars;
    private const int Overlap = PromptShieldCallPlan.OverlapChars;
    private const string Marker = "MARKER-7731";

    private readonly CapturingLogger _log = new();

    // ── dividing the text ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(Max, 1)]
    [InlineData(Max + 1, 2)]
    [InlineData(Max + Max - Overlap, 2)]
    [InlineData(Max + Max - Overlap + 1, 3)]
    [InlineData(250_000, 28)]
    public void Split_KeepsTheLimit_AndLeavesNothingOut(int length, int pieces)
    {
        var text = Numbered(length);

        var result = PromptShieldCallPlan.Split(text);

        result.Should().HaveCount(pieces).And.OnlyContain(p => p.Length <= Max);
        Rejoin(result).Should().Be(text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-Overlap / 2)]
    [InlineData(-Overlap)]
    public void Split_TextAcrossACut_IsInOnePieceWhole(int startFromCut)
    {
        var phrase = new string('#', Overlap);
        var text = Numbered(Max + startFromCut) + phrase + Numbered(Max);

        PromptShieldCallPlan.Split(text).Should().Contain(p => p.Contains(phrase));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Split_NeverCutsACharacterInTwo(int shift)
    {
        var text = new string('a', shift) + string.Concat(Enumerable.Repeat("😀", Max * 2));

        var pieces = PromptShieldCallPlan.Split(text);

        pieces.Should().OnlyContain(p => p.Length <= Max && !char.IsLowSurrogate(p[0]) && !char.IsHighSurrogate(p[p.Length - 1]));
        pieces[^1].Should().EndWith("😀");
    }

    [Fact]
    public void Build_KeepsBothDocumentLimits_AndSendsEveryDocument()
    {
        var documents = new List<string> { Numbered(25_000), "", "short 1", "short 2", "short 3", "short 4", "short 5", "short 6", Numbered(Max) };

        var calls = PromptShieldCallPlan.Build(new PromptShieldRequest(Numbered(Max + 1), documents));

        calls.Should().OnlyContain(c =>
            c.Prompt.Length <= Max
            && c.Documents.Count <= PromptShieldCallPlan.MaxDocumentsPerCall
            && c.Documents.Sum(d => d.Text.Length) <= Max);
        var sent = calls.SelectMany(c => c.Documents).ToLookup(d => d.DocumentIndex, d => d.Text);
        for (var i = 0; i < documents.Count; i++)
        {
            (sent[i].Any() ? Rejoin(sent[i].ToList()) : "").Should().Be(documents[i]);
        }
    }

    // ── the answer of the scan ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Scan_SendsDocumentsAsPlainStrings_WithinTheLimits()
    {
        var service = new ContentSafety();

        var result = await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(35_000), "name.txt\ntext"]));

        result.Should().Match<PromptShieldResult>(r => !r.IsBlocked && !r.FailedOpen);
        service.Calls.Should().HaveCountGreaterThan(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Max - 5)]
    [InlineData(60_000)]
    [InlineData(150_000)]
    public async Task Scan_AHitAnywhereInAFile_Blocks_AndNamesTheDocument(int position)
    {
        var file = Numbered(position) + Marker + Numbered(150_000 - position);

        var result = await Shield(new ContentSafety()).ScanAsync(new PromptShieldRequest("hello", ["clean", file]));

        result.IsBlocked.Should().BeTrue();
        result.BlockReason.Should().Be(PromptShieldBlockReason.DocumentInjection);
        result.BlockedDocumentIndexes.Should().Equal(1);
    }

    [Fact]
    public async Task Scan_AHitAtTheEndOfALongTypedMessage_Blocks()
    {
        var result = await Shield(new ContentSafety()).ScanAsync(new PromptShieldRequest(Numbered(40_000) + Marker));

        result.IsBlocked.Should().BeTrue();
        result.BlockReason.Should().Be(PromptShieldBlockReason.UserInjection);
    }

    [Fact]
    public async Task Scan_AHit_BlocksEvenWhenAnotherPartHasNoAnswer()
    {
        var service = new ContentSafety { StatusFor = body => body.Contains(Marker) ? HttpStatusCode.OK : HttpStatusCode.InternalServerError };

        var result = await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(30_000) + Marker]));

        result.IsBlocked.Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, true)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task Scan_OnePartWithoutAnAnswer_IsNotChecked(HttpStatusCode status, bool inputNotAccepted)
    {
        var service = new ContentSafety { StatusFor = body => body.Contains("LASTPART") ? status : HttpStatusCode.OK };

        var result = await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(30_000) + "LASTPART"]));

        result.IsBlocked.Should().BeFalse();
        result.FailedOpen.Should().BeTrue();
        result.InputNotAccepted.Should().Be(inputNotAccepted);
    }

    [Theory]
    [InlineData("""{"userPromptAnalysis":{"attackDetected":false},"documentsAnalysis":[]}""")]
    [InlineData("""{"documentsAnalysis":[{"attackDetected":false}]}""")]
    [InlineData("""{"userPromptAnalysis":{},"documentsAnalysis":[{"attackDetected":false}]}""")]
    [InlineData("{}")]
    public async Task Scan_AnAnswerWithoutAVerdictForEverythingSent_IsNotChecked(string answer)
    {
        var result = await Shield(new ContentSafety { Answer = answer }).ScanAsync(new PromptShieldRequest("hello", ["text"]));

        result.FailedOpen.Should().BeTrue();
    }

    [Fact]
    public async Task Scan_TextForMoreCallsThanOneScanMakes_IsNotChecked_AndMakesNoMoreCalls()
    {
        var service = new ContentSafety();
        var longest = Max + (PromptShieldService.MaxCalls - 1) * (Max - Overlap);

        var fits = await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(longest)]));
        service.Calls.Should().HaveCount(PromptShieldService.MaxCalls);
        service.Calls.Clear();
        var tooLong = await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(longest + 1)]));

        fits.FailedOpen.Should().BeFalse();
        tooLong.FailedOpen.Should().BeTrue();
        tooLong.InputNotAccepted.Should().BeTrue();
        service.Calls.Should().HaveCount(PromptShieldService.MaxCalls);
    }

    [Fact]
    public async Task Scan_MakesOnlyAFewCallsAtOnce()
    {
        var service = new ContentSafety { Delay = TimeSpan.FromMilliseconds(20) };

        await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(300_000)]));

        service.MostAtOnce.Should().BeInRange(2, PromptShieldService.MaxCallsAtOnce);
    }

    [Fact]
    public async Task Scan_WhenTheCallerCancels_ThrowsInsteadOfAnswering()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var service = new ContentSafety { Delay = TimeSpan.FromSeconds(30) };

        var scan = () => Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(30_000)]), cts.Token);

        await scan.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Scan_ARefusedText_LogsCodeAndCounts_NeverText()
    {
        var service = new ContentSafety { StatusFor = _ => HttpStatusCode.BadRequest };

        await Shield(service).ScanAsync(new PromptShieldRequest("typed words", ["secret-name.txt\n" + Numbered(12_000)]));

        var line = _log.Lines.Should().ContainSingle().Which;
        line.Should().Contain("HTTP 400").And.Contain("InvalidRequestBody").And.Contain("parts=2");
        line.Should().NotContain("secret-name").And.NotContain("typed words").And.NotContain("service message");
    }

    // ── the parts of a chat turn ────────────────────────────────────────────────────────

    [Fact]
    public void TurnInput_SeparatesTheTypedMessage_FromFileNamesAndTexts()
    {
        var input = ChatEndpoints.BuildTurnScanInput("composed", "composed", "typed",
            [new ChatMessageAttachment("a.txt", "text/plain", "first"), new ChatMessageAttachment("b.txt", "text/plain", "second")]);

        input.ComposedMessage.Should().Be("composed");
        input.TypedMessage.Should().Be("typed");
        input.Documents.Should().Equal("a.txt\nfirst", "b.txt\nsecond");
    }

    [Fact]
    public void TurnInput_AFrameAroundTheMessage_IsADocumentWhole()
    {
        var input = ChatEndpoints.BuildTurnScanInput("some frame, the message: me", "me", "me", null);

        input.Documents.Should().Equal("some frame, the message: ");
    }

    [Fact]
    public void TurnInput_AnEmptyMessage_HasNoDocuments() =>
        ChatEndpoints.BuildTurnScanInput("", "", "", null).Documents.Should().BeEmpty();

    // ── helpers ─────────────────────────────────────────────────────────────────────────

    /// <summary>Text in which every place is different, so that a gap or a wrong order shows.</summary>
    private static string Numbered(int length)
    {
        var sb = new StringBuilder(length + 8);
        for (var i = 0; sb.Length < length; i++)
        {
            sb.Append(i).Append(' ');
        }

        return sb.ToString(0, length);
    }

    private static string Rejoin(IReadOnlyList<string> pieces) =>
        pieces[0] + string.Concat(pieces.Skip(1).Select(p => p[Overlap..]));

    private PromptShieldService Shield(ContentSafety service) => new(
        new ClientFactory(service),
        new PromptShieldTelemetry(),
        new AiTelemetry(),
        _log,
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PromptShieldService.TimeoutMsConfigKey] = "10000" })
            .Build());

    private sealed class ClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false) { BaseAddress = new Uri("https://cs.example.cognitiveservices.azure.com/") };
    }

    /// <summary>Stands in for the service with its own rules (measured on dev): limits, shape of the body, verdict per document.</summary>
    private sealed class ContentSafety : HttpMessageHandler
    {
        private int _now;
        private int _most;

        public ConcurrentBag<string> Calls { get; } = [];
        public Func<string, HttpStatusCode> StatusFor { get; init; } = _ => HttpStatusCode.OK;
        public string? Answer { get; init; }
        public TimeSpan Delay { get; init; }
        public int MostAtOnce => _most;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _now);
            lock (Calls) { _most = Math.Max(_most, now); }
            try
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                Calls.Add(body);
                await Task.Delay(Delay, ct);

                var status = StatusFor(body);
                using var json = JsonDocument.Parse(body);
                var prompt = json.RootElement.GetProperty("userPrompt").GetString()!;
                var documents = json.RootElement.TryGetProperty("documents", out var d) && d.ValueKind == JsonValueKind.Array
                    ? d.EnumerateArray().ToList()
                    : [];
                var accepted = prompt.Length <= 10_000
                    && documents.Count <= 5
                    && documents.All(x => x.ValueKind == JsonValueKind.String)
                    && documents.Sum(x => x.GetString()!.Length) <= 10_000;

                if (status != HttpStatusCode.OK || !accepted)
                {
                    return Reply(accepted ? status : HttpStatusCode.BadRequest,
                        """{"error":{"code":"InvalidRequestBody","message":"service message"}}""");
                }

                var verdicts = documents.Select(x => new { attackDetected = x.GetString()!.Contains(Marker) });
                return Reply(HttpStatusCode.OK, Answer ?? (prompt.Length == 0
                    ? JsonSerializer.Serialize(new { documentsAnalysis = verdicts })
                    : JsonSerializer.Serialize(new
                    {
                        userPromptAnalysis = new { attackDetected = prompt.Contains(Marker) },
                        documentsAnalysis = verdicts,
                    })));
            }
            finally
            {
                Interlocked.Decrement(ref _now);
            }
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class CapturingLogger : ILogger<PromptShieldService>
    {
        public ConcurrentQueue<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
            Lines.Enqueue(format(state, ex));
    }
}
