using System.Text;
using NodaTime;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Canonical;
using Spaarke.Rules.Tests.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// The contract of the renderer that no snapshot can state (FR-09): every explanation carries the stamp and the tier, nothing is ever
/// shown as verified, the output is the same bytes on every run and under every thread culture, and the roll sentence is driven by
/// the data an intent carries.
/// </summary>
public class ExplanationContractTests
{
    private const string Release = "2027.Q1";
    private const string NotVerified = "draft - not counsel-verified";

    public static IEnumerable<object[]> Tiers() =>
    [
        [ContentAssurance.MigratedDraft, "migrated-draft"],
        [ContentAssurance.HeliosDraft, "helios-draft"],
        [ContentAssurance.AuthoredDraft, "authored-draft"],
    ];

    // Every rendering the renderer makes, by a name, so each contract test runs over all of them.
    private static IEnumerable<(string Name, string Text)> AllRenderings()
    {
        foreach (var name in ExplanationCases.RuleExampleNames())
        {
            yield return ("rule " + name, RuleExplainer.ExplainRule(RuleSnapshotTests.Load(name), Release));
        }

        foreach (var kind in Enum.GetValues<IntentKind>())
        {
            yield return ("intent " + kind, RuleExplainer.ExplainIntent(PlanSamples.Intent(kind), ContentAssurance.MigratedDraft, Release));
        }

        yield return ("trace", RuleExplainer.ExplainTrace(PlanSamples.Trace(), ContentAssurance.HeliosDraft, Release));
        yield return ("plan", RuleExplainer.ExplainPlan(PlanSamples.FullPlan(), _ => ContentAssurance.AuthoredDraft));
    }

    [Theory(DisplayName = "FR-09: a rule of each tier renders its tier text, never verified")]
    [MemberData(nameof(Tiers))]
    public void ExplainRule_EachTier_RendersTheDraftLabel(ContentAssurance tier, string tierName)
    {
        var rule = RuleSnapshotTests.Load("rule.valid.deadline-family") with { Assurance = tier };

        var text = RuleExplainer.ExplainRule(rule, Release);

        Assert.Contains("Assurance: " + NotVerified + " (" + tierName + ":", text, StringComparison.Ordinal);
        Assert.Equal(NotVerified, AssuranceText.NotVerified);
    }

    [Fact(DisplayName = "FR-09: a migrated-draft rule renders 'draft - not counsel-verified'")]
    public void ExplainRule_MigratedDraft_RendersDraftNotCounselVerified()
    {
        var rule = RuleSnapshotTests.Load("rule.valid.deadline-family");
        Assert.Equal(ContentAssurance.MigratedDraft, rule.Assurance);

        var text = RuleExplainer.ExplainRule(rule, Release);

        Assert.Contains("draft - not counsel-verified", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: every rendering names the rule key, version, release, sources and tier")]
    public void EveryRendering_NamesKeyVersionReleaseSourcesAndTier()
    {
        var rendered = 0;
        foreach (var (name, text) in AllRenderings())
        {
            rendered++;
            Assert.True(text.Contains("version ", StringComparison.Ordinal), name + ": no version");
            Assert.True(text.Contains("Release: ", StringComparison.Ordinal) || name == "plan", name + ": no release line");
            Assert.True(text.Contains("Sources: ", StringComparison.Ordinal), name + ": no sources line");
            Assert.True(text.Contains(NotVerified, StringComparison.Ordinal), name + ": no tier");
        }

        Assert.True(rendered >= 17, "the loop covered the renderings");
    }

    [Fact(DisplayName = "FR-09: a rule rendering names the key, the version, the release and each source")]
    public void ExplainRule_NamesKeyVersionReleaseAndSources()
    {
        var text = RuleExplainer.ExplainRule(RuleSnapshotTests.Load("rule.valid.deadline-family"), Release);

        Assert.StartsWith("Rule US-PAT-OA-NONFINAL version 1\n", text, StringComparison.Ordinal);
        Assert.Contains("\nRelease: 2027.Q1\n", text, StringComparison.Ordinal);
        Assert.Contains("35 U.S.C. 133 (35USC133), supports the offset of member bar", text, StringComparison.Ordinal);
        Assert.Contains("37 CFR 1.136(a) (37CFR1.136), supports an extension", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: no release and no sources are said so, never left out")]
    public void ExplainRule_NoReleaseNoSources_SaysSo()
    {
        var rule = RuleSnapshotTests.Load("rule.valid.cycle-schedule-helios");
        Assert.Empty(rule.Sources);

        var text = RuleExplainer.ExplainRule(rule, release: null);

        Assert.Contains("\nRelease: none (not from a release bundle)\n", text, StringComparison.Ordinal);
        Assert.Contains("\nSources: none cited (this draft cites no authority)\n", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: the content hash is shown when the caller has it")]
    public void ExplainRule_WithContentHash_ShowsIt()
    {
        var hash = "sha256:" + new string('c', 64);

        var text = RuleExplainer.ExplainRule(RuleSnapshotTests.Load("rule.valid.watch"), Release, hash);

        Assert.Contains("\nContent hash: " + hash + "\n", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09 negative: nothing is rendered as verified")]
    public void EveryRendering_NeverSaysVerifiedOtherThanNotCounselVerified()
    {
        foreach (var (name, text) in AllRenderings())
        {
            var rest = text.Replace("not counsel-verified", string.Empty, StringComparison.Ordinal);
            Assert.False(rest.Contains("verified", StringComparison.OrdinalIgnoreCase), name + ": says verified outside the draft label");
        }
    }

    [Fact(DisplayName = "FR-09 negative: a rule whose tier is not one of the three drafts is refused")]
    public void ExplainRule_UnknownTier_IsRefused()
    {
        var rule = RuleSnapshotTests.Load("rule.valid.deadline-family") with { Assurance = (ContentAssurance)99 };

        var error = Assert.Throws<ExplanationException>(() => RuleExplainer.ExplainRule(rule, Release));

        Assert.Contains("assurance tier", error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09 negative: a trace, an intent and a plan with no tier are refused")]
    public void ExplainTraceIntentPlan_NoTier_AreRefused()
    {
        Assert.Throws<ExplanationException>(() => RuleExplainer.ExplainTrace(PlanSamples.Trace(), null, Release));
        Assert.Throws<ExplanationException>(() => RuleExplainer.ExplainIntent(PlanSamples.Intent(IntentKind.CreateTask), null, Release));
        Assert.Throws<ExplanationException>(() => RuleExplainer.ExplainIntent(PlanSamples.Intent(IntentKind.CreateTask), (ContentAssurance)42, Release));
        var error = Assert.Throws<ExplanationException>(() => RuleExplainer.ExplainPlan(PlanSamples.FullPlan(), _ => null));
        Assert.Contains("US-PAT-OA-NONFINAL version 7", error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: the output is byte-identical across runs")]
    public void EveryRendering_TwoRuns_AreByteIdentical()
    {
        var first = AllRenderings().ToList();
        var second = AllRenderings().ToList();

        Assert.Equal(first.Count, second.Count);
        for (var i = 0; i < first.Count; i++)
        {
            Assert.Equal(Encoding.UTF8.GetBytes(first[i].Text), Encoding.UTF8.GetBytes(second[i].Text));
        }
    }

    [Theory(DisplayName = "FR-09: the output is byte-identical under any thread culture")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    [InlineData("de-DE")]
    [InlineData("ja-JP")]
    [InlineData("he-IL")]
    public void EveryRendering_AnyCulture_IsByteIdentical(string culture)
    {
        var baseline = AllRenderings().ToList();

        var other = CultureScope.Run(culture, () => AllRenderings().ToList());

        Assert.Equal(baseline.Count, other.Count);
        for (var i = 0; i < baseline.Count; i++)
        {
            Assert.Equal(Encoding.UTF8.GetBytes(baseline[i].Text), Encoding.UTF8.GetBytes(other[i].Text));
        }
    }

    [Fact(DisplayName = "FR-09: the step, test, outcome and trace-step sentences are culture-free too")]
    public void Sentences_AnyCulture_AreIdentical()
    {
        string All() => string.Join(
            "\n",
            ExplanationCases.Steps.Values.Select(RuleExplainer.ExplainStep)
                .Concat(ExplanationCases.Tests.Values.Select(RuleExplainer.ExplainTest))
                .Concat(ExplanationCases.Outcomes.Values.SelectMany(RuleExplainer.ExplainOutcome))
                .Concat(ExplanationCases.TraceSteps.Values.Select(RuleExplainer.ExplainTraceStep)));

        var baseline = All();

        Assert.Equal(baseline, CultureScope.Run("ar-SA", All));
        Assert.Equal(baseline, CultureScope.Run("th-TH", All));
    }

    [Fact(DisplayName = "FR-09: lines end in a line feed only, have no trailing space, and the text is ASCII for ASCII input")]
    public void EveryRendering_IsPlainAsciiLines()
    {
        foreach (var (name, text) in AllRenderings())
        {
            Assert.False(text.Contains('\r', StringComparison.Ordinal), name + ": carriage return");
            Assert.False(text.EndsWith('\n'), name + ": ends with a line break");
            foreach (var line in text.Split('\n'))
            {
                Assert.False(line.EndsWith(' '), name + ": trailing space in '" + line + "'");
            }

            Assert.True(text.All(c => c < 128), name + ": a character outside ASCII");
        }
    }

    [Fact(DisplayName = "FR-09: dates read '12 Mar 2027', never a culture's format")]
    public void Dates_UseTheOneFormat()
    {
        var step = new TraceStep { Operator = "plus", Argument = "P3M", Value = new LocalDate(2027, 3, 5) };

        Assert.Equal("Add 3 months: 5 Mar 2027", RuleExplainer.ExplainTraceStep(step));
        Assert.Equal("Add 3 months: 5 Mar 2027", CultureScope.Run("th-TH", () => RuleExplainer.ExplainTraceStep(step)));
    }

    [Fact(DisplayName = "FR-09: the rolled date reads like the design example, from the data the intent carries")]
    public void ExplainIntent_RolledTask_ReadsTheRollSentence()
    {
        var task = RolledTask(new LocalDate(2027, 2, 28), new LocalDate(2027, 3, 1), "27-28 Feb are a weekend at the USPTO");

        var text = RuleExplainer.ExplainIntent(task, ContentAssurance.MigratedDraft, Release);

        Assert.Contains(
            "Due Monday 1 Mar 2027. Computed 28 Feb 2027, rolled to Monday 1 Mar 2027 because 27-28 Feb are a weekend at the USPTO.",
            text,
            StringComparison.Ordinal);
        Assert.Contains("3. Roll forward to the next open day of the USPTO 2027.1 calendar: Monday 1 Mar 2027", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: the roll sentence follows the data: no roll, no reason and no computed date each read differently")]
    public void ExplainIntent_RollData_DrivesTheSentence()
    {
        var notRolled = RuleExplainer.ExplainIntent(
            RolledTask(new LocalDate(2027, 3, 1), new LocalDate(2027, 3, 1), "1 Mar is an open day at the USPTO"), ContentAssurance.MigratedDraft, Release);
        var noReason = RuleExplainer.ExplainIntent(
            RolledTask(new LocalDate(2027, 2, 28), new LocalDate(2027, 3, 1), null), ContentAssurance.MigratedDraft, Release);
        var noComputed = RuleExplainer.ExplainIntent(
            RolledTask(null, new LocalDate(2027, 3, 1), null), ContentAssurance.MigratedDraft, Release);

        Assert.Contains("Due Monday 1 Mar 2027. Computed 1 Mar 2027, not rolled because 1 Mar is an open day at the USPTO.", notRolled, StringComparison.Ordinal);
        Assert.Contains("Due Monday 1 Mar 2027. Computed 28 Feb 2027, rolled to Monday 1 Mar 2027 (no roll reason recorded).", noReason, StringComparison.Ordinal);
        Assert.Contains("  Due Monday 1 Mar 2027.\n", noComputed, StringComparison.Ordinal);
        Assert.DoesNotContain("rolled", noComputed.Split('\n').Single(l => l.Contains("Due Monday", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: a change to the roll reason changes the text and nothing else (no calendar is hard-coded)")]
    public void ExplainIntent_RollReason_IsTheOnlyThingThatChanges()
    {
        var one = RuleExplainer.ExplainIntent(RolledTask(new LocalDate(2027, 2, 28), new LocalDate(2027, 3, 1), "reason ONE"), ContentAssurance.MigratedDraft, Release);
        var two = RuleExplainer.ExplainIntent(RolledTask(new LocalDate(2027, 2, 28), new LocalDate(2027, 3, 1), "reason TWO"), ContentAssurance.MigratedDraft, Release);

        Assert.NotEqual(one, two);
        Assert.Equal(one.Replace("reason ONE", "reason TWO", StringComparison.Ordinal), two);
    }

    [Fact(DisplayName = "FR-09: a stray line break in a quote or a reason cannot split a line")]
    public void ExplainTrace_LineBreakInQuote_IsOneLine()
    {
        var trace = PlanSamples.Trace() with
        {
            Authorities = [new TraceAuthority { AuthorityCode = "35USC133", Locator = "35 U.S.C. 133", Quote = "first line\r\nsecond line\nthird" }],
        };

        var text = RuleExplainer.ExplainTrace(trace, ContentAssurance.MigratedDraft, Release);

        Assert.Contains("Quote: \"first line second line third\"", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: a rule's own quote is shown verbatim")]
    public void ExplainRule_Quote_IsVerbatim()
    {
        var rule = RuleSnapshotTests.Load("rule.valid.deadline-family") with
        {
            Sources = [new RuleSourceCitation { AuthorityCode = "35USC133", Part = ContentCitationPart.Offset, Locator = "35 U.S.C. 133", Quote = "such period shall not be less than thirty days" }],
        };

        var text = RuleExplainer.ExplainRule(rule, Release);

        Assert.Contains("Quote: \"such period shall not be less than thirty days\"", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: a reserved operator and a reserved outcome say they are not evaluated")]
    public void Reserved_SayTheyAreNotEvaluated()
    {
        foreach (var (name, step) in ExplanationCases.Steps.Where(pair => pair.Key.Contains("reserved", StringComparison.Ordinal)))
        {
            Assert.Contains("reserved in this version", RuleExplainer.ExplainStep(step), StringComparison.Ordinal);
            Assert.Contains("not evaluated", RuleExplainer.ExplainStep(step), StringComparison.Ordinal);
            Assert.NotNull(name);
        }

        foreach (var (_, outcome) in ExplanationCases.Outcomes.Where(pair => pair.Key.Contains("reserved", StringComparison.Ordinal)))
        {
            Assert.Contains("not evaluated", string.Join("\n", RuleExplainer.ExplainOutcome(outcome)), StringComparison.Ordinal);
        }
    }

    [Fact(DisplayName = "FR-09: an operator the renderer has no sentence for shows the date library's own line, never nothing")]
    public void ExplainTraceStep_UnknownOperator_ShowsTheDateLibraryLine()
    {
        var step = new TraceStep { Operator = "futureOperator", Argument = "x", Value = new LocalDate(2027, 3, 8) };

        Assert.Equal(step.Render(), RuleExplainer.ExplainTraceStep(step));
    }

    [Fact(DisplayName = "FR-09: a missing anchor reads 'cannot start' and names every fact")]
    public void ExplainTraceStep_MissingAnchor_NamesTheFacts()
    {
        var step = new TraceStep { Operator = "anchor", Argument = "action.baseDate|asset.dates.filing" };

        Assert.Equal("Cannot start: no date for action.baseDate or asset.dates.filing", RuleExplainer.ExplainTraceStep(step));
    }

    private static CreateTaskIntent RolledTask(LocalDate? computed, LocalDate due, string? reason) =>
        (CreateTaskIntent)PlanSamples.Intent(IntentKind.CreateTask) with { ComputedDate = computed, DueDate = due, RollReason = reason };
}
