using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Explanation;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Store;

/// <summary>
/// spaarke-rules-engine-r1 task 606a (FR-39): the rules browser reads. The release is the real committed one (<c>2027.Q1-draft</c>: 46 rule versions,
/// offices US and WO), stored through the real importer and store over in-memory files.
/// </summary>
public sealed class ReleaseRulesReaderTests
{
    private const int RuleCount = 46;

    private static ReleaseRulesQuery All(int skip = 0, int top = ReleaseRulesQuery.MaxTop) => new(null, null, null, null, null, null, skip, top);

    private static async Task<(RulesStoreRig Rig, ReleaseRulesReader Reader, VerifiedReleaseCache Cache)> ImportedAsync(bool scanning = false)
    {
        var rig = new RulesStoreRig(scanning);
        var import = await rig.ImportAsync();
        if (!scanning)
        {
            import.Outcome.Should().Be(ReleaseImportOutcome.Applied);
        }

        var cache = new VerifiedReleaseCache();
        return (rig, new ReleaseRulesReader(rig.Store, cache, NullLogger<ReleaseRulesReader>.Instance), cache);
    }

    [Fact(DisplayName = "List: every rule version of the applied release, with the release header, in rule key then version order")]
    public async Task List_AnswersTheAppliedRelease()
    {
        var (_, reader, _) = await ImportedAsync();

        var result = await reader.ListCurrentAsync(All(), CancellationToken.None);

        result.Outcome.Should().Be(ReleaseRulesOutcome.Found);
        var page = result.Value!;
        page.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        page.VersionLabel.Should().Be("2027.Q1-draft");
        page.ContentHash.Should().Be(RulesReleaseFiles.ManifestHash);
        page.Total.Should().Be(RuleCount);
        page.Items.Should().HaveCount(RuleCount);
        page.Items.Select(i => i.RuleKey).Should().BeInAscendingOrder(StringComparer.Ordinal);
    }

    [Fact(DisplayName = "Item shape: key, version, title, type, jurisdictions, IP types, trigger, tier code and a not-verified label, dates, source count")]
    public async Task List_ItemShape()
    {
        var (_, reader, _) = await ImportedAsync();
        var rule = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!.Rules.Single(r => r.Document.RuleKey == "US-PAT-OA-NONFINAL").Document;

        var item = (await reader.ListCurrentAsync(All(), CancellationToken.None)).Value!.Items.Single(i => i.RuleKey == "US-PAT-OA-NONFINAL");

        item.Version.Should().Be(rule.Version);
        item.Title.Should().Be("US non-final rejection: response block");
        item.RuleType.Should().Be("DeadlineFamily");
        item.Jurisdictions.Should().Equal("US");
        item.IpTypes.Should().Equal(rule.Scope.IpTypes.Select(Spaarke.Rules.Model.ContentEnumNames.ToSchemaName)).And.Contain("PATENT");
        item.Trigger.Should().Be("US.PAT.OA.NONFINAL.MAILED");
        item.Assurance.Should().BeOneOf("migrated-draft", "helios-draft", "authored-draft");
        item.AssuranceLabel.Should().StartWith(AssuranceText.NotVerified);
        item.EffectiveFrom.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}$");
        item.SourceCount.Should().Be(rule.Sources.Count).And.BePositive();
    }

    [Theory(DisplayName = "Filters: jurisdiction, IP type, rule type, trigger and text each narrow the list (case ignored)")]
    [InlineData("wo", null, null, null, null, 1)]
    [InlineData("US", null, null, null, null, 45)]
    [InlineData(null, "design", null, null, null, 17)]
    [InlineData(null, "TRADEMARK", null, null, null, 14)]
    [InlineData(null, null, "watch", null, null, 1)]
    [InlineData(null, null, "CycleSchedule", null, null, 12)]
    [InlineData(null, null, null, "us.pat.oa.nonfinal.mailed", null, 1)]
    [InlineData(null, null, null, null, "non-final rejection", 1)]
    [InlineData(null, null, null, null, "us-des-", 5)]
    [InlineData("US", "PATENT", "DeadlineFamily", "US.PAT.OA.NONFINAL.MAILED", null, 1)]
    [InlineData("FR", null, null, null, null, 0)]
    [InlineData(null, "SPACESHIP", null, null, null, 0)]
    public async Task List_Filters(string? jurisdiction, string? ipType, string? ruleType, string? trigger, string? text, int expected)
    {
        var (_, reader, _) = await ImportedAsync();

        var page = (await reader.ListCurrentAsync(new ReleaseRulesQuery(jurisdiction, ipType, ruleType, trigger, null, text, 0, ReleaseRulesQuery.MaxTop), CancellationToken.None)).Value!;

        page.Total.Should().Be(expected);
        page.Items.Should().HaveCount(expected);
        if (jurisdiction is not null && expected > 0)
        {
            page.Items.Should().OnlyContain(i => i.Jurisdictions.Contains(jurisdiction, StringComparer.OrdinalIgnoreCase));
        }
    }

    [Fact(DisplayName = "Paging: skip and top give consecutive, non-overlapping pages; the total is of all pages")]
    public async Task List_Pages()
    {
        var (_, reader, _) = await ImportedAsync();
        var all = (await reader.ListCurrentAsync(All(), CancellationToken.None)).Value!.Items;

        var first = (await reader.ListCurrentAsync(All(0, 20), CancellationToken.None)).Value!;
        var second = (await reader.ListCurrentAsync(All(20, 20), CancellationToken.None)).Value!;
        var last = (await reader.ListCurrentAsync(All(40, 20), CancellationToken.None)).Value!;
        var beyond = (await reader.ListCurrentAsync(All(100, 20), CancellationToken.None)).Value!;

        first.Items.Should().BeEquivalentTo(all.Take(20), o => o.WithStrictOrdering());
        second.Items.Should().BeEquivalentTo(all.Skip(20).Take(20), o => o.WithStrictOrdering());
        first.Items.Select(i => i.RuleKey).Should().NotIntersectWith(second.Items.Select(i => i.RuleKey));
        last.Items.Should().HaveCount(RuleCount - 40);
        beyond.Items.Should().BeEmpty();
        new[] { first, second, last, beyond }.Should().OnlyContain(p => p.Total == RuleCount && p.Top == 20);
        second.Skip.Should().Be(20);
    }

    [Fact(DisplayName = "Facets: every value over the whole release with its count, whatever the filter")]
    public async Task List_FacetsCoverTheWholeRelease()
    {
        var (_, reader, _) = await ImportedAsync();

        var page = (await reader.ListCurrentAsync(new ReleaseRulesQuery("WO", null, null, null, null, null, 0, 1), CancellationToken.None)).Value!;

        page.Facets.Jurisdictions.Should().Equal(new ReleaseRuleFacet("US", 45), new ReleaseRuleFacet("WO", 1));
        page.Facets.IpTypes.Should().Equal(new ReleaseRuleFacet("DESIGN", 17), new ReleaseRuleFacet("PATENT", 27), new ReleaseRuleFacet("TRADEMARK", 14));
        page.Facets.RuleTypes.Should().Equal(
            new ReleaseRuleFacet("CycleSchedule", 12), new ReleaseRuleFacet("DeadlineFamily", 33), new ReleaseRuleFacet("Watch", 1));
        page.Facets.Triggers.Sum(f => f.Count).Should().Be(RuleCount);
        page.Facets.Triggers.Should().Contain(new ReleaseRuleFacet("US.PAT.OA.NONFINAL.MAILED", 1));
    }

    // ── A rule with a list of triggers (task 405ad) ──────────────────────────────────────────────────────────────────────────

    private static async Task<ReleaseRulesReader> ImportedWithAListAsync()
    {
        var rig = new RulesStoreRig();
        var (bundle, manifest) = RulesReleaseFiles.WithTriggerList();
        var import = await rig.ImportAsync(bundle, manifest);
        import.Outcome.Should().Be(ReleaseImportOutcome.Applied, import.Detail);
        return new ReleaseRulesReader(rig.Store, new VerifiedReleaseCache(), NullLogger<ReleaseRulesReader>.Instance);
    }

    private static ReleaseRulesQuery ByTrigger(string trigger) => new(null, null, null, trigger, null, null, 0, ReleaseRulesQuery.MaxTop);

    [Theory(DisplayName = "405ad: the trigger filter finds a rule by each code of its list (case ignored)")]
    [InlineData("US.TM.RENEWAL.FILED")]
    [InlineData("us.tm.renewal.not_payable")]
    public async Task Filter_FindsTheRuleByEitherTrigger(string trigger)
    {
        var reader = await ImportedWithAListAsync();

        var page = (await reader.ListCurrentAsync(ByTrigger(trigger), CancellationToken.None)).Value!;

        page.Items.Select(i => i.RuleKey).Should().Equal(RulesReleaseFiles.ListRuleKey);
    }

    [Theory(DisplayName = "405ad: the trigger filter does not find the rule by a code that is not in its list, or by a part of one")]
    [InlineData("US.TM.S71.FILED")]
    [InlineData("US.TM.RENEWAL")]
    public async Task Filter_ByAnotherCode_DoesNotFindIt(string trigger)
    {
        var reader = await ImportedWithAListAsync();

        var page = (await reader.ListCurrentAsync(ByTrigger(trigger), CancellationToken.None)).Value!;

        page.Items.Select(i => i.RuleKey).Should().NotContain(RulesReleaseFiles.ListRuleKey);
    }

    [Fact(DisplayName = "405ad: a rule with one trigger answers trigger as before, and triggers with the same code")]
    public async Task SingleTrigger_AnswerIsAsBefore()
    {
        var reader = await ImportedWithAListAsync();

        var item = Json((await reader.ListCurrentAsync(All(), CancellationToken.None)).Value!.Items.Single(i => i.RuleKey == "US-PAT-OA-NONFINAL"));
        var detail = Json((await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None)).Value!);

        foreach (var answer in new[] { item, detail })
        {
            answer["trigger"]!.GetValue<string>().Should().Be("US.PAT.OA.NONFINAL.MAILED");
            answer["triggers"]!.AsArray().Select(t => t!.GetValue<string>()).Should().Equal("US.PAT.OA.NONFINAL.MAILED");
        }
    }

    [Fact(DisplayName = "405ad: a rule with a list answers triggers with the whole list in its order, and leaves trigger out")]
    public async Task ListRule_LeavesTriggerOut_AndGivesTriggers()
    {
        var reader = await ImportedWithAListAsync();

        var item = Json((await reader.ListCurrentAsync(All(), CancellationToken.None)).Value!.Items.Single(i => i.RuleKey == RulesReleaseFiles.ListRuleKey));
        var detail = Json((await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, RulesReleaseFiles.ListRuleKey, null, CancellationToken.None)).Value!);

        foreach (var answer in new[] { item, detail })
        {
            answer.ContainsKey("trigger").Should().BeFalse();
            answer["triggers"]!.AsArray().Select(t => t!.GetValue<string>()).Should().Equal(RulesReleaseFiles.ListTriggers);
        }
    }

    [Fact(DisplayName = "405ad: the trigger facet counts a rule under each code of its list")]
    public async Task Facets_CountEachTrigger()
    {
        var reader = await ImportedWithAListAsync();

        var facets = (await reader.ListCurrentAsync(All(), CancellationToken.None)).Value!.Facets.Triggers;

        facets.Should().Contain(RulesReleaseFiles.ListTriggers.Select(code => new ReleaseRuleFacet(code, 1)));
        facets.Sum(f => f.Count).Should().Be(RuleCount + 1);
    }

    [Theory(DisplayName = "405ad: a release with a marker answers neither the list nor a rule; both say which rule and which kind")]
    [MemberData(nameof(Spaarke.Rules.Tests.Bundles.UnknownMarkerCases.Kinds), MemberType = typeof(Spaarke.Rules.Tests.Bundles.UnknownMarkerCases))]
    public async Task ReleaseWithAMarker_IsRefusedByName(string kind)
    {
        var (rig, reader, _) = await ImportedAsync();
        var (release, ruleKey) = RulesReleaseFiles.WithMarker(kind);
        rig.ReplaceStored(release);

        var list = await reader.ListCurrentAsync(All(), CancellationToken.None);
        var rule = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None);

        list.Outcome.Should().Be(ReleaseRulesOutcome.Unavailable);
        rule.Outcome.Should().Be(ReleaseRulesOutcome.Unavailable);
        foreach (var (code, detail) in new[] { (list.ErrorCode, list.Detail), (rule.ErrorCode, rule.Detail) })
        {
            code.Should().Be(ReleaseImportErrors.UnknownMarker);
            detail.Should().Contain(ruleKey).And.Contain(kind);
        }
    }

    private static System.Text.Json.Nodes.JsonObject Json<T>(T answer) =>
        System.Text.Json.JsonSerializer.SerializeToNode(answer, System.Text.Json.JsonSerializerOptions.Web)!.AsObject();

    // ── Stage (task 606b): an optional rule field, an item field, a filter and a facet; a rule with none is "unset" ──────────

    private static readonly IReadOnlyDictionary<string, string> Staged = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["US-PAT-OA-NONFINAL"] = "PROSECUTION",
        ["US-PAT-OA-FINAL"] = "PROSECUTION",
        ["US-PAT-MAINT-FEE"] = "MAINTENANCE",
        ["US-PAT-APPEAL-BRIEF"] = "APPEALS",
        ["US-PAT-ISSUE-FEE"] = "GRANT",
    };

    private static async Task<(RulesStoreRig Rig, ReleaseRulesReader Reader)> ImportedStagedAsync()
    {
        var rig = new RulesStoreRig();
        var (bundle, manifest) = RulesReleaseFiles.WithStages(Staged);
        (await rig.ImportAsync(bundle, manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        return (rig, new ReleaseRulesReader(rig.Store, new VerifiedReleaseCache(), NullLogger<ReleaseRulesReader>.Instance));
    }

    private static ReleaseRulesQuery ByStage(string stage) => new(null, null, null, null, stage, null, 0, ReleaseRulesQuery.MaxTop);

    [Fact(DisplayName = "Stage: a release cut before 606b declares no stage, so every item has none, the facet is all unset and the unset filter returns every rule")]
    public async Task Stage_ReleaseWithoutStages_IsAllUnset()
    {
        var (_, reader, _) = await ImportedAsync();

        var page = (await reader.ListCurrentAsync(All(), CancellationToken.None)).Value!;
        var unset = (await reader.ListCurrentAsync(ByStage("unset"), CancellationToken.None)).Value!;
        var filing = (await reader.ListCurrentAsync(ByStage("FILING"), CancellationToken.None)).Value!;

        page.Items.Should().OnlyContain(i => i.Stage == null);
        page.Facets.Stages.Should().Equal(new ReleaseRuleFacet("unset", RuleCount));
        unset.Total.Should().Be(RuleCount);
        filing.Total.Should().Be(0);
    }

    [Fact(DisplayName = "Stage: the item carries the rule's stage in its schema spelling, a rule with none carries null, and the detail carries it too")]
    public async Task Stage_ItemAndDetail_CarryTheStage()
    {
        var (_, reader) = await ImportedStagedAsync();

        var items = (await reader.ListCurrentAsync(All(), CancellationToken.None)).Value!.Items.ToDictionary(i => i.RuleKey, StringComparer.Ordinal);
        var staged = (await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-APPEAL-BRIEF", null, CancellationToken.None)).Value!;
        var unstaged = (await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-RCE", null, CancellationToken.None)).Value!;

        items["US-PAT-OA-NONFINAL"].Stage.Should().Be("PROSECUTION");
        items["US-PAT-MAINT-FEE"].Stage.Should().Be("MAINTENANCE");
        items["US-PAT-RCE"].Stage.Should().BeNull();
        items.Values.Count(i => i.Stage is not null).Should().Be(Staged.Count);
        staged.Stage.Should().Be("APPEALS");
        unstaged.Stage.Should().BeNull();
    }

    [Theory(DisplayName = "Stage filter: a stage narrows the list to the rules that declare it (case ignored); unset returns the rules that declare none")]
    [InlineData("PROSECUTION", 2)]
    [InlineData("prosecution", 2)]
    [InlineData("Maintenance", 1)]
    [InlineData("GRANT", 1)]
    [InlineData("APPEALS", 1)]
    [InlineData("FILING", 0)]
    [InlineData("unset", RuleCount - 5)]
    [InlineData("UNSET", RuleCount - 5)]
    public async Task Stage_Filter_Narrows(string stage, int expected)
    {
        var (_, reader) = await ImportedStagedAsync();

        var page = (await reader.ListCurrentAsync(ByStage(stage), CancellationToken.None)).Value!;

        page.Total.Should().Be(expected);
        page.Items.Should().HaveCount(expected);
        page.Items.Any(i => !string.Equals(i.Stage ?? "unset", stage, StringComparison.OrdinalIgnoreCase)).Should().BeFalse("every item has the stage asked for");
    }

    [Fact(DisplayName = "Stage facet: each stage with its count and the rules with none as unset, over the whole release whatever the filter, sorted by value")]
    public async Task Stage_Facet_CoversTheWholeRelease()
    {
        var (_, reader) = await ImportedStagedAsync();

        var page = (await reader.ListCurrentAsync(ByStage("GRANT"), CancellationToken.None)).Value!;

        page.Total.Should().Be(1);
        page.Facets.Stages.Should().Equal(
            new ReleaseRuleFacet("APPEALS", 1), new ReleaseRuleFacet("GRANT", 1), new ReleaseRuleFacet("MAINTENANCE", 1),
            new ReleaseRuleFacet("PROSECUTION", 2), new ReleaseRuleFacet("unset", RuleCount - 5));
    }

    [Fact(DisplayName = "Stage filter: combined with the other filters it narrows further (all filters apply together)")]
    public async Task Stage_Filter_CombinesWithTheOthers()
    {
        var (_, reader) = await ImportedStagedAsync();

        var both = (await reader.ListCurrentAsync(new ReleaseRulesQuery("US", "PATENT", "DeadlineFamily", null, "PROSECUTION", null, 0, ReleaseRulesQuery.MaxTop), CancellationToken.None)).Value!;
        var wrongType = (await reader.ListCurrentAsync(new ReleaseRulesQuery(null, null, "CycleSchedule", null, "PROSECUTION", null, 0, ReleaseRulesQuery.MaxTop), CancellationToken.None)).Value!;

        both.Items.Select(i => i.RuleKey).Should().Equal("US-PAT-OA-FINAL", "US-PAT-OA-NONFINAL");
        wrongType.Total.Should().Be(0);
    }

    [Fact(DisplayName = "List: no applied release is NotFound none_applied")]
    public async Task List_NoRelease()
    {
        var rig = new RulesStoreRig();
        var reader = new ReleaseRulesReader(rig.Store, new VerifiedReleaseCache(), NullLogger<ReleaseRulesReader>.Instance);

        var result = await reader.ListCurrentAsync(All(), CancellationToken.None);

        result.Outcome.Should().Be(ReleaseRulesOutcome.NotFound);
        result.ErrorCode.Should().Be("rules.release.none_applied");
    }

    [Fact(DisplayName = "List: an applied release whose files are gone is Unavailable store_unavailable (fail closed), never an empty list")]
    public async Task List_BrokenRelease()
    {
        var (rig, reader, _) = await ImportedAsync();
        rig.Cache.Invalidate("environment");
        rig.Files.Dataverse.Rows.Clear();

        var result = await reader.ListCurrentAsync(All(), CancellationToken.None);

        result.Outcome.Should().Be(ReleaseRulesOutcome.Unavailable);
        result.ErrorCode.Should().Be(ReleaseImportErrors.StoreUnavailable);
        result.Value.Should().BeNull();
    }

    [Fact(DisplayName = "Detail: controlled English (the renderer's bytes), sources, tier; the highest version when none is asked for")]
    public async Task Detail_AnswersTheRule()
    {
        var (_, reader, _) = await ImportedAsync();
        var rule = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!.Rules.Single(r => r.Document.RuleKey == "US-PAT-OA-NONFINAL");

        var result = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None);

        result.Outcome.Should().Be(ReleaseRulesOutcome.Found);
        var detail = result.Value!;
        detail.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        detail.RuleKey.Should().Be("US-PAT-OA-NONFINAL");
        detail.Version.Should().Be(rule.Document.Version);
        detail.ContentHash.Should().Be(rule.ContentHash);
        detail.Explanation.Should().Be(RuleExplainer.ExplainRule(rule.Document, RulesReleaseFiles.ReleaseId, rule.ContentHash));
        detail.Explanation.Should().Contain(AssuranceText.NotVerified).And.Contain(RulesReleaseFiles.ReleaseId);
        detail.AssuranceLabel.Should().StartWith(AssuranceText.NotVerified);
        detail.Sources.Should().Equal(rule.Document.Sources.Select(s => new ProvenanceSource(s.AuthorityCode, s.Edition, s.Locator, s.Quote, s.Url)));
        detail.Trigger.Should().Be("US.PAT.OA.NONFINAL.MAILED");
    }

    [Fact(DisplayName = "Detail: no rule of the release is explained with the word Missed (user-visible text says Date passed)")]
    public async Task Detail_NeverSaysMissed()
    {
        var (_, reader, _) = await ImportedAsync();
        var keys = (await reader.ListCurrentAsync(All(), CancellationToken.None)).Value!.Items.Select(i => i.RuleKey).ToList();

        foreach (var key in keys)
        {
            var detail = (await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, key, null, CancellationToken.None)).Value!;
            detail.Explanation.Should().NotContain("Missed", "rule {0}", key);
            detail.AssuranceLabel.Should().NotContain("Missed");
        }
    }

    [Fact(DisplayName = "Detail: the version asked for is answered; a version the release does not hold is rule not_found")]
    public async Task Detail_Version()
    {
        var (_, reader, _) = await ImportedAsync();

        var one = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", 1, CancellationToken.None);
        var absent = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", 99, CancellationToken.None);

        one.Value!.Version.Should().Be(1);
        absent.Outcome.Should().Be(ReleaseRulesOutcome.NotFound);
        absent.ErrorCode.Should().Be(ReleaseRulesErrors.RuleNotFound);
    }

    [Theory(DisplayName = "Detail: a rule key the release does not hold is rule not_found (key match is exact)")]
    [InlineData("US-PAT-NOPE")]
    [InlineData("us-pat-oa-nonfinal")]
    public async Task Detail_UnknownRule(string ruleKey)
    {
        var (_, reader, _) = await ImportedAsync();

        var result = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, ruleKey, null, CancellationToken.None);

        result.Outcome.Should().Be(ReleaseRulesOutcome.NotFound);
        result.ErrorCode.Should().Be(ReleaseRulesErrors.RuleNotFound);
    }

    [Theory(DisplayName = "Detail: a release that is not stored, or an id that cannot name one, is release not_found (never an exception)")]
    [InlineData("docketing/us/2099.Q1-draft")]
    [InlineData(" ")]
    [InlineData(" docketing/us/2027.Q1-draft")]
    public async Task Detail_UnknownRelease(string releaseId)
    {
        var (_, reader, _) = await ImportedAsync();

        var result = await reader.ReadRuleAsync(releaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None);

        result.Outcome.Should().Be(ReleaseRulesOutcome.NotFound);
        result.ErrorCode.Should().Be(ReleaseRulesErrors.ReleaseNotFound);
    }

    [Fact(DisplayName = "Detail: a superseded release is read by its own id (history, not gone) and then held in the verified cache")]
    public async Task Detail_SupersededRelease()
    {
        var (rig, reader, cache) = await ImportedAsync();
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        var (bundle, manifest) = RulesReleaseFiles.Another("docketing/us/2027.Q2-draft");
        (await rig.ImportAsync(bundle, manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);

        var old = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None);
        var calls = rig.Files.Gateway.Calls.Count;
        var again = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None);

        old.Value!.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        old.Value.Explanation.Should().Contain(RulesReleaseFiles.ReleaseId);
        again.Value.Should().BeEquivalentTo(old.Value);
        rig.Files.Gateway.Calls.Count.Should().Be(calls, "the verified bundle of the earlier release is held");
        cache.Count.Should().Be(1);
    }

    [Fact(DisplayName = "Detail: a release whose files are gone is Unavailable store_unavailable, not not_found")]
    public async Task Detail_BrokenRelease()
    {
        var (rig, reader, _) = await ImportedAsync();
        rig.Cache.Invalidate("environment");
        rig.Files.Dataverse.Rows.Clear();

        var result = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None);

        result.Outcome.Should().Be(ReleaseRulesOutcome.Unavailable);
        result.ErrorCode.Should().Be(ReleaseImportErrors.StoreUnavailable);
    }

    [Fact(DisplayName = "Detail: a release whose scan is pending is never applied, so it is release not_found (404), before and after the scan clears")]
    public async Task Detail_NeverAppliedRelease_IsNotFound()
    {
        var (rig, reader, _) = await ImportedAsync(scanning: true);

        var pending = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None);
        rig.ScanAllClean();
        var afterScan = await reader.ReadRuleAsync(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL", null, CancellationToken.None);

        pending.Outcome.Should().Be(ReleaseRulesOutcome.NotFound);
        pending.ErrorCode.Should().Be(ReleaseRulesErrors.ReleaseNotFound);
        afterScan.Outcome.Should().Be(ReleaseRulesOutcome.NotFound, "the scan clearing does not apply the release; only an import does");
        afterScan.ErrorCode.Should().Be(ReleaseRulesErrors.ReleaseNotFound);
    }
}
