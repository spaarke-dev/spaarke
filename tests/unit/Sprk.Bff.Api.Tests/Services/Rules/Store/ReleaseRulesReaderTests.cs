using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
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

    private static ReleaseRulesQuery All(int skip = 0, int top = ReleaseRulesQuery.MaxTop) => new(null, null, null, null, null, skip, top);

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

        var page = (await reader.ListCurrentAsync(new ReleaseRulesQuery(jurisdiction, ipType, ruleType, trigger, text, 0, ReleaseRulesQuery.MaxTop), CancellationToken.None)).Value!;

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

        var page = (await reader.ListCurrentAsync(new ReleaseRulesQuery("WO", null, null, null, null, 0, 1), CancellationToken.None)).Value!;

        page.Facets.Jurisdictions.Should().Equal(new ReleaseRuleFacet("US", 45), new ReleaseRuleFacet("WO", 1));
        page.Facets.IpTypes.Should().Equal(new ReleaseRuleFacet("DESIGN", 17), new ReleaseRuleFacet("PATENT", 27), new ReleaseRuleFacet("TRADEMARK", 14));
        page.Facets.RuleTypes.Should().Equal(
            new ReleaseRuleFacet("CycleSchedule", 12), new ReleaseRuleFacet("DeadlineFamily", 33), new ReleaseRuleFacet("Watch", 1));
        page.Facets.Triggers.Sum(f => f.Count).Should().Be(RuleCount);
        page.Facets.Triggers.Should().Contain(new ReleaseRuleFacet("US.PAT.OA.NONFINAL.MAILED", 1));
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
