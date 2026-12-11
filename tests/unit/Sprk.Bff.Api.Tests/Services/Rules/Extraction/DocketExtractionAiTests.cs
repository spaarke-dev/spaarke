using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Extraction.DocketExtractionTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Extraction;

/// <summary>
/// Task 506: <see cref="DocketExtractionAi"/> over a fake model (the Linear AI Consumer primitives mocked). The model's output is
/// verified against the source, and every failure is a result, never an exception.
/// </summary>
public class DocketExtractionAiTests
{
    private readonly Mock<IActionResolver> _resolver = new(MockBehavior.Strict);
    private readonly Mock<IActionRunner> _runner = new(MockBehavior.Strict);
    private BoundInputs? _sentInputs;
    private LinearRunContext? _sentContext;

    private static AnalysisAction Action(AiModelTier? tier = AiModelTier.Fast) => new()
    {
        Id = Guid.Parse("0d8a6f4e-1b2c-4d3e-9f80-112233445566"),
        Name = "Docket Extract",
        SystemPrompt = "{}",
        OutputSchemaJson = "{}",
        ModelTier = tier,
    };

    private DocketExtractionAi Sut(DocketExtractionOptions? options = null) =>
        new(_resolver.Object, _runner.Object, Options.Create(options ?? new DocketExtractionOptions { Enabled = true }), NullLogger<DocketExtractionAi>.Instance);

    private void ModelReturns(JsonElement output, AiModelTier? tier = AiModelTier.Fast)
    {
        _resolver.Setup(r => r.ResolveAsync(DocketExtractionAi.ConsumerType, It.IsAny<CancellationToken>())).ReturnsAsync(Action(tier));
        _runner.Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .Callback<AnalysisAction, BoundInputs, LinearRunContext, CancellationToken>((_, inputs, context, _) => { _sentInputs = inputs; _sentContext = context; })
            .ReturnsAsync(output);
    }

    [Fact]
    public async Task AGroundedOutput_IsReturnedComplete_ThroughTheDocketExtractBinding()
    {
        ModelReturns(GoodOutput());

        var result = await Sut().ExtractAsync(Request());

        result.Outcome.Should().Be(DocketExtractionOutcome.Complete);
        result.Fields.Select(f => (f.Name, f.Values[0])).Should().Equal(
            (DocketExtractionFields.BaseDate, "2026-01-19"),
            (DocketExtractionFields.AssetNumber, "17755427"),
            ("responsePeriod", "P3M"),
            ("statutoryMax", "P6M"));
        result.FailureCode.Should().BeNull();

        _sentContext!.ConsumerType.Should().Be("docket-extract");
        _sentContext.TenantId.Should().Be("tenant-1");
        _sentInputs!.Operand.Channel.Should().Be(OperandChannel.Input);
        _sentInputs.Operand.Input!.Value.GetProperty("actionType").GetProperty("code").GetString().Should().Be(Code);
    }

    [Fact]
    public async Task OnTheFakeModel_AFieldWhoseSpanIsAbsentFromTheSource_IsDropped_AndDoesNotAppearInTheResult()
    {
        ModelReturns(ParseJson("""
            {
              "baseDateKind": "mailDate", "baseDateValue": "2026-01-21", "baseDateQuote": "Sent: 21 January 2026 19:14",
              "assetNumberKind": "applicationNumber", "assetNumberNormalised": "17755427", "assetNumberQuote": "Application No.: 17/755,427",
              "facts": [ { "name": "responsePeriod", "values": ["P3M"], "quote": "within three (3) months of January 19, 2026" } ]
            }
            """));

        var result = await Sut().ExtractAsync(Request());

        result.Find(DocketExtractionFields.BaseDate).Should().BeNull("its quote is not in the source");
        result.Fields.Should().NotContain(f => f.Values.Contains("2026-01-21"));
        result.Rejected.Should().Equal(new DocketFieldRejection(DocketExtractionFields.BaseDate, DocketRejectionReason.QuoteNotInSource));
        result.Missing.Should().Equal(DocketExtractionFields.BaseDate);
        result.Outcome.Should().Be(DocketExtractionOutcome.Incomplete);
    }

    [Fact]
    public async Task ADuplicateFactWithAnotherValue_IsReportedOnce_AndNeitherValueIsReturned()
    {
        ModelReturns(GoodOutput(""", { "name": "statutoryMax", "values": ["P9M"], "quote": "no later than six (6) months" }"""));

        var result = await Sut().ExtractAsync(Request());

        result.Find("statutoryMax").Should().BeNull("two different values for one fact: neither is trusted");
        result.Rejected.Should().Equal(new DocketFieldRejection("statutoryMax", DocketRejectionReason.DuplicateField));
        result.Outcome.Should().Be(DocketExtractionOutcome.Complete, "statutoryMax is optional");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task NoSourceText_ReturnsNoSourceText_WithoutCallingTheModel(string text)
    {
        var result = await Sut().ExtractAsync(Request(parts: [new DocketSourcePart("document", text)]));

        result.Outcome.Should().Be(DocketExtractionOutcome.NoSourceText);
        result.Fields.Should().BeEmpty();
        _resolver.VerifyNoOtherCalls();
        _runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ASourceOverTheCap_IsUnavailable_WithoutCallingTheModel()
    {
        var result = await Sut(new DocketExtractionOptions { Enabled = true, MaxSourceCharacters = 1_000 })
            .ExtractAsync(Request(parts: [new DocketSourcePart("document", new string('a', 1_001))]));

        result.Outcome.Should().Be(DocketExtractionOutcome.Unavailable);
        result.FailureCode.Should().Be(DocketExtractionAi.FailureCodes.SourceTooLarge);
        _resolver.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnUnroutedAction_IsUnavailable_NotAThrow()
    {
        _resolver.Setup(r => r.ResolveAsync(DocketExtractionAi.ConsumerType, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no binding"));

        var result = await Sut().ExtractAsync(Request());

        result.Outcome.Should().Be(DocketExtractionOutcome.Unavailable);
        result.FailureCode.Should().Be(DocketExtractionAi.FailureCodes.ActionUnavailable);
        _runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheCompoundAiKillSwitch_IsUnavailableAiDisabled()
    {
        _resolver.Setup(r => r.ResolveAsync(DocketExtractionAi.ConsumerType, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FeatureDisabledException("ai.linear-consumers.disabled", "off"));

        var result = await Sut().ExtractAsync(Request());

        result.FailureCode.Should().Be(DocketExtractionAi.FailureCodes.AiDisabled);
    }

    [Theory]
    [InlineData(AiModelTier.Standard)]
    [InlineData(AiModelTier.Reasoning)]
    [InlineData(null)]
    public async Task AnActionOffThePinnedTier_DoesNotRun(AiModelTier? tier)
    {
        ModelReturns(GoodOutput(), tier);

        var result = await Sut().ExtractAsync(Request());

        result.Outcome.Should().Be(DocketExtractionOutcome.Unavailable);
        result.FailureCode.Should().Be(DocketExtractionAi.FailureCodes.ModelTierMismatch);
        _runner.Verify(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AFailedCompletion_IsUnavailable_NotAThrow()
    {
        _resolver.Setup(r => r.ResolveAsync(DocketExtractionAi.ConsumerType, It.IsAny<CancellationToken>())).ReturnsAsync(Action());
        _runner.Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("429"));

        var result = await Sut().ExtractAsync(Request());

        result.FailureCode.Should().Be(DocketExtractionAi.FailureCodes.CompletionFailed);
        result.Fields.Should().BeEmpty();
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("""{ "facts": {} }""")]
    public async Task AMalformedOutput_IsUnavailable(string output)
    {
        ModelReturns(ParseJson(output));

        var result = await Sut().ExtractAsync(Request());

        result.FailureCode.Should().Be(DocketExtractionAi.FailureCodes.MalformedOutput);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _resolver.Setup(r => r.ResolveAsync(DocketExtractionAi.ConsumerType, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var act = () => Sut().ExtractAsync(Request(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ANullRequest_IsAProgrammingError()
    {
        var act = () => Sut().ExtractAsync(null!);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public void BuildInput_FollowsTheActionsInputContract()
    {
        var request = Request(actionType: ActionType(
            new DocketFactDeclaration("responsePeriod", DocketFactType.Period, true),
            new DocketFactDeclaration("entitySize", DocketFactType.Code, false, ["SMALL", "LARGE"])));

        var input = DocketExtractionAi.BuildInput(request);

        input.GetProperty("channel").GetString().Should().Be("email");
        var actionType = input.GetProperty("actionType");
        actionType.GetProperty("code").GetString().Should().Be(Code);
        actionType.GetProperty("kind").GetString().Should().Be("office");
        var facts = actionType.GetProperty("facts");
        facts[0].GetRawText().Should().Be("""{"name":"responsePeriod","type":"period","required":true}""");
        facts[1].GetRawText().Should().Be("""{"name":"entitySize","type":"code","required":false,"vocabulary":["SMALL","LARGE"]}""");
        input.GetProperty("numberKinds")[0].GetString().Should().Be("applicationNumber");
        input.GetProperty("meta").GetProperty("sentAt").GetString().Should().Be("2026-01-21T19:14:00Z");
        input.GetProperty("parts").EnumerateArray().Select(p => p.GetProperty("part").GetString()).Should().Equal("email.subject", "email.body");
        input.GetProperty("parts")[1].GetProperty("text").GetString().Should().Be(Body);
    }

    [Fact]
    public void BuildInput_OmitsTheOptionalHints_WhenAbsent()
    {
        var request = Request() with { NumberKinds = null, SentAt = null, SourceKind = DocketSourceKind.Document };

        var input = DocketExtractionAi.BuildInput(request);

        input.GetProperty("channel").GetString().Should().Be("document");
        input.TryGetProperty("numberKinds", out _).Should().BeFalse();
        input.TryGetProperty("meta", out _).Should().BeFalse();
    }

    [Fact]
    public void ParseProposal_ReadsEmptyValuesAsNotReturned()
    {
        var proposal = DocketExtractionAi.ParseProposal(ParseJson("""
            { "baseDateKind": "NONE", "baseDateValue": "", "baseDateQuote": "", "assetNumberKind": "NONE", "assetNumberNormalised": "  ",
              "assetNumberQuote": "", "facts": [ { "name": "x", "values": [], "quote": "" }, { "name": "", "values": ["v"], "quote": "q" }, 7 ] }
            """))!;

        proposal.BaseDate.Should().BeNull();
        proposal.AssetNumber.Should().BeNull();
        proposal.Facts.Should().ContainSingle().Which.Values.Should().BeEmpty();
    }
}
