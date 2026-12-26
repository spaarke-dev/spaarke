using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Timeline;
using Spaarke.Rules.Tests.Evaluation.Fixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// The shared cases of <c>tests/fixtures/ip-renewal-instruction-levels/cases.json</c> (its README states the fields), as the engine reads them: the
/// fact document of a case is the case's <c>expectedDocument</c>, and a period is one term of a yearly series whose rolled due date is the case's.
/// The IP module's tests read the same file through a reader of their own, over rows.
/// </summary>
internal static class InstructionLevelCases
{
    internal const string Undecided = "UNDECIDED";

    internal sealed record Expected(string Code, string Source, string? ServiceStartDate, string Standing);

    internal sealed record Period([property: JsonPropertyName("period")] int Number, string? DueDate, Expected Expected);

    internal sealed record Case(string Id, JsonElement ExpectedDocument, IReadOnlyList<Period> Periods);

    private sealed record Table(IReadOnlyList<Case> Cases);

    // A missing member is an error that names it, never a silent null.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true };

    private static readonly Lazy<IReadOnlyList<Case>> Loaded = new(() => JsonSerializer.Deserialize<Table>(Text, Options)!.Cases);

    internal static string Text => File.ReadAllText(EvaluationFixtures.RepoPath("tests", "fixtures", "ip-renewal-instruction-levels", "cases.json"));

    internal static IReadOnlyList<Case> All => Loaded.Value;

    /// <summary>The due date the period has in the plan: the case's; a case whose row has none still gets a period, because the engine always dates one.</summary>
    internal static LocalDate DueOf(Period period) => EvaluationFixtures.Date(period.DueDate ?? "2026-06-02");

    /// <summary>
    /// A yearly cycle with an instruction Task whose term <c>period.Number</c> is due on <see cref="DueOf"/> once rolled. A Monday is reached from the
    /// Saturday before, so the computed date and the rolled one differ; any other day is not rolled (some of the table's days are closed ones).
    /// </summary>
    internal static JsonObject Rule(Period period)
    {
        var rule = EvaluationFixtures.ExampleRule("rule.valid.cycle-schedule.json");
        var cycle = rule["cycle"]!.AsObject();
        cycle["firstPeriod"] = "P1Y";
        cycle["period"] = "P1Y";
        cycle["until"] = new JsonObject { ["kind"] = "count", ["count"] = 20 };
        cycle.Remove("grace");
        cycle.Remove("windowOpenBefore");
        cycle["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
        cycle["instructionLead"] = "P1M";
        cycle["instructionCloseMode"] = "quick";

        // The example matches on a fact no released cycle rule reads; the daily check plans only from facts the inputs fingerprint counts.
        rule["match"]!["tests"] = new JsonArray(new JsonObject { ["attr"] = "asset.filingType.code", ["test"] = "in", ["values"] = new JsonArray("US-PAT-UTIL") });
        if (!Rolled(period))
        {
            cycle["roll"] = new JsonObject { ["mode"] = "none" };
        }

        return rule;
    }

    /// <summary>The granted patent of <paramref name="period"/>, engine-managed, with that period open and the case's instruction, read as a fact document.</summary>
    internal static FactSnapshot Facts(JsonElement renewalInstruction, Period period, string scope = "ENGINE_MANAGED")
    {
        var document = new JsonObject
        {
            ["contractVersion"] = "1.6.0",
            ["rightId"] = "40900000-0000-4000-8000-000000000001",
            ["office"] = new JsonObject { ["st3Code"] = "US" },
            ["ipType"] = "PATENT",
            ["filingType"] = new JsonObject { ["code"] = "US-PAT-UTIL", ["subtypeCode"] = "UTILITY" },
            ["status"] = new JsonObject { ["lifecycle"] = "IN_FORCE", ["stageCode"] = "GRANTED" },
            ["dates"] = new JsonObject { ["grant"] = EvaluationFixtures.Iso(GrantOf(period)) },
            ["parent"] = null,
            ["renewal"] = new JsonObject { ["lastRecordedPeriod"] = null, ["lastPaidPeriod"] = null, ["lastPaidOn"] = null, ["openPeriodNumber"] = period.Number },
            ["renewalScope"] = new JsonObject { ["code"] = scope, ["source"] = "DEFAULT" },
            ["renewalInstruction"] = JsonNode.Parse(renewalInstruction.GetRawText()),
        };
        using var parsed = JsonDocument.Parse(document.ToJsonString());
        return IpFactDocument.Read(parsed.RootElement).Facts;
    }

    /// <summary>The evaluation of the grant Action for that right and rule.</summary>
    internal static EvaluationContext Context(JsonObject rule, FactSnapshot facts, Period period) =>
        EvaluationFixtures.Context(EvaluationFixtures.Action("US.PAT.GRANTED", GrantOf(period)), facts, [EvaluationFixtures.Compile(rule)]);

    /// <summary>The same right and rule, as the daily check asks for the expected period.</summary>
    internal static ProjectionContext CheckContext(EvaluationContext context) => new()
    {
        Facts = context.Facts,
        Rules = context.Rules,
        Calendars = context.Calendars,
        Catalog = RenewalFixtures.Catalog,
        Settings = context.Settings,
        AsOf = context.AsOf,
        CalendarKnownAt = context.CalendarKnownAt,
    };

    /// <summary>The member of the case's document at a level's code fact, or null for a fact name of null (no level).</summary>
    internal static JsonElement? Node(JsonElement renewalInstruction, string? codeFact)
    {
        if (codeFact is null)
        {
            return null;
        }

        var node = renewalInstruction;
        foreach (var name in codeFact["asset.renewalInstruction.".Length..].Split('.')[..^1])
        {
            node = node.GetProperty(name);
        }

        return node;
    }

    private static bool Rolled(Period period) => DueOf(period).DayOfWeek == IsoDayOfWeek.Monday;

    private static LocalDate GrantOf(Period period) => DueOf(period).PlusDays(Rolled(period) ? -2 : 0).PlusYears(-period.Number);
}
