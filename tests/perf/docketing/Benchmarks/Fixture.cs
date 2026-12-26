using NodaTime;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;

namespace Docketing.Benchmarks;

/// <summary>One evaluation input set: an asset's facts (a golden fixture re-keyed to the scenario's office and IP type), an Action base date and an as-of date.</summary>
internal sealed record Variant(string Fixture, FactSnapshot Facts, LocalDate BaseDate, LocalDate AsOf);

/// <summary>A (office, IP type) key and the rules that can apply to a right of that key.</summary>
internal sealed class KeyScenario
{
    internal required string Office { get; init; }

    internal required ContentIpType IpType { get; init; }

    internal required string IpTypeName { get; init; }

    /// <summary>Every rule version whose scope covers the key (its office or ANY, and the IP type) and whose trigger is an Action type code: the candidate set of the volume model.</summary>
    internal required IReadOnlyList<CompiledRule> Candidates { get; init; }

    /// <summary>The distinct trigger codes among the candidates, with how many candidates each has, most first.</summary>
    internal required IReadOnlyList<(string Trigger, int Rules)> Triggers { get; init; }

    internal string BusiestTrigger => Triggers[0].Trigger;

    internal required Variant[] Variants { get; init; }
}

/// <summary>A loaded release (bytes, content, index) and the key scenarios built on it.</summary>
internal sealed class Fixture
{
    internal static readonly CompiledIndexKey IndexKey = new("perf", "docketing/full/" + RepoContent.ReleaseFolder, "sha256:perf", "perf");

    private static readonly LocalDate[] BaseDates =
    [
        new(2025, 3, 14), new(2025, 9, 2), new(2026, 1, 20), new(2026, 5, 11),
        new(2026, 8, 29), new(2026, 11, 30), new(2027, 2, 17), new(2027, 6, 4),
    ];

    internal static readonly Instant KnownAt = Instant.FromUtc(2026, 12, 22, 0, 0);

    internal string Name { get; }

    internal ReleaseBundleContent Content { get; }

    internal CompiledRuleIndex Index { get; }

    private Fixture(string name, ReleaseBundleContent content, CompiledRuleIndex index)
    {
        Name = name;
        Content = content;
        Index = index;
    }

    /// <summary>Loads a bundle with the BFF's own reader, then builds the BFF's own index. Throws when the bundle does not load.</summary>
    internal static Fixture Load(string name, byte[] bundle)
    {
        var load = ReleaseBundleReader.Read(bundle);
        var content = load.Content ?? throw new InvalidOperationException("The bundle did not load: " + string.Join("; ", load.Problems));
        return new Fixture(name, content, CompiledRuleIndex.Build(IndexKey, content));
    }

    /// <summary>The candidate sets of every (office, IP type) key the release has rules for (ANY-office rules count under every real office).</summary>
    internal Dictionary<(string Office, ContentIpType IpType), List<CompiledRule>> CandidatesByKey()
    {
        var offices = Content.Rules.SelectMany(r => r.Document.Scope.Offices).Where(o => o != "ANY").Distinct(StringComparer.Ordinal).ToList();
        var result = new Dictionary<(string, ContentIpType), List<CompiledRule>>();
        foreach (var rule in Content.Rules)
        {
            if (rule.Document.Match.Trigger is not ActionTypeTrigger)
            {
                continue;
            }

            foreach (var ipType in rule.Document.Scope.IpTypes)
            {
                var forOffices = rule.Document.Scope.Offices.Contains("ANY", StringComparer.Ordinal) ? offices : rule.Document.Scope.Offices.Where(o => o != "ANY");
                foreach (var office in forOffices.Distinct(StringComparer.Ordinal))
                {
                    if (!result.TryGetValue((office, ipType), out var list))
                    {
                        result[(office, ipType)] = list = [];
                    }

                    list.Add(rule);
                }
            }
        }

        return result;
    }

    /// <summary>Builds the scenario of a key: its candidates and 88 input variants (11 golden fixtures x 8 base and as-of dates).</summary>
    internal KeyScenario Scenario(string office, ContentIpType ipType)
    {
        var candidates = CandidatesByKey().TryGetValue((office, ipType), out var list) ? list : [];
        return Scenario(office, ipType, candidates);
    }

    internal KeyScenario Scenario(string office, ContentIpType ipType, List<CompiledRule> candidates)
    {
        var triggers = candidates
            .SelectMany(r => ((ActionTypeTrigger)r.Document.Match.Trigger).Codes)
            .GroupBy(code => code, StringComparer.Ordinal)
            .Select(g => (Trigger: g.Key, Rules: g.Count()))
            .OrderByDescending(t => t.Rules).ThenBy(t => t.Trigger, StringComparer.Ordinal)
            .ToList();
        var ipName = ContentEnumNames.ToSchemaName(ipType);
        var variants = new List<Variant>();
        foreach (var (name, facts) in RepoContent.GoldenFacts())
        {
            var keyed = Override(Override(facts, "asset.office.st3Code", FactValue.OfText(office)), "asset.ipType", FactValue.OfText(ipName));
            foreach (var date in BaseDates)
            {
                variants.Add(new Variant(name, keyed, date, date));
            }
        }

        return new KeyScenario
        {
            Office = office,
            IpType = ipType,
            IpTypeName = ipName,
            Candidates = candidates,
            Triggers = triggers,
            Variants = [.. variants],
        };
    }

    internal static FactSnapshot Override(FactSnapshot facts, string name, FactValue value)
    {
        var map = new Dictionary<string, FactValue>(StringComparer.Ordinal);
        foreach (var existing in facts.Names)
        {
            facts.TryGet(existing, out var v);
            map[existing] = v;
        }

        map[name] = value;
        return FactSnapshot.Create(map, facts.Links);
    }

    /// <summary>The evaluation context of one Action, built the way the BFF builds it (ActionPlanEvaluator): rules, calendars, parameters and catalog from the release.</summary>
    internal EvaluationContext Context(Variant v, string trigger, IReadOnlyList<CompiledRule> rules) => new()
    {
        Action = new EvaluationAction { ActionId = "perf-action", TypeCode = trigger, BaseDate = v.BaseDate },
        Facts = v.Facts,
        Rules = rules,
        Calendars = Content.Calendars,
        Parameters = Content.Parameters,
        Catalog = Content.Catalog,
        Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = Content.ReleaseId },
        AsOf = v.AsOf,
        CalendarKnownAt = KnownAt,
    };
}
