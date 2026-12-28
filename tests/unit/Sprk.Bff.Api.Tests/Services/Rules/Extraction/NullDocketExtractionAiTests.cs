using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Extraction.DocketExtractionTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Extraction;

/// <summary>Task 506 (ADR-032, NFR-09): the kill-switch Null-Object returns "no extraction" for any input and never throws.</summary>
public class NullDocketExtractionAiTests
{
    public static TheoryData<string> Inputs => new() { "null", "empty", "normal" };

    [Theory]
    [MemberData(nameof(Inputs))]
    public async Task ReturnsNoExtraction_AndNeverThrows(string input)
    {
        var request = input switch
        {
            "null" => null!,
            "empty" => Request(parts: []) with { ActionType = null! },
            _ => Request(),
        };

        var result = await new NullDocketExtractionAi().ExtractAsync(request);

        result.Outcome.Should().Be(DocketExtractionOutcome.Disabled);
        result.Fields.Should().BeEmpty();
        result.Rejected.Should().BeEmpty();
        result.Missing.Should().BeEmpty();
        result.FailureCode.Should().Be(NullDocketExtractionAi.ErrorCode);
        result.IsLowConfidence.Should().BeTrue();
    }

    [Fact]
    public async Task ACancelledToken_StillReturnsNoExtraction()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await new NullDocketExtractionAi().ExtractAsync(Request(), cts.Token);

        result.Outcome.Should().Be(DocketExtractionOutcome.Disabled);
    }
}
