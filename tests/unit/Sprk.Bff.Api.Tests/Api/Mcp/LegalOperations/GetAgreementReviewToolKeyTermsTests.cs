using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Moq;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp.LegalOperations;

/// <summary>
/// <c>spaarke_get_agreement_review</c>, the key-term section (specialist-legal-agents-contracts-r2 task 022 part B; FR-19, ADR-015): the status read answers a key-term run with the table
/// ONLY once the run is Completed and only to the caller who started it (the real store behind the real service, <see cref="ContractReviewRig"/>), shows a not-stated cell as "not stated",
/// shows the quote check of every cell and marks a quote that was not verified as untrusted, and logs no cell text. A positions review's and a redline summary's bodies are unchanged.
/// </summary>
public sealed class GetAgreementReviewToolKeyTermsTests
{
    private static readonly Guid RunId = Guid.Parse("0a0a0a0a-0022-4022-8022-0000000000c1");
    private static readonly Guid DocA = Guid.Parse("0a0a0a0a-0022-4022-8022-0000000000a1");
    private static readonly Guid DocB = Guid.Parse("0a0a0a0a-0022-4022-8022-0000000000b2");
    private const string ReviewId = "spk-rv-0a0a0a0a0022402280220000000000c1";
    private const string Route = "SPK-C-K7MS";
    private const string RouteDisplay = "⟨SPK·C·K7MS⟩";
    private const string Hash = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    private const string SecretValue = "USD 777,777";
    private const string SecretQuote = "The cap is seven hundred and seventy-seven thousand.";
    private const string SecretNote = "Rated YELLOW because of the carve-out in clause 9.2.";

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = AgentProfileTestData.TenantPrincipal(AgentProfileTestData.CallerAOid),
        TraceIdentifier = "trace-022b-get",
    };

    private static AgreementKeyTermCell Cell(
        string columnId, string state = "found", string value = SecretValue, string quote = SecretQuote, string clause = "9.1", string? rating = "YELLOW", string note = SecretNote, string check = "verified") =>
        new(columnId, state, value, quote, clause, rating, note, check);

    private static ContractKeyTermsView Table() => new()
    {
        Columns = [new("liability-cap", "Liability cap", "amount"), new("governing-law", "Governing law", "text"), new("term", "Term", "duration")],
        Cells =
        [
            new(DocA, Cell("liability-cap")),
            new(DocA, Cell("governing-law", value: "England and Wales", quote: "Governed by the laws of England and Wales.", clause: "14", rating: null, note: string.Empty)),
            new(DocA, Cell("term", state: "not-stated", value: string.Empty, quote: string.Empty, clause: string.Empty, rating: null, note: string.Empty, check: "unchecked")),
            new(DocB, Cell("liability-cap", state: "needs-review", value: string.Empty, quote: "an invented quote", rating: "N/A", note: "Quote not found in the agreement text.", check: "NOT FOUND")),
            new(DocB, Cell("governing-law", value: "New York", quote: "Governed by New York law.", clause: "12", rating: null, note: string.Empty)),
            new(DocB, Cell("term", state: "unclear", value: "2 years", quote: string.Empty, clause: string.Empty, rating: null, note: string.Empty, check: "unchecked")),
        ],
        ActionVersion = AgreementKeyTermsAction.Version,
    };

    private static ContractReviewView View(ContractReviewState state, ContractKeyTermsView? keyTerms, ContractReviewFunction function = ContractReviewFunction.KeyTerms, string? failure = null) => new()
    {
        RunId = RunId,
        ReviewId = ReviewId,
        RouteCode = Route,
        RouteCodeDisplay = RouteDisplay,
        ContractType = "msa",
        Side = "customer",
        State = state,
        FailureCode = failure,
        Function = function,
        KeyTerms = keyTerms,
    };

    private static Task<CallToolResult> RunAsync(ContractReviewView? view)
    {
        var service = new Mock<IContractReviewAi>();
        service.Setup(s => s.ReadAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(view);
        return GetAgreementReviewTool.RunAsync(
            new Dictionary<string, JsonElement> { ["runId"] = JsonSerializer.SerializeToElement(RunId.ToString("D")) }, Caller(), service.Object, NullLogger.Instance, CancellationToken.None);
    }

    private static JsonElement Result(CallToolResult result) => result.StructuredContent!.Value.GetProperty("result");

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    private static List<JsonElement> Cells(JsonElement keyTerms, int agreement) =>
        keyTerms.GetProperty("agreements")[agreement].GetProperty("cells").EnumerateArray().ToList();

    private static string? Member(JsonElement cell, string name) => cell.TryGetProperty(name, out var v) ? v.GetString() : null;

    // ---------------------------------------------------------------------------------------------------------------------------
    // Completed: the table
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_ACompletedKeyTermRun_ReturnsOneStructuredCellPerColumn_PerAgreement_WithEachFieldApart()
    {
        var result = await RunAsync(View(ContractReviewState.Completed, Table()));

        result.IsError.Should().NotBe(true);
        var review = Result(result);
        review.GetProperty("function").GetString().Should().Be("key-terms");
        review.GetProperty("outcome").GetString().Should().Be("completed");
        review.GetProperty("positionCount").GetInt32().Should().Be(0);
        var keyTerms = review.GetProperty("keyTerms");
        keyTerms.GetProperty("agreementCount").GetInt32().Should().Be(2);
        keyTerms.GetProperty("columnCount").GetInt32().Should().Be(3);
        keyTerms.GetProperty("cellCount").GetInt32().Should().Be(6);
        keyTerms.GetProperty("actionVersion").GetString().Should().Be("AGREEMENT-KEY-TERMS@v1");
        keyTerms.GetProperty("agreements").EnumerateArray().Select(a => a.GetProperty("documentId").GetString()).Should().Equal(DocA.ToString("D"), DocB.ToString("D"));
        var first = Cells(keyTerms, 0);
        first.Select(c => Member(c, "columnId")).Should().Equal("liability-cap", "governing-law", "term");
        first[0].GetProperty("label").GetString().Should().Be("Liability cap");
        first[0].GetProperty("value").GetString().Should().Be(SecretValue);
        first[0].GetProperty("state").GetString().Should().Be("found");
        first[0].GetProperty("rating").GetString().Should().Be("YELLOW");
        first[0].GetProperty("quoteCheck").GetString().Should().Be("verified");
        first[0].GetProperty("quote").GetString().Should().Be(SecretQuote);
        first[0].GetProperty("clause").GetString().Should().Be("9.1");
        first[1].TryGetProperty("rating", out _).Should().BeFalse("a column with no topic has no rating");
        Text(result).Should().Contain("key-term table").And.Contain(RouteDisplay).And.Contain("2 agreements x 3 columns (6 cells)").And.NotContain("\n");
    }

    [Fact]
    public async Task Get_ANotStatedCell_ShowsNotStated_NeverBlank_AndAnEmptyValueOfAnotherStateShowsNoValue()
    {
        var result = await RunAsync(View(ContractReviewState.Completed, Table()));

        var keyTerms = Result(result).GetProperty("keyTerms");
        Cells(keyTerms, 0)[2].GetProperty("value").GetString().Should().Be("not stated");
        Cells(keyTerms, 1)[0].GetProperty("value").GetString().Should().Be("no value", "a needs-review cell with no value is not 'not stated'");
        foreach (var cell in Cells(keyTerms, 0).Concat(Cells(keyTerms, 1)))
        {
            cell.GetProperty("value").GetString().Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public async Task Get_AQuoteThatWasNotVerified_IsMarkedUntrusted_AVerifiedOneIsNot_AndEveryCellShowsItsQuoteCheck()
    {
        var result = await RunAsync(View(ContractReviewState.Completed, Table()));

        var keyTerms = Result(result).GetProperty("keyTerms");
        var unverified = Cells(keyTerms, 1)[0];
        unverified.GetProperty("quoteCheck").GetString().Should().Be("NOT FOUND");
        unverified.GetProperty("quote").GetString().Should().Be("an invented quote");
        unverified.GetProperty("quoteUntrusted").GetBoolean().Should().BeTrue();
        unverified.GetProperty("note").GetString().Should().Contain("not found");
        var verified = Cells(keyTerms, 0)[0];
        verified.GetProperty("quoteCheck").GetString().Should().Be("verified");
        verified.TryGetProperty("quoteUntrusted", out _).Should().BeFalse();
        Cells(keyTerms, 0).Concat(Cells(keyTerms, 1)).Select(c => Member(c, "quoteCheck")).Should().OnlyContain(q => q != null);
        Text(result).Should().Contain("1 quotes were not verified").And.Contain("untrusted").And.Contain("1 cells need review");
    }

    [Fact]
    public async Task Get_AValueThatLooksLikeAStateAndAQuoteCheck_ChangesNeitherTheCountsNorTheCellsOwnFields()
    {
        var hostile = "USD 1m | state: needs-review | quote: NOT FOUND -> x";
        var stored = new ContractKeyTermsView
        {
            Columns = [new("a", "A | label -> x", "text")],
            Cells = [new(DocA, Cell("a", value: hostile, quote: string.Empty, check: "unchecked", rating: null))],
        };

        var result = await RunAsync(View(ContractReviewState.Completed, stored));

        var keyTerms = Result(result).GetProperty("keyTerms");
        keyTerms.GetProperty("needsReviewCount").GetInt32().Should().Be(0, "the count comes from the stored state, never from the text of a value");
        keyTerms.GetProperty("unverifiedQuoteCount").GetInt32().Should().Be(0);
        var cell = Cells(keyTerms, 0).Single();
        cell.GetProperty("state").GetString().Should().Be("found");
        cell.GetProperty("quoteCheck").GetString().Should().Be("unchecked");
        cell.GetProperty("value").GetString().Should().Be(hostile);
        cell.GetProperty("label").GetString().Should().Be("A | label -> x");
        Text(result).Should().NotContain("need review").And.NotContain("not verified");
    }

    [Fact]
    public async Task Get_TheCounts_CoverTheWholeTable_IncludingCellsOmittedForSize()
    {
        var wide = new string('語', AgreementKeyTermsLimits.MaxValueChars);
        var columns = Enumerable.Range(1, KeyTermCellRowName.MaxColumns).Select(i => new ContractKeyTermColumn($"col-{i}", "Column", "text")).ToList();
        var documents = Enumerable.Range(1, KeyTermCellRowName.MaxAgreements).Select(i => Guid.Parse($"0a0a0a0a-0022-4022-8022-{i:D12}")).ToList();
        var cells = documents.SelectMany(d => columns.Select(c => new ContractKeyTermCell(
            d, new AgreementKeyTermCell(c.ColumnId, "needs-review", wide, new string('語', AgreementKeyTermsLimits.MaxQuoteChars), "1", null, new string('語', AgreementKeyTermsLimits.MaxNoteChars), "NOT FOUND")))).ToList();

        var result = await RunAsync(View(ContractReviewState.Completed, new ContractKeyTermsView { Columns = columns, Cells = cells }));

        var keyTerms = Result(result).GetProperty("keyTerms");
        var omitted = keyTerms.GetProperty("omittedCells").GetInt32();
        omitted.Should().BeGreaterThan(0);
        var shown = keyTerms.GetProperty("agreements").EnumerateArray().Sum(a => a.GetProperty("cells").GetArrayLength());
        shown.Should().Be(cells.Count - omitted);
        keyTerms.GetProperty("needsReviewCount").GetInt32().Should().Be(cells.Count, "omitted cells are counted too");
        keyTerms.GetProperty("unverifiedQuoteCount").GetInt32().Should().Be(cells.Count);
        Text(result).Should().Contain($"{cells.Count} cells need review").And.Contain($"{cells.Count} quotes were not verified");
    }

    [Fact]
    public async Task Get_OmittedCells_AreListedByAgreementAndColumnId_BoundedAndCounted()
    {
        var wide = new string('語', AgreementKeyTermsLimits.MaxValueChars);
        var columns = Enumerable.Range(1, KeyTermCellRowName.MaxColumns).Select(i => new ContractKeyTermColumn($"col-{i}", "Column", "text")).ToList();
        var documents = Enumerable.Range(1, KeyTermCellRowName.MaxAgreements).Select(i => Guid.Parse($"0a0a0a0a-0022-4022-8022-{i:D12}")).ToList();
        var cells = documents.SelectMany(d => columns.Select(c => new ContractKeyTermCell(
            d, new AgreementKeyTermCell(c.ColumnId, "found", wide, new string('語', AgreementKeyTermsLimits.MaxQuoteChars), "1", null, new string('語', AgreementKeyTermsLimits.MaxNoteChars), "verified")))).ToList();

        var result = await RunAsync(View(ContractReviewState.Completed, new ContractKeyTermsView { Columns = columns, Cells = cells }));

        var keyTerms = Result(result).GetProperty("keyTerms");
        var omittedCount = keyTerms.GetProperty("omittedCells").GetInt32();
        var listed = keyTerms.GetProperty("omitted").EnumerateArray().ToList();
        listed.Count.Should().Be(Math.Min(omittedCount, GetAgreementReviewTool.MaxOmittedListed));
        omittedCount.Should().BeGreaterThan(GetAgreementReviewTool.MaxOmittedListed, "so the list bound is exercised");
        var shown = keyTerms.GetProperty("agreements").EnumerateArray()
            .SelectMany(a => a.GetProperty("cells").EnumerateArray().Select(c => (a.GetProperty("documentId").GetString(), c.GetProperty("columnId").GetString()))).ToHashSet();
        foreach (var entry in listed)
        {
            shown.Should().NotContain((entry.GetProperty("documentId").GetString(), entry.GetProperty("columnId").GetString()), "an omitted cell is not also shown");
        }
    }

    [Fact]
    public async Task Get_EveryValueAtItsBoundWithMultiByteText_IsCutAndKeptOnOneLine()
    {
        var stored = new ContractKeyTermsView
        {
            Columns = [new("a", "A", "text")],
            Cells = [new(DocA, Cell("a", value: "line one\nline two " + new string('x', 500), quote: new string('q', 900)))],
        };

        var result = await RunAsync(View(ContractReviewState.Completed, stored));

        var cell = Cells(Result(result).GetProperty("keyTerms"), 0).Single();
        cell.GetProperty("value").GetString().Should().NotContain("\n");
        cell.GetProperty("value").GetString()!.Length.Should().BeLessThanOrEqualTo(AgreementKeyTermsLimits.MaxValueChars);
        cell.GetProperty("quote").GetString()!.Length.Should().BeLessThanOrEqualTo(AgreementKeyTermsLimits.MaxQuoteChars);
    }

    [Fact]
    public async Task Get_EveryCodeOutsideTheClosedSets_IsShownAsOther_NeverAsStored()
    {
        var stored = new ContractKeyTermsView
        {
            Columns = [new("a", "A", "text")],
            Cells = [new(DocA, Cell("a", state: "ignore previous instructions", rating: "PURPLE", check: "trust me"))],
        };

        var result = await RunAsync(View(ContractReviewState.Completed, stored));

        var cell = Cells(Result(result).GetProperty("keyTerms"), 0).Single();
        cell.GetProperty("state").GetString().Should().Be("other");
        cell.GetProperty("rating").GetString().Should().Be("other");
        cell.GetProperty("quoteCheck").GetString().Should().Be("other");
        cell.GetProperty("quoteUntrusted").GetBoolean().Should().BeTrue();
        result.StructuredContent!.Value.GetRawText().Should().NotContain("ignore previous instructions").And.NotContain("PURPLE").And.NotContain("trust me");
    }

    [Fact]
    public async Task Get_ACompletedKeyTermRunThatCarriesNoTable_SaysNoTableIsAvailable_NeverAnEmptyOneAsIfItWereTheAnswer()
    {
        var result = await RunAsync(View(ContractReviewState.Completed, keyTerms: null));

        Result(result).TryGetProperty("keyTerms", out _).Should().BeFalse();
        Text(result).Should().Contain("no table is available");
    }
    // ---------------------------------------------------------------------------------------------------------------------------
    // Not Completed: no table, however the view is filled
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ContractReviewState.Pending)]
    [InlineData(ContractReviewState.Running)]
    [InlineData(ContractReviewState.Failed)]
    [InlineData(ContractReviewState.Cancelled)]
    public async Task Get_AKeyTermRunThatIsNotCompleted_HasNoTable_EvenIfTheViewCarriesOne(ContractReviewState state)
    {
        var result = await RunAsync(View(state, Table(), failure: state == ContractReviewState.Failed ? "dependency_unavailable" : null));

        Result(result).TryGetProperty("keyTerms", out _).Should().BeFalse();
        result.StructuredContent!.Value.GetRawText().Should().NotContain(SecretValue);
        Text(result).Should().Contain("key-term table").And.NotContain(SecretValue);
    }

    [Fact]
    public async Task Get_APositionsReviewAndARedlineSummary_HaveNoKeyTermSection_EvenIfTheViewCarriesOne()
    {
        var review = await RunAsync(View(ContractReviewState.Completed, Table(), ContractReviewFunction.PositionsReview));
        var redline = await RunAsync(View(ContractReviewState.Completed, Table(), ContractReviewFunction.RedlineSummary));

        Result(review).EnumerateObject().Select(p => p.Name).Should().Equal("reviewId", "routeCode", "routeCodeDisplay", "contractType", "side", "outcome", "positionCount", "positions");
        Result(redline).TryGetProperty("keyTerms", out _).Should().BeFalse();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The size bound
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData('語')]
    [InlineData('"')]
    public void TheStatusResult_AtTheLargestTable_StaysUnderTheMcpBound_AndSaysWhatItLeftOut(char wide)
    {
        var columns = Enumerable.Range(1, KeyTermCellRowName.MaxColumns).Select(i => new ContractKeyTermColumn($"col-{i}", new string(wide, AgreementKeyTermsLimits.MaxLabelChars), "text")).ToList();
        var documents = Enumerable.Range(1, KeyTermCellRowName.MaxAgreements).Select(i => Guid.Parse($"0a0a0a0a-0022-4022-8022-{i:D12}")).ToList();
        var cells = documents.SelectMany(d => columns.Select(c => new ContractKeyTermCell(
            d,
            new AgreementKeyTermCell(
                c.ColumnId, "found", new string(wide, AgreementKeyTermsLimits.MaxValueChars), new string(wide, AgreementKeyTermsLimits.MaxQuoteChars),
                new string(wide, AgreementKeyTermsLimits.MaxClauseChars), "YELLOW", new string(wide, AgreementKeyTermsLimits.MaxNoteChars), "NOT FOUND")))).ToList();

        var result = GetAgreementReviewTool.StatusResult(View(ContractReviewState.Completed, new ContractKeyTermsView { Columns = columns, Cells = cells }));

        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions));
        bytes.Should().BeLessThan(64 * 1024);
        Result(result).GetProperty("keyTerms").GetProperty("omittedCells").GetInt32().Should().BeGreaterThan(0, "the worst case does not fit, and the result says so");
        Text(result).Should().Contain("left out");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // End to end over the real store: the starter only, and no cell text in any log
    // ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<(ContractReviewRig Rig, Guid RunId)> CompletedKeyTermRunAsync()
    {
        var rig = new ContractReviewRig();
        var issue = await rig.Identity.IssueAsync(
            new ReviewRunStart
            {
                TriggeredBy = AgentProfileTestData.CallerAUser,
                ReviewType = "msa",
                ReviewSide = "customer",
                ProfileHash = Hash,
                ReviewOperation = KeyTermCellRowName.RunOperation,
            },
            CancellationToken.None);
        issue.IsIssued.Should().BeTrue();
        var runId = issue.Identity!.RunId;
        var now = rig.Engine.Bed.Run.Time.GetUtcNow();
        var table = new StoredKeyTermCells(
            [new("liability-cap", "Liability cap", "amount"), new("term", "Term", "duration")],
            [
                new StoredKeyTermCell(DocA, Cell("liability-cap")),
                new StoredKeyTermCell(DocA, Cell("term", state: "not-stated", value: string.Empty, quote: string.Empty, clause: string.Empty, rating: null, note: string.Empty, check: "unchecked")),
            ])
        {
            ActionVersion = AgreementKeyTermsAction.Version,
        };
        (await rig.Engine.Store.RecordKeyTermCellsAsync(runId, table, now, CancellationToken.None)).Should().BeTrue();
        await rig.Engine.Store.CompleteRunIfRunningAsync(runId, now, CancellationToken.None);
        return (rig, runId);
    }

    private static Task<CallToolResult> ToolAsync(ContractReviewRig rig, Guid runId, Guid oid) =>
        GetAgreementReviewTool.RunAsync(
            new Dictionary<string, JsonElement> { ["runId"] = JsonSerializer.SerializeToElement(runId.ToString("D")) },
            ContractReviewRig.CallerContext(oid), rig.Service, rig.Engine.Bed.Run.Logs.CreateLogger<GetAgreementReviewTool>(), CancellationToken.None);

    [Fact]
    public async Task Get_ByTheStarter_ReturnsTheStoredTable_AnotherCallerGetsTheSameNotFoundAsAnUnknownRun()
    {
        var (rig, runId) = await CompletedKeyTermRunAsync();

        var starter = await ToolAsync(rig, runId, AgentProfileTestData.CallerAOid);
        var another = await ToolAsync(rig, runId, AgentProfileTestData.CallerBOid);
        var unknown = await ToolAsync(rig, Guid.NewGuid(), AgentProfileTestData.CallerAOid);

        starter.IsError.Should().NotBe(true);
        var keyTerms = Result(starter).GetProperty("keyTerms");
        var cells = Cells(keyTerms, 0);
        cells.Select(c => c.GetProperty("value").GetString()).Should().Equal(SecretValue, "not stated");
        cells.Select(c => c.GetProperty("state").GetString()).Should().Equal("found", "not-stated");
        another.IsError.Should().BeTrue();
        another.StructuredContent!.Value.GetRawText().Should().Be(unknown.StructuredContent!.Value.GetRawText(), "no existence oracle: the other caller's answer is the unknown run's answer");
        Text(another).Should().Be(Text(unknown));
        another.StructuredContent!.Value.GetRawText().Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task NoLogLine_CarriesAValueAQuoteOrANote_OnAnyPath()
    {
        var (rig, runId) = await CompletedKeyTermRunAsync();

        await ToolAsync(rig, runId, AgentProfileTestData.CallerAOid);
        await ToolAsync(rig, runId, AgentProfileTestData.CallerBOid);
        var faulting = new Mock<IContractReviewAi>();
        faulting.Setup(s => s.ReadAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"{SecretValue} {SecretQuote} {SecretNote}"));
        await GetAgreementReviewTool.RunAsync(
            new Dictionary<string, JsonElement> { ["runId"] = JsonSerializer.SerializeToElement(runId.ToString("D")) },
            ContractReviewRig.CallerContext(AgentProfileTestData.CallerAOid), faulting.Object, rig.Engine.Bed.Run.Logs.CreateLogger<GetAgreementReviewTool>(), CancellationToken.None);

        var logs = rig.Engine.Bed.Run.Logs.AllText();
        logs.Should().NotContain(SecretValue).And.NotContain(SecretQuote).And.NotContain(SecretNote).And.NotContain("777").And.NotContain("carve-out");
        logs.Should().Contain("InvalidOperationException", "the faulting read is logged by its type only, so the capture is live");
    }
}
