using System.Collections.Concurrent;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Tests.Mocks;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Ai.Sessions.ModelFileNameTests;
using static Sprk.Bff.Api.Services.Ai.Handlers.RecallSessionFileHandler;

namespace Sprk.Bff.Api.Tests.Services.Ai.Handlers;

/// <summary>
/// <c>recall_session_file</c> over every file of the session (<c>allFiles</c>), its arguments, and scope full_text without a query.
/// The rebuild states that need a working index write are in <c>SessionFileLazyReindexSeamTests</c>.
/// </summary>
public sealed class RecallSessionFileHandlerAllFilesTests
{
    private const string Tenant = "tenant-all-files";
    private const string NoneSentence = "None of the files has a matching passage.";
    private const string NoneQuoteSentence = "None of the files has this exact text.";
    private const string Code = "ZX-4471-Q";

    private readonly Guid _session = Guid.NewGuid();
    private readonly FakeIndex _index = new();
    private readonly List<ChatSessionFile> _files = [];
    private readonly Mock<IRecentlyDiscussedTracker> _tracker = new();
    private readonly CapturingLogger _log = new();
    private SessionFileRehydrationService? _rehydration = RehydrationWithoutDurableCopies();
    private int _sessionReads;

    // ── One answer per file ─────────────────────────────────────────────────

    [Theory]
    [InlineData(PurposeAnswerQuestion)]
    [InlineData(PurposeQuote)]
    public async Task TwentyFiles_OneHasTheCode_ThatOneIsFoundAndTheOthersHaveNoMatch(string purpose)
    {
        AddFiles(20);
        _index.Put("id-13", 1, $"The reference is {Code.ToLowerInvariant()}.");
        _files[13] = _files[13] with { SearchDocumentIdsCsv = "id-13_s_0,id-13_s_1" };

        var payload = Payload(await RecallAsync(AllFiles(purpose, Code)));

        payload.Files!.Select(f => f.FileId).Should().Equal(_files.Select(f => f.FileId));
        payload.Files!.Where(f => f.State == FileStateFound).Should().ContainSingle().Which
            .Should().Be(new RecallFileState("id-13", "file-13.pdf", FileStateFound, null, true));
        payload.Files!.Count(f => f.State == FileStateNoMatch).Should().Be(19);
        payload.AllFilesRead.Should().BeTrue();
        payload.ScopeTruncated.Should().BeFalse();
        payload.TruncationReason.Should().BeNull();
        payload.Citations.Should().ContainSingle().Which.Section.Should().Be("file-13.pdf");
        payload.Content.Should().StartWith($"Searched 20 of 20 files. Files with {(purpose == PurposeQuote ? "this exact text" : "a matching passage")}: 1.")
            .And.Contain("=== File: file-13.pdf ===").And.NotContain(NoneSentence);
        _sessionReads.Should().Be(1);
        _index.PeakParallel.Should().BeLessThanOrEqualTo(AllFilesMaxParallel);
        _tracker.Verify(t => t.MarkAsync(Tenant, It.IsAny<string>(), "id-13", It.IsAny<CancellationToken>()), Times.Once);
        _tracker.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EverySearch_NamesTheTenantTheSessionAndExactlyOneFile()
    {
        AddFiles(5);

        await RecallAsync(AllFiles(PurposeAnswerQuestion, "text of"));

        _index.Calls.Should().HaveCount(5).And.OnlyContain(c =>
            c.Options.TenantId == Tenant && c.Options.SessionId == _session.ToString("N") && c.Options.SessionFileIds!.Count == 1 && !c.Options.ReportEachResult);
        _index.Calls.Select(c => c.Options.SessionFileIds![0]).Should().BeEquivalentTo(_files.Select(f => f.FileId));
    }

    [Fact]
    public async Task FileWithoutChunkIds_GetsItsOwnPassagesOnly()
    {
        AddFiles(3);
        _files[1] = _files[1] with { SearchDocumentIdsCsv = string.Empty };
        _index.IgnoreFileFilter = true;

        var payload = Payload(await RecallAsync(AllFiles(PurposeVerify, "text of")));

        payload.Files!.Should().OnlyContain(f => f.State == FileStateFound);
        payload.Citations.Select(c => (c.Section, c.Text)).Should().Equal(
            ("file-0.pdf", "The text of file 0."), ("file-1.pdf", "The text of file 1."), ("file-2.pdf", "The text of file 2."));
    }

    [Fact]
    public async Task FoundWithoutTheTextOfTheQuery_IsNotAnExactMatch()
    {
        AddFiles(1);
        _index.Closest = true;

        var payload = Payload(await RecallAsync(AllFiles(PurposeAnswerQuestion, "what is it about")));

        payload.Files!.Should().Equal(new RecallFileState("id-0", "file-0.pdf", FileStateFound, null, false));
    }

    [Theory]
    [InlineData(PurposeAnswerQuestion)]
    [InlineData(PurposeQuote)]
    public async Task PassageWithTheTextAndALowScore_IsFound(string purpose)
    {
        AddFiles(2);
        _index.Put("id-1", 0, $"The reference is\r\n  {Code}.");
        _index.EveryScoreIsLow = true;

        var payload = Payload(await RecallAsync(AllFiles(purpose, $"reference is {Code}")));

        payload.Files!.Select(f => (f.State, f.ExactMatch)).Should().Equal((FileStateNoMatch, false), (FileStateFound, true));
    }

    [Fact]
    public async Task ExtractDates_ListsTheDatesUnderTheirFile()
    {
        AddFiles(1);
        _index.Put("id-0", 0, "The text of a letter dated 2026-06-22.");

        var payload = Payload(await RecallAsync(AllFiles(PurposeExtractDates, "text of")));

        payload.Content.Should().EndWith("Extracted dates (1): 2026-06-22");
    }

    // ── "None" only when every file was read ────────────────────────────────

    [Theory]
    [InlineData(PurposeAnswerQuestion, NoneSentence)]
    [InlineData(PurposeQuote, NoneQuoteSentence)]
    public async Task NoFileMatches_SaysNone_AndIsNotAnError(string purpose, string sentence)
    {
        AddFiles(20);

        var result = await RecallAsync(AllFiles(purpose, Code));

        result.Success.Should().BeTrue();
        var payload = Payload(result);
        payload.Content.Should().StartWith($"Searched 20 of 20 files. {sentence}");
        payload.AllFilesRead.Should().BeTrue();
        payload.Citations.Should().BeEmpty();
        _tracker.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(PurposeAnswerQuestion)]
    [InlineData(PurposeQuote)]
    public async Task TextThatRunsAcrossPassages_IsFound_WithThePassagesItRunsAcross(string purpose)
    {
        AddFiles(1);
        AddPassages(0, 5);
        _index.Put("id-0", 2, "The parties agree that the notice period is");
        _index.Put("id-0", 3, "period is sixty days.");

        var payload = Payload(await RecallAsync(AllFiles(purpose, "the notice period is sixty days")));

        payload.Files!.Should().Equal(new RecallFileState("id-0", "file-0.pdf", FileStateFound, null, true));
        payload.Citations.Select(c => c.Page).Should().Equal(3, 4);
    }

    [Fact]
    public async Task TextAroundAMissingPassage_IsNotAMatch()
    {
        AddFiles(1);
        _index.Put("id-0", 0, "sixty");
        _index.Put("id-0", 2, " days");
        _files[0] = _files[0] with { SearchDocumentIdsCsv = "id-0_s_0,id-0_s_1,id-0_s_2" };

        var payload = Payload(await RecallAsync(AllFiles(PurposeQuote, "sixty days")));

        payload.Files!.Single().State.Should().Be(FileStateNotRead);
    }

    [Fact]
    public async Task TypographicCharacters_MatchThePlainOnes()
    {
        AddFiles(1);
        _index.Put("id-0", 0, "The Supplier\u2019s \u201Cnon\u2011exclusive\u201D \uFB01rst\u00A0licence.");

        var payload = Payload(await RecallAsync(AllFiles(PurposeQuote, "supplier's \"non-exclusive\" first licence")));

        payload.Files!.Single().ExactMatch.Should().BeTrue();
    }

    [Fact]
    public async Task OneUnreadableFileAmongTwenty_IsNamed_AndNoneIsNotSaid()
    {
        AddFiles(20);
        _index.FailingSearches.Add("id-7");

        var payload = Payload(await RecallAsync(AllFiles(PurposeQuote, Code)));

        payload.Content.Should().NotContain("None").And.Contain("Searched 19 of 20 files.")
            .And.Contain("nothing can be said about what they hold: file-7.pdf (");
        payload.AllFilesRead.Should().BeFalse();
        payload.ScopeTruncated.Should().BeTrue();
        payload.TruncationReason.Should().Be(TruncationReasonFilesNotRead);
    }

    [Theory]
    [InlineData("search fails", OutcomeSearchUnavailable)]
    [InlineData("search times out", OutcomeSearchUnavailable)]
    [InlineData("no durable copy", NotReadRebuildFailed)]
    [InlineData("rebuild throws", NotReadRebuildFailed)]
    [InlineData("nothing can be rebuilt here", NotReadRebuildFailed)]
    [InlineData("probe fails", NotReadProbeFailed)]
    [InlineData("no chunk ids and no results", NotReadNotIndexed)]
    [InlineData("as many passages as asked for", NotReadMorePassages)]
    [InlineData("only a part is in the index", NotReadMorePassages)]
    [InlineData("the index has a passage that the manifest does not list", NotReadMorePassages)]
    [InlineData("the ranker did not score every passage", NotReadNotRanked)]
    public async Task FileThatWasNotRead_SaysWhy(string situation, string reason)
    {
        AddFiles(2);
        switch (situation)
        {
            case "search fails":
                _index.FailingSearches.Add("id-1");
                break;
            case "search times out":
                _index.TimingOut.Add("id-1");
                break;
            case "no durable copy":
                _index.Remove("id-1");
                break;
            case "rebuild throws":
                // RehydrateAsync refuses a blank file id with an exception.
                _files[1] = _files[1] with { FileId = " " };
                break;
            case "nothing can be rebuilt here":
                _index.Remove("id-1");
                _rehydration = null;
                break;
            case "probe fails":
                _index.Remove("id-1");
                _index.FailingProbes.Add("id-1");
                break;
            case "only a part is in the index":
                _files[1] = _files[1] with { SearchDocumentIdsCsv = "id-1_s_0,id-1_s_1" };
                break;
            case "the index has a passage that the manifest does not list":
                _index.Put("id-1", 1, "Another passage.");
                break;
            case "the ranker did not score every passage":
                AddPassages(1, DefaultSectionsTopK + 1);
                _index.Unranked.Add("id-1");
                break;
            case "no chunk ids and no results":
                _index.Remove("id-1");
                _files[1] = _files[1] with { SearchDocumentIdsCsv = string.Empty };
                break;
            case "as many passages as asked for":
                AddPassages(1, AllFilesTopK + 1);
                break;
        }

        var payload = Payload(await RecallAsync(AllFiles(PurposeAnswerQuestion, Code)));

        payload.Files!.Select(f => (f.State, f.Reason, f.ExactMatch)).Should().Equal(
            (FileStateNoMatch, null, false), (FileStateNotRead, reason, false));
        payload.AllFilesRead.Should().BeFalse();
        payload.Content.Should().NotContain("None").And.Contain("file-1.pdf (");
    }

    [Fact]
    public async Task ShortFileThatWasNotRanked_IsHandedOverWhole_AndNoneIsNotSaid()
    {
        AddFiles(2);
        AddPassages(1, DefaultSectionsTopK);
        _index.Unranked.Add("id-1");

        var payload = Payload(await RecallAsync(AllFiles(PurposeAnswerQuestion, Code)));

        payload.Files!.Should().Equal(
            new RecallFileState("id-0", "file-0.pdf", FileStateNoMatch, null, false),
            new RecallFileState("id-1", "file-1.pdf", FileStateNotRanked, null, false));
        payload.Citations.Select(c => (c.Section, c.Page)).Should().Equal(
            Enumerable.Range(1, DefaultSectionsTopK).Select(page => ((string?)"file-1.pdf", page)));
        payload.Content.Should().StartWith("Searched 2 of 2 files. Files with a matching passage: 0.")
            .And.Contain("whole text is below; read it and decide for yourself whether they match: file-1.pdf.")
            .And.Contain("=== File: file-1.pdf ===").And.NotContain("None");
        payload.AllFilesRead.Should().BeTrue();
        payload.TruncationReason.Should().BeNull();
        _tracker.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ShortFileThatWasNotRanked_AndHasNoMatchForAQuote_IsNoMatch()
    {
        AddFiles(1);
        _index.Unranked.Add("id-0");

        var payload = Payload(await RecallAsync(AllFiles(PurposeQuote, Code)));

        payload.Files!.Single().State.Should().Be(FileStateNoMatch);
    }

    [Theory]
    [InlineData(20_000)] // never fits
    [InlineData(9_000)] // fits alone, not next to the match
    public async Task FileThatWasNotRanked_AndDoesNotFitWhole_IsNotRead_AndDoesNotPushAMatchOut(int passageLength)
    {
        AddFiles(2);
        AddPassages(0, 2);
        _index.Put("id-0", 0, new string('a', passageLength));
        _index.Put("id-0", 1, new string('b', passageLength));
        _index.Unranked.Add("id-0");
        _index.Put("id-1", 0, Code + new string('c', 20_000));

        var payload = Payload(await RecallAsync(AllFiles(PurposeAnswerQuestion, Code)));

        payload.Files!.Select(f => (f.State, f.Reason)).Should().Equal(
            (FileStateNotRead, NotReadNotRankedNoRoom), (FileStateFound, null));
        payload.Citations.Should().ContainSingle().Which.Section.Should().Be("file-1.pdf");
        payload.Content.Should().NotContain("whole text is below")
            .And.Contain("read this file alone with scope 'full_text'");
        payload.TruncationReason.Should().Be(TruncationReasonFilesNotRead);
    }

    /// <summary>The same states in a one-file recall are an empty result.</summary>
    [Theory]
    [InlineData("no durable copy")]
    [InlineData("probe fails")]
    [InlineData("no chunk ids")]
    public async Task OneFileRecall_AnswersTheseStatesAsAnEmptyResult(string situation)
    {
        AddFiles(1);
        if (situation == "probe fails")
        {
            _index.FailingProbes.Add("id-0");
        }
        else
        {
            _index.Remove("id-0");
        }
        if (situation == "no chunk ids")
        {
            _files[0] = _files[0] with { SearchDocumentIdsCsv = string.Empty };
        }

        var result = await RecallAsync(new { fileId = "id-0", purpose = PurposeAnswerQuestion, query = Code });

        result.ErrorCode.Should().Be(ErrorNoCitationsAvailable);
    }

    // ── Limits ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task MoreFilesThanTheLimit_TheRestIsNotSearchedAndNamed()
    {
        AddFiles(AllFilesMaxFiles + 1);

        var payload = Payload(await RecallAsync(AllFiles(PurposeQuote, Code)));

        payload.Files!.Should().HaveCount(AllFilesMaxFiles + 1);
        payload.Files![^1].Should().Be(new RecallFileState("id-20", "file-20.pdf", FileStateNotRead, NotReadFileLimit, false));
        payload.Content.Should().NotContain("None").And.Contain("file-20.pdf (");
        _index.Calls.Should().NotContain(c => c.Options.SessionFileIds!.Contains("id-20"));
    }

    [Fact]
    public async Task PassagesThatDoNotFit_FilesWithTheExactTextComeFirst_AndTheOthersAreNamed()
    {
        AddFiles(3);
        _index.Closest = true;
        _index.Put("id-0", 0, new string('a', 20_000));
        _index.Put("id-1", 0, new string('b', 20_000));
        _index.Put("id-2", 0, Code + new string('c', 20_000));

        var payload = Payload(await RecallAsync(AllFiles(PurposeAnswerQuestion, Code)));

        payload.Files!.Select(f => (f.State, f.Reason, f.ExactMatch)).Should().Equal(
            (FileStateNotRead, ReasonAnswerSizeLimit, false),
            (FileStateNotRead, ReasonAnswerSizeLimit, false),
            (FileStateFound, null, true));
        payload.Citations.Should().ContainSingle().Which.Section.Should().Be("file-2.pdf");
        payload.Content.Should().Contain("file-0.pdf (").And.Contain("file-1.pdf (");
        payload.TruncationReason.Should().Be(TruncationReasonFilesNotRead);
        _tracker.Verify(t => t.MarkAsync(Tenant, It.IsAny<string>(), "id-2", It.IsAny<CancellationToken>()), Times.Once);
        _tracker.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task LongFile_DoesNotPushAnotherFileOut_AndSaysThatPassagesWereLeftOut()
    {
        AddFiles(2);
        for (var i = 0; i < 5; i++)
        {
            _index.Put("id-0", i, Code + new string('a', 9_000));
        }
        _files[0] = _files[0] with { SearchDocumentIdsCsv = string.Join(",", Enumerable.Range(0, 5).Select(i => $"id-0_s_{i}")) };
        _index.Put("id-1", 0, Code + new string('b', 9_000));

        var payload = Payload(await RecallAsync(AllFiles(PurposeQuote, Code)));

        payload.Files!.Select(f => (f.State, f.Reason)).Should().Equal(
            (FileStateFound, ReasonAnswerSizeLimit), (FileStateFound, null));
        payload.Citations.Sum(c => c.Text.Length).Should().BeLessThanOrEqualTo(AllFilesMaxChars);
        payload.Content.Should().Contain("more matching passages than fit in this answer: file-0.pdf.");
        payload.AllFilesRead.Should().BeTrue();
        payload.ScopeTruncated.Should().BeTrue();
        payload.TruncationReason.Should().Be(ReasonAnswerSizeLimit);
    }

    // ── Arguments ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{"allFiles":true,"fileId":"id-0","purpose":"quote","query":"x"}""", "not both")]
    [InlineData("""{"purpose":"quote","query":"x"}""", "'fileId'")]
    [InlineData("""{"allFiles":false,"purpose":"quote","query":"x"}""", "'fileId'")]
    [InlineData("""{"allFiles":"yes","fileId":"id-0","purpose":"quote","query":"x"}""", "true or false")]
    [InlineData("""{"allFiles":true,"purpose":"quote"}""", "'query'")]
    [InlineData("""{"allFiles":true,"purpose":"quote","query":" "}""", "'query'")]
    [InlineData("""{"allFiles":true,"purpose":"quote","query":"x","scope":"full_text"}""", "relevant_sections, tables, citations")]
    [InlineData("""{"allFiles":true,"purpose":"quote","query":"x","scope":"summary"}""", "relevant_sections, tables, citations")]
    [InlineData("""{"fileId":"id-0","purpose":"quote"}""", "'query'")]
    [InlineData("""{"fileId":"id-0","purpose":"quote","scope":"summary"}""", "'query'")]
    public async Task WrongArguments_AreRefusedTheSameWayByBothChecks(string json, string message)
    {
        AddFiles(1);

        var validation = CreateHandler().ValidateChat(Context(json), Tool);
        var result = await CreateHandler().ExecuteChatAsync(Context(json), Tool, CancellationToken.None);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Contain(message);
        result.ErrorCode.Should().Be(ToolErrorCodes.ValidationFailed);
        result.ErrorMessage.Should().Contain(message);
        _index.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"allFiles":true,"purpose":"quote","query":"x"}""")]
    [InlineData("""{"allFiles":true,"fileId":"","purpose":"quote","query":"x","scope":"tables"}""")]
    [InlineData("""{"allFiles":null,"fileId":"id-0","purpose":"quote","query":"x"}""")]
    [InlineData("""{"fileId":"id-0","purpose":"quote","scope":"full_text"}""")]
    public void RightArguments_PassTheCheck(string json) =>
        CreateHandler().ValidateChat(Context(json), Tool).IsValid.Should().BeTrue();

    [Fact]
    public async Task UnknownNameWithoutAllFiles_GetsTheFixedAnswer_AndSearchesNothing()
    {
        AddFiles(3);

        var result = await RecallAsync(new { fileId = "Elsewhere.pdf", purpose = PurposeQuote, query = "text of" });

        result.Summary.Should().Be("The file was not found in this conversation.");
        result.Data!.Value.GetRawText().Should().Be(
            """{"content":"","citations":[],"scope_truncated":true,"truncation_reason":"not_found"}""");
        _sessionReads.Should().Be(1);
        _index.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AllFilesInASessionWithoutFiles_GetsTheNotFoundAnswer()
    {
        var result = await RecallAsync(AllFiles(PurposeQuote, Code));

        result.Data!.Value.GetRawText().Should().Be(
            """{"content":"","citations":[],"scope_truncated":true,"truncation_reason":"not_found"}""");
    }

    [Fact]
    public async Task FileIdPurposeAndQueryAlone_ReturnTheOneFileAnswerWithoutTheNewFields()
    {
        AddFiles(2);

        var result = await RecallAsync(new { fileId = "id-1", purpose = PurposeQuote, query = "text of" });

        result.Data!.Value.GetRawText().Should().Be(
            """{"content":"The text of file 1.","citations":[{"page":1,"paragraph":null,"section":null,"text":"The text of file 1."}],"scope_truncated":false,"truncation_reason":null}""");
        _index.Calls.Should().ContainSingle().Which.Options.TopK.Should().Be(DefaultSectionsTopK);
    }

    [Fact]
    public async Task Cancelled_EndsTheRecallAsCancelled()
    {
        AddFiles(3);
        using var cancelled = new CancellationTokenSource();
        _index.OnCall = cancelled.Cancel;

        var result = await CreateHandler().ExecuteChatAsync(
            Context(JsonSerializer.Serialize(AllFiles(PurposeQuote, Code))), Tool, cancelled.Token);

        result.ErrorCode.Should().Be(ToolErrorCodes.Cancelled);
    }

    // ── full_text ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("words of no passage")]
    public async Task FullText_ReturnsEveryPassage_WithOrWithoutAQuery(string? query)
    {
        AddFiles(1);
        AddPassages(0, 3);

        var payload = Payload(await RecallAsync(new { fileId = "id-0", purpose = PurposeAnswerQuestion, scope = ScopeFullText, query }));

        var call = _index.Calls.Should().ContainSingle().Subject;
        call.Query.Should().Be("*");
        call.Options.OrderByChunkIndex.Should().BeTrue();
        payload.Citations.Select(c => c.Page).Should().Equal(1, 2, 3);
        payload.ScopeTruncated.Should().BeFalse();
    }

    [Theory]
    [InlineData(100, true, false)]
    [InlineData(101, true, true)]
    [InlineData(99, false, false)]
    [InlineData(100, false, true)] // Without chunk ids, as many as asked for can be more.
    public async Task FullText_WithMorePassagesThanReturned_IsTruncated(int passages, bool chunkIds, bool truncated)
    {
        AddFiles(1);
        AddPassages(0, passages);
        if (!chunkIds)
        {
            _files[0] = _files[0] with { SearchDocumentIdsCsv = string.Empty };
        }

        var payload = Payload(await RecallAsync(new { fileId = "id-0", purpose = PurposeSummarize, scope = ScopeFullText }));

        payload.ScopeTruncated.Should().Be(truncated);
        payload.TruncationReason.Should().Be(truncated ? TruncationReasonExceeded8K : null);
        payload.Content.Should().NotBeEmpty();
    }

    // ── Logs ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Logs_HoldNoFileNameAndNoQuery()
    {
        AddFiles(6);
        _index.FailingSearches.Add("id-0");
        _index.TimingOut.Add("id-1");
        _index.Remove("id-2");
        _index.FailingProbes.Add("id-3");
        _index.Put("id-4", 0, Code);

        await RecallAsync(AllFiles(PurposeAnswerQuestion, Code));
        await RecallAsync(new { fileId = "file-4.pdf", purpose = PurposeQuote, query = Code });
        await RecallAsync(new { fileId = "Elsewhere.pdf", purpose = PurposeQuote, query = Code });

        _log.Lines.Should().HaveCountGreaterThan(5);
        _log.Lines.Should().NotContain(l =>
            l.Contains(".pdf", StringComparison.OrdinalIgnoreCase) || l.Contains(Code, StringComparison.OrdinalIgnoreCase));
    }

    // ── The names in the answer ─────────────────────────────────────────────

    [Fact]
    public async Task AllFiles_NamesEachFileInOneForm()
    {
        AddFiles(1);
        _files[0] = _files[0] with { FileName = Name };

        var result = await RecallAsync(AllFiles(PurposeAnswerQuestion, "text of"));

        var payload = Payload(result);
        payload.Files!.Should().ContainSingle().Which.FileName.Should().Be(Shown);
        payload.Citations.Should().ContainSingle().Which.Section.Should().Be(Shown);
        payload.Content.Should().Contain($"=== File: {Shown} ===");
        ShouldNameTheFileThisWay(AsTheModelGetsIt(result));
    }

    [Theory]
    [InlineData(ScopeRelevantSections)]
    [InlineData(ScopeFullText)]
    public async Task OneFile_NamesItInTheSummaryAndTheCitationsInOneForm(string scope)
    {
        AddFiles(1);
        _files[0] = _files[0] with { FileName = Name };
        _index.SourceName = Name;

        var result = await RecallAsync(new { fileId = "id-0", purpose = PurposeAnswerQuestion, query = "text of", scope });

        Payload(result).Citations.Should().ContainSingle().Which.Section.Should().Be(Shown);
        result.Summary.Should().Contain($"from file '{Shown}'");
        ShouldNameTheFileThisWay(AsTheModelGetsIt(result));
    }

    // ── Harness ─────────────────────────────────────────────────────────────

    private static readonly AnalysisTool Tool = new() { Id = Guid.NewGuid(), Name = "recall_session_file", Type = ToolType.Custom };

    private static object AllFiles(string purpose, string query) => new { allFiles = true, purpose, query };

    private static RecallSessionFilePayload Payload(ToolResult result)
    {
        result.Success.Should().BeTrue(result.ErrorMessage);
        return result.GetData<RecallSessionFilePayload>()!;
    }

    /// <summary>Files id-0, id-1, ... with one passage each, all listed in the manifest.</summary>
    private void AddFiles(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _files.Add(new ChatSessionFile($"id-{i}", $"file-{i}.pdf", "application/pdf", 1, $"id-{i}_s_0", DateTimeOffset.UtcNow));
            _index.Put($"id-{i}", 0, $"The text of file {i}.");
        }
    }

    private void AddPassages(int file, int count)
    {
        for (var i = 0; i < count; i++)
        {
            _index.Put($"id-{file}", i, $"Passage {i}.");
        }
        _files[file] = _files[file] with { SearchDocumentIdsCsv = string.Join(",", Enumerable.Range(0, count).Select(i => $"id-{file}_s_{i}")) };
    }

    private Task<ToolResult> RecallAsync(object arguments) =>
        CreateHandler().ExecuteChatAsync(Context(JsonSerializer.Serialize(arguments)), Tool, CancellationToken.None);

    private ChatInvocationContext Context(string json) => new()
    {
        ChatSessionId = _session,
        TenantId = Tenant,
        DecisionId = Guid.NewGuid(),
        ToolArgumentsJson = json
    };

    private RecallSessionFileHandler CreateHandler()
    {
        var sessions = new Mock<ChatSessionManager>(
            Mock.Of<ITenantCache>(), Mock.Of<IChatDataverseRepository>(), NullLogger<ChatSessionManager>.Instance, null!, null!)
        { CallBase = false };
        sessions
            .Setup(m => m.GetSessionAsync(Tenant, _session.ToString("N"), It.IsAny<CancellationToken>()))
            .Callback(() => _sessionReads++)
            .ReturnsAsync(new ChatSession(
                _session.ToString("N"), Tenant, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [], UploadedFiles: _files)
            { OwnerOid = TestSessionOwner.Oid });

        return new RecallSessionFileHandler(
            _index.Service, sessions.Object, FakeFileCheck.Off(), TimeProvider.System, _log, null, _tracker.Object, _rehydration);
    }

    private static SessionFileRehydrationService RehydrationWithoutDurableCopies() => new(
        new SessionFileBlobStore(new InMemorySessionFileBlobGateway(), NullLogger<SessionFileBlobStore>.Instance),
        Mock.Of<ITextExtractor>(),
        indexingPipeline: null,
        NullLogger<SessionFileRehydrationService>.Instance);

    /// <summary>
    /// The session-files index. It applies the file filter and the passage limit, and answers like the service does: "*" and the
    /// existence probe give every passage, and a passage with the query has a high score.
    /// </summary>
    private sealed class FakeIndex
    {
        private readonly SortedDictionary<(string FileId, int Chunk), string> _passages = [];
        private int _running;

        public FakeIndex()
        {
            var service = new Mock<IRagService>();
            service.Setup(r => r.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
                .Returns<string, RagSearchOptions, CancellationToken>(SearchAsync);
            Service = service.Object;
        }

        public IRagService Service { get; }

        public ConcurrentQueue<(string Query, RagSearchOptions Options)> Calls { get; } = new();

        /// <summary>The source name every passage comes back with.</summary>
        public string? SourceName { get; set; }

        public HashSet<string> FailingSearches { get; } = [];

        public HashSet<string> TimingOut { get; } = [];

        public HashSet<string> FailingProbes { get; } = [];

        /// <summary>A scored search gives the closest passages too, not only those with the query.</summary>
        public bool Closest { get; set; }

        /// <summary>Files whose passages come back with the plain search score only.</summary>
        public HashSet<string> Unranked { get; } = [];

        public bool EveryScoreIsLow { get; set; }

        /// <summary>Returns the passages of every file, whichever file is asked for.</summary>
        public bool IgnoreFileFilter { get; set; }

        public Action? OnCall { get; set; }

        public int PeakParallel { get; private set; }

        public void Put(string fileId, int chunk, string text) => _passages[(fileId, chunk)] = text;

        public void Remove(string fileId)
        {
            foreach (var key in _passages.Keys.Where(k => k.FileId == fileId).ToList())
            {
                _passages.Remove(key);
            }
        }

        private async Task<RagSearchResponse> SearchAsync(string query, RagSearchOptions options, CancellationToken cancellationToken)
        {
            Calls.Enqueue((query, options));
            OnCall?.Invoke();
            var running = Interlocked.Increment(ref _running);
            lock (_passages)
            {
                PeakParallel = Math.Max(PeakParallel, running);
            }
            await Task.Delay(5, cancellationToken);
            Interlocked.Decrement(ref _running);

            var isProbe = !options.UseKeywordSearch;
            var fileId = options.SessionFileIds!.Single();
            if ((isProbe ? FailingProbes : FailingSearches).Contains(fileId))
            {
                throw new InvalidOperationException("The index did not answer.");
            }
            if (TimingOut.Contains(fileId))
            {
                throw new TaskCanceledException("The index took too long.");
            }

            float ScoreOf(string text) =>
                !EveryScoreIsLow && (Closest || text.Contains(query, StringComparison.OrdinalIgnoreCase)) ? 2f : 0.1f;
            var everyPassage = isProbe || query == "*";
            return new RagSearchResponse
            {
                Results = _passages
                    .Where(p => IgnoreFileFilter || p.Key.FileId == fileId)
                    .Where(p => everyPassage || ScoreOf(p.Value) >= options.MinScore)
                    .Take(options.TopK)
                    .Select(p => new RagSearchResult
                    {
                        Id = $"{p.Key.FileId}_s_{p.Key.Chunk}",
                        DocumentId = p.Key.FileId,
                        KnowledgeSourceName = SourceName,
                        Content = p.Value,
                        ChunkIndex = p.Key.Chunk,
                        Score = Unranked.Contains(p.Key.FileId) || query == "*" ? 0.02f : ScoreOf(p.Value),
                        SemanticScore = Unranked.Contains(p.Key.FileId) || query == "*" ? null : ScoreOf(p.Value)
                    })
                    .ToList()
            };
        }
    }

    private sealed class CapturingLogger : ILogger<RecallSessionFileHandler>
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Enqueue($"{formatter(state, exception)} {exception}");
    }
}
