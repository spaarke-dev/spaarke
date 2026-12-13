using Spaarke.Rules.Analysis;
using Spaarke.Rules.Tests.Analysis.Structural;
using Xunit;
using Xunit.Abstractions;

namespace Spaarke.Rules.Tests.Analysis.Deep;

/// <summary>
/// Task 111 over the task 004 spike drafts (<c>content/docketing/drafts/spike</c>): the deep checks run over the draft rules, alone and
/// with the draft US signal map and the catalog derived from the drafts (<see cref="SpikeDraftsAnalysisTests.DerivedCatalog"/>), and the
/// findings are printed so the first deep run over migrated content is on record. The drafts are not edited, and the findings are NOT
/// pinned: task 005 regenerates the drafts, so this test proves the analysis completes over real content and says what it finds.
/// </summary>
public sealed class SpikeDraftsDeepAnalysisTests(ITestOutputHelper output)
{
    private void Print(string title, AnalysisReport report)
    {
        output.WriteLine("== " + title + ": " + report.Findings.Count + " finding(s) ==");
        foreach (var group in report.Findings.GroupBy(f => f.CheckId).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            output.WriteLine(group.Key + " (" + AnalysisChecks.Find(group.Key)!.Name + "): " + group.Count());
        }

        foreach (var finding in report.Findings.Take(80))
        {
            output.WriteLine("  " + finding.Severity + " " + finding.Location + " [" + finding.CheckId + "] rule " + finding.RuleKey + " {" + finding.Value + "} :: " + finding.Message);
        }
    }

    [Fact(DisplayName = "The deep checks complete over the spike draft rules alone and print their findings")]
    public void DraftRulesAloneAnalyse()
    {
        var rules = SpikeDraftsAnalysisTests.LoadDraftRules();

        var report = DeepChecks.Run(new AnalysisInput { Rules = rules });

        Print("deep checks, spike draft rules, no reference data", report);
        var shared = rules.GroupBy(r => r.Document.Slot, StringComparer.Ordinal).Where(g => g.Select(r => r.Document.RuleKey).Distinct(StringComparer.Ordinal).Count() > 1).ToList();
        output.WriteLine("rules: " + rules.Count + "; slots: " + rules.Select(r => r.Document.Slot).Distinct(StringComparer.Ordinal).Count() + "; slots shared by two or more rule keys: " + shared.Count);
        foreach (var slot in shared.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            output.WriteLine("  " + slot.Key + ": " + string.Join(", ", slot.Select(r => r.Document.RuleKey + " (" + r.Document.HitPolicy + ")").Order(StringComparer.Ordinal)));
        }

        Assert.NotEmpty(rules);
        Assert.All(report.Findings, f => Assert.StartsWith("SA2", f.CheckId, StringComparison.Ordinal));
        Assert.False(report.Has(DeepChecks.GapAnalysisIncomplete), "the gap analysis hit its bound on the drafts");
    }

    [Fact(DisplayName = "The deep checks complete over the spike drafts with the draft US signal map and a derived catalog")]
    public void DraftRulesWithADerivedCatalogAnalyse()
    {
        var rules = SpikeDraftsAnalysisTests.LoadDraftRules();
        var map = SpikeDraftsAnalysisTests.LoadDraftSignalMap();
        var catalog = SpikeDraftsAnalysisTests.DerivedCatalog(rules, map);

        var report = DeepChecks.Run(new AnalysisInput
        {
            Rules = rules,
            Catalog = catalog,
            CatalogNames = ["derived-catalog.json"],
            SignalMaps = [new AnalysisSignalMapFile("signal-map/US.json", map)],
        });

        Print("deep checks, spike draft rules, draft US signal map and a derived catalog", report);
        Assert.All(report.Findings, f => Assert.StartsWith("SA2", f.CheckId, StringComparison.Ordinal));
        Assert.False(report.Has(DeepChecks.GapAnalysisIncomplete), "the gap analysis hit its bound on the drafts");

        // The derived catalog records no completion Action, so no completion cycle can be found through it.
        Assert.False(report.Has(DeepChecks.CompletionActionCycle));
    }
}
