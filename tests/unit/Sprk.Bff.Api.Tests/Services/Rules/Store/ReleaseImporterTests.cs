using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Canonical;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Store;

/// <summary>
/// spaarke-rules-engine-r1 task 210: the release import against the committed rules release 2027.Q1-draft (task 212), the real
/// <see cref="StoredFileService"/> over in-memory blobs and file rows, and an in-memory <c>sprk_ruleset</c> table.
/// </summary>
public sealed class ReleaseImporterTests
{
    [Fact(DisplayName = "Import (AC 1): the committed release creates one rule set row (Official, Docketing, the manifest's hash) and its bundle and manifest files, and applies it")]
    public async Task Import_CreatesTheRowAndTheFiles_AndApplies()
    {
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync();

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied);
        result.ContentHash.Should().Be(RulesReleaseFiles.ManifestHash);
        var row = rig.RuleSets.Only();
        row.Id.Should().Be(RulesStoreRig.RuleSetId);
        row.GetAttributeValue<OptionSetValue>(RuleDomains.PolicyDomainColumn).Value.Should().Be(RuleDomains.PolicyDomainDocketing);
        row.GetAttributeValue<OptionSetValue>("sprk_scope").Value.Should().Be(ReleaseManifestRow.ScopeOfficial);
        row.GetAttributeValue<string>(ReleaseManifestRow.ReleaseIdColumn).Should().Be(RulesReleaseFiles.ReleaseId);
        row.GetAttributeValue<string>(ReleaseManifestRow.VersionLabelColumn).Should().Be("2027.Q1-draft");
        row.GetAttributeValue<string>(ReleaseManifestRow.ContentHashColumn).Should().Be(RulesReleaseFiles.ManifestHash);
        row.GetAttributeValue<string>(ReleaseManifestRow.SchemaVersionColumn).Should().Be("1.0");
        row.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RuleSetService.RuleSetPublished);
        row.GetAttributeValue<DateTime?>(ReleaseManifestRow.AppliedOnColumn).Should().Be(RulesStoreRig.Now.UtcDateTime);
        row.GetAttributeValue<EntityReference>(ReleaseManifestRow.AppliedByColumn).Id.Should().Be(RulesStoreRig.ActingUser);
        row.Contains("sprk_effectivefrom").Should().BeFalse("the manifest has no effective date and the request gave none (task 212)");

        var files = rig.StoredFileRows();
        files.Should().HaveCount(2);
        files.Select(f => f.GetAttributeValue<string>(StoredFileSchema.Name)).Should().BeEquivalentTo("bundle.json", "manifest.json");
        files.Should().OnlyContain(f => f.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value == (int)StoredFilePurpose.RulesReleaseBundle
            && f.GetAttributeValue<EntityReference>(StoredFileSchema.RuleSetTable).Id == RulesStoreRig.RuleSetId
            && f.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value == (int)StoredFileStatus.Servable);
        files.Select(f => f.Id).Should().BeEquivalentTo([RulesStoreRig.BundleFileId, RulesStoreRig.ManifestFileId]);
    }

    [Fact(DisplayName = "Import: the stored bundle is the CANONICAL bytes, not the posted (pretty-printed) bytes; its hash is the manifest's")]
    public async Task Import_StoresTheCanonicalBytes()
    {
        var rig = new RulesStoreRig();
        var posted = RulesReleaseFiles.PrettyPrintedBundle();
        posted.Should().NotEqual(RulesReleaseFiles.CanonicalBundle, "the control: the posted bytes are not canonical, whatever form the committed file is in");

        (await rig.ImportAsync(posted, RulesReleaseFiles.Manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);

        var parent = new StoredFileParent(StoredFileParentKind.RuleSet, RulesStoreRig.RuleSetId);
        var blob = rig.Files.Gateway.Get(StoredFileSchema.RulesContainer, StoredFileBlobName.Build(rig.Files.TenantId, parent, RulesStoreRig.BundleFileId));
        blob.Should().NotBeNull();
        blob!.Content.Should().Equal(RulesReleaseFiles.CanonicalBundle);
        blob.Content.Should().NotEqual(posted);
        ContentHash.OfCanonicalBytes(blob.Content).Should().Be(RulesReleaseFiles.ManifestHash);
    }

    [Fact(DisplayName = "Import: the release row's owner is asked as a HARD-DENY row of its own table (ForRow sprk_ruleset), for the calling administrator")]
    public async Task Import_AsksTheOwnerOfTheRuleSetTable()
    {
        var rig = new RulesStoreRig();

        await rig.ImportAsync();

        rig.Files.OwnerContexts.Should().Contain(c => c.ChildEntityLogicalName == "sprk_ruleset" && c.OfficialRulesRelease && c.CallerObjectId == null && c.RequestedBy!.ObjectId == RulesStoreRig.CallerOid);
        rig.RuleSets.Only().GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(StoredFileRig.TeamId);
    }

    [Fact(DisplayName = "Import: sprk_effectivefrom comes from the import request (a date, UTC midnight)")]
    public async Task Import_EffectiveFromFromTheRequest()
    {
        var rig = new RulesStoreRig();

        await rig.ImportAsync(effectiveFrom: "2027-01-01");

        rig.RuleSets.Only().GetAttributeValue<DateTime?>("sprk_effectivefrom").Should().Be(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    [Theory(DisplayName = "Import (negative): an effective date that is not uuuu-MM-dd is refused with nothing written")]
    [InlineData("01/01/2027")]
    [InlineData("2027-13-01")]
    [InlineData("2027-1-1")]
    public async Task Import_BadEffectiveFrom_Refused(string text)
    {
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync(effectiveFrom: text);

        result.ErrorCode.Should().Be(ReleaseImportErrors.EffectiveFromInvalid);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Re-import (AC 2): the same release again creates no rows and writes nothing")]
    public async Task ReImport_WritesNothing()
    {
        var rig = new RulesStoreRig();
        await rig.ImportAsync();
        var ruleSetWrites = rig.RuleSets.Writes;
        var fileWrites = rig.Files.Dataverse.Writes;
        var blobs = rig.Files.Gateway.Names.Count;

        var again = await rig.ImportAsync();

        again.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied);
        again.AppliedOn.Should().Be(RulesStoreRig.Now.UtcDateTime, "the apply time is the first import's");
        rig.RuleSets.Writes.Should().Be(ruleSetWrites);
        rig.Files.Dataverse.Writes.Should().Be(fileWrites);
        rig.Files.Gateway.Names.Should().HaveCount(blobs);
        rig.RuleSets.Rows.Should().HaveCount(1);
    }

    [Fact(DisplayName = "Import (AC 3): a tampered artifact (its content changed, the manifest as built) is refused 422-style with no rows, no blobs and no owner question")]
    public async Task TamperedArtifact_Refused_NothingWritten()
    {
        var rig = new RulesStoreRig();
        var tampered = RulesReleaseFiles.Edited(root => root["artifacts"]![0]!["content"]!["tampered"] = true);

        var result = await rig.ImportAsync(tampered, RulesReleaseFiles.Manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Refused);
        result.ErrorCode.Should().Be(ReleaseImportErrors.BundleMismatch);
        result.Detail.Should().Contain("bundle");
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import (AC 3): an artifact changed AND the bundle hash recomputed in the manifest is still refused (the artifact's own hash no longer matches the manifest's list)")]
    public async Task TamperedArtifact_WithAMatchingBundleHash_StillRefused()
    {
        var rig = new RulesStoreRig();
        var tampered = RulesReleaseFiles.Edited(root => root["artifacts"]![0]!["content"]!["tampered"] = true);
        var manifest = RulesReleaseFiles.EditedManifest(root =>
        {
            root["bundleHash"] = ContentHash.OfCanonicalBytes(tampered);
            root["bundleBytes"] = tampered.Length;
        });

        var result = await rig.ImportAsync(tampered, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.BundleMismatch);
        result.Detail.Should().Contain("hash of");
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import (negative): a manifest that names another bundle hash is refused")]
    public async Task ManifestWithAnotherHash_Refused()
    {
        var rig = new RulesStoreRig();
        var manifest = RulesReleaseFiles.EditedManifest(root => root["bundleHash"] = "sha256:" + new string('0', 64));

        var result = await rig.ImportAsync(RulesReleaseFiles.OnDiskBundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.BundleMismatch);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import (negative): a manifest with an unknown property is refused as a manifest problem, with its pointer")]
    public async Task ManifestWithAnUnknownProperty_Refused()
    {
        var rig = new RulesStoreRig();
        var manifest = RulesReleaseFiles.EditedManifest(root => root["approvedBy"] = "someone");

        var result = await rig.ImportAsync(RulesReleaseFiles.OnDiskBundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ManifestInvalid);
        result.Detail.Should().Contain("/approvedBy");
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import (negative): a bundle that is not JSON is refused as unreadable")]
    public async Task BundleThatIsNotJson_Refused()
    {
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync(Encoding.UTF8.GetBytes("not json"), RulesReleaseFiles.Manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.BundleUnreadable);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import (negative): a bundle over the size limit is refused before anything is read")]
    public async Task OversizedBundle_Refused()
    {
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync(new byte[ReleaseImporter.MaxBundleBytes + 1], RulesReleaseFiles.Manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.BundleTooLarge);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import: a manifest and bundle that match each other but whose artifacts the engine cannot load are refused as content, with the file path")]
    public async Task BundleThatDoesNotLoad_RefusedAsContent()
    {
        var rig = new RulesStoreRig();
        // A rule artifact whose content is not a rule (it keeps its assurance tier); the artifact hash is recomputed and the manifest rebuilt
        // from the new bundle, so the manifest still accepts the bundle and only the engine's own load can refuse it.
        var path = "";
        var broken = RulesReleaseFiles.Edited(root =>
        {
            var artifact = root["artifacts"]!.AsArray().First(a => a!["kind"]!.GetValue<string>() == "rule")!;
            path = artifact["path"]!.GetValue<string>();
            var assurance = artifact["content"]!["assurance"]!.GetValue<string>();
            var replacement = JsonNode.Parse("{\"assurance\":\"" + assurance + "\",\"notARule\":true}")!;
            artifact["hash"] = ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(replacement.ToJsonString())));
            artifact["content"] = replacement;
        });
        var manifest = ManifestFor(broken);

        var result = await rig.ImportAsync(broken, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        result.Detail.Should().Contain(path);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import: an older release posted again after a later one was applied is refused (409-style), never re-applied; nothing is written (a rollback is task 413's)")]
    public async Task OlderRelease_AfterALaterOne_IsSuperseded()
    {
        var rig = new RulesStoreRig();
        await rig.ImportAsync();
        rig.Time.Advance(TimeSpan.FromDays(1));
        var (laterBundle, laterManifest) = RulesReleaseFiles.Another("docketing/us/2027.Q2-draft");
        (await rig.ImportAsync(laterBundle, laterManifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var ruleSetWrites = rig.RuleSets.Writes;
        var fileWrites = rig.Files.Dataverse.Writes;

        var again = await rig.ImportAsync();

        again.ErrorCode.Should().Be(ReleaseImportErrors.Superseded);
        rig.RuleSets.Writes.Should().Be(ruleSetWrites);
        rig.Files.Dataverse.Writes.Should().Be(fileWrites);
        (await rig.Store.ReadAppliedReleaseAsync(CancellationToken.None)).Release!.ReleaseId.Should().Be("docketing/us/2027.Q2-draft");
    }

    [Fact(DisplayName = "Import (idempotent): the same release id with other content is a conflict (a release's content never changes); nothing is changed")]
    public async Task SameReleaseIdWithAnotherHash_Conflict()
    {
        var rig = new RulesStoreRig();
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow(RulesReleaseFiles.ReleaseId, "sha256:" + new string('a', 64), RulesStoreRig.Now.UtcDateTime));

        var result = await rig.ImportAsync();

        result.ErrorCode.Should().Be(ReleaseImportErrors.ContentConflict);
        rig.RuleSets.Writes.Should().Be(0);
        rig.Files.Dataverse.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Import (fail closed): an existing row whose hash cannot be read (a secured column read as null) is never taken for 'unchanged'")]
    public async Task ExistingRowWithAnUnreadableHash_Refused()
    {
        var rig = new RulesStoreRig();
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow(RulesReleaseFiles.ReleaseId, contentHash: null, appliedOn: RulesStoreRig.Now.UtcDateTime));

        var result = await rig.ImportAsync();

        result.ErrorCode.Should().Be(ReleaseImportErrors.StoreUnavailable);
        rig.RuleSets.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Import: a retired release is never imported again")]
    public async Task RetiredRelease_Refused()
    {
        var rig = new RulesStoreRig();
        rig.RuleSets.Add(RulesStoreRig.ReleaseRow(RulesReleaseFiles.ReleaseId, RulesReleaseFiles.ManifestHash, RulesStoreRig.Now.UtcDateTime, status: 2, state: 1));

        var result = await rig.ImportAsync();

        result.ErrorCode.Should().Be(ReleaseImportErrors.Retired);
        rig.RuleSets.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Import (Q-700-1): the release row and its bundle file are asked the Official release question (the root's product content team), never the caller's")]
    public async Task OwnerQuestions_AreTheOfficialReleaseQuestion()
    {
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync();

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied);
        rig.Files.OwnerContexts.Should().HaveCount(3, "the release row, then its bundle and manifest files");
        rig.Files.OwnerContexts.Should().OnlyContain(c => c.OfficialRulesRelease && c.CallerObjectId == null && c.CallerSystemUserId == null);
        rig.Files.OwnerContexts.Select(c => c.ChildEntityLogicalName).Should().Equal("sprk_ruleset", "sprk_storedfile", "sprk_storedfile");
    }

    [Fact(DisplayName = "Import: no owner for the release row (the caller's business unit cannot own it) refuses with the resolver's own code and writes nothing")]
    public async Task OwnerRefused_NothingWritten()
    {
        var rig = new RulesStoreRig();
        rig.Files.OwnerAnswer = RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no owner");

        var result = await rig.ImportAsync();

        result.ErrorCode.Should().Be(ReleaseImportErrors.OwnerUnresolved);
        result.OwnerRefusal!.RefusalCode.Should().Be(RecordOwnerRefusal.NoOwnerSource);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import (negative): a schemaVersion longer than the column (20) is 422 manifest_invalid with nothing written, not a Dataverse fault")]
    public async Task OversizedSchemaVersion_IsRefused_NothingWritten()
    {
        var rig = new RulesStoreRig();
        var manifest = RulesReleaseFiles.EditedManifest(root => root["schemaVersion"] = new string('1', 21));

        var result = await rig.ImportAsync(RulesReleaseFiles.OnDiskBundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ManifestInvalid);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import: a file store that is not configured refuses before the first write")]
    public async Task StoreNotConfigured_NothingWritten()
    {
        var rig = new RulesStoreRig(configured: false);

        var result = await rig.ImportAsync();

        result.ErrorCode.Should().Be(ReleaseImportErrors.FileStoreNotConfigured);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "Import (scan): with the malware scan on, the files are stored but the release is NOT applied until they are scanned; the same request then resumes with no new rows")]
    public async Task PendingScan_NotApplied_ThenResumes()
    {
        var rig = new RulesStoreRig(scanning: true);

        var first = await rig.ImportAsync();

        first.Outcome.Should().Be(ReleaseImportOutcome.PendingScan);
        var row = rig.RuleSets.Only();
        row.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RuleSetService.RuleSetDraft);
        row.Contains(ReleaseManifestRow.AppliedOnColumn).Should().BeFalse();
        (await rig.Store.ReadAppliedReleaseAsync(CancellationToken.None)).State.Should().Be(AppliedReleaseState.None, "an unscanned release is not the applied one");

        var storageCalls = rig.Files.Gateway.StorageCalls;
        var stillPending = await rig.ImportAsync();
        stillPending.Outcome.Should().Be(ReleaseImportOutcome.PendingScan);
        rig.Files.Gateway.Calls.Skip(storageCalls).Should().NotContain(c => c.StartsWith("create", StringComparison.Ordinal) || c.StartsWith("overwrite", StringComparison.Ordinal),
            "a re-post while the scan is pending must not rewrite the blobs: a rewrite moves Last-Modified past the scan and restarts it");

        rig.ScanAllClean();
        rig.Files.Gateway.Now = rig.Files.Gateway.Now.AddMinutes(10); // time passes between the scan and the operator's re-post
        var second = await rig.ImportAsync();

        second.Outcome.Should().Be(ReleaseImportOutcome.Applied, "the files are scan-clean and untouched, so the resume applies; before the fix every re-post rewrote them and read Pending again");
        rig.RuleSets.Rows.Should().HaveCount(1);
        rig.StoredFileRows().Should().HaveCount(2);
        rig.RuleSets.Only().GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RuleSetService.RuleSetPublished);
    }

    [Fact(DisplayName = "Re-import: an applied release whose stored files were lost is NOT reported as already applied silently: the files are put back (the row is not written again), then it is reported")]
    public async Task ReImport_AfterTheStoredFilesWereLost_PutsThemBack()
    {
        var rig = new RulesStoreRig();
        await rig.ImportAsync();
        foreach (var id in rig.Files.Dataverse.Rows.Keys.ToList())
        {
            rig.Files.Dataverse.Rows.TryRemove(id, out _);
        }

        (await rig.Store.LoadCurrentAsync("tenant-210", "1", CancellationToken.None)).State.Should().NotBe(RuleStoreLoadState.Loaded, "precondition: the release is not loadable without its files");
        var ruleSetWrites = rig.RuleSets.Writes;

        var again = await rig.ImportAsync();

        again.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied);
        rig.RuleSets.Writes.Should().Be(ruleSetWrites, "the applied row is not written again");
        rig.StoredFileRows().Should().HaveCount(2);
        (await rig.Store.LoadCurrentAsync("tenant-210", "1", CancellationToken.None)).State.Should().Be(RuleStoreLoadState.Loaded, "after the repair the release loads");
    }

    [Fact(DisplayName = "Resume: an effective date given on the second post of a staged release is applied; the first post named none")]
    public async Task Resume_AdoptsTheEffectiveDate()
    {
        var rig = new RulesStoreRig(scanning: true);
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.PendingScan);
        rig.RuleSets.Only().Contains("sprk_effectivefrom").Should().BeFalse();

        rig.ScanAllClean();
        var second = await rig.ImportAsync("2027-01-01");

        second.Outcome.Should().Be(ReleaseImportOutcome.Applied);
        rig.RuleSets.Only().GetAttributeValue<DateTime?>("sprk_effectivefrom")!.Value.Date.Should().Be(new DateTime(2027, 1, 1));
    }

    [Fact(DisplayName = "Apply (must-not-fire): the first apply of a staged release is ONE conditional write at the version read, with Published, applied-on and applied-by; no unconditional update")]
    public async Task FirstApply_IsOneConditionalWrite()
    {
        var handler = new RecordingReleaseHandler();
        var rig = new RulesStoreRig(handlers: handler);

        var result = await rig.ImportAsync();

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied);
        result.AppliedOn.Should().Be(RulesStoreRig.Now.UtcDateTime);
        rig.RuleSets.Calls.Where(c => c.StartsWith("update ", StringComparison.Ordinal)).Should().BeEmpty("the publish is conditional, never an unconditional update");
        // The row was created at version 1 and not written since (its files are other rows): that is the version the publish is conditional on.
        rig.RuleSets.Calls.Where(c => c.StartsWith("updateif ", StringComparison.Ordinal)).Should().Equal($"updateif sprk_ruleset {RulesStoreRig.RuleSetId} 1");
        var row = rig.RuleSets.Only();
        row.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RuleSetService.RuleSetPublished);
        row.GetAttributeValue<DateTime?>(ReleaseManifestRow.AppliedOnColumn).Should().Be(RulesStoreRig.Now.UtcDateTime);
        row.GetAttributeValue<EntityReference>(ReleaseManifestRow.AppliedByColumn).Id.Should().Be(RulesStoreRig.ActingUser);
        handler.Calls.Should().HaveCount(1);
    }

    [Fact(DisplayName = "Apply race (must-fire): another request publishes the same release between the read and the write -> this request writes nothing, answers AlreadyApplied with the EXISTING applied-on and applied-by, and applies nothing fresh")]
    public async Task LostPublishRace_ToTheSameRelease_KeepsTheOriginalAppliedOn()
    {
        var handler = new RecordingReleaseHandler();
        var rig = new RulesStoreRig(scanning: true, handlers: handler);
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.PendingScan);
        rig.ScanAllClean();
        rig.Files.Gateway.Now = rig.Files.Gateway.Now.AddMinutes(10);

        var originalAppliedOn = RulesStoreRig.Now.UtcDateTime.AddMinutes(-5);
        var originalApprover = Guid.Parse("a1c70000-0000-4000-8000-0000000002ff");
        rig.RuleSets.BeforeNextConditionalUpdate = row =>
        {
            row["statuscode"] = new OptionSetValue(RuleSetService.RuleSetPublished);
            row[ReleaseManifestRow.AppliedOnColumn] = originalAppliedOn;
            row[ReleaseManifestRow.AppliedByColumn] = new EntityReference("systemuser", originalApprover);
        };

        var second = await rig.ImportAsync();

        second.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied);
        second.AppliedOn.Should().Be(originalAppliedOn, "the row's existing applied-on is reported, not this request's time");
        var row = rig.RuleSets.Only();
        row.GetAttributeValue<DateTime?>(ReleaseManifestRow.AppliedOnColumn).Should().Be(originalAppliedOn, "the lost request must not move the applied-on forward: the latest applied-on is THE applied release");
        row.GetAttributeValue<EntityReference>(ReleaseManifestRow.AppliedByColumn).Id.Should().Be(originalApprover);
        rig.RuleSets.Calls.Count(c => c.StartsWith("updateif ", StringComparison.Ordinal)).Should().Be(1, "one attempt, which lost; no retry as a fresh apply");
        rig.RuleSets.Calls.Where(c => c.StartsWith("update ", StringComparison.Ordinal)).Should().BeEmpty();
        handler.Calls.Should().HaveCount(1, "the idempotent handlers run once, as for an already-applied release; not a second time as a fresh apply");
    }

    [Theory(DisplayName = "Apply race (must-fire): the row is not Published when the write loses (retired, or only touched) -> Refused rules.release.concurrent_change, nothing written, no handler")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostPublishRace_ToAnotherState_IsRefused(bool retired)
    {
        var handler = new RecordingReleaseHandler();
        var rig = new RulesStoreRig(scanning: true, handlers: handler);
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.PendingScan);
        rig.ScanAllClean();
        rig.Files.Gateway.Now = rig.Files.Gateway.Now.AddMinutes(10);
        rig.RuleSets.BeforeNextConditionalUpdate = row =>
        {
            if (retired)
            {
                row["statecode"] = new OptionSetValue(1);
                row["statuscode"] = new OptionSetValue(2);
            }
        };

        var result = await rig.ImportAsync();

        result.Outcome.Should().Be(ReleaseImportOutcome.Refused);
        result.ErrorCode.Should().Be(ReleaseImportErrors.ConcurrentChange).And.Be("rules.release.concurrent_change");
        Sprk.Bff.Api.Api.Rules.RulesEndpoints.StatusOf(result.ErrorCode).Should().Be(409);
        rig.RuleSets.Only().Contains(ReleaseManifestRow.AppliedOnColumn).Should().BeFalse();
        rig.RuleSets.Only().Contains(ReleaseManifestRow.AppliedByColumn).Should().BeFalse();
        handler.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "Effective date (negative): a release that carries a date is never given another one, and an applied release without one is never given one later")]
    public async Task EffectiveDate_NeverChangesOnceCarried()
    {
        var rig = new RulesStoreRig();
        (await rig.ImportAsync("2027-01-01")).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var writes = rig.RuleSets.Writes;

        var other = await rig.ImportAsync("2027-02-01");
        other.ErrorCode.Should().Be(ReleaseImportErrors.ContentConflict);
        (await rig.ImportAsync("2027-01-01")).Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied, "the same date again is the same request");
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied, "no date given: nothing to compare");
        rig.RuleSets.Writes.Should().Be(writes);

        var bare = new RulesStoreRig();
        await bare.ImportAsync();
        (await bare.ImportAsync("2027-01-01")).ErrorCode.Should().Be(ReleaseImportErrors.ContentConflict, "applied without a date: a later import does not add one");
        bare.RuleSets.Only().Contains("sprk_effectivefrom").Should().BeFalse();
    }

    [Fact(DisplayName = "Import (scan): a file the scan rejects is refused and the release stays unapplied")]
    public async Task Malicious_Refused()
    {
        var rig = new RulesStoreRig(scanning: true);
        await rig.ImportAsync();
        foreach (var (container, name) in rig.Files.Gateway.Names)
        {
            rig.Files.Gateway.Get(container, name)!.Tags = new Dictionary<string, string>
            {
                [StoredFileBlobs.ScanResultTagKey] = "Malicious",
                [StoredFileBlobs.ScanTimeTagKey] = rig.Files.Gateway.Now.AddMinutes(1).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            };
        }

        var result = await rig.ImportAsync();

        result.ErrorCode.Should().Be(ReleaseImportErrors.BundleQuarantined);
        rig.RuleSets.Only().GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RuleSetService.RuleSetDraft);
    }

    [Fact(DisplayName = "Import (retry): a second request that finds the row another request just wrote continues instead of failing")]
    public async Task CreateRace_TheOtherRequestsRowIsUsed()
    {
        var rig = new RulesStoreRig();
        var other = RulesStoreRig.ReleaseRow(RulesReleaseFiles.ReleaseId, RulesReleaseFiles.ManifestHash, appliedOn: null, status: RuleSetService.RuleSetDraft);
        rig.RuleSets.CreateFault = new InvalidOperationException("duplicate key");
        rig.RuleSets.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryExpression q, CancellationToken _) =>
            {
                // The first read finds nothing; the read after the failed create finds the other request's row.
                if (rig.RuleSets.CreateFault is null && !rig.RuleSets.Rows.ContainsKey(other.Id))
                {
                    rig.RuleSets.Add(other);
                }

                return Task.FromResult(new EntityCollection(rig.RuleSets.Rows.Values.Where(r => q.Criteria.Conditions.All(c => c.Operator != Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal || c.AttributeName != "sprk_rulesetid" || c.Values.Contains(r.Id))).ToList()));
            });

        var result = await rig.ImportAsync();

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied);
    }

    [Fact(DisplayName = "Handlers (task 301 seam): every registered handler runs once after an apply, and again when the same release is imported again; none runs for a refusal")]
    public async Task Handlers_RunAfterEachSuccessfulImport()
    {
        var handler = new RecordingReleaseHandler();
        var rig = new RulesStoreRig(handlers: handler);

        await rig.ImportAsync(RulesReleaseFiles.Edited(root => root["artifacts"]![0]!["content"]!["tampered"] = true), RulesReleaseFiles.Manifest);
        handler.Calls.Should().BeEmpty();

        await rig.ImportAsync();
        await rig.ImportAsync();

        handler.Calls.Should().HaveCount(2);
        handler.Calls[0].ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        handler.Calls[0].ContentHash.Should().Be(RulesReleaseFiles.ManifestHash);
        handler.Calls[0].RuleSetId.Should().Be(RulesStoreRig.RuleSetId);
        handler.Calls[0].Content.Rules.Should().NotBeEmpty();
    }

    [Fact(DisplayName = "Handlers: a handler that throws does not undo the apply; it is counted, and the same bundle posted again retries it")]
    public async Task FailingHandler_ReleaseStaysApplied_AndIsRetried()
    {
        var handler = new RecordingReleaseHandler { Fault = new InvalidOperationException("catalog sync down") };
        var rig = new RulesStoreRig(handlers: handler);

        var first = await rig.ImportAsync();

        first.Outcome.Should().Be(ReleaseImportOutcome.Applied);
        first.HandlerFailures.Should().Be(1);
        rig.RuleSets.Only().GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RuleSetService.RuleSetPublished);

        handler.Fault = null;
        var second = await rig.ImportAsync();

        second.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied);
        second.HandlerFailures.Should().Be(0);
        handler.Calls.Should().HaveCount(2);
    }

    [Fact(DisplayName = "Import: calendars and provisional days come from the BUNDLE's calendar artifacts; the manifest's calendar list is never read")]
    public async Task Calendars_ComeFromTheBundle()
    {
        var handler = new RecordingReleaseHandler();
        var rig = new RulesStoreRig(handlers: handler);
        var bundleCalendars = JsonNode.Parse(RulesReleaseFiles.CanonicalBundle)!["artifacts"]!.AsArray()
            .Where(a => a!["kind"]!.GetValue<string>() == "calendar")
            .Select(a => a!["content"]!["calendarId"]?.GetValue<string>() ?? a["content"]!["id"]?.GetValue<string>())
            .ToList();
        bundleCalendars.Should().NotBeEmpty().And.NotContainNulls();

        // A manifest that claims a calendar the bundle does not carry: FindBundleMismatch does not compare the list (K-4a-1).
        // (The id sorts after the others: the manifest's own rule is ascending calendar ids, so an edit of the first id would be refused as a malformed manifest and prove nothing.)
        var manifest = RulesReleaseFiles.EditedManifest(root =>
        {
            var calendars = root["calendars"]!.AsArray();
            calendars[calendars.Count - 1]!.AsObject()["calendarId"] = "ZZZ-MANIFEST-ONLY-CALENDAR";
        });
        var result = await rig.ImportAsync(RulesReleaseFiles.OnDiskBundle, manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied, "the manifest's calendar list is not compared (K-4a-1), so the edit is accepted: the property under test is what the engine is GIVEN");
        handler.Calls.Single().Content.Calendars!.CalendarIds.Should().BeEquivalentTo(bundleCalendars).And.NotContain("ZZZ-MANIFEST-ONLY-CALENDAR");

        var clean = new RecordingReleaseHandler();
        var rig2 = new RulesStoreRig(handlers: clean);
        await rig2.ImportAsync();
        clean.Calls.Single().Content.Calendars!.CalendarIds.Should().BeEquivalentTo(bundleCalendars);
    }

    // ── uac-r2 K3, TEMPORARY until 413c (notes/fix-404-k3-held-secure.md): no release that writes an engine-event date by UpdateField ──

    [Theory(DisplayName = "K3 (must-fire): a bundle with an UpdateField outcome on the engine event's final due date or base date is refused 422 held_change_unsafe, nothing written")]
    [InlineData("sprk_finalduedate")]
    [InlineData("sprk_basedate")]
    public async Task AnEngineEventDateUpdateField_IsRefused_NothingWritten(string field)
    {
        var rig = new RulesStoreRig();
        var ruleKey = "";
        var bundle = RulesReleaseFiles.Edited(root =>
        {
            var artifact = root["artifacts"]!.AsArray().First(a => a!["kind"]!.GetValue<string>() == "rule")!;
            var content = artifact["content"]!.AsObject();
            ruleKey = content["ruleKey"]!.GetValue<string>();
            content["outcomes"] = JsonNode.Parse(
                "[{\"field\":\"" + field + "\",\"formula\":[{\"fact\":\"asset.dates.grant\",\"kind\":\"assetDate\",\"op\":\"anchor\"},"
                + "{\"op\":\"plus\",\"period\":\"P20Y\"},{\"mode\":\"none\",\"op\":\"roll\"}],\"gate\":\"Confirm\",\"type\":\"UpdateField\",\"valueKind\":\"date\"}]");
            artifact["hash"] = ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(content.ToJsonString())));
        });

        var result = await rig.ImportAsync(bundle, ManifestFor(bundle));

        result.Outcome.Should().Be(ReleaseImportOutcome.Refused);
        result.ErrorCode.Should().Be(ReleaseImportErrors.HeldChangeUnsafe);
        result.Detail.Should().Contain(ruleKey);
        Sprk.Bff.Api.Api.Rules.RulesEndpoints.StatusOf(result.ErrorCode).Should().Be(422);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "K3 (must-not-fire): the committed 2027.Q1-full-draft release (14 UpdateFields, all asset.dates.expiry) still imports and applies")]
    public async Task TheCommittedExpiryRelease_StillImports()
    {
        var root = FullDraftRoot();
        var bundle = File.ReadAllBytes(Path.Combine(root, "bundle.json"));
        var manifest = File.ReadAllBytes(Path.Combine(root, "manifest.json"));
        var content = ReleaseBundleReader.Read(CanonicalJson.Canonicalize(bundle)).Content!;
        content.Rules.SelectMany(r => r.Document.Outcomes ?? []).OfType<Spaarke.Rules.Model.UpdateFieldOutcome>()
            .Select(o => o.Field).Should().HaveCount(14).And.OnlyContain(f => f == "asset.dates.expiry");
        ReleaseImporter.HeldChangeUnsafeRules(content).Should().BeEmpty();

        var result = await new RulesStoreRig().ImportAsync(bundle, manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied, result.Detail);
    }

    // ── Task 405i: no release with a rule that sets the service-start flag (RV069, the validator's own check) ──

    [Fact(DisplayName = "405i (must-fire): one rule with the service-start flag among the release's good ones refuses the whole release 422 content_invalid, naming RV069 and the rule; nothing written")]
    public async Task AServiceStartFlag_RefusesTheRelease_NothingWritten()
    {
        var rig = new RulesStoreRig();
        var (bundle, manifest) = RulesReleaseFiles.WithServiceStartFlag("US-TM-RENEWAL");
        ReleaseBundleReader.Read(bundle).Content!.Rules.Should().HaveCountGreaterThan(1, "the control: the bundle loads, so only the import's own check can refuse it");

        var result = await rig.ImportAsync(bundle, manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Refused);
        result.ErrorCode.Should().Be("rules.release.content_invalid");
        result.Detail.Should().Contain("RV069").And.Contain("US-TM-RENEWAL v1");
        result.Detail.Should().NotContain("US-TM-S8-SIXTH-YEAR", "only the refused rule is named");
        Sprk.Bff.Api.Api.Rules.RulesEndpoints.StatusOf(result.ErrorCode).Should().Be(422);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "405i (must-not-fire): the same release without the flag imports and applies")]
    public async Task TheSameReleaseWithoutTheServiceStartFlag_Imports()
    {
        var content = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!;
        content.Rules.Should().Contain(r => r.Document.RuleKey == "US-TM-RENEWAL").And.OnlyContain(r => r.Document.Cycle == null || !r.Document.Cycle.PaidOtherChannelBeforeServiceStart);

        (await new RulesStoreRig().ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
    }

    private static string FullDraftRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing", "releases", "2027.Q1-full-draft");
            if (File.Exists(Path.Combine(candidate, "bundle.json")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("content/docketing/releases/2027.Q1-full-draft was not found above " + AppContext.BaseDirectory);
    }

    private static void AssertNothingWritten(RulesStoreRig rig)
    {
        rig.RuleSets.Rows.Should().BeEmpty();
        rig.RuleSets.Writes.Should().Be(0);
        rig.Files.Dataverse.Rows.Should().BeEmpty();
        rig.Files.Gateway.Names.Should().BeEmpty();
        rig.Files.Dataverse.Writes.Should().Be(0);
    }

    /// <summary>A manifest for <paramref name="bundle"/>: the committed manifest with the bundle's own hash, size and artifact hashes.</summary>
    private static byte[] ManifestFor(byte[] bundle)
    {
        var bundleArtifacts = JsonNode.Parse(bundle)!["artifacts"]!.AsArray();
        return RulesReleaseFiles.EditedManifest(root =>
        {
            root["bundleHash"] = ContentHash.OfCanonicalBytes(bundle);
            root["bundleBytes"] = bundle.Length;
            foreach (var listed in root["artifacts"]!.AsArray())
            {
                var path = listed!["path"]!.GetValue<string>();
                listed["hash"] = bundleArtifacts.First(a => a!["path"]!.GetValue<string>() == path)!["hash"]!.GetValue<string>();
            }
        });
    }
}
