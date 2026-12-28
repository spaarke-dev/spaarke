using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interpreter;

/// <summary>
/// Task 508: the DOCKET-INTERPRET Action (task 507) and the facade agree. Every worked example the Action ships is read by the facade's parser
/// and put through the real checks, so a change on either side that breaks the other fails here.
/// </summary>
public class DocketInterpretActionContractTests
{
    private static string RepoFile(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine([dir.FullName, .. path])))
        {
            dir = dir.Parent;
        }

        return Path.Combine([dir!.FullName, .. path]);
    }

    private static JsonElement Read(params string[] path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile(path)));
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData("DI-POS-001", null)]
    [InlineData("DI-POS-002", null)]
    [InlineData("DI-POS-003", null)]
    [InlineData("DI-POS-004", PostCheckCodes.UnexpectedForRight)] // The example's own note: the prior expects another Action.
    [InlineData("DI-NEG-001", "NONE")]
    [InlineData("DI-NEG-002", "NONE")]
    [InlineData("DI-NEG-003", "NONE")]
    public void EveryShippedExample_GivesTheResultItDescribes(string id, string? expected)
    {
        var example = Read("infra", "dataverse", "actions", "docket-interpret.examples.json").GetProperty("examples")
            .EnumerateArray().Single(e => e.GetProperty("id").GetString() == id);
        var request = RequestOf(example.GetProperty("input"));
        var options = new DocketInterpreterOptions { CalibratedModel = InterpreterTestSupport.Model, CalibratedActionVersion = InterpreterTestSupport.ActionVersion };
        foreach (var candidate in request.Candidates)
        {
            options.HighThresholds[candidate.Code] = 0.999;
        }

        var result = DocketSignalInterpreter.Decide(request, DocketSignalInterpreter.ParseProposal(example.GetProperty("output"))!, score: 1, InterpreterTestSupport.Model, InterpreterTestSupport.ActionVersion, options);

        if (expected == DocketSignalInterpreter.NoneCode)
        {
            result.Outcome.Should().Be(DocketInterpretationOutcome.Abstained);
            result.Band.Should().Be(ConfidenceBand.Red);
            return;
        }

        result.FailedChecks.Should().Equal(expected is null ? [] : [expected]);
        result.Band.Should().Be(expected is null ? ConfidenceBand.Yellow : ConfidenceBand.Red);
    }

    [Fact]
    public void TheAction_IsTheFastTier_UnderTheFacadesBindingKey()
    {
        var action = Read("infra", "dataverse", "actions", "docket-interpret.action.json");

        action.GetProperty("actionCode").GetString().Should().Be(DocketSignalInterpreter.ConsumerType);
        action.GetProperty("modelTier").GetString().Should().Be(new DocketInterpreterOptions().PinnedModelTier.ToString());
    }

    [Fact]
    public void TheInputTheFacadeBuilds_UsesOnlyNamesTheActionsExamplesUse()
    {
        var examples = Read("infra", "dataverse", "actions", "docket-interpret.examples.json").GetProperty("examples").EnumerateArray().ToList();
        var known = examples.SelectMany(e => e.GetProperty("input").EnumerateObject()).Select(p => p.Name).Append("numberKinds").ToHashSet();
        var channels = examples.Select(e => e.GetProperty("input").GetProperty("channel").GetString()).ToHashSet();

        foreach (var kind in Enum.GetValues<DocketSourceKind>())
        {
            var input = DocketSignalInterpreter.BuildInput(InterpreterTestSupport.Item() with { SourceKind = kind });

            input.EnumerateObject().Select(p => p.Name).Should().BeSubsetOf(known);
            channels.Should().Contain(input.GetProperty("channel").GetString());
        }
    }

    [Theory]
    [InlineData("docket-interpret.action.json")]
    [InlineData("docket-interpret.examples.json")]
    public void EveryShippedExample_ReturnsOnlyFactsTheCatalogDeclares(string file)
    {
        // Issue #4736: the model copies what the examples show. A fact the catalog does not declare for the type refuses the whole answer.
        var declared = Directory.GetFiles(Path.GetDirectoryName(RepoFile("content", "docketing", "catalog", "US-PAT.json"))!, "*.json")
            .SelectMany(f => Read("content", "docketing", "catalog", Path.GetFileName(f)).GetProperty("actionTypes").EnumerateArray())
            .ToDictionary(a => a.GetProperty("code").GetString()!, FactNames);

        var shown = new List<(string Code, IEnumerable<string> Facts)>();
        foreach (var example in Read("infra", "dataverse", "actions", file).GetProperty("examples").EnumerateArray())
        {
            // The Action embeds the input as a JSON string.
            var input = example.GetProperty("input");
            using var embedded = JsonDocument.Parse(input.ValueKind == JsonValueKind.String ? input.GetString()! : input.GetRawText());
            shown.AddRange(embedded.RootElement.GetProperty("candidates").EnumerateArray().Select(c => (c.GetProperty("code").GetString()!, (IEnumerable<string>)FactNames(c))));
            var output = example.GetProperty("output");
            shown.Add((output.GetProperty("actionTypeCode").GetString()!, FactNames(output)));
        }

        shown.Should().NotBeEmpty();
        var undeclared = shown.Where(s => s.Code != DocketSignalInterpreter.NoneCode || s.Facts.Any())
            .SelectMany(s => declared.TryGetValue(s.Code, out var names) ? s.Facts.Except(names).Select(f => $"{s.Code}: {f}") : [$"{s.Code}: not in the catalog"]);
        undeclared.Distinct().Should().BeEmpty();
    }

    private static List<string> FactNames(JsonElement element) =>
        element.TryGetProperty("facts", out var facts) ? facts.EnumerateArray().Select(f => f.GetProperty("name").GetString()!).ToList() : [];

    private static DocketInterpretationRequest RequestOf(JsonElement input)
    {
        var right = input.GetProperty("right");
        return new DocketInterpretationRequest
        {
            SourceId = Guid.NewGuid(),
            SourceKind = input.GetProperty("channel").GetString() == "email" ? DocketSourceKind.Email : DocketSourceKind.Document,
            Parts = input.GetProperty("parts").EnumerateArray()
                .Select(p => new DocketSourcePart(p.GetProperty("part").GetString()!, p.GetProperty("text").GetString()!)).ToList(),
            Candidates = input.GetProperty("candidates").EnumerateArray().Select(c => new DocketActionTypeDescriptor(
                c.GetProperty("code").GetString()!,
                c.GetProperty("label").GetString()!,
                c.GetProperty("kind").GetString()!,
                c.TryGetProperty("facts", out var facts)
                    ? facts.EnumerateArray().Select(f => new DocketFactDeclaration(
                        f.GetProperty("name").GetString()!,
                        Enum.Parse<DocketFactType>(f.GetProperty("type").GetString()!, ignoreCase: true),
                        f.GetProperty("required").GetBoolean())).ToList()
                    : [])).ToList(),
            Right = new DocketRightContext
            {
                Office = right.GetProperty("office").GetString()!,
                IpType = right.GetProperty("ipType").GetString()!,
                Numbers = [new DocketRightNumber(right.GetProperty("numberKind").GetString()!, right.GetProperty("number").GetString()!)],
                ExpectedNextCodes = right.GetProperty("expectedNextCodes").EnumerateArray().Select(c => c.GetString()!).ToList(),
                HasProjectedPlan = true,
            },
            ReceivedOn = input.TryGetProperty("meta", out var meta)
                ? DateOnly.FromDateTime(DateTimeOffset.Parse(meta.GetProperty("sentAt").GetString()!, CultureInfo.InvariantCulture).UtcDateTime)
                : new DateOnly(2026, 10, 5),
        };
    }
}
