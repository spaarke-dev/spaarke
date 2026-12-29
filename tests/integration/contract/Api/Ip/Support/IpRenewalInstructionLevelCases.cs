using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064c-1 (fact contract 1.13.0, §1.12): the shared cases of <c>tests/fixtures/ip-renewal-instruction-levels/cases.json</c>,
/// which the rules engine's tests read too (its README states the fields). Loads them, says what is wrong with them
/// (<see cref="Problems"/>) and stores a case's levels on rows. A member this reader does not know (the engine's <c>planner</c>) is ignored.
/// </summary>
internal static partial class IpRenewalInstructionLevelCases
{
    internal const string Undecided = "UNDECIDED";

    internal sealed record Level(string? Code, int? FromPeriod, DateOnly? ServiceStartDate);

    /// <summary>A level's value that is none of the four codes: stored as such, and what both readers give for it (1.7.0).</summary>
    internal const string Unknown = "UNKNOWN";

    /// <summary>The levels of the case's document that hold an unknown value, in its order: what the document's reader names in its one warning.</summary>
    internal static IReadOnlyList<string> UnknownSources(Case c)
    {
        var sources = new List<string>();
        for (var node = c.ExpectedDocument; node.ValueKind == JsonValueKind.Object; node = node.GetProperty("belowFromPeriod"))
        {
            if (node.GetProperty("code").GetString() == Unknown)
                sources.Add(node.GetProperty("source").GetString()!);
        }

        return sources;
    }

    /// <summary>The level that ends the look-up in the case: the one its document names (<c>endedBy</c>), or a top level whose from-period is below 1, which
    /// the document does not name; null when none does.</summary>
    internal static string? EndOf(Case c)
    {
        var document = c.ExpectedDocument;
        if (document.TryGetProperty("endedBy", out var level))
            return level.GetString();
        return document.GetProperty("fromPeriod") is { ValueKind: JsonValueKind.Number } from && from.GetInt32() < 1
            ? document.GetProperty("source").GetString()
            : null;
    }

    internal sealed record Expected(string Code, string Source, DateOnly? ServiceStartDate, string Standing, string? Reason = null);

    internal sealed record Period([property: JsonPropertyName("period")] int Number, DateOnly? DueDate, Expected Expected);

    internal sealed record Case(
        string Id, string Name, string Why, Level Right, Level Parent, Level Family, JsonElement ExpectedDocument, IReadOnlyList<Period> Periods);

    private sealed record Table(IReadOnlyList<Case> Cases);

    // A missing member is an error that names it, never a silent null.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true };

    /// <summary>The stored option value of each code (<c>UNKNOWN</c>: a value that is none of the four).</summary>
    private static readonly Dictionary<string, long> Stored = new(StringComparer.Ordinal)
    {
        ["PAY_AUTO"] = 659490000,
        ["ASK"] = 659490001,
        ["DO_NOT_RENEW"] = 659490002,
        ["PAID_OTHER_CHANNEL"] = 659490003,
        [Unknown] = 1,
    };

    private static readonly Lazy<IReadOnlyList<Case>> Loaded = new(() => Parse(File.ReadAllText(FilePath())));

    internal static IReadOnlyList<Case> All => Loaded.Value;

    internal static Case ById(string id) => All.Single(c => c.Id == id);

    internal static IReadOnlyList<Case> Parse(string json) =>
        (JsonSerializer.Deserialize<Table>(json, Options) ?? throw new InvalidOperationException("cases.json holds no table.")).Cases;

    /// <summary>Everything wrong with <paramref name="cases"/> as a table, each naming its case; empty when the table is usable.</summary>
    internal static IReadOnlyList<string> Problems(IReadOnlyList<Case> cases)
    {
        var problems = new List<string>();
        if (cases.Count == 0)
            problems.Add("The table has no cases.");
        problems.AddRange(cases.GroupBy(c => c.Id).Where(g => g.Count() > 1).Select(g => $"{g.Key}: the id is used {g.Count()} times."));
        foreach (var c in cases)
        {
            if (!KebabCase().IsMatch(c.Id) || c.Id.Length > 50)
                problems.Add($"{c.Id}: the id is not kebab-case of at most 50 characters.");
            if (string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.Why))
                problems.Add($"{c.Id}: name and why are required.");
            if (c.Periods.Count == 0)
                problems.Add($"{c.Id}: the case has no periods.");
            foreach (var level in new[] { c.Right, c.Parent, c.Family })
            {
                if (level.Code is { } code && !Stored.ContainsKey(code))
                    problems.Add($"{c.Id}: {code} is not an instruction code.");
            }

            foreach (var p in c.Periods)
            {
                if (p.Expected.Standing is not ("PAY_AUTO" or "DO_NOT_RENEW" or Undecided))
                    problems.Add($"{c.Id} period {p.Number}: {p.Expected.Standing} is not a standing decision.");
                var reason = ReasonOf(c, p);
                if (p.Expected.Reason == "UNKNOWN_CODE" != (p.Expected.Code == Unknown))
                    problems.Add($"{c.Id} period {p.Number}: the code is {p.Expected.Code} and the reason {p.Expected.Reason ?? "absent"}.");
                if (p.Expected.Reason != reason)
                    problems.Add($"{c.Id} period {p.Number}: the reason is {p.Expected.Reason ?? "absent"}, the case's data says {reason ?? "none"}.");
            }
        }

        return problems;
    }

    /// <summary>The reason the README gives for what <paramref name="p"/> expects: null for a decision, and for an UNDECIDED its data does not
    /// explain.</summary>
    private static string? ReasonOf(Case c, Period p)
    {
        if (p.Expected.Standing != Undecided)
            return null;
        if (p.Expected.Source == "DEFAULT")
            return "NO_INSTRUCTION";
        var level = p.Expected.Source switch { "RIGHT" => c.Right, "PARENT" => c.Parent, _ => c.Family };
        return level.Code switch
        {
            "ASK" => "ASK",
            "PAID_OTHER_CHANNEL" => "PAID_OTHER_CHANNEL",
            Unknown => "UNKNOWN_CODE",
            "PAY_AUTO" when level.ServiceStartDate is not null && p.DueDate is null => "NO_DUE_DATE",
            "PAY_AUTO" when p.DueDate < level.ServiceStartDate => "BEFORE_SERVICE_START",
            _ => null,
        };
    }

    /// <summary>Stores <paramref name="level"/> on a right's or family's row, as Dataverse holds it.</summary>
    internal static void Store(Entity row, Level level)
    {
        row["sprk_renewalinstruction"] = level.Code is { } code ? new OptionSetValue((int)Stored[code]) : null;
        row["sprk_renewalinstructionfromperiod"] = level.FromPeriod;
        row["sprk_renewalservicestartdate"] = level.ServiceStartDate?.ToDateTime(TimeOnly.MinValue);
    }

    private static string FilePath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api", "Program.cs")))
                return Path.Combine(dir.FullName, "tests", "fixtures", "ip-renewal-instruction-levels", "cases.json");
        }

        throw new InvalidOperationException($"No repository root above '{AppContext.BaseDirectory}'.");
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex KebabCase();
}
