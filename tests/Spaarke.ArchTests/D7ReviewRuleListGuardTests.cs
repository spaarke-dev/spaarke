using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// D7-4 (owner, 2026-12-04; platform model §5.1): the NDA review skill (standalone edition) and the server's NDA review prompts
/// (connected edition) follow one list of review rules, <c>src/accelerators/core/shared-references/nda-review-rules.md</c>.
/// <para>
/// The guard fails when a text no longer states a listed rule (the words the list quotes are gone), and when a text has a part that
/// the list does not account for: a paragraph or bullet of the skill's "Evaluate" and "Plan edits" steps, or one entry of a prompt's
/// <c>instruction.constraints</c>. The prompts are read twice: from the action file and from the seed row the environments get.
/// </para>
/// <para>
/// Limits: it compares words, not meaning, so a sentence added to a part that already states a listed rule is not noticed.
/// It never reads evaluation answer keys.
/// </para>
/// Content owners: intake-pipeline-r1 (the prompts), spaarke-legal-ai-accelerator-r1 (the skill text). Check owner:
/// spaarke-ai-platform-consolidation-r1 (design Phase 2b, D7-4). Enforced by: this test (Stop hook and CI).
/// </summary>
public sealed class D7ReviewRuleListGuardTests
{
    private const string ListPath = "src/accelerators/core/shared-references/nda-review-rules.md";
    private const string SkillFolder = "src/accelerators/practices/nda/skills/spaarke-nda-review/";
    private const string ActionFolder = "infra/dataverse/actions/";
    private const string ActionSeed = "scripts/seed-data/ai-content/sprk_analysisaction.json";
    private const string Conflicts = "conflicts: ";
    private const int MinReasonLength = 20;

    private static readonly string RepoRoot = FindRepoRoot();

    private static readonly string[] Surfaces = ["Skill", "Plan", "Replan"];

    /// <summary>The files a <c>Skill</c> quote may name.</summary>
    private static readonly Dictionary<string, string> SkillFiles = new(StringComparer.Ordinal)
    {
        ["SKILL.md"] = SkillFolder + "SKILL.md",
        ["comment-library.md"] = SkillFolder + "references/comment-library.md",
        ["guardrails.md"] = "src/accelerators/core/shared-references/guardrails.md",
        ["standards-protocol.md"] = "src/accelerators/core/shared-references/standards-protocol.md",
    };

    /// <summary>
    /// Rules a text is known not to state, or to contradict: "rule id | surface" to the reason, which names what has to happen first. Shrink-only: an
    /// entry whose text now states the rule fails.
    /// </summary>
    internal static readonly Dictionary<string, string> KnownGaps = new(StringComparer.Ordinal)
    {
        ["nda.review.fallback-passes | Plan"] =
            "Owner decision C2 (2026-12-25): the server accepts a clause at the Fallback. Intake corrects the prompt in its prompt PR.",
        ["nda.review.governing-law-state | Skill"] =
            "Owner decision relayed by intake-pipeline-r1, 2026-12-25 (home state only). The skill allows the home state only under the If missing line; the accelerator adds the Preferred line.",
        ["nda.review.governing-law-state | Plan"] =
            "Owner decision relayed by intake-pipeline-r1, 2026-12-25 (home state only). The prompt takes any state the draft names; intake corrects it in its prompt PR.",
        ["nda.review.governing-law-state | Replan"] =
            "Owner decision relayed by intake-pipeline-r1, 2026-12-25 (home state only). The prompt takes any state the draft names; intake corrects it in its prompt PR.",
        ["nda.review.no-outside-authority | Replan"] =
            "Agreed gap (intake, 2026-12-24): intake adds the wording to the re-plan prompt in its own prompt PR.",
        ["nda.review.no-clause-by-design | Skill"] =
            "Agreed gap (accelerator, 2026-12-27): the accelerator adds the wording to the skill in its own PR.",
        ["nda.review.no-repeated-wording | Plan"] =
            "Agreed gap (intake, 2026-12-24): intake adds the wording to the prompt in its own prompt PR.",
        ["nda.review.no-repeated-wording | Replan"] =
            "Agreed gap (intake, 2026-12-24): intake adds the wording to the prompt in its own prompt PR.",
        ["nda.review.drafted-wording-flagged | Plan"] =
            "Agreed gap (intake, 2026-12-24): intake adds the wording to the prompt in its own prompt PR.",
        ["nda.review.drafted-wording-flagged | Replan"] =
            "Agreed gap (intake, 2026-12-24): intake adds the wording to the prompt in its own prompt PR.",
        ["nda.review.business-confirmations | Plan"] =
            "Agreed gap (intake, 2026-12-24): intake adds the wording to the prompt in its own prompt PR.",
        ["nda.review.house-positions | Plan"] =
            "Intake r2 scope: the server does not receive the attorney's house positions yet.",
    };

    internal sealed record Rule(string Id, IReadOnlyDictionary<string, string> Fields);

    internal sealed record OneSided(string Surface, string Opening, string Reason);

    internal sealed record RuleList(IReadOnlyList<Rule> Rules, IReadOnlyList<OneSided> OneSided, IReadOnlyList<string> Errors);

    /// <summary>One text to check: its files (a prompt has one, named "") and the parts the list must account for.</summary>
    internal sealed record SurfaceText(string Surface, string Label, IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> Parts);

    private static readonly Regex Heading = new(@"^## rule: (?<id>[a-z]+(\.[a-z0-9-]+)+)$", RegexOptions.Compiled);
    private static readonly Regex Field = new(@"^(?<name>Rule|Skill|Plan|Replan): (?<value>.+)$", RegexOptions.Compiled);
    private static readonly Regex Side = new(@"^- (?<surface>Skill|Plan|Replan): ""(?<opening>.+)"" \| (?<reason>.+)$", RegexOptions.Compiled);
    private static readonly Regex Quote = new(@"^(?:(?<file>[a-z-]+\.md|SKILL\.md) )?""(?<text>.+)""$", RegexOptions.Compiled);

    internal static RuleList ReadList(string markdown)
    {
        var rules = new List<Rule>();
        var sides = new List<OneSided>();
        var errors = new List<string>();
        Dictionary<string, string>? fields = null;
        var inSides = false;

        foreach (var raw in Lines(markdown))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                fields = null;
                inSides = line == "## one side only";
                if (Heading.Match(line) is { Success: true } h)
                {
                    fields = new Dictionary<string, string>(StringComparer.Ordinal);
                    rules.Add(new Rule(h.Groups["id"].Value, fields));
                }
                else if (!inSides)
                {
                    errors.Add($"unreadable heading: {line}");
                }
            }
            else if (fields is not null && line.Length > 0)
            {
                if (Field.Match(line) is not { Success: true } f || !fields.TryAdd(f.Groups["name"].Value, f.Groups["value"].Value))
                {
                    errors.Add($"{rules[^1].Id}: unreadable or repeated line: {line}");
                }
            }
            else if (inSides && line.StartsWith('-'))
            {
                if (Side.Match(line) is { Success: true } s)
                {
                    sides.Add(new OneSided(s.Groups["surface"].Value, s.Groups["opening"].Value, s.Groups["reason"].Value));
                }
                else
                {
                    errors.Add($"one side only: unreadable line: {line}");
                }
            }
        }

        errors.AddRange(rules.GroupBy(r => r.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"{g.Key}: listed twice"));
        errors.AddRange(rules.SelectMany(r => Surfaces.Prepend("Rule").Where(n => !r.Fields.ContainsKey(n)).Select(n => $"{r.Id}: no {n} line")));
        return new RuleList(rules, sides, errors);
    }

    /// <summary>Every D7-4 problem; empty when the texts and the list agree.</summary>
    internal static List<string> Check(RuleList list, IReadOnlyList<SurfaceText> texts, IReadOnlyDictionary<string, string> gaps)
    {
        var problems = new List<string>(list.Errors);
        var declaredMissing = new HashSet<string>(StringComparer.Ordinal);

        problems.AddRange(gaps.Where(g => g.Value.Trim().Length < MinReasonLength).Select(g => $"{g.Key}: the baseline entry has no real reason"));
        problems.AddRange(list.OneSided.Where(o => o.Reason.Trim().Length < MinReasonLength)
            .Select(o => $"one side only, {o.Surface} \"{o.Opening}\": no real reason"));

        foreach (var text in texts)
        {
            var quotes = new List<string>();
            foreach (var rule in list.Rules)
            {
                if (!rule.Fields.TryGetValue(text.Surface, out var value))
                {
                    continue; // reported by ReadList
                }

                var key = $"{rule.Id} | {text.Surface}";
                var conflicts = value.StartsWith(Conflicts, StringComparison.Ordinal);
                if (value == "missing" || conflicts)
                {
                    declaredMissing.Add(key);
                    if (!gaps.ContainsKey(key))
                    {
                        problems.Add($"{key}: the list says this text does not state the rule, and no baseline entry accepts that");
                    }

                    if (conflicts && (Quote.Match(value[Conflicts.Length..]) is not { Success: true } c
                        || !text.Files.TryGetValue(c.Groups["file"].Value, out var other)
                        || !other.Contains(Squash(c.Groups["text"].Value), StringComparison.Ordinal)))
                    {
                        problems.Add($"{key}: {text.Label} does not contain the conflicting words the list quotes; correct the entry");
                    }
                }
                else if (value.StartsWith("n/a: ", StringComparison.Ordinal))
                {
                    if (value.Length - 5 < MinReasonLength)
                    {
                        problems.Add($"{key}: n/a without a real reason");
                    }
                }
                else if (Quote.Match(value) is not { Success: true } q || !text.Files.TryGetValue(q.Groups["file"].Value, out var body))
                {
                    problems.Add($"{key}: expected {(text.Surface == "Skill" ? "<file>.md " : string.Empty)}\"quoted words\", missing, conflicts: \"words\", or n/a: <reason>");
                }
                else if (!body.Contains(Squash(q.Groups["text"].Value), StringComparison.Ordinal))
                {
                    problems.Add($"{key}: {text.Label} no longer states \"{q.Groups["text"].Value}\"");
                }
                else
                {
                    quotes.Add(Squash(q.Groups["text"].Value));
                }
            }

            var openings = list.OneSided.Where(o => o.Surface == text.Surface).Select(o => Squash(o.Opening)).ToList();
            problems.AddRange(text.Parts
                .Where(p => !quotes.Any(q => p.Contains(q, StringComparison.Ordinal)) && !openings.Any(o => p.StartsWith(o, StringComparison.Ordinal)))
                .Select(p => $"{text.Label}: a part the list does not account for: \"{(p.Length <= 120 ? p : p[..117] + "...")}\""));
            problems.AddRange(openings.Where(o => !text.Parts.Any(p => p.StartsWith(o, StringComparison.Ordinal)))
                .Select(o => $"{text.Label}: no part starts with the one-side-only entry \"{o}\"; delete or correct it"));
        }

        problems.AddRange(gaps.Keys.Where(k => !declaredMissing.Contains(k))
            .Select(k => $"{k}: stale baseline entry, the list no longer says missing or conflicts; delete it"));
        return problems;
    }

    [Fact(DisplayName = "D7-4: the NDA review skill and the server's NDA review prompts state the same review rules")]
    public void SkillAndServerPromptsFollowTheRuleList()
    {
        var problems = Check(ReadList(Read(ListPath)), RealTexts(), KnownGaps);
        Assert.True(
            problems.Count == 0,
            $"D7-4: the two editions of the NDA review must follow one list of rules ({ListPath}). When you change a review rule, change " +
            "it in both texts and the list, after a shared-change notice (projects/spaarke-ai-platform-consolidation-r1/coordination/README.md). " +
            "Owners: the prompts, intake-pipeline-r1; the skill text, spaarke-legal-ai-accelerator-r1. Problems:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "D7-4 must-fire on the real texts: removing any quoted rule from any text is reported with its id and surface")]
    public void RemovingAnyRealRuleIsReported()
    {
        var list = ReadList(Read(ListPath));
        var proven = 0;
        foreach (var text in RealTexts())
        {
            foreach (var rule in list.Rules)
            {
                if (Quote.Match(rule.Fields[text.Surface]) is not { Success: true } q)
                {
                    continue;
                }

                var file = q.Groups["file"].Value;
                var without = new Dictionary<string, string>(text.Files, StringComparer.Ordinal)
                {
                    [file] = text.Files[file].Replace(Squash(q.Groups["text"].Value), "(removed)", StringComparison.Ordinal),
                };
                Assert.Contains(
                    Check(list, [text with { Files = without }], KnownGaps),
                    p => p.StartsWith($"{rule.Id} | {text.Surface}: ", StringComparison.Ordinal) && p.Contains("no longer states", StringComparison.Ordinal));
                proven++;
            }
        }

        Assert.True(proven >= list.Rules.Count * 3, $"Only {proven} rule and text pairs were proven; the list or the texts were not read.");
    }

    // ---- controls on in-memory text ----------------------------------------------------------------------------------------------

    private const string ListFixture =
        "# Rules\n\n## rule: nda.review.verbatim\nRule: Word for word.\nSkill: SKILL.md \"word for word\"\nPlan: \"never paraphrase\"\n" +
        "Replan: n/a: the second pass repeats the first\n\n## rule: nda.review.fallback\nRule: Accept it.\nSkill: SKILL.md \"the fallback passes\"\n" +
        "Plan: missing\nReplan: n/a: the second pass repeats the first\n\n## one side only\n\n- Plan: \"Emit JSON\" | the server call's output format\n";

    private static readonly Dictionary<string, string> GapFixture = new() { ["nda.review.fallback | Plan"] = "Waits for an owner decision." };

    private static List<SurfaceText> TextFixture(string plan = "Always copy, never\n  paraphrase.|Emit JSON only.", string skill = "Copy word for word.|A clause at the fallback passes.") =>
    [
        Text("Skill", "SKILL.md", skill),
        Text("Plan", string.Empty, plan),
    ];

    private static SurfaceText Text(string surface, string file, string parts)
    {
        var split = parts.Split('|').Select(Squash).ToList();
        return new SurfaceText(surface, surface, new Dictionary<string, string> { [file] = string.Join(' ', split) }, split);
    }

    [Fact(DisplayName = "D7-4 must-not-fire: line breaks inside a quote, an accepted gap and a one-side-only part are not reported")]
    public void MustNotFire() => Assert.Empty(Check(ReadList(ListFixture), TextFixture(), GapFixture));

    [Fact(DisplayName = "D7-4 must-fire: a removed rule, an unlisted part, an unaccepted gap, short reasons and stale entries are each reported")]
    public void MustFire()
    {
        var list = ReadList(ListFixture);

        Assert.Contains("nda.review.verbatim | Plan: Plan no longer states \"never paraphrase\"",
            Check(list, TextFixture(plan: "Always copy.|Emit JSON only."), GapFixture));
        Assert.Contains("Plan: a part the list does not account for: \"Always add a greeting.\"",
            Check(list, TextFixture(plan: "never paraphrase|Emit JSON only.|Always add a greeting."), GapFixture));
        Assert.Contains("Skill: a part the list does not account for: \"Always add a greeting.\"",
            Check(list, TextFixture(skill: "word for word|the fallback passes|Always add a greeting."), GapFixture));
        Assert.Contains(Check(list, TextFixture(), new Dictionary<string, string>()),
            p => p.StartsWith("nda.review.fallback | Plan: ", StringComparison.Ordinal) && p.EndsWith("no baseline entry accepts that", StringComparison.Ordinal));
        var conflicting = ListFixture.Replace("Plan: missing", "Plan: conflicts: \"never\"", StringComparison.Ordinal);
        Assert.Empty(Check(ReadList(conflicting), TextFixture(), GapFixture));
        Assert.Contains(Check(ReadList(conflicting), TextFixture(), new Dictionary<string, string>()),
            p => p.EndsWith("no baseline entry accepts that", StringComparison.Ordinal));
        Assert.Contains("nda.review.fallback | Plan: Plan does not contain the conflicting words the list quotes; correct the entry",
            Check(ReadList(conflicting.Replace("\"never\"", "\"always edit\"", StringComparison.Ordinal)), TextFixture(), GapFixture));
        Assert.Contains("nda.review.fallback | Plan: the baseline entry has no real reason",
            Check(list, TextFixture(), new Dictionary<string, string> { ["nda.review.fallback | Plan"] = "later" }));
        Assert.Contains("nda.review.verbatim | Plan: stale baseline entry, the list no longer says missing or conflicts; delete it",
            Check(list, TextFixture(), new Dictionary<string, string>(GapFixture) { ["nda.review.verbatim | Plan"] = "Waits for an owner decision." }));
        Assert.Contains("Plan: no part starts with the one-side-only entry \"Emit JSON\"; delete or correct it",
            Check(list, TextFixture(plan: "never paraphrase"), GapFixture));
        Assert.Contains("one side only, Plan \"Emit JSON\": no real reason",
            Check(ReadList(ListFixture.Replace("the server call's output format", "shape", StringComparison.Ordinal)), TextFixture(), GapFixture));
        Assert.Contains("nda.review.verbatim: listed twice",
            ReadList(ListFixture.Replace("nda.review.fallback", "nda.review.verbatim", StringComparison.Ordinal)).Errors);
        Assert.Contains("nda.review.fallback: no Plan line",
            ReadList(ListFixture.Replace("Plan: missing\n", string.Empty, StringComparison.Ordinal)).Errors);
    }

    // ---- reading the repository --------------------------------------------------------------------------------------------------

    private static List<SurfaceText> RealTexts()
    {
        var skillFiles = SkillFiles.ToDictionary(f => f.Key, f => Squash(Read(f.Value)), StringComparer.Ordinal);
        return
        [
            new SurfaceText("Skill", "the skill text", skillFiles, SkillParts(Read(SkillFiles["SKILL.md"]))),
            Prompt("Plan", "agreement-edit-plan.action.json", ActionInstruction("agreement-edit-plan")),
            Prompt("Plan", "the agreement-edit-plan seed row", SeedInstruction("agreement-edit-plan")),
            Prompt("Replan", "agreement-edit-replan.action.json", ActionInstruction("agreement-edit-replan")),
            Prompt("Replan", "the agreement-edit-replan seed row", SeedInstruction("agreement-edit-replan")),
        ];
    }

    /// <summary>The paragraphs and bullets of the skill's review steps: "Evaluate", and "Plan edits" up to its script checks.</summary>
    internal static List<string> SkillParts(string skill)
    {
        var parts = new List<string>();
        var current = new List<string>();
        var reading = false;
        void Close()
        {
            if (current.Count > 0)
            {
                parts.Add(Squash(string.Join(' ', current)));
                current.Clear();
            }
        }

        foreach (var line in Lines(skill))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                reading = line is "## 4. Evaluate" or "## 5. Plan edits";
            }
            else if (line.StartsWith("Check first:", StringComparison.Ordinal))
            {
                Close();
                reading = false;
            }
            else if (reading)
            {
                var bullet = line.StartsWith("- ", StringComparison.Ordinal);
                if (bullet || line.Trim().Length == 0)
                {
                    Close();
                }

                if (line.Trim().Length > 0)
                {
                    current.Add(bullet ? line[2..] : line);
                }
            }
        }

        Close();
        Assert.True(parts.Count >= 10, $"D7-4: only {parts.Count} parts found under the skill's steps 4 and 5; their headings changed, so correct SkillParts.");
        return parts;
    }

    private static SurfaceText Prompt(string surface, string label, JsonElement instruction)
    {
        var constraints = instruction.GetProperty("constraints").EnumerateArray().Select(c => Squash(c.GetString()!)).ToList();
        Assert.NotEmpty(constraints);
        var all = string.Join(' ', constraints.Prepend(Squash(instruction.GetProperty("task").GetString()!)));
        return new SurfaceText(surface, label, new Dictionary<string, string>(StringComparer.Ordinal) { [string.Empty] = all }, constraints);
    }

    private static JsonElement ActionInstruction(string code)
    {
        using var doc = JsonDocument.Parse(Read($"{ActionFolder}{code}.action.json"));
        return doc.RootElement.GetProperty("instruction").Clone();
    }

    private static JsonElement SeedInstruction(string code)
    {
        using var seed = JsonDocument.Parse(Read(ActionSeed));
        var prompt = seed.RootElement.GetProperty("rows").EnumerateArray()
            .Single(r => r.GetProperty("sprk_actioncode").GetString() == code).GetProperty("sprk_systemprompt");
        var json = prompt.ValueKind == JsonValueKind.Array
            ? string.Join('\n', prompt.EnumerateArray().Select(l => l.GetString()))
            : prompt.GetString()!;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("instruction").Clone();
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(RepoRoot, relative.Replace('/', Path.DirectorySeparatorChar)));

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string Squash(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
               ?? throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }
}
