using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;
using Sprk.Bff.Api.Tests.Services.Rules.Extraction;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Extraction.DocketExtractionTestSupport;
using static Sprk.Bff.Api.Tests.Services.Rules.Interpreter.InterpreterTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interpreter;

/// <summary>Task 508 (FR-33, NFR-09): the interpreter facade over a fake model, its band, its switch, its input and its logs.</summary>
public class DocketSignalInterpreterTests
{
    private readonly Mock<IActionResolver> _resolver = new();
    private readonly Mock<IActionRunner> _runner = new();
    private readonly CapturingLoggerProvider _sink = new();
    private BoundInputs? _sent;

    private DocketSignalInterpreter Sut(DocketInterpreterOptions? options = null)
    {
        var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(_sink));
        return new(_resolver.Object, _runner.Object, Microsoft.Extensions.Options.Options.Create(options ?? Options()), factory.CreateLogger<DocketSignalInterpreter>());
    }

    private void ModelReturns(JsonElement output, AiModelTier tier = AiModelTier.Fast, double? probability = null, string? model = Model, AnalysisAction? action = null)
    {
        _resolver.Setup(r => r.ResolveAsync(DocketSignalInterpreter.ConsumerType, It.IsAny<CancellationToken>()))
            .ReturnsAsync((action ?? InterpreterTestSupport.Action) with { ModelTier = tier });
        _runner.Setup(r => r.RunScoredAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), "actionTypeCode", It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .Callback<AnalysisAction, BoundInputs, string, LinearRunContext, CancellationToken>((_, inputs, _, _, _) => _sent = inputs)
            .ReturnsAsync(new ScoredActionOutput(output, probability, model));
    }

    private void NoModelCall() => _runner.VerifyNoOtherCalls();

    [Fact]
    public async Task AFlawlessAnswer_WithoutATokenProbability_IsRed_AndTheModelsOwnConfidenceIsNotUsed()
    {
        ModelReturns(Answer(("confidence", 1.0)));

        var result = await Sut().InterpretAsync(Item());

        result.Outcome.Should().Be(DocketInterpretationOutcome.Interpreted);
        result.ActionTypeCode.Should().Be(Code);
        result.FailedChecks.Should().BeEmpty();
        result.Score.Should().BeNull();
        result.Band.Should().Be(ConfidenceBand.Red);
    }

    [Theory]
    [InlineData(0.9995, 0.999, true)]
    [InlineData(0.998, 0.999, false)]
    [InlineData(1.0, null, false)] // Not calibrated: the default for every Action type.
    public async Task TheTokenProbability_IsTheScore_AndTheThresholdDecidesTheBand(double probability, double? threshold, bool yellow)
    {
        ModelReturns(Answer(("confidence", 0.0)), probability: probability);

        var result = await Sut(Options(threshold)).InterpretAsync(Item());

        result.Score.Should().Be(probability);
        result.Band.Should().Be(yellow ? ConfidenceBand.Yellow : ConfidenceBand.Red);
    }

    [Theory]
    [InlineData(Model, true)]
    [InlineData("gpt-4.1-mini-2026-01-01", false)] // A new version under the same deployment name.
    [InlineData("gpt-4.1-mini", false)] // An alias: it does not say which version.
    [InlineData("gpt-4o-mini", false)] // The deployment's name is not the model that answered.
    [InlineData("GPT-4.1-MINI-2025-04-14", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task AThreshold_CountsOnlyForTheModelItWasMeasuredWith(string? answeredBy, bool yellow)
    {
        ModelReturns(Answer(), probability: 1.0, model: answeredBy);

        var result = await Sut().InterpretAsync(Item());

        result.Band.Should().Be(yellow ? ConfidenceBand.Yellow : ConfidenceBand.Red);
        result.AnsweringModel.Should().Be(answeredBy);
        result.FailedChecks.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Model, 0.999, false)]
    [InlineData("gpt-4.1-mini-2026-01-01", 0.999, true)]
    [InlineData(null, 0.999, true)]
    [InlineData("gpt-4.1-mini-2026-01-01", null, false)] // Nothing is calibrated, so nothing is lost.
    public async Task AnotherModelThanTheCalibratedOne_IsWarnedAbout_WithItsName(string? answeredBy, double? threshold, bool warned)
    {
        ModelReturns(Answer(), probability: 1.0, model: answeredBy);

        await Sut(Options(threshold)).InterpretAsync(Item());

        _sink.Lines.Should().ContainSingle().Which.Should().Contain($"model={answeredBy ?? "none"}").And.Contain($"otherModelThanCalibrated={warned}");
    }

    public static TheoryData<string, bool> Rows => new()
    {
        { "as measured", true },
        { "formatted differently", true },
        { "prompt edited", false },
        { "prompt reordered", false },
        { "schema edited", false },
        { "schema missing", false },
        { "temperature", false },
        { "reference knowledge", false },
        { "schema name", false },
    };

    /// <summary>Thresholds measured with one Action row, then the row as it is when the interpreter runs.</summary>
    [Theory]
    [MemberData(nameof(Rows))]
    public async Task AThreshold_CountsOnlyForTheActionItWasMeasuredWith(string change, bool yellow)
    {
        var measured = InterpreterTestSupport.Action with { SystemPrompt = """{"task":"Read the office's notice.","n":1}""", OutputSchemaJson = """{"a":["x"]}""" };
        var row = change switch
        {
            "as measured" => measured,
            "formatted differently" => measured with { SystemPrompt = "{\r\n  \"task\": \"Read the office\\u0027s notice.\",\r\n  \"n\": 1\r\n}", OutputSchemaJson = """{ "a": [ "x" ] }""", Temperature = 0.00m },
            "prompt edited" => measured with { SystemPrompt = """{"task":"Read the office's notices.","n":1}""" },
            "prompt reordered" => measured with { SystemPrompt = """{"n":1,"task":"Read the office's notice."}""" },
            "schema edited" => measured with { OutputSchemaJson = """{"a":["y"]}""" },
            "schema missing" => measured with { OutputSchemaJson = null },
            "temperature" => measured with { Temperature = 0.2m },
            "reference knowledge" => measured with { AllowsKnowledge = true },
            "schema name" => measured with { Name = "Docket Interpret 2" },
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        ModelReturns(Answer(), probability: 1.0, action: row);
        var options = Options();
        options.CalibratedActionVersion = DocketActionVersion.Of(measured);

        var result = await Sut(options).InterpretAsync(Item());

        result.Band.Should().Be(yellow ? ConfidenceBand.Yellow : ConfidenceBand.Red);
        result.FailedChecks.Should().BeEmpty();
        var line = _sink.Lines.Should().ContainSingle().Which;
        line.Should().Contain($"actionVersion={result.ActionVersion}").And.Contain($"otherActionThanCalibrated={!yellow}").And.Contain("otherModelThanCalibrated=False");
        line.Should().NotContain("office's notice", "the log names the version, not the prompt");
    }

    /// <summary>
    /// Its request also holds a list that is read from Dataverse on the day. Whatever is not certainly free of such a reference counts as holding one;
    /// a prompt that only mentions it in its text does not.
    /// </summary>
    [Theory]
    [InlineData("""{"output":{"fields":[{"name":"actionTypeCode","$choices":"lookup:sprk_mattertype_ref.sprk_mattertypename"}]}}""", false)]
    [InlineData("""{"output":{"fields":[{"name":"actionTypeCode","\u0024choices":"optionset:sprk_matter.sprk_matterstatus"}]}}""", false)]
    [InlineData("""{"output":{"fields":[{"name":"actionTypeCode","$Choices":"downstream:update.sprk_type"}]}}""", false)]
    [InlineData("""{"sections":[[{"$choices":null}]]}""", false)]
    [InlineData("""{"output":{"fields":[{"$choices":"lookup:sprk_mattertype_ref.sprk_mattertypename"}]""", false)] // Not readable as JSON.
    [InlineData("""{"task":"Never use $choices here.","enum":["$choices"]}""", true)]
    public async Task AnActionWithLiveChoices_IsRed_EvenWhenNothingElseChanged(string prompt, bool yellow)
    {
        var measured = InterpreterTestSupport.Action with { SystemPrompt = prompt };
        ModelReturns(Answer(), probability: 1.0, action: measured);
        var options = Options();
        options.CalibratedActionVersion = DocketActionVersion.Of(measured);

        (await Sut(options).InterpretAsync(Item())).Band.Should().Be(yellow ? ConfidenceBand.Yellow : ConfidenceBand.Red);
        _sink.Lines.Should().ContainSingle().Which.Contains("actionVersion=none").Should().Be(!yellow);
    }

    /// <summary>Its request also holds reference text that is found on the day, so no measurement holds for the next request.</summary>
    [Fact]
    public async Task AnActionWithReferenceKnowledge_IsRed_EvenWhenNothingElseChanged()
    {
        var measured = InterpreterTestSupport.Action with { AllowsKnowledge = true };
        ModelReturns(Answer(), probability: 1.0, action: measured);
        var options = Options();
        options.CalibratedActionVersion = DocketActionVersion.Of(measured);

        (await Sut(options).InterpretAsync(Item())).Band.Should().Be(ConfidenceBand.Red);
        _sink.Lines.Should().ContainSingle().Which.Should().Contain("actionVersion=none").And.Contain("otherActionThanCalibrated=True");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0000000000000000")]
    public async Task AnUnknownCalibratedVersion_IsRed(string? calibrated)
    {
        ModelReturns(Answer(), probability: 1.0);
        var options = Options();
        options.CalibratedActionVersion = calibrated;

        (await Sut(options).InterpretAsync(Item())).Band.Should().Be(ConfidenceBand.Red);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AnUnknownVersionOfTheActionThatRan_IsRed_EvenWhenNoneIsCalibrated(string? ran)
    {
        var options = Options();
        options.CalibratedActionVersion = ran;

        DocketSignalInterpreter.Decide(Item(), DocketSignalInterpreter.ParseProposal(Answer())!, 1.0, Model, ran, options).Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact]
    public async Task AQuoteAbsentFromTheSource_IsRed()
    {
        ModelReturns(Answer(("actionTypeQuote", "This is a final rejection.")));

        var result = await Sut().InterpretAsync(Item());

        result.FailedChecks.Should().Equal(PostCheckCodes.QuoteNotInSource);
        result.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact]
    public async Task ACodeNotInTheCatalog_IsRed()
    {
        ModelReturns(Answer(("actionTypeCode", "US.PAT.MADE.UP")));

        var result = await Sut().InterpretAsync(Item());

        result.FailureCode.Should().Be(DocketSignalInterpreter.FailureCodes.CodeNotCandidate);
        result.ActionTypeCode.Should().BeNull();
        result.Band.Should().Be(ConfidenceBand.Red);
    }

    [Theory]
    [InlineData(0.999, 0.999, true)]
    [InlineData(1.0, 0.999, true)]
    [InlineData(0.998, 0.999, false)]
    [InlineData(null, 0.999, false)]
    [InlineData(1.0, null, false)] // No threshold: the Action type is red-only.
    [InlineData(double.NaN, 0.999, false)]
    [InlineData(1.5, 0.999, false)]
    public void AValidResult_IsYellowAtOrAboveItsHighThreshold_AndRedOtherwise(double? score, double? threshold, bool yellow) =>
        Decide(Answer(), score: score, threshold: threshold).Band.Should().Be(yellow ? ConfidenceBand.Yellow : ConfidenceBand.Red);

    [Fact]
    public void NoInput_IsEverGreen_AndOnlyAFlawlessInterpretedResultIsYellow()
    {
        double?[] scores = [null, double.NaN, -1, 0, 0.5, 0.999, 1, 2];
        string[] codes = [Code, FinalCode, DocketSignalInterpreter.NoneCode, "US.PAT.MADE.UP"];
        string?[] quotes = [Quote, "absent", "", null];
        DocketRightContext[] rights =
            [Right(), Right() with { HasProjectedPlan = false }, Right() with { ExpectedNextCodes = [] }, Right() with { Numbers = [] }];

        foreach (var score in scores)
            foreach (var threshold in scores)
                foreach (var code in codes)
                    foreach (var quote in quotes)
                        foreach (var right in rights)
                        {
                            var result = Decide(Answer(("actionTypeCode", code), ("actionTypeQuote", quote)), Item(right), score, threshold);

                            result.Band.Should().BeOneOf(ConfidenceBand.Yellow, ConfidenceBand.Red);
                            var flawless = code == Code && quote == Quote && ReferenceEquals(right, rights[0])
                                && score is >= 0 and <= 1 && threshold is >= 0 and <= 1 && score >= threshold;
                            (result.Band == ConfidenceBand.Yellow).Should().Be(flawless, $"score={score}, threshold={threshold}, code={code}, quote={quote}");
                        }

        Enum.GetNames<ConfidenceBand>().Should().BeEquivalentTo("Yellow", "Red");
    }

    [Fact]
    public async Task None_IsAnAbstention_AndRed()
    {
        ModelReturns(Answer(("actionTypeCode", "NONE")));

        var result = await Sut().InterpretAsync(Item());

        result.Outcome.Should().Be(DocketInterpretationOutcome.Abstained);
        result.ActionTypeCode.Should().BeNull();
        result.Fields.Should().BeEmpty();
        result.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact]
    public async Task ItemsThatCannotBeInterpreted_MakeNoModelCall()
    {
        ModelReturns(Answer());

        var noText = await Sut().InterpretAsync(Item() with { Parts = [new DocketSourcePart("document", "  ")] });
        var noCandidates = await Sut().InterpretAsync(Item() with { Candidates = [] });
        var tooLarge = await Sut().InterpretAsync(Item() with { Parts = [new DocketSourcePart("document", new string('x', 60_001))] });

        noText.FailureCode.Should().Be(DocketSignalInterpreter.FailureCodes.NoSourceText);
        noCandidates.FailureCode.Should().Be(DocketSignalInterpreter.FailureCodes.NoCandidates);
        tooLarge.FailureCode.Should().Be(DocketSignalInterpreter.FailureCodes.SourceTooLarge);
        NoModelCall();
    }

    [Fact]
    public async Task AnotherModelTier_IsNotRun()
    {
        ModelReturns(Answer(), AiModelTier.Reasoning);

        (await Sut().InterpretAsync(Item())).FailureCode.Should().Be(DocketSignalInterpreter.FailureCodes.ModelTierMismatch);
        NoModelCall();
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"actionTypeCode": 7, "facts": []}""")]
    [InlineData("""{"actionTypeCode": "", "facts": []}""")]
    [InlineData("""{"actionTypeCode": "US.PAT.OA.NONFINAL.MAILED", "facts": "none"}""")]
    public async Task AMalformedAnswer_IsUnresolved(string json)
    {
        ModelReturns(ParseJson(json));

        (await Sut().InterpretAsync(Item())).Should().BeEquivalentTo(
            DocketInterpretationResult.Unresolved(DocketSignalInterpreter.FailureCodes.MalformedOutput) with { AnsweringModel = Model, ActionVersion = ActionVersion });
    }

    [Fact]
    public async Task TheCallersOwnCancellation_IsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException(cts.Token));

        var act = () => Sut().InterpretAsync(Item(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TheInput_CarriesTheClosedList_AndTheExpectedCodesAmongThem()
    {
        ModelReturns(Answer());

        await Sut().InterpretAsync(Item(Right() with { ExpectedNextCodes = [Code, "US.PAT.NOT.OFFERED"] }));

        _sent!.Operand.Channel.Should().Be(OperandChannel.Input);
        var input = _sent.Operand.Input!.Value;
        input.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("code").GetString()).Should().Equal(Code, FinalCode);
        input.GetProperty("candidates")[1].TryGetProperty("facts", out _).Should().BeFalse("a candidate without declared facts carries no list");
        input.GetProperty("right").GetProperty("expectedNextCodes").EnumerateArray().Select(c => c.GetString()).Should().Equal(Code);
        input.GetProperty("numberKinds").EnumerateArray().Select(c => c.GetString()).Should().Equal("applicationNumber");
        input.GetProperty("parts").EnumerateArray().Select(p => p.GetProperty("part").GetString()).Should().Equal("email.subject", "email.body");
    }

    [Theory]
    [InlineData("17755427", true)]
    [InlineData("18/400,777", false)]
    [InlineData("1775", false)] // Too short to count as printed: these digits are only part of the number the item prints.
    public void TheRightsNumber_IsSentOnlyWhenTheItemPrintsIt(string number, bool sent)
    {
        var input = DocketSignalInterpreter.BuildInput(Item(Right() with { Numbers = [new DocketRightNumber("applicationNumber", number)] }));

        input.GetProperty("right").TryGetProperty("number", out _).Should().Be(sent);
        input.GetRawText().Contains(number, StringComparison.Ordinal).Should().Be(sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheNullObject_IsUnresolved_ForAnyInput(bool nullRequest)
    {
        var result = await new NullDocketSignalInterpreter().InterpretAsync(nullRequest ? null! : Item(), new CancellationToken(canceled: true));

        result.Outcome.Should().Be(DocketInterpretationOutcome.Unresolved);
        result.FailureCode.Should().Be(NullDocketSignalInterpreter.ErrorCode);
        result.Band.Should().Be(ConfidenceBand.Red);
    }

    private ServiceProvider Build(Dictionary<string, string?> settings, Action onPrimitive)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration).AddRulesModule();
        services.AddScoped(_ => { onPrimitive(); return _resolver.Object; });
        services.AddScoped(_ => { onPrimitive(); return _runner.Object; });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task FlagOff_ResolvesTheNullObject_AndCallsNoModel(string? enabled)
    {
        ModelReturns(Answer());
        var built = 0;
        await using var provider = Build(enabled is null ? [] : new() { ["Rules:Interpreter:Enabled"] = enabled }, () => built++);
        await using var scope = provider.CreateAsyncScope();

        var sut = scope.ServiceProvider.GetRequiredService<IDocketSignalInterpreter>();
        var result = await sut.InterpretAsync(Item());

        sut.Should().BeOfType<NullDocketSignalInterpreter>();
        result.Outcome.Should().Be(DocketInterpretationOutcome.Unresolved);
        built.Should().Be(0);
        _resolver.VerifyNoOtherCalls();
        NoModelCall();
    }

    [Fact]
    public async Task FlagOn_ResolvesTheInterpreter_WithTheConfiguredThresholds()
    {
        await using var provider = Build(new() { ["Rules:Interpreter:Enabled"] = "true", [$"Rules:Interpreter:HighThresholds:{Code}"] = "0.999", ["Rules:Interpreter:CalibratedModel"] = Model, ["Rules:Interpreter:CalibratedActionVersion"] = ActionVersion }, () => { });
        await using var scope = provider.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IDocketSignalInterpreter>().Should().BeOfType<DocketSignalInterpreter>();
        provider.GetRequiredService<IOptions<DocketInterpreterOptions>>().Value.HighThresholds.Should().Equal(new Dictionary<string, double> { [Code] = 0.999 });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("gpt-4.1-mini")] // An alias would also match the next version.
    [InlineData("-2025-04-14")]
    [InlineData("gpt-4.1-mini-2025-04-14\n")]
    public async Task ThresholdsWithoutTheirModelAndVersion_FailValidation(string? model)
    {
        await using var provider = Build(new() { [$"Rules:Interpreter:HighThresholds:{Code}"] = "0.999", ["Rules:Interpreter:CalibratedModel"] = model, ["Rules:Interpreter:CalibratedActionVersion"] = ActionVersion }, () => { });

        var act = () => provider.GetRequiredService<IOptions<DocketInterpreterOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*the model and version they were measured with*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("0123456789ABCDEF")]
    [InlineData("0123456789abcdef\n")]
    public async Task ThresholdsWithoutTheirActionVersion_FailValidation(string? version)
    {
        await using var provider = Build(
            new() { [$"Rules:Interpreter:HighThresholds:{Code}"] = "0.999", ["Rules:Interpreter:CalibratedModel"] = Model, ["Rules:Interpreter:CalibratedActionVersion"] = version }, () => { });

        var act = () => provider.GetRequiredService<IOptions<DocketInterpreterOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*the version of the Action they were measured with*");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1.01")]
    [InlineData("NaN")]
    public async Task AThresholdOutsideItsRange_FailsValidation(string threshold)
    {
        await using var provider = Build(new() { [$"Rules:Interpreter:HighThresholds:{Code}"] = threshold, ["Rules:Interpreter:CalibratedModel"] = Model, ["Rules:Interpreter:CalibratedActionVersion"] = ActionVersion }, () => { });

        var act = () => provider.GetRequiredService<IOptions<DocketInterpreterOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*above 0 and at most 1*");
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("invented")]
    [InlineData("malformed")]
    [InlineData("resolver-throws")]
    [InlineData("runner-throws")]
    [InlineData("ai-disabled")]
    public async Task Logs_CarryTheSourceIdAndCodes_NeverTextQuotesOrValues(string path)
    {
        const string Secret = "Zephyrine Quillfeather";
        string[] leaks = ["Zephyrine", "Quillfeather", "17/755,427", "17755427", "January 19", "2026-01-19", "P3M", "Claims 1-6", "tenant-1"];
        var leaky = new InvalidOperationException($"upstream echoed: {Secret} {Body}");
        ModelReturns(path switch
        {
            "invented" => Answer(("actionTypeCode", Secret)),
            "malformed" => ParseJson($"[\"{Secret}\"]"),
            _ => Answer(("actionTypeQuote", Secret)),
        });
        switch (path)
        {
            case "resolver-throws":
                _resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(leaky);
                break;
            case "ai-disabled":
                _resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new FeatureDisabledException("x", leaky.Message));
                break;
            case "runner-throws":
                _runner.Setup(r => r.RunScoredAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), "actionTypeCode", It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>())).ThrowsAsync(leaky);
                break;
        }

        var request = Item();
        var result = await Sut().InterpretAsync(request);

        result.FailureCode.Should().Be(path switch
        {
            "answered" => null,
            "invented" => DocketSignalInterpreter.FailureCodes.CodeNotCandidate,
            "malformed" => DocketSignalInterpreter.FailureCodes.MalformedOutput,
            "resolver-throws" => DocketSignalInterpreter.FailureCodes.ActionUnavailable,
            "runner-throws" => DocketSignalInterpreter.FailureCodes.CompletionFailed,
            _ => DocketSignalInterpreter.FailureCodes.AiDisabled,
        });
        _sink.Lines.Should().ContainSingle().Which.Should().Contain(request.SourceId.ToString("D")).And.NotContainAny(leaks);
    }
}
