using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411e, owner decision 2026-12-14: nothing a user sees says "missed". The completion outcome 100000004 is
/// labelled "Date passed" everywhere it is defined (the SpaarkeMaster solution, the schema script, the data-model doc; the VALUE stays), and
/// the miss notice carries no text a user reads: its envelope is the five identifier properties (the client renders the words). The rule
/// explanation (provenance, the interactive plan and the rule text) says "Date passed" and "the member's date has passed", and the sweep's
/// admin job text does not say missed either. Internal identifiers (<c>ContentCompletionOutcome.Missed</c>, the content-schema name
/// <c>Missed</c>, the activation <c>on: missed</c>, <c>EngineRunKind.Miss</c>, <c>task-missed</c>, the codes) are not user text and are not
/// checked.
/// </summary>
public sealed class MissWordingGuardTests
{
    private const int DatePassedValue = 100000004;
    private const string DatePassedLabel = "Date passed";

    [Fact(DisplayName = "411e guard: the SpaarkeMaster completion outcome options say Date passed for 100000004 and never missed")]
    public void TheSolution_LabelsTheOutcome_DatePassed()
    {
        var xml = XDocument.Load(Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_Event", "Entity.xml"));
        var optionSet = xml.Descendants("optionset").Single(o => (string?)o.Attribute("Name") == "sprk_event_sprk_completionoutcome");
        var labels = optionSet.Descendants("option").ToDictionary(
            o => (int)o.Attribute("value")!,
            o => (string)o.Descendants("label").Single(l => (string?)l.Attribute("languagecode") == "1033").Attribute("description")!);

        labels.Should().ContainKey(DatePassedValue).WhoseValue.Should().Be(DatePassedLabel, "the value stays; only its label changed");
        labels.Values.Should().NotContain(l => Says(l, "missed"));
        var description = optionSet.Descendants("Description").Select(d => (string?)d.Attribute("description")).ToList();
        description.Should().NotContain(d => Says(d, "missed"));
    }

    [Fact(DisplayName = "411e guard: the schema script and the data-model doc plan Date passed for the completion outcome, never missed")]
    public void TheScriptAndTheDoc_SayDatePassed()
    {
        var script = File.ReadAllLines(Path.Combine(RepoRoot(), "scripts", "rules", "Deploy-RulesEventSchema.ps1"));
        var spec = script.SkipWhile(l => !l.Contains("Column = 'sprk_completionoutcome'", StringComparison.Ordinal)).Take(3).ToList();
        spec.Should().HaveCount(3);
        spec[1].Should().Contain("'Abandoned', 'Date passed', 'Closed by block'", "the fifth option (100000004) is Date passed");
        spec.Should().NotContain(l => Says(l, "missed"));
        script.Where(l => l.Contains("sprk_completionoutcome  choice", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().Contain("Date passed").And.Match(l => !Says(l, "missed"));

        var doc = File.ReadAllLines(Path.Combine(RepoRoot(), "docs", "data-model", "sprk_event-related-tables.md"))
            .Single(l => l.Contains("| sprk_completionoutcome |", StringComparison.Ordinal));
        doc.Should().Contain($"{DatePassedValue}: {DatePassedLabel}");
        Says(doc, "missed").Should().BeFalse();
    }

    [Theory(DisplayName = "411e guard (uac-r2 F1): the catalog labels the system Action SYS.TASK.MISSED Task date passed, and no Action type label says miss or missed")]
    [InlineData("catalog")]
    [InlineData("drafts/catalog")]
    public void TheCatalog_LabelsTheSystemAction_TaskDatePassed(string folder)
    {
        // EventTypeCatalogSync writes each Action type's label to sprk_eventtype.Name: a user reads it. The code stays.
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine([RepoRoot(), "content", "docketing", .. folder.Split('/'), "GENERIC.json"])));
        var labels = catalog.RootElement.GetProperty("actionTypes").EnumerateArray()
            .ToDictionary(t => t.GetProperty("code").GetString()!, t => t.GetProperty("label").GetString()!);

        labels.Should().ContainKey("SYS.TASK.MISSED").WhoseValue.Should().Be("Task date passed");
        labels.Values.Should().NotContain(l => SaysMiss(l));
    }

    /// <summary>
    /// Releases cut before the relabel (frozen: a release's content never changes, task 210). DEV imported 2027.Q1-full-draft on
    /// 2026-12-10. Every other folder under <c>content/docketing/releases</c> is checked by the release-bundle guard below.
    /// </summary>
    private static readonly string[] ReleasesCutBeforeTheRelabel = ["2027.Q1-draft", "2027.Q1-full-draft"];

    /// <summary>Every release folder cut after the relabel (owner go 2026-12-14: 2027.Q1-draft2 and 2027.Q1-full-draft2, and any later one).</summary>
    public static TheoryData<string> ReleasesCutAfterTheRelabel()
    {
        var data = new TheoryData<string>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(RepoRoot(), "content", "docketing", "releases")).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal))
        {
            if (!ReleasesCutBeforeTheRelabel.Contains(folder, StringComparer.Ordinal))
                data.Add(folder);
        }

        return data;
    }

    [Fact(DisplayName = "411e guard (re-cut 2026-12-14): the releases cut after the relabel include 2027.Q1-draft2 and 2027.Q1-full-draft2")]
    public void TheReleaseGuard_CoversTheReCutReleases()
    {
        ReleasesCutAfterTheRelabel().Select(row => (string)row[0]).Should().Contain(["2027.Q1-draft2", "2027.Q1-full-draft2"]);
    }

    [Theory(DisplayName = "411e guard (re-cut 2026-12-14): a release bundle cut after the relabel labels SYS.TASK.MISSED Task date passed, and no catalog label in it says miss or missed")]
    [MemberData(nameof(ReleasesCutAfterTheRelabel))]
    public void TheReleaseBundle_LabelsTheSystemAction_TaskDatePassed(string release)
    {
        // The importer's catalog sync (task 301) writes these labels to sprk_eventtype.Name from the bundle, not from content/docketing.
        var labels = CatalogLabelsOf(release);

        labels.Should().Contain(("SYS.TASK.MISSED", "Task date passed"));
        labels.Should().NotContain(l => SaysMiss(l.Label));
    }

    [Theory(DisplayName = "411e guard control: the releases cut before the relabel still say Task missed (frozen), so the bundle check reads the label it guards")]
    [InlineData("2027.Q1-draft")]
    [InlineData("2027.Q1-full-draft")]
    public void TheReleaseBundleCheck_SeesTheOldLabel(string release)
    {
        var labels = CatalogLabelsOf(release);

        labels.Should().Contain(("SYS.TASK.MISSED", "Task missed"));
        labels.Should().Contain(l => SaysMiss(l.Label));
    }

    /// <summary>The code and label of every Action and Task type in every catalog artifact of the release's <c>bundle.json</c>.</summary>
    private static List<(string Code, string Label)> CatalogLabelsOf(string release)
    {
        using var bundle = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(RepoRoot(), "content", "docketing", "releases", release, "bundle.json")));
        var labels = new List<(string Code, string Label)>();
        foreach (var artifact in bundle.RootElement.GetProperty("artifacts").EnumerateArray().Where(a => a.GetProperty("kind").GetString() == "catalog"))
        {
            foreach (var list in new[] { "actionTypes", "taskTypes" })
            {
                if (!artifact.GetProperty("content").TryGetProperty(list, out var types))
                    continue;

                labels.AddRange(types.EnumerateArray().Select(t => (t.GetProperty("code").GetString()!, t.GetProperty("label").GetString()!)));
            }
        }

        labels.Should().NotBeEmpty("a release carries its catalogs; an empty list would prove nothing");
        return labels;
    }

    [Fact(DisplayName = "411e guard: the miss notice carries no text a user reads (five identifier properties, no title or body)")]
    public void TheMissNotice_CarriesNoUserText()
    {
        var envelope = new RulesNoticeEnvelope
        {
            Kind = NotificationKind.RulesNotice,
            RegardingRecordId = Guid.Parse("41100000-0000-4000-8000-000000000042").ToString("D"),
            RegardingRecordType = "sprk_event",
            RuleKey = "US.PAT.RESPOND",
            OutcomeKind = RulesNoticeEnvelope.TaskMissedOutcomeKind,
        }.Validate();

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(envelope));
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["kind", "regardingRecordId", "regardingRecordType", "ruleKey", "outcomeKind"],
            "no title, body or message: the words a user reads are rendered by the client, never sent");
    }

    [Fact(DisplayName = "411e guard: the explanation closes Tasks as Date passed, never as missed")]
    public void TheExplanation_OfTheOutcome_SaysDatePassed()
    {
        var lines = RuleExplainer.ExplainOutcome(new CloseEventOutcome
        {
            TaskTypes = ["PAT.ISSUE.FEE"],
            CloseOutcome = ContentCompletionOutcome.Missed,
            Gate = ContentGate.Auto,
        });

        lines.Should().ContainSingle().Which.Should().StartWith("Close the open Tasks of type PAT.ISSUE.FEE as Date passed");
        lines.Should().NotContain(l => Says(l, "missed"));
    }

    [Fact(DisplayName = "411e guard: the explanation of a rule with a member added on a miss says the member's date has passed, never missed")]
    public void TheExplanation_OfAMissActivation_SaysTheDateHasPassed()
    {
        var rule = RuleJson.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "content", "docketing", "schema", "examples", "rule.valid.deadline-family-closed-by-action.json")));
        rule.Members.Should().NotBeNull().And.Contain(m => m.Activation is MissedActivation, "the example must keep a member added on a miss, or this check proves nothing");

        var text = RuleExplainer.ExplainRule(rule, "2027.Q1");

        text.Should().Contain("Created: when member issueFee's date has passed;");
        Says(text, "missed").Should().BeFalse();
    }

    [Fact(DisplayName = "411e guard: the sweep's admin job name and description say Date passed, never miss or missed (the job key stays)")]
    public void TheSweepJob_Text_DoesNotSayMiss()
    {
        var job = new MissSweepJob(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);

        job.DisplayName.Should().Be("Docketing Date-Passed Sweep");
        SaysMiss(job.DisplayName).Should().BeFalse();
        SaysMiss(job.Description).Should().BeFalse();
        job.Description.Should().Contain("Date passed");
        job.JobId.Should().Be("rules-miss-sweep", "only the display name changed; the job key stays");
    }

    [Theory(DisplayName = "411e guard control: the job-text check sees miss, misses and missed as words, not inside Dismiss or the MissSweep config key")]
    [InlineData("Docketing Miss Sweep", true)]
    [InlineData("a miss", true)]
    [InlineData("misses", true)]
    [InlineData("Marks open engine Tasks missed", true)]
    [InlineData("Dismiss", false)]
    [InlineData("Rules:MissSweep:Enabled", false)]
    [InlineData("Docketing Date-Passed Sweep", false)]
    public void TheJobTextCheck_FiresOnMiss(string text, bool fires) => SaysMiss(text).Should().Be(fires);

    [Theory(DisplayName = "411e guard control: the check sees missed in any case and as a word, not inside Dismissed")]
    [InlineData("Missed", true)]
    [InlineData("MISSED", true)]
    [InlineData("was missed.", true)]
    [InlineData("Dismissed", false)]
    [InlineData("Date passed", false)]
    public void TheCheck_FiresOnMissed(string text, bool fires) => Says(text, "missed").Should().Be(fires);

    /// <summary>True when <paramref name="text"/> holds <paramref name="word"/> as a word, in any case.</summary>
    private static bool Says(string? text, string word) =>
        text is not null && Regex.IsMatch(text, $@"\b{Regex.Escape(word)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>True when <paramref name="text"/> holds miss, misses or missed as a word, in any case.</summary>
    private static bool SaysMiss(string? text) =>
        text is not null && Regex.IsMatch(text, @"\bmiss(es|ed)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Repository root (.git) not found above " + AppContext.BaseDirectory);
    }
}
