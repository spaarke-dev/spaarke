using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Explanation;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Auth.Finance;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Provenance;

/// <summary>spaarke-rules-engine-r1 task 419: "where did this Task come from" (FR-27, NFR-07). The release is the real committed one, stored through the real importer and store.</summary>
public sealed class ProvenanceServiceTests
{
    [Fact(DisplayName = "AC 1: an engine Task answers every stamp field and an explanation that says draft - not counsel-verified")]
    public async Task EngineTask_AnswersTheStampAndTheExplanation()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId);

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Found);
        var provenance = result.Provenance!;
        provenance.TaskId.Should().Be(ProvenanceWorld.EngineTaskId);
        provenance.Source.Should().Be("engine");
        provenance.Stamp.Should().Be(new ProvenanceStamp(
            world.Rule.Document.RuleKey, world.Rule.Document.Version, RulesReleaseFiles.ReleaseId, world.Rule.ContentHash,
            "1.0.0", "USPTO 2027.1", ProvenanceWorld.SourceActionId, "run-419"));
        provenance.Explanation.Should().Contain(AssuranceText.NotVerified).And.Contain("draft - not counsel-verified");
        provenance.Explanation.Should().Contain(world.Rule.Document.RuleKey).And.Contain(RulesReleaseFiles.ReleaseId);
        provenance.AssuranceLabel.Should().StartWith(AssuranceText.NotVerified);
        provenance.AssuranceTier.Should().BeOneOf("migrated-draft", "helios-draft", "authored-draft");
        provenance.Explanation.Should().Be(RuleExplainer.ExplainRule(world.Rule.Document, RulesReleaseFiles.ReleaseId, world.Rule.ContentHash), "the explanation is the renderer's output, byte for byte");
        provenance.Sources.Should().HaveCount(world.Rule.Document.Sources.Count);
        provenance.EffectiveFrom.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}$");
        provenance.Explanation!.ToLowerInvariant().Should().NotContain("verified by counsel", "nothing is labelled verified in R1");
    }

    [Fact(DisplayName = "AC 2: a manual Task answers source manual, with no stamp, no sources and no explanation, and reads no release")]
    public async Task ManualTask_AnswersSourceManualOnly()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddManualTask(ProvenanceWorld.ManualTaskId);
        var opensBefore = world.Rig.Files.Gateway.Calls.Count;

        var result = await world.Service().GetAsync(ProvenanceWorld.ManualTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Found);
        result.Provenance!.Source.Should().Be("manual");
        result.Provenance.Stamp.Should().BeNull();
        result.Provenance.Explanation.Should().BeNull();
        result.Provenance.AssuranceLabel.Should().BeNull();
        result.Provenance.Sources.Should().BeEmpty();
        world.Rig.Files.Gateway.Calls.Count.Should().Be(opensBefore, "a manual Task has no release to read");
    }

    [Fact(DisplayName = "A Task with no origin at all is manual (a person's create has none)")]
    public async Task NoOrigin_IsManual()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddManualTask(ProvenanceWorld.ManualTaskId, source: null);

        (await world.Service().GetAsync(ProvenanceWorld.ManualTaskId, CancellationToken.None)).Provenance!.Source.Should().Be("manual");
    }

    [Theory(DisplayName = "The other origins are named and explained by nothing")]
    [InlineData(1, "system")]
    [InlineData(2, "workflow")]
    [InlineData(3, "external")]
    [InlineData(4, "migration")]
    public async Task OtherOrigins_AreNamed(int source, string expected)
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddManualTask(ProvenanceWorld.ManualTaskId, source);

        var result = await world.Service().GetAsync(ProvenanceWorld.ManualTaskId, CancellationToken.None);

        result.Provenance!.Source.Should().Be(expected);
        result.Provenance.Explanation.Should().BeNull();
    }

    [Fact(DisplayName = "Negative: an origin of Engine with no stamps grants nothing: source unknown, no stamp, no explanation")]
    public async Task EngineOriginWithoutStamps_IsUnknown()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddManualTask(ProvenanceWorld.ManualTaskId, source: 5);

        var result = await world.Service().GetAsync(ProvenanceWorld.ManualTaskId, CancellationToken.None);

        result.Provenance!.Source.Should().Be("unknown");
        result.Provenance.Stamp.Should().BeNull();
        result.Provenance.Explanation.Should().BeNull();
    }

    [Fact(DisplayName = "Negative: an engine Task with a missing stamp column is not an engine Task (fail closed)")]
    public async Task PartialStamp_IsNotEngine()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId, row => row.Attributes.Remove("sprk_contenthash"));

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Provenance!.Source.Should().Be("unknown");
        result.Provenance.Explanation.Should().BeNull();
    }

    [Fact(DisplayName = "Negative: a Task that does not exist is NotFound")]
    public async Task AbsentTask_IsNotFound()
    {
        var world = await new ProvenanceWorld().ImportedAsync();

        var result = await world.Service().GetAsync(ProvenanceWorld.AbsentTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.NotFound);
        result.Provenance.Should().BeNull();
    }

    [Fact(DisplayName = "Keep every release: a Task created under an earlier, superseded release still explains itself from that release")]
    public async Task SupersededRelease_StillExplains()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        var (bundle, manifest) = RulesReleaseFiles.Another("docketing/us/2027.Q2-draft");
        world.Rig.Time.Advance(TimeSpan.FromDays(1));
        (await world.Rig.ImportAsync(bundle, manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        (await world.Rig.Store.ReadAppliedReleaseAsync(CancellationToken.None)).Release!.ReleaseId.Should().Be("docketing/us/2027.Q2-draft", "the second release is the applied one now");
        world.AddEngineTask(ProvenanceWorld.EngineTaskId);

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Found);
        result.Provenance!.Stamp!.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        result.Provenance.Explanation.Should().Contain(RulesReleaseFiles.ReleaseId);
    }

    [Fact(DisplayName = "Review F3: two lookups of a Task of the APPLIED release read the release bundle zero extra times (the compiled index answers)")]
    public async Task AppliedRelease_IsAnsweredFromTheCompiledIndex_WithNoBundleRead()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId);
        (await world.Rig.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None))
            .State.Should().Be(RuleStoreLoadState.Loaded, "the evaluator has compiled the applied release");
        var storageCalls = world.Rig.Files.Gateway.Calls.Count;
        var builds = world.Rig.Cache.Builds;

        var first = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);
        var second = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        first.Outcome.Should().Be(ProvenanceOutcome.Found);
        second.Provenance.Should().BeEquivalentTo(first.Provenance);
        world.Rig.Files.Gateway.Calls.Count.Should().Be(storageCalls, "the bundle is not downloaded or verified again");
        world.Rig.Cache.Builds.Should().Be(builds, "nothing is compiled again");
        world.Releases.Count.Should().Be(0, "the applied release never needs the history cache");
    }

    [Fact(DisplayName = "Review F3: a Task of a SUPERSEDED release reads its bundle once; the next lookup is answered from the bounded verified cache")]
    public async Task SupersededRelease_IsReadOnce_ThenCached()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        var (bundle, manifest) = RulesReleaseFiles.Another("docketing/us/2027.Q2-draft");
        world.Rig.Time.Advance(TimeSpan.FromDays(1));
        (await world.Rig.ImportAsync(bundle, manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        world.AddEngineTask(ProvenanceWorld.EngineTaskId);
        (await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None)).Outcome.Should().Be(ProvenanceOutcome.Found);
        var storageCalls = world.Rig.Files.Gateway.Calls.Count;

        var again = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        again.Outcome.Should().Be(ProvenanceOutcome.Found);
        again.Provenance!.Stamp!.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        world.Rig.Files.Gateway.Calls.Count.Should().Be(storageCalls, "the verified bundle of the earlier release is held");
        world.Releases.Count.Should().Be(1);
    }

    [Fact(DisplayName = "Review F3: the verified cache is bounded (least recently used dropped) and keyed by release AND content hash")]
    public void VerifiedReleaseCache_IsBounded_AndKeyedByHash()
    {
        var cache = new VerifiedReleaseCache();
        var content = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!;
        for (var i = 0; i < VerifiedReleaseCache.Capacity + 3; i++)
        {
            cache.Add("docketing/us/r" + i, "sha256:" + i, content);
        }

        cache.Count.Should().Be(VerifiedReleaseCache.Capacity);
        cache.TryGet("docketing/us/r0", "sha256:0", out _).Should().BeFalse("the oldest entries were dropped");
        cache.TryGet("docketing/us/r6", "sha256:6", out _).Should().BeTrue();
        cache.TryGet("docketing/us/r6", "sha256:other", out _).Should().BeFalse("another hash is other bytes, never answered from this entry");
    }

    [Fact(DisplayName = "Escalation trigger: a stamp whose release is not stored is a fault with a stable code, never a Task shown with no explanation")]
    public async Task ReleaseNotStored_IsAFault()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId, row => row["sprk_releaseid"] = "docketing/us/never-stored");

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Faulted);
        result.ErrorCode.Should().Be(ProvenanceErrors.ReleaseMissing);
        result.Provenance.Should().BeNull();
    }

    [Fact(DisplayName = "Escalation trigger: a release whose files are gone is the same fault")]
    public async Task ReleaseFilesGone_IsAFault()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId);
        world.Rig.Files.Dataverse.Rows.Clear();

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Faulted);
        result.ErrorCode.Should().Be(ProvenanceErrors.ReleaseMissing);
    }

    [Theory(DisplayName = "Negative: a release id that cannot name a release row is the same fault (never an exception)")]
    [InlineData(" docketing/us/2027.Q1-draft")]
    [InlineData("docketing/us/2027.Q1-draft ")]
    public async Task UnnameableReleaseId_IsAFault(string releaseId)
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId, row => row["sprk_releaseid"] = releaseId);

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Faulted);
    }

    [Fact(DisplayName = "Negative: a rule version that is not in the stamped release is the same fault")]
    public async Task RuleVersionNotInRelease_IsAFault()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId, row => row["sprk_ruleversion"] = "9999");

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Faulted);
        result.ErrorCode.Should().Be(ProvenanceErrors.ReleaseMissing);
    }

    [Fact(DisplayName = "Negative: a stamped content hash that is not the stored rule's is a hash mismatch, and nothing is explained")]
    public async Task HashMismatch_IsAFault()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId, row => row["sprk_contenthash"] = "sha256:" + new string('0', 64));

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Faulted);
        result.ErrorCode.Should().Be(ProvenanceErrors.HashMismatch);
        result.Provenance.Should().BeNull();
    }

    [Theory(DisplayName = "Negative: a stamped version that is not a whole number is a stamp_invalid fault")]
    [InlineData("v7")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    public async Task BadVersion_IsAFault(string version)
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId, row => row["sprk_ruleversion"] = version);

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Faulted);
        result.ErrorCode.Should().Be(ProvenanceErrors.StampInvalid);
    }

    [Fact(DisplayName = "A release whose malware scan has not finished is Unavailable (retry), not a fault and not a missing release")]
    public async Task ScanPending_IsUnavailable()
    {
        var world = new ProvenanceWorld(scanning: true);
        (await world.Rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.PendingScan);
        ApplyByHand(world.Rig); // the importer never applies an unscanned release; the lookup must still wait for the scan
        world.AddEngineTask(ProvenanceWorld.EngineTaskId);

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Unavailable);
        result.ErrorCode.Should().Be(ProvenanceErrors.ReleaseUnavailable);

        world.Rig.ScanAllClean();
        (await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None)).Outcome.Should().Be(ProvenanceOutcome.Found, "the scan finished");
    }

    [Fact(DisplayName = "A file store that cannot be read is Unavailable (retry), never the release is missing")]
    public async Task StorageFault_IsUnavailable()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId);
        world.Rig.Files.Gateway.FailEverything = new TimeoutException("storage slow");

        var result = await world.Service().GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        result.Outcome.Should().Be(ProvenanceOutcome.Unavailable);
        result.ErrorCode.Should().Be(ProvenanceErrors.ReleaseUnavailable);
    }

    [Fact(DisplayName = "ADR-015: a fault logs ids and codes, never the rule's text")]
    public async Task FaultLog_CarriesNoRuleText()
    {
        var world = await new ProvenanceWorld().ImportedAsync();
        world.AddEngineTask(ProvenanceWorld.EngineTaskId, row => row["sprk_contenthash"] = "sha256:" + new string('0', 64));
        var log = new CapturingLogger<ProvenanceService>();

        await world.Service(log).GetAsync(ProvenanceWorld.EngineTaskId, CancellationToken.None);

        log.Entries.Should().NotBeEmpty();
        log.Entries.Select(e => e.Message).Should().OnlyContain(m => !m.Contains(world.Rule.Document.Title, StringComparison.Ordinal));
        log.Entries.Select(e => e.Message).Should().Contain(m => m.Contains(ProvenanceErrors.HashMismatch, StringComparison.Ordinal));
    }

    private static void ApplyByHand(RulesStoreRig rig)
    {
        var row = rig.RuleSets.Only();
        row["statecode"] = new OptionSetValue(0);
        row["statuscode"] = new OptionSetValue(RuleSetService.RuleSetPublished);
        row[ReleaseManifestRow.AppliedOnColumn] = DateTime.UtcNow;
    }
}
