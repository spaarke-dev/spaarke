using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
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

    /// <summary>One for the process: it keeps whether a scan has completed.</summary>
    private readonly PromptShieldTelemetry _process = new();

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
    [InlineData(0, 0)]
    [InlineData(1, 0)] // the first piece would end inside a character
    [InlineData(0, 1)] // the second piece would start inside a character
    [InlineData(1, 1)]
    public void Split_NeverCutsACharacterInTwo(int before, int insideOverlap)
    {
        static string Emoji(int count) => string.Concat(Enumerable.Repeat("😀", count));
        var text = new string('a', before) + Emoji((Max - Overlap) / 2 + 100) + new string('b', insideOverlap) + Emoji(Max);

        var pieces = PromptShieldCallPlan.Split(text);

        pieces.Should().OnlyContain(p => p.Length <= Max && !char.IsLowSurrogate(p[0]) && !char.IsHighSurrogate(p[p.Length - 1]));
        var end = 0;
        foreach (var piece in pieces)
        {
            var start = Enumerable.Range(Math.Max(0, end - Overlap - 1), 3).First(k => text.AsSpan(k).StartsWith(piece));
            start.Should().BeLessThanOrEqualTo(Math.Max(0, end - Overlap));
            end = start + piece.Length;
        }

        end.Should().Be(text.Length);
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
    [InlineData("""{"userPromptAnalysis":{"attackDetected":false},"documentsAnalysis":[null]}""")]
    public async Task Scan_AnAnswerWithoutAVerdictForEverythingSent_IsNotChecked(string answer)
    {
        var result = await Shield(new ContentSafety { Answer = answer }).ScanAsync(new PromptShieldRequest("hello", ["text"]));

        result.FailedOpen.Should().BeTrue();
    }

    [Fact]
    public async Task Scan_MakesAtMostTheSetNumberOfCalls()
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
        var service = new ContentSafety { DelayFor = _ => TimeSpan.FromMilliseconds(20) };

        await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(300_000)]));

        service.MostAtOnce.Should().BeInRange(2, PromptShieldService.MaxCallsAtOnce);
    }

    [Fact]
    public async Task Scan_WhenTheCallerCancels_ThrowsInsteadOfAnswering()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var service = new ContentSafety { DelayFor = _ => TimeSpan.FromSeconds(30) };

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

    [Fact]
    public async Task Scan_AHit_StopsTheOtherCalls()
    {
        var service = new ContentSafety { DelayFor = body => body.Contains(Marker) ? TimeSpan.Zero : TimeSpan.FromSeconds(30) };

        var scan = Shield(service).ScanAsync(new PromptShieldRequest("hello", [Marker + Numbered(300_000)]));

        (await scan.WaitAsync(TimeSpan.FromSeconds(8))).IsBlocked.Should().BeTrue();
        service.Calls.Should().HaveCountLessThanOrEqualTo(PromptShieldService.MaxCallsAtOnce);
    }

    [Theory]
    [InlineData(false, 50, 1_000, true)] // typed message alone, after a completed scan: the configured limit
    [InlineData(true, 50, 300, false)] // with a document: longer than the configured limit
    [InlineData(true, 50, 30_000, true)] // with a document: still a limit
    [InlineData(true, 10_000, 2_500, false)] // a longer configured limit counts for documents too
    public async Task Scan_OneCall_EndsAtItsLimit(bool withDocument, int configuredMs, int answerAfterMs, bool timesOut)
    {
        await FirstScan();
        var service = new ContentSafety { DelayFor = _ => TimeSpan.FromMilliseconds(answerAfterMs) };
        var request = new PromptShieldRequest("hello", withDocument ? ["name.txt\ntext"] : null);

        var result = await Shield(service, configuredMs).ScanAsync(request).WaitAsync(TimeSpan.FromSeconds(20));

        service.Calls.Should().ContainSingle();
        result.FailedOpen.Should().Be(timesOut);
        result.InputNotAccepted.Should().BeFalse();
    }

    [Theory]
    [InlineData(50, 300, false)] // longer than the configured limit
    [InlineData(50, 30_000, true)] // still a limit
    [InlineData(10_000, 2_500, false)] // a longer configured limit stays
    public async Task FirstScan_OfATypedMessage_HasALongerLimit(int configuredMs, int answerAfterMs, bool timesOut)
    {
        var service = new ContentSafety { DelayFor = _ => TimeSpan.FromMilliseconds(answerAfterMs) };

        var result = await Shield(service, configuredMs).ScanAsync(new PromptShieldRequest("hello")).WaitAsync(TimeSpan.FromSeconds(20));

        result.FailedOpen.Should().Be(timesOut);
    }

    [Fact]
    public async Task AScan_WhileTheFirstOneRuns_HasTheLongerLimitToo()
    {
        var service = new ContentSafety { DelayFor = _ => TimeSpan.FromMilliseconds(300) };

        var results = await Task.WhenAll(
            Shield(service, timeoutMs: 50).ScanAsync(new PromptShieldRequest("one")),
            Shield(service, timeoutMs: 50).ScanAsync(new PromptShieldRequest("two")));

        results.Should().OnlyContain(r => !r.FailedOpen);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("error")]
    public async Task AfterAScanWithoutAnAnswer_TheLongerLimitStays(string firstAnswer)
    {
        var service = new ContentSafety
        {
            StatusFor = body => body.Contains("error") ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK,
            DelayFor = body => body.Contains("none") ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(300),
        };

        var first = await Shield(service, timeoutMs: 50).ScanAsync(new PromptShieldRequest(firstAnswer)).WaitAsync(TimeSpan.FromSeconds(20));
        var second = await Shield(service, timeoutMs: 50).ScanAsync(new PromptShieldRequest("hello"));

        first.FailedOpen.Should().BeTrue();
        second.FailedOpen.Should().BeFalse();
    }

    [Fact]
    public async Task Scan_InParts_HasItsOwnLimit()
    {
        var service = new ContentSafety { DelayFor = _ => TimeSpan.FromMilliseconds(300) };

        var result = await Shield(service, timeoutMs: 50).ScanAsync(new PromptShieldRequest("hello", [Numbered(20_000)]));

        result.FailedOpen.Should().BeFalse();
    }

    [Theory]
    [InlineData("clean", HttpStatusCode.OK, AiTelemetry.ShieldOutcomeCompleted)]
    [InlineData(Marker, HttpStatusCode.OK, AiTelemetry.ShieldOutcomeBlocked)]
    [InlineData("LASTPART", HttpStatusCode.BadRequest, AiTelemetry.ShieldOutcomeFailedOpenInput)]
    [InlineData("LASTPART", HttpStatusCode.TooManyRequests, AiTelemetry.ShieldOutcomeFailedOpenError)]
    [InlineData("LASTPART", HttpStatusCode.Forbidden, AiTelemetry.ShieldOutcomeFailedOpenAuth)]
    public async Task Scan_InParts_IsCountedOnce(string ending, HttpStatusCode statusOfLastPart, string outcome)
    {
        var tenant = Guid.NewGuid().ToString();
        var outcomes = new ConcurrentQueue<string?>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == "ai.safety.shield_evaluations")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var all = tags.ToArray().ToDictionary(t => t.Key, t => t.Value as string);
            if (all.GetValueOrDefault("tenant.id") == tenant)
            {
                outcomes.Enqueue(all["outcome"]);
            }
        });
        listener.Start();
        var service = new ContentSafety { StatusFor = body => body.Contains("LASTPART") ? statusOfLastPart : HttpStatusCode.OK };

        using (AiMeteringContext.Begin(tenant, null, "test"))
        {
            await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(30_000) + ending]));
        }

        outcomes.Should().Equal(outcome);
    }

    // ── the parts of a chat turn ────────────────────────────────────────────────────────

    [Fact]
    public void TurnInput_SeparatesTheTypedMessage_FromFileNamesAndTexts()
    {
        var pending = Pending("1");
        var input = ChatEndpoints.BuildTurnScanInput("typed", [File("a.txt", "first"), File("b.txt", "second")], pending);

        input.ComposedMessage.Should().Contain("first").And.Contain("second");
        input.TypedMessage.Should().Be("typed");
        input.Documents.Should().Equal("a.txt\nfirst", "b.txt\nsecond", ElicitationTurnRouter.FrameValues(pending));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TurnInput_HoldsEveryValueOfTheComposedMessage(bool leaveOneOut)
    {
        // Two turns that differ in every value: once the scanned values are taken out, only the same fixed wording may be left.
        WordingWithoutScannedValues("K7").Should().Be(WordingWithoutScannedValues("Z9"));

        string WordingWithoutScannedValues(string id)
        {
            var input = ChatEndpoints.BuildTurnScanInput(
                $"typed-{id}", [File($"name-{id}", $"text-{id}"), File($"other-{id}", $"more-{id}")], Pending(id));
            if (leaveOneOut)
            {
                input = input.Without!(new HashSet<int> { 0 });
                input.ComposedMessage.Should().Contain($"name-{id}").And.NotContain($"text-{id}").And.Contain($"more-{id}");
            }

            return input.Documents.SelectMany(d => d.Split('\n')).Append(input.TypedMessage)
                .Aggregate(input.ComposedMessage, (text, value) => text.Replace(value, "*"));
        }
    }

    [Theory]
    [InlineData(700_000, 10, "long|long,short")] // the longest goes first, wherever it stands
    [InlineData(10, 700_000, "short|long,short")]
    [InlineData(700_000, 700_001, "long,short")]
    [InlineData(10, 10, "long,short")] // fits in one scan, but was not accepted: no file is used
    public void WithFewerFiles_LeavesOutTheLongestFirst_ThenAll(int first, int second, string expected)
    {
        var input = ChatEndpoints.BuildTurnScanInput(
            "typed", [File("long", Numbered(first)), File("short", Numbered(second))], answered: null);

        string.Join('|', input.WithFewerFiles().Select(i => string.Join(',', i.LeftOutFiles.Select(f => f.Name)))).Should().Be(expected);
    }

    private static ChatMessageAttachment File(string name, string text) => new(name, "text/plain", text);

    private static PendingInvocation Pending(string id) => new()
    {
        GateId = $"gate-{id}",
        SessionId = $"session-{id}",
        TenantId = $"tenant-{id}",
        ToolId = $"tool-{id}",
        ArgsJson = $"args-{id}",
        MissingFields = [$"field1-{id}", $"field2-{id}"],
        DocumentRef = $"document-{id}",
    };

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

    private Task FirstScan() => Shield(new ContentSafety()).ScanAsync(new PromptShieldRequest("first"));

    private PromptShieldService Shield(ContentSafety service, int timeoutMs = 10_000) => new(
        new ClientFactory(service),
        _process,
        new AiTelemetry(),
        _log,
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PromptShieldService.TimeoutMsConfigKey] = $"{timeoutMs}" })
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
        public Func<string, TimeSpan> DelayFor { get; init; } = _ => TimeSpan.Zero;
        public int MostAtOnce => _most;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _now);
            lock (Calls) { _most = Math.Max(_most, now); }
            try
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                Calls.Add(body);
                await Task.Delay(DelayFor(body), ct);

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
            Lines.Enqueue(format(state, ex) + ex);
    }
}
