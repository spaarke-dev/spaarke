using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Spaarke.Rules.Validation;
using Xunit;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>
/// CM-2 parity: the release check (RV112, RV114) and the resolver answer the same question about two overlapping signal-map entries.
/// Each scenario loads a small signal map, runs it through <see cref="ContentReleaseValidator"/> and through a
/// <see cref="SignalMapResolver"/> with a probe signal, and expects: RV112 (error) exactly when the resolver says ambiguous (red),
/// RV114 (warning) when it settles the overlap by steps 3 to 6 or the entries are interchangeable, nothing when steps 1 and 2 (or no
/// shared signal) decide. The resolver and the check share <c>SignalEntryRules</c>, <c>SignalRank</c> and <c>SignalOverlap</c>.
/// </summary>
public class SignalMapOverlapParityTests
{
    private static readonly LocalDate Day = new(2026, 3, 24);

    /// <summary>One scenario: the entries of a map, the probe signal, and what both the check and the resolver must say.</summary>
    public sealed record Scenario(
        string Name,
        JsonObject[] Entries,
        SignalInput Probe,
        bool Rv112,
        int Rv114,
        bool Ambiguous,
        string? Winner);

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in Scenarios())
        {
            data.Add(scenario.Name);
        }

        return data;
    }

    [Theory(DisplayName = "CM-2 parity: the release check and the resolver agree on every overlap")]
    [MemberData(nameof(Names))]
    public void CheckAndResolverAgree(string name)
    {
        var scenario = Scenarios().Single(s => s.Name == name);
        var map = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["signalMapId"] = "US-PAT",
            ["assurance"] = "authored-draft",
            ["entries"] = new JsonArray(scenario.Entries.Select(e => (JsonNode)e.DeepClone()).ToArray()),
        };

        var report = ContentReleaseValidator.CheckSignalMap(ReleaseCases.CatalogFor(map), ReleaseCases.LoadMap(map), "signal-map.json");
        var resolution = new SignalMapResolver([ReleaseCases.LoadMap(map)]).Resolve(scenario.Probe);

        Assert.Equal(scenario.Ambiguous, resolution.IsAmbiguous);
        Assert.Equal(scenario.Winner, resolution.Entry?.Id);
        Assert.Equal(scenario.Rv112 ? 1 : 0, report.Of(DiagnosticCodes.SignalMapConflict).Count());
        Assert.Equal(scenario.Rv114, report.Of(DiagnosticCodes.SignalMapDuplicate).Count());
        Assert.All(report.Of(DiagnosticCodes.SignalMapConflict), d => Assert.Equal(ContentSeverity.Error, d.Severity));
        Assert.All(report.Of(DiagnosticCodes.SignalMapDuplicate), d => Assert.Equal(ContentSeverity.Warning, d.Severity));
        if (scenario.Ambiguous)
        {
            Assert.Equal(SignalMapTrust.Red, resolution.Trust);
            Assert.NotEmpty(resolution.AlternativeEntryIds);
        }
    }

    [Fact(DisplayName = "CM-2 parity: every scenario name is unique")]
    public void ScenarioNamesAreUnique() =>
        Assert.Equal(Scenarios().Count, Scenarios().Select(s => s.Name).Distinct(StringComparer.Ordinal).Count());

    private static SignalInput Code(string code, string office = "US", string? filing = null) =>
        new(office, Day, FilingTypeCode: filing, Code: code);

    private static SignalInput Title(string title) => new("US", Day, Title: title);

    private static IReadOnlyList<Scenario> Scenarios() =>
    [
        new("curly apostrophe: exact title and phrase title with typographic apostrophe",
            [
                Entry("US-PAT-0001", "titlePhrase", "titlePhrase", "exact", "Applicant's Response", "US.PAT.X"),
                Entry("US-PAT-0002", "titlePhrase", "titlePhrase", "phrase", "Applicant’s Response", "US.PAT.Y"),
            ],
            Title("applicant's   response"), true, 0, true, "US-PAT-0001"),

        new("zero-width character and dash folding in a title",
            [
                Entry("US-PAT-0001", "titlePhrase", "titlePhrase", "phrase", "Notice of Abandonment – Final", "US.PAT.X"),
                Entry("US-PAT-0002", "titlePhrase", "titlePhrase", "exact", "Notice of ​Abandonment - Final", "US.PAT.Y"),
            ],
            Title("NOTICE OF ABANDONMENT - FINAL"), true, 0, true, "US-PAT-0001"),

        new("same Action, different base date (mailDate against notification fiction)",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", baseDate: "notificationFiction", fiction: "EPO.R126"),
            ],
            Code("CTNF"), true, 0, true, "US-PAT-0001"),

        new("same Action, different fiction",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", baseDate: "notificationFiction", fiction: "EPO.R126"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", baseDate: "notificationFiction", fiction: "EPO.R127"),
            ],
            Code("CTNF"), true, 0, true, "US-PAT-0001"),

        new("same Action, different extracted facts",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", facts: [("mailDate", "mailDate")]),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", facts: [("mailDate", "documentDate")]),
            ],
            Code("CTNF"), true, 0, true, "US-PAT-0001"),

        new("same Action, different trust cap",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", trust: "yellow"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", trust: "green"),
            ],
            Code("CTNF"), true, 0, true, "US-PAT-0001"),

        new("same Action, same effect: a redundant copy, not ambiguous",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", facts: [("mailDate", "mailDate")]),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "CTNF", "US.PAT.NONFINAL", facts: [("mailDate", "mailDate")]),
            ],
            Code("CTNF"), false, 1, false, "US-PAT-0001"),

        new("different Actions, both name the same office",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "ACPA", "US.PAT.X", offices: ["US"]),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "ACPA", "US.PAT.Y", offices: ["US"]),
            ],
            Code("ACPA"), true, 0, true, "US-PAT-0001"),

        new("ANY office against a named office: the named office wins (step 4)",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "X", "ANY.ACTION", offices: ["ANY"]),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "X", "US.ACTION", offices: ["US"]),
            ],
            Code("X"), false, 1, false, "US-PAT-0002"),

        new("a named office and ANY in the other entry's list tie for an office that is not named",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "X", "A.ACTION", offices: ["ANY"]),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "X", "B.ACTION", offices: ["US", "ANY"]),
            ],
            Code("X", office: "KR"), true, 0, true, "US-PAT-0001"),

        new("filing-type-restricted entry against an unrestricted one (step 5)",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "X", "A.GENERAL"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "X", "UTILITY.ONLY", filingTypes: ["US-UTILITY"]),
            ],
            Code("X", filing: "US-UTILITY"), false, 1, false, "US-PAT-0002"),

        new("filing-type-restricted entries with no filing type in common do not overlap",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "X", "UTILITY.ONLY", filingTypes: ["US-UTILITY"]),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "X", "DESIGN.ONLY", filingTypes: ["US-DESIGN"]),
            ],
            Code("X", filing: "US-DESIGN"), false, 0, false, "US-PAT-0002"),

        new("newer edition against an older one (step 6)",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "X", "A.OLD", from: "1900-01-01"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "X", "A.NEW", from: "2015-06-01"),
            ],
            Code("X"), false, 1, false, "US-PAT-0002"),

        new("longer code prefix against a shorter one (step 3)",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "prefix", "AB", "A.SHORT"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "prefix", "ABC", "A.LONG"),
            ],
            Code("ABCD"), false, 1, false, "US-PAT-0002"),

        new("prefix entries that share a prefix of equal length and differ in Action are ambiguous",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "prefix", "AB", "A.ONE"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "prefix", "AB", "A.TWO"),
            ],
            Code("ABC"), true, 0, true, "US-PAT-0001"),

        new("exact entry against a prefix entry: confidence decides (step 2), nothing reported",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "prefix", "AB", "A.PREFIX"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "ABC", "A.EXACT"),
            ],
            Code("ABC"), false, 0, false, "US-PAT-0002"),

        new("a code beats a title for one signal: different fields, nothing reported",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "NOA", "FROM.CODE"),
                Entry("US-PAT-0002", "titlePhrase", "titlePhrase", "phrase", "NOA", "FROM.TITLE"),
            ],
            new SignalInput("US", Day, Code: "NOA", Title: "NOA"), false, 0, false, "US-PAT-0001"),

        new("another office: no shared signal",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "X", "US.ACTION", offices: ["US"]),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "X", "EP.ACTION", offices: ["EP"]),
            ],
            Code("X", office: "EP"), false, 0, false, "US-PAT-0002"),

        new("effective windows that do not meet: no shared signal",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "X", "A.OLD", from: "1990-01-01", to: "1999-12-31"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "X", "A.NEW", from: "2000-01-01"),
            ],
            Code("X"), false, 0, false, "US-PAT-0002"),

        new("different sources: a signal that names no source reads both",
            [
                Entry("US-PAT-0001", "ifwDocumentCode", "structuredCode", "exact", "X", "A.ONE", source: "USPTO_PATENTS"),
                Entry("US-PAT-0002", "ifwDocumentCode", "structuredCode", "exact", "X", "A.TWO", source: "USPTO_PATENTS_ALT"),
            ],
            Code("X"), true, 0, true, "US-PAT-0001"),
    ];

    private static JsonObject Entry(
        string id,
        string kind,
        string precedence,
        string mode,
        string value,
        string action,
        string[]? offices = null,
        string[]? filingTypes = null,
        string from = "2000-01-01",
        string? to = null,
        string baseDate = "mailDate",
        string? fiction = null,
        string trust = "yellow",
        (string Name, string From)[]? facts = null,
        string source = "USPTO_PATENTS")
    {
        var scope = new JsonObject
        {
            ["offices"] = new JsonArray((offices ?? ["US"]).Select(o => (JsonNode)JsonValue.Create(o)!).ToArray()),
            ["ipTypes"] = new JsonArray("PATENT"),
        };
        if (filingTypes is not null)
        {
            scope["filingTypeCodes"] = new JsonArray(filingTypes.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray());
        }

        var effective = new JsonObject { ["from"] = from };
        if (to is not null)
        {
            effective["to"] = to;
        }

        var entry = new JsonObject
        {
            ["id"] = id,
            ["source"] = source,
            ["signalKind"] = kind,
            ["precedence"] = precedence,
            ["matchMode"] = mode,
            ["value"] = value,
            ["scope"] = scope,
            ["effective"] = effective,
            ["actionTypeCode"] = action,
            ["baseDate"] = baseDate,
            ["maxTrust"] = trust,
        };
        if (fiction is not null)
        {
            entry["fiction"] = fiction;
        }

        if (facts is not null)
        {
            entry["facts"] = new JsonArray(facts.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["from"] = f.From }).ToArray());
        }

        return entry;
    }
}
