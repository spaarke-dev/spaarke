using System.Text.Json.Nodes;
using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Cli.Tests.Bundle;

/// <summary>
/// Task 213 (owner direction 2026-12-09, "use the full rule set"): the committed release <c>2027.Q1-full-draft</c> is read the way the
/// importer reads it (manifest, then the bundle checked against it), unpacked, loaded by the one content reader and evaluated. For
/// each major jurisdiction one representative migrated-draft rule fires on its trigger and plans a deadline, and every intent names
/// its rule's tier, so the plan carries the not-counsel-verified warning.
/// </summary>
public sealed class FullReleaseEvaluationTests : IClassFixture<FullReleaseEvaluationTests.Release>
{
    private static readonly LocalDate Base = new(2027, 3, 1);
    private readonly Release _release;

    public FullReleaseEvaluationTests(Release release)
    {
        _release = release;
    }

    /// <summary>Jurisdiction, trigger Action, IP type, filing type, the rule expected to fire, and the period of its first member.</summary>
    public static TheoryData<string, string, string, string, string, string> Cases() => new()
    {
        { "US", "ACTION.NOTICE_OF_DEFECTIVE_APPEAL_BRIEF_RECEIVED", "PATENT", "US-PAT-CON", "US-PAT-L120", "P1M" },
        { "EP", "ACTION.COMMUNICATION_PURSUANT_TO_RULES_161_1_AND_162_EPO_FORM_1226A_RECEIVED", "PATENT", "EP-PAT-EPCT", "EP-PAT-L1235", "P6M" },
        { "WO", "ACTION.NOTICE_OF_IRREGULARITIES_RECEIVED", "DESIGN", "WO-DES-IR", "WO-DES-L2119", "P3M" },
        { "CN", "ACTION.NOTIFICATION_OF_TERMINATION_OF_PATENT_RIGHT", "PATENT", "XX-PAT-APP", "CN-PAT-L2399", "P2M" },
        { "JP", "ACTION.NOTIFICATION_OF_REASONS_FOR_REJECTION_RECEIVED", "PATENT", "XX-PAT-APP", "JP-PAT-L1387", "P3M" },
        { "KR", "ACTION.NOTICE_OF_PRELIMINARY_REJECTION_RECEIVED", "PATENT", "XX-PAT-APP", "KR-PAT-L2425", "P2M" },
        { "GB", "ACTION.FIRST_EXAMINERS_REPORT_RECEIVED", "PATENT", "XX-PAT-APP", "GB-PAT-L2910", "P1Y" },
        { "CA", "ACTION.NOTICE_OF_COMPLIANCE_RECEIVED", "PATENT", "XX-PAT-APP", "CA-PAT-L2333", "P120D" },
        { "AU", "ACTION.RECEIPT_OF_FIRST_EXAMINERS_REPORT", "PATENT", "XX-PAT-APP", "AU-PAT-L1464", "P6M" },
        { "EM", "ACTION.EXAMINATION_REPORT_RECEIVED", "DESIGN", "EM-DES-RCD", "EM-DES-L2146", "P2M" },
    };

    [Fact(DisplayName = "213: the committed 2027.Q1-full-draft bundle matches its manifest, holds about 1,500 rules and nothing verified")]
    public void Bundle_MatchesItsManifest()
    {
        _release.Manifest.FindBundleMismatch(_release.Bundle).Should().BeNull();
        _release.Manifest.ReleaseId.Should().Be("docketing/full/2027.Q1-full-draft");
        _release.Manifest.VersionLabel.Should().Be("2027.Q1-full-draft");
        _release.Manifest.AssuranceCounts.Verified.Should().Be(0);
        _release.Tree.Findings.Should().BeEmpty();
        _release.Rules.Count.Should().BeGreaterThan(1400);
        _release.Tree.Rules.Select(r => r.Source.Split('/')[1]).Distinct().Should().Contain(["US", "EP", "WO", "CN", "JP", "KR", "GB", "CA", "AU", "EM"]);
    }

    [Fact(DisplayName = "213 review F2: the EP Art. 94(3) response Task type can be closed as Extended, so the extension tiers and the bar can start")]
    public void EpExaminationResponse_CanBeClosedAsExtended()
    {
        _release.Tree.Catalog!.FindTaskType("PAT.RESP.EXAM")!.FindOutcome(ContentCompletionOutcome.Extended).Should().NotBeNull();
    }

    [Theory(DisplayName = "213: a representative trigger per jurisdiction plans a deadline from the full release, with the not-verified warning")]
    [MemberData(nameof(Cases))]
    public void Jurisdiction_PlansADeadline_WithTheWarning(string office, string trigger, string ipType, string filingType, string ruleKey, string period)
    {
        var plan = Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "full-" + office, TypeCode = trigger, BaseDate = Base },
            Facts = FactSnapshot.Create(
            [
                new("asset.office.st3Code", FactValue.OfText(office)),
                new("asset.ipType", FactValue.OfText(ipType)),
                new("asset.filingType.code", FactValue.OfText(filingType)),
            ]),
            Rules = _release.Rules,
            Calendars = _release.Tree.Calendars,
            Parameters = _release.Tree.Parameters,
            Catalog = _release.Tree.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = _release.Manifest.VersionLabel },
            AsOf = Base,
            CalendarKnownAt = Instant.FromUtc(2027, 3, 1, 0, 0),
        });

        plan.Validate();
        var tasks = plan.Intents.OfType<CreateTaskIntent>().Where(i => i.Rule.RuleKey == ruleKey).ToList();
        tasks.Should().NotBeEmpty("rule " + ruleKey + " fires on " + trigger + " at " + office + "; diagnostics: " + string.Join(" | ", plan.Diagnostics.Select(d => d.Message)));
        var first = tasks[0];
        first.DueDate.Should().NotBeNull();
        first.ComputedDate.Should().Be(Base.Plus(Period(period)));
        first.DueDate!.Value.Should().BeGreaterThanOrEqualTo(first.ComputedDate!.Value);

        // The warning: every intent names its rule's tier, the rule here is a migrated draft, and the plan explanation says so.
        plan.Intents.Should().OnlyContain(i => i.Rule.Assurance != null);
        tasks.Should().OnlyContain(i => i.Rule.Assurance == ContentAssurance.MigratedDraft);
        var text = RuleExplainer.ExplainPlan(plan);
        text.Should().Contain("Warning: " + AssuranceText.NotVerified).And.Contain(ruleKey + " version 1 (migrated-draft)");
    }

    private static NodaTime.Period Period(string iso) => NodaTime.Text.PeriodPattern.NormalizingIso.Parse(iso).GetValueOrThrow();

    /// <summary>The release as the tests read it: the manifest, the bundle bytes, the bundle unpacked into a content tree, compiled.</summary>
    public sealed class Release : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "rules-full-release-" + Guid.NewGuid().ToString("N"));

        public Release()
        {
            var release = Path.Combine(RepoContent.Root, "releases", "2027.Q1-full-draft");
            Manifest = ReleaseManifest.Parse(File.ReadAllBytes(Path.Combine(release, "manifest.json")));
            Bundle = File.ReadAllBytes(Path.Combine(release, "bundle.json"));

            // Unpack exactly what the bundle carries: each artifact's canonical content at its path.
            foreach (var artifact in JsonNode.Parse(Bundle)!["artifacts"]!.AsArray())
            {
                var path = Path.Combine(_folder, artifact!["path"]!.GetValue<string>().Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, artifact["content"]!.ToJsonString());
            }

            Tree = ContentTree.Load(_folder);
            Rules = Tree.Rules.Where(r => r.Document is not null).Select(r => CompiledRule.Compile(r.Document!)).ToList();
        }

        public ReleaseManifest Manifest { get; }

        public byte[] Bundle { get; }

        internal ContentTree Tree { get; }

        internal IReadOnlyList<CompiledRule> Rules { get; }

        public void Dispose()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
    }
}
