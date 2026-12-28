using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;
using static Sprk.Bff.Api.Tests.Services.Rules.Extraction.DocketExtractionTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interpreter;

/// <summary>Shared builders for the task 508 interpreter tests: one synthetic notice (ADR-015, spec A6) whose answer passes every check.</summary>
internal static class InterpreterTestSupport
{
    public const string FinalCode = "US.PAT.OA.FINAL.MAILED";
    public const string Model = "gpt-4.1-mini-2025-04-14";

    /// <summary>The Action the fake resolver gives.</summary>
    public static readonly AnalysisAction Action = new() { Name = "Docket Interpret", SystemPrompt = "{}", OutputSchemaJson = "{}", ModelTier = AiModelTier.Fast, Temperature = 0 };

    public static readonly string ActionVersion = DocketActionVersion.Of(Action)!;

    public const string Quote = "Claims 1-6 are refused.";

    public static DocketRightContext Right() => new()
    {
        Office = "US",
        IpType = "PATENT",
        Numbers = [new DocketRightNumber("applicationNumber", "17/755,427")],
        ExpectedNextCodes = [Code],
        HasProjectedPlan = true,
    };

    public static DocketInterpretationRequest Item(DocketRightContext? right = null, params DocketFactDeclaration[] facts) => new()
    {
        SourceId = Guid.Parse("6f1c2d3e-4b5a-4c6d-8e7f-0a1b2c3d4e5f"),
        SourceKind = DocketSourceKind.Email,
        Parts = Parts(),
        Candidates = [ActionType(facts), new DocketActionTypeDescriptor(FinalCode, "Final Office action mailed", "office", [])],
        Right = right ?? Right(),
        ReceivedOn = new DateOnly(2026, 1, 21),
        SentAt = new DateTimeOffset(2026, 1, 21, 19, 14, 0, TimeSpan.Zero),
        TenantId = "tenant-1",
    };

    /// <summary>An answer that passes every check, with any top-level field replaced.</summary>
    public static JsonElement Answer(params (string Name, JsonNode? Value)[] changes)
    {
        var node = JsonNode.Parse(GoodOutput().GetRawText())!.AsObject();
        node["actionTypeCode"] = Code;
        node["actionTypeQuote"] = Quote;
        node["confidence"] = 1.0;
        foreach (var (name, value) in changes)
        {
            node[name] = value;
        }

        return ParseJson(node.ToJsonString());
    }

    public static JsonArray FactList(string name, string value, string quote) =>
        [new JsonObject { ["name"] = name, ["values"] = new JsonArray(value), ["quote"] = quote }];

    public static DocketInterpreterOptions Options(double? threshold = 0.999)
    {
        var options = new DocketInterpreterOptions { Enabled = true, CalibratedModel = Model, CalibratedActionVersion = ActionVersion };
        if (threshold is { } value)
        {
            options.HighThresholds[Code] = value;
        }

        return options;
    }

    public static DocketInterpretationResult Decide(JsonElement answer, DocketInterpretationRequest? request = null, double? score = 1.0, double? threshold = 0.999, string? model = Model) =>
        DocketSignalInterpreter.Decide(request ?? Item(), DocketSignalInterpreter.ParseProposal(answer)!, score, model, ActionVersion, Options(threshold));
}
