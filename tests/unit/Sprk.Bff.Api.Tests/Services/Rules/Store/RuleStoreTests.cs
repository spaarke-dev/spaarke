using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Store;

/// <summary>spaarke-rules-engine-r1 task 210: the rules store reads the applied release, verifies its stored files and serves a cached compiled index.</summary>
public sealed class RuleStoreTests
{
    private const string Tenant = "tenant-a";
    private const string Settings = "settings-1";

    private static async Task<RulesStoreRig> ImportedAsync(bool scanning = false)
    {
        var rig = new RulesStoreRig(scanning);
        (await rig.ImportAsync()).Outcome.Should().Be(scanning ? ReleaseImportOutcome.PendingScan : ReleaseImportOutcome.Applied);
        return rig;
    }

    [Fact(DisplayName = "Load (AC 4): nothing applied loads nothing (NoRelease), not an empty index")]
    public async Task NoRelease()
    {
        var rig = new RulesStoreRig();

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.NoRelease);
        load.Index.Should().BeNull();
    }

    [Fact(DisplayName = "Load (AC 4): the applied release loads as a compiled index of the bundle's rules, with the calendars from the bundle")]
    public async Task LoadsTheAppliedRelease()
    {
        var rig = await ImportedAsync();
        var expected = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!;

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Loaded);
        load.Index!.Content.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        load.Index.Content.Rules.Should().HaveCount(expected.Rules.Count).And.NotBeEmpty();
        load.Index.Content.Calendars!.CalendarIds.Should().BeEquivalentTo(expected.Calendars!.CalendarIds).And.NotBeEmpty();
        load.Index.Key.Should().Be(new CompiledIndexKey(Tenant, RulesReleaseFiles.ReleaseId, RulesReleaseFiles.ManifestHash, Settings));
        load.Release!.RuleSetId.Should().Be(RulesStoreRig.RuleSetId);
    }

    [Fact(DisplayName = "Cache (AC 4): a second load for the same key builds nothing and returns the same index; the bundle is not read again")]
    public async Task SecondLoad_IsCached()
    {
        var rig = await ImportedAsync();
        var first = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);
        var opensAfterFirst = rig.Files.Gateway.Calls.Count(c => c.StartsWith("open", StringComparison.Ordinal));

        var second = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        second.Index.Should().BeSameAs(first.Index);
        rig.Cache.Builds.Should().Be(1);
        rig.Files.Gateway.Calls.Count(c => c.StartsWith("open", StringComparison.Ordinal)).Should().Be(opensAfterFirst);
    }

    [Fact(DisplayName = "Cache: a new settings version builds again; a second tenant has its own index; neither leaks the other's")]
    public async Task SettingsVersionAndTenant_AreKeyParts()
    {
        var rig = await ImportedAsync();
        var a1 = (await rig.Store.LoadCurrentAsync("tenant-a", "settings-1", CancellationToken.None)).Index!;
        var b1 = (await rig.Store.LoadCurrentAsync("tenant-b", "settings-1", CancellationToken.None)).Index!;
        var a2 = (await rig.Store.LoadCurrentAsync("tenant-a", "settings-2", CancellationToken.None)).Index!;

        rig.Cache.Builds.Should().Be(3);
        b1.Should().NotBeSameAs(a1);
        a2.Key.SettingsVersion.Should().Be("settings-2");
        (await rig.Store.LoadCurrentAsync("tenant-b", "settings-1", CancellationToken.None)).Index.Should().BeSameAs(b1, "tenant-b's index was not dropped by tenant-a's rebuild");
        rig.Cache.Builds.Should().Be(3);
    }

    [Fact(DisplayName = "Cache (AC 5): a newly applied release invalidates the cache: the next load builds the new release, never the old index")]
    public async Task NewRelease_BuildsAnew()
    {
        var rig = await ImportedAsync();
        var before = (await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None)).Index!;
        // A later applied release (record time: the latest sprk_appliedon wins), whose files are stored the way the importer stores them.
        var next = await StoreSecondReleaseAsync(rig, "docketing/us/2027.Q2-draft", rig.Time.GetUtcNow().UtcDateTime.AddDays(1));

        var after = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        after.State.Should().Be(RuleStoreLoadState.Loaded);
        after.Release!.ReleaseId.Should().Be(next);
        after.Index.Should().NotBeSameAs(before);
        after.Index!.Content.ReleaseId.Should().Be(next);
        rig.Cache.Builds.Should().Be(2);
    }

    [Fact(DisplayName = "Cache: 16 concurrent first loads share one build (single flight)")]
    public async Task ConcurrentLoads_BuildOnce()
    {
        var rig = await ImportedAsync();

        var loads = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None)));

        rig.Cache.Builds.Should().Be(1);
        loads.Select(l => l.Index).Distinct().Should().HaveCount(1);
    }

    [Fact(DisplayName = "Applied (record time): of two applied releases the later sprk_appliedon is the applied one; a Draft, a Retired and a not-yet-applied row are never it")]
    public async Task LatestAppliedWins_OthersAreNever()
    {
        var rig = new RulesStoreRig();
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("docketing/us/a", HashOf("a"), t));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("docketing/us/b", HashOf("b"), t.AddDays(2)));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("docketing/us/draft", HashOf("d"), t.AddDays(9), status: RuleSetService.RuleSetDraft));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("docketing/us/retired", HashOf("r"), t.AddDays(8), status: 2, state: 1));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("docketing/us/never", HashOf("n"), appliedOn: null));

        var applied = await rig.Store.ReadAppliedReleaseAsync(CancellationToken.None);

        applied.State.Should().Be(AppliedReleaseState.Found);
        applied.Release!.ReleaseId.Should().Be("docketing/us/b");
    }

    [Theory(DisplayName = "405as must-fire: the releases in force since a moment: the later ones and the one in force at it, and past a withdrawn one also the one before it")]
    [InlineData(5, "e,d")]
    [InlineData(4, "e,d")]
    [InlineData(3, "e,d,c,b")]
    [InlineData(1, "e,d,c,b,a")]
    [InlineData(-1, "e,d,c,b,a")]
    public async Task ReleasesInForceSince(int day, string expected)
    {
        var rig = new RulesStoreRig();
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("a", HashOf("a"), t));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("b", HashOf("b"), t.AddDays(2)));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("c", HashOf("c"), t.AddDays(3), status: 2, state: 1));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("d", HashOf("d"), t.AddDays(4)));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("e", HashOf("e"), t.AddDays(9)));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("never", HashOf("n"), appliedOn: null));

        var releases = await rig.Store.ReadReleasesInForceSinceAsync(t.AddDays(day), CancellationToken.None);

        releases.Select(r => r.ReleaseId).Should().Equal(expected.Split(','));
    }

    [Theory(DisplayName = "405as must-fire: an answer about the releases in force that is not whole, or holds another row, is thrown")]
    [InlineData("nothing")]
    [InlineData("another domain's row")]
    [InlineData("a row without its moment")]
    [InlineData("more than are read")]
    public async Task ReleasesInForceSince_AnswerThatIsNotWhole(string answer)
    {
        var rig = new RulesStoreRig();
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        rig.RuleSets.Mock.Setup(m => m.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(answer switch
        {
            "nothing" => null!,
            "another domain's row" => new EntityCollection([RulesStoreRig.ReleaseRow("x", HashOf("x"), t, domain: RuleDomains.PolicyDomainBilling)]),
            "a row without its moment" => new EntityCollection([RulesStoreRig.ReleaseRow("x", HashOf("x"), appliedOn: null)]),
            _ => new EntityCollection([.. Enumerable.Range(1, 201).Select(i => RulesStoreRig.ReleaseRow($"r{i}", HashOf("x"), t.AddDays(i)))]),
        });

        await FluentActions.Awaiting(() => rig.Store.ReadReleasesInForceSinceAsync(t, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName = "Isolation (302): a Billing, an Ontology, an empty-domain and a Firm-scope row never become the applied release, even when newer")]
    public async Task OtherDomainsAndScopes_AreNeverTheRelease()
    {
        var rig = new RulesStoreRig();
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("docketing/us/real", HashOf("real"), t));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("x/billing", HashOf("1"), t.AddDays(5), domain: RuleDomains.PolicyDomainBilling));
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("x/ontology", HashOf("2"), t.AddDays(5), domain: RuleDomains.PolicyDomainOntology));
        var empty = RulesStoreRig.ReleaseRow("x/empty", HashOf("3"), t.AddDays(5));
        empty.Attributes.Remove(RuleDomains.PolicyDomainColumn);
        rig.RuleSets.Add(empty);
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow("x/firm", HashOf("4"), t.AddDays(5), scope: 100000001));

        var applied = await rig.Store.ReadAppliedReleaseAsync(CancellationToken.None);

        applied.Release!.ReleaseId.Should().Be("docketing/us/real");
        var query = rig.RuleSets.Queries.Single();
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == RuleDomains.PolicyDomainColumn && c.Operator == ConditionOperator.Equal && (int)c.Values[0] == RuleDomains.PolicyDomainDocketing);
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_scope" && (int)c.Values[0] == ReleaseManifestRow.ScopeOfficial);
    }

    [Theory(DisplayName = "Isolation (302): a query that LOST its filter still cannot make another domain's row (or a row with no domain) the release: the per-row re-check refuses it")]
    [InlineData(RuleDomains.PolicyDomainBilling)]
    [InlineData(RuleDomains.PolicyDomainOntology)]
    [InlineData(-1)]
    public async Task LostFilter_RowRecheck_Refuses(int domain)
    {
        var strict = new Mock<IGenericEntityService>(MockBehavior.Strict);
        var row = RulesStoreRig.ReleaseRow("x/other", HashOf("x"), DateTime.UtcNow, domain: domain);
        if (domain == -1)
        {
            row.Attributes.Remove(RuleDomains.PolicyDomainColumn);
        }

        strict.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection([row]));
        var rig = new RulesStoreRig();
        var store = new RuleStore(strict.Object, rig.Files.Service, rig.Cache, NullLogger<RuleStore>.Instance);

        var applied = await store.ReadAppliedReleaseAsync(CancellationToken.None);
        var load = await store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        applied.State.Should().Be(AppliedReleaseState.Unavailable);
        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Index.Should().BeNull();
        rig.Files.Gateway.StorageCalls.Should().Be(0, "no file of a row that is not a Docketing release is read");
    }

    [Fact(DisplayName = "Fail closed (302): a release row whose secured content hash reads as null is Unavailable; its files are never read")]
    public async Task UnreadableHash_FailsClosed()
    {
        var rig = new RulesStoreRig();
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow(RulesReleaseFiles.ReleaseId, contentHash: null, appliedOn: DateTime.UtcNow));

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Reason.Should().Be("content-hash-unreadable");
        rig.Files.Gateway.StorageCalls.Should().Be(0);
    }

    [Fact(DisplayName = "Fail closed: a bundle changed in storage (and its file row re-hashed to match) is refused by the manifest check on load; nothing is loaded")]
    public async Task BundleChangedAfterImport_Refused()
    {
        var rig = await ImportedAsync();
        var tampered = RulesReleaseFiles.Edited(root => root["artifacts"]![0]!["content"]!["tampered"] = true);
        var parent = new StoredFileParent(StoredFileParentKind.RuleSet, RulesStoreRig.RuleSetId);
        var name = StoredFileBlobName.Build(rig.Files.TenantId, parent, RulesStoreRig.BundleFileId);
        rig.Files.Gateway.Get(StoredFileSchema.RulesContainer, name)!.Content = tampered;
        rig.Files.Dataverse.Rows[RulesStoreRig.BundleFileId][StoredFileSchema.Sha256] = Convert.ToHexStringLower(SHA256.HashData(tampered));
        rig.Cache.Invalidate(Tenant);

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Reason.Should().Be(nameof(VerifiedBundleOutcome.Mismatch));
        load.Index.Should().BeNull();
    }

    [Fact(DisplayName = "Fail closed: a bundle changed in storage WITHOUT its file row's hash is refused (the stored hash no longer matches the bytes)")]
    public async Task BundleBytesChanged_StoredHashMismatch_Refused()
    {
        var rig = await ImportedAsync();
        var parent = new StoredFileParent(StoredFileParentKind.RuleSet, RulesStoreRig.RuleSetId);
        var name = StoredFileBlobName.Build(rig.Files.TenantId, parent, RulesStoreRig.BundleFileId);
        rig.Files.Gateway.Get(StoredFileSchema.RulesContainer, name)!.Content = RulesReleaseFiles.Edited(root => root["artifacts"]![0]!["content"]!["tampered"] = true);

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Index.Should().BeNull();
    }

    [Fact(DisplayName = "Fail closed: the stored manifest of another release (its bundle hash is not the row's) is refused")]
    public async Task ManifestNotTheRows_Refused()
    {
        var rig = await ImportedAsync();
        var row = rig.RuleSets.Only();
        row[ReleaseManifestRow.ContentHashColumn] = HashOf("another");
        rig.Cache.Invalidate(Tenant);

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Reason.Should().Be(nameof(VerifiedBundleOutcome.Mismatch));
    }

    [Fact(DisplayName = "Fail closed: a missing manifest file means nothing loads (the manifest is the load check's reference)")]
    public async Task MissingManifestFile_Refused()
    {
        var rig = await ImportedAsync();
        rig.Files.Dataverse.Rows.TryRemove(RulesStoreRig.ManifestFileId, out _);
        rig.Cache.Invalidate(Tenant);

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Reason.Should().Be(nameof(VerifiedBundleOutcome.Missing));
    }

    [Fact(DisplayName = "Scan: a release whose files are still being scanned answers Pending and caches nothing; once scanned it loads")]
    public async Task PendingScan_ThenLoads()
    {
        var rig = await ImportedAsync(scanning: true);
        ApplyByHand(rig); // the importer never applies an unscanned release; the store itself must still wait

        var pending = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);
        pending.State.Should().Be(RuleStoreLoadState.Pending);
        pending.Index.Should().BeNull();

        rig.ScanAllClean();
        var loaded = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        loaded.State.Should().Be(RuleStoreLoadState.Loaded, "a Pending answer was not cached");
    }

    [Fact(DisplayName = "Scan: a release file the scan rejected is never loaded (Unavailable, Quarantined)")]
    public async Task Malicious_NeverLoaded()
    {
        var rig = await ImportedAsync(scanning: true);
        ApplyByHand(rig);
        foreach (var (container, name) in rig.Files.Gateway.Names)
        {
            rig.Files.Gateway.Get(container, name)!.Tags = new Dictionary<string, string>
            {
                [StoredFileBlobs.ScanResultTagKey] = "Malicious",
                [StoredFileBlobs.ScanTimeTagKey] = rig.Files.Gateway.Now.AddMinutes(1).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            };
        }

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Reason.Should().Be(nameof(VerifiedBundleOutcome.Quarantined));
    }

    [Fact(DisplayName = "Load: a store that cannot be read (the file store throws) is not Loaded and not 'no release'; the exception reaches the caller to retry")]
    public async Task StorageFault_Propagates()
    {
        var rig = await ImportedAsync();
        rig.Cache.Invalidate(Tenant);
        rig.Files.Gateway.FailEverything = new TimeoutException("storage slow");

        var act = () => rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        await act.Should().ThrowAsync<Exception>();
        rig.Files.Gateway.FailEverything = null;
        (await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None)).State.Should().Be(RuleStoreLoadState.Loaded, "a failed build is not kept");
    }

    [Fact(DisplayName = "Load (negative): an empty tenant or settings version is refused before anything is read")]
    public async Task EmptyKeyParts_Refused()
    {
        var rig = new RulesStoreRig();

        await FluentActions.Awaiting(() => rig.Store.LoadCurrentAsync("", Settings, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => rig.Store.LoadCurrentAsync(Tenant, "", CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
        rig.RuleSets.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "405i: a release already stored with a rule that sets the service-start flag still loads; that rule plans nothing and says why (RV069), and every other rule plans what it planned before")]
    public async Task StoredServiceStartFlag_StillLoads_AndOnlyThatRulePlansNothing()
    {
        var rig = await ImportedAsync();
        var before = Evaluate((await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None)).Index!.Content);
        Replace(rig, RulesReleaseFiles.WithServiceStartFlag("US-TM-RENEWAL"));

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Loaded, load.Reason);
        load.Index!.Content.Rules.Should().ContainSingle(r => r.Document.Cycle != null && r.Document.Cycle.PaidOtherChannelBeforeServiceStart);
        before.Diagnostics.Should().BeEmpty();
        before.Intents.Select(i => i.Rule.RuleKey).Distinct().Should().BeEquivalentTo(["US-TM-RENEWAL", "US-TM-S8-SIXTH-YEAR"], "the control: without the flag both rules plan");

        var plan = Evaluate(load.Index.Content);
        var said = plan.Diagnostics.Should().ContainSingle().Subject;
        said.Kind.Should().Be(PlanDiagnosticKind.ContentDefect);
        said.RuleKey.Should().Be("US-TM-RENEWAL");
        said.Message.Should().StartWith("RV069: ");
        RunDiagnostics.SeverityOf(said.Kind).Should().Be(RunDiagnosticSeverity.Review, "it is shown where failed evaluations are");
        plan.Intents.Select(i => i.IntentId).Should().Equal(before.Intents.Where(i => i.Rule.RuleKey != "US-TM-RENEWAL").Select(i => i.IntentId)).And.NotBeEmpty();
    }

    [Theory(DisplayName = "405t: only a new import is judged: a stored release with a rule the import refuses still loads, and its rules plan as before")]
    [InlineData("RV003", "slot", "US TM RENEWAL")]
    [InlineData("RV026", "sources", "[]")]
    public async Task StoredReleaseTheImportRefuses_StillLoadsAndPlans(string code, string property, string value)
    {
        var release = RulesReleaseFiles.WithRule("US-TM-RENEWAL", rule =>
        {
            rule["assurance"] = "authored-draft";
            rule.Remove("migratedFrom");
            rule[property] = value == "[]" ? new System.Text.Json.Nodes.JsonArray() : value;
        });
        var refused = await new RulesStoreRig().ImportAsync(release.Bundle, release.Manifest);
        refused.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        RulesReleaseFiles.OnlyRefusalOf(refused).Should().StartWith(code + " rule US-TM-RENEWAL v1 ", "the control: a new import of it is refused");

        var rig = await ImportedAsync();
        var before = Evaluate((await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None)).Index!.Content);
        Replace(rig, release);

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Loaded, load.Reason);
        var plan = Evaluate(load.Index!.Content);
        plan.Diagnostics.Should().BeEmpty();
        plan.Intents.Select(i => i.Rule.RuleKey).Distinct().Should().BeEquivalentTo(["US-TM-RENEWAL", "US-TM-S8-SIXTH-YEAR"]);
        plan.Intents.Where(i => i.Rule.RuleKey != "US-TM-RENEWAL").Select(i => i.IntentId)
            .Should().Equal(before.Intents.Where(i => i.Rule.RuleKey != "US-TM-RENEWAL").Select(i => i.IntentId)).And.NotBeEmpty();
    }

    [Theory(DisplayName = "405ad: a stored release with a rule that holds a marker is refused as a whole with its own code; the detail names the rule and the kind")]
    [MemberData(nameof(Spaarke.Rules.Tests.Bundles.UnknownMarkerCases.Kinds), MemberType = typeof(Spaarke.Rules.Tests.Bundles.UnknownMarkerCases))]
    public async Task StoredRelease_WithAMarker_IsRefusedWithItsCode(string kind)
    {
        var rig = await ImportedAsync();
        var (release, ruleKey) = RulesReleaseFiles.WithMarker(kind);
        Replace(rig, release);

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Index.Should().BeNull("no rule of the release is served without the refused one");
        load.ErrorCode.Should().Be("rules.release.unknown_marker");
        load.Detail.Should().Contain("rule " + ruleKey + " v1 holds " + kind);
    }

    [Theory(DisplayName = "405ad: a new import of a bundle with a marker is refused, and nothing is stored")]
    [MemberData(nameof(Spaarke.Rules.Tests.Bundles.UnknownMarkerCases.Kinds), MemberType = typeof(Spaarke.Rules.Tests.Bundles.UnknownMarkerCases))]
    public async Task Import_WithAMarker_IsRefused(string kind)
    {
        var rig = new RulesStoreRig();
        var ((bundle, manifest), ruleKey) = RulesReleaseFiles.WithMarker(kind);

        var result = await rig.ImportAsync(bundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        result.Detail.Should().Contain(ruleKey);
        rig.RuleSets.Rows.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ad: a release refused for another reason has no marker code")]
    public async Task StoredRelease_RefusedForAnotherReason_HasNoMarkerCode()
    {
        var rig = await ImportedAsync();
        Replace(rig, RulesReleaseFiles.WithRule("US-PAT-OA-NONFINAL", rule => rule.Remove("title")));

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Unavailable);
        load.Reason.Should().Be(nameof(VerifiedBundleOutcome.Unloadable));
        load.ErrorCode.Should().BeNull();
    }

    [Theory(DisplayName = "405ad: each committed release still loads from the store")]
    [MemberData(nameof(CommittedLabels))]
    public async Task EachCommittedRelease_StillLoads(string versionLabel)
    {
        var rig = new RulesStoreRig();
        var (bundle, manifest) = RulesReleaseFiles.Committed(versionLabel);
        (await rig.ImportAsync(bundle, manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);

        var load = await rig.Store.LoadCurrentAsync(Tenant, Settings, CancellationToken.None);

        load.State.Should().Be(RuleStoreLoadState.Loaded, load.Reason);
        load.ErrorCode.Should().BeNull();
    }

    public static IEnumerable<object[]> CommittedLabels() => RulesReleaseFiles.CommittedVersionLabels().Select(label => new object[] { label });

    /// <summary>The plan of a US trademark registration recorded on 2026-11-03 (golden case <c>US-TM-RENEWAL/p1-new-registration</c>) over the release's rules.</summary>
    private static OutcomePlan Evaluate(ReleaseBundleContent content) => Evaluator.Evaluate(new EvaluationContext
    {
        Action = new EvaluationAction { ActionId = "a0000000-0000-4000-8000-000000000405", TypeCode = "ASSET.REGISTRATION.RECORDED", BaseDate = new NodaTime.LocalDate(2026, 11, 3) },
        Facts = Spaarke.Rules.Evaluation.FactSnapshot.Create(new Dictionary<string, FactValue>
        {
            ["asset.office.st3Code"] = FactValue.OfText("US"),
            ["asset.ipType"] = FactValue.OfText("TRADEMARK"),
            ["asset.filingType.code"] = FactValue.OfText("US-TM-APP"),
            ["asset.status.stageCode"] = FactValue.OfText("REGISTERED"),
            ["asset.renewalScope.code"] = FactValue.OfText("ENGINE_MANAGED"),
            ["asset.renewalInstruction.code"] = FactValue.OfText("ASK"),
            ["asset.renewalInstruction.fromPeriod"] = FactValue.Null,
            ["asset.renewalInstruction.source"] = FactValue.OfText("DEFAULT"),
            ["asset.renewalInstruction.serviceStartDate"] = FactValue.OfDate(new NodaTime.LocalDate(2040, 1, 1)),
            ["asset.dates.registration"] = FactValue.OfDate(new NodaTime.LocalDate(2026, 11, 3)),
            ["asset.renewal"] = FactValue.Null,
        }),
        Rules = content.Rules,
        Calendars = content.Calendars,
        Parameters = content.Parameters,
        Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
        AsOf = new NodaTime.LocalDate(2026, 12, 8),
        CalendarKnownAt = NodaTime.Instant.FromUtc(2026, 12, 8, 12, 0),
    });

    /// <summary>Puts another bundle and manifest, consistent with each other, in place of the stored release's: a release that was stored earlier.</summary>
    private static void Replace(RulesStoreRig rig, (byte[] Bundle, byte[] Manifest) release)
    {
        rig.ReplaceStored(release);
        rig.Cache.Invalidate(Tenant);
    }

    /// <summary>Marks the one release row applied without the importer (a release applied some other way): the store must not trust that the files are loadable.</summary>
    private static void ApplyByHand(RulesStoreRig rig)
    {
        var row = rig.RuleSets.Only();
        row["statecode"] = new OptionSetValue(0);
        row["statuscode"] = new OptionSetValue(RuleSetService.RuleSetPublished);
        row[ReleaseManifestRow.AppliedOnColumn] = DateTime.UtcNow;
    }

    private static string HashOf(string seed) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed)));

    /// <summary>Stores a second release (the committed bundle, re-labelled and re-hashed) the way the importer does, and applies it at <paramref name="appliedOn"/>. Returns its release id.</summary>
    private static async Task<string> StoreSecondReleaseAsync(RulesStoreRig rig, string releaseId, DateTime appliedOn)
    {
        var (bundle, manifest) = RulesReleaseFiles.Another(releaseId);
        var result = await rig.ImportAsync(bundle, manifest);
        result.Outcome.Should().Be(ReleaseImportOutcome.Applied);
        rig.RuleSets.Rows[ReleaseManifestRow.RuleSetIdFor(RuleDomains.PolicyDomainDocketing, releaseId)][ReleaseManifestRow.AppliedOnColumn] = appliedOn;
        return releaseId;
    }
}
