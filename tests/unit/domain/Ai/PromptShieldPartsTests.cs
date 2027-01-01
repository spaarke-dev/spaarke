using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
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

    private readonly FakeTimeProvider _time = new();

    /// <summary>The measurements of other classes arrive too; those of a test arrive in its own flow.</summary>
    private static readonly AsyncLocal<object?> Recorder = new();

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

    // ── the time limits ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("hello", false, false)]
    [InlineData("hello", true, false)]
    [InlineData(Marker, false, true)]
    [InlineData(Marker, true, true)]
    public async Task Scan_OneCall_AnAnswerJustBeforeTheLimit_Counts(string text, bool inDocument, bool refused)
    {
        var request = inDocument ? new PromptShieldRequest("hello", [text]) : new PromptShieldRequest(text);

        var result = await ScanOnFakeTime(request, answerAfterMs: 1_900, waitMs: 1_900);

        result.FailedOpen.Should().BeFalse();
        result.IsBlocked.Should().Be(refused);
        result.LatencyMs.Should().Be(1_900);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scan_OneCall_WithoutAnAnswerAtTwoSeconds_HasNoAnswer(bool withDocument)
    {
        var result = await ScanOnFakeTime(
            new PromptShieldRequest("hello", withDocument ? ["name.txt\ntext"] : null), answerAfterMs: null, waitMs: 2_000);

        result.Should().BeEquivalentTo(PromptShieldResult.FailOpen(2_000));
    }

    [Fact]
    public async Task Scan_InParts_AnAnswerJustBeforeTenSeconds_Counts()
    {
        var result = await ScanOnFakeTime(
            new PromptShieldRequest("hello", [Numbered(20_000)]), answerAfterMs: 9_900, waitMs: 9_900, calls: 3);

        result.FailedOpen.Should().BeFalse();
    }

    [Fact]
    public async Task Scan_InParts_WithoutAnAnswerAtTenSeconds_HasNoAnswer()
    {
        var result = await ScanOnFakeTime(
            new PromptShieldRequest("hello", [Numbered(20_000)]), answerAfterMs: null, waitMs: 10_000, calls: 3);

        result.Should().BeEquivalentTo(PromptShieldResult.FailOpen(10_000));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("abc")]
    [InlineData("1e3")]
    [InlineData("99999999999")]
    [InlineData("10001")]
    [InlineData("1999")]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task WithoutAUsableSetting_TheLimitOfOneCallIsTwoSeconds(string? configured)
    {
        var justBefore = await ScanOnFakeTime(new PromptShieldRequest("hello"), answerAfterMs: 1_999.5, waitMs: 1_999.5, configured);
        var atTheLimit = await ScanOnFakeTime(new PromptShieldRequest("hello"), answerAfterMs: null, waitMs: 2_000, configured);

        justBefore.FailedOpen.Should().BeFalse();
        atTheLimit.FailedOpen.Should().BeTrue();
    }

    [Theory]
    [InlineData("2000", 2_000)]
    [InlineData("3000", 3_000)]
    [InlineData("10000", 10_000)]
    public async Task AUsableSetting_IsTheLimitOfOneCall(string configured, int limitMs)
    {
        var justBefore = await ScanOnFakeTime(new PromptShieldRequest("hello"), limitMs - 0.5, limitMs - 0.5, configured);
        var atTheLimit = await ScanOnFakeTime(new PromptShieldRequest("hello"), answerAfterMs: null, waitMs: limitMs, configured);

        justBefore.FailedOpen.Should().BeFalse();
        atTheLimit.FailedOpen.Should().BeTrue();
    }

    [Theory]
    [InlineData(20, 1, 2_000)]
    [InlineData(20_000, 3, 10_000)]
    public async Task AScanOverItsLimit_IsRecordedWithTheLimit_AndNotAsALatency(int documentChars, int calls, int limitMs)
    {
        using var listener = Listen(out var measurements);

        await ScanOnFakeTime(new PromptShieldRequest("hello", [Numbered(documentChars)]), answerAfterMs: null, waitMs: limitMs, calls: calls);

        measurements.Should().Equal(
            $"ai_safety_prompt_shield_over_limit_total limit_ms={limitMs}", "ai.safety.shield_evaluations outcome=failed_open_timeout");
        var line = _log.Lines.Should().ContainSingle().Which;
        line.Should().Contain($"over the limit: no answer in full within limitMs={limitMs}.").And.NotContainEquivalentOf("latency");
    }

    [Fact]
    public async Task AnAnsweredScan_IsRecordedAsALatency_AndNotAsOverItsLimit()
    {
        using var listener = Listen(out var measurements);

        await ScanOnFakeTime(new PromptShieldRequest("hello"), answerAfterMs: 1_900, waitMs: 1_900);

        measurements.Should().Equal(
            "ai_safety_prompt_shield_latency_ms outcome=safe,fail_open_cause=-", "ai.safety.shield_evaluations outcome=completed");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "failed_open_input")]
    [InlineData(HttpStatusCode.Forbidden, "failed_open_auth")]
    public async Task AScanOverItsLimit_WithARefusedPart_KeepsItsCause_AndIsRecordedWithTheLimit(HttpStatusCode status, string outcome)
    {
        using var listener = Listen(out var measurements);
        var service = new ContentSafety
        {
            Time = _time,
            StatusFor = body => body.Contains("FIRSTPART") ? status : HttpStatusCode.OK,
            DelayFor = body => body.Contains("FIRSTPART") ? TimeSpan.Zero : Timeout.InfiniteTimeSpan,
        };

        // One part more than are sent at once: the last one starts when the answer to the refused one has been read.
        const int calls = PromptShieldService.MaxCallsAtOnce + 1;
        var file = "FIRSTPART" + Numbered(Max + (calls - 2) * (Max - Overlap));
        var scan = Shield(service, time: _time).ScanAsync(new PromptShieldRequest("hello", [file]));
        for (var i = 0; i < calls; i++)
        {
            (await service.Waiting.WaitAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();
        }

        _time.Advance(TimeSpan.FromSeconds(10));
        await scan.WaitAsync(TimeSpan.FromSeconds(30));

        measurements.Should().Equal(
            "ai_safety_prompt_shield_over_limit_total limit_ms=10000", $"ai.safety.shield_evaluations outcome={outcome}");
        _log.Lines.Should().ContainSingle().Which.Should().Contain("limitMs=10000").And.NotContainEquivalentOf("latency");
    }

    [Fact]
    public async Task ATextOfTooManyParts_WhoseCallsAreAllAnswered_IsRecordedAsALatency()
    {
        using var listener = Listen(out var measurements);
        var tooLong = Max + PromptShieldService.MaxCalls * (Max - Overlap);

        await Shield(new ContentSafety()).ScanAsync(new PromptShieldRequest("hello", [Numbered(tooLong)]));

        measurements.Should().Equal(
            "ai_safety_prompt_shield_latency_ms outcome=fail_open,fail_open_cause=input", "ai.safety.shield_evaluations outcome=failed_open_input");
        _log.Lines.Should().ContainSingle().Which.Should().Contain("latencyMs=").And.NotContain("limitMs");
    }

    [Theory]
    [InlineData("closed", "connection")]
    [InlineData("broken off", "connection")]
    [InlineData("refused", "error")]
    [InlineData("no secure connection", "error")]
    [InlineData("unreadable answer", "error")]
    public async Task AConnectionThatEnds_HasACodeOfItsOwn(string failure, string cause)
    {
        using var listener = Listen(out var measurements);
        Exception exception = failure switch
        {
            "closed" => new HttpRequestException(HttpRequestError.ResponseEnded, failure, new HttpIOException(HttpRequestError.ResponseEnded)),
            "broken off" => new HttpRequestException(failure, new IOException(failure, new SocketException((int)SocketError.ConnectionReset))),
            "refused" => new HttpRequestException(HttpRequestError.ConnectionError, failure, new SocketException((int)SocketError.ConnectionRefused)),
            "no secure connection" => new HttpRequestException(HttpRequestError.SecureConnectionError, failure, new IOException(failure)),
            _ => new HttpRequestException(HttpRequestError.InvalidResponse, failure, new HttpIOException(HttpRequestError.InvalidResponse)),
        };
        var service = new ContentSafety { FailWith = exception };

        var result = await Shield(service).ScanAsync(new PromptShieldRequest("hello"));

        result.Should().BeEquivalentTo(PromptShieldResult.FailOpen(result.LatencyMs));
        service.Calls.Should().ContainSingle();
        measurements.Should().Equal(
            $"ai_safety_prompt_shield_latency_ms outcome=fail_open,fail_open_cause={cause}",
            $"ai.safety.shield_evaluations outcome=failed_open_{cause}");
        _log.Lines.Should().ContainSingle().Which.Contains("the connection ended while a request was on its way").Should().Be(cause == "connection");
    }

    [Theory]
    [InlineData(20, "ai_safety_prompt_shield_over_limit_total limit_ms=2000", "timeout")]
    [InlineData(20_000, "ai_safety_prompt_shield_latency_ms outcome=fail_open,fail_open_cause=error", "error")]
    public async Task AConnectWithoutAnAnswer_IsOverTheLimitOfASingleCheckOnly(int documentChars, string measurement, string outcome)
    {
        using var listener = Listen(out var measurements);
        var service = new ContentSafety { FailWith = new TaskCanceledException("connect", new TimeoutException()) };

        var result = await Shield(service).ScanAsync(new PromptShieldRequest("hello", [Numbered(documentChars)]));

        result.FailedOpen.Should().BeTrue();
        measurements.Should().Equal(measurement, $"ai.safety.shield_evaluations outcome=failed_open_{outcome}");
    }

    [Fact]
    public async Task WhenTheCallerCancelsOneCall_NothingIsRecorded()
    {
        using var listener = Listen(out var measurements);
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(1), _time);

        var scan = () => ScanOnFakeTime(new PromptShieldRequest("hello"), answerAfterMs: null, waitMs: 1_000, ct: caller.Token);

        await scan.Should().ThrowAsync<OperationCanceledException>();
        measurements.Should().BeEmpty();
        _log.Lines.Should().BeEmpty();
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

    private PromptShieldService Shield(ContentSafety service, string? configured = null, TimeProvider? time = null) => new(
        new ClientFactory(service),
        new PromptShieldTelemetry(),
        new AiTelemetry(),
        _log,
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PromptShieldService.TimeoutMsConfigKey] = configured })
            .Build(),
        time);

    /// <summary>Scans with a service that answers every call after the given time, or never, and moves the clock once all calls wait.</summary>
    private async Task<PromptShieldResult> ScanOnFakeTime(
        PromptShieldRequest request, double? answerAfterMs, double waitMs, string? configured = null, int calls = 1, CancellationToken ct = default)
    {
        var service = new ContentSafety
        {
            Time = _time,
            DelayFor = _ => answerAfterMs is { } ms ? TimeSpan.FromMilliseconds(ms) : Timeout.InfiniteTimeSpan,
        };

        var scan = Shield(service, configured, _time).ScanAsync(request, ct);
        for (var i = 0; i < calls; i++)
        {
            (await service.Waiting.WaitAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();
        }

        _time.Advance(TimeSpan.FromMilliseconds(waitMs));
        var result = await scan.WaitAsync(TimeSpan.FromSeconds(30));
        service.Calls.Should().HaveCount(calls);
        return result;
    }

    private static MeterListener Listen(out ConcurrentQueue<string> measurements)
    {
        var own = new ConcurrentQueue<string>();
        var recorder = new object();
        Recorder.Value = recorder;
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == PromptShieldTelemetry.MeterName || instrument.Name == "ai.safety.shield_evaluations")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((i, _, tags, _) => Add(i, tags));
        listener.SetMeasurementEventCallback<double>((i, _, tags, _) => Add(i, tags));
        listener.Start();
        measurements = own;
        return listener;

        void Add(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            if (Recorder.Value == recorder)
            {
                own.Enqueue($"{instrument.Name} {string.Join(',', tags.ToArray().Select(t => $"{t.Key}={t.Value}"))}");
            }
        }
    }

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
        public Exception? FailWith { get; init; }
        public Func<string, TimeSpan> DelayFor { get; init; } = _ => TimeSpan.Zero;
        public TimeProvider Time { get; init; } = TimeProvider.System;
        public SemaphoreSlim Waiting { get; } = new(0);
        public int MostAtOnce => _most;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _now);
            lock (Calls) { _most = Math.Max(_most, now); }
            try
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                Calls.Add(body);
                var answer = Task.Delay(DelayFor(body), Time, ct);
                Waiting.Release();
                await answer;
                if (FailWith is not null)
                {
                    throw FailWith;
                }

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
