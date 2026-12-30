using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Spaarke.Rules.Cli.Drafts;

/// <summary>
/// The account of an assembly (task 213): every draft rule, included or left out with its reason and findings, counted per
/// jurisdiction, per IP type and per rule type; the draft catalogs, the widened Action scopes and the draft signal maps. Written as
/// <c>coverage.json</c> (the machine-readable account) and <c>coverage.md</c> (the same, for a reader). Deterministic: no clock, no
/// machine path, ordinal order, LF line ends. A rule with several IP types counts once under each of them in the IP type tables.
/// </summary>
internal static class CoverageReport
{
    /// <summary>The report format id written into <c>coverage.json</c>.</summary>
    public const string Format = "spaarke.rules.release-coverage/1";

    /// <summary>Writes both files into <paramref name="folder"/>.</summary>
    public static void Write(AssemblyResult result, string folder, string releaseLabel)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "coverage.json"), Json(result, releaseLabel));
        File.WriteAllText(Path.Combine(folder, "coverage.md"), Markdown(result, releaseLabel), new UTF8Encoding(false));
    }

    internal static byte[] Json(AssemblyResult result, string releaseLabel)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("format", Format);
            w.WriteString("release", releaseLabel);
            w.WriteNumber("curatedRules", result.CuratedRules);
            w.WriteStartObject("drafts");
            w.WriteNumber("total", result.Drafts.Count);
            w.WriteNumber("included", result.Drafts.Count(d => d.Included));
            w.WriteNumber("excluded", result.Drafts.Count(d => !d.Included));
            w.WriteEndObject();
            w.WriteStartObject("excludedByReason");
            foreach (var group in result.Drafts.Where(d => !d.Included).GroupBy(d => d.Reason!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                w.WriteNumber(group.Key, group.Count());
            }

            w.WriteEndObject();
            Counts(w, "byJurisdiction", "jurisdiction", ByJurisdiction(result));
            Counts(w, "byIpType", "ipType", ByIpType(result));
            Counts(w, "byRuleType", "ruleType", Group(result, d => [d.RuleType]));
            w.WriteStartArray("byJurisdictionAndIpType");
            foreach (var row in Group(result, d => d.IpTypes.Select(t => d.Jurisdiction + "|" + t)))
            {
                var parts = row.Key.Split('|');
                w.WriteStartObject();
                w.WriteString("jurisdiction", parts[0]);
                w.WriteString("ipType", parts.Length > 1 ? parts[1] : string.Empty);
                w.WriteNumber("included", row.Included);
                w.WriteNumber("excluded", row.Excluded);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartObject("warnings");
            foreach (var (code, count) in result.WarningCounts)
            {
                w.WriteNumber(code, count);
            }

            w.WriteEndObject();
            w.WriteStartArray("catalogs");
            foreach (var c in result.Catalogs)
            {
                w.WriteStartObject();
                w.WriteString("source", "drafts/" + c.Source);
                w.WriteNumber("entries", c.Entries);
                w.WriteNumber("kept", c.Kept);
                w.WriteNumber("droppedAsCurated", c.DroppedAsCurated);
                Optional(w, "releasePath", c.ReleasePath);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("scopeWidenings");
            foreach (var s in result.Widenings)
            {
                w.WriteStartObject();
                w.WriteString("catalog", s.Catalog);
                w.WriteString("code", s.Code);
                Strings(w, "officesAdded", s.OfficesAdded);
                Strings(w, "ipTypesAdded", s.IpTypesAdded);
                w.WriteNumber("draftRules", s.Rules);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("signalMaps");
            foreach (var m in result.SignalMaps)
            {
                w.WriteStartObject();
                w.WriteString("source", "drafts/" + m.Source);
                w.WriteNumber("entries", m.Entries);
                w.WriteBoolean("included", m.Included);
                Optional(w, "releasePath", m.ReleasePath);
                Optional(w, "reason", m.Reason);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("rules");
            foreach (var d in result.Drafts)
            {
                w.WriteStartObject();
                w.WriteString("source", "drafts/" + d.Source);
                w.WriteString("ruleKey", d.RuleKey);
                w.WriteString("jurisdiction", d.Jurisdiction);
                Strings(w, "ipTypes", d.IpTypes);
                w.WriteString("ruleType", d.RuleType);
                w.WriteBoolean("included", d.Included);
                Optional(w, "releasePath", d.ReleasePath);
                Optional(w, "reason", d.Reason);
                Optional(w, "detail", d.Detail);
                if (d.Findings.Count > 0)
                {
                    Strings(w, "findings", d.Findings);
                }

                if (d.Warnings.Count > 0)
                {
                    Strings(w, "warnings", d.Warnings);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            Strings(w, "otherWarnings", result.OtherWarnings);
            w.WriteStartObject("openDoubts");
            foreach (var (key, question) in result.OpenDoubts.OrderBy(d => d.Key, StringComparer.Ordinal))
            {
                w.WriteString(key, question);
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    internal static string Markdown(AssemblyResult result, string releaseLabel)
    {
        var included = result.Drafts.Count(d => d.Included);
        List<string> lines =
        [
            "# Coverage of release " + releaseLabel,
            string.Empty,
            "> **Draft - not counsel-verified.** Generated by `Spaarke.Rules.Cli assemble` (task 213). Every migrated draft of task 203 is listed in",
            "> `coverage.json` as included or excluded, with the reason; this page gives the counts. A rule with several IP types counts once under each.",
            string.Empty,
            "## Totals",
            string.Empty,
            "| Item | Count |",
            "|---|---|",
            "| Curated rules (content/docketing/rules) | " + N(result.CuratedRules) + " |",
            "| Draft rules read (drafts/rules, drafts/spike, drafts/_deferred) | " + N(result.Drafts.Count) + " |",
            "| Draft rules included | " + N(included) + " |",
            "| Draft rules excluded | " + N(result.Drafts.Count - included) + " |",
            "| Rules in the release | " + N(result.CuratedRules + included) + " |",
            string.Empty,
            "## Rules with an open question for a patent attorney (" + N(result.OpenDoubts.Count) + ")",
            string.Empty,
            .. result.OpenDoubts.Count == 0 ? ["None."] : result.OpenDoubts.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => "- `" + d.Key + "`: " + d.Value),
            string.Empty,
            "## Excluded, by reason",
            string.Empty,
            "| Reason | Drafts | Meaning |",
            "|---|---|---|",
        ];
        foreach (var group in result.Drafts.Where(d => !d.Included).GroupBy(d => d.Reason!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            lines.Add("| `" + group.Key + "` | " + N(group.Count()) + " | " + Meaning(group.Key) + " |");
        }

        lines.Add(string.Empty);
        lines.Add("## By jurisdiction");
        lines.Add(string.Empty);
        lines.Add("`MULTI` holds rules over several offices, `ANY` rules over any office (task 203 layout).");
        lines.Add(string.Empty);
        Table(lines, "Jurisdiction", ByJurisdiction(result).OrderByDescending(r => r.Included).ThenBy(r => r.Key, StringComparer.Ordinal));
        lines.Add("## By IP type");
        lines.Add(string.Empty);
        Table(lines, "IP type", ByIpType(result));
        lines.Add("## By rule type");
        lines.Add(string.Empty);
        Table(lines, "Rule type", Group(result, d => [d.RuleType]));

        lines.Add("## Draft catalogs");
        lines.Add(string.Empty);
        lines.Add("An entry the curated catalogs already define is dropped from the draft copy: the curated definition wins.");
        lines.Add(string.Empty);
        lines.Add("| Draft catalog | Entries | Kept | Dropped (curated) | In the release as |");
        lines.Add("|---|---|---|---|---|");
        foreach (var c in result.Catalogs)
        {
            lines.Add("| drafts/" + c.Source + " | " + N(c.Entries) + " | " + N(c.Kept) + " | " + N(c.DroppedAsCurated) + " | " + (c.ReleasePath ?? "not written (every entry is curated)") + " |");
        }

        lines.Add(string.Empty);
        lines.Add("## Action types widened");
        lines.Add(string.Empty);
        lines.Add("An Action type a draft rule triggers on is allowed at that rule's offices and IP types where its definition did not reach them; the rule itself is unchanged.");
        lines.Add(string.Empty);
        lines.Add("| Catalog | Action type | Draft rules | Offices added | IP types added |");
        lines.Add("|---|---|---|---|---|");
        foreach (var s in result.Widenings)
        {
            lines.Add("| " + s.Catalog + " | `" + s.Code + "` | " + N(s.Rules) + " | " + List(s.OfficesAdded) + " | " + List(s.IpTypesAdded) + " |");
        }

        lines.Add(string.Empty);
        lines.Add("## Draft signal maps");
        lines.Add(string.Empty);
        lines.Add("| Draft map | Entries | Included | Why not |");
        lines.Add("|---|---|---|---|");
        foreach (var m in result.SignalMaps)
        {
            lines.Add("| drafts/" + m.Source + " | " + N(m.Entries) + " | " + (m.Included ? "yes, as " + m.ReleasePath : "no") + " | " + (m.Reason ?? string.Empty) + " |");
        }

        lines.Add(string.Empty);
        lines.Add("## Warnings in the assembled release");
        lines.Add(string.Empty);
        lines.Add("Validator (publish stage, `--allow-uncited-drafts`) and static analysis (load stage) warnings, by code. RV026 is the missing citation of a migrated draft.");
        lines.Add(string.Empty);
        lines.Add("| Code | Warnings |");
        lines.Add("|---|---|");
        foreach (var (code, count) in result.WarningCounts)
        {
            lines.Add("| " + code + " | " + N(count) + " |");
        }

        lines.Add(string.Empty);
        WarningsPerRule(lines, result);
        lines.Add("## Excluded drafts");
        lines.Add(string.Empty);
        foreach (var group in result.Drafts.Where(d => !d.Included).GroupBy(d => d.Reason!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            lines.Add("### `" + group.Key + "` (" + N(group.Count()) + ")");
            lines.Add(string.Empty);
            foreach (var d in group)
            {
                lines.Add("- drafts/" + d.Source + (d.RuleKey.Length > 0 ? " (" + d.RuleKey + ")" : string.Empty) + ": " + d.Detail);
                foreach (var finding in d.Findings)
                {
                    lines.Add("  - `" + finding.Replace("`", "'", StringComparison.Ordinal) + "`");
                }
            }

            lines.Add(string.Empty);
        }

        return string.Join("\n", lines).TrimEnd('\n') + "\n";
    }

    /// <summary>
    /// Every warning left on an included draft, per rule (task 213 review F2). A draft whose only warning is the missing citation
    /// (RV026, every migrated draft) is named under its jurisdiction; every other draft with a warning is listed with all of them.
    /// <c>coverage.json</c> carries the same warnings on each rule entry (<c>warnings</c>) and the rest in <c>otherWarnings</c>.
    /// </summary>
    private static void WarningsPerRule(List<string> lines, AssemblyResult result)
    {
        var withWarnings = result.Drafts.Where(d => d.Included && d.Warnings.Count > 0).ToList();
        var citationOnly = withWarnings.Where(d => d.Warnings.All(IsCitation)).ToList();
        var other = withWarnings.Where(d => !d.Warnings.All(IsCitation)).ToList();
        lines.Add("## Warnings on included drafts, per rule");
        lines.Add(string.Empty);
        lines.Add("No warning code leaves a draft out: a warning on one part of a rule (for example SA104, one member can never start) leaves its other parts planning, so the rule stays in and the warning is listed here. " +
            N(withWarnings.Count) + " included drafts carry a warning; " + N(other.Count) + " carry one other than the missing citation.");
        lines.Add(string.Empty);
        lines.Add("### Warnings other than the missing citation (" + N(other.Count) + ")");
        lines.Add(string.Empty);
        if (other.Count == 0)
        {
            lines.Add("None.");
        }
        foreach (var d in other)
        {
            lines.Add("- " + d.RuleKey + " (drafts/" + d.Source + ")");
            foreach (var warning in d.Warnings)
            {
                lines.Add("  - `" + warning.Replace("`", "'", StringComparison.Ordinal) + "`");
            }
        }

        lines.Add(string.Empty);
        lines.Add("### Only the missing citation, RV026 (" + N(citationOnly.Count) + "), by jurisdiction");
        lines.Add(string.Empty);
        foreach (var group in citationOnly.GroupBy(d => d.Jurisdiction, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            lines.Add("- " + group.Key + " (" + N(group.Count()) + "): " + string.Join(", ", group.Select(d => d.RuleKey)));
        }

        lines.Add(string.Empty);
        lines.Add("### Warnings not on a draft rule (" + N(result.OtherWarnings.Count) + ")");
        lines.Add(string.Empty);
        lines.Add("Catalog entries no rule uses (SA113, SA114) and other findings on catalogs, maps or curated content; each is in `coverage.json` (`otherWarnings`).");
        lines.Add(string.Empty);
        lines.Add("| Code | Source | Warnings |");
        lines.Add("|---|---|---|");
        foreach (var group in result.OtherWarnings.Select(Split).GroupBy(p => (p.Code, p.Source)).OrderBy(g => g.Key.Code, StringComparer.Ordinal).ThenBy(g => g.Key.Source, StringComparer.Ordinal))
        {
            lines.Add("| " + group.Key.Code + " | " + group.Key.Source + " | " + N(group.Count()) + " |");
        }

        lines.Add(string.Empty);
    }

    private static bool IsCitation(string warning) => warning.StartsWith("warning RV026 ", StringComparison.Ordinal);

    // "warning {code} {source}#{pointer}: {message}" (CliFinding.ToString).
    private static (string Code, string Source) Split(string warning)
    {
        var parts = warning.Split(' ', 3);
        var location = parts.Length > 2 ? parts[2] : string.Empty;
        var hash = location.IndexOf('#', StringComparison.Ordinal);
        return (parts.Length > 1 ? parts[1] : string.Empty, hash > 0 ? location[..hash] : "-");
    }

    private static string Meaning(string reason) => reason switch
    {
        DraftReasons.Superseded => "every legacy rule it came from is covered by a curated rule (tasks 205-208 promoted it)",
        DraftReasons.Deferred => "held by task 203 under `_deferred/` (U-14; owner question Q-203-3)",
        DraftReasons.Withheld => "listed in `drafts/withheld.json`: known to be wrong, left out until its correction is confirmed",
        DraftReasons.Duplicate => "rule key or release path already taken",
        DraftReasons.Unparsable => "the file does not parse as a rule",
        DraftReasons.Findings => "an error from the validator or the static analysis in the assembled release (listed below)",
        _ => reason,
    };

    private sealed record Row(string Key, int Included, int Excluded);

    private static List<Row> ByJurisdiction(AssemblyResult result) => Group(result, d => [d.Jurisdiction]);

    private static List<Row> ByIpType(AssemblyResult result) => Group(result, d => d.IpTypes);

    private static List<Row> Group(AssemblyResult result, Func<DraftOutcome, IEnumerable<string>> keys) =>
        result.Drafts
            .SelectMany(d => keys(d).Select(k => (Key: k, d.Included)))
            .GroupBy(p => p.Key, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new Row(g.Key, g.Count(p => p.Included), g.Count(p => !p.Included)))
            .ToList();

    private static void Counts(Utf8JsonWriter w, string name, string keyName, IEnumerable<Row> rows)
    {
        w.WriteStartArray(name);
        foreach (var row in rows)
        {
            w.WriteStartObject();
            w.WriteString(keyName, row.Key);
            w.WriteNumber("included", row.Included);
            w.WriteNumber("excluded", row.Excluded);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void Table(List<string> lines, string head, IEnumerable<Row> rows)
    {
        lines.Add("| " + head + " | Included | Excluded |");
        lines.Add("|---|---|---|");
        foreach (var row in rows)
        {
            lines.Add("| " + row.Key + " | " + N(row.Included) + " | " + N(row.Excluded) + " |");
        }

        lines.Add(string.Empty);
    }

    private static void Optional(Utf8JsonWriter w, string name, string? value)
    {
        if (value is not null)
        {
            w.WriteString(name, value);
        }
    }

    private static void Strings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var value in values)
        {
            w.WriteStringValue(value);
        }

        w.WriteEndArray();
    }

    private static string List(IReadOnlyList<string> values) => values.Count == 0 ? "-" : string.Join(", ", values);

    private static string N(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
