using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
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
/// Task 506 (ADR-015, NFR-08, ADR-044): no document text, quote or extracted value reaches a log line on any code path of the facade,
/// including exceptions whose messages echo the source. Logs carry ids, codes, counts and sizes only.
/// </summary>
public class DocketExtractionLogHygieneTests
{
    // Distinctive synthetic text: any of these in a log line is a leak.
    private const string SecretSubject = "Zephyrine Quillfeather matter";
    private const string SecretBody = "Mail Date: March 3, 2027\nSerial No. 98/765,432\nRespond within two (2) months. Codename Obsidian-Heron.";
    private static readonly string[] Leaks =
    [
        "Zephyrine", "Quillfeather", "March 3, 2027", "98/765,432", "98765432", "2027-03-03", "Obsidian", "two (2) months", "P2M",
        "invented quote", "P7M",
    ];

    private static readonly JsonElement Output = ParseJson("""
        {
          "baseDateKind": "mailDate", "baseDateValue": "2027-03-03", "baseDateQuote": "Mail Date: March 3, 2027",
          "assetNumberKind": "serialNumber", "assetNumberNormalised": "98765432", "assetNumberQuote": "Serial No. 98/765,432",
          "facts": [
            { "name": "responsePeriod", "values": ["P2M"], "quote": "Respond within two (2) months." },
            { "name": "statutoryMax", "values": ["P7M"], "quote": "invented quote" }
          ]
        }
        """);

    public static TheoryData<string> Paths => new()
    {
        "verified-with-rejection", "no-text", "too-large", "resolver-throws", "ai-disabled", "tier-mismatch", "runner-throws",
        "malformed", "null-object",
    };

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task NoLogLine_CarriesSourceText_QuotesOrValues(string path)
    {
        var sink = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(sink));
        var resolver = new Mock<IActionResolver>();
        var runner = new Mock<IActionRunner>();
        var leakyMessage = $"upstream echoed: {SecretBody}";
        var tier = path == "tier-mismatch" ? AiModelTier.Reasoning : AiModelTier.Fast;

        if (path == "resolver-throws")
        {
            resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException(leakyMessage));
        }
        else if (path == "ai-disabled")
        {
            resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new FeatureDisabledException("x", leakyMessage));
        }
        else
        {
            resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction { Name = "Docket Extract", SystemPrompt = "{}", OutputSchemaJson = "{}", ModelTier = tier });
        }

        var runnerSetup = runner.Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()));
        if (path == "runner-throws")
        {
            runnerSetup.ThrowsAsync(new JsonException(leakyMessage));
        }
        else
        {
            runnerSetup.ReturnsAsync(path == "malformed" ? ParseJson($"[\"{SecretSubject}\"]") : Output);
        }

        IDocketExtractionAi sut = path == "null-object"
            ? new NullDocketExtractionAi()
            : new DocketExtractionAi(resolver.Object, runner.Object,
                Options.Create(new DocketExtractionOptions { Enabled = true, MaxSourceCharacters = path == "too-large" ? 1_000 : 60_000 }),
                factory.CreateLogger<DocketExtractionAi>());

        IReadOnlyList<DocketSourcePart> parts = path switch
        {
            "no-text" => [new DocketSourcePart("email.subject", "   ")],
            "too-large" => [new DocketSourcePart("email.subject", SecretSubject), new DocketSourcePart("email.body", SecretBody + new string(' ', 1_000))],
            _ => [new DocketSourcePart("email.subject", SecretSubject), new DocketSourcePart("email.body", SecretBody)],
        };
        var request = Request(parts: parts, actionType: ActionType(
            new DocketFactDeclaration("responsePeriod", DocketFactType.Period, true),
            new DocketFactDeclaration("statutoryMax", DocketFactType.Period, true)));

        var result = await sut.ExtractAsync(request);

        if (path == "verified-with-rejection")
        {
            result.Rejected.Should().NotBeEmpty("this path must exercise the rejection log");
        }

        if (path != "null-object")
        {
            sink.Lines.Should().NotBeEmpty("every facade path logs its outcome");
            sink.Lines.Should().Contain(l => l.Contains(request.SourceId.ToString("D"), StringComparison.Ordinal), "logs carry the source id");
        }

        foreach (var line in sink.Lines)
        {
            foreach (var leak in Leaks)
            {
                line.Should().NotContain(leak, $"path '{path}' must log ids, codes and counts only (ADR-015)");
            }
        }
    }
}
