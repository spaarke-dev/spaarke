using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Model;
using Xunit;
using Xunit.Abstractions;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// Task 405am: a national part of a European patent is created with the Action that also records a filing. It comes from a grant, so a rule that starts from
/// a filing (a response, a priority or an examination date) must leave it out by a test on the filing type. This holds for the curated rules, the
/// migrated and the authored drafts, and the committed releases.
/// </summary>
/// <remarks>
/// When a rule is named here: exclude XX-PAT-VAL in its test on <c>asset.filingType.code</c>. Only a rule that is right to start for a national part goes in
/// <see cref="Listed"/>, with the reason; an entry no rule needs is refused.
/// </remarks>
public sealed class NationalPartTriggerTests(ITestOutputHelper output)
{
    private const string NationalPart = "XX-PAT-VAL";
    private const string FilingType = "asset.filingType.code";

    /// <summary>The rule keys that may start for a national part, each with its reason.</summary>
    private static readonly IReadOnlyDictionary<string, string> Listed = new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly string Authored = Path.Combine(RepoContent.Root, "drafts", "authored", "rules");
    private static readonly Lazy<string> StartAction = new(() =>
    {
        var seed = Path.GetFullPath(Path.Combine(RepoContent.Root, "..", "..", "scripts", "seed-data", "reference", "sprk_ipfilingtype_ref.json"));
        return JsonNode.Parse(File.ReadAllText(seed))!["rows"]!.AsArray()
            .Single(row => row!["sprk_code"]!.GetValue<string>() == NationalPart)!["sprk_creatingactioncode"]!.GetValue<string>();
    });

    [Fact(DisplayName = "405am: no rule of the content, the drafts or a committed release that the Action of a national part starts takes the national part of a European patent")]
    public void NoRuleStartedByTheFiling_TakesANationalPart()
    {
        var sources = Sources();
        sources.Should().HaveCountGreaterThan(3, "the three rule folders and the releases are read");
        foreach (var (source, rules) in sources)
        {
            var started = rules.Count(rule => Starts(rule, StartAction.Value));
            output.WriteLine($"{source}: {StartAction.Value} starts {started} of {rules.Count} rules.");
            started.Should().BePositive("a source with no such rule would make the test empty: " + source);
        }

        Findings(sources.SelectMany(source => source.Rules.Select(rule => (source.Source, rule))), Listed).Should().BeEmpty();
    }

    [Theory(DisplayName = "405am, must fire: a rule started by the filing whose tests leave the national part in")]
    [InlineData("""[{ "attr": "asset.filingType.code", "test": "in", "values": ["XX-PAT-APP", "XX-PAT-VAL"] }]""")]
    [InlineData("""[{ "attr": "asset.filingType.code", "test": "notIn", "values": ["XX-PAT-DIV"], "matchesNull": false }]""")]
    [InlineData("""[{ "attr": "asset.office.st3Code", "test": "in", "values": ["DE"] }]""")] // a test on another fact
    [InlineData("[]")]
    public void ARuleThatTakesANationalPart_IsNamed(string tests)
    {
        Of(Rule(tests)).Should().ContainSingle().Which.Should().Contain("CONSTRUCTED");

        // The same with the Action as one of several.
        Of(Rule(tests, rule => rule["match"]!["trigger"] = new JsonArray("ASSET.GRANT.RECORDED", StartAction.Value))).Should().ContainSingle();
    }

    [Theory(DisplayName = "405am, must not fire: a rule whose tests leave the national part out")]
    [InlineData("""[{ "attr": "asset.filingType.code", "test": "in", "values": ["XX-PAT-APP"] }]""")]
    [InlineData("""[{ "attr": "asset.filingType.code", "test": "notIn", "values": ["XX-PAT-DIV", "XX-PAT-VAL"], "matchesNull": false }]""")]
    [InlineData("""[{ "attr": "asset.filingType.code", "test": "notIn", "values": ["XX-PAT-DIV"], "matchesNull": false }, { "attr": "asset.filingType.code", "test": "in", "values": ["XX-PAT-APP"] }]""")]
    public void ARuleThatLeavesItOut_IsNotNamed(string tests) => Of(Rule(tests)).Should().BeEmpty();

    [Fact(DisplayName = "405am, must not fire: a trademark rule, and a rule started by the grant")]
    public void ARuleForOtherRights_OrAnotherAction_IsNotNamed()
    {
        Of(Rule("[]", rule => rule["scope"]!["ipTypes"] = new JsonArray("TRADEMARK"))).Should().BeEmpty();
        Of(Rule("[]", rule => rule["match"]!["trigger"] = "ASSET.GRANT.RECORDED")).Should().BeEmpty();

        // Must fire: a scope that names patents beside another type.
        Of(Rule("[]", rule => rule["scope"]!["ipTypes"] = new JsonArray("TRADEMARK", "PATENT"))).Should().ContainSingle();
    }

    [Fact(DisplayName = "405am: a listed rule passes; an entry that no rule needs, or one without a reason, is named")]
    public void TheList_IsExact()
    {
        var taking = Rule("[]");
        Of(taking, ("CONSTRUCTED", "starts for a national part as well")).Should().BeEmpty();
        Of(taking, ("CONSTRUCTED", " ")).Should().ContainSingle().Which.Should().Contain("no reason");
        Of(taking, ("CONSTRUCTED", "reason"), ("ANOTHER", "reason")).Should().ContainSingle().Which.Should().Contain("ANOTHER");
        Of(Rule("""[{ "attr": "asset.filingType.code", "test": "in", "values": ["XX-PAT-APP"] }]"""), ("CONSTRUCTED", "reason")).Should().ContainSingle().Which.Should().Contain("no rule needs");
    }

    private static List<string> Of(RuleDocument rule, params (string RuleKey, string Reason)[] listed) =>
        Findings([("constructed", rule)], listed.ToDictionary(entry => entry.RuleKey, entry => entry.Reason, StringComparer.Ordinal));

    private static List<string> Findings(IEnumerable<(string Source, RuleDocument Rule)> rules, IReadOnlyDictionary<string, string> listed)
    {
        var taking = rules.Where(r => Starts(r.Rule, StartAction.Value) && TakesANationalPart(r.Rule)).ToList();
        return
        [
            .. taking.Where(r => !listed.ContainsKey(r.Rule.RuleKey)).Select(r => $"{r.Source}: {r.Rule.RuleKey} version {r.Rule.Version} starts for a national part."),
            .. listed.Where(entry => string.IsNullOrWhiteSpace(entry.Value)).Select(entry => entry.Key + " is listed with no reason."),
            .. listed.Keys.Except(taking.Select(r => r.Rule.RuleKey), StringComparer.Ordinal).Select(key => key + " is listed and no rule needs it."),
        ];
    }

    private static bool Starts(RuleDocument rule, string action) => rule.Match.Trigger is ActionTypeTrigger trigger && trigger.Answers(action);

    private static bool TakesANationalPart(RuleDocument rule) =>
        rule.Scope.IpTypes.Contains(ContentIpType.Patent)
        && !rule.Match.Tests.Where(test => test.Attr == FilingType).Any(test => test switch
        {
            InTest any => any.Values.All(value => value.Text != NationalPart),
            NotInTest none => none.Values.Any(value => value.Text == NationalPart),
            _ => false,
        });

    /// <summary>The rules of the three folders, and of each release by its name.</summary>
    private static List<(string Source, IReadOnlyList<RuleDocument> Rules)> Sources() =>
    [
        ("rules", ContentTree.Load(RepoContent.Root).Rules.Select(rule => rule.Document!).ToList()),
        ("drafts/rules", Folder(Path.Combine(RepoContent.Root, "drafts", "rules"))),
        ("drafts/authored/rules", Folder(Authored)),
        .. Directory.EnumerateDirectories(Path.Combine(RepoContent.Root, "releases")).Order(StringComparer.Ordinal).Select(release => (Path.GetFileName(release), Bundle(release))),
    ];

    private static IReadOnlyList<RuleDocument> Folder(string folder) =>
        Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(file => RuleJson.Parse(File.ReadAllText(file))).ToList();

    private static IReadOnlyList<RuleDocument> Bundle(string release) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(release, "bundle.json")))!["artifacts"]!.AsArray()
            .Where(artifact => artifact!["kind"]!.GetValue<string>() == "rule").Select(artifact => RuleJson.Parse(artifact!["content"]!.ToJsonString())).ToList();

    /// <summary>A patent rule that the Action of a national part starts, with <paramref name="tests"/> as its only tests.</summary>
    private static RuleDocument Rule(string tests, Action<JsonObject>? change = null)
    {
        var rule = JsonNode.Parse(File.ReadAllText(Path.Combine(Authored, "DE", "PAT-ANNUITY", "DE-PAT-ANNUITY.json")))!.AsObject();
        rule["ruleKey"] = "CONSTRUCTED";
        rule["scope"]!["ipTypes"] = new JsonArray("PATENT");
        rule["match"]!["trigger"] = StartAction.Value;
        rule["match"]!["tests"] = JsonNode.Parse(tests);
        change?.Invoke(rule);
        return RuleJson.Parse(rule.ToJsonString());
    }
}
