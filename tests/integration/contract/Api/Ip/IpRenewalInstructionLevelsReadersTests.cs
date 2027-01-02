using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NodaTime;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064c-1 (fact contract 1.13.0, §1.12): the fact document (<see cref="IpFactSource.ReadAsync"/>) and W5's standing
/// path (<see cref="IpRenewalDecisionWriter.StandingFactsAsync"/>) read the SAME stored rows and give the same instruction, level and service
/// start date for every period, as the shared cases state (<see cref="IpRenewalInstructionLevelCases"/>). The in-memory Dataverse returns only
/// the columns a query names, so a column either reader leaves out is seen here.
/// </summary>
public sealed class IpRenewalInstructionLevelsReadersTests
{
    private static readonly Guid Parent = Guid.Parse("a0610000-0000-4000-8000-0000000000c9");
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);

    public static TheoryData<string> CaseIds => new(IpRenewalInstructionLevelCases.All.Select(c => c.Id));

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task TheDocumentAndW5_ReadTheSameRows_AndGiveTheCasesInstructionForEveryPeriod(string id)
    {
        var c = IpRenewalInstructionLevelCases.ById(id);
        var scenario = Scenario(c.Right, c.Parent, c.Family);

        var log = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var (source, _) = IpFactHarness.SourceFor(scenario, _ => new CallerRecordAccessProbeDouble(), log);
        var read = await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun());
        var document = read.Document!.Value.GetProperty("renewalInstruction");
        var facts = await DecisionWriter(scenario).StandingFactsAsync(IpFactsScenario.Open, CancellationToken.None);

        JsonNode.DeepEquals(JsonNode.Parse(document.GetRawText()), JsonNode.Parse(c.ExpectedDocument.GetRawText()))
            .Should().BeTrue($"{id}: the document gives {document.GetRawText()}, the case {c.ExpectedDocument.GetRawText()}");
        string[] warnings =
        [
            .. IpRenewalInstructionLevelCases.EndOf(c) is { } end && !c.ExpectedDocument.TryGetProperty("endedBy", out _) ? new[] { Warning(end, "LOOKUP_ENDED") } : [],
            .. IpRenewalInstructionLevelCases.UnknownSources(c) is { Count: > 0 } unknown ? new[] { Warning(string.Join(',', unknown)) } : [],
        ];
        log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message).Should()
            .Equal(warnings, $"{id}: one line when a level holds an unknown value, and one when a level ends the look-up and the document does not name it");
        foreach (var period in Enumerable.Range(1, 12).Union(c.Periods.Select(p => p.Number)))
        {
            var at = IpFactCodes.InstructionFor(facts.InstructionLevels, period);
            (at.Code, at.Source, at.ServiceStartDate).Should().Be(ReadAt(document, period), $"{id} period {period}: W5 reads what the document says");
        }

        foreach (var p in c.Periods)
        {
            var why = $"{id} period {p.Number}";
            ReadAt(document, p.Number).Should().Be((p.Expected.Code, p.Expected.Source, p.Expected.ServiceStartDate), why);
            var derived = IpRenewalDecisionRules.StandingDecisionOf(facts, p.Number, p.DueDate);
            (derived.Decision ?? IpRenewalInstructionLevelCases.Undecided).Should().Be(p.Expected.Standing, why);
            derived.Source.Should().Be(derived.Decision is null ? null : p.Expected.Source, why);
        }
    }

    [Fact]
    public void TheSharedCases_AreUsable() =>
        IpRenewalInstructionLevelCases.Problems(IpRenewalInstructionLevelCases.All).Should().BeEmpty();

    [Fact]
    public void TheSharedCases_HoldAnUnknownValueOnEveryLevel_AtTheTopAndBelowAFromPeriod()
    {
        var top = IpRenewalInstructionLevelCases.All.Where(c => c.ExpectedDocument.GetProperty("code").GetString() == IpRenewalInstructionLevelCases.Unknown);
        var all = IpRenewalInstructionLevelCases.All.Select(c => (c, Sources: IpRenewalInstructionLevelCases.UnknownSources(c))).ToList();

        top.Select(c => c.ExpectedDocument.GetProperty("source").GetString()).Distinct().Should().BeEquivalentTo("RIGHT", "PARENT", "FAMILY");
        all.Where(x => x.c.ExpectedDocument.GetProperty("code").GetString() != IpRenewalInstructionLevelCases.Unknown)
            .SelectMany(x => x.Sources).Distinct().Should().BeEquivalentTo("PARENT", "FAMILY");
        all.Should().Contain(x => x.Sources.Count > 1, "one line names every level");
    }

    /// <summary>The warning is about the document the caller gets: a parent the caller may not read is not in it, so its value is not named.</summary>
    [Theory]
    [InlineData(true, "PARENT")]
    [InlineData(false, "FAMILY")]
    public async Task AnUnknownValueOnAParent_IsLoggedOnlyWhenTheDocumentGivesIt(bool mayReadTheParent, string source)
    {
        var c = IpRenewalInstructionLevelCases.ById("parent-unknown-code");
        var scenario = new IpFactsScenario();
        scenario.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Walled);
        IpRenewalInstructionLevelCases.Store(scenario.World.Row("sprk_ipright", IpFactsScenario.Walled), c.Parent);
        IpRenewalInstructionLevelCases.Store(scenario.World.Row("sprk_ipfamily", IpFactsScenario.FamilyId), c.Family);
        var log = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var (reader, _) = IpFactHarness.SourceFor(scenario, s => mayReadTheParent ? s.Insider() : s.Outsider(), log);

        var read = await reader.ReadAsync(IpFactsScenario.Open, Now, IpFactHarness.UserCaller());

        read.Document!.Value.GetProperty("renewalInstruction").GetProperty("source").GetString().Should().Be(source);
        log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message).Should().Equal(mayReadTheParent ? [Warning("PARENT")] : Array.Empty<string>());
    }

    /// <summary>A look-up that ends at a level the document does not name (<c>endedBy</c>, contract 1.13.0) is logged once; one it names is not.</summary>
    [Theory]
    [InlineData(0, null, "RIGHT")]
    [InlineData(null, -1, "PARENT")]
    [InlineData(null, 3, null)]
    public async Task AFromPeriodThatEndsTheLookUp_IsLoggedOnlyWhenTheDocumentDoesNotNameTheLevel(int? rightFrom, int? parentFrom, string? logged)
    {
        var scenario = Scenario(rightFrom is null ? None : PayFrom(rightFrom), PayFrom(parentFrom), PayFrom(null));
        var log = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var (source, _) = IpFactHarness.SourceFor(scenario, _ => new CallerRecordAccessProbeDouble(), log);

        var read = await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun());
        var facts = await DecisionWriter(scenario).StandingFactsAsync(IpFactsScenario.Open, CancellationToken.None);

        var document = read.Document!.Value.GetProperty("renewalInstruction");
        document.TryGetProperty("endedBy", out _).Should().Be(logged is null);
        log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message).Should().Equal(logged is null
            ? Array.Empty<string>()
            : [$"IP facts: renewal instruction | RightId: {IpFactsScenario.Open} | Code: LOOKUP_ENDED | Source: {logged}"]);
        foreach (var period in Enumerable.Range(1, 5))
        {
            ReadAt(document, period).Should().Be(("ASK", "DEFAULT", null), $"period {period}");
            IpFactCodes.InstructionFor(facts.InstructionLevels, period).Should().Be(new IpInstructionAt("ASK", "DEFAULT", null, null), $"period {period}");
        }
    }

    /// <summary>A from-period of another type than the column's is a failed read for both readers, never a level with no from-period.</summary>
    [Theory]
    [InlineData("right", "10")]
    [InlineData("parent", "10")]
    [InlineData("family", "10")]
    [InlineData("parent", 10L)]
    public async Task AFromPeriodOfAnotherType_FailsTheRead_AndIsNeverNull(string level, object value)
    {
        var scenario = Scenario(PayFrom(10), PayFrom(10), PayFrom(10));
        var row = level switch
        {
            "right" => scenario.World.Row("sprk_ipright", IpFactsScenario.Open),
            "parent" => scenario.World.Row("sprk_ipright", Parent),
            _ => scenario.World.Row("sprk_ipfamily", IpFactsScenario.FamilyId),
        };
        row["sprk_renewalinstructionfromperiod"] = value;
        var (source, _) = IpFactHarness.SourceFor(scenario, _ => new CallerRecordAccessProbeDouble(), new IpCreatingActionRaiseTests.ListLogger<IpFactSource>());

        await FluentActions.Awaiting(() => source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun())).Should().ThrowAsync<InvalidCastException>();
        await FluentActions.Awaiting(() => DecisionWriter(scenario).StandingFactsAsync(IpFactsScenario.Open, CancellationToken.None)).Should().ThrowAsync<InvalidCastException>();
    }

    private static readonly IpRenewalInstructionLevelCases.Level None = new(null, null, null);

    private static IpRenewalInstructionLevelCases.Level PayFrom(int? fromPeriod) => new("PAY_AUTO", fromPeriod, null);

    /// <summary>The scenario's open right with a procedural parent, and the three levels stored on their rows.</summary>
    private static IpFactsScenario Scenario(
        IpRenewalInstructionLevelCases.Level right, IpRenewalInstructionLevelCases.Level parent, IpRenewalInstructionLevelCases.Level family)
    {
        var scenario = new IpFactsScenario();
        var row = scenario.World.Row("sprk_ipright", IpFactsScenario.Open);
        row["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        IpRenewalInstructionLevelCases.Store(row, right);
        IpRenewalInstructionLevelCases.Store(scenario.AddRight(Parent, IpFactsScenario.FamilyId, "2020-01-01"), parent);
        IpRenewalInstructionLevelCases.Store(scenario.World.Row("sprk_ipfamily", IpFactsScenario.FamilyId), family);
        return scenario;
    }

    /// <summary>An unknown provider scope (contract 1.8.0): stated in the document and logged once, only when its level decides.</summary>
    [Theory]
    [InlineData(null, 659490999, "UNKNOWN", "FAMILY")]
    [InlineData(659490999, 659490000, "UNKNOWN", "RIGHT")]
    [InlineData(659490002, 659490999, "OFF", "RIGHT")]
    public async Task AnUnknownScope_IsLoggedOnlyWhenTheDocumentGivesIt(int? right, int? family, string code, string source)
    {
        var scenario = new IpFactsScenario();
        scenario.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_renewalscope"] = right is { } r ? InMemoryEntityWorld.Opt(r) : null;
        scenario.World.Row("sprk_ipfamily", IpFactsScenario.FamilyId)["sprk_renewalscope"] = family is { } f ? InMemoryEntityWorld.Opt(f) : null;
        var log = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var (reader, _) = IpFactHarness.SourceFor(scenario, s => s.Insider(), log);

        var read = await reader.ReadAsync(IpFactsScenario.Open, Now, IpFactHarness.UserCaller());

        var scope = read.Document!.Value.GetProperty("renewalScope");
        (scope.GetProperty("code").GetString(), scope.GetProperty("source").GetString()).Should().Be((code, source));
        log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message).Should().Equal(code == "UNKNOWN"
            ? [$"IP facts: renewal scope | RightId: {IpFactsScenario.Open} | Code: UNKNOWN | Source: {source}"]
            : Array.Empty<string>());
    }

    /// <summary>The whole line: the right's id, the code and the levels' sources, and nothing else.</summary>
    private static string Warning(string sources, string code = "UNKNOWN") =>
        $"IP facts: renewal instruction | RightId: {IpFactsScenario.Open} | Code: {code} | Source: {sources}";

    [Fact]
    public void AnEmptyTable_ACaseWithNoPeriods_AndAReasonItsDataDoesNotGive_AreProblems_AndTheEnginesPlannerIsNot()
    {
        const string period = """{ "period": 4, "dueDate": "2026-06-01", "expected": { "code": "PAY_AUTO", "source": "RIGHT", "serviceStartDate": "2026-06-02", "standing": "UNDECIDED", "reason": "BEFORE_SERVICE_START" }, "planner": { "any": [1] } }""";
        static IReadOnlyList<string> ProblemsOf(string cases) =>
            IpRenewalInstructionLevelCases.Problems(IpRenewalInstructionLevelCases.Parse($$"""{ "cases": [{{cases}}] }"""));
        static string With(string periods) => $$"""
            { "id": "a-case", "name": "n", "why": "w", "right": { "code": "PAY_AUTO", "fromPeriod": null, "serviceStartDate": "2026-06-02" },
              "parent": { "code": null, "fromPeriod": null, "serviceStartDate": null }, "family": { "code": null, "fromPeriod": null, "serviceStartDate": null },
              "expectedDocument": {}, "periods": [{{periods}}] }
            """;

        ProblemsOf(With(period)).Should().BeEmpty("the control: a usable case, with the engine's member");
        ProblemsOf("").Should().ContainSingle().Which.Should().Contain("no cases");
        ProblemsOf(With("")).Should().ContainSingle().Which.Should().Be("a-case: the case has no periods.");
        ProblemsOf(With(period.Replace("\"BEFORE_SERVICE_START\"", "\"ASK\""))).Should().ContainSingle().Which.Should().StartWith("a-case period 4: the reason is ASK");
        ProblemsOf(With(period.Replace(", \"reason\": \"BEFORE_SERVICE_START\"", ""))).Should().ContainSingle().Which.Should().StartWith("a-case period 4: the reason is absent");
    }

    /// <summary>How a reader walks the document: the first node that covers the period, unless a node reached ends the look-up; else ASK (DEFAULT) with no
    /// service start date.</summary>
    private static (string Code, string Source, DateOnly? ServiceStartDate) ReadAt(JsonElement node, int period)
    {
        for (; node.ValueKind == JsonValueKind.Object; node = node.GetProperty("belowFromPeriod"))
        {
            var from = node.GetProperty("fromPeriod").ValueKind == JsonValueKind.Null ? (int?)null : node.GetProperty("fromPeriod").GetInt32();
            if (from < 1 || (node.GetProperty("source").GetString() is "PARENT" or "FAMILY" && from > 1))
                break;
            if (from is null || period >= from)
            {
                // A node without the member is a wrong document, reported by the comparison above, not a crash here.
                var start = node.TryGetProperty("serviceStartDate", out var date) && date.GetString() is { } iso ? DateOnly.Parse(iso) : (DateOnly?)null;
                return (node.GetProperty("code").GetString()!, node.GetProperty("source").GetString()!, start);
            }
        }

        return ("ASK", "DEFAULT", null);
    }

    /// <summary>W5 over the scenario's rows, for its read only: it writes nothing here.</summary>
    private static IpRenewalDecisionWriter DecisionWriter(IpFactsScenario scenario) => new(
        scenario.World.Entities.Object, Mock.Of<IScheduledJobLease>(), Mock.Of<IIpRenewalTaskConfirmation>(),
        _ => throw new NotSupportedException(), (_, _) => throw new NotSupportedException(), IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System,
        IpReinstatementSamples.Reader(scenario.World.Entities.Object), IpPeriodCloseSamples.MistakeReader(scenario.World.Entities.Object), NullLogger<IpRenewalDecisionWriter>.Instance);
}
