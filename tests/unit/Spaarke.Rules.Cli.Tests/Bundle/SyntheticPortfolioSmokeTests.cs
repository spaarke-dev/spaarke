using System.Text.Json;
using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Cli.Tests.Bundle;

/// <summary>
/// spaarke-rules-engine-r1, DEV vertical slice before IP task 061: the synthetic IP portfolio the BFF embeds
/// (<c>content/docketing/synthetic/dev-portfolio/</c>) is enough for a smoke test of the committed release <c>2027.Q1-full-draft</c>. Each
/// row of the smoke-test table in <c>projects/spaarke-rules-engine-r1/notes/dev-synthetic-portfolio.md</c> is evaluated here exactly as the
/// rules job would (the document read by the engine's one reader, the full release, the Action's type and base date) and must plan a Task
/// from the named rule. A row that stops firing fails here before anyone runs it on DEV.
/// </summary>
public sealed class SyntheticPortfolioSmokeTests : IClassFixture<FullReleaseEvaluationTests.Release>
{
    private static readonly LocalDate AsOf = new(2026, 12, 9);
    private readonly FullReleaseEvaluationTests.Release _release;

    public SyntheticPortfolioSmokeTests(FullReleaseEvaluationTests.Release release)
    {
        _release = release;
    }

    /// <summary>The smoke-test table: synthetic right, the Action's type code, its base date, a rule that must plan a Task.</summary>
    public static TheoryData<string, string, string, string> SmokeActions() => new()
    {
        { "SYNTHETIC-US-PAT-0001", "ASSET.FILING.RECORDED", "2026-03-02", "US-PAT-IDS-FILING" },
        { "SYNTHETIC-US-PAT-0001", "ASSET.FILING.RECORDED", "2026-03-02", "US-PAT-PRIORITY-CLAIM" },
        { "SYNTHETIC-US-TM-0001", "US.TM.OA.ISSUED", "2026-05-04", "US-TM-OA-RESPONSE" },
        { "SYNTHETIC-US-TM-0001", "US.TM.PUBLISHED", "2026-08-11", "US-TM-OPPOSITION-PERIOD" },
        { "SYNTHETIC-EP-PAT-0001", "ASSET.PUBLICATION.RECORDED", "2026-12-03", "EP-PAT-L1403" },
        { "SYNTHETIC-EP-PAT-0001", "EP.PAT.EXAM.ART94_3.P2M.RECEIVED", "2026-12-01", "EP-PAT-ART94-3-P2M" },
    };

    [Fact(DisplayName = "dev synthetic portfolio: three documents, every one marked synthetic and named SYNTHETIC-*")]
    public void Portfolio_IsThreePlainlySyntheticDocuments()
    {
        var files = Directory.EnumerateFiles(Folder, "*.json").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal).ToList();
        files.Should().Equal("SYNTHETIC-EP-PAT-0001", "SYNTHETIC-US-PAT-0001", "SYNTHETIC-US-TM-0001");
        foreach (var name in files)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, name + ".json")));
            var root = document.RootElement;
            root.GetProperty("_fixture").GetProperty("synthetic").GetBoolean().Should().BeTrue(name);
            root.GetProperty("_fixture").GetProperty("id").GetString().Should().Be(name);
            root.GetProperty("numbers").GetProperty("applicationNormalised").GetString().Should().Be(name);
            root.GetProperty("rightId").GetString().Should().StartWith("5e7e71c0-", "the synthetic right ids share one pattern");
        }
    }

    [Theory(DisplayName = "dev synthetic portfolio: each smoke-test Action plans a Task from the full-draft release")]
    [MemberData(nameof(SmokeActions))]
    public void SmokeAction_PlansATask(string right, string trigger, string baseDate, string ruleKey)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, right + ".json")));
        var facts = IpFactDocument.Read(json.RootElement).Facts;

        var plan = Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "smoke-" + right, TypeCode = trigger, BaseDate = LocalDate.FromDateTime(DateTime.Parse(baseDate, System.Globalization.CultureInfo.InvariantCulture)) },
            Facts = facts,
            Rules = _release.Rules,
            Calendars = _release.Tree.Calendars,
            Parameters = _release.Tree.Parameters,
            Catalog = _release.Tree.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = _release.Manifest.VersionLabel },
            AsOf = AsOf,
            CalendarKnownAt = Instant.FromUtc(2026, 12, 9, 12, 0),
        });

        plan.Validate();
        plan.Intents.OfType<CreateTaskIntent>().Where(i => i.Rule.RuleKey == ruleKey).Should().NotBeEmpty(
            ruleKey + " fires for " + right + " on " + trigger + "; diagnostics: " + string.Join(" | ", plan.Diagnostics.Select(d => d.Kind + ":" + d.RuleKey + ":" + d.Message)));
    }

    private static string Folder => Path.Combine(RepoContent.Root, "synthetic", "dev-portfolio");
}
