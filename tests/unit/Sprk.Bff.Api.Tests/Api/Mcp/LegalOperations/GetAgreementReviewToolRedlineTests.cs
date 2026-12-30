using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Moq;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Xunit;
using Xunit.Abstractions;

namespace Sprk.Bff.Api.Tests.Api.Mcp.LegalOperations;

/// <summary>
/// <c>spaarke_get_agreement_review</c>, the redline section (specialist-legal-agents-contracts-r2 task 021; FR-18, NFR-01, ADR-015): the status read answers a redline
/// summary with a bounded, additive <c>redline</c> section ONLY once the run is Completed (the service hands the section only to the run's own starter), and leaves a
/// positions review's body exactly as it was. The result stays under the MCP bound (64 KiB) at the facade's own ceilings. Doubled service: the owner check and the
/// Completed-only read are tested against the real store in <c>RedlineRunStoreTests</c> and <c>ContractRedlineSummaryTests</c>.
/// </summary>
public sealed class GetAgreementReviewToolRedlineTests
{
    private static readonly Guid RunId = Guid.Parse("0a0a0a0a-0021-4021-8021-0000000000a1");
    private const string ReviewId = "spk-rv-0a0a0a0a0021402180210000000000a1";
    private const string Route = "SPK-C-R4DL";
    private const string RouteDisplay = "⟨SPK·C·R4DL⟩";

    private readonly ITestOutputHelper _output;

    public GetAgreementReviewToolRedlineTests(ITestOutputHelper output) => _output = output;

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = AgentProfileTestData.TenantPrincipal(AgentProfileTestData.CallerAOid),
        TraceIdentifier = "trace-021-get",
    };

    private static ContractRedlineView Redline() => new()
    {
        Items =
        [
            new ContractRedlineItem("c1", "3", "msa.termination", AgreementRedlineRatings.Deviates, "Moves the termination right to the supplier."),
            new ContractRedlineItem("c3", "8", null, AgreementRedlineRatings.NoPosition, "Changes the notice period to six months."),
            new ContractRedlineItem("c4", null, "msa.liability", AgreementRedlineRatings.Meets, "Narrows the carve-out."),
        ],
        FormatOnlyCount = 1,
        FormatOnly = [new ContractRedlineFormatOnlyChange("c2", "7")],
    };

    private static ContractReviewView RedlineView(ContractReviewState state, ContractRedlineView? redline, string? failure = null, ContractReviewFunction function = ContractReviewFunction.RedlineSummary) => new()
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
        Redline = redline,
    };

    private static Task<CallToolResult> RunAsync(ContractReviewView? view)
    {
        var service = new Mock<IContractReviewAi>();
        service.Setup(s => s.ReadAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(view);
        return GetAgreementReviewTool.RunAsync(
            new Dictionary<string, JsonElement> { ["runId"] = JsonSerializer.SerializeToElement(RunId.ToString("D")) }, Caller(), service.Object, NullLogger.Instance, CancellationToken.None);
    }

    private static JsonElement Body(CallToolResult result) => result.StructuredContent!.Value;

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    // ---------------------------------------------------------------------------------------------------------------------------
    // Completed: the section
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_ACompletedRedline_ReturnsOneLinePerChange_WithClauseTopicAndRating_AndTheFormatOnlyChangesApart()
    {
        var result = await RunAsync(RedlineView(ContractReviewState.Completed, Redline()));

        result.IsError.Should().NotBe(true);
        Body(result).GetProperty("status").GetString().Should().Be("completed");
        var review = Body(result).GetProperty("result");
        review.GetProperty("function").GetString().Should().Be("redline-summary");
        review.GetProperty("outcome").GetString().Should().Be("completed");
        review.GetProperty("positionCount").GetInt32().Should().Be(0, "a redline summary has no position outcomes");
        review.GetProperty("positions").GetArrayLength().Should().Be(0);
        var redline = review.GetProperty("redline");
        redline.GetProperty("changeCount").GetInt32().Should().Be(3);
        redline.GetProperty("formatOnlyCount").GetInt32().Should().Be(1);
        redline.GetProperty("warnings").GetArrayLength().Should().Be(0, "the reader raised none, and an empty list says so");
        var changes = redline.GetProperty("changes").EnumerateArray().ToList();
        changes.Select(c => c.GetProperty("changeId").GetString()).Should().Equal("c1", "c3", "c4");
        changes.Select(c => c.TryGetProperty("clause", out var v) ? v.GetString() : null).Should().Equal("3", "8", null);
        changes.Select(c => c.TryGetProperty("topic", out var v) ? v.GetString() : null).Should().Equal("msa.termination", null, "msa.liability");
        changes.Select(c => c.GetProperty("rating").GetString()).Should().Equal("deviates", "no_position", "meets");
        changes.Select(c => c.GetProperty("summary").GetString()).Should().OnlyContain(s => !string.IsNullOrWhiteSpace(s));
        redline.GetProperty("formatOnly").EnumerateArray().Select(f => f.GetProperty("changeId").GetString()).Should().Equal("c2");
        redline.GetProperty("formatOnly")[0].GetProperty("clause").GetString().Should().Be("7");
        Text(result).Should().Contain("redline summary").And.Contain(RouteDisplay).And.Contain("3 changes").And.Contain("1 meets").And.Contain("1 deviates").And.Contain("1 no_position")
            .And.Contain("1 formatting-only").And.NotContain("\n");
    }

    [Fact]
    public async Task Get_ACompletedRedlineWithNoSubstantiveChange_SaysSo_AndStillListsTheFormatOnlyOnes()
    {
        var result = await RunAsync(RedlineView(ContractReviewState.Completed, new ContractRedlineView { FormatOnlyCount = 2, FormatOnly = [new("c1", "1"), new("c2", null)] }));

        var redline = Body(result).GetProperty("result").GetProperty("redline");
        redline.GetProperty("changeCount").GetInt32().Should().Be(0);
        redline.GetProperty("changes").GetArrayLength().Should().Be(0);
        redline.GetProperty("formatOnly").GetArrayLength().Should().Be(2);
        Text(result).Should().Contain("no substantive changes").And.Contain("2 formatting-only");
    }

    [Fact]
    public async Task Get_ACompletedRedlineThatCarriesNoSection_SaysNoSummaryIsAvailable_NeverAnEmptyOneAsIfItWereTheAnswer()
    {
        var result = await RunAsync(RedlineView(ContractReviewState.Completed, redline: null));

        Body(result).GetProperty("result").TryGetProperty("redline", out _).Should().BeFalse();
        Text(result).Should().Contain("no summary is available");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Not Completed: no section, however the view is filled
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ContractReviewState.Pending)]
    [InlineData(ContractReviewState.Running)]
    [InlineData(ContractReviewState.Failed)]
    [InlineData(ContractReviewState.Cancelled)]
    public async Task Get_ARedlineThatIsNotCompleted_HasNoRedlineSection_EvenIfTheViewCarriesOne(ContractReviewState state)
    {
        var result = await RunAsync(RedlineView(state, Redline(), failure: state == ContractReviewState.Failed ? "dependency_unavailable" : null));

        var review = Body(result).GetProperty("result");
        review.TryGetProperty("redline", out _).Should().BeFalse("a summary is read only once the run completed");
        review.GetProperty("positions").GetArrayLength().Should().Be(0);
        Body(result).GetRawText().Should().NotContain("termination", "no summary line of an unfinished run is shown");
    }

    [Fact]
    public async Task Get_ARunningRedline_SaysRedlineSummary_NotAgreementReview()
    {
        var result = await RunAsync(RedlineView(ContractReviewState.Running, null));

        Text(result).Should().Contain("redline summary").And.NotContain("agreement review").And.Contain("again shortly");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // A positions review is unchanged
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_APositionsReview_HasTheSameMembersAsBefore_NoFunctionAndNoRedline_EvenIfTheViewCarriesASection()
    {
        var view = new ContractReviewView
        {
            RunId = RunId,
            ReviewId = ReviewId,
            RouteCode = Route,
            RouteCodeDisplay = RouteDisplay,
            ContractType = "msa",
            Side = "customer",
            State = ContractReviewState.Completed,
            Function = ContractReviewFunction.PositionsReview,
            Outcomes = [new ContractReviewPositionOutcome("msa.term", "meets")],
            Redline = Redline(),
        };

        var result = await RunAsync(view);

        var members = Body(result).GetProperty("result").EnumerateObject().Select(p => p.Name).ToList();
        members.Should().Equal("reviewId", "routeCode", "routeCodeDisplay", "contractType", "side", "outcome", "positionCount", "positions");
        Text(result).Should().Contain("agreement review").And.Contain("1 position").And.NotContain("redline");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The reader's warning codes (adversarial review F2)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_ACompletedRedlineWithWarnings_ListsTheirCodes_AndSaysTheMarkupMayNotBeAllInTheChanges()
    {
        var stored = Redline() with { Warnings = [AgreementRedlineWarnings.UnpairedMove, AgreementRedlineWarnings.HiddenText] };

        var result = await RunAsync(RedlineView(ContractReviewState.Completed, stored));

        var warnings = Body(result).GetProperty("result").GetProperty("redline").GetProperty("warnings");
        warnings.EnumerateArray().Select(w => w.GetString()).Should().Equal("unpaired-move", "hidden-text");
        Text(result).Should().Contain("The reader warned of: unpaired-move, hidden-text").And.Contain("3 changes").And.NotContain("\n");
    }

    [Fact]
    public async Task Get_ACompletedRedlineWithNoWarnings_ShowsAnEmptyList_AndNoWarningSentence()
    {
        var result = await RunAsync(RedlineView(ContractReviewState.Completed, Redline()));

        Body(result).GetProperty("result").GetProperty("redline").GetProperty("warnings").GetArrayLength().Should().Be(0);
        Text(result).Should().NotContain("warned");
    }

    [Fact]
    public async Task Get_AWarningCodeOutsideTheClosedSet_IsShownAsOther_NeverAsStored()
    {
        var stored = Redline() with { Warnings = ["the reader said: clause 4 is confidential", AgreementRedlineWarnings.HiddenText, "another"] };

        var result = await RunAsync(RedlineView(ContractReviewState.Completed, stored));

        Body(result).GetProperty("result").GetProperty("redline").GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().Equal("hidden-text", "other");
        Body(result).GetRawText().Should().NotContain("confidential");
        Text(result).Should().NotContain("confidential");
    }

    [Fact]
    public async Task Get_AWarningsListIsOnlyOnACompletedRedline_NeverOnAnotherState()
    {
        var stored = Redline() with { Warnings = [AgreementRedlineWarnings.HiddenText] };

        var result = await RunAsync(RedlineView(ContractReviewState.Running, stored));

        Body(result).GetProperty("result").TryGetProperty("redline", out _).Should().BeFalse();
        Body(result).GetRawText().Should().NotContain("hidden-text");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // A redline refused for too many changes says so, and does not say to start it again (adversarial review K1)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_ARedlineRefusedForTooManyChanges_SaysItHasMoreThanTheCap_NeverStartItAgain_AndShowsItsClosedCode()
    {
        var result = await RunAsync(RedlineView(ContractReviewState.Failed, redline: null, failure: AgreementRedlineLimits.TooManyChangesFailureCode));

        var review = Body(result).GetProperty("result");
        review.GetProperty("outcome").GetString().Should().Be("failed");
        review.GetProperty("failureCode").GetString().Should().Be("contract.redline_too_many_changes");
        var text = Text(result);
        text.Should().Contain($"more than {AgreementRedlineLimits.MaxSubstantiveChanges} substantive changes")
            .And.Contain($"summarises at most {AgreementRedlineLimits.MaxSubstantiveChanges}")
            .And.Contain("redline summary")
            .And.Contain(RouteDisplay);
        text.Should().NotContainEquivalentOf("start it again").And.NotContainEquivalentOf("again");
    }

    [Fact]
    public async Task Get_ARedlineThatFailedForAnyOtherReason_StillSaysToStartItAgain_MustNotFire()
    {
        var result = await RunAsync(RedlineView(ContractReviewState.Failed, redline: null, failure: "dependency_unavailable"));

        Text(result).Should().Contain("start it again").And.Contain("dependency_unavailable").And.NotContain("more than");
    }

    [Fact]
    public async Task Get_APositionsReviewWithThatCode_DoesNotGetTheRedlineSentence_MustNotFire()
    {
        var result = await RunAsync(RedlineView(ContractReviewState.Failed, redline: null, failure: AgreementRedlineLimits.TooManyChangesFailureCode, function: ContractReviewFunction.PositionsReview));

        Text(result).Should().Contain("agreement review").And.NotContain("substantive changes");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Bounds: values outside the closed set are shown as other; long values are cut again here
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_ARatingOutsideTheClosedSet_IsShownAsOther_NeverAsTheModelWroteIt()
    {
        var stored = new ContractRedlineView { Items = [new ContractRedlineItem("c1", "1", null, "this is great news for us", "A line.")] };

        var result = await RunAsync(RedlineView(ContractReviewState.Completed, stored));

        Body(result).GetProperty("result").GetProperty("redline").GetProperty("changes")[0].GetProperty("rating").GetString().Should().Be("other");
        Text(result).Should().Contain("1 other").And.NotContain("great news");
    }

    [Fact]
    public async Task Get_AValueLongerThanItsBound_IsCutAgain_AndEveryMemberStaysWithinTheLimits()
    {
        var stored = new ContractRedlineView
        {
            Items = [new ContractRedlineItem(new string('c', 40), new string('9', 80), new string('t', 500), AgreementRedlineRatings.Meets, new string('s', 2_000))],
            FormatOnlyCount = 200,
            FormatOnly = Enumerable.Range(1, 120).Select(i => new ContractRedlineFormatOnlyChange("c" + i, new string('9', 80))).ToList(),
        };

        var result = await RunAsync(RedlineView(ContractReviewState.Completed, stored));

        var redline = Body(result).GetProperty("result").GetProperty("redline");
        var change = redline.GetProperty("changes")[0];
        change.GetProperty("changeId").GetString()!.Length.Should().BeLessThanOrEqualTo(AgreementRedlineLimits.MaxChangeIdChars);
        change.GetProperty("clause").GetString()!.Length.Should().BeLessThanOrEqualTo(AgreementRedlineLimits.MaxClauseChars);
        change.GetProperty("topic").GetString()!.Length.Should().BeLessThanOrEqualTo(AgreementRedlineLimits.MaxTopicChars);
        change.GetProperty("summary").GetString()!.Length.Should().BeLessThanOrEqualTo(AgreementRedlineLimits.MaxSummaryChars);
        redline.GetProperty("formatOnly").GetArrayLength().Should().Be(AgreementRedlineLimits.MaxFormatOnlyListed);
        redline.GetProperty("formatOnlyCount").GetInt32().Should().Be(200, "the count is the whole, the list is the first of them");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The MCP result bound (NFR-02): 64 KiB, at the facade's own ceilings, with the widest text (3 bytes a character)
    // ---------------------------------------------------------------------------------------------------------------------------

    private const int McpResultBound = 64 * 1024;

    /// <summary>What the default encoder writes for a non-ASCII character or a quote: the worst a character costs on the wire.</summary>
    private const int SixBytes = 6;

    /// <summary>
    /// Every member at its longest: the most changes, each with a 24-character clause, a 100-character topic and a summary at its wire-byte bound (the facade refuses a longer one),
    /// and the longest format-only list. <paramref name="wide"/> is the character that costs the most on the wire; the topic is ASCII (a position topic id is, and the store holds no other).
    /// </summary>
    private static ContractRedlineView WorstCase(char wide) => new()
    {
        Items = Enumerable.Range(1, AgreementRedlineLimits.MaxSubstantiveChanges)
            .Select(i => new ContractRedlineItem(
                "c" + (1_000_000 + i), new string(wide, AgreementRedlineLimits.MaxClauseChars), "lic." + new string('t', AgreementRedlineLimits.MaxTopicChars - 4),
                AgreementRedlineRatings.NoPosition, new string(wide, AgreementRedlineLimits.MaxSummaryJsonBytes / SixBytes)))
            .ToList(),
        FormatOnlyCount = 5_000,
        FormatOnly = Enumerable.Range(1, AgreementRedlineLimits.MaxFormatOnlyListed)
            .Select(i => new ContractRedlineFormatOnlyChange("c" + (2_000_000 + i), new string(wide, AgreementRedlineLimits.MaxClauseChars)))
            .ToList(),
        Warnings = AgreementRedlineWarnings.All,
    };

    [Theory]
    [InlineData('語')]
    [InlineData('é')]
    [InlineData('"')]
    public void TheStatusResult_AtTheCeilings_StaysUnderTheMcpBound_WhateverTheTextIs(char wide)
    {
        var result = GetAgreementReviewTool.StatusResult(RedlineView(ContractReviewState.Completed, WorstCase(wide)));

        result.IsError.Should().NotBe(true);
        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions));
        _output.WriteLine($"completed redline at the ceilings ({AgreementRedlineLimits.MaxSubstantiveChanges} changes, {AgreementRedlineLimits.MaxFormatOnlyListed} format-only; '{wide}'): {bytes} bytes of {McpResultBound}");
        bytes.Should().BeLessThan(McpResultBound);
    }

    [Fact]
    public void TheStatusResult_OneChangeOverTheCeiling_WouldReachTheBound_SoTheCeilingIsWhatKeepsItUnder_MustFire()
    {
        // The cap is what bounds the result: the same shape with many more changes is over the bound (so the size test above is not vacuous).
        var many = WorstCase('語');
        var tooMany = new ContractRedlineView
        {
            Items = Enumerable.Range(1, AgreementRedlineLimits.MaxSubstantiveChanges * 2).Select(i => many.Items[(i - 1) % many.Items.Count]).ToList(),
            FormatOnlyCount = many.FormatOnlyCount,
            FormatOnly = many.FormatOnly,
        };

        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(GetAgreementReviewTool.StatusResult(RedlineView(ContractReviewState.Completed, tooMany)), McpJsonUtilities.DefaultOptions));

        _output.WriteLine($"double the cap: {bytes} bytes");
        bytes.Should().BeGreaterThanOrEqualTo(McpResultBound, "the cap, not luck, is what keeps a summary inside the MCP bound");
    }

    [Fact]
    public void TheSummaryWireBound_IsWhatKeepsTheCeilingUnderTheMcpBound_AndTheStatusToolBoundsAgain()
    {
        // The one free-text member is the summary: 140 characters of text that costs six bytes a character would be 840 bytes, 80 times over the bound.
        AgreementRedlineLimits.JsonBytesOf(new string('語', AgreementRedlineLimits.MaxSummaryChars)).Should().Be(6 * AgreementRedlineLimits.MaxSummaryChars);
        (AgreementRedlineLimits.MaxSubstantiveChanges * AgreementRedlineLimits.MaxSummaryChars * SixBytes).Should().BeGreaterThan(McpResultBound, "so the character bound alone cannot hold the result");
        var stored = new ContractRedlineView { Items = [new ContractRedlineItem("c1", "1", null, AgreementRedlineRatings.NoPosition, new string('語', AgreementRedlineLimits.MaxSummaryChars))] };

        var result = GetAgreementReviewTool.StatusResult(RedlineView(ContractReviewState.Completed, stored));

        var summary = Body(result).GetProperty("result").GetProperty("redline").GetProperty("changes")[0].GetProperty("summary").GetString()!;
        AgreementRedlineLimits.JsonBytesOf(summary).Should().BeLessThanOrEqualTo(AgreementRedlineLimits.MaxSummaryJsonBytes);
        summary.Should().EndWith("\u2026").And.StartWith("語");
    }

    [Theory]
    [InlineData("plain ascii text", 16)]
    [InlineData("it's", 9)]
    [InlineData("é", 6)]
    [InlineData("語", 6)]
    [InlineData("a\"b", 8)]
    [InlineData("\U0001F600", 12)]
    public void JsonBytesOf_CountsWhatTheDefaultEncoderWrites(string value, int bytes) =>
        AgreementRedlineLimits.JsonBytesOf(value).Should().Be(bytes);

    [Fact]
    public void CutToJsonBytes_KeepsAFittingValue_AndCutsAnOverlongOneWithAnEllipsis_NeverInsideASurrogatePair()
    {
        AgreementRedlineLimits.CutToJsonBytes("fits", 140, 240).Should().Be("fits");
        var cutByChars = AgreementRedlineLimits.CutToJsonBytes(new string('x', 500), 140, 240);
        cutByChars.Length.Should().Be(140);
        cutByChars.Should().EndWith("\u2026");
        var cutByBytes = AgreementRedlineLimits.CutToJsonBytes(string.Concat(Enumerable.Repeat("\U0001F600", 100)), 140, 240);
        AgreementRedlineLimits.JsonBytesOf(cutByBytes).Should().BeLessThanOrEqualTo(240);
        cutByBytes.Should().EndWith("\u2026");
        cutByBytes[..^1].Should().NotBeEmpty();
        char.IsHighSurrogate(cutByBytes[^2]).Should().BeFalse("a cut never leaves half of a pair");
    }

    [Fact]
    public void TheDescription_StaysWithinTheLimit_AndNamesBothFunctions()
    {
        GetAgreementReviewTool.Description.Length.Should().BeLessThanOrEqualTo(1024);
        GetAgreementReviewTool.Description.Should().Contain("spaarke_summarize_redline").And.Contain("Use for").And.Contain("Not for");
    }

    [Fact]
    public void TheStartResult_AtItsLongestLink_StaysUnderTheMcpBound()
    {
        var entry = new SummarizeRedlineTool.RetryEntry(
            RunId, ReviewId, Route, RouteDisplay, "licensing", "licensee", "https://spaarke-test.crm.dynamics.com/" + new string('a', 1_960), "fingerprint");

        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(SummarizeRedlineTool.ResultOf(entry, replayed: true), McpJsonUtilities.DefaultOptions));

        bytes.Should().BeLessThan(McpResultBound);
    }
}
