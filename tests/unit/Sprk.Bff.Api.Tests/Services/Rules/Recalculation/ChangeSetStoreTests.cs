using System.Text;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// The change-set store (spaarke-rules-engine-r1 task 413a-2; 413a decision 4 and the uac-r2 answer to D2): the per-line diff is always a
/// Stored File (purpose Rules simulation report), the <c>sprk_rulesimulation</c> row carries counts and statuses only, at most 5,000 items,
/// and nothing about a secure partition is stored. Over the real <see cref="StoredFileService"/> with in-memory blobs and rows.
/// </summary>
public class ChangeSetStoreTests
{
    private static Guid RowId => ReleaseManifestRow.RecalculationSimulationIdFor(ChangeSets.RunId);

    private static Guid FileId => ReleaseManifestRow.RecalculationReportFileIdFor(ChangeSets.RunId);

    [Fact]
    public async Task Save_WritesTheRowWithCountsOnly_AndTheReportAsAStoredFile_ThenCompletesTheRow()
    {
        var rig = new ChangeSetStoreRig();

        var saved = await rig.SaveAsync(ChangeSets.Mixed());

        saved.Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        saved.SimulationId.Should().Be(RowId);
        saved.ReportFileId.Should().Be(FileId);

        var row = rig.Rows.Rows[RowId];
        row.LogicalName.Should().Be("sprk_rulesimulation");
        row.Attributes.Keys.Should().BeEquivalentTo(
            "sprk_name", "sprk_domain", "sprk_kind", "sprk_status", "sprk_createdcount", "sprk_changedcount", "sprk_supersededcount",
            "sprk_unchangedcount", "sprk_heldcount", "sprk_errorcount", "ownerid", "sprk_reportfile", "sprk_completedon");
        row.GetAttributeValue<string>("sprk_name").Should().Be("Recalculation " + ChangeSets.RunId.ToString("D"));
        row.GetAttributeValue<OptionSetValue>("sprk_domain").Value.Should().Be(RuleDomains.PolicyDomainDocketing);
        row.GetAttributeValue<OptionSetValue>("sprk_kind").Value.Should().Be(100000004, "Recalculation (task 303, Q-303-1)");
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(100000002, "Completed");
        row.GetAttributeValue<int>("sprk_changedcount").Should().Be(2);
        row.GetAttributeValue<int>("sprk_createdcount").Should().Be(1);
        row.GetAttributeValue<int>("sprk_supersededcount").Should().Be(1);
        row.GetAttributeValue<int>("sprk_unchangedcount").Should().Be(11);
        row.GetAttributeValue<int>("sprk_heldcount").Should().Be(2);
        row.GetAttributeValue<int>("sprk_errorcount").Should().Be(1);
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(StoredFileRig.TeamId);
        row.GetAttributeValue<EntityReference>("sprk_reportfile").Should().Be(new EntityReference("sprk_storedfile", FileId));
        row.GetAttributeValue<DateTime>("sprk_completedon").Should().Be(ChangeSetStoreRig.Now.UtcDateTime);

        // The diff is never on the row: no Task id, date or intent id appears in any row value.
        var rowText = string.Join("|", row.Attributes.Values.Select(v => v switch { EntityReference r => r.Id.ToString("D"), _ => v?.ToString() }));
        rowText.Should().NotContain(ChangeSets.TaskId(1).ToString("D")).And.NotContain("2027-02-04").And.NotContain("2/4/2027").And.NotContain("sha256:");

        // The report: one Stored File, purpose Rules simulation report, under the row, holding every listed line.
        var file = rig.Files.Dataverse.Rows[FileId];
        file.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value.Should().Be((int)StoredFilePurpose.RulesSimulationReport);
        file.GetAttributeValue<EntityReference>(StoredFileSchema.RuleSimulationTable).Id.Should().Be(RowId);
        var report = rig.BlobTexts().Single();
        report.Should().Contain(ChangeSets.TaskId(1).ToString("D")).And.Contain("\"superseded\"").And.Contain("\"created\"").And.Contain(ChangeSets.IntentFor(3));
    }

    [Fact(DisplayName = "413a-2b (D6): the row AND the report are asked the change-set question — no parent, no caller; the requester is only recorded")]
    public async Task TheRowAndTheReport_AreAskedTheChangeSetQuestion_WithNoCaller()
    {
        var rig = new ChangeSetStoreRig();

        await rig.SaveAsync(ChangeSets.Mixed());

        rig.Files.OwnerContexts.Should().HaveCount(2, "the row's question, then the report's");
        rig.Files.OwnerContexts.Select(q => q.ChildEntityLogicalName).Should().Equal("sprk_rulesimulation", StoredFileSchema.Entity);
        foreach (var question in rig.Files.OwnerContexts)
        {
            question.RulesChangeSet.Should().BeTrue();
            question.Parents.Should().BeEmpty();
            question.TargetEntityLogicalName.Should().BeNull();
            question.CallerSystemUserId.Should().BeNull("the requester's business unit decides nothing (D6)");
            question.CallerObjectId.Should().BeNull();
            question.RequestedBy!.SystemUserId.Should().Be(ChangeSetStoreRig.ActingUser);
        }
    }

    [Fact(DisplayName = "413a-2b (D6) must fire: a person-started change set's row and report are both owned by the customer's restricted-content team, never the requester's")]
    public async Task APersonStartedChangeSet_RowAndReport_TakeTheRestrictedContentTeam_NeverTheRequesters()
    {
        var rig = new ChangeSetStoreRig();
        rig.Files.Ownership = Sprk.Bff.Api.Tests.Domain.Dataverse.RulesChangeSetOwnerTests.World();

        var saved = await rig.Store.SaveAsync(ChangeSets.Mixed(), Sprk.Bff.Api.Tests.Domain.Dataverse.RulesChangeSetOwnerTests.Requester, CancellationToken.None);

        saved.Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        var rowOwner = rig.Rows.Rows[RowId].GetAttributeValue<EntityReference>("ownerid").Id;
        var fileOwner = rig.Files.Dataverse.Rows[FileId].GetAttributeValue<EntityReference>("ownerid").Id;
        rowOwner.Should().Be(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.RestrictedContentTeam);
        fileOwner.Should().Be(rowOwner, "the row and its report have the same owner");
        foreach (var owner in new[] { rowOwner, fileOwner })
        {
            owner.Should().NotBe(Sprk.Bff.Api.Tests.Domain.Dataverse.RulesChangeSetOwnerTests.OtherCustomerContentTeam);
            owner.Should().NotBe(Sprk.Bff.Api.Tests.Domain.Dataverse.RulesChangeSetOwnerTests.OtherCustomerDefaultTeam);
        }
    }

    [Fact(DisplayName = "413a-2b (D6) must fire: a job-started change set (no requester) gets the same team on its row and report")]
    public async Task AJobStartedChangeSet_RowAndReport_TakeTheSameTeam()
    {
        var rig = new ChangeSetStoreRig();
        rig.Files.Ownership = Sprk.Bff.Api.Tests.Domain.Dataverse.RulesChangeSetOwnerTests.World();

        var saved = await rig.Store.SaveAsync(ChangeSets.Mixed(), requestedBy: null, CancellationToken.None);

        saved.Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        rig.Rows.Rows[RowId].GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.RestrictedContentTeam);
        rig.Files.Dataverse.Rows[FileId].GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.RestrictedContentTeam);
    }

    [Fact(DisplayName = "413a-2b (D6) fail closed: no customer unit above the application user writes nothing — no fallback to the requester's team")]
    public async Task NoCustomerUnit_WritesNothing()
    {
        var rig = new ChangeSetStoreRig();
        rig.Files.Ownership = Sprk.Bff.Api.Tests.Domain.Dataverse.RulesChangeSetOwnerTests.World(appUserUnit: Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.GeneralBu);

        var saved = await rig.Store.SaveAsync(ChangeSets.Mixed(), Sprk.Bff.Api.Tests.Domain.Dataverse.RulesChangeSetOwnerTests.Requester, CancellationToken.None);

        saved.Code.Should().Be(ChangeSetStoreCodes.OwnerUnresolved);
        saved.DetailCode.Should().Be(RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved);
        rig.Rows.Rows.Should().BeEmpty();
        rig.Rows.Writes.Should().Be(0);
        rig.Files.Gateway.Names.Should().BeEmpty();
        rig.Files.Dataverse.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task AnOwnerRefusal_WritesNothing()
    {
        var rig = new ChangeSetStoreRig();
        rig.Files.OwnerAnswer = RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no acting user");

        var saved = await rig.SaveAsync(ChangeSets.Mixed());

        saved.Outcome.Should().Be(ChangeSetSaveOutcome.Refused);
        saved.Code.Should().Be(ChangeSetStoreCodes.OwnerUnresolved);
        saved.DetailCode.Should().Be(RecordOwnerRefusal.NoOwnerSource);
        rig.Rows.Rows.Should().BeEmpty();
        rig.Rows.Writes.Should().Be(0);
        rig.Files.Gateway.Names.Should().BeEmpty();
        rig.Files.Dataverse.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task FiveThousandItems_AreStored()
    {
        var rig = new ChangeSetStoreRig();

        var saved = await rig.SaveAsync(ChangeSets.OfChanged(5000));

        saved.Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        rig.Rows.Rows[RowId].GetAttributeValue<int>("sprk_changedcount").Should().Be(5000);
        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).ChangeSet!.Items.Should().HaveCount(5000);
    }

    [Fact]
    public async Task FiveThousandAndOneItems_AreRefusedTooLarge_AndNothingIsStoredOrAsked()
    {
        var rig = new ChangeSetStoreRig();

        var saved = await rig.SaveAsync(ChangeSets.OfChanged(5001));

        saved.Outcome.Should().Be(ChangeSetSaveOutcome.Refused);
        saved.Code.Should().Be("rules.recalc.too_large");
        rig.NothingStored.Should().BeTrue("the size check runs before any read, owner question or write");
        rig.Rows.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnInvalidChangeSet_IsRefused_AndNothingIsStored()
    {
        var rig = new ChangeSetStoreRig();

        var saved = await rig.SaveAsync(ChangeSets.Of([ChangeSets.Changed(1), ChangeSets.Changed(1)]));

        saved.Code.Should().Be(ChangeSetStoreCodes.Invalid);
        rig.NothingStored.Should().BeTrue();
    }

    [Fact]
    public async Task ASecurePartition_LeavesNoTraceInTheRowOrTheReport_ItIsNotStoredAtAll()
    {
        // uac-r2 answer to D2: secure partitions are reported "waiting" by COUNT only, and nothing about them is stored; 303 condition (b) and
        // U-22: the counts exclude them, with no aggregate. Distinctive counts so any leak of them is seen.
        var rig = new ChangeSetStoreRig();
        var withSecure = ChangeSets.Mixed() with { SecureWaiting = new SecureWaiting(4093, 7919) };

        (await rig.SaveAsync(withSecure)).Outcome.Should().Be(ChangeSetSaveOutcome.Stored);

        var row = rig.Rows.Rows[RowId];
        row.Attributes.Values.OfType<int>().Should().NotContain([4093, 7919]);
        row.Attributes.Values.OfType<int>().Should().NotContain(4093 + 7919);
        row.GetAttributeValue<int>("sprk_changedcount").Should().Be(2, "the non-secure Tasks only");
        row.GetAttributeValue<int>("sprk_heldcount").Should().Be(2);
        row.GetAttributeValue<int>("sprk_errorcount").Should().Be(1);
        row.GetAttributeValue<int>("sprk_unchangedcount").Should().Be(11);

        foreach (var text in rig.BlobTexts().Concat(rig.Files.Dataverse.Rows.Values.SelectMany(r => r.Attributes.Values).Select(v => v?.ToString() ?? "")))
        {
            text.Should().NotMatchRegex("(?<![0-9a-fA-F-])4093(?![0-9a-fA-F])").And.NotMatchRegex("(?<![0-9a-fA-F-])7919(?![0-9a-fA-F])").And.NotContainEquivalentOf("secure").And.NotContainEquivalentOf("waiting");
        }

        // And the bytes are exactly those of the same change set with no secure partition: nothing of it reached the report.
        var plain = new ChangeSetStoreRig();
        await plain.SaveAsync(ChangeSets.Mixed());
        rig.BlobTexts().Single().Should().Be(plain.BlobTexts().Single());

        var loaded = await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None);
        loaded.ChangeSet!.SecureWaiting.Should().BeNull("nothing about secure partitions is stored, so a loaded change set does not know them");
    }

    [Fact]
    public async Task RoundTrip_LoadReturnsTheItemsAndCountsThatWereSaved()
    {
        var rig = new ChangeSetStoreRig();
        var saved = ChangeSets.Mixed();
        await rig.SaveAsync(saved);

        var loaded = await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None);

        loaded.Outcome.Should().Be(ChangeSetLoadOutcome.Found);
        var set = loaded.ChangeSet!;
        set.RunId.Should().Be(ChangeSets.RunId);
        set.Items.Should().Equal(saved.Items, "every line round-trips: kind, Task, column, before, after, matching key and new intent id");
        set.UnchangedCount.Should().Be(11);
        set.HeldCount.Should().Be(2);
        set.ErrorCount.Should().Be(1);
        set.Items.Single(i => i.Column == "sprk_finalduedate").Before.Should().BeNull("an empty before-value round-trips as empty");
        set.Items.Single(i => i.Kind == ChangeSetItemKind.ClaimOnly).NewStamp(set.ReleaseId)
            .Should().Be(saved.Items.Single(i => i.Kind == ChangeSetItemKind.ClaimOnly).NewStamp(saved.ReleaseId), "D10/D11: a claim-only line round-trips with its full new stamp");
    }

    /// <summary>The mixed set as a release's, with what period 4 of its source Action was made from.</summary>
    private static RecalculationChangeSet WithRenewals() => ChangeSets.Mixed() with
    {
        Origin = ChangeSetOrigin.Release,
        Renewals =
        [
            new ActionRenewalInputs(ChangeSets.SourceAction, Guid.Parse("413a2000-0000-4000-8000-0000000000f1"), ChangeSets.NewHash,
                new RenewalInputs(1, 1, "ASSET.GRANT.RECORDED", "2026-01-01", Guid.Parse("413a2000-0000-4000-8000-0000000000b1"), "asset.dates.grant",
                    [new RenewalPeriodInput("EP-PAT-ANNUITY", "RENEWAL", 4, "sha256:" + new string('c', 64))])),
        ],
    };

    [Fact(DisplayName = "405n: the origin and the renewal inputs per Action round-trip; a set without them is stored as before and loads as one that does not say")]
    public async Task RoundTrip_OfTheOriginAndTheRenewalInputs()
    {
        var saved = WithRenewals();
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(saved);
        var loaded = (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).ChangeSet!;
        loaded.Origin.Should().Be(ChangeSetOrigin.Release);
        loaded.Renewals.Should().BeEquivalentTo(saved.Renewals);
        loaded.Items.Should().Equal(saved.Items);

        var earlier = new ChangeSetStoreRig();
        await earlier.SaveAsync(ChangeSets.Mixed());
        earlier.BlobTexts().Single().Should().NotContain("origin").And.NotContain("renewals", "a report without them is the report an earlier build wrote");
        var without = (await earlier.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).ChangeSet!;
        (without.Origin, without.Renewals.Count).Should().Be((null, 0), "missing is not recorded, never a value");
    }

    [Fact(DisplayName = "405n: an unchanged item round-trips beside the claim of the same Task and is in no count of the row; a set without one is stored as before")]
    public async Task RoundTrip_OfAnUnchangedItem()
    {
        var saved = ChangeSets.Of([ChangeSets.ClaimOnly(1), ChangeSets.Unchanged(1), ChangeSets.Unchanged(1, "sprk_finalduedate")]);
        var rig = new ChangeSetStoreRig();
        (await rig.SaveAsync(saved)).Outcome.Should().Be(ChangeSetSaveOutcome.Stored);

        var loaded = (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).ChangeSet!;

        loaded.Items.Should().Equal(saved.Items);
        (loaded.ChangedTaskCount, loaded.UnchangedCount, loaded.ClaimOnlyCount).Should().Be((0, 0, 1));
        var earlier = new ChangeSetStoreRig();
        await earlier.SaveAsync(ChangeSets.Mixed());
        earlier.BlobTexts().Single().Should().NotContain("unchanged");
    }

    [Theory(DisplayName = "405n must-fire: a report with a line of a kind this build does not know (what an earlier build meets in an unchanged line), or an unchanged line that is not whole, is refused whole")]
    [InlineData("\"kind\":\"unchanged\"", "\"kind\":\"ofALaterBuild\"")]
    [InlineData("\"before\":\"2027-02-04\"", "\"before\":\"2027-02-05\"")]
    [InlineData("\"column\":\"sprk_duedate\"", "\"column\":null")]
    public async Task AnUnchangedLineThatCannotBeRead_IsInvalid(string stored, string changed)
    {
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(ChangeSets.Of([ChangeSets.Unchanged(1)]));
        var text = rig.BlobTexts().Single();
        text.Should().Contain(stored);
        ReplaceReport(rig, Encoding.UTF8.GetBytes(text.Replace(stored, changed, StringComparison.Ordinal)));

        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.Invalid);
    }

    [Theory(DisplayName = "405n must-fire: a report whose origin or renewal inputs this build cannot read, or that has a member it does not know (what an earlier build meets in a report of this one), is refused whole")]
    [InlineData("\"origin\":\"release\"", "\"origin\":\"import\"")]
    [InlineData("\"origin\":\"release\"", "\"origin\":\"release\",\"renewalsOfALaterBuild\":[]")]
    [InlineData("\"slot\":\"RENEWAL\"", "\"slot\":\"\"")]
    [InlineData("\"slot\":\"RENEWAL\"", "\"slot\":\"RENEWAL\",\"more\":1")]
    [InlineData("\"actionBaseDate\":\"2026-01-01\"", "\"actionBaseDate\":null")]
    public async Task AReportThisBuildCannotReadWhole_IsInvalid(string stored, string changed)
    {
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(WithRenewals());
        var text = rig.BlobTexts().Single();
        text.Should().Contain(stored);
        ReplaceReport(rig, Encoding.UTF8.GetBytes(text.Replace(stored, changed, StringComparison.Ordinal)));

        var loaded = await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None);

        (loaded.Outcome, loaded.ChangeSet).Should().Be((ChangeSetLoadOutcome.Invalid, null), "nothing can be applied or rolled back from it");
    }

    [Fact]
    public async Task ARetry_MeetsTheStoredChangeSet_AndWritesNothing()
    {
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(ChangeSets.Mixed());
        var writes = rig.Rows.Writes;
        var blobs = rig.Files.Gateway.Names.Count;

        var again = await rig.SaveAsync(ChangeSets.Mixed());

        again.Outcome.Should().Be(ChangeSetSaveOutcome.AlreadyStored);
        again.SimulationId.Should().Be(RowId);
        rig.Rows.Writes.Should().Be(writes);
        rig.Files.Gateway.Names.Should().HaveCount(blobs);
    }

    [Fact]
    public async Task ARetry_AfterTheReportWasRefused_CompletesTheSameRow()
    {
        var rig = new ChangeSetStoreRig();
        rig.Files.OwnerAnswer = RecordOwnerResolution.Owned(StoredFileRig.TeamId);
        var refusedOnce = true;
        rig.Files.Owners.Reset();
        rig.Files.Owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Returns((RecordOwnershipContext context, CancellationToken _) =>
            {
                if (context.ChildEntityLogicalName == StoredFileSchema.Entity && refusedOnce)
                {
                    refusedOnce = false;
                    return Task.FromResult(RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no acting user"));
                }

                return Task.FromResult(RecordOwnerResolution.Owned(StoredFileRig.TeamId));
            });

        var first = await rig.SaveAsync(ChangeSets.Mixed());
        first.Code.Should().Be(ChangeSetStoreCodes.ReportRefused);
        first.DetailCode.Should().Be(StoredFileRefusal.OwnerUnresolved + "|" + RecordOwnerRefusal.NoOwnerSource);
        rig.Rows.Rows[RowId].GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(100000003, "Failed");
        rig.Rows.Rows[RowId].Contains("sprk_reportfile").Should().BeFalse();
        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.NotCompleted);

        var second = await rig.SaveAsync(ChangeSets.Mixed());

        second.Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        rig.Rows.Rows.Should().HaveCount(1);
        rig.Rows.Rows[RowId].GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(100000002);
        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.Found);
    }

    [Fact]
    public async Task AnotherChangeSetUnderTheSameRun_IsAConflict_AndChangesNothing()
    {
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(ChangeSets.Mixed());
        var writes = rig.Rows.Writes;

        var other = await rig.SaveAsync(ChangeSets.Mixed() with { HeldCount = 3 });

        other.Code.Should().Be(ChangeSetStoreCodes.Conflict);
        rig.Rows.Writes.Should().Be(writes);
        rig.Rows.Rows[RowId].GetAttributeValue<int>("sprk_heldcount").Should().Be(2);
    }

    [Fact]
    public async Task Load_NoRow_IsNotFound()
    {
        var rig = new ChangeSetStoreRig();

        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.NotFound);
        (await rig.Store.LoadAsync(Guid.Empty, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.NotFound);
    }

    [Theory]
    [InlineData("a count that disagrees with the report")]
    [InlineData("another kind")]
    [InlineData("a report lookup to another file")]
    [InlineData("a report of another run")]
    [InlineData("a report with an unknown member")]
    [InlineData("a report of the earlier schema (/1)")]
    [InlineData("a changed line without its earlier stamp")]
    [InlineData("a claim-only count that disagrees with its lines")]
    [InlineData("a claim-only line with an earlier date")]
    public async Task Load_FailsClosed_WhenTheRowOrTheReportIsNotThisRunsChangeSet(string tamper)
    {
        var rig = new ChangeSetStoreRig();
        await rig.SaveAsync(ChangeSets.Mixed());
        var row = rig.Rows.Rows[RowId];
        var blob = rig.Files.Gateway.Names.Single();
        switch (tamper)
        {
            case "a count that disagrees with the report":
                row["sprk_supersededcount"] = 0;
                break;
            case "another kind":
                row["sprk_kind"] = new OptionSetValue(100000000);
                break;
            case "a report lookup to another file":
                row["sprk_reportfile"] = new EntityReference("sprk_storedfile", Guid.NewGuid());
                break;
            default:
                var text = Encoding.UTF8.GetString(rig.Files.Gateway.Get(blob.Container, blob.Name)!.Content);
                text = tamper switch
                {
                    "a report of another run" => text.Replace(ChangeSets.RunId.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal),
                    "a report of the earlier schema (/1)" => text.Replace("recalculation-report/2", "recalculation-report/1", StringComparison.Ordinal),
                    "a changed line without its earlier stamp" => System.Text.RegularExpressions.Regex.Replace(text, ",\"beforeStamp\":\\{[^}]*\\}", "", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)),
                    "a claim-only count that disagrees with its lines" => text.Replace("\"claimOnlyCount\":1", "\"claimOnlyCount\":0", StringComparison.Ordinal),
                    "a claim-only line with an earlier date" => text.Replace("{\"kind\":\"claimOnly\",", "{\"kind\":\"claimOnly\",\"before\":\"2027-01-01\",", StringComparison.Ordinal),
                    _ => text.Replace("{\"kind\"", "{\"secure\":true,\"kind\"", StringComparison.Ordinal),
                };
                ReplaceReport(rig, Encoding.UTF8.GetBytes(text));
                break;
        }

        (await rig.Store.LoadAsync(ChangeSets.RunId, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.Invalid, tamper);
    }

    /// <summary>Replaces the stored report's bytes and its recorded SHA-256, so only the content (not the integrity check) differs.</summary>
    private static void ReplaceReport(ChangeSetStoreRig rig, byte[] bytes)
    {
        var (container, name) = rig.Files.Gateway.Names.Single();
        rig.Files.Gateway.Get(container, name)!.Content = bytes;
        rig.Files.Dataverse.Rows[FileId][StoredFileSchema.Sha256] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
    }
}
